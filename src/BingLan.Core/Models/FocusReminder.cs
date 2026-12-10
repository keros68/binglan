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

    /// <summary>How many times it has already fired today, so the day's loop can end.</summary>
    public int FiredToday { get; set; }

    /// <summary>When this reminder is next due; null while it is paused or exhausted for today.</summary>
    public DateTimeOffset? NextAt { get; set; }

    /// <summary>
    /// When it last fired and nobody has checked in since. The next firing (or the day's rollover)
    /// books it as a miss, so a skipped check-in still leaves a row in the usage log.
    /// </summary>
    public DateTimeOffset? PendingAt { get; set; }

    public bool Paused { get; set; }

    /// <summary>
    /// True when the loop is sitting idle and only the card's "开始" starts it: after a cycle that
    /// would end in the quiet window, or on a new day. Nothing counts down on its own in this state.
    /// </summary>
    public bool AwaitingStart { get; set; }

    public int TodayCount { get; set; }

    public string DayKey { get; set; } = string.Empty;
}
