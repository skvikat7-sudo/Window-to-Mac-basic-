using System.Drawing;
using System.Windows.Forms;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Models;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Native.Interop;
using ProjectCrystal.Native.WindowManagement;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Rendering.UI;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace ProjectCrystal.Shell.Surfaces;

public sealed record AppSwitcherEntry(
    string ProcessKey,
    string DisplayName,
    IReadOnlyList<WindowInfo> Windows,
    WindowInfo PrimaryWindow);

/// <summary>
/// macOS Command+Tab style Liquid Glass App Switcher (Ctrl+Alt+Tab).
/// Displays running application cards with live counts, active halo, and instant focus/minimize/close actions.
/// </summary>
public sealed class AppSwitcherWindow : GlassWindowBase
{
    private readonly WindowManagerService _windowMgr;
    private readonly IconTextureRegistry _icons;
    private readonly Action<nint> _onFocusWindow;
    private readonly Action<nint> _onMinimizeWindow;
    private readonly Action<nint> _onCloseWindow;

    private readonly List<AppSwitcherEntry> _entries = new();
    private readonly List<(int Index, RectangleF Rect)> _cardRects = new();
    private int _selectedIndex;
    private SpringFloat _haloX = new(18f);

    protected override PanelMotionPreset MotionPreset => PanelMotionPreset.MacPopover;
    protected override bool ReleaseSurfaceWhenHidden => true;

    public AppSwitcherWindow(
        GpuDeviceContext gpu,
        ConfigManager configMgr,
        IDesktopBackdropSource? backdrop,
        WindowManagerService windowMgr,
        IconTextureRegistry icons,
        Action<nint> onFocusWindow,
        Action<nint> onMinimizeWindow,
        Action<nint> onCloseWindow)
        : base(gpu, configMgr, backdrop, noActivate: false, topMost: true)
    {
        _windowMgr = windowMgr;
        _icons = icons;
        _onFocusWindow = onFocusWindow;
        _onMinimizeWindow = onMinimizeWindow;
        _onCloseWindow = onCloseWindow;

        KeyPreview = true;
        SetBounds(0, 0, 520, 178);

        KeyDown += OnSwitcherKeyDown;
        Deactivate += (_, __) => { if (Visible && !PanelMotion.IsClosing) HideAnimated(-8f); };

        MouseMove += (_, e) =>
        {
            for (int i = 0; i < _cardRects.Count; i++)
            {
                if (_cardRects[i].Rect.Contains(e.X, e.Y) && i != _selectedIndex)
                {
                    _selectedIndex = i;
                    _haloX.Target = _cardRects[i].Rect.X;
                    MarkDirty();
                    break;
                }
            }
        };

        MouseClick += (_, e) =>
        {
            for (int i = 0; i < _cardRects.Count; i++)
            {
                if (_cardRects[i].Rect.Contains(e.X, e.Y))
                {
                    _selectedIndex = i;
                    ActivateSelectedWindow();
                    return;
                }
            }
        };

        MouseWheel += (_, e) => StepSelection(e.Delta > 0 ? -1 : 1);
    }

    public void ToggleOrAdvance(Rectangle monitorBounds)
    {
        if (Visible && PanelMotion.IsOpenOrOpening && _entries.Count > 0)
        {
            StepSelection(1);
            return;
        }

        RefreshEntries();
        if (_entries.Count == 0)
        {
            _selectedIndex = 0;
            SetBounds(monitorBounds.X + (monitorBounds.Width - 420) / 2, monitorBounds.Y + (monitorBounds.Height - 134) / 2, 420, 134);
            ShowAnimated(-10f);
            Activate();
            return;
        }

        // Pre-select the second item (next most recent app) when >= 2 apps are open, just like macOS Cmd+Tab
        _selectedIndex = _entries.Count >= 2 ? 1 : 0;
        int w = Math.Min(monitorBounds.Width - 80, Math.Max(460, _entries.Count * 102 + 44));
        int h = 186;
        int x = monitorBounds.X + (monitorBounds.Width - w) / 2;
        int y = monitorBounds.Y + (monitorBounds.Height - h) / 2;
        SetBounds(x, y, w, h);
        _haloX.Value = _haloX.Target = 22f + _selectedIndex * 102f;

        ShowAnimated(-10f);
        if (IsHandleCreated)
            Win32Interop.SetWindowPos(Handle, Win32Interop.HWND_TOPMOST, x, y, w, h, Win32Interop.SWP_SHOWWINDOW);
        Activate();
    }

    private void RefreshEntries()
    {
        _entries.Clear();
        var wins = _windowMgr.GetOpenWindows();
        nint fg = _windowMgr.LastExternalForeground;

        var grouped = wins
            .GroupBy(w => !string.IsNullOrEmpty(w.ExecutablePath) ? w.ExecutablePath.ToLowerInvariant() : w.ProcessName.ToLowerInvariant())
            .Select(g =>
            {
                var ordered = g.OrderByDescending(w => w.Handle == fg).ThenBy(w => w.IsMinimized).ToList();
                var primary = ordered[0];
                return new AppSwitcherEntry(g.Key, primary.ProcessName, ordered, primary);
            })
            .OrderByDescending(e => e.PrimaryWindow.Handle == fg)
            .ThenBy(e => e.PrimaryWindow.IsMinimized)
            .Take(9)
            .ToList();

        foreach (var e in grouped)
        {
            if (!string.IsNullOrEmpty(e.PrimaryWindow.ExecutablePath))
                _icons.PreloadIcon(e.PrimaryWindow.ExecutablePath);
            _entries.Add(e);
        }
    }

    private void StepSelection(int delta)
    {
        if (_entries.Count == 0) return;
        _selectedIndex = ((_selectedIndex + delta) % _entries.Count + _entries.Count) % _entries.Count;
        if (_selectedIndex < _cardRects.Count)
            _haloX.Target = _cardRects[_selectedIndex].Rect.X;
        MarkDirty();
    }

    private void OnSwitcherKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            HideAnimated(-8f);
        }
        else if (e.KeyCode is Keys.Right or Keys.Tab)
        {
            StepSelection(e.Shift ? -1 : 1);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Left)
        {
            StepSelection(-1);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Enter)
        {
            ActivateSelectedWindow();
        }
        else if (e.KeyCode == Keys.M && _selectedIndex >= 0 && _selectedIndex < _entries.Count)
        {
            nint h = _entries[_selectedIndex].PrimaryWindow.Handle;
            HideAnimated(-8f);
            _onMinimizeWindow(h);
        }
        else if ((e.KeyCode is Keys.W or Keys.Delete) && _selectedIndex >= 0 && _selectedIndex < _entries.Count)
        {
            nint h = _entries[_selectedIndex].PrimaryWindow.Handle;
            HideAnimated(-8f);
            _onCloseWindow(h);
        }
    }

    private void ActivateSelectedWindow()
    {
        if (_selectedIndex < 0 || _selectedIndex >= _entries.Count)
        {
            HideAnimated(-8f);
            return;
        }
        nint hwnd = _entries[_selectedIndex].PrimaryWindow.Handle;
        HideAnimated(-8f);
        _onFocusWindow(hwnd);
    }

    protected override bool StepAnimations(float dtSeconds)
    {
        if (_selectedIndex >= 0 && _selectedIndex < _cardRects.Count)
            _haloX.Target = _cardRects[_selectedIndex].Rect.X;
        return _haloX.Step(dtSeconds, 680f, 36f, ShouldReduceMotion());
    }

    protected override IReadOnlyList<GlassShapeItem> BuildGlassShapes() => BuildSwitcherShapes(Width, Height, _entries.Count);

    public static IReadOnlyList<GlassShapeItem> BuildSwitcherShapes(int w, int h, int count) => new[]
    {
        new GlassShapeItem
        {
            X = 4, Y = 4, Width = w - 8, Height = h - 8,
            CornerRadius = count == 0 ? 22 : 26, SquirclePower = 3.2f, HoverGlow = 0.16f, BevelScale = 1.05f
        }
    };

    protected override void DrawForeground2D(ID2D1DeviceContext d2d)
    {
        RenderSwitcherContent(
            d2d, Gpu.DWriteFactory, _icons, Width, Height, IsDarkModeActive(), Config,
            _entries, _selectedIndex, _haloX.Value, _cardRects);
    }

    public static void RenderSwitcherContent(
        ID2D1DeviceContext d2d,
        IDWriteFactory dw,
        IconTextureRegistry? icons,
        int width, int height,
        bool isDark,
        CrystalConfig cfg,
        IReadOnlyList<AppSwitcherEntry> entries,
        int selectedIdx,
        float haloX,
        List<(int Index, RectangleF Rect)> cardRects)
    {
        cardRects.Clear();
        var pal = CrystalUIHelpers.GetPalette(isDark, cfg.Appearance.AccentColorHex);

        if (entries.Count == 0)
        {
            CrystalUIHelpers.DrawLayersSwitchIcon(d2d, width * 0.5f, 44f, 26f, pal.Accent);
            CrystalUIHelpers.DrawTextCrisp(d2d, dw, "No Open Application Windows", 20f, 66f, width - 40f, 26f, 14f, pal.PrimaryText, FontWeight.SemiBold, TextAlignment.Center);
            CrystalUIHelpers.DrawTextCrisp(d2d, dw, "Launch apps from Dock or Alt+Space", 20f, 92f, width - 40f, 20f, 11f, pal.SecondaryText, FontWeight.Regular, TextAlignment.Center);
            return;
        }

        float tileW = 92f;
        float gap = 10f;
        float totalW = entries.Count * tileW + Math.Max(0, entries.Count - 1) * gap;
        float startX = (width - totalW) * 0.5f;
        float cardY = 20f;
        float cardH = 102f;

        if (selectedIdx >= 0 && selectedIdx < entries.Count)
        {
            float clampedHaloX = haloX <= 0.1f ? startX + selectedIdx * (tileW + gap) : haloX;
            CrystalUIHelpers.FillRoundedRectLinearGradient(d2d, clampedHaloX, cardY, tileW, cardH, 18f,
                new Color4(pal.Accent.R, pal.Accent.G, pal.Accent.B, 0.30f),
                new Color4(pal.Accent.R, pal.Accent.G, pal.Accent.B, 0.12f));
            CrystalUIHelpers.DrawRoundedRectBevelBorder(d2d, clampedHaloX, cardY, tileW, cardH, 18f,
                pal.Accent, new Color4(1f, 1f, 1f, 0.45f), 1.4f);
        }

        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            float x = startX + i * (tileW + gap);
            var r = new RectangleF(x, cardY, tileW, cardH);
            cardRects.Add((i, r));

            if (i != selectedIdx)
                CrystalUIHelpers.DrawHairlineCard(d2d, r.X, r.Y, r.Width, r.Height, 18f, pal);

            var icon = icons?.GetIcon(d2d, e.PrimaryWindow.ExecutablePath, e.PrimaryWindow.Handle, e.DisplayName);
            float ix = x + (tileW - 48f) * 0.5f;
            float iy = cardY + 14f;
            if (icon != null)
            {
                CrystalUIHelpers.DrawBitmapRect(d2d, icon.Bitmap, ix, iy, 48f, 48f, e.PrimaryWindow.IsMinimized ? 0.72f : 1f, icon.HasOpaqueCorners);
            }
            else
            {
                CrystalUIHelpers.DrawGlassOrbButton(d2d, x + tileW * 0.5f, iy + 24f, 22f, pal.Accent, true);
                CrystalUIHelpers.DrawTextCrisp(d2d, dw, e.DisplayName[..Math.Min(2, e.DisplayName.Length)].ToUpperInvariant(),
                    ix, iy, 48f, 48f, 15f, new Color4(1f, 1f, 1f, 0.98f), FontWeight.Bold, TextAlignment.Center, ParagraphAlignment.Center, false);
            }

            if (e.Windows.Count > 1)
            {
                float bx = x + tileW - 24f, by = cardY + 8f;
                CrystalUIHelpers.FillEllipseRadialGradient(d2d, bx + 8f, by + 8f, 9f, 9f, pal.Accent, pal.Accent);
                CrystalUIHelpers.DrawTextCrisp(d2d, dw, $"{e.Windows.Count}", bx, by, 16f, 16f, 9.5f, new Color4(1f, 1f, 1f, 1f), FontWeight.Bold, TextAlignment.Center, ParagraphAlignment.Center, false);
            }

            CrystalUIHelpers.DrawTextCrisp(d2d, dw, e.DisplayName, x + 6f, cardY + 70f, tileW - 12f, 22f, 11.2f,
                i == selectedIdx ? pal.PrimaryText : pal.SecondaryText, i == selectedIdx ? FontWeight.Bold : FontWeight.Medium,
                TextAlignment.Center, ParagraphAlignment.Center, false);
        }

        if (selectedIdx >= 0 && selectedIdx < entries.Count)
        {
            var sel = entries[selectedIdx];
            string sub = string.IsNullOrWhiteSpace(sel.PrimaryWindow.Title) ? sel.DisplayName : $"{sel.DisplayName}  —  {sel.PrimaryWindow.Title}";
            CrystalUIHelpers.DrawTextCrisp(d2d, dw, sub, 24f, height - 52f, width - 48f, 22f, 12.2f, pal.PrimaryText, FontWeight.SemiBold, TextAlignment.Center);
        }
        CrystalUIHelpers.DrawTextCrisp(d2d, dw, "←/→ Step  •  Enter Focus  •  M Minimize  •  W Close  •  Esc Cancel",
            18f, height - 28f, width - 36f, 18f, 9.8f, pal.SubtleText, FontWeight.SemiBold, TextAlignment.Center);
    }
}
