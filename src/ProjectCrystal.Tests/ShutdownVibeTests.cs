using ProjectCrystal.Core.Power;
using Xunit;

namespace ProjectCrystal.Tests;

public class ShutdownVibeTests
{
    private sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    [Theory]
    [InlineData(CrystalPowerAction.Sleep)]
    [InlineData(CrystalPowerAction.Restart)]
    [InlineData(CrystalPowerAction.Shutdown)]
    [InlineData(CrystalPowerAction.ExitCrystalOnly)]
    public void ExplicitActionWaitsThreeSecondsAndExecutesOnce(CrystalPowerAction action)
    {
        var clock = new Clock();
        var power = new PowerConfirmation(clock);
        Assert.Null(power.TakeDueAction());
        power.Confirm(action);
        clock.Seconds = 2;
        Assert.Null(power.TakeDueAction());
        power.Confirm(CrystalPowerAction.Shutdown);
        clock.Seconds = 3;
        Assert.Equal(action, power.TakeDueAction());
        Assert.Null(power.TakeDueAction());
    }

    [Fact]
    public void ClosingOrCancellingDisarmsTheTimer()
    {
        var clock = new Clock();
        var power = new PowerConfirmation(clock);
        power.Confirm(CrystalPowerAction.Restart);
        power.Cancel();
        clock.Seconds = 60;
        Assert.Null(power.TakeDueAction());
    }
}
