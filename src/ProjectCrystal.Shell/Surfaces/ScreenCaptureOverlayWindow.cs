using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Native.Interop;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Rendering.UI;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace ProjectCrystal.Shell.Surfaces;

/// <summary>
/// Full-screen GPU-accelerated region snipping overlay (Ctrl+Alt+S).
/// Freezes the active monitor cleanly into a lossless bitmap, provides drag-to-select crosshair
/// with live dimensions HUD, and exports + copies to clipboard via ScreenCaptureService.
/// </summary>
public sealed class ScreenCaptureOverlayWindow : GlassWindowBase
{
    private readonly Action<ScreenCaptureResult> _onCaptured;
    private Bitmap? _frozenBmp;
    private byte[]? _frozenBgra;
    private int _frozenW;
    private int _frozenH;
    private ID2D1Bitmap? _cachedD2dBmp;
    private Rectangle _monitorBounds;

    private bool _isDragging;
    private Point _dragStart;
    private Point _dragEnd;
    private RectangleF _fullBtnRect;
    private RectangleF _cancelBtnRect;

    protected override PanelMotionPreset MotionPreset => PanelMotionPreset.MacWindowPop;
    protected override bool ReleaseSurfaceWhenHidden => true;

    public ScreenCaptureOverlayWindow(
        GpuDeviceContext gpu,
        ConfigManager configMgr,
        IDesktopBackdropSource? backdrop,
        Action<ScreenCaptureResult> onCaptured)
        : base(gpu, configMgr, backdrop, noActivate: false, topMost: true)
    {
        _onCaptured = onCaptured;
        KeyPreview = true;
        Cursor = Cursors.Cross;

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
                CancelAndHide();
            else if (e.KeyCode == Keys.Enter)
                CaptureFullScreen();
        };
        MouseDown += OnSnipMouseDown;
        MouseMove += OnSnipMouseMove;
        MouseUp += OnSnipMouseUp;
    }

    public void BeginInteractiveSnip(Rectangle monitorBounds)
    {
        if (Visible) return;
        ReleaseFrozenResources();

        _monitorBounds = monitorBounds;
        _frozenBmp = ScreenCaptureService.CaptureBitmap(monitorBounds);
        _frozenW = _frozenBmp.Width;
        _frozenH = _frozenBmp.Height;
        _frozenBgra = ExtractBgra(_frozenBmp);
        _isDragging = false;
        _dragStart = Point.Empty;
        _dragEnd = Point.Empty;

        SetBounds(monitorBounds.X, monitorBounds.Y, monitorBounds.Width, monitorBounds.Height);
        ShowAnimated(0f);
        if (IsHandleCreated)
        {
            Win32Interop.SetWindowPos(Handle, Win32Interop.HWND_TOPMOST, Left, Top, Width, Height,
                Win32Interop.SWP_SHOWWINDOW);
        }
        Activate();
    }

    private void OnSnipMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            CancelAndHide();
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        if (_fullBtnRect.Contains(e.X, e.Y)) { CaptureFullScreen(); return; }
        if (_cancelBtnRect.Contains(e.X, e.Y)) { CancelAndHide(); return; }

        _isDragging = true;
        _dragStart = e.Location;
        _dragEnd = e.Location;
        MarkDirty();
    }

    private void OnSnipMouseMove(object? sender, MouseEventArgs e)
    {
        if (_isDragging)
        {
            _dragEnd = e.Location;
            MarkDirty();
        }
    }

    private void OnSnipMouseUp(object? sender, MouseEventArgs e)
    {
        if (!_isDragging || e.Button != MouseButtons.Left) return;
        _isDragging = false;
        _dragEnd = e.Location;

        Rectangle selLocal = NormalizeRect(_dragStart, _dragEnd);
        if (selLocal.Width < 12 || selLocal.Height < 12)
        {
            MarkDirty();
            return;
        }

        var screenRegion = new Rectangle(_monitorBounds.Left + selLocal.Left, _monitorBounds.Top + selLocal.Top, selLocal.Width, selLocal.Height);
        CompleteCapture(screenRegion);
    }

    private void CaptureFullScreen() => CompleteCapture(_monitorBounds);

    private void CompleteCapture(Rectangle screenRegion)
    {
        var snap = _frozenBmp;
        var origin = _monitorBounds;
        Hide();
        var result = ScreenCaptureService.SaveAndCopyRegion(screenRegion, snap, origin);
        ReleaseFrozenResources();
        if (result != null)
            _onCaptured(result);
    }

    private void CancelAndHide()
    {
        Hide();
        ReleaseFrozenResources();
    }

    private void ReleaseFrozenResources()
    {
        _cachedD2dBmp?.Dispose();
        _cachedD2dBmp = null;
        _frozenBmp?.Dispose();
        _frozenBmp = null;
        _frozenBgra = null;
    }

    protected override IReadOnlyList<GlassShapeItem> BuildGlassShapes()
    {
        return new[]
        {
            new GlassShapeItem { X = (Width - 360f) * 0.5f, Y = 20f, Width = 360f, Height = 44f, CornerRadius = 18f, SquirclePower = 3.2f, HoverGlow = 0.18f, BevelScale = 1.0f }
        };
    }

    protected override void DrawForeground2D(ID2D1DeviceContext d2d)
    {
        var pal = GetSurfacePalette();
        bool royal = IsRoyalModeActive();

        if (_frozenBgra != null)
        {
            _cachedD2dBmp ??= CrystalUIHelpers.CreateBitmapFromBgra(d2d, _frozenW, _frozenH, _frozenBgra);
            if (_cachedD2dBmp != null)
                CrystalUIHelpers.DrawBitmapRect(d2d, _cachedD2dBmp, 0, 0, Width, Height);
        }

        Rectangle sel = _isDragging ? NormalizeRect(_dragStart, _dragEnd) : Rectangle.Empty;
        using var veilBrush = d2d.CreateSolidColorBrush(new Color4(0.02f, 0.04f, 0.08f, 0.48f));
        if (sel.Width >= 4 && sel.Height >= 4)
        {
            // Dim outside selection cutout cleanly via 4 surrounding strips
            d2d.FillRectangle(new Vortice.RawRectF(0, 0, Width, sel.Top), veilBrush);
            d2d.FillRectangle(new Vortice.RawRectF(0, sel.Bottom, Width, Height), veilBrush);
            d2d.FillRectangle(new Vortice.RawRectF(0, sel.Top, sel.Left, sel.Bottom), veilBrush);
            d2d.FillRectangle(new Vortice.RawRectF(sel.Right, sel.Top, Width, sel.Bottom), veilBrush);

            CrystalUIHelpers.DrawRoundedRectBevelBorder(d2d, sel.Left, sel.Top, sel.Width, sel.Height, 4f,
                pal.Accent, new Color4(1f, 1f, 1f, 0.85f), 2.0f);

            string dimBadge = $"{sel.Width} × {sel.Height} px";
            float bw = 112f, bh = 24f;
            float bx = Math.Clamp(sel.Left, 10f, Width - bw - 10f);
            float by = sel.Top >= 38 ? sel.Top - 30f : Math.Min(Height - bh - 10f, sel.Bottom + 6f);
            CrystalUIHelpers.DrawRoundedRect(d2d, bx, by, bw, bh, 8f, royal ? CrystalUIHelpers.RoyalTokens.Pearl : new Color4(0.05f, 0.08f, 0.14f, 0.92f), pal.Accent, 1.0f);
            CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, dimBadge, bx, by, bw, bh, 11f, pal.PrimaryText, FontWeight.Bold, TextAlignment.Center, ParagraphAlignment.Center, false);
        }
        else
        {
            d2d.FillRectangle(new Vortice.RawRectF(0, 0, Width, Height), veilBrush);
        }

        // Top Floating Control Island
        float barX = (Width - 360f) * 0.5f, barY = 20f;
        CrystalUIHelpers.FillRoundedRectLinearGradient(d2d, barX, barY, 360f, 44f, 18f,
            royal ? new Color4(0.988f, 0.980f, 0.968f, 0.94f) : new Color4(0.08f, 0.12f, 0.20f, 0.90f),
            royal ? new Color4(0.929f, 0.906f, 0.858f, 0.94f) : new Color4(0.04f, 0.06f, 0.11f, 0.92f));
        CrystalUIHelpers.DrawRoundedRectBevelBorder(d2d, barX, barY, 360f, 44f, 18f,
            new Color4(1f, 1f, 1f, royal ? 0.94f : 0.45f), new Color4(pal.Accent.R, pal.Accent.G, pal.Accent.B, 0.45f), 1.0f);
        CrystalUIHelpers.DrawCameraIcon(d2d, barX + 24f, barY + 22f, 15f, pal.Accent);
        CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, "Drag region to capture", barX + 40f, barY, 154f, 44f, 11.5f, royal ? CrystalUIHelpers.RoyalTokens.Charcoal : new Color4(1f, 1f, 1f, 0.96f), FontWeight.SemiBold);

        _fullBtnRect = new RectangleF(barX + 196f, barY + 8f, 84f, 28f);
        CrystalUIHelpers.FillRoundedRectLinearGradient(d2d, _fullBtnRect.X, _fullBtnRect.Y, _fullBtnRect.Width, _fullBtnRect.Height, 10f,
            CrystalUIHelpers.LiftColor(pal.Accent, 0.12f, 1f),
            CrystalUIHelpers.ShiftColor(pal.Accent, 0.72f, 0.98f));
        CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, "Full Screen", _fullBtnRect.X, _fullBtnRect.Y, _fullBtnRect.Width, _fullBtnRect.Height, 10.5f, new Color4(1f, 1f, 1f, 1f), FontWeight.Bold, TextAlignment.Center, ParagraphAlignment.Center, false);

        _cancelBtnRect = new RectangleF(barX + 286f, barY + 8f, 64f, 28f);
        CrystalUIHelpers.DrawRoundedRect(d2d, _cancelBtnRect.X, _cancelBtnRect.Y, _cancelBtnRect.Width, _cancelBtnRect.Height, 10f,
            royal ? CrystalUIHelpers.RoyalTokens.Pearl : new Color4(1f, 1f, 1f, 0.12f),
            pal.HairlineStroke, 0.75f);
        CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, "Esc", _cancelBtnRect.X, _cancelBtnRect.Y, _cancelBtnRect.Width, _cancelBtnRect.Height, 10.5f, royal ? CrystalUIHelpers.RoyalTokens.Charcoal : new Color4(1f, 1f, 1f, 0.9f), FontWeight.SemiBold, TextAlignment.Center, ParagraphAlignment.Center, false);
    }

    private static Rectangle NormalizeRect(Point a, Point b) => new(
        Math.Min(a.X, b.X),
        Math.Min(a.Y, b.Y),
        Math.Abs(b.X - a.X),
        Math.Abs(b.Y - a.Y));

    private static byte[] ExtractBgra(Bitmap bmp)
    {
        var bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte[] bytes = new byte[bmp.Width * bmp.Height * 4];
            Marshal.Copy(bd.Scan0, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            bmp.UnlockBits(bd);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ReleaseFrozenResources();
        base.Dispose(disposing);
    }
}
