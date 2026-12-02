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
            string? path = key?.GetValue("Wallpaper")?.ToString();
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                return path;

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
                var pixelData = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.DoNotColorManage);

                byte[] bytes = pixelData.DetachPixelData();
                Color dominant = ComputeAverageColor(bytes);
                return new WallpaperSnapshot(path, targetWidth, targetHeight, bytes, dominant);
            }
            catch (Exception ex)
            {
                CrystalLogger.Warn("Wallpaper", $"Failed decoding wallpaper '{path}': {ex.Message}");
            }
        }

        // Crisp rich gradient fallback if no wallpaper file exists
        byte[] fallback = GenerateProceduralGradientBgra(targetWidth, targetHeight);
        return new WallpaperSnapshot("Procedural", targetWidth, targetHeight, fallback, Color.FromArgb(255, 34, 88, 165));
    }

    public static string WallpapersDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ProjectCrystal", "wallpapers");

    public static IReadOnlyList<WallpaperPresetItem> ListCuratedAndSystemWallpapers(string? customDirectory = null)
    {
        var items = new List<WallpaperPresetItem>();
        string dir = string.IsNullOrWhiteSpace(customDirectory) ? WallpapersDirectory : customDirectory;
        Directory.CreateDirectory(dir);

        string royalFile = Path.Combine(dir, "royal-pearl-ribbon.png");
        if (!File.Exists(royalFile))
            SaveRoyalRibbonWallpaperPng(royalFile, 1920, 1080);
        items.Add(new WallpaperPresetItem("royal-pearl-ribbon", "Royal Pearl & Gold", royalFile, "#F8F6F3", "#C49A49", true));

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

    /// <summary>
    /// Generates an original Royal Pearl &amp; Satin-Gold flowing silk wave wallpaper with zero embedded logos, dock, or text.
    /// </summary>
    public static void SaveRoyalRibbonWallpaperPng(string filePath, int width = 1920, int height = 1080)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            using (var baseBrush = new LinearGradientBrush(
                new Rectangle(0, 0, width, height),
                Color.FromArgb(255, 250, 248, 244),
                Color.FromArgb(255, 237, 232, 224),
                LinearGradientMode.ForwardDiagonal))
            {
                g.FillRectangle(baseBrush, 0, 0, width, height);
            }

            // Layered translucent porcelain silk waves
            void DrawSilkWave(float yStart, float yCtrl1, float yCtrl2, float yEnd, float bandHeight, Color topC, Color botC, bool goldTrim)
            {
                using var path = new GraphicsPath();
                path.AddBezier(
                    new PointF(-40, yStart),
                    new PointF(width * 0.30f, yCtrl1),
                    new PointF(width * 0.68f, yCtrl2),
                    new PointF(width + 40, yEnd));
                path.AddLine(width + 40, yEnd + bandHeight, -40, yStart + bandHeight);
                path.CloseFigure();

                using var waveBrush = new LinearGradientBrush(
                    new RectangleF(0, Math.Min(yStart, yEnd) - 80, width, bandHeight + 220),
                    topC, botC, LinearGradientMode.Vertical);
                g.FillPath(waveBrush, path);

                if (goldTrim)
                {
                    using var goldPath = new GraphicsPath();
                    goldPath.AddBezier(
                        new PointF(-40, yStart),
                        new PointF(width * 0.30f, yCtrl1),
                        new PointF(width * 0.68f, yCtrl2),
                        new PointF(width + 40, yEnd));
                    using var goldBrush = new LinearGradientBrush(
                        new PointF(0, yStart),
                        new PointF(width, yEnd),
                        Color.FromArgb(145, 214, 179, 108),
                        Color.FromArgb(165, 165, 121, 52));
                    using var goldPen = new Pen(goldBrush, Math.Max(2.0f, height * 0.0028f)) { LineJoin = LineJoin.Round };
                    g.DrawPath(goldPen, goldPath);
                }
            }

            DrawSilkWave(height * 0.18f, height * 0.06f, height * 0.36f, height * 0.14f, height * 0.55f,
                Color.FromArgb(140, 255, 253, 249), Color.FromArgb(75, 231, 223, 210), goldTrim: false);
            DrawSilkWave(height * 0.44f, height * 0.66f, height * 0.22f, height * 0.32f, height * 0.50f,
                Color.FromArgb(125, 250, 246, 239), Color.FromArgb(65, 226, 214, 194), goldTrim: true);
            DrawSilkWave(height * 0.72f, height * 0.54f, height * 0.86f, height * 0.52f, height * 0.48f,
                Color.FromArgb(150, 255, 254, 251), Color.FromArgb(95, 234, 227, 216), goldTrim: true);

            // Delicate outer corner marble gold veins (far edges only)
            using var veinPen = new Pen(Color.FromArgb(44, 196, 154, 73), Math.Max(1.0f, height * 0.0012f));
            g.DrawBezier(veinPen, new PointF(0, height * 0.08f), new PointF(width * 0.07f, height * 0.11f), new PointF(width * 0.11f, height * 0.03f), new PointF(width * 0.18f, 0));
            g.DrawBezier(veinPen, new PointF(width * 0.84f, height), new PointF(width * 0.90f, height * 0.90f), new PointF(width * 0.94f, height * 0.88f), new PointF(width, height * 0.81f));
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
