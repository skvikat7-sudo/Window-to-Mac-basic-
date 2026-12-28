using System.Drawing;
using System.Runtime.InteropServices;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Native.Interop;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace ProjectCrystal.Native.Capture;

[ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IGraphicsCaptureItemInterop
{
    nint CreateForWindow(nint window, [In] ref Guid iid);
    nint CreateForMonitor(nint monitor, [In] ref Guid iid);
}

[ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDirect3DDxgiInterfaceAccess
{
    nint GetInterface([In] ref Guid iid);
}

public sealed class WgcDesktopCaptureService : IDesktopBackdropSource
{
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly nint _hMonitor;
    private readonly object _deviceLock;
    private readonly object _sessionLock = new();
    private ID3D11Texture2D? _sharedTex;
    private ID3D11ShaderResourceView? _sharedSrv;
    private ID3D11Texture2D? _probeStagingTex;
    private IDirect3DDevice? _winrtDevice;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private long _frameSequence;
    private int _width;
    private int _height;
    private bool _disposed;
    private volatile bool _hasValidNonBlackFrame;
    private bool _loggedBlankFrameSkip;
    private DateTime _lastAcceptedFrameUtc = DateTime.MinValue;
    private DateTime _lastFrameCopiedUtc = DateTime.MinValue;
    private DateTime _lastBlankCheckUtc = DateTime.MinValue;
    private DateTime _resumedFromPauseUtc = DateTime.MinValue;
    private Windows.Graphics.SizeInt32 _itemSize;
    private volatile bool _pausedForHeavyTransition;
    private volatile bool _missedFrameWhilePaused;
    private volatile bool _idleCapturePaused;
    private volatile bool _missedFrameWhileIdle;
    private int _minIntervalMs = 16;

    public object SyncRoot { get; } = new();
    public bool PausedForHeavyTransition
    {
        get => _pausedForHeavyTransition;
        set
        {
            if (_pausedForHeavyTransition == value) return;
            _pausedForHeavyTransition = value;
            if (!value)
            {
                _resumedFromPauseUtc = DateTime.UtcNow;
                if (_missedFrameWhilePaused)
                {
                    _missedFrameWhilePaused = false;
                    RequestRefreshIfStale(0);
                }
            }
        }
    }
    public bool HasFreshPostPauseFrame => _hasValidNonBlackFrame && _lastAcceptedFrameUtc > _resumedFromPauseUtc;
    public bool IsIdleCapturePaused => _idleCapturePaused;
    public bool IsLiveCaptureActive { get; private set; }
    public bool HasValidCaptureFrame => _hasValidNonBlackFrame;
    public long FrameSequence => Interlocked.Read(ref _frameSequence);
    public int TextureWidth => _width;
    public int TextureHeight => _height;
    public string BackendStatusText { get; private set; } = "Desktop transparency";
    public ID3D11ShaderResourceView? BackdropSrv => _sharedSrv;
    public ID3D11Texture2D? BackdropTexture => _sharedTex;

    public event Action? FrameUpdated;

    public WgcDesktopCaptureService(ID3D11Device device, ID3D11DeviceContext context, nint hMonitor, object? deviceLock = null)
    {
        _device = device;
        _context = context;
        _hMonitor = hMonitor;
        _deviceLock = deviceLock ?? new object();
    }

    public void SetMaxCaptureFps(int fps)
    {
        fps = Math.Clamp(fps, 10, 144);
        _minIntervalMs = Math.Max(6, 1000 / fps);
    }

    public async Task<bool> StartAsync()
    {
        if (_disposed) return false;
        try
        {
            if (!GraphicsCaptureSession.IsSupported())
            {
                BackendStatusText = "WGC unsupported on OS; using desktop transparency";
                CrystalLogger.Warn("Capture", BackendStatusText);
                return false;
            }

            try
            {
                await GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless);
            }
            catch (Exception ex)
            {
                CrystalLogger.Warn("Capture", $"Borderless capture access request note: {ex.Message}");
            }

            if (_disposed) return false;
            using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
            uint hr = Win32Interop.CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out nint pWinrtDev);
            if (hr != 0 || pWinrtDev == 0)
            {
                BackendStatusText = $"Failed creating WinRT D3D11 device (hr=0x{hr:X})";
                return false;
            }

            _winrtDevice = MarshalInspectable<IDirect3DDevice>.FromAbi(pWinrtDev);
            Marshal.Release(pWinrtDev);

            var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
            Guid itemGuid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            nint itemPtr = interop.CreateForMonitor(_hMonitor, ref itemGuid);
            var item = MarshalInspectable<GraphicsCaptureItem>.FromAbi(itemPtr);
            Marshal.Release(itemPtr);

            _itemSize = item.Size;
            _width = _itemSize.Width;
            _height = _itemSize.Height;

            lock (_sessionLock)
            {
                _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                    _winrtDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    2,
                    _itemSize);
                if (!_idleCapturePaused)
                    _framePool.FrameArrived += OnFrameArrived;

                _session = _framePool.CreateCaptureSession(item);
                _session.IsCursorCaptureEnabled = false;
                try
                {
                    _session.IsBorderRequired = false;
                }
                catch (Exception ex)
                {
                    CrystalLogger.Warn("Capture", $"Could not disable WGC capture border: {ex.Message}");
                }

                _session.StartCapture();
            }
            IsLiveCaptureActive = true;
            BackendStatusText = $"Windows.Graphics.Capture Active ({_width}x{_height}, Borderless)";
            CrystalLogger.Info("Capture", BackendStatusText);
            return true;
        }
        catch (Exception ex)
        {
            BackendStatusText = $"WGC init failed ({ex.Message}); fallback active";
            CrystalLogger.Error("Capture", "WGC start failed", ex);
            IsLiveCaptureActive = false;
            return false;
        }
    }

    public void SetIdleCapturePaused(bool paused)
    {
        if (_disposed || _idleCapturePaused == paused) return;

        Direct3D11CaptureFrame? drained = null;
        lock (_sessionLock)
        {
            if (_idleCapturePaused == paused) return;
            _idleCapturePaused = paused;
            if (_framePool == null) return;

            if (paused)
            {
                _framePool.FrameArrived -= OnFrameArrived;
            }
            else
            {
                _framePool.FrameArrived -= OnFrameArrived;
                _framePool.FrameArrived += OnFrameArrived;
                drained = DrainLatestFrame(_framePool);
                if (drained == null)
                    _missedFrameWhileIdle = true;
            }
        }

        if (drained != null)
        {
            Task.Run(() =>
            {
                using (drained)
                    ProcessFrame(drained);
            });
        }
        else if (!paused && _missedFrameWhileIdle)
        {
            _missedFrameWhileIdle = false;
            if (!_hasValidNonBlackFrame)
                RequestRefreshIfStale(0);
        }
    }

    public void RequestRefreshIfStale(int maxAgeMs = 120)
    {
        Direct3D11CaptureFrame? drained = null;
        lock (_sessionLock)
        {
            if (_disposed || !IsLiveCaptureActive || _framePool == null || _winrtDevice == null || _itemSize.Width <= 0)
                return;

            double ageMs = (DateTime.UtcNow - _lastFrameCopiedUtc).TotalMilliseconds;
            if (maxAgeMs > 0 && ageMs < maxAgeMs)
                return;

            // Drain any already-pending frame first without tearing down the WGC capture pool.
            drained = DrainLatestFrame(_framePool);
            if (drained == null && (_hasValidNonBlackFrame && ageMs < 4000.0))
                return;

            if (drained == null)
            {
                try
                {
                    _framePool.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _itemSize);
                }
                catch (Exception ex)
                {
                    CrystalLogger.Debug("Capture", $"FramePool recreate skipped: {ex.Message}");
                }
            }
        }

        if (drained != null)
        {
            Task.Run(() =>
            {
                using (drained)
                    ProcessFrame(drained);
            });
        }
    }

    public void Stop()
    {
        IsLiveCaptureActive = false;
        BackendStatusText = "Desktop transparency";
        lock (_sessionLock)
        {
            try
            {
                if (_framePool != null) _framePool.FrameArrived -= OnFrameArrived;
                _session?.Dispose();
                _framePool?.Dispose();
                _session = null;
                _framePool = null;
            }
            catch { }
        }
        lock (_deviceLock)
        {
            _hasValidNonBlackFrame = false;
            _winrtDevice?.Dispose();
            _winrtDevice = null;
        }
    }

    private static Direct3D11CaptureFrame? DrainLatestFrame(Direct3D11CaptureFramePool sender)
    {
        Direct3D11CaptureFrame? latest = null;
        try
        {
            while (sender.TryGetNextFrame() is { } next)
            {
                latest?.Dispose();
                latest = next;
            }
        }
        catch
        {
            latest?.Dispose();
            return null;
        }
        return latest;
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (_disposed) return;

        // Drain queued frames so rapid window transitions never leave us copying an older transition frame
        using var frame = DrainLatestFrame(sender);
        if (frame == null) return;

        if (_idleCapturePaused)
        {
            _missedFrameWhileIdle = true;
            return;
        }

        if (PausedForHeavyTransition)
        {
            _missedFrameWhilePaused = true;
            return;
        }

        ProcessFrame(frame);
    }

    private void ProcessFrame(Direct3D11CaptureFrame frame)
    {
        var now = DateTime.UtcNow;
        // Skip WGC COM access + D3D11 CopyResource when within capture frame budget,
        // except immediately after heavy transition pause so the fresh desktop lands right away.
        if (_hasValidNonBlackFrame &&
            _lastAcceptedFrameUtc > _resumedFromPauseUtc &&
            (now - _lastAcceptedFrameUtc).TotalMilliseconds < _minIntervalMs)
        {
            return;
        }

        try
        {
            var access = frame.Surface.As<IDirect3DDxgiInterfaceAccess>();
            Guid texGuid = typeof(ID3D11Texture2D).GUID;
            nint texPtr = access.GetInterface(ref texGuid);
            if (texPtr == 0) return;

            using var srcTex = new ID3D11Texture2D(texPtr);
            var srcDesc = srcTex.Description;

            lock (_deviceLock)
            {
                if (!_hasValidNonBlackFrame)
                {
                    if (IsFrameBlankBlack(srcTex, (int)srcDesc.Width, (int)srcDesc.Height, checkAlphaOnlyZero: false))
                    {
                        if (!_loggedBlankFrameSkip)
                        {
                            _loggedBlankFrameSkip = true;
                            CrystalLogger.Debug("Capture", "Skipped blank all-zero WGC frame to prevent black glass artifact.");
                        }
                        return;
                    }
                    _loggedBlankFrameSkip = false;
                    _lastBlankCheckUtc = now;
                }

                lock (SyncRoot)
                {
                    bool needRecreate = _sharedTex == null || _sharedSrv == null || _width != (int)srcDesc.Width || _height != (int)srcDesc.Height;
                    if (needRecreate)
                    {
                        _sharedSrv?.Dispose();
                        _sharedSrv = null;
                        _sharedTex?.Dispose();
                        _width = (int)srcDesc.Width;
                        _height = (int)srcDesc.Height;

                        var desc = new Texture2DDescription
                        {
                            Width = srcDesc.Width,
                            Height = srcDesc.Height,
                            MipLevels = 1,
                            ArraySize = 1,
                            Format = Format.B8G8R8A8_UNorm,
                            SampleDescription = new SampleDescription(1, 0),
                            Usage = ResourceUsage.Default,
                            BindFlags = BindFlags.ShaderResource,
                            CPUAccessFlags = CpuAccessFlags.None
                        };
                        _sharedTex = _device.CreateTexture2D(desc);
                    }

                    _context.CopyResource(_sharedTex!, srcTex);
                    _sharedSrv ??= _device.CreateShaderResourceView(_sharedTex!);
                    _hasValidNonBlackFrame = true;
                    _lastFrameCopiedUtc = now;
                    Interlocked.Increment(ref _frameSequence);
                }
            }

            _lastAcceptedFrameUtc = now;
            FrameUpdated?.Invoke();
        }
        catch (Exception ex)
        {
            CrystalLogger.Debug("Capture", $"Frame copy skipped: {ex.Message}");
        }
    }

    private unsafe bool IsFrameBlankBlack(ID3D11Texture2D srcTex, int w, int h, bool checkAlphaOnlyZero = false)
    {
        if (w < 16 || h < 16) return true;
        const int probeCount = 16;
        if (_probeStagingTex != null && _probeStagingTex.Description.Width != probeCount)
        {
            _probeStagingTex.Dispose();
            _probeStagingTex = null;
        }
        _probeStagingTex ??= _device.CreateTexture2D(new Texture2DDescription
        {
            Width = probeCount,
            Height = 1,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read
        });

        int idx = 0;
        for (int row = 1; row <= 7; row += 2)
        {
            int py = (h * row) / 8;
            for (int col = 1; col <= 7; col += 2)
            {
                int px = (w * col) / 8;
                var box = new Vortice.Mathematics.Box(px, py, 0, px + 1, py + 1, 1);
                _context.CopySubresourceRegion(_probeStagingTex, 0, idx++, 0, 0, srcTex, 0, box);
            }
        }

        var map = _context.Map(_probeStagingTex, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte* p = (byte*)map.DataPointer;
            for (int i = 0; i < probeCount; i++)
            {
                byte b = p[i * 4];
                byte g = p[i * 4 + 1];
                byte r = p[i * 4 + 2];
                byte a = p[i * 4 + 3];
                if (checkAlphaOnlyZero)
                {
                    if (b > 0 || g > 0 || r > 0 || a > 0)
                        return false;
                }
                else if (b > 0 || g > 0 || r > 0)
                {
                    return false;
                }
            }
            return true;
        }
        finally
        {
            _context.Unmap(_probeStagingTex, 0);
        }
    }

    private bool TryClampRegion(Rectangle screenRegion, out int x, out int y, out int w, out int h)
    {
        x = Math.Clamp(screenRegion.Left, 0, Math.Max(0, _width - 1));
        y = Math.Clamp(screenRegion.Top, 0, Math.Max(0, _height - 1));
        int right = Math.Clamp(screenRegion.Right, x + 1, _width);
        int bottom = Math.Clamp(screenRegion.Bottom, y + 1, _height);
        w = right - x;
        h = bottom - y;
        return !_disposed && _sharedTex != null && _width >= 16 && _height >= 16 && w >= 16 && h >= 16;
    }

    public ID3D11Texture2D? CaptureRegionGpuTexture(Rectangle screenRegion, int mipLevels = 4)
    {
        if (!TryClampRegion(screenRegion, out int x, out int y, out int w, out int h))
            return null;

        int safeMips = Math.Clamp(mipLevels, 1, 4);
        lock (_deviceLock)
        lock (SyncRoot)
        {
            if (_sharedTex == null) return null;
            var gpuTex = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = w,
                Height = h,
                MipLevels = safeMips,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = safeMips > 1 ? (BindFlags.ShaderResource | BindFlags.RenderTarget) : BindFlags.ShaderResource,
                MiscFlags = safeMips > 1 ? ResourceOptionFlags.GenerateMips : ResourceOptionFlags.None
            });

            var box = new Vortice.Mathematics.Box(x, y, 0, x + w, y + h, 1);
            _context.CopySubresourceRegion(gpuTex, 0, 0, 0, 0, _sharedTex, 0, box);
            if (safeMips > 1)
            {
                using var srv = _device.CreateShaderResourceView(gpuTex);
                _context.GenerateMips(srv);
            }
            return gpuTex;
        }
    }

    public byte[]? CaptureRegionBgra(Rectangle screenRegion)
    {
        if (!TryClampRegion(screenRegion, out int x, out int y, out int w, out int h))
            return null;

        lock (_deviceLock)
        lock (SyncRoot)
        {
            if (_sharedTex == null) return null;
            using var staging = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = w,
                Height = h,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read
            });

            var box = new Vortice.Mathematics.Box(x, y, 0, x + w, y + h, 1);
            _context.CopySubresourceRegion(staging, 0, 0, 0, 0, _sharedTex, 0, box);

            var map = _context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                byte[] pixels = new byte[w * h * 4];
                unsafe
                {
                    byte* src = (byte*)map.DataPointer;
                    for (int row = 0; row < h; row++)
                        Marshal.Copy((nint)(src + row * map.RowPitch), pixels, row * w * 4, w * 4);
                }
                for (int i = 3; i < pixels.Length; i += 4)
                    pixels[i] = 255;
                return pixels;
            }
            finally
            {
                _context.Unmap(staging, 0);
            }
        }
    }

    public void UploadStaticBgraBackdrop(byte[] bgraPixels, int width, int height)
    {
        lock (_deviceLock)
        lock (SyncRoot)
        {
            _sharedSrv?.Dispose();
            _sharedTex?.Dispose();
            _width = width;
            _height = height;

            var desc = new Texture2DDescription
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource
            };
            unsafe
            {
                fixed (byte* ptr = bgraPixels)
                {
                    var sub = new SubresourceData((nint)ptr, width * 4);
                    _sharedTex = _device.CreateTexture2D(desc, sub);
                }
            }
            _sharedSrv = _device.CreateShaderResourceView(_sharedTex);
            _hasValidNonBlackFrame = true;
            Interlocked.Increment(ref _frameSequence);
        }
        FrameUpdated?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        lock (_deviceLock)
        lock (SyncRoot)
        {
            _probeStagingTex?.Dispose();
            _probeStagingTex = null;
            _sharedSrv?.Dispose();
            _sharedTex?.Dispose();
            _sharedSrv = null;
            _sharedTex = null;
        }
        _winrtDevice?.Dispose();
    }
}
