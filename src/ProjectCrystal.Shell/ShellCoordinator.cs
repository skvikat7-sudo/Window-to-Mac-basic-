using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Core.Models;
using ProjectCrystal.Core.Power;
using ProjectCrystal.Core.WindowManagement;
using ProjectCrystal.Native.Apps;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Native.Interop;
using ProjectCrystal.Native.System;
using ProjectCrystal.Native.WindowManagement;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Rendering.UI;
using ProjectCrystal.Shell.Surfaces;
using Vortice.DirectWrite;
using Color4 = Vortice.Mathematics.Color4;

namespace ProjectCrystal.Shell;

internal sealed class HotkeyMessageWindow : NativeWindow, IDisposable
{
    public event Action<int>? HotkeyPressed;
    public HotkeyMessageWindow() => CreateHandle(new CreateParams());
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Win32Interop.WM_HOTKEY)
        {
            HotkeyPressed?.Invoke(m.WParam.ToInt32());
            return;
        }
        base.WndProc(ref m);
    }
    public void Dispose() => DestroyHandle();
}

public sealed class ShellCoordinator : IDisposable
{
    private readonly ConfigManager _configMgr;
    private readonly RecoveryGuard _recoveryGuard;
    private readonly bool _safeMode;

    private readonly GpuDeviceContext _gpu;
    private readonly HardwareProfile _hardware;
    private readonly WgcDesktopCaptureService _backdrop;
    private readonly InstalledAppsService _appsSvc = new();
    private readonly CoreAudioService _audioSvc = new();
    private readonly DisplayBrightnessService _displaySvc = new();
    private readonly NetworkRadioService _networkSvc = new();
    private readonly MediaSessionService _mediaSvc = new();
    private readonly NotificationService _notifSvc = new();
    private readonly SystemMetricsService _metricsSvc = new();
    private readonly WeatherService _weatherSvc = new();
    private readonly WindowManagerService _windowMgr = new();
    private readonly ClipboardMonitorService _clipboardSvc = new();
    private readonly KeepAwakeService _keepAwakeSvc = new();
    private readonly HotCornersTracker _hotCorners = new();
    private readonly ShellIntegrationService _shellSvc;
    private readonly IconTextureRegistry _icons;

    private readonly List<MenuBarWindow> _menuBars = new();
    private readonly List<DockWindow> _docks = new();
    private ControlCenterWindow? _controlCenter;
    private NotificationCenterWindow? _notificationCenter;
    private LauncherWindow? _launcher;
    private DesktopWidgetsHost? _widgetsHost;
    private ExposeOverlayWindow? _expose;
    private SettingsGlassLabWindow? _settingsLab;
    private ContextMenuWindow? _contextMenu;
    private ShutdownVibeWindow? _shutdownVibe;
    private CrystalHudWindow? _hud;
    private ClipboardHistoryWindow? _clipboardWin;
    private ScreenCaptureOverlayWindow? _snipOverlay;
    private SnapBarOverlayWindow? _snapBar;
    private DockStackPopoverWindow? _stackPopover;
    private AppSwitcherWindow? _appSwitcher;
    private ColorPickerOverlayWindow? _colorPicker;
    private readonly HashSet<uint> _seenNotificationIds = new();
    private bool _seededTelemetry;
    private nint _draggingExternalHwnd;
    private Point _dragStartWinPos;
    private bool _snapDragConfirmed;
    private readonly record struct HiddenWindowState(int PrevExStyle, bool UsedDwmCloak, DateTime RestoreDeadlineUtc);
    private sealed record PendingAppLaunch(string Target, string ExeStem, string AppName, Rectangle IconRect, int ProcessId, DateTime ExpiresUtc);
    private sealed record PreHiddenLaunchWindow(nint Hwnd, PendingAppLaunch Launch, int PrevExStyle, bool UsedDwmCloak, DateTime RestoreDeadlineUtc);

    private GenieOverlayWindow? _genieOverlay;
    private readonly WindowLifecycleMonitor _lifecycleMonitor = new();
    private readonly Dictionary<nint, DateTime> _suppressedMinimizeHwnds = new();
    private readonly Dictionary<nint, DateTime> _suppressedRestoreHwnds = new();
    private readonly Dictionary<nint, DateTime> _suppressedDestroyHwnds = new();
    private readonly Dictionary<nint, HiddenWindowState> _hiddenTempWindows = new();
    private readonly List<PendingAppLaunch> _pendingLaunches = new();
    private readonly Dictionary<nint, PreHiddenLaunchWindow> _preHiddenLaunchHwnds = new();
    private readonly HashSet<nint> _pendingRestoreHwnds = new();
    private readonly List<nint> _showDesktopMinimizedHwnds = new();
    private readonly Dictionary<uint, string> _pidStemCache = new();
    private readonly Dictionary<nint, WindowInfo> _trackedWindows = new();
    private readonly ConcurrentDictionary<nint, byte> _trackedLifecycleHwnds = new();
    private readonly ConcurrentDictionary<nint, byte> _preHiddenLifecycleHwnds = new();
    private int _pendingLaunchCount;
    private readonly HashSet<nint> _transitionsDisabledHwnds = new();
    private readonly Dictionary<nint, DateTime> _closingHwnds = new();
    private readonly Control _uiMarshaler = new();
    private bool _deferredDockSyncAfterGenie;
    private bool _isPollingStatus;
    private volatile bool _forceTelemetryPoll;
    private int _pollCycleCount;
    private int _activeRenderIntervalMs = 8;
    private NetworkStatusInfo _lastNetStatus = new(false, false, false, false, "Checking...", "Offline", "-", 0, 0);
    private BluetoothStatusInfo _lastBtStatus = new(false, false, "Unavailable", 0);
    private BatteryStatusInfo _lastBatStatus = new(false, true, 100, -1, "AC Desktop");
    private MediaSessionInfo _lastMediaStatus = new(false, "", "", "", "", false, false, false, false, null);
    private float _lastVolumeScalar = 0.5f;
    private bool _lastIsMuted;
    private int _lastNotifCount;

    private readonly HotkeyMessageWindow _hotkeyWin = new();
    private readonly NotifyIcon _trayIcon;
    private Icon? _customTrayIcon;
    private readonly System.Windows.Forms.Timer _renderTimer;
    private readonly System.Windows.Forms.Timer _edgeSensorTimer;
    private readonly System.Windows.Forms.Timer _statusTimer;
    private readonly System.Windows.Forms.Timer _weatherTimer;

    private bool _disposed;

    public ShellCoordinator(ConfigManager configMgr, RecoveryGuard recoveryGuard, bool safeMode)
    {
        _configMgr = configMgr;
        _recoveryGuard = recoveryGuard;
        _safeMode = safeMode;

        _gpu = new GpuDeviceContext();
        var primary = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        int refreshHz = HardwareInspector.DetectPrimaryRefreshRateHz(60);
        _hardware = HardwareInspector.Inspect(_gpu.AdapterName, _gpu.AdapterMemoryMb, primary.Bounds.Width, primary.Bounds.Height, refreshHz);

        var bootPerf = _configMgr.Current.Performance;
        if ((bootPerf.AutoTuneOnFirstRun && !bootPerf.HasCompletedAutoTune) || bootPerf.Quality == QualityPreset.Auto)
        {
            AutoTuneReport? bootReport = null;
            _configMgr.Update(c => bootReport = HardwareAutoTuner.CalibrateAndApply(_gpu, _hardware, c, forceRetune: false), saveNow: true);
            if (bootReport != null)
                HardwareAutoTuner.SaveReportFile(bootReport, _configMgr.ConfigDirectory);
        }

        nint hMon = Win32Interop.MonitorFromPoint(new Win32Interop.POINT { X = primary.Bounds.X + 20, Y = primary.Bounds.Y + 20 }, 2);
        _backdrop = new WgcDesktopCaptureService(_gpu.D3DDevice, _gpu.D3DContext, hMon, _gpu.DeviceLock);
        _backdrop.SetMaxCaptureFps(GetEffectiveCaptureFps());

        _shellSvc = new ShellIntegrationService(_recoveryGuard);
        _icons = new IconTextureRegistry(_appsSvc);

        _trayIcon = BuildTrayIcon();

        int targetFps = Math.Clamp(_configMgr.Current.Performance.TargetFps, 24, 90);
        _activeRenderIntervalMs = targetFps >= 55 ? 8 : Math.Max(12, 1000 / targetFps);
        _renderTimer = new System.Windows.Forms.Timer { Interval = _activeRenderIntervalMs };
        _renderTimer.Tick += (_, __) => TickRenderLoop();

        _edgeSensorTimer = new System.Windows.Forms.Timer { Interval = 28 };
        _edgeSensorTimer.Tick += (_, __) => PollGlobalScreenEdges();

        _statusTimer = new System.Windows.Forms.Timer { Interval = Math.Clamp(_configMgr.Current.Performance.MetricsPollIntervalMs, 500, 5000) };
        _statusTimer.Tick += async (_, __) => await PollSystemStatusAsync();

        _weatherTimer = new System.Windows.Forms.Timer { Interval = 15 * 60 * 1000 };
        _weatherTimer.Tick += async (_, __) => { if (_widgetsHost != null) await _widgetsHost.RefreshWeatherAsync(); };

        _configMgr.ConfigChanged += OnConfigChanged;
        _hotkeyWin.HotkeyPressed += OnHotkeyPressed;
        _ = _uiMarshaler.Handle;

        _lifecycleMonitor.WindowForegroundChanged += hwnd =>
        {
            if (!_uiMarshaler.IsDisposed)
                _uiMarshaler.BeginInvoke(() => OnExternalForegroundChanged(hwnd));
        };
        _lifecycleMonitor.WindowMinimizeStarted += hwnd =>
        {
            if (!_uiMarshaler.IsDisposed)
                _uiMarshaler.BeginInvoke(() => OnExternalMinimizeStarted(hwnd));
        };
        _lifecycleMonitor.WindowMinimizeEnded += hwnd =>
        {
            if (!_uiMarshaler.IsDisposed)
                PreHideForExternalRestore(hwnd);
        };
        _lifecycleMonitor.WindowCreated += hwnd =>
        {
            if (Volatile.Read(ref _pendingLaunchCount) > 0)
                OnExternalWindowCreated(hwnd);
        };
        _lifecycleMonitor.WindowShown += hwnd =>
        {
            if (!_uiMarshaler.IsDisposed && _preHiddenLifecycleHwnds.ContainsKey(hwnd))
                _uiMarshaler.BeginInvoke(() => OnExternalWindowShown(hwnd));
        };
        _lifecycleMonitor.WindowHidden += hwnd =>
        {
            if (!_uiMarshaler.IsDisposed && (_trackedLifecycleHwnds.ContainsKey(hwnd) || _preHiddenLifecycleHwnds.ContainsKey(hwnd)))
                _uiMarshaler.BeginInvoke(() => OnExternalWindowHidden(hwnd));
        };
        _lifecycleMonitor.WindowDestroyed += hwnd =>
        {
            if (!_uiMarshaler.IsDisposed && (_trackedLifecycleHwnds.ContainsKey(hwnd) || _preHiddenLifecycleHwnds.ContainsKey(hwnd)))
                _uiMarshaler.BeginInvoke(() => OnExternalWindowDestroyed(hwnd));
        };
    }

    public async Task InitializeAsync()
    {
        if (_configMgr.Current.Appearance.FollowWindowsAccent)
        {
            var acc = DisplayBrightnessService.GetWindowsAccentColor();
            _configMgr.Update(c => c.Appearance.AccentColorHex = $"#{acc.R:X2}{acc.G:X2}{acc.B:X2}");
        }

        // Fast-path startup: index apps & sync real Windows Taskbar pins (~150ms) and bring up shell immediately
        await _appsSvc.RefreshInstalledAppsAsync();
        var syncedPins = WindowsTaskbarPinsService.RepairOrPopulatePinnedApps(_configMgr.Current.Dock.PinnedApps, _appsSvc);
        _configMgr.Update(c => c.Dock.PinnedApps = syncedPins, saveNow: true);
        _icons.WarmIcons(syncedPins.Select(p => p.Target), 16);

        CreateAndShowSurfaces();
        RegisterGlobalHotkeys();
        if (!_safeMode)
            _lifecycleMonitor.Start();

        if (!_safeMode)
        {
            _shellSvc.ApplyShellMode(_configMgr.Current.ShellMode, _hardware);
        }
        else
        {
            // In safe mode: still apply taskbar hiding so the Windows taskbar doesn't cover the shell,
            // but skip the live WGC capture (too risky for a true crash-loop scenario).
            // We do NOT call RestoreTaskbarIfBackedUp() here because that would make the Windows
            // taskbar reappear on top of Project Crystal's menu bar.
            _shellSvc.ApplyShellMode(_configMgr.Current.ShellMode, _hardware);
            CrystalLogger.Info("Shell", "Safe mode: taskbar hide applied; live WGC capture skipped for recovery.");
        }

        _renderTimer.Start();
        _edgeSensorTimer.Start();
        _statusTimer.Start();
        _weatherTimer.Start();

        // Warm heavy backdrop, WGC capture, SMTC, notifications, and weather asynchronously without blocking shell startup
        _ = Task.Run(async () =>
        {
            bool liveWgc = _configMgr.Current.Glass.CaptureBackend == CaptureBackendMode.LiveDesktopWgc;
            var wp = await WallpaperService.LoadWallpaperOrFallbackAsync(liveWgc ? 960 : 1920, liveWgc ? 540 : 1080);
            _gpu.UpdateFallbackBackdrop(wp.BgraPixels, wp.Width, wp.Height);
        });

        if (!_safeMode && _configMgr.Current.Glass.CaptureBackend == CaptureBackendMode.LiveDesktopWgc)
            await _backdrop.StartAsync();

        await _mediaSvc.InitializeAsync();
        if (_configMgr.Current.Notifications.Enabled)
            await _notifSvc.InitializeAsync();

        await PollSystemStatusAsync();
        if (_widgetsHost != null)
        {
            await _widgetsHost.RefreshWeatherAsync();
            await _widgetsHost.RefreshMediaAsync();
        }

        CrystalLogger.Info("Shell", $"Project Crystal v2 started (SafeMode={_safeMode}, Hardware={_hardware.OsCaption}, GPU={_hardware.GpuName}).");
    }

    private void CreateAndShowSurfaces()
    {
        if (_genieOverlay == null)
        {
            _genieOverlay = new GenieOverlayWindow(_gpu, _configMgr, ResolveDockHwndForOverlay);
            _genieOverlay.AnimationActiveChanged += active =>
            {
                _backdrop.PausedForHeavyTransition = active;
                GlassWindowBase.PausePassiveBackdropUpdates = active;
                _renderTimer.Enabled = !active;
                if (!active && _deferredDockSyncAfterGenie)
                {
                    _deferredDockSyncAfterGenie = false;
                    if (!_uiMarshaler.IsDisposed)
                        _uiMarshaler.BeginInvoke(RefreshDockWindows);
                }
            };
            _genieOverlay.VBlankTicked += OnGenieVBlankTick;
            _genieOverlay.PreWarm();
        }
        _contextMenu = new ContextMenuWindow(_gpu, _configMgr, _backdrop);

        _controlCenter = new ControlCenterWindow(
            _gpu, _configMgr, _backdrop,
            _audioSvc, _displaySvc, _networkSvc, _mediaSvc, _windowMgr,
            () => OpenGlassLab(),
            OpenExpose,
            ToggleKeepAwakeMode,
            () => _keepAwakeSvc.IsAwake,
            () => StartColorPicker(),
            ArrangeSideBySide,
            TogglePinActiveWindow);
        _controlCenter.SnapRequested += t => SnapWindowWithMorph(0, t);
        _controlCenter.PowerMenuRequested += ShowShutdownVibe;
        _controlCenter.ClipboardRequested += OpenClipboardHistory;
        _controlCenter.ScreenshotRequested += StartScreenCapture;
        _controlCenter.VolumeChanged += (v, muted) =>
        {
            _lastVolumeScalar = v;
            _lastIsMuted = muted;
            ShowVolumeHud(v, muted);
        };
        _controlCenter.BrightnessChanged += b => _hud?.ShowSystemOsd("DISPLAY", "Brightness", $"{b}%", b / 100f, HudGlyph.Brightness, 1450);
        _controlCenter.ThemeChanged += dark => _hud?.ShowSystemOsd("APPEARANCE", dark ? "Dark Mode Enabled" : "Light Mode Enabled", "Synchronized across Windows 11", null, dark ? HudGlyph.ThemeDark : HudGlyph.ThemeLight, 1650);
        _controlCenter.DndChanged += dnd => _hud?.ShowSystemOsd("FOCUS & ALERTS", dnd ? "Do Not Disturb On" : "Notifications Active", dnd ? "Live banners paused" : "Showing floating alerts", null, HudGlyph.Dnd, 1650);

        _shutdownVibe = new ShutdownVibeWindow(_gpu, _configMgr, _backdrop, ExecutePowerAction);

        _hud = new CrystalHudWindow(
            _gpu, _configMgr, _backdrop,
            () => OpenNotificationCenter(Screen.FromPoint(Cursor.Position).Bounds),
            () =>
            {
                try
                {
                    Directory.CreateDirectory(ScreenCaptureService.OutputDirectory);
                    Process.Start(new ProcessStartInfo { FileName = ScreenCaptureService.OutputDirectory, UseShellExecute = true });
                }
                catch { }
            });

        _notificationCenter = new NotificationCenterWindow(_gpu, _configMgr, _backdrop, _notifSvc);
        _notificationCenter.FocusTimerCompleted += mins =>
        {
            _hud?.ShowSystemOsd("DESKMINDER", "Focus Sprint Complete!", $"{mins} minute focus block finished", 1f, HudGlyph.FocusTimer, 3400);
        };

        bool clipEnabled = _configMgr.Current.WindowManagement.EnableClipboardHistory;
        _clipboardSvc.SetListeningEnabled(clipEnabled);
        if (clipEnabled)
            _clipboardSvc.CaptureCurrentClipboardIfText();
        _clipboardWin = new ClipboardHistoryWindow(
            _gpu, _configMgr, _backdrop, _clipboardSvc, _windowMgr,
            preview => _hud?.ShowSystemOsd("CLIPBOARD VAULT", "Copied Snippet", preview, null, HudGlyph.Clipboard, 1500));

        _snipOverlay = new ScreenCaptureOverlayWindow(
            _gpu, _configMgr, _backdrop,
            res => _hud?.ShowSystemOsd("SCREEN CAPTURE", $"Captured {res.Width}×{res.Height} px", $"Saved to Pictures\\ProjectCrystal & Copied (Click to Open)", null, HudGlyph.Screenshot, 3600, clickableFolder: true));

        _snapBar = new SnapBarOverlayWindow(_gpu, _configMgr, _backdrop);
        _stackPopover = new DockStackPopoverWindow(_gpu, _configMgr, _backdrop, _icons);

        _appSwitcher = new AppSwitcherWindow(
            _gpu, _configMgr, _backdrop, _windowMgr, _icons,
            hwnd => RestoreWindowWithGenie(hwnd),
            hwnd => MinimizeWindowWithGenie(hwnd),
            hwnd => CloseWindowWithGenie(hwnd));

        _colorPicker = new ColorPickerOverlayWindow(
            _gpu, _configMgr, _clipboardSvc,
            (sample, formatted) =>
            {
                var c4 = new Color4(sample.R / 255f, sample.G / 255f, sample.B / 255f, 1f);
                _hud?.ShowSystemOsd("EYEDROPPER", $"Copied {formatted}", $"{sample.RgbText}  •  {sample.HslText}", null, HudGlyph.ColorSwatch, 2400, customAccent: c4);
            });

        _launcher = new LauncherWindow(
            _gpu, _configMgr, _backdrop,
            _appsSvc, _icons, _windowMgr,
            () => OpenGlassLab(),
            OpenExpose);
        _launcher.LaunchAppRequested += app =>
        {
            Rectangle iconRect = ResolveDockIconRect(0, app.LaunchTarget, app.Name);
            LaunchAppWithGenie(app.LaunchTarget, app.Arguments, app.Name, iconRect);
        };
        _launcher.RestoreWindowRequested += hwnd => RestoreWindowWithGenie(hwnd);
        _launcher.ClipboardRequested += OpenClipboardHistory;
        _launcher.ScreenshotRequested += StartScreenCapture;
        _launcher.PowerMenuRequested += ShowShutdownVibe;
        _launcher.ColorPickerRequested += () => StartColorPicker();
        _launcher.KeepAwakeRequested += ToggleKeepAwakeMode;
        _launcher.PinWindowRequested += TogglePinActiveWindow;
        _launcher.ArrangeSplitRequested += ArrangeSideBySide;
        _launcher.AppSwitcherRequested += OpenAppSwitcher;
        _launcher.OpenWallpapersRequested += () => OpenGlassLab("Appearance");
        _launcher.StartFocusTimerRequested += mins =>
        {
            _notificationCenter?.StartFocusMinutes(mins);
            _hud?.ShowSystemOsd("DESKMINDER", $"Focus Timer: {mins}m", "Counting down in Menu Bar", 1f, HudGlyph.FocusTimer, 1800);
        };
        _launcher.ThemeChangedRequested += dark =>
        {
            _configMgr.Update(c => c.Appearance.Theme = dark ? ThemeAppearance.Dark : ThemeAppearance.Royal, true);
            _hud?.ShowSystemOsd("APPEARANCE", dark ? "Dark Mode" : "Royal Mode", "Updated via Spotlight", null, dark ? HudGlyph.ThemeDark : HudGlyph.ThemeLight, 1550);
        };
        _launcher.DndToggledRequested += () =>
        {
            bool next = !_configMgr.Current.Notifications.DoNotDisturb;
            _configMgr.Update(c => c.Notifications.DoNotDisturb = next, true);
            _hud?.ShowSystemOsd("FOCUS & ALERTS", next ? "Do Not Disturb On" : "Alerts Enabled", "", null, HudGlyph.Dnd, 1550);
        };

        _expose = new ExposeOverlayWindow(_gpu, _configMgr, _backdrop, _windowMgr, _icons);
        _expose.CloseWindowRequested += hwnd => CloseWindowWithGenie(hwnd);
        _expose.RestoreWindowRequested += hwnd => RestoreWindowWithGenie(hwnd);

        _settingsLab = new SettingsGlassLabWindow(
            _gpu, _configMgr, _backdrop,
            _hardware, _displaySvc, _shellSvc, _notifSvc, _windowMgr,
            () => RebuildSurfacesFromConfig(peekDock: true),
            SyncTaskbarPinsFromWindows,
            SafeExitApplication,
            OpenLauncher,
            OpenExpose,
            onPickScreenColor: applySample => StartColorPicker(sample =>
            {
                applySample(sample);
                var c4 = new Color4(sample.R / 255f, sample.G / 255f, sample.B / 255f, 1f);
                _hud?.ShowSystemOsd("ACCENT PICKED", sample.Hex, "Updated Glass Lab Accent Color", null, HudGlyph.ColorSwatch, 2200, customAccent: c4);
                OpenGlassLab("Appearance");
            }),
            onWallpaperChanged: wpTitle =>
            {
                _ = Task.Run(async () =>
                {
                    var wp = await WallpaperService.LoadWallpaperOrFallbackAsync(1920, 1080);
                    _gpu.UpdateFallbackBackdrop(wp.BgraPixels, wp.Width, wp.Height);
                });
                _hud?.ShowSystemOsd("WALLPAPER STUDIO", wpTitle, "Applied desktop wallpaper", null, HudGlyph.Wallpaper, 1900);
            },
            onRunAutoTune: RunManualAutoTuneCalibration);

        _widgetsHost = new DesktopWidgetsHost(
            _gpu, _configMgr, _backdrop,
            _metricsSvc, _weatherSvc, _mediaSvc,
            ShowWidgetContextMenu);

        RebuildSurfacesFromConfig(peekDock: true);
    }

    private string RunManualAutoTuneCalibration()
    {
        AutoTuneReport? report = null;
        _configMgr.Update(c => report = HardwareAutoTuner.CalibrateAndApply(_gpu, _hardware, c, forceRetune: true), saveNow: true);
        if (report == null)
            return "Calibration skipped.";

        HardwareAutoTuner.SaveReportFile(report, _configMgr.ConfigDirectory);
        _gpu.TrimGraphicsMemory();
        _hud?.ShowSystemOsd(
            "PC AUTO-TUNED",
            $"{report.SelectedQuality}  •  GPU p50 {report.MedianGlassFrameMs:F2} ms",
            $"{report.SelectedTargetFps} FPS UI / {report.SelectedCaptureFps} FPS capture",
            null,
            HudGlyph.Awake,
            2600);

        return report.Requirements.IsHighPerformancePowerPlan
            ? $"Calibrated: {report.SelectedQuality} (GPU p50={report.MedianGlassFrameMs:F2}ms). Tip: set Windows Power Plan to Balanced to cut idle heat."
            : $"Calibrated for this PC: {report.SelectedQuality} ({report.SelectedTargetFps}fps/{report.SelectedCaptureFps}cap, GPU p50={report.MedianGlassFrameMs:F2}ms).";
    }

    private void SyncTaskbarPinsFromWindows()
    {
        var realPins = WindowsTaskbarPinsService.ReadRealWindowsTaskbarPins(_appsSvc);
        _configMgr.Update(c => c.Dock.PinnedApps = realPins, saveNow: true);
        var openWins = _windowMgr.GetOpenWindows();
        foreach (var d in _docks) d.RebuildItems(openWins);
    }

    private bool IsAnyMenuBarPopupOpen() =>
        (_contextMenu?.Visible ?? false)
        || (_controlCenter?.Visible ?? false)
        || (_notificationCenter?.Visible ?? false)
        || (_shutdownVibe?.Visible ?? false)
        || (_clipboardWin?.Visible ?? false)
        || (_stackPopover?.Visible ?? false)
        || (_appSwitcher?.Visible ?? false);

    private bool IsDockPopupOpen() =>
        (_contextMenu?.Visible ?? false)
        || (_stackPopover?.Visible ?? false);

    private void RebuildSurfacesFromConfig(bool peekDock = false)
    {
        var cfg = _configMgr.Current;

        _shellSvc.UnregisterAppBar();
        foreach (var mb in _menuBars) { mb.Close(); mb.Dispose(); }
        _menuBars.Clear();

        if (cfg.MenuBar.Enabled)
        {
            var screens = cfg.MenuBar.MonitorMode == MenuBarMonitorMode.AllMonitors
                ? Screen.AllScreens
                : new[] { Screen.PrimaryScreen ?? Screen.AllScreens[0] };

            foreach (var scr in screens)
            {
                var bounds = scr.Bounds;
                var mb = new MenuBarWindow(
                    _gpu, _configMgr, _backdrop, bounds,
                    IsAnyMenuBarPopupOpen,
                    _windowMgr.IsFullscreenApplicationActive,
                    ShowCrystalSystemMenu,
                    ShowActiveAppMenu,
                    OpenLauncher,
                    OpenExpose,
                    () => OpenGlassLab(),
                    () => OpenControlCenter(bounds),
                    () => OpenNotificationCenter(bounds),
                    () => _ = _mediaSvc.TogglePlayPauseAsync(),
                    delta =>
                    {
                        var (v, _, _) = _audioSvc.GetMasterVolumeState();
                        float next = Math.Clamp(v + delta, 0f, 1f);
                        _audioSvc.SetMasterVolumeScalar(next);
                        var (nv, nMuted, _) = _audioSvc.GetMasterVolumeState();
                        _lastVolumeScalar = nv;
                        _lastIsMuted = nMuted;
                        ShowVolumeHud(nv, nMuted);
                        _ = PollSystemStatusAsync();
                    },
                    () =>
                    {
                        _audioSvc.ToggleMute();
                        var (nv, nMuted, _) = _audioSvc.GetMasterVolumeState();
                        _lastVolumeScalar = nv;
                        _lastIsMuted = nMuted;
                        ShowVolumeHud(nv, nMuted);
                        _ = PollSystemStatusAsync();
                    },
                    ToggleShowDesktop,
                    ShowShutdownVibe,
                    OpenClipboardHistory,
                    StartScreenCapture,
                    GetFocusTimerBadgeText,
                    () => StartColorPicker(),
                    ToggleKeepAwakeMode,
                    () => _keepAwakeSvc.IsAwake,
                    OpenAppSwitcher);

                if (!cfg.MenuBar.AutoHide)
                    mb.Show();
                mb.Revealed += () =>
                {
                    _forceTelemetryPoll = true;
                    _ = PollSystemStatusAsync();
                };

                _menuBars.Add(mb);

                // Only reserve permanent desktop work-area when Auto-Hide is OFF
                if (scr.Primary && !cfg.MenuBar.AutoHide && cfg.WindowManagement.ReserveDesktopWorkArea)
                    _shellSvc.RegisterTopMenuAppBar(mb.Handle, bounds.Width, cfg.MenuBar.Height + 6);
            }
        }

        foreach (var d in _docks) { d.Close(); d.Dispose(); }
        _docks.Clear();
        if (cfg.Dock.Enabled)
        {
            var openWins = _windowMgr.GetOpenWindows();
            foreach (var scr in Screen.AllScreens)
            {
                var dock = new DockWindow(
                    _gpu, _configMgr, _backdrop, scr.Bounds,
                    _icons, _appsSvc, _windowMgr,
                    IsDockPopupOpen,
                    _windowMgr.IsFullscreenApplicationActive,
                    ShowDockItemContextMenu,
                    ShowDockStackPopup,
                    OpenExpose,
                    () => OpenGlassLab(),
                    ToggleShowDesktop,
                    OpenLauncher,
                    ShowShutdownVibe);
                dock.GenieLaunchRequested += (item, iconRect) => LaunchAppWithGenie(item.Target, item.Arguments, item.Name, iconRect);
                dock.GenieMinimizeRequested += (hwnd, iconRect) => MinimizeWindowWithGenie(hwnd, iconRect);
                dock.GenieRestoreRequested += (hwnd, iconRect) => RestoreWindowWithGenie(hwnd, iconRect);
                dock.RebuildItems(openWins);
                if (!cfg.Dock.AutoHide)
                    dock.Show();
                else if (peekDock)
                    dock.PeekTemporarily(1800);
                _docks.Add(dock);
            }
        }

        if (!_safeMode)
            _widgetsHost?.SyncWidgetsWithConfig();

        ApplyCaptureAffinityAll();
    }

    private void PollGlobalScreenEdges()
    {
        if (!Win32Interop.GetCursorPos(out var pt)) return;
        var cursor = new Point(pt.X, pt.Y);
        foreach (var mb in _menuBars) mb.PollEdgeTrigger(cursor);
        foreach (var d in _docks) d.PollEdgeTrigger(cursor);

        if (_renderTimer.Enabled && _renderTimer.Interval > _activeRenderIntervalMs &&
            (_menuBars.Any(m => m.Visible) || _docks.Any(d => d.Visible) || IsAnyMenuBarPopupOpen()))
        {
            _renderTimer.Interval = _activeRenderIntervalMs;
        }

        var scr = Screen.FromPoint(cursor).Bounds;
        UpdateDragSnapBar(cursor, scr);

        if (!_safeMode && !(_snapBar?.Visible ?? false) && !(_snipOverlay?.Visible ?? false)
            && !(_colorPicker?.Visible ?? false)
            && !IsAnyMenuBarPopupOpen() && !(_launcher?.Visible ?? false) && !(_expose?.Visible ?? false)
            && !_windowMgr.IsFullscreenApplicationActive(scr))
        {
            var trig = _hotCorners.Evaluate(cursor, scr, _configMgr.Current.WindowManagement.HotCorners, DateTime.UtcNow);
            if (trig != null)
                ExecuteHotCornerAction(trig.Action, scr);
        }
        else if (IsAnyMenuBarPopupOpen() || (_snipOverlay?.Visible ?? false) || (_colorPicker?.Visible ?? false))
        {
            _hotCorners.Reset();
        }
    }

    private void UpdateDragSnapBar(Point cursor, Rectangle scr)
    {
        if (_snapBar == null) return;
        bool lbtnDown = (Win32Interop.GetAsyncKeyState(Win32Interop.VK_LBUTTON) & 0x8000) != 0;
        if (!_configMgr.Current.WindowManagement.EnableSnapBarOnDrag || _safeMode || (_genieOverlay?.HasActiveAnimations ?? false))
        {
            if (_snapBar.Visible) _snapBar.DismissBar();
            _draggingExternalHwnd = 0;
            _snapDragConfirmed = false;
            return;
        }

        if (lbtnDown)
        {
            if (_draggingExternalHwnd == 0)
            {
                nint fg = Win32Interop.GetForegroundWindow();
                if (fg != 0 && fg != Win32Interop.GetShellWindow() && !Win32Interop.IsIconic(fg) && !Win32Interop.IsZoomed(fg))
                {
                    Win32Interop.GetWindowThreadProcessId(fg, out uint pid);
                    if (pid != (uint)Environment.ProcessId && Win32Interop.GetWindowRect(fg, out var r) && r.Width >= 180 && r.Height >= 120)
                    {
                        _draggingExternalHwnd = fg;
                        _dragStartWinPos = new Point(r.Left, r.Top);
                        _snapDragConfirmed = false;
                    }
                }
            }
            else if (Win32Interop.IsWindow(_draggingExternalHwnd) && Win32Interop.GetWindowRect(_draggingExternalHwnd, out var curR))
            {
                if (!_snapDragConfirmed && (Math.Abs(curR.Left - _dragStartWinPos.X) >= 14 || Math.Abs(curR.Top - _dragStartWinPos.Y) >= 14))
                    _snapDragConfirmed = true;

                if (_snapDragConfirmed && (cursor.Y <= scr.Top + 34 || _snapBar.Visible))
                    _snapBar.ShowForMonitor(scr, cursor);
            }
        }
        else
        {
            if (_snapBar.Visible)
            {
                var target = _snapBar.ActiveHoverTarget;
                nint snapHwnd = _draggingExternalHwnd;
                _snapBar.DismissBar();
                if (target.HasValue && snapHwnd != 0 && Win32Interop.IsWindow(snapHwnd))
                    SnapWindowWithMorph(snapHwnd, target.Value);
            }
            _draggingExternalHwnd = 0;
            _snapDragConfirmed = false;
        }
    }

    private void ApplyCaptureAffinityAll()
    {
        foreach (var mb in _menuBars) mb.ApplyCaptureExclusionAffinity();
        foreach (var d in _docks) d.ApplyCaptureExclusionAffinity();
        _controlCenter?.ApplyCaptureExclusionAffinity();
        _notificationCenter?.ApplyCaptureExclusionAffinity();
        _launcher?.ApplyCaptureExclusionAffinity();
        _expose?.ApplyCaptureExclusionAffinity();
        _settingsLab?.ApplyCaptureExclusionAffinity();
        _contextMenu?.ApplyCaptureExclusionAffinity();
        _hud?.ApplyCaptureExclusionAffinity();
        _clipboardWin?.ApplyCaptureExclusionAffinity();
        _snapBar?.ApplyCaptureExclusionAffinity();
        _stackPopover?.ApplyCaptureExclusionAffinity();
        _appSwitcher?.ApplyCaptureExclusionAffinity();
        _widgetsHost?.ApplyCaptureExclusion();
    }

    private int GetEffectiveCaptureFps()
    {
        var perf = _configMgr.Current.Performance;
        var q = perf.Quality == QualityPreset.Auto ? _hardware.RecommendedQuality : perf.Quality;
        return q switch
        {
            QualityPreset.Eco => Math.Min(perf.CaptureRateFps, 20),
            QualityPreset.Balanced => Math.Min(perf.CaptureRateFps, 30),
            _ => perf.CaptureRateFps
        };
    }

    private void SyncTrackedLifecycleHwnds(IReadOnlyList<WindowInfo> wins)
    {
        foreach (var w in wins)
            _trackedLifecycleHwnds.TryAdd(w.Handle, 1);
        foreach (var key in _trackedLifecycleHwnds.Keys)
        {
            if (!_trackedWindows.ContainsKey(key) && !_closingHwnds.ContainsKey(key) && !_transitionsDisabledHwnds.Contains(key))
                _trackedLifecycleHwnds.TryRemove(key, out _);
        }
    }

    private void OnConfigChanged(CrystalConfig cfg)
    {
        _clipboardSvc.SetListeningEnabled(cfg.WindowManagement.EnableClipboardHistory);
        if (cfg.Notifications.Enabled && !_notifSvc.IsSupportedAndAllowed)
            _ = _notifSvc.InitializeAsync();

        int targetFps = Math.Clamp(cfg.Performance.TargetFps, 24, 90);
        _activeRenderIntervalMs = targetFps >= 55 ? 8 : Math.Max(12, 1000 / targetFps);
        if (!(_genieOverlay?.HasActiveAnimations ?? false))
            _renderTimer.Interval = _activeRenderIntervalMs;
        _statusTimer.Interval = Math.Clamp(cfg.Performance.MetricsPollIntervalMs, 500, 5000);
        _backdrop.SetMaxCaptureFps(GetEffectiveCaptureFps());

        foreach (var mb in _menuBars)
        {
            mb.UpdateGeometry();
            mb.MarkDirty();
        }
        foreach (var d in _docks) d.MarkDirty();
        _controlCenter?.MarkDirty();
        _notificationCenter?.MarkDirty();
        _launcher?.MarkDirty();
        _settingsLab?.MarkDirty();
        _widgetsHost?.MarkAllDirty();
    }

    private void OnGenieVBlankTick()
    {
        if (_disposed) return;
        foreach (var d in _docks) d.TickAndRenderIfNeeded(commitDComp: false);
        foreach (var mb in _menuBars) mb.TickAndRenderIfNeeded(commitDComp: false);
    }

    private static void TickPopupSurface(GlassWindowBase? win, ref bool anyRendered, ref bool popupVisible, ref bool anyAnimating, ref bool anyPointer)
    {
        if (win is null) return;
        anyRendered |= win.TickAndRenderIfNeeded(commitDComp: false);
        if (win.Visible)
        {
            popupVisible = true;
            anyAnimating |= win.LastTickAnimated;
            anyPointer |= win.IsPointerInside;
        }
    }

    private void TickRenderLoop()
    {
        bool anyRendered = false;
        bool barVisible = false;
        bool popupVisible = false;
        bool anyAnimating = false;
        bool anyPointer = false;

        foreach (var mb in _menuBars)
        {
            anyRendered |= mb.TickAndRenderIfNeeded(commitDComp: false);
            if (mb.Visible)
            {
                barVisible = true;
                anyAnimating |= mb.LastTickAnimated || _lastMediaStatus.IsPlaying;
                anyPointer |= mb.IsPointerInside;
            }
        }
        foreach (var d in _docks)
        {
            anyRendered |= d.TickAndRenderIfNeeded(commitDComp: false);
            if (d.Visible)
            {
                barVisible = true;
                anyAnimating |= d.LastTickAnimated;
                anyPointer |= d.IsPointerInside;
            }
        }

        TickPopupSurface(_controlCenter, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_notificationCenter, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_launcher, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_expose, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_settingsLab, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_contextMenu, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_shutdownVibe, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_hud, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_clipboardWin, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_snipOverlay, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_snapBar, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_stackPopover, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_appSwitcher, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);
        TickPopupSurface(_colorPicker, ref anyRendered, ref popupVisible, ref anyAnimating, ref anyPointer);

        if (_widgetsHost != null)
        {
            anyRendered |= _widgetsHost.TickAll(commitDComp: false);
            anyAnimating |= _widgetsHost.AnyFastMotion;
        }
        if (_genieOverlay != null)
        {
            anyRendered |= _genieOverlay.TickAndRenderIfNeeded(commitDComp: false);
            if (_genieOverlay.HasActiveAnimations)
                anyAnimating = true;
        }

        if (anyRendered)
        {
            lock (_gpu.DeviceLock)
                _gpu.DCompDevice.Commit();
        }

        bool unoccludedWidget = _widgetsHost?.HasVisibleUnoccludedWidget ?? false;
        _backdrop.SetIdleCapturePaused(!(barVisible || popupVisible || unoccludedWidget));

        bool interactivePopupOpen = (_launcher?.Visible ?? false)
            || (_snipOverlay?.Visible ?? false)
            || (_colorPicker?.Visible ?? false)
            || (_snapBar?.Visible ?? false)
            || (_appSwitcher?.Visible ?? false);

        int nextInterval = (anyAnimating || anyPointer || interactivePopupOpen)
            ? _activeRenderIntervalMs
            : (popupVisible ? 32 : ((barVisible || unoccludedWidget) ? 48 : 120));
        if (_renderTimer.Enabled && _renderTimer.Interval != nextInterval)
            _renderTimer.Interval = nextInterval;
    }

    private async Task PollSystemStatusAsync()
    {
        if (_isPollingStatus || _disposed) return;
        _isPollingStatus = true;
        try
        {
            if (_genieOverlay?.HasActiveAnimations ?? false)
                return;

            if (!_safeMode)
                _shellSvc.EnsureTaskbarRemainsHiddenIfNeeded(_configMgr.Current.ShellMode);

            bool force = _forceTelemetryPoll;
            _forceTelemetryPoll = false;
            int cycle = _pollCycleCount++;
            bool anyMenuBarVisible = _menuBars.Any(m => m.Visible);
            bool ccVisible = _controlCenter?.Visible ?? false;
            bool ncVisible = _notificationCenter?.Visible ?? false;

            var openWins = await Task.Run(() => _windowMgr.GetOpenWindows());
            if (_disposed || (_genieOverlay?.HasActiveAnimations ?? false))
            {
                _deferredDockSyncAfterGenie = true;
                return;
            }

            var fgWin = _windowMgr.GetForegroundExternalWindow(openWins);

            _trackedWindows.Clear();
            foreach (var w in openWins)
            {
                _trackedWindows[w.Handle] = w;
                EnsureDwmTransitionSuppressed(w.Handle);
            }
            SyncTrackedLifecycleHwnds(openWins);

            _widgetsHost?.UpdateOcclusion(openWins);

            foreach (var d in _docks)
                d.RebuildItems(openWins);

            foreach (var mb in _menuBars)
            {
                mb.UpdateLiveStatus(fgWin, _lastNetStatus, _lastBtStatus, _lastBatStatus, _lastMediaStatus, _lastVolumeScalar, _lastIsMuted, _lastNotifCount);
                mb.RefreshClockIfChanged();
            }

            CleanupExpiredHiddenWindows();
            _notificationCenter?.TickFocusBackground();

            bool needNetBtBat = force || !_seededTelemetry || anyMenuBarVisible || ccVisible || (cycle % 10 == 0);
            bool needMedia = force || !_seededTelemetry || anyMenuBarVisible || ccVisible || (_widgetsHost?.IsMediaWidgetActive ?? false) || (cycle % 3 == 0);
            bool needNotif = force || !_seededTelemetry || anyMenuBarVisible || ncVisible || (cycle % 3 == 0);
            bool needMetrics = _widgetsHost?.IsTelemetryActive ?? false;

            float prevVolume = _lastVolumeScalar;
            bool prevMuted = _lastIsMuted;
            NotificationItem? newLiveBanner = null;
            SystemMetricsSnapshot? metricsSnap = null;

            try
            {
                if (needNetBtBat)
                {
                    var combinedTask = _networkSvc.GetCombinedStatusAsync();
                    var batTask = Task.Run(PowerBatteryService.GetBatteryStatus);
                    var (net, bt) = await combinedTask;
                    _lastNetStatus = net;
                    _lastBtStatus = bt;
                    _lastBatStatus = await batTask;
                }

                if (needMedia)
                    _lastMediaStatus = await _mediaSvc.GetCurrentAsync();

                var (vol, muted) = await Task.Run(() =>
                {
                    var s = _audioSvc.GetMasterVolumeState();
                    return (s.VolumeScalar, s.IsMuted);
                });
                _lastVolumeScalar = vol;
                _lastIsMuted = muted;

                if (_seededTelemetry && !ccVisible &&
                    (MathF.Abs(vol - prevVolume) >= 0.015f || muted != prevMuted))
                {
                    ShowVolumeHud(vol, muted);
                }

                if (needNotif && _configMgr.Current.Notifications.Enabled)
                {
                    if (_notifSvc.IsSupportedAndAllowed)
                        await _notifSvc.RefreshAsync();
                    var notifs = _notifSvc.GetNotifications();
                    _lastNotifCount = notifs.Count;

                    if (!_seededTelemetry)
                    {
                        foreach (var n in notifs)
                            _seenNotificationIds.Add(n.PlatformId);
                    }
                    else
                    {
                        foreach (var n in notifs)
                        {
                            if (_seenNotificationIds.Add(n.PlatformId) && newLiveBanner == null)
                                newLiveBanner = n;
                        }
                    }
                }

                if (needMetrics)
                    metricsSnap = await Task.Run(() => _metricsSvc.Sample());

                _seededTelemetry = true;
            }
            catch (Exception ex)
            {
                CrystalLogger.Debug("StatusPoll", $"Async telemetry poll skipped: {ex.Message}");
            }

            if (newLiveBanner != null
                && _configMgr.Current.Notifications.ShowLiveBanners
                && !_configMgr.Current.Notifications.DoNotDisturb
                && !ncVisible
                && !(_hud?.Visible ?? false))
            {
                _hud?.ShowNotificationBanner(newLiveBanner);
            }

            if (_disposed || (_genieOverlay?.HasActiveAnimations ?? false))
            {
                _deferredDockSyncAfterGenie = true;
                return;
            }

            bool focusActive = _notificationCenter?.IsFocusRunning ?? false;
            foreach (var mb in _menuBars)
            {
                mb.UpdateLiveStatus(fgWin, _lastNetStatus, _lastBtStatus, _lastBatStatus, _lastMediaStatus, _lastVolumeScalar, _lastIsMuted, _lastNotifCount);
                mb.RefreshClockIfChanged();
                if (focusActive) mb.MarkDirty();
            }

            if (metricsSnap != null)
                _widgetsHost?.UpdateMetricsSnapshot(metricsSnap);
            _widgetsHost?.SetMediaSnapshot(_lastMediaStatus);
        }
        catch (Exception ex)
        {
            CrystalLogger.Debug("StatusPoll", $"Poll skipped: {ex.Message}");
        }
        finally
        {
            _isPollingStatus = false;
        }
    }

    private void RefreshDockWindows()
    {
        var openWins = _windowMgr.GetOpenWindows();
        var fgWin = _windowMgr.GetForegroundExternalWindow(openWins);
        _trackedWindows.Clear();
        foreach (var w in openWins)
            _trackedWindows[w.Handle] = w;
        SyncTrackedLifecycleHwnds(openWins);
        _widgetsHost?.UpdateOcclusion(openWins);
        foreach (var d in _docks) d.RebuildItems(openWins);
        foreach (var mb in _menuBars)
        {
            mb.UpdateLiveStatus(fgWin, _lastNetStatus, _lastBtStatus, _lastBatStatus, _lastMediaStatus, _lastVolumeScalar, _lastIsMuted, _lastNotifCount);
            mb.RefreshClockIfChanged();
        }
    }

    private void ToggleShowDesktop()
    {
        _controlCenter?.HideAnimated(-8f);
        _notificationCenter?.HideAnimated(-8f);
        _launcher?.HideAnimated(-8f);
        _expose?.HideAnimated(-8f);
        _settingsLab?.HideAnimated(-8f);
        _contextMenu?.Hide();

        var openWins = _windowMgr.GetOpenWindows();
        var visibleOpen = openWins.Where(w => !w.IsMinimized).ToList();
        if (visibleOpen.Count > 0)
        {
            var targets = visibleOpen.Take(10).ToList();
            _showDesktopMinimizedHwnds.Clear();

            // Pre-capture all visible windows cleanly before Genie / Minimize mutates desktop state
            var preSnaps = new List<(WindowInfo Win, WindowSnapshot? Snap)>(targets.Count);
            foreach (var win in targets)
            {
                SuppressMinimizeEvents(win.Handle, 1500);
                _pendingRestoreHwnds.Remove(win.Handle);
                EnsureDwmTransitionSuppressed(win.Handle);
                var snap = WindowSnapshotService.CaptureWindow(win.Handle, allowScreenFallback: true, wgcFallback: _backdrop)
                           ?? WindowSnapshotService.GetCached(win.Handle, TimeSpan.FromSeconds(12));
                preSnaps.Add((win, snap));
                _showDesktopMinimizedHwnds.Add(win.Handle);
            }

            PeekDockForGenie(targets[0].Handle);
            bool anyPlayed = false;
            foreach (var (win, snap) in preSnaps)
            {
                if (snap != null && _genieOverlay != null && !_safeMode)
                {
                    var (hintExe, hintTitle, fallbackIconRect, dock) = ResolveWindowGenieTarget(win.Handle, win, ensureSlotExists: false);
                    _genieOverlay.PlayGenieCollapse(
                        snap,
                        fallbackIconRect,
                        _configMgr.Current.Dock.Position,
                        liveTargetRectProvider: dock != null ? () => dock.GetIconScreenRectForWindow(win.Handle, hintExe, hintTitle) : null,
                        dockPosProvider: () => _configMgr.Current.Dock.Position);
                    anyPlayed = true;
                }
            }
            if (anyPlayed)
                Win32Interop.DwmFlush();

            foreach (var win in targets)
                _windowMgr.MinimizeWindow(win.Handle);
        }
        else if (_showDesktopMinimizedHwnds.Count > 0)
        {
            var toRestore = _showDesktopMinimizedHwnds.ToList();
            _showDesktopMinimizedHwnds.Clear();
            foreach (nint h in toRestore)
            {
                if (Win32Interop.IsWindow(h) && Win32Interop.IsIconic(h))
                    RestoreWindowWithGenie(h);
            }
        }
        else
        {
            _windowMgr.ToggleShowDesktop();
        }

        RefreshDockWindows();
    }

    private void DismissTransientPopups(Form? keep = null)
    {
        if (!ReferenceEquals(keep, _contextMenu) && (_contextMenu?.Visible ?? false)) _contextMenu!.Hide();
        if (!ReferenceEquals(keep, _controlCenter) && (_controlCenter?.Visible ?? false)) _controlCenter!.Hide();
        if (!ReferenceEquals(keep, _notificationCenter) && (_notificationCenter?.Visible ?? false)) _notificationCenter!.Hide();
        if (!ReferenceEquals(keep, _launcher) && (_launcher?.Visible ?? false)) _launcher!.Hide();
        if (!ReferenceEquals(keep, _expose) && (_expose?.Visible ?? false)) _expose!.Hide();
        if (!ReferenceEquals(keep, _shutdownVibe) && (_shutdownVibe?.Visible ?? false)) _shutdownVibe!.Hide();
        if (!ReferenceEquals(keep, _clipboardWin) && (_clipboardWin?.Visible ?? false)) _clipboardWin!.Hide();
        if (!ReferenceEquals(keep, _stackPopover) && (_stackPopover?.Visible ?? false)) _stackPopover!.Hide();
        if (!ReferenceEquals(keep, _snipOverlay) && (_snipOverlay?.Visible ?? false)) _snipOverlay!.Hide();
        if (!ReferenceEquals(keep, _snapBar) && (_snapBar?.Visible ?? false)) _snapBar!.DismissBar();
        if (!ReferenceEquals(keep, _appSwitcher) && (_appSwitcher?.Visible ?? false)) _appSwitcher!.Hide();
        if (!ReferenceEquals(keep, _colorPicker) && (_colorPicker?.Visible ?? false)) _colorPicker!.Hide();
    }

    private void ShowShutdownVibe()
    {
        DismissTransientPopups(_shutdownVibe);
        var scr = Screen.FromPoint(Cursor.Position).Bounds;
        int openCount = _windowMgr.GetOpenWindows().Count;
        _shutdownVibe?.ShowForDesktop(scr, openCount);
    }

    private void ExecutePowerAction(CrystalPowerAction action)
    {
        if (action == CrystalPowerAction.ExitCrystalOnly)
        {
            SafeExitApplication();
            return;
        }

        if (action == CrystalPowerAction.Sleep)
        {
            CrystalLogger.Info("Power", "Entering Windows Suspend state via ShutdownVibeWindow.");
            _configMgr.SaveImmediate();
            Application.SetSuspendState(PowerState.Suspend, false, false);
            return;
        }

        CrystalLogger.Info("Power", $"Executing '{action}' after safe desktop restore.");
        RestoreAllHiddenWindows();
        _shellSvc.UnregisterAppBar();
        _shellSvc.RestoreTaskbarIfBackedUp();
        foreach (nint h in _transitionsDisabledHwnds)
        {
            if (Win32Interop.IsWindow(h))
                Win32Interop.SetWindowTransitionsDisabled(h, false);
        }
        _transitionsDisabledHwnds.Clear();
        _configMgr.SaveImmediate();
        _recoveryGuard.EndSessionCleanly();

        string args = action == CrystalPowerAction.Restart ? "/r /t 2" : "/s /t 2";
        string shutdownExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");
        try
        {
            Process.Start(new ProcessStartInfo(shutdownExe, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
        catch (Exception ex)
        {
            CrystalLogger.Error("Power", $"Failed launching shutdown.exe {args}", ex);
        }
        Application.Exit();
    }

    private void OpenGlassLab(string tab = "Glass Lab")
    {
        DismissTransientPopups(_settingsLab);
        _settingsLab?.ShowAndFocus(tab);
    }

    private void OpenControlCenter(Rectangle monitorBounds)
    {
        DismissTransientPopups(_controlCenter);
        _controlCenter?.ToggleAt(monitorBounds, _configMgr.Current.MenuBar.Height);
    }

    private void OpenNotificationCenter(Rectangle monitorBounds)
    {
        DismissTransientPopups(_notificationCenter);
        _notificationCenter?.ToggleAt(monitorBounds, _configMgr.Current.MenuBar.Height);
    }

    private void OpenLauncher()
    {
        DismissTransientPopups(_launcher);
        var scr = Screen.FromPoint(Cursor.Position).Bounds;
        _launcher?.ToggleCentered(scr);
    }

    private void OpenExpose()
    {
        DismissTransientPopups(_expose);
        var scr = Screen.FromPoint(Cursor.Position).Bounds;
        _expose?.ToggleForMonitor(scr);
    }

    private void OpenClipboardHistory()
    {
        if (!_configMgr.Current.WindowManagement.EnableClipboardHistory)
        {
            _hud?.ShowSystemOsd("CLIPBOARD VAULT", "History Vault Paused", "Re-enable in Glass Lab -> Window Mgmt", null, HudGlyph.Clipboard, 1800);
            return;
        }
        DismissTransientPopups(_clipboardWin);
        var scr = Screen.FromPoint(Cursor.Position).Bounds;
        _clipboardWin?.ToggleCentered(scr);
    }

    private void StartScreenCapture()
    {
        DismissTransientPopups(_snipOverlay);
        var scr = Screen.FromPoint(Cursor.Position).Bounds;
        _snipOverlay?.BeginInteractiveSnip(scr);
    }

    private void OpenAppSwitcher()
    {
        DismissTransientPopups(_appSwitcher);
        var scr = Screen.FromPoint(Cursor.Position).Bounds;
        _appSwitcher?.ToggleOrAdvance(scr);
    }

    private void StartColorPicker(Action<ProjectCrystal.Core.Colors.ColorSample>? customApplyCallback = null)
    {
        DismissTransientPopups(_colorPicker);
        var scr = Screen.FromPoint(Cursor.Position).Bounds;
        _colorPicker?.BeginPick(scr, customApplyCallback);
    }

    private void ToggleKeepAwakeMode()
    {
        bool awake = _keepAwakeSvc.Toggle();
        foreach (var mb in _menuBars) mb.MarkDirty();
        _controlCenter?.MarkDirty();
        var amber = new Color4(1f, 0.72f, 0.24f, 1f);
        _hud?.ShowSystemOsd(
            "KEEP AWAKE",
            awake ? "Caffeine Mode Active" : "Sleep Restored",
            awake ? "Display & PC will stay awake" : "Normal power sleep resumed",
            null,
            HudGlyph.Awake,
            1700,
            customAccent: awake ? amber : null);
    }

    private void TogglePinActiveWindow() => TogglePinActiveWindow(0);

    private void TogglePinActiveWindow(nint explicitHwnd)
    {
        nint target = explicitHwnd != 0 ? explicitHwnd : _windowMgr.LastExternalForeground;
        if (target == 0)
        {
            _hud?.ShowSystemOsd("WINDOW PIN", "No Active App Selected", "Focus any window first", null, HudGlyph.Pin, 1400);
            return;
        }
        bool pinned = _windowMgr.ToggleAlwaysOnTop(target);
        _hud?.ShowSystemOsd(
            "WINDOW PIN",
            pinned ? "Pinned Always on Top" : "Unpinned Window",
            pinned ? "Stays floating above other windows" : "Returned to standard window layer",
            null,
            HudGlyph.Pin,
            1550);
    }

    private void CycleActiveWindowOpacity(nint explicitHwnd = 0)
    {
        nint target = explicitHwnd != 0 ? explicitHwnd : _windowMgr.LastExternalForeground;
        if (target == 0) return;
        int pct = _windowMgr.CycleWindowOpacity(target);
        _hud?.ShowSystemOsd(
            "WINDOW OPACITY",
            pct >= 100 ? "100% Opaque" : $"{pct}% Translucent",
            "Window transparency cycled",
            pct / 100f,
            HudGlyph.Pin,
            1350);
    }

    private void ArrangeSideBySide()
    {
        int docked = _windowMgr.ArrangeTopTwoSideBySide(_configMgr.Current.MenuBar.Height, _configMgr.Current.Dock.AutoHide ? 12 : 84);
        _hud?.ShowSystemOsd(
            "SMART SPLIT",
            docked >= 2 ? "Split Top 2 Side-by-Side" : (docked == 1 ? "Snapped Active Left Half" : "No Open Windows"),
            docked >= 2 ? "Left ½ + Right ½ workspace ready" : "",
            null,
            HudGlyph.Split,
            1450);
    }

    private void ShowVolumeHud(float scalar, bool muted)
    {
        _lastVolumeScalar = scalar;
        _lastIsMuted = muted;
        int pct = Math.Clamp((int)MathF.Round(scalar * 100f), 0, 100);
        _hud?.ShowSystemOsd(
            muted ? "AUDIO MUTED" : "VOLUME",
            muted ? "Muted" : $"{pct}%",
            muted ? "System audio silenced" : "Master Output Level",
            muted ? 0f : scalar,
            muted ? HudGlyph.Muted : HudGlyph.Volume,
            1400);
    }

    private string? GetFocusTimerBadgeText()
    {
        if (_notificationCenter is not { IsFocusRunning: true } nc)
            return null;
        int rem = Math.Max(0, (int)Math.Ceiling(nc.FocusRemainingSeconds));
        return $"{rem / 60:00}:{rem % 60:00}";
    }

    private void ExecuteHotCornerAction(HotCornerAction action, Rectangle monitorBounds)
    {
        switch (action)
        {
            case HotCornerAction.Expose:
                OpenExpose();
                break;
            case HotCornerAction.Launcher:
                OpenLauncher();
                break;
            case HotCornerAction.ControlCenter:
                OpenControlCenter(monitorBounds);
                break;
            case HotCornerAction.NotificationCenter:
                OpenNotificationCenter(monitorBounds);
                break;
            case HotCornerAction.ShowDesktop:
                ToggleShowDesktop();
                _hud?.ShowSystemOsd("HOT CORNER", "Show Desktop Toggled", "Desktop peek updated", null, HudGlyph.HotCorner, 1250);
                break;
            case HotCornerAction.ClipboardHistory:
                OpenClipboardHistory();
                break;
            case HotCornerAction.Screenshot:
                StartScreenCapture();
                break;
            case HotCornerAction.PowerVibes:
                ShowShutdownVibe();
                break;
            case HotCornerAction.ToggleTheme:
            {
                bool dark = !DisplayBrightnessService.IsWindowsDarkMode();
                DisplayBrightnessService.SetWindowsDarkMode(dark);
                _configMgr.Update(c => c.Appearance.Theme = dark ? ThemeAppearance.Dark : ThemeAppearance.Royal, true);
                _hud?.ShowSystemOsd("HOT CORNER", dark ? "Dark Mode" : "Royal Mode", "Appearance switched", null, dark ? HudGlyph.ThemeDark : HudGlyph.ThemeLight, 1450);
                break;
            }
            case HotCornerAction.GlassLab:
                OpenGlassLab("Window Mgmt");
                break;
            case HotCornerAction.AppSwitcher:
                OpenAppSwitcher();
                break;
            case HotCornerAction.ColorPicker:
                StartColorPicker();
                break;
            case HotCornerAction.ToggleKeepAwake:
                ToggleKeepAwakeMode();
                break;
            case HotCornerAction.PinActiveWindow:
                TogglePinActiveWindow();
                break;
        }
    }

    private void ShowCrystalSystemMenu(Point pt)
    {
        DismissTransientPopups(_contextMenu);
        _contextMenu?.ShowMenu(pt, new List<CrystalMenuEntry>
        {
            new("Glass Appearance Lab & Settings", () => { DismissTransientPopups(_settingsLab); _settingsLab?.ShowAndFocus("Glass Lab"); }, ShortcutHint: "Lab"),
            new("Wallpaper Studio...", () => OpenGlassLab("Appearance")),
            new("Show Desktop Homescreen", ToggleShowDesktop),
            new("Application Launcher", OpenLauncher, ShortcutHint: "Alt+Space"),
            new("App Switcher", OpenAppSwitcher, ShortcutHint: "Ctrl+Alt+Tab"),
            new("Exposé Window Overview", OpenExpose, ShortcutHint: "Ctrl+Alt+↑"),
            new("Clipboard History Vault", OpenClipboardHistory, ShortcutHint: "Ctrl+Alt+V"),
            new("Screen Capture & Region Snip", StartScreenCapture, ShortcutHint: "Ctrl+Alt+S"),
            new("Color Eyedropper & Loupe", () => StartColorPicker(), ShortcutHint: "Ctrl+Alt+P"),
            new(_keepAwakeSvc.IsAwake ? "Keep Awake: ON (Click to Sleep OK)" : "Keep Awake / Caffeine Mode", ToggleKeepAwakeMode, ShortcutHint: "Ctrl+Alt+A"),
            new("", IsSeparator: true),
            new("Apply Royal Edition Theme", () =>
            {
                _configMgr.Update(ConfigManager.ApplyRoyalEditionTheme, true);
                DisplayBrightnessService.SetWindowsDarkMode(false);
            }),
            new("Toggle Royal / Dark Mode", () =>
            {
                bool dark = !DisplayBrightnessService.IsWindowsDarkMode();
                DisplayBrightnessService.SetWindowsDarkMode(dark);
                _configMgr.Update(c => c.Appearance.Theme = dark ? ThemeAppearance.Dark : ThemeAppearance.Royal, true);
            }),
            new(_shellSvc.IsOriginalTaskbarPeeked ? "Hide Original Windows Taskbar" : "Peek Original Windows Taskbar",
                () => _shellSvc.TogglePeekOriginalTaskbar(_configMgr.Current.ShellMode)),
            new("Sync Dock Pins from Windows", SyncTaskbarPinsFromWindows),
            new("", IsSeparator: true),
            new("Sleep, Restart & Power...", ShowShutdownVibe, ShortcutHint: "Power"),
            new("Safe Exit & Restore Windows Desktop", SafeExitApplication)
        }, 306);
    }

    private void ShowActiveAppMenu(Point pt, WindowInfo? win)
    {
        string title = win?.ProcessName ?? "Desktop";
        bool pinnedTop = win != null && _windowMgr.IsWindowAlwaysOnTop(win.Handle);
        int opacityPct = win != null ? _windowMgr.GetWindowOpacityPercent(win.Handle) : 100;
        _contextMenu?.ShowMenu(pt, new List<CrystalMenuEntry>
        {
            new($"Active: {title}", Enabled: false),
            new("", IsSeparator: true),
            new(pinnedTop ? "Unpin from Top" : "Pin Always on Top", () => TogglePinActiveWindow(win?.Handle ?? 0), Enabled: win != null, ShortcutHint: "Ctrl+Alt+T"),
            new($"Cycle Opacity ({opacityPct}%)", () => CycleActiveWindowOpacity(win?.Handle ?? 0), Enabled: win != null),
            new("Split Top 2 Side-by-Side", ArrangeSideBySide),
            new("", IsSeparator: true),
            new("Snap Left Half", () => SnapWindowWithMorph(win?.Handle ?? 0, SnapTarget.LeftHalf), ShortcutHint: "Ctrl+Alt+←"),
            new("Snap Right Half", () => SnapWindowWithMorph(win?.Handle ?? 0, SnapTarget.RightHalf), ShortcutHint: "Ctrl+Alt+→"),
            new("Snap Top Half", () => SnapWindowWithMorph(win?.Handle ?? 0, SnapTarget.TopHalf)),
            new("Snap Bottom Half", () => SnapWindowWithMorph(win?.Handle ?? 0, SnapTarget.BottomHalf)),
            new("Maximize Window", () => SnapWindowWithMorph(win?.Handle ?? 0, SnapTarget.Maximize), ShortcutHint: "Ctrl+Alt+M"),
            new("Center Focus", () => SnapWindowWithMorph(win?.Handle ?? 0, SnapTarget.CenterFocus)),
            new("", IsSeparator: true),
            new("Minimize", () => { if (win != null) MinimizeWindowWithGenie(win.Handle); }, Enabled: win != null),
            new("Close Window", () => { if (win != null) CloseWindowWithGenie(win.Handle); }, Enabled: win != null)
        }, 268);
    }

    private void ShowDockItemContextMenu(Point pt, DockItemView item)
    {
        if (item.IsSpecialDesktop || item.IsSpecialExpose || item.IsSpecialSettings || item.IsSpecialStack || item.IsSpecialLauncher || item.IsSpecialPower)
        {
            _contextMenu?.ShowMenu(pt, new List<CrystalMenuEntry>
            {
                new(item.IsSpecialDesktop ? "Show Desktop Homescreen" : (item.IsSpecialPower ? "Open Power & Exit..." : $"Open {item.Name}"), () =>
                {
                    if (item.IsSpecialDesktop) ToggleShowDesktop();
                    else if (item.IsSpecialExpose) OpenExpose();
                    else if (item.IsSpecialLauncher) OpenLauncher();
                    else if (item.IsSpecialPower) ShowShutdownVibe();
                    else if (item.IsSpecialSettings) _settingsLab?.ShowAndFocus("Dock");
                }),
                new("Dock Settings...", () => _settingsLab?.ShowAndFocus("Dock"))
            });
            return;
        }

        var entries = new List<CrystalMenuEntry>();
        var allOpen = _windowMgr.GetOpenWindows();
        if (item.IsRunning && item.WindowHandles != null && item.WindowHandles.Count > 0)
        {
            foreach (nint h in item.WindowHandles.Take(8))
            {
                var winObj = allOpen.FirstOrDefault(w => w.Handle == h);
                string title = winObj != null
                    ? (winObj.IsMinimized ? $"Restore: {winObj.Title}" : $"Focus: {winObj.Title}")
                    : $"Focus {item.Name}";
                nint capH = h;
                entries.Add(new(title, () =>
                {
                    if (winObj?.IsMinimized == true)
                        RestoreWindowWithGenie(capH);
                    else
                        _windowMgr.FocusWindow(capH);
                    var latest = _windowMgr.GetOpenWindows();
                    foreach (var d in _docks) d.RebuildItems(latest);
                }));
            }
        }
        else
        {
            entries.Add(new(item.IsRunning ? $"Restore / Focus {item.Name}" : $"Launch {item.Name}", () =>
            {
                if (item.IsRunning && item.ActiveWindowHandle != 0) _windowMgr.FocusWindow(item.ActiveWindowHandle);
                else _appsSvc.LaunchApp(item.Target, item.Arguments);
            }));
        }
        entries.Add(new("Launch New Instance", () => _appsSvc.LaunchApp(item.Target, item.Arguments)));
        entries.Add(new("", IsSeparator: true));

        if (item.IsPinned)
        {
            entries.Add(new("Unpin from Dock", () =>
            {
                _configMgr.Update(c => c.Dock.PinnedApps.RemoveAll(p => $"pin:{p.Id}" == item.Id), true);
                var wins = _windowMgr.GetOpenWindows();
                foreach (var d in _docks) d.RebuildItems(wins);
            }));
        }
        else
        {
            entries.Add(new("Pin to Dock", () =>
            {
                _configMgr.Update(c => c.Dock.PinnedApps.Add(new PinnedAppEntry { Id = Guid.NewGuid().ToString("N")[..8], Name = item.Name, Target = item.Target, Arguments = item.Arguments }), true);
                var wins = _windowMgr.GetOpenWindows();
                foreach (var d in _docks) d.RebuildItems(wins);
            }));
        }

        if (item.IsRunning && item.ActiveWindowHandle != 0)
        {
            entries.Add(new("", IsSeparator: true));
            entries.Add(new("Snap Left", () => SnapWindowWithMorph(item.ActiveWindowHandle, SnapTarget.LeftHalf)));
            entries.Add(new("Snap Right", () => SnapWindowWithMorph(item.ActiveWindowHandle, SnapTarget.RightHalf)));
            entries.Add(new("Minimize", () => MinimizeWindowWithGenie(item.ActiveWindowHandle)));
            entries.Add(new("Close Window", () => CloseWindowWithGenie(item.ActiveWindowHandle)));
        }

        _contextMenu?.ShowMenu(pt, entries, 224);
    }

    private void ShowDockStackPopup(Point pt, DockStackEntry stack)
    {
        DismissTransientPopups(_stackPopover);
        _stackPopover?.ShowForStack(pt, stack);
    }

    private void ShowWidgetContextMenu(Point pt, WidgetPlacement placement)
    {
        _contextMenu?.ShowMenu(pt, new List<CrystalMenuEntry>
        {
            new($"Hide '{placement.Title}'", () =>
            {
                _configMgr.Update(c =>
                {
                    var w = c.Widgets.Items.FirstOrDefault(i => i.Id == placement.Id);
                    if (w != null) w.Enabled = false;
                }, true);
                _widgetsHost?.SyncWidgetsWithConfig();
            }),
            new("Configure Widgets...", () => _settingsLab?.ShowAndFocus("Widgets"))
        });
    }

    private void RegisterGlobalHotkeys()
    {
        if (!_configMgr.Current.WindowManagement.EnableHotkeys) return;
        const uint MOD_ALT = 0x0001;
        const uint MOD_CONTROL = 0x0002;
        const uint MOD_NOREPEAT = 0x4000;

        Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 1, MOD_ALT | MOD_NOREPEAT, (uint)Keys.Space);
        Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 2, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.Up);
        Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 3, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.C);
        Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 4, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.N);
        Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 5, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.Left);
        Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 6, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.Right);
        Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 7, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.M);
        if (_configMgr.Current.WindowManagement.EnableClipboardHistory)
            Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 8, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.V);
        Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 9, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.S);
        Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 10, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.Tab);
        Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 11, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.P);
        Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 12, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.T);
        Win32Interop.RegisterHotKey(_hotkeyWin.Handle, 13, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.A);
    }

    private void OnHotkeyPressed(int id)
    {
        var scr = Screen.FromPoint(Cursor.Position).Bounds;
        switch (id)
        {
            case 1: OpenLauncher(); break;
            case 2: OpenExpose(); break;
            case 3: OpenControlCenter(scr); break;
            case 4: OpenNotificationCenter(scr); break;
            case 5: SnapWindowWithMorph(0, SnapTarget.LeftHalf); break;
            case 6: SnapWindowWithMorph(0, SnapTarget.RightHalf); break;
            case 7: SnapWindowWithMorph(0, SnapTarget.Maximize); break;
            case 8: OpenClipboardHistory(); break;
            case 9: StartScreenCapture(); break;
            case 10: OpenAppSwitcher(); break;
            case 11: StartColorPicker(); break;
            case 12: TogglePinActiveWindow(); break;
            case 13: ToggleKeepAwakeMode(); break;
        }
    }

    private void SuppressMinimizeEvents(nint hwnd, int ms = 1400)
    {
        if (hwnd == 0) return;
        _suppressedMinimizeHwnds[hwnd] = DateTime.UtcNow.AddMilliseconds(ms);
        _suppressedRestoreHwnds.Remove(hwnd);
    }

    private void SuppressRestoreEvents(nint hwnd, int ms = 1400)
    {
        if (hwnd == 0) return;
        _suppressedRestoreHwnds[hwnd] = DateTime.UtcNow.AddMilliseconds(ms);
        _suppressedMinimizeHwnds.Remove(hwnd);
    }

    private void SuppressDestroyEvents(nint hwnd, int ms = 1800)
    {
        if (hwnd != 0)
            _suppressedDestroyHwnds[hwnd] = DateTime.UtcNow.AddMilliseconds(ms);
    }

    private static bool IsSuppressed(Dictionary<nint, DateTime> map, nint hwnd)
    {
        if (map.TryGetValue(hwnd, out var until))
        {
            if (DateTime.UtcNow < until) return true;
            map.Remove(hwnd);
        }
        return false;
    }

    private void TrackHiddenWindow(nint hwnd, int prevExStyle, bool usedDwmCloak, int failsafeMs = 2600)
    {
        if (hwnd == 0) return;
        _hiddenTempWindows[hwnd] = new HiddenWindowState(prevExStyle, usedDwmCloak, DateTime.UtcNow.AddMilliseconds(failsafeMs));
        _ = Task.Delay(failsafeMs + 80).ContinueWith(_ =>
        {
            if (_uiMarshaler.IsDisposed) return;
            _uiMarshaler.BeginInvoke(() => CleanupExpiredHiddenWindows());
        });
    }

    private void RestoreHiddenWindow(nint hwnd)
    {
        if (_hiddenTempWindows.Remove(hwnd, out var st))
            Win32Interop.RestoreWindowVisibility(hwnd, st.PrevExStyle, st.UsedDwmCloak);
        if (_preHiddenLaunchHwnds.Remove(hwnd, out var pre))
        {
            _preHiddenLifecycleHwnds.TryRemove(hwnd, out _);
            Win32Interop.RestoreWindowVisibility(hwnd, pre.PrevExStyle, pre.UsedDwmCloak);
        }
    }

    private void CleanupExpiredHiddenWindows()
    {
        DateTime now = DateTime.UtcNow;
        bool syncNeeded = false;

        foreach (var ckv in _closingHwnds.ToArray())
        {
            nint ch = ckv.Key;
            if (!Win32Interop.IsWindow(ch) || !Win32Interop.IsWindowVisible(ch))
            {
                _closingHwnds.Remove(ch);
                _hiddenTempWindows.Remove(ch);
                _windowMgr.NotifyWindowClosed(ch);
                WindowSnapshotService.Invalidate(ch);
                syncNeeded = true;
            }
            else if (now >= ckv.Value)
            {
                _closingHwnds.Remove(ch);
                _windowMgr.UnmarkWindowClosing(ch);
                syncNeeded = true;
            }
        }

        if (_hiddenTempWindows.Count > 0)
        {
            foreach (var kv in _hiddenTempWindows.ToArray())
            {
                nint h = kv.Key;
                bool isAlive = Win32Interop.IsWindow(h) && Win32Interop.IsWindowVisible(h);
                if (!isAlive)
                {
                    _hiddenTempWindows.Remove(h);
                    continue;
                }

                nint popup = Win32Interop.GetLastActivePopup(h);
                bool hasModalPrompt = popup != 0 && popup != h && Win32Interop.IsWindowVisible(popup);
                if (hasModalPrompt || now >= kv.Value.RestoreDeadlineUtc)
                {
                    CrystalLogger.Debug("Genie", $"Failsafe restoring hidden temp window 0x{h:X} (modalPrompt={hasModalPrompt})");
                    Win32Interop.RestoreWindowVisibility(h, kv.Value.PrevExStyle, kv.Value.UsedDwmCloak);
                    _hiddenTempWindows.Remove(h);
                    if (_closingHwnds.Remove(h))
                    {
                        _windowMgr.UnmarkWindowClosing(h);
                        syncNeeded = true;
                    }
                }
            }
        }

        if (_preHiddenLaunchHwnds.Count > 0)
        {
            foreach (var kv in _preHiddenLaunchHwnds.ToArray())
            {
                if (now >= kv.Value.RestoreDeadlineUtc || !Win32Interop.IsWindow(kv.Key))
                {
                    if (Win32Interop.IsWindow(kv.Key))
                        Win32Interop.RestoreWindowVisibility(kv.Key, kv.Value.PrevExStyle, kv.Value.UsedDwmCloak);
                    _preHiddenLaunchHwnds.Remove(kv.Key);
                    _preHiddenLifecycleHwnds.TryRemove(kv.Key, out _);
                }
            }
        }

        _pendingLaunches.RemoveAll(l => now >= l.ExpiresUtc);
        Volatile.Write(ref _pendingLaunchCount, _pendingLaunches.Count);
        if (syncNeeded && !(_genieOverlay?.HasActiveAnimations ?? false))
            RefreshDockWindows();
    }

    private void RestoreAllHiddenWindows()
    {
        foreach (var kv in _hiddenTempWindows.ToArray())
            Win32Interop.RestoreWindowVisibility(kv.Key, kv.Value.PrevExStyle, kv.Value.UsedDwmCloak);
        _hiddenTempWindows.Clear();
        _closingHwnds.Clear();

        foreach (var kv in _preHiddenLaunchHwnds.ToArray())
            Win32Interop.RestoreWindowVisibility(kv.Key, kv.Value.PrevExStyle, kv.Value.UsedDwmCloak);
        _preHiddenLaunchHwnds.Clear();
        _preHiddenLifecycleHwnds.Clear();
    }

    private (string? HintExe, string? HintTitle, Rectangle FallbackIconRect, DockWindow? Dock) ResolveWindowGenieTarget(
        nint hwnd,
        WindowInfo? winInfo,
        Rectangle? explicitIconRect = null,
        bool ensureSlotExists = false)
    {
        string? hintExe = winInfo?.ExecutablePath ?? winInfo?.ProcessName;
        string? hintTitle = winInfo?.Title;
        Rectangle fallbackIconRect = explicitIconRect ?? ResolveDockIconRect(hwnd, hintExe, hintTitle, ensureSlotExists);
        var dock = ResolveDockForWindow(hwnd);
        return (hintExe, hintTitle, fallbackIconRect, dock);
    }

    private string GetProcessStemForWindow(nint hwnd, out uint pid)
    {
        pid = 0;
        _ = Win32Interop.GetWindowThreadProcessId(hwnd, out pid);
        if (pid == 0) return "";
        if (_pidStemCache.TryGetValue(pid, out string? cached)) return cached;

        string stem = "";
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            stem = proc.ProcessName ?? "";
        }
        catch { }

        if (_pidStemCache.Count > 96) _pidStemCache.Clear();
        _pidStemCache[pid] = stem;
        return stem;
    }

    private nint ResolveDockHwndForOverlay()
    {
        var visibleDock = _docks.FirstOrDefault(d => d.Visible);
        if (visibleDock != null && visibleDock.IsHandleCreated) return visibleDock.Handle;
        var visibleBar = _menuBars.FirstOrDefault(m => m.Visible);
        if (visibleBar != null && visibleBar.IsHandleCreated) return visibleBar.Handle;
        return 0;
    }

    private DockWindow? ResolveDockForWindow(nint hwnd)
    {
        if (_docks.Count == 0) return null;
        if (hwnd != 0 && Win32Interop.IsWindow(hwnd))
        {
            var scr = Screen.FromHandle(hwnd);
            var matched = _docks.FirstOrDefault(d => d.Bounds.IntersectsWith(scr.Bounds));
            if (matched != null) return matched;
        }
        return _docks[0];
    }

    private Rectangle ResolveDockIconRect(nint hwnd, string? processPath = null, string? title = null, bool ensureSlotExists = false)
    {
        var dock = ResolveDockForWindow(hwnd);
        if (dock != null)
        {
            if (ensureSlotExists && hwnd != 0 && !dock.HasSlotForWindow(hwnd, processPath, title))
                dock.RebuildItems(_windowMgr.GetOpenWindows());
            return dock.GetIconScreenRectForWindow(hwnd, processPath, title);
        }

        var bounds = (hwnd != 0 && Win32Interop.IsWindow(hwnd) ? Screen.FromHandle(hwnd) : (Screen.PrimaryScreen ?? Screen.AllScreens[0])).Bounds;
        return new Rectangle(bounds.Left + bounds.Width / 2 - 26, bounds.Bottom - 72, 52, 52);
    }

    private void PeekDockForGenie(nint hwnd = 0)
    {
        if (!_configMgr.Current.Dock.AutoHide) return;
        var targetDock = ResolveDockForWindow(hwnd);
        if (targetDock != null) targetDock.PeekTemporarily(950);
        else foreach (var d in _docks) d.PeekTemporarily(950);
    }

    private void LaunchAppWithGenie(string target, string? arguments, string appName, Rectangle iconRect)
    {
        PeekDockForGenie();
        foreach (var d in _docks)
            d.TriggerLaunchBounce(target, appName);

        Rectangle effectiveIconRect = iconRect.Width >= 24 && iconRect.Height >= 24
            ? iconRect
            : ResolveDockIconRect(0, target, appName);

        string exeStem = Path.IsPathRooted(target) || target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(target)
            : "";

        _pendingLaunches.RemoveAll(l => DateTime.UtcNow >= l.ExpiresUtc);
        var pending = new PendingAppLaunch(target, exeStem, appName, effectiveIconRect, 0, DateTime.UtcNow.AddSeconds(5.0));
        _pendingLaunches.Add(pending);
        Volatile.Write(ref _pendingLaunchCount, _pendingLaunches.Count);

        if (_appsSvc.LaunchApp(target, arguments ?? "", out int startedPid) && startedPid > 0)
        {
            int idx = _pendingLaunches.IndexOf(pending);
            if (idx >= 0)
                _pendingLaunches[idx] = pending with { ProcessId = startedPid };
        }
    }

    private void EnsureDwmTransitionSuppressed(nint hwnd)
    {
        if (hwnd == 0 || _safeMode || !_transitionsDisabledHwnds.Add(hwnd)) return;
        _trackedLifecycleHwnds.TryAdd(hwnd, 1);
        Win32Interop.SetWindowTransitionsDisabled(hwnd, true);
    }

    private static WindowSnapshot AlignSnapshotBoundsToMonitor(WindowSnapshot snap, Rectangle liveBounds)
    {
        if (Math.Abs(liveBounds.Width - snap.Width) > 24 || Math.Abs(liveBounds.Height - snap.Height) > 24)
            return snap;

        var monBounds = Screen.FromRectangle(liveBounds).Bounds;
        int x = Math.Max(monBounds.Left, liveBounds.X);
        int y = Math.Max(monBounds.Top, liveBounds.Y);
        return snap with { ScreenBounds = new Rectangle(x, y, snap.Width, snap.Height) };
    }

    private void MinimizeWindowWithGenie(nint hwnd, Rectangle? explicitIconRect = null, WindowInfo? knownWinInfo = null, bool flushDwm = true)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd) || Win32Interop.IsIconic(hwnd)) return;
        if (_genieOverlay != null && _genieOverlay.IsAnimatingHwnd(hwnd, out bool curIsEmerge) && !curIsEmerge)
            return;
        SuppressMinimizeEvents(hwnd, 2200);
        _pendingRestoreHwnds.Remove(hwnd);
        EnsureDwmTransitionSuppressed(hwnd);

        PeekDockForGenie(hwnd);
        bool allowWgc = !(_genieOverlay?.HasActiveAnimations ?? false);
        var snap = WindowSnapshotService.CaptureWindow(hwnd, allowScreenFallback: allowWgc, wgcFallback: _backdrop)
                   ?? WindowSnapshotService.GetCached(hwnd, TimeSpan.FromSeconds(12));
        var winInfo = knownWinInfo
                      ?? (_trackedWindows.TryGetValue(hwnd, out var tracked) ? tracked : null)
                      ?? _windowMgr.GetOpenWindows().FirstOrDefault(w => w.Handle == hwnd);
        var (hintExe, hintTitle, fallbackIconRect, dock) = ResolveWindowGenieTarget(hwnd, winInfo, explicitIconRect, ensureSlotExists: true);

        if (snap != null && _genieOverlay != null && !_safeMode)
        {
            _genieOverlay.PlayGenieCollapse(
                snap,
                fallbackIconRect,
                _configMgr.Current.Dock.Position,
                liveTargetRectProvider: dock != null ? () => dock.GetIconScreenRectForWindow(hwnd, hintExe, hintTitle) : null,
                dockPosProvider: () => _configMgr.Current.Dock.Position,
                onComplete: () => _deferredDockSyncAfterGenie = true);
            if (flushDwm)
                Win32Interop.DwmFlush(); // Present Frame 0 before hiding real HWND to prevent 1-frame empty flash
        }
        foreach (var d in _docks) d.NotifyWindowMinimized(hwnd);
        _windowMgr.MinimizeWindow(hwnd);

        // Verify async minimize took effect (e.g. Electron / Visual Studio frameless windows) without letting Dock drift stale
        _ = Task.Delay(180).ContinueWith(_ =>
        {
            if (_uiMarshaler.IsDisposed || _disposed) return;
            _uiMarshaler.BeginInvoke(() =>
            {
                if (_disposed || _pendingRestoreHwnds.Contains(hwnd) || !Win32Interop.IsWindow(hwnd)) return;
                if (Win32Interop.IsWindowVisible(hwnd) && !Win32Interop.IsIconic(hwnd) && IsSuppressed(_suppressedMinimizeHwnds, hwnd))
                {
                    Win32Interop.PostMessage(hwnd, Win32Interop.WM_SYSCOMMAND, Win32Interop.SC_MINIMIZE, 0);
                }
                if (!(_genieOverlay?.HasActiveAnimations ?? false))
                    RefreshDockWindows();
                else
                    _deferredDockSyncAfterGenie = true;
            });
        });
    }

    private void RestoreWindowWithGenie(nint hwnd, Rectangle? explicitIconRect = null)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return;
        if (!_pendingRestoreHwnds.Add(hwnd)) return;

        SuppressRestoreEvents(hwnd, 1800);
        EnsureDwmTransitionSuppressed(hwnd);

        var winInfo = _windowMgr.GetOpenWindows().FirstOrDefault(w => w.Handle == hwnd)
                      ?? (_trackedWindows.TryGetValue(hwnd, out var tracked) ? tracked : null);
        var (hintExe, hintTitle, fallbackIconRect, dock) = ResolveWindowGenieTarget(hwnd, winInfo, explicitIconRect, ensureSlotExists: true);

        if (_genieOverlay == null || _safeMode)
        {
            _pendingRestoreHwnds.Remove(hwnd);
            _windowMgr.FocusWindow(hwnd);
            return;
        }

        PeekDockForGenie(hwnd);

        // Preferred zero-flicker restore: if a recent snapshot is cached, emerge while the real HWND remains iconic,
        // then restore & focus underneath the held final frame of GenieOverlayWindow (avoids Chromium style-toggle blink).
        var cachedSnap = WindowSnapshotService.GetCached(hwnd, TimeSpan.FromMinutes(30));
        if (cachedSnap != null)
        {
            if (WindowSnapshotService.TryGetRenderBounds(hwnd, out var liveBounds)
                && liveBounds.X > -10000 && liveBounds.Y > -10000
                && liveBounds.Width >= 140 && liveBounds.Height >= 90)
            {
                cachedSnap = AlignSnapshotBoundsToMonitor(cachedSnap, liveBounds);
            }

            CrystalLogger.Info("Genie", $"Restore (cached) hwnd=0x{hwnd:X} bounds={cachedSnap.ScreenBounds} target={fallbackIconRect}");
            _genieOverlay.PlayGenieEmerge(
                cachedSnap,
                fallbackIconRect,
                _configMgr.Current.Dock.Position,
                liveTargetRectProvider: dock != null ? () => dock.GetIconScreenRectForWindow(hwnd, hintExe, hintTitle) : null,
                dockPosProvider: () => _configMgr.Current.Dock.Position,
                onComplete: () =>
                {
                    _pendingRestoreHwnds.Remove(hwnd);
                    if (Win32Interop.IsWindow(hwnd))
                    {
                        SuppressRestoreEvents(hwnd, 1200);
                        EnsureDwmTransitionSuppressed(hwnd);
                        _windowMgr.FocusWindow(hwnd);
                        foreach (var d in _docks) d.NotifyWindowForeground(hwnd);
                    }
                    _deferredDockSyncAfterGenie = true;
                });
            return;
        }

        // Uncached fallback (window was minimized before Crystal launched): hide via layered alpha=0 before SW_RESTORE,
        // capture full content via PrintWindow, play GenieEmerge, then reveal seamlessly under the held final frame.
        bool hidden = Win32Interop.TryHideWindowVisually(hwnd, out int prevExStyle, out bool usedDwmCloak);
        if (!hidden)
        {
            CrystalLogger.Info("Genie", $"Restore (uncached direct fallback) hwnd=0x{hwnd:X}: pre-hide unavailable.");
            _pendingRestoreHwnds.Remove(hwnd);
            _windowMgr.FocusWindow(hwnd);
            RefreshDockWindows();
            return;
        }

        TrackHiddenWindow(hwnd, prevExStyle, usedDwmCloak, failsafeMs: 2600);
        Win32Interop.ShowWindow(hwnd, Win32Interop.SW_RESTORE);
        _ = Task.Delay(55).ContinueWith(_ =>
        {
            if (_uiMarshaler.IsDisposed) return;
            _uiMarshaler.BeginInvoke(() =>
            {
                if (!Win32Interop.IsWindow(hwnd))
                {
                    _pendingRestoreHwnds.Remove(hwnd);
                    _hiddenTempWindows.Remove(hwnd);
                    return;
                }

                var snap = WindowSnapshotService.CaptureWindow(hwnd, allowScreenFallback: false);
                if (snap != null)
                {
                    if (WindowSnapshotService.TryGetRenderBounds(hwnd, out var liveBounds))
                        snap = AlignSnapshotBoundsToMonitor(snap, liveBounds);

                    CrystalLogger.Info("Genie", $"Restore (uncached PrintWindow) hwnd=0x{hwnd:X} bounds={snap.ScreenBounds} target={fallbackIconRect}");
                    _genieOverlay.PlayGenieEmerge(
                        snap,
                        fallbackIconRect,
                        _configMgr.Current.Dock.Position,
                        liveTargetRectProvider: dock != null ? () => dock.GetIconScreenRectForWindow(hwnd, hintExe, hintTitle) : null,
                        dockPosProvider: () => _configMgr.Current.Dock.Position,
                        onComplete: () =>
                        {
                            _pendingRestoreHwnds.Remove(hwnd);
                            RestoreHiddenWindow(hwnd);
                            SuppressRestoreEvents(hwnd, 1200);
                            _windowMgr.FocusWindow(hwnd);
                            foreach (var d in _docks) d.NotifyWindowForeground(hwnd);
                            _deferredDockSyncAfterGenie = true;
                        });
                }
                else
                {
                    CrystalLogger.Info("Genie", $"Restore (uncached capture null) hwnd=0x{hwnd:X}; revealing directly.");
                    _pendingRestoreHwnds.Remove(hwnd);
                    RestoreHiddenWindow(hwnd);
                    _windowMgr.FocusWindow(hwnd);
                    RefreshDockWindows();
                }
            });
        });
    }

    private void CloseWindowWithGenie(nint hwnd, Rectangle? explicitIconRect = null)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return;
        if (_genieOverlay != null && _genieOverlay.IsAnimatingHwnd(hwnd, out bool curIsEmerge) && !curIsEmerge)
            return;
        SuppressMinimizeEvents(hwnd, 2500);
        SuppressDestroyEvents(hwnd, 4000);
        EnsureDwmTransitionSuppressed(hwnd);

        _closingHwnds[hwnd] = DateTime.UtcNow.AddMilliseconds(3200);
        _trackedLifecycleHwnds.TryAdd(hwnd, 1);
        _windowMgr.MarkWindowClosing(hwnd, 3200);
        _trackedWindows.Remove(hwnd);
        _pendingRestoreHwnds.Remove(hwnd);

        PeekDockForGenie(hwnd);
        bool allowWgc = !(_genieOverlay?.HasActiveAnimations ?? false);
        var snap = WindowSnapshotService.CaptureWindow(hwnd, allowScreenFallback: allowWgc, wgcFallback: _backdrop)
                   ?? WindowSnapshotService.GetCached(hwnd, TimeSpan.FromSeconds(12));
        var winInfo = _windowMgr.GetOpenWindows().FirstOrDefault(w => w.Handle == hwnd);
        var (hintExe, hintTitle, fallbackIconRect, dock) = ResolveWindowGenieTarget(hwnd, winInfo, explicitIconRect, ensureSlotExists: false);

        foreach (var d in _docks) d.NotifyWindowClosed(hwnd);

        if (snap != null && _genieOverlay != null && !_safeMode)
        {
            _genieOverlay.PlayGenieCollapse(
                snap,
                fallbackIconRect,
                _configMgr.Current.Dock.Position,
                liveTargetRectProvider: dock != null ? () => dock.GetIconScreenRectForWindow(hwnd, hintExe, hintTitle) : null,
                dockPosProvider: () => _configMgr.Current.Dock.Position,
                onComplete: () =>
                {
                    // Never unconditionally unhide on collapse completion (slow-closing Visual Studio / VS Code
                    // windows take >420ms to teardown); CleanupExpiredHiddenWindows reveals only if an owned modal
                    // save prompt spawns or close is aborted after timeout.
                    WindowSnapshotService.Invalidate(hwnd);
                    _deferredDockSyncAfterGenie = true;
                });
            Win32Interop.DwmFlush();
            if (Win32Interop.TryHideWindowVisually(hwnd, out int prevExStyle, out bool usedDwmCloak))
                TrackHiddenWindow(hwnd, prevExStyle, usedDwmCloak, failsafeMs: 2800);
            _windowMgr.CloseWindow(hwnd);

            _ = Task.Delay(300).ContinueWith(_ =>
            {
                if (_uiMarshaler.IsDisposed || _disposed) return;
                _uiMarshaler.BeginInvoke(() =>
                {
                    if (!Win32Interop.IsWindow(hwnd) || !Win32Interop.IsWindowVisible(hwnd))
                    {
                        _closingHwnds.Remove(hwnd);
                        _hiddenTempWindows.Remove(hwnd);
                        _windowMgr.NotifyWindowClosed(hwnd);
                        if (!(_genieOverlay?.HasActiveAnimations ?? false))
                            RefreshDockWindows();
                        return;
                    }

                    nint popup = Win32Interop.GetLastActivePopup(hwnd);
                    if (popup != 0 && popup != hwnd && Win32Interop.IsWindowVisible(popup))
                    {
                        _closingHwnds.Remove(hwnd);
                        _windowMgr.UnmarkWindowClosing(hwnd);
                        RestoreHiddenWindow(hwnd);
                        RefreshDockWindows();
                    }
                });
            });
        }
        else
        {
            WindowSnapshotService.Invalidate(hwnd);
            _windowMgr.CloseWindow(hwnd);
            RefreshDockWindows();
        }
    }

    private void SnapWindowWithMorph(nint hwnd, SnapTarget target)
    {
        nint targetHwnd = hwnd != 0 ? hwnd : _windowMgr.GetForegroundExternalWindow()?.Handle ?? 0;
        if (targetHwnd == 0) return;
        EnsureDwmTransitionSuppressed(targetHwnd);

        bool allowWgc = !(_genieOverlay?.HasActiveAnimations ?? false);
        var beforeSnap = (_genieOverlay != null && !_safeMode)
            ? WindowSnapshotService.CaptureWindow(targetHwnd, allowScreenFallback: allowWgc, wgcFallback: _backdrop)
            : null;

        int prevExStyle = 0;
        bool usedDwmCloak = false;
        bool hidden = beforeSnap != null && Win32Interop.TryHideWindowVisually(targetHwnd, out prevExStyle, out usedDwmCloak);
        if (hidden)
            TrackHiddenWindow(targetHwnd, prevExStyle, usedDwmCloak, failsafeMs: 1800);

        bool snapped = _windowMgr.SnapWindow(targetHwnd, target, 12, 12);
        if (snapped && beforeSnap != null && WindowSnapshotService.TryGetRenderBounds(targetHwnd, out var newRect) && _genieOverlay != null)
        {
            var monBounds = Screen.FromHandle(targetHwnd).Bounds;
            var alignedRect = new Rectangle(
                Math.Max(monBounds.Left, newRect.X),
                Math.Max(monBounds.Top, newRect.Y),
                Math.Min(monBounds.Width, newRect.Width),
                Math.Min(monBounds.Height, newRect.Height));
            _genieOverlay.PlayWindowMorph(beforeSnap, alignedRect, () =>
            {
                if (hidden) RestoreHiddenWindow(targetHwnd);
                _windowMgr.FocusWindow(targetHwnd);
                Win32Interop.DwmFlush();
            });
        }
        else if (hidden)
        {
            RestoreHiddenWindow(targetHwnd);
        }
    }

    private void OnExternalForegroundChanged(nint hwnd)
    {
        if (hwnd == 0 || _safeMode || _closingHwnds.ContainsKey(hwnd)) return;

        // Avoid blocking UI-thread EnumWindows (~80-120ms) while Genie VBlank frames are actively rendering
        if (_genieOverlay?.HasActiveAnimations ?? false)
        {
            foreach (var d in _docks) d.NotifyWindowForeground(hwnd);
            _deferredDockSyncAfterGenie = true;
            return;
        }

        // Fast path: if all Docks already know this window and it's tracked, update Dock & MenuBar cleanly
        bool anyDockMissed = false;
        foreach (var d in _docks)
        {
            if (!d.NotifyWindowForeground(hwnd))
                anyDockMissed = true;
        }

        WindowInfo? winInfo = null;
        IReadOnlyList<WindowInfo>? openWins = null;
        if (anyDockMissed || !_trackedWindows.TryGetValue(hwnd, out winInfo))
        {
            openWins = _windowMgr.GetOpenWindows();
            winInfo = openWins.FirstOrDefault(w => w.Handle == hwnd);
        }

        if (winInfo == null || winInfo.IsMinimized || winInfo.Width < 100 || winInfo.Height < 80)
        {
            // When focus transitions to the desktop (e.g. closing the last app window), sync Dock/MenuBar/Widgets immediately
            if (openWins != null)
            {
                var fgWin = _windowMgr.GetForegroundExternalWindow(openWins);
                _widgetsHost?.UpdateOcclusion(openWins);
                foreach (var d in _docks) d.RebuildItems(openWins);
                foreach (var mb in _menuBars)
                {
                    mb.UpdateLiveStatus(fgWin, _lastNetStatus, _lastBtStatus, _lastBatStatus, _lastMediaStatus, _lastVolumeScalar, _lastIsMuted, _lastNotifCount);
                    mb.RefreshClockIfChanged();
                }
            }
            return;
        }

        _trackedWindows[hwnd] = winInfo;
        _trackedLifecycleHwnds.TryAdd(hwnd, 1);
        EnsureDwmTransitionSuppressed(hwnd);

        if (_widgetsHost != null)
        {
            if (openWins != null) _widgetsHost.UpdateOcclusion(openWins);
            else _widgetsHost.IsOccluded = winInfo.IsMaximized || (winInfo.Width >= 1400 && winInfo.Height >= 860);
        }

        foreach (var mb in _menuBars)
        {
            mb.UpdateLiveStatus(winInfo, _lastNetStatus, _lastBtStatus, _lastBatStatus, _lastMediaStatus, _lastVolumeScalar, _lastIsMuted, _lastNotifCount);
            mb.RefreshClockIfChanged();
        }

        if (anyDockMissed && openWins != null)
        {
            foreach (var d in _docks) d.RebuildItems(openWins);
        }

        _ = Task.Delay(140).ContinueWith(_ =>
        {
            if (!_disposed
                && !(_genieOverlay?.HasActiveAnimations ?? false)
                && Win32Interop.IsWindow(hwnd)
                && !Win32Interop.IsIconic(hwnd)
                && !_hiddenTempWindows.ContainsKey(hwnd)
                && WindowSnapshotService.GetCached(hwnd, TimeSpan.FromSeconds(15)) == null)
            {
                WindowSnapshotService.CaptureWindow(hwnd, allowScreenFallback: true, wgcFallback: _backdrop);
            }
        });
    }

    private void OnExternalMinimizeStarted(nint hwnd)
    {
        if (_closingHwnds.ContainsKey(hwnd) || IsSuppressed(_suppressedMinimizeHwnds, hwnd) || _genieOverlay == null || _safeMode) return;
        if (!Win32Interop.IsWindow(hwnd) || !Win32Interop.IsWindowVisible(hwnd)) return;
        if (_genieOverlay.IsAnimatingHwnd(hwnd, out bool curEmerge) && !curEmerge) return;
        SuppressMinimizeEvents(hwnd, 2000);
        _pendingRestoreHwnds.Remove(hwnd);
        EnsureDwmTransitionSuppressed(hwnd);

        var winInfo = _windowMgr.GetOpenWindows().FirstOrDefault(w => w.Handle == hwnd)
                      ?? (_trackedWindows.TryGetValue(hwnd, out var tracked) ? tracked : null);
        if (winInfo == null) return;

        bool allowWgc = !_genieOverlay.HasActiveAnimations;
        var snap = WindowSnapshotService.GetCached(hwnd, TimeSpan.FromSeconds(12))
                   ?? WindowSnapshotService.CaptureWindow(hwnd, allowScreenFallback: allowWgc, wgcFallback: _backdrop);
        if (snap == null) return;

        PeekDockForGenie(hwnd);
        var (hintExe, hintTitle, fallbackIconRect, dock) = ResolveWindowGenieTarget(hwnd, winInfo, ensureSlotExists: true);
        _genieOverlay.PlayGenieCollapse(
            snap,
            fallbackIconRect,
            _configMgr.Current.Dock.Position,
            liveTargetRectProvider: dock != null ? () => dock.GetIconScreenRectForWindow(hwnd, hintExe, hintTitle) : null,
            dockPosProvider: () => _configMgr.Current.Dock.Position,
            onComplete: () => _deferredDockSyncAfterGenie = true);
        foreach (var d in _docks) d.NotifyWindowMinimized(hwnd);
        _deferredDockSyncAfterGenie = true;
    }

    private void PreHideForExternalRestore(nint hwnd)
    {
        if (IsSuppressed(_suppressedRestoreHwnds, hwnd) || _pendingRestoreHwnds.Contains(hwnd) || _genieOverlay == null || _safeMode)
            return;

        if (!_trackedWindows.TryGetValue(hwnd, out var winInfo))
            winInfo = _windowMgr.GetOpenWindows().FirstOrDefault(w => w.Handle == hwnd);
        if (winInfo == null) return;

        SuppressRestoreEvents(hwnd, 1400);
        EnsureDwmTransitionSuppressed(hwnd);

        bool hidden = Win32Interop.TryHideWindowVisually(hwnd, out int prevExStyle, out bool usedDwmCloak);
        if (hidden)
            TrackHiddenWindow(hwnd, prevExStyle, usedDwmCloak, failsafeMs: 2600);
        else
            CrystalLogger.Debug("Genie", $"External restore pre-hide skipped for 0x{hwnd:X} ({winInfo.ProcessName}).");

        _uiMarshaler.BeginInvoke(() => ContinueExternalMinimizeEnded(hwnd, winInfo, hidden));
    }

    private void ContinueExternalMinimizeEnded(nint hwnd, WindowInfo winInfo, bool wasHidden)
    {
        if (!Win32Interop.IsWindow(hwnd) || _genieOverlay == null || _safeMode)
        {
            if (wasHidden) RestoreHiddenWindow(hwnd);
            return;
        }

        if (!wasHidden)
            return;

        var snap = WindowSnapshotService.GetCached(hwnd, TimeSpan.FromMinutes(30))
                   ?? WindowSnapshotService.CaptureWindow(hwnd, allowScreenFallback: false);
        if (snap == null)
        {
            _ = Task.Delay(50).ContinueWith(_ =>
            {
                if (_uiMarshaler.IsDisposed) return;
                _uiMarshaler.BeginInvoke(() =>
                {
                    var delayedSnap = Win32Interop.IsWindow(hwnd)
                        ? WindowSnapshotService.CaptureWindow(hwnd, allowScreenFallback: false)
                        : null;
                    if (delayedSnap != null)
                        PlayExternalEmerge(hwnd, winInfo, delayedSnap);
                    else
                    {
                        CrystalLogger.Debug("Genie", $"External restore snapshot null for 0x{hwnd:X}; revealing directly.");
                        RestoreHiddenWindow(hwnd);
                    }
                });
            });
            return;
        }

        PlayExternalEmerge(hwnd, winInfo, snap);
    }

    private void PlayExternalEmerge(nint hwnd, WindowInfo winInfo, WindowSnapshot snap)
    {
        if (_genieOverlay == null || !Win32Interop.IsWindow(hwnd))
        {
            RestoreHiddenWindow(hwnd);
            return;
        }

        if (WindowSnapshotService.TryGetRenderBounds(hwnd, out var liveBounds))
            snap = AlignSnapshotBoundsToMonitor(snap, liveBounds);

        PeekDockForGenie(hwnd);
        var (hintExe, hintTitle, fallbackIconRect, dock) = ResolveWindowGenieTarget(hwnd, winInfo, ensureSlotExists: true);
        CrystalLogger.Info("Genie", $"Restore (external) hwnd=0x{hwnd:X} bounds={snap.ScreenBounds} target={fallbackIconRect}");
        _genieOverlay.PlayGenieEmerge(
            snap,
            fallbackIconRect,
            _configMgr.Current.Dock.Position,
            liveTargetRectProvider: dock != null ? () => dock.GetIconScreenRectForWindow(hwnd, hintExe, hintTitle) : null,
            dockPosProvider: () => _configMgr.Current.Dock.Position,
            onComplete: () =>
            {
                RestoreHiddenWindow(hwnd);
                SuppressRestoreEvents(hwnd, 900);
                _windowMgr.FocusWindow(hwnd);
                foreach (var d in _docks) d.NotifyWindowForeground(hwnd);
                _deferredDockSyncAfterGenie = true;
            });
    }

    private static bool DoesWindowMatchPendingLaunch(PendingAppLaunch launch, uint pid, string procStem)
    {
        if (launch.ProcessId > 0 && pid == (uint)launch.ProcessId) return true;
        if (string.IsNullOrWhiteSpace(procStem)) return false;

        if (procStem.Contains("ProjectCrystal", StringComparison.OrdinalIgnoreCase)
            || procStem.Equals("SearchHost", StringComparison.OrdinalIgnoreCase)
            || procStem.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase)
            || procStem.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase)
            || procStem.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase)
            || procStem.Equals("ctfmon", StringComparison.OrdinalIgnoreCase)
            || procStem.Equals("conhost", StringComparison.OrdinalIgnoreCase)
            || procStem.Equals("dwm", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(launch.ExeStem) && procStem.Equals(launch.ExeStem, StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.IsNullOrEmpty(launch.ExeStem) && procStem.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            return true;

        string normProc = new string(procStem.Where(char.IsLetterOrDigit).ToArray());
        string normApp = new string(launch.AppName.Where(char.IsLetterOrDigit).ToArray());
        if (normProc.Length >= 3 && normApp.Length >= 3
            && (normApp.Contains(normProc, StringComparison.OrdinalIgnoreCase)
                || normProc.Contains(normApp, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (procStem.Length >= 4 && launch.Target.Contains(procStem, StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private void OnExternalWindowCreated(nint hwnd)
    {
        if (_pendingLaunches.Count == 0 || _safeMode || _genieOverlay == null || hwnd == 0) return;
        DateTime now = DateTime.UtcNow;
        _pendingLaunches.RemoveAll(l => now >= l.ExpiresUtc);
        Volatile.Write(ref _pendingLaunchCount, _pendingLaunches.Count);
        if (_pendingLaunches.Count == 0) return;

        // Only pre-hide genuinely unshown top-level app windows BEFORE first show; never hijack an already-visible window.
        if (Win32Interop.IsWindowVisible(hwnd) || !Win32Interop.IsCandidateTopLevelAppWindow(hwnd))
            return;

        string procStem = GetProcessStemForWindow(hwnd, out uint pid);
        PendingAppLaunch? matched = null;
        foreach (var candidate in _pendingLaunches)
        {
            if (DoesWindowMatchPendingLaunch(candidate, pid, procStem))
            {
                matched = candidate;
                break;
            }
        }
        if (matched == null) return;

        EnsureDwmTransitionSuppressed(hwnd);
        if (!Win32Interop.TryHideWindowVisually(hwnd, out int prevExStyle, out bool usedDwmCloak))
            return;

        _preHiddenLaunchHwnds[hwnd] = new PreHiddenLaunchWindow(hwnd, matched, prevExStyle, usedDwmCloak, now.AddSeconds(2.5));
        _preHiddenLifecycleHwnds.TryAdd(hwnd, 1);
        _ = Task.Delay(2600).ContinueWith(_ =>
        {
            if (_uiMarshaler.IsDisposed) return;
            _uiMarshaler.BeginInvoke(() => CleanupExpiredHiddenWindows());
        });
    }

    private void OnExternalWindowShown(nint hwnd)
    {
        if (!_preHiddenLaunchHwnds.TryGetValue(hwnd, out var pre)) return;
        _preHiddenLaunchHwnds.Remove(hwnd);
        _preHiddenLifecycleHwnds.TryRemove(hwnd, out _);

        if (!Win32Interop.IsWindow(hwnd) || _genieOverlay == null || _safeMode)
        {
            Win32Interop.RestoreWindowVisibility(hwnd, pre.PrevExStyle, pre.UsedDwmCloak);
            return;
        }

        if (WindowSnapshotService.TryGetRenderBounds(hwnd, out var initBounds) && (initBounds.Width < 140 || initBounds.Height < 90))
        {
            // Small helper/splash stub rather than the real application window: reveal immediately without consuming pending launch.
            Win32Interop.RestoreWindowVisibility(hwnd, pre.PrevExStyle, pre.UsedDwmCloak);
            return;
        }

        _pendingLaunches.Remove(pre.Launch);
        Volatile.Write(ref _pendingLaunchCount, _pendingLaunches.Count);
        TrackHiddenWindow(hwnd, pre.PrevExStyle, pre.UsedDwmCloak, failsafeMs: 2600);
        ScheduleLaunchSnapshotAndEmerge(hwnd, pre.Launch, attempt: 0);
    }

    private void ScheduleLaunchSnapshotAndEmerge(nint hwnd, PendingAppLaunch launch, int attempt)
    {
        int delayMs = attempt switch
        {
            0 => 50,
            1 => 65,
            2 => 80,
            _ => 90
        };

        _ = Task.Delay(delayMs).ContinueWith(_ =>
        {
            if (_uiMarshaler.IsDisposed) return;
            _uiMarshaler.BeginInvoke(() =>
            {
                if (!Win32Interop.IsWindow(hwnd) || Win32Interop.IsIconic(hwnd) || !Win32Interop.IsWindowVisible(hwnd))
                {
                    RestoreHiddenWindow(hwnd);
                    return;
                }

                if (_genieOverlay == null || _safeMode)
                {
                    RestoreHiddenWindow(hwnd);
                    _windowMgr.FocusWindow(hwnd);
                    return;
                }

                bool hasBounds = WindowSnapshotService.TryGetRenderBounds(hwnd, out var bounds) && bounds.Width >= 140 && bounds.Height >= 90;
                var snap = hasBounds ? WindowSnapshotService.CaptureWindow(hwnd, allowScreenFallback: false) : null;
                if (snap == null && attempt < 3)
                {
                    ScheduleLaunchSnapshotAndEmerge(hwnd, launch, attempt + 1);
                    return;
                }

                if (snap != null)
                {
                    snap = AlignSnapshotBoundsToMonitor(snap, bounds);
                    PeekDockForGenie(hwnd);
                    var dock = ResolveDockForWindow(hwnd);
                    Rectangle fallbackIcon = dock != null
                        ? dock.GetIconScreenRectForWindow(hwnd, launch.Target, launch.AppName)
                        : launch.IconRect;
                    if (fallbackIcon.Width < 24 || fallbackIcon.Height < 24)
                        fallbackIcon = launch.IconRect;

                    CrystalLogger.Info("Genie", $"ColdLaunch emerge hwnd=0x{hwnd:X} app='{launch.AppName}' bounds={snap.ScreenBounds} -> target={fallbackIcon}");
                    _genieOverlay.PlayGenieEmerge(
                        snap,
                        fallbackIcon,
                        _configMgr.Current.Dock.Position,
                        liveTargetRectProvider: dock != null ? () => dock.GetIconScreenRectForWindow(hwnd, launch.Target, launch.AppName) : null,
                        dockPosProvider: () => _configMgr.Current.Dock.Position,
                        onComplete: () =>
                        {
                            RestoreHiddenWindow(hwnd);
                            SuppressRestoreEvents(hwnd, 900);
                            _windowMgr.FocusWindow(hwnd);
                            foreach (var d in _docks) d.NotifyWindowForeground(hwnd);
                            _deferredDockSyncAfterGenie = true;
                        });
                }
                else
                {
                    CrystalLogger.Debug("Genie", $"ColdLaunch capture unavailable for hwnd=0x{hwnd:X} ('{launch.AppName}'); revealing cleanly.");
                    RestoreHiddenWindow(hwnd);
                    _windowMgr.FocusWindow(hwnd);
                    RefreshDockWindows();
                }
            });
        });
    }

    private void OnExternalWindowHidden(nint hwnd)
    {
        if (hwnd == 0 || _disposed) return;
        // Ignore Crystal's own temporary hide states used during Genie emerge/close transitions
        if (_hiddenTempWindows.ContainsKey(hwnd) || _preHiddenLaunchHwnds.ContainsKey(hwnd))
            return;

        if (!_trackedWindows.ContainsKey(hwnd) && !_closingHwnds.ContainsKey(hwnd))
            return;

        bool isVisibleUncloaked = Win32Interop.IsWindow(hwnd)
            && Win32Interop.IsWindowVisible(hwnd)
            && !(Win32Interop.DwmGetWindowAttribute(hwnd, Win32Interop.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0);
        if (isVisibleUncloaked)
            return;

        CleanupClosedOrHiddenWindow(hwnd);
    }

    private void OnExternalWindowDestroyed(nint hwnd)
    {
        if (hwnd == 0 || _disposed) return;
        _transitionsDisabledHwnds.Remove(hwnd);
        _trackedLifecycleHwnds.TryRemove(hwnd, out _);
        _preHiddenLifecycleHwnds.TryRemove(hwnd, out _);
        _suppressedMinimizeHwnds.Remove(hwnd);
        _suppressedRestoreHwnds.Remove(hwnd);
        _suppressedDestroyHwnds.Remove(hwnd);
        CleanupClosedOrHiddenWindow(hwnd);
    }

    private void CleanupClosedOrHiddenWindow(nint hwnd)
    {
        bool wasTrackedOrClosing = _trackedWindows.Remove(hwnd)
            | _closingHwnds.Remove(hwnd)
            | _pendingRestoreHwnds.Remove(hwnd)
            | _hiddenTempWindows.Remove(hwnd)
            | _preHiddenLaunchHwnds.Remove(hwnd);
        _preHiddenLifecycleHwnds.TryRemove(hwnd, out _);
        if (!_closingHwnds.ContainsKey(hwnd) && !_trackedWindows.ContainsKey(hwnd) && !_transitionsDisabledHwnds.Contains(hwnd))
            _trackedLifecycleHwnds.TryRemove(hwnd, out _);

        WindowSnapshotService.Invalidate(hwnd);
        _windowMgr.NotifyWindowClosed(hwnd);

        if (!wasTrackedOrClosing)
            return;

        foreach (var d in _docks)
            d.NotifyWindowClosed(hwnd);

        if (!_safeMode)
        {
            if (_genieOverlay?.HasActiveAnimations ?? false)
                _deferredDockSyncAfterGenie = true;
            else
                RefreshDockWindows();
        }
    }

    private NotifyIcon BuildTrayIcon()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Glass Lab & Settings", null, (_, __) => _settingsLab?.ShowAndFocus("Glass Lab"));
        menu.Items.Add("Apply Royal Edition Theme", null, (_, __) =>
        {
            _configMgr.Update(ConfigManager.ApplyRoyalEditionTheme, true);
            DisplayBrightnessService.SetWindowsDarkMode(false);
        });
        menu.Items.Add("Open App Launcher (Alt+Space)", null, (_, __) => OpenLauncher());
        menu.Items.Add("Open App Switcher (Ctrl+Alt+Tab)", null, (_, __) => OpenAppSwitcher());
        menu.Items.Add("Open Exposé (Ctrl+Alt+Up)", null, (_, __) => OpenExpose());
        menu.Items.Add("Clipboard History Vault (Ctrl+Alt+V)", null, (_, __) => OpenClipboardHistory());
        menu.Items.Add("Capture Screen Region (Ctrl+Alt+S)", null, (_, __) => StartScreenCapture());
        menu.Items.Add("Color Eyedropper Loupe (Ctrl+Alt+P)", null, (_, __) => StartColorPicker());
        menu.Items.Add("Toggle Keep Awake / Caffeine (Ctrl+Alt+A)", null, (_, __) => ToggleKeepAwakeMode());
        menu.Items.Add("Pin Active Window on Top (Ctrl+Alt+T)", null, (_, __) => TogglePinActiveWindow());
        menu.Items.Add("Split Top 2 Windows Side-by-Side", null, (_, __) => ArrangeSideBySide());
        menu.Items.Add("Peek / Hide Original Windows Taskbar", null, (_, __) => _shellSvc.TogglePeekOriginalTaskbar(_configMgr.Current.ShellMode));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Sleep, Restart & Power...", null, (_, __) => ShowShutdownVibe());
        menu.Items.Add("Safe Exit & Restore Windows Desktop", null, (_, __) => SafeExitApplication());

        _customTrayIcon = CreateRoyalTrayIcon();
        var icon = new NotifyIcon
        {
            Icon = _customTrayIcon ?? SystemIcons.Application,
            Text = "Project Crystal — Royal Edition",
            Visible = true,
            ContextMenuStrip = menu
        };
        icon.DoubleClick += (_, __) => _settingsLab?.ShowAndFocus("Glass Lab");
        return icon;
    }

    private static Icon? CreateRoyalTrayIcon()
    {
        try
        {
            using var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using var platePath = new System.Drawing.Drawing2D.GraphicsPath();
                int r = 7;
                platePath.AddArc(2, 2, r * 2, r * 2, 180, 90);
                platePath.AddArc(30 - r * 2, 2, r * 2, r * 2, 270, 90);
                platePath.AddArc(30 - r * 2, 30 - r * 2, r * 2, r * 2, 0, 90);
                platePath.AddArc(2, 30 - r * 2, r * 2, r * 2, 90, 90);
                platePath.CloseFigure();

                using var plateGrad = new System.Drawing.Drawing2D.LinearGradientBrush(
                    new Point(2, 2), new Point(30, 30),
                    Color.FromArgb(255, 250, 248, 244), Color.FromArgb(255, 232, 223, 208));
                g.FillPath(plateGrad, platePath);
                using var rimPen = new Pen(Color.FromArgb(255, 196, 154, 73), 1.6f);
                g.DrawPath(rimPen, platePath);

                // Left luminous ivory crystal facets + right antique gold facets
                PointF top = new(16f, 5f);
                PointF bot = new(16f, 27f);
                PointF midL = new(7f, 16f);
                PointF midR = new(25f, 16f);
                using (var leftPoly = new System.Drawing.Drawing2D.LinearGradientBrush(
                    top, bot, Color.FromArgb(255, 255, 253, 248), Color.FromArgb(255, 234, 209, 154)))
                {
                    g.FillPolygon(leftPoly, new[] { top, midL, bot });
                }
                using (var rightPoly = new System.Drawing.Drawing2D.LinearGradientBrush(
                    top, bot, Color.FromArgb(255, 208, 163, 74), Color.FromArgb(255, 137, 99, 46)))
                {
                    g.FillPolygon(rightPoly, new[] { top, midR, bot });
                }
                using var goldRim = new Pen(Color.FromArgb(255, 137, 99, 46), 1.1f);
                g.DrawPolygon(goldRim, new[] { top, midR, bot, midL });
            }

            nint hIcon = bmp.GetHicon();
            using var rawIcon = Icon.FromHandle(hIcon);
            var cloned = (Icon)rawIcon.Clone();
            DestroyIcon(hIcon);
            return cloned;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(nint hIcon);

    public void SafeExitApplication()
    {
        CrystalLogger.Info("Shell", "Safe Exit requested; restoring Windows taskbar & work area.");
        _shellSvc.UnregisterAppBar();
        _shellSvc.RestoreTaskbarIfBackedUp();
        RestoreAllHiddenWindows();
        foreach (nint h in _transitionsDisabledHwnds)
        {
            if (Win32Interop.IsWindow(h))
                Win32Interop.SetWindowTransitionsDisabled(h, false);
        }
        _transitionsDisabledHwnds.Clear();
        _configMgr.SaveImmediate();
        _recoveryGuard.EndSessionCleanly();
        Application.Exit();
    }

    public static async Task RunVisualVerificationAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        using var gpu = new GpuDeviceContext();
        var cfgMgr = new ConfigManager(Path.Combine(outDir, "_cfg"));
        ConfigManager.ApplyRoyalEditionTheme(cfgMgr.Current);
        var appsSvc = new InstalledAppsService();
        await appsSvc.RefreshInstalledAppsAsync();
        cfgMgr.Current.Dock.PinnedApps = WindowsTaskbarPinsService.ReadRealWindowsTaskbarPins(appsSvc);
        using var icons = new IconTextureRegistry(appsSvc);

        const int bw = 1920, bh = 1080;
        byte[] bgra = BuildOpticalVerificationBackdrop(bw, bh);
        gpu.UpdateFallbackBackdrop(bgra, bw, bh);
        cfgMgr.Current.Glass.CaptureBackend = CaptureBackendMode.WallpaperComposited;

        // 1. Optical Refraction Proof over Crisp Text & Grid
        for (int frame = 0; frame < 2; frame++)
        {
            byte[] movedBgra = BuildOpticalVerificationBackdrop(bw, bh, frame * 36);
            gpu.UpdateFallbackBackdrop(movedBgra, bw, bh);

            using var surf = new LiquidGlassSurface(gpu, 0, 960, 260);
            var shapes = new[]
            {
                new GlassShapeItem { X = 120, Y = 40, Width = 720, Height = 160, CornerRadius = 36, SquirclePower = 3.2f, HoverGlow = 0.22f, BevelScale = 1.15f }
            };
            surf.RenderFrame(null, cfgMgr.Current, new Point(480, 410), new PointF(420, 120), shapes, 1.0f + frame * 0.5f, false, d2d =>
            {
                var pal = CrystalUIHelpers.GetPalette(cfgMgr.Current, false);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, $"CRYSTAL ROYAL OPTICS — FRAME {frame + 1}", 140, 56, 680, 28, 12.5f, pal.PrimaryText, FontWeight.SemiBold, TextAlignment.Center);
            });
            SaveBgraPng(surf.CaptureOffscreenBgra(), 960, 260, Path.Combine(outDir, $"refraction_proof_frame{frame + 1}.png"));
        }

        // Switch backdrop to clean Royal Pearl & Satin-Gold silk waves for authentic Royal Edition UI inspection
        byte[] royalBgra = BuildRoyalVerificationBackdrop(bw, bh);
        gpu.UpdateFallbackBackdrop(royalBgra, bw, bh);

        // 2. Render Live Royal Dock (plus simulated foreground Edge/Code slot so gold pill + pearl center pip is verified!)
        var winMgr = new WindowManagerService();
        var simOpenWins = new List<WindowInfo>();
        var firstApp = cfgMgr.Current.Dock.PinnedApps.Skip(1).FirstOrDefault() ?? cfgMgr.Current.Dock.PinnedApps.FirstOrDefault();
        if (firstApp != null)
        {
            simOpenWins.Add(new WindowInfo(9001, firstApp.Name, Path.GetFileNameWithoutExtension(firstApp.Target), 1, 0, 0, 1000, 700, false, false, true, 0, firstApp.Target));
        }

        using (var dockWin = new DockWindow(
            gpu, cfgMgr, null, new Rectangle(0, 0, 1120, 130),
            icons, appsSvc, winMgr,
            () => false, _ => false, (_, _) => { }, (_, _) => { }, () => { }, () => { }, () => { },
            onOpenLauncher: () => { }, onOpenPower: () => { }))
        {
            dockWin.RebuildItems(simOpenWins);
            dockWin.PrepareForVerification(1120, 130);
            var dockShapes = dockWin.GetVerificationShapes();
            using var dockSurf = new LiquidGlassSurface(gpu, 0, 1120, 130);
            dockSurf.RenderFrame(null, cfgMgr.Current, new Point(400, 950), new PointF(560, 65), dockShapes, 0.5f, false, d2d =>
            {
                dockWin.RenderVerificationContent(d2d);
            });
            SaveBgraPng(dockSurf.CaptureOffscreenBgra(), 1120, 130, Path.Combine(outDir, "surface_dock.png"));

            // Multi-DPI layout QA snapshots: 100%, 125%, 150%, 200%
            foreach (float dpiScale in new[] { 1.0f, 1.25f, 1.50f, 2.00f })
            {
                int sw = (int)MathF.Round(1120 * dpiScale);
                int sh = (int)MathF.Round(130 * dpiScale);
                var scaledShapes = dockShapes.Select(s => new GlassShapeItem
                {
                    X = s.X * dpiScale,
                    Y = s.Y * dpiScale,
                    Width = s.Width * dpiScale,
                    Height = s.Height * dpiScale,
                    CornerRadius = s.CornerRadius * dpiScale,
                    SquirclePower = s.SquirclePower,
                    HoverGlow = s.HoverGlow,
                    BevelScale = s.BevelScale
                }).ToArray();
                using var dpiSurf = new LiquidGlassSurface(gpu, 0, sw, sh);
                dpiSurf.RenderFrame(null, cfgMgr.Current, new Point(400, 950), new PointF(sw * 0.5f, sh * 0.5f), scaledShapes, 0.5f, false, d2d =>
                {
                    var prevTx = d2d.Transform;
                    d2d.Transform = System.Numerics.Matrix3x2.CreateScale(dpiScale);
                    dockWin.RenderVerificationContent(d2d);
                    d2d.Transform = prevTx;
                });
                SaveBgraPng(dpiSurf.CaptureOffscreenBgra(), sw, sh, Path.Combine(outDir, $"dock_dpi_{(int)(dpiScale * 100)}.png"));
            }
        }

        // 2b. Render Royal Power Panel (Figure 2 Ready & Cancelable Confirming states via real ShutdownVibeWindow!)
        using (var pwrWin = new ShutdownVibeWindow(gpu, cfgMgr, null, _ => { }))
        {
            pwrWin.ResetForVerification();
            var pwrShapes = pwrWin.GetVerificationShapes();
            using var pwrSurf = new LiquidGlassSurface(gpu, 0, ShutdownVibeWindow.PanelWindowWidth, ShutdownVibeWindow.PanelWindowHeight);
            pwrSurf.RenderFrame(null, cfgMgr.Current, new Point(600, 340), new PointF(ShutdownVibeWindow.PanelWindowWidth * 0.5f, ShutdownVibeWindow.PanelWindowHeight * 0.5f), pwrShapes, 0.8f, false, d2d =>
            {
                pwrWin.RenderVerificationContent(d2d);
            });
            SaveBgraPng(pwrSurf.CaptureOffscreenBgra(), ShutdownVibeWindow.PanelWindowWidth, ShutdownVibeWindow.PanelWindowHeight, Path.Combine(outDir, "surface_power_panel.png"));

            pwrWin.SelectTileForTest(2); // Confirm Shut Down preview
            pwrSurf.RenderFrame(null, cfgMgr.Current, new Point(600, 340), new PointF(ShutdownVibeWindow.PanelWindowWidth * 0.5f, ShutdownVibeWindow.PanelWindowHeight * 0.5f), pwrShapes, 0.8f, false, d2d =>
            {
                pwrWin.RenderVerificationContent(d2d);
            });
            SaveBgraPng(pwrSurf.CaptureOffscreenBgra(), ShutdownVibeWindow.PanelWindowWidth, ShutdownVibeWindow.PanelWindowHeight, Path.Combine(outDir, "surface_power_confirm.png"));
        }

        // 3. Render Top Menu Bar (Royal Edition)
        using (var mbSurf = new LiquidGlassSurface(gpu, 0, 1280, 48))
        {
            var mbShapes = new[] { new GlassShapeItem { X = 10, Y = 4, Width = 1260, Height = 32, CornerRadius = 14, SquirclePower = 3.0f, HoverGlow = 0.14f, BevelScale = 0.68f } };
            mbSurf.RenderFrame(null, cfgMgr.Current, new Point(320, 4), new PointF(640, 20), mbShapes, 0.5f, false, d2d =>
            {
                var pal = CrystalUIHelpers.GetPalette(cfgMgr.Current, false);
                CrystalUIHelpers.DrawCrystalEmblem(d2d, 30, 20, 16, CrystalUIHelpers.RoyalTokens.AntiqueGold);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Files    Apps    Exposé    Glass Lab", 52, 4, 420, 32, 12.5f, pal.PrimaryText, FontWeight.SemiBold);
                CrystalUIHelpers.DrawEthernetIcon(d2d, 976, 20, 14, pal.PrimaryText, true);
                CrystalUIHelpers.DrawVolumeIcon(d2d, 1010, 20, 13.5f, pal.PrimaryText, 0.7f, false);
                CrystalUIHelpers.DrawSearchIcon(d2d, 1044, 20, 13.5f, pal.PrimaryText);
                CrystalUIHelpers.DrawControlCenterIcon(d2d, 1074, 20, 15, pal.PrimaryText);
                CrystalUIHelpers.DrawBellIcon(d2d, 1102, 20, 14, pal.PrimaryText);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Wed 02 Dec  14:20", 1120, 4, 146, 32, 12f, pal.PrimaryText, FontWeight.SemiBold, TextAlignment.Trailing);
            });
            SaveBgraPng(mbSurf.CaptureOffscreenBgra(), 1280, 48, Path.Combine(outDir, "surface_menubar.png"));
        }

        // 4. Render Redesigned Clean Control Center (Royal Edition)
        using (var ccSurf = new LiquidGlassSurface(gpu, 0, 368, 520))
        {
            var ccShapes = new[]
            {
                new GlassShapeItem { X = 4, Y = 4, Width = 360, Height = 512, CornerRadius = 22, SquirclePower = 3.2f, HoverGlow = 0.08f, BevelScale = 1.0f },
                new GlassShapeItem { X = 268, Y = 338, Width = 38, Height = 38, CornerRadius = 19, SquirclePower = 2.0f, HoverGlow = 0.38f, BevelScale = 1.15f }
            };
            ccSurf.RenderFrame(null, cfgMgr.Current, new Point(1500, 48), new PointF(184, 180), ccShapes, 0.8f, false, d2d =>
            {
                var pal = CrystalUIHelpers.GetPalette(cfgMgr.Current, false);
                CrystalUIHelpers.DrawHairlineCard(d2d, 18, 18, 160, 112, 16, pal);
                CrystalUIHelpers.DrawHairlineCard(d2d, 190, 18, 160, 112, 16, pal);
                CrystalUIHelpers.FillEllipseRadialGradient(d2d, 44, 48, 18, 18, new Color4(pal.Accent.R, pal.Accent.G, pal.Accent.B, 0.35f), default);
                CrystalUIHelpers.DrawEthernetIcon(d2d, 44, 48, 15, CrystalUIHelpers.RoyalTokens.AntiqueGold, true);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Ethernet", 64, 31, 104, 18, 12f, pal.PrimaryText, FontWeight.SemiBold);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "1000 Mbps", 64, 48, 104, 16, 10.5f, pal.SecondaryText);
                CrystalUIHelpers.DrawBluetoothIcon(d2d, 44, 98, 14, pal.SubtleText, false);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Bluetooth", 64, 81, 104, 18, 12f, pal.PrimaryText, FontWeight.SemiBold);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "No Hardware", 64, 98, 104, 16, 10.5f, pal.SecondaryText);

                CrystalUIHelpers.DrawMoonIcon(d2d, 228, 42, 15, CrystalUIHelpers.RoyalTokens.AntiqueGold);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Royal", 190, 54, 76, 16, 10.5f, pal.PrimaryText, FontWeight.SemiBold, TextAlignment.Center);
                CrystalUIHelpers.DrawBellIcon(d2d, 312, 42, 14.5f, pal.PrimaryText);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Alerts", 274, 54, 76, 16, 10.5f, pal.PrimaryText, FontWeight.SemiBold, TextAlignment.Center);
                CrystalUIHelpers.DrawExposeGridIcon(d2d, 228, 96, 15, pal.PrimaryText);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Exposé", 190, 108, 76, 16, 10.5f, pal.PrimaryText, FontWeight.SemiBold, TextAlignment.Center);
                CrystalUIHelpers.DrawCrystalEmblem(d2d, 312, 96, 15, CrystalUIHelpers.RoyalTokens.AntiqueGold);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Glass Lab", 274, 108, 76, 16, 10.5f, pal.PrimaryText, FontWeight.SemiBold, TextAlignment.Center);

                CrystalUIHelpers.DrawHairlineCard(d2d, 18, 142, 332, 62, 15, pal);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Display  •  80%", 32, 150, 200, 16, 11f, pal.SecondaryText, FontWeight.SemiBold);
                CrystalUIHelpers.DrawSunIcon(d2d, 40, 182, 15, CrystalUIHelpers.RoyalTokens.AntiqueGold);
                CrystalUIHelpers.DrawGlassSlider(d2d, 60, 182, 274, 0.80f, pal);

                CrystalUIHelpers.DrawHairlineCard(d2d, 18, 214, 332, 92, 15, pal);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Realtek High Definition Audio", 32, 222, 240, 18, 11.5f, pal.SecondaryText, FontWeight.SemiBold);
                CrystalUIHelpers.DrawVolumeIcon(d2d, 40, 264, 15, pal.PrimaryText, 0.68f, false);
                CrystalUIHelpers.DrawGlassSlider(d2d, 60, 264, 238, 0.68f, pal);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "68%", 302, 254, 36, 20, 11f, pal.SecondaryText, FontWeight.Medium, TextAlignment.Trailing);

                CrystalUIHelpers.DrawHairlineCard(d2d, 18, 316, 332, 86, 16, pal);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "NOW PLAYING", 32, 326, 90, 14, 9.5f, pal.SubtleText, FontWeight.Bold);
                CrystalUIHelpers.DrawAcousticWaveform(d2d, 116, 333, 0.9f, pal.Accent, true, 7);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Project Crystal Audio", 32, 344, 184, 20, 13f, pal.PrimaryText, FontWeight.SemiBold);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Royal Pearl Environment", 32, 366, 184, 18, 11f, pal.SecondaryText);
                CrystalUIHelpers.DrawGlassOrbButton(d2d, 246, 358, 14f, pal.Accent, false, false, true);
                CrystalUIHelpers.DrawGlassOrbButton(d2d, 287, 358, 19f, pal.Accent, true, false, true);
                CrystalUIHelpers.DrawGlassOrbButton(d2d, 328, 358, 14f, pal.Accent, false, false, true);
                CrystalUIHelpers.DrawSkipIcon(d2d, 246, 358, 13, pal.PrimaryText, false);
                CrystalUIHelpers.DrawPlayIcon(d2d, 287, 358, 15, new Color4(1f, 1f, 1f, 1f));
                CrystalUIHelpers.DrawSkipIcon(d2d, 328, 358, 13, pal.PrimaryText, true);

                CrystalUIHelpers.DrawHairlineCard(d2d, 18, 412, 332, 82, 15, pal);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "WINDOW LAYOUT", 32, 420, 160, 14, 9.5f, pal.SubtleText, FontWeight.Bold);
                string[] labels = { "Left", "Right", "Full", "Center" };
                for (int i = 0; i < 4; i++)
                {
                    float rx = 30f + i * 79f;
                    CrystalUIHelpers.DrawRoundedRect(d2d, rx, 440, 73, 42, 10, pal.ControlSurface, pal.HairlineStroke, 0.7f);
                    CrystalUIHelpers.DrawSnapTileGlyph(d2d, rx + 36.5f, 455, 16, pal.PrimaryText, i);
                    CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, labels[i], rx, 464, 73, 16, 10f, pal.SecondaryText, FontWeight.Medium, TextAlignment.Center);
                }
            });
            SaveBgraPng(ccSurf.CaptureOffscreenBgra(), 368, 520, Path.Combine(outDir, "surface_control_center.png"));
        }

        // 5. Render Spotlight Command Palette Launcher (840x598)
        using (var lnSurf = new LiquidGlassSurface(gpu, 0, 840, 598))
        {
            var allApps = appsSvc.GetCachedApps();
            var filtered = allApps.Take(12).ToList();
            var catList = new List<(string, RectangleF)>();
            var itemList = new List<(AppEntry, RectangleF, RectangleF)>();
            var actList = new List<(RectangleF, Action)>();
            lnSurf.RenderFrame(null, cfgMgr.Current, new Point(540, 140), new PointF(420, 220),
                LauncherWindow.BuildLauncherShapes(840, 598, true, true), 0.7f, false, d2d =>
                {
                    LauncherWindow.RenderLauncherContent(
                        d2d, gpu.DWriteFactory, 840, 598, false, cfgMgr.Current, icons,
                        allApps, filtered, Array.Empty<WindowInfo>(),
                        "", "All", 0, "= 1,024", "", 0.4f,
                        18f, 176f, 1f, 18f, 44f, true,
                        catList, itemList, actList);
                });
            SaveBgraPng(lnSurf.CaptureOffscreenBgra(), 840, 598, Path.Combine(outDir, "surface_launcher.png"));
        }

        // 6. Render Royal Glass Lab Studio (1052x708)
        using (var labSurf = new LiquidGlassSurface(gpu, 0, 1052, 708))
        {
            var rg = new RecoveryGuard(Path.Combine(outDir, "_cfg"));
            var hw = HardwareInspector.Inspect(gpu.AdapterName, gpu.AdapterMemoryMb, 1920, 1080, 60);
            using var labWin = new SettingsGlassLabWindow(
                gpu, cfgMgr, null, hw, new DisplayBrightnessService(), new ShellIntegrationService(rg),
                new NotificationService(), new WindowManagerService(),
                () => { }, () => { }, () => { }, () => { }, () => { });
            labSurf.RenderFrame(null, cfgMgr.Current, new Point(400, 160), new PointF(526, 220),
                SettingsGlassLabWindow.BuildStudioGlassShapes(1052, 708, "Glass Lab", 0.75f), 0.75f, false, d2d =>
                {
                    labWin.DrawStudioPreview(d2d, 0.75f);
                });
            SaveBgraPng(labSurf.CaptureOffscreenBgra(), 1052, 708, Path.Combine(outDir, "surface_glasslab.png"));
        }

        // 7. Render Luxury Desktop Widgets Strip (Clock, Weather, Hardware Telemetry, Media)
        using (var wgSurf = new LiquidGlassSurface(gpu, 0, 1180, 210))
        {
            var wgShapes = new[]
            {
                new GlassShapeItem { X = 14, Y = 14, Width = 280, Height = 128, CornerRadius = 20, SquirclePower = 3.2f, HoverGlow = 0.14f },
                new GlassShapeItem { X = 308, Y = 14, Width = 280, Height = 144, CornerRadius = 20, SquirclePower = 3.2f, HoverGlow = 0.14f },
                new GlassShapeItem { X = 602, Y = 14, Width = 280, Height = 184, CornerRadius = 20, SquirclePower = 3.2f, HoverGlow = 0.14f },
                new GlassShapeItem { X = 896, Y = 14, Width = 270, Height = 124, CornerRadius = 20, SquirclePower = 3.2f, HoverGlow = 0.14f }
            };
            wgSurf.RenderFrame(null, cfgMgr.Current, new Point(360, 240), new PointF(400, 100), wgShapes, 1.2f, false, d2d =>
            {
                var pal = CrystalUIHelpers.GetPalette(cfgMgr.Current, false);
                void TranslateAndDraw(float ox, float oy, Action draw)
                {
                    d2d.Transform = System.Numerics.Matrix3x2.CreateTranslation(ox, oy);
                    draw();
                    d2d.Transform = System.Numerics.Matrix3x2.Identity;
                }
                TranslateAndDraw(14, 14, () => DesktopWidgetWindow.DrawClockWidget(d2d, gpu.DWriteFactory, pal, cfgMgr.Current, 280, 128));
                TranslateAndDraw(308, 14, () => DesktopWidgetWindow.DrawWeatherWidget(d2d, gpu.DWriteFactory, pal, cfgMgr.Current,
                    new WeatherInfo(true, "Cupertino", 22.4, 58, 12, "Partly Cloudy", 2, 0, DateTimeOffset.Now, "Open-Meteo"), 280, 144, null));
                var metrics = new SystemMetricsSnapshot(32.5, 9.4, 16.0, 58.8, 14200, 3100, new[] { new DriveUsageInfo("C:", "System", 184, 512, 36.0) }, 142, TimeSpan.FromHours(4));
                var cpuHist = Enumerable.Range(0, 20).Select(i => 0.25f + 0.45f * MathF.Abs(MathF.Sin(i * 0.4f))).ToArray();
                TranslateAndDraw(602, 14, () => DesktopWidgetWindow.DrawTelemetryWidget(d2d, gpu.DWriteFactory, pal, metrics, cpuHist, 280, 184));
                var media = new MediaSessionInfo(true, "Spotify", "Midnight City (Studio Mix)", "M83 — Hurry Up, We're Dreaming", "", true, true, true, true, null);
                TranslateAndDraw(896, 14, () => DesktopWidgetWindow.DrawMediaWidget(d2d, gpu.DWriteFactory, pal, media, 270, 124, 1.2f, null, null, null));
            });
            SaveBgraPng(wgSurf.CaptureOffscreenBgra(), 1180, 210, Path.Combine(outDir, "surface_widgets.png"));
        }

        // 8. Render DeskMinder + Notification Center (384x650)
        using (var ntSurf = new LiquidGlassSurface(gpu, 0, 384, 650))
        {
            var ntShapes = new[] { new GlassShapeItem { X = 4, Y = 4, Width = 376, Height = 642, CornerRadius = 22, SquirclePower = 3.2f, HoverGlow = 0.14f, BevelScale = 1.0f } };
            var sampleTasks = new[]
            {
                new DeskMinderTask { Id = "1", Title = "Deep focus sprint", TimeTag = "25m", Completed = false },
                new DeskMinderTask { Id = "2", Title = "Check Glass Lab shaders", TimeTag = "Done", Completed = true },
                new DeskMinderTask { Id = "3", Title = "Review window spaces", TimeTag = "15m", Completed = false }
            };
            var sampleNotifs = new[]
            {
                new NotificationItem("n1", 1, "Visual Studio Code", "vscode", "Build Succeeded", "ProjectCrystal solution compiled with zero warnings.", DateTimeOffset.Now)
            };
            var ntZones = new List<(string, RectangleF, Action)>();
            ntSurf.RenderFrame(null, cfgMgr.Current, new Point(1500, 48), new PointF(192, 240), ntShapes, 0.8f, false, d2d =>
            {
                NotificationCenterWindow.RenderNotificationCenterContent(
                    d2d, gpu.DWriteFactory, 384, 650, false, cfgMgr.Current,
                    sampleNotifs, true, "Windows Notification Listener Active",
                    0.52f, 4.2f, 900f, 742f, true,
                    sampleTasks, "", ntZones);
            });
            SaveBgraPng(ntSurf.CaptureOffscreenBgra(), 384, 650, Path.Combine(outDir, "surface_notifications.png"));
        }

        // 9. Render Genie Effect Proof Frames
        var sampleWinRect = new Rectangle(380, 120, 760, 560);
        var sampleIconRect = new Rectangle(920, 995, 56, 56);
        byte[] sampleWinBgra = BuildSampleAppWindowBgra(sampleWinRect.Width, sampleWinRect.Height);
        var sampleSnap = new WindowSnapshot(0, sampleWinBgra, sampleWinRect.Width, sampleWinRect.Height, sampleWinRect, DateTime.UtcNow);
        float[] genieProgress = { 0.15f, 0.38f, 0.62f, 0.84f };
        for (int gi = 0; gi < genieProgress.Length; gi++)
        {
            byte[] frameBgra = GenieOverlayWindow.RenderOffscreenSampleBgra(gpu, bw, bh, sampleSnap, sampleIconRect, DockPosition.Bottom, genieProgress[gi]);
            SaveBgraPng(frameBgra, bw, bh, Path.Combine(outDir, $"genie_proof_{gi + 1}.png"));
        }

        // 10. Render Clipboard History Vault + Quick Notes Widget Proof Frames
        using (var clipSurf = new LiquidGlassSurface(gpu, 0, 560, 480))
        {
            var clipRows = new List<(Guid, RectangleF, RectangleF, RectangleF)>();
            var clipBtns = new List<(string, RectangleF, Action)>();
            var clipItems = new[]
            {
                new ProjectCrystal.Core.Clipboard.ClipboardEntry(Guid.NewGuid(), "dotnet build ProjectCrystal.sln -c Release", "dotnet build ProjectCrystal.sln -c Release", DateTime.UtcNow.AddMinutes(-2), true, 42, 1),
                new ProjectCrystal.Core.Clipboard.ClipboardEntry(Guid.NewGuid(), "https://learn.microsoft.com/en-us/windows/win32/directcomp/", "https://learn.microsoft.com/en-us/windows/win32/directcomp/", DateTime.UtcNow.AddMinutes(-14), false, 59, 1)
            };
            clipSurf.RenderFrame(null, cfgMgr.Current, new Point(900, 420), new PointF(280, 120),
                ClipboardHistoryWindow.BuildVaultShapes(560, 480, true), 0.85f, false, d2d =>
                {
                    ClipboardHistoryWindow.RenderClipboardVaultContent(
                        d2d, gpu.DWriteFactory, 560, 480, false, cfgMgr.Current,
                        clipItems, "", 0, "", clipRows, clipBtns, onClearUnpinned: () => { });
                });
            SaveBgraPng(clipSurf.CaptureOffscreenBgra(), 560, 480, Path.Combine(outDir, "surface_clipboard.png"));
        }

        using (var noteSurf = new LiquidGlassSurface(gpu, 0, 280, 160))
        {
            var noteBtns = new List<(RectangleF, Action)>();
            cfgMgr.Current.Widgets.QuickNoteText = "Royal Edition active\nWork • Focus • Achieve\nAlt+Space Launcher";
            var noteShape = new[] { new GlassShapeItem { X = 4, Y = 4, Width = 272, Height = 152, CornerRadius = 20, SquirclePower = 3.2f, HoverGlow = 0.14f } };
            noteSurf.RenderFrame(null, cfgMgr.Current, new Point(220, 220), new PointF(140, 80), noteShape, 1.0f, false, d2d =>
            {
                var pal = CrystalUIHelpers.GetPalette(cfgMgr.Current, false);
                d2d.Transform = System.Numerics.Matrix3x2.CreateTranslation(4, 4);
                DesktopWidgetWindow.DrawQuickNoteWidget(d2d, gpu.DWriteFactory, pal, cfgMgr.Current, 272, 152, () => { }, () => { }, () => { }, noteBtns);
                d2d.Transform = System.Numerics.Matrix3x2.Identity;
            });
            SaveBgraPng(noteSurf.CaptureOffscreenBgra(), 280, 160, Path.Combine(outDir, "surface_quicknote.png"));
        }

        // 11. Render App Switcher & Eyedropper Pixel Loupe Proof Frames
        using (var swSurf = new LiquidGlassSurface(gpu, 0, 520, 186))
        {
            var swRects = new List<(int, RectangleF)>();
            var sampleApps = new[]
            {
                new AppSwitcherEntry("code", "VS Code", new[] { new WindowInfo(101, "ShellCoordinator.cs - ProjectCrystal", "code", 1, 0, 0, 900, 700, false, false, true, 0, "") },
                    new WindowInfo(101, "ShellCoordinator.cs - ProjectCrystal", "code", 1, 0, 0, 900, 700, false, false, true, 0, "")),
                new AppSwitcherEntry("chrome", "Google Chrome", new[] { new WindowInfo(102, "Liquid Glass Optics", "chrome", 2, 0, 0, 900, 700, false, false, false, 0, ""), new WindowInfo(103, "GitHub Repo", "chrome", 2, 0, 0, 900, 700, false, false, false, 0, "") },
                    new WindowInfo(102, "Liquid Glass Optics", "chrome", 2, 0, 0, 900, 700, false, false, false, 0, "")),
                new AppSwitcherEntry("wt", "Terminal", new[] { new WindowInfo(104, "PowerShell 7", "wt", 3, 0, 0, 900, 700, false, false, false, 0, "") },
                    new WindowInfo(104, "PowerShell 7", "wt", 3, 0, 0, 900, 700, false, false, false, 0, "")),
                new AppSwitcherEntry("explorer", "Explorer", new[] { new WindowInfo(105, "Pictures\\ProjectCrystal", "explorer", 4, 0, 0, 900, 700, false, false, false, 0, "") },
                    new WindowInfo(105, "Pictures\\ProjectCrystal", "explorer", 4, 0, 0, 900, 700, false, false, false, 0, ""))
            };
            swSurf.RenderFrame(null, cfgMgr.Current, new Point(960, 540), new PointF(260, 93),
                AppSwitcherWindow.BuildSwitcherShapes(520, 186, sampleApps.Length), 0.9f, false, d2d =>
                {
                    AppSwitcherWindow.RenderSwitcherContent(
                        d2d, gpu.DWriteFactory, null, 520, 186, false, cfgMgr.Current,
                        sampleApps, 1, 0f, swRects);
                });
            SaveBgraPng(swSurf.CaptureOffscreenBgra(), 520, 186, Path.Combine(outDir, "surface_appswitcher.png"));
        }

        using (var loupeSurf = new LiquidGlassSurface(gpu, 0, 232, 214))
        {
            var sampleColor = ProjectCrystal.Core.Colors.ColorMath.FromRgb(196, 154, 73);
            var loupeShapes = new[] { new GlassShapeItem { X = 8, Y = 8, Width = 216, Height = 198, CornerRadius = 20, SquirclePower = 3.2f, HoverGlow = 0.24f } };
            loupeSurf.RenderFrame(null, cfgMgr.Current, new Point(400, 400), new PointF(116, 107), loupeShapes, 0.9f, false, d2d =>
            {
                ColorPickerOverlayWindow.RenderLoupeCard(
                    d2d, gpu.DWriteFactory, 8f, 8f, 216f, 198f, false, cfgMgr.Current,
                    sampleColor, ProjectCrystal.Core.Colors.ColorCopyFormat.Hex,
                    (dx, dy) => new Color4(
                        Math.Clamp(0.84f + dx * 0.03f, 0f, 1f),
                        Math.Clamp(0.72f + dy * 0.03f, 0f, 1f),
                        Math.Clamp(0.45f - Math.Abs(dx) * 0.04f, 0f, 1f), 1f));
            });
            SaveBgraPng(loupeSurf.CaptureOffscreenBgra(), 232, 214, Path.Combine(outDir, "surface_colorloupe.png"));
        }
    }

    private static byte[] BuildRoyalVerificationBackdrop(int w, int h)
    {
        string tmpFile = Path.Combine(Path.GetTempPath(), $"crystal_royal_verify_{w}x{h}.png");
        WallpaperService.SaveRoyalRibbonWallpaperPng(tmpFile, w, h);
        using var bmp = new Bitmap(tmpFile);
        var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte[] bytes = new byte[w * h * 4];
            Marshal.Copy(bd.Scan0, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            bmp.UnlockBits(bd);
            try { File.Delete(tmpFile); } catch { }
        }
    }

    private static byte[] BuildSampleAppWindowBgra(int w, int h)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(255, 24, 28, 38));
            using var barBrush = new SolidBrush(Color.FromArgb(255, 38, 44, 60));
            g.FillRectangle(barBrush, 0, 0, w, 46);
            using var red = new SolidBrush(Color.FromArgb(255, 255, 95, 86));
            using var yellow = new SolidBrush(Color.FromArgb(255, 255, 189, 46));
            using var green = new SolidBrush(Color.FromArgb(255, 39, 201, 63));
            g.FillEllipse(red, 18, 15, 14, 14);
            g.FillEllipse(yellow, 40, 15, 14, 14);
            g.FillEllipse(green, 62, 15, 14, 14);
            using var cardBrush = new SolidBrush(Color.FromArgb(255, 48, 86, 168));
            g.FillRectangle(cardBrush, 28, 72, w - 56, 140);
            using var font = new Font("Segoe UI", 22f, System.Drawing.FontStyle.Bold);
            using var white = new SolidBrush(Color.White);
            g.DrawString("GENIE WINDOW SNAPSHOT", font, white, 48, 122);
            using var gridPen = new Pen(Color.FromArgb(140, 110, 180, 255), 2f);
            for (int y = 240; y < h - 30; y += 44) g.DrawLine(gridPen, 28, y, w - 28, y);
        }
        var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] bytes = new byte[w * h * 4];
        Marshal.Copy(bd.Scan0, bytes, 0, bytes.Length);
        bmp.UnlockBits(bd);
        return bytes;
    }

    private static byte[] BuildOpticalVerificationBackdrop(int w, int h, int shiftX = 0)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            using var grad = new System.Drawing.Drawing2D.LinearGradientBrush(
                new Point(0, 0), new Point(w, h),
                Color.FromArgb(255, 16, 38, 86), Color.FromArgb(255, 134, 34, 108));
            g.FillRectangle(grad, 0, 0, w, h);

            using var gridPen = new Pen(Color.FromArgb(145, 255, 255, 255), 2f);
            for (int x = (shiftX % 48); x < w; x += 48) g.DrawLine(gridPen, x, 0, x, h);
            for (int y = 0; y < h; y += 48) g.DrawLine(gridPen, 0, y, w, y);

            using var accentBrush = new SolidBrush(Color.FromArgb(230, 56, 224, 188));
            g.FillEllipse(accentBrush, 520 + shiftX, 390, 170, 170);
            using var coralBrush = new SolidBrush(Color.FromArgb(230, 255, 112, 68));
            g.FillRectangle(coralBrush, 1020 + shiftX, 430, 210, 120);

            using var font = new Font("Segoe UI", 28f, System.Drawing.FontStyle.Bold);
            using var textBrush = new SolidBrush(Color.White);
            for (int row = 0; row < 12; row++)
            {
                g.DrawString($"CRYSTAL OPTICS REFRACTION TEST • ROW {row:00} • SHARP TEXT", font, textBrush, 140 + shiftX, 80 + row * 82);
            }
        }

        var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] bytes = new byte[w * h * 4];
        Marshal.Copy(bd.Scan0, bytes, 0, bytes.Length);
        bmp.UnlockBits(bd);
        return bytes;
    }

    private static void SaveBgraPng(byte[] bgra, int w, int h, string path)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(bgra, 0, bd.Scan0, bgra.Length);
        bmp.UnlockBits(bd);
        bmp.Save(path, ImageFormat.Png);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _renderTimer.Stop();
        _edgeSensorTimer.Stop();
        _statusTimer.Stop();
        _weatherTimer.Stop();
        _renderTimer.Dispose();
        _edgeSensorTimer.Dispose();
        _statusTimer.Dispose();
        _weatherTimer.Dispose();

        for (int i = 1; i <= 13; i++)
            Win32Interop.UnregisterHotKey(_hotkeyWin.Handle, i);
        _hotkeyWin.Dispose();

        _shellSvc.UnregisterAppBar();
        _shellSvc.RestoreTaskbarIfBackedUp();
        RestoreAllHiddenWindows();
        foreach (nint h in _transitionsDisabledHwnds)
        {
            if (Win32Interop.IsWindow(h))
                Win32Interop.SetWindowTransitionsDisabled(h, false);
        }
        _transitionsDisabledHwnds.Clear();

        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _customTrayIcon?.Dispose();
        GlassWindowBase.PausePassiveBackdropUpdates = false;
        _clipboardSvc.Dispose();
        _keepAwakeSvc.Dispose();
        _lifecycleMonitor.Dispose();
        _genieOverlay?.Close();
        _genieOverlay?.Dispose();
        _uiMarshaler.Dispose();

        foreach (var mb in _menuBars) { mb.Close(); mb.Dispose(); }
        foreach (var d in _docks) { d.Close(); d.Dispose(); }
        _controlCenter?.Close(); _controlCenter?.Dispose();
        _notificationCenter?.Close(); _notificationCenter?.Dispose();
        _launcher?.Close(); _launcher?.Dispose();
        _expose?.Close(); _expose?.Dispose();
        _settingsLab?.Close(); _settingsLab?.Dispose();
        _contextMenu?.Close(); _contextMenu?.Dispose();
        _shutdownVibe?.Close(); _shutdownVibe?.Dispose();
        _hud?.Close(); _hud?.Dispose();
        _clipboardWin?.Close(); _clipboardWin?.Dispose();
        _snipOverlay?.Close(); _snipOverlay?.Dispose();
        _snapBar?.Close(); _snapBar?.Dispose();
        _stackPopover?.Close(); _stackPopover?.Dispose();
        _appSwitcher?.Close(); _appSwitcher?.Dispose();
        _colorPicker?.Close(); _colorPicker?.Dispose();
        _widgetsHost?.Dispose();

        _backdrop.Dispose();
        _icons.Dispose();
        _gpu.Dispose();
    }
}
