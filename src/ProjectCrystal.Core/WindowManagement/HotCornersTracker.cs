using System.Drawing;
using ProjectCrystal.Core.Configuration;

namespace ProjectCrystal.Core.WindowManagement;

public enum ScreenCorner
{
    None,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

public sealed record HotCornerTrigger(ScreenCorner Corner, HotCornerAction Action, Point AnchorPoint);

/// <summary>
/// Pure pointer dwell-and-hysteresis state machine for macOS-style Hot Corners.
/// Fires once per deliberate dwell inside a screen corner and requires moving outside
/// an exit buffer before the same corner can re-arm.
/// </summary>
public sealed class HotCornersTracker
{
    private ScreenCorner _activeCorner = ScreenCorner.None;
    private DateTime _enteredUtc;
    private bool _firedForEntry;

    public void Reset()
    {
        _activeCorner = ScreenCorner.None;
        _firedForEntry = false;
    }

    public HotCornerTrigger? Evaluate(Point cursor, Rectangle monitorBounds, HotCornersConfig cfg, DateTime utcNow)
    {
        if (!cfg.Enabled || monitorBounds.Width < 100 || monitorBounds.Height < 100)
        {
            Reset();
            return null;
        }

        int band = Math.Clamp(cfg.TriggerBandPx, 4, 24);
        int exitBand = band + 28;
        int dwellMs = Math.Clamp(cfg.DwellMs, 80, 1500);

        ScreenCorner corner = DetectCorner(cursor, monitorBounds, band);

        if (_firedForEntry && _activeCorner != ScreenCorner.None)
        {
            // Stay latched until cursor clearly leaves the exit buffer around that corner
            if (IsInsideCornerBox(cursor, monitorBounds, _activeCorner, exitBand))
                return null;

            _activeCorner = ScreenCorner.None;
            _firedForEntry = false;
        }

        if (corner == ScreenCorner.None)
        {
            _activeCorner = ScreenCorner.None;
            _firedForEntry = false;
            return null;
        }

        HotCornerAction action = ResolveAction(cfg, corner);
        if (action == HotCornerAction.None)
        {
            _activeCorner = ScreenCorner.None;
            _firedForEntry = false;
            return null;
        }

        if (_activeCorner != corner)
        {
            _activeCorner = corner;
            _enteredUtc = utcNow;
            _firedForEntry = false;
            return null;
        }

        if ((utcNow - _enteredUtc).TotalMilliseconds < dwellMs)
            return null;

        _firedForEntry = true;
        Point anchor = corner switch
        {
            ScreenCorner.TopLeft => new Point(monitorBounds.Left, monitorBounds.Top),
            ScreenCorner.TopRight => new Point(monitorBounds.Right, monitorBounds.Top),
            ScreenCorner.BottomLeft => new Point(monitorBounds.Left, monitorBounds.Bottom),
            ScreenCorner.BottomRight => new Point(monitorBounds.Right, monitorBounds.Bottom),
            _ => cursor
        };
        return new HotCornerTrigger(corner, action, anchor);
    }

    public static HotCornerAction ResolveAction(HotCornersConfig cfg, ScreenCorner corner) => corner switch
    {
        ScreenCorner.TopLeft => cfg.TopLeft,
        ScreenCorner.TopRight => cfg.TopRight,
        ScreenCorner.BottomLeft => cfg.BottomLeft,
        ScreenCorner.BottomRight => cfg.BottomRight,
        _ => HotCornerAction.None
    };

    private static ScreenCorner DetectCorner(Point pt, Rectangle b, int band)
    {
        if (IsInsideCornerBox(pt, b, ScreenCorner.TopLeft, band)) return ScreenCorner.TopLeft;
        if (IsInsideCornerBox(pt, b, ScreenCorner.TopRight, band)) return ScreenCorner.TopRight;
        if (IsInsideCornerBox(pt, b, ScreenCorner.BottomLeft, band)) return ScreenCorner.BottomLeft;
        if (IsInsideCornerBox(pt, b, ScreenCorner.BottomRight, band)) return ScreenCorner.BottomRight;
        return ScreenCorner.None;
    }

    private static bool IsInsideCornerBox(Point pt, Rectangle b, ScreenCorner corner, int size) => corner switch
    {
        ScreenCorner.TopLeft => pt.X >= b.Left && pt.X <= b.Left + size && pt.Y >= b.Top && pt.Y <= b.Top + size,
        ScreenCorner.TopRight => pt.X >= b.Right - size && pt.X <= b.Right && pt.Y >= b.Top && pt.Y <= b.Top + size,
        ScreenCorner.BottomLeft => pt.X >= b.Left && pt.X <= b.Left + size && pt.Y >= b.Bottom - size && pt.Y <= b.Bottom,
        ScreenCorner.BottomRight => pt.X >= b.Right - size && pt.X <= b.Right && pt.Y >= b.Bottom - size && pt.Y <= b.Bottom,
        _ => false
    };
}
