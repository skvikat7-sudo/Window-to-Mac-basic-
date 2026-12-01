using System.Drawing;
using System.Numerics;
using System.Windows.Forms;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Power;
using ProjectCrystal.Native.Capture;
using ProjectCrystal.Rendering.Core;
using ProjectCrystal.Rendering.UI;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace ProjectCrystal.Shell.Surfaces;

public sealed class ShutdownVibeWindow : GlassWindowBase
{
    private readonly ShutdownVibeController _controller = new();
    private readonly Action<CrystalPowerAction> _onExecutePowerAction;

    private readonly List<(string Id, RectangleF Rect, Action OnClick)> _buttons = new();
    private RectangleF _primaryRect;
    private string _hoverId = "";
    private bool _holdingPrimary;
    private bool _holdTriggeredCountdown;

    private SpringFloat _dodgeX = new(0f);
    private SpringFloat _orbBounce = new(0f);
    private float _pulseTime;
    private float _pulseAccum;
    private bool _actionFired;

    protected override PanelMotionPreset MotionPreset => PanelMotionPreset.MacPopover;
    protected override bool ReleaseSurfaceWhenHidden => true;

    public ShutdownVibeWindow(
        GpuDeviceContext gpu,
        ConfigManager configMgr,
        IDesktopBackdropSource? backdrop,
        Action<CrystalPowerAction> onExecutePowerAction)
        : base(gpu, configMgr, backdrop, noActivate: false, topMost: true)
    {
        _onExecutePowerAction = onExecutePowerAction;
        SetBounds(0, 0, 476, 404);
        KeyPreview = true;

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                _holdingPrimary = false;
                _controller.CancelCountdown();
                HideAnimated(-14f);
            }
        };

        Deactivate += (_, __) =>
        {
            _holdingPrimary = false;
            if (_controller.Phase is not (ShutdownVibePhase.Countdown or ShutdownVibePhase.Executing))
                HideAnimated(-12f);
        };

        MouseDown += OnPanelMouseDown;
        MouseMove += OnPanelMouseMove;
        MouseUp += OnPanelMouseUp;
        MouseLeave += (_, __) => { _holdingPrimary = false; _hoverId = ""; MarkDirty(); };
    }

    public void ShowForDesktop(Rectangle monitorBounds, int openWindowCount)
    {
        if (Visible && PanelMotion.IsOpenOrOpening && _controller.Phase != ShutdownVibePhase.Executing)
        {
            HideAnimated(-12f);
            return;
        }

        int uptimeMinutes = (int)Math.Max(1, Environment.TickCount64 / 60000L);
        _controller.Reset(uptimeMinutes, openWindowCount, DateTime.Now.Hour);
        _dodgeX = new SpringFloat(0f);
        _orbBounce = new SpringFloat(0f) { Velocity = 260f, Target = 0f };
        _holdingPrimary = false;
        _holdTriggeredCountdown = false;
        _actionFired = false;

        int x = monitorBounds.X + (monitorBounds.Width - Width) / 2;
        int y = monitorBounds.Y + (monitorBounds.Height - Height) / 2 - 24;
        SetBounds(x, y, Width, Height);
        ShowAnimated(-16f);
        Activate();
    }

    protected override bool StepAnimations(float dtSeconds)
    {
        bool moving = false;
        bool instant = ShouldReduceMotion();
        float speed = Config.Glass.AnimationSpeed;

        _pulseTime += dtSeconds;
        _dodgeX.Target = _controller.DodgeTargetOffset * 44f;
        moving |= _dodgeX.Step(dtSeconds, 460f * speed, 22f, instant);
        moving |= _orbBounce.Step(dtSeconds, 380f * speed, 18f, instant);

        var prevPhase = _controller.Phase;
        float prevHold = _controller.HoldProgress01;
        var readyAction = _controller.Tick(dtSeconds, _holdingPrimary);
        if (prevPhase != ShutdownVibePhase.Countdown && _controller.Phase == ShutdownVibePhase.Countdown)
        {
            _holdTriggeredCountdown = true;
            _holdingPrimary = false;
            _orbBounce.Velocity = 340f;
        }

        if (_holdingPrimary || MathF.Abs(_controller.HoldProgress01 - prevHold) > 0.001f)
            moving = true;

        if (_controller.Phase == ShutdownVibePhase.Countdown)
            moving = true;

        if (readyAction.HasValue && !_actionFired)
        {
            _actionFired = true;
            var act = readyAction.Value;
            BeginInvoke(() =>
            {
                Hide();
                _onExecutePowerAction(act);
            });
            return false;
        }

        if (Visible && !instant)
        {
            _pulseAccum += dtSeconds;
            if (_pulseAccum >= 0.032f)
            {
                _pulseAccum = 0f;
                moving = true;
            }
        }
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
                CornerRadius = 26,
                SquirclePower = 3.2f,
                HoverGlow = IsMouseInside ? 0.16f : 0.06f,
                BevelScale = 1.08f
            },
            new GlassShapeItem
            {
                X = Width * 0.5f - 36f,
                Y = 28f - _orbBounce.Value * 0.06f,
                Width = 72,
                Height = 72,
                CornerRadius = 36,
                SquirclePower = 2.0f,
                HoverGlow = 0.25f + _controller.PanicLevel01 * 0.35f,
                BevelScale = 1.25f
            }
        };
    }

    protected override void DrawForeground2D(ID2D1DeviceContext d2d)
    {
        _buttons.Clear();
        var pal = CrystalUIHelpers.GetPalette(IsDarkModeActive(), Config.Appearance.AccentColorHex);

        // 1. Vibe Tag Pill
        string tag = _controller.MoodTag;
        float tagW = Math.Clamp(tag.Length * 6.8f + 24f, 120f, 270f);
        float tagX = (Width - tagW) * 0.5f;
        Color4 panicTint = LerpColor(pal.Accent, new Color4(1.0f, 0.28f, 0.42f, 1f), _controller.PanicLevel01);
        CrystalUIHelpers.DrawRoundedRect(d2d, tagX, 114f, tagW, 22f, 11f,
            new Color4(panicTint.R, panicTint.G, panicTint.B, 0.20f),
            new Color4(panicTint.R, panicTint.G, panicTint.B, 0.48f), 0.9f);
        CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, tag, tagX, 114f, tagW, 22f, 9.5f,
            pal.PrimaryText, FontWeight.Bold, TextAlignment.Center, ParagraphAlignment.Center, false);

        // 2. Animated Moody Energy Orb
        float orbCx = Width * 0.5f;
        float orbCy = 64f - _orbBounce.Value * 0.06f;
        float breath = 1f + 0.07f * MathF.Sin(_pulseTime * (2.6f + _controller.PanicLevel01 * 5.0f));
        Color4 orbInner = LerpColor(new Color4(0.38f, 0.85f, 1.0f, 0.92f), new Color4(1.0f, 0.26f, 0.42f, 0.96f), _controller.PanicLevel01);
        Color4 orbOuter = new(panicTint.R, panicTint.G, panicTint.B, 0f);
        CrystalUIHelpers.FillEllipseRadialGradient(d2d, orbCx, orbCy, 44f * breath, 44f * breath,
            new Color4(orbInner.R, orbInner.G, orbInner.B, 0.44f), orbOuter);
        CrystalUIHelpers.FillEllipseRadialGradient(d2d, orbCx, orbCy, 27f, 27f,
            orbInner,
            new Color4(panicTint.R * 0.62f, panicTint.G * 0.35f, panicTint.B * 0.65f, 0.96f), -5f, -6f);

        // Progress arc around Orb during Hold or 3..2..1 Countdown
        float ringPct = _controller.Phase == ShutdownVibePhase.Countdown
            ? _controller.CountdownRemainingSec / ShutdownVibeController.CountdownDurationSec
            : _controller.HoldProgress01;
        if (ringPct > 0.01f)
        {
            DrawRingProgress(d2d, orbCx, orbCy, 33f, ringPct, new Color4(1f, 0.95f, 0.65f, 0.98f));
        }

        if (_controller.Phase == ShutdownVibePhase.Countdown)
        {
            int sec = Math.Max(1, (int)MathF.Ceiling(_controller.CountdownRemainingSec));
            CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, sec.ToString(), orbCx - 20f, orbCy - 18f, 40f, 36f, 22f,
                new Color4(1f, 1f, 1f, 1f), FontWeight.Bold, TextAlignment.Center, ParagraphAlignment.Center, false);
        }
        else
        {
            CrystalUIHelpers.DrawPowerIcon(d2d, orbCx, orbCy, 24f, new Color4(1f, 1f, 1f, 0.98f));
        }

        // 3. Headline + Funny Subtitle
        CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, _controller.Headline, 26f, 144f, Width - 52f, 34f, 18.5f,
            pal.PrimaryText, FontWeight.Bold, TextAlignment.Center, ParagraphAlignment.Center);
        CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, _controller.Subtitle, 34f, 180f, Width - 68f, 44f, 12.2f,
            pal.SecondaryText, FontWeight.Normal, TextAlignment.Center, ParagraphAlignment.Near);

        // 4. Primary Action Row (Dodging button OR Countdown Cancel + Instant Commit)
        if (_controller.Phase == ShutdownVibePhase.Countdown)
        {
            _primaryRect = RectangleF.Empty;
            var cancelR = new RectangleF(32f, 240f, 262f, 48f);
            bool hovCancel = _hoverId == "cancel";
            CrystalUIHelpers.FillRoundedRectLinearGradient(d2d, cancelR.X, cancelR.Y, cancelR.Width, cancelR.Height, 15f,
                hovCancel ? new Color4(0.18f, 0.78f, 0.56f, 0.95f) : new Color4(0.14f, 0.68f, 0.50f, 0.88f),
                new Color4(0.08f, 0.48f, 0.38f, 0.90f));
            CrystalUIHelpers.DrawRoundedRectBevelBorder(d2d, cancelR.X, cancelR.Y, cancelR.Width, cancelR.Height, 15f,
                new Color4(1f, 1f, 1f, 0.55f), new Color4(1f, 1f, 1f, 0.14f), 1.0f);
            CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, "🪩 JK!! CANCEL! Keep Vibing", cancelR.X, cancelR.Y, cancelR.Width, cancelR.Height, 13f,
                new Color4(1f, 1f, 1f, 1f), FontWeight.Bold, TextAlignment.Center, ParagraphAlignment.Center, false);
            _buttons.Add(("cancel", cancelR, () => _controller.CancelCountdown()));

            var sendNowR = new RectangleF(304f, 240f, 140f, 48f);
            bool hovNow = _hoverId == "sendnow";
            CrystalUIHelpers.FillRoundedRectLinearGradient(d2d, sendNowR.X, sendNowR.Y, sendNowR.Width, sendNowR.Height, 15f,
                hovNow ? new Color4(1f, 0.36f, 0.46f, 0.98f) : new Color4(0.92f, 0.24f, 0.34f, 0.90f),
                new Color4(0.68f, 0.12f, 0.24f, 0.94f));
            CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, "⚡ Pull Now!", sendNowR.X, sendNowR.Y, sendNowR.Width, sendNowR.Height, 13f,
                new Color4(1f, 1f, 1f, 1f), FontWeight.Bold, TextAlignment.Center, ParagraphAlignment.Center, false);
            _buttons.Add(("sendnow", sendNowR, () =>
            {
                if (_actionFired) return;
                _actionFired = true;
                Hide();
                _onExecutePowerAction(_controller.PendingAction);
            }));
        }
        else
        {
            float btnW = 310f;
            float bx = (Width - btnW) * 0.5f + _dodgeX.Value;
            _primaryRect = new RectangleF(bx, 236f, btnW, 48f);
            bool hovPri = _hoverId == "primary";

            Color4 topC = LerpColor(new Color4(0.95f, 0.32f, 0.40f, 0.92f), new Color4(0.98f, 0.58f, 0.18f, 0.96f),
                _controller.Phase == ShutdownVibePhase.Dodging1 ? 0.85f : 0f);
            if (_controller.Phase == ShutdownVibePhase.Dodging2)
                topC = new Color4(0.92f, 0.22f, 0.56f, 0.96f);
            if (hovPri)
                topC = new Color4(MathF.Min(1f, topC.R + 0.08f), MathF.Min(1f, topC.G + 0.08f), MathF.Min(1f, topC.B + 0.08f), 1f);

            Color4 botC = new Color4(topC.R * 0.65f, topC.G * 0.55f, topC.B * 0.65f, 0.96f);
            CrystalUIHelpers.FillRoundedRectLinearGradient(d2d, _primaryRect.X, _primaryRect.Y, _primaryRect.Width, _primaryRect.Height, 15f, topC, botC);

            if (_controller.HoldProgress01 > 0.02f)
            {
                float fillW = (_primaryRect.Width - 4f) * _controller.HoldProgress01;
                CrystalUIHelpers.DrawRoundedRect(d2d, _primaryRect.X + 2f, _primaryRect.Y + 2f, fillW, _primaryRect.Height - 4f, 13f,
                    new Color4(1f, 1f, 1f, 0.32f));
            }

            CrystalUIHelpers.DrawRoundedRectBevelBorder(d2d, _primaryRect.X, _primaryRect.Y, _primaryRect.Width, _primaryRect.Height, 15f,
                new Color4(1f, 1f, 1f, 0.55f), new Color4(1f, 1f, 1f, 0.14f), 1.0f);
            CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, _controller.PrimaryButtonText,
                _primaryRect.X + 10f, _primaryRect.Y, _primaryRect.Width - 20f, _primaryRect.Height, 13.5f,
                new Color4(1f, 1f, 1f, 1f), FontWeight.Bold, TextAlignment.Center, ParagraphAlignment.Center, false);

            CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, "Tip: Click 3× to play along, or press & hold 0.7s to force it",
                26f, 289f, Width - 52f, 18f, 10f, pal.SubtleText, FontWeight.Medium, TextAlignment.Center);
        }

        // 5. Instant Vibe Alternatives Row (Sleep / Reboot / Safe Exit Crystal / Nah Stay)
        var quickItems = new (string Id, string Label, Action Act)[]
        {
            ("sleep", "😴 Sleep", () => _controller.StartCountdown(CrystalPowerAction.Sleep)),
            ("restart", "🔄 Reboot", () => _controller.StartCountdown(CrystalPowerAction.Restart)),
            ("exit", "🪟 Exit Crystal", () =>
            {
                if (_actionFired) return;
                _actionFired = true;
                Hide();
                _onExecutePowerAction(CrystalPowerAction.ExitCrystalOnly);
            }),
            ("stay", "✕ Nah Stay", () =>
            {
                _controller.CancelCountdown();
                HideAnimated(-12f);
            })
        };

        float qx = 24f;
        float gap = 8f;
        float qw = (Width - 48f - gap * 3f) / 4f;
        for (int i = 0; i < quickItems.Length; i++)
        {
            var r = new RectangleF(qx + i * (qw + gap), 322f, qw, 50f);
            bool hov = _hoverId == quickItems[i].Id;
            CrystalUIHelpers.DrawRoundedRect(d2d, r.X, r.Y, r.Width, r.Height, 13f,
                hov ? pal.ControlHover : pal.ControlSurface,
                hov ? new Color4(1f, 1f, 1f, 0.36f) : pal.HairlineStroke, 0.9f);
            CrystalUIHelpers.DrawTextCrisp(d2d, Gpu.DWriteFactory, quickItems[i].Label,
                r.X + 4f, r.Y, r.Width - 8f, r.Height, 11.2f,
                pal.PrimaryText, FontWeight.SemiBold, TextAlignment.Center, ParagraphAlignment.Center, false);
            _buttons.Add((quickItems[i].Id, r, quickItems[i].Act));
        }
    }

    private void OnPanelMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (_primaryRect != RectangleF.Empty && _primaryRect.Contains(e.X, e.Y))
        {
            _holdingPrimary = true;
            _holdTriggeredCountdown = false;
            MarkDirty();
        }
    }

    private void OnPanelMouseMove(object? sender, MouseEventArgs e)
    {
        string hit = "";
        if (_primaryRect != RectangleF.Empty && _primaryRect.Contains(e.X, e.Y))
            hit = "primary";
        else
        {
            foreach (var b in _buttons)
            {
                if (b.Rect.Contains(e.X, e.Y)) { hit = b.Id; break; }
            }
        }
        if (hit != _hoverId)
        {
            _hoverId = hit;
            MarkDirty();
        }
    }

    private void OnPanelMouseUp(object? sender, MouseEventArgs e)
    {
        if (_holdingPrimary)
        {
            _holdingPrimary = false;
            if (!_holdTriggeredCountdown && _primaryRect != RectangleF.Empty && _primaryRect.Contains(e.X, e.Y))
            {
                bool execNow = _controller.OnPrimaryClicked();
                _orbBounce.Velocity = 340f;
                if (execNow && !_actionFired)
                {
                    _actionFired = true;
                    Hide();
                    _onExecutePowerAction(_controller.PendingAction);
                    return;
                }
            }
            _holdTriggeredCountdown = false;
            MarkDirty();
            return;
        }

        foreach (var b in _buttons)
        {
            if (b.Rect.Contains(e.X, e.Y))
            {
                b.OnClick();
                MarkDirty();
                break;
            }
        }
    }

    private static void DrawRingProgress(ID2D1DeviceContext d2d, float cx, float cy, float r, float pct, Color4 col)
    {
        int segs = 40;
        int lit = (int)MathF.Round(segs * Math.Clamp(pct, 0f, 1f));
        using var brush = d2d.CreateSolidColorBrush(col);
        using var cap = d2d.Factory.CreateStrokeStyle(new StrokeStyleProperties { StartCap = CapStyle.Round, EndCap = CapStyle.Round });
        float baseAng = -MathF.PI * 0.5f;
        for (int i = 0; i < lit; i++)
        {
            float a0 = baseAng + (2f * MathF.PI * i) / segs;
            float a1 = baseAng + (2f * MathF.PI * (i + 1)) / segs;
            d2d.DrawLine(
                new Vector2(cx + MathF.Cos(a0) * r, cy + MathF.Sin(a0) * r),
                new Vector2(cx + MathF.Cos(a1) * r, cy + MathF.Sin(a1) * r),
                brush, 2.8f, cap);
        }
    }

    private static Color4 LerpColor(Color4 a, Color4 b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new Color4(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t);
    }
}
