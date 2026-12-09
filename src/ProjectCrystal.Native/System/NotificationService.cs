using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Core.Models;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace ProjectCrystal.Native.System;

public sealed class NotificationService
{
    private UserNotificationListener? _listener;
    private readonly List<NotificationItem> _items = new();
    private readonly HashSet<uint> _locallyDismissed = new();
    private int _refreshing;
    private bool _enabled;
    private int _generation;

    public bool IsSupportedAndAllowed { get; private set; }
    public string StatusNote { get; private set; } = "Windows notification access is off.";
    public event Action? NotificationsChanged;

    public async Task SetEnabledAsync(bool enabled)
    {
        if (_enabled == enabled) return;
        _enabled = enabled;
        int generation = Interlocked.Increment(ref _generation);
        if (!enabled)
        {
            IsSupportedAndAllowed = false;
            try { if (_listener != null) _listener.NotificationChanged -= OnPlatformNotificationChanged; }
            catch { /* Event callbacks are optional in unpackaged apps. */ }
            _listener = null;
            lock (_items)
            {
                _items.Clear();
                _locallyDismissed.Clear();
            }
            StatusNote = "Windows notification access is off.";
            NotificationsChanged?.Invoke();
            return;
        }
        try
        {
            var listener = UserNotificationListener.Current;
            var status = await listener.RequestAccessAsync();
            if (generation != Volatile.Read(ref _generation)) return;
            _listener = listener;
            IsSupportedAndAllowed = status == UserNotificationListenerAccessStatus.Allowed;
            StatusNote = $"Windows Notification Listener: {status}";
            if (IsSupportedAndAllowed)
            {
                try { _listener.NotificationChanged += OnPlatformNotificationChanged; }
                catch { /* Unpackaged Win32 apps fall back to periodic polling in ShellCoordinator */ }
                await RefreshAsync();
            }
            CrystalLogger.Info("Notifications", $"{StatusNote} ({_items.Count} active)");
        }
        catch (Exception ex)
        {
            if (generation != Volatile.Read(ref _generation)) return;
            IsSupportedAndAllowed = false;
            StatusNote = $"Notification listener unavailable: {ex.GetType().Name} (0x{ex.HResult:X8}) {ex.Message}";
            CrystalLogger.Warn("Notifications", StatusNote);
        }
    }

    private void OnPlatformNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
    {
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        int generation = Volatile.Read(ref _generation);
        var listener = _listener;
        if (!IsSupportedAndAllowed || listener is null) return;
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        try
        {
            var platformNotifs = await listener.GetNotificationsAsync(NotificationKinds.Toast);
            var list = new List<NotificationItem>();

            foreach (var n in platformNotifs)
            {
                bool dismissed;
                lock (_items) dismissed = _locallyDismissed.Contains(n.Id);
                if (dismissed) continue;
                string appName = n.AppInfo?.DisplayInfo?.DisplayName ?? "Windows";
                string appId = n.AppInfo?.AppUserModelId ?? "windows";

                string title = "";
                string body = "";
                try
                {
                    var binding = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
                    if (binding != null)
                    {
                        var textElements = binding.GetTextElements();
                        title = textElements.ElementAtOrDefault(0)?.Text ?? "";
                        body = string.Join(" — ", textElements.Skip(1).Select(t => t.Text).Where(s => !string.IsNullOrWhiteSpace(s)));
                    }
                }
                catch { }

                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
                    title = appName;

                list.Add(new NotificationItem(
                    Id: $"win-{n.Id}",
                    PlatformId: n.Id,
                    AppName: appName,
                    AppId: appId,
                    Title: title,
                    Body: body,
                    Timestamp: n.CreationTime));
            }

            list.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
            lock (_items)
            {
                if (generation != Volatile.Read(ref _generation)) return;
                _items.Clear();
                _items.AddRange(list);
            }
            NotificationsChanged?.Invoke();
        }
        catch (Exception ex)
        {
            CrystalLogger.Debug("Notifications", $"RefreshAsync failed: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    public IReadOnlyList<NotificationItem> GetNotifications(int maxCount = 60)
    {
        lock (_items) return _items.Take(maxCount).ToArray();
    }

    public void Dismiss(uint platformId)
    {
        lock (_items)
        {
            _locallyDismissed.Add(platformId);
            _items.RemoveAll(x => x.PlatformId == platformId);
        }
        try { _listener?.RemoveNotification(platformId); } catch { }
        NotificationsChanged?.Invoke();
    }

    public void ClearAll()
    {
        uint[] ids;
        lock (_items)
        {
            ids = _items.Select(x => x.PlatformId).ToArray();
            foreach (uint id in ids)
                _locallyDismissed.Add(id);
            _items.Clear();
        }
        foreach (uint id in ids)
        {
            try { _listener?.RemoveNotification(id); } catch { }
        }
        NotificationsChanged?.Invoke();
    }
}
