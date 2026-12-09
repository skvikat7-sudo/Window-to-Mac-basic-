using System.Diagnostics;
using System.Drawing;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Rendering.UI;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ProjectCrystal.Rendering.Core;

public sealed record AutoTuneReport(HardwareProfile Profile, DeviceCalibration Result)
{
    public double MedianGlassFrameMs => Result.MedianMs;
    public double P95GlassFrameMs => Result.P95Ms;
    public QualityPreset SelectedQuality => Result.Quality;
    public int SelectedTargetFps => Result.TargetFps;
    public int SelectedCaptureFps => Result.Quality switch { QualityPreset.Ultra => 60, QualityPreset.Balanced => 30, _ => 20 };
    public string FormatReadableSummary() =>
        $"{Profile.GpuName} · {Profile.PrimaryWidth} × {Profile.PrimaryHeight} at {Profile.RefreshRateHz} Hz\n" +
        $"Dock and panel frame time (60 samples): median {Result.MedianMs:F2} ms, p95 {Result.P95Ms:F2} ms\n" +
        (Result.Accepted ? $"Applied Profile: {Result.Summary}" : Result.Summary);
}

public static class HardwareAutoTuner
{
    public static AutoTuneReport CalibrateAndApply(GpuDeviceContext gpu, HardwareProfile profile, CrystalConfig cfg, bool forceRetune = false)
    {
        if (!Environment.Is64BitOperatingSystem || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            throw new NotSupportedException("Windows 10 build 19041 or later, x64, is required.");
        if (gpu.IsSoftwareAdapter)
            throw new NotSupportedException("A hardware Direct3D 11 adapter is required. Check your graphics driver.");
        var probe = cfg.Clone();
        probe.Glass.CaptureBackend = CaptureBackendMode.WallpaperComposited;
        probe.Glass.BlurRadius = Math.Min(1.65f, probe.Glass.BlurRadius);
        probe.Glass.ChromaticAberration = Math.Min(0.55f, probe.Glass.ChromaticAberration);
        probe.Performance.Quality = QualityPreset.Balanced;
        var result = Measure(gpu, profile, probe, eco: false);
        if (result.TargetFps <= 30)
        {
            probe.Performance.Quality = QualityPreset.Eco;
            probe.Glass.ChromaticAberration = 0f;
            probe.Glass.BlurRadius = Math.Min(0.8f, probe.Glass.BlurRadius);
            result = Measure(gpu, profile, probe, eco: true);
        }
        if (result.Accepted && (forceRetune || !cfg.Performance.HasCompletedAutoTune || cfg.Performance.Quality == QualityPreset.Auto))
            result.ApplyTo(cfg);
        return new(profile, result);
    }

    public static void SaveReportFile(AutoTuneReport report, string configDirectory)
    {
        Directory.CreateDirectory(configDirectory);
        File.WriteAllText(Path.Combine(configDirectory, "autotune_report.txt"), report.FormatReadableSummary());
    }

    private static DeviceCalibration Measure(GpuDeviceContext gpu, HardwareProfile profile, CrystalConfig cfg, bool eco)
    {
        // Exercise the dock and a large open panel together, at the current display scale.
        // The desktop surfaces use physical pixels. Use the monitor DPI to scale the probe on high-density displays.
        uint dpi = GetDpiForSystem();
        float scale = Math.Clamp(dpi / 96f, 1f, 3f);
        int dockWidth = Math.Min(profile.PrimaryWidth, (int)(880 * scale));
        int panelWidth = Math.Min(profile.PrimaryWidth, (int)(840 * scale));
        using var dock = new LiquidGlassSurface(gpu, 0, dockWidth, (int)(96 * scale));
        using var panel = new LiquidGlassSurface(gpu, 0, panelWidth, Math.Min(profile.PrimaryHeight, (int)(598 * scale)));
        using var pixel = gpu.D3DDevice.CreateTexture2D(new Texture2DDescription
        {
            Width = 1, Height = 1, ArraySize = 1, MipLevels = 1, Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read
        });
        if (gpu.GetFallbackSrv() == null)
        {
            const int size = 512;
            var backdrop = new byte[size * size * 4];
            for (int i = 0; i < backdrop.Length; i += 4)
            {
                backdrop[i] = (byte)(i / 4 % size);
                backdrop[i + 1] = (byte)(i / (4 * size));
                backdrop[i + 2] = 128;
                backdrop[i + 3] = 255;
            }
            gpu.UpdateFallbackBackdrop(backdrop, size, size);
        }
        var bars = new List<GlassShapeItem> { new() { X = 2, Y = 2, Width = dock.Width - 4, Height = dock.Height - 4, CornerRadius = 20 } };
        for (int i = 0; i < 8; i++)
            bars.Add(new() { X = (i + 0.3f) * dock.Width / 8, Y = 16, Width = 48 * scale, Height = 48 * scale, CornerRadius = 12 });
        var panels = new[] { new GlassShapeItem { X = 2, Y = 2, Width = panel.Width - 4, Height = panel.Height - 4, CornerRadius = 20 } };
        var palette = CrystalUIHelpers.GetPalette(true, cfg.Appearance.AccentColorHex);
        void DrawPanel(Vortice.Direct2D1.ID2D1DeviceContext d2d)
        {
            for (int i = 0; i < 10; i++)
            {
                float y = 14 + i * panel.Height / 11f;
                CrystalUIHelpers.DrawHairlineCard(d2d, 14, y, panel.Width - 28, panel.Height / 12f, 8, palette);
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Desktop settings", 30, y, 220, 35, 14, palette.PrimaryText);
            }
        }
        var samples = new double[60];
        for (int i = -8; i < samples.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            dock.RenderFrame(null, cfg, Point.Empty, new PointF(200 + i, 45), bars, i / 60f, true, null, false);
            panel.RenderFrame(null, cfg, Point.Empty, new PointF(30 + i, 45), panels, i / 60f, true, DrawPanel, false);
            panel.WaitForOffscreenFrame(pixel);
            if (i >= 0) samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        Array.Sort(samples);
        return DeviceCalibration.Select(profile, (samples[29] + samples[30]) / 2, samples[56], eco);
    }

    [global::System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
}
