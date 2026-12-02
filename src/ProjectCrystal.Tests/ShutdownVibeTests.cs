using ProjectCrystal.Core.Power;
using Xunit;

namespace ProjectCrystal.Tests;

public class ShutdownVibeTests
{
    [Fact]
    public void Controller_EntersConfirmingWithoutDodging_AndRespectsCancel()
    {
        var ctrl = new ShutdownVibeController();
        ctrl.Reset(42, 3, 14);

        Assert.Equal(ShutdownVibePhase.Ready, ctrl.Phase);
        Assert.DoesNotContain("Wait fr", ctrl.Headline, StringComparison.OrdinalIgnoreCase);

        ctrl.StartCountdown(CrystalPowerAction.Shutdown);
        Assert.Equal(ShutdownVibePhase.Countdown, ctrl.Phase);
        Assert.Equal(CrystalPowerAction.Shutdown, ctrl.PendingAction);

        ctrl.CancelCountdown();
        Assert.Equal(ShutdownVibePhase.Ready, ctrl.Phase);
        Assert.Null(ctrl.Tick(10f));
    }

    [Theory]
    [InlineData(CrystalPowerAction.Sleep)]
    [InlineData(CrystalPowerAction.Restart)]
    [InlineData(CrystalPowerAction.Shutdown)]
    [InlineData(CrystalPowerAction.ExitCrystalOnly)]
    public void Controller_ConfirmsAndExecutesAllFourActionsCleanly(CrystalPowerAction expectedAction)
    {
        var ctrl = new ShutdownVibeController();
        ctrl.Reset(90, 2, 11);

        ctrl.StartCountdown(expectedAction);
        Assert.Equal(ShutdownVibePhase.Countdown, ctrl.Phase);
        Assert.Equal(expectedAction, ctrl.PendingAction);

        var executed = new List<CrystalPowerAction>();
        var confirmed = ctrl.ConfirmImmediately();
        executed.Add(confirmed);

        Assert.Single(executed);
        Assert.Equal(expectedAction, executed[0]);
        Assert.Equal(ShutdownVibePhase.Executing, ctrl.Phase);
    }

    [Fact]
    public void Controller_TimerReachesExecutionOnlyAfterCountdownCompletes()
    {
        var ctrl = new ShutdownVibeController();
        ctrl.Reset(65, 2, 16);
        ctrl.StartCountdown(CrystalPowerAction.Restart);

        Assert.Null(ctrl.Tick(ShutdownVibeController.CountdownDurationSec * 0.5f));
        Assert.Equal(ShutdownVibePhase.Countdown, ctrl.Phase);

        var result = ctrl.Tick(ShutdownVibeController.CountdownDurationSec);
        Assert.Equal(CrystalPowerAction.Restart, result);
        Assert.Equal(ShutdownVibePhase.Executing, ctrl.Phase);
    }
}
