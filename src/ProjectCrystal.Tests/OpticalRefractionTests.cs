using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Rendering.Core;
using Xunit;

namespace ProjectCrystal.Tests;

public sealed class OpticalRefractionTests
{
    private static byte[] MakeHighContrastPattern(int w, int h, int textShiftX)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(255, 20, 30, 55));
            using var pen = new Pen(Color.White, 3f);
            for (int x = (textShiftX % 40); x < w; x += 40)
                g.DrawLine(pen, x, 0, x, h);
            using var font = new Font("Segoe UI", 24f, FontStyle.Bold);
            using var brush = new SolidBrush(Color.Cyan);
            g.DrawString("OPTICAL REFRACTION TEST LINE", font, brush, 60 + textShiftX, 88);
        }
        var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] outBytes = new byte[w * h * 4];
        Marshal.Copy(bd.Scan0, outBytes, 0, outBytes.Length);
        bmp.UnlockBits(bd);
        return outBytes;
    }

    private static double MeanAbsDiff(byte[] a, byte[] b, int w, int h, Rectangle region)
    {
        double sum = 0;
        long count = 0;
        for (int y = region.Top; y < region.Bottom; y++)
        {
            for (int x = region.Left; x < region.Right; x++)
            {
                int idx = (y * w + x) * 4;
                sum += Math.Abs(a[idx] - b[idx]) + Math.Abs(a[idx + 1] - b[idx + 1]) + Math.Abs(a[idx + 2] - b[idx + 2]);
                count += 3;
            }
        }
        return count == 0 ? 0 : sum / count;
    }

    [Fact]
    public void LiquidGlassShader_RefractsDisplacesAndUpdatesDynamicallyOverMovingText()
    {
        using var gpu = new GpuDeviceContext();
        using var surface = new LiquidGlassSurface(gpu, 0, 600, 220);
        var shape = new[] { new GlassShapeItem { X = 40, Y = 30, Width = 520, Height = 160, CornerRadius = 30, SquirclePower = 3.2f } };

        var cfgRefract = ConfigManager.CreateDefaults();
        cfgRefract.Glass.CaptureBackend = CaptureBackendMode.WallpaperComposited;
        cfgRefract.Glass.BlurRadius = 0f; // Pure optical refraction without blur!
        cfgRefract.Glass.RefractionIntensity = 1.4f;
        cfgRefract.Glass.DistortionStrength = 1.25f;
        cfgRefract.Glass.Magnification = 1.12f;

        var cfgFlat = cfgRefract.Clone();
        cfgFlat.Glass.RefractionIntensity = 0f;
        cfgFlat.Glass.DistortionStrength = 0f;
        cfgFlat.Glass.Magnification = 1.0f;
        cfgFlat.Glass.ChromaticAberration = 0f;

        byte[] bgFrame1 = MakeHighContrastPattern(600, 220, textShiftX: 0);
        gpu.UpdateFallbackBackdrop(bgFrame1, 600, 220);

        surface.RenderFrame(null, cfgFlat, new Point(0, 0), new PointF(300, 110), shape, 0f, true, null);
        byte[] flatOutput = surface.CaptureOffscreenBgra();

        surface.RenderFrame(null, cfgRefract, new Point(0, 0), new PointF(300, 110), shape, 0f, true, null);
        byte[] refractOutput1 = surface.CaptureOffscreenBgra();

        // 1. Proves refraction+magnification differs significantly from flat transparent glass (NOT plain transparency/blur)
        double refractVsFlat = MeanAbsDiff(refractOutput1, flatOutput, 600, 220, new Rectangle(46, 36, 508, 148));
        Assert.True(refractVsFlat > 6.0, $"Expected clear refractive pixel displacement vs flat glass, got MeanAbsDiff={refractVsFlat:F2}");

        // 2. Move underlying text dynamically and verify refracted output updates
        byte[] bgFrame2 = MakeHighContrastPattern(600, 220, textShiftX: 22);
        gpu.UpdateFallbackBackdrop(bgFrame2, 600, 220);
        surface.RenderFrame(null, cfgRefract, new Point(0, 0), new PointF(300, 110), shape, 0.25f, true, null);
        byte[] refractOutput2 = surface.CaptureOffscreenBgra();

        double frameDelta = MeanAbsDiff(refractOutput1, refractOutput2, 600, 220, new Rectangle(46, 36, 508, 148));
        Assert.True(frameDelta > 5.0, $"Expected dynamic refraction update when underlying text moves, got MeanAbsDiff={frameDelta:F2}");
    }

    [Fact]
    public void LiquidGlassShader_EdgesRemainStaticAcrossTimeAndPointerMotion()
    {
        using var gpu = new GpuDeviceContext();
        using var surface = new LiquidGlassSurface(gpu, 0, 600, 220);
        var shape = new[]
        {
            new GlassShapeItem { X = 40, Y = 30, Width = 520, Height = 160, CornerRadius = 30, SquirclePower = 3.2f, HoverGlow = 0.35f, BevelScale = 1.25f }
        };

        var cfg = ConfigManager.CreateDefaults();
        cfg.Glass.CaptureBackend = CaptureBackendMode.WallpaperComposited;
        cfg.Glass.EdgeLighting = 2.3f;
        cfg.Glass.ReflectionIntensity = 1.5f;

        byte[] bg = MakeHighContrastPattern(600, 220, textShiftX: 0);
        gpu.UpdateFallbackBackdrop(bg, 600, 220);

        surface.RenderFrame(null, cfg, new Point(0, 0), new PointF(48, 110), shape, 0.0f, true, null);
        byte[] frameA = surface.CaptureOffscreenBgra();

        surface.RenderFrame(null, cfg, new Point(0, 0), new PointF(548, 110), shape, 3.85f, true, null);
        byte[] frameB = surface.CaptureOffscreenBgra();

        double edgeDelta = MeanAbsDiff(frameA, frameB, 600, 220, new Rectangle(32, 22, 536, 176));
        Assert.Equal(0.0, edgeDelta, precision: 4);
    }

    [Fact]
    public void GenieShader_CompilesAndBindsCleanly_OnGpuDevice()
    {
        using var gpu = new GpuDeviceContext();
        Assert.NotNull(gpu.GenieVertexShader);
        Assert.NotNull(gpu.GeniePixelShader);
        Assert.NotNull(gpu.GenieConstantBuffer);
        Assert.NotNull(gpu.PremultipliedBlendState);
        Assert.NotNull(gpu.AnisoClampSampler);

        byte[] dummy = new byte[256 * 256 * 4];
        Array.Fill(dummy, (byte)200);
        var snap = new ProjectCrystal.Native.Capture.WindowSnapshot(0, dummy, 256, 256, new Rectangle(200, 100, 256, 256), DateTime.UtcNow);
        byte[] rendered = ProjectCrystal.Rendering.UI.GenieOverlayWindow.RenderOffscreenSampleBgra(
            gpu, 800, 600, snap, new Rectangle(370, 520, 50, 50), ProjectCrystal.Core.Configuration.DockPosition.Bottom, 0.45f);
        Assert.Equal(800 * 600 * 4, rendered.Length);
    }

    [Fact]
    public void GenieOverlayWindow_PlayAndTickCollapse_CompletesCleanlyOnLiveSwapChain()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalGenie_" + Guid.NewGuid().ToString("N"));
            try
            {
                System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
                using var gpu = new GpuDeviceContext();
                var cfgMgr = new ConfigManager(tempDir);
                cfgMgr.Update(c => c.Accessibility.MotionMode = ReducedMotionMode.AlwaysFull, false);

                using var overlay = new ProjectCrystal.Rendering.UI.GenieOverlayWindow(gpu, cfgMgr);
                byte[] dummy = new byte[320 * 240 * 4];
                Array.Fill(dummy, (byte)180);
                var snap = new ProjectCrystal.Native.Capture.WindowSnapshot(0, dummy, 320, 240, new Rectangle(200, 120, 320, 240), DateTime.UtcNow);

                bool completed = false;
                int providerCalls = 0;
                overlay.PlayGenieCollapse(
                    snap,
                    new Rectangle(920, 1009, 50, 50),
                    DockPosition.Bottom,
                    liveTargetRectProvider: () => { providerCalls++; return new Rectangle(920, 1009, 50, 50); },
                    dockPosProvider: () => DockPosition.Bottom,
                    onComplete: () => completed = true);

                Assert.True(overlay.HasActiveAnimations);
                for (int i = 0; i < 60 && overlay.HasActiveAnimations; i++)
                {
                    Thread.Sleep(16);
                    overlay.TickAndRenderIfNeeded(commitDComp: true);
                }

                Assert.False(overlay.HasActiveAnimations);
                Assert.True(completed, "Expected Genie completion callback to run.");
                Assert.True(providerCalls >= 2, $"Expected live target provider queried per frame, got {providerCalls}");
            }
            catch (Exception ex) { threadEx = ex; }
            finally { try { Directory.Delete(tempDir, true); } catch { } }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        Assert.Null(threadEx);
    }

    [Fact]
    public void GenieOverlayWindow_PlayAndTickEmerge_HoldsHandoffFrameBeforeCompletingCleanup()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalGenieEmerge_" + Guid.NewGuid().ToString("N"));
            try
            {
                System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
                using var gpu = new GpuDeviceContext();
                var cfgMgr = new ConfigManager(tempDir);
                cfgMgr.Update(c => c.Accessibility.MotionMode = ReducedMotionMode.AlwaysFull, false);

                using var overlay = new ProjectCrystal.Rendering.UI.GenieOverlayWindow(gpu, cfgMgr);
                byte[] dummy = new byte[320 * 240 * 4];
                Array.Fill(dummy, (byte)190);
                var snap = new ProjectCrystal.Native.Capture.WindowSnapshot(0, dummy, 320, 240, new Rectangle(200, 120, 320, 240), DateTime.UtcNow);

                bool completed = false;
                bool activeDuringCallback = false;
                overlay.PlayGenieEmerge(
                    snap,
                    new Rectangle(920, 1009, 50, 50),
                    DockPosition.Bottom,
                    onComplete: () =>
                    {
                        completed = true;
                        activeDuringCallback = overlay.HasActiveAnimations;
                    });

                Assert.True(overlay.HasActiveAnimations);
                for (int i = 0; i < 120 && overlay.HasActiveAnimations; i++)
                {
                    Thread.Sleep(16);
                    overlay.TickAndRenderIfNeeded(commitDComp: true);
                }

                Assert.True(completed, "Expected GenieEmerge completion callback to run.");
                Assert.True(activeDuringCallback, "Expected Emerge final frame held active during handoff callback.");
                Assert.False(overlay.HasActiveAnimations);
            }
            catch (Exception ex) { threadEx = ex; }
            finally { try { Directory.Delete(tempDir, true); } catch { } }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        Assert.Null(threadEx);
    }

    [Fact]
    public void Win32Interop_TryHideAndRestoreVisibility_PreservesExStyleOnWindow()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            try
            {
                using var form = new System.Windows.Forms.Form
                {
                    Width = 300,
                    Height = 200,
                    ShowInTaskbar = false,
                    StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                    Location = new Point(-3200, -3200)
                };
                form.Show();
                int originalEx = ProjectCrystal.Native.Interop.Win32Interop.GetWindowLong(
                    form.Handle,
                    ProjectCrystal.Native.Interop.Win32Interop.GWL_EXSTYLE);

                Assert.True(ProjectCrystal.Native.Interop.Win32Interop.TryHideWindowVisually(
                    form.Handle, out int prevEx, out bool usedCloak));
                Assert.True(usedCloak);
                Assert.Equal(originalEx, prevEx);

                ProjectCrystal.Native.Interop.Win32Interop.RestoreWindowVisibility(form.Handle, prevEx, usedCloak);
                int restoredEx = ProjectCrystal.Native.Interop.Win32Interop.GetWindowLong(
                    form.Handle,
                    ProjectCrystal.Native.Interop.Win32Interop.GWL_EXSTYLE);
                Assert.Equal(originalEx, restoredEx);
            }
            catch (Exception ex) { threadEx = ex; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        Assert.Null(threadEx);
    }

    [Fact]
    public void WgcCapture_ZeroCopyGpuSnapshot_DrivesGenieCollapseWithoutCpuReadback()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalZeroCopy_" + Guid.NewGuid().ToString("N"));
            try
            {
                System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
                using var gpu = new GpuDeviceContext();
                using var capture = new ProjectCrystal.Native.Capture.WgcDesktopCaptureService(gpu.D3DDevice, gpu.D3DContext, 0, gpu.DeviceLock);

                byte[] desktop = new byte[1280 * 720 * 4];
                Array.Fill(desktop, (byte)145);
                capture.UploadStaticBgraBackdrop(desktop, 1280, 720);

                using var gpuTex = capture.CaptureRegionGpuTexture(new Rectangle(120, 80, 480, 320), mipLevels: 4);
                Assert.NotNull(gpuTex);
                Assert.Equal(480, (int)gpuTex!.Description.Width);
                Assert.Equal(320, (int)gpuTex.Description.Height);
                Assert.Equal(4, (int)gpuTex.Description.MipLevels);

                var cfgMgr = new ConfigManager(tempDir);
                cfgMgr.Update(c => c.Accessibility.MotionMode = ReducedMotionMode.AlwaysFull, false);
                using var overlay = new ProjectCrystal.Rendering.UI.GenieOverlayWindow(gpu, cfgMgr);
                var snap = new ProjectCrystal.Native.Capture.WindowSnapshot(
                    0, Array.Empty<byte>(), 480, 320, new Rectangle(120, 80, 480, 320), DateTime.UtcNow, gpuTex);

                bool completed = false;
                overlay.PlayGenieCollapse(snap, new Rectangle(600, 1009, 50, 50), DockPosition.Bottom, onComplete: () => completed = true);
                for (int i = 0; i < 80 && overlay.HasActiveAnimations; i++)
                {
                    Thread.Sleep(16);
                    overlay.TickAndRenderIfNeeded(commitDComp: true);
                }
                Assert.True(completed);
                Assert.False(overlay.HasActiveAnimations);
            }
            catch (Exception ex) { threadEx = ex; }
            finally { try { Directory.Delete(tempDir, true); } catch { } }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        Assert.Null(threadEx);
    }

    [Fact]
    public void GenieOverlayWindow_PreWarm_InitializesSwapChainWithoutStartingAnimations()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalPreWarm_" + Guid.NewGuid().ToString("N"));
            try
            {
                System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
                using var gpu = new GpuDeviceContext();
                var cfgMgr = new ConfigManager(tempDir);
                using var overlay = new ProjectCrystal.Rendering.UI.GenieOverlayWindow(gpu, cfgMgr);
                overlay.PreWarm();
                Assert.True(overlay.IsHandleCreated);
                Assert.False(overlay.HasActiveAnimations);
            }
            catch (Exception ex) { threadEx = ex; }
            finally { try { Directory.Delete(tempDir, true); } catch { } }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        Assert.Null(threadEx);
    }

    [Fact]
    public void GenieOverlayWindow_IsAnimatingHwnd_TracksDirectionAndWgcFreshPostPauseFlag()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalFreshPause_" + Guid.NewGuid().ToString("N"));
            try
            {
                System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
                using var gpu = new GpuDeviceContext();
                var cfgMgr = new ConfigManager(tempDir);
                cfgMgr.Update(c => c.Accessibility.MotionMode = ReducedMotionMode.AlwaysFull, false);

                using var capture = new ProjectCrystal.Native.Capture.WgcDesktopCaptureService(gpu.D3DDevice, gpu.D3DContext, 0, gpu.DeviceLock);
                byte[] desktop = new byte[640 * 360 * 4];
                Array.Fill(desktop, (byte)160);
                capture.UploadStaticBgraBackdrop(desktop, 640, 360);

                capture.PausedForHeavyTransition = true;
                capture.PausedForHeavyTransition = false;
                Assert.False(capture.HasFreshPostPauseFrame);

                using var overlay = new ProjectCrystal.Rendering.UI.GenieOverlayWindow(gpu, cfgMgr);
                overlay.PreWarm();
                var snap = new ProjectCrystal.Native.Capture.WindowSnapshot(0x1234, desktop, 640, 360, new Rectangle(100, 100, 640, 360), DateTime.UtcNow);
                overlay.PlayGenieCollapse(snap, new Rectangle(300, 1009, 50, 50), DockPosition.Bottom);

                Assert.True(overlay.IsAnimatingHwnd(0x1234, out bool isEmerge));
                Assert.False(isEmerge);

                for (int i = 0; i < 80 && overlay.HasActiveAnimations; i++)
                {
                    Thread.Sleep(16);
                    overlay.TickAndRenderIfNeeded(commitDComp: true);
                }
                Assert.False(overlay.IsAnimatingHwnd(0x1234, out _));
                Assert.False(overlay.Visible);
            }
            catch (Exception ex) { threadEx = ex; }
            finally { try { Directory.Delete(tempDir, true); } catch { } }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        Assert.Null(threadEx);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LiquidGlassShader_RemainsVisibleFrostedCrystalOverPureBlackBackdrop(bool darkAppearance)
    {
        using var gpu = new GpuDeviceContext();
        using var surface = new LiquidGlassSurface(gpu, 0, 480, 180);
        var shape = new[] { new GlassShapeItem { X = 32, Y = 24, Width = 416, Height = 132, CornerRadius = 26, SquirclePower = 3.2f } };

        var cfg = ConfigManager.CreateDefaults();
        cfg.Glass.CaptureBackend = CaptureBackendMode.WallpaperComposited;

        // Upload a worst-case literal (0,0,0,255) pure-black desktop backdrop
        byte[] pureBlack = new byte[480 * 180 * 4];
        for (int i = 3; i < pureBlack.Length; i += 4)
            pureBlack[i] = 255;
        gpu.UpdateFallbackBackdrop(pureBlack, 480, 180);

        surface.RenderFrame(null, cfg, new Point(0, 0), new PointF(240, 90), shape, 0f, darkAppearance, null);
        byte[] output = surface.CaptureOffscreenBgra();

        // Interior pixels must render as frosted slate crystal rather than collapsing into pitch black (0,0,0)
        double sumRgb = 0;
        int minAlpha = 255;
        long count = 0;
        for (int y = 50; y < 130; y++)
        {
            for (int x = 80; x < 400; x++)
            {
                int idx = (y * 480 + x) * 4;
                sumRgb += (output[idx] + output[idx + 1] + output[idx + 2]) / 3.0;
                minAlpha = Math.Min(minAlpha, output[idx + 3]);
                count++;
            }
        }
        double meanChannel = sumRgb / Math.Max(1, count);
        Assert.True(meanChannel >= 18.0, $"Expected visible frosted crystal contrast over pure black (dark={darkAppearance}), got mean={meanChannel:F2}");
        Assert.True(minAlpha >= 245, $"Expected solid premultiplied card alpha inside crystal interior, got minAlpha={minAlpha}");
    }
}
