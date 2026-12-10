using ProjectCrystal.Core.Configuration;
using ProjectCrystal.Core.Diagnostics;
using Xunit;

namespace ProjectCrystal.Tests;

public sealed class DeviceCalibrationTests
{
    private static readonly HardwareProfile Pc = new("Windows", "22631", "Pro", true, "i5", 8, 16, "GPU", 512, 1920, 1080, 120, QualityPreset.Auto);

    [Theory]
    [InlineData(7, 120, 90)]
    [InlineData(8, 120, 60)]
    [InlineData(11.66, 60, 60)]
    [InlineData(11.67, 60, 30)]
    [InlineData(2, 60, 60)]
    [InlineData(23.33, 60, 30)]
    [InlineData(23.34, 60, 0)]
    public void SlowFramesAndDisplayDecideEligibility(double p95, int hz, int target)
    {
        foreach (var cpu in new[] { "Core i3", "Core i7" })
        {
            var r = DeviceCalibration.Select(Pc with { CpuName = cpu, RefreshRateHz = hz }, 1, p95, false);
            Assert.Equal(target, r.TargetFps);
            Assert.Equal(target > 0, r.Accepted);
        }
    }

    [Theory]
    [InlineData(double.NaN, 5)]
    [InlineData(1, double.PositiveInfinity)]
    [InlineData(10, 9)]
    [InlineData(0, 4)]
    public void InvalidSamplesNeverQualify(double median, double p95) =>
        Assert.Throws<InvalidDataException>(() => DeviceCalibration.Select(Pc, median, p95, false));

    [Fact]
    public void LowMemoryAndEcoUseTheMeasuredLightweightProfile()
    {
        var cfg = ConfigManager.CreateDefaults();
        var r = DeviceCalibration.Select(Pc with { TotalRamGb = 4 }, 2, 4, true);
        r.ApplyTo(cfg);
        Assert.Equal(30, cfg.Performance.TargetFps);
        Assert.Equal(20, cfg.Performance.CaptureRateFps);
        Assert.Equal(QualityPreset.Eco, cfg.Performance.Quality);
        Assert.Equal(CaptureBackendMode.WallpaperComposited, cfg.Glass.CaptureBackend);
        Assert.True(cfg.Performance.HasCompletedAutoTune);
        Assert.All(cfg.Widgets.Items.Where(w => w.Kind is WidgetKind.Weather or WidgetKind.Telemetry), w => Assert.False(w.Enabled));
        var failed = DeviceCalibration.Select(Pc, 12, 28, true);
        Assert.Throws<InvalidOperationException>(() => failed.ApplyTo(cfg));
        Assert.Equal(30, cfg.Performance.TargetFps);

        var ultraCfg = ConfigManager.CreateDefaults();
        var ultraCal = DeviceCalibration.Select(Pc, 3.5, 5.2, false);
        ultraCal.ApplyTo(ultraCfg);
        Assert.Equal(90, ultraCfg.Performance.TargetFps);
        Assert.Equal(CaptureBackendMode.LiveDesktopWgc, ultraCfg.Glass.CaptureBackend);
    }

    [Theory]
    [InlineData(60, 120, 17)]
    [InlineData(120, 60, 17)]
    [InlineData(30, 144, 33)]
    [InlineData(90, 120, 11)]
    public void ActiveTimerUsesMeasuredTargetAndDisplay(int target, int hz, int ms) =>
        Assert.Equal(ms, DeviceCalibration.FrameInterval(target, hz));
}
