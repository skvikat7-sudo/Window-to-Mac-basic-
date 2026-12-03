using System.Drawing;
using System.Windows.Forms;
using ProjectCrystal.Core.Clipboard;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Native.System;
using ProjectCrystal.Native.WindowManagement;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Rendering.UI;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace ProjectCrystal.Shell.Surfaces;

/// <summary>
/// Floating Liquid Glass Clipboard History Vault (Ctrl+Alt+V) with instant typing filter,
/// pinned snippet protection, keyboard navigation, and 1-click copy with window refocus.
/// </summary>
public sealed class ClipboardHistoryWindow : GlassWindowBase
{
    private readonly ClipboardMonitorService _clipboardSvc;
    private readonly WindowManagerService _windowMgr;
    private readonly Action<string>? _onCopiedFeedback;

    private string _query = "";
    private int _selectedIdx;
    private nint _previousForegroundHwnd;
    private IReadOnlyList<ClipboardEntry> _items = Array.Empty<ClipboardEntry>();
    private readonly List<(Guid Id, RectangleF RowRect, RectangleF PinRect, RectangleF DelRect)> _rows = new();
    private readonly List<(string Id, RectangleF Rect, Action OnClick)> _buttons = new();
    private string _hoverZone = "";

    protected override PanelMotionPreset MotionPreset => PanelMotionPreset.MacLaunchpad;
    protected override bool ReleaseSurfaceWhenHidden => true;

    public ClipboardHistoryWindow(
        GpuDeviceContext gpu,
        ConfigManager configMgr,
        IDesktopBackdropSource? backdrop,
        ClipboardMonitorService clipboardSvc,
        WindowManagerService windowMgr,
        Action<string>? onCopiedFeedback = null)
        : base(gpu, configMgr, backdrop, noActivate: false, topMost: true)
    {
        _clipboardSvc = clipboardSvc;
        _windowMgr = windowMgr;
        _onCopiedFeedback = onCopiedFeedback;
        _clipboardSvc.HistoryChanged += () =>
        {
            if (Visible && !IsDisposed && IsHandleCreated)
                BeginInvoke(() => { RefreshFiltered(); MarkDirty(); });
        };

        SetBounds(0, 0, 560, 540);
        KeyPreview = true;

        Deactivate += (_, __) => HideAnimated(-14f);
        KeyDown += OnVaultKeyDown;
        KeyPress += OnVaultKeyPress;
        MouseMove += OnVaultMouseMove;
        MouseClick += OnVaultMouseClick;
        MouseLeave += (_, __) => { _hoverZone = ""; MarkDirty(); };
    }

    public void ToggleCentered(Rectangle monitorBounds)
    {
        if (Visible && PanelMotion.IsOpenOrOpening)
        {
            HideAnimated(-14f);
            return;
        }

        _previousForegroundHwnd = _windowMgr.GetForegroundExternalWindow()?.Handle ?? 0;
        _clipboardSvc.CaptureCurrentClipboardIfText();
        _query = "";
        _selectedIdx = 0;
        RefreshFiltered();

        int x = monitorBounds.X + (monitorBounds.Width - Width) / 2;
        int y = monitorBounds.Y + (int)(monitorBounds.Height * 0.16);
        SetBounds(x, y, Width, Height);
        ShowAnimated(-16f);
        Focus();
    }

    private void RefreshFiltered()
    {
        _items = _clipboardSvc.Query(_query);
        _selectedIdx = Math.Clamp(_selectedIdx, 0, Math.Max(0, _items.Count - 1));
    }

    private void OnVaultKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            HideAnimated(-14f);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Down && _items.Count > 0)
        {
            _selectedIdx = (_selectedIdx + 1) % _items.Count;
            MarkDirty();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Up && _items.Count > 0)
        {
            _selectedIdx = (_selectedIdx - 1 + _items.Count) % _items.Count;
            MarkDirty();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Enter && _selectedIdx >= 0 && _selectedIdx < _items.Count)
        {
            ActivateEntry(_items[_selectedIdx]);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Delete && _selectedIdx >= 0 && _selectedIdx < _items.Count)
        {
            _clipboardSvc.Delete(_items[_selectedIdx].Id);
            RefreshFiltered();
            MarkDirty();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Back && _query.Length > 0)
        {
            _query = _query[..^1];
            RefreshFiltered();
            MarkDirty();
            e.Handled = true;
        }
    }

    private void OnVaultKeyPress(object? sender, KeyPressEventArgs e)
    {
        if (!char.IsControl(e.KeyChar))
        {
            _query += e.KeyChar;
            RefreshFiltered();
            MarkDirty();
            e.Handled = true;
        }
    }

    private void OnVaultMouseMove(object? sender, MouseEventArgs e)
    {
        string hit = "";
        foreach (var b in _buttons)
        {
            if (b.Rect.Contains(e.X, e.Y)) { hit = b.Id; break; }
        }
        for (int i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            if (r.PinRect.Contains(e.X, e.Y)) hit = $"pin:{r.Id}";
            else if (r.DelRect.Contains(e.X, e.Y)) hit = $"del:{r.Id}";
            else if (r.RowRect.Contains(e.X, e.Y))
            {
                hit = $"row:{r.Id}";
                if (_selectedIdx != i) _selectedIdx = i;
            }
        }
        if (hit != _hoverZone) { _hoverZone = hit; MarkDirty(); }
    }

    private void OnVaultMouseClick(object? sender, MouseEventArgs e)
    {
        foreach (var b in _buttons)
        {
            if (b.Rect.Contains(e.X, e.Y)) { b.OnClick(); return; }
        }
        for (int i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            if (r.PinRect.Contains(e.X, e.Y)) { _clipboardSvc.TogglePin(r.Id); return; }
            if (r.DelRect.Contains(e.X, e.Y)) { _clipboardSvc.Delete(r.Id); return; }
            if (r.RowRect.Contains(e.X, e.Y) && i < _items.Count)
            {
                ActivateEntry(_items[i]);
                return;
            }
        }
    }

    private void ActivateEntry(ClipboardEntry entry)
    {
        _clipboardSvc.CopyEntryToClipboard(entry.Id);
        HideAnimated(-12f);
        if (_previousForegroundHwnd != 0)
            _windowMgr.FocusWindow(_previousForegroundHwnd);
        _onCopiedFeedback?.Invoke(entry.SingleLinePreview);
    }

    protected override IReadOnlyList<GlassShapeItem> BuildGlassShapes() => BuildVaultShapes(Width, Height, IsMouseInside);

    public static IReadOnlyList<GlassShapeItem> BuildVaultShapes(int w, int h, bool mouseInside) => new[]
    {
        new GlassShapeItem { X = 4, Y = 4, Width = w - 8, Height = h - 8, CornerRadius = 24, SquirclePower = 3.2f, HoverGlow = mouseInside ? 0.16f : 0.06f, BevelScale = 1.0f },
        new GlassShapeItem { X = 18, Y = 16, Width = w - 36, Height = 52, CornerRadius = 16, SquirclePower = 3.2f, HoverGlow = 0.22f, BevelScale = 0.90f }
    };

    protected override void DrawForeground2D(ID2D1DeviceContext d2d)
    {
        RenderClipboardVaultContent(
            d2d, Gpu.DWriteFactory, Width, Height, IsDarkModeActive(), Config,
            _items, _query, _selectedIdx, _hoverZone, _rows, _buttons,
            onClearUnpinned: () => _clipboardSvc.ClearUnpinned());
    }

    public static void RenderClipboardVaultContent(
        ID2D1DeviceContext d2d,
        IDWriteFactory dw,
        int width, int height,
        bool isDark,
        CrystalConfig cfg,
        IReadOnlyList<ClipboardEntry> items,
        string query,
        int selectedIdx,
        string hoverZone,
        List<(Guid Id, RectangleF RowRect, RectangleF PinRect, RectangleF DelRect)> rows,
        List<(string Id, RectangleF Rect, Action OnClick)> buttons,
        Action? onClearUnpinned = null)
    {
        rows.Clear();
        buttons.Clear();
        var pal = CrystalUIHelpers.GetPalette(isDark, cfg.Appearance.AccentColorHex);

        // Top Search Header
        float hx = 18f, hy = 16f, hw = width - 36f, hh = 52f;
        CrystalUIHelpers.DrawRoundedRectBevelBorder(d2d, hx, hy, hw, hh, 16f,
            new Color4(1f, 1f, 1f, 0.45f), new Color4(pal.Accent.R, pal.Accent.G, pal.Accent.B, 0.25f), 1.0f);
        CrystalUIHelpers.DrawGlassOrbButton(d2d, hx + 28f, hy + hh * 0.5f, 15.5f, pal.Accent, true);
        CrystalUIHelpers.DrawClipboardIcon(d2d, hx + 28f, hy + hh * 0.5f, 16f, new Color4(1f, 1f, 1f, 0.98f));

        string prompt = string.IsNullOrEmpty(query) ? "Search clipboard history..." : query;
        CrystalUIHelpers.DrawTextCrisp(d2d, dw, prompt, hx + 54f, hy, hw - 170f, hh, 14f,
            string.IsNullOrEmpty(query) ? pal.SubtleText : pal.PrimaryText, FontWeight.SemiBold);

        var clrRect = new RectangleF(width - 114f, hy + 12f, 84f, 28f);
        CrystalUIHelpers.DrawRoundedRect(d2d, clrRect.X, clrRect.Y, clrRect.Width, clrRect.Height, 10f,
            hoverZone == "clear" ? pal.ControlHover : pal.ControlSurface, pal.HairlineStroke, 0.75f);
        CrystalUIHelpers.DrawTextCrisp(d2d, dw, "Clear Free", clrRect.X, clrRect.Y, clrRect.Width, clrRect.Height, 10f,
            pal.SecondaryText, FontWeight.SemiBold, TextAlignment.Center, ParagraphAlignment.Center, false);
        if (onClearUnpinned != null)
            buttons.Add(("clear", clrRect, onClearUnpinned));

        float y = 80f;
        if (items.Count == 0)
        {
            CrystalUIHelpers.DrawHairlineCard(d2d, 18f, y + 6f, width - 36f, height - y - 58f, 16f, pal);
            CrystalUIHelpers.DrawClipboardIcon(d2d, width * 0.5f, height * 0.44f, 28f, pal.Accent);
            CrystalUIHelpers.DrawTextCrisp(d2d, dw, "Clipboard Vault is Empty", 40f, height * 0.50f, width - 80f, 26f, 14.5f, pal.PrimaryText, FontWeight.SemiBold, TextAlignment.Center);
            CrystalUIHelpers.DrawTextCrisp(d2d, dw, "Copy text anywhere on Windows and press Ctrl+Alt+V to reuse or pin snippets.", 48f, height * 0.56f, width - 96f, 38f, 11.2f, pal.SecondaryText, FontWeight.Regular, TextAlignment.Center, ParagraphAlignment.Near, true, true);
        }
        else
        {
            DateTime now = DateTime.UtcNow;
            for (int i = 0; i < items.Count; i++)
            {
                if (y > height - 96f) break;
                var entry = items[i];
                bool sel = i == selectedIdx;
                var rr = new RectangleF(18f, y, width - 36f, 52f);
                CrystalUIHelpers.DrawHairlineCard(d2d, rr.X, rr.Y, rr.Width, rr.Height, 13f, pal, sel || hoverZone == $"row:{entry.Id}");

                if (sel)
                    CrystalUIHelpers.DrawRoundedRect(d2d, rr.X + 5f, rr.Y + 10f, 3.2f, rr.Height - 20f, 1.6f, pal.Accent);

                CrystalUIHelpers.DrawTextCrisp(d2d, dw, entry.SingleLinePreview, rr.X + 16f, rr.Y + 8f, rr.Width - 96f, 20f, 12.2f, pal.PrimaryText, sel ? FontWeight.SemiBold : FontWeight.Medium);
                string meta = $"{ClipboardHistoryStore.FormatRelativeAge(entry.CopiedUtc, now)}  •  {entry.CharCount} chars  •  {entry.LineCount} lines";
                CrystalUIHelpers.DrawTextCrisp(d2d, dw, meta, rr.X + 16f, rr.Y + 29f, rr.Width - 96f, 16f, 10f, pal.SubtleText);

                var pinR = new RectangleF(rr.Right - 60f, rr.Y + 14f, 24f, 24f);
                var delR = new RectangleF(rr.Right - 32f, rr.Y + 14f, 24f, 24f);
                CrystalUIHelpers.DrawStarIcon(d2d, pinR.X + 12f, pinR.Y + 12f, 13f, entry.IsPinned ? pal.Warning : pal.SubtleText, entry.IsPinned);
                CrystalUIHelpers.DrawCloseXIcon(d2d, delR.X + 12f, delR.Y + 12f, 10f, pal.SecondaryText);
                rows.Add((entry.Id, rr, pinR, delR));
                y += 58f;
            }
        }

        // Bottom Keycap Hint Bar
        float fy = height - 38f;
        CrystalUIHelpers.DrawTextCrisp(d2d, dw, $"Enter: Copy & Refocus  •  Del: Remove  •  Esc: Close  •  {items.Count} snippets", 22f, fy, width - 44f, 24f, 10.5f, pal.SubtleText, FontWeight.Medium, TextAlignment.Center);
    }
}
