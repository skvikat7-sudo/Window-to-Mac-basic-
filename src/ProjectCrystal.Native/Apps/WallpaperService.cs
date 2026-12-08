using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Microsoft.Win32;
using ProjectCrystal.Core.Colors;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Native.Interop;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace ProjectCrystal.Native.Apps;

public sealed record WallpaperSnapshot(
    string FilePath,
    int Width,
    int Height,
    byte[] BgraPixels,
    Color DominantColor
);

public sealed record WallpaperPresetItem(
    string Id,
    string Title,
    string FilePath,
    string PrimaryHex,
    string SecondaryHex,
    bool IsProcedural);

public static class WallpaperService
{
    public static string? GetCurrentWallpaperPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            object? rawValue = key?.GetValue("Wallpaper");
            string? path = rawValue?.ToString();
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                return path;

            // If Windows explicitly sets Wallpaper = "" (Solid Color mode), do not read a stale/black TranscodedWallpaper.
            if (rawValue is string s && s.Length == 0)
                return null;

            string transcoded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Themes\TranscodedWallpaper");
            if (File.Exists(transcoded))
                return transcoded;
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("Wallpaper", $"Could not read wallpaper path: {ex.Message}");
        }
        return null;
    }

    public static bool TryGetSolidDesktopBackgroundColor(out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors");
            string? rgb = key?.GetValue("Background")?.ToString();
            if (string.IsNullOrWhiteSpace(rgb))
                return false;

            string[] parts = rgb.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length >= 3
                && byte.TryParse(parts[0], out r)
                && byte.TryParse(parts[1], out g)
                && byte.TryParse(parts[2], out b))
            {
                return true;
            }
        }
        catch { }
        return false;
    }

    public static async Task<WallpaperSnapshot> LoadWallpaperOrFallbackAsync(int targetWidth = 1920, int targetHeight = 1080)
    {
        string? path = GetCurrentWallpaperPath();
        if (!string.IsNullOrEmpty(path))
        {
            try
            {
                await using var fs = File.OpenRead(path);
                var memStream = fs.AsRandomAccessStream();
                var decoder = await BitmapDecoder.CreateAsync(memStream);
                var transform = new BitmapTransform
                {
                    ScaledWidth = (uint)targetWidth,
                    ScaledHeight = (uint)targetHeight,
                    InterpolationMode = BitmapInterpolationMode.Linear
                };
                // Use Ignore alpha so RGB values are never wiped to (0,0,0) black if the image carries alpha = 0
                var pixelData = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Ignore,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.DoNotColorManage);

                byte[] bytes = EnsureVisibleBackdropBgra(pixelData.DetachPixelData(), targetWidth, targetHeight);
                Color dominant = ComputeAverageColor(bytes);
                return new WallpaperSnapshot(path, targetWidth, targetHeight, bytes, dominant);
            }
            catch (Exception ex)
            {
                CrystalLogger.Warn("Wallpaper", $"Failed decoding wallpaper '{path}': {ex.Message}");
            }
        }

        if (TryGetSolidDesktopBackgroundColor(out byte sr, out byte sg, out byte sb))
        {
            float solidLuma = (0.299f * sr + 0.587f * sg + 0.114f * sb) / 255f;
            if (solidLuma >= 0.055f)
            {
                byte[] solidGrad = GenerateTintedGradientBgra(targetWidth, targetHeight, sr, sg, sb);
                return new WallpaperSnapshot("SolidColor", targetWidth, targetHeight, solidGrad, Color.FromArgb(255, sr, sg, sb));
            }
        }

        // Crisp rich gradient fallback if no wallpaper exists or Windows uses a near-black background
        byte[] fallback = GenerateProceduralGradientBgra(targetWidth, targetHeight);
        return new WallpaperSnapshot("Procedural", targetWidth, targetHeight, fallback, Color.FromArgb(255, 34, 88, 165));
    }

    /// <summary>
    /// Normalizes alpha channels to opaque (255) and replaces near-zero/pitch-black decoded buffers
    /// with a procedural studio crystal gradient so glass panels never collapse into solid black cards.
    /// </summary>
    public static byte[] EnsureVisibleBackdropBgra(byte[]? bgraPixels, int width, int height)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(1, height);
        int expectedBytes = w * h * 4;
        if (bgraPixels is null || bgraPixels.Length < expectedBytes)
            return GenerateProceduralGradientBgra(w, h);

        for (int i = 3; i < expectedBytes; i += 4)
            bgraPixels[i] = 255;

        int totalPixels = w * h;
        int pixelStep = Math.Max(1, totalPixels / 2048);
        double lumaSum = 0.0;
        int visibleCount = 0;
        int sampled = 0;

        for (int p = 0; p < totalPixels; p += pixelStep)
        {
            int idx = p * 4;
            float luma = (0.114f * bgraPixels[idx] + 0.587f * bgraPixels[idx + 1] + 0.299f * bgraPixels[idx + 2]) / 255f;
            lumaSum += luma;
            if (luma >= 0.08f)
                visibleCount++;
            sampled++;
        }

        double avgLuma = sampled > 0 ? lumaSum / sampled : 0.0;
        double visibleRatio = sampled > 0 ? visibleCount / (double)sampled : 0.0;
        if (avgLuma < 0.045 && visibleRatio < 0.03)
        {
            CrystalLogger.Warn("Wallpaper", $"Decoded backdrop was near-black (avgLuma={avgLuma:F3}); applying luminous procedural gradient fallback.");
            return GenerateProceduralGradientBgra(w, h);
        }

        return bgraPixels;
    }

    private static byte[] GenerateTintedGradientBgra(int w, int h, byte r, byte g, byte b)
    {
        byte[] buf = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            float ty = y / (float)Math.Max(1, h);
            for (int x = 0; x < w; x++)
            {
                float tx = x / (float)Math.Max(1, w);
                float shade = 0.84f + 0.28f * (0.5f * (1f - ty) + 0.5f * tx);
                int idx = (y * w + x) * 4;
                buf[idx] = (byte)Math.Clamp((int)(b * shade), 0, 255);
                buf[idx + 1] = (byte)Math.Clamp((int)(g * shade), 0, 255);
                buf[idx + 2] = (byte)Math.Clamp((int)(r * shade), 0, 255);
                buf[idx + 3] = 255;
            }
        }
        return buf;
    }

    public static string WallpapersDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ProjectCrystal", "wallpapers");

    public static IReadOnlyList<WallpaperPresetItem> ListCuratedAndSystemWallpapers(string? customDirectory = null)
    {
        var items = new List<WallpaperPresetItem>();
        string dir = string.IsNullOrWhiteSpace(customDirectory) ? WallpapersDirectory : customDirectory;
        Directory.CreateDirectory(dir);

        var crystalGradients = new (string Id, string Title, string HexA, string HexB)[]
        {
            ("crystal-aurora", "Crystal Aurora", "#0B1D3D", "#22D3EE"),
            ("obsidian-ember", "Obsidian Ember", "#150D1E", "#F97316"),
            ("royal-prism", "Royal Prism", "#130F3A", "#C084FC"),
            ("emerald-glass", "Emerald Tide", "#062522", "#34D399")
        };

        foreach (var g in crystalGradients)
        {
            string file = Path.Combine(dir, $"{g.Id}.png");
            if (!File.Exists(file))
                SaveProceduralWallpaperPng(file, g.HexA, g.HexB, 1920, 1080);
            items.Add(new WallpaperPresetItem(g.Id, g.Title, file, g.HexA, g.HexB, true));
        }

        string winWallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Web", "Wallpaper");
        if (Directory.Exists(winWallDir))
        {
            try
            {
                var found = Directory.EnumerateFiles(winWallDir, "*.*", SearchOption.AllDirectories)
                    .Where(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    .Take(4);
                int idx = 1;
                foreach (var path in found)
                {
                    items.Add(new WallpaperPresetItem($"win-{idx}", Path.GetFileNameWithoutExtension(path), path, "#3B82F6", "#1E293B", false));
                    idx++;
                }
            }
            catch { }
        }

        return items;
    }

    public static void SaveProceduralWallpaperPng(string filePath, string primaryHex, string secondaryHex, int width = 1920, int height = 1080)
    {
        ColorMath.TryParseHex(primaryHex, out byte r1, out byte g1, out byte b1);
        ColorMath.TryParseHex(secondaryHex, out byte r2, out byte g2, out byte b2);
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            using var br = new LinearGradientBrush(
                new Rectangle(0, 0, width, height),
                Color.FromArgb(255, r1, g1, b1),
                Color.FromArgb(255, r2, g2, b2),
                LinearGradientMode.ForwardDiagonal);
            g.FillRectangle(br, 0, 0, width, height);

            // Soft luminous glass orb accents
            using var glow = new SolidBrush(Color.FromArgb(64, r2, g2, b2));
            g.FillEllipse(glow, width * 0.56f, height * 0.10f, width * 0.38f, width * 0.38f);
            using var deepGlow = new SolidBrush(Color.FromArgb(46, Math.Min(255, r2 + 30), Math.Min(255, g2 + 25), Math.Min(255, b2 + 30)));
            g.FillEllipse(deepGlow, width * 0.08f, height * 0.42f, width * 0.42f, width * 0.42f);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        bmp.Save(filePath, ImageFormat.Png);
    }

    public static string? ApplyWallpaperAndGetAccentHex(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return null;

        try
        {
            Win32Interop.SystemParametersInfo(
                Win32Interop.SPI_SETDESKWALLPAPER,
                0,
                imagePath,
                Win32Interop.SPIF_UPDATEINIFILE | Win32Interop.SPIF_SENDWININICHANGE);

            using var src = new Bitmap(imagePath);
            using var tiny = new Bitmap(src, new Size(24, 16));
            long sumR = 0, sumG = 0, sumB = 0, cnt = 0;
            for (int y = 0; y < tiny.Height; y++)
            {
                for (int x = 0; x < tiny.Width; x++)
                {
                    Color c = tiny.GetPixel(x, y);
                    if (c.GetSaturation() < 0.14f) continue;
                    sumR += c.R;
                    sumG += c.G;
                    sumB += c.B;
                    cnt++;
                }
            }
            if (cnt == 0)
            {
                Color c = tiny.GetPixel(12, 8);
                return ColorMath.FromRgb(c.R, c.G, c.B).Hex;
            }
            return ColorMath.FromRgb(
                (byte)Math.Clamp(sumR / cnt, 40, 255),
                (byte)Math.Clamp(sumG / cnt, 40, 255),
                (byte)Math.Clamp(sumB / cnt, 40, 255)).Hex;
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("Wallpaper", $"Failed applying wallpaper '{imagePath}': {ex.Message}");
            return null;
        }
    }

    private static Color ComputeAverageColor(byte[] bgra)
    {
        long r = 0, g = 0, b = 0, count = 0;
        for (int i = 0; i < bgra.Length - 3; i += 64)
        {
            b += bgra[i];
            g += bgra[i + 1];
            r += bgra[i + 2];
            count++;
        }
        if (count == 0) return Color.FromArgb(255, 48, 112, 198);
        return Color.FromArgb(255, (int)(r / count), (int)(g / count), (int)(b / count));
    }

    private static byte[] GenerateProceduralGradientBgra(int w, int h)
    {
        byte[] buf = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            float ty = y / (float)h;
            for (int x = 0; x < w; x++)
            {
                float tx = x / (float)w;
                byte b = (byte)Math.Clamp((int)(95 + 115 * (1 - ty) + 35 * Math.Sin(tx * 3.14f)), 0, 255);
                byte g = (byte)Math.Clamp((int)(45 + 90 * tx * (1 - ty) + 25 * ty), 0, 255);
                byte r = (byte)Math.Clamp((int)(25 + 85 * tx + 55 * ty * (1 - tx)), 0, 255);
                int idx = (y * w + x) * 4;
                buf[idx] = b;
                buf[idx + 1] = g;
                buf[idx + 2] = r;
                buf[idx + 3] = 255;
            }
        }
        return buf;
    }
}
