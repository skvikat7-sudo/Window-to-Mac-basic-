using System.Drawing;
using System.Windows.Forms;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Native.Interop;
using ProjectCrystal.Native.WindowManagement;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Rendering.UI;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace ProjectCrystal.Shell.Surfaces;

/// <summary>
/// Top-edge Liquid Glass Magnetic Snap Strip displayed when dragging external windows
/// near the top of the monitor (Config.WindowManagement.EnableSnapBarOnDrag).
/// </summary>
public sealed class SnapBarOverlayWindow : GlassWindowBase
{
    private static readonly (SnapTarget Target, string Label, int GlyphMode)[] Tiles =
    {
        (SnapTarget.LeftHalf, "Left ½", 0),
        (SnapTarget.RightHalf, "Right ½", 1),
        (SnapTarget.TopHalf, "Top ½", 4),
        (SnapTarget.BottomHalf, "Bottom ½", 5),
        (SnapTarget.CenterFocus, "Center", 3),
        (SnapTarget.Maximize, "Maximize", 2)
    };

    private readonly List<(SnapTarget Target, RectangleF Rect)> _tileRects = new();
    private int _hoverIdx = -1;
    private Rectangle _monitorBounds;

    protected override PanelMotionPreset MotionPreset => PanelMotionPreset.MacPopover;
    protected override bool ReleaseSurfaceWhenHidden => true;

    public SnapTarget? ActiveHoverTarget =>
        (_hoverIdx >= 0 && _hoverIdx < Tiles.Length) ? Tiles[_hoverIdx].Target : null;

    public SnapBarOverlayWindow(GpuDeviceContext gpu, ConfigManager configMgr, IDesktopBackdropSource? backdrop)
        : base(gpu, configMgr, backdrop, noActivate: true, topMost: true)
    {
        SetBounds(0, 0, 564, 88);
    }

    public void ShowForMonitor(Rectangle monitorBounds, Point cursorScreen)
    {
        _monitorBounds = monitorBounds;
        int x = monitorBounds.X + (monitorBounds.Width - Width) / 2;
        int y = monitorBounds.Y + Config.MenuBar.Height + 12;
        SetBounds(x, y, Width, Height);
        UpdateHoverFromScreenPoint(cursorScreen);

        if (!Visible || PanelMotion.IsClosing)
            ShowAnimated(-14f);

        if (IsHandleCreated)
        {
            Win32Interop.SetWindowPos(Handle, Win32Interop.HWND_TOPMOST, x, y, Width, Height,
                Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);
        }
    }

    public void UpdateHoverFromScreenPoint(Point cursorScreen)
    {
        if (_tileRects.Count == 0)
            ComputeLayout();

        var local = new PointF(cursorScreen.X - Left, cursorScreen.Y - Top);
        int nextIdx = -1;
        for (int i = 0; i < _tileRects.Count; i++)
        {
            if (RectangleF.Inflate(_tileRects[i].Rect, 3f, 8f).Contains(local))
            {
                nextIdx = i;
                break;
            }
        }
        if (nextIdx != _hoverIdx)
        {
            _hoverIdx = nextIdx;
            MarkDirty();
        }
    }

    public void DismissBar()
    {
        _hoverIdx = -1;
        if (Visible && !PanelMotion.IsClosing)
            HideAnimated(-12f);
    }

    protected override bool HitTestTransparent(Point localPoint) => true;

    private void ComputeLayout()
    {
        _tileRects.Clear();
        float pad = 12f;
        float gap = 8f;
        float tileW = (Width - pad * 2f - gap * (Tiles.Length - 1)) / Tiles.Length;
        float tileH = Height - 28f;
        for (int i = 0; i < Tiles.Length; i++)
        {
            float tx = pad + i * (tileW + gap);
            _tileRects.Add((Tiles[i].Target, new RectangleF(tx, 20f, tileW, tileH)));
        }
    }

    protected override IReadOnlyList<GlassShapeItem> BuildGlassShapes()
    {
        ComputeLayout();
        return new[]
        {
            new GlassShapeItem { X = 4, Y = 4, Width = Width - 8, Height = Height - 8, CornerRadius = 22, SquirclePower = 3.2f, HoverGlow = _hoverIdx >= 0 ? 0.24f : 0.12f, BevelScale = 1.08f }
        };
    }

    protected override void DrawForeground2D(ID2D1DeviceContext d2d)
    {
        ComputeLayout();
        var pal = GetSurfacePalette();
        bool royal = IsRoyalModeActive();
        CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, "RELEASE TO SNAP WINDOW", 14f, 5f, Width - 28f, 13f, 8.8f, royal ? CrystalUIHelpers.RoyalTokens.AntiqueGold : pal.Accent, FontWeight.Bold, TextAlignment.Center);

        for (int i = 0; i < _tileRects.Count; i++)
        {
            var (target, rect) = _tileRects[i];
            bool hov = i == _hoverIdx;
            CrystalUIHelpers.DrawHairlineCard(d2d, rect.X, rect.Y, rect.Width, rect.Height, 12f, pal, hov);
            if (hov)
            {
                CrystalUIHelpers.FillRoundedRectLinearGradient(d2d, rect.X + 1, rect.Y + 1, rect.Width - 2, rect.Height - 2, 11f,
                    new Color4(pal.Accent.R, pal.Accent.G, pal.Accent.B, royal ? 0.56f : 0.34f),
                    new Color4(pal.Accent.R, pal.Accent.G, pal.Accent.B, royal ? 0.32f : 0.12f));
            }
            CrystalUIHelpers.DrawSnapTileGlyph(d2d, rect.X + rect.Width * 0.5f, rect.Y + 22f, 22f, hov ? new Color4(1f, 1f, 1f, 0.98f) : pal.PrimaryText, Tiles[i].GlyphMode);
            CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, Tiles[i].Label, rect.X, rect.Bottom - 20f, rect.Width, 16f, 10f, hov ? new Color4(1f, 1f, 1f, 1f) : pal.SecondaryText, hov ? FontWeight.Bold : FontWeight.SemiBold, TextAlignment.Center);
        }
    }
}
