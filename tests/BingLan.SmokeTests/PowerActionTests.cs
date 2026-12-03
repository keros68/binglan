using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

/// <summary>Power action error descriptions, capability rules, and two-step confirmation state machine.</summary>
public static class PowerActionTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void Run()
    {
        TestLabelsAndHelpers();
        TestDescribeAndClassification();
        TestCapabilityResolution();
        TestConfirmStateMachine();
    }

    private static void TestLabelsAndHelpers()
    {
        Assert(PowerActionRules.ActionLabel(PowerAction.Sleep) == "睡眠", "睡眠名称");
        Assert(PowerActionRules.ActionLabel(PowerAction.Restart) == "重启", "重启名称");
        Assert(PowerActionRules.ActionLabel(PowerAction.Shutdown) == "关机", "关机名称");

        Assert(PowerActionRules.ConfirmPromptLabel(PowerAction.Shutdown) == "再次点击以关机", "关机二次确认文案");
        Assert(PowerActionRules.ConfirmPromptLabel(PowerAction.Restart) == "再次点击以重启", "重启二次确认文案");
        Assert(PowerActionRules.ConfirmPromptLabel(PowerAction.Sleep) == "睡眠", "睡眠无需二次确认文案");

        Assert(!PowerActionRules.RequiresConfirmation(PowerAction.Sleep), "睡眠不需要二次确认");
        Assert(PowerActionRules.RequiresConfirmation(PowerAction.Restart), "重启需要二次确认");
        Assert(PowerActionRules.RequiresConfirmation(PowerAction.Shutdown), "关机需要二次确认");

        Assert(PowerActionRules.ShouldUseHybridShutdown(hiberbootEnabled: true, hiberFilePresent: true),
            "仅当开启快速启动且存在休眠文件时使用混合关机");
        Assert(!PowerActionRules.ShouldUseHybridShutdown(hiberbootEnabled: true, hiberFilePresent: false),
            "缺少休眠文件时不使用混合关机");
        Assert(!PowerActionRules.ShouldUseHybridShutdown(hiberbootEnabled: false, hiberFilePresent: true),
            "未开启快速启动时不使用混合关机");
        Assert(!PowerActionRules.ShouldUseHybridShutdown(hiberbootEnabled: false, hiberFilePresent: false),
            "均未启用时不使用混合关机");
    }

    private static void TestDescribeAndClassification()
    {
        Assert(PowerActionRules.ClassifyWin32Error(PowerAction.Sleep, 50) == PowerActionOutcome.Unsupported,
            "ERROR_NOT_SUPPORTED (50) 应归类为 Unsupported");
        Assert(PowerActionRules.ClassifyWin32Error(PowerAction.Shutdown, 1300) == PowerActionOutcome.PrivilegeMissing,
            "ERROR_NOT_ALL_ASSIGNED (1300) 应归类为 PrivilegeMissing");
        Assert(PowerActionRules.ClassifyWin32Error(PowerAction.Shutdown, 5) == PowerActionOutcome.Failed,
            "ERROR_ACCESS_DENIED (5) 应归类为 Failed");
        Assert(PowerActionRules.ClassifyWin32Error(PowerAction.Restart, 1115) == PowerActionOutcome.Failed,
            "1115 应归类为 Failed");
        Assert(PowerActionRules.ClassifyWin32Error(PowerAction.Shutdown, 1190) == PowerActionOutcome.Failed,
            "1190 应归类为 Failed");

        var startedShutdown = PowerActionRules.Describe(PowerAction.Shutdown, PowerActionOutcome.Started, 0);
        Assert(startedShutdown.Contains("关机") && startedShutdown.Contains("受理"),
            "Started 提示应说明系统已受理而非宣称已完成");

        var policyBlocked = PowerActionRules.Describe(PowerAction.Restart, PowerActionOutcome.BlockedByPolicy, 0);
        Assert(policyBlocked.Contains("重启") && policyBlocked.Contains("系统策略"),
            "BlockedByPolicy 应提示受系统策略禁用");

        var priv1300 = PowerActionRules.Describe(PowerAction.Shutdown, PowerActionOutcome.PrivilegeMissing, 1300);
        Assert(priv1300.Contains("权限") && priv1300.Contains("1300"),
            "PrivilegeMissing + 1300 应包含权限说明与错误码");

        var err5 = PowerActionRules.Describe(PowerAction.Shutdown, PowerActionOutcome.Failed, 5);
        Assert(err5.Contains("拒绝") && err5.Contains("5"),
            "错误码 5 应映射为拒绝访问中文提示");

        var err1300Failed = PowerActionRules.Describe(PowerAction.Restart, PowerActionOutcome.Failed, 1300);
        Assert(err1300Failed.Contains("权限") && err1300Failed.Contains("1300"),
            "Failed 路径下错误码 1300 也应映射为缺少权限提示");

        var err1115 = PowerActionRules.Describe(PowerAction.Shutdown, PowerActionOutcome.Failed, 1115);
        Assert(err1115.Contains("正在执行") && err1115.Contains("1115"),
            "错误码 1115 应提示已有进行中的关机或重启");

        var err1190 = PowerActionRules.Describe(PowerAction.Restart, PowerActionOutcome.Failed, 1190);
        Assert(err1190.Contains("计划") && err1190.Contains("1190"),
            "错误码 1190 应提示系统已有其他关机或重启计划");

        var sleepErr50 = PowerActionRules.Describe(PowerAction.Sleep, PowerActionOutcome.Unsupported, 50);
        Assert(sleepErr50.Contains("睡眠") && sleepErr50.Contains("系统电源菜单") && sleepErr50.Contains("50"),
            "睡眠错误码 50 应引导使用系统电源菜单");

        var shutdownErr50 = PowerActionRules.Describe(PowerAction.Shutdown, PowerActionOutcome.Failed, 50);
        Assert(shutdownErr50.Contains("不支持") && shutdownErr50.Contains("50"),
            "非睡眠动作错误码 50 应说明系统不支持");

        var unknownErr = PowerActionRules.Describe(PowerAction.Restart, PowerActionOutcome.Failed, 87);
        Assert(unknownErr.Contains("重启") && unknownErr.Contains("87"),
            "未知错误码应保留动作名称与系统代码");
    }

    private static void TestCapabilityResolution()
    {
        var legacy = PowerActionRules.ResolveCapabilities(
            powerCapabilitiesAvailable: true,
            supportsLegacySleep: true,
            supportsModernStandby: false,
            blockedNoClose: false,
            sleepBlockedByPolicy: false);
        Assert(legacy.CanSleep && !legacy.SleepIsModernStandby && legacy.CanShutdown
            && legacy.ShutdownDisabledReason is null && legacy.SleepDisabledReason is null,
            "传统 S1-S3 设备应支持睡眠且非现代待机");

        var modern = PowerActionRules.ResolveCapabilities(
            powerCapabilitiesAvailable: true,
            supportsLegacySleep: false,
            supportsModernStandby: true,
            blockedNoClose: false,
            sleepBlockedByPolicy: false);
        Assert(modern.CanSleep && modern.SleepIsModernStandby && modern.CanShutdown
            && modern.SleepDisabledReason is null,
            "现代待机设备应识别 SleepIsModernStandby");

        var noSleepHardware = PowerActionRules.ResolveCapabilities(
            powerCapabilitiesAvailable: true,
            supportsLegacySleep: false,
            supportsModernStandby: false,
            blockedNoClose: false,
            sleepBlockedByPolicy: false);
        Assert(!noSleepHardware.CanSleep && !noSleepHardware.SleepIsModernStandby
            && noSleepHardware.CanShutdown && noSleepHardware.SleepDisabledReason is not null,
            "无 S1-S3 且无 AoAc 的设备应禁用睡眠并给出原因");

        var queryFailed = PowerActionRules.ResolveCapabilities(
            powerCapabilitiesAvailable: false,
            supportsLegacySleep: true,
            supportsModernStandby: true,
            blockedNoClose: false,
            sleepBlockedByPolicy: false);
        Assert(!queryFailed.CanSleep && !queryFailed.SleepIsModernStandby && queryFailed.CanShutdown
            && queryFailed.SleepDisabledReason is not null,
            "无法读取电源能力时应保守禁用睡眠");

        var noClose = PowerActionRules.ResolveCapabilities(
            powerCapabilitiesAvailable: true,
            supportsLegacySleep: true,
            supportsModernStandby: false,
            blockedNoClose: true,
            sleepBlockedByPolicy: false);
        Assert(!noClose.CanShutdown && noClose.ShutdownDisabledReason is not null
            && noClose.CanSleep && noClose.SleepDisabledReason is null,
            "NoClose=1 应仅禁用关机/重启并附带策略原因");

        var noSleepPolicy = PowerActionRules.ResolveCapabilities(
            powerCapabilitiesAvailable: true,
            supportsLegacySleep: true,
            supportsModernStandby: true,
            blockedNoClose: false,
            sleepBlockedByPolicy: true);
        Assert(!noSleepPolicy.CanSleep && noSleepPolicy.CanShutdown
            && noSleepPolicy.SleepDisabledReason is not null && noSleepPolicy.SleepDisabledReason.Contains("策略"),
            "ShowSleepOption=0 应禁用睡眠并注明策略原因");
    }

    private static void TestConfirmStateMachine()
    {
        var t0 = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var sm = new PowerConfirmStateMachine();

        Assert(sm.Phase == PowerConfirmPhase.Idle && sm.ArmedAction is null && sm.ExecutingAction is null,
            "初始状态应为 Idle");

        // 1. 睡眠无需二次确认，直接进入 Executing。
        var sleepDecision = sm.Trigger(PowerAction.Sleep, t0);
        Assert(sleepDecision == new PowerConfirmDecision(PowerConfirmDecisionKind.Execute, PowerAction.Sleep)
            && sm.Phase == PowerConfirmPhase.Executing && sm.ExecutingAction == PowerAction.Sleep,
            "睡眠应立即执行");

        // Executing 期间忽略一切重复触发与过期检查。
        Assert(sm.Trigger(PowerAction.Shutdown, t0.AddSeconds(1)).Kind == PowerConfirmDecisionKind.Ignored,
            "执行中应忽略新的关机点击");
        Assert(sm.Trigger(PowerAction.Sleep, t0.AddSeconds(1)).Kind == PowerConfirmDecisionKind.Ignored,
            "执行中应忽略重复睡眠点击");
        Assert(!sm.ExpireIfDue(t0.AddSeconds(10)) && sm.Phase == PowerConfirmPhase.Executing,
            "执行中不受待确认超时影响");

        sm.CompleteExecution();
        Assert(sm.Phase == PowerConfirmPhase.Idle && sm.ExecutingAction is null,
            "CompleteExecution 后应回到 Idle");

        // 2. 关机首次点击进入 Armed，400ms 内双击被忽略且不顺延计时。
        var armShutdown = sm.Trigger(PowerAction.Shutdown, t0);
        Assert(armShutdown == new PowerConfirmDecision(PowerConfirmDecisionKind.Armed, PowerAction.Shutdown)
            && sm.Phase == PowerConfirmPhase.Armed
            && sm.IsArmed(PowerAction.Shutdown)
            && !sm.IsArmed(PowerAction.Restart)
            && sm.ArmedAtUtc == t0,
            "首次点击关机应进入 Armed");

        Assert(sm.Trigger(PowerAction.Shutdown, t0).Kind == PowerConfirmDecisionKind.Ignored
            && sm.ArmedAtUtc == t0,
            "0ms 连击应被 400ms 双击防护忽略");
        Assert(sm.Trigger(PowerAction.Shutdown, t0.AddMilliseconds(250)).Kind == PowerConfirmDecisionKind.Ignored
            && sm.ArmedAtUtc == t0,
            "250ms 内双击应被忽略且保持原 ArmedAtUtc");
        Assert(sm.Trigger(PowerAction.Shutdown, t0.AddMilliseconds(399)).Kind == PowerConfirmDecisionKind.Ignored
            && sm.ArmedAtUtc == t0,
            "399ms 仍处于双击防护窗口内");

        // CompleteExecution 在 Armed 阶段不得误清当前待确认动作。
        sm.CompleteExecution();
        Assert(sm.Phase == PowerConfirmPhase.Armed && sm.ArmedAction == PowerAction.Shutdown,
            "Armed 阶段调用 CompleteExecution 不应误清状态");

        // 3. 点击另一破坏性动作应切换待确认目标并重置 400ms 防护窗口。
        var switchTime = t0.AddMilliseconds(500);
        var switchToRestart = sm.Trigger(PowerAction.Restart, switchTime);
        Assert(switchToRestart == new PowerConfirmDecision(PowerConfirmDecisionKind.Armed, PowerAction.Restart)
            && sm.IsArmed(PowerAction.Restart) && !sm.IsArmed(PowerAction.Shutdown)
            && sm.ArmedAtUtc == switchTime,
            "同一时间仅允许一个待确认动作，点重启应切换目标");
        Assert(sm.Trigger(PowerAction.Restart, switchTime.AddMilliseconds(399)).Kind == PowerConfirmDecisionKind.Ignored,
            "切换目标后新动作同样受 400ms 双击防护");

        // 4. 在 [400ms, 4s) 窗口内二次点击执行。
        var confirmRestart = sm.Trigger(PowerAction.Restart, switchTime.AddMilliseconds(400));
        Assert(confirmRestart == new PowerConfirmDecision(PowerConfirmDecisionKind.Execute, PowerAction.Restart)
            && sm.Phase == PowerConfirmPhase.Executing
            && sm.ExecutingAction == PowerAction.Restart
            && sm.ArmedAction is null,
            "400ms 后二次点击同动作应确认执行");

        // Reset() 在 Executing / Armed 时均可立即复位（对应 Esc / 弹层关闭 / 失焦）。
        sm.Reset();
        Assert(sm.Phase == PowerConfirmPhase.Idle && sm.ExecutingAction is null,
            "Reset 应立即从 Executing 回到 Idle");

        // 5. 4 秒超时后点击同动作应重新进入 Armed 而非直接执行。
        var t1 = t0.AddMinutes(1);
        Assert(sm.Trigger(PowerAction.Shutdown, t1).Kind == PowerConfirmDecisionKind.Armed, "重新进入 Armed");
        Assert(!sm.IsExpired(t1.AddMilliseconds(3999)) && !sm.ExpireIfDue(t1.AddMilliseconds(3999)),
            "3999ms 尚未过期");
        Assert(sm.IsExpired(t1.AddSeconds(4)), "满 4 秒应判定过期");

        var rearm = sm.Trigger(PowerAction.Shutdown, t1.AddSeconds(4));
        Assert(rearm == new PowerConfirmDecision(PowerConfirmDecisionKind.Armed, PowerAction.Shutdown)
            && sm.Phase == PowerConfirmPhase.Armed
            && sm.ArmedAtUtc == t1.AddSeconds(4),
            "过期后再点同动作应重新 Armed 而不是直接执行");

        // ExpireIfDue 到期后回到 Idle。
        Assert(sm.ExpireIfDue(t1.AddSeconds(8)) && sm.Phase == PowerConfirmPhase.Idle && sm.ArmedAction is null,
            "ExpireIfDue 应在超时后回到 Idle");
        Assert(!sm.ExpireIfDue(t1.AddSeconds(9)), "已在 Idle 时 ExpireIfDue 返回 false");

        // 6. 时钟回拨不应意外触发执行，而应安全重新 Armed。
        var t2 = t0.AddMinutes(2);
        sm.Trigger(PowerAction.Shutdown, t2);
        var backward = sm.Trigger(PowerAction.Shutdown, t2.AddSeconds(-1));
        Assert(backward == new PowerConfirmDecision(PowerConfirmDecisionKind.Armed, PowerAction.Shutdown)
            && sm.ArmedAtUtc == t2.AddSeconds(-1),
            "时钟回拨应安全重新 Armed 而非执行");

        // 7. Armed 状态下直接点睡眠应立即执行并清除原待确认动作。
        var sleepFromArmed = sm.Trigger(PowerAction.Sleep, t2);
        Assert(sleepFromArmed == new PowerConfirmDecision(PowerConfirmDecisionKind.Execute, PowerAction.Sleep)
            && sm.Phase == PowerConfirmPhase.Executing && sm.ArmedAction is null,
            "待确认其他动作时点击睡眠应立即执行睡眠");

        // 8. Reset 清除 Armed 状态。
        sm.Reset();
        sm.Trigger(PowerAction.Restart, t2);
        sm.Reset();
        Assert(sm.Phase == PowerConfirmPhase.Idle && sm.ArmedAction is null && sm.ArmedAtUtc is null,
            "Reset 应清除 Armed 状态");
    }
}
