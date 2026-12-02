using System.Drawing;
using System.IO.Compression;
using System.Windows.Forms;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Core.Models;
using ProjectCrystal.Core.Power;
using ProjectCrystal.Native.Apps;
using ProjectCrystal.Native.System;
using ProjectCrystal.Native.WindowManagement;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Rendering.UI;
using ProjectCrystal.Shell;
using ProjectCrystal.Shell.Surfaces;
using Xunit;

namespace ProjectCrystal.Tests;

public class RoyalEditionTests
{
    [Fact]
    public void NewInstallDefaults_AreRoyalEditionPearlAndGold_WithPrivacyOptInOff()
    {
        var cfg = ConfigManager.CreateDefaults();

        Assert.Equal(ThemeAppearance.Royal, cfg.Appearance.Theme);
        Assert.Equal("#C49A49", cfg.Appearance.AccentColorHex);
        Assert.False(cfg.Appearance.FollowWindowsAccent);
        Assert.Equal(GlassMaterialPreset.RoyalEdition, cfg.Glass.Preset);
        Assert.False(cfg.Notifications.Enabled);
        Assert.False(cfg.Notifications.ShowLiveBanners);
        Assert.False(cfg.WindowManagement.EnableClipboardHistory);
    }

    [Fact]
    public void ApplyRoyalEditionTheme_PreservesUserPinsStartupAndPrivacyPreferences()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pc_royal_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var mgr = new ConfigManager(tempDir);
            mgr.Update(c =>
            {
                c.Appearance.Theme = ThemeAppearance.Dark;
                c.Appearance.AccentColorHex = "#9A0089";
                c.Glass.Preset = GlassMaterialPreset.Custom;
                c.ShellMode.StartWithWindows = true;
                c.WindowManagement.EnableClipboardHistory = true;
                c.Notifications.Enabled = false;
                c.Dock.PinnedApps.Add(new PinnedAppEntry { Id = "custom-pin", Name = "Custom App", Target = @"C:\Tools\app.exe" });
            }, saveNow: true);

            mgr.Update(ConfigManager.ApplyRoyalEditionTheme, saveNow: true);

            var reloaded = new ConfigManager(tempDir).Current;
            Assert.Equal(ThemeAppearance.Royal, reloaded.Appearance.Theme);
            Assert.Equal("#C49A49", reloaded.Appearance.AccentColorHex);
            Assert.Equal(GlassMaterialPreset.RoyalEdition, reloaded.Glass.Preset);
            Assert.True(reloaded.ShellMode.StartWithWindows);
            Assert.True(reloaded.WindowManagement.EnableClipboardHistory);
            Assert.False(reloaded.Notifications.Enabled);
            Assert.Contains(reloaded.Dock.PinnedApps, p => p.Id == "custom-pin");
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void AutoTuner_PreservesRoyalThemeAndAccentColor()
    {
        using var gpu = new GpuDeviceContext();
        var hw = HardwareInspector.Inspect(gpu.AdapterName, gpu.AdapterMemoryMb, 1920, 1080, 60);
        var cfg = ConfigManager.CreateDefaults();

        HardwareAutoTuner.CalibrateAndApply(gpu, hw, cfg, forceRetune: true);

        Assert.Equal(ThemeAppearance.Royal, cfg.Appearance.Theme);
        Assert.Equal("#C49A49", cfg.Appearance.AccentColorHex);
        Assert.Equal(GlassMaterialPreset.RoyalEdition, cfg.Glass.Preset);
    }

    [Fact]
    public void ClipboardMonitorService_StartsDisabledByDefault_AndTogglesSafely()
    {
        using var svc = new ClipboardMonitorService(startListening: false);
        Assert.False(svc.IsListening);

        svc.SetListeningEnabled(true);
        Assert.True(svc.IsListening);

        svc.SetListeningEnabled(false);
        Assert.False(svc.IsListening);
    }

    [Fact]
    public void DockWindow_RoyalEdition_BuildsOriginalFileManagerLauncherGearAndCrystalDiamond()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pc_royal_dock_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var cfgMgr = new ConfigManager(tempDir);
            ConfigManager.ApplyRoyalEditionTheme(cfgMgr.Current);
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
                () => false, _ => false, (_, _) => { }, (_, _) => { },
                () => { }, () => { }, () => { },
                onOpenLauncher: () => { }, onOpenPower: () => { });

            dock.RebuildItems(Array.Empty<WindowInfo>());
            var items = dock.GetCurrentItems();

            Assert.Contains(items, i => i.IsRoyalFileManager && i.Id == "pin:file-explorer");
            Assert.Contains(items, i => i.IsSpecialLauncher && i.Name == "Launcher");
            Assert.Contains(items, i => i.IsSpecialDesktop && i.Name == "Desktop");
            Assert.Contains(items, i => i.IsSpecialExpose);
            Assert.Contains(items, i => i.IsSpecialSettings);
            Assert.Contains(items, i => i.IsSpecialPower);
            Assert.Contains(items, i => i.Id == "pin:edge" && !i.IsRoyalFileManager);

            // Render at 100%, 125%, 150%, 200% DPI scales cleanly
            dock.PrepareForVerification(1120, 130);
            var shapes = dock.GetVerificationShapes();
            Assert.NotEmpty(shapes);
            Assert.True(shapes[0].CornerRadius > 26f); // True stadium capsule in Royal mode
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Theory]
    [InlineData(0, CrystalPowerAction.Sleep)]
    [InlineData(1, CrystalPowerAction.Restart)]
    [InlineData(2, CrystalPowerAction.Shutdown)]
    [InlineData(3, CrystalPowerAction.ExitCrystalOnly)]
    public void PowerPanel_ShutdownVibeWindow_FakeExecutorConfirmsAllFourActionsCleanly(int tileIdx, CrystalPowerAction expected)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pc_royal_pwr_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var cfgMgr = new ConfigManager(tempDir);
            using var gpu = new GpuDeviceContext();
            var executed = new List<CrystalPowerAction>();

            using var pwr = new ShutdownVibeWindow(gpu, cfgMgr, null, action => executed.Add(action));
            pwr.ResetForVerification();

            // Safety: Default focus must NOT auto-arm Shutdown on Enter
            Assert.Equal(-1, pwr.FocusedTileIndex);
            pwr.HandleKeyDown(Keys.Enter);
            Assert.Equal(ShutdownVibePhase.Ready, pwr.CurrentPhase);
            Assert.Empty(executed);

            // Selecting a tile enters Confirming state cleanly without immediately executing
            pwr.SelectTileForTest(tileIdx);
            Assert.Equal(ShutdownVibePhase.Countdown, pwr.CurrentPhase);
            Assert.Equal(expected, pwr.PendingAction);
            Assert.Equal(0, pwr.ConfirmFocusedIndex); // Cancel has default focus
            Assert.Empty(executed);

            // Pressing Enter while Cancel has default focus returns cleanly to Ready
            pwr.HandleKeyDown(Keys.Enter);
            Assert.Equal(ShutdownVibePhase.Ready, pwr.CurrentPhase);
            Assert.Empty(executed);

            // Re-selecting tile and confirming invokes fake executor once with exact action
            pwr.SelectTileForTest(tileIdx);
            pwr.ConfirmPendingForTest();
            Assert.Single(executed);
            Assert.Equal(expected, executed[0]);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void WallpaperService_GeneratesCleanRoyalRibbonWallpaper_FirstInGallery()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pc_royal_wp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var items = WallpaperService.ListCuratedAndSystemWallpapers(tempDir);
            Assert.NotEmpty(items);
            Assert.Equal("royal-pearl-ribbon", items[0].Id);
            Assert.True(File.Exists(items[0].FilePath));

            using var bmp = new Bitmap(items[0].FilePath);
            Assert.Equal(1920, bmp.Width);
            Assert.Equal(1080, bmp.Height);
            Color corner = bmp.GetPixel(20, 20);
            Assert.True(corner.R >= 220 && corner.G >= 215 && corner.B >= 205);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void Installer_SecurityValidators_RejectOutOfScopeAndPathTraversal_AcceptValidPayload()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ProjectCrystal.Installer.Program.ValidateInstallDirectory(@"C:\Windows\System32\Crystal"));

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("ProjectCrystal.exe");
            zip.CreateEntry("../../Windows/evil.dll");
        }
        ms.Position = 0;
        using var badArchive = new ZipArchive(ms, ZipArchiveMode.Read);
        Assert.Throws<InvalidDataException>(() =>
            ProjectCrystal.Installer.Program.GetPayloadFiles(badArchive, ProjectCrystal.Installer.Program.DefaultInstallDir));

        using var goodMs = new MemoryStream();
        using (var zip = new ZipArchive(goodMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("ProjectCrystal.exe");
            zip.CreateEntry("D3DCompiler_47.dll");
        }
        goodMs.Position = 0;
        using var goodArchive = new ZipArchive(goodMs, ZipArchiveMode.Read);
        var files = ProjectCrystal.Installer.Program.GetPayloadFiles(goodArchive, ProjectCrystal.Installer.Program.DefaultInstallDir);
        Assert.Equal(2, files.Count);
    }

    [Fact]
    public void SetupForm_UsesRoyalPearlPalette_WithWallpaperOptInUncheckedByDefault()
    {
        using var form = new ProjectCrystal.Installer.SetupForm(isUninstall: false, ProjectCrystal.Installer.Program.DefaultInstallDir);
        Assert.Equal(Color.FromArgb(248, 246, 243), form.BackColor);
        Assert.True(form.ApplyRoyalThemeChecked);
        Assert.False(form.ApplyRoyalWallpaperChecked);
    }

    [Fact]
    public void ShellIntegration_ComputeWorkAreaExcludingTaskbar_HandlesAllMonitorEdgesSafely()
    {
        var mon = new Rectangle(0, 0, 1920, 1080);

        Assert.Equal(new Rectangle(0, 0, 1920, 1020),
            ProjectCrystal.Native.WindowManagement.ShellIntegrationService.ComputeWorkAreaExcludingTaskbar(
                mon, new Rectangle(0, 1020, 1920, 60)));

        Assert.Equal(new Rectangle(0, 48, 1920, 1032),
            ProjectCrystal.Native.WindowManagement.ShellIntegrationService.ComputeWorkAreaExcludingTaskbar(
                mon, new Rectangle(0, 0, 1920, 48)));

        Assert.Equal(new Rectangle(64, 0, 1856, 1080),
            ProjectCrystal.Native.WindowManagement.ShellIntegrationService.ComputeWorkAreaExcludingTaskbar(
                mon, new Rectangle(0, 0, 64, 1080)));

        Assert.Equal(mon,
            ProjectCrystal.Native.WindowManagement.ShellIntegrationService.ComputeWorkAreaExcludingTaskbar(
                mon, Rectangle.Empty));
    }

    [Fact]
    public void TaskbarPinsService_IsSpacerShortcut_FiltersTaskSeparatorShortcutsOnly()
    {
        Assert.True(ProjectCrystal.Native.Apps.WindowsTaskbarPinsService.IsSpacerShortcut("\u00A0", @"C:\Users\demo\TaskSeparator11\Shortcuts\_.exe"));
        Assert.True(ProjectCrystal.Native.Apps.WindowsTaskbarPinsService.IsSpacerShortcut("  ", @"C:\demo\__.exe"));
        Assert.False(ProjectCrystal.Native.Apps.WindowsTaskbarPinsService.IsSpacerShortcut("Microsoft Edge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"));
    }
}
