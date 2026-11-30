namespace ProjectCrystal.Core.Animations;

public enum GenieDockEdge
{
    Bottom = 0,
    Left = 1,
    Right = 2,
    Top = 3
}

public readonly record struct GenieRect(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public float CenterX => X + Width * 0.5f;
    public float CenterY => Y + Height * 0.5f;
}

public readonly record struct GenieSlice(float Left, float Right, float AxisPos, float UvV);

public static class GenieMath
{
    public const int DefaultSliceCount = 41; // 40 rows x 16 cols indexed grid mesh

    public static float Clamp01(float x) => x <= 0f ? 0f : (x >= 1f ? 1f : x);

    public static float SmoothStep3(float t)
    {
        t = Clamp01(t);
        return t * t * (3f - 2f * t);
    }

    public static float SmoothStep5(float t)
    {
        t = Clamp01(t);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    public static float NormalizeTime(float elapsedSeconds, float durationSeconds)
    {
        if (durationSeconds <= 0.0001f) return 1f;
        return Clamp01(elapsedSeconds / durationSeconds);
    }

    /// <summary>
    /// Converts progress in [0..1] (0 = full window, 1 = docked) cleanly for Emerge vs Collapse
    /// without double-easing against the internal slice timing curves.
    /// </summary>
    public static float ComputeProgress(float normalizedTime, bool isEmerge)
    {
        float t = Clamp01(normalizedTime);
        if (!isEmerge)
            return SmoothStep3(t);

        // Quick cubic ease-out settle from dock icon (1) back to natural window (0)
        float inv = 1f - t;
        float settle = 1f - inv * inv * inv;
        return Clamp01(1f - settle);
    }

    /// <summary>
    /// Maps arbitrary monitor-local window and icon rectangles into canonical Bottom-edge space,
    /// where the travel direction is always +Y toward the dock edge.
    /// </summary>
    public static void TransformToCanonical(
        GenieRect winRect,
        GenieRect iconRect,
        float overlayW,
        float overlayH,
        GenieDockEdge edge,
        out GenieRect canonicalWin,
        out GenieRect canonicalIcon)
    {
        switch (edge)
        {
            case GenieDockEdge.Left:
                canonicalWin = new GenieRect(winRect.Y, overlayW - winRect.Right, winRect.Height, winRect.Width);
                canonicalIcon = new GenieRect(iconRect.Y, overlayW - iconRect.Right, iconRect.Height, iconRect.Width);
                break;
            case GenieDockEdge.Right:
                canonicalWin = new GenieRect(winRect.Y, winRect.X, winRect.Height, winRect.Width);
                canonicalIcon = new GenieRect(iconRect.Y, iconRect.X, iconRect.Height, iconRect.Width);
                break;
            case GenieDockEdge.Top:
                canonicalWin = new GenieRect(winRect.X, overlayH - winRect.Bottom, winRect.Width, winRect.Height);
                canonicalIcon = new GenieRect(iconRect.X, overlayH - iconRect.Bottom, iconRect.Width, iconRect.Height);
                break;
            default:
                canonicalWin = winRect;
                canonicalIcon = iconRect;
                break;
        }
    }

    /// <summary>
    /// Evaluates monotonically ordered horizontal slices along the canonical travel axis.
    /// Slice 0 corresponds to the far edge of the window; Slice[count - 1] corresponds to the dock-facing edge.
    /// </summary>
    public static void EvaluateCanonicalSlices(
        GenieRect cWin,
        GenieRect cIcon,
        float progress,
        Span<GenieSlice> output)
    {
        int count = output.Length;
        if (count < 2)
            throw new ArgumentException("At least 2 slices are required.", nameof(output));

        float p = Clamp01(progress);

        // Phase 1: Funnel walls narrow cleanly into an S-curve neck toward the dock icon
        float pinch = SmoothStep5(Clamp01(p / 0.42f));

        // Phase 2: Dock-facing edge leads into the dock icon while the far edge smoothly catches up
        float nearT = SmoothStep5(Clamp01(p / 0.78f));
        float farT = SmoothStep5(Clamp01((p - 0.12f) / 0.88f));

        float targetTop = cIcon.Y + cIcon.Height * 0.14f;
        float targetBot = cIcon.Y + cIcon.Height * 0.86f;

        float topY = cWin.Y + (targetTop - cWin.Y) * farT;
        float botY = cWin.Bottom + (targetBot - cWin.Bottom) * nearT;
        if (botY < topY + 2f)
            botY = topY + 2f;

        float funnelSpan = MathF.Max(24f, targetBot - cWin.Y);
        float stretchAmp = pinch * 0.10f * MathF.Sin(p * MathF.PI);
        float tailClose = SmoothStep5(Clamp01((p - 0.68f) / 0.32f));

        for (int i = 0; i < count; i++)
        {
            float vNorm = i / (float)(count - 1);
            // Strictly monotonic C2 warp (derivative >= 0.80 > 0) for subtle fluid mid-funnel tension
            float vWarped = vNorm + stretchAmp * vNorm * (1f - vNorm);
            float axisPos = topY + (botY - topY) * vWarped;

            float s = Clamp01((axisPos - cWin.Y) / funnelSpan);
            float rail = SmoothStep5(s);
            float railEffective = Clamp01(rail + (1f - rail) * tailClose);

            float bend = railEffective * pinch;
            float left = cWin.X + (cIcon.X - cWin.X) * bend;
            float right = cWin.Right + (cIcon.Right - cWin.Right) * bend;
            if (right < left + 1f)
                right = left + 1f;

            output[i] = new GenieSlice(left, right, axisPos, vNorm);
        }
    }
}
