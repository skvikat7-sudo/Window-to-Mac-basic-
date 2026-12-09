using System.Windows.Forms;
using System.Text.Json;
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

        if (args is ["--check-device", var resultPath])
        {
            try
            {
                CrystalLogger.Initialize(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(resultPath))!, "check-logs"));
                var report = MeasureDevice(ConfigManager.CreateDefaults());
                File.WriteAllText(resultPath, JsonSerializer.Serialize(report.Result));
                return report.Result.Accepted ? 0 : 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Graphics check failed: {ex.Message}");
                return ex is NotSupportedException || ex.HResult == unchecked((int)0x887A0004) ? 2 : 1;
            }
        }

        CrystalLogger.Initialize();

        // CLI Visual Verification Mode (renders real D3D11+HLSL+D2D1 PNG proofs and exits cleanly)
        if (args.Length >= 1 && string.Equals(args[0], "--verify-visual", StringComparison.OrdinalIgnoreCase))
        {
            string outDir = args.Length >= 2 ? args[1] : Path.Combine(AppContext.BaseDirectory, "visual_verify");
            ShellCoordinator.RunVisualVerificationAsync(outDir).GetAwaiter().GetResult();
            return 0;
        }

        // CLI Hardware Auto-Tune Mode (runs quick GPU shader + CPU/RAM benchmark & writes optimal config.json)
        if (args.Length >= 1 && string.Equals(args[0], "--auto-tune", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var cfgMgr = new ConfigManager();
                var report = MeasureDevice(cfgMgr.Current);
                Console.WriteLine(report.FormatReadableSummary());
                if (!report.Result.Accepted) return 2;
                cfgMgr.SaveChecked();
                Rendering.Core.HardwareAutoTuner.SaveReportFile(report, cfgMgr.ConfigDirectory);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return ex is NotSupportedException || ex.HResult == unchecked((int)0x887A0004) ? 2 : 1;
            }
        }

        // CLI Restore Mode (emergency recovery command to restore taskbar/config)
        if (args.Length >= 1 && string.Equals(args[0], "--restore-desktop", StringComparison.OrdinalIgnoreCase))
        {
            using var current = System.Diagnostics.Process.GetCurrentProcess();
            foreach (var running in System.Diagnostics.Process.GetProcessesByName("ProjectCrystal"))
            {
                using (running)
                {
                    if (running.Id == current.Id) continue;
                    try
                    {
                        if (running.SessionId != current.SessionId ||
                            !string.Equals(running.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                            continue;
                        running.Kill();
                        if (!running.WaitForExit(3000)) return 1;
                    }
                    catch (InvalidOperationException) when (running.HasExited) { }
                    catch (Exception ex)
                    {
                        CrystalLogger.Error("Recovery", "Could not confirm the running shell has stopped", ex);
                        return 1;
                    }
                }
            }

            var rg = new RecoveryGuard();
            var shell = new Native.WindowManagement.ShellIntegrationService(rg);
            bool explicitRepair = !args.Contains("--if-backed-up", StringComparer.OrdinalIgnoreCase);
            if (!shell.RestoreTaskbarIfBackedUp(forceIfNoBackup: explicitRepair)) return 1;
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
                     || recoveryGuard.PreviousSessionCrashed || recoveryGuard.HasTaskbarBackup;

        if (safeMode && !new Native.WindowManagement.ShellIntegrationService(recoveryGuard).RestoreTaskbarIfBackedUp())
            return 1;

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
        catch (Exception ex) when (ex is NotSupportedException || ex.HResult == unchecked((int)0x887A0004))
        {
            CrystalLogger.Warn("Startup", ex.Message);
            MessageBox.Show(ex.Message, "Crystal graphics check", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 2;
        }
        finally
        {
            coordinator?.Dispose();
            recoveryGuard.EndSessionCleanly();
        }

        return 0;
    }
    private static Rendering.Core.AutoTuneReport MeasureDevice(CrystalConfig config)
    {
        using var gpu = new Rendering.Core.GpuDeviceContext();
        var display = Screen.PrimaryScreen ?? throw new NotSupportedException("No active display was found.");
        var hw = HardwareInspector.Inspect(gpu.AdapterName, gpu.AdapterMemoryMb, display.Bounds.Width,
            display.Bounds.Height, HardwareInspector.DetectPrimaryRefreshRateHz());
        return Rendering.Core.HardwareAutoTuner.CalibrateAndApply(gpu, hw, config, forceRetune: true);
    }

}
