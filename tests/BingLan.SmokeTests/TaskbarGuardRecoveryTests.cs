using BingLan.Core.Taskbar;

namespace BingLan.SmokeTests;

internal static class TaskbarGuardRecoveryTests
{
    internal static void Run()
    {
        DisplayRecoveryAfterWake();
        var recovery = new TaskbarGuardRecovery();
        Check(!recovery.BlocksStart && recovery.BeginDelayAfterRestore() is null,
            "普通恢复不能自行启动完全隐藏");
        Check(recovery.ReserveRestart() && recovery.BlocksStart && !recovery.Stopped,
            "第一次运行中守护退出可申请重启，恢复期间禁止绕过等待");
        var first = recovery.BeginDelayAfterRestore()!.Value;
        Check(recovery.BeginDelayAfterRestore() is null && recovery.BlocksStart && !recovery.ReserveRestart(),
            "等待期间的重复通知既不能重新启动也不能多扣次数");
        Check(recovery.FinishDelay(first) && !recovery.BlocksStart && !recovery.FinishDelay(first),
            "同一次恢复完成通知只能安排一次重启");
        Check(recovery.ReserveRestart(), "启动成功后再次退出仍使用原有次数");
        var second = recovery.BeginDelayAfterRestore()!.Value;
        Check(!recovery.FinishDelay(first) && recovery.BlocksStart && recovery.FinishDelay(second),
            "旧的等待不能提前放行新的重启");
        Check(!recovery.ReserveRestart() && recovery.Stopped && recovery.BlocksStart
            && recovery.BeginDelayAfterRestore() is null && !recovery.ReserveRestart(),
            "连续退出达到上限后持续阻止自动重启");

        recovery.Reset();
        Check(!recovery.BlocksStart && recovery.ReserveRestart(), "手动重设开关可解除停止状态");
        recovery.Reset();
        Check(recovery.BeginDelayAfterRestore() is null && recovery.ReserveRestart(),
            "手动重设开关清除旧的待重启请求");
        var stale = recovery.BeginDelayAfterRestore()!.Value;
        recovery.Reset();
        for (var i = 0; i < TaskbarGuardRecovery.MaximumRestarts; i++)
            Check(recovery.ReserveRestart() && recovery.BeginDelayAfterRestore() is { } current
                && !recovery.FinishDelay(stale) && recovery.FinishDelay(current),
                "用户重新开启完全隐藏后获得新的有限预算");
        Check(!recovery.ReserveRestart() && recovery.BlocksStart, "每次用户会话的预算都有上限");
    }

    private static void DisplayRecoveryAfterWake()
    {
        var recovery = new TaskbarGuardRecovery();
        Check(!recovery.ReserveDisplayRestart(0) && !recovery.BlocksStart,
            "普通隐藏超时不能自动重启");

        // The two display changes were 7.411 s apart. Preparation timed out
        // 1.812 s after the original monitor returned, with settings still pending.
        recovery.NoteDisplayChangeOrResume(0);
        recovery.NoteDisplayChangeOrResume(7411);
        Check(recovery.ReserveDisplayRestart(9223) && recovery.BlocksStart
            && !recovery.ReserveDisplayRestart(9224), "唤醒后隐藏超时须先恢复，不能重复排队");
        var first = recovery.BeginDelayAfterRestore()!.Value;
        recovery.NoteDisplayChangeOrResume(10000);
        Check(recovery.BlocksStart && recovery.FinishDelay(first)
            && recovery.ReserveDisplayRestart(15000), "屏幕变化不能提前结束等待，首次重试失败后还能再试一次");
        var second = recovery.BeginDelayAfterRestore()!.Value;
        recovery.NoteDisplayChangeOrResume(16000);
        Check(recovery.FinishDelay(second) && !recovery.ReserveDisplayRestart(20000)
            && !recovery.Stopped, "连续显示通知不能刷新重试次数，耗尽后不能误报守护退出");
        Check(!recovery.ReserveDisplayRestart(50000), "过期的显示变化不能让普通超时重启");
        recovery.NoteDisplayChangeOrResume(51000);
        Check(recovery.ReserveDisplayRestart(54000), "下一次独立唤醒可以重新恢复隐藏");
        var stale = recovery.BeginDelayAfterRestore()!.Value;
        recovery.Reset();
        Check(!recovery.FinishDelay(stale) && !recovery.ReserveDisplayRestart(55000),
            "手动关闭后旧延迟和旧唤醒通知均失效");
        Check(recovery.ReserveRestart() && recovery.BeginDelayAfterRestore() is { } guard
            && recovery.FinishDelay(guard), "守护退出仍可使用自身的重启次数");
        recovery.NoteDisplayChangeOrResume(60000);
        Check(recovery.ReserveDisplayRestart(63000) && recovery.BeginDelayAfterRestore() is { } display
            && recovery.FinishDelay(display) && recovery.ReserveRestart()
            && recovery.BeginDelayAfterRestore() is { } last && recovery.FinishDelay(last)
            && !recovery.ReserveRestart() && !recovery.ReserveDisplayRestart(65000),
            "显示恢复既不消耗也不重置守护重启上限，不能绕过停用保护");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
