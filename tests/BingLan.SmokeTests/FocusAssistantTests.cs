using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;

namespace BingLan.SmokeTests;

internal static class FocusAssistantTests
{
    public static void Run()
    {
        TestSafeDefaultsAndLegacyMigration();
        TestAlertTopMostSuppressionMatrix();
        TestAlertSoundSuppressionMatrix();
        TestCountdownStateMachineAndSleepResume();
        TestPomodoroPhaseTransitionsAndSkipFix();
        TestRecurringRemindersAndQuietHours();
        TestDailyRollover();
        TestCrossDayIsPerReminder();
        TestUsageMaxEntriesCapAndCsvFormatting();
        TestIdleTimerScheduling();
        TestLengthParsingFormattingAndMinHeight();
        TestThemeExportExcludesFocusPersonalData();
    }

    private static void TestSafeDefaultsAndLegacyMigration()
    {
        var fresh = new FocusAssistantState();
        Check(!fresh.AlertSound, "AlertSound 必须默认关闭（false）");
        Check(!fresh.AlertTopMost, "AlertTopMost 必须默认关闭（false）");
        Check(fresh.AlertGlow, "AlertGlow 默认开启（卡片内温和视觉提示）");
        Check(fresh.QuietHoursEnabled, "QuietHoursEnabled 默认开启");
        Check(fresh.CountdownSeconds == FocusAssistantRules.DefaultCountdownSeconds, "倒计时默认 25 分钟");

        var experience = DesktopExperienceRules.CreateDefault();
        var focusComp = experience.GetComponent(DesktopComponentKind.FocusAssistant);
        Check(!focusComp.IsVisible, "DesktopComponentKind.FocusAssistant 默认不可见（opt-in）");
        Check(DesktopExperienceRules.GetComponentName(DesktopComponentKind.FocusAssistant) == "计时",
            "组件名称应为“计时”");

        // Legacy config without FocusAssistant property or FocusAssistant component entry must NEVER auto-create a visible card.
        var tempDir = Path.Combine(Path.GetTempPath(), $"binglan-focus-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new LocalStateStore(tempDir);
            var legacyJson = """
            {
              "SchemaVersion": 77,
              "DesktopExperience": {
                "ActivePreset": 0,
                "Components": [
                  { "Kind": 0, "IsVisible": true },
                  { "Kind": 1, "IsVisible": true },
                  { "Kind": 2, "IsVisible": true },
                  { "Kind": 3, "IsVisible": true },
                  { "Kind": 4, "IsVisible": true },
                  { "Kind": 5, "IsVisible": false },
                  { "Kind": 6, "IsVisible": false }
                ]
              }
            }
            """;
            File.WriteAllText(store.StatePath, legacyJson);

            var loaded = store.Load();
            Check(!loaded.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible,
                "旧配置迁移不得自动创建可见的计时卡片");
            Check(!loaded.FocusAssistant.AlertSound && !loaded.FocusAssistant.AlertTopMost,
                "旧配置迁移后的计时状态 AlertSound 与 AlertTopMost 均保持 false");
            Check(loaded.FocusAssistant.Reminders.Count == 1 && loaded.FocusAssistant.Reminders[0].Name == "喝水",
                "旧配置迁移后应规范化出默认提醒项");

            // Persistence round-trip preserves explicit opt-in & usage.
            loaded.FocusAssistant.AlertSound = true;
            loaded.FocusAssistant.AlertTopMost = true;
            loaded.FocusAssistant.CountdownSeconds = 900;
            loaded.FocusAssistant.TaskName = "深度编码";
            FocusUsageRules.Log(
                loaded.FocusAssistant,
                FocusUsageKind.Pomodoro,
                "深度编码",
                "专注",
                25d,
                new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.FromHours(8)));
            store.Save(loaded);

            var reloaded = store.Load();
            Check(reloaded.FocusAssistant.AlertSound && reloaded.FocusAssistant.AlertTopMost,
                "用户主动开启的提示音/置顶选项应在重启后保留");
            Check(reloaded.FocusAssistant.CountdownSeconds == 900
                && reloaded.FocusAssistant.TaskName == "深度编码"
                && reloaded.FocusAssistant.Usage.Count == 1,
                "计时配置与使用记录应正确持久化");

            // Schema 80 kept cross-day as one switch for the whole list; 81 moves it onto each
            // reminder, and the old global pair has to land on every existing reminder.
            var v80Json = """
            {
              "SchemaVersion": 80,
              "FocusAssistant": {
                "Mode": 2,
                "ReminderCrossDay": true,
                "ReminderCycleDays": 5,
                "Reminders": [
                  { "Id": "a", "Name": "喝水", "IntervalMinutes": 45, "RepeatTimes": 8 },
                  { "Id": "b", "Name": "起身活动", "IntervalMinutes": 60, "RepeatTimes": 4 }
                ]
              }
            }
            """;
            File.WriteAllText(store.StatePath, v80Json);
            var upgraded = store.Load();
            var upgradedFocus = upgraded.FocusAssistant;
            Check(upgraded.SchemaVersion == AppState.CurrentSchemaVersion,
                "v80 状态应升级到当前 schema");
            Check(upgradedFocus.Reminders.Count == 2
                && upgradedFocus.Reminders.All(item => item.CrossDay && item.CycleDays == 5),
                "v80 的全局跨天开关与天数应迁移到每一条现有提醒上");
            Check(upgradedFocus.ExtensionData is null
                || !upgradedFocus.ExtensionData.ContainsKey("ReminderCrossDay"),
                "迁移后不应把旧的全局键残留成扩展数据");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void TestAlertTopMostSuppressionMatrix()
    {
        // Verify enum numeric values match Win32 QUERY_USER_NOTIFICATION_STATE (QUNS_*).
        Check((int)UserNotificationState.NotPresent == 1, "QUNS_NOT_PRESENT == 1");
        Check((int)UserNotificationState.Busy == 2, "QUNS_BUSY == 2");
        Check((int)UserNotificationState.RunningD3dFullScreen == 3, "QUNS_RUNNING_D3D_FULL_SCREEN == 3");
        Check((int)UserNotificationState.PresentationMode == 4, "QUNS_PRESENTATION_MODE == 4");
        Check((int)UserNotificationState.AcceptsNotifications == 5, "QUNS_ACCEPTS_NOTIFICATIONS == 5");
        Check((int)UserNotificationState.QuietTime == 6, "QUNS_QUIET_TIME == 6");
        Check((int)UserNotificationState.App == 7, "QUNS_APP == 7");

        // Opt-in disabled or card hidden.
        Check(!FocusAssistantRules.ShouldAllowAlertTopMost(
            alertTopMostEnabled: false,
            isCardVisible: true,
            isFullScreenInFront: false,
            isTrueFullScreenInFront: false,
            gameModeActive: false,
            UserNotificationState.AcceptsNotifications), "未开启 AlertTopMost 时不得置顶");
        Check(!FocusAssistantRules.ShouldAllowAlertTopMost(
            alertTopMostEnabled: true,
            isCardVisible: false,
            isFullScreenInFront: false,
            isTrueFullScreenInFront: false,
            gameModeActive: false,
            UserNotificationState.AcceptsNotifications), "卡片不可见时不得置顶");

        // Fullscreen & BingLan game mode suppression.
        Check(!FocusAssistantRules.ShouldAllowAlertTopMost(
            true, true, isFullScreenInFront: true, isTrueFullScreenInFront: false, gameModeActive: false,
            UserNotificationState.AcceptsNotifications), "普通全屏前景时必须抑制置顶");
        Check(!FocusAssistantRules.ShouldAllowAlertTopMost(
            true, true, isFullScreenInFront: false, isTrueFullScreenInFront: true, gameModeActive: false,
            UserNotificationState.AcceptsNotifications), "真全屏前景时必须抑制置顶");
        Check(!FocusAssistantRules.ShouldAllowAlertTopMost(
            true, true, isFullScreenInFront: false, isTrueFullScreenInFront: false, gameModeActive: true,
            UserNotificationState.AcceptsNotifications), "冰蓝免打扰（游戏模式）期间必须抑制置顶");

        // All suppressed QUNS_* states: Busy (2), RunningD3dFullScreen (3), PresentationMode (4), QuietTime (6).
        var suppressedStates = new[]
        {
            UserNotificationState.Busy,
            UserNotificationState.RunningD3dFullScreen,
            UserNotificationState.PresentationMode,
            UserNotificationState.QuietTime
        };
        foreach (var quns in suppressedStates)
        {
            Check(FocusAssistantRules.IsSuppressedByUserNotificationState(quns),
                $"{quns} 必须被识别为抑制状态");
            Check(!FocusAssistantRules.ShouldAllowAlertTopMost(
                true, true, false, false, false, quns),
                $"系统处于 {quns} 时必须抑制置顶");
        }

        // Allowed QUNS_* states when opted in, visible, no fullscreen, no game mode.
        var allowedStates = new[]
        {
            UserNotificationState.Unknown,
            UserNotificationState.NotPresent,
            UserNotificationState.AcceptsNotifications,
            UserNotificationState.App
        };
        foreach (var quns in allowedStates)
        {
            Check(!FocusAssistantRules.IsSuppressedByUserNotificationState(quns),
                $"{quns} 不应被视为勿扰抑制状态");
            Check(FocusAssistantRules.ShouldAllowAlertTopMost(
                true, true, false, false, false, quns),
                $"用户显式开启且无全屏/免打扰时，{quns} 应允许短暂非激活置顶");
        }
    }

    private static void TestAlertSoundSuppressionMatrix()
    {
        // Opt-in disabled.
        Check(!FocusAssistantRules.ShouldAllowAlertSound(
            alertSoundEnabled: false,
            isFullScreenInFront: false,
            isTrueFullScreenInFront: false,
            gameModeActive: false,
            UserNotificationState.AcceptsNotifications), "未开启 AlertSound 时不得播放提示音");

        // Fullscreen & BingLan game mode suppression.
        Check(!FocusAssistantRules.ShouldAllowAlertSound(
            true, isFullScreenInFront: true, isTrueFullScreenInFront: false, gameModeActive: false,
            UserNotificationState.AcceptsNotifications), "普通全屏前景时必须抑制提示音");
        Check(!FocusAssistantRules.ShouldAllowAlertSound(
            true, isFullScreenInFront: false, isTrueFullScreenInFront: true, gameModeActive: false,
            UserNotificationState.AcceptsNotifications), "真全屏前景时必须抑制提示音");
        Check(!FocusAssistantRules.ShouldAllowAlertSound(
            true, isFullScreenInFront: false, isTrueFullScreenInFront: false, gameModeActive: true,
            UserNotificationState.AcceptsNotifications), "冰蓝免打扰（游戏模式）期间必须抑制提示音");

        // All suppressed QUNS_* states: Busy (2), RunningD3dFullScreen (3), PresentationMode (4), QuietTime (6).
        var suppressedStates = new[]
        {
            UserNotificationState.Busy,
            UserNotificationState.RunningD3dFullScreen,
            UserNotificationState.PresentationMode,
            UserNotificationState.QuietTime
        };
        foreach (var quns in suppressedStates)
        {
            Check(!FocusAssistantRules.ShouldAllowAlertSound(
                true, false, false, false, quns),
                $"系统处于 {quns} 时必须抑制提示音");
        }

        // Allowed QUNS_* states when opted in, no fullscreen, no game mode.
        var allowedStates = new[]
        {
            UserNotificationState.Unknown,
            UserNotificationState.NotPresent,
            UserNotificationState.AcceptsNotifications,
            UserNotificationState.App
        };
        foreach (var quns in allowedStates)
        {
            Check(FocusAssistantRules.ShouldAllowAlertSound(
                true, false, false, false, quns),
                $"用户显式开启且无全屏/免打扰时，{quns} 应允许播放提示音");
        }
    }

    private static void TestCountdownStateMachineAndSleepResume()
    {
        var offset = TimeSpan.FromHours(8);
        var start = new DateTimeOffset(2026, 6, 1, 10, 0, 0, offset);
        var state = new FocusAssistantState
        {
            CountdownSeconds = 20 * 60,
            CountdownRemainingSeconds = 20 * 60,
            CountdownTaskName = "写设计文档"
        };

        FocusAssistantRules.StartCountdown(state, start);
        Check(state.CountdownRunning && state.CountdownEndsAt == start.AddMinutes(20),
            "启动倒计时应记录绝对结束时间 CountdownEndsAt");

        // Simulate 14-minute system sleep/resume without intermediate ticks.
        var afterSleep = start.AddMinutes(14);
        Check(FocusAssistantRules.CountdownRemaining(state, afterSleep) == 6 * 60,
            "系统休眠唤醒后倒计时剩余时间必须按 EndsAt 精确计算不漂移");

        // Pause freezes exact remaining time.
        FocusAssistantRules.PauseCountdown(state, afterSleep);
        Check(!state.CountdownRunning && state.CountdownEndsAt is null && state.CountdownRemainingSeconds == 6 * 60,
            "暂停倒计时应冻结剩余秒数并清空 EndsAt");
        Check(FocusAssistantRules.CountdownRemaining(state, afterSleep.AddHours(2)) == 6 * 60,
            "暂停期间时间流逝不得减少剩余秒数");

        // Resume and run past EndsAt -> remaining clamps at 0, CompleteCountdown logs & parks.
        var resumed = afterSleep.AddMinutes(10);
        FocusAssistantRules.StartCountdown(state, resumed);
        var finished = resumed.AddMinutes(7);
        Check(FocusAssistantRules.CountdownRemaining(state, finished) == 0,
            "超过 EndsAt 后剩余秒数应为 0");

        FocusAssistantRules.CompleteCountdown(state, finished);
        Check(!state.CountdownRunning && state.CountdownRemainingSeconds == 0 && state.CountdownEndsAt is null,
            "非循环倒计时完成后应停在 0");
        Check(state.Usage.Count == 1
            && state.Usage[0].Kind == FocusUsageKind.Countdown
            && state.Usage[0].Name == "写设计文档"
            && Math.Abs(state.Usage[0].Minutes - 20d) < 0.01d,
            "倒计时完成应写入使用记录");

        // There is no 再次 for a countdown: 重置 is the only way to run it again.
        Check(!state.CountdownRunning && state.CountdownRemainingSeconds == 0,
            "倒计时没有自动续跑，也没有单独的再次入口");

        // A finished countdown stays finished: it never starts the next round by itself.
        var finishedRound = finished.AddMinutes(20);
        FocusAssistantRules.CompleteCountdown(state, finishedRound);
        Check(!state.CountdownRunning
            && state.CountdownRemainingSeconds == 0
            && state.Usage.Count == 2,
            "倒计时结束后应停在 0，不得自动续跑");

        // Reset restores full length and stops timer.
        FocusAssistantRules.ResetCountdown(state);
        Check(!state.CountdownRunning && state.CountdownEndsAt is null && state.CountdownRemainingSeconds == 20 * 60,
            "ResetCountdown 应停止计时并还原满时长");

        // Corrupted running state with missing EndsAt is repaired by Normalize.
        state.CountdownRunning = true;
        state.CountdownEndsAt = null;
        state.CountdownSeconds = 0;
        FocusAssistantRules.Normalize(state, finished);
        Check(!state.CountdownRunning && state.CountdownSeconds == FocusAssistantRules.DefaultCountdownSeconds,
            "Normalize 应修复缺少 EndsAt 的运行标志与非正数时长");
    }

    private static void TestPomodoroPhaseTransitionsAndSkipFix()
    {
        var offset = TimeSpan.FromHours(8);
        var t0 = new DateTimeOffset(2026, 6, 1, 9, 0, 0, offset);
        var state = new FocusAssistantState
        {
            FocusMinutes = 25,
            ShortBreakMinutes = 5,
            LongBreakMinutes = 15,
            LongBreakEvery = 3,
            TaskName = "重构计时卡"
        };
        FocusAssistantRules.Normalize(state, t0);

        // Focus #1 with sleep jump.
        FocusAssistantRules.StartPhase(state, t0);
        Check(FocusAssistantRules.PhaseRemaining(state, t0.AddMinutes(10)) == 15 * 60,
            "番茄钟休眠唤醒应按 PhaseEndsAt 精确计算剩余时间");
        FocusAssistantRules.PausePhase(state, t0.AddMinutes(10));
        Check(!state.PhaseRunning && state.PhaseRemainingSeconds == 15 * 60, "番茄钟暂停应保留余量");

        // Advance Focus #1 -> ShortBreak.
        var completed1 = FocusAssistantRules.AdvancePhase(state, t0.AddMinutes(25));
        Check(completed1
            && state.Phase == PomodoroPhase.ShortBreak
            && state.CompletedInCycle == 1
            && state.TodayPomodoros == 1
            && state.TodayFocusMinutes == 25
            && !state.PhaseRunning
            && state.PhaseRemainingSeconds == 5 * 60,
            "第 1 个专注结束后应进入短休并累计今日番茄统计");

        // Skip ShortBreak -> Focus, MUST preserve CompletedInCycle == 1!
        FocusAssistantRules.SkipPhase(state);
        Check(state.Phase == PomodoroPhase.Focus
            && state.CompletedInCycle == 1
            && state.PhaseRemainingSeconds == 25 * 60,
            "跳过短休进入下一轮专注时不得清零 CompletedInCycle");

        // Advance Focus #2 -> ShortBreak -> Advance ShortBreak -> Focus #3.
        FocusAssistantRules.AdvancePhase(state, t0.AddMinutes(55));
        Check(state.Phase == PomodoroPhase.ShortBreak && state.CompletedInCycle == 2, "第 2 个专注后进入短休");
        var completedBreak = FocusAssistantRules.AdvancePhase(state, t0.AddMinutes(60));
        Check(!completedBreak && state.Phase == PomodoroPhase.Focus && state.CompletedInCycle == 2,
            "短休结束后返回专注且保持轮次计数");

        // Advance Focus #3 -> LongBreak (since LongBreakEvery == 3).
        var completed3 = FocusAssistantRules.AdvancePhase(state, t0.AddMinutes(85));
        Check(completed3
            && state.Phase == PomodoroPhase.LongBreak
            && state.CompletedInCycle == 3
            && state.TodayPomodoros == 3
            && state.TodayFocusMinutes == 75
            && state.PhaseRemainingSeconds == 15 * 60,
            "达到 LongBreakEvery 后应进入长休");

        // Advance LongBreak -> Focus and reset cycle counter.
        FocusAssistantRules.AdvancePhase(state, t0.AddMinutes(100));
        Check(state.Phase == PomodoroPhase.Focus && state.CompletedInCycle == 0,
            "长休结束后应重置周期轮次回到专注");

        // Skipping LongBreak also resets CompletedInCycle to 0.
        state.CompletedInCycle = 3;
        state.Phase = PomodoroPhase.LongBreak;
        FocusAssistantRules.SkipPhase(state);
        Check(state.Phase == PomodoroPhase.Focus && state.CompletedInCycle == 0,
            "跳过长休应重置周期轮次");

        // StartFreshFocus from LongBreak starts running Focus immediately.
        state.CompletedInCycle = 3;
        state.Phase = PomodoroPhase.LongBreak;
        FocusAssistantRules.StartFreshFocus(state, t0.AddMinutes(110));
        Check(state.Phase == PomodoroPhase.Focus
            && state.CompletedInCycle == 0
            && state.PhaseRunning
            && state.PhaseEndsAt == t0.AddMinutes(135),
            "StartFreshFocus 应立即开启新一轮专注");
    }

    private static void TestRecurringRemindersAndQuietHours()
    {
        var offset = TimeSpan.FromHours(8);
        var state = new FocusAssistantState { QuietHoursEnabled = true };
        var daytime = new DateTimeOffset(2026, 6, 1, 14, 0, 0, offset);
        FocusAssistantRules.Normalize(state, daytime);

        // Quiet hours boundary checks: 22..23 and 0..7 are quiet; 8..21 are active.
        Check(FocusAssistantRules.IsQuietHour(state, 22)
            && FocusAssistantRules.IsQuietHour(state, 23)
            && FocusAssistantRules.IsQuietHour(state, 0)
            && FocusAssistantRules.IsQuietHour(state, 7), "22:00–07:59 属于静默时段");
        Check(!FocusAssistantRules.IsQuietHour(state, 8)
            && !FocusAssistantRules.IsQuietHour(state, 12)
            && !FocusAssistantRules.IsQuietHour(state, 21), "08:00–21:59 不属于静默时段");

        // A cycle that would land inside 22:00–08:00 is not laid down at all: the reminder parks
        // and waits for a manual start instead of quietly resuming at 08:00.
        var reminder = state.Reminders[0];
        Check(reminder.Name == "喝水" && reminder.Paused && reminder.NextAt is null,
            "自带的喝水提醒应默认暂停，用户启动后才计时");

        var lateEvening = new DateTimeOffset(2026, 6, 1, 21, 45, 0, offset);
        reminder.Paused = false;
        reminder.AwaitingStart = false;
        reminder.NextAt = null;
        FocusAssistantRules.ScheduleNext(state, reminder, lateEvening);
        Check(reminder.AwaitingStart && reminder.NextAt is null,
            "21:45 + 45 分钟落入夜间静默时应停在待开始，不排下次时间");

        var earlyMorning = new DateTimeOffset(2026, 6, 2, 2, 30, 0, offset);
        reminder.NextAt = null;
        FocusAssistantRules.ScheduleNext(state, reminder, earlyMorning);
        Check(reminder.AwaitingStart && reminder.NextAt is null,
            "凌晨排程落入静默时段时也应停在待开始");

        var justBeforeEnd = new DateTimeOffset(2026, 6, 2, 7, 30, 0, offset);
        reminder.NextAt = null;
        FocusAssistantRules.ScheduleNext(state, reminder, justBeforeEnd);
        Check(!reminder.AwaitingStart && reminder.NextAt == new DateTimeOffset(2026, 6, 2, 8, 15, 0, offset),
            "07:30 + 45 分钟 = 08:15 已离开静默时段，应正常排程");

        // IsReminderDue inside quiet hours parks the loop instead of firing it.
        reminder.Paused = false;

        // A reminder still ahead keeps its time during quiet hours.
        var startedEarly = new DateTimeOffset(2026, 6, 2, 7, 45, 0, offset);
        reminder.AwaitingStart = false;
        reminder.NextAt = startedEarly.AddMinutes(45);
        Check(!FocusAssistantRules.IsReminderDue(state, reminder, startedEarly.AddMinutes(1))
            && reminder.NextAt == startedEarly.AddMinutes(45),
            "静默时段内尚未到期的提醒应保持原时间");

        reminder.NextAt = new DateTimeOffset(2026, 6, 1, 22, 30, 0, offset);
        var atNight = new DateTimeOffset(2026, 6, 1, 23, 0, 0, offset);
        Check(!FocusAssistantRules.IsReminderDue(state, reminder, atNight)
            && reminder.AwaitingStart
            && reminder.NextAt is null,
            "静默时段内到期的提醒不得触发，应停在待开始等用户点开始");

        // Quiet hours disabled -> schedules and fires on time at night.
        state.QuietHoursEnabled = false;
        reminder.AwaitingStart = false;
        reminder.NextAt = null;
        FocusAssistantRules.ScheduleNext(state, reminder, lateEvening);
        Check(reminder.NextAt == new DateTimeOffset(2026, 6, 1, 22, 30, 0, offset),
            "关闭静默时间后 21:45 + 45 分钟应准时安排在 22:30");
        Check(FocusAssistantRules.IsReminderDue(state, reminder, reminder.NextAt!.Value),
            "关闭静默时间后夜间到点提醒应正常触发");

        // RepeatTimes cap, unresolved firing settlement, RestartReminder, CheckIn & UndoCheckIn.
        reminder.RepeatTimes = 2;
        reminder.FiredToday = 0;
        reminder.DayKey = FocusAssistantRules.DayKey(daytime);
        reminder.NextAt = daytime;
        reminder.PendingAt = null;
        FocusAssistantRules.FireReminder(state, reminder, daytime);
        Check(reminder.FiredToday == 1
            && reminder.PendingAt == daytime
            && !FocusAssistantRules.IsReminderExhausted(reminder)
            && reminder.NextAt is not null,
            "第 1 次触发后应记下待打卡并按间隔排定下次");
        FocusAssistantRules.FireReminder(state, reminder, daytime.AddMinutes(45));
        Check(reminder.FiredToday == 2
            && FocusAssistantRules.IsReminderExhausted(reminder)
            && reminder.NextAt is null
            && reminder.PendingAt == daytime.AddMinutes(45),
            "达到每日循环次数上限后应耗尽并清空 NextAt");
        Check(FocusUsageRules.Count(state, FocusUsageKind.Reminder) == 1
            && state.Usage.Any(entry => entry.Kind == FocusUsageKind.Reminder && entry.Phase == FocusAssistantRules.MissedCheckInPhase),
            "上一响没打卡就再次触发时，应补记一条“未打卡”");

        FocusAssistantRules.CheckIn(state, reminder, daytime.AddMinutes(50));
        Check(reminder.TodayCount == 1
            && reminder.PendingAt is null
            && state.Usage.Any(entry => entry.Kind == FocusUsageKind.Reminder && entry.Phase == FocusAssistantRules.CheckInPhase),
            "打卡应结算待打卡、增加今日次数并记录日志");
        FocusAssistantRules.RestartReminder(state, reminder, daytime.AddMinutes(55));
        Check(reminder.FiredToday == 0 && reminder.TodayCount == 1 && !reminder.Paused && reminder.NextAt is not null,
            "RestartReminder 应清零今日触发次数、保留打卡统计并重新排程");
        Check(!FocusAssistantRules.UndoCheckIn(state, reminder, daytime.AddMinutes(56)) && reminder.TodayCount == 0,
            "撤销打卡应减 1 且未到三次时不询问");

        // Three undos in a row asks whether to start the reminder over.
        reminder.TodayCount = 5;
        reminder.UndoStreak = 0;
        var askedAt = daytime.AddMinutes(57);
        Check(!FocusAssistantRules.UndoCheckIn(state, reminder, askedAt), "第 1 次撤销不询问");
        Check(!FocusAssistantRules.UndoCheckIn(state, reminder, askedAt), "第 2 次撤销不询问");
        Check(FocusAssistantRules.UndoCheckIn(state, reminder, askedAt), "第 3 次连续撤销应询问是否从头开始");
        FocusAssistantRules.RestartFromScratch(state, reminder, askedAt);
        Check(reminder.TodayCount == 0 && reminder.FiredToday == 0 && reminder.UndoStreak == 0,
            "从头开始应清零今日打卡与触发次数");
        // No check-in left to take back: the presses still count, so three in a row still asks.
        reminder.TodayCount = 0;
        reminder.UndoStreak = 0;
        Check(!FocusAssistantRules.UndoCheckIn(state, reminder, askedAt), "打卡为 0 时第 1 次撤销不询问");
        Check(!FocusAssistantRules.UndoCheckIn(state, reminder, askedAt), "打卡为 0 时第 2 次撤销不询问");
        Check(FocusAssistantRules.UndoCheckIn(state, reminder, askedAt), "打卡为 0 时第 3 次撤销仍应询问");
        reminder.UndoStreak = 0;
        reminder.TodayCount = 3;

        // Pause & resume, and three pause presses in a row.
        Check(!FocusAssistantRules.ToggleReminder(state, reminder, daytime.AddMinutes(60), paused: true),
            "第 1 次暂停不询问");
        Check(reminder.Paused && reminder.NextAt is null, "暂停提醒应清空 NextAt");
        Check(!FocusAssistantRules.ToggleReminder(state, reminder, daytime.AddMinutes(61), paused: true)
            && reminder.PauseStreak == 2,
            "重复按暂停应累计次数而不切换状态");
        Check(FocusAssistantRules.ToggleReminder(state, reminder, daytime.AddMinutes(62), paused: true),
            "连续三次暂停应询问是否关闭提醒");
        reminder.PauseStreak = 0;
        Check(!FocusAssistantRules.ToggleReminder(state, reminder, daytime.AddMinutes(63), paused: false)
            && !reminder.Paused
            && reminder.PauseStreak == 0
            && reminder.NextAt == daytime.AddMinutes(63).AddMinutes(reminder.IntervalMinutes),
            "恢复提醒应清零暂停连击并重新安排 NextAt");

        // Close for today parks the loop until a manual start.
        FocusAssistantRules.CloseForToday(state, reminder, daytime.AddMinutes(70));
        Check(!reminder.Paused && reminder.AwaitingStart && reminder.NextAt is null,
            "关闭提醒后应停在待开始，而不是标记为暂停");

        // Ticking never lays a schedule for a parked reminder.
        FocusAssistantRules.Tick(state, daytime.AddMinutes(75));
        Check(reminder.NextAt is null, "Ticking 不得替待开始的提醒排程");

        // Add / Remove bounds (1..8) and name truncation.
        for (var i = 0; i < 10; i++)
        {
            FocusAssistantRules.AddReminder(state, daytime, $"超级长的提醒名字测试{i}一二三四五");
        }
        FocusAssistantRules.NormalizeReminders(state, daytime);
        Check(state.Reminders.Count == FocusAssistantRules.MaxReminders,
            $"提醒数量上限应为 {FocusAssistantRules.MaxReminders}");
        Check(state.Reminders.All(r => r.Name.Length <= FocusAssistantRules.MaxReminderNameLength),
            "提醒名称应被截断至最大允许长度");

        while (state.Reminders.Count > 1)
        {
            FocusAssistantRules.RemoveReminder(state, state.Reminders[^1].Id);
        }
        var lastId = state.Reminders[0].Id;
        FocusAssistantRules.RemoveReminder(state, lastId);
        Check(state.Reminders.Count == 1 && state.Reminders[0].Id == lastId,
            "提醒列表至少保留 1 条，删除最后一条应为空操作");
    }

    private static void TestDailyRollover()
    {
        var offset = TimeSpan.FromHours(8);
        var day1 = new DateTimeOffset(2026, 6, 1, 16, 0, 0, offset);
        var day2 = new DateTimeOffset(2026, 6, 2, 9, 0, 0, offset);

        var state = new FocusAssistantState
        {
            PomodoroDayKey = FocusAssistantRules.DayKey(day1),
            TodayPomodoros = 6,
            TodayFocusMinutes = 150,
            Reminders =
            [
                new FocusReminder
                {
                    Name = "喝水",
                    IntervalMinutes = 45,
                    RepeatTimes = 2,
                    FiredToday = 2,
                    TodayCount = 5,
                    NextAt = null,
                    Paused = false,
                    DayKey = FocusAssistantRules.DayKey(day1)
                },
                new FocusReminder
                {
                    Name = "拉伸",
                    IntervalMinutes = 60,
                    FiredToday = 1,
                    TodayCount = 1,
                    NextAt = null,
                    Paused = true,
                    DayKey = FocusAssistantRules.DayKey(day1)
                }
            ]
        };

        FocusAssistantRules.EnsureDay(state, day2);

        Check(state.PomodoroDayKey == "2026-06-02"
            && state.TodayPomodoros == 0
            && state.TodayFocusMinutes == 0,
            "跨天应清零今日番茄个数与专注分钟数");
        Check(state.Reminders[0].DayKey == "2026-06-02"
            && state.Reminders[0].TodayCount == 0
            && state.Reminders[0].FiredToday == 0
            && state.Reminders[0].AwaitingStart
            && state.Reminders[0].NextAt is null,
            "跨天应重置活跃提醒计数，并停在待开始等用户手动点开始");
        Check(state.Reminders[1].DayKey == "2026-06-02"
            && state.Reminders[1].TodayCount == 0
            && state.Reminders[1].FiredToday == 0
            && state.Reminders[1].NextAt is null,
            "跨天重置暂停提醒计数时应保持暂停（NextAt 为 null）");

        // A fresh day nudges once in the morning instead of staying silent until the user notices.
        var active = state.Reminders[0];
        Check(active.StartPromptAt == new DateTimeOffset(2026, 6, 2, 9, 0, 0, offset),
            "跨天后应在当天 08:00 之后立刻提示手动开始（已过点则用当前时刻）");
        Check(!FocusAssistantRules.IsStartPromptDue(state, active, day2.AddMinutes(-1)),
            "提示时间未到不应打扰");
        Check(FocusAssistantRules.IsStartPromptDue(state, active, day2.AddMinutes(1)),
            "跨天后的早上应提示一次，让用户手动开始");
        Check(state.Reminders[1].StartPromptAt is null,
            "暂停中的提醒跨天后不应排队早上提示");
        // Starting it by hand clears the nudge: it is a one-shot, not a recurring alarm.
        FocusAssistantRules.StartReminder(state, active, day2.AddMinutes(2));
        Check(active.StartPromptAt is null && !active.AwaitingStart && active.NextAt is not null,
            "手动开始后应清掉早上提示并正常排程");

        // Cross-day is each reminder's own switch: the same counters ride through midnight until
        // that reminder's cycle runs out.
        var cycle = new FocusReminder
        {
            Name = "喝水",
            IntervalMinutes = 45,
            RepeatTimes = 3,
            FiredToday = 2,
            TodayCount = 2,
            Paused = false,
            CrossDay = true,
            CycleDays = 3,
            DayKey = FocusAssistantRules.DayKey(day2),
            CycleDayIndex = 1
        };
        state.Reminders = [cycle];
        FocusAssistantRules.EnsureDay(state, day2.AddDays(1));
        Check(cycle.CycleDayIndex == 2 && cycle.TodayCount == 2 && cycle.FiredToday == 2 && cycle.NextAt is null,
            "跨天开启后周期内跨夜应只推进第几天，计数与待结算都保留");

        // A machine that slept through days: the cycle counts the days it skipped.
        FocusAssistantRules.EnsureDay(state, day2.AddDays(2));
        Check(cycle.CycleDayIndex == 3 && cycle.TodayCount == 2,
            "机器睡过一天后仍按实际天数推进周期");

        // Day 4 is past the 3-day cycle: settle and open a fresh one.
        FocusAssistantRules.EnsureDay(state, day2.AddDays(3));
        Check(cycle.CycleDayIndex == 1 && cycle.TodayCount == 0 && cycle.FiredToday == 0 && cycle.AwaitingStart,
            "周期用完后应结算并重开，回到待开始");

        // Turning cross-day off puts that reminder back on the nightly settle.
        cycle.CrossDay = false;
        cycle.DayKey = FocusAssistantRules.DayKey(day2.AddDays(3));
        cycle.TodayCount = 2;
        cycle.FiredToday = 2;
        cycle.AwaitingStart = false;
        FocusAssistantRules.EnsureDay(state, day2.AddDays(4));
        Check(cycle.CycleDayIndex == 1 && cycle.TodayCount == 0 && cycle.FiredToday == 0 && cycle.AwaitingStart,
            "关闭跨天后应恢复每天零点结算");
    }

    /// <summary>One reminder crossing midnight must leave the one next to it settling as usual.</summary>
    private static void TestCrossDayIsPerReminder()
    {
        var offset = TimeSpan.FromHours(8);
        var day1 = new DateTimeOffset(2026, 6, 1, 10, 0, 0, offset);
        var day2 = day1.AddDays(1);
        var state = new FocusAssistantState
        {
            Reminders =
            [
                new FocusReminder
                {
                    Name = "喝水",
                    RepeatTimes = 5,
                    FiredToday = 3,
                    TodayCount = 2,
                    CrossDay = true,
                    CycleDays = 3,
                    DayKey = FocusAssistantRules.DayKey(day1)
                },
                new FocusReminder
                {
                    Name = "起身活动",
                    RepeatTimes = 5,
                    FiredToday = 3,
                    TodayCount = 2,
                    CrossDay = false,
                    CycleDays = 3,
                    DayKey = FocusAssistantRules.DayKey(day1)
                }
            ]
        };

        FocusAssistantRules.EnsureDay(state, day2);
        var crossing = state.Reminders[0];
        var daily = state.Reminders[1];
        Check(crossing.CycleDayIndex == 2 && crossing.FiredToday == 3 && crossing.TodayCount == 2,
            "只开跨天的那条提醒跨夜后应保留计数与周期天数");
        Check(daily.CycleDayIndex == 1 && daily.FiredToday == 0 && daily.TodayCount == 0 && daily.AwaitingStart,
            "没开跨天的提醒即使邻居跨天，也应在零点结算并等手动开始");
        Check(FocusAssistantRules.ReminderCycleLength(crossing) == 3
            && FocusAssistantRules.ReminderCycleLength(daily) == 1,
            "同一列表里两条提醒的结算周期应各自独立");

        // A cycle length typed for the daily reminder stays inert until that one is switched on.
        daily.CycleDays = 9;
        Check(FocusAssistantRules.ReminderCycleLength(daily) == 1,
            "没开跨天时天数设置不应生效");
        daily.CrossDay = true;
        Check(FocusAssistantRules.ReminderCycleLength(daily) == 9,
            "打开跨天后应按自己填的天数结算");
    }

    private static void TestUsageMaxEntriesCapAndCsvFormatting()
    {
        var offset = TimeSpan.FromHours(8);
        var baseTime = new DateTimeOffset(2026, 1, 1, 8, 0, 0, offset);
        var state = new FocusAssistantState();

        // Overflow past MaxEntries (1200) -> oldest entries trimmed, newest kept.
        for (var i = 0; i < FocusUsageRules.MaxEntries + 50; i++)
        {
            FocusUsageRules.Log(state, FocusUsageKind.Countdown, $"任务-{i}", "倒计时", 10d, baseTime.AddMinutes(i));
        }
        Check(state.Usage.Count == FocusUsageRules.MaxEntries,
            $"使用记录上限必须严格截断为 {FocusUsageRules.MaxEntries}");
        Check(state.Usage[0].Name == "任务-50" && state.Usage[^1].Name == $"任务-{FocusUsageRules.MaxEntries + 49}",
            "截断时应丢弃最旧记录并保留最新记录");

        // CSV formatting: header, kind filtering, chronological order, RFC 4180 quoting.
        var csvState = new FocusAssistantState();
        var tLater = new DateTimeOffset(2026, 6, 1, 11, 30, 0, offset);
        var tEarlier = new DateTimeOffset(2026, 6, 1, 9, 5, 0, offset);
        FocusUsageRules.Log(csvState, FocusUsageKind.Pomodoro, "评审, \"核心\"模块", "专注", 25d, tLater);
        FocusUsageRules.Log(csvState, FocusUsageKind.Pomodoro, "早晨规划", "短休", 5.5d, tEarlier);
        FocusUsageRules.Log(csvState, FocusUsageKind.Reminder, "喝水", "打卡", 45d, tEarlier);

        var csv = FocusUsageRules.ToCsv(csvState, FocusUsageKind.Pomodoro);
        var lines = csv.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Check(lines.Length == 3, "导出番茄 CSV 应只包含表头与 2 条番茄记录");
        Check(lines[0] == "时间,类型,名称,内容,时长（分钟）", "CSV 表头应准确");
        Check(lines[1] == "2026-06-01 09:05,番茄,早晨规划,短休,5.5", "CSV 应按时间从早到晚排序");
        Check(lines[2] == "2026-06-01 11:30,番茄,\"评审, \"\"核心\"\"模块\",专注,25",
            "包含逗号与双引号的名称必须按 RFC 4180 转义");

        // CSV formula-injection neutralization (=, +, -, @, leading \t/\r, whitespace-prefixed formula).
        var formulaState = new FocusAssistantState();
        FocusUsageRules.Log(formulaState, FocusUsageKind.Countdown, "=CMD|' /C calc'!A0", "完成", 5d, tEarlier);
        FocusUsageRules.Log(formulaState, FocusUsageKind.Countdown, "+1+1", "完成", 5d, tEarlier.AddMinutes(1));
        FocusUsageRules.Log(formulaState, FocusUsageKind.Countdown, "-2+3", "完成", 5d, tEarlier.AddMinutes(2));
        FocusUsageRules.Log(formulaState, FocusUsageKind.Countdown, "@SUM(A1:A2)", "完成", 5d, tEarlier.AddMinutes(3));
        FocusUsageRules.Log(formulaState, FocusUsageKind.Countdown, "=1,2", "完成", 5d, tEarlier.AddMinutes(4));
        // Directly added entries simulate deserialized state carrying leading whitespace / control chars.
        formulaState.Usage.Add(new FocusUsageEntry
        {
            Kind = FocusUsageKind.Countdown,
            Name = "  =HYPERLINK(\"https://x\")",
            Phase = "完成",
            Minutes = 5d,
            At = tEarlier.AddMinutes(5)
        });
        formulaState.Usage.Add(new FocusUsageEntry
        {
            Kind = FocusUsageKind.Countdown,
            Name = "\t=1+1",
            Phase = "完成",
            Minutes = 5d,
            At = tEarlier.AddMinutes(6)
        });
        formulaState.Usage.Add(new FocusUsageEntry
        {
            Kind = FocusUsageKind.Countdown,
            Name = "\rpayload",
            Phase = "完成",
            Minutes = 5d,
            At = tEarlier.AddMinutes(7)
        });

        var formulaCsv = FocusUsageRules.ToCsv(formulaState, FocusUsageKind.Countdown);
        Check(formulaCsv.Contains(",'=CMD|' /C calc'!A0,", StringComparison.Ordinal),
            "以 = 开头的单元格必须前缀单引号防 CSV 公式注入");
        Check(formulaCsv.Contains(",'+1+1,", StringComparison.Ordinal)
            && formulaCsv.Contains(",'-2+3,", StringComparison.Ordinal)
            && formulaCsv.Contains(",'@SUM(A1:A2),", StringComparison.Ordinal),
            "以 +、-、@ 开头的单元格必须前缀单引号");
        Check(formulaCsv.Contains(",\"'  =HYPERLINK(\"\"https://x\"\")\",", StringComparison.Ordinal),
            "前置空白后接 = 的单元格必须前缀单引号并正确 RFC 4180 转义");
        Check(formulaCsv.Contains(",'\t=1+1,", StringComparison.Ordinal),
            "以制表符开头的单元格必须前缀单引号");
        Check(formulaCsv.Contains(",\"'=1,2\",", StringComparison.Ordinal),
            "同时含公式前缀与逗号的单元格必须先中和公式再加引号");
        Check(formulaCsv.Contains(",\"'\rpayload\",", StringComparison.Ordinal),
            "以回车符开头的单元格必须前缀单引号并加引号");
    }

    private static void TestIdleTimerScheduling()
    {
        var offset = TimeSpan.FromHours(8);
        var now = new DateTimeOffset(2026, 6, 1, 14, 0, 0, offset);
        var state = new FocusAssistantState
        {
            Mode = FocusCardMode.Countdown,
            CountdownRunning = false,
            PhaseRunning = false,
            Reminders =
            [
                new FocusReminder
                {
                    Name = "喝水",
                    IntervalMinutes = 45,
                    Paused = true,
                    NextAt = null,
                    DayKey = "2026-06-01"
                }
            ]
        };

        Check(FocusAssistantRules.ResolveTimerInterval(state, now, alertActive: false, alertLifted: false, editingInline: false) is null,
            "全部空闲且无活跃提醒时应返回 null（完全停止计时器）");

        Check(FocusAssistantRules.ResolveTimerInterval(state, now, alertActive: true, alertLifted: false, editingInline: false) == TimeSpan.FromSeconds(1),
            "告警激活期间应维持 1 秒 tick");

        // Active reminder 20 minutes away while viewing idle Countdown tab -> coarse interval (<= 30s), NOT 1s.
        state.Reminders[0].Paused = false;
        state.Reminders[0].NextAt = now.AddMinutes(20);
        var coarse = FocusAssistantRules.ResolveTimerInterval(state, now, false, false, false);
        Check(coarse == TimeSpan.FromSeconds(30),
            "倒计时空闲且仅后台提醒在 20 分钟后到期时应使用低频 30 秒间隔");

        // Same reminder on Reminder tab -> live 1s dial ticking.
        state.Mode = FocusCardMode.Reminder;
        Check(FocusAssistantRules.ResolveTimerInterval(state, now, false, false, false) == TimeSpan.FromSeconds(1),
            "停留在提醒页签且有活跃提醒时应使用 1 秒间隔刷新表盘");

        // Countdown running -> 1s ticking.
        state.Mode = FocusCardMode.Countdown;
        state.CountdownRunning = true;
        Check(FocusAssistantRules.ResolveTimerInterval(state, now, false, false, false) == TimeSpan.FromSeconds(1),
            "倒计时运行中应使用 1 秒间隔");
    }

    private static void TestLengthParsingFormattingAndMinHeight()
    {
        Check(FocusAssistantRules.TryParseCountdownLength("25", out var s1) && s1 == 1500, "25 分钟 -> 1500 秒");
        Check(FocusAssistantRules.TryParseCountdownLength("1.5", out var s2) && s2 == 90, "1.5 分钟 -> 90 秒");
        Check(FocusAssistantRules.TryParseCountdownLength("25:00", out var s3) && s3 == 1500, "25:00 -> 1500 秒");
        Check(FocusAssistantRules.TryParseCountdownLength("1:02:05", out var s4) && s4 == 3725, "1:02:05 -> 3725 秒");
        Check(FocusAssistantRules.TryParseCountdownLength("0.01", out var s5) && s5 == FocusAssistantRules.MinCountdownSeconds,
            "过短输入应钳制到最短 5 秒");
        Check(!FocusAssistantRules.TryParseCountdownLength("", out _)
            && !FocusAssistantRules.TryParseCountdownLength("abc", out _)
            && !FocusAssistantRules.TryParseCountdownLength("-5", out _)
            && !FocusAssistantRules.TryParseCountdownLength("NaN", out _)
            && !FocusAssistantRules.TryParseCountdownLength("1:2:3:4", out _),
            "非法时长输入应返回 false");

        Check(FocusAssistantRules.FormatClock(0) == "00:00"
            && FocusAssistantRules.FormatClock(65) == "01:05"
            && FocusAssistantRules.FormatClock(3661) == "1:01:01",
            "FormatClock 应正确格式化 mm:ss 与 h:mm:ss");

        var compact = DesktopExperienceRules.CalculateFocusAssistantMinHeight(1d, DesktopInformationDensity.Compact);
        var standard = DesktopExperienceRules.CalculateFocusAssistantMinHeight(1d, DesktopInformationDensity.Standard);
        var comfortable = DesktopExperienceRules.CalculateFocusAssistantMinHeight(1d, DesktopInformationDensity.Comfortable);
        var largerFont = DesktopExperienceRules.CalculateFocusAssistantMinHeight(1.3d, DesktopInformationDensity.Standard);
        Check(compact < standard && standard < comfortable && standard < largerFont,
            "计时卡片最小高度应随密度与字号比例单调增长");
    }

    private static void TestThemeExportExcludesFocusPersonalData()
    {
        var state = new AppState();
        state.FocusAssistant.TaskName = "机密项目冲刺-SecretPomodoroTask";
        state.FocusAssistant.CountdownTaskName = "机密倒计时-SecretCountdownTask";
        state.FocusAssistant.Reminders =
        [
            new FocusReminder { Name = "私密吃药提醒", IntervalMinutes = 60, DayKey = "2026-06-01" }
        ];
        FocusUsageRules.Log(
            state.FocusAssistant,
            FocusUsageKind.Pomodoro,
            "机密项目冲刺-SecretPomodoroTask",
            "专注",
            25d,
            new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.FromHours(8)));

        var package = ThemeRules.Export(state, "隐私检查主题", new ThemeArea(0, 0, 1920, 1080), new Version(1, 0, 0));
        var json = JsonSerializer.Serialize(package);

        Check(!json.Contains("SecretPomodoroTask", StringComparison.Ordinal)
            && !json.Contains("SecretCountdownTask", StringComparison.Ordinal)
            && !json.Contains("私密吃药提醒", StringComparison.Ordinal)
            && !json.Contains("FocusUsage", StringComparison.Ordinal),
            "主题导出不得包含计时任务名、自定义提醒文本或使用记录");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
