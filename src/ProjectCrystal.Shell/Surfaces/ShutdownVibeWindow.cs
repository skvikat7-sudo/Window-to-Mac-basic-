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

/// <summary>
/// Project Crystal Royal Edition Power Panel (Figure 2 layout & cancelable confirmation).
/// Four static tiles (Sleep, Restart, Shut Down, Exit Crystal) with overlapping 3-crystal crown emblem.
/// </summary>
public sealed class ShutdownVibeWindow : GlassWindowBase
{
    public const int PanelWindowWidth = 716;
    public const int PanelWindowHeight = 382;
    private const float CrownHeadroom = 46f;
    private const float PanelInsetX = 12f;
    private const float PanelBottomMargin = 12f;

    private static readonly CrystalPowerAction[] TileActions =
    {
        CrystalPowerAction.Sleep,
        CrystalPowerAction.Restart,
        CrystalPowerAction.Shutdown,
        CrystalPowerAction.ExitCrystalOnly
    };

    private static readonly string[] TileLabels =
    {
        "Sleep",
        "Restart",
        "Shut Down",
        "Exit Crystal"
    };

    private readonly ShutdownVibeController _controller = new();
    private readonly Action<CrystalPowerAction> _execute;
    private readonly List<(RectangleF Rect, Action Click)> _buttons = new();
    private int _hover = -1;
    private int _pressed = -1;
    private int _focusedIndex = -1; // Never default focus onto Shut Down
    private int _confirmFocusedIndex = 0; // Default to Cancel (0) during Confirming
    private bool _fired;

    protected override PanelMotionPreset MotionPreset => PanelMotionPreset.MacPopover;
    protected override bool ReleaseSurfaceWhenHidden => true;

    public ShutdownVibePhase CurrentPhase => _controller.Phase;
    public CrystalPowerAction PendingAction => _controller.PendingAction;
    public int FocusedTileIndex => _focusedIndex;
    public int ConfirmFocusedIndex => _confirmFocusedIndex;

    public IReadOnlyList<GlassShapeItem> GetVerificationShapes() => BuildGlassShapes();
    public void RenderVerificationContent(ID2D1DeviceContext d2d) => DrawForeground2D(d2d);
    public void ResetForVerification()
    {
        _controller.Reset(42, 3, 14);
        _fired = false;
        _hover = -1;
        _pressed = -1;
        _focusedIndex = -1;
        _confirmFocusedIndex = 0;
    }

    public ShutdownVibeWindow(
        GpuDeviceContext gpu,
        ConfigManager configMgr,
        IDesktopBackdropSource? backdrop,
        Action<CrystalPowerAction> onExecutePowerAction)
        : base(gpu, configMgr, backdrop, noActivate: false, topMost: true)
    {
        _execute = onExecutePowerAction ?? throw new ArgumentNullException(nameof(onExecutePowerAction));
        SetBounds(0, 0, PanelWindowWidth, PanelWindowHeight);
        KeyPreview = true;
        KeyDown += (_, e) => HandleKeyDown(e.KeyCode);
        Deactivate += (_, _) => CancelAndHide();
        MouseMove += (_, e) =>
        {
            int hit = Hit(e.Location);
            if (hit != _hover) { _hover = hit; MarkDirty(); }
        };
        MouseLeave += (_, _) =>
        {
            _hover = -1;
            _pressed = -1;
            MarkDirty();
        };
        MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            var card = GetPanelRect();
            if (!card.Contains(e.Location.X, e.Location.Y))
            {
                CancelAndHide();
                return;
            }
            _pressed = Hit(e.Location);
            MarkDirty();
        };
        MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            int hit = Hit(e.Location);
            int pressed = _pressed;
            _pressed = -1;
            if (hit >= 0 && hit == pressed && hit < _buttons.Count)
            {
                _buttons[hit].Click();
                MarkDirty();
            }
            else
            {
                MarkDirty();
            }
        };
    }

    public RectangleF GetPanelRect() => new(
        PanelInsetX,
        CrownHeadroom,
        Math.Max(200f, Width - PanelInsetX * 2f),
        Math.Max(180f, Height - CrownHeadroom - PanelBottomMargin));

    public void ShowForDesktop(Rectangle monitorBounds, int openWindowCount)
    {
        if (Visible && PanelMotion.IsOpenOrOpening)
        {
            CancelAndHide();
            return;
        }

        _controller.Reset((int)Math.Max(1, Environment.TickCount64 / 60000L), openWindowCount, DateTime.Now.Hour);
        _fired = false;
        _hover = -1;
        _pressed = -1;
        _focusedIndex = -1;
        _confirmFocusedIndex = 0;

        int w = Math.Min(PanelWindowWidth, Math.Max(360, monitorBounds.Width - 28));
        int h = Math.Min(PanelWindowHeight, Math.Max(310, monitorBounds.Height - 28));
        SetBounds(monitorBounds.X + (monitorBounds.Width - w) / 2, monitorBounds.Y + (monitorBounds.Height - h) / 2, w, h);
        ShowAnimated(-14f);
        Activate();
    }

    public void SelectTileForTest(int index)
    {
        if (index >= 0 && index < TileActions.Length)
        {
            _controller.StartCountdown(TileActions[index]);
            _confirmFocusedIndex = 0;
            MarkDirty();
        }
    }

    public void ConfirmPendingForTest()
    {
        if (_controller.Phase != ShutdownVibePhase.Countdown) return;
        ExecuteConfirmedAction(_controller.ConfirmImmediately());
    }

    public void HandleKeyDown(Keys keyCode)
    {
        if (keyCode == Keys.Escape)
        {
            if (_controller.Phase == ShutdownVibePhase.Countdown)
            {
                _controller.CancelCountdown();
                _focusedIndex = -1;
                _confirmFocusedIndex = 0;
                MarkDirty();
                return;
            }
            CancelAndHide();
            return;
        }

        if (_controller.Phase == ShutdownVibePhase.Countdown)
        {
            if (keyCode is Keys.Left or Keys.Right or Keys.Tab)
            {
                _confirmFocusedIndex = _confirmFocusedIndex == 0 ? 1 : 0;
                MarkDirty();
            }
            else if (keyCode is Keys.Enter or Keys.Space)
            {
                if (_confirmFocusedIndex == 1)
                {
                    ExecuteConfirmedAction(_controller.ConfirmImmediately());
                }
                else
                {
                    _controller.CancelCountdown();
                    _focusedIndex = -1;
                    _confirmFocusedIndex = 0;
                    MarkDirty();
                }
            }
            return;
        }

        if (keyCode == Keys.Tab || keyCode == Keys.Right)
        {
            _focusedIndex = _focusedIndex < 0 ? 0 : (_focusedIndex + 1) % TileActions.Length;
            MarkDirty();
        }
        else if (keyCode == Keys.Left)
        {
            _focusedIndex = _focusedIndex <= 0 ? TileActions.Length - 1 : _focusedIndex - 1;
            MarkDirty();
        }
        else if ((keyCode == Keys.Enter || keyCode == Keys.Space) && _focusedIndex >= 0 && _focusedIndex < TileActions.Length)
        {
            _controller.StartCountdown(TileActions[_focusedIndex]);
            _confirmFocusedIndex = 0;
            MarkDirty();
        }
    }

    private int Hit(Point p)
    {
        for (int i = 0; i < _buttons.Count; i++)
        {
            if (_buttons[i].Rect.Contains(p.X, p.Y)) return i;
        }
        return -1;
    }

    private void CancelAndHide()
    {
        if (_fired) return;
        _controller.CancelCountdown();
        _pressed = -1;
        _focusedIndex = -1;
        _confirmFocusedIndex = 0;
        HideAnimated(-12f);
    }

    private void ExecuteConfirmedAction(CrystalPowerAction selected)
    {
        if (_fired) return;
        _fired = true;
        if (IsHandleCreated && !IsDisposed)
        {
            BeginInvoke(() => { Hide(); _execute(selected); });
        }
        else
        {
            _execute(selected);
        }
    }

    protected override bool StepAnimations(float dtSeconds)
    {
        if (_fired || !Visible) return false;
        bool counting = _controller.Phase == ShutdownVibePhase.Countdown;
        var action = _controller.Tick(dtSeconds);
        if (action.HasValue)
        {
            ExecuteConfirmedAction(action.Value);
        }
        return counting;
    }

    protected override bool HitTestTransparent(Point localPoint)
    {
        var panel = GetPanelRect();
        // Allow clicks on top overlapping crown orb or main card, transparent elsewhere
        float cx = Width * 0.5f;
        var crownBounds = new RectangleF(cx - 56f, 0f, 112f, CrownHeadroom + 20f);
        return !panel.Contains(localPoint.X, localPoint.Y) && !crownBounds.Contains(localPoint.X, localPoint.Y);
    }

    protected override IReadOnlyList<GlassShapeItem> BuildGlassShapes()
    {
        var card = GetPanelRect();
        return new[]
        {
            new GlassShapeItem
            {
                X = card.X,
                Y = card.Y,
                Width = card.Width,
                Height = card.Height,
                CornerRadius = 30f,
                SquirclePower = 3.0f,
                HoverGlow = _hover >= 0 ? 0.14f : 0.06f,
                BevelScale = 1.12f
            }
        };
    }

    protected override void DrawForeground2D(ID2D1DeviceContext d2d)
    {
        _buttons.Clear();
        var card = GetPanelRect();
        var pal = GetSurfacePalette();
        float cx = card.X + card.Width * 0.5f;

        // Luminous Pearl-Porcelain frosted card + Champagne/Gold upper-left & lower-right bevel strokes (Figure 2)
        CrystalUIHelpers.FillRoundedRectLinearGradient(
            d2d, card.X, card.Y, card.Width, card.Height, 30f,
            new Color4(0.992f, 0.986f, 0.976f, 0.86f),
            new Color4(0.933f, 0.906f, 0.862f, 0.82f));
        CrystalUIHelpers.DrawRoundedRectBevelBorder(
            d2d, card.X, card.Y, card.Width, card.Height, 30f,
            new Color4(1f, 1f, 1f, 0.96f),
            new Color4(CrystalUIHelpers.RoyalTokens.RoyalGold.R, CrystalUIHelpers.RoyalTokens.RoyalGold.G, CrystalUIHelpers.RoyalTokens.RoyalGold.B, 0.72f),
            1.65f);

        // Signature gold corner highlights (upper-left arc glow & lower-right arc glow) matching Figure 2
        DrawCornerGoldRimAccent(d2d, card);

        // Overlapping Royal 3-Crystal Crown + Tilted Golden Orbital Ring above top rim (Figure 2 / Figure 4)
        CrystalUIHelpers.DrawRoyalCrownEmblem(d2d, cx, card.Y - 4f, 88f);

        // Two-tone Georgia serif title: "Project" (Charcoal) + "Crystal" (Royal Gold) with flanking gold rules
        DrawRoyalTitleHeader(d2d, card, cx);

        // Subtitle: WORK • FOCUS • ACHIEVE
        CrystalUIHelpers.DrawTextCrisp(
            d2d, Gpu.DWriteFactory,
            "W O R K   •   F O C U S   •   A C H I E V E",
            card.X + 24f, card.Y + 69f, card.Width - 48f, 20f,
            10.2f,
            CrystalUIHelpers.RoyalTokens.WarmStone,
            FontWeight.SemiBold, TextAlignment.Center, ParagraphAlignment.Center, subtleBackdropHalo: false);

        if (_controller.Phase == ShutdownVibePhase.Countdown)
        {
            DrawConfirmationView(d2d, card, cx);
            return;
        }

        DrawTileRow(d2d, card, pal);
    }

    private static void DrawCornerGoldRimAccent(ID2D1DeviceContext d2d, RectangleF card)
    {
        float r = 29f;
        // Top-left golden flare arc
        CrystalUIHelpers.DrawArcSegments(d2d, card.X + r, card.Y + r, r, MathF.PI * 0.96f, MathF.PI * 1.48f,
            new Color4(CrystalUIHelpers.RoyalTokens.RoyalGold.R, CrystalUIHelpers.RoyalTokens.RoyalGold.G, CrystalUIHelpers.RoyalTokens.RoyalGold.B, 0.88f), 2.4f, 18);
        CrystalUIHelpers.DrawSolidLine(d2d, new Vector2(card.X + r, card.Y + 0.8f), new Vector2(card.X + r + 52f, card.Y + 0.8f),
            new Color4(CrystalUIHelpers.RoyalTokens.Champagne.R, CrystalUIHelpers.RoyalTokens.Champagne.G, CrystalUIHelpers.RoyalTokens.Champagne.B, 0.72f), 1.8f);
        // Bottom-right golden flare arc
        CrystalUIHelpers.DrawArcSegments(d2d, card.Right - r, card.Bottom - r, r, 0.02f, MathF.PI * 0.50f,
            new Color4(CrystalUIHelpers.RoyalTokens.RoyalGold.R, CrystalUIHelpers.RoyalTokens.RoyalGold.G, CrystalUIHelpers.RoyalTokens.RoyalGold.B, 0.92f), 2.5f, 18);
        CrystalUIHelpers.DrawSolidLine(d2d, new Vector2(card.Right - r - 64f, card.Bottom - 0.8f), new Vector2(card.Right - r, card.Bottom - 0.8f),
            new Color4(CrystalUIHelpers.RoyalTokens.RoyalGold.R, CrystalUIHelpers.RoyalTokens.RoyalGold.G, CrystalUIHelpers.RoyalTokens.RoyalGold.B, 0.78f), 1.8f);
    }

    private void DrawRoyalTitleHeader(ID2D1DeviceContext d2d, RectangleF card, float cx)
    {
        const string partA = "Project";
        const string partB = "Crystal";
        float titleSize = 31f;
        float titleY = card.Y + 25f;
        float wA, wB;
        using (var tf = Gpu.DWriteFactory.CreateTextFormat("Georgia", null, FontWeight.SemiBold, Vortice.DirectWrite.FontStyle.Normal, FontStretch.Normal, titleSize, "en-us"))
        {
            using var lA = Gpu.DWriteFactory.CreateTextLayout(partA, tf, 300f, 50f);
            using var lB = Gpu.DWriteFactory.CreateTextLayout(partB, tf, 300f, 50f);
            wA = lA.Metrics.WidthIncludingTrailingWhitespace;
            wB = lB.Metrics.WidthIncludingTrailingWhitespace;
        }
        float spaceW = 9f;
        float totalW = wA + spaceW + wB;
        float startX = cx - totalW * 0.5f;

        CrystalUIHelpers.DrawTextCrisp(
            d2d, Gpu.DWriteFactory, partA,
            startX, titleY, wA + 6f, 40f, titleSize,
            CrystalUIHelpers.RoyalTokens.Charcoal,
            FontWeight.SemiBold, TextAlignment.Leading, ParagraphAlignment.Center, subtleBackdropHalo: false, fontFamily: "Georgia");

        CrystalUIHelpers.DrawTextCrisp(
            d2d, Gpu.DWriteFactory, partB,
            startX + wA + spaceW, titleY, wB + 8f, 40f, titleSize,
            new Color4(0.73f, 0.54f, 0.21f, 1f),
            FontWeight.SemiBold, TextAlignment.Leading, ParagraphAlignment.Center, subtleBackdropHalo: false, fontFamily: "Georgia");

        // Flanking warm gold hairline rules left & right
        float ruleY = titleY + 22f;
        float ruleLen = Math.Max(36f, (card.Width - totalW - 140f) * 0.5f);
        var ruleCol = new Color4(CrystalUIHelpers.RoyalTokens.RoyalGold.R, CrystalUIHelpers.RoyalTokens.RoyalGold.G, CrystalUIHelpers.RoyalTokens.RoyalGold.B, 0.65f);
        CrystalUIHelpers.DrawSolidLine(d2d, new Vector2(startX - 18f - ruleLen, ruleY), new Vector2(startX - 18f, ruleY), ruleCol, 1.15f);
        CrystalUIHelpers.DrawSolidLine(d2d, new Vector2(startX + totalW + 18f, ruleY), new Vector2(startX + totalW + 18f + ruleLen, ruleY), ruleCol, 1.15f);
    }

    private void DrawTileRow(ID2D1DeviceContext d2d, RectangleF card, UiPalette pal)
    {
        float sideMargin = 32f;
        float gap = 16f;
        float tileW = Math.Max(90f, (card.Width - sideMargin * 2f - gap * 3f) / 4f);
        float tileH = Math.Clamp(card.Height - 134f, 118f, 152f);
        float tileY = card.Y + 106f;

        for (int i = 0; i < 4; i++)
        {
            var action = TileActions[i];
            var rect = new RectangleF(card.X + sideMargin + i * (tileW + gap), tileY, tileW, tileH);
            bool primary = action == CrystalPowerAction.Shutdown;
            bool hovered = _hover == i;
            bool pressed = _pressed == i;
            bool focused = _focusedIndex == i;

            // Subtle warm shadow beneath floating square tile
            CrystalUIHelpers.DrawRoundedRect(d2d, rect.X, rect.Y + 3.5f, rect.Width, rect.Height, 22f,
                primary ? new Color4(0.54f, 0.39f, 0.16f, 0.28f) : new Color4(0.24f, 0.18f, 0.10f, 0.10f));

            Color4 topFill = primary
                ? (pressed ? new Color4(0.84f, 0.67f, 0.34f, 1f) : hovered ? new Color4(0.95f, 0.84f, 0.56f, 1f) : new Color4(0.91f, 0.77f, 0.45f, 1f))
                : (hovered ? new Color4(1f, 0.996f, 0.988f, 0.98f) : new Color4(0.988f, 0.980f, 0.968f, 0.93f));
            Color4 botFill = primary
                ? (pressed ? new Color4(0.49f, 0.33f, 0.11f, 1f) : new Color4(0.60f, 0.42f, 0.15f, 1f))
                : (hovered ? new Color4(0.945f, 0.918f, 0.870f, 0.95f) : new Color4(0.922f, 0.894f, 0.848f, 0.90f));

            CrystalUIHelpers.FillRoundedRectLinearGradient(d2d, rect.X, rect.Y, rect.Width, rect.Height, 22f, topFill, botFill);
            CrystalUIHelpers.DrawRoundedRectBevelBorder(
                d2d, rect.X, rect.Y, rect.Width, rect.Height, 22f,
                new Color4(1f, primary ? 0.95f : 1f, primary ? 0.78f : 1f, primary ? 0.92f : 0.98f),
                primary ? CrystalUIHelpers.RoyalTokens.AntiqueGold : new Color4(pal.Accent.R, pal.Accent.G, pal.Accent.B, hovered ? 0.78f : 0.38f),
                primary ? 1.85f : (hovered ? 1.35f : 1.0f));

            if (focused)
            {
                CrystalUIHelpers.DrawRoundedRect(d2d, rect.X - 3f, rect.Y - 3f, rect.Width + 6f, rect.Height + 6f, 24f,
                    default, CrystalUIHelpers.RoyalTokens.RoyalGold, 2.0f);
            }

            float icCx = rect.X + rect.Width * 0.5f;
            float icCy = rect.Y + rect.Height * 0.38f;
            float icSz = Math.Min(44f, rect.Width * 0.36f);
            Color4 iconColor = primary ? new Color4(1f, 0.99f, 0.97f, 0.98f) : CrystalUIHelpers.RoyalTokens.AntiqueGold;

            if (i == 0) CrystalUIHelpers.DrawMoonIcon(d2d, icCx, icCy, icSz, iconColor);
            else if (i == 1) CrystalUIHelpers.DrawRefreshIcon(d2d, icCx, icCy, icSz, iconColor);
            else if (i == 2) CrystalUIHelpers.DrawPowerIcon(d2d, icCx, icCy, icSz, iconColor);
            else CrystalUIHelpers.DrawExitDoorIcon(d2d, icCx, icCy, icSz, iconColor);

            CrystalUIHelpers.DrawTextCrisp(
                d2d, Gpu.DWriteFactory, TileLabels[i],
                rect.X + 4f, rect.Y + rect.Height * 0.65f, rect.Width - 8f, 28f,
                13.8f,
                primary ? new Color4(1f, 0.995f, 0.98f, 0.99f) : CrystalUIHelpers.RoyalTokens.Charcoal,
                FontWeight.SemiBold, TextAlignment.Center, ParagraphAlignment.Center, subtleBackdropHalo: false);

            _buttons.Add((rect, () =>
            {
                _controller.StartCountdown(action);
                _confirmFocusedIndex = 0;
            }));
        }
    }

    private void DrawConfirmationView(ID2D1DeviceContext d2d, RectangleF card, float cx)
    {
        float sec = MathF.Max(1f, MathF.Ceiling(_controller.CountdownRemainingSec));
        var confirmCard = new RectangleF(card.X + 44f, card.Y + 106f, card.Width - 88f, card.Height - 134f);
        CrystalUIHelpers.FillRoundedRectLinearGradient(
            d2d, confirmCard.X, confirmCard.Y, confirmCard.Width, confirmCard.Height, 22f,
            new Color4(0.996f, 0.992f, 0.984f, 0.92f),
            new Color4(0.935f, 0.908f, 0.858f, 0.90f));
        CrystalUIHelpers.DrawRoundedRectBevelBorder(
            d2d, confirmCard.X, confirmCard.Y, confirmCard.Width, confirmCard.Height, 22f,
            new Color4(1f, 1f, 1f, 0.98f), CrystalUIHelpers.RoyalTokens.RoyalGold, 1.35f);

        CrystalUIHelpers.DrawTextCrisp(
            d2d, Gpu.DWriteFactory, $"{_controller.Headline} ({(int)sec}s)",
            confirmCard.X + 20f, confirmCard.Y + 18f, confirmCard.Width - 40f, 34f,
            21f, CrystalUIHelpers.RoyalTokens.Charcoal, FontWeight.SemiBold, TextAlignment.Center, subtleBackdropHalo: false, fontFamily: "Georgia");

        CrystalUIHelpers.DrawTextCrisp(
            d2d, Gpu.DWriteFactory, _controller.Subtitle,
            confirmCard.X + 24f, confirmCard.Y + 56f, confirmCard.Width - 48f, 24f,
            12.2f, CrystalUIHelpers.RoyalTokens.WarmStone, FontWeight.Medium, TextAlignment.Center, subtleBackdropHalo: false);

        float btnW = 166f;
        float btnH = 44f;
        float gap = 18f;
        float btnY = confirmCard.Bottom - btnH - 22f;
        var cancelRect = new RectangleF(cx - btnW - gap * 0.5f, btnY, btnW, btnH);
        var confirmRect = new RectangleF(cx + gap * 0.5f, btnY, btnW, btnH);

        // Button 0: Cancel (default focus so accidental Enter never triggers power off)
        bool hovCancel = _hover == 0;
        CrystalUIHelpers.FillRoundedRectLinearGradient(
            d2d, cancelRect.X, cancelRect.Y, cancelRect.Width, cancelRect.Height, 14f,
            new Color4(1f, 0.995f, 0.985f, hovCancel ? 1f : 0.96f),
            new Color4(0.92f, 0.89f, 0.84f, 0.94f));
        CrystalUIHelpers.DrawRoundedRectBevelBorder(
            d2d, cancelRect.X, cancelRect.Y, cancelRect.Width, cancelRect.Height, 14f,
            new Color4(1f, 1f, 1f, 1f),
            CrystalUIHelpers.RoyalTokens.RoyalGold,
            _confirmFocusedIndex == 0 ? 1.8f : 1.0f);
        CrystalUIHelpers.DrawTextCrisp(
            d2d, Gpu.DWriteFactory, "Cancel",
            cancelRect.X, cancelRect.Y, cancelRect.Width, cancelRect.Height,
            14f, CrystalUIHelpers.RoyalTokens.Charcoal, FontWeight.SemiBold, TextAlignment.Center, ParagraphAlignment.Center, subtleBackdropHalo: false);

        // Button 1: Confirm Action
        string confirmLabel = _controller.PendingAction switch
        {
            CrystalPowerAction.Sleep => "Sleep Now",
            CrystalPowerAction.Restart => "Restart Now",
            CrystalPowerAction.ExitCrystalOnly => "Exit Crystal",
            _ => "Shut Down Now"
        };
        bool hovConfirm = _hover == 1;
        CrystalUIHelpers.FillRoundedRectLinearGradient(
            d2d, confirmRect.X, confirmRect.Y, confirmRect.Width, confirmRect.Height, 14f,
            hovConfirm ? new Color4(0.95f, 0.83f, 0.54f, 1f) : new Color4(0.89f, 0.74f, 0.42f, 1f),
            new Color4(0.58f, 0.41f, 0.14f, 1f));
        CrystalUIHelpers.DrawRoundedRectBevelBorder(
            d2d, confirmRect.X, confirmRect.Y, confirmRect.Width, confirmRect.Height, 14f,
            new Color4(1f, 0.95f, 0.80f, 0.95f),
            CrystalUIHelpers.RoyalTokens.AntiqueGold,
            _confirmFocusedIndex == 1 ? 1.8f : 1.2f);
        CrystalUIHelpers.DrawTextCrisp(
            d2d, Gpu.DWriteFactory, confirmLabel,
            confirmRect.X, confirmRect.Y, confirmRect.Width, confirmRect.Height,
            14f, new Color4(1f, 0.995f, 0.98f, 0.99f), FontWeight.SemiBold, TextAlignment.Center, ParagraphAlignment.Center, subtleBackdropHalo: false);

        _buttons.Add((cancelRect, () =>
        {
            _controller.CancelCountdown();
            _focusedIndex = -1;
            _confirmFocusedIndex = 0;
        }));
        _buttons.Add((confirmRect, () => ExecuteConfirmedAction(_controller.ConfirmImmediately())));
    }
}
