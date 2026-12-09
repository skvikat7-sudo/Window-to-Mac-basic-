using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Native.System;
using ProjectCrystal.Native.WindowManagement;
using Xunit;

namespace ProjectCrystal.Tests;

public sealed class PrivacyAndRecoveryTests
{
    [Fact]
    public void ImportCannotEnableMonitoringWithoutLocalOptIn()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var manager = new ConfigManager(dir.FullName);
            Assert.False(manager.Current.Notifications.Enabled);
            Assert.False(manager.Current.WindowManagement.EnableClipboardHistory);
            var backup = Path.Combine(dir.FullName, "import.json");
            File.WriteAllText(backup, """
                {"Notifications":{"Enabled":true},"WindowManagement":{"EnableClipboardHistory":true}}
                """);
            Assert.True(manager.ImportBackup(backup));
            var saved = new ConfigManager(dir.FullName).Current;
            Assert.False(saved.Notifications.Enabled);
            Assert.False(saved.WindowManagement.EnableClipboardHistory);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void PausedClipboardDoesNotStoreManualText()
    {
        using var monitor = new ClipboardMonitorService();
        Assert.Null(monitor.RecordManualText("private text"));
        Assert.Empty(monitor.Query());
    }

    [Fact]
    public void RecoveryModeIgnoresTaskbarIntegrationRequests()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var guard = new RecoveryGuard(dir.FullName);
            var shell = new ShellIntegrationService(guard, recoveryMode: true);
            var config = new ShellModeConfig
            {
                Mode = ShellOperatingMode.AdvancedShellIntegration,
                AutoHideWindowsTaskbar = true,
                TaskbarMode = WindowsTaskbarMode.AutoHideAndReplace
            };
            shell.TogglePeekOriginalTaskbar(config);
            shell.EnsureTaskbarRemainsHiddenIfNeeded(config);
            Assert.False(shell.IsOriginalTaskbarPeeked);
            Assert.False(guard.HasTaskbarBackup);
        }
        finally { dir.Delete(true); }
    }
}
