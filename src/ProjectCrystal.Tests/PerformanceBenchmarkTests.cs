using System.Diagnostics;
using System.Drawing;
using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Rendering.Core;
using Xunit;

namespace ProjectCrystal.Tests;

public sealed class PerformanceBenchmarkTests
{
    [Fact]
    public void LiquidGlassShader_RendersUnderRealTimeFrameBudget()
    {
        using var gpu = new GpuDeviceContext();
        using var dockSurf = new LiquidGlassSurface(gpu, 0, 760, 100);
        using var ccSurf = new LiquidGlassSurface(gpu, 0, 392, 566);

        var cfg = ConfigManager.CreateDefaults();
        cfg.Glass.CaptureBackend = CaptureBackendMode.WallpaperComposited;

        var dockShape = new[] { new GlassShapeItem { X = 10, Y = 10, Width = 740, Height = 80, CornerRadius = 24 } };
        var ccShapes = new[]
        {
            new GlassShapeItem { X = 4, Y = 4, Width = 384, Height = 558, CornerRadius = 24 },
            new GlassShapeItem { X = 16, Y = 16, Width = 174, Height = 126, CornerRadius = 18 },
            new GlassShapeItem { X = 200, Y = 16, Width = 176, Height = 126, CornerRadius = 18 },
            new GlassShapeItem { X = 16, Y = 152, Width = 360, Height = 66, CornerRadius = 16 },
            new GlassShapeItem { X = 16, Y = 228, Width = 360, Height = 98, CornerRadius = 16 }
        };

        // Warmup
        dockSurf.RenderFrame(null, cfg, new Point(0, 0), new PointF(200, 50), dockShape, 0f, true, null);
        ccSurf.RenderFrame(null, cfg, new Point(0, 0), new PointF(200, 200), ccShapes, 0f, true, null);

        var sw = Stopwatch.StartNew();
        const int frames = 100;
        for (int i = 0; i < frames; i++)
        {
            dockSurf.RenderFrame(null, cfg, new Point(0, 0), new PointF(200, 50), dockShape, i * 0.016f, true, null);
            ccSurf.RenderFrame(null, cfg, new Point(0, 0), new PointF(200, 200), ccShapes, i * 0.016f, true, null);
        }
        sw.Stop();

        double msPerCombinedTick = sw.Elapsed.TotalMilliseconds / frames;
        Assert.True(msPerCombinedTick < 16.0, $"Expected combined Dock+ControlCenter GPU render <16ms (60Hz budget), measured {msPerCombinedTick:F2} ms");
    }

    [Fact]
    public void HardwareRequirements_EvaluatesTiersAndSoftwareGpuFallbacks()
    {
        var softProfile = new HardwareProfile(
            "Windows 11", "26100", "Pro", true,
            "Test CPU", 4, 8.0,
            "Microsoft Basic Render Driver", 128, 1920, 1080, 60, QualityPreset.Eco);

        var softEval = HardwareInspector.EvaluateRequirements(softProfile, 0, isSoftwareGpu: true);
        Assert.False(softEval.MeetsMinimumRequirements);
        Assert.True(softEval.IsSoftwareGpu);
        Assert.Equal(HardwareTier.BelowMinimum, softEval.Tier);
        Assert.Contains(softEval.Warnings, w => w.Contains("Basic Display Adapter", StringComparison.OrdinalIgnoreCase));

        var balancedProfile = softProfile with { GpuName = "AMD Radeon(TM) Graphics", GpuDedicatedOrAdapterMb = 512, LogicalProcessors = 8, TotalRamGb = 8.0 };
        var balEval = HardwareInspector.EvaluateRequirements(balancedProfile, 512, isSoftwareGpu: false);
        Assert.True(balEval.MeetsMinimumRequirements);
        Assert.False(balEval.MeetsRecommendedRequirements);
        Assert.Equal(HardwareTier.SmoothBalanced, balEval.Tier);

        var ultraProfile = balancedProfile with { LogicalProcessors = 12, TotalRamGb = 16.0, GpuDedicatedOrAdapterMb = 4096 };
        var ultraEval = HardwareInspector.EvaluateRequirements(ultraProfile, 4096, isSoftwareGpu: false);
        Assert.True(ultraEval.MeetsMinimumRequirements);
        Assert.True(ultraEval.MeetsRecommendedRequirements);
        Assert.Equal(HardwareTier.EnthusiastUltra, ultraEval.Tier);
    }

    [Fact]
    public void HardwareAutoTuner_CalibratesConfigAndHandlesLowSpecFallback()
    {
        using var gpu = new GpuDeviceContext();
        var liveProfile = HardwareInspector.Inspect(gpu.AdapterName, gpu.AdapterMemoryMb, 1920, 1080, HardwareInspector.DetectPrimaryRefreshRateHz(60));
        var cfg = ConfigManager.CreateDefaults();

        var liveReport = HardwareAutoTuner.CalibrateAndApply(gpu, liveProfile, cfg, forceRetune: false);
        Assert.True(cfg.Performance.HasCompletedAutoTune);
        Assert.True(cfg.Performance.LastMeasuredGlassMs > 0);
        Assert.NotEqual(QualityPreset.Auto, cfg.Performance.Quality);
        Assert.False(string.IsNullOrWhiteSpace(cfg.Performance.LastAutoTuneSummary));
        Assert.Contains("Applied Profile:", liveReport.FormatReadableSummary());

        var lowSpec = new HardwareProfile(
            "Windows 10", "19045", "Home", false,
            "Low Spec CPU", 2, 4.0,
            "Intel HD Graphics (Software Fallback Test)", 128, 1366, 768, 60, QualityPreset.Eco);

        var ecoReport = HardwareAutoTuner.CalibrateAndApply(gpu, lowSpec, cfg, forceRetune: true);
        Assert.Equal(QualityPreset.Eco, ecoReport.SelectedQuality);
        Assert.Equal(30, cfg.Performance.TargetFps);
        Assert.Equal(20, cfg.Performance.CaptureRateFps);
        Assert.Equal(0f, cfg.Glass.ChromaticAberration);
        foreach (var w in cfg.Widgets.Items.Where(w => w.Kind is WidgetKind.Telemetry or WidgetKind.Weather))
            Assert.False(w.Enabled);
    }
}
