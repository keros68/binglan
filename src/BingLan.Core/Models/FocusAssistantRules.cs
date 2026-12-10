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
    public const int MaxReminders = 8;

    /// <summary>Longest reminder name the card can show without ellipsising.</summary>
    public const int MaxReminderNameLength = 12;

    /// <summary>Most times a reminder may fire in one day; 0 in the state means "no limit".</summary>
    public const int MaxRepeatTimes = 99;

    /// <summary>The quiet window's bounds (22:00–08:00), fixed and shown in the settings description.</summary>
    public const int QuietStartHour = 22;

    public const int QuietEndHour = 8;

    public const string DefaultAlertGlowColor = "orange";

    /// <summary>The usage log's names for what happened to one firing of a reminder.</summary>
    public const string CheckInPhase = "打卡";

    // Kept as one string per outcome: the usage log compares them verbatim, and the settings page's
    // history shows exactly these words.
    public const string MissedCheckInPhase = "未打卡";

    public const string EarlyCheckInPhase = "提前打卡";

    public const string UndoCheckInPhase = "撤销打卡";

    /// <summary>Three check-ins taken back in a row is the card's cue to offer a clean restart.</summary>
    public const int UndoStreakBeforeRestartPrompt = 3;

    /// <summary>Three pause presses in a row is the card's cue to ask whether to close this reminder.</summary>
    public const int PauseStreakBeforeClosePrompt = 3;

    /// <summary>Shortest reminder cycle: one day, i.e. the plain settle-at-midnight behaviour.</summary>
    public const int MinReminderCycleDays = 1;

    /// <summary>Cycle length a fresh "allow cross-day" switch starts from.</summary>
    public const int DefaultReminderCycleDays = 7;

    /// <summary>Longest cycle a reminder may span before it has to settle.</summary>
    public const int MaxReminderCycleDays = 30;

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
    /// The once-a-second step: roll the day over and lay down a schedule for a reminder that has
    /// none. Deliberately separate from <see cref="Normalize"/> — the repair pass allocates a set and
    /// re-parses date strings, which is fine once on load and pure garbage 86,400 times a day.
    /// </summary>
    public static void Tick(FocusAssistantState state, DateTimeOffset now)
    {
        state.Reminders ??= [];
        EnsureDay(state, now);
        EnsureSchedules(state, now);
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
            reminder.FiredToday = Math.Clamp(reminder.FiredToday, 0, 999);
            reminder.TodayCount = Math.Clamp(reminder.TodayCount, 0, 999);
            reminder.PauseStreak = Math.Clamp(reminder.PauseStreak, 0, 99);
            reminder.UndoStreak = Math.Clamp(reminder.UndoStreak, 0, 99);
            reminder.CycleDays = Math.Clamp(reminder.CycleDays, MinReminderCycleDays, MaxReminderCycleDays);
            reminder.CycleDayIndex = Math.Clamp(reminder.CycleDayIndex, 1, ReminderCycleLength(reminder));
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
        ScheduleNext(state, reminder, now);
        state.Reminders.Add(reminder);
        state.ActiveReminderIndex = state.Reminders.Count - 1;
        return reminder;
    }

    /// <summary>Drops a reminder; the list never shrinks below one entry.</summary>
    public static void RemoveReminder(FocusAssistantState state, string reminderId)
    {
        NormalizeReminders(state);
        if (state.Reminders.Count <= 1)
        {
            return;
        }
        var index = state.Reminders.FindIndex(item => string.Equals(item.Id, reminderId, StringComparison.Ordinal));
        if (index < 0)
        {
            return;
        }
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

    /// <summary>
    /// Whole days between two day stamps, at least one. An unreadable stamp counts as one day so a
    /// repaired file still rolls over instead of skipping the settle.
    /// </summary>
    public static int DaysBetween(string? fromKey, string toKey)
    {
        if (DateTime.TryParseExact(fromKey, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
            && DateTime.TryParseExact(toKey, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to))
        {
            var days = (int)Math.Round((to - from).TotalDays);
            return days > 0 ? days : 1;
        }
        return 1;
    }

    /// <summary>
    /// Days a reminder's cycle lasts: 1 when it settles every night, otherwise the length the user
    /// typed for that one reminder (clamped). Each reminder decides for itself.
    /// </summary>
    public static int ReminderCycleLength(FocusReminder reminder) =>
        reminder.CrossDay
            ? Math.Clamp(reminder.CycleDays, MinReminderCycleDays, MaxReminderCycleDays)
            : MinReminderCycleDays;

    /// <summary>
    /// Rolls the daily counters and every reminder's schedule over at local midnight. A reminder with
    /// cross-day on keeps its counters and its schedule while the days they span stay inside its own
    /// cycle; only the cycle's last day settles and starts over. Reminders without it settle every
    /// night regardless of what their neighbours do.
    /// </summary>
    public static void EnsureDay(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        var key = DayKey(now);
        if (state.PomodoroDayKey != key)
        {
            state.PomodoroDayKey = key;
            state.TodayPomodoros = 0;
            state.TodayFocusMinutes = 0;
        }

        foreach (var reminder in state.Reminders ?? [])
        {
            if (reminder is null || reminder.DayKey == key)
            {
                continue;
            }
            var cycleLength = ReminderCycleLength(reminder);
            // A machine that was off for several days comes back to one rollover, so the cycle has
            // to count the days it actually skipped — otherwise a 7-day cycle could stretch for weeks.
            var elapsed = DaysBetween(reminder.DayKey, key);
            // A cycle with days left: the counts and the pending firing belong to the same run, so
            // midnight only advances the day stamp. Press runs never survive a night.
            if (cycleLength > MinReminderCycleDays && reminder.CycleDayIndex + elapsed <= cycleLength)
            {
                reminder.DayKey = key;
                reminder.CycleDayIndex += elapsed;
                reminder.UndoStreak = 0;
                reminder.PauseStreak = 0;
                continue;
            }
            // The cycle ran out while nobody was looking: the last firing still settles exactly as
            // the final night of a cycle would have, then a fresh one opens.
            SettlePendingReminder(state, reminder);
            reminder.DayKey = key;
            reminder.CycleDayIndex = 1;
            reminder.TodayCount = 0;
            // A new cycle starts the loop over, but idle: the first firing waits for the card's
            // "开始", so a reminder never starts counting behind the user's back overnight.
            reminder.FiredToday = 0;
            reminder.UndoStreak = 0;
            reminder.PauseStreak = 0;
            reminder.NextAt = null;
            reminder.AwaitingStart = !reminder.Paused;
            // A fresh day parks the loop until the user starts it by hand — but staying silent about
            // it means the loop simply never runs again. So the card gets one nudge in the morning.
            reminder.StartPromptAt = reminder.AwaitingStart ? DayStartReminderPrompt(now) : null;
        }
    }

    /// <summary>
    /// When a parked loop should be announced: 08:00 local, right after the quiet window, or the
    /// moment the new day is noticed when that is already past (machine asleep, app opened late).
    /// </summary>
    public static DateTimeOffset DayStartReminderPrompt(DateTimeOffset now)
    {
        var morning = new DateTimeOffset(now.Date.AddHours(QuietEndHour), now.Offset);
        return morning > now ? morning : now;
    }

    /// <summary>
    /// True when a reminder parked for a manual start is due its one nudge to the user. The nudge is
    /// the cue, not a firing: nothing is counted and nothing is logged, and once it has been given
    /// the loop stays quiet until the user presses 开始.
    /// </summary>
    public static bool IsStartPromptDue(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reminder);
        if (reminder.Paused
            || !reminder.AwaitingStart
            || reminder.StartPromptAt is not { } promptAt
            || now < promptAt)
        {
            return false;
        }
        return !IsQuietHour(state, now.Hour);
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

        state.CountdownRunning = false;
        state.CountdownEndsAt = null;
        state.CountdownRemainingSeconds = 0;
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

    /// <summary>
    /// Schedules the next cycle, or parks the loop for the night: a cycle that would land inside
    /// the quiet window (22:00–08:00) is not laid down at all, so nothing counts down on its own.
    /// The reminder waits for a manual start instead of quietly resuming when the window ends.
    /// </summary>
    public static void ScheduleNext(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        var raw = now.AddMinutes(Math.Clamp(reminder.IntervalMinutes, MinIntervalMinutes, MaxIntervalMinutes));
        if (IsQuietHour(state, raw.Hour))
        {
            reminder.AwaitingStart = true;
            reminder.NextAt = null;
            // Parked for the night with a click still owed: let the card say so once in the morning.
            reminder.StartPromptAt = DayStartReminderPrompt(now);
            return;
        }
        reminder.AwaitingStart = false;
        reminder.StartPromptAt = null;
        reminder.NextAt = raw;
    }

    /// <summary>
    /// The single exit every reminder action funnels through: a paused loop or one that has spent
    /// the day's firings waits without a next slot, anything else takes the next one from now.
    /// Keeping this in one place is what stops firing, check-in and undo from drifting apart.
    /// </summary>
    private static void ParkOrSchedule(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        if (reminder.Paused || IsReminderExhausted(reminder))
        {
            reminder.NextAt = null;
            return;
        }
        ScheduleNext(state, reminder, now);
    }

    /// <summary>Starts (or restarts) the loop from this moment, on the user's click.</summary>
    public static void StartReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        reminder.Paused = false;
        reminder.UndoStreak = 0;
        reminder.PauseStreak = 0;
        ScheduleNext(state, reminder, now);
    }

    /// <summary>True when this reminder has used up today's loop (a 0 count means "endless").</summary>
    public static bool IsReminderExhausted(FocusReminder reminder) =>
        reminder.RepeatTimes > 0 && reminder.FiredToday >= reminder.RepeatTimes;

    /// <summary>
    /// Lays down a schedule for any reminder that has none yet — but never one that is waiting to be
    /// started by hand, or one that has spent today's loop.
    /// </summary>
    public static void EnsureSchedules(FocusAssistantState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        foreach (var reminder in state.Reminders ?? [])
        {
            if (reminder is null || reminder.Paused || reminder.AwaitingStart)
            {
                continue;
            }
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
    /// count against today's loop grows, and the cycle restarts one interval from now. When the
    /// loop is used up the reminder waits for tomorrow instead.
    /// </summary>
    public static void FireReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reminder);
        EnsureDay(state, now);
        SettlePendingReminder(state, reminder);
        // The firing is stamped with the instant it was due, so a reminder that came back overdue
        // (app closed, machine asleep) still logs the time it should have gone off.
        var firedAt = reminder.NextAt is { } due ? due : now;
        reminder.FiredToday = Math.Min(999, reminder.FiredToday + 1);
        reminder.UndoStreak = 0;
        reminder.PauseStreak = 0;
        reminder.PendingAt = firedAt;
        ParkOrSchedule(state, reminder, now);
    }

    /// <summary>
    /// A check-in: counts for today, answers the pending firing and starts a whole new cycle from
    /// now. Checking in <em>before</em> the reminder is due is a record of its own ("提前打卡"),
    /// not a silent no-op: the day's count grows and the countdown restarts at the full interval.
    /// </summary>
    public static void CheckIn(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reminder);
        EnsureDay(state, now);
        // Early means the current cycle has not gone off yet and nobody is waiting for an answer.
        var early = reminder.PendingAt is null && reminder.NextAt is { } due && now < due;
        // The user answered this cycle, so it must not be booked as a miss later.
        reminder.PendingAt = null;
        // Answering the loop also ends a run of pause presses: "three presses in a row" has to stay
        // literally true even if a check-in ever becomes reachable while the loop is paused.
        reminder.PauseStreak = 0;
        reminder.TodayCount = Math.Min(999, reminder.TodayCount + 1);
        // An early check-in takes the cycle it answered out of the day's loop: the quota is spent
        // first, instead of the reminder still promising all of today's firings afterwards.
        if (early)
        {
            reminder.FiredToday = Math.Min(999, reminder.FiredToday + 1);
        }
        // The undo streak is deliberately left alone here: 打卡/撤销 clicked over and over is one
        // stream of corrections, and the third undo is what asks whether to start over.
        ParkOrSchedule(state, reminder, now);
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
    /// when each of them took place. Returns true when the user has now taken back three check-ins
    /// in a row, which is the card's cue to offer a clean restart.
    /// </summary>
    public static bool UndoCheckIn(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reminder);
        // No check-in left to take back: nothing to peel off and no row to write — but the press
        // itself is still the user talking to the card, so it counts. Three presses in a row on an
        // untouched reminder therefore still reach the "start this over" offer instead of the
        // button silently swallowing the click.
        if (reminder.TodayCount <= 0)
        {
            reminder.PauseStreak = 0;
            reminder.UndoStreak = Math.Min(99, reminder.UndoStreak + 1);
            return reminder.UndoStreak >= UndoStreakBeforeRestartPrompt;
        }
        reminder.TodayCount--;
        // Taking a check-in back is still an interaction with the loop, so it breaks a run of pause
        // presses the same way a check-in does.
        reminder.PauseStreak = 0;
        // The check-in it takes back had spent a cycle of the day's loop, so that one comes back
        // too; otherwise undoing after an early check-in would quietly eat a firing.
        if (reminder.FiredToday > 0)
        {
            reminder.FiredToday--;
        }
        reminder.UndoStreak = Math.Min(99, reminder.UndoStreak + 1);
        ParkOrSchedule(state, reminder, now);
        FocusUsageRules.Log(
            state,
            FocusUsageKind.Reminder,
            reminder.Name,
            UndoCheckInPhase,
            reminder.IntervalMinutes,
            now);
        return reminder.UndoStreak >= UndoStreakBeforeRestartPrompt;
    }

    /// <summary>
    /// Puts a reminder back to the start of the day from this moment: counters cleared, nothing
    /// pending, a full cycle ahead. The usage log keeps its rows — that is history, not a counter.
    /// </summary>
    public static void RestartFromScratch(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        reminder.PendingAt = null;
        reminder.FiredToday = 0;
        reminder.TodayCount = 0;
        reminder.UndoStreak = 0;
        reminder.PauseStreak = 0;
        reminder.Paused = false;
        reminder.AwaitingStart = false;
        ScheduleNext(state, reminder, now);
    }

    /// <summary>
    /// Pauses or resumes a reminder. Resuming starts the day's loop over, so a reminder whose count
    /// ran out can be brought back without waiting for midnight.
    /// Returns true when the pause button has now been pressed three times in a row: the card then
    /// asks whether this reminder should be shut down for the rest of the day.
    /// </summary>
    public static bool ToggleReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now, bool paused)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reminder);
        if (paused)
        {
            reminder.PauseStreak = Math.Min(99, reminder.PauseStreak + 1);
        }
        else
        {
            // Resuming means the user is still using the loop, so the run of pause presses is over.
            reminder.PauseStreak = 0;
        }

        if (reminder.Paused == paused)
        {
            // Repeating the state it is already in must not settle or reschedule anything — but the
            // press still counts, which is exactly how "pressed three times" is detected.
            return paused && reminder.PauseStreak >= PauseStreakBeforeClosePrompt;
        }

        reminder.Paused = paused;
        if (paused)
        {
            reminder.UndoStreak = 0;
            // Pausing abandons the cycle that is waiting for an answer, so it is booked as a miss.
            SettlePendingReminder(state, reminder);
            reminder.AwaitingStart = false;
            reminder.NextAt = null;
            reminder.StartPromptAt = null;
        }
        else
        {
            // The day's count starts over, so a reminder whose quota ran out comes back now instead
            // of waiting for midnight — and the resume path is the same one 开始 uses.
            reminder.FiredToday = 0;
            StartReminder(state, reminder, now);
        }
        return paused && reminder.PauseStreak >= PauseStreakBeforeClosePrompt;
    }

    /// <summary>
    /// Shuts the reminder down for the rest of today, the answer to the card's three-pause prompt:
    /// nothing counts down and nothing fires until the user starts it by hand, which is the same
    /// parked state a fresh day uses.
    /// </summary>
    public static void CloseForToday(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        SettlePendingReminder(state, reminder);
        reminder.Paused = false;
        reminder.AwaitingStart = true;
        reminder.NextAt = null;
        reminder.PauseStreak = 0;
    }

    /// <summary>
    /// Starts a reminder's day loop over from zero, for the card's "再次" button once the day's
    /// count is used up. Its check-in total is left alone: that is a record, not a limit.
    /// </summary>
    public static void RestartReminder(FocusAssistantState state, FocusReminder reminder, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        SettlePendingReminder(state, reminder);
        reminder.FiredToday = 0;
        reminder.UndoStreak = 0;
        reminder.Paused = false;
        ScheduleNext(state, reminder, now);
    }

    /// <summary>
    /// True when this reminder is due. A reminder that is waiting to be started by hand is never
    /// due, and one that would come due inside 22:00–08:00 parks there for the night and waits for
    /// that manual start instead of running by itself.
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
        bool editingInline)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (alertActive || alertLifted || editingInline || state.CountdownRunning || state.PhaseRunning)
        {
            return TimeSpan.FromSeconds(1d);
        }

        if (state.Mode == FocusCardMode.Reminder
            && ActiveReminder(state) is { Paused: false, AwaitingStart: false, NextAt: not null } activeReminder
            && !IsReminderExhausted(activeReminder))
        {
            return TimeSpan.FromSeconds(1d);
        }

        DateTimeOffset? earliestDue = null;
        var hasExhaustedReminder = false;
        foreach (var reminder in state.Reminders ?? [])
        {
            if (reminder is null || reminder.Paused)
            {
                continue;
            }
            // A parked loop still owes the user its morning nudge, so the tick has to wake for it.
            if (reminder.StartPromptAt is { } promptAt && (earliestDue is null || promptAt < earliestDue.Value))
            {
                earliestDue = promptAt;
            }
            if (reminder.AwaitingStart)
            {
                continue;
            }
            if (IsReminderExhausted(reminder))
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
