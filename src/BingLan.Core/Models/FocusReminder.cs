namespace BingLan.Core.Models;

/// <summary>
/// One repeating reminder on the focus card's third tab: a name of its own, its own cycle length
/// and its own next due instant, so several reminders (喝水、起身活动、远眺) run side by side.
/// </summary>
public sealed class FocusReminder
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = string.Empty;

    public int IntervalMinutes { get; set; } = 45;

    /// <summary>
    /// How many times a day this reminder may fire; 0 means it never stops. The loop resets at
    /// local midnight, together with <see cref="FiredToday"/>.
    /// </summary>
    public int RepeatTimes { get; set; }

    /// <summary>How many times it has already fired in the current cycle, so the loop can end.</summary>
    public int FiredToday { get; set; }

    /// <summary>When this reminder is next due; null while it is paused, waiting for a start, or exhausted for today.</summary>
    public DateTimeOffset? NextAt { get; set; }

    /// <summary>
    /// When it last fired and nobody has checked in since. The next firing (or the day's rollover)
    /// books it as a miss, so a skipped check-in still leaves a row in the usage log.
    /// </summary>
    public DateTimeOffset? PendingAt { get; set; }

    public bool Paused { get; set; }

    /// <summary>
    /// True when the loop is sitting idle and only a click on the card's button starts it: after a
    /// night in the quiet window, or on a new day. Nothing counts down on its own in this state.
    /// </summary>
    public bool AwaitingStart { get; set; }

    /// <summary>
    /// When the card should nudge the user that a parked loop is waiting for its 开始 — the first
    /// morning of a new day, or the end of the quiet window. Null once the nudge has been given or
    /// the loop is running again, so the morning reminder only ever rings once.
    /// </summary>
    public DateTimeOffset? StartPromptAt { get; set; }

    public int TodayCount { get; set; }

    /// <summary>
    /// How many times in a row the last check-ins were taken back. A check-in, a firing or a fresh
    /// start clears it; the card asks whether to restart the whole reminder once it reaches three.
    /// </summary>
    public int UndoStreak { get; set; }

    /// <summary>
    /// How many times in a row the pause button was pressed without resuming in between. Pressing it
    /// three times is read as "stop this reminder for now", and the card asks before shutting it down.
    /// </summary>
    public int PauseStreak { get; set; }

    public string DayKey { get; set; } = string.Empty;

    /// <summary>
    /// True when this reminder carries its counters and its schedule across midnight for
    /// <see cref="CycleDays"/> days; false (the default) settles every night and waits for a manual
    /// start the next morning. It is a per-reminder choice: 喝水 can run on a weekly cycle while
    /// 起身活动 still settles daily.
    /// </summary>
    public bool CrossDay { get; set; }

    /// <summary>
    /// Length of this reminder's cycle in days. Only read while <see cref="CrossDay"/> is on, and
    /// clamped to <see cref="FocusAssistantRules.MinReminderCycleDays"/>–<see cref="FocusAssistantRules.MaxReminderCycleDays"/>.
    /// </summary>
    public int CycleDays { get; set; } = FocusAssistantRules.DefaultReminderCycleDays;

    /// <summary>
    /// 1-based day inside the reminder's cycle. It only moves past 1 while <see cref="CrossDay"/> is
    /// on; on the last day the cycle settles and the next day starts over at 1.
    /// </summary>
    public int CycleDayIndex { get; set; } = 1;
}
