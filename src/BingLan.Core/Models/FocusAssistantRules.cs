using System.Globalization;

namespace BingLan.Core.Models;

/// <summary>
/// Timer arithmetic, countdown / pomodoro / reminder state machine, alert-elevation suppression
/// policy, and idle timer scheduling rules. Kept free of any UI or Win32 dependencies so the card
/// only renders what these rules decide.
/// </summary>
public static class FocusAssistantRules
{
    public const int DefaultCountdownSeconds = 25 * 60;
    public const int MinCountdownSeconds = 5;
    public const int MaxCountdownSeconds = 99 * 3600;
    public const int MinIntervalMinutes = 5;
    public const int MaxIntervalMinutes = 180;

    // A local date alone cannot distinguish a clock correction from a temporary rollback.
    // Keep the last counted date for short reversals, including a two-step date correction.
    private const int ClockRollbackGraceDays = 2;
    public const int MaxReminders = 8;

    /// <summary>Longest reminder name the card can show without ellipsising.</summary>
    public const int MaxReminderNameLength = 12;

    /// <summary>Most times a reminder may fire in one cycle; 0 in the state means "no limit".</summary>
    public const int MaxRepeatTimes = 99;
    public const int MaxReminderCycleDays = 30;

    /// <summary>The usage-log wording for a reminder answered after it went off.</summary>
    public const string CheckInPhase = "打卡";

    /// <summary>The usage-log wording for a firing that was never checked in.</summary>
    public const string MissedCheckInPhase = "未打卡";

    /// <summary>The usage-log wording for a check-in pressed before the reminder was due.</summary>
    public const string EarlyCheckInPhase = "提前打卡";

    /// <summary>The usage-log wording for taking a check-in back, stamped with the undo's own time.</summary>
    public const string UndoCheckInPhase = "撤销打卡";

    /// <summary>The quiet window's bounds (22:00–08:00), fixed and shown in the settings description.</summary>
    public const int QuietStartHour = 22;

    public const int QuietEndHour = 8;

    public const string DefaultAlertGlowColor = "orange";

    /// <summary>Maximum duration for temporary non-activating alert elevation when opted in.</summary>
    public static readonly TimeSpan AlertLiftDuration = TimeSpan.FromSeconds(8d);

    /// <summary>Maximum duration the alert glow breathes before resting on the static hint text.</summary>
    public static readonly TimeSpan AlertBreathDuration = TimeSpan.FromMinutes(5d);

    /// <summary>Clamps every stored value into range and repairs missing or inconsistent timer state.</summary>
    public static void Normalize(FocusAssistantState state) => Normalize(state, DateTimeOffset.Now);

    /// <summary>Deterministic overload of <see cref="Normalize(FocusAssistantState)"/> for testing.</summary>
    public static void Normalize(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);

        // A zeroed or missing length means "never set", so it falls back to the 25-minute default
        // rather than turning the timer into a one-second blink.
        state.CountdownSeconds = state.CountdownSeconds <= 0
            ? DefaultCountdownSeconds
            : Math.Clamp(state.CountdownSeconds, MinCountdownSeconds, MaxCountdownSeconds);
        if (state.CountdownRemainingSeconds < 0 || state.CountdownRemainingSeconds > MaxCountdownSeconds)
        {
            state.CountdownRemainingSeconds = Math.Max(0, state.CountdownSeconds);
        }
        if (state.CountdownRunning && state.CountdownEndsAt is null)
        {
            state.CountdownRunning = false;
        }
        state.CountdownTaskName ??= string.Empty;

        state.FocusMinutes = Math.Clamp(state.FocusMinutes, 1, 180);
        state.ShortBreakMinutes = Math.Clamp(state.ShortBreakMinutes, 1, 60);
        state.LongBreakMinutes = Math.Clamp(state.LongBreakMinutes, 1, 120);
        state.LongBreakEvery = Math.Clamp(state.LongBreakEvery, 2, 12);
        state.CompletedInCycle = Math.Clamp(state.CompletedInCycle, 0, state.LongBreakEvery);
        state.PhaseRemainingSeconds = Math.Clamp(state.PhaseRemainingSeconds, 0, MaxCountdownSeconds);
        if (state.PhaseRunning && state.PhaseEndsAt is null)
        {
            state.PhaseRunning = false;
        }
        if (!Enum.IsDefined(state.Phase))
        {
            state.Phase = PomodoroPhase.Focus;
        }
        if (!Enum.IsDefined(state.Mode))
        {
            state.Mode = FocusCardMode.Countdown;
        }
        state.AlertGlowColor = string.IsNullOrWhiteSpace(state.AlertGlowColor)
            ? DefaultAlertGlowColor
            : state.AlertGlowColor.Trim().ToLowerInvariant();
        state.TaskName ??= string.Empty;
        SetNormalizedDayKey(state, now);
        ClampDailyCounters(state);
        NormalizeReminders(state, now);
        state.Usage ??= [];
        state.Usage.RemoveAll(entry => entry is null);
        FocusUsageRules.Trim(state);

        // One "today" bucket: reset the counters and the reminder schedule when the day rolled over.
        EnsureDay(state, now);
    }

    /// <summary>
    /// Repairs the reminder list: at least one entry, no more than <see cref="MaxReminders"/>,
    /// usable names, valid ids and clamped intervals.
    /// </summary>
    public static void NormalizeReminders(FocusAssistantState state) =>
        NormalizeReminders(state, DateTimeOffset.Now);

    public static void NormalizeReminders(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.Reminders ??= [];
        if (state.Reminders.Count == 0)
        {
            // The card always lists one reminder; the starter one waits until the user starts
            // it, so a card used only for the countdown or pomodoro never fires it.
            state.Reminders.Add(new FocusReminder
            {
                Name = "喝水",
                IntervalMinutes = 45,
                DayKey = DayKey(now),
                Paused = true
            });
        }
        if (state.Reminders.Count > MaxReminders)
        {
            state.Reminders.RemoveRange(MaxReminders, state.Reminders.Count - MaxReminders);
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < state.Reminders.Count; index++)
        {
            var reminder = state.Reminders[index];
            if (reminder is null)
            {
                reminder = new FocusReminder();
                state.Reminders[index] = reminder;
            }
            if (string.IsNullOrWhiteSpace(reminder.Id) || !seenIds.Add(reminder.Id))
            {
                reminder.Id = Guid.NewGuid().ToString("N");
                seenIds.Add(reminder.Id);
            }
            reminder.Name = (reminder.Name ?? string.Empty).Trim();
            if (reminder.Name.Length == 0)
            {
                reminder.Name = $"提醒 {index + 1}";
            }
            if (reminder.Name.Length > MaxReminderNameLength)
            {
                reminder.Name = reminder.Name[..MaxReminderNameLength];
            }
            reminder.IntervalMinutes = Math.Clamp(reminder.IntervalMinutes, MinIntervalMinutes, MaxIntervalMinutes);
            reminder.RepeatTimes = Math.Clamp(reminder.RepeatTimes, 0, MaxRepeatTimes);
            reminder.CycleDays = Math.Clamp(reminder.CycleDays, 1, MaxReminderCycleDays);
            reminder.CycleDayIndex = Math.Clamp(reminder.CycleDayIndex, 1, CycleLength(reminder));
            reminder.FiredToday = Math.Clamp(reminder.FiredToday, 0, 9999);
            reminder.TodayCount = Math.Clamp(reminder.TodayCount, 0, 9999);
            DiscardFutureFiring(reminder, now);
            // Only a running loop carries a due instant; a used-up loop waits for its next cycle.
            if (reminder.Paused || reminder.AwaitingStart || IsReminderExhausted(reminder))
            {
                reminder.NextAt = null;
            }
            if (reminder.Paused)
            {
                reminder.AwaitingStart = false;
                reminder.StoppedForToday = false;
            }
            if (!reminder.AwaitingStart || reminder.StoppedForToday)
            {
                reminder.StartPromptAt = null;
            }
            if (!IsDayKey(reminder.DayKey))
            {
                reminder.DayKey = DayKey(now);
            }
        }

        state.ActiveReminderIndex = Math.Clamp(state.ActiveReminderIndex, 0, state.Reminders.Count - 1);
    }

    /// <summary>Adds a reminder and makes it the one the card shows.</summary>
    public static FocusReminder AddReminder(FocusAssistantState state, DateTimeOffset now, string? name = null)
    {
        NormalizeReminders(state, now);
        if (state.Reminders.Count >= MaxReminders)
        {
            return state.Reminders[state.ActiveReminderIndex];
        }

        var trimmed = string.IsNullOrWhiteSpace(name) ? $"提醒 {state.Reminders.Count + 1}" : name.Trim();
        if (trimmed.Length > MaxReminderNameLength)
        {
            trimmed = trimmed[..MaxReminderNameLength];
        }
        var reminder = new FocusReminder
        {
            Name = trimmed,
            IntervalMinutes = 45,
            DayKey = DayKey(now)
        };
        state.Reminders.Add(reminder);
        // Adding a reminder is a manual act: it starts counting right away, unless its first
        // cycle would end in the quiet window.
        ScheduleNext(state, reminder, now);
        state.ActiveReminderIndex = state.Reminders.Count - 1;
        return reminder;
    }

    /// <summary>Drops a reminder; the list never shrinks below one entry.</summary>
    public static void RemoveReminder(FocusAssistantState state, DateTimeOffset now, string reminderId)
    {
        NormalizeReminders(state, now);
        if (state.Reminders.Count <= 1)
        {
            return;
        }
        var index = state.Reminders.FindIndex(item => string.Equals(item.Id, reminderId, StringComparison.Ordinal));
        if (index < 0)
        {
            return;
        }
        SettlePendingReminder(state, state.Reminders[index]);
        state.Reminders.RemoveAt(index);
        if (state.ActiveReminderIndex >= state.Reminders.Count)
        {
            state.ActiveReminderIndex = state.Reminders.Count - 1;
        }
    }

    /// <summary>The reminder the card is showing, or null when the list is somehow empty.</summary>
    public static FocusReminder? ActiveReminder(FocusAssistantState state)
    {
        if (state.Reminders is not { Count: > 0 })
        {
            return null;
        }
        var index = Math.Clamp(state.ActiveReminderIndex, 0, state.Reminders.Count - 1);
        return state.Reminders[index];
    }

    private static void SetNormalizedDayKey(FocusAssistantState state, DateTimeOffset now)
    {
        if (!IsDayKey(state.PomodoroDayKey))
        {
            state.PomodoroDayKey = DayKey(now);
        }
    }

    private static void ClampDailyCounters(FocusAssistantState state)
    {
        state.TodayPomodoros = Math.Clamp(state.TodayPomodoros, 0, 24 * 60);
        state.TodayFocusMinutes = Math.Clamp(state.TodayFocusMinutes, 0, 24 * 60);
    }

    private static bool IsDayKey(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    public static string DayKey(DateTimeOffset now) => now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static int CycleLength(FocusReminder reminder) =>
        reminder.CrossDay ? Math.Clamp(reminder.CycleDays, 1, MaxReminderCycleDays) : 1;

    private static bool DiscardFutureFiring(FocusReminder reminder, DateTimeOffset now)
    {
        // Allow a small clock correction without logging a missed firing in the future.
        if (reminder.PendingAt is not { } firedAt || firedAt <= now.AddMinutes(5)) return false;
        reminder.PendingAt = null;
        return true;
    }

    public static bool EnsureDay(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        var key = DayKey(now);
        var lastObservedDay = state.PomodoroDayKey;
        var changed = lastObservedDay != key;
        if (changed)
        {
            state.PomodoroDayKey = key;
            state.TodayPomodoros = 0;
            state.TodayFocusMinutes = 0;
        }

        foreach (var reminder in state.Reminders ?? [])
        {
            if (reminder is null) continue;
            var removedFutureFiring = DiscardFutureFiring(reminder, now);
            changed |= removedFutureFiring;
            if (reminder.DayKey == key && !removedFutureFiring) continue;
            var elapsed = DateOnly.TryParseExact(reminder.DayKey, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var previous)
                ? DateOnly.FromDateTime(now.Date).DayNumber - previous.DayNumber : 1;
            if ((removedFutureFiring || elapsed < 0) && reminder.NextAt > NextReminderTime(reminder, now))
            {
                reminder.NextAt = null;
                reminder.AwaitingStart = !reminder.Paused;
                reminder.StartPromptAt = reminder.AwaitingStart ? MorningPrompt(now, state) : null;
                changed = true;
            }
            if (elapsed < 0)
            {
                if (reminder.StartPromptAt > now.AddDays(1))
                {
                    reminder.StartPromptAt = MorningPrompt(now, state);
                    changed = true;
                }
                // Rebase a far-future date only once the corrected clock has crossed midnight.
                if (!DateOnly.TryParseExact(lastObservedDay, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var observed)
                    || previous.DayNumber - observed.DayNumber <= ClockRollbackGraceDays) continue;
                elapsed = DateOnly.FromDateTime(now.Date).DayNumber - observed.DayNumber;
            }
            if (elapsed <= 0) continue;
            changed = true;
            reminder.DayKey = key;

            var length = CycleLength(reminder);
            var day = reminder.CycleDayIndex - 1 + elapsed;
            reminder.CycleDayIndex = day % length + 1;
            if (day >= length)
            {
                SettlePendingReminder(state, reminder);
                reminder.TodayCount = 0;
                reminder.FiredToday = 0;
            }
            else if (!reminder.StoppedForToday && !reminder.AwaitingStart)
            {
                // A missed evening deadline must not fire on resume after a quiet night.
                if (!state.QuietHoursEnabled || reminder.NextAt is not { } due || due.Date >= now.Date)
                {
                    continue;
                }
            }

            reminder.NextAt = null;
            reminder.StoppedForToday = false;
            reminder.AwaitingStart = !reminder.Paused;
            reminder.StartPromptAt = reminder.AwaitingStart && !IsReminderExhausted(reminder)
                ? MorningPrompt(now, state) : null;
        }
        return changed;
    }

    private static DateTimeOffset MorningPrompt(DateTimeOffset now, FocusAssistantState state)
    {
        var day = now.Date;
        if (state.QuietHoursEnabled && now.Hour >= QuietStartHour) day = day.AddDays(1);
        return new DateTimeOffset(day.AddHours(QuietEndHour), now.Offset);
    }

    public static bool TakeStartPrompt(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now,
        bool cardVisible = true)
    {
        if (!cardVisible || !reminder.AwaitingStart || reminder.Paused || reminder.StoppedForToday
            || state.ReminderAutoStart || IsReminderExhausted(reminder) || IsQuietHour(state, now.Hour)
            // This is a local wall-clock alarm, even when the UTC offset changes overnight.
            || reminder.StartPromptAt is not { } due || now.DateTime < due.DateTime) return false;
        reminder.StartPromptAt = null;
        return true;
    }

    // ---- Countdown ----

    /// <summary>Seconds left right now; a paused countdown keeps its frozen remainder.</summary>
    public static int CountdownRemaining(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.CountdownRunning || state.CountdownEndsAt is not { } endsAt)
        {
            return Math.Max(0, state.CountdownRemainingSeconds);
        }
        return Math.Max(0, (int)Math.Ceiling((endsAt - now).TotalSeconds));
    }

    public static void StartCountdown(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        var seconds = Math.Max(1, state.CountdownRemainingSeconds > 0 ? state.CountdownRemainingSeconds : state.CountdownSeconds);
        state.CountdownRemainingSeconds = seconds;
        state.CountdownEndsAt = now.AddSeconds(seconds);
        state.CountdownRunning = true;
    }

    public static void PauseCountdown(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.CountdownRemainingSeconds = CountdownRemaining(state, now);
        state.CountdownEndsAt = null;
        state.CountdownRunning = false;
    }

    public static void ResetCountdown(FocusAssistantState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.CountdownRunning = false;
        state.CountdownEndsAt = null;
        state.CountdownRemainingSeconds = Math.Max(0, state.CountdownSeconds);
    }

    /// <summary>Called when the countdown reached zero: loops or parks at the end.</summary>
    public static void CompleteCountdown(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        FocusUsageRules.Log(
            state,
            FocusUsageKind.Countdown,
            state.CountdownTaskName,
            "倒计时",
            Math.Max(0.1d, Math.Round(Math.Max(1, state.CountdownSeconds) / 60d, 1)),
            now);

        if (state.CountdownLoop && state.CountdownSeconds > 0)
        {
            state.CountdownEndsAt = now.AddSeconds(state.CountdownSeconds);
            state.CountdownRemainingSeconds = state.CountdownSeconds;
            state.CountdownRunning = true;
            return;
        }
        state.CountdownRunning = false;
        state.CountdownEndsAt = null;
        state.CountdownRemainingSeconds = 0;
    }

    /// <summary>Runs the countdown again from its full length, immediately.</summary>
    public static void RepeatCountdown(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.CountdownRemainingSeconds = Math.Max(1, state.CountdownSeconds);
        StartCountdown(state, now);
    }

    // ---- Pomodoro ----

    public static int PhaseSeconds(FocusAssistantState state, PomodoroPhase phase)
    {
        ArgumentNullException.ThrowIfNull(state);
        return phase switch
        {
            PomodoroPhase.Focus => state.FocusMinutes * 60,
            PomodoroPhase.ShortBreak => state.ShortBreakMinutes * 60,
            PomodoroPhase.LongBreak => state.LongBreakMinutes * 60,
            _ => state.FocusMinutes * 60
        };
    }

    /// <summary>Remaining seconds of the current phase; a paused phase keeps its remainder.</summary>
    public static int PhaseRemaining(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.PhaseRunning || state.PhaseEndsAt is not { } endsAt)
        {
            return Math.Max(0, state.PhaseRemainingSeconds);
        }
        return Math.Max(0, (int)Math.Ceiling((endsAt - now).TotalSeconds));
    }

    /// <summary>Starts (or continues) the current phase from its remaining time.</summary>
    public static void StartPhase(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        var seconds = state.PhaseRemainingSeconds > 0
            ? state.PhaseRemainingSeconds
            : PhaseSeconds(state, state.Phase);
        state.PhaseRemainingSeconds = seconds;
        state.PhaseEndsAt = now.AddSeconds(seconds);
        state.PhaseRunning = true;
    }

    public static void PausePhase(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.PhaseRemainingSeconds = PhaseRemaining(state, now);
        state.PhaseEndsAt = null;
        state.PhaseRunning = false;
    }

    /// <summary>
    /// Moves to the next phase and parks it there; the card always waits for a click before a
    /// break or a new round starts. A finished focus phase books a pomodoro and its minutes under
    /// the name captured right now, and every <see cref="FocusAssistantState.LongBreakEvery"/>
    /// focus phases leads into the long break, which restarts the cycle.
    /// </summary>
    public static bool AdvancePhase(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        EnsureDay(state, now);

        FocusUsageRules.Log(
            state,
            FocusUsageKind.Pomodoro,
            state.TaskName,
            PhaseName(state.Phase),
            Math.Max(0.1d, Math.Round(Math.Max(1, PhaseSeconds(state, state.Phase)) / 60d, 1)),
            now);

        var completedFocus = false;
        switch (state.Phase)
        {
            case PomodoroPhase.Focus:
                completedFocus = true;
                state.TodayPomodoros++;
                state.TodayFocusMinutes += state.FocusMinutes;
                state.CompletedInCycle++;
                state.Phase = state.CompletedInCycle >= state.LongBreakEvery
                    ? PomodoroPhase.LongBreak
                    : PomodoroPhase.ShortBreak;
                break;
            case PomodoroPhase.ShortBreak:
                state.Phase = PomodoroPhase.Focus;
                break;
            case PomodoroPhase.LongBreak:
                state.Phase = PomodoroPhase.Focus;
                state.CompletedInCycle = 0;
                break;
        }

        var seconds = PhaseSeconds(state, state.Phase);
        state.PhaseRemainingSeconds = seconds;
        state.PhaseEndsAt = null;
        state.PhaseRunning = false;
        return completedFocus;
    }

    /// <summary>Skips the current phase without booking anything.</summary>
    public static void SkipPhase(FocusAssistantState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var previousPhase = state.Phase;
        state.Phase = previousPhase switch
        {
            PomodoroPhase.Focus => state.CompletedInCycle + 1 >= state.LongBreakEvery
                ? PomodoroPhase.LongBreak
                : PomodoroPhase.ShortBreak,
            PomodoroPhase.ShortBreak => PomodoroPhase.Focus,
            _ => PomodoroPhase.Focus
        };
        if (previousPhase == PomodoroPhase.LongBreak)
        {
            state.CompletedInCycle = 0;
        }
        state.PhaseRemainingSeconds = PhaseSeconds(state, state.Phase);
        state.PhaseEndsAt = null;
        state.PhaseRunning = false;
    }

    public static void ResetPhase(FocusAssistantState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.PhaseRemainingSeconds = PhaseSeconds(state, state.Phase);
        state.PhaseEndsAt = null;
        state.PhaseRunning = false;
    }

    /// <summary>
    /// One more focus round with the same task, whatever phase the cycle was sitting in: the
    /// "再次" button behind a finished pomodoro.
    /// </summary>
    public static void StartFreshFocus(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Phase == PomodoroPhase.LongBreak)
        {
            state.CompletedInCycle = 0;
        }
        state.Phase = PomodoroPhase.Focus;
        state.PhaseRemainingSeconds = Math.Max(1, state.FocusMinutes * 60);
        StartPhase(state, now);
    }

    // ---- Repeating reminders ----

    /// <summary>
    /// True only when quiet hours are switched on and <paramref name="hour"/> falls inside
    /// 22:00–08:00; the window is fixed, so the description in the settings always matches.
    /// </summary>
    public static bool IsQuietHour(FocusAssistantState state, int hour) =>
        state.QuietHoursEnabled && (hour >= QuietStartHour || hour < QuietEndHour);

    public static bool NextFallsInQuietHours(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now) =>
        IsQuietHour(state, NextReminderTime(reminder, now).Hour);

    private static DateTimeOffset NextReminderTime(FocusReminder reminder, DateTimeOffset now) =>
        now.AddMinutes(Math.Clamp(reminder.IntervalMinutes, MinIntervalMinutes, MaxIntervalMinutes));

    /// <summary>True when this reminder has used up its cycle (a 0 count means "endless").</summary>
    public static bool IsReminderExhausted(FocusReminder reminder) =>
        reminder.RepeatTimes > 0 && reminder.FiredToday >= reminder.RepeatTimes;

    /// <summary>
    /// Schedules the next cycle one interval from <paramref name="now"/>, or parks the loop: with
    /// quiet hours on, a cycle that would end inside 22:00–08:00 is not laid down at all, and the
    /// reminder waits for a manual start or the configured automatic restart.
    /// </summary>
    public static void ScheduleNext(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reminder);
        var next = NextReminderTime(reminder, now);
        reminder.StartPromptAt = null;
        if (IsQuietHour(state, next.Hour))
        {
            reminder.AwaitingStart = true;
            reminder.StartPromptAt = MorningPrompt(next, state);
            reminder.NextAt = null;
            return;
        }
        reminder.AwaitingStart = false;
        reminder.NextAt = next;
    }

    /// <summary>Starts the loop from this moment, on the card's "开始".</summary>
    public static void StartReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        reminder.Paused = false;
        reminder.StoppedForToday = false;
        ScheduleNext(state, reminder, now);
    }

    /// <summary>
    /// Lays down a schedule for any running reminder that has none yet. A parked loop is resumed
    /// here only with <see cref="FocusAssistantState.ReminderAutoStart"/> on and outside the quiet
    /// window; otherwise it waits for the card's "开始".
    /// </summary>
    public static bool EnsureSchedules(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        var changed = false;
        foreach (var reminder in state.Reminders ?? [])
        {
            if (reminder is null
                || reminder.Paused
                || reminder.NextAt is not null
                || IsReminderExhausted(reminder))
            {
                continue;
            }
            if (reminder.StoppedForToday || (reminder.AwaitingStart && !CanAutoStart(state, now)))
            {
                continue;
            }
            var waiting = reminder.AwaitingStart;
            var prompt = reminder.StartPromptAt;
            ScheduleNext(state, reminder, now);
            changed |= reminder.NextAt is not null || waiting != reminder.AwaitingStart || prompt != reminder.StartPromptAt;
        }
        return changed;
    }

    /// <summary>True when parked loops may resume by themselves right now.</summary>
    public static bool CanAutoStart(FocusAssistantState state, DateTimeOffset now) =>
        state.ReminderAutoStart && !IsQuietHour(state, now.Hour);

    /// <summary>
    /// Closes a firing nobody answered: it lands in the usage log as "未打卡" at the instant the
    /// reminder went off. Returns true when a row was written.
    /// </summary>
    public static bool SettlePendingReminder(FocusAssistantState state, FocusReminder reminder)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reminder);
        if (reminder.PendingAt is not { } firedAt)
        {
            return false;
        }
        reminder.PendingAt = null;
        FocusUsageRules.Log(
            state,
            FocusUsageKind.Reminder,
            reminder.Name,
            MissedCheckInPhase,
            reminder.IntervalMinutes,
            firedAt);
        return true;
    }

    /// <summary>
    /// Marks one firing: the previous firing that was never checked in is booked as a miss, the
    /// firing counts against the current cycle, and the next cycle starts from now. When the loop is
    /// used up the reminder waits for the next cycle.
    /// </summary>
    public static void FireReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reminder);
        EnsureDay(state, now);
        SettlePendingReminder(state, reminder);
        // Stamped with the instant it was due, so a reminder caught up after sleep still records
        // when it should have gone off.
        reminder.PendingAt = reminder.NextAt ?? now;
        reminder.FiredToday = Math.Min(9999, reminder.FiredToday + 1);
        RescheduleAfterAction(state, reminder, now);
    }

    /// <summary>
    /// A check-in: counts for this cycle, answers the pending firing and starts a whole new cycle from
    /// now. Checking in before the reminder is due is recorded as "提前打卡".
    /// </summary>
    public static void CheckIn(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reminder);
        EnsureDay(state, now);
        if (reminder.PendingAt is null && (reminder.Paused || reminder.AwaitingStart || IsReminderExhausted(reminder)))
        {
            return;
        }
        var early = reminder.PendingAt is null && reminder.NextAt is { } due && now < due;
        if (reminder.PendingAt is null) reminder.FiredToday = Math.Min(9999, reminder.FiredToday + 1);
        reminder.PendingAt = null;
        reminder.TodayCount = Math.Min(9999, reminder.TodayCount + 1);
        RescheduleAfterAction(state, reminder, now);
        FocusUsageRules.Log(
            state,
            FocusUsageKind.Reminder,
            reminder.Name,
            early ? EarlyCheckInPhase : CheckInPhase,
            reminder.IntervalMinutes,
            now);
    }

    /// <summary>
    /// Undoes the last check-in: the count goes back, the cycle is laid down again from now, and
    /// the undo itself is logged with its own time. Does nothing when there is no check-in in this cycle.
    /// </summary>
    public static void UndoCheckIn(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reminder);
        EnsureDay(state, now);
        if (reminder.TodayCount <= 0)
        {
            return;
        }
        reminder.TodayCount--;
        var reserved = reminder.PendingAt is null ? 0 : 1;
        if (reminder.FiredToday > reserved) reminder.FiredToday--;
        RescheduleAfterAction(state, reminder, now);
        FocusUsageRules.Log(
            state,
            FocusUsageKind.Reminder,
            reminder.Name,
            UndoCheckInPhase,
            reminder.IntervalMinutes,
            now);
    }

    private static void RescheduleAfterAction(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        if (reminder.Paused || reminder.StoppedForToday || reminder.AwaitingStart || IsReminderExhausted(reminder))
        {
            reminder.NextAt = null;
            return;
        }
        ScheduleNext(state, reminder, now);
    }

    public static void ToggleReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now, bool paused)
    {
        EnsureDay(state, now);
        if (paused)
        {
            SettlePendingReminder(state, reminder);
            reminder.Paused = true;
            reminder.StoppedForToday = false;
            reminder.AwaitingStart = false;
            reminder.NextAt = null;
            reminder.StartPromptAt = null;
        }
        else
        {
            reminder.Paused = false;
            RescheduleAfterAction(state, reminder, now);
        }
    }

    public static void StopForToday(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ToggleReminder(state, reminder, now, paused: true);
        reminder.Paused = false;
        reminder.StoppedForToday = true;
        reminder.AwaitingStart = true;
    }

    public static void RestartReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now,
        bool clearCheckIns = false)
    {
        EnsureDay(state, now);
        SettlePendingReminder(state, reminder);
        reminder.FiredToday = 0;
        if (clearCheckIns)
        {
            reminder.DayKey = DayKey(now);
            reminder.TodayCount = 0;
            reminder.CycleDayIndex = 1;
        }
        StartReminder(state, reminder, now);
    }

    /// <summary>
    /// True when this reminder is due. A reminder waiting for a manual start is never due. One that
    /// came due inside 22:00–08:00 (the app was closed or the machine asleep) does not fire; it
    /// parks until it is started by hand. One still ahead keeps its time.
    /// </summary>
    public static bool IsReminderDue(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reminder);
        if (reminder.Paused || reminder.AwaitingStart || reminder.NextAt is not { } next || now < next)
        {
            return false;
        }
        if (IsQuietHour(state, now.Hour))
        {
            reminder.AwaitingStart = true;
            reminder.StartPromptAt = MorningPrompt(now, state);
            reminder.NextAt = null;
            return false;
        }
        return true;
    }

    // ---- Alert elevation policy ----

    /// <summary>
    /// Returns true when the Windows user notification state indicates a busy/full-screen/DND
    /// environment where temporary top-most alerts must stay suppressed.
    /// </summary>
    public static bool IsSuppressedByUserNotificationState(UserNotificationState state) =>
        state is UserNotificationState.Busy
            or UserNotificationState.RunningD3dFullScreen
            or UserNotificationState.PresentationMode
            or UserNotificationState.QuietTime;

    /// <summary>
    /// Pure gate for temporary, non-activating alert elevation. Elevation is allowed only when the
    /// user explicitly opted in, the card is visible, no full-screen app is in front, BingLan game
    /// mode is off, and Windows Focus Assist / DND (<c>QUNS_*</c>) is not suppressing notifications.
    /// </summary>
    public static bool ShouldAllowAlertTopMost(
        bool alertTopMostEnabled,
        bool isCardVisible,
        bool isFullScreenInFront,
        bool isTrueFullScreenInFront,
        bool gameModeActive,
        UserNotificationState notificationState)
    {
        if (!alertTopMostEnabled
            || !isCardVisible
            || isFullScreenInFront
            || isTrueFullScreenInFront
            || gameModeActive)
        {
            return false;
        }

        return !IsSuppressedByUserNotificationState(notificationState);
    }

    /// <summary>
    /// Pure gate for local focus alert chime playback. Sound is allowed only when the user
    /// explicitly opted in, no full-screen app is in front, BingLan game mode is off, and Windows
    /// Focus Assist / DND (<c>QUNS_*</c>) is not suppressing notifications.
    /// </summary>
    public static bool ShouldAllowAlertSound(
        bool alertSoundEnabled,
        bool isFullScreenInFront,
        bool isTrueFullScreenInFront,
        bool gameModeActive,
        UserNotificationState notificationState)
    {
        if (!alertSoundEnabled
            || isFullScreenInFront
            || isTrueFullScreenInFront
            || gameModeActive)
        {
            return false;
        }

        return !IsSuppressedByUserNotificationState(notificationState);
    }

    // ---- Idle timer scheduling ----

    /// <summary>
    /// Computes the single timer interval needed while the focus card is visible, or <c>null</c>
    /// when nothing is active and the timer can be stopped completely.
    /// </summary>
    public static TimeSpan? ResolveTimerInterval(
        FocusAssistantState state,
        DateTimeOffset now,
        bool alertActive,
        bool alertLifted,
        bool editingInline,
        bool cardVisible = true)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (cardVisible && (alertActive || alertLifted || editingInline || state.CountdownRunning || state.PhaseRunning))
        {
            return TimeSpan.FromSeconds(1d);
        }

        // A hidden card has nothing to repaint: it only has to wake when a timer or a reminder is
        // due, so the clocks keep advancing and logging without a 1 s tick.
        DateTimeOffset? earliestDue = null;
        if (!cardVisible)
        {
            if (state.CountdownRunning)
            {
                earliestDue = now.AddSeconds(CountdownRemaining(state, now));
            }
            if (state.PhaseRunning)
            {
                var phaseDue = now.AddSeconds(PhaseRemaining(state, now));
                if (earliestDue is null || phaseDue < earliestDue.Value)
                {
                    earliestDue = phaseDue;
                }
            }
        }

        if (cardVisible
            && state.Mode == FocusCardMode.Reminder
            && ActiveReminder(state) is { Paused: false, NextAt: not null } activeReminder
            && !IsReminderExhausted(activeReminder))
        {
            return TimeSpan.FromSeconds(1d);
        }

        // Parked and exhausted reminders still need a wake-up for rollover or a morning prompt.
        var hasExhaustedReminder = false;
        foreach (var reminder in state.Reminders ?? [])
        {
            if (reminder is null || reminder.Paused)
            {
                continue;
            }
            if (IsReminderExhausted(reminder) || reminder.AwaitingStart)
            {
                hasExhaustedReminder = true;
                continue;
            }
            if (reminder.NextAt is { } nextAt
                && (earliestDue is null || nextAt < earliestDue.Value))
            {
                earliestDue = nextAt;
            }
        }

        if (earliestDue is { } due)
        {
            var seconds = (due - now).TotalSeconds;
            if (seconds <= 2d)
            {
                return TimeSpan.FromSeconds(1d);
            }
            return TimeSpan.FromSeconds(Math.Clamp(Math.Floor(seconds), 1d, 30d));
        }

        if (hasExhaustedReminder)
        {
            var nextMidnight = new DateTimeOffset(now.Date.AddDays(1), now.Offset);
            var secondsToMidnight = Math.Max(1d, Math.Floor((nextMidnight - now).TotalSeconds));
            return TimeSpan.FromSeconds(Math.Min(secondsToMidnight, 60d));
        }

        return null;
    }

    // ---- Shared formatting & parsing ----

    /// <summary>mm:ss, or h:mm:ss past an hour — the card and the reminder both use this.</summary>
    public static string FormatClock(int seconds)
    {
        seconds = Math.Max(0, seconds);
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes:00}:{span.Seconds:00}";
    }

    /// <summary>Fraction left, 0..1, for the ring.</summary>
    public static double Progress(int remaining, int total) =>
        total <= 0 ? 0d : Math.Clamp(remaining / (double)total, 0d, 1d);

    public static string PhaseName(PomodoroPhase phase) => phase switch
    {
        PomodoroPhase.Focus => "专注",
        PomodoroPhase.ShortBreak => "短休",
        _ => "长休"
    };

    /// <summary>
    /// Parses inline countdown input: "25" means minutes, "1.5" works too, and "25:00" / "1:02:05"
    /// are accepted as mm:ss / h:mm:ss. Clamps into [<see cref="MinCountdownSeconds"/>, <see cref="MaxCountdownSeconds"/>].
    /// </summary>
    public static bool TryParseCountdownLength(string? text, out int seconds)
    {
        seconds = 0;
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (text.Contains(':'))
        {
            var parts = text.Split(':');
            if (parts.Length is < 2 or > 3)
            {
                return false;
            }
            double total = 0d;
            foreach (var part in parts)
            {
                if (string.IsNullOrWhiteSpace(part)
                    || !double.TryParse(part.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                    || !double.IsFinite(value)
                    || value < 0d)
                {
                    return false;
                }
                total = (total * 60d) + value;
            }
            if (total <= 0d || !double.IsFinite(total))
            {
                return false;
            }
            seconds = (int)Math.Round(Math.Min(total, MaxCountdownSeconds));
        }
        else if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes)
            && double.IsFinite(minutes)
            && minutes > 0d)
        {
            seconds = (int)Math.Round(Math.Min(minutes * 60d, MaxCountdownSeconds));
        }
        else
        {
            return false;
        }

        seconds = Math.Clamp(seconds, MinCountdownSeconds, MaxCountdownSeconds);
        return true;
    }

    public static string FormatCountdownLength(int seconds) =>
        seconds % 60 == 0
            ? (seconds / 60).ToString(CultureInfo.InvariantCulture)
            : (seconds / 60d).ToString("0.##", CultureInfo.InvariantCulture);
}
