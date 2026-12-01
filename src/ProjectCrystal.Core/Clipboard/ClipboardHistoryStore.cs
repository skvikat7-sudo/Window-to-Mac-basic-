namespace ProjectCrystal.Core.Clipboard;

public sealed record ClipboardEntry(
    Guid Id,
    string Text,
    string SingleLinePreview,
    DateTime CopiedUtc,
    bool IsPinned,
    int CharCount,
    int LineCount
);

/// <summary>
/// Thread-safe, bounded clipboard text vault supporting deduplication, pinned snippets,
/// search filtering, and age formatting.
/// </summary>
public sealed class ClipboardHistoryStore
{
    private readonly List<ClipboardEntry> _entries = new();
    private readonly object _lock = new();
    private readonly int _maxItems;

    public ClipboardHistoryStore(int maxItems = 25)
    {
        _maxItems = Math.Clamp(maxItems, 5, 100);
    }

    public ClipboardEntry? AddText(string? rawText, DateTime? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(rawText) || rawText.Length > 262_144)
            return null;

        DateTime now = utcNow ?? DateTime.UtcNow;
        lock (_lock)
        {
            int existingIdx = _entries.FindIndex(e => string.Equals(e.Text, rawText, StringComparison.Ordinal));
            bool preservePin = existingIdx >= 0 && _entries[existingIdx].IsPinned;
            if (existingIdx >= 0)
                _entries.RemoveAt(existingIdx);

            var entry = new ClipboardEntry(
                Id: Guid.NewGuid(),
                Text: rawText,
                SingleLinePreview: BuildPreview(rawText),
                CopiedUtc: now,
                IsPinned: preservePin,
                CharCount: rawText.Length,
                LineCount: CountLines(rawText));

            _entries.Insert(0, entry);
            TrimOldestUnpinned();
            return entry;
        }
    }

    public IReadOnlyList<ClipboardEntry> Query(string? search = null)
    {
        lock (_lock)
        {
            IEnumerable<ClipboardEntry> seq = _entries
                .OrderByDescending(e => e.IsPinned)
                .ThenByDescending(e => e.CopiedUtc);

            if (!string.IsNullOrWhiteSpace(search))
            {
                string term = search.Trim();
                seq = seq.Where(e => e.Text.Contains(term, StringComparison.OrdinalIgnoreCase));
            }
            return seq.ToArray();
        }
    }

    public bool TogglePin(Guid id)
    {
        lock (_lock)
        {
            int idx = _entries.FindIndex(e => e.Id == id);
            if (idx < 0) return false;
            _entries[idx] = _entries[idx] with { IsPinned = !_entries[idx].IsPinned };
            return true;
        }
    }

    public bool Remove(Guid id)
    {
        lock (_lock)
        {
            return _entries.RemoveAll(e => e.Id == id) > 0;
        }
    }

    public void ClearUnpinned()
    {
        lock (_lock)
        {
            _entries.RemoveAll(e => !e.IsPinned);
        }
    }

    public static string FormatRelativeAge(DateTime copiedUtc, DateTime? utcNow = null)
    {
        TimeSpan diff = (utcNow ?? DateTime.UtcNow) - copiedUtc;
        if (diff.TotalSeconds < 45) return "just now";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes}m ago";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours}h ago";
        return copiedUtc.ToLocalTime().ToString("MMM d");
    }

    private void TrimOldestUnpinned()
    {
        while (_entries.Count > _maxItems)
        {
            int removeIdx = _entries.FindLastIndex(e => !e.IsPinned);
            if (removeIdx < 0) break;
            _entries.RemoveAt(removeIdx);
        }
    }

    private static string BuildPreview(string raw)
    {
        string compact = raw.Replace("\r\n", " ↵ ").Replace('\n', '↵').Replace('\r', '↵').Trim();
        return compact.Length <= 110 ? compact : compact[..107] + "...";
    }

    private static int CountLines(string raw)
    {
        int lines = 1;
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\n') lines++;
        }
        return lines;
    }
}
