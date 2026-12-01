using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using ProjectCrystal.Core.Colors;

namespace ProjectCrystal.Core.Spotlight;

public enum SpotlightResultKind
{
    Command,
    Calculation,
    UnitConversion,
    ColorSwatch,
    CopyableToken,
    WebSearch
}

public sealed record SpotlightEvaluation(
    SpotlightResultKind Kind,
    string DisplayText,
    string? ActionKey = null,
    string? CopyValue = null,
    byte? SwatchR = null,
    byte? SwatchG = null,
    byte? SwatchB = null);

/// <summary>
/// Pure evaluator for Spotlight Launcher quick commands, unit conversions, hex color previews,
/// math expressions, UUID/epoch tokens, and web search fallbacks.
/// </summary>
public static partial class SpotlightEvaluator
{
    [GeneratedRegex(@"^(?<val>-?\d+(?:\.\d+)?)\s*(?<from>[a-zA-Z]+)\s+(?:to|in)\s+(?<to>[a-zA-Z]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex UnitPattern();

    public static SpotlightEvaluation? Evaluate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string trimmed = raw.Trim();
        if (trimmed.StartsWith('=') && trimmed.Length > 1)
        {
            try
            {
                var dt = new DataTable();
                var res = dt.Compute(trimmed[1..], "");
                string text = Convert.ToString(res, CultureInfo.InvariantCulture) ?? "";
                return string.IsNullOrEmpty(text)
                    ? null
                    : new SpotlightEvaluation(SpotlightResultKind.Calculation, $"= {text}", CopyValue: text);
            }
            catch
            {
                return null;
            }
        }

        if (ColorMath.TryParseHex(trimmed, out byte r, out byte g, out byte b))
        {
            var sample = ColorMath.FromRgb(r, g, b);
            return new SpotlightEvaluation(
                SpotlightResultKind.ColorSwatch,
                $"{sample.Hex}  •  {sample.RgbText}  •  {sample.HslText}",
                CopyValue: sample.Hex,
                SwatchR: r,
                SwatchG: g,
                SwatchB: b);
        }

        if (TryConvertUnits(trimmed, out var conv))
            return conv;

        string lower = trimmed.ToLowerInvariant();
        if (lower.StartsWith("g ") || lower.StartsWith("web ") || lower.StartsWith("search "))
        {
            string q = trimmed[(trimmed.IndexOf(' ') + 1)..].Trim();
            if (!string.IsNullOrEmpty(q))
                return new SpotlightEvaluation(SpotlightResultKind.WebSearch, $"Web Search: \"{q}\"", ActionKey: "web", CopyValue: q);
        }

        if (lower.StartsWith("timer"))
        {
            int mins = lower.Contains("25") ? 25 : (lower.Contains("5") && !lower.Contains("15") ? 5 : 15);
            return new SpotlightEvaluation(SpotlightResultKind.Command, $"Start DeskMinder {mins}-Minute Focus Sprint", ActionKey: $"timer:{mins}");
        }

        if (lower is "uuid" or "guid")
        {
            string guid = Guid.NewGuid().ToString("D");
            return new SpotlightEvaluation(SpotlightResultKind.CopyableToken, $"UUID: {guid} (Enter to Copy)", CopyValue: guid);
        }

        if (lower is "now" or "epoch" or "unix")
        {
            long epoch = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return new SpotlightEvaluation(SpotlightResultKind.CopyableToken, $"Unix Epoch: {epoch}  •  {DateTime.Now:HH:mm:ss}", CopyValue: epoch.ToString(CultureInfo.InvariantCulture));
        }

        return lower switch
        {
            "dark" => new SpotlightEvaluation(SpotlightResultKind.Command, "Switch Windows to Dark Appearance", "dark"),
            "light" => new SpotlightEvaluation(SpotlightResultKind.Command, "Switch Windows to Light Appearance", "light"),
            "expose" or "windows" => new SpotlightEvaluation(SpotlightResultKind.Command, "Open Exposé Stage Overview", "expose"),
            "glass" or "lab" or "settings" => new SpotlightEvaluation(SpotlightResultKind.Command, "Open Project Crystal Glass Studio", "glass"),
            "wall" or "wallpaper" or "wallpapers" => new SpotlightEvaluation(SpotlightResultKind.Command, "Open Wallpaper Studio in Glass Lab", "wall"),
            "clip" or "clipboard" or "paste" => new SpotlightEvaluation(SpotlightResultKind.Command, "Open Clipboard History Vault (Ctrl+Alt+V)", "clip"),
            "shot" or "snip" or "screenshot" => new SpotlightEvaluation(SpotlightResultKind.Command, "Capture Region Screenshot (Ctrl+Alt+S)", "shot"),
            "pick" or "color" or "eyedropper" => new SpotlightEvaluation(SpotlightResultKind.Command, "Pick Screen Color & Pixel Loupe (Ctrl+Alt+P)", "pick"),
            "awake" or "caffeine" or "coffee" => new SpotlightEvaluation(SpotlightResultKind.Command, "Toggle Keep Awake / Caffeine Mode (Ctrl+Alt+A)", "awake"),
            "pin" or "topmost" or "ontop" => new SpotlightEvaluation(SpotlightResultKind.Command, "Pin / Unpin Active Window on Top (Ctrl+Alt+T)", "pin"),
            "split" or "tile" => new SpotlightEvaluation(SpotlightResultKind.Command, "Arrange Top 2 Windows Side-by-Side", "split"),
            "switch" or "apps" or "switcher" => new SpotlightEvaluation(SpotlightResultKind.Command, "Open Liquid Glass App Switcher (Ctrl+Alt+Tab)", "switch"),
            "dnd" or "silent" or "mute" => new SpotlightEvaluation(SpotlightResultKind.Command, "Toggle Do Not Disturb Mode", "dnd"),
            "power" or "shutdown" or "restart" or "sleep" => new SpotlightEvaluation(SpotlightResultKind.Command, "Open Interactive Power Vibes Menu", "power"),
            "lock" => new SpotlightEvaluation(SpotlightResultKind.Command, "Lock Windows Workstation", "lock"),
            "bin" or "trash" or "recycle" => new SpotlightEvaluation(SpotlightResultKind.Command, "Open Windows Recycle Bin", "bin"),
            _ => null
        };
    }

    private static bool TryConvertUnits(string input, out SpotlightEvaluation? result)
    {
        result = null;
        var m = UnitPattern().Match(input);
        if (!m.Success) return false;
        if (!double.TryParse(m.Groups["val"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            return false;

        string from = NormalizeUnit(m.Groups["from"].Value);
        string to = NormalizeUnit(m.Groups["to"].Value);

        double? converted = (from, to) switch
        {
            ("c", "f") => val * 9.0 / 5.0 + 32.0,
            ("f", "c") => (val - 32.0) * 5.0 / 9.0,
            ("c", "k") => val + 273.15,
            ("k", "c") => val - 273.15,

            ("km", "mi") => val * 0.621371192,
            ("mi", "km") => val / 0.621371192,
            ("m", "ft") => val * 3.280839895,
            ("ft", "m") => val / 3.280839895,
            ("cm", "in") => val * 0.393700787,
            ("in", "cm") => val / 0.393700787,

            ("kg", "lb") => val * 2.204622622,
            ("lb", "kg") => val / 2.204622622,

            ("gb", "mb") => val * 1024.0,
            ("mb", "gb") => val / 1024.0,
            ("tb", "gb") => val * 1024.0,
            ("gb", "tb") => val / 1024.0,

            ("px", "rem") => val / 16.0,
            ("rem", "px") => val * 16.0,
            _ => null
        };

        if (!converted.HasValue) return false;
        string numStr = Math.Abs(converted.Value - Math.Round(converted.Value)) < 0.001
            ? Math.Round(converted.Value).ToString("0", CultureInfo.InvariantCulture)
            : converted.Value.ToString("0.##", CultureInfo.InvariantCulture);

        result = new SpotlightEvaluation(
            SpotlightResultKind.UnitConversion,
            $"= {numStr} {to.ToUpperInvariant()}",
            CopyValue: numStr);
        return true;
    }

    private static string NormalizeUnit(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "kms" or "kilometer" or "kilometers" => "km",
        "mile" or "miles" => "mi",
        "meter" or "meters" => "m",
        "foot" or "feet" => "ft",
        "inch" or "inches" => "in",
        "celsius" or "degc" => "c",
        "fahrenheit" or "degf" => "f",
        "kelvin" => "k",
        "kgs" or "kilogram" or "kilograms" => "kg",
        "lbs" or "pound" or "pounds" => "lb",
        _ => raw.Trim().ToLowerInvariant()
    };
}
