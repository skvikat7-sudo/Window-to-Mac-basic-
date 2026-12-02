using System.Windows.Forms;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Diagnostics;

namespace ProjectCrystal.Shell;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        CrystalLogger.Initialize();

        // CLI Visual Verification Mode (renders real D3D11+HLSL+D2D1 PNG proofs and exits cleanly)
        if (args.Length >= 1 && string.Equals(args[0], "--verify-visual", StringComparison.OrdinalIgnoreCase))
        {
            string outDir = args.Length >= 2 ? args[1] : Path.Combine(AppContext.BaseDirectory, "visual_verify");
            ShellCoordinator.RunVisualVerificationAsync(outDir).GetAwaiter().GetResult();
            return 0;
        }

        // CLI Royal Edition Theme Opt-In (preserves user pins, startup preferences, and privacy toggles)
        if (args.Length >= 1 && string.Equals(args[0], "--apply-royal-edition", StringComparison.OrdinalIgnoreCase))
        {
            var royalCfgMgr = new ConfigManager();
            royalCfgMgr.Update(ConfigManager.ApplyRoyalEditionTheme, saveNow: true);
            Native.System.DisplayBrightnessService.SetWindowsDarkMode(false);
            CrystalLogger.Info("Theme", "Applied Royal Edition aesthetic via CLI (--apply-royal-edition).");
            return 0;
        }

        // CLI Explicit Opt-In Royal Pearl & Gold Wallpaper (only executed when user explicitly opts in during setup)
        if (args.Length >= 1 && string.Equals(args[0], "--apply-royal-wallpaper", StringComparison.OrdinalIgnoreCase))
        {
            string wpPath = Path.Combine(Native.Apps.WallpaperService.WallpapersDirectory, "royal-pearl-ribbon.png");
            Native.Apps.WallpaperService.SaveRoyalRibbonWallpaperPng(wpPath, 1920, 1080);
            Native.Apps.WallpaperService.ApplyWallpaperAndGetAccentHex(wpPath);
            CrystalLogger.Info("Theme", "Applied opt-in Royal Pearl & Gold wallpaper via CLI.");
            return 0;
        }

        // CLI Hardware Auto-Tune Mode (runs quick GPU shader + CPU/RAM benchmark & writes optimal config.json)
        if (args.Length >= 1 && string.Equals(args[0], "--auto-tune", StringComparison.OrdinalIgnoreCase))
        {
            var cfgMgr = new ConfigManager();
            using var gpu = new Rendering.Core.GpuDeviceContext();
            var primary = Screen.PrimaryScreen ?? Screen.AllScreens[0];
            int refreshHz = HardwareInspector.DetectPrimaryRefreshRateHz();
            var hw = HardwareInspector.Inspect(gpu.AdapterName, gpu.AdapterMemoryMb, primary.Bounds.Width, primary.Bounds.Height, refreshHz);
            var report = Rendering.Core.HardwareAutoTuner.CalibrateAndApply(gpu, hw, cfgMgr.Current, forceRetune: true);
            cfgMgr.SaveImmediate();
            Rendering.Core.HardwareAutoTuner.SaveReportFile(report, cfgMgr.ConfigDirectory);
            Console.WriteLine(report.FormatReadableSummary());
            return 0;
        }

        // CLI Restore Mode (emergency recovery command to restore taskbar/config)
        if (args.Length >= 1 && string.Equals(args[0], "--restore-desktop", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var running in System.Diagnostics.Process.GetProcessesByName("ProjectCrystal"))
            {
                using (running)
                {
                    if (running.Id == Environment.ProcessId) continue;
                    try
                    {
                        if (!running.HasExited)
                        {
                            running.Kill(entireProcessTree: true);
                            running.WaitForExit(3000);
                        }
                    }
                    catch { }
                }
            }

            var rg = new RecoveryGuard();
            var shell = new Native.WindowManagement.ShellIntegrationService(rg);
            bool hadBackup = rg.ReadTaskbarBackup() != null;
            bool ok = shell.RestoreTaskbarIfBackedUp(forceIfNoBackup: true);
            if (!ok || (hadBackup && rg.ReadTaskbarBackup() != null)) return 1;
            rg.EndSessionCleanly();
            return 0;
        }

        using var singleInstance = new Mutex(true, @"Local\ProjectCrystal_Desktop_Mutex", out bool isFirstInstance);
        if (!isFirstInstance)
        {
            CrystalLogger.Warn("Startup", "Project Crystal is already running.");
            return 0;
        }

        var recoveryGuard = new RecoveryGuard();
        recoveryGuard.BeginSession();
        // Prefer recovery after any unclean shutdown, even during development.
        bool safeMode = args.Any(a => string.Equals(a, "--safe-mode", StringComparison.OrdinalIgnoreCase))
                     || (recoveryGuard.PreviousSessionCrashed);

        if (safeMode)
            CrystalLogger.Warn("Startup", "Starting in Safe Mode (Live WGC capture & taskbar auto-hide disabled for recovery).");

        var configMgr = new ConfigManager();
        ShellCoordinator? coordinator = null;

        Application.ThreadException += (_, exArgs) =>
        {
            CrystalLogger.Error("UnhandledUI", "Unhandled UI exception", exArgs.Exception);
            coordinator?.SafeExitApplication();
        };

        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            CrystalLogger.Error("UnhandledDomain", "Fatal exception", exArgs.ExceptionObject as Exception);
            try
            {
                new Native.WindowManagement.ShellIntegrationService(recoveryGuard).RestoreTaskbarIfBackedUp();
            }
            catch { }
        };

        try
        {
            coordinator = new ShellCoordinator(configMgr, recoveryGuard, safeMode);
            var ctx = new ApplicationContext();
            var initTimer = new System.Windows.Forms.Timer { Interval = 10 };
            initTimer.Tick += async (_, __) =>
            {
                initTimer.Stop();
                initTimer.Dispose();
                await coordinator.InitializeAsync();
            };
            initTimer.Start();
            Application.Run(ctx);
        }
        finally
        {
            coordinator?.Dispose();
            recoveryGuard.EndSessionCleanly();
        }

        return 0;
    }
}
