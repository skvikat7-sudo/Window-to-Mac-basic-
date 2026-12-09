namespace ProjectCrystal.Core.Power;

public enum CrystalPowerAction { Shutdown, Restart, Sleep, ExitCrystalOnly }

public sealed class PowerConfirmation
{
    public CrystalPowerAction? Pending { get; private set; }
    public const int CountdownSeconds = 3;
    private long _deadline;
    private readonly TimeProvider _clock;

    public PowerConfirmation(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    public void Confirm(CrystalPowerAction action)
    {
        if (Pending.HasValue) return;
        Pending = action;
        _deadline = _clock.GetTimestamp() + CountdownSeconds * _clock.TimestampFrequency;
    }

    public int RemainingSeconds => (int)Math.Clamp(Math.Ceiling((_deadline - _clock.GetTimestamp()) /
        (double)_clock.TimestampFrequency), 0, CountdownSeconds);

    public void Cancel() => Pending = null;

    public CrystalPowerAction? TakeDueAction()
    {
        if (RemainingSeconds > 0) return null;
        var action = Pending;
        Cancel();
        return action;
    }
}
