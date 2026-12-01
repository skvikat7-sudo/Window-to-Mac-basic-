using System.Globalization;

namespace ProjectCrystal.Core.Colors;

public enum ColorCopyFormat
{
    Hex,
    Rgb,
    Hsl
}

public sealed record ColorSample(
    byte R,
    byte G,
    byte B,
    string Hex,
    string RgbText,
    string HslText);

/// <summary>
/// Pure color conversion helpers for the Eyedropper Loupe, Spotlight hex inspector,
/// and dynamic wallpaper accent matching.
/// </summary>
public static class ColorMath
{
    public static ColorSample FromRgb(byte r, byte g, byte b)
    {
        var (h, s, l) = ToHsl(r, g, b);
        return new ColorSample(
            r, g, b,
            $"#{r:X2}{g:X2}{b:X2}",
            $"rgb({r}, {g}, {b})",
            $"hsl({h}, {s}%, {l}%)");
    }

    public static string Format(ColorSample sample, ColorCopyFormat format) => format switch
    {
        ColorCopyFormat.Rgb => sample.RgbText,
        ColorCopyFormat.Hsl => sample.HslText,
        _ => sample.Hex
    };

    public static bool TryParseHex(string? raw, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 3)
        {
            s = $"{s[0]}{s[0]}{s[1]}{s[1]}{s[2]}{s[2]}";
        }
        if (s.Length != 6) return false;

        return byte.TryParse(s[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
            && byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
            && byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }

    public static (int H, int S, int L) ToHsl(byte rByte, byte gByte, byte bByte)
    {
        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) * 0.5;
        double h = 0.0;
        double s = 0.0;

        double delta = max - min;
        if (delta > 1e-6)
        {
            s = delta / (1.0 - Math.Abs(2.0 * l - 1.0));
            if (Math.Abs(max - r) < 1e-6)
                h = 60.0 * (((g - b) / delta) % 6.0);
            else if (Math.Abs(max - g) < 1e-6)
                h = 60.0 * ((b - r) / delta + 2.0);
            else
                h = 60.0 * ((r - g) / delta + 4.0);
        }

        if (h < 0) h += 360.0;
        return (
            (int)Math.Round(h) % 360,
            Math.Clamp((int)Math.Round(s * 100.0), 0, 100),
            Math.Clamp((int)Math.Round(l * 100.0), 0, 100));
    }
}
