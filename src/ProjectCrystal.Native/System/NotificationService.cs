using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Core.Models;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace ProjectCrystal.Native.System;

public sealed class NotificationService
{
    private UserNotificationListener? _listener;
    private readonly List<NotificationItem> _items = new();
    private readonly Dictionary<uint, NotificationItem> _parsedCache = new();
    private readonly HashSet<uint> _locallyDismissed = new();
    private int _refreshing;
    private long _lastEventRefreshTickMs;

    public bool IsSupportedAndAllowed { get; private set; }
    public string StatusNote { get; private set; } = "Not initialized";
    public event Action? NotificationsChanged;

    public async Task InitializeAsync()
    {
        try
        {
            _listener = UserNotificationListener.Current;
            var status = await _listener.RequestAccessAsync();
            IsSupportedAndAllowed = status == UserNotificationListenerAccessStatus.Allowed;
            StatusNote = $"Windows Notification Listener: {status}";
            if (IsSupportedAndAllowed)
            {
                try { _listener.NotificationChanged += OnPlatformNotificationChanged; }
                catch { /* Unpackaged Win32 apps fall back to periodic polling in ShellCoordinator */ }
                await RefreshAsync().ConfigureAwait(false);
            }
            CrystalLogger.Info("Notifications", $"{StatusNote} ({_items.Count} active)");
        }
        catch (Exception ex)
        {
            IsSupportedAndAllowed = false;
            StatusNote = $"Notification listener unavailable: {ex.GetType().Name} (0x{ex.HResult:X8}) {ex.Message}";
            CrystalLogger.Warn("Notifications", StatusNote);
        }
    }

    private void OnPlatformNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
    {
        long nowMs = Environment.TickCount64;
        long prev = Interlocked.Read(ref _lastEventRefreshTickMs);
        if (nowMs - prev < 700) return;
        Interlocked.Exchange(ref _lastEventRefreshTickMs, nowMs);
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        var listener = _listener;
        if (!IsSupportedAndAllowed || listener is null) return;
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        try
        {
            // Keep WinRT notification enumeration and COM property parsing strictly off the UI thread.
            bool changed = await Task.Run(async () =>
            {
                var platformNotifs = await listener.GetNotificationsAsync(NotificationKinds.Toast);
                var list = new List<NotificationItem>(platformNotifs.Count);
                var activeIds = new HashSet<uint>(platformNotifs.Count);

                foreach (var n in platformNotifs)
                {
                    activeIds.Add(n.Id);
                    bool dismissed;
                    NotificationItem? cached;
                    lock (_items)
                    {
                        dismissed = _locallyDismissed.Contains(n.Id);
                        _parsedCache.TryGetValue(n.Id, out cached);
                    }
                    if (dismissed) continue;

                    if (cached != null)
                    {
                        list.Add(cached);
                        continue;
                    }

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

                    var parsed = new NotificationItem(
                        Id: $"win-{n.Id}",
                        PlatformId: n.Id,
                        AppName: appName,
                        AppId: appId,
                        Title: title,
                        Body: body,
                        Timestamp: n.CreationTime);

                    lock (_items) _parsedCache[n.Id] = parsed;
                    list.Add(parsed);
                }

                list.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
                lock (_items)
                {
                    if (_parsedCache.Count > activeIds.Count)
                    {
                        foreach (uint staleId in _parsedCache.Keys.Where(id => !activeIds.Contains(id)).ToArray())
                            _parsedCache.Remove(staleId);
                    }

                    bool isSame = _items.Count == list.Count;
                    if (isSame)
                    {
                        for (int i = 0; i < list.Count; i++)
                        {
                            if (_items[i].PlatformId != list[i].PlatformId || _items[i].Title != list[i].Title || _items[i].Body != list[i].Body)
                            {
                                isSame = false;
                                break;
                            }
                        }
                    }
                    if (isSame) return false;

                    _items.Clear();
                    _items.AddRange(list);
                    return true;
                }
            }).ConfigureAwait(false);

            if (changed)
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
