using System.Globalization;

namespace BingLan.Core.Models;

/// <summary>
/// Timer arithmetic and the countdown / pomodoro / reminder state machine, kept free of any UI so
/// the card only renders what these rules decide. Everything is computed from stored instants, so
/// a suspend, a restart or a closed lid cannot make a running timer drift.
/// </summary>
public static class FocusAssistantRules
{
    public const int DefaultCountdownSeconds = 25 * 60;
    public const int MaxCountdownSeconds = 99 * 3600;
    public const int MinIntervalMinutes = 5;
    public const int MaxIntervalMinutes = 180;
    public const int MaxReminders = 8;

    /// <summary>Longest reminder name the card can show without ellipsising.</summary>
    public const int MaxReminderNameLength = 12;

    /// <summary>Most times a reminder may fire in one day; 0 in the state means "no limit".</summary>
    public const int MaxRepeatTimes = 99;

    /// <summary>The usage-log wording for a reminder answered on time.</summary>
    public const string CheckInPhase = "打卡";

    /// <summary>The usage-log wording for a firing that was never checked in.</summary>
    public const string MissedCheckInPhase = "未打卡";

    /// <summary>The usage-log wording for a check-in pressed before the reminder was due.</summary>
    public const string EarlyCheckInPhase = "提前打卡";

    /// <summary>The usage-log wording for taking a check-in back, stamped with the undo's own time.</summary>
    public const string UndoCheckInPhase = "撤销打卡";

    /// <summary>The quiet window's bounds, fixed and shown in the settings description.</summary>
    public const int QuietStartHour = 22;

    public const int QuietEndHour = 8;

    /// <summary>Clamps every stored value into range and repairs a missing remaining time.</summary>
    public static void Normalize(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);

        // A zeroed or missing length means "never set", so it falls back to the 25-minute default
        // rather than turning the timer into a one-second blink.
        state.CountdownSeconds = state.CountdownSeconds <= 0
            ? DefaultCountdownSeconds
            : Math.Clamp(state.CountdownSeconds, 5, MaxCountdownSeconds);
        if (state.CountdownRemainingSeconds < 0 || state.CountdownRemainingSeconds > MaxCountdownSeconds)
        {
            state.CountdownRemainingSeconds = Math.Max(0, state.CountdownSeconds);
        }
        state.CountdownTaskName ??= string.Empty;

        state.FocusMinutes = Math.Clamp(state.FocusMinutes, 1, 180);
        state.ShortBreakMinutes = Math.Clamp(state.ShortBreakMinutes, 1, 60);
        state.LongBreakMinutes = Math.Clamp(state.LongBreakMinutes, 1, 120);
        state.LongBreakEvery = Math.Clamp(state.LongBreakEvery, 2, 12);
        state.CompletedInCycle = Math.Clamp(state.CompletedInCycle, 0, state.LongBreakEvery);
        state.PhaseRemainingSeconds = Math.Clamp(state.PhaseRemainingSeconds, 0, MaxCountdownSeconds);
        if (!Enum.IsDefined(state.Phase)) state.Phase = PomodoroPhase.Focus;
        if (!Enum.IsDefined(state.Mode)) state.Mode = FocusCardMode.Countdown;
        state.TaskName ??= string.Empty;
        SetNormalizedDayKey(state, now);
        ClampDailyCounters(state);
        NormalizeReminders(state, now);
        state.Usage ??= [];
        FocusUsageRules.Trim(state);

        // One "today" bucket: reset the counters and the reminder schedule when the day rolled over.
        EnsureDay(state, now);
    }

    /// <summary>
    /// Repairs the reminder list: at least one entry, no more than <see cref="MaxReminders"/>,
    /// usable names, valid ids and clamped intervals. An empty list seeds the old single reminder
    /// ("喝水", 45 minutes) so an upgrading state file keeps something on the card.
    /// </summary>
    public static void NormalizeReminders(FocusAssistantState state, DateTimeOffset now)
    {
        state.Reminders ??= [];
        if (state.Reminders.Count == 0)
        {
            state.Reminders.Add(new FocusReminder
            {
                Name = "喝水",
                IntervalMinutes = 45,
                DayKey = DayKey(now)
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
            reminder.FiredToday = Math.Clamp(reminder.FiredToday, 0, 999);
            reminder.TodayCount = Math.Clamp(reminder.TodayCount, 0, 999);
            // A pending stamp from the future can only come from a clock that was wound back; it
            // would otherwise be booked as a miss at a time that has not happened yet.
            if (reminder.PendingAt > now.AddMinutes(5))
            {
                reminder.PendingAt = null;
            }
            // Only a loop that is actually running may carry a due instant, and a loop whose day is
            // used up waits for tomorrow.
            if (reminder.Paused || reminder.AwaitingStart || IsReminderExhausted(reminder))
            {
                reminder.NextAt = null;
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
        if (state.Reminders.Count >= MaxReminders) return state.Reminders[state.ActiveReminderIndex];

        var reminder = new FocusReminder
        {
            Name = string.IsNullOrWhiteSpace(name) ? $"提醒 {state.Reminders.Count + 1}" : name.Trim(),
            IntervalMinutes = 45,
            DayKey = DayKey(now)
        };
        state.Reminders.Add(reminder);
        // Adding a reminder in settings is a manual act: it starts counting right away, unless the
        // moment falls in the quiet window.
        ScheduleNext(state, reminder, now);
        state.ActiveReminderIndex = state.Reminders.Count - 1;
        return reminder;
    }

    /// <summary>Drops a reminder; the list never shrinks below one entry.</summary>
    public static void RemoveReminder(FocusAssistantState state, DateTimeOffset now, string reminderId)
    {
        NormalizeReminders(state, now);
        if (state.Reminders.Count <= 1) return;
        var index = state.Reminders.FindIndex(item => string.Equals(item.Id, reminderId, StringComparison.Ordinal));
        if (index < 0) return;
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
        if (state.Reminders is not { Count: > 0 }) return null;
        var index = Math.Clamp(state.ActiveReminderIndex, 0, state.Reminders.Count - 1);
        return state.Reminders[index];
    }

    private static void SetNormalizedDayKey(FocusAssistantState state, DateTimeOffset now)
    {
        if (!IsDayKey(state.PomodoroDayKey)) state.PomodoroDayKey = DayKey(now);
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

    /// <summary>Rolls the daily counters and every reminder's schedule over at local midnight.</summary>
    public static void EnsureDay(FocusAssistantState state, DateTimeOffset now)
    {
        var key = DayKey(now);
        if (state.PomodoroDayKey != key)
        {
            state.PomodoroDayKey = key;
            state.TodayPomodoros = 0;
            state.TodayFocusMinutes = 0;
        }

        foreach (var reminder in state.Reminders ?? [])
        {
            if (reminder.DayKey == key) continue;
            // Yesterday's last firing never got its check-in: book it before the counters reset.
            SettlePendingReminder(state, reminder);
            reminder.DayKey = key;
            reminder.TodayCount = 0;
            // A new day starts the loop over: yesterday's count does not silence today. It also
            // starts idle — a fresh day waits for the card's "开始" instead of counting by itself.
            reminder.FiredToday = 0;
            reminder.NextAt = null;
            if (reminder.Paused)
            {
                reminder.AwaitingStart = false;
            }
            else
            {
                reminder.AwaitingStart = true;
            }
        }
    }

    // ---- Countdown ----

    /// <summary>Seconds left right now; a paused countdown keeps its frozen remainder.</summary>
    public static int CountdownRemaining(FocusAssistantState state, DateTimeOffset now)
    {
        if (!state.CountdownRunning || state.CountdownEndsAt is not { } endsAt)
        {
            return Math.Max(0, state.CountdownRemainingSeconds);
        }
        return Math.Max(0, (int)Math.Ceiling((endsAt - now).TotalSeconds));
    }

    public static void StartCountdown(FocusAssistantState state, DateTimeOffset now)
    {
        var seconds = Math.Max(1, state.CountdownRemainingSeconds > 0 ? state.CountdownRemainingSeconds : state.CountdownSeconds);
        state.CountdownRemainingSeconds = seconds;
        state.CountdownEndsAt = now.AddSeconds(seconds);
        state.CountdownRunning = true;
    }

    public static void PauseCountdown(FocusAssistantState state, DateTimeOffset now)
    {
        state.CountdownRemainingSeconds = CountdownRemaining(state, now);
        state.CountdownEndsAt = null;
        state.CountdownRunning = false;
    }

    public static void ResetCountdown(FocusAssistantState state)
    {
        state.CountdownRunning = false;
        state.CountdownEndsAt = null;
        state.CountdownRemainingSeconds = Math.Max(0, state.CountdownSeconds);
    }

    /// <summary>Called when the countdown reached zero: loops or parks at the end.</summary>
    public static void CompleteCountdown(FocusAssistantState state, DateTimeOffset now)
    {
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

    // ---- Pomodoro ----

    public static int PhaseSeconds(FocusAssistantState state, PomodoroPhase phase) => phase switch
    {
        PomodoroPhase.Focus => state.FocusMinutes * 60,
        PomodoroPhase.ShortBreak => state.ShortBreakMinutes * 60,
        PomodoroPhase.LongBreak => state.LongBreakMinutes * 60,
        _ => state.FocusMinutes * 60
    };

    /// <summary>Remaining seconds of the current phase; a paused phase keeps its remainder.</summary>
    public static int PhaseRemaining(FocusAssistantState state, DateTimeOffset now)
    {
        if (!state.PhaseRunning || state.PhaseEndsAt is not { } endsAt)
        {
            return Math.Max(0, state.PhaseRemainingSeconds);
        }
        return Math.Max(0, (int)Math.Ceiling((endsAt - now).TotalSeconds));
    }

    /// <summary>Starts (or continues) the current phase from its remaining time.</summary>
    public static void StartPhase(FocusAssistantState state, DateTimeOffset now)
    {
        var seconds = state.PhaseRemainingSeconds > 0
            ? state.PhaseRemainingSeconds
            : PhaseSeconds(state, state.Phase);
        state.PhaseRemainingSeconds = seconds;
        state.PhaseEndsAt = now.AddSeconds(seconds);
        state.PhaseRunning = true;
    }

    public static void PausePhase(FocusAssistantState state, DateTimeOffset now)
    {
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
        // A finished phase is a row in the usage log whether it was a focus round or a break.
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
        state.Phase = state.Phase switch
        {
            PomodoroPhase.Focus => state.CompletedInCycle + 1 >= state.LongBreakEvery
                ? PomodoroPhase.LongBreak
                : PomodoroPhase.ShortBreak,
            PomodoroPhase.ShortBreak => PomodoroPhase.Focus,
            _ => PomodoroPhase.Focus
        };
        if (state.Phase == PomodoroPhase.Focus) state.CompletedInCycle = 0;
        state.PhaseRemainingSeconds = PhaseSeconds(state, state.Phase);
        state.PhaseEndsAt = null;
        state.PhaseRunning = false;
    }

    public static void ResetPhase(FocusAssistantState state)
    {
        state.PhaseRemainingSeconds = PhaseSeconds(state, state.Phase);
        state.PhaseEndsAt = null;
        state.PhaseRunning = false;
    }

    /// <summary>Runs the countdown again from its full length, immediately.</summary>
    public static void RepeatCountdown(FocusAssistantState state, DateTimeOffset now)
    {
        state.CountdownRemainingSeconds = Math.Max(1, state.CountdownSeconds);
        StartCountdown(state, now);
    }

    /// <summary>
    /// One more focus round with the same task, whatever phase the cycle was sitting in: the
    /// "再来一次" button behind a finished pomodoro.
    /// </summary>
    public static void StartFreshFocus(FocusAssistantState state, DateTimeOffset now)
    {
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

    /// <summary>True when this reminder has used up today's loop (a 0 count means "endless").</summary>
    public static bool IsReminderExhausted(FocusReminder reminder) =>
        reminder.RepeatTimes > 0 && reminder.FiredToday >= reminder.RepeatTimes;

    /// <summary>
    /// Schedules the next cycle, or parks the loop for the night: a cycle that would land inside
    /// the quiet window (<see cref="QuietStartHour"/>–<see cref="QuietEndHour"/>) is not laid down
    /// at all, so nothing counts down on its own. The reminder waits for a manual start instead of
    /// quietly resuming when the quiet window ends.
    /// </summary>
    public static void ScheduleNext(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        var raw = now.AddMinutes(Math.Clamp(reminder.IntervalMinutes, MinIntervalMinutes, MaxIntervalMinutes));
        if (IsQuietHour(state, raw.Hour))
        {
            reminder.AwaitingStart = true;
            reminder.NextAt = null;
            return;
        }
        reminder.AwaitingStart = false;
        reminder.NextAt = raw;
    }

    /// <summary>Starts (or restarts) the loop from this moment, on the user's click.</summary>
    public static void StartReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        reminder.Paused = false;
        ScheduleNext(state, reminder, now);
    }

    /// <summary>Lays down a schedule for any reminder that has none yet — but never one that is
    /// waiting to be started by hand.</summary>
    public static void EnsureSchedules(FocusAssistantState state, DateTimeOffset now)
    {
        foreach (var reminder in state.Reminders ?? [])
        {
            if (reminder.Paused || reminder.AwaitingStart) continue;
            if (reminder.NextAt is null && !IsReminderExhausted(reminder))
            {
                ScheduleNext(state, reminder, now);
            }
        }
    }

    /// <summary>
    /// Closes a firing nobody answered: it lands in the usage log as "未打卡" at the instant the
    /// reminder actually went off, so a skipped check-in is still a record instead of a silence.
    /// Returns true when a row was written.
    /// </summary>
    public static bool SettlePendingReminder(FocusAssistantState state, FocusReminder reminder)
    {
        if (reminder.PendingAt is not { } firedAt) return false;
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
    /// count against today's loop grows, and the cycle restarts one interval from now. When the
    /// loop is used up the reminder waits for tomorrow instead.
    /// </summary>
    public static void FireReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        EnsureDay(state, now);
        SettlePendingReminder(state, reminder);
        // The firing is stamped with the instant it was due, so a reminder that came back overdue
        // (app closed, machine asleep) still logs the time it should have gone off.
        var firedAt = reminder.NextAt is { } due ? due : now;
        reminder.FiredToday = Math.Min(999, reminder.FiredToday + 1);
        reminder.PendingAt = firedAt;
        if (reminder.Paused || IsReminderExhausted(reminder))
        {
            reminder.NextAt = null;
        }
        else
        {
            ScheduleNext(state, reminder, now);
        }
    }

    /// <summary>
    /// A check-in: counts for today, answers the pending firing and starts a whole new cycle from
    /// now. Checking in <em>before</em> the reminder is due is a record of its own ("提前打卡"),
    /// not a silent no-op: the day's count grows and the countdown restarts at the full interval.
    /// </summary>
    public static void CheckIn(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        EnsureDay(state, now);
        // Early means the current cycle has not gone off yet and nobody is waiting for an answer.
        var early = reminder.PendingAt is null && reminder.NextAt is { } due && now < due;
        // The user answered this cycle, so it must not be booked as a miss later.
        reminder.PendingAt = null;
        reminder.TodayCount = Math.Min(999, reminder.TodayCount + 1);
        if (reminder.Paused || IsReminderExhausted(reminder))
        {
            reminder.NextAt = null;
        }
        else
        {
            ScheduleNext(state, reminder, now);
        }
        FocusUsageRules.Log(
            state,
            FocusUsageKind.Reminder,
            reminder.Name,
            early ? EarlyCheckInPhase : CheckInPhase,
            reminder.IntervalMinutes,
            now);
    }

    /// <summary>
    /// Undoes the last check-in: the counter goes back, the cycle is laid down again, and the undo
    /// itself is booked with the moment it happened — so the log shows the check-in, the undo and
    /// when each of them took place.
    /// </summary>
    public static void UndoCheckIn(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        // Nothing to undo: the button would only write an empty "undo" row.
        if (reminder.TodayCount <= 0) return;
        reminder.TodayCount--;
        if (reminder.Paused || IsReminderExhausted(reminder))
        {
            reminder.NextAt = null;
        }
        else
        {
            ScheduleNext(state, reminder, now);
        }
        FocusUsageRules.Log(
            state,
            FocusUsageKind.Reminder,
            reminder.Name,
            UndoCheckInPhase,
            reminder.IntervalMinutes,
            now);
    }

    /// <summary>
    /// Pauses or resumes a reminder. Resuming starts the day's loop over, so a reminder whose count
    /// ran out can be brought back without waiting for midnight.
    /// </summary>
    public static void ToggleReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now, bool paused)
    {
        reminder.Paused = paused;
        // Pausing abandons the cycle that is waiting for an answer, so it is booked as a miss.
        if (paused)
        {
            SettlePendingReminder(state, reminder);
        }
        else
        {
            reminder.FiredToday = 0;
        }
        if (paused)
        {
            reminder.AwaitingStart = false;
            reminder.NextAt = null;
        }
        else
        {
            ScheduleNext(state, reminder, now);
        }
    }

    /// <summary>
    /// Starts a reminder's day loop over from zero, for the card's "再次" button once the day's
    /// count is used up. Its check-in total is left alone: that is a record, not a limit.
    /// </summary>
    public static void RestartReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        SettlePendingReminder(state, reminder);
        reminder.FiredToday = 0;
        reminder.Paused = false;
        ScheduleNext(state, reminder, now);
    }

    /// <summary>
    /// True when this reminder is due. A reminder that is waiting to be started by hand is never
    /// due, and one that would come due inside 22:00–08:00 stops there for the night and waits for
    /// that manual start instead of running by itself.
    /// </summary>
    public static bool IsReminderDue(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        if (reminder.Paused || reminder.AwaitingStart || reminder.NextAt is not { } next) return false;
        if (IsQuietHour(state, now.Hour))
        {
            reminder.AwaitingStart = true;
            reminder.NextAt = null;
            return false;
        }
        return now >= next;
    }

    // ---- Shared ----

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
}

