using BingLan.Core.Taskbar;

namespace BingLan.SmokeTests;

internal static class TaskbarGuardRecoveryTests
{
    internal static void Run()
    {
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

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
