using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Rendering.UI;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace ProjectCrystal.Rendering.Core;

public sealed record AutoTuneReport(
    HardwareProfile Profile,
    SystemRequirementsEvaluation Requirements,
    double MedianGlassFrameMs,
    double P95GlassFrameMs,
    QualityPreset SelectedQuality,
    int SelectedTargetFps,
    int SelectedCaptureFps,
    CaptureBackendMode SelectedCaptureBackend,
    bool AdjustedExistingConfig,
    IReadOnlyList<string> AdjustmentsApplied,
    IReadOnlyList<string> Advisories)
{
    public string FormatReadableSummary()
    {
        string tierLabel = Requirements.Tier switch
        {
            HardwareTier.EnthusiastUltra => "Enthusiast / High-Performance GPU",
            HardwareTier.SmoothBalanced => "Balanced Smooth Laptop / Desktop",
            HardwareTier.MinimumEco => "Entry / Low-Memory Eco",
            _ => "Below Minimum (Safe Eco Fallback)"
        };

        string lines =
            $"PC Tier: {tierLabel}\n" +
            $"GPU Benchmark (720x96 Liquid Glass + D2D1): p50={MedianGlassFrameMs:F2} ms, p95={P95GlassFrameMs:F2} ms\n" +
            $"Applied Profile: Quality={SelectedQuality}, UI={SelectedTargetFps} FPS, Capture={SelectedCaptureFps} FPS, Backend={SelectedCaptureBackend}\n" +
            $"Hardware: {Profile.CpuName} ({Profile.LogicalProcessors}T) | {Profile.GpuName} | {Profile.TotalRamGb:0.0} GB RAM | {Profile.PrimaryWidth}x{Profile.PrimaryHeight}@{Profile.RefreshRateHz}Hz\n" +
            $"Windows Power Plan: {Requirements.PowerPlanName}";

        if (Advisories.Count > 0)
            lines += "\nAdvisories:\n - " + string.Join("\n - ", Advisories);
        return lines;
    }
}

/// <summary>
/// On-device Mini Hardware Benchmark &amp; Calibration Agent.
/// Runs a brief live Direct3D11 + HLSL + Direct2D1 frame-time test against the user's GPU
/// alongside CPU/RAM/Refresh/Power inspection, then adapts Project Crystal config so
/// animations stay smooth without unnecessary heat or memory bloat.
/// </summary>
public static class HardwareAutoTuner
{
    public static AutoTuneReport CalibrateAndApply(
        GpuDeviceContext gpu,
        HardwareProfile profile,
        CrystalConfig cfg,
        bool forceRetune = false)
    {
        var reqs = HardwareInspector.EvaluateRequirements(profile, gpu.DedicatedVideoMemoryMb, gpu.IsSoftwareAdapter);
        var (p50Ms, p95Ms) = MeasureGlassFrameTimes(gpu, cfg);

        bool shouldApply = forceRetune
            || !cfg.Performance.HasCompletedAutoTune
            || cfg.Performance.Quality == QualityPreset.Auto;

        var adjustments = new List<string>();
        QualityPreset targetQuality = cfg.Performance.Quality == QualityPreset.Auto ? reqs.Tier switch
        {
            HardwareTier.EnthusiastUltra => QualityPreset.Ultra,
            HardwareTier.SmoothBalanced => QualityPreset.Balanced,
            _ => QualityPreset.Eco
        } : cfg.Performance.Quality;

        if (shouldApply)
        {
            // Benchmark-driven safety override so slow or software GPUs never stutter at 60 FPS Ultra
            if (gpu.IsSoftwareAdapter || p50Ms > 7.5 || profile.LogicalProcessors < 4 || profile.TotalRamGb < 5.5)
                targetQuality = QualityPreset.Eco;
            else if (gpu.DedicatedVideoMemoryMb >= 1536 && p50Ms <= 2.2 && profile.TotalRamGb >= 12.0 && profile.LogicalProcessors >= 8)
                targetQuality = QualityPreset.Ultra;
            else
                targetQuality = QualityPreset.Balanced;

            cfg.Performance.Quality = targetQuality;
            cfg.Performance.PauseWhenIdle = true;
            cfg.Performance.PauseWhenFullscreenGame = true;

            switch (targetQuality)
            {
                case QualityPreset.Eco:
                    cfg.Performance.TargetFps = 30;
                    cfg.Performance.CaptureRateFps = 20;
                    cfg.Glass.BlurRadius = Math.Min(cfg.Glass.BlurRadius, 0.8f);
                    cfg.Glass.ChromaticAberration = 0f;
                    if (gpu.IsSoftwareAdapter || p50Ms > 10.0)
                    {
                        cfg.Glass.CaptureBackend = CaptureBackendMode.WallpaperComposited;
                        adjustments.Add("Selected WallpaperComposited glass mode (software/high-latency GPU detected).");
                    }
                    if (profile.TotalRamGb < 6.5)
                    {
                        foreach (var w in cfg.Widgets.Items)
                        {
                            if (w.Kind is WidgetKind.Telemetry or WidgetKind.Weather)
                                w.Enabled = false;
                        }
                        adjustments.Add("Trimmed heavy background desktop widgets for low-RAM PC.");
                    }
                    adjustments.Add($"Calibrated Eco profile (30 FPS UI, 20 FPS capture, reduced blur) from {p50Ms:F2}ms GPU test.");
                    break;

                case QualityPreset.Balanced:
                    cfg.Performance.TargetFps = 60;
                    cfg.Performance.CaptureRateFps = 30;
                    cfg.Glass.BlurRadius = Math.Min(cfg.Glass.BlurRadius, 1.65f);
                    cfg.Glass.ChromaticAberration = Math.Min(cfg.Glass.ChromaticAberration, 0.55f);
                    adjustments.Add($"Calibrated Balanced profile (60 FPS animations, 30 FPS cool WGC capture) from {p50Ms:F2}ms GPU test.");
                    break;

                case QualityPreset.Ultra:
                    cfg.Performance.TargetFps = profile.RefreshRateHz >= 90 ? 90 : 60;
                    cfg.Performance.CaptureRateFps = 60;
                    adjustments.Add($"Calibrated Ultra profile ({cfg.Performance.TargetFps} FPS UI, 60 FPS capture) from {p50Ms:F2}ms GPU test.");
                    break;
            }
        }

        cfg.Performance.HasCompletedAutoTune = true;
        cfg.Performance.LastMeasuredGlassMs = Math.Round(p50Ms, 2);
        string compactSummary = $"{targetQuality} ({cfg.Performance.TargetFps}fps/{cfg.Performance.CaptureRateFps}cap, GPU p50={p50Ms:F2}ms, {reqs.Tier})";
        cfg.Performance.LastAutoTuneSummary = compactSummary;

        var report = new AutoTuneReport(
            profile,
            reqs,
            Math.Round(p50Ms, 2),
            Math.Round(p95Ms, 2),
            cfg.Performance.Quality,
            cfg.Performance.TargetFps,
            cfg.Performance.CaptureRateFps,
            cfg.Glass.CaptureBackend,
            shouldApply,
            adjustments,
            reqs.Warnings);

        CrystalLogger.Info("AutoTuner", $"Completed PC calibration: {compactSummary}; PowerPlan='{reqs.PowerPlanName}'");
        foreach (string warn in reqs.Warnings)
            CrystalLogger.Warn("AutoTuner", warn);

        return report;
    }

    public static void SaveReportFile(AutoTuneReport report, string configDirectory)
    {
        try
        {
            Directory.CreateDirectory(configDirectory);
            string path = Path.Combine(configDirectory, "autotune_report.txt");
            File.WriteAllText(path,
                $"Project Crystal Hardware Calibration Report ({DateTime.Now:yyyy-MM-dd HH:mm:ss})\n" +
                $"==================================================================\n" +
                report.FormatReadableSummary() + "\n\n" +
                "Minimum Requirements:\n  " + HardwareInspector.MinimumRequirementsText + "\n\n" +
                "Recommended Requirements:\n  " + HardwareInspector.RecommendedRequirementsText + "\n");
        }
        catch { }
    }

    private static (double MedianMs, double P95Ms) MeasureGlassFrameTimes(GpuDeviceContext gpu, CrystalConfig cfg)
    {
        try
        {
            using var surf = new LiquidGlassSurface(gpu, 0, 720, 96);
            var probeCfg = cfg.Clone();
            probeCfg.Glass.CaptureBackend = CaptureBackendMode.WallpaperComposited;
            var shapes = new[]
            {
                new GlassShapeItem { X = 12, Y = 8, Width = 696, Height = 80, CornerRadius = 24, SquirclePower = 3.2f, BevelScale = 1f },
                new GlassShapeItem { X = 26, Y = 18, Width = 54, Height = 54, CornerRadius = 16, SquirclePower = 3.2f, HoverGlow = 0.25f }
            };
            var pal = CrystalUIHelpers.GetPalette(true, probeCfg.Appearance.AccentColorHex);

            void DrawSample(Vortice.Direct2D1.ID2D1DeviceContext d2d)
            {
                CrystalUIHelpers.FillRoundedRectLinearGradient(d2d, 20, 14, 180, 68, 16,
                    new Color4(1f, 1f, 1f, 0.24f), new Color4(1f, 1f, 1f, 0.04f));
                CrystalUIHelpers.DrawTextCrisp(d2d, gpu.DWriteFactory, "Project Crystal Calibration", 220, 28, 320, 32, 13f, pal.PrimaryText, FontWeight.SemiBold);
            }

            // Warmup D2D/shader caches
            for (int w = 0; w < 2; w++)
                surf.RenderFrame(null, probeCfg, Point.Empty, new PointF(360, 48), shapes, w * 0.016f, true, DrawSample, commitDComp: false);

            var timings = new List<double>(12);
            for (int i = 0; i < 12; i++)
            {
                var sw = Stopwatch.StartNew();
                surf.RenderFrame(null, probeCfg, Point.Empty, new PointF(360 + i * 4, 48), shapes, i * 0.016f, true, DrawSample, commitDComp: false);
                sw.Stop();
                timings.Add(sw.Elapsed.TotalMilliseconds);
            }

            timings.Sort();
            double p50 = timings[timings.Count / 2];
            double p95 = timings[Math.Min(timings.Count - 1, (int)Math.Ceiling(timings.Count * 0.95) - 1)];
            gpu.TrimGraphicsMemory();
            return (p50, p95);
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("AutoTuner", $"GPU benchmark fallback triggered: {ex.Message}");
            return (8.0, 10.0);
        }
    }
}
