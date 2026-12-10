using System.Drawing;
using System.Windows.Forms;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Core.Models;
using ProjectCrystal.Native.Apps;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Native.Interop;
using ProjectCrystal.Native.System;
using ProjectCrystal.Native.WindowManagement;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Shell;
using ProjectCrystal.Shell.Surfaces;
using Xunit;

namespace ProjectCrystal.Tests;

public sealed class DockAndGlassRegressionTests
{
    [Theory]
    [InlineData(CaptureBackendMode.WallpaperComposited)]
    [InlineData(CaptureBackendMode.LiveDesktopWgc)]
    public void DesktopTransparency_PreservesAppPixelsWithoutAUsableCapture(CaptureBackendMode mode)
    {
        using var gpu = new GpuDeviceContext();
        using var layer = new LiquidGlassSurface(gpu, 0, 128, 64, transparentBackground: true);
        using var capture = new WgcDesktopCaptureService(gpu.D3DDevice, gpu.D3DContext, 0, gpu.DeviceLock);
        var cfg = ConfigManager.CreateDefaults();
        cfg.Glass.CaptureBackend = mode;
        cfg.Glass.Transparency = 0.95f;
        cfg.Glass.TintOpacity = 0.05f;
        var shape = new[] { new GlassShapeItem { X = 12, Y = 8, Width = 104, Height = 48, CornerRadius = 8 } };
        byte[] Render(byte blue, byte red)
        {
            gpu.UpdateFallbackBackdrop(new byte[] { blue, 0, red, 255 }, 1, 1);
            layer.RenderFrame(capture, cfg, Point.Empty, PointF.Empty, shape, 0, true, null);
            return layer.CaptureOffscreenBgra();
        }

        var pixels = Render(0, 255);
        Assert.Equal(pixels, Render(255, 0));
        int center = (32 * 128 + 64) * 4;
        int alpha = pixels[center + 3];
        Assert.InRange(alpha, 1, 64);
        for (int channel = 0; channel < 3; channel++)
            Assert.InRange((int)pixels[center + channel], 0, alpha);
        cfg.Glass.Transparency = 0.25f;
        Assert.True(Render(0, 255)[center + 3] > alpha + 100);
    }

    [Fact]
    public void ConfigManager_MigratesV2ConfigToV3_EnablesDockAndResponsiveEdgeTrigger()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalV3Mig_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string v2Json = """
            {
              "SchemaVersion": 2,
              "Glass": { "Preset": "Custom", "TintOpacity": 0, "BlurRadius": 0 },
              "Dock": { "Enabled": false, "Position": "Right", "AutoHide": true, "RevealSensitivityPx": 3, "AutoHideDelayMs": 600 },
              "MenuBar": { "Enabled": true, "AutoHide": true, "RevealSensitivityPx": 3 }
            }
            """;
            File.WriteAllText(Path.Combine(tempDir, "config.json"), v2Json);

            var mgr = new ConfigManager(tempDir);
            Assert.Equal(3, mgr.Current.SchemaVersion);
            Assert.True(mgr.Current.Dock.Enabled);
            Assert.Equal(DockPosition.Bottom, mgr.Current.Dock.Position);
            Assert.True(mgr.Current.Dock.AutoHide);
            Assert.True(mgr.Current.Dock.RevealSensitivityPx >= 8);
            Assert.True(mgr.Current.MenuBar.RevealSensitivityPx >= 6);
            Assert.Equal(GlassMaterialPreset.CrystalClear, mgr.Current.Glass.Preset);
            Assert.True(mgr.Current.Glass.TintOpacity > 0f);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void WgcCapture_SynchronizedWithDeviceLockAndMultiRender_NeverTurnsBlack()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            try
            {
                using var gpu = new GpuDeviceContext();
                var cfg = ConfigManager.CreateDefaults();
                cfg.Glass.CaptureBackend = CaptureBackendMode.LiveDesktopWgc;
                cfg.Appearance.Theme = ThemeAppearance.Dark;

                var hMon = Win32Interop.MonitorFromPoint(new Win32Interop.POINT { X = 10, Y = 10 }, 2);
                using var wgc = new WgcDesktopCaptureService(gpu.D3DDevice, gpu.D3DContext, hMon, gpu.DeviceLock);
                wgc.StartAsync().GetAwaiter().GetResult();

                using var surfA = new LiquidGlassSurface(gpu, 0, 480, 140);
                using var surfB = new LiquidGlassSurface(gpu, 0, 320, 120);
                var shapeA = new[] { new GlassShapeItem { X = 12, Y = 12, Width = 456, Height = 116, CornerRadius = 24, SquirclePower = 3.2f } };
                var shapeB = new[] { new GlassShapeItem { X = 10, Y = 10, Width = 300, Height = 100, CornerRadius = 20, SquirclePower = 3.2f } };

                int blankCenterCount = 0;
                var until = DateTime.UtcNow.AddMilliseconds(900);
                int frame = 0;
                while (DateTime.UtcNow < until)
                {
                    frame++;
                    Application.DoEvents();
                    surfA.RenderFrame(wgc, cfg, new Point(200, 200), new PointF(240, 70), shapeA, frame * 0.01f, true, null);
                    surfB.RenderFrame(wgc, cfg, new Point(600, 300), new PointF(160, 60), shapeB, frame * 0.01f, true, null);
                    var px = surfA.CaptureOffscreenBgra();
                    int center = (70 * 480 + 240) * 4;
                    if (px[center] == 0 && px[center + 1] == 0 && px[center + 2] == 0)
                        blankCenterCount++;
                    Thread.Sleep(8);
                }

                Assert.Equal(0, blankCenterCount);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (threadEx != null) throw new Exception("WGC sync test failed", threadEx);
    }

    [Fact]
    public void DockWindow_AutoHideEdgeReveal_And_EdgeToCapsuleBridge_RevealsCleanly()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                using var gpu = new GpuDeviceContext();
                var tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalDock_" + Guid.NewGuid().ToString("N"));
                var cfgMgr = new ConfigManager(tempDir);
                cfgMgr.Update(c =>
                {
                    c.Dock.Enabled = true;
                    c.Dock.Position = DockPosition.Bottom;
                    c.Dock.AutoHide = true;
                    c.Dock.RevealSensitivityPx = 8;
                    c.Dock.AutoHideDelayMs = 200;
                }, false);

                var apps = new InstalledAppsService();
                var icons = new IconTextureRegistry(apps);
                var winMgr = new WindowManagerService();
                var mon = new Rectangle(0, 0, 1920, 1080);

                using var dock = new DockWindow(
                    gpu, cfgMgr, null, mon, icons, apps, winMgr,
                    () => false,
                    _ => false,
                    (_, __) => { },
                    (_, __) => { },
                    () => { },
                    () => { });

                Assert.False(dock.Visible);

                // Trigger within 8px bottom strip
                dock.PollEdgeTrigger(new Point(960, mon.Bottom - 6));
                for (int i = 0; i < 12; i++)
                {
                    Application.DoEvents();
                    dock.TickAndRenderIfNeeded();
                    Thread.Sleep(15);
                }

                Assert.True(dock.Visible);
                Assert.True(dock.IsHandleCreated);
                Assert.True(Win32Interop.IsWindowVisible(dock.Handle));
                int exStyle = Win32Interop.GetWindowLong(dock.Handle, Win32Interop.GWL_EXSTYLE);
                Assert.True((exStyle & Win32Interop.WS_EX_TOPMOST) != 0);

                // Edge-to-capsule bridge: moving slightly up (20px from bottom) should keep Dock revealed
                dock.PollEdgeTrigger(new Point(960, mon.Bottom - 20));
                Assert.True(dock.Visible);

                dock.Close();
                try { Directory.Delete(tempDir, true); } catch { }
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (threadEx != null) throw new Exception("Dock reveal test failed", threadEx);
    }

    [Fact]
    public void DarkThemeGlass_PreservesLuminousCrystalPresenceOverDarkApp()
    {
        using var gpu = new GpuDeviceContext();
        var cfg = ConfigManager.CreateDefaults();
        cfg.Glass.CaptureBackend = CaptureBackendMode.WallpaperComposited;
        cfg.Glass.TintOpacity = 0f;
        cfg.Glass.Transparency = 0.94f;

        // Pure dark desktop background simulating dark VS Code / Antigravity window
        byte[] darkBg = new byte[400 * 140 * 4];
        for (int i = 0; i < darkBg.Length; i += 4)
        {
            darkBg[i] = 18;
            darkBg[i + 1] = 17;
            darkBg[i + 2] = 16;
            darkBg[i + 3] = 255;
        }
        gpu.UpdateFallbackBackdrop(darkBg, 400, 140);

        using var surface = new LiquidGlassSurface(gpu, 0, 400, 140);
        var shape = new[] { new GlassShapeItem { X = 20, Y = 20, Width = 360, Height = 100, CornerRadius = 24, SquirclePower = 3.2f } };
        surface.RenderFrame(null, cfg, new Point(0, 0), new PointF(200, 70), shape, 0f, true, null);
        byte[] px = surface.CaptureOffscreenBgra();

        // Top meniscus edge (y=21, x=200) must display a clear specular lip catchlight (> 85 avg intensity)
        int topEdgeIdx = (21 * 400 + 200) * 4;
        int edgeBrightness = px[topEdgeIdx] + px[topEdgeIdx + 1] + px[topEdgeIdx + 2];
        Assert.True(edgeBrightness > 85, $"Expected crisp crystal edge catchlight over dark background, got sum={edgeBrightness}");

        // Upper glass body (y=36, x=200) must have subtle crystal glaze rather than dead solid black
        int bodyIdx = (36 * 400 + 200) * 4;
        int bodySum = px[bodyIdx] + px[bodyIdx + 1] + px[bodyIdx + 2];
        Assert.True(bodySum > 56, $"Expected translucent crystal surface lift over dark background, got sum={bodySum}");
    }

    [Fact]
    public void ZeroBlackWgcCapture_With99Transparency_NeverRendersSolidBlack()
    {
        using var gpu = new GpuDeviceContext();
        var cfg = ConfigManager.CreateDefaults();
        cfg.Glass.CaptureBackend = CaptureBackendMode.LiveDesktopWgc;
        cfg.Glass.Transparency = 0.99f;
        cfg.Glass.BlurRadius = 0f;
        cfg.Glass.TintOpacity = 0.03f;

        // Colorful fallback wallpaper
        byte[] wp = new byte[400 * 140 * 4];
        for (int i = 0; i < wp.Length; i += 4)
        {
            wp[i] = 220; wp[i + 1] = 140; wp[i + 2] = 60; wp[i + 3] = 255;
        }
        gpu.UpdateFallbackBackdrop(wp, 400, 140);

        // Simulate pure-black WGC cutout texture
        using var wgc = new WgcDesktopCaptureService(gpu.D3DDevice, gpu.D3DContext, 0, gpu.DeviceLock);
        byte[] zeroWgc = new byte[400 * 140 * 4];
        wgc.UploadStaticBgraBackdrop(zeroWgc, 400, 140);

        using var surface = new LiquidGlassSurface(gpu, 0, 400, 140);
        var shape = new[] { new GlassShapeItem { X = 20, Y = 20, Width = 360, Height = 100, CornerRadius = 24, SquirclePower = 3.2f } };
        surface.RenderFrame(wgc, cfg, new Point(0, 0), new PointF(200, 70), shape, 0f, true, null);
        byte[] px = surface.CaptureOffscreenBgra();

        // Both top and lower-half interior must remain luminous glass, NEVER pure black
        int lowerIdx = (100 * 400 + 200) * 4;
        int lowerSum = px[lowerIdx] + px[lowerIdx + 1] + px[lowerIdx + 2];
        Assert.True(lowerSum > 70, $"Expected anti-black glass protection in lower half over zero WGC region, got sum={lowerSum}");
    }

    [Fact]
    public void DockWindow_IncludesRunningAppsWithoutExePath_AndPrioritizesAntigravity()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            try
            {
                using var gpu = new GpuDeviceContext();
                var tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalApps_" + Guid.NewGuid().ToString("N"));
                var cfgMgr = new ConfigManager(tempDir);
                cfgMgr.Update(c => { c.Dock.ShowRecentApps = true; c.Dock.PinnedApps.Clear(); }, false);

                var apps = new InstalledAppsService();
                var icons = new IconTextureRegistry(apps);
                var winMgr = new WindowManagerService();
                using var dock = new DockWindow(
                    gpu, cfgMgr, null, new Rectangle(0, 0, 1920, 1080), icons, apps, winMgr,
                    () => false, _ => false, (_, __) => { }, (_, __) => { }, () => { }, () => { });

                var windows = new List<WindowInfo>();
                for (int i = 0; i < 8; i++)
                    windows.Add(new WindowInfo(100 + i, $"BackgroundApp {i}", $"App{i}", (uint)(2000 + i), 0, 0, 800, 600, false, false, false, 0, $@"C:\Apps\App{i}.exe"));
                // Elevated/empty-path app
                windows.Add(new WindowInfo(501, "Elevated Utility", "Utility", 3001, 0, 0, 800, 600, false, false, false, 0, ""));
                // Foreground Antigravity past the old Take(6) boundary
                windows.Add(new WindowInfo(502, "Antigravity Workspace", "Antigravity", 3002, 0, 0, 1920, 1080, false, true, true, 0, @"C:\Users\Student\AppData\Local\Programs\antigravity\Antigravity.exe"));

                dock.RebuildItems(windows);
                var items = dock.GetCurrentItems();

                Assert.Contains(items, it => it.Name == "Antigravity" && it.IsRunning && it.IsForeground);
                Assert.Contains(items, it => it.Name == "Utility" && it.IsRunning);
                Assert.Contains(items, it => it.IsSpecialDesktop && it.Name == "Desktop");

                // Verify minimized ("temporarily closed") apps remain tracked cleanly with IsMinimized=true & WindowHandles
                var minWindows = new List<WindowInfo>
                {
                    new(701, "Antigravity Workspace", "Antigravity", 4001, -32000, -32000, 160, 28, true, false, false, 0, @"C:\Users\Student\AppData\Local\Programs\antigravity\Antigravity.exe"),
                    new(702, "Docs - Chrome", "Google Chrome", 4002, -32000, -32000, 160, 28, true, false, false, 0, @"C:\Program Files\Google\Chrome\Application\chrome.exe"),
                    new(703, "New Tab - Chrome", "Google Chrome", 4002, 100, 100, 1200, 800, false, false, false, 0, @"C:\Program Files\Google\Chrome\Application\chrome.exe")
                };
                dock.RebuildItems(minWindows);
                var minItems = dock.GetCurrentItems();
                var agItem = minItems.FirstOrDefault(it => it.Name == "Antigravity");
                Assert.NotNull(agItem);
                Assert.True(agItem!.IsRunning);
                Assert.True(agItem.IsMinimized);
                Assert.Equal(701, agItem.ActiveWindowHandle);

                var chItem = minItems.FirstOrDefault(it => it.Name == "Google Chrome");
                Assert.NotNull(chItem);
                Assert.Equal(2, chItem!.WindowCount);
                Assert.False(chItem.IsMinimized);

                dock.Close();
                try { Directory.Delete(tempDir, true); } catch { }
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (threadEx != null) throw new Exception("Dock running apps test failed", threadEx);
    }

    [Fact]
    public void RecoveryGuard_SavesAndRestoresTaskbarWorkAreaBackup()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalWorkArea_" + Guid.NewGuid().ToString("N"));
        try
        {
            var rg = new RecoveryGuard(tempDir);
            rg.SaveTaskbarOriginalState(false, hiddenByCrystal: true, 0, 0, 1920, 1032);
            var b = rg.ReadTaskbarBackup();
            Assert.NotNull(b);
            Assert.True(b!.HasSavedWorkArea);
            Assert.Equal(1920, b.WorkRight);
            Assert.Equal(1032, b.WorkBottom);
            rg.ClearTaskbarBackup();
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void AnimatedPanelMotion_RemainsStableWithoutOvershoot_AtMaxAnimationSpeed()
    {
        var motion = new AnimatedPanelMotion();
        motion.BeginOpen(-12f);
        float maxScale = 0f;
        bool stillMoving = true;
        for (int i = 0; i < 60 && stillMoving; i++)
        {
            stillMoving = motion.Step(0.033f, speedScale: 2.0f, instant: false, slideDistance: -12f);
            maxScale = MathF.Max(maxScale, motion.Scale);
            Assert.InRange(motion.Opacity, 0f, 1.001f);
            Assert.InRange(motion.Scale, 0.96f, 1.001f);
        }
        Assert.False(stillMoving, "Expected panel open motion to settle within 60 steps even at 2x speed");
        Assert.True(motion.Opacity >= 0.99f);
        Assert.InRange(maxScale, 0.99f, 1.001f);
    }

    [Fact]
    public void AnimatedPanelMotion_AllMacPresets_PopUpAndPopDownCleanly()
    {
        foreach (PanelMotionPreset preset in Enum.GetValues<PanelMotionPreset>())
        {
            var motion = new AnimatedPanelMotion();
            motion.SetPreset(preset);
            motion.BeginOpen();

            bool stillMoving = true;
            for (int i = 0; i < 80 && stillMoving; i++)
            {
                stillMoving = motion.Step(0.016f, speedScale: 1.0f, instant: false);
                Assert.InRange(motion.Opacity, 0f, 1.001f);
                Assert.InRange(motion.Scale, 0.80f, 1.10f);
            }
            Assert.False(stillMoving, $"Preset {preset} failed to settle on open");
            Assert.True(motion.Opacity >= 0.99f);
            Assert.InRange(motion.Scale, 0.99f, 1.01f);

            bool closed = false;
            motion.BeginClose(() => closed = true);
            stillMoving = true;
            for (int i = 0; i < 80 && (stillMoving || !closed); i++)
                stillMoving = motion.Step(0.016f, speedScale: 1.0f, instant: false);

            Assert.True(closed, $"Preset {preset} did not invoke onClosed");
            Assert.True(motion.Opacity <= 0.03f);
        }
    }

    [Fact]
    public void SettingsGlassLabWindow_ShowAndFocus_OpensTopMostAndRendersCleanly()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalLab_" + Guid.NewGuid().ToString("N"));
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                using var gpu = new GpuDeviceContext();
                var cfgMgr = new ConfigManager(tempDir);
                var hw = HardwareInspector.Inspect(gpu.AdapterName, gpu.AdapterMemoryMb, 1920, 1080, 60);
                var disp = new DisplayBrightnessService();
                var rg = new RecoveryGuard(tempDir);
                var shell = new ShellIntegrationService(rg);
                var notif = new NotificationService();
                var winMgr = new WindowManagerService();

                using var lab = new SettingsGlassLabWindow(
                    gpu, cfgMgr, null, hw, disp, shell, notif, winMgr,
                    () => { }, () => { }, () => { }, () => { }, () => { });
                lab.ShowAndFocus("Glass Lab");

                Assert.True(lab.Visible);
                Assert.True(lab.TopMost);
                Assert.True(lab.Width >= 1000 && lab.Height >= 680);

                for (int i = 0; i < 15; i++)
                {
                    Application.DoEvents();
                    lab.TickAndRenderIfNeeded();
                }

                lab.Close();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (threadEx != null) throw new Exception("SettingsGlassLabWindow test failed", threadEx);
    }

    [Fact]
    public void DockWindow_OverflowingPins_AutoFitsWithinNarrowMonitorBoundsWithoutClipping()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalDockFit_" + Guid.NewGuid().ToString("N"));
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                using var gpu = new GpuDeviceContext();
                var cfgMgr = new ConfigManager(tempDir);
                cfgMgr.Update(c =>
                {
                    c.Dock.IconSize = 64f;
                    c.Dock.PinnedApps.Clear();
                    for (int i = 0; i < 24; i++)
                        c.Dock.PinnedApps.Add(new PinnedAppEntry { Id = $"app-{i}", Name = $"App {i}", Target = $@"C:\Apps\App{i}.exe" });
                }, false);

                var apps = new InstalledAppsService();
                var icons = new IconTextureRegistry(apps);
                var winMgr = new WindowManagerService();
                var mon = new Rectangle(0, 0, 1024, 768);
                using var dock = new DockWindow(
                    gpu, cfgMgr, null, mon, icons, apps, winMgr,
                    () => false, _ => false, (_, __) => { }, (_, __) => { }, () => { }, () => { });

                dock.RebuildItems(Array.Empty<WindowInfo>());
                dock.Show();
                dock.TickAndRenderIfNeeded();

                var rect = dock.GetIconScreenRectForWindow(0, @"C:\Apps\App0.exe", "App 0");
                Assert.True(rect.Left >= mon.Left && rect.Right <= mon.Right,
                    $"Expected auto-fitted first Dock icon inside {mon}, got {rect}");

                dock.Close();
            }
            catch (Exception ex) { threadEx = ex; }
            finally { try { Directory.Delete(tempDir, true); } catch { } }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (threadEx != null) throw new Exception("Dock overflow fit test failed", threadEx);
    }

    [Fact]
    public void ControlCenterWindow_ClosedAndExpanded_KeepPowerPillInsideBounds()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalCC_" + Guid.NewGuid().ToString("N"));
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                using var gpu = new GpuDeviceContext();
                var cfgMgr = new ConfigManager(tempDir);
                using var cc = new ControlCenterWindow(
                    gpu, cfgMgr, null,
                    new CoreAudioService(), new DisplayBrightnessService(),
                    new NetworkRadioService(), new MediaSessionService(),
                    new WindowManagerService(), () => { }, () => { });

                cc.ToggleAt(new Rectangle(0, 0, 1920, 1080), 32);
                cc.TickAndRenderIfNeeded();
                Assert.True(cc.Height >= 566, $"Expected ControlCenter height >= 566 so Power pill never clips, got {cc.Height}");
                cc.Close();
            }
            catch (Exception ex) { threadEx = ex; }
            finally { try { Directory.Delete(tempDir, true); } catch { } }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (threadEx != null) throw new Exception("ControlCenter test failed", threadEx);
    }

    [Fact]
    public void DockWindow_NotifyWindowClosed_ImmediatelyClearsRunningStateWhileDockRemainsHovered()
    {
        Exception? threadEx = null;
        var sta = new Thread(() =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ProjectCrystalCloseSync_" + Guid.NewGuid().ToString("N"));
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                using var gpu = new GpuDeviceContext();
                var cfgMgr = new ConfigManager(tempDir);
                cfgMgr.Update(c =>
                {
                    c.Dock.Enabled = true;
                    c.Dock.Position = DockPosition.Bottom;
                    c.Dock.AutoHide = true;
                    c.Dock.AutoHideDelayMs = 650;
                    c.Dock.ShowRecentApps = true;
                    c.Dock.ShowSeparators = true;
                    c.Dock.PinnedApps = new List<PinnedAppEntry>
                    {
                        new() { Id = "vscode", Name = "VS Code", Target = @"C:\Apps\Code.exe" }
                    };
                }, false);

                var apps = new InstalledAppsService();
                var icons = new IconTextureRegistry(apps);
                var winMgr = new WindowManagerService();
                var mon = new Rectangle(0, 0, 1920, 1080);

                using var dock = new DockWindow(
                    gpu, cfgMgr, null, mon, icons, apps, winMgr,
                    () => false, _ => false, (_, __) => { }, (_, __) => { }, () => { }, () => { });

                nint vsCodeHwnd = 0x112233;
                nint vsIdeHwnd = 0x445566;
                var openWindows = new[]
                {
                    new WindowInfo(vsCodeHwnd, "Program.cs - VS Code", "VS Code", 101, 0, 0, 1920, 1080, false, true, false, 0, @"C:\Apps\Code.exe"),
                    new WindowInfo(vsIdeHwnd, "Solution - Microsoft Visual Studio", "devenv", 102, 0, 0, 1920, 1080, false, true, true, 0, @"C:\Program Files\Microsoft Visual Studio\devenv.exe")
                };

                dock.PollEdgeTrigger(new Point(960, mon.Bottom - 4));
                dock.RebuildItems(openWindows);
                Application.DoEvents();
                dock.TickAndRenderIfNeeded();
                Assert.True(dock.Visible);

                var beforeItems = dock.GetCurrentItems();
                Assert.Contains(beforeItems, i => i.IsPinned && i.IsRunning && i.ActiveWindowHandle == vsCodeHwnd);
                Assert.Contains(beforeItems, i => !i.IsPinned && i.IsRunning && i.IsForeground && i.ActiveWindowHandle == vsIdeHwnd);

                // Simulate cursor staying inside the Dock while closing unpinned Visual Studio
                dock.PollEdgeTrigger(new Point(960, mon.Bottom - 24));
                dock.NotifyWindowClosed(vsIdeHwnd);
                dock.TickAndRenderIfNeeded();

                var afterUnpinnedClose = dock.GetCurrentItems();
                Assert.DoesNotContain(afterUnpinnedClose, i => i.ActiveWindowHandle == vsIdeHwnd);
                Assert.DoesNotContain(afterUnpinnedClose, i => i.Id == "sep-run");
                Assert.True(dock.Visible);

                // Close pinned VS Code as well: pinned slot must remain, with running/foreground cleared immediately
                dock.NotifyWindowClosed(vsCodeHwnd);
                dock.TickAndRenderIfNeeded();
                var afterPinnedClose = dock.GetCurrentItems();
                var pinSlot = Assert.Single(afterPinnedClose, i => i.Id == "pin:vscode");
                Assert.False(pinSlot.IsRunning);
                Assert.False(pinSlot.IsForeground);
                Assert.False(pinSlot.IsMinimized);
                Assert.Equal(0, pinSlot.ActiveWindowHandle);
                Assert.Null(pinSlot.WindowHandles);

                dock.Close();
            }
            catch (Exception ex) { threadEx = ex; }
            finally { try { Directory.Delete(tempDir, true); } catch { } }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (threadEx != null) throw new Exception("Dock close sync test failed", threadEx);
    }

    [Fact]
    public void WindowManagerService_MarkWindowClosingAndNotifyClosed_ClearsTrackedForeground()
    {
        var winMgr = new WindowManagerService();
        nint fakeHwnd = 0x778899;

        winMgr.MarkWindowClosing(fakeHwnd, 2000);
        winMgr.NotifyWindowClosed(fakeHwnd);
        winMgr.UnmarkWindowClosing(fakeHwnd);

        Assert.Equal(0, winMgr.LastExternalForeground);
        // Must not treat a non-existent or desktop handle as active external foreground
        var fg = winMgr.GetForegroundExternalWindow(Array.Empty<WindowInfo>());
        Assert.Null(fg);
    }

    [Fact]
    public void ShellIntegration_ComputeWorkAreaExcludingTaskbar_HandlesAllMonitorEdgesSafely()
    {
        var mon = new Rectangle(0, 0, 1920, 1080);
        Assert.Equal(new Rectangle(0, 0, 1920, 1020),
            ShellIntegrationService.ComputeWorkAreaExcludingTaskbar(mon, new Rectangle(0, 1020, 1920, 60)));
        Assert.Equal(new Rectangle(0, 48, 1920, 1032),
            ShellIntegrationService.ComputeWorkAreaExcludingTaskbar(mon, new Rectangle(0, 0, 1920, 48)));
        Assert.Equal(new Rectangle(64, 0, 1856, 1080),
            ShellIntegrationService.ComputeWorkAreaExcludingTaskbar(mon, new Rectangle(0, 0, 64, 1080)));
        Assert.Equal(mon,
            ShellIntegrationService.ComputeWorkAreaExcludingTaskbar(mon, Rectangle.Empty));
    }

    [Fact]
    public void TaskbarPinsService_IsSpacerShortcut_FiltersTaskSeparatorShortcutsOnly()
    {
        Assert.True(WindowsTaskbarPinsService.IsSpacerShortcut("\u00A0", @"C:\Users\demo\TaskSeparator11\Shortcuts\_.exe"));
        Assert.True(WindowsTaskbarPinsService.IsSpacerShortcut("  ", @"C:\demo\__.exe"));
        Assert.False(WindowsTaskbarPinsService.IsSpacerShortcut("Microsoft Edge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"));
    }

    [Fact]
    public void ConfigManager_LegacyRoyalValues_FallbackCleanlyWithoutDroppingPins()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pc_legacy_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "config.json"), """
            {
              "SchemaVersion": 3,
              "Appearance": { "Theme": "Royal", "AccentColorHex": "#C49A49" },
              "Glass": { "Preset": "RoyalEdition", "GlassTintHex": "#F8F6F3" },
              "Dock": {
                "PinnedApps": [
                  { "Id": "file-explorer", "Name": "File Explorer", "Target": "C:\\Windows\\explorer.exe", "Arguments": "", "IsUwp": false }
                ]
              }
            }
            """);

            var mgr = new ConfigManager(tempDir);
            Assert.Equal(ThemeAppearance.Dark, mgr.Current.Appearance.Theme);
            Assert.Equal("#4CC2FF", mgr.Current.Appearance.AccentColorHex);
            Assert.Equal(GlassMaterialPreset.CrystalClear, mgr.Current.Glass.Preset);
            Assert.Single(mgr.Current.Dock.PinnedApps);
            Assert.Equal("file-explorer", mgr.Current.Dock.PinnedApps[0].Id);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void DockWindow_PreservesFilesDesktopAndGlassLabButtonVisualSlots()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pc_dock_btns_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var cfgMgr = new ConfigManager(tempDir);
            cfgMgr.Current.Dock.PinnedApps = new List<PinnedAppEntry>
            {
                new() { Id = "file-explorer", Name = "File Explorer", Target = @"C:\Windows\explorer.exe" },
                new() { Id = "edge", Name = "Microsoft Edge", Target = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" }
            };

            using var gpu = new GpuDeviceContext();
            var apps = new InstalledAppsService();
            var icons = new IconTextureRegistry(apps);
            var winMgr = new WindowManagerService();

            using var dock = new DockWindow(
                gpu, cfgMgr, null, new Rectangle(0, 0, 1920, 1080),
                icons, apps, winMgr,
                () => false, _ => false, (_, __) => { }, (_, __) => { }, () => { }, () => { });

            dock.RebuildItems(Array.Empty<WindowInfo>());
            var items = dock.GetCurrentItems();

            Assert.Contains(items, i => i.IsFileManagerButton && i.Name == "Files");
            Assert.Contains(items, i => i.IsSpecialDesktop && i.Name == "Desktop");
            Assert.Contains(items, i => i.IsSpecialSettings && i.Name == "Glass Lab");
            Assert.Contains(items, i => i.Id == "pin:edge" && !i.IsFileManagerButton);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void WallpaperService_EnsureVisibleBackdropBgra_RejectsPitchBlackAndZeroAlpha()
    {
        const int w = 64, h = 64;
        byte[] blackBgra = new byte[w * h * 4];
        for (int i = 3; i < blackBgra.Length; i += 4)
            blackBgra[i] = 255;

        byte[] repairedFromBlack = WallpaperService.EnsureVisibleBackdropBgra(blackBgra, w, h);
        double lumaSum = 0;
        for (int i = 0; i < repairedFromBlack.Length; i += 4)
        {
            Assert.Equal(255, repairedFromBlack[i + 3]);
            lumaSum += (0.114 * repairedFromBlack[i] + 0.587 * repairedFromBlack[i + 1] + 0.299 * repairedFromBlack[i + 2]) / 255.0;
        }
        double avgLuma = lumaSum / (w * h);
        Assert.True(avgLuma > 0.12, $"Expected luminous gradient replacement for pure-black wallpaper, got avgLuma={avgLuma:F3}");

        byte[] zeroAlphaColor = new byte[w * h * 4];
        for (int i = 0; i < zeroAlphaColor.Length; i += 4)
        {
            zeroAlphaColor[i] = 210;     // B
            zeroAlphaColor[i + 1] = 150; // G
            zeroAlphaColor[i + 2] = 90;  // R
            zeroAlphaColor[i + 3] = 0;   // corrupted zero alpha
        }

        byte[] repairedAlpha = WallpaperService.EnsureVisibleBackdropBgra(zeroAlphaColor, w, h);
        Assert.Equal(255, repairedAlpha[3]);
        Assert.Equal(210, repairedAlpha[0]);
        Assert.Equal(150, repairedAlpha[1]);
        Assert.Equal(90, repairedAlpha[2]);
    }

    [Fact]
    public void PreShowAndInitialOpenMotion_AreImmediatelyVisibleWithoutBlankFrame()
    {
        var motion = new AnimatedPanelMotion();
        motion.SetPreset(PanelMotionPreset.MacPopover);
        motion.BeginOpen(-12f);
        Assert.True(motion.Opacity >= 0.50f, $"Initial popup opacity must be immediately visible (>= 0.50), got {motion.Opacity:F2}");

        string tempDir = Path.Combine(Path.GetTempPath(), $"pc_preshow_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var cfgMgr = new ConfigManager(tempDir);
            using var gpu = new GpuDeviceContext();
            var apps = new InstalledAppsService();
            var icons = new IconTextureRegistry(apps);
            var winMgr = new WindowManagerService();

            using var dock = new DockWindow(
                gpu, cfgMgr, null, new Rectangle(0, 0, 1920, 1080),
                icons, apps, winMgr,
                () => false, _ => false, (_, __) => { }, (_, __) => { }, () => { }, () => { });

            dock.RebuildItems(Array.Empty<WindowInfo>());
            dock.RenderFrameBeforeShow(commitDComp: true);

            Assert.True(dock.IsHandleCreated);
            Assert.False(dock.Visible);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void DockSpecialButtons_UsePreCachedLiquidCrystalTilesWithZeroGoldAndSingleCapsule()
    {
        const int w = 360, h = 88;
        using var gpu = new GpuDeviceContext();
        using var surface = new LiquidGlassSurface(gpu, 0, w, h);
        var cfg = ConfigManager.CreateDefaults();
        cfg.Glass.CaptureBackend = CaptureBackendMode.WallpaperComposited;

        byte[] grayBg = new byte[w * h * 4];
        for (int i = 0; i < grayBg.Length; i += 4)
        {
            grayBg[i] = 60; grayBg[i + 1] = 60; grayBg[i + 2] = 60; grayBg[i + 3] = 255;
        }
        gpu.UpdateFallbackBackdrop(grayBg, w, h);

        // Single capsule shape avoids multi-shape SDF overhead on the Dock
        var shapes = new[] { new GlassShapeItem { X = 8, Y = 8, Width = 344, Height = 72, CornerRadius = 20, SquirclePower = 3.2f } };

        void DrawAllButtons(Vortice.Direct2D1.ID2D1DeviceContext d2d)
        {
            ProjectCrystal.Rendering.UI.CrystalUIHelpers.DrawLuxuryFileManagerIcon(d2d, 18 + 0 * 66, 20, 48);
            ProjectCrystal.Rendering.UI.CrystalUIHelpers.DrawLuxuryDesktopIcon(d2d, 18 + 1 * 66, 20, 48);
            ProjectCrystal.Rendering.UI.CrystalUIHelpers.DrawLuxuryExposeIcon(d2d, 18 + 2 * 66, 20, 48);
            ProjectCrystal.Rendering.UI.CrystalUIHelpers.DrawLuxuryGlassLabIcon(d2d, 18 + 3 * 66, 20, 48);
            ProjectCrystal.Rendering.UI.CrystalUIHelpers.DrawLuxuryFolderStackIcon(d2d, 18 + 4 * 66, 20, 48);
        }

        surface.RenderFrame(null, cfg, new Point(0, 0), new PointF(180, 44), shapes, 0f, true, DrawAllButtons);
        byte[] pxGray = surface.CaptureOffscreenBgra();

        for (int idx = 0; idx < 5; idx++)
        {
            int x0 = 18 + idx * 66 + 6;
            int y0 = 20 + 6;
            double sumB = 0, sumR = 0;
            int count = 0;
            for (int y = y0; y < y0 + 36; y++)
            {
                for (int x = x0; x < x0 + 36; x++)
                {
                    int p = (y * w + x) * 4;
                    int warmCast = pxGray[p + 2] - pxGray[p];
                    Assert.True(warmCast <= 14, $"Crystal tile {idx} must not contain antique gold cast (R={pxGray[p + 2]}, B={pxGray[p]}) at ({x},{y})");
                    sumB += pxGray[p];
                    sumR += pxGray[p + 2];
                    count++;
                }
            }
            Assert.True((sumB / count) >= (sumR / count) + 12.0, $"Liquid Crystal tile {idx} should render cool sapphire/ice tones rather than flat dark grey.");
        }
    }

    [Fact]
    public void LiquidGlass_TransparentDwmMode_RendersMeniscusCatchlightsWithClearInterior()
    {
        using var gpu = new GpuDeviceContext();
        using var surface = new LiquidGlassSurface(gpu, 0, 220, 120, transparentBackground: true);
        var cfg = ConfigManager.CreateDefaults();
        cfg.Glass.CaptureBackend = CaptureBackendMode.WallpaperComposited;
        cfg.Glass.Transparency = 0.95f;
        cfg.Glass.EdgeLighting = 1.0f;
        cfg.Glass.ReflectionIntensity = 1.35f;

        var shape = new[] { new GlassShapeItem { X = 16, Y = 14, Width = 188, Height = 92, CornerRadius = 22, SquirclePower = 3.2f } };
        surface.RenderFrame(null, cfg, new Point(0, 0), new PointF(110, 60), shape, 0f, true, null);
        byte[] px = surface.CaptureOffscreenBgra();

        int centerIdx = (60 * 220 + 110) * 4;
        int centerAlpha = px[centerIdx + 3];
        Assert.InRange(centerAlpha, 1, 64);
        double centerLum = (px[centerIdx] + px[centerIdx + 1] + px[centerIdx + 2]) / 3.0;

        // Sample top curved crystal meniscus bevel right inside the upper lip (y = 15..16)
        double topRimLum = 0;
        int rimCount = 0;
        for (int x = 60; x < 160; x++)
        {
            int p = (15 * 220 + x) * 4;
            Assert.InRange((int)px[p + 2], 0, (int)px[p + 3]);
            topRimLum += (px[p] + px[p + 1] + px[p + 2]) / 3.0;
            rimCount++;
        }
        double meanRimLum = topRimLum / rimCount;
        Assert.True(meanRimLum > centerLum + 35.0, $"Expected glowing 3D crystal meniscus rim highlight in DWM transparency mode (rim={meanRimLum:F1}, center={centerLum:F1}).");
    }
}
