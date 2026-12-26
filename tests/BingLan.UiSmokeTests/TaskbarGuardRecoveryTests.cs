using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using BingLan.App;
using BingLan.App.Taskbar;
using BingLan.Core.Models;
using BingLan.Core.Taskbar;

internal static class TaskbarGuardRecoveryTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static void Run(Action pump, Action<Func<bool>, string> pumpUntil)
    {
        RestoreBeforeRestart(pumpUntil);
        FailedRestoreKeepsRecoveryPending(pumpUntil);
        IgnoreStoppedAndReplacedGuards(pump);
        CancelRestartWhenTheRequestChanges(pumpUntil);
    }

    private static void RestoreBeforeRestart(Action<Func<bool>, string> pumpUntil)
    {
        var restore = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        using var controller = new TaskbarFullHideController(_ =>
        {
            calls.Add("restore");
            return restore.Task;
        });
        var run = Guid.NewGuid();
        using var guard = StartGuard();
        using var watched = Bind(controller, guard, run);
        controller.Failed += failure =>
        {
            Check(failure.Kind == TaskbarFullHideFailureKind.GuardExited, "守护退出必须与普通状态切换失败区分");
            Check(calls.Count == 0, "先阻止自动应用，再开始恢复");
            calls.Add("failed");
        };
        controller.Restored += () => calls.Add("restored");
        Release(guard);
        pumpUntil(() => calls.Count == 2, "真实守护退出事件应通知故障并开始恢复");
        Check(calls.SequenceEqual(["failed", "restore"]) && !controller.IsActive
            && controller.NeedsRestore && controller.IsRestoring,
            "恢复未完成期间不能发送成功通知或丢弃恢复记录");
        restore.SetResult(true);
        pumpUntil(() => calls.Count == 3, "确认恢复完成后应通知重新应用");
        Check(calls.SequenceEqual(["failed", "restore", "restored"]) && !controller.NeedsRestore,
            "成功恢复后才能允许协调器安排有限重试");
    }

    private static void FailedRestoreKeepsRecoveryPending(Action<Func<bool>, string> pumpUntil)
    {
        var attempts = 0;
        var restored = 0;
        var allowRestore = false;
        using var controller = new TaskbarFullHideController(_ =>
        {
            attempts++;
            return Task.FromResult(allowRestore);
        });
        using var guard = StartGuard();
        using var watched = Bind(controller, guard, Guid.NewGuid());
        controller.Restored += () => restored++;
        Release(guard);
        pumpUntil(() => attempts > 0, "守护退出后应先尝试恢复任务栏");
        Check(restored == 0 && controller.NeedsRestore && !controller.IsActive,
            "恢复失败必须保留记录且不能重启完全隐藏");
        allowRestore = true;
        pumpUntil(() => restored == 1, "现有恢复计时器应在系统恢复后继续完成同一次恢复");
        Check(!controller.NeedsRestore && !controller.IsActive, "恢复后交给协调器决定是否重新开启");
    }

    private static void IgnoreStoppedAndReplacedGuards(Action pump)
    {
        foreach (var stopped in new[] { true, false })
        {
            var failed = 0;
            var restored = 0;
            var restoreCalls = 0;
            using var controller = new TaskbarFullHideController(_ =>
            {
                restoreCalls++;
                return Task.FromResult(true);
            });
            using var guard = StartGuard();
            var run = Guid.NewGuid();
            using var watched = Bind(controller, guard, run);
            controller.Failed += _ => failed++;
            controller.Restored += () => restored++;
            using var observed = new ManualResetEventSlim();
            watched.Exited += (_, _) => observed.Set();
            Release(guard);
            Check(observed.Wait(TimeSpan.FromSeconds(5)), "退出回调应先排入 Dispatcher，留待本线程处理");
            if (stopped)
            {
                Check(controller.StopAsync().GetAwaiter().GetResult(), "正常停止应完成恢复");
            }
            else
            {
                Set(controller, "_journal", Journal(Guid.NewGuid()));
                Set(controller, "_guard", null);
            }
            pump();
            Check(failed == 0 && restored == 0 && restoreCalls == (stopped ? 1 : 0),
                "正常停止或旧会话退出回调不得影响当前会话或安排重启");
        }
    }

    private static Process StartGuard()
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("/d");
        start.ArgumentList.Add("/q");
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("set /p release= & exit /b 17");
        return Process.Start(start) ?? throw new InvalidOperationException("无法启动隔离守护退出测试进程");
    }

    private static void CancelRestartWhenTheRequestChanges(Action<Func<bool>, string> pumpUntil)
    {
        var waiting = new List<(WidgetCoordinator Coordinator, Task Restart)>();
        foreach (var blockedBy in new[] { "request", "exiting", "exit-requested", "session-end", "disabled", "unavailable" })
        {
            var coordinator = (WidgetCoordinator)RuntimeHelpers.GetUninitializedObject(typeof(WidgetCoordinator));
            void SetCoordinator(string field, object value) =>
                typeof(WidgetCoordinator).GetField(field, Instance)!.SetValue(coordinator, value);
            SetCoordinator("_fullHideRequest", 1);
            SetCoordinator("_fullHideFailed", true);
            var state = new AppState();
            state.Taskbar.FullHide = true;
            SetCoordinator("_state", state);
            var retry = typeof(WidgetCoordinator).GetMethod("RestartTaskbarGuardAsync", Instance)!
                .CreateDelegate<Func<int, Task>>(coordinator)(1);
            Check((bool)typeof(WidgetCoordinator).GetField("_fullHideFailed", Instance)!.GetValue(coordinator)!,
                "等待重启时必须继续阻止普通 Apply 路径提前启动");
            switch (blockedBy)
            {
                case "request": SetCoordinator("_fullHideRequest", 2); break;
                case "exiting": SetCoordinator("_isExiting", true); break;
                case "exit-requested": SetCoordinator("_exitRequested", true); break;
                case "session-end": SetCoordinator("_sessionEndedHandled", true); break;
                case "disabled": state.Taskbar.FullHide = false; break;
                case "unavailable": SetCoordinator("_interactiveQa", true); break;
            }
            waiting.Add((coordinator, retry));
        }
        pumpUntil(() => waiting.All(item => item.Restart.IsCompleted), "旧请求与退出流程应完成取消延时重启");
        foreach (var item in waiting)
        {
            item.Restart.GetAwaiter().GetResult();
            Check((bool)typeof(WidgetCoordinator).GetField("_fullHideFailed", Instance)!.GetValue(item.Coordinator)!,
                "取消或退出后不得解开完全隐藏失败状态并重启任务栏");
        }
    }

    private static void Release(Process process)
    {
        process.StandardInput.WriteLine("release");
        process.StandardInput.Flush();
        Check(process.WaitForExit(5000) && process.ExitCode == 17, "隔离守护应按指定状态退出");
    }

    private static TaskbarFullHideJournal Journal(Guid run) => new(
        TaskbarFullHideJournal.CurrentSchemaVersion, run, Environment.ProcessId, DateTime.UtcNow.Ticks, 2);

    private static Process Bind(TaskbarFullHideController controller, Process guard, Guid run)
    {
        var watched = Process.GetProcessById(guard.Id);
        Set(controller, "_journal", Journal(run));
        Set(controller, "_guard", watched);
        typeof(TaskbarFullHideController).GetProperty("IsActive", Instance)!.SetValue(controller, true);
        typeof(TaskbarFullHideController).GetMethod("ObserveGuard", Instance)!.Invoke(controller, [watched, run]);
        return watched;
    }

    private static void Set(TaskbarFullHideController controller, string field, object? value) =>
        typeof(TaskbarFullHideController).GetField(field, Instance)!.SetValue(controller, value);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
