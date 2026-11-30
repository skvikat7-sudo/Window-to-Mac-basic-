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
    Greeting = 0,
    Dodging1 = 1,
    Dodging2 = 2,
    Countdown = 3,
    Executing = 4
}

public sealed class ShutdownVibeController
{
    public const float HoldThresholdSec = 0.72f;
    public const float CountdownDurationSec = 3.0f;

    private int _uptimeMinutes;
    private int _openWindowCount;
    private int _variantSeed;

    public ShutdownVibePhase Phase { get; private set; } = ShutdownVibePhase.Greeting;
    public CrystalPowerAction PendingAction { get; private set; } = CrystalPowerAction.Shutdown;
    public float DodgeTargetOffset { get; private set; }
    public float HoldProgress01 { get; private set; }
    public float CountdownRemainingSec { get; private set; }
    public string MoodTag { get; private set; } = "VIBE CHECK";
    public string Headline { get; private set; } = "Pull the Plug?";
    public string Subtitle { get; private set; } = "Just checking if you're really ready to log off.";
    public string PrimaryButtonText { get; private set; } = "🔌 Pull the Plug";
    public float PanicLevel01 { get; private set; }

    public void Reset(int uptimeMinutes, int openWindowCount, int localHour, int? seed = null)
    {
        _uptimeMinutes = Math.Max(0, uptimeMinutes);
        _openWindowCount = Math.Max(0, openWindowCount);
        _variantSeed = Math.Abs(seed ?? Environment.TickCount);

        Phase = ShutdownVibePhase.Greeting;
        PendingAction = CrystalPowerAction.Shutdown;
        DodgeTargetOffset = 0f;
        HoldProgress01 = 0f;
        CountdownRemainingSec = CountdownDurationSec;
        PanicLevel01 = 0f;
        ApplyGreetingCopy(localHour);
    }

    private void ApplyGreetingCopy(int localHour)
    {
        MoodTag = $"UPTIME {FormatUptime(_uptimeMinutes)} • {_openWindowCount} OPEN";

        if (localHour >= 23 || localHour < 5)
        {
            Headline = "Past Midnight Crew Checking Out?";
            Subtitle = "Your GPU has carried enough quests today. Hydration check before bed?";
        }
        else if (_uptimeMinutes < 15)
        {
            Headline = "Leaving After 10 Minutes?!";
            Subtitle = "PC barely finished warming up its fans. Bold move ngl.";
        }
        else if (_openWindowCount >= 5)
        {
            Headline = $"Tuck All {_openWindowCount} Apps Into Bed?";
            Subtitle = "Hope you hit Ctrl+S somewhere in there—or we ballin' dangerously.";
        }
        else if (_variantSeed % 2 == 0)
        {
            Headline = "Time to Unplug the Vibes?";
            Subtitle = "Shutting down clears +1000 aura until your next boot chime.";
        }
        else
        {
            Headline = "Ready to Power Down Everything?";
            Subtitle = $"Running smoothly for {FormatUptime(_uptimeMinutes)}. Say the word, boss.";
        }

        PrimaryButtonText = (_variantSeed % 3) switch
        {
            0 => "🔌 Pull the Plug (Shut Down)",
            1 => "💥 Send It to Sleep Forever",
            _ => "🪩 End Tonight's Vibes"
        };
    }

    public bool OnPrimaryClicked()
    {
        HoldProgress01 = 0f;
        switch (Phase)
        {
            case ShutdownVibePhase.Greeting:
                Phase = ShutdownVibePhase.Dodging1;
                DodgeTargetOffset = 1f;
                PanicLevel01 = 0.42f;
                MoodTag = "HOLD ON A SEC";
                Headline = "😳 Wait fr?! No Backsies Warning!";
                Subtitle = _openWindowCount > 0
                    ? $"All {_openWindowCount} open windows just started sweating nervously..."
                    : "Are your unsaved docs emotionally prepared for this?";
                PrimaryButtonText = "👉 Yes I Mean It! (Catch Me)";
                return false;

            case ShutdownVibePhase.Dodging1:
                Phase = ShutdownVibePhase.Dodging2;
                DodgeTargetOffset = -1f;
                PanicLevel01 = 0.78f;
                MoodTag = "FINAL VIBE CHECK";
                Headline = "🥺 One Last Dramatic Pause...";
                Subtitle = "Alright alright, next tap (or hold) arms the actual shutdown countdown!";
                PrimaryButtonText = "⚡ Arm Shutdown Countdown!";
                return false;

            case ShutdownVibePhase.Dodging2:
                StartCountdown(CrystalPowerAction.Shutdown);
                return false;

            case ShutdownVibePhase.Countdown:
                Phase = ShutdownVibePhase.Executing;
                CountdownRemainingSec = 0f;
                return true;

            default:
                return false;
        }
    }

    public void StartCountdown(CrystalPowerAction action)
    {
        PendingAction = action;
        Phase = ShutdownVibePhase.Countdown;
        DodgeTargetOffset = 0f;
        HoldProgress01 = 0f;
        CountdownRemainingSec = CountdownDurationSec;
        PanicLevel01 = 1f;
        MoodTag = action switch
        {
            CrystalPowerAction.Restart => "REBOOTING VIBES",
            CrystalPowerAction.Sleep => "POWER NAP INCOMING",
            _ => "GOODNIGHT PC"
        };
        Headline = action switch
        {
            CrystalPowerAction.Restart => "🔄 Fresh Restart in Progress...",
            CrystalPowerAction.Sleep => "😴 Tucking System Into Sleep...",
            _ => "⚡ Pulling the Plug in 3... 2... 1..."
        };
        Subtitle = "Restoring Windows taskbar safely first — tap Cancel if you panicked!";
        PrimaryButtonText = "⚡ Send It Now!";
    }

    public void CancelCountdown()
    {
        Phase = ShutdownVibePhase.Greeting;
        DodgeTargetOffset = 0f;
        HoldProgress01 = 0f;
        CountdownRemainingSec = CountdownDurationSec;
        PanicLevel01 = 0.1f;
        MoodTag = "CRISIS AVERTED";
        Headline = "🪩 Nice Save! Vibes Restored.";
        Subtitle = "Phew. Your desktop lives to grind another hour.";
        PrimaryButtonText = "🔌 Pull the Plug (Shut Down)";
    }

    /// <summary>
    /// Advances hold-to-commit and countdown timers cleanly. Returns the power action once ready to execute.
    /// </summary>
    public CrystalPowerAction? Tick(float dtSeconds, bool isPrimaryHeld)
    {
        if (dtSeconds <= 0f) return null;

        if (Phase == ShutdownVibePhase.Countdown)
        {
            CountdownRemainingSec = MathF.Max(0f, CountdownRemainingSec - dtSeconds);
            if (CountdownRemainingSec <= 0f)
            {
                Phase = ShutdownVibePhase.Executing;
                return PendingAction;
            }
            return null;
        }

        if (Phase is ShutdownVibePhase.Greeting or ShutdownVibePhase.Dodging1 or ShutdownVibePhase.Dodging2)
        {
            if (isPrimaryHeld)
            {
                HoldProgress01 = MathF.Min(1f, HoldProgress01 + dtSeconds / HoldThresholdSec);
                PanicLevel01 = MathF.Max(PanicLevel01, HoldProgress01 * 0.95f);
                if (HoldProgress01 >= 1f)
                    StartCountdown(CrystalPowerAction.Shutdown);
            }
            else if (HoldProgress01 > 0f)
            {
                HoldProgress01 = MathF.Max(0f, HoldProgress01 - dtSeconds * 2.5f);
            }
        }

        return null;
    }

    private static string FormatUptime(int totalMinutes)
    {
        if (totalMinutes < 60) return $"{Math.Max(1, totalMinutes)}m";
        int h = totalMinutes / 60;
        int m = totalMinutes % 60;
        return m == 0 ? $"{h}h" : $"{h}h {m}m";
    }
}
