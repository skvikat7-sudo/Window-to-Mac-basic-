using ProjectCrystal.Core.Configuration;

namespace ProjectCrystal.Core.Diagnostics;

public sealed record DeviceCalibration(string Adapter, int RefreshHz, int DisplayWidth, int DisplayHeight,
    double MedianMs, double P95Ms, QualityPreset Quality, int TargetFps, bool LowMemory)
{
    public bool Accepted => TargetFps > 0;
    public string Summary => Accepted
        ? $"{Quality} · {TargetFps} FPS target · 95% of test frames completed within {P95Ms:F1} ms"
        : $"The 30 FPS profile exceeded its frame budget (p95 {P95Ms:F1} ms).";

    // Reserve 30% of the frame for composition, input, and other applications.
    public static DeviceCalibration Select(HardwareProfile hardware, double median, double p95, bool ecoPass)
    {
        if (!double.IsFinite(median) || !double.IsFinite(p95) || median <= 0 || p95 < median)
            throw new InvalidDataException("The graphics test did not return valid frame times.");
        int refresh = Math.Max(1, hardware.RefreshRateHz);
        bool lowMemory = hardware.TotalRamGb is > 0 and < 6.5;
        int cap = ecoPass || lowMemory ? 30 : 90;
        int target = 0;
        foreach (int candidate in new[] { 90, 60, 30 })
        {
            if (candidate <= cap && candidate <= refresh && p95 <= 700.0 / candidate)
            {
                target = candidate;
                break;
            }
        }
        var quality = target >= 90 ? QualityPreset.Ultra : target >= 60 ? QualityPreset.Balanced : QualityPreset.Eco;
        return new(hardware.GpuName, refresh, hardware.PrimaryWidth, hardware.PrimaryHeight, median, p95, quality, target, lowMemory);
    }

    public void ApplyTo(CrystalConfig config)
    {
        if (!Accepted) throw new InvalidOperationException(Summary);
        var settings = config.Performance;
        settings.Quality = Quality;
        settings.TargetFps = TargetFps;
        settings.CaptureRateFps = Quality switch { QualityPreset.Ultra => 60, QualityPreset.Balanced => 30, _ => 20 };
        settings.PauseWhenIdle = true;
        settings.PauseWhenFullscreenGame = true;
        settings.HasCompletedAutoTune = true;
        settings.LastMeasuredGlassMs = MedianMs;
        settings.LastAutoTuneSummary = Summary;
        // Enable live optical desktop refraction on qualified Balanced/Ultra devices; Eco/low-memory stays lightweight.
        bool enableLiveRefraction = Quality != QualityPreset.Eco && !LowMemory;
        config.Glass.CaptureBackend = enableLiveRefraction
            ? CaptureBackendMode.LiveDesktopWgc
            : CaptureBackendMode.WallpaperComposited;
        config.Glass.BlurRadius = Math.Min(config.Glass.BlurRadius, Quality == QualityPreset.Eco ? 0.8f : 1.65f);
        config.Glass.ChromaticAberration = Quality == QualityPreset.Eco
            ? 0f
            : Math.Min(config.Glass.ChromaticAberration, Quality == QualityPreset.Ultra ? 1.25f : 0.95f);
        if (LowMemory)
            foreach (var widget in config.Widgets.Items.Where(w => w.Kind is WidgetKind.Telemetry or WidgetKind.Weather))
                widget.Enabled = false;
    }

    public static int FrameInterval(int fps, int refreshHz) =>
        (int)Math.Round(1000.0 / Math.Clamp(Math.Min(fps, refreshHz), 1, 144));
}
