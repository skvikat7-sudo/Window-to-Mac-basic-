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

    public bool IsListening => _listenerAttached;

    public event Action<ClipboardEntry>? EntryAdded;
    public event Action? HistoryChanged;

    public ClipboardMonitorService(bool startListening = false)
    {
        CreateHandle(new CreateParams());
        SetListeningEnabled(startListening);
    }

    public void SetListeningEnabled(bool enabled)
    {
        if (_disposed || Handle == 0) return;
        if (enabled && !_listenerAttached)
        {
            _listenerAttached = Win32Interop.AddClipboardFormatListener(Handle);
            if (!_listenerAttached)
                CrystalLogger.Debug("Clipboard", "AddClipboardFormatListener failed when enabling opt-in history.");
        }
        else if (!enabled && _listenerAttached)
        {
            Win32Interop.RemoveClipboardFormatListener(Handle);
            _listenerAttached = false;
        }
    }

    public void CaptureCurrentClipboardIfText()
    {
        try
        {
            if (!Clipboard.ContainsText()) return;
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
            _suppressNextSelfCopy = promoteInHistory ? null : text;
            Clipboard.SetDataObject(text, true, 4, 30);
            if (promoteInHistory)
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
        DestroyHandle();
    }
}
