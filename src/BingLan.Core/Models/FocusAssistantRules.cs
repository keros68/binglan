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

    /// <summary>The quiet window's bounds, fixed and shown in the settings description.</summary>
    public const int QuietStartHour = 22;

    public const int QuietEndHour = 8;

    /// <summary>Clamps every stored value into range and repairs a missing remaining time.</summary>
    public static void Normalize(FocusAssistantState state)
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
        SetNormalizedDayKey(state);
        ClampDailyCounters(state);
        NormalizeReminders(state);
        state.Usage ??= [];
        FocusUsageRules.Trim(state);

        // One "today" bucket: reset the counters and the reminder schedule when the day rolled over.
        EnsureDay(state, DateTimeOffset.Now);
    }

    /// <summary>
    /// Repairs the reminder list: at least one entry, no more than <see cref="MaxReminders"/>,
    /// usable names, valid ids and clamped intervals. An empty list seeds the old single reminder
    /// ("喝水", 45 minutes) so an upgrading state file keeps something on the card.
    /// </summary>
    public static void NormalizeReminders(FocusAssistantState state)
    {
        state.Reminders ??= [];
        if (state.Reminders.Count == 0)
        {
            state.Reminders.Add(new FocusReminder
            {
                Name = "喝水",
                IntervalMinutes = 45,
                DayKey = DayKey(DateTimeOffset.Now)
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
            if (!IsDayKey(reminder.DayKey))
            {
                reminder.DayKey = DayKey(DateTimeOffset.Now);
            }
        }

        state.ActiveReminderIndex = Math.Clamp(state.ActiveReminderIndex, 0, state.Reminders.Count - 1);
    }

    /// <summary>Adds a reminder and makes it the one the card shows.</summary>
    public static FocusReminder AddReminder(FocusAssistantState state, DateTimeOffset now, string? name = null)
    {
        NormalizeReminders(state);
        if (state.Reminders.Count >= MaxReminders) return state.Reminders[state.ActiveReminderIndex];

        var reminder = new FocusReminder
        {
            Name = string.IsNullOrWhiteSpace(name) ? $"提醒 {state.Reminders.Count + 1}" : name.Trim(),
            IntervalMinutes = 45,
            DayKey = DayKey(now),
            NextAt = NextReminderAt(now, 45, state)
        };
        state.Reminders.Add(reminder);
        state.ActiveReminderIndex = state.Reminders.Count - 1;
        return reminder;
    }

    /// <summary>Drops a reminder; the list never shrinks below one entry.</summary>
    public static void RemoveReminder(FocusAssistantState state, string reminderId)
    {
        NormalizeReminders(state);
        if (state.Reminders.Count <= 1) return;
        var index = state.Reminders.FindIndex(item => string.Equals(item.Id, reminderId, StringComparison.Ordinal));
        if (index < 0) return;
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

    private static void SetNormalizedDayKey(FocusAssistantState state)
    {
        if (!IsDayKey(state.PomodoroDayKey)) state.PomodoroDayKey = DayKey(DateTimeOffset.Now);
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
            reminder.DayKey = key;
            reminder.TodayCount = 0;
            // A new day starts the loop over: yesterday's count does not silence today.
            reminder.FiredToday = 0;
            reminder.NextAt = reminder.Paused ? null : NextReminderAt(now, reminder.IntervalMinutes, state);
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

    /// <summary>
    /// Next due instant, one interval from <paramref name="from"/>; with quiet hours on, it is
    /// pushed past 08:00 instead of landing in the silent window.
    /// </summary>
    public static DateTimeOffset NextReminderAt(DateTimeOffset from, int intervalMinutes, FocusAssistantState state)
    {
        var next = from.AddMinutes(Math.Clamp(intervalMinutes, MinIntervalMinutes, MaxIntervalMinutes));
        for (var guard = 0; guard < 48 && IsQuietHour(state, next.LocalDateTime.Hour); guard++)
        {
            next = next.AddMinutes(30);
        }
        return next;
    }

    /// <summary>True when this reminder has used up today's loop (a 0 count means "endless").</summary>
    public static bool IsReminderExhausted(FocusReminder reminder) =>
        reminder.RepeatTimes > 0 && reminder.FiredToday >= reminder.RepeatTimes;

    /// <summary>Lays down a schedule for any reminder that has none yet.</summary>
    public static void EnsureSchedules(FocusAssistantState state, DateTimeOffset now)
    {
        foreach (var reminder in state.Reminders ?? [])
        {
            if (!reminder.Paused && reminder.NextAt is null && !IsReminderExhausted(reminder))
            {
                reminder.NextAt = NextReminderAt(now, reminder.IntervalMinutes, state);
            }
        }
    }

    /// <summary>
    /// Marks one firing: counts it against the day's loop and schedules the next one, or leaves the
    /// reminder idle until tomorrow when the loop is used up.
    /// </summary>
    public static void FireReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        EnsureDay(state, now);
        reminder.FiredToday = Math.Min(999, reminder.FiredToday + 1);
        reminder.NextAt = reminder.Paused || IsReminderExhausted(reminder)
            ? null
            : NextReminderAt(now, reminder.IntervalMinutes, state);
    }

    /// <summary>A check-in: counts for today and pushes the reminder one interval further.</summary>
    public static void CheckIn(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        EnsureDay(state, now);
        reminder.TodayCount = Math.Min(999, reminder.TodayCount + 1);
        reminder.NextAt = reminder.Paused || IsReminderExhausted(reminder)
            ? null
            : NextReminderAt(now, reminder.IntervalMinutes, state);
        FocusUsageRules.Log(state, FocusUsageKind.Reminder, reminder.Name, "打卡", reminder.IntervalMinutes, now);
    }

    public static void UndoCheckIn(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        reminder.TodayCount = Math.Max(0, reminder.TodayCount - 1);
        reminder.NextAt = reminder.Paused || IsReminderExhausted(reminder)
            ? null
            : NextReminderAt(now, reminder.IntervalMinutes, state);
    }

    /// <summary>
    /// Pauses or resumes a reminder. Resuming starts the day's loop over, so a reminder whose count
    /// ran out can be brought back without waiting for midnight.
    /// </summary>
    public static void ToggleReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now, bool paused)
    {
        reminder.Paused = paused;
        if (!paused)
        {
            reminder.FiredToday = 0;
        }
        reminder.NextAt = paused ? null : NextReminderAt(now, reminder.IntervalMinutes, state);
    }

    /// <summary>
    /// Starts a reminder's day loop over from zero, for the card's "再次" button once the day's
    /// count is used up. Its check-in total is left alone: that is a record, not a limit.
    /// </summary>
    public static void RestartReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        reminder.FiredToday = 0;
        reminder.Paused = false;
        reminder.NextAt = NextReminderAt(now, reminder.IntervalMinutes, state);
    }

    /// <summary>
    /// True when this reminder is due. With quiet hours on, a due reminder inside 22:00–08:00 is
    /// deferred to the morning instead of waking anyone.
    /// </summary>
    public static bool IsReminderDue(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        if (reminder.Paused || reminder.NextAt is not { } next) return false;
        if (IsQuietHour(state, now.LocalDateTime.Hour))
        {
            reminder.NextAt = NextReminderAt(now, reminder.IntervalMinutes, state);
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

