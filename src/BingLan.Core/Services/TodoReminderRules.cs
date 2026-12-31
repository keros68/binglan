using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>An armed to-do or countdown entry whose local trigger time has been reached.</summary>
public sealed record DueTodoReminder(
    TodoWidgetState Widget,
    TodoItemState Item,
    DateTime TriggerTime);

/// <summary>One-click relative or calendar preset offered in the deadline and reminder editor.</summary>
public sealed record TodoDeadlinePreset(
    string Key,
    string Label,
    DateTime Date,
    TimeOnly? Time,
    bool EnablesReminder);

/// <summary>
/// Pure scheduling, snooze, acknowledgement, and suppression rules for to-do deadline reminders.
/// All times use local civil wall-clock <see cref="DateTime"/> values matching
/// <see cref="TodoItemState.DeadlineDate"/> and <see cref="TodoItemState.DeadlineTime"/>.
/// </summary>
public static class TodoReminderRules
{
    public static readonly TimeSpan SnoozeDuration = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan AlertDisplayDuration = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan MaxHoverDisplayDuration = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan SuppressedRecheckInterval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan MaxTimerInterval = TimeSpan.FromHours(1);
    public const int MaxToastTitleLength = 30;
    public static readonly TimeSpan MinTimerInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Whether the entry currently holds a valid armed reminder (has both date and clock time,
    /// is not an event or completed to-do, and has reminder enabled).
    /// </summary>
    public static bool HasArmedReminder(TodoItemState item) =>
        item.ReminderEnabled
        && item.Kind != TodoItemKind.Event
        && !(item.Kind == TodoItemKind.Todo && item.IsCompleted)
        && item.DeadlineDate is not null
        && item.DeadlineTime is not null;

    /// <summary>
    /// Returns the item's original local wall-clock deadline (ignoring any active snooze),
    /// or null when the item has no timed deadline.
    /// </summary>
    public static DateTime? GetOriginalDeadline(TodoItemState item) =>
        item.Kind != TodoItemKind.Event
        && item.DeadlineDate is { } date
        && item.DeadlineTime is { } time
            ? DateTime.SpecifyKind(date.Date.Add(time.ToTimeSpan()), DateTimeKind.Unspecified)
            : null;

    /// <summary>
    /// Returns the next unacknowledged local trigger time for <paramref name="item"/>,
    /// accounting for any active snooze; returns null when disarmed or already acknowledged.
    /// </summary>
    public static DateTime? GetTargetTriggerTime(TodoItemState item)
    {
        if (!HasArmedReminder(item))
        {
            return null;
        }

        var baseTrigger = DateTime.SpecifyKind(
            item.DeadlineDate!.Value.Date.Add(item.DeadlineTime!.Value.ToTimeSpan()),
            DateTimeKind.Unspecified);
        var effectiveTrigger = item.ReminderSnoozeUntil is { } snooze
            && StripKind(snooze) > baseTrigger
            ? StripKind(snooze)
            : baseTrigger;

        if (item.ReminderAcknowledgedFor is { } acknowledged
            && StripKind(acknowledged) >= effectiveTrigger)
        {
            return null;
        }

        return effectiveTrigger;
    }

    /// <summary>
    /// Collects every unacknowledged armed reminder whose trigger time is at or before
    /// <paramref name="now"/>, ordered earliest first.
    /// </summary>
    public static IReadOnlyList<DueTodoReminder> CollectDueReminders(
        IEnumerable<TodoWidgetState> widgets,
        DateTime now)
    {
        var civilNow = StripKind(now);
        var due = new List<DueTodoReminder>();
        foreach (var widget in widgets)
        {
            foreach (var item in widget.Items)
            {
                if (GetTargetTriggerTime(item) is { } trigger && trigger <= civilNow)
                {
                    due.Add(new DueTodoReminder(widget, item, trigger));
                }
            }
        }
        due.Sort((left, right) => left.TriggerTime.CompareTo(right.TriggerTime));
        return due;
    }

    /// <summary>
    /// Returns the earliest pending trigger time across all widgets that is strictly after
    /// <paramref name="now"/>, or <paramref name="now"/> if at least one reminder is already due.
    /// Returns null when no reminders are armed.
    /// </summary>
    public static DateTime? GetNextTriggerTime(
        IEnumerable<TodoWidgetState> widgets,
        DateTime now,
        Func<Guid, DateTime, bool>? isDeferred = null)
    {
        var civilNow = StripKind(now);
        DateTime? earliest = null;
        foreach (var widget in widgets)
        {
            foreach (var item in widget.Items)
            {
                if (GetTargetTriggerTime(item) is not { } trigger)
                {
                    continue;
                }
                if (trigger <= civilNow)
                {
                    if (isDeferred is not null && isDeferred(item.Id, trigger))
                    {
                        continue;
                    }
                    return civilNow;
                }
                if (earliest is null || trigger < earliest.Value)
                {
                    earliest = trigger;
                }
            }
        }
        return earliest;
    }

    /// <summary>
    /// Computes the next dynamic timer interval until the earliest armed reminder, bounded
    /// between <see cref="MinTimerInterval"/> and <see cref="MaxTimerInterval"/> so idle state
    /// avoids high-frequency polling while staying resilient to clock changes. When
    /// <paramref name="hasSuppressed"/> is true (for example suppressed by Windows Focus Assist
    /// which has no OS unblock event), caps the recheck interval at <see cref="SuppressedRecheckInterval"/>.
    /// </summary>
    public static TimeSpan? ComputeNextTimerDelay(
        IEnumerable<TodoWidgetState> widgets,
        DateTime now,
        Func<Guid, DateTime, bool>? isDeferred = null,
        bool hasSuppressed = false)
    {
        if (GetNextTriggerTime(widgets, now, isDeferred) is not { } next)
        {
            return hasSuppressed ? SuppressedRecheckInterval : null;
        }
        var remaining = next - StripKind(now);
        if (remaining <= MinTimerInterval)
        {
            return MinTimerInterval;
        }
        var cap = hasSuppressed ? SuppressedRecheckInterval : MaxTimerInterval;
        return remaining > cap ? cap : remaining;
    }

    /// <summary>
    /// Marks <paramref name="expectedTrigger"/> as acknowledged and clears any pending snooze,
    /// only when the item's current trigger still matches <paramref name="expectedTrigger"/>.
    /// This prevents a stale toast from accidentally acknowledging a newly rescheduled deadline.
    /// </summary>
    public static bool Acknowledge(TodoItemState item, DateTime expectedTrigger)
    {
        var expected = StripKind(expectedTrigger);
        if (GetTargetTriggerTime(item) is not { } live || live != expected)
        {
            return false;
        }
        item.ReminderAcknowledgedFor = expected;
        item.ReminderSnoozeUntil = null;
        return true;
    }

    /// <summary>
    /// Marks reminders that came due while the app was closed as handled, so a launch never
    /// opens with a backlog. The entries still read as overdue on their card.
    /// </summary>
    public static bool SkipMissed(IEnumerable<TodoWidgetState> widgets, DateTime now)
    {
        var changed = false;
        foreach (var entry in CollectDueReminders(widgets, now))
        {
            changed |= Acknowledge(entry.Item, entry.TriggerTime);
        }
        return changed;
    }

    /// <summary>Whether no input arrived between two last-input ticks; unknown ticks count as attended.</summary>
    public static bool WasUnattended(uint? inputBefore, uint? inputNow) =>
        inputBefore is { } before && inputNow is { } now && before == now;

    /// <summary>
    /// Whether saving would arm a reminder in the past. Re-saving an unchanged, already armed
    /// entry stays allowed so other fields can still be edited.
    /// </summary>
    public static bool IsNewReminderInPast(TodoItemState item, DateTime date, TimeOnly time, DateTime now) =>
        date.Date.Add(time.ToTimeSpan()) <= StripKind(now)
        && !(item.ReminderEnabled && item.DeadlineDate == date.Date && item.DeadlineTime == time);

    /// <summary>One-line entry title for a merged toast, short enough that the buttons stay on screen.</summary>
    public static string ToastTitle(string? text)
    {
        var title = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (title.Length == 0)
        {
            return "未命名提醒";
        }
        var elements = new System.Globalization.StringInfo(title);
        return elements.LengthInTextElements <= MaxToastTitleLength
            ? title
            : elements.SubstringByTextElements(0, MaxToastTitleLength) + "…";
    }

    /// <summary>
    /// Snoozes an armed reminder by <paramref name="duration"/> (default 10 minutes).
    /// When <paramref name="expectedTrigger"/> is specified, ignores the request if the item
    /// has already been rescheduled to a different trigger time.
    /// </summary>
    public static DateTime? Snooze(
        TodoItemState item,
        DateTime now,
        TimeSpan? duration = null,
        DateTime? expectedTrigger = null)
    {
        if (!HasArmedReminder(item))
        {
            return null;
        }
        if (expectedTrigger is { } expected
            && (GetTargetTriggerTime(item) is not { } live || live != StripKind(expected)))
        {
            return null;
        }
        var span = duration is { } custom && custom > TimeSpan.Zero ? custom : SnoozeDuration;
        var civilNow = TruncateToSeconds(StripKind(now));
        var target = civilNow + span;
        var baseTrigger = DateTime.SpecifyKind(
            item.DeadlineDate!.Value.Date.Add(item.DeadlineTime!.Value.ToTimeSpan()),
            DateTimeKind.Unspecified);
        if (target <= baseTrigger)
        {
            target = baseTrigger + span;
        }
        item.ReminderSnoozeUntil = target;
        if (item.ReminderAcknowledgedFor is { } ack && StripKind(ack) >= target)
        {
            item.ReminderAcknowledgedFor = null;
        }
        return target;
    }

    /// <summary>
    /// Enforces reminder invariants on load or edit: events, completed to-dos, and entries
    /// without a timed deadline cannot hold an active reminder or pending snooze.
    /// </summary>
    public static void Normalize(TodoWidgetState widget)
    {
        foreach (var item in widget.Items)
        {
            if (item.Kind == TodoItemKind.Event || item.DeadlineDate is null || item.DeadlineTime is null)
            {
                item.ReminderEnabled = false;
                item.ReminderSound = false;
                item.ReminderSnoozeUntil = null;
                item.ReminderAcknowledgedFor = null;
            }
            else if (item.Kind == TodoItemKind.Todo && item.IsCompleted
                && item.ReminderSnoozeUntil is { } snooze
                && StripKind(snooze) <= StripKind(DateTime.Now))
            {
                item.ReminderSnoozeUntil = null;
            }
        }
    }

    /// <summary>
    /// Suppresses topmost corner alerts while fullscreen apps, BingLan Game Mode / muted alerts,
    /// or Windows Focus Assist / DND are active.
    /// </summary>
    public static bool ShouldSuppressAlert(
        bool fullScreenInFront,
        bool trueFullScreenInFront,
        bool quietMode,
        UserNotificationState notificationState) =>
        fullScreenInFront
        || trueFullScreenInFront
        || quietMode
        || FocusAssistantRules.IsSuppressedByUserNotificationState(notificationState);

    /// <summary>
    /// Whether an audible chime may play for a due reminder under the current quiet/DND gates.
    /// </summary>
    public static bool ShouldAllowSound(
        bool soundEnabled,
        bool fullScreenInFront,
        bool trueFullScreenInFront,
        bool quietMode,
        UserNotificationState notificationState) =>
        soundEnabled
        && !ShouldSuppressAlert(fullScreenInFront, trueFullScreenInFront, quietMode, notificationState);

    /// <summary>
    /// Builds the two rows of one-click presets for the deadline and reminder popup:
    /// relative timed alarms first, calendar dates second.
    /// </summary>
    public static (IReadOnlyList<TodoDeadlinePreset> TimedPresets, IReadOnlyList<TodoDeadlinePreset> DatePresets)
        BuildQuickPresets(DateTime now)
    {
        var civilNow = StripKind(now);
        // Round relative presets to whole minutes so the HH:mm box matches the trigger cleanly.
        var minuteBase = new DateTime(
            civilNow.Year, civilNow.Month, civilNow.Day, civilNow.Hour, civilNow.Minute, 0,
            DateTimeKind.Unspecified);

        var plus15 = minuteBase.AddMinutes(15);
        var plus30 = minuteBase.AddMinutes(30);
        var plus60 = minuteBase.AddHours(1);

        var today18 = civilNow.Date.AddHours(18);
        TodoDeadlinePreset eveningOrMorning;
        if (civilNow < today18.AddMinutes(-15))
        {
            eveningOrMorning = new("today-18", "今天 18:00", today18.Date, new TimeOnly(18, 0), true);
        }
        else
        {
            var tomorrow09 = civilNow.Date.AddDays(1);
            eveningOrMorning = new("tomorrow-09", "明天 09:00", tomorrow09, new TimeOnly(9, 0), true);
        }

        IReadOnlyList<TodoDeadlinePreset> timed =
        [
            new("plus-15m", "15分后", plus15.Date, TimeOnly.FromDateTime(plus15), true),
            new("plus-30m", "30分后", plus30.Date, TimeOnly.FromDateTime(plus30), true),
            new("plus-1h", "1小时后", plus60.Date, TimeOnly.FromDateTime(plus60), true),
            eveningOrMorning
        ];

        var today = civilNow.Date;
        var daysUntilNextMonday = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        if (daysUntilNextMonday == 0)
        {
            daysUntilNextMonday = 7;
        }
        IReadOnlyList<TodoDeadlinePreset> dates =
        [
            new("today", "今天", today, null, false),
            new("tomorrow", "明天", today.AddDays(1), null, false),
            new("plus-3d", "3天后", today.AddDays(3), null, false),
            new("next-mon", "下周一", today.AddDays(daysUntilNextMonday), null, false)
        ];

        return (timed, dates);
    }

    private static DateTime StripKind(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Unspecified);

    private static DateTime TruncateToSeconds(DateTime value) =>
        new(value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second, DateTimeKind.Unspecified);
}
