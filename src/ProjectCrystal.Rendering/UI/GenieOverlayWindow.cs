using System.Diagnostics;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ProjectCrystal.Core.Animations;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Native.Interop;
using ProjectCrystal.Rendering.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;

namespace ProjectCrystal.Rendering.UI;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GenieConstantsGpu
{
    public Vector4 WinRect;
    public Vector4 TargetRect;
    public Vector4 OverlayParams;
    public Vector4 EffectParams;
    public fixed float RowSlices[GenieMath.DefaultSliceCount * 4];
}

public sealed class GenieOverlayWindow : Form
{
    private const int MeshRows = GenieMath.DefaultSliceCount - 1; // 40 rows
    private const int MeshCols = 16;
    private const int MeshVertexCount = MeshRows * MeshCols * 6; // 3840 verts

    private sealed class ActiveGenieItem : IDisposable
    {
        public required nint Hwnd;
        public ID3D11Texture2D? OwnedTexture;
        public required ID3D11ShaderResourceView Srv;
        public required Rectangle WinScreenRect;
        public required Rectangle FallbackTargetRect;
        public Func<Rectangle>? TargetRectProvider;
        public Func<DockPosition>? DockPosProvider;
        public required DockPosition InitialDockPos;
        public required int Mode; // 0=MeshGenie, 1=Morph
        public required bool IsEmerge;
        public required long StartTimestamp;
        public required float DurationSec;
        public Action? OnComplete;
        public bool CompletionNotified;
        public long HoldFadeStartTicks;
        public long HoldUntilTicks;
        public int RenderedFrames;
        public long LastRenderTicks;
        public double MaxFrameGapMs;

        public void Dispose()
        {
            Srv.Dispose();
            OwnedTexture?.Dispose();
        }
    }

    private readonly GpuDeviceContext _gpu;
    private readonly ConfigManager _configMgr;
    private readonly List<ActiveGenieItem> _active = new();
    private readonly Dictionary<nint, ID3D11RenderTargetView> _rtvCache = new();
    private readonly GenieSlice[] _scratchSlices = new GenieSlice[GenieMath.DefaultSliceCount];

    private IDXGISwapChain1? _swapChain;
    private IDCompositionTarget? _dcompTarget;
    private IDCompositionVisual? _dcompVisual;
    private Func<nint>? _insertBelowHwndProvider;
    private bool _highResTimerActive;
    private readonly ManualResetEventSlim _vsyncWake = new(false);
    private Thread? _vsyncThread;
    private volatile bool _vsyncDisposed;
    private volatile nint _cachedHandle;
    private int _vblankPosted;
    private long _lastVBlankRenderTicks;
    private long _lastVBlankPostTicks;

    private const int WM_GENIE_VBLANK = 0x8041; // WM_APP + 0x41

    public bool HasActiveAnimations => _active.Count > 0;
    public event Action<bool>? AnimationActiveChanged;
    public event Action? VBlankTicked;

    public bool IsAnimatingHwnd(nint hwnd, out bool isEmerge)
    {
        if (hwnd != 0)
        {
            for (int i = 0; i < _active.Count; i++)
            {
                if (_active[i].Hwnd == hwnd)
                {
                    isEmerge = _active[i].IsEmerge;
                    return true;
                }
            }
        }
        isEmerge = false;
        return false;
    }

    protected override bool ShowWithoutActivation => true;

    public GenieOverlayWindow(GpuDeviceContext gpu, ConfigManager configMgr, Func<nint>? insertBelowHwndProvider = null)
    {
        _gpu = gpu;
        _configMgr = configMgr;
        _insertBelowHwndProvider = insertBelowHwndProvider;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);

        Bounds = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).Bounds;
    }

    public void SetInsertBelowProvider(Func<nint>? provider) => _insertBelowHwndProvider = provider;

    /// <summary>
    /// Pre-creates the overlay HWND, DXGI SwapChain, and DirectComposition visual at startup
    /// so the very first click animates cleanly without SwapChain/DComp initialization latency.
    /// </summary>
    public void PreWarm()
    {
        if (IsDisposed) return;
        if (!IsHandleCreated) _ = Handle;
        RenderFrame(commitDComp: true);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32Interop.WS_EX_NOREDIRECTIONBITMAP
                        | Win32Interop.WS_EX_TOOLWINDOW
                        | Win32Interop.WS_EX_TRANSPARENT
                        | Win32Interop.WS_EX_NOACTIVATE
                        | Win32Interop.WS_EX_TOPMOST;
            cp.ExStyle &= ~Win32Interop.WS_EX_APPWINDOW;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _cachedHandle = Handle;
        int excludePeek = 1;
        Win32Interop.DwmSetWindowAttribute(Handle, Win32Interop.DWMWA_EXCLUDED_FROM_PEEK, ref excludePeek, sizeof(int));
        // Keep overlay capturable (WDA_NONE) and behind Dock/MenuBar so Dock glass refracts the passing Genie funnel
        Win32Interop.SetWindowDisplayAffinity(Handle, Win32Interop.WDA_NONE);
        InitSwapChain();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_GENIE_VBLANK)
        {
            Interlocked.Exchange(ref _vblankPosted, 0);
            VBlankTicked?.Invoke();
            if (_active.Count > 0 && !IsDisposed)
                TickAndRenderCore(fromVBlank: true, commitDComp: true);
            return;
        }
        base.WndProc(ref m);
    }

    private void InitSwapChain()
    {
        lock (_gpu.DeviceLock)
        {
            var scDesc = new SwapChainDescription1
            {
                Width = Math.Max(16, Width),
                Height = Math.Max(16, Height),
                Format = Format.B8G8R8A8_UNorm,
                Stereo = false,
                SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput,
                BufferCount = 2,
                Scaling = Scaling.Stretch,
                SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = AlphaMode.Premultiplied
            };

            _swapChain = _gpu.DxgiFactory.CreateSwapChainForComposition(_gpu.D3DDevice, scDesc);
            _gpu.DCompDevice.CreateTargetForHwnd(Handle, true, out _dcompTarget);
            _dcompVisual = _gpu.DCompDevice.CreateVisual();
            _dcompVisual.SetContent(_swapChain);
            _dcompTarget.SetRoot(_dcompVisual);
            _gpu.DCompDevice.Commit();
        }
    }

    public void PlayGenieCollapse(
        WindowSnapshot snapshot,
        Rectangle fallbackIconRect,
        DockPosition dockPos,
        Func<Rectangle>? liveTargetRectProvider = null,
        Func<DockPosition>? dockPosProvider = null,
        Action? onComplete = null)
    {
        StartAnimation(snapshot, fallbackIconRect, dockPos, liveTargetRectProvider, dockPosProvider, mode: 0, isEmerge: false, durationSec: 0.54f, onComplete);
    }

    public void PlayGenieEmerge(
        WindowSnapshot snapshot,
        Rectangle fallbackIconRect,
        DockPosition dockPos,
        Func<Rectangle>? liveTargetRectProvider = null,
        Func<DockPosition>? dockPosProvider = null,
        Action? onComplete = null)
    {
        StartAnimation(snapshot, fallbackIconRect, dockPos, liveTargetRectProvider, dockPosProvider, mode: 0, isEmerge: true, durationSec: 0.54f, onComplete);
    }

    public void PlayWindowMorph(WindowSnapshot snapshot, Rectangle targetScreenRect, Action? onComplete = null)
    {
        StartAnimation(snapshot, targetScreenRect, DockPosition.Bottom, null, null, mode: 1, isEmerge: false, durationSec: 0.32f, onComplete);
    }

    private void StartAnimation(
        WindowSnapshot snapshot,
        Rectangle targetScreenRect,
        DockPosition dockPos,
        Func<Rectangle>? targetRectProvider,
        Func<DockPosition>? dockPosProvider,
        int mode,
        bool isEmerge,
        float durationSec,
        Action? onComplete)
    {
        if (ShouldReduceMotion())
        {
            onComplete?.Invoke();
            return;
        }

        if (!IsHandleCreated)
            _ = Handle;

        var screen = Screen.FromRectangle(snapshot.ScreenBounds);
        var desiredBounds = _active.Count == 0 ? screen.Bounds : Rectangle.Union(Bounds, screen.Bounds);
        if (Bounds != desiredBounds)
        {
            Bounds = desiredBounds;
            ResizeSwapChain();
        }

        float speed = Math.Clamp(_configMgr.Current.Glass.AnimationSpeed, 0.4f, 2.0f);
        float scaledDuration = mode == 1
            ? Math.Clamp(durationSec / MathF.Pow(speed, 0.35f), 0.24f, 0.48f)
            : Math.Clamp(durationSec / MathF.Pow(speed, 0.35f), 0.42f, 0.78f);

        string kind = mode == 1 ? "Morph" : (isEmerge ? "GenieEmerge" : "GenieCollapse");
        CrystalLogger.Info("Genie", $"Starting {kind} ({scaledDuration:F2}s): Win={snapshot.ScreenBounds} -> Target={targetScreenRect}");

        lock (_gpu.DeviceLock)
        {
            if (snapshot.Hwnd != 0)
            {
                for (int i = _active.Count - 1; i >= 0; i--)
                {
                    if (_active[i].Hwnd == snapshot.Hwnd)
                    {
                        var stale = _active[i];
                        _active.RemoveAt(i);
                        if (stale.IsEmerge != isEmerge || stale.Mode != mode)
                            stale.OnComplete?.Invoke();
                        stale.Dispose();
                    }
                }
            }

            ID3D11Texture2D? ownedTex = null;
            ID3D11ShaderResourceView srv;

            if (snapshot.GpuTexture != null)
            {
                // Zero-copy GPU snapshot already in VRAM with pre-generated mips; SRV holds native COM reference safely
                srv = _gpu.D3DDevice.CreateShaderResourceView(snapshot.GpuTexture);
            }
            else
            {
                var texDesc = new Texture2DDescription
                {
                    Width = snapshot.Width,
                    Height = snapshot.Height,
                    MipLevels = 4,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                    MiscFlags = ResourceOptionFlags.GenerateMips
                };

                ownedTex = _gpu.D3DDevice.CreateTexture2D(texDesc);
                unsafe
                {
                    fixed (byte* ptr = snapshot.BgraPixels)
                        _gpu.D3DContext.UpdateSubresource(ownedTex, 0, null, (nint)ptr, snapshot.Width * 4, 0);
                }
                srv = _gpu.D3DDevice.CreateShaderResourceView(ownedTex);
                _gpu.D3DContext.GenerateMips(srv);
            }

            var item = new ActiveGenieItem
            {
                Hwnd = snapshot.Hwnd,
                OwnedTexture = ownedTex,
                Srv = srv,
                WinScreenRect = snapshot.ScreenBounds,
                FallbackTargetRect = targetScreenRect,
                TargetRectProvider = targetRectProvider,
                DockPosProvider = dockPosProvider,
                InitialDockPos = dockPos,
                Mode = mode,
                IsEmerge = isEmerge,
                StartTimestamp = Stopwatch.GetTimestamp(),
                DurationSec = scaledDuration,
                OnComplete = onComplete
            };
            _active.Add(item);
            // Anchor start time AFTER texture upload & mip generation so Frame 1 begins cleanly at t=0 without initial skip
            item.StartTimestamp = Stopwatch.GetTimestamp();
        }

        RenderFrame(commitDComp: true);
        EnsureZOrder();
        SetHighResTimerEnabled(true);
    }

    private void EnsureZOrder()
    {
        if (!Visible)
            Show();

        nint insertAfter = Win32Interop.HWND_TOPMOST;
        nint dockHwnd = _insertBelowHwndProvider?.Invoke() ?? 0;
        if (dockHwnd != 0 && Win32Interop.IsWindow(dockHwnd) && Win32Interop.IsWindowVisible(dockHwnd))
            insertAfter = dockHwnd;

        Win32Interop.SetWindowPos(
            Handle, insertAfter, Left, Top, Width, Height,
            Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);
    }

    public bool TickAndRenderIfNeeded(bool commitDComp = true)
    {
        if (_active.Count == 0 || IsDisposed) return false;
        // When driven by hardware VBlank signals cleanly (<26ms ago), skip duplicate low-res WM_TIMER frame draws
        if (!commitDComp && _lastVBlankRenderTicks != 0)
        {
            double sinceVBlankMs = (Stopwatch.GetTimestamp() - _lastVBlankRenderTicks) * 1000.0 / Stopwatch.Frequency;
            if (sinceVBlankMs < 26.0)
                return false;
        }
        return TickAndRenderCore(fromVBlank: false, commitDComp);
    }

    private bool TickAndRenderCore(bool fromVBlank, bool commitDComp)
    {
        if (_active.Count == 0 || IsDisposed) return false;

        long nowTicks = Stopwatch.GetTimestamp();
        if (fromVBlank) _lastVBlankRenderTicks = nowTicks;
        double freq = Stopwatch.Frequency;
        List<Action?> completedCallbacks = new();

        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var item = _active[i];
            float elapsed = (float)((nowTicks - item.StartTimestamp) / freq);
            if (elapsed >= item.DurationSec)
            {
                bool needsHandoffHold = item.IsEmerge || item.Mode == 1;
                if (needsHandoffHold)
                {
                    if (!item.CompletionNotified)
                    {
                        item.CompletionNotified = true;
                        item.HoldFadeStartTicks = nowTicks + (long)(freq * 0.018);
                        item.HoldUntilTicks = nowTicks + (long)(freq * 0.056);
                        completedCallbacks.Add(item.OnComplete);
                    }
                    else if (nowTicks >= item.HoldUntilTicks)
                    {
                        LogCompletionMetrics(item, nowTicks, freq);
                        item.Dispose();
                        _active.RemoveAt(i);
                    }
                }
                else
                {
                    LogCompletionMetrics(item, nowTicks, freq);
                    completedCallbacks.Add(item.OnComplete);
                    item.Dispose();
                    _active.RemoveAt(i);
                }
            }
        }

        RenderFrame(commitDComp);

        foreach (var cb in completedCallbacks)
        {
            try { cb?.Invoke(); }
            catch (Exception ex) { CrystalLogger.Warn("Genie", $"Completion callback error: {ex.Message}"); }
        }

        if (_active.Count == 0)
        {
            if (Visible) Hide();
            SetHighResTimerEnabled(false);
            _gpu.TrimGraphicsMemory();
        }

        return true;
    }

    private static void LogCompletionMetrics(ActiveGenieItem item, long nowTicks, double freq)
    {
        double totalSec = Math.Max(0.01, (nowTicks - item.StartTimestamp) / freq);
        double avgFps = item.RenderedFrames / totalSec;
        CrystalLogger.Debug("Genie", $"Finished {(item.Mode == 1 ? "Morph" : (item.IsEmerge ? "Emerge" : "Collapse"))} in {totalSec * 1000.0:F0}ms (frames={item.RenderedFrames}, avgFps={avgFps:F1}, maxGapMs={item.MaxFrameGapMs:F1})");
    }

    private void SetHighResTimerEnabled(bool enabled)
    {
        if (enabled == _highResTimerActive) return;
        _highResTimerActive = enabled;
        if (enabled)
        {
            Win32Interop.timeBeginPeriod(1);
            if (_cachedHandle == 0 && IsHandleCreated)
                _cachedHandle = Handle;
            EnsureVSyncWorkerStarted();
            _vsyncWake.Set();
        }
        else
        {
            _vsyncWake.Reset();
            Win32Interop.timeEndPeriod(1);
        }
        AnimationActiveChanged?.Invoke(enabled);
    }

    private void EnsureVSyncWorkerStarted()
    {
        if (_vsyncThread != null || _vsyncDisposed) return;
        _vsyncThread = new Thread(VSyncPacerLoop)
        {
            IsBackground = true,
            Name = "CrystalGenieVSyncPacer",
            Priority = ThreadPriority.AboveNormal
        };
        _vsyncThread.Start();
    }

    private void VSyncPacerLoop()
    {
        while (!_vsyncDisposed)
        {
            try { _vsyncWake.Wait(); }
            catch { break; }
            if (_vsyncDisposed) break;

            while (_highResTimerActive && !_vsyncDisposed)
            {
                Win32Interop.DwmFlush();
                if (!_highResTimerActive || _vsyncDisposed) break;
                int targetFps = Math.Clamp(_configMgr.Current.Performance.TargetFps, 30, 120);
                double minGapMs = (1000.0 / targetFps) - 2.0;
                long nowTicks = Stopwatch.GetTimestamp();
                double sincePostMs = _lastVBlankPostTicks != 0
                    ? (nowTicks - _lastVBlankPostTicks) * 1000.0 / Stopwatch.Frequency
                    : minGapMs;
                if (sincePostMs < minGapMs)
                    continue;
                nint h = _cachedHandle;
                if (h != 0 && Interlocked.Exchange(ref _vblankPosted, 1) == 0)
                {
                    _lastVBlankPostTicks = nowTicks;
                    Win32Interop.PostMessage(h, WM_GENIE_VBLANK, 0, 0);
                }
            }
        }
    }

    private unsafe void RenderFrame(bool commitDComp)
    {
        if (_swapChain == null) return;
        try
        {
            long nowTicks = Stopwatch.GetTimestamp();
            double freq = Stopwatch.Frequency;

            lock (_gpu.DeviceLock)
            {
                using var backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
                if (!_rtvCache.TryGetValue(backBuffer.NativePointer, out var rtv))
                {
                    rtv = _gpu.D3DDevice.CreateRenderTargetView(backBuffer);
                    _rtvCache[backBuffer.NativePointer] = rtv;
                }

                var ctx = _gpu.D3DContext;
                ctx.OMSetRenderTargets(rtv);
                ctx.ClearRenderTargetView(rtv, new Vortice.Mathematics.Color4(0f, 0f, 0f, 0f));

                if (_active.Count > 0)
                {
                    ctx.RSSetViewport(new Vortice.Mathematics.Viewport(0, 0, Width, Height, 0f, 1f));
                    ctx.RSSetState(_gpu.NoCullRasterizerState);
                    ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                    ctx.IASetInputLayout(null);
                    ctx.VSSetShader(_gpu.GenieVertexShader);
                    ctx.PSSetShader(_gpu.GeniePixelShader);
                    ctx.PSSetSampler(0, _gpu.AnisoClampSampler);
                    ctx.OMSetBlendState(_gpu.PremultipliedBlendState);

                    foreach (var item in _active)
                    {
                        if (item.LastRenderTicks != 0)
                        {
                            double gapMs = (nowTicks - item.LastRenderTicks) * 1000.0 / freq;
                            if (gapMs > item.MaxFrameGapMs) item.MaxFrameGapMs = gapMs;
                        }
                        item.LastRenderTicks = nowTicks;
                        item.RenderedFrames++;

                        float elapsed = (float)((nowTicks - item.StartTimestamp) / freq);
                        float normT = GenieMath.NormalizeTime(elapsed, item.DurationSec);
                        float progress = item.Mode == 1
                            ? EasingCurves.EaseOutQuint(normT)
                            : GenieMath.ComputeProgress(normT, item.IsEmerge);

                        float itemOp = 1.0f;
                        if (item.CompletionNotified && item.HoldUntilTicks > item.HoldFadeStartTicks && nowTicks > item.HoldFadeStartTicks)
                        {
                            float fadeT = (float)((nowTicks - item.HoldFadeStartTicks) / (double)(item.HoldUntilTicks - item.HoldFadeStartTicks));
                            itemOp = 1.0f - Math.Clamp(fadeT, 0f, 1f);
                        }

                        Rectangle liveTarget = item.TargetRectProvider?.Invoke() ?? item.FallbackTargetRect;
                        DockPosition livePos = item.DockPosProvider?.Invoke() ?? item.InitialDockPos;
                        GenieDockEdge edge = MapDockPosition(livePos);

                        var winRect = new GenieRect(
                            item.WinScreenRect.Left - Left,
                            item.WinScreenRect.Top - Top,
                            item.WinScreenRect.Width,
                            item.WinScreenRect.Height);

                        var targetRect = new GenieRect(
                            liveTarget.Left - Left,
                            liveTarget.Top - Top,
                            liveTarget.Width,
                            liveTarget.Height);

                        bool nearFullscreen = winRect.Width >= Width - 16f && winRect.Height >= Height - 16f;
                        float cornerR = nearFullscreen ? (4f + 10f * progress) : 11f;

                        var gpuConst = new GenieConstantsGpu
                        {
                            WinRect = new Vector4(winRect.X, winRect.Y, winRect.Width, winRect.Height),
                            TargetRect = new Vector4(targetRect.X, targetRect.Y, targetRect.Width, targetRect.Height),
                            OverlayParams = new Vector4(Width, Height, (int)edge, progress),
                            EffectParams = new Vector4(item.Mode, itemOp, 1.0f, cornerR)
                        };

                        if (item.Mode == 0)
                        {
                            GenieMath.TransformToCanonical(winRect, targetRect, Width, Height, edge, out var cWin, out var cIcon);
                            GenieMath.EvaluateCanonicalSlices(cWin, cIcon, progress, _scratchSlices);
                            for (int sIdx = 0; sIdx < _scratchSlices.Length; sIdx++)
                            {
                                var s = _scratchSlices[sIdx];
                                int baseOff = sIdx * 4;
                                gpuConst.RowSlices[baseOff] = s.Left;
                                gpuConst.RowSlices[baseOff + 1] = s.Right;
                                gpuConst.RowSlices[baseOff + 2] = s.AxisPos;
                                gpuConst.RowSlices[baseOff + 3] = s.UvV;
                            }
                        }

                        var mapped = ctx.Map(_gpu.GenieConstantBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
                        Marshal.StructureToPtr(gpuConst, mapped.DataPointer, false);
                        ctx.Unmap(_gpu.GenieConstantBuffer, 0);

                        ctx.VSSetConstantBuffer(0, _gpu.GenieConstantBuffer);
                        ctx.PSSetConstantBuffer(0, _gpu.GenieConstantBuffer);
                        ctx.PSSetShaderResource(0, item.Srv);
                        ctx.Draw(item.Mode == 1 ? 3 : MeshVertexCount, 0);
                    }

                    ctx.OMSetBlendState(null);
                    ctx.RSSetState(null);
                    ctx.PSSetShaderResource(0, null!);
                }

                ctx.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
                _swapChain.Present(0, PresentFlags.None);
                if (commitDComp)
                    _gpu.DCompDevice.Commit();
            }
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("Genie", $"RenderFrame failed: {ex.Message}");
        }
    }

    public static GenieDockEdge MapDockPosition(DockPosition pos) => pos switch
    {
        DockPosition.Left => GenieDockEdge.Left,
        DockPosition.Right => GenieDockEdge.Right,
        _ => GenieDockEdge.Bottom
    };

    public static unsafe byte[] RenderOffscreenSampleBgra(
        GpuDeviceContext gpu,
        int width,
        int height,
        WindowSnapshot snapshot,
        Rectangle targetScreenRect,
        DockPosition dockPos,
        float progress,
        int mode = 0)
    {
        lock (gpu.DeviceLock)
        {
            var winTexDesc = new Texture2DDescription
            {
                Width = snapshot.Width,
                Height = snapshot.Height,
                MipLevels = 0,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                MiscFlags = ResourceOptionFlags.GenerateMips
            };
            using var winTex = gpu.D3DDevice.CreateTexture2D(winTexDesc);
            fixed (byte* ptr = snapshot.BgraPixels)
                gpu.D3DContext.UpdateSubresource(winTex, 0, null, (nint)ptr, snapshot.Width * 4, 0);
            using var winSrv = gpu.D3DDevice.CreateShaderResourceView(winTex);
            gpu.D3DContext.GenerateMips(winSrv);

            using var outTex = gpu.D3DDevice.CreateTexture2D(new Texture2DDescription
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
            });
            using var rtv = gpu.D3DDevice.CreateRenderTargetView(outTex);
            using var staging = gpu.D3DDevice.CreateTexture2D(new Texture2DDescription
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read
            });

            var ctx = gpu.D3DContext;
            ctx.OMSetRenderTargets(rtv);
            ctx.ClearRenderTargetView(rtv, new Vortice.Mathematics.Color4(0.08f, 0.12f, 0.22f, 1f));
            ctx.RSSetViewport(new Vortice.Mathematics.Viewport(0, 0, width, height, 0f, 1f));
            ctx.RSSetState(gpu.NoCullRasterizerState);
            ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            ctx.IASetInputLayout(null);
            ctx.VSSetShader(gpu.GenieVertexShader);
            ctx.PSSetShader(gpu.GeniePixelShader);
            ctx.PSSetSampler(0, gpu.AnisoClampSampler);
            ctx.OMSetBlendState(gpu.PremultipliedBlendState);

            GenieDockEdge edge = MapDockPosition(dockPos);
            var winRect = new GenieRect(snapshot.ScreenBounds.X, snapshot.ScreenBounds.Y, snapshot.ScreenBounds.Width, snapshot.ScreenBounds.Height);
            var targetRect = new GenieRect(targetScreenRect.X, targetScreenRect.Y, targetScreenRect.Width, targetScreenRect.Height);

            var gpuConst = new GenieConstantsGpu
            {
                WinRect = new Vector4(winRect.X, winRect.Y, winRect.Width, winRect.Height),
                TargetRect = new Vector4(targetRect.X, targetRect.Y, targetRect.Width, targetRect.Height),
                OverlayParams = new Vector4(width, height, (int)edge, progress),
                EffectParams = new Vector4(mode, 1f, 1f, 12f)
            };

            if (mode == 0)
            {
                Span<GenieSlice> slices = stackalloc GenieSlice[GenieMath.DefaultSliceCount];
                GenieMath.TransformToCanonical(winRect, targetRect, width, height, edge, out var cWin, out var cIcon);
                GenieMath.EvaluateCanonicalSlices(cWin, cIcon, progress, slices);
                for (int sIdx = 0; sIdx < slices.Length; sIdx++)
                {
                    int baseOff = sIdx * 4;
                    gpuConst.RowSlices[baseOff] = slices[sIdx].Left;
                    gpuConst.RowSlices[baseOff + 1] = slices[sIdx].Right;
                    gpuConst.RowSlices[baseOff + 2] = slices[sIdx].AxisPos;
                    gpuConst.RowSlices[baseOff + 3] = slices[sIdx].UvV;
                }
            }

            var mapped = ctx.Map(gpu.GenieConstantBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
            Marshal.StructureToPtr(gpuConst, mapped.DataPointer, false);
            ctx.Unmap(gpu.GenieConstantBuffer, 0);

            ctx.VSSetConstantBuffer(0, gpu.GenieConstantBuffer);
            ctx.PSSetConstantBuffer(0, gpu.GenieConstantBuffer);
            ctx.PSSetShaderResource(0, winSrv);
            ctx.Draw(mode == 1 ? 3 : MeshVertexCount, 0);

            ctx.OMSetBlendState(null);
            ctx.RSSetState(null);
            ctx.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>());
            ctx.PSSetShaderResource(0, null!);
            ctx.CopyResource(staging, outTex);

            var readMap = ctx.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                byte[] bytes = new byte[width * height * 4];
                byte* src = (byte*)readMap.DataPointer;
                for (int y = 0; y < height; y++)
                    Marshal.Copy((nint)(src + y * readMap.RowPitch), bytes, y * width * 4, width * 4);
                return bytes;
            }
            finally
            {
                ctx.Unmap(staging, 0);
            }
        }
    }

    private void ResizeSwapChain()
    {
        if (_swapChain == null) return;
        lock (_gpu.DeviceLock)
        {
            foreach (var rtv in _rtvCache.Values) rtv.Dispose();
            _rtvCache.Clear();
            _swapChain.ResizeBuffers(2, Math.Max(16, Width), Math.Max(16, Height), Format.B8G8R8A8_UNorm, SwapChainFlags.None);
        }
    }

    private bool ShouldReduceMotion() => _configMgr.Current.Accessibility.MotionMode switch
    {
        ReducedMotionMode.AlwaysReduce => true,
        ReducedMotionMode.AlwaysFull => false,
        _ => Win32Interop.IsReducedMotionEnabledByWindows()
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _vsyncDisposed = true;
            SetHighResTimerEnabled(false);
            _vsyncWake.Set();
            _vsyncWake.Dispose();
            lock (_gpu.DeviceLock)
            {
                foreach (var item in _active)
                {
                    try { item.OnComplete?.Invoke(); } catch { }
                    item.Dispose();
                }
                _active.Clear();
                foreach (var rtv in _rtvCache.Values) rtv.Dispose();
                _rtvCache.Clear();
                _dcompVisual?.Dispose();
                _dcompTarget?.Dispose();
                _swapChain?.Dispose();
            }
        }
        base.Dispose(disposing);
    }
}
