using System.Drawing;
using System.Windows.Forms;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Models;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Native.Interop;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Rendering.UI;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace ProjectCrystal.Shell.Surfaces;

public enum HudGlyph
{
    Volume,
    Muted,
    Brightness,
    ThemeDark,
    ThemeLight,
    Dnd,
    Clipboard,
    Screenshot,
    FocusTimer,
    HotCorner,
    Notification,
    ColorSwatch,
    Pin,
    Awake,
    Wallpaper,
    Split,
    AppSwitch
}

/// <summary>
/// Unified Liquid Glass floating OSD HUD & Live Notification Banner window.
/// Renders non-intrusive system HUD pills (volume, brightness, screenshot, clipboard, focus alerts)
/// and clickable top-right Notification Banners when ShowLiveBanners is enabled.
/// </summary>
public sealed class CrystalHudWindow : GlassWindowBase
{
    private readonly Action _onOpenNotifications;
    private readonly Action? _onOpenOutputFolder;

    private HudGlyph _glyph = HudGlyph.Volume;
    private string _category = "SYSTEM";
    private string _title = "";
    private string _subtitle = "";
    private float? _progress01;
    private SpringFloat _progressSpring = new(0f);
    private DateTime _expiresUtc = DateTime.MinValue;
    private bool _isInteractiveBanner;
    private bool _hasCaptureFolderAction;
    private RectangleF _closeRect;
    private Color4? _customAccent;
    private float _hoverPulse;

    protected override PanelMotionPreset MotionPreset => PanelMotionPreset.MacPopover;
    protected override bool ReleaseSurfaceWhenHidden => true;

    public CrystalHudWindow(
        GpuDeviceContext gpu,
        ConfigManager configMgr,
        IDesktopBackdropSource? backdrop,
        Action onOpenNotifications,
        Action? onOpenOutputFolder = null)
        : base(gpu, configMgr, backdrop, noActivate: true, topMost: true)
    {
        _onOpenNotifications = onOpenNotifications;
        _onOpenOutputFolder = onOpenOutputFolder;
        SetBounds(0, 0, 340, 76);

        MouseClick += (_, e) =>
        {
            if (!_isInteractiveBanner) return;
            if (_closeRect.Contains(e.X, e.Y))
            {
                _expiresUtc = DateTime.MinValue;
                HideAnimated(-10f);
                return;
            }
            if (_hasCaptureFolderAction)
            {
                HideAnimated(-10f);
                _onOpenOutputFolder?.Invoke();
            }
            else
            {
                HideAnimated(-10f);
                _onOpenNotifications();
            }
        };
    }

    public void ShowSystemOsd(
        string category,
        string title,
        string subtitle,
        float? progress01,
        HudGlyph glyph,
        int durationMs = 1750,
        bool clickableFolder = false,
        Color4? customAccent = null)
    {
        _glyph = glyph;
        _category = category.ToUpperInvariant();
        _title = title;
        _subtitle = subtitle;
        _progress01 = progress01;
        _customAccent = customAccent;
        _isInteractiveBanner = clickableFolder;
        _hasCaptureFolderAction = clickableFolder;
        _expiresUtc = DateTime.UtcNow.AddMilliseconds(Math.Clamp(durationMs, 900, 6000));

        if (progress01.HasValue)
        {
            float clamped = Math.Clamp(progress01.Value, 0f, 1f);
            if (!Visible) _progressSpring.Value = clamped;
            _progressSpring.Target = clamped;
        }

        var scr = Screen.FromPoint(Cursor.Position).Bounds;
        int w = clickableFolder ? 364 : 308;
        int h = progress01.HasValue ? 74 : 66;
        int x = scr.X + (scr.Width - w) / 2;
        int y = scr.Y + Config.MenuBar.Height + 18;
        PresentAt(x, y, w, h);
    }

    public void ShowNotificationBanner(NotificationItem item)
    {
        _glyph = HudGlyph.Notification;
        _category = string.IsNullOrWhiteSpace(item.AppName) ? "NOTIFICATION" : item.AppName.ToUpperInvariant();
        _title = string.IsNullOrWhiteSpace(item.Title) ? "New Notification" : item.Title;
        _subtitle = string.IsNullOrWhiteSpace(item.Body) ? "Click to view in Notification Center" : item.Body;
        _progress01 = null;
        _customAccent = null;
        _isInteractiveBanner = true;
        _hasCaptureFolderAction = false;
        _expiresUtc = DateTime.UtcNow.AddMilliseconds(4300);

        var scr = Screen.FromPoint(Cursor.Position).Bounds;
        int w = 368;
        int h = 84;
        int x = scr.Right - w - 16;
        int y = scr.Y + Config.MenuBar.Height + 14;
        PresentAt(x, y, w, h);
    }

    private void PresentAt(int x, int y, int w, int h)
    {
        SetBounds(x, y, w, h);
        if (!Visible || PanelMotion.IsClosing)
            ShowAnimated(-12f);
        else
            MarkDirty();

        if (IsHandleCreated)
        {
            Win32Interop.SetWindowPos(Handle, Win32Interop.HWND_TOPMOST, x, y, w, h,
                Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);
        }
    }

    protected override bool HitTestTransparent(Point localPoint) => !_isInteractiveBanner;

    protected override bool StepAnimations(float dtSeconds)
    {
        bool moving = false;
        bool instant = ShouldReduceMotion();

        if (_progress01.HasValue)
        {
            _progressSpring.Target = Math.Clamp(_progress01.Value, 0f, 1f);
            moving |= _progressSpring.Step(dtSeconds, 560f, 34f, instant);
        }

        if (_isInteractiveBanner && IsMouseInside)
            _expiresUtc = DateTime.UtcNow.AddMilliseconds(900);

        if (Visible && _expiresUtc != DateTime.MinValue && DateTime.UtcNow >= _expiresUtc && !PanelMotion.IsClosing)
        {
            _expiresUtc = DateTime.MinValue;
            HideAnimated(-10f);
            return true;
        }

        _hoverPulse += dtSeconds;
        return moving;
    }

    protected override IReadOnlyList<GlassShapeItem> BuildGlassShapes()
    {
        return new[]
        {
            new GlassShapeItem
            {
                X = 4,
                Y = 4,
                Width = Width - 8,
                Height = Height - 8,
                CornerRadius = Math.Min(20f, (Height - 8) * 0.44f),
                SquirclePower = 3.2f,
                HoverGlow = IsMouseInside ? 0.22f : 0.10f,
                BevelScale = 1.05f
            }
        };
    }

    protected override void DrawForeground2D(ID2D1DeviceContext d2d)
    {
        var pal = CrystalUIHelpers.GetPalette(IsDarkModeActive(), Config.Appearance.AccentColorHex);
        var hudAccent = _customAccent ?? pal.Accent;

        float orbCx = 36f;
        float orbCy = Height * 0.5f;
        CrystalUIHelpers.FillEllipseRadialGradient(d2d, orbCx, orbCy, 22f, 22f,
            new Color4(hudAccent.R, hudAccent.G, hudAccent.B, 0.28f),
            new Color4(hudAccent.R, hudAccent.G, hudAccent.B, 0f));
        CrystalUIHelpers.DrawGlassOrbButton(d2d, orbCx, orbCy, 16f, hudAccent, true, IsMouseInside);
        DrawHudGlyph(d2d, orbCx, orbCy, 16f, _glyph, _progressSpring.Value, pal);

        float textX = 64f;
        float textW = Width - textX - (_isInteractiveBanner ? 34f : 18f);
        CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, _category, textX, 11f, textW, 13f, 8.8f, hudAccent, FontWeight.Bold);
        CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, _title, textX, 24f, textW, 19f, 13f, pal.PrimaryText, FontWeight.SemiBold);

        if (_progress01.HasValue)
        {
            float barY = Height - 20f;
            float barW = Width - textX - 20f;
            CrystalUIHelpers.DrawRoundedRect(d2d, textX, barY, barW, 5.5f, 2.75f, pal.ControlTrack);
            CrystalUIHelpers.FillRoundedRectLinearGradient(d2d, textX, barY, Math.Max(6f, barW * _progressSpring.Value), 5.5f, 2.75f,
                new Color4(Math.Min(1f, hudAccent.R + 0.18f), Math.Min(1f, hudAccent.G + 0.18f), Math.Min(1f, hudAccent.B + 0.18f), 1f),
                hudAccent, vertical: false);
            if (!string.IsNullOrEmpty(_subtitle))
                CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, _subtitle, Width - 74f, 11f, 54f, 16f, 10.5f, pal.SecondaryText, FontWeight.Bold, TextAlignment.Trailing);
        }
        else if (!string.IsNullOrEmpty(_subtitle))
        {
            CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, _subtitle, textX, 44f, textW, Height - 52f, 10.8f, pal.SecondaryText, FontWeight.Regular, TextAlignment.Leading, ParagraphAlignment.Near, true, true);
        }

        if (_isInteractiveBanner)
        {
            _closeRect = new RectangleF(Width - 28f, 11f, 18f, 18f);
            CrystalUIHelpers.DrawCloseXIcon(d2d, _closeRect.X + 9f, _closeRect.Y + 9f, 10f, pal.SecondaryText);
        }
        else
        {
            _closeRect = RectangleF.Empty;
        }
    }

    private static void DrawHudGlyph(ID2D1DeviceContext d2d, float cx, float cy, float size, HudGlyph glyph, float level, UiPalette pal)
    {
        var white = new Color4(1f, 1f, 1f, 0.98f);
        switch (glyph)
        {
            case HudGlyph.Volume:
                CrystalUIHelpers.DrawVolumeIcon(d2d, cx, cy, size, white, Math.Max(0.15f, level), false);
                break;
            case HudGlyph.Muted:
                CrystalUIHelpers.DrawVolumeIcon(d2d, cx, cy, size, new Color4(1f, 0.72f, 0.72f, 1f), 0f, true);
                break;
            case HudGlyph.Brightness:
            case HudGlyph.ThemeLight:
                CrystalUIHelpers.DrawSunIcon(d2d, cx, cy, size, white);
                break;
            case HudGlyph.ThemeDark:
                CrystalUIHelpers.DrawMoonIcon(d2d, cx, cy, size, white);
                break;
            case HudGlyph.Dnd:
            case HudGlyph.Notification:
            case HudGlyph.FocusTimer:
                CrystalUIHelpers.DrawBellIcon(d2d, cx, cy, size, white);
                break;
            case HudGlyph.Clipboard:
                CrystalUIHelpers.DrawClipboardIcon(d2d, cx, cy, size, white);
                break;
            case HudGlyph.Screenshot:
                CrystalUIHelpers.DrawCameraIcon(d2d, cx, cy, size, white);
                break;
            case HudGlyph.HotCorner:
                CrystalUIHelpers.DrawExposeGridIcon(d2d, cx, cy, size, white);
                break;
            case HudGlyph.ColorSwatch:
                CrystalUIHelpers.DrawEyedropperIcon(d2d, cx, cy, size, white);
                break;
            case HudGlyph.Pin:
                CrystalUIHelpers.DrawPinIcon(d2d, cx, cy, size, white);
                break;
            case HudGlyph.Awake:
                CrystalUIHelpers.DrawCoffeeAwakeIcon(d2d, cx, cy, size, white, true);
                break;
            case HudGlyph.Wallpaper:
                CrystalUIHelpers.DrawWallpaperIcon(d2d, cx, cy, size, white);
                break;
            case HudGlyph.Split:
                CrystalUIHelpers.DrawSnapTileGlyph(d2d, cx, cy, size, white, 0);
                break;
            case HudGlyph.AppSwitch:
                CrystalUIHelpers.DrawLayersSwitchIcon(d2d, cx, cy, size, white);
                break;
        }
    }
}
