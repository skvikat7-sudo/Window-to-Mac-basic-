using ProjectCrystal.Core.Power;
using Xunit;

namespace ProjectCrystal.Tests;

public class ShutdownVibeTests
{
    [Fact]
    public void PrimaryClicks_EscalateWithPlayfulDodgesThenArmCountdown()
    {
        var ctrl = new ShutdownVibeController();
        ctrl.Reset(uptimeMinutes: 140, openWindowCount: 6, localHour: 14, seed: 0);

        Assert.Equal(ShutdownVibePhase.Greeting, ctrl.Phase);
        Assert.Equal(0f, ctrl.DodgeTargetOffset);
        Assert.Contains("6", ctrl.Headline);

        Assert.False(ctrl.OnPrimaryClicked());
        Assert.Equal(ShutdownVibePhase.Dodging1, ctrl.Phase);
        Assert.Equal(1f, ctrl.DodgeTargetOffset);

        Assert.False(ctrl.OnPrimaryClicked());
        Assert.Equal(ShutdownVibePhase.Dodging2, ctrl.Phase);
        Assert.Equal(-1f, ctrl.DodgeTargetOffset);

        Assert.False(ctrl.OnPrimaryClicked());
        Assert.Equal(ShutdownVibePhase.Countdown, ctrl.Phase);
        Assert.Equal(CrystalPowerAction.Shutdown, ctrl.PendingAction);
        Assert.Equal(0f, ctrl.DodgeTargetOffset);
    }

    [Fact]
    public void HoldingPrimaryButton_ChargesAndStartsCountdown_CancellableMidFlight()
    {
        var ctrl = new ShutdownVibeController();
        ctrl.Reset(uptimeMinutes: 45, openWindowCount: 2, localHour: 23, seed: 1);

        Assert.Null(ctrl.Tick(0.40f, isPrimaryHeld: true));
        Assert.True(ctrl.HoldProgress01 > 0.4f);
        Assert.Equal(ShutdownVibePhase.Greeting, ctrl.Phase);

        Assert.Null(ctrl.Tick(0.40f, isPrimaryHeld: true));
        Assert.Equal(ShutdownVibePhase.Countdown, ctrl.Phase);

        // Advance partway through countdown then panic-cancel cleanly
        Assert.Null(ctrl.Tick(1.2f, isPrimaryHeld: false));
        Assert.True(ctrl.CountdownRemainingSec < 2.0f);

        ctrl.CancelCountdown();
        Assert.Equal(ShutdownVibePhase.Greeting, ctrl.Phase);
        Assert.Null(ctrl.Tick(5.0f, isPrimaryHeld: false));
    }

    [Fact]
    public void CountdownCompletion_FiresChosenPowerActionCleanly()
    {
        var ctrl = new ShutdownVibeController();
        ctrl.Reset(uptimeMinutes: 8, openWindowCount: 1, localHour: 11);

        ctrl.StartCountdown(CrystalPowerAction.Restart);
        Assert.Null(ctrl.Tick(2.5f, isPrimaryHeld: false));
        var action = ctrl.Tick(0.6f, isPrimaryHeld: false);

        Assert.Equal(CrystalPowerAction.Restart, action);
        Assert.Equal(ShutdownVibePhase.Executing, ctrl.Phase);
    }
}
