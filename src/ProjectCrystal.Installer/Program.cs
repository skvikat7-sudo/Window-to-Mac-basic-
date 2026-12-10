using System.Diagnostics;
using System.Drawing;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Forms;
using System.Text.Json;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Core.Configuration;
using Microsoft.Win32;

namespace ProjectCrystal.Installer;

internal static class Program
{
    private const string AppName = "Project Crystal";
    private const string AppVersion = "1.0.0";
    private const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ProjectCrystal";
    private const string StartupRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string DefaultInstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "ProjectCrystal");

    public static string StartMenuFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        "Programs", AppName);

    [STAThread]
    static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();

        bool silent = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        bool uninstall = args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));
        string? customDir = GetArgValue(args, "--dir");
        bool createStartup = args.Any(a => a.Equals("--startup", StringComparison.OrdinalIgnoreCase));

        if (silent)
        {
            if (uninstall)
                return PerformUninstall(customDir ?? DefaultInstallDir, out _) ? 0 : 1;
            else
            {
                int code = PerformInstall(customDir ?? DefaultInstallDir, createStartup, out string message);
                if (code == 0) Console.WriteLine(message); else Console.Error.WriteLine(message);
                return code;
            }
        }

        Application.Run(new SetupForm(uninstall, customDir ?? DefaultInstallDir));
        return 0;
    }

    private static string? GetArgValue(string[] args, string key)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(key, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    public static int PerformInstall(string installDir, bool enableStartup, out string summary, IProgress<string>? progress = null)
    {
        try
        {
            installDir = ValidateInstallDirectory(installDir);

            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ProjectCrystal.Installer.payload.zip")
                ?? throw new InvalidOperationException("Embedded installer payload is missing.");
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var files = GetPayloadFiles(archive, installDir);
            if (!files.Any(p => string.Equals(p, Path.Combine(installDir, "ProjectCrystal.exe"), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Application executable missing from payload.");
            progress?.Report("Checking graphics performance on this display…");
            var calibration = CheckDevice(archive);
            progress?.Report($"Installing with the {calibration.Quality} profile…");
            StopRunningCrystal(installDir);
            Directory.CreateDirectory(installDir);
            foreach (string existingFile in files)
                ClearReadOnlyIfPresent(existingFile);
            archive.ExtractToDirectory(installDir, overwriteFiles: true);

            string selfExe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ProjectCrystalSetup.exe");
            string uninstallerPath = Path.Combine(installDir, "Uninstall.exe");
            if (!string.Equals(selfExe, uninstallerPath, StringComparison.OrdinalIgnoreCase) && File.Exists(selfExe))
                CopyFileOverwritingReadOnly(selfExe, uninstallerPath);

            string appExe = Path.Combine(installDir, "ProjectCrystal.exe");
            Directory.CreateDirectory(StartMenuFolder);
            CreateShortcut(Path.Combine(StartMenuFolder, "Project Crystal.lnk"), appExe, "", installDir, "Project Crystal Liquid Glass Desktop");
            CreateShortcut(Path.Combine(StartMenuFolder, "Project Crystal (Safe Mode).lnk"), appExe, "--safe-mode", installDir, "Start Project Crystal in Safe Recovery Mode");
            CreateShortcut(Path.Combine(StartMenuFolder, "Restore Windows Desktop.lnk"), appExe, "--restore-desktop", installDir, "Restore Windows Taskbar and Desktop Work Area");
            CreateShortcut(Path.Combine(StartMenuFolder, "Uninstall Project Crystal.lnk"), uninstallerPath, "--uninstall", installDir, "Uninstall Project Crystal");

            if (enableStartup)
            {
                using var runKey = Registry.CurrentUser.CreateSubKey(StartupRegPath);
                runKey.SetValue("ProjectCrystal", $"\"{appExe}\"");
            }
            else
            {
                using var runKey = Registry.CurrentUser.OpenSubKey(StartupRegPath, writable: true);
                runKey?.DeleteValue("ProjectCrystal", throwOnMissingValue: false);
            }

            using (var reg = Registry.CurrentUser.CreateSubKey(UninstallRegPath))
            {
                reg.SetValue("DisplayName", AppName);
                reg.SetValue("DisplayVersion", AppVersion);
                reg.SetValue("Publisher", "Project Crystal");
                reg.SetValue("InstallLocation", installDir);
                reg.SetValue("DisplayIcon", appExe);
                reg.SetValue("UninstallString", $"\"{uninstallerPath}\" --uninstall");
                reg.SetValue("QuietUninstallString", $"\"{uninstallerPath}\" --uninstall --silent");
                reg.SetValue("NoModify", 1, RegistryValueKind.DWord);
                reg.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                reg.SetValue("EstimatedSize", 28000, RegistryValueKind.DWord);
            }

            var settings = new ConfigManager();
            calibration.ApplyTo(settings.Current);
            settings.SaveChecked();
            File.WriteAllText(Path.Combine(settings.ConfigDirectory, "autotune_report.txt"),
                $"{calibration.Adapter} · {calibration.DisplayWidth} × {calibration.DisplayHeight} at {calibration.RefreshHz} Hz\n{calibration.Summary}");
            summary = $"{calibration.Adapter}\n{calibration.Summary}";
            return 0;
        }
        catch (DeviceNotQualifiedException ex)
        {
            summary = ex.Message;
            return 2;
        }
        catch (Exception ex)
        {
            summary = $"Setup could not finish. {ex.Message}";
            return 1;
        }
    }

    private sealed class DeviceNotQualifiedException(string message) : Exception(message);

    private static DeviceCalibration CheckDevice(ZipArchive payload)
    {
        var stage = Directory.CreateTempSubdirectory("ProjectCrystalCheck-");
        try
        {
            payload.ExtractToDirectory(stage.FullName);
            string resultPath = Path.Combine(stage.FullName, "device-check.json");
            var start = new ProcessStartInfo(Path.Combine(stage.FullName, "ProjectCrystal.exe"))
            {
                WorkingDirectory = stage.FullName, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add("--check-device");
            start.ArgumentList.Add(resultPath);
            using var proc = Process.Start(start) ?? throw new IOException("Could not start the graphics check.");
            var error = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(45000))
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit();
                throw new DeviceNotQualifiedException("The graphics check timed out. Close demanding apps and retry.");
            }
            string diagnostic = error.GetAwaiter().GetResult().Trim();
            if (proc.ExitCode == 2 && !File.Exists(resultPath))
                throw new DeviceNotQualifiedException(diagnostic.Length > 0 ? diagnostic : "Hardware graphics are unavailable in this session.");
            if (proc.ExitCode != 0 && proc.ExitCode != 2)
                throw new IOException(diagnostic.Length > 0 ? diagnostic : $"Graphics check exited with code {proc.ExitCode}.");
            var result = JsonSerializer.Deserialize<DeviceCalibration>(File.ReadAllText(resultPath))
                ?? throw new InvalidDataException("No graphics measurements were returned.");
            if (proc.ExitCode != 0 || !result.Accepted)
                throw new DeviceNotQualifiedException($"{result.Summary} Close demanding apps or update the graphics driver, then retry.");
            return result;
        }
        finally
        {
            stage.Delete(recursive: true);
        }
    }

    public static bool PerformUninstall(string installDir, out string summary)
    {
        try
        {
            installDir = ValidateInstallDirectory(installDir);
            StopRunningCrystal(installDir);

            using (var runKey = Registry.CurrentUser.OpenSubKey(StartupRegPath, writable: true))
                runKey?.DeleteValue("ProjectCrystal", throwOnMissingValue: false);

            Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false);

            if (Directory.Exists(StartMenuFolder))
            {
                if ((File.GetAttributes(StartMenuFolder) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Start menu directory is a reparse point.");
                foreach (string name in new[] { "Project Crystal.lnk", "Project Crystal (Safe Mode).lnk", "Restore Windows Desktop.lnk", "Uninstall Project Crystal.lnk" })
                    File.Delete(Path.Combine(StartMenuFolder, name));
                if (!Directory.EnumerateFileSystemEntries(StartMenuFolder).Any())
                    Directory.Delete(StartMenuFolder);
            }

            if (Directory.Exists(installDir))
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ProjectCrystal.Installer.payload.zip")
                    ?? throw new InvalidOperationException("Embedded uninstall inventory is missing.");
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                foreach (string file in GetPayloadFiles(archive, installDir))
                    DeleteFileIfPresent(file);
                string selfExe = Environment.ProcessPath ?? "";
                string leftover = Path.Combine(installDir, "Uninstall.exe");
                if (!string.Equals(selfExe, leftover, StringComparison.OrdinalIgnoreCase))
                    DeleteFileIfPresent(leftover);
            }

            summary = "Uninstall completed. Verify Windows desktop recovery; the running uninstaller may remain for manual removal.";
            return true;
        }
        catch (Exception ex)
        {
            summary = $"Uninstall error: {ex.Message}";
            return false;
        }
    }

    // Limit destructive operations to the dedicated per-user application directory.
    private static string ValidateInstallDirectory(string directory)
    {
        string expected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(DefaultInstallDir));
        string actual = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only the dedicated Project Crystal installation directory is supported.");
        for (DirectoryInfo? dir = new DirectoryInfo(actual); dir != null; dir = dir.Parent)
        {
            if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Installation through a reparse point is not supported.");
        }
        if (Directory.Exists(actual))
        {
            var pending = new Stack<string>();
            pending.Push(actual);
            while (pending.Count > 0)
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Installation contains a reparse point.");
                    if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                }
            }
        }
        return actual;
    }

    internal static void ClearReadOnlyIfPresent(string path)
    {
        if (!File.Exists(path)) return;
        FileAttributes attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
    }

    internal static void CopyFileOverwritingReadOnly(string sourcePath, string destinationPath)
    {
        ClearReadOnlyIfPresent(destinationPath);
        File.Copy(sourcePath, destinationPath, overwrite: true);
        ClearReadOnlyIfPresent(destinationPath);
    }

    internal static void DeleteFileIfPresent(string path)
    {
        if (!File.Exists(path)) return;
        ClearReadOnlyIfPresent(path);
        File.Delete(path);
    }

    private static void StopRunningCrystal(string installDir)
    {
        string exe = Path.Combine(installDir, "ProjectCrystal.exe");
        string uninstaller = Path.Combine(installDir, "Uninstall.exe");
        // Stop existing shell or stale uninstaller processes in the target directory before overwriting.
        foreach (var proc in Process.GetProcessesByName("ProjectCrystal").Concat(Process.GetProcessesByName("Uninstall")))
        {
            using (proc)
            {
                if (proc.Id == Environment.ProcessId) continue;
                string? procFile = null;
                try { procFile = proc.MainModule?.FileName; } catch { }
                if (!string.Equals(procFile, exe, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(procFile, uninstaller, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!proc.HasExited)
                {
                    proc.Kill();
                    if (!proc.WaitForExit(5000))
                        throw new IOException("Project Crystal did not stop.");
                }
            }
        }
        if (File.Exists(exe))
        {
            using var recovery = Process.Start(new ProcessStartInfo
            {
                FileName = exe, Arguments = "--restore-desktop",
                UseShellExecute = false, CreateNoWindow = true
            }) ?? throw new IOException("Could not launch desktop recovery.");
            if (!recovery.WaitForExit(10000))
            {
                recovery.Kill();
                throw new IOException("Desktop recovery timed out; retry before uninstalling.");
            }
            if (recovery.ExitCode != 0)
                throw new IOException("Desktop recovery failed; installation files have been retained.");
        }
    }

    // Inventory is derived from the embedded release payload, not editable disk metadata.
    private static List<string> GetPayloadFiles(ZipArchive archive, string root)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        long total = 0;
        if (archive.Entries.Count > 10000) throw new InvalidDataException("Too many payload entries.");
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.Contains(':') || Path.IsPathRooted(entry.FullName))
                throw new InvalidDataException("Invalid payload path.");
            string target = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Payload escapes installation directory.");
            if (string.IsNullOrEmpty(entry.Name)) continue;
            if (!seen.Add(target)) throw new InvalidDataException("Duplicate payload path.");
            if (entry.Length > 256L * 1024 * 1024 || (total += entry.Length) > 1024L * 1024 * 1024)
                throw new InvalidDataException("Payload exceeds extraction limits.");
            files.Add(target);
        }
        return files;
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, nint pfd, int fFlags);
        void GetIDList(out nint ppidl);
        void SetIDList(nint pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(nint hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    private static void CreateShortcut(string shortcutPath, string target, string args, string workDir, string desc)
    {
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(target);
        link.SetArguments(args);
        link.SetWorkingDirectory(workDir);
        link.SetDescription(desc);
        ((IPersistFile)link).Save(shortcutPath, false);
    }

}
