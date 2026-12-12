using BingLan.Core.Models;

namespace BingLan.SmokeTests;

/// <summary>
/// The repeating reminder's missing-check-in path: a firing nobody answers must leave a record and
/// restart the cycle, instead of only moving the next due instant forward in silence.
/// </summary>
internal static class FocusReminderSettlementTests
{
    public static void Run()
    {
        MissedFiringIsBookedOnNextFiring();
        CheckInAnswersThePendingFiring();
        DayRolloverBooksTheMissedFiring();
        PausingSettlesThePendingFiring();
        EarlyCheckInIsRecordedAndRestartsTheCycle();
        UndoCheckInIsRecordedWithItsOwnTime();
        ExhaustedFiringStillWaitsForCheckIn();
        ReminderWaitsForManualStartAfterQuietHours();
        StillAheadInQuietHoursKeepsItsTime();
        AutoStartResumesAfterQuietHours();
        CycleAndWakeUpRules();
        ResumeAcrossQuietHoursAndClockChanges();
        StagedClockCorrectionPreservesProgress();
        RuntimeClockChangesAndLocalAlarm();
        EarlyQuotaAndStopForToday();
    }

    private static void CycleAndWakeUpRules()
    {
        var (state, daily) = Fresh();
        var evening = At(21, 45);
        var morning = At(8, 0).AddDays(1);
        daily.IntervalMinutes = 45;
        var longCycle = FocusAssistantRules.AddReminder(state, evening);
        longCycle.CrossDay = true;
        longCycle.CycleDays = 7;
        daily.NextAt = longCycle.NextAt = evening;
        FocusAssistantRules.FireReminder(state, daily, evening);
        FocusAssistantRules.FireReminder(state, longCycle, evening);
        Assert(daily.PendingAt == evening && daily.StartPromptAt == morning
            && !FocusAssistantRules.TakeStartPrompt(state, daily, evening), "晚间最后一次仍能打卡，不能立即弹出晨间提示");
        FocusAssistantRules.CheckIn(state, daily, evening.AddMinutes(2));
        Assert(daily.PendingAt is null && daily.TodayCount == 1 && daily.NextAt is null,
            "打卡后应在静默期停住");
        FocusAssistantRules.EnsureDay(state, morning);
        Assert(daily.FiredToday == 0 && daily.TodayCount == 0 && longCycle.FiredToday == 1
            && longCycle.PendingAt == evening && longCycle.CycleDayIndex == 2, "同一列表中每天和跨天应分别结算");
        Assert(FocusAssistantRules.TakeStartPrompt(state, daily, morning)
            && !FocusAssistantRules.TakeStartPrompt(state, daily, morning.AddMinutes(1))
            && daily.FiredToday == 0 && MissedRows(state) == 0, "晨间只提示一次，不计次、不写未打卡");
        FocusAssistantRules.CheckIn(state, longCycle, morning);
        Assert(longCycle.AwaitingStart && longCycle.NextAt is null && longCycle.TodayCount == 1,
            "跨天补打卡不应替用户开始待启动的循环");
        FocusAssistantRules.UndoCheckIn(state, longCycle, morning);
        Assert(longCycle.AwaitingStart && longCycle.NextAt is null && longCycle.TodayCount == 0,
            "撤销不应自动开始等待中的循环");
        state.ReminderAutoStart = true;
        FocusAssistantRules.EnsureSchedules(state, morning);
        Assert(!FocusAssistantRules.TakeStartPrompt(state, longCycle, morning)
            && longCycle.NextAt == morning.AddMinutes(45), "自动开始不用再提示手动开始");
        FocusAssistantRules.FireReminder(state, longCycle, morning.AddMinutes(45));
        FocusAssistantRules.EnsureDay(state, morning.AddDays(15));
        Assert(longCycle.CycleDayIndex == 3 && longCycle.PendingAt is null && longCycle.FiredToday == 0
            && MissedRows(state) == 1, "关机跨多个周期后应保留余数天并且只结算一次");
    }

    private static void ResumeAcrossQuietHoursAndClockChanges()
    {
        var (state, reminder) = Fresh();
        reminder.CrossDay = true;
        reminder.CycleDays = 7;
        reminder.CycleDayIndex = 3;
        reminder.TodayCount = reminder.FiredToday = 6;
        reminder.RepeatTimes = 10;
        var evening = At(18, 0);
        var nextMorning = At(9, 0).AddDays(1);
        FocusAssistantRules.StartReminder(state, reminder, evening);
        FocusAssistantRules.EnsureDay(state, evening.AddDays(-1));
        FocusAssistantRules.EnsureDay(state, evening);
        Assert(reminder.CycleDayIndex == 3 && reminder.FiredToday == 6,
            "系统日期回拨再恢复不能重复计算经过的天数");

        Assert(reminder.AwaitingStart && reminder.NextAt is null, "时钟大幅回拨时远期安排应进入待开始");
        FocusAssistantRules.StartReminder(state, reminder, evening);
        FocusAssistantRules.EnsureDay(state, nextMorning);
        FocusAssistantRules.EnsureSchedules(state, nextMorning);
        Assert(reminder.CycleDayIndex == 4 && reminder.FiredToday == 6 && reminder.AwaitingStart
            && reminder.NextAt is null && !FocusAssistantRules.IsReminderDue(state, reminder, nextMorning),
            "关机跨过静默时段后不应补响昨天的提醒");
        Assert(!FocusAssistantRules.TakeStartPrompt(state, reminder, nextMorning, cardVisible: false)
            && FocusAssistantRules.TakeStartPrompt(state, reminder, nextMorning.AddMinutes(1), cardVisible: true)
            && !FocusAssistantRules.TakeStartPrompt(state, reminder, nextMorning.AddMinutes(2), cardVisible: true),
            "隐藏时保留开始提示，恢复显示后只提示一次");
        var anotherMorning = nextMorning.AddDays(1);
        FocusAssistantRules.EnsureDay(state, anotherMorning);
        Assert(FocusAssistantRules.TakeStartPrompt(state, reminder, anotherMorning)
            && !FocusAssistantRules.TakeStartPrompt(state, reminder, anotherMorning.AddMinutes(1)),
            "跨天待开始期间，每天早上各提示一次");
        state.ReminderAutoStart = true;
        FocusAssistantRules.StartReminder(state, reminder, anotherMorning);
        var later = anotherMorning.AddDays(1);
        FocusAssistantRules.EnsureDay(state, later);
        FocusAssistantRules.EnsureSchedules(state, later);
        Assert(reminder.NextAt == later.AddMinutes(30) && reminder.FiredToday == 6,
            "自动开始从开机时重新计时，不消耗昨天的次数");

        var (corrected, daily) = Fresh();
        var future = evening.AddDays(30);
        FocusAssistantRules.EnsureDay(corrected, future);
        FocusAssistantRules.StartReminder(corrected, daily, future);
        FocusAssistantRules.EnsureDay(corrected, evening);
        Assert(daily.NextAt is null, "校正未来日期时应清除远期排程");
        FocusAssistantRules.StopForToday(corrected, daily, evening);
        FocusAssistantRules.EnsureDay(corrected, nextMorning);
        Assert(!daily.StoppedForToday && daily.DayKey == FocusAssistantRules.DayKey(nextMorning),
            "校正后的下一个自然日应恢复日结");
        Assert(FocusAssistantRules.NextFallsInQuietHours(corrected, daily, At(21, 30))
            && !FocusAssistantRules.NextFallsInQuietHours(corrected, daily, At(7, 30)),
            "开始按钮应按下次到点时间判断静默边界");
    }

    private static void StagedClockCorrectionPreservesProgress()
    {
        var (state, reminder) = Fresh();
        reminder.CrossDay = true;
        reminder.CycleDays = 5;
        reminder.CycleDayIndex = 3;
        reminder.TodayCount = reminder.FiredToday = 6;
        var today = At(0, 10);
        state.QuietHoursEnabled = false;
        FocusAssistantRules.StartReminder(state, reminder, today);
        FocusAssistantRules.EnsureDay(state, today.AddHours(-1));
        Assert(reminder.NextAt is null, "回拨后距到点超过本条间隔时应取消远期排程");
        FocusAssistantRules.EnsureDay(state, today.AddDays(-2));
        FocusAssistantRules.EnsureDay(state, today.AddDays(-1));
        FocusAssistantRules.EnsureDay(state, today.AddDays(1));
        Assert(reminder.CycleDayIndex == 4 && reminder.TodayCount == 6 && reminder.FiredToday == 6,
            "分步校正到次日只能前进一天，不得提早结束周期");

        var (dailyState, daily) = Fresh();
        daily.TodayCount = daily.FiredToday = 6;
        FocusAssistantRules.EnsureDay(dailyState, today.AddDays(-2));
        FocusAssistantRules.EnsureDay(dailyState, today.AddDays(-1));
        FocusAssistantRules.EnsureDay(dailyState, today);
        Assert(daily.TodayCount == 6 && daily.FiredToday == 6, "分步恢复到当天不得重置今日计数");
    }

    private static void RuntimeClockChangesAndLocalAlarm()
    {
        var (state, reminder) = Fresh();
        var noon = At(12, 0);
        FocusAssistantRules.FireReminder(state, reminder, noon);
        var earlier = noon.AddHours(-2);
        Assert(FocusAssistantRules.EnsureDay(state, earlier) && reminder.PendingAt is null
            && reminder.AwaitingStart && reminder.NextAt is null, "运行中同日回拨应清理未来的待打卡和后续排程");
        FocusAssistantRules.ToggleReminder(state, reminder, earlier, paused: true);
        Assert(MissedRows(state) == 0, "回拨后暂停不能把未来时间记为未打卡");

        var yesterday = earlier.AddDays(-1);
        FocusAssistantRules.EnsureDay(state, yesterday);
        FocusAssistantRules.StartReminder(state, reminder, yesterday);
        var reset = yesterday.AddHours(-2);
        Assert(FocusAssistantRules.EnsureDay(state, reset) && reminder.AwaitingStart
            && !FocusAssistantRules.EnsureDay(state, reset), "日期未变时，排程修正也应触发一次保存");

        var midnight = At(0, 0).AddDays(1);
        FocusAssistantRules.EnsureDay(state, midnight);
        var eight = new DateTimeOffset(midnight.Date.AddHours(8), midnight.Offset.Add(TimeSpan.FromHours(1)));
        Assert(!FocusAssistantRules.TakeStartPrompt(state, reminder, eight.AddMinutes(-1))
            && FocusAssistantRules.TakeStartPrompt(state, reminder, eight),
            "夜间 UTC 偏移改变后仍应按当地 08:00 提示");
    }

    private static void EarlyQuotaAndStopForToday()
    {
        var (state, reminder) = Fresh();
        var now = At(10, 0);
        reminder.CrossDay = true;
        reminder.CycleDays = 5;
        reminder.RepeatTimes = 1;
        state.ReminderAutoStart = true;
        FocusAssistantRules.StartReminder(state, reminder, now);
        FocusAssistantRules.CheckIn(state, reminder, now.AddMinutes(1));
        FocusAssistantRules.CheckIn(state, reminder, now.AddMinutes(2));
        Assert(reminder.TodayCount == 1 && reminder.FiredToday == 1 && reminder.NextAt is null,
            "提前打卡占用周期次数，耗尽后不能重复打卡");
        FocusAssistantRules.UndoCheckIn(state, reminder, now.AddMinutes(3));
        Assert(reminder.FiredToday == 0 && reminder.NextAt is not null, "撤销应退还次数并恢复排程");
        FocusAssistantRules.CheckIn(state, reminder, now.AddMinutes(4));
        FocusAssistantRules.StopForToday(state, reminder, now.AddMinutes(4));
        FocusAssistantRules.UndoCheckIn(state, reminder, now.AddMinutes(5));
        FocusAssistantRules.EnsureSchedules(state, now.AddMinutes(5));
        Assert(reminder.StoppedForToday && reminder.NextAt is null, "今天不再提醒优先于自动开始");
        var tomorrow = now.AddDays(1);
        FocusAssistantRules.EnsureDay(state, tomorrow);
        FocusAssistantRules.EnsureSchedules(state, tomorrow);
        Assert(!reminder.StoppedForToday && reminder.NextAt == tomorrow.AddMinutes(30)
            && reminder.CycleDayIndex == 2, "跨天累计期间的今天不再提醒应在次日失效");
        FocusAssistantRules.FireReminder(state, reminder, tomorrow.AddMinutes(30));
        FocusAssistantRules.RestartReminder(state, reminder, tomorrow.AddHours(1), clearCheckIns: true);
        Assert(MissedRows(state) == 1 && reminder.CycleDayIndex == 1 && reminder.FiredToday == 0,
            "从头开始应先结算待打卡并重新计算周期");
    }

    private static readonly TimeSpan Offset = TimeSpan.FromHours(8);

    private static DateTimeOffset At(int hour, int minute) =>
        new(2026, 12, 8, hour, minute, 0, Offset);

    private static (FocusAssistantState State, FocusReminder Reminder) Fresh()
    {
        var state = new FocusAssistantState { QuietHoursEnabled = true };
        FocusAssistantRules.Normalize(state, At(10, 0));
        var reminder = FocusAssistantRules.ActiveReminder(state)!;
        reminder.IntervalMinutes = 30;
        reminder.RepeatTimes = 0;
        reminder.FiredToday = 0;
        reminder.TodayCount = 0;
        reminder.Paused = false;
        return (state, reminder);
    }

    private static int MissedRows(FocusAssistantState state) =>
        state.Usage?.Count(entry => entry.Kind == FocusUsageKind.Reminder
            && entry.Phase == FocusAssistantRules.MissedCheckInPhase) ?? 0;

    private static int CheckInRows(FocusAssistantState state) =>
        state.Usage?.Count(entry => entry.Kind == FocusUsageKind.Reminder && entry.Phase == FocusAssistantRules.CheckInPhase) ?? 0;

    /// <summary>到点没打卡：先不记，下一次到点时补记一条未打卡，并把计时重置到新的周期。</summary>
    public static void MissedFiringIsBookedOnNextFiring()
    {
        var (state, reminder) = Fresh();
        var t0 = At(10, 0);
        reminder.NextAt = t0;

        Assert(FocusAssistantRules.IsReminderDue(state, reminder, t0), "到点应当判定为到期");
        FocusAssistantRules.FireReminder(state, reminder, t0);
        AssertEqual(t0, reminder.PendingAt, "触发后应当留下待打卡时刻");
        AssertEqual(0, MissedRows(state), "刚触发时还不该记为未打卡");
        AssertEqual(t0 + TimeSpan.FromMinutes(30), reminder.NextAt, "触发后计时重置到下一个周期");
        AssertEqual(1, reminder.FiredToday, "触发要计入当天的提醒次数");

        // 半个周期后仍然没人打卡，第二轮到点：上一轮落成一条未打卡。
        var t1 = t0.AddMinutes(30);
        FocusAssistantRules.FireReminder(state, reminder, t1);

        AssertEqual(1, MissedRows(state), "未打卡应当补记一条");
        var missed = state.Usage!.First(entry => entry.Phase == FocusAssistantRules.MissedCheckInPhase);
        AssertEqual(t0, missed.At, "未打卡记在提醒本应响起的时刻");
        AssertEqual("喝水", missed.Name, "未打卡要带提醒名称");
        AssertEqual(t0 + TimeSpan.FromMinutes(60), reminder.NextAt, "第二轮同样重置到下一个周期");
        AssertEqual(2, reminder.FiredToday, "两轮都算进当天的提醒次数");
        AssertEqual(t1, reminder.PendingAt, "待打卡时刻跟着推进到本次触发");
        AssertEqual(0, CheckInRows(state), "没有打卡就不该出现打卡记录");
    }

    /// <summary>正常打卡：记一条打卡，并且不再补记未打卡。</summary>
    public static void CheckInAnswersThePendingFiring()
    {
        var (state, reminder) = Fresh();
        var t0 = At(10, 0);
        reminder.NextAt = t0;

        FocusAssistantRules.FireReminder(state, reminder, t0);
        FocusAssistantRules.CheckIn(state, reminder, t0.AddMinutes(2));

        AssertEqual(1, CheckInRows(state), "打卡要留一条记录");
        Assert(reminder.PendingAt is null, "打卡之后不该再有待打卡");
        AssertEqual(1, reminder.TodayCount, "打卡计入当天次数");
        AssertEqual(0, MissedRows(state), "打卡过的这一轮不算未打卡");

        // 下一轮又没人打卡：只补这一轮，不会把已打卡的那轮也算成未打卡。
        var t1 = t0.AddMinutes(32);
        FocusAssistantRules.FireReminder(state, reminder, t1);
        FocusAssistantRules.FireReminder(state, reminder, t1.AddMinutes(30));
        AssertEqual(1, MissedRows(state), "只有第二轮没打卡");
        AssertEqual(1, CheckInRows(state), "打卡记录保持一条");
    }

    /// <summary>跨日：昨天最后一轮没打卡，隔天结算时补一条并清零当天计数。</summary>
    public static void DayRolloverBooksTheMissedFiring()
    {
        var (state, reminder) = Fresh();
        var t0 = At(21, 0);
        reminder.NextAt = t0;
        FocusAssistantRules.FireReminder(state, reminder, t0);
        AssertEqual(1, reminder.FiredToday, "昨天触发一次");

        FocusAssistantRules.EnsureDay(state, At(9, 0).AddDays(1));

        AssertEqual(1, MissedRows(state), "跨日结算要补记未打卡");
        AssertEqual(t0, state.Usage!.First(entry => entry.Phase == FocusAssistantRules.MissedCheckInPhase).At,
            "未打卡记在昨晚应有的提醒时刻");
        AssertEqual(0, reminder.FiredToday, "新的一天提醒次数清零");
        Assert(reminder.PendingAt is null, "新的一天不再挂着昨天的待打卡");
        Assert(reminder.AwaitingStart, "新的一天要手动点才开始");
        Assert(reminder.NextAt is null, "新的一天不自动开始计时");
    }

    /// <summary>没到点就打卡：同样记一条“提前打卡”，并把整段时间重新循环。</summary>
    public static void EarlyCheckInIsRecordedAndRestartsTheCycle()
    {
        var (state, reminder) = Fresh();
        var t0 = At(10, 0);
        reminder.NextAt = t0.AddMinutes(30);

        FocusAssistantRules.CheckIn(state, reminder, t0);

        var early = state.Usage!.Where(entry => entry.Kind == FocusUsageKind.Reminder).ToList();
        AssertEqual(1, early.Count, "提前打卡要留一条记录");
        AssertEqual(FocusAssistantRules.EarlyCheckInPhase, early[0].Phase, "未到点打卡记成提前打卡");
        AssertEqual(t0, early[0].At, "记录写在打卡的时刻");
        AssertEqual("喝水", early[0].Name, "记录带提醒名称");
        AssertEqual(1, reminder.TodayCount, "提前打卡计入打卡次数");
        AssertEqual(t0.AddMinutes(30), reminder.NextAt, "计时从打卡时刻重新走满一个周期");
        Assert(reminder.PendingAt is null, "提前打卡不产生待打卡");
        AssertEqual(0, MissedRows(state), "提前打卡不是未打卡");

        // 到点之后才打卡的那一次仍是普通打卡，不会被误标成提前。
        var t1 = t0.AddMinutes(30);
        FocusAssistantRules.FireReminder(state, reminder, t1);
        FocusAssistantRules.CheckIn(state, reminder, t1.AddMinutes(1));
        AssertEqual(1, CheckInRows(state), "到点后的打卡记成普通打卡");
        AssertEqual(1, state.Usage!.Count(entry => entry.Phase == FocusAssistantRules.EarlyCheckInPhase),
            "早打卡只记一条，不被后续打卡改写");
    }

    /// <summary>撤销打卡本身也要留一条记录，时间写撤销的那一刻。</summary>
    public static void UndoCheckInIsRecordedWithItsOwnTime()
    {
        var (state, reminder) = Fresh();
        var t0 = At(10, 0);
        reminder.NextAt = t0.AddMinutes(30);

        FocusAssistantRules.CheckIn(state, reminder, t0);
        AssertEqual(1, state.Usage!.Count, "打卡先写一条");

        FocusAssistantRules.UndoCheckIn(state, reminder, t0.AddMinutes(5));

        AssertEqual(2, state.Usage!.Count, "撤销再写一条，打卡那条留着");
        var undo = state.Usage![^1];
        AssertEqual(FocusAssistantRules.UndoCheckInPhase, undo.Phase, "记录标成撤销打卡");
        AssertEqual(t0.AddMinutes(5), undo.At, "时间写撤销的那一刻，不是打卡的时刻");
        AssertEqual("喝水", undo.Name, "记录带提醒名称");
        AssertEqual(0, reminder.TodayCount, "打卡数回到零");
        AssertEqual(t0.AddMinutes(35), reminder.NextAt, "撤销后从撤销时刻重新排下一次");

        // 已经没有打卡可撤时，按钮不该再写记录。
        FocusAssistantRules.UndoCheckIn(state, reminder, t0.AddMinutes(6));
        AssertEqual(2, state.Usage!.Count, "没打卡可撤就不写空记录");
        AssertEqual(0, reminder.TodayCount, "打卡数不会减成负数");
    }

    /// <summary>今日次数用完后的那次提醒仍算待打卡，打卡能结清它。</summary>
    public static void ExhaustedFiringStillWaitsForCheckIn()
    {
        var (state, reminder) = Fresh();
        reminder.RepeatTimes = 1;
        var t0 = At(10, 0);
        reminder.NextAt = t0;

        FocusAssistantRules.FireReminder(state, reminder, t0);

        AssertEqual(1, reminder.FiredToday, "用掉今天的唯一一次");
        Assert(reminder.NextAt is null, "次数用完不再排下一次");
        AssertEqual(t0, reminder.PendingAt, "这一轮仍然在等打卡");

        FocusAssistantRules.CheckIn(state, reminder, t0.AddMinutes(2));

        Assert(reminder.PendingAt is null, "打卡把待打卡结清");
        AssertEqual(1, reminder.TodayCount, "打卡计入今天");
        Assert(reminder.NextAt is null, "次数用完不会因为打卡重新排期");
        AssertEqual(0, MissedRows(state), "打卡过就不是未打卡");
    }

    /// <summary>入夜停在静默窗口，早上不自动开跑，必须点一下才开始计时。</summary>
    public static void ReminderWaitsForManualStartAfterQuietHours()
    {
        var (state, reminder) = Fresh();
        reminder.IntervalMinutes = 60;
        var t0 = At(21, 30);
        reminder.NextAt = t0;

        FocusAssistantRules.FireReminder(state, reminder, t0);

        Assert(reminder.AwaitingStart, "下一轮落进静默时段，应当停在待开始");
        Assert(reminder.NextAt is null, "待开始时没有倒计时");
        AssertEqual(t0, reminder.PendingAt, "这一轮仍然等着打卡");

        // 08:00 静默结束：既不自动响，也不自动补排期。
        var morning = At(8, 0).AddDays(1);
        Assert(!FocusAssistantRules.IsReminderDue(state, reminder, morning), "静默结束后不该自动提醒");
        FocusAssistantRules.EnsureSchedules(state, morning);
        Assert(reminder.NextAt is null, "没有手动开始就不该自己排期");
        Assert(reminder.AwaitingStart, "仍然停在待开始");

        // 用户点了开始：从这一刻走满一个周期。
        var startAt = At(8, 5).AddDays(1);
        FocusAssistantRules.StartReminder(state, reminder, startAt);
        Assert(!reminder.AwaitingStart, "开始后不再是待开始");
        AssertEqual(startAt.AddMinutes(60), reminder.NextAt, "从点击时刻开始计时");
        Assert(!FocusAssistantRules.IsReminderDue(state, reminder, startAt.AddMinutes(59)), "没到点不提醒");
        Assert(FocusAssistantRules.IsReminderDue(state, reminder, startAt.AddMinutes(60)), "到点才提醒");
    }

    /// <summary>暂停时把挂着的待打卡结清，恢复后从新的周期开始。</summary>
    public static void PausingSettlesThePendingFiring()
    {
        var (state, reminder) = Fresh();
        var t0 = At(10, 0);
        reminder.NextAt = t0;
        FocusAssistantRules.FireReminder(state, reminder, t0);

        FocusAssistantRules.ToggleReminder(state, reminder, t0.AddMinutes(5), paused: true);

        AssertEqual(1, MissedRows(state), "暂停要把未回应的提醒记成未打卡");
        Assert(reminder.PendingAt is null, "暂停后不再挂着待打卡");
        Assert(reminder.NextAt is null, "暂停后没有下一次");

        FocusAssistantRules.ToggleReminder(state, reminder, t0.AddMinutes(6), paused: false);
        AssertEqual(1, MissedRows(state), "恢复不会重复记账");
        AssertEqual(1, reminder.FiredToday, "恢复后保留已用的周期次数");
    }

    /// <summary>早于 08:00 手动开始、下次落在 08:00 之后：静默时段里不提前停表。</summary>
    public static void StillAheadInQuietHoursKeepsItsTime()
    {
        var (state, reminder) = Fresh();
        var startAt = At(7, 40);
        FocusAssistantRules.StartReminder(state, reminder, startAt);
        AssertEqual(startAt.AddMinutes(30), reminder.NextAt, "07:40 开始，08:10 到点");
        Assert(!FocusAssistantRules.IsReminderDue(state, reminder, At(7, 50)), "没到点不提醒");
        Assert(!reminder.AwaitingStart && reminder.NextAt == startAt.AddMinutes(30), "静默时段内未到期的循环保持计时");
        Assert(FocusAssistantRules.IsReminderDue(state, reminder, At(8, 10)), "08:10 到点提醒");
    }

    /// <summary>打开“每天自动开始”：夜里停住，08:00 之后自己接着计时，不用点开始。</summary>
    public static void AutoStartResumesAfterQuietHours()
    {
        var (state, reminder) = Fresh();
        Assert(!state.ReminderAutoStart, "自动开始默认关闭");
        state.ReminderAutoStart = true;
        reminder.IntervalMinutes = 60;
        reminder.NextAt = At(21, 30);
        FocusAssistantRules.FireReminder(state, reminder, At(21, 30));
        Assert(reminder.AwaitingStart && reminder.NextAt is null, "下一轮落进静默时段仍先停住");

        FocusAssistantRules.EnsureDay(state, At(0, 0).AddDays(1));
        FocusAssistantRules.EnsureSchedules(state, At(0, 0).AddDays(1));
        Assert(reminder.AwaitingStart && reminder.NextAt is null, "静默时段内不自动开始");
        Assert(FocusAssistantRules.ResolveTimerInterval(state, At(0, 0).AddDays(1), false, false, false) is not null,
            "等待自动开始时计时器不能完全停掉");

        var morning = At(8, 0).AddDays(1);
        FocusAssistantRules.EnsureSchedules(state, morning);
        Assert(!reminder.AwaitingStart, "静默结束后自动开始");
        AssertEqual(morning.AddMinutes(60), reminder.NextAt, "从静默结束那一刻走满一个周期");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message}（期望 {expected}，实际 {actual}）");
        }
    }
}
