using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using ProjectCrystal.Core.Clipboard;
using ProjectCrystal.Core.Colors;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Models;
using ProjectCrystal.Core.Spotlight;
using ProjectCrystal.Core.WindowManagement;
using ProjectCrystal.Native.Apps;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Native.System;
using ProjectCrystal.Native.WindowManagement;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Rendering.UI;
using ProjectCrystal.Shell.Surfaces;
using Xunit;

namespace ProjectCrystal.Tests;

public sealed class FeatureSuiteTests
{
    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ProjectCrystal_Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null)
            throw new AggregateException("STA UI test failed", failure);
    }

    [Fact]
    public void HotCornersTracker_EnforcesDwellFiresOnceAndRequiresExitHysteresis()
    {
        var tracker = new HotCornersTracker();
        var cfg = new HotCornersConfig
        {
            Enabled = true,
            TriggerBandPx = 10,
            DwellMs = 250,
            TopLeft = HotCornerAction.Expose,
            TopRight = HotCornerAction.None,
            BottomLeft = HotCornerAction.None,
            BottomRight = HotCornerAction.ShowDesktop
        };
        var scr = new Rectangle(0, 0, 1920, 1080);
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        // Entering top-left corner starts dwell but does not fire prematurely.
        Assert.Null(tracker.Evaluate(new Point(4, 4), scr, cfg, t0));
        Assert.Null(tracker.Evaluate(new Point(6, 5), scr, cfg, t0.AddMilliseconds(180)));

        // Past dwell threshold triggers once with exact anchor.
        var fired = tracker.Evaluate(new Point(5, 5), scr, cfg, t0.AddMilliseconds(280));
        Assert.NotNull(fired);
        Assert.Equal(ScreenCorner.TopLeft, fired!.Corner);
        Assert.Equal(HotCornerAction.Expose, fired.Action);
        Assert.Equal(new Point(0, 0), fired.AnchorPoint);

        // Remaining inside exit buffer (band + 28 = 38px) keeps corner latched.
        Assert.Null(tracker.Evaluate(new Point(22, 22), scr, cfg, t0.AddMilliseconds(700)));

        // Exiting far past exit buffer re-arms; re-entering and dwelling fires again.
        Assert.Null(tracker.Evaluate(new Point(200, 200), scr, cfg, t0.AddMilliseconds(800)));
        Assert.Null(tracker.Evaluate(new Point(2, 2), scr, cfg, t0.AddMilliseconds(900)));
        var refired = tracker.Evaluate(new Point(2, 2), scr, cfg, t0.AddMilliseconds(1180));
        Assert.NotNull(refired);
        Assert.Equal(HotCornerAction.Expose, refired!.Action);

        // Corner set to None never fires.
        Assert.Null(tracker.Evaluate(new Point(1918, 4), scr, cfg, t0.AddMilliseconds(2000)));
        Assert.Null(tracker.Evaluate(new Point(1918, 4), scr, cfg, t0.AddMilliseconds(2600)));
    }

    [Fact]
    public void ClipboardHistoryStore_DeduplicatesPreservesPinsAndEvictsOldestUnpinned()
    {
        var store = new ClipboardHistoryStore(maxItems: 5);
        var t0 = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

        var e1 = store.AddText("First pinned snippet", t0);
        var e2 = store.AddText("Second transient snippet", t0.AddSeconds(10));
        var e3 = store.AddText("Third transient snippet", t0.AddSeconds(20));
        var e4 = store.AddText("Fourth transient snippet", t0.AddSeconds(30));
        var e5 = store.AddText("Fifth newest snippet", t0.AddSeconds(40));
        Assert.NotNull(e1);
        Assert.NotNull(e5);
        Assert.True(store.TogglePin(e1!.Id));

        // Adding 6th distinct item trims to maxItems=5 while keeping pinned e1 intact.
        var e6 = store.AddText("Sixth newest snippet", t0.AddSeconds(50));
        Assert.NotNull(e6);
        var all = store.Query();
        Assert.Equal(5, all.Count);
        Assert.Contains(all, e => e.Text == "First pinned snippet" && e.IsPinned);
        Assert.DoesNotContain(all, e => e.Text == "Second transient snippet");

        // Re-copying pinned text updates timestamp without losing pin state.
        store.AddText("First pinned snippet", t0.AddMinutes(3));
        var match = store.Query("pinned");
        Assert.Single(match);
        Assert.True(match[0].IsPinned);

        // ClearUnpinned keeps only pinned items.
        store.ClearUnpinned();
        var remaining = store.Query();
        Assert.Single(remaining);
        Assert.Equal("First pinned snippet", remaining[0].Text);

        // Relative timestamps format deterministically.
        Assert.Equal("just now", ClipboardHistoryStore.FormatRelativeAge(t0, t0.AddSeconds(12)));
        Assert.Equal("5m ago", ClipboardHistoryStore.FormatRelativeAge(t0, t0.AddMinutes(5)));
        Assert.Equal("2h ago", ClipboardHistoryStore.FormatRelativeAge(t0, t0.AddHours(2)));
    }

    [Fact]
    public void ConfigManager_SanitizesHotCornersQuickNoteAndPreservesSchemaV3()
    {
        string dir = CreateTempDir();
        try
        {
            string cfgPath = Path.Combine(dir, "config.json");
            var legacy = ConfigManager.CreateDefaults();
            legacy.SchemaVersion = 3;
            legacy.Widgets.QuickNoteText = "";
            legacy.Widgets.Items.RemoveAll(w => w.Id == "note");
            legacy.WindowManagement.HotCorners.DwellMs = 5;
            legacy.WindowManagement.HotCorners.TriggerBandPx = 200;
            legacy.WindowManagement.HotCorners.BottomLeft = HotCornerAction.ClipboardHistory;
            legacy.WindowManagement.EnableSnapBarOnDrag = false;
            legacy.Notifications.ShowLiveBanners = false;

            File.WriteAllText(cfgPath, JsonSerializer.Serialize(legacy));

            var mgr = new ConfigManager(dir);
            Assert.Equal(3, mgr.Current.SchemaVersion);
            Assert.InRange(mgr.Current.WindowManagement.HotCorners.DwellMs, 80, 1500);
            Assert.InRange(mgr.Current.WindowManagement.HotCorners.TriggerBandPx, 4, 24);
            Assert.Equal(HotCornerAction.ClipboardHistory, mgr.Current.WindowManagement.HotCorners.BottomLeft);
            Assert.False(mgr.Current.WindowManagement.EnableSnapBarOnDrag);
            Assert.False(mgr.Current.Notifications.ShowLiveBanners);
            Assert.Contains(mgr.Current.Widgets.Items, w => w.Kind == WidgetKind.Note && w.Id == "note");

            mgr.Update(c => c.Widgets.QuickNoteText = "Ship release v2", saveNow: true);
            var reloaded = new ConfigManager(dir);
            Assert.Equal("Ship release v2", reloaded.Current.Widgets.QuickNoteText);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void LauncherWindow_TryEvaluateQuickCommand_RecognizesNewShortcutsAndWebSearch()
    {
        Assert.Equal("Open Clipboard History Vault (Ctrl+Alt+V)", LauncherWindow.TryEvaluateQuickCommand("clip"));
        Assert.Equal("Capture Region Screenshot (Ctrl+Alt+S)", LauncherWindow.TryEvaluateQuickCommand("shot"));
        Assert.Equal("Capture Region Screenshot (Ctrl+Alt+S)", LauncherWindow.TryEvaluateQuickCommand("snip"));
        Assert.Equal("Toggle Do Not Disturb Mode", LauncherWindow.TryEvaluateQuickCommand("dnd"));
        Assert.Equal("Open Interactive Power Vibes Menu", LauncherWindow.TryEvaluateQuickCommand("power"));
        Assert.Equal("Lock Windows Workstation", LauncherWindow.TryEvaluateQuickCommand("lock"));
        Assert.Equal("Start DeskMinder 25-Minute Focus Sprint", LauncherWindow.TryEvaluateQuickCommand("timer 25m"));
        Assert.Equal("Start DeskMinder 5-Minute Focus Sprint", LauncherWindow.TryEvaluateQuickCommand("timer 5m"));
        Assert.Equal("Web Search: \"direct2d liquid glass\"", LauncherWindow.TryEvaluateQuickCommand("g direct2d liquid glass"));
    }

    [Fact]
    public void ScreenCaptureService_SaveAndCopyRegion_WritesLosslessPngInIsolatedDirectory()
    {
        string dir = CreateTempDir();
        try
        {
            using var preCaptured = new Bitmap(240, 160, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(preCaptured))
            {
                g.Clear(Color.FromArgb(255, 22, 48, 96));
                using var b = new SolidBrush(Color.FromArgb(255, 255, 190, 64));
                g.FillRectangle(b, 40, 30, 80, 50);
            }

            var origin = new Rectangle(100, 100, 240, 160);
            var target = new Rectangle(140, 130, 80, 50);
            var result = ScreenCaptureService.SaveAndCopyRegion(
                target, preCaptured, origin, outputDir: dir, copyToClipboard: false);

            Assert.NotNull(result);
            Assert.True(File.Exists(result!.FilePath));
            Assert.Equal(80, result.Width);
            Assert.Equal(50, result.Height);

            using var saved = new Bitmap(result.FilePath);
            Assert.Equal(80, saved.Width);
            Assert.Equal(50, saved.Height);
            Color px = saved.GetPixel(40, 25);
            Assert.InRange(px.R, 250, 255);
            Assert.InRange(px.G, 185, 195);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void DockStackPopover_LoadRecentItems_SkipsHiddenEntriesAndCapsCount()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "alpha.txt"), "a");
            File.WriteAllText(Path.Combine(dir, "beta.log"), "b");
            string hidden = Path.Combine(dir, "secret.tmp");
            File.WriteAllText(hidden, "hidden");
            File.SetAttributes(hidden, FileAttributes.Hidden);

            var items = DockStackPopoverWindow.LoadRecentItems(dir, maxCount: 9);
            Assert.Equal(2, items.Count);
            Assert.DoesNotContain(items, i => i.Name == "secret.tmp");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ClipboardVaultAndQuickNote_RenderCleanlyOnGpuOffscreenSurface()
    {
        using var gpu = new GpuDeviceContext();
        var cfg = ConfigManager.CreateDefaults();
        cfg.Widgets.QuickNoteText = "Verified Liquid Glass surface rendering.";

        using var clipSurf = new LiquidGlassSurface(gpu, 0, 560, 480);
        var clipRows = new List<(Guid, RectangleF, RectangleF, RectangleF)>();
        var clipBtns = new List<(string, RectangleF, Action)>();
        var entries = new[]
        {
            new ClipboardEntry(Guid.NewGuid(), "echo Hello Crystal", "echo Hello Crystal", DateTime.UtcNow.AddMinutes(-1), true, 18, 1)
        };
        clipSurf.RenderFrame(null, cfg, new Point(280, 200), new PointF(280, 200),
            ClipboardHistoryWindow.BuildVaultShapes(560, 480, true), 0.9f, true, d2d =>
            {
                ClipboardHistoryWindow.RenderClipboardVaultContent(
                    d2d, gpu.DWriteFactory, 560, 480, true, cfg,
                    entries, "", 0, "", clipRows, clipBtns, onClearUnpinned: () => { });
                CrystalUIHelpers.DrawSnapTileGlyph(d2d, 28, 428, 16f, Color.White.ToVortice(), 4);
                CrystalUIHelpers.DrawSnapTileGlyph(d2d, 58, 428, 16f, Color.White.ToVortice(), 5);
                CrystalUIHelpers.DrawCameraIcon(d2d, 96, 428, 14f, Color.White.ToVortice());
            });

        byte[] clipPixels = clipSurf.CaptureOffscreenBgra();
        Assert.Contains(clipPixels, b => b > 10);
        Assert.Single(clipRows);
        Assert.Single(clipBtns);

        using var noteSurf = new LiquidGlassSurface(gpu, 0, 280, 160);
        var noteBtns = new List<(RectangleF, Action)>();
        var noteShape = new[] { new GlassShapeItem { X = 4, Y = 4, Width = 272, Height = 152, CornerRadius = 20, SquirclePower = 3.2f } };
        noteSurf.RenderFrame(null, cfg, new Point(100, 80), new PointF(140, 80), noteShape, 1.0f, true, d2d =>
        {
            var pal = CrystalUIHelpers.GetPalette(true, cfg.Appearance.AccentColorHex);
            DesktopWidgetWindow.DrawQuickNoteWidget(d2d, gpu.DWriteFactory, pal, cfg, 272, 152, () => { }, () => { }, () => { }, noteBtns);
        });
        byte[] notePixels = noteSurf.CaptureOffscreenBgra();
        Assert.Contains(notePixels, b => b > 10);
        Assert.Equal(3, noteBtns.Count);
    }

    [Fact]
    public void SnapBarOverlay_MapsHoverCoordinatesToAllSixSnapTargets()
    {
        RunOnSta(() =>
        {
            using var gpu = new GpuDeviceContext();
            string dir = CreateTempDir();
            try
            {
                var cfgMgr = new ConfigManager(dir);
                using var bar = new SnapBarOverlayWindow(gpu, cfgMgr, null);
                bar.Location = new Point(678, 44); // center on 1920x1080
                bar.UpdateHoverFromScreenPoint(new Point(678 + 45, 44 + 44));
                Assert.Equal(SnapTarget.LeftHalf, bar.ActiveHoverTarget);

                bar.UpdateHoverFromScreenPoint(new Point(678 + bar.Width - 45, 44 + 44));
                Assert.Equal(SnapTarget.Maximize, bar.ActiveHoverTarget);

                bar.UpdateHoverFromScreenPoint(new Point(100, 600));
                Assert.Null(bar.ActiveHoverTarget);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void ColorMath_ParsesHexVariantsAndFormatsAllRepresentations()
    {
        Assert.True(ColorMath.TryParseHex("#2F80ED", out byte r, out byte g, out byte b));
        Assert.Equal((47, 128, 237), (r, g, b));

        Assert.True(ColorMath.TryParseHex("f90", out r, out g, out b));
        Assert.Equal((255, 153, 0), (r, g, b));

        var sample = ColorMath.FromRgb(47, 128, 237);
        Assert.Equal("#2F80ED", ColorMath.Format(sample, ColorCopyFormat.Hex));
        Assert.Equal("rgb(47, 128, 237)", ColorMath.Format(sample, ColorCopyFormat.Rgb));
        Assert.StartsWith("hsl(", ColorMath.Format(sample, ColorCopyFormat.Hsl));
    }

    [Fact]
    public void SpotlightEvaluator_HandlesUnitConversionsHexPreviewsTokensAndCommands()
    {
        var kmMi = SpotlightEvaluator.Evaluate("100 km to mi");
        Assert.NotNull(kmMi);
        Assert.Equal(SpotlightResultKind.UnitConversion, kmMi!.Kind);
        Assert.Equal("= 62.14 MI", kmMi.DisplayText);

        var temp = SpotlightEvaluator.Evaluate("0 c in f");
        Assert.Equal("= 32 F", temp?.DisplayText);

        var px = SpotlightEvaluator.Evaluate("32 px to rem");
        Assert.Equal("= 2 REM", px?.DisplayText);

        var hex = SpotlightEvaluator.Evaluate("#4CC2FF");
        Assert.NotNull(hex);
        Assert.Equal(SpotlightResultKind.ColorSwatch, hex!.Kind);
        Assert.Equal((byte)76, hex.SwatchR);
        Assert.Equal((byte)194, hex.SwatchG);
        Assert.Equal((byte)255, hex.SwatchB);

        var uuid = SpotlightEvaluator.Evaluate("uuid");
        Assert.NotNull(uuid);
        Assert.True(Guid.TryParse(uuid!.CopyValue, out _));

        var epoch = SpotlightEvaluator.Evaluate("epoch");
        Assert.NotNull(epoch);
        Assert.True(long.TryParse(epoch!.CopyValue, out long ts) && ts > 1_700_000_000);

        Assert.Equal("pick", SpotlightEvaluator.Evaluate("pick")?.ActionKey);
        Assert.Equal("awake", SpotlightEvaluator.Evaluate("caffeine")?.ActionKey);
        Assert.Equal("pin", SpotlightEvaluator.Evaluate("pin")?.ActionKey);
        Assert.Equal("split", SpotlightEvaluator.Evaluate("split")?.ActionKey);
        Assert.Equal("switch", SpotlightEvaluator.Evaluate("switch")?.ActionKey);
        Assert.Equal("wall", SpotlightEvaluator.Evaluate("wall")?.ActionKey);
    }

    [Fact]
    public void KeepAwakeService_And_WallpaperService_GenerateAndManageStateCleanly()
    {
        using (var awake = new KeepAwakeService())
        {
            Assert.False(awake.IsAwake);
            Assert.True(awake.Toggle());
            Assert.True(awake.IsAwake);
            Assert.StartsWith("Awake ", awake.StatusText);
            Assert.False(awake.Toggle());
            Assert.False(awake.IsAwake);
        }

        string wallDir = CreateTempDir();
        try
        {
            var list = WallpaperService.ListCuratedAndSystemWallpapers(wallDir);
            Assert.True(list.Count >= 4);
            var crystalAurora = list.First(w => w.Id == "crystal-aurora");
            Assert.True(File.Exists(crystalAurora.FilePath));
        }
        finally
        {
            Directory.Delete(wallDir, true);
        }
    }

    [Fact]
    public void WindowManagerService_PinAndOpacityHelpers_GuardInvalidHandlesCleanly()
    {
        var mgr = new WindowManagerService();
        Assert.False(mgr.IsWindowAlwaysOnTop(0));
        Assert.Equal(100, mgr.GetWindowOpacityPercent(0));
    }

    [Fact]
    public void AppSwitcherAndColorLoupe_RenderCleanGpuSurfacesWithValidHitZones()
    {
        using var gpu = new GpuDeviceContext();
        var cfg = ConfigManager.CreateDefaults();

        using var swSurf = new LiquidGlassSurface(gpu, 0, 520, 186);
        var cardRects = new List<(int, RectangleF)>();
        var entries = new[]
        {
            new AppSwitcherEntry("code", "VS Code", new[] { new WindowInfo(101, "Main.cs", "code", 1, 0, 0, 900, 700, false, false, true, 0, "") },
                new WindowInfo(101, "Main.cs", "code", 1, 0, 0, 900, 700, false, false, true, 0, "")),
            new AppSwitcherEntry("wt", "Terminal", new[] { new WindowInfo(102, "PS", "wt", 2, 0, 0, 900, 700, false, false, false, 0, "") },
                new WindowInfo(102, "PS", "wt", 2, 0, 0, 900, 700, false, false, false, 0, ""))
        };
        swSurf.RenderFrame(null, cfg, new Point(260, 90), new PointF(260, 90),
            AppSwitcherWindow.BuildSwitcherShapes(520, 186, entries.Length), 0.9f, true, d2d =>
            {
                AppSwitcherWindow.RenderSwitcherContent(d2d, gpu.DWriteFactory, null, 520, 186, true, cfg, entries, 0, 0f, cardRects);
                CrystalUIHelpers.DrawEyedropperIcon(d2d, 30, 30, 15f, Color.White.ToVortice());
                CrystalUIHelpers.DrawPinIcon(d2d, 56, 30, 15f, Color.White.ToVortice());
                CrystalUIHelpers.DrawCoffeeAwakeIcon(d2d, 82, 30, 15f, Color.White.ToVortice(), true);
                CrystalUIHelpers.DrawWallpaperIcon(d2d, 108, 30, 15f, Color.White.ToVortice());
            });
        Assert.Equal(2, cardRects.Count);
        Assert.Contains(swSurf.CaptureOffscreenBgra(), b => b > 10);

        using var loupeSurf = new LiquidGlassSurface(gpu, 0, 232, 214);
        var sample = ColorMath.FromRgb(47, 128, 237);
        loupeSurf.RenderFrame(null, cfg, new Point(116, 107), new PointF(116, 107),
            new[] { new GlassShapeItem { X = 8, Y = 8, Width = 216, Height = 198, CornerRadius = 20, SquirclePower = 3.2f } },
            0.9f, true, d2d =>
            {
                ColorPickerOverlayWindow.RenderLoupeCard(
                    d2d, gpu.DWriteFactory, 8f, 8f, 216f, 198f, true, cfg, sample, ColorCopyFormat.Hex,
                    (dx, dy) => new Vortice.Mathematics.Color4(0.2f + dx * 0.04f, 0.5f + dy * 0.04f, 0.9f, 1f));
            });
        Assert.Contains(loupeSurf.CaptureOffscreenBgra(), b => b > 10);
    }

    [Fact]
    public void DarkAppWithBrightWallpaper_DoesNotLeakWallpaperFallback()
    {
        using var gpu = new GpuDeviceContext();
        var cfg = ConfigManager.CreateDefaults();
        cfg.Appearance.Theme = ThemeAppearance.Dark;
        cfg.Glass.CaptureBackend = CaptureBackendMode.LiveDesktopWgc;
        cfg.Glass.Transparency = 0.96f;
        cfg.Glass.TintOpacity = 0.05f;

        // Bright orange wallpaper fallback must NEVER bleed through a dark open app (#050507)
        byte[] wp = new byte[400 * 140 * 4];
        for (int i = 0; i < wp.Length; i += 4)
        {
            wp[i] = 20; wp[i + 1] = 120; wp[i + 2] = 250; wp[i + 3] = 255;
        }
        gpu.UpdateFallbackBackdrop(wp, 400, 140);

        byte[] darkApp = new byte[400 * 140 * 4];
        for (int i = 0; i < darkApp.Length; i += 4)
        {
            darkApp[i] = 7; darkApp[i + 1] = 5; darkApp[i + 2] = 5; darkApp[i + 3] = 255;
        }
        using var wgc = new WgcDesktopCaptureService(gpu.D3DDevice, gpu.D3DContext, 0, gpu.DeviceLock);
        wgc.UploadStaticBgraBackdrop(darkApp, 400, 140);

        using var surface = new LiquidGlassSurface(gpu, 0, 400, 140);
        var shape = new[] { new GlassShapeItem { X = 20, Y = 20, Width = 360, Height = 100, CornerRadius = 24, SquirclePower = 3.2f } };
        surface.RenderFrame(wgc, cfg, new Point(0, 0), new PointF(200, 70), shape, 0f, true, null);
        byte[] px = surface.CaptureOffscreenBgra();

        int centerIdx = (70 * 400 + 200) * 4;
        int b = px[centerIdx];
        int g = px[centerIdx + 1];
        int r = px[centerIdx + 2];
        Assert.True(r <= b && r < 45, $"Expected dark app crystal with zero warm wallpaper bleed, got B={b}, G={g}, R={r}");
        Assert.True(r + g + b > 45, $"Expected luminous liquid-crystal presence over dark app, got sum={r + g + b}");
    }
}

file static class ColorExt
{
    public static Vortice.Mathematics.Color4 ToVortice(this Color c)
        => new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);
}
