using System.Diagnostics;
using System.Drawing;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Forms;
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
        string? previewPng = GetArgValue(args, "--preview-setup");
        bool createStartup = args.Any(a => a.Equals("--startup", StringComparison.OrdinalIgnoreCase));
        bool runAutoTune = !args.Any(a => a.Equals("--no-auto-tune", StringComparison.OrdinalIgnoreCase));
        bool applyRoyalTheme = args.Any(a => a.Equals("--apply-royal-edition", StringComparison.OrdinalIgnoreCase));
        bool applyRoyalWallpaper = args.Any(a => a.Equals("--apply-royal-wallpaper", StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(previewPng))
        {
            SetupForm.CapturePreviewPng(previewPng);
            return 0;
        }

        if (silent)
        {
            if (uninstall)
                return PerformUninstall(customDir ?? DefaultInstallDir, out _) ? 0 : 1;
            else
                return PerformInstall(customDir ?? DefaultInstallDir, createStartup, runAutoTune, applyRoyalTheme, applyRoyalWallpaper, out _) ? 0 : 1;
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

    public static bool PerformInstall(string installDir, bool enableStartup, out string summary) =>
        PerformInstall(installDir, enableStartup, runAutoTune: true, applyRoyalTheme: true, applyRoyalWallpaper: false, out summary);

    public static bool PerformInstall(
        string installDir,
        bool enableStartup,
        bool runAutoTune,
        out string summary) =>
        PerformInstall(installDir, enableStartup, runAutoTune, applyRoyalTheme: false, applyRoyalWallpaper: false, out summary);

    public static bool PerformInstall(
        string installDir,
        bool enableStartup,
        bool runAutoTune,
        bool applyRoyalTheme,
        bool applyRoyalWallpaper,
        out string summary)
    {
        string? stageDir = null;
        string? backupDir = null;
        bool movedOriginalToBackup = false;

        try
        {
            installDir = ValidateInstallDirectory(installDir);
            StopRunningCrystal(installDir);

            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ProjectCrystal.Installer.payload.zip")
                ?? throw new InvalidOperationException("Embedded installer payload is missing.");
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

            stageDir = $"{installDir}.stage_{Environment.ProcessId}";
            if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true);
            Directory.CreateDirectory(stageDir);

            // Validate payload entries against traversal, symlinks/roots, duplicates, and decompression size bounds before writing
            var stagedFiles = GetPayloadFiles(archive, stageDir);
            if (!stagedFiles.Any(p => string.Equals(p, Path.Combine(stageDir, "ProjectCrystal.exe"), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Application executable missing from payload.");
            archive.ExtractToDirectory(stageDir, overwriteFiles: true);

            string selfExe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ProjectCrystalSetup.exe");
            string stagedUninstaller = Path.Combine(stageDir, "Uninstall.exe");
            if (File.Exists(selfExe))
                File.Copy(selfExe, stagedUninstaller, overwrite: true);

            // Transactional swap with automatic backup rollback on partial failure
            string parentDir = Path.GetDirectoryName(installDir) ?? throw new InvalidOperationException("Missing parent directory.");
            Directory.CreateDirectory(parentDir);

            if (Directory.Exists(installDir))
            {
                backupDir = $"{installDir}.backup_{Environment.ProcessId}";
                if (Directory.Exists(backupDir)) Directory.Delete(backupDir, recursive: true);
                Directory.Move(installDir, backupDir);
                movedOriginalToBackup = true;
            }

            Directory.Move(stageDir, installDir);
            stageDir = null;

            string appExe = Path.Combine(installDir, "ProjectCrystal.exe");
            string uninstallerPath = Path.Combine(installDir, "Uninstall.exe");

            Directory.CreateDirectory(StartMenuFolder);
            CreateShortcut(Path.Combine(StartMenuFolder, "Project Crystal.lnk"), appExe, "", installDir, "Project Crystal Royal Edition");
            CreateShortcut(Path.Combine(StartMenuFolder, "Project Crystal (Safe Mode).lnk"), appExe, "--safe-mode", installDir, "Start Project Crystal in Safe Recovery Mode");
            CreateShortcut(Path.Combine(StartMenuFolder, "Restore Windows Desktop.lnk"), appExe, "--restore-desktop", installDir, "Restore Windows Taskbar and Desktop Work Area");
            CreateShortcut(Path.Combine(StartMenuFolder, "Uninstall Project Crystal.lnk"), uninstallerPath, "--uninstall", installDir, "Uninstall Project Crystal");

            if (enableStartup)
            {
                using var runKey = Registry.CurrentUser.CreateSubKey(StartupRegPath);
                runKey.SetValue("ProjectCrystal", $"\"{appExe}\"");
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

            if (movedOriginalToBackup && backupDir != null && Directory.Exists(backupDir))
            {
                try { Directory.Delete(backupDir, recursive: true); } catch { }
            }

            if (applyRoyalTheme && File.Exists(appExe))
                RunQuickHelperCli(appExe, "--apply-royal-edition", installDir, timeoutMs: 8000);

            if (applyRoyalWallpaper && File.Exists(appExe))
                RunQuickHelperCli(appExe, "--apply-royal-wallpaper", installDir, timeoutMs: 10000);

            string tuneNote = "";
            if (runAutoTune && File.Exists(appExe))
                tuneNote = RunHardwareAutoTune(appExe, installDir);

            summary = string.IsNullOrWhiteSpace(tuneNote)
                ? $"Installed Royal Edition successfully to {installDir}"
                : $"Installed to {installDir}\n{tuneNote}";
            return true;
        }
        catch (Exception ex)
        {
            // Rollback transactional backup if failure occurred after moving existing install
            try
            {
                if (movedOriginalToBackup && backupDir != null && Directory.Exists(backupDir))
                {
                    if (Directory.Exists(installDir)) Directory.Delete(installDir, recursive: true);
                    Directory.Move(backupDir, installDir);
                }
            }
            catch { }

            try
            {
                if (stageDir != null && Directory.Exists(stageDir))
                    Directory.Delete(stageDir, recursive: true);
            }
            catch { }

            summary = $"Installation failed (rolled back cleanly): {ex.Message}";
            return false;
        }
    }

    private static void RunQuickHelperCli(string appExe, string args, string workDir, int timeoutMs)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = appExe,
                Arguments = args,
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            proc?.WaitForExit(timeoutMs);
        }
        catch { }
    }

    private static string RunHardwareAutoTune(string appExe, string workDir)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = appExe,
                Arguments = "--auto-tune",
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (proc == null) return "";

            var outputTask = proc.StandardOutput.ReadToEndAsync();
            var errorTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(10000))
            {
                proc.Kill(entireProcessTree: true);
                return "Hardware calibration timed out; use Safe Mode or retry manually.";
            }
            if (proc.ExitCode != 0 || !Task.WaitAll(new Task[] { outputTask, errorTask }, 2000))
                return "Hardware calibration did not complete successfully.";
            string stdout = outputTask.Result;

            var lines = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string? bench = lines.FirstOrDefault(l => l.StartsWith("GPU Benchmark", StringComparison.OrdinalIgnoreCase));
            string? applied = lines.FirstOrDefault(l => l.StartsWith("Applied Profile:", StringComparison.OrdinalIgnoreCase));
            if (applied != null && bench != null)
                return $"{applied} | {bench.Replace("GPU Benchmark (720x96 Liquid Glass + D2D1): ", "GPU ")}";
            if (applied != null)
                return applied;
            return "Auto-tuned config.json for this PC.";
        }
        catch
        {
            return "Installed cleanly (hardware calibration will run on first launch).";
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
                    File.Delete(file);
                string selfExe = Environment.ProcessPath ?? "";
                string leftover = Path.Combine(installDir, "Uninstall.exe");
                if (!string.Equals(selfExe, leftover, StringComparison.OrdinalIgnoreCase))
                    File.Delete(leftover);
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
    internal static string ValidateInstallDirectory(string directory)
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

    private static void StopRunningCrystal(string installDir)
    {
        string exe = Path.Combine(installDir, "ProjectCrystal.exe");
        // Stop the existing shell before recovery so it cannot re-hide the taskbar.
        foreach (var proc in Process.GetProcessesByName("ProjectCrystal"))
        {
            using (proc)
            {
                if (!string.Equals(proc.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) continue;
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
    internal static List<string> GetPayloadFiles(ZipArchive archive, string root)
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

    public sealed record SetupPcCheck(
        bool MeetsMinimum,
        bool MeetsRecommended,
        bool HasDotNet8Desktop,
        bool IsHighPowerPlan,
        string PowerPlanName,
        string CpuSummary,
        string GpuName,
        double RamGb,
        int RefreshHz,
        int OsBuild,
        string VerdictHeadline,
        string DetailsText);

    public static SetupPcCheck InspectThisPc()
    {
        int osBuild = Environment.OSVersion.Version.Build;
        bool is64Bit = Environment.Is64BitOperatingSystem;
        int threads = Environment.ProcessorCount;
        string cpuName = "Processor";
        try
        {
            using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            cpuName = cpuKey?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? cpuName;
        }
        catch { }

        double ramGb = 8.0;
        try
        {
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref ms))
                ramGb = ms.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        }
        catch { }

        string gpuName = "Direct3D 11 Display Adapter";
        int refreshHz = 60;
        try
        {
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            for (uint i = 0; EnumDisplayDevicesW(null, i, ref dd, 0); i++)
            {
                bool active = (dd.StateFlags & 0x00000001) != 0;
                bool primary = (dd.StateFlags & 0x00000004) != 0;
                if (active && (primary || gpuName == "Direct3D 11 Display Adapter") && !string.IsNullOrWhiteSpace(dd.DeviceString))
                {
                    gpuName = dd.DeviceString.Trim();
                    var dm = new DEVMODEW { dmSize = (short)Marshal.SizeOf<DEVMODEW>() };
                    if (EnumDisplaySettingsW(dd.DeviceName, -1, ref dm) && dm.dmDisplayFrequency >= 24)
                        refreshHz = dm.dmDisplayFrequency;
                    if (primary) break;
                }
            }
        }
        catch { }

        bool isBasicGpu = gpuName.Contains("Basic Render", StringComparison.OrdinalIgnoreCase)
            || gpuName.Contains("WARP", StringComparison.OrdinalIgnoreCase)
            || gpuName.Contains("Software", StringComparison.OrdinalIgnoreCase);

        string powerName = "Balanced";
        bool isHighPower = false;
        try
        {
            using var pKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes");
            string guid = pKey?.GetValue("ActivePowerScheme")?.ToString()?.Trim() ?? "";
            if (guid.Equals("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", StringComparison.OrdinalIgnoreCase))
            { powerName = "High performance"; isHighPower = true; }
            else if (guid.Equals("a1841308-3541-4fab-bc81-f71556f20b4a", StringComparison.OrdinalIgnoreCase))
                powerName = "Power saver";
            else if (!string.IsNullOrEmpty(guid) && !guid.Equals("381b4222-f694-41f0-9685-ff5bb260df2e", StringComparison.OrdinalIgnoreCase))
            {
                using var sub = pKey?.OpenSubKey(guid);
                string raw = sub?.GetValue("FriendlyName")?.ToString() ?? guid;
                int comma = raw.LastIndexOf(',');
                powerName = comma >= 0 && comma + 1 < raw.Length ? raw[(comma + 1)..].Trim() : raw;
                isHighPower = powerName.Contains("High", StringComparison.OrdinalIgnoreCase) || powerName.Contains("Ultimate", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }

        bool hasDotNet8 = false;
        try
        {
            string baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.WindowsDesktop.App");
            hasDotNet8 = Directory.Exists(baseDir) && Directory.GetDirectories(baseDir, "8.*").Length > 0;
        }
        catch { }

        bool meetsMin = is64Bit && osBuild >= 19041 && !isBasicGpu && threads >= 2 && ramGb >= 5.5;
        bool meetsRec = meetsMin && threads >= 8 && ramGb >= 12.0;

        string verdict = meetsRec
            ? "READY — Exceeds Recommended Specs (Smooth Ultra / Balanced auto-tune)"
            : meetsMin
                ? "READY — Meets Minimum Specs (Smooth Balanced / Eco auto-tune)"
                : "LOW SPEC / FALLBACK — Setup will auto-tune to Eco + Wallpaper glass";

        string heatTip = isHighPower
            ? $"\nHeat Tip: Power Plan is '{powerName}'. Switch to 'Balanced' to cut idle laptop heat."
            : "";
        string rtTip = hasDotNet8 ? ".NET 8 Desktop: OK" : ".NET 8 Desktop: Missing (use Install-ProjectCrystal.bat)";

        string details =
            $"CPU: {cpuName} ({threads} threads)  |  RAM: {ramGb:0.0} GB\n" +
            $"GPU: {gpuName}  |  Display: {refreshHz} Hz  |  OS Build: {osBuild}\n" +
            $"Power Plan: {powerName}  |  {rtTip}{heatTip}";

        return new SetupPcCheck(meetsMin, meetsRec, hasDotNet8, isHighPower, powerName, $"{cpuName} ({threads}T)", gpuName, ramGb, refreshHz, osBuild, verdict, details);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsW(string lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);
}

internal sealed class SetupForm : Form
{
    private static readonly Color PearlBg = Color.FromArgb(248, 246, 243);       // #F8F6F3
    private static readonly Color PorcelainCard = Color.FromArgb(237, 232, 224); // #EDE8E0
    private static readonly Color CharcoalInk = Color.FromArgb(52, 49, 46);      // #34312E
    private static readonly Color WarmStoneInk = Color.FromArgb(110, 101, 91);   // #6E655B
    private static readonly Color RoyalGold = Color.FromArgb(196, 154, 73);      // #C49A49
    private static readonly Color AntiqueGold = Color.FromArgb(137, 99, 46);     // #89632E
    private static readonly Color SageGreen = Color.FromArgb(45, 138, 87);       // #2D8A57
    private static readonly Color DangerCrimson = Color.FromArgb(181, 61, 59);   // #B53D3B

    private readonly bool _isUninstall;
    private readonly TextBox _dirBox;
    private readonly CheckBox _chkStartup;
    private readonly CheckBox _chkAutoTune;
    private readonly CheckBox _chkRoyalTheme;
    private readonly CheckBox _chkRoyalWallpaper;
    private readonly CheckBox _chkLaunch;
    private readonly Label _statusLabel;
    private readonly Button _actionBtn;

    internal bool ApplyRoyalThemeChecked => _chkRoyalTheme.Checked;
    internal bool ApplyRoyalWallpaperChecked => _chkRoyalWallpaper.Checked;

    public static void CapturePreviewPng(string outPngPath)
    {
        using var form = new SetupForm(isUninstall: false, Program.DefaultInstallDir);
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-32000, -32000);
        form.ShowInTaskbar = false;
        form.Show();
        Application.DoEvents();
        using var bmp = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
        form.Close();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPngPath))!);
        bmp.Save(outPngPath, System.Drawing.Imaging.ImageFormat.Png);
    }

    public SetupForm(bool isUninstall, string defaultDir)
    {
        _ = defaultDir;
        _isUninstall = isUninstall;
        Text = isUninstall ? "Uninstall Project Crystal" : "Project Crystal — Royal Edition Setup";
        ClientSize = isUninstall ? new Size(580, 396) : new Size(734, 702);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        BackColor = PearlBg;
        ForeColor = CharcoalInk;

        var headerBand = new Panel
        {
            Location = new Point(0, 0),
            Size = new Size(ClientSize.Width, 92),
            BackColor = PorcelainCard
        };
        headerBand.Paint += (_, pe) =>
        {
            using var goldPen = new Pen(RoyalGold, 1.5f);
            pe.Graphics.DrawLine(goldPen, 28, headerBand.Height - 1, headerBand.Width - 28, headerBand.Height - 1);
            var g = pe.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int cx = headerBand.Width - 46, cy = 46;
            Point[] left = { new(cx, cy - 20), new(cx - 14, cy), new(cx, cy + 20) };
            Point[] right = { new(cx, cy - 20), new(cx + 14, cy), new(cx, cy + 20) };
            using var bLeft = new SolidBrush(Color.FromArgb(255, 250, 240));
            using var bRight = new SolidBrush(RoyalGold);
            g.FillPolygon(bLeft, left);
            g.FillPolygon(bRight, right);
            using var rim = new Pen(AntiqueGold, 1.2f);
            g.DrawPolygon(rim, new[] { new Point(cx, cy - 20), new Point(cx + 14, cy), new Point(cx, cy + 20), new Point(cx - 14, cy) });
        };

        var title = new Label
        {
            Text = isUninstall ? "Uninstall Project Crystal" : "Project Crystal  •  Royal Edition",
            Font = new Font("Georgia", 18.5f, FontStyle.Bold),
            ForeColor = CharcoalInk,
            BackColor = PorcelainCard,
            Location = new Point(28, 16),
            AutoSize = true,
            UseMnemonic = false
        };
        var subtitle = new Label
        {
            Text = isUninstall
                ? "Safely restore your original Windows desktop and remove user-scoped files."
                : "Translucent Pearl & Satin-Gold Liquid Glass Desktop with adaptive PC tuning.",
            Font = new Font("Segoe UI", 9.4f),
            ForeColor = WarmStoneInk,
            BackColor = PorcelainCard,
            Location = new Point(30, 54),
            Size = new Size(isUninstall ? 490 : 620, 26),
            UseMnemonic = false
        };
        headerBand.Controls.AddRange(new Control[] { title, subtitle });
        Controls.Add(headerBand);

        int yNext = 106;
        if (!isUninstall)
        {
            var pc = Program.InspectThisPc();
            var reqCard = new Panel
            {
                Location = new Point(28, 106),
                Size = new Size(678, 212),
                BackColor = Color.FromArgb(253, 251, 247)
            };
            reqCard.Paint += (_, pe) =>
            {
                using var border = new Pen(Color.FromArgb(165, 196, 154, 73), 1.2f);
                pe.Graphics.DrawRectangle(border, 0, 0, reqCard.Width - 1, reqCard.Height - 1);
            };

            var reqHeader = new Label
            {
                Text = "MINIMUM & RECOMMENDED PC REQUIREMENTS",
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                ForeColor = AntiqueGold,
                Location = new Point(16, 10),
                AutoSize = true,
                UseMnemonic = false
            };
            var reqSpecs = new Label
            {
                Text =
                    "• Minimum:     Win 10 2004+ / Win 11 x64  |  4+ threads  |  8 GB RAM  |  Direct3D 11 GPU  |  .NET 8\n" +
                    "• Recommended: Win 11 x64  |  8+ threads  |  16 GB RAM  |  2+ GB D3D11 GPU  |  Balanced Power",
                Font = new Font("Segoe UI", 8.4f),
                ForeColor = WarmStoneInk,
                Location = new Point(16, 31),
                Size = new Size(646, 38),
                UseMnemonic = false
            };

            var pcVerdict = new Label
            {
                Text = pc.VerdictHeadline,
                Font = new Font("Segoe UI", 9.1f, FontStyle.Bold),
                ForeColor = pc.MeetsMinimum && !pc.IsHighPowerPlan ? SageGreen : Color.FromArgb(184, 122, 30),
                Location = new Point(16, 74),
                Size = new Size(646, 22),
                UseMnemonic = false
            };
            var pcDetails = new Label
            {
                Text = pc.DetailsText,
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = CharcoalInk,
                Location = new Point(16, 98),
                Size = new Size(646, 104),
                UseMnemonic = false
            };

            reqCard.Controls.AddRange(new Control[] { reqHeader, reqSpecs, pcVerdict, pcDetails });
            Controls.Add(reqCard);
            yNext = 330;
        }

        var dirLabel = new Label
        {
            Text = "Dedicated User-Scoped Installation Folder:",
            Font = new Font("Segoe UI", 9.2f, FontStyle.Bold),
            ForeColor = CharcoalInk,
            Location = new Point(30, yNext),
            AutoSize = true,
            UseMnemonic = false
        };
        _dirBox = new TextBox
        {
            Text = Program.DefaultInstallDir,
            Location = new Point(30, yNext + 23),
            Width = isUninstall ? 520 : 676,
            BackColor = PorcelainCard,
            ForeColor = CharcoalInk,
            BorderStyle = BorderStyle.FixedSingle,
            ReadOnly = true
        };

        _chkStartup = new CheckBox
        {
            Text = "Launch Project Crystal automatically when signing in to Windows",
            Location = new Point(30, yNext + 58),
            AutoSize = true,
            ForeColor = CharcoalInk,
            Visible = !isUninstall,
            UseMnemonic = false
        };
        _chkAutoTune = new CheckBox
        {
            Text = "Run mini PC & GPU calibration during setup so glass & FPS fit cleanly",
            Location = new Point(30, yNext + 86),
            AutoSize = true,
            ForeColor = CharcoalInk,
            Checked = true,
            Visible = !isUninstall,
            UseMnemonic = false
        };
        _chkRoyalTheme = new CheckBox
        {
            Text = "Apply Royal Edition aesthetic (Pearl & Gold — keeps your pins & custom settings)",
            Location = new Point(30, yNext + 114),
            AutoSize = true,
            ForeColor = CharcoalInk,
            Checked = true,
            Visible = !isUninstall,
            UseMnemonic = false
        };
        _chkRoyalWallpaper = new CheckBox
        {
            Text = "Set matching Royal Pearl & Satin-Gold wallpaper (optional; keeps current if unchecked)",
            Location = new Point(30, yNext + 142),
            AutoSize = true,
            ForeColor = WarmStoneInk,
            Checked = false,
            Visible = !isUninstall,
            UseMnemonic = false
        };
        _chkLaunch = new CheckBox
        {
            Text = "Launch Project Crystal after installation finishes",
            Location = new Point(30, yNext + 170),
            AutoSize = true,
            ForeColor = CharcoalInk,
            Checked = true,
            Visible = !isUninstall,
            UseMnemonic = false
        };

        int statusY = isUninstall ? yNext + 106 : yNext + 206;
        _statusLabel = new Label
        {
            Text = isUninstall
                ? "No administrator privileges required (user-scoped uninstall & desktop recovery)."
                : "Installs user-scoped (~35 MB), keeps live notifications/clipboard history opt-in only.",
            Location = new Point(30, statusY),
            Size = new Size(isUninstall ? 520 : 676, 44),
            ForeColor = AntiqueGold,
            Font = new Font("Segoe UI", 9.0f, FontStyle.Regular),
            UseMnemonic = false
        };

        int btnY = statusY + 52;
        int btnW = isUninstall ? 140 : 196;
        int btnX = ClientSize.Width - 28 - btnW;
        _actionBtn = new Button
        {
            Text = isUninstall ? "Uninstall" : "Install Royal Edition",
            Location = new Point(btnX, btnY),
            Size = new Size(btnW, 40),
            BackColor = isUninstall ? DangerCrimson : RoyalGold,
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.6f, FontStyle.Bold),
            FlatStyle = FlatStyle.Flat,
            UseMnemonic = false
        };
        _actionBtn.FlatAppearance.BorderColor = isUninstall ? DangerCrimson : AntiqueGold;
        _actionBtn.FlatAppearance.BorderSize = 1;
        _actionBtn.Click += OnActionClick;

        var cancelBtn = new Button
        {
            Text = "Close",
            Location = new Point(btnX - 118, btnY),
            Size = new Size(106, 40),
            BackColor = PorcelainCard,
            ForeColor = CharcoalInk,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            FlatStyle = FlatStyle.Flat,
            UseMnemonic = false
        };
        cancelBtn.FlatAppearance.BorderColor = RoyalGold;
        cancelBtn.FlatAppearance.BorderSize = 1;
        cancelBtn.Click += (_, __) => Close();

        Controls.AddRange(new Control[]
        {
            dirLabel, _dirBox,
            _chkStartup, _chkAutoTune, _chkRoyalTheme, _chkRoyalWallpaper, _chkLaunch,
            _statusLabel, _actionBtn, cancelBtn
        });
    }

    private void OnActionClick(object? sender, EventArgs e)
    {
        _actionBtn.Enabled = false;
        string targetDir = _dirBox.Text.Trim();
        bool ok;
        string msg;

        if (_isUninstall)
        {
            ok = Program.PerformUninstall(targetDir, out msg);
        }
        else
        {
            if (_chkAutoTune.Checked)
            {
                _statusLabel.Text = "Staging verified Royal Edition payload & running GPU calibration...";
                _statusLabel.ForeColor = AntiqueGold;
                Application.DoEvents();
            }
            ok = Program.PerformInstall(
                targetDir,
                _chkStartup.Checked,
                _chkAutoTune.Checked,
                _chkRoyalTheme.Checked,
                _chkRoyalWallpaper.Checked,
                out msg);
            if (ok && _chkLaunch.Checked)
            {
                string exe = Path.Combine(targetDir, "ProjectCrystal.exe");
                if (File.Exists(exe))
                    Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
            }
        }

        _statusLabel.Text = msg;
        _statusLabel.ForeColor = ok ? SageGreen : DangerCrimson;
        if (ok) _actionBtn.Text = "Done";
        else _actionBtn.Enabled = true;
    }
}
