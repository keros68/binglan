using System.Globalization;

namespace BingLan.Core.Models;

/// <summary>Which timer the focus card is showing; the three run side by side in the state.</summary>
public enum FocusCardMode
{
    Countdown = 0,
    Pomodoro = 1,
    Reminder = 2
}

public enum PomodoroPhase
{
    Focus = 0,
    ShortBreak = 1,
    LongBreak = 2
}

/// <summary>
/// Everything the focus card remembers between restarts: the one-shot countdown, the pomodoro
/// cycle and the repeating reminders. All times are stored as absolute instants so a suspend or a
/// restart cannot make a running timer drift; a paused timer instead keeps its remaining seconds.
/// </summary>
public sealed class FocusAssistantState
{
    public FocusCardMode Mode { get; set; } = FocusCardMode.Countdown;

    /// <summary>Play the Windows "asterisk" sound when a timer reaches zero; the card still pulses.</summary>
    public bool AlertSound { get; set; } = true;

    /// <summary>Breathe the card's edge and digits when a timer reaches zero.</summary>
    public bool AlertGlow { get; set; } = true;

    /// <summary>
    /// Which colour the alert glow uses, as a palette key ("red", "orange", …). Stored as a key so
    /// an unknown value falls back to the default instead of producing an invisible glow.
    /// </summary>
    public string AlertGlowColor { get; set; } = "orange";

    /// <summary>
    /// Lift the card above other windows for a few seconds at zero. It never takes focus; it is the
    /// only way the card is seen at all while a maximized window covers the desktop.
    /// </summary>
    public bool AlertTopMost { get; set; } = true;

    // ---- Countdown ----
    public int CountdownSeconds { get; set; } = 25 * 60;
    public DateTimeOffset? CountdownEndsAt { get; set; }
    public int CountdownRemainingSeconds { get; set; } = 25 * 60;
    public bool CountdownRunning { get; set; }
    public bool CountdownLoop { get; set; }
    public string CountdownTaskName { get; set; } = string.Empty;

    // ---- Pomodoro ----
    public int FocusMinutes { get; set; } = 25;
    public int ShortBreakMinutes { get; set; } = 5;
    public int LongBreakMinutes { get; set; } = 15;
    public int LongBreakEvery { get; set; } = 4;
    public PomodoroPhase Phase { get; set; } = PomodoroPhase.Focus;
    public DateTimeOffset? PhaseEndsAt { get; set; }
    public int PhaseRemainingSeconds { get; set; } = 25 * 60;
    public bool PhaseRunning { get; set; }
    public int CompletedInCycle { get; set; }
    public string TaskName { get; set; } = string.Empty;
    public int TodayPomodoros { get; set; }
    public int TodayFocusMinutes { get; set; }
    public string PomodoroDayKey { get; set; } = string.Empty;

    // ---- Repeating reminders ----
    /// <summary>Every repeating reminder; the card shows one at a time, picked by index.</summary>
    public List<FocusReminder> Reminders { get; set; } = [];

    public int ActiveReminderIndex { get; set; }

    /// <summary>
    /// Honour the shared quiet window (22:00–08:00) for reminders. On by default, so an upgraded
    /// state file and a fresh install both start silent at night; the switch turns it off.
    /// </summary>
    public bool QuietHoursEnabled { get; set; } = true;

    // ---- Usage log ----
    /// <summary>Finished runs of the three timers; exported one kind at a time from the settings.</summary>
    public List<FocusUsageEntry> Usage { get; set; } = [];
}
