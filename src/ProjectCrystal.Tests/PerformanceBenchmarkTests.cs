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
        Assert.Equal(liveReport.Result.Accepted, cfg.Performance.HasCompletedAutoTune);
        Assert.True(liveReport.P95GlassFrameMs >= liveReport.MedianGlassFrameMs && liveReport.MedianGlassFrameMs > 0);
        var lowSpec = liveProfile with { TotalRamGb = 4.0 };
        var previousTarget = cfg.Performance.TargetFps;
        var ecoReport = HardwareAutoTuner.CalibrateAndApply(gpu, lowSpec, cfg, forceRetune: true);
        if (!ecoReport.Result.Accepted)
        {
            Assert.Equal(previousTarget, cfg.Performance.TargetFps);
            return;
        }
        Assert.Equal(QualityPreset.Eco, ecoReport.SelectedQuality);
        Assert.Equal(30, cfg.Performance.TargetFps);
        Assert.Equal(20, cfg.Performance.CaptureRateFps);
        Assert.Equal(0f, cfg.Glass.ChromaticAberration);
        foreach (var w in cfg.Widgets.Items.Where(w => w.Kind is WidgetKind.Telemetry or WidgetKind.Weather))
            Assert.False(w.Enabled);
    }

    [Fact]
    public void DeviceCalibration_And_AutoTuneReport_CapDesktopCaptureRateToPreventGpuChurn()
    {
        var ultraHw = HardwareInspector.Inspect("Test Discrete GPU", 4096, 1920, 1080, 120) with
        {
            LogicalProcessors = 12,
            TotalRamGb = 16.0
        };
        var cfg = ConfigManager.CreateDefaults();

        var fastCal = DeviceCalibration.Select(ultraHw, 1.5, 2.5, false);
        Assert.Equal(QualityPreset.Ultra, fastCal.Quality);
        fastCal.ApplyTo(cfg);
        Assert.Equal(30, cfg.Performance.CaptureRateFps);
        Assert.Equal(cfg.Performance.CaptureRateFps, new AutoTuneReport(ultraHw, fastCal).SelectedCaptureFps);

        var balancedHw = ultraHw with { LogicalProcessors = 8, TotalRamGb = 8.0, GpuDedicatedOrAdapterMb = 512 };
        var balCal = DeviceCalibration.Select(balancedHw, 5.0, 8.0, false);
        Assert.Equal(QualityPreset.Balanced, balCal.Quality);
        balCal.ApplyTo(cfg);
        Assert.Equal(24, cfg.Performance.CaptureRateFps);
        Assert.Equal(cfg.Performance.CaptureRateFps, new AutoTuneReport(balancedHw, balCal).SelectedCaptureFps);

        var ecoCal = DeviceCalibration.Select(ultraHw, 16.0, 22.0, true);
        Assert.Equal(QualityPreset.Eco, ecoCal.Quality);
        ecoCal.ApplyTo(cfg);
        Assert.Equal(20, cfg.Performance.CaptureRateFps);
        Assert.Equal(cfg.Performance.CaptureRateFps, new AutoTuneReport(ultraHw, ecoCal).SelectedCaptureFps);
    }

    [Fact]
    public async Task NotificationService_And_WgcIdlePause_DoNotTriggerSpuriousUpdates()
    {
        var notif = new ProjectCrystal.Native.System.NotificationService();
        int changedCount = 0;
        notif.NotificationsChanged += () => Interlocked.Increment(ref changedCount);
        await notif.InitializeAsync();
        int afterInit = Volatile.Read(ref changedCount);
        await notif.RefreshAsync();
        Assert.Equal(afterInit, Volatile.Read(ref changedCount));

        using var gpu = new GpuDeviceContext();
        using var wgc = new ProjectCrystal.Native.Capture.WgcDesktopCaptureService(gpu.D3DDevice, gpu.D3DContext, 0, gpu.DeviceLock);
        byte[] bg = new byte[64 * 64 * 4];
        wgc.UploadStaticBgraBackdrop(bg, 64, 64);
        long seqBefore = wgc.FrameSequence;
        wgc.SetIdleCapturePaused(true);
        wgc.SetIdleCapturePaused(false);
        wgc.RequestRefreshIfStale(120);
        Assert.True(wgc.HasValidCaptureFrame);
        Assert.Equal(seqBefore, wgc.FrameSequence);
    }
}
