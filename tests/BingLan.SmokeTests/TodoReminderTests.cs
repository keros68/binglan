using System;
using System.IO;
using System.Linq;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.SmokeTests;

internal static class TodoReminderTests
{
    public static void Run()
    {
        TestDeadlineDateLabels();
        TestQuickPresets();
        TestReminderLifecycleSnoozeAndAck();
        TestSuppressionMatrix();
        TestMissedUnattendedAndPastReminders();
        TestSchemaV90ToV91MigrationAndRoundTrip();
    }

    private static void TestDeadlineDateLabels()
    {
        var now = new DateTime(2026, 12, 31, 10, 0, 0, DateTimeKind.Unspecified);
        var widget = new TodoWidgetState();

        var todayTimed = TodoService.Add(widget, "下午开会", now.Date);
        TodoService.SetDeadline(widget, todayTimed.Id, now.Date, new TimeOnly(15, 30));
        Check(TodoService.DeadlineDateLabel(todayTimed, now) == "今天 15:30", "当天带时间待办应显示 今天 HH:mm");
        Check(TodoService.CountdownLabel(todayTimed, now) == "还剩 5 小时 30 分钟", "原倒计时文本格式必须保持不变");

        var tomorrowTimed = TodoService.Add(widget, "提交报告", now.Date);
        TodoService.SetDeadline(widget, tomorrowTimed.Id, now.Date.AddDays(1), new TimeOnly(9, 0));
        Check(TodoService.DeadlineDateLabel(tomorrowTimed, now) == "明天 09:00", "次日带时间待办应显示 明天 HH:mm");

        var crossYearTimed = TodoService.Add(widget, "元旦后复盘", now.Date);
        TodoService.SetDeadline(widget, crossYearTimed.Id, new DateTime(2027, 1, 5), new TimeOnly(14, 0));
        Check(TodoService.DeadlineDateLabel(crossYearTimed, now) == "2027/1/5 14:00", "跨年日期应包含年份");

        var sameYearDateOnly = TodoService.Add(widget, "仅日期任务", now.Date);
        TodoService.SetDeadline(widget, sameYearDateOnly.Id, new DateTime(2026, 12, 31));
        Check(TodoService.DeadlineDateLabel(sameYearDateOnly, now) == "12月31日", "仅日期当年应显示 M月d日");

        TodoService.SetCompleted(widget, todayTimed.Id, true);
        Check(TodoService.DeadlineDateLabel(todayTimed, now) is null, "完成后应隐藏日期标签");

        var ev = TodoService.Add(widget, "日程", now.Date);
        TodoService.SetKind(widget, ev.Id, TodoItemKind.Event);
        Check(TodoService.DeadlineDateLabel(ev, now) is null, "行程不显示截止日期标签");
    }

    private static void TestQuickPresets()
    {
        var morning = new DateTime(2026, 12, 31, 10, 12, 45, DateTimeKind.Unspecified); // Thursday
        var (timed, dates) = TodoReminderRules.BuildQuickPresets(morning);
        Check(timed.Count == 4, "快捷倒计时预设应为 4 项");
        Check(timed[0].Label == "15分后" && timed[0].Time == new TimeOnly(10, 27) && timed[0].EnablesReminder,
            "15分后预设应按整分钟计算并开启提醒");
        Check(timed[1].Label == "30分后" && timed[1].Time == new TimeOnly(10, 42), "30分后预设时间错误");
        Check(timed[2].Label == "1小时后" && timed[2].Time == new TimeOnly(11, 12), "1小时后预设时间错误");
        Check(timed[3].Label == "今天 18:00" && timed[3].Date == morning.Date && timed[3].Time == new TimeOnly(18, 0),
            "18点前第四项应为今天 18:00");

        var lateEvening = new DateTime(2026, 12, 31, 19, 0, 0, DateTimeKind.Unspecified);
        var (lateTimed, _) = TodoReminderRules.BuildQuickPresets(lateEvening);
        Check(lateTimed[3].Label == "明天 09:00" && lateTimed[3].Date == new DateTime(2027, 1, 1)
            && lateTimed[3].Time == new TimeOnly(9, 0),
            "18点后第四项应切为明天 09:00");

        Check(dates.Count == 4, "快捷日期预设应为 4 项");
        Check(dates[0].Date == morning.Date && dates[0].Time is null && !dates[0].EnablesReminder, "今天快捷项不应强开时间");
        Check(dates[1].Date == new DateTime(2027, 1, 1), "明天应正确跨年");
        Check(dates[2].Date == new DateTime(2027, 1, 3), "3天后应正确计算");
        Check(dates[3].Label == "下周一" && dates[3].Date == new DateTime(2027, 1, 4)
            && dates[3].Date.DayOfWeek == DayOfWeek.Monday, "周四的下周一应为 2027-01-04");

        var monday = new DateTime(2027, 1, 4, 9, 0, 0, DateTimeKind.Unspecified);
        var (_, mondayDates) = TodoReminderRules.BuildQuickPresets(monday);
        Check(mondayDates[3].Date == new DateTime(2027, 1, 11), "周一时的下周一应跳到 7 天后");
    }

    private static void TestReminderLifecycleSnoozeAndAck()
    {
        var now = new DateTime(2026, 12, 31, 14, 0, 0, DateTimeKind.Unspecified);
        var widget = new TodoWidgetState();
        var item = TodoService.Add(widget, "发版检查", now.Date);

        // Date-only deadline cannot arm reminder.
        TodoService.SetDeadline(widget, item.Id, now.Date);
        Check(!TodoService.SetReminder(widget, item.Id, enabled: true, sound: true),
            "仅日期未指定时间时不应允许开启到点提醒");
        Check(!item.ReminderEnabled && !item.HasActiveReminder, "未指定时间时提醒应保持关闭");

        // Timed deadline + opt-in reminder.
        TodoService.SetDeadline(widget, item.Id, now.Date, new TimeOnly(14, 30));
        Check(!item.ReminderEnabled, "仅设置截止时间不应默认开启提醒");
        Check(TodoService.SetReminder(widget, item.Id, enabled: true, sound: true), "带时间待办应可开启提醒和提示音");
        Check(item.HasActiveReminder && item.ReminderSound, "开启后应处于就绪状态");

        var nextDelay = TodoReminderRules.ComputeNextTimerDelay([widget], now);
        Check(nextDelay == TimeSpan.FromMinutes(30), $"下次定时器延迟应精确到 30 分钟，实际 {nextDelay}");
        Check(TodoReminderRules.CollectDueReminders([widget], now.AddMinutes(29)).Count == 0, "未到点不应触发");

        var due = TodoReminderRules.CollectDueReminders([widget], now.AddMinutes(30));
        Check(due.Count == 1 && due[0].Item.Id == item.Id && due[0].TriggerTime == now.AddMinutes(30),
            "到点应收集到该提醒");

        // Deferred suppression prevents tight polling, while hasSuppressed schedules a 60s Focus Assist recheck.
        var deferredDelay = TodoReminderRules.ComputeNextTimerDelay(
            [widget],
            now.AddMinutes(30),
            (id, trigger) => id == item.Id && trigger == now.AddMinutes(30));
        Check(deferredDelay is null, "当前唯一到期项已在弹窗展示中时不应继续空转定时");
        var suppressedDelay = TodoReminderRules.ComputeNextTimerDelay(
            [widget],
            now.AddMinutes(30),
            (id, trigger) => id == item.Id && trigger == now.AddMinutes(30),
            hasSuppressed: true);
        Check(suppressedDelay == TodoReminderRules.SuppressedRecheckInterval,
            $"存在专注助手抑制项时应按 {TodoReminderRules.SuppressedRecheckInterval} 低频复核，实际 {suppressedDelay}");

        // Snooze moves trigger +10 minutes.
        var snoozedTo = TodoReminderRules.Snooze(item, now.AddMinutes(30));
        Check(snoozedTo == now.AddMinutes(40), $"贪睡应延后 10 分钟，实际 {snoozedTo}");
        Check(TodoReminderRules.CollectDueReminders([widget], now.AddMinutes(35)).Count == 0, "贪睡期间不应再次触发");
        Check(TodoReminderRules.CollectDueReminders([widget], now.AddMinutes(40)).Count == 1, "贪睡到点应再次触发");

        // Acknowledge silences current trigger, turns off pending bell, updates DeadlineDescription, and re-arms on reschedule.
        var descriptionNotified = false;
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TodoItemState.DeadlineDescription)) descriptionNotified = true;
        };
        Check(TodoReminderRules.Acknowledge(item, now.AddMinutes(40)), "确认应记录已处理时刻");
        Check(descriptionNotified, "确认提醒应通知 DeadlineDescription 刷新悬停提示");
        Check(!item.HasActiveReminder && !(item.DeadlineDescription?.Contains("已开到点提醒") ?? false),
            "已确认的提醒不应继续显示活跃铃铛或开启提示文案");
        Check(TodoReminderRules.CollectDueReminders([widget], now.AddMinutes(45)).Count == 0, "确认后不应重复触发");

        // Rescheduling during an open toast must prevent stale Acknowledge/Snooze from touching the new trigger.
        var staleTrigger = now.AddMinutes(40);
        TodoService.SetDeadline(widget, item.Id, now.Date, new TimeOnly(15, 0));
        var rescheduledTrigger = now.AddHours(1);
        Check(item.ReminderEnabled && item.HasActiveReminder
            && TodoReminderRules.GetTargetTriggerTime(item) == rescheduledTrigger,
            "修改为新截止时间后应自动清除旧确认并重新就绪");
        Check(!TodoReminderRules.Acknowledge(item, staleTrigger),
            "旧弹窗的确认不应误确认改期后的新提醒");
        Check(TodoReminderRules.Snooze(item, now.AddMinutes(41), expectedTrigger: staleTrigger) is null,
            "旧弹窗的贪睡不应误推迟改期后的新提醒");
        Check(TodoReminderRules.GetTargetTriggerTime(item) == rescheduledTrigger,
            "忽略旧弹窗操作后新触发时刻应保持不变");

        // Toggling sound only must preserve active snooze and acknowledgement.
        var snoozedRescheduled = TodoReminderRules.Snooze(item, rescheduledTrigger);
        Check(snoozedRescheduled == rescheduledTrigger.AddMinutes(10), "应能对新触发时刻贪睡");
        Check(TodoReminderRules.GetOriginalDeadline(item) == rescheduledTrigger,
            "贪睡后 GetOriginalDeadline 仍应返回原截止时间");
        Check(TodoService.SetReminder(widget, item.Id, enabled: true, sound: false),
            "仅关闭提示音应报告变化");
        Check(item.ReminderSnoozeUntil == snoozedRescheduled && !item.ReminderSound,
            "仅切换提示音不应清除正在生效的贪睡时刻");

        // Acknowledge before SetCompleted prevents re-firing if the user unchecks the expired item.
        Check(TodoReminderRules.Acknowledge(item, snoozedRescheduled!.Value), "完成前确认当前触发时刻");
        TodoService.SetCompleted(widget, item.Id, true);
        Check(TodoReminderRules.GetTargetTriggerTime(item) is null, "已完成待办不应触发提醒");
        TodoService.SetCompleted(widget, item.Id, false);
        Check(TodoReminderRules.CollectDueReminders([widget], rescheduledTrigger.AddMinutes(12)).Count == 0,
            "从提醒弹窗完成后再取消勾选，不应立即重弹已确认的过期提醒");

        // Direct card completion (StampCompletion without prior toast Acknowledge):
        // 1) A future snooze survives an accidental tick + immediate untick.
        // 2) An already-due trigger is acknowledged on tick so unticking does not re-fire it.
        var directWidget = new TodoWidgetState();
        var snoozedDirect = TodoService.Add(directWidget, "卡片直接勾贪睡项", now.Date);
        TodoService.SetDeadline(directWidget, snoozedDirect.Id, now.Date, new TimeOnly(14, 30));
        TodoService.SetReminder(directWidget, snoozedDirect.Id, enabled: true, sound: true);
        var futureSnooze = TodoReminderRules.Snooze(snoozedDirect, now.AddMinutes(30))!;
        snoozedDirect.IsCompleted = true;
        TodoService.StampCompletion(snoozedDirect, now.AddMinutes(35));
        Check(TodoReminderRules.GetTargetTriggerTime(snoozedDirect) is null, "完成期间不应触发");
        snoozedDirect.IsCompleted = false;
        TodoService.StampCompletion(snoozedDirect, now.AddMinutes(36));
        Check(TodoReminderRules.GetTargetTriggerTime(snoozedDirect) == futureSnooze,
            "误勾选再取消后应保留未到点的贪睡时刻而不退回过期截止时间");

        var overdueDirect = TodoService.Add(directWidget, "卡片直接勾已过期项", now.Date);
        TodoService.SetDeadline(directWidget, overdueDirect.Id, now.Date, new TimeOnly(14, 30));
        TodoService.SetReminder(directWidget, overdueDirect.Id, enabled: true, sound: true);
        overdueDirect.IsCompleted = true;
        TodoService.StampCompletion(overdueDirect, now.AddMinutes(35));
        overdueDirect.IsCompleted = false;
        TodoService.StampCompletion(overdueDirect, now.AddMinutes(36));
        Check(TodoReminderRules.CollectDueReminders([directWidget], now.AddMinutes(36)).Count == 0,
            "已过期项在卡片直接勾选完成再取消，不应立即重弹过期提醒");

        // Converting a reminder-bearing to-do to Event clears all reminder fields immediately.
        var eventItem = TodoService.Add(directWidget, "转行程清理提醒", now.Date);
        TodoService.SetDeadline(directWidget, eventItem.Id, now.Date, new TimeOnly(16, 0));
        TodoService.SetReminder(directWidget, eventItem.Id, enabled: true, sound: true);
        Check(TodoService.SetKind(directWidget, eventItem.Id, TodoItemKind.Event), "应能转为行程");
        Check(!eventItem.ReminderEnabled && !eventItem.ReminderSound
            && eventItem.ReminderSnoozeUntil is null && eventItem.ReminderAcknowledgedFor is null,
            "转为行程应立即清理所有提醒字段");

        // Clearing deadline disarms reminder completely.
        TodoService.SetDeadline(widget, item.Id, null);
        Check(!item.ReminderEnabled && !item.ReminderSound, "清除截止时间应同步关闭提醒与提示音");
    }

    private static void TestSuppressionMatrix()
    {
        Check(!TodoReminderRules.ShouldSuppressAlert(false, false, false, UserNotificationState.AcceptsNotifications),
            "正常桌面环境应允许提醒");
        Check(TodoReminderRules.ShouldSuppressAlert(true, false, false, UserNotificationState.AcceptsNotifications),
            "全屏前台应用期间必须抑制提醒");
        Check(TodoReminderRules.ShouldSuppressAlert(false, true, false, UserNotificationState.AcceptsNotifications),
            "独占全屏期间必须抑制提醒");
        Check(TodoReminderRules.ShouldSuppressAlert(false, false, true, UserNotificationState.AcceptsNotifications),
            "游戏模式或静音期间必须抑制提醒");

        foreach (var suppressed in new[]
                 {
                     UserNotificationState.Busy,
                     UserNotificationState.RunningD3dFullScreen,
                     UserNotificationState.PresentationMode,
                     UserNotificationState.QuietTime
                 })
        {
            Check(TodoReminderRules.ShouldSuppressAlert(false, false, false, suppressed),
                $"专注助手状态 {suppressed} 下必须抑制提醒");
            Check(!TodoReminderRules.ShouldAllowSound(true, false, false, false, suppressed),
                $"专注助手状态 {suppressed} 下必须静音");
        }

        Check(!TodoReminderRules.ShouldAllowSound(false, false, false, false, UserNotificationState.AcceptsNotifications),
            "未开启提示音时不应播放声音");
        Check(TodoReminderRules.ShouldAllowSound(true, false, false, false, UserNotificationState.AcceptsNotifications),
            "开启提示音且非免打扰时应允许播放");
    }

    private static void TestMissedUnattendedAndPastReminders()
    {
        var now = new DateTime(2026, 12, 31, 14, 0, 0, DateTimeKind.Unspecified);
        var widget = new TodoWidgetState();
        var missed = TodoService.Add(widget, "关闭期间到点", now.Date);
        TodoService.SetDeadline(widget, missed.Id, now.Date, new TimeOnly(13, 0));
        TodoService.SetReminder(widget, missed.Id, enabled: true, sound: false);
        var upcoming = TodoService.Add(widget, "稍后到点", now.Date);
        TodoService.SetDeadline(widget, upcoming.Id, now.Date, new TimeOnly(15, 0));
        TodoService.SetReminder(widget, upcoming.Id, enabled: true, sound: false);

        Check(TodoReminderRules.SkipMissed([widget], now), "启动时应记录关闭期间错过的提醒");
        Check(TodoReminderRules.CollectDueReminders([widget], now).Count == 0, "启动时不应补弹关闭期间错过的提醒");
        Check(!missed.IsCompleted && missed.DeadlineDate is not null, "跳过提醒不应改变待办本身");
        Check(TodoReminderRules.GetTargetTriggerTime(upcoming) == now.AddHours(1), "未到点的提醒应保留");
        Check(!TodoReminderRules.SkipMissed([widget], now), "没有错过的提醒时不应触发保存");

        Check(TodoReminderRules.WasUnattended(100u, 100u), "弹出期间没有任何输入应视为无人在场");
        Check(!TodoReminderRules.WasUnattended(100u, 101u), "弹出期间有输入应视为有人在场");
        Check(!TodoReminderRules.WasUnattended(null, 100u) && !TodoReminderRules.WasUnattended(100u, null),
            "读不到输入时间时不应反复弹出");

        Check(TodoReminderRules.IsNewReminderInPast(upcoming, now.Date, new TimeOnly(9, 0), now), "改到过去的时间应提示");
        Check(!TodoReminderRules.IsNewReminderInPast(upcoming, now.Date, new TimeOnly(14, 1), now), "以后的时间应允许");
        Check(!TodoReminderRules.IsNewReminderInPast(missed, now.Date, new TimeOnly(13, 0), now), "未改动的过期提醒应可重新保存");

        Check(TodoReminderRules.ToastTitle("  第一行\r\n第二行 ") == "第一行 第二行", "多行待办在合并提醒中应显示为一行");
        Check(TodoReminderRules.ToastTitle("  ") == "未命名提醒", "空待办应有占位名称");
        Check(TodoReminderRules.ToastTitle(new string('长', 500)) == new string('长', TodoReminderRules.MaxToastTitleLength) + "…",
            "过长的待办在合并提醒中应截断");
    }

    private static void TestSchemaV90ToV91MigrationAndRoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"binglan-todo-reminder-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var store = new LocalStateStore(dir);
            var legacyJson = """
            {
              "SchemaVersion": 90,
              "TodoWidgets": [
                {
                  "Id": "11111111-1111-1111-1111-111111111111",
                  "Title": "今日待办",
                  "Items": [
                    {
                      "Id": "22222222-2222-2222-2222-222222222222",
                      "Text": "旧版带截止时间的待办",
                      "Date": "2026-12-31T00:00:00",
                      "DeadlineDate": "2026-12-31T00:00:00",
                      "DeadlineTime": "18:00:00"
                    }
                  ]
                }
              ]
            }
            """;
            File.WriteAllText(store.StatePath, legacyJson);

            var migrated = store.Load();
            Check(migrated.SchemaVersion == AppState.CurrentSchemaVersion, "旧版 v90 应升级到当前 SchemaVersion");
            var migratedWidget = migrated.TodoWidgets.Single();
            var migratedItem = migratedWidget.Items.Single();
            Check(!migratedWidget.DefaultReminderSound, "迁移后新提醒默认提示音应保持关闭");
            Check(!migratedItem.ReminderEnabled && !migratedItem.ReminderSound,
                "旧版已有截止时间的待办迁移后不应静默开启提醒");
            Check(migratedItem.DeadlineDate == new DateTime(2026, 12, 31)
                && migratedItem.DeadlineTime == new TimeOnly(18, 0),
                "迁移应保留原有截止日期与时间");

            // Round-trip newly enabled reminder, sound, and snooze.
            migratedWidget.DefaultReminderSound = true;
            TodoService.SetReminder(migratedWidget, migratedItem.Id, enabled: true, sound: true);
            var snoozeAt = new DateTime(2026, 12, 31, 18, 10, 0, DateTimeKind.Unspecified);
            TodoReminderRules.Snooze(migratedItem, new DateTime(2026, 12, 31, 18, 0, 0, DateTimeKind.Unspecified));
            store.Save(migrated);

            var reloaded = store.Load();
            var reloadedWidget = reloaded.TodoWidgets.Single();
            var reloadedItem = reloadedWidget.Items.Single();
            Check(reloadedWidget.DefaultReminderSound, "默认提示音偏好应保存重载");
            Check(reloadedItem.ReminderEnabled && reloadedItem.ReminderSound
                && reloadedItem.ReminderSnoozeUntil == snoozeAt,
                "待办提醒开关、提示音与贪睡时刻应完整保存重载");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
