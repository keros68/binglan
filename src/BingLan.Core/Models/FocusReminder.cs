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

    /// <summary>Maximum firings per cycle, including early check-ins. Zero is unlimited.</summary>
    public int RepeatTimes { get; set; }

    public bool CrossDay { get; set; }
    public int CycleDays { get; set; } = 7;
    public int CycleDayIndex { get; set; } = 1;

    // Both counters cover the current cycle. Their JSON names also serve older daily records.
    public int FiredToday { get; set; }
    public int TodayCount { get; set; }

    public DateTimeOffset? NextAt { get; set; }

    /// <summary>
    /// When it last fired and nobody has checked in since. The next firing (or the cycle boundary)
    /// books it as a miss, so a skipped check-in still leaves a row in the usage log.
    /// </summary>
    public DateTimeOffset? PendingAt { get; set; }

    public bool Paused { get; set; }

    public bool AwaitingStart { get; set; }
    public DateTimeOffset? StartPromptAt { get; set; }
    public bool StoppedForToday { get; set; }

    public string DayKey { get; set; } = string.Empty;
}
