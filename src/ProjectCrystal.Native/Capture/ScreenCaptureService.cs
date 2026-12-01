using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using ProjectCrystal.Core.Diagnostics;

namespace ProjectCrystal.Native.Capture;

public sealed record ScreenCaptureResult(string FilePath, int Width, int Height, Rectangle ScreenBounds);

/// <summary>
/// Captures lossless PNG screenshots to Pictures\ProjectCrystal and copies them directly
/// to the Windows clipboard cleanly on any DPI/multi-monitor desktop.
/// </summary>
public static class ScreenCaptureService
{
    public static string OutputDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        "ProjectCrystal");

    public static Bitmap CaptureBitmap(Rectangle region)
    {
        int w = Math.Max(8, region.Width);
        int h = Math.Max(8, region.Height);
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(region.Left, region.Top, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
        return bmp;
    }

    public static ScreenCaptureResult? SaveAndCopyRegion(
        Rectangle screenRegion,
        Bitmap? preCapturedScreen = null,
        Rectangle? preCapturedOrigin = null,
        string? outputDir = null,
        bool copyToClipboard = true)
    {
        if (screenRegion.Width < 8 || screenRegion.Height < 8)
            return null;

        try
        {
            string targetDir = string.IsNullOrWhiteSpace(outputDir) ? OutputDirectory : outputDir;
            Directory.CreateDirectory(targetDir);
            string fileName = $"Crystal_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
            string outPath = Path.Combine(targetDir, fileName);

            using Bitmap cropped = CropOrCapture(screenRegion, preCapturedScreen, preCapturedOrigin);
            cropped.Save(outPath, ImageFormat.Png);
            if (copyToClipboard)
            {
                try { Clipboard.SetImage(cropped); } catch { }
            }

            CrystalLogger.Info("Screenshot", $"Captured {cropped.Width}x{cropped.Height} -> {outPath}");
            return new ScreenCaptureResult(outPath, cropped.Width, cropped.Height, screenRegion);
        }
        catch (Exception ex)
        {
            CrystalLogger.Error("Screenshot", "Screen capture failed", ex);
            return null;
        }
    }

    private static Bitmap CropOrCapture(Rectangle screenRegion, Bitmap? preCapturedScreen, Rectangle? originBounds)
    {
        if (preCapturedScreen != null && originBounds.HasValue)
        {
            int ox = Math.Max(0, screenRegion.Left - originBounds.Value.Left);
            int oy = Math.Max(0, screenRegion.Top - originBounds.Value.Top);
            int maxW = Math.Max(0, preCapturedScreen.Width - ox);
            int maxH = Math.Max(0, preCapturedScreen.Height - oy);
            var srcRect = new Rectangle(
                ox,
                oy,
                Math.Min(screenRegion.Width, maxW),
                Math.Min(screenRegion.Height, maxH));
            if (srcRect.Width >= 8 && srcRect.Height >= 8)
                return preCapturedScreen.Clone(srcRect, PixelFormat.Format32bppArgb);
        }
        return CaptureBitmap(screenRegion);
    }
}
