using BingLan.Core.Taskbar;

namespace BingLan.SmokeTests;

internal static class TaskbarGuardRecoveryTests
{
    internal static void Run()
    {
        var recovery = new TaskbarGuardRecovery();
        Check(!recovery.TakeRestartAfterRestore(1), "普通恢复不能自行启动完全隐藏");
        Check(recovery.ReserveRestart(1), "第一次运行中守护退出可申请重启");
        Check(recovery.TakeRestartAfterRestore(1) && !recovery.TakeRestartAfterRestore(1),
            "同一次恢复完成通知只能安排一次重启");
        Check(recovery.ReserveRestart(1) && recovery.TakeRestartAfterRestore(1),
            "启动成功后再次退出仍使用原有预算");
        Check(!recovery.ReserveRestart(1) && !recovery.TakeRestartAfterRestore(1)
            && !recovery.ReserveRestart(2), "重复退出达到上限后不再自动重启，入口变化不重置预算");

        recovery.Reset();
        Check(recovery.ReserveRestart(3) && !recovery.TakeRestartAfterRestore(4)
            && !recovery.TakeRestartAfterRestore(3), "用户变更请求后旧的恢复通知失效");
        Check(recovery.ReserveRestart(4), "过期请求仍计入故障预算");
        recovery.Reset();
        Check(!recovery.TakeRestartAfterRestore(4), "手动重设开关清除旧的待重启请求");
        for (var i = 0; i < TaskbarGuardRecovery.MaximumRestarts; i++)
            Check(recovery.ReserveRestart(5) && recovery.TakeRestartAfterRestore(5),
                "用户重新开启完全隐藏后获得新的有限预算");
        Check(!recovery.ReserveRestart(5), "每次用户会话的预算都有上限");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
