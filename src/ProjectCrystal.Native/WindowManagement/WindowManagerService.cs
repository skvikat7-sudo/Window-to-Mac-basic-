using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Core.Models;
using ProjectCrystal.Native.Interop;

namespace ProjectCrystal.Native.WindowManagement;

public enum SnapTarget
{
    LeftHalf,
    RightHalf,
    TopHalf,
    BottomHalf,
    TopLeftQuarter,
    TopRightQuarter,
    BottomLeftQuarter,
    BottomRightQuarter,
    CenterFocus,
    Maximize
}

public sealed class WindowManagerService
{
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly List<nint> _desktopHiddenWindows = new();
    private readonly Dictionary<nint, DateTime> _closingWindows = new();
    private readonly object _closingLock = new();
    private nint _lastExternalForeground;

    public nint LastExternalForeground => _lastExternalForeground;

    public void MarkWindowClosing(nint hwnd, int ttlMs = 4000)
    {
        if (hwnd == 0) return;
        lock (_closingLock)
            _closingWindows[hwnd] = DateTime.UtcNow.AddMilliseconds(Math.Clamp(ttlMs, 500, 15000));
        if (_lastExternalForeground == hwnd)
            _lastExternalForeground = 0;
    }

    public void UnmarkWindowClosing(nint hwnd)
    {
        if (hwnd == 0) return;
        lock (_closingLock)
            _closingWindows.Remove(hwnd);
    }

    public void NotifyWindowClosed(nint hwnd)
    {
        if (hwnd == 0) return;
        lock (_closingLock)
            _closingWindows.Remove(hwnd);
        _desktopHiddenWindows.Remove(hwnd);
        if (_lastExternalForeground == hwnd)
            _lastExternalForeground = 0;
    }

    private bool IsWindowClosingOrAlphaHidden(nint hwnd, int exStyle)
    {
        lock (_closingLock)
        {
            if (_closingWindows.TryGetValue(hwnd, out var until))
            {
                if (DateTime.UtcNow < until)
                    return true;
                _closingWindows.Remove(hwnd);
            }
        }

        if ((exStyle & Win32Interop.WS_EX_LAYERED) != 0
            && Win32Interop.GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint lwaFlags)
            && (lwaFlags & Win32Interop.LWA_ALPHA) != 0
            && alpha == 0)
        {
            return true;
        }

        return false;
    }

    [ThreadStatic]
    private static StringBuilder? t_titleSb;
    [ThreadStatic]
    private static StringBuilder? t_classSb;

    public IReadOnlyList<WindowInfo> GetOpenWindows()
    {
        var results = new List<WindowInfo>();
        nint shellHwnd = Win32Interop.GetShellWindow();
        nint fgHwnd = Win32Interop.GetForegroundWindow();
        var screens = Screen.AllScreens;

        Win32Interop.EnumWindows((hwnd, _) =>
        {
            if (hwnd == shellHwnd || !Win32Interop.IsWindowVisible(hwnd))
                return true;

            Win32Interop.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == _ownPid)
                return true;

            int exStyle = Win32Interop.GetWindowLong(hwnd, Win32Interop.GWL_EXSTYLE);
            if ((exStyle & Win32Interop.WS_EX_TOOLWINDOW) != 0)
                return true;

            bool isAppWindow = (exStyle & Win32Interop.WS_EX_APPWINDOW) != 0;
            if (!isAppWindow && (exStyle & Win32Interop.WS_EX_NOACTIVATE) != 0)
                return true;

            // Standard Windows taskbar rule: skip owned popups/dialogs unless explicitly flagged WS_EX_APPWINDOW
            if (!isAppWindow && Win32Interop.GetWindow(hwnd, Win32Interop.GW_OWNER) != 0)
                return true;

            if (Win32Interop.DwmGetWindowAttribute(hwnd, Win32Interop.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            if (IsWindowClosingOrAlphaHidden(hwnd, exStyle))
                return true;

            int len = Win32Interop.GetWindowTextLength(hwnd);
            if (len <= 0) return true;
            var sb = t_titleSb ??= new StringBuilder(512);
            sb.Clear();
            sb.EnsureCapacity(len + 1);
            Win32Interop.GetWindowText(hwnd, sb, sb.Capacity);
            string title = sb.ToString();
            if (string.IsNullOrWhiteSpace(title) || title == "Program Manager" || title == "Windows Input Experience")
                return true;

            var clsSb = t_classSb ??= new StringBuilder(256);
            clsSb.Clear();
            Win32Interop.GetClassName(hwnd, clsSb, clsSb.Capacity);
            string cls = clsSb.ToString();
            if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW"
                or "Windows.UI.Core.CoreWindow" or "ForegroundStaging" or "TopLevelWindowForOverflowXamlIsland"
                or "NotifyIconOverflowWindow" or "TaskListThumbnailWnd")
                return true;

            bool isMinimized = Win32Interop.IsIconic(hwnd);
            if (!Win32Interop.GetWindowRect(hwnd, out var rect))
                return true;
            // Minimized (IsIconic) windows report compact taskbar bounds (-32000, width=160, height~28) and MUST remain accessible in the Dock!
            if (!isMinimized && (rect.Width < 40 || rect.Height < 40))
                return true;

            string procName = "Application";
            string rawProc = "";
            string exePath = QueryProcessPathSafely(pid);
            if (!string.IsNullOrEmpty(exePath))
            {
                rawProc = Path.GetFileNameWithoutExtension(exePath);
            }
            else
            {
                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    rawProc = proc.ProcessName;
                }
                catch { }
            }

            if (rawProc.Contains("ProjectCrystal", StringComparison.OrdinalIgnoreCase)
                || rawProc.Equals("SearchHost", StringComparison.OrdinalIgnoreCase)
                || rawProc.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase)
                || rawProc.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase)
                || rawProc.Equals("LockApp", StringComparison.OrdinalIgnoreCase)
                || rawProc.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase)
                || rawProc.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase)
                || rawProc.Equals("Widgets", StringComparison.OrdinalIgnoreCase)
                || rawProc.Equals("WidgetBoard", StringComparison.OrdinalIgnoreCase)
                || rawProc.Equals("CrossDeviceResume", StringComparison.OrdinalIgnoreCase))
                return true;

            if (!string.IsNullOrEmpty(rawProc))
                procName = FormatProcessFriendlyName(rawProc);

            int monIdx = 0;
            int cx = rect.Left + rect.Width / 2;
            int cy = rect.Top + rect.Height / 2;
            for (int i = 0; i < screens.Length; i++)
            {
                if (screens[i].Bounds.Contains(cx, cy)) { monIdx = i; break; }
            }

            if (hwnd == fgHwnd && !isMinimized)
                _lastExternalForeground = hwnd;

            results.Add(new WindowInfo(
                Handle: hwnd,
                Title: title,
                ProcessName: procName,
                ProcessId: pid,
                X: rect.Left,
                Y: rect.Top,
                Width: rect.Width,
                Height: rect.Height,
                IsMinimized: isMinimized,
                IsMaximized: Win32Interop.IsZoomed(hwnd),
                IsForeground: hwnd == fgHwnd && !isMinimized,
                MonitorIndex: monIdx,
                ExecutablePath: exePath));

            return true;
        }, 0);

        return results;
    }

    public WindowInfo? GetForegroundExternalWindow(IReadOnlyList<WindowInfo>? cachedOpenWindows = null)
    {
        nint fg = Win32Interop.GetForegroundWindow();
        if (fg != 0)
        {
            if (fg == Win32Interop.GetShellWindow())
            {
                _lastExternalForeground = 0;
            }
            else
            {
                Win32Interop.GetWindowThreadProcessId(fg, out uint pid);
                if (pid != _ownPid)
                {
                    var clsSb = new StringBuilder(64);
                    Win32Interop.GetClassName(fg, clsSb, clsSb.Capacity);
                    string cls = clsSb.ToString();
                    if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                        _lastExternalForeground = 0;
                    else
                        _lastExternalForeground = fg;
                }
            }
        }

        nint target = _lastExternalForeground;
        if (target == 0) return null;
        if (!Win32Interop.IsWindow(target) || !Win32Interop.IsWindowVisible(target) || Win32Interop.IsIconic(target))
        {
            _lastExternalForeground = 0;
            return null;
        }

        var openList = cachedOpenWindows ?? GetOpenWindows();
        var match = openList.FirstOrDefault(w => w.Handle == target && !w.IsMinimized);
        if (match == null)
            _lastExternalForeground = 0;
        return match;
    }

    public void FocusWindow(nint hwnd)
    {
        if (hwnd == 0) return;
        UnmarkWindowClosing(hwnd);
        try
        {
            if (Win32Interop.IsIconic(hwnd))
                Win32Interop.ShowWindow(hwnd, Win32Interop.SW_RESTORE);

            nint curFg = Win32Interop.GetForegroundWindow();
            uint curFgTid = curFg != 0 ? Win32Interop.GetWindowThreadProcessId(curFg, out _) : 0;
            uint targetTid = Win32Interop.GetWindowThreadProcessId(hwnd, out _);
            uint ownTid = Win32Interop.GetCurrentThreadId();

            Win32Interop.AllowSetForegroundWindow(Win32Interop.ASFW_ANY);
            bool attachedFg = curFgTid != 0 && curFgTid != ownTid && Win32Interop.AttachThreadInput(ownTid, curFgTid, true);
            bool attachedTarget = targetTid != 0 && targetTid != ownTid && targetTid != curFgTid && Win32Interop.AttachThreadInput(ownTid, targetTid, true);
            try
            {
                Win32Interop.SetForegroundWindow(hwnd);
                Win32Interop.BringWindowToTop(hwnd);
                Win32Interop.SetWindowPos(hwnd, Win32Interop.HWND_TOP, 0, 0, 0, 0,
                    Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE);
            }
            finally
            {
                if (attachedTarget) Win32Interop.AttachThreadInput(ownTid, targetTid, false);
                if (attachedFg) Win32Interop.AttachThreadInput(ownTid, curFgTid, false);
            }
        }
        catch (Exception ex)
        {
            CrystalLogger.Debug("WindowMgr", $"FocusWindow failed: {ex.Message}");
        }
    }

    public void MinimizeWindow(nint hwnd)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return;
        if (_lastExternalForeground == hwnd)
            _lastExternalForeground = 0;
        if (!Win32Interop.ShowWindowAsync(hwnd, Win32Interop.SW_MINIMIZE))
            Win32Interop.PostMessage(hwnd, Win32Interop.WM_SYSCOMMAND, Win32Interop.SC_MINIMIZE, 0);
    }

    public bool ToggleShowDesktop()
    {
        try
        {
            var visibleOpen = GetOpenWindows().Where(w => !w.IsMinimized).ToList();
            if (visibleOpen.Count > 0)
            {
                _desktopHiddenWindows.Clear();
                foreach (var win in visibleOpen)
                {
                    _desktopHiddenWindows.Add(win.Handle);
                    Win32Interop.ShowWindow(win.Handle, Win32Interop.SW_MINIMIZE);
                }
                return true;
            }

            if (_desktopHiddenWindows.Count > 0)
            {
                foreach (nint hwnd in _desktopHiddenWindows)
                {
                    if (Win32Interop.IsWindowVisible(hwnd) && Win32Interop.IsIconic(hwnd))
                        Win32Interop.ShowWindow(hwnd, Win32Interop.SW_RESTORE);
                }
                _desktopHiddenWindows.Clear();
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("WindowMgr", $"ToggleShowDesktop failed: {ex.Message}");
            return false;
        }
    }

    public void CloseWindow(nint hwnd)
    {
        if (hwnd != 0) Win32Interop.PostMessage(hwnd, Win32Interop.WM_CLOSE, 0, 0);
    }

    public bool IsWindowAlwaysOnTop(nint hwnd)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return false;
        int exStyle = Win32Interop.GetWindowLong(hwnd, Win32Interop.GWL_EXSTYLE);
        return (exStyle & Win32Interop.WS_EX_TOPMOST) != 0;
    }

    public bool ToggleAlwaysOnTop(nint hwnd)
    {
        if (hwnd == 0) hwnd = _lastExternalForeground;
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return false;

        bool currentlyPinned = IsWindowAlwaysOnTop(hwnd);
        nint insertAfter = currentlyPinned ? Win32Interop.HWND_NOTOPMOST : Win32Interop.HWND_TOPMOST;
        Win32Interop.SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0,
            Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);
        return !currentlyPinned;
    }

    public int GetWindowOpacityPercent(nint hwnd)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return 100;
        int exStyle = Win32Interop.GetWindowLong(hwnd, Win32Interop.GWL_EXSTYLE);
        if ((exStyle & Win32Interop.WS_EX_LAYERED) != 0
            && Win32Interop.GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags)
            && (flags & Win32Interop.LWA_ALPHA) != 0)
        {
            return Math.Clamp((int)Math.Round(alpha * 100.0 / 255.0), 30, 100);
        }
        return 100;
    }

    public int CycleWindowOpacity(nint hwnd)
    {
        if (hwnd == 0) hwnd = _lastExternalForeground;
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return 100;

        int curPct = GetWindowOpacityPercent(hwnd);
        int nextPct = curPct > 94 ? 86 : (curPct > 78 ? 72 : 100);
        int exStyle = Win32Interop.GetWindowLong(hwnd, Win32Interop.GWL_EXSTYLE);

        if (nextPct >= 100)
        {
            if ((exStyle & Win32Interop.WS_EX_LAYERED) != 0)
            {
                Win32Interop.SetLayeredWindowAttributes(hwnd, 0, 255, Win32Interop.LWA_ALPHA);
                Win32Interop.SetWindowLong(hwnd, Win32Interop.GWL_EXSTYLE, exStyle & ~Win32Interop.WS_EX_LAYERED);
            }
            return 100;
        }

        if ((exStyle & Win32Interop.WS_EX_LAYERED) == 0)
            Win32Interop.SetWindowLong(hwnd, Win32Interop.GWL_EXSTYLE, exStyle | Win32Interop.WS_EX_LAYERED);
        byte alpha = (byte)Math.Clamp((int)Math.Round(nextPct * 255.0 / 100.0), 80, 255);
        Win32Interop.SetLayeredWindowAttributes(hwnd, 0, alpha, Win32Interop.LWA_ALPHA);
        return nextPct;
    }

    public int ArrangeTopTwoSideBySide(int topMenuHeight = 34, int bottomDockReserve = 82)
    {
        var candidates = GetOpenWindows().Where(w => !w.IsMinimized).Take(2).ToList();
        if (candidates.Count == 0) return 0;
        if (candidates.Count == 1)
        {
            SnapWindow(candidates[0].Handle, SnapTarget.LeftHalf, topMenuHeight, bottomDockReserve);
            return 1;
        }

        SnapWindow(candidates[0].Handle, SnapTarget.LeftHalf, topMenuHeight, bottomDockReserve);
        SnapWindow(candidates[1].Handle, SnapTarget.RightHalf, topMenuHeight, bottomDockReserve);
        FocusWindow(candidates[0].Handle);
        return 2;
    }

    public bool SnapWindow(nint hwnd, SnapTarget target, int topMenuHeight = 34, int bottomDockReserve = 82)
    {
        if (hwnd == 0) hwnd = _lastExternalForeground;
        if (hwnd == 0) return false;

        try
        {
            if (Win32Interop.IsIconic(hwnd) || Win32Interop.IsZoomed(hwnd))
                Win32Interop.ShowWindow(hwnd, Win32Interop.SW_RESTORE);

            nint hMon = Win32Interop.MonitorFromWindow(hwnd, 2);
            var screen = Screen.AllScreens.FirstOrDefault(s =>
                Win32Interop.MonitorFromPoint(new Win32Interop.POINT { X = s.Bounds.X + 10, Y = s.Bounds.Y + 10 }, 2) == hMon)
                ?? Screen.PrimaryScreen!;

            var wa = screen.WorkingArea;
            int left = wa.X + 8;
            int top = Math.Max(wa.Y, screen.Bounds.Y + topMenuHeight + 6);
            int width = wa.Width - 16;
            int height = Math.Max(300, (wa.Bottom - bottomDockReserve) - top);

            Rectangle dest = target switch
            {
                SnapTarget.LeftHalf => new Rectangle(left, top, width / 2 - 4, height),
                SnapTarget.RightHalf => new Rectangle(left + width / 2 + 4, top, width / 2 - 4, height),
                SnapTarget.TopHalf => new Rectangle(left, top, width, height / 2 - 4),
                SnapTarget.BottomHalf => new Rectangle(left, top + height / 2 + 4, width, height / 2 - 4),
                SnapTarget.TopLeftQuarter => new Rectangle(left, top, width / 2 - 4, height / 2 - 4),
                SnapTarget.TopRightQuarter => new Rectangle(left + width / 2 + 4, top, width / 2 - 4, height / 2 - 4),
                SnapTarget.BottomLeftQuarter => new Rectangle(left, top + height / 2 + 4, width / 2 - 4, height / 2 - 4),
                SnapTarget.BottomRightQuarter => new Rectangle(left + width / 2 + 4, top + height / 2 + 4, width / 2 - 4, height / 2 - 4),
                SnapTarget.CenterFocus => new Rectangle(left + (int)(width * 0.12), top + (int)(height * 0.06), (int)(width * 0.76), (int)(height * 0.88)),
                SnapTarget.Maximize => new Rectangle(left, top, width, height),
                _ => new Rectangle(left, top, width, height)
            };

            Win32Interop.SetWindowPos(hwnd, 0, dest.X, dest.Y, dest.Width, dest.Height, Win32Interop.SWP_NOZORDER | Win32Interop.SWP_NOACTIVATE);
            Win32Interop.SetForegroundWindow(hwnd);
            return true;
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("WindowMgr", $"SnapWindow failed: {ex.Message}");
            return false;
        }
    }

    [ThreadStatic]
    private static StringBuilder? t_fullscreenClsSb;

    public bool IsFullscreenApplicationActive(Rectangle monitorBounds)
    {
        try
        {
            if (Win32Interop.SHQueryUserNotificationState(out var qState) == 0)
            {
                if (qState == Win32Interop.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                    || qState == Win32Interop.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
                    return true;
            }

            nint fg = Win32Interop.GetForegroundWindow();
            if (fg == 0 || fg == Win32Interop.GetShellWindow()) return false;
            Win32Interop.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == _ownPid) return false;

            var clsSb = t_fullscreenClsSb ??= new StringBuilder(64);
            clsSb.Clear();
            Win32Interop.GetClassName(fg, clsSb, clsSb.Capacity);
            string cls = clsSb.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;

            if (!Win32Interop.GetWindowRect(fg, out var r)) return false;
            bool coversMonitor = r.Left <= monitorBounds.Left && r.Top <= monitorBounds.Top
                && r.Right >= monitorBounds.Right && r.Bottom >= monitorBounds.Bottom;
            if (!coversMonitor) return false;

            // Maximized desktop windows (including borderless Chrome/Edge/Electron with DWM overhang) are NOT fullscreen games
            if (Win32Interop.IsZoomed(fg)) return false;

            const int WS_CAPTION = 0x00C00000;
            int style = Win32Interop.GetWindowLong(fg, Win32Interop.GWL_STYLE);
            bool exactMonitorSize = Math.Abs(r.Width - monitorBounds.Width) <= 4 && Math.Abs(r.Height - monitorBounds.Height) <= 4;
            return exactMonitorSize && (style & WS_CAPTION) != WS_CAPTION;
        }
        catch
        {
            return false;
        }
    }

    public void SwitchVirtualDesktop(bool next)
    {
        const ushort VK_LWIN = 0x5B;
        const ushort VK_CONTROL = 0x11;
        const ushort VK_LEFT = 0x25;
        const ushort VK_RIGHT = 0x27;
        ushort arrow = next ? VK_RIGHT : VK_LEFT;

        var inputs = new Win32Interop.INPUT[6];
        inputs[0] = KeyInput(VK_CONTROL, false);
        inputs[1] = KeyInput(VK_LWIN, false);
        inputs[2] = KeyInput(arrow, false);
        inputs[3] = KeyInput(arrow, true);
        inputs[4] = KeyInput(VK_LWIN, true);
        inputs[5] = KeyInput(VK_CONTROL, true);
        Win32Interop.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32Interop.INPUT>());
    }

    private static Win32Interop.INPUT KeyInput(ushort vk, bool keyUp) => new()
    {
        type = Win32Interop.INPUT_KEYBOARD,
        U = new Win32Interop.INPUTUNION
        {
            ki = new Win32Interop.KEYBDINPUT
            {
                wVk = vk,
                dwFlags = keyUp ? Win32Interop.KEYEVENTF_KEYUP : 0
            }
        }
    };

    [ThreadStatic]
    private static StringBuilder? t_procPathSb;

    private static string QueryProcessPathSafely(uint pid)
    {
        nint hProc = Win32Interop.OpenProcess(Win32Interop.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == 0) return "";
        try
        {
            var sb = t_procPathSb ??= new StringBuilder(1024);
            sb.Clear();
            int cap = sb.Capacity;
            if (Win32Interop.QueryFullProcessImageName(hProc, 0, sb, ref cap))
                return sb.ToString();
            return "";
        }
        finally
        {
            Win32Interop.CloseHandle(hProc);
        }
    }

    private static string FormatProcessFriendlyName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Desktop";
        return raw.ToLowerInvariant() switch
        {
            "explorer" => "File Explorer",
            "msedge" => "Microsoft Edge",
            "chrome" => "Google Chrome",
            "code" => "VS Code",
            "antigravity" => "Antigravity",
            "windowsterminal" => "Terminal",
            "notepad" => "Notepad",
            "applicationframehost" => "App",
            _ => char.ToUpper(raw[0]) + raw[1..]
        };
    }
}
