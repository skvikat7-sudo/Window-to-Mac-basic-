using System.Drawing;
using System.Windows.Forms;
using ProjectCrystal.Core.Colors;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Native.Interop;
using ProjectCrystal.Native.System;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Rendering.UI;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace ProjectCrystal.Shell.Surfaces;

/// <summary>
/// Screen Color Eyedropper & 11x11 Pixel Magnifier Loupe (Ctrl+Alt+P).
/// Samples crisp pixel RGB/HEX/HSL values from a frozen screen capture and copies or applies accents.
/// </summary>
public sealed class ColorPickerOverlayWindow : GlassWindowBase
{
    private readonly ClipboardMonitorService _clipboardSvc;
    private readonly Action<ColorSample, string> _onColorPicked;

    private Bitmap? _frozenBmp;
    private byte[]? _frozenBgra;
    private Rectangle _monitorBounds;
    private Point _localCursor;
    private ColorCopyFormat _format = ColorCopyFormat.Hex;
    private Action<ColorSample>? _customCallback;
    private ColorSample _currentSample = ColorMath.FromRgb(76, 194, 255);

    protected override PanelMotionPreset MotionPreset => PanelMotionPreset.MacPopover;
    protected override bool ReleaseSurfaceWhenHidden => true;

    public ColorPickerOverlayWindow(
        GpuDeviceContext gpu,
        ConfigManager configMgr,
        ClipboardMonitorService clipboardSvc,
        Action<ColorSample, string> onColorPicked)
        : base(gpu, configMgr, null, noActivate: false, topMost: true)
    {
        _clipboardSvc = clipboardSvc;
        _onColorPicked = onColorPicked;

        KeyPreview = true;
        Cursor = Cursors.Cross;

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                DismissPicker();
            }
            else if (e.KeyCode == Keys.Space)
            {
                _format = (ColorCopyFormat)(((int)_format + 1) % 3);
                MarkDirty();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                CommitPick();
            }
        };

        MouseMove += (_, e) =>
        {
            _localCursor = e.Location;
            UpdateSampleAt(e.Location);
            MarkDirty();
        };

        MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
            {
                _format = (ColorCopyFormat)(((int)_format + 1) % 3);
                MarkDirty();
            }
            else if (e.Button == MouseButtons.Left)
            {
                _localCursor = e.Location;
                UpdateSampleAt(e.Location);
                CommitPick();
            }
        };
    }

    public void BeginPick(Rectangle monitorBounds, Action<ColorSample>? customApplyCallback = null)
    {
        _customCallback = customApplyCallback;
        _monitorBounds = monitorBounds;

        _frozenBmp?.Dispose();
        _frozenBmp = ScreenCaptureService.CaptureBitmap(monitorBounds);
        _frozenBgra = BitmapToPremulBgra(_frozenBmp);

        var cur = Cursor.Position;
        _localCursor = new Point(
            Math.Clamp(cur.X - monitorBounds.X, 0, Math.Max(0, monitorBounds.Width - 1)),
            Math.Clamp(cur.Y - monitorBounds.Y, 0, Math.Max(0, monitorBounds.Height - 1)));
        UpdateSampleAt(_localCursor);

        SetBounds(monitorBounds.X, monitorBounds.Y, monitorBounds.Width, monitorBounds.Height);
        ShowAnimated(0f);
        if (IsHandleCreated)
        {
            Win32Interop.SetWindowPos(Handle, Win32Interop.HWND_TOPMOST,
                monitorBounds.X, monitorBounds.Y, monitorBounds.Width, monitorBounds.Height,
                Win32Interop.SWP_SHOWWINDOW);
        }
        Activate();
    }

    private void UpdateSampleAt(Point pt)
    {
        if (_frozenBmp == null) return;
        int sx = Math.Clamp(pt.X, 0, _frozenBmp.Width - 1);
        int sy = Math.Clamp(pt.Y, 0, _frozenBmp.Height - 1);
        global::System.Drawing.Color px = _frozenBmp.GetPixel(sx, sy);
        _currentSample = ColorMath.FromRgb(px.R, px.G, px.B);
    }

    private void CommitPick()
    {
        var sample = _currentSample;
        var cb = _customCallback;
        string formatted = ColorMath.Format(sample, _format);
        DismissPicker();

        if (cb != null)
        {
            cb(sample);
            return;
        }

        _clipboardSvc.CopyTextToClipboard(formatted, promoteInHistory: true);
        _onColorPicked(sample, formatted);
    }

    private void DismissPicker()
    {
        _customCallback = null;
        _frozenBgra = null;
        _frozenBmp?.Dispose();
        _frozenBmp = null;
        if (Visible && !PanelMotion.IsClosing)
            HideAnimated(0f);
    }

    private (float CardX, float CardY) GetLoupePosition()
    {
        const float cw = 216f;
        const float ch = 198f;
        float x = _localCursor.X + 26f;
        float y = _localCursor.Y + 26f;
        if (x + cw > Width - 16f) x = _localCursor.X - cw - 22f;
        if (y + ch > Height - 16f) y = _localCursor.Y - ch - 22f;
        return (Math.Max(12f, x), Math.Max(12f, y));
    }

    protected override IReadOnlyList<GlassShapeItem> BuildGlassShapes()
    {
        var (cx, cy) = GetLoupePosition();
        return new[]
        {
            new GlassShapeItem { X = cx, Y = cy, Width = 216f, Height = 198f, CornerRadius = 20f, SquirclePower = 3.2f, HoverGlow = 0.24f, BevelScale = 1.15f }
        };
    }

    protected override void DrawForeground2D(ID2D1DeviceContext d2d)
    {
        if (_frozenBgra != null && _frozenBmp != null)
        {
            using var bgBmp = CrystalUIHelpers.CreateBitmapFromBgra(d2d, _frozenBmp.Width, _frozenBmp.Height, _frozenBgra);
            if (bgBmp != null)
                CrystalUIHelpers.DrawBitmapRect(d2d, bgBmp, 0f, 0f, Width, Height, 1f, false);
        }

        // Subtle crosshair reticle over frozen desktop
        using (var crossB = d2d.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.72f)))
        {
            d2d.DrawEllipse(new Ellipse(new System.Numerics.Vector2(_localCursor.X, _localCursor.Y), 10f, 10f), crossB, 1.3f);
            d2d.DrawLine(new System.Numerics.Vector2(_localCursor.X - 16f, _localCursor.Y), new System.Numerics.Vector2(_localCursor.X - 4f, _localCursor.Y), crossB, 1.1f);
            d2d.DrawLine(new System.Numerics.Vector2(_localCursor.X + 4f, _localCursor.Y), new System.Numerics.Vector2(_localCursor.X + 16f, _localCursor.Y), crossB, 1.1f);
            d2d.DrawLine(new System.Numerics.Vector2(_localCursor.X, _localCursor.Y - 16f), new System.Numerics.Vector2(_localCursor.X, _localCursor.Y - 4f), crossB, 1.1f);
            d2d.DrawLine(new System.Numerics.Vector2(_localCursor.X, _localCursor.Y + 4f), new System.Numerics.Vector2(_localCursor.X, _localCursor.Y + 16f), crossB, 1.1f);
        }

        var (cardX, cardY) = GetLoupePosition();
        RenderLoupeCard(
            d2d, Gpu.DWriteFactory, cardX, cardY, 216f, 198f,
            IsDarkModeActive(), Config, _currentSample, _format,
            (dx, dy) => SamplePixelForGrid(dx, dy));
    }

    private Color4 SamplePixelForGrid(int dx, int dy)
    {
        if (_frozenBmp == null) return new Color4(0.18f, 0.35f, 0.65f, 1f);
        int x = Math.Clamp(_localCursor.X + dx, 0, _frozenBmp.Width - 1);
        int y = Math.Clamp(_localCursor.Y + dy, 0, _frozenBmp.Height - 1);
        global::System.Drawing.Color p = _frozenBmp.GetPixel(x, y);
        return new Color4(p.R / 255f, p.G / 255f, p.B / 255f, 1f);
    }

    public static void RenderLoupeCard(
        ID2D1DeviceContext d2d,
        IDWriteFactory dw,
        float cardX, float cardY, float cardW, float cardH,
        bool isDark,
        CrystalConfig cfg,
        ColorSample centerSample,
        ColorCopyFormat format,
        Func<int, int, Color4> pixelLookup)
    {
        var pal = CrystalUIHelpers.GetPalette(cfg, isDark);
        bool royal = CrystalUIHelpers.IsRoyalPalette(pal);

        CrystalUIHelpers.FillRoundedRectLinearGradient(d2d, cardX, cardY, cardW, cardH, 20f,
            royal ? new Color4(0.988f, 0.982f, 0.972f, 0.94f)
                  : (isDark ? new Color4(0.06f, 0.09f, 0.14f, 0.88f) : new Color4(0.95f, 0.97f, 1f, 0.90f)),
            royal ? new Color4(0.929f, 0.906f, 0.862f, 0.95f)
                  : (isDark ? new Color4(0.04f, 0.06f, 0.10f, 0.92f) : new Color4(0.88f, 0.92f, 0.98f, 0.94f)));
        CrystalUIHelpers.DrawRoundedRectBevelBorder(d2d, cardX, cardY, cardW, cardH, 20f,
            new Color4(1f, 1f, 1f, royal ? 0.94f : 0.55f), pal.HairlineStroke, 1.1f);

        // 11x11 Zoomed Pixel Grid (cells 10x10 = 110x110)
        const int half = 5;
        const float cell = 9.5f;
        float gridSize = (half * 2 + 1) * cell;
        float gx = cardX + 14f;
        float gy = cardY + 14f;

        CrystalUIHelpers.DrawRoundedRect(d2d, gx - 1f, gy - 1f, gridSize + 2f, gridSize + 2f, 10f, new Color4(0f, 0f, 0f, 0.35f), pal.HairlineStroke, 0.8f);
        for (int dy = -half; dy <= half; dy++)
        {
            for (int dx = -half; dx <= half; dx++)
            {
                Color4 c = pixelLookup(dx, dy);
                float cx = gx + (dx + half) * cell;
                float cy = gy + (dy + half) * cell;
                using var sb = d2d.CreateSolidColorBrush(c);
                d2d.FillRectangle(new Vortice.RawRectF(cx, cy, cx + cell - 0.5f, cy + cell - 0.5f), sb);
            }
        }

        // Bright center reticle pixel
        float rx = gx + half * cell;
        float ry = gy + half * cell;
        CrystalUIHelpers.DrawRoundedRect(d2d, rx - 0.5f, ry - 0.5f, cell + 0.5f, cell + 0.5f, 1.5f, default, new Color4(1f, 1f, 1f, 0.98f), 1.6f);

        // Live color swatch + format badge on right column
        float infoX = gx + gridSize + 12f;
        float infoW = cardX + cardW - infoX - 12f;
        var swatchColor = new Color4(centerSample.R / 255f, centerSample.G / 255f, centerSample.B / 255f, 1f);
        CrystalUIHelpers.DrawRoundedRect(d2d, infoX, gy, infoW, 38f, 10f, swatchColor, new Color4(1f, 1f, 1f, 0.55f), 1.1f);

        CrystalUIHelpers.DrawTextCrisp(d2d, dw, centerSample.Hex, infoX, gy + 44f, infoW, 20f, 12.8f, pal.PrimaryText, FontWeight.Bold);
        CrystalUIHelpers.DrawRoundedRect(d2d, infoX, gy + 68f, infoW, 22f, 8f, pal.AccentSoft, pal.Accent, 0.7f);
        CrystalUIHelpers.DrawTextCrisp(d2d, dw, $"COPY: {format.ToString().ToUpperInvariant()}", infoX, gy + 68f, infoW, 22f, 9f, pal.Accent, FontWeight.Bold, TextAlignment.Center, ParagraphAlignment.Center, false);

        // Bottom detailed RGB / HSL strip + hint
        CrystalUIHelpers.DrawTextCrisp(d2d, dw, $"{centerSample.RgbText}  •  {centerSample.HslText}", cardX + 12f, cardY + 132f, cardW - 24f, 22f, 10f, pal.SecondaryText, FontWeight.SemiBold, TextAlignment.Center);
        CrystalUIHelpers.DrawTextCrisp(d2d, dw, "Click: Copy  •  Space: Format  •  Esc: Cancel", cardX + 10f, cardY + 162f, cardW - 20f, 20f, 9.2f, pal.SubtleText, FontWeight.SemiBold, TextAlignment.Center);
    }

    private static byte[] BitmapToPremulBgra(Bitmap bmp)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var bd = bmp.LockBits(rect, global::System.Drawing.Imaging.ImageLockMode.ReadOnly, global::System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            byte[] buf = new byte[Math.Abs(bd.Stride) * bmp.Height];
            global::System.Runtime.InteropServices.Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
            return buf;
        }
        finally
        {
            bmp.UnlockBits(bd);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _frozenBmp?.Dispose();
            _frozenBmp = null;
            _frozenBgra = null;
        }
        base.Dispose(disposing);
    }
}
