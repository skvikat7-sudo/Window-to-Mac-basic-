namespace ProjectCrystal.Core.Power;

public enum CrystalPowerAction
{
    Shutdown,
    Restart,
    Sleep,
    ExitCrystalOnly
}

public enum ShutdownVibePhase
{
    Ready = 0,
    Countdown = 1,
    Executing = 2
}

/// <summary>
/// Deterministic confirmation state machine for the Royal Power Panel.
/// Every action requires explicit selection and enters a cancelable confirmation state.
/// </summary>
public sealed class ShutdownVibeController
{
    public const float CountdownDurationSec = 5.0f;

    public ShutdownVibePhase Phase { get; private set; } = ShutdownVibePhase.Ready;
    public CrystalPowerAction PendingAction { get; private set; } = CrystalPowerAction.Sleep;
    public float CountdownRemainingSec { get; private set; } = CountdownDurationSec;
    public string Headline { get; private set; } = "Project Crystal";
    public string Subtitle { get; private set; } = "Select a power action below.";
    public int UptimeMinutes { get; private set; }
    public int OpenWindowCount { get; private set; }

    public void Reset(int uptimeMinutes, int openWindowCount, int localHour, int? seed = null)
    {
        _ = localHour;
        _ = seed;
        UptimeMinutes = Math.Max(0, uptimeMinutes);
        OpenWindowCount = Math.Max(0, openWindowCount);
        Phase = ShutdownVibePhase.Ready;
        PendingAction = CrystalPowerAction.Sleep;
        CountdownRemainingSec = CountdownDurationSec;
        Headline = "Project Crystal";
        Subtitle = "Select a power action below.";
    }

    public void StartCountdown(CrystalPowerAction action)
    {
        PendingAction = action;
        Phase = ShutdownVibePhase.Countdown;
        CountdownRemainingSec = CountdownDurationSec;
        Headline = action switch
        {
            CrystalPowerAction.Sleep => "Sleep Computer?",
            CrystalPowerAction.Restart => "Restart Computer?",
            CrystalPowerAction.ExitCrystalOnly => "Exit Project Crystal?",
            _ => "Shut Down Computer?"
        };
        Subtitle = action switch
        {
            CrystalPowerAction.ExitCrystalOnly => "Windows taskbar and desktop windows will remain running normally.",
            CrystalPowerAction.Sleep => "Open apps and desktop state remain in memory while entering sleep.",
            _ => "Windows taskbar will be restored cleanly first. Cancel at any time."
        };
    }

    public CrystalPowerAction ConfirmImmediately()
    {
        Phase = ShutdownVibePhase.Executing;
        CountdownRemainingSec = 0f;
        return PendingAction;
    }

    public void CancelCountdown()
    {
        Phase = ShutdownVibePhase.Ready;
        CountdownRemainingSec = CountdownDurationSec;
        Headline = "Project Crystal";
        Subtitle = "Action cancelled. Desktop unchanged.";
    }

    public CrystalPowerAction? Tick(float dtSeconds)
    {
        if (dtSeconds <= 0f || Phase != ShutdownVibePhase.Countdown)
            return null;

        CountdownRemainingSec = MathF.Max(0f, CountdownRemainingSec - dtSeconds);
        if (CountdownRemainingSec <= 0f)
        {
            Phase = ShutdownVibePhase.Executing;
            return PendingAction;
        }

        return null;
    }
}
