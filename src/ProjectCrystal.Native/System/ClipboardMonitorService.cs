using System.Windows.Forms;
using ProjectCrystal.Core.Clipboard;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Native.Interop;

namespace ProjectCrystal.Native.System;

/// <summary>
/// Listens for OS clipboard updates on an invisible message-only window (zero polling)
/// and records copied text entries into a bounded ClipboardHistoryStore.
/// </summary>
public sealed class ClipboardMonitorService : NativeWindow, IDisposable
{
    private readonly ClipboardHistoryStore _store = new(maxItems: 25);
    private bool _listenerAttached;
    private bool _disposed;
    private string? _suppressNextSelfCopy;

    public event Action<ClipboardEntry>? EntryAdded;
    public event Action? HistoryChanged;

    public void SetHistoryEnabled(bool enabled)
    {
        if (_disposed || enabled == _listenerAttached) return;
        if (enabled)
        {
            if (Handle == 0) CreateHandle(new CreateParams());
            _listenerAttached = Win32Interop.AddClipboardFormatListener(Handle);
            if (!_listenerAttached)
                CrystalLogger.Warn("Clipboard", "Could not register the Windows clipboard listener.");
        }
        else
        {
            _listenerAttached = false;
            _suppressNextSelfCopy = null;
            Win32Interop.RemoveClipboardFormatListener(Handle);
            DestroyHandle();
        }
    }

    public void CaptureCurrentClipboardIfText()
    {
        try
        {
            if (!_listenerAttached || !Clipboard.ContainsText()) return;
            string text = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(text)) return;
            if (_suppressNextSelfCopy != null && string.Equals(text, _suppressNextSelfCopy, StringComparison.Ordinal))
            {
                _suppressNextSelfCopy = null;
                return;
            }
            var added = _store.AddText(text);
            if (added != null)
            {
                EntryAdded?.Invoke(added);
                HistoryChanged?.Invoke();
            }
        }
        catch (Exception ex)
        {
            CrystalLogger.Debug("Clipboard", $"Skipped transient clipboard lock: {ex.Message}");
        }
    }

    public IReadOnlyList<ClipboardEntry> Query(string? search = null) => _store.Query(search);

    public ClipboardEntry? RecordManualText(string text)
    {
        if (!_listenerAttached) return null;
        var added = _store.AddText(text);
        if (added != null)
            HistoryChanged?.Invoke();
        return added;
    }

    public bool CopyEntryToClipboard(Guid id)
    {
        var item = _store.Query().FirstOrDefault(e => e.Id == id);
        if (item == null) return false;
        return CopyTextToClipboard(item.Text, promoteInHistory: true);
    }

    public bool CopyTextToClipboard(string text, bool promoteInHistory = true)
    {
        if (string.IsNullOrEmpty(text)) return false;
        try
        {
            _suppressNextSelfCopy = _listenerAttached && !promoteInHistory ? text : null;
            Clipboard.SetDataObject(text, true, 4, 30);
            if (_listenerAttached && promoteInHistory)
                _store.AddText(text);
            HistoryChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            _suppressNextSelfCopy = null;
            CrystalLogger.Debug("Clipboard", $"Failed setting clipboard text: {ex.Message}");
            return false;
        }
    }

    public void TogglePin(Guid id)
    {
        if (_store.TogglePin(id))
            HistoryChanged?.Invoke();
    }

    public void Delete(Guid id)
    {
        if (_store.Remove(id))
            HistoryChanged?.Invoke();
    }

    public void ClearUnpinned()
    {
        _store.ClearUnpinned();
        HistoryChanged?.Invoke();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Win32Interop.WM_CLIPBOARDUPDATE)
        {
            CaptureCurrentClipboardIfText();
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_listenerAttached && Handle != 0)
        {
            Win32Interop.RemoveClipboardFormatListener(Handle);
            _listenerAttached = false;
        }
        if (Handle != 0) DestroyHandle();
    }
}
