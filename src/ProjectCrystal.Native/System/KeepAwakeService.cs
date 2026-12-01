using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Native.Interop;

namespace ProjectCrystal.Native.System;

/// <summary>
/// Prevents Windows display sleep and system idle suspension using SetThreadExecutionState
/// (macOS Caffeine / Amphetamine style Keep Awake mode).
/// </summary>
public sealed class KeepAwakeService : IDisposable
{
    private DateTime? _enabledSinceUtc;
    private bool _disposed;

    public bool IsAwake { get; private set; }
    public event Action<bool>? AwakeChanged;

    public string StatusText
    {
        get
        {
            if (!IsAwake || !_enabledSinceUtc.HasValue) return "Sleep Normal";
            var el = DateTime.UtcNow - _enabledSinceUtc.Value;
            return el.TotalHours >= 1
                ? $"Awake {(int)el.TotalHours}h {el.Minutes}m"
                : $"Awake {Math.Max(1, (int)el.TotalMinutes)}m";
        }
    }

    public bool Toggle() => SetAwake(!IsAwake);

    public bool SetAwake(bool enable)
    {
        if (_disposed) return false;
        try
        {
            uint flags = enable
                ? Win32Interop.ES_CONTINUOUS | Win32Interop.ES_DISPLAY_REQUIRED | Win32Interop.ES_SYSTEM_REQUIRED
                : Win32Interop.ES_CONTINUOUS;
            uint prev = Win32Interop.SetThreadExecutionState(flags);
            if (prev == 0 && enable)
            {
                CrystalLogger.Warn("KeepAwake", "SetThreadExecutionState failed to assert awake state.");
                return IsAwake;
            }

            IsAwake = enable;
            _enabledSinceUtc = enable ? DateTime.UtcNow : null;
            CrystalLogger.Info("KeepAwake", enable ? "Display & system Keep Awake active." : "Keep Awake released.");
            AwakeChanged?.Invoke(IsAwake);
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("KeepAwake", $"KeepAwake update skipped: {ex.Message}");
        }
        return IsAwake;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (IsAwake)
        {
            try { Win32Interop.SetThreadExecutionState(Win32Interop.ES_CONTINUOUS); } catch { }
            IsAwake = false;
        }
    }
}
