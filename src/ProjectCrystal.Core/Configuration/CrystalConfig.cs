using System.Text.Json.Serialization;

namespace ProjectCrystal.Core.Configuration;

public enum ThemeAppearance { Auto, Light, Dark, Royal }
public enum GlassMaterialPreset { CrystalClear, LiquidMercury, FrostedQuartz, ObsidianGlass, SapphirePrism, RoyalEdition, Custom }
public enum CaptureBackendMode { LiveDesktopWgc, WallpaperComposited }
public enum DockPosition { Bottom, Left, Right }
public enum MenuBarMonitorMode { PrimaryOnly, AllMonitors }
public enum QualityPreset { Auto, Ultra, Balanced, Eco }
public enum ShellOperatingMode { SafeDesktop, AdvancedShellIntegration }
public enum WindowsTaskbarMode { AutoHideAndReplace, WindowsAutoHideOnly, KeepVisible }
public enum ReducedMotionMode { FollowWindows, AlwaysReduce, AlwaysFull }
public enum HotCornerAction
{
    None,
    Expose,
    Launcher,
    ControlCenter,
    NotificationCenter,
    ShowDesktop,
    ClipboardHistory,
    Screenshot,
    PowerVibes,
    ToggleTheme,
    GlassLab,
    AppSwitcher,
    ColorPicker,
    ToggleKeepAwake,
    PinActiveWindow
}

public sealed class CrystalConfig
{
    public int SchemaVersion { get; set; } = 3;
    public AppearanceConfig Appearance { get; set; } = new();
    public GlassMaterialConfig Glass { get; set; } = new();
    public DockConfig Dock { get; set; } = new();
    public MenuBarConfig MenuBar { get; set; } = new();
    public WidgetsConfig Widgets { get; set; } = new();
    public NotificationConfig Notifications { get; set; } = new();
    public WindowManagementConfig WindowManagement { get; set; } = new();
    public PerformanceConfig Performance { get; set; } = new();
    public ShellModeConfig ShellMode { get; set; } = new();
    public AccessibilityConfig Accessibility { get; set; } = new();

    public CrystalConfig Clone()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(this);
        return System.Text.Json.JsonSerializer.Deserialize<CrystalConfig>(json) ?? new CrystalConfig();
    }
}

public sealed class AppearanceConfig
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ThemeAppearance Theme { get; set; } = ThemeAppearance.Royal;
    public string AccentColorHex { get; set; } = "#C49A49";
    public bool FollowWindowsAccent { get; set; } = false;
    public bool DynamicWallpaperTinting { get; set; } = true;
    public float UiScale { get; set; } = 1.0f;
}

public sealed class GlassMaterialConfig
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public GlassMaterialPreset Preset { get; set; } = GlassMaterialPreset.RoyalEdition;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CaptureBackendMode CaptureBackend { get; set; } = CaptureBackendMode.WallpaperComposited;

    public float Transparency { get; set; } = 0.86f;          // Luminous porcelain pearl glass interior
    public float RefractionIntensity { get; set; } = 1.35f;   // Refined optical rim bending
    public float DistortionStrength { get; set; } = 1.05f;
    public float Magnification { get; set; } = 1.04f;
    public float BlurRadius { get; set; } = 2.40f;            // Silky porcelain crystal diffusion
    public float ChromaticAberration { get; set; } = 0.35f;
    public string GlassTintHex { get; set; } = "#F8F6F3";
    public float TintOpacity { get; set; } = 0.24f;           // 60-70% pearl white visual balance
    public float ReflectionIntensity { get; set; } = 1.40f;   // Soft warm gold/white highlights
    public float EdgeLighting { get; set; } = 1.35f;          // Champagne & Royal Gold edge glint
    public float Depth { get; set; } = 1.00f;
    public float AnimationSpeed { get; set; } = 1.0f;
}

public sealed class DockConfig
{
    public bool Enabled { get; set; } = true;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DockPosition Position { get; set; } = DockPosition.Bottom;
    public float IconSize { get; set; } = 48f;
    public float MagnificationScale { get; set; } = 1.52f;
    public float MagnificationSpread { get; set; } = 135f;
    public bool AutoHide { get; set; } = true;
    public int AutoHideDelayMs { get; set; } = 650;
    public int RevealSensitivityPx { get; set; } = 8;
    public bool ShowRecentApps { get; set; } = true;
    public bool ShowSeparators { get; set; } = true;
    public bool ShowRunningIndicators { get; set; } = true;
    public float AnimationSpeed { get; set; } = 1.0f;
    public List<PinnedAppEntry> PinnedApps { get; set; } = new();
    public List<DockStackEntry> Stacks { get; set; } = new()
    {
        new DockStackEntry { Id = "downloads", Name = "Downloads", FolderPath = "%USERPROFILE%\\Downloads", Enabled = true }
    };
}

public sealed class PinnedAppEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    public string Arguments { get; set; } = "";
    public bool IsUwp { get; set; }
}

public sealed class DockStackEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string FolderPath { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class MenuBarConfig
{
    public bool Enabled { get; set; } = true;
    public bool AutoHide { get; set; } = true;
    public int AutoHideDelayMs { get; set; } = 550;
    public int RevealSensitivityPx { get; set; } = 6;
    public int Height { get; set; } = 32;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MenuBarMonitorMode MonitorMode { get; set; } = MenuBarMonitorMode.AllMonitors;
    public bool ShowActiveApp { get; set; } = true;
    public bool ShowMediaPill { get; set; } = true;
    public bool ShowNetwork { get; set; } = true;
    public bool ShowBluetooth { get; set; } = true;
    public bool ShowBattery { get; set; } = true;
    public bool ShowVolume { get; set; } = true;
    public bool ShowSeconds { get; set; } = false;
    public bool Use24HourClock { get; set; } = false;
}

public sealed class WidgetsConfig
{
    public bool Enabled { get; set; } = true;
    public string WeatherLocation { get; set; } = "Auto";
    public bool UseFahrenheit { get; set; } = false;
    public string QuickNoteText { get; set; } = "Crystal Scratchpad\n• Click Paste or type to jot ideas\n• Drag any widget freely on desktop";
    public List<WidgetPlacement> Items { get; set; } = new()
    {
        new WidgetPlacement { Id = "clock", Title = "Clock & Date", Kind = WidgetKind.Clock, Enabled = true, X = 36, Y = 56, Width = 280, Height = 128 },
        new WidgetPlacement { Id = "weather", Title = "Weather", Kind = WidgetKind.Weather, Enabled = true, X = 36, Y = 198, Width = 280, Height = 144 },
        new WidgetPlacement { Id = "telemetry", Title = "System Monitor", Kind = WidgetKind.Telemetry, Enabled = true, X = 36, Y = 356, Width = 280, Height = 184 },
        new WidgetPlacement { Id = "media", Title = "Now Playing", Kind = WidgetKind.Media, Enabled = true, X = 36, Y = 554, Width = 280, Height = 124 },
        new WidgetPlacement { Id = "calendar", Title = "Calendar", Kind = WidgetKind.Calendar, Enabled = false, X = 332, Y = 56, Width = 272, Height = 228 },
        new WidgetPlacement { Id = "note", Title = "Quick Notes", Kind = WidgetKind.Note, Enabled = false, X = 332, Y = 300, Width = 272, Height = 172 }
    };
}

public enum WidgetKind { Clock, Calendar, Weather, Telemetry, Media, Note }

public sealed class WidgetPlacement
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public WidgetKind Kind { get; set; }
    public bool Enabled { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int MonitorIndex { get; set; }
}

public sealed class NotificationConfig
{
    public bool Enabled { get; set; } = false;                // Privacy-first opt-in
    public bool DoNotDisturb { get; set; } = false;
    public bool GroupByApp { get; set; } = true;
    public bool ShowLiveBanners { get; set; } = false;        // Privacy-first opt-in
    public int MaxHistoryCount { get; set; } = 30;
}

public sealed class WindowManagementConfig
{
    public bool EnableHotkeys { get; set; } = true;
    public string LauncherShortcut { get; set; } = "Alt+Space";
    public string ExposeShortcut { get; set; } = "Ctrl+Alt+Up";
    public string ControlCenterShortcut { get; set; } = "Ctrl+Alt+C";
    public string NotificationCenterShortcut { get; set; } = "Ctrl+Alt+N";
    public string ClipboardShortcut { get; set; } = "Ctrl+Alt+V";
    public string ScreenshotShortcut { get; set; } = "Ctrl+Alt+S";
    public string AppSwitcherShortcut { get; set; } = "Ctrl+Alt+Tab";
    public string ColorPickerShortcut { get; set; } = "Ctrl+Alt+P";
    public string PinWindowShortcut { get; set; } = "Ctrl+Alt+T";
    public string KeepAwakeShortcut { get; set; } = "Ctrl+Alt+A";
    public string SnapLeftShortcut { get; set; } = "Ctrl+Alt+Left";
    public string SnapRightShortcut { get; set; } = "Ctrl+Alt+Right";
    public string SnapMaximizeShortcut { get; set; } = "Ctrl+Alt+M";
    public bool ReserveDesktopWorkArea { get; set; } = false;
    public bool EnableSnapBarOnDrag { get; set; } = true;
    public bool EnableClipboardHistory { get; set; } = false; // Privacy-first opt-in
    public HotCornersConfig HotCorners { get; set; } = new();
}

public sealed class HotCornersConfig
{
    public bool Enabled { get; set; } = true;
    public int TriggerBandPx { get; set; } = 10;
    public int DwellMs { get; set; } = 260;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public HotCornerAction TopLeft { get; set; } = HotCornerAction.Expose;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public HotCornerAction TopRight { get; set; } = HotCornerAction.None;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public HotCornerAction BottomLeft { get; set; } = HotCornerAction.None;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public HotCornerAction BottomRight { get; set; } = HotCornerAction.ShowDesktop;
}

public sealed class PerformanceConfig
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public QualityPreset Quality { get; set; } = QualityPreset.Auto;
    public int TargetFps { get; set; } = 60;
    public int CaptureRateFps { get; set; } = 60;
    public bool PauseWhenIdle { get; set; } = true;
    public bool PauseWhenFullscreenGame { get; set; } = true;
    public int MetricsPollIntervalMs { get; set; } = 1500;
    public bool AutoTuneOnFirstRun { get; set; } = true;
    public bool HasCompletedAutoTune { get; set; } = false;
    public double LastMeasuredGlassMs { get; set; } = 0.0;
    public string LastAutoTuneSummary { get; set; } = "";
}

public sealed class ShellModeConfig
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ShellOperatingMode Mode { get; set; } = ShellOperatingMode.SafeDesktop;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public WindowsTaskbarMode TaskbarMode { get; set; } = WindowsTaskbarMode.KeepVisible;
    public bool AutoHideWindowsTaskbar { get; set; } = false;
    public bool StartWithWindows { get; set; } = false;
}

public sealed class AccessibilityConfig
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ReducedMotionMode MotionMode { get; set; } = ReducedMotionMode.FollowWindows;
    public bool HighVisibilityEdges { get; set; } = false;
    public bool EnforceMinimumTextContrast { get; set; } = true;
}
