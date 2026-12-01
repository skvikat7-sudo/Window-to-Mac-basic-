using System.Runtime.InteropServices;
using Microsoft.Win32;
using ProjectCrystal.Core.Configuration;

namespace ProjectCrystal.Core.Diagnostics;

public enum HardwareTier { BelowMinimum, MinimumEco, SmoothBalanced, EnthusiastUltra }

public sealed record SystemRequirementsEvaluation(
    bool MeetsMinimumRequirements,
    bool MeetsRecommendedRequirements,
    HardwareTier Tier,
    int OsBuildNumber,
    bool Is64BitOs,
    bool IsSoftwareGpu,
    string PowerPlanName,
    bool IsHighPerformancePowerPlan,
    IReadOnlyList<string> Warnings);

public sealed record HardwareProfile(
    string OsCaption,
    string OsBuild,
    string WindowsEditionId,
    bool SupportsShellLauncher,
    string CpuName,
    int LogicalProcessors,
    double TotalRamGb,
    string GpuName,
    double GpuDedicatedOrAdapterMb,
    int PrimaryWidth,
    int PrimaryHeight,
    int RefreshRateHz,
    QualityPreset RecommendedQuality
);

public static class HardwareInspector
{
    public const string MinimumRequirementsText =
        "Windows 10 (Build 19041+) / Windows 11 64-bit | 4+ CPU threads | 8 GB RAM (6 GB min) | Direct3D 11 Hardware GPU | .NET 8 Desktop Runtime";

    public const string RecommendedRequirementsText =
        "Windows 11 64-bit | 8+ CPU threads | 16 GB RAM | Intel Iris Xe / AMD Radeon / NVIDIA GTX-RTX GPU | Balanced Power Plan (cooler thermals)";

    private const int ENUM_CURRENT_SETTINGS = -1;

    [DllImport("kernel32.dll")]
    private static extern bool GetPhysicallyInstalledSystemMemory(out long totalMemoryInKilobytes);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    public static int DetectPrimaryRefreshRateHz(int fallbackHz = 60)
    {
        try
        {
            var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency >= 30 && dm.dmDisplayFrequency <= 360)
                return (int)dm.dmDisplayFrequency;
        }
        catch { }
        return fallbackHz;
    }

    public static (string Guid, string Name, bool IsHighPerformance) GetActivePowerPlanInfo()
    {
        try
        {
            const string schemesPath = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";
            using var root = Registry.LocalMachine.OpenSubKey(schemesPath);
            string guid = root?.GetValue("ActivePowerScheme")?.ToString()?.Trim() ?? "";
            if (string.IsNullOrEmpty(guid))
                return ("", "Unknown", false);

            if (guid.Equals("381b4222-f694-41f0-9685-ff5bb260df2e", StringComparison.OrdinalIgnoreCase))
                return (guid, "Balanced", false);
            if (guid.Equals("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", StringComparison.OrdinalIgnoreCase))
                return (guid, "High performance", true);
            if (guid.Equals("a1841308-3541-4fab-bc81-f71556f20b4a", StringComparison.OrdinalIgnoreCase))
                return (guid, "Power saver", false);

            using var sub = root?.OpenSubKey(guid);
            string rawName = sub?.GetValue("FriendlyName")?.ToString() ?? guid;
            int commaIdx = rawName.LastIndexOf(',');
            string friendly = commaIdx >= 0 && commaIdx + 1 < rawName.Length ? rawName[(commaIdx + 1)..].Trim() : rawName;
            bool isHigh = friendly.Contains("High", StringComparison.OrdinalIgnoreCase) || friendly.Contains("Ultimate", StringComparison.OrdinalIgnoreCase);
            return (guid, string.IsNullOrWhiteSpace(friendly) ? guid : friendly, isHigh);
        }
        catch
        {
            return ("", "Balanced", false);
        }
    }

    public static SystemRequirementsEvaluation EvaluateRequirements(HardwareProfile profile, ulong dedicatedVramMb = 0, bool isSoftwareGpu = false)
    {
        int osBuildNum = Environment.OSVersion.Version.Build;
        bool is64Bit = Environment.Is64BitOperatingSystem;
        bool isBasicGpu = isSoftwareGpu
            || profile.GpuName.Contains("Basic Render", StringComparison.OrdinalIgnoreCase)
            || profile.GpuName.Contains("WARP", StringComparison.OrdinalIgnoreCase)
            || profile.GpuName.Contains("Software", StringComparison.OrdinalIgnoreCase);

        var (_, powerName, isHighPower) = GetActivePowerPlanInfo();
        var warnings = new List<string>();

        if (!is64Bit || osBuildNum < 19041)
            warnings.Add($"OS build ({osBuildNum}) is older than Windows 10 2004 (19041) x64; Live WGC glass may be limited.");
        if (isBasicGpu)
            warnings.Add("Software/Basic Display Adapter detected — Eco + Wallpaper Composited glass mode is required.");
        if (profile.LogicalProcessors < 4)
            warnings.Add($"Only {profile.LogicalProcessors} CPU thread(s) detected (4+ required for smooth background capture); Eco mode recommended.");
        if (profile.TotalRamGb < 7.5)
            warnings.Add($"Installed RAM ({profile.TotalRamGb:0.0} GB) is below 8 GB minimum; heavy widgets & snapshot caching should stay minimal.");
        if (isHighPower)
            warnings.Add("Windows Power Plan is 'High performance' — switching Windows to 'Balanced' cuts idle boost heat significantly while preserving 60 FPS glass.");

        bool meetsMin = is64Bit && osBuildNum >= 19041 && !isBasicGpu && profile.LogicalProcessors >= 2 && profile.TotalRamGb >= 5.5;
        bool meetsRec = meetsMin && profile.LogicalProcessors >= 8 && profile.TotalRamGb >= 12.0;

        HardwareTier tier = !meetsMin || isBasicGpu
            ? (isBasicGpu || profile.TotalRamGb < 5.5 ? HardwareTier.BelowMinimum : HardwareTier.MinimumEco)
            : (dedicatedVramMb >= 1536 && profile.LogicalProcessors >= 8 && profile.TotalRamGb >= 12.0
                ? HardwareTier.EnthusiastUltra
                : (profile.LogicalProcessors >= 4 && profile.TotalRamGb >= 7.5
                    ? HardwareTier.SmoothBalanced
                    : HardwareTier.MinimumEco));

        return new SystemRequirementsEvaluation(
            meetsMin,
            meetsRec,
            tier,
            osBuildNum,
            is64Bit,
            isBasicGpu,
            powerName,
            isHighPower,
            warnings);
    }

    public static HardwareProfile Inspect(string gpuDescription = "Direct3D 11 Hardware Adapter", double gpuMb = 2048, int width = 1920, int height = 1080, int refreshHz = 60)
    {
        string osBuild = Environment.OSVersion.Version.Build.ToString();
        string editionId = "Unknown";
        string osCaption = Environment.OSVersion.VersionString;
        string cpuName = "Unknown Processor";

        try
        {
            using var ntKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (ntKey != null)
            {
                editionId = ntKey.GetValue("EditionID")?.ToString() ?? editionId;
                string displayVer = ntKey.GetValue("DisplayVersion")?.ToString() ?? "";
                string currentBuild = ntKey.GetValue("CurrentBuild")?.ToString() ?? osBuild;
                osBuild = string.IsNullOrEmpty(displayVer) ? currentBuild : $"{displayVer} (Build {currentBuild})";
                int buildNum = int.TryParse(currentBuild, out int bn) ? bn : Environment.OSVersion.Version.Build;
                string winGen = buildNum >= 22000 ? "Windows 11" : "Windows 10";
                osCaption = $"{winGen} {editionId}";
            }

            using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            cpuName = cpuKey?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? cpuName;
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("Hardware", $"Registry hardware inspection partial: {ex.Message}");
        }

        double ramGb = 8.0;
        try
        {
            if (GetPhysicallyInstalledSystemMemory(out long kb) && kb > 0)
                ramGb = Math.Round(kb / (1024.0 * 1024.0), 2);
        }
        catch { }

        bool supportsShellLauncher = editionId.Contains("Enterprise", StringComparison.OrdinalIgnoreCase)
            || editionId.Contains("Education", StringComparison.OrdinalIgnoreCase)
            || editionId.Contains("IoT", StringComparison.OrdinalIgnoreCase);

        bool isBasicGpu = gpuDescription.Contains("Basic Render", StringComparison.OrdinalIgnoreCase)
            || gpuDescription.Contains("Software", StringComparison.OrdinalIgnoreCase);
        bool isIntegratedIntel = gpuDescription.Contains("Intel", StringComparison.OrdinalIgnoreCase)
            && !gpuDescription.Contains("Arc", StringComparison.OrdinalIgnoreCase);

        QualityPreset recommended = isBasicGpu || ramGb < 6.0 || Environment.ProcessorCount < 4
            ? QualityPreset.Eco
            : (!isIntegratedIntel
               && (gpuDescription.Contains("RTX", StringComparison.OrdinalIgnoreCase)
                   || gpuDescription.Contains("RX ", StringComparison.OrdinalIgnoreCase)
                   || (Environment.ProcessorCount >= 8 && ramGb >= 12.0)))
                ? QualityPreset.Ultra
                : QualityPreset.Balanced;

        return new HardwareProfile(
            osCaption,
            osBuild,
            editionId,
            supportsShellLauncher,
            cpuName,
            Environment.ProcessorCount,
            ramGb,
            gpuDescription,
            gpuMb,
            width,
            height,
            refreshHz,
            recommended);
    }
}
