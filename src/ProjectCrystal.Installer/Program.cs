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
        bool createStartup = args.Any(a => a.Equals("--startup", StringComparison.OrdinalIgnoreCase));
        bool runAutoTune = !args.Any(a => a.Equals("--no-auto-tune", StringComparison.OrdinalIgnoreCase));

        if (silent)
        {
            if (uninstall)
                return PerformUninstall(customDir ?? DefaultInstallDir, out _) ? 0 : 1;
            else
                return PerformInstall(customDir ?? DefaultInstallDir, createStartup, runAutoTune, out _) ? 0 : 1;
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
        PerformInstall(installDir, enableStartup, runAutoTune: true, out summary);

    public static bool PerformInstall(string installDir, bool enableStartup, bool runAutoTune, out string summary)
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
            StopRunningCrystal(installDir);
            Directory.CreateDirectory(installDir);
            archive.ExtractToDirectory(installDir, overwriteFiles: true);

            string selfExe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ProjectCrystalSetup.exe");
            string uninstallerPath = Path.Combine(installDir, "Uninstall.exe");
            if (!string.Equals(selfExe, uninstallerPath, StringComparison.OrdinalIgnoreCase) && File.Exists(selfExe))
                File.Copy(selfExe, uninstallerPath, overwrite: true);

            string appExe = Path.Combine(installDir, "ProjectCrystal.exe");
            Directory.CreateDirectory(StartMenuFolder);
            CreateShortcut(Path.Combine(StartMenuFolder, "Project Crystal.lnk"), appExe, "", installDir, "Project Crystal Liquid Glass Desktop");
            CreateShortcut(Path.Combine(StartMenuFolder, "Project Crystal (Safe Mode).lnk"), appExe, "--safe-mode", installDir, "Start Project Crystal in Safe Recovery Mode");
            CreateShortcut(Path.Combine(StartMenuFolder, "Restore Windows Desktop.lnk"), appExe, "--restore-desktop", installDir, "Restore Windows Taskbar and Desktop Work Area");
            CreateShortcut(Path.Combine(StartMenuFolder, "Uninstall Project Crystal.lnk"), uninstallerPath, "--uninstall", installDir, "Uninstall Project Crystal");

            using (var runKey = Registry.CurrentUser.CreateSubKey(StartupRegPath))
            {
                if (enableStartup)
                    runKey.SetValue("ProjectCrystal", $"\"{appExe}\"");
                else
                    runKey.DeleteValue("ProjectCrystal", throwOnMissingValue: false);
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

            string tuneNote = "";
            if (runAutoTune && File.Exists(appExe))
                tuneNote = RunHardwareAutoTune(appExe, installDir);

            summary = string.IsNullOrWhiteSpace(tuneNote)
                ? $"Installed successfully to {installDir}"
                : $"Installed to {installDir}\n{tuneNote}";
            return true;
        }
        catch (Exception ex)
        {
            summary = $"Installation failed: {ex.Message}";
            return false;
        }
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
                    if (File.Exists(file)) File.Delete(file);
                string selfExe = Environment.ProcessPath ?? "";
                string leftover = Path.Combine(installDir, "Uninstall.exe");
                if (!string.Equals(selfExe, leftover, StringComparison.OrdinalIgnoreCase))
                    File.Delete(leftover);
            }

            using (var runKey = Registry.CurrentUser.OpenSubKey(StartupRegPath, writable: true))
                runKey?.DeleteValue("ProjectCrystal", throwOnMissingValue: false);

            Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false);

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

    private static void StopRunningCrystal(string installDir)
    {
        string exe = Path.Combine(installDir, "ProjectCrystal.exe");
        // Stop the existing shell before recovery so it cannot re-hide the taskbar.
        using var current = Process.GetCurrentProcess();
        foreach (var proc in Process.GetProcessesByName("ProjectCrystal"))
        {
            using (proc)
            {
                if (proc.HasExited || proc.SessionId != current.SessionId) continue;
                if (!string.Equals(proc.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) continue;
                if (!proc.HasExited)
                {
                    proc.Kill();
                    if (!proc.WaitForExit(5000))
                        throw new IOException("Project Crystal did not stop.");
                }
            }
        }
        // Older versions force native taskbar defaults even without a saved session.
        string stateDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProjectCrystal");
        bool needsRecovery = File.Exists(Path.Combine(stateDir, "taskbar_backup.json"))
                          || File.Exists(Path.Combine(stateDir, "session.lock"));
        if (needsRecovery && File.Exists(exe))
        {
            using var recovery = Process.Start(new ProcessStartInfo
            {
                FileName = exe, Arguments = "--restore-desktop --if-backed-up",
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
            ? $"\nHeat Tip: Windows Power Plan is '{powerName}'. Switch Windows to 'Balanced' to reduce idle laptop heat."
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
    private readonly bool _isUninstall;
    private readonly TextBox _dirBox;
    private readonly CheckBox _chkStartup;
    private readonly CheckBox _chkAutoTune;
    private readonly CheckBox _chkLaunch;
    private readonly Label _statusLabel;
    private readonly Button _actionBtn;

    public SetupForm(bool isUninstall, string defaultDir)
    {
        _isUninstall = isUninstall;
        Text = isUninstall ? "Uninstall Project Crystal" : "Project Crystal Setup & PC Check";
        Size = isUninstall ? new Size(560, 390) : new Size(650, 595);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        BackColor = Color.FromArgb(18, 22, 32);
        ForeColor = Color.White;

        var title = new Label
        {
            Text = isUninstall ? "Uninstall Project Crystal" : "Install Project Crystal 1.0",
            Font = new Font("Segoe UI", 18, FontStyle.Bold),
            Location = new Point(28, 18),
            AutoSize = true
        };
        var subtitle = new Label
        {
            Text = isUninstall
                ? "Safely remove Project Crystal and restore original Windows desktop & taskbar settings."
                : "macOS-inspired Liquid Glass Desktop Environment with automatic per-PC GPU calibration.",
            Font = new Font("Segoe UI", 9.8f),
            ForeColor = Color.FromArgb(190, 205, 225),
            Location = new Point(30, 56),
            Size = new Size(isUninstall ? 490 : 585, 36)
        };

        int yNext = 104;
        if (!isUninstall)
        {
            var pc = Program.InspectThisPc();
            var reqCard = new Panel
            {
                Location = new Point(28, 98),
                Size = new Size(580, 174),
                BackColor = Color.FromArgb(25, 31, 46),
                BorderStyle = BorderStyle.FixedSingle
            };

            var reqHeader = new Label
            {
                Text = "Minimum & Recommended PC Requirements",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(135, 200, 255),
                Location = new Point(12, 8),
                AutoSize = true
            };
            var reqSpecs = new Label
            {
                Text =
                    "• Minimum:     Win 10 2004+ / Win 11 x64  |  4+ CPU threads  |  8 GB RAM  |  Direct3D 11 GPU  |  .NET 8 Desktop\n" +
                    "• Recommended: Win 11 x64  |  8+ CPU threads  |  16 GB RAM  |  2+ GB D3D11 GPU  |  Balanced Power Plan",
                Font = new Font("Segoe UI", 8.6f),
                ForeColor = Color.FromArgb(205, 215, 230),
                Location = new Point(12, 29),
                Size = new Size(556, 36)
            };

            var pcVerdict = new Label
            {
                Text = pc.VerdictHeadline,
                Font = new Font("Segoe UI", 9.4f, FontStyle.Bold),
                ForeColor = pc.MeetsMinimum && !pc.IsHighPowerPlan
                    ? Color.FromArgb(120, 235, 165)
                    : Color.FromArgb(255, 205, 110),
                Location = new Point(12, 70),
                Size = new Size(556, 20)
            };
            var pcDetails = new Label
            {
                Text = pc.DetailsText,
                Font = new Font("Segoe UI", 8.7f),
                ForeColor = Color.FromArgb(185, 200, 220),
                Location = new Point(12, 94),
                Size = new Size(556, 72)
            };

            reqCard.Controls.AddRange(new Control[] { reqHeader, reqSpecs, pcVerdict, pcDetails });
            Controls.Add(reqCard);
            yNext = 286;
        }

        var dirLabel = new Label { Text = "Installation Directory:", Location = new Point(30, yNext), AutoSize = true };
        _dirBox = new TextBox
        {
            Text = Program.DefaultInstallDir,
            Location = new Point(30, yNext + 24),
            Width = isUninstall ? 480 : 576,
            BackColor = Color.FromArgb(30, 36, 50),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            ReadOnly = true
        };

        _chkStartup = new CheckBox
        {
            Text = "Launch Project Crystal automatically when signing in to Windows",
            Location = new Point(30, yNext + 62),
            AutoSize = true,
            Visible = !isUninstall
        };
        _chkAutoTune = new CheckBox
        {
            Text = "Run mini PC & GPU calibration during setup so glass & FPS fit this laptop cleanly",
            Location = new Point(30, yNext + 88),
            AutoSize = true,
            Checked = true,
            Visible = !isUninstall
        };
        _chkLaunch = new CheckBox
        {
            Text = "Launch Project Crystal after installation finishes",
            Location = new Point(30, yNext + 114),
            AutoSize = true,
            Checked = true,
            Visible = !isUninstall
        };

        int statusY = isUninstall ? yNext + 134 : yNext + 148;
        _statusLabel = new Label
        {
            Text = isUninstall
                ? "No administrator privileges required (user-scoped install)."
                : "Setup installs user-scoped (~28 MB) and tunes config.json for cool, lag-free rendering.",
            Location = new Point(30, statusY),
            Size = new Size(isUninstall ? 480 : 576, 46),
            ForeColor = Color.FromArgb(130, 200, 255)
        };

        int btnY = statusY + 54;
        int btnX = isUninstall ? 370 : 466;
        _actionBtn = new Button
        {
            Text = isUninstall ? "Uninstall" : "Install & Tune",
            Location = new Point(btnX, btnY),
            Size = new Size(140, 36),
            BackColor = isUninstall ? Color.FromArgb(195, 58, 64) : Color.FromArgb(46, 150, 240),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        _actionBtn.Click += OnActionClick;

        var cancelBtn = new Button
        {
            Text = "Close",
            Location = new Point(btnX - 114, btnY),
            Size = new Size(100, 36),
            BackColor = Color.FromArgb(42, 48, 64),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        cancelBtn.Click += (_, __) => Close();

        Controls.AddRange(new Control[] { title, subtitle, dirLabel, _dirBox, _chkStartup, _chkAutoTune, _chkLaunch, _statusLabel, _actionBtn, cancelBtn });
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
                _statusLabel.Text = "Installing files and running live GPU benchmark calibration for this PC...";
                _statusLabel.ForeColor = Color.FromArgb(130, 200, 255);
                Application.DoEvents();
            }
            ok = Program.PerformInstall(targetDir, _chkStartup.Checked, _chkAutoTune.Checked, out msg);
            if (ok && _chkLaunch.Checked)
            {
                string exe = Path.Combine(targetDir, "ProjectCrystal.exe");
                if (File.Exists(exe))
                    Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
            }
        }

        _statusLabel.Text = msg;
        _statusLabel.ForeColor = ok ? Color.LightGreen : Color.OrangeRed;
        if (ok) _actionBtn.Text = "Done";
        else _actionBtn.Enabled = true;
    }
}
