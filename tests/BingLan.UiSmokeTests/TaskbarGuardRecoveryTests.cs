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
        NativeGuardHostLifecycle();
        DisplayTimeoutRecovery();
        RestoreBeforeRestart(pumpUntil);
        FailedRestoreKeepsRecoveryPending(pumpUntil);
        DirectRestoreCompletesGuardRecovery(pumpUntil);
        IgnoreStoppedAndReplacedGuards(pump);
        RecheckAfterDelay(pumpUntil);
    }

    private static void NativeGuardHostLifecycle()
    {
        // The actual guard must recognize the host's birth time and prefer a clean stop.
        // Use its test-only journal and return code, with no managed restore executable beside it.
        var directory = Directory.CreateTempSubdirectory("BingLan-guard-");
        var journalPath = Path.Combine(directory.FullName, "test.json");
        var guardPath = Path.Combine(directory.FullName, TaskbarFullHideRecovery.GuardImageName);
        try
        {
            Check(journalPath.Length < 260, "原生守护测试需要短于 MAX_PATH 的临时路径");
            File.Copy(Path.Combine(AppContext.BaseDirectory, TaskbarFullHideRecovery.GuardImageName), guardPath);
            using var host = StartGuard();
            try
            {
                foreach (var scenario in new[] { "other-run", "stale-host", "normal-stop", "host-exit" })
                {
                    var run = Guid.NewGuid();
                    using var stop = TaskbarFullHideRecovery.CreateStopEvent(run);
                    using var ready = TaskbarFullHideRecovery.CreateReadyEvent(run);
                    var journal = new TaskbarFullHideJournal(TaskbarFullHideJournal.CurrentSchemaVersion,
                        scenario == "other-run" ? Guid.NewGuid() : run, host.Id,
                        host.StartTime.ToUniversalTime().Ticks + (scenario == "stale-host" ? 1 : 0), 3);
                    var json = System.Text.Json.JsonSerializer.Serialize(journal);
                    File.WriteAllText(journalPath, json);
                    var start = new ProcessStartInfo(guardPath)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        ArgumentList = { TaskbarFullHideRecovery.GuardSwitch, run.ToString("N"),
                            "--test-journal", journalPath, "--test-no-restore" }
                    };
                    // .NET expands a short TEMP path (RUNNER~1) but the guard compares the raw one,
                    // so give it the expanded form or it ignores the test journal.
                    start.Environment["TMP"] = start.Environment["TEMP"] = Path.GetDirectoryName(directory.FullName);
                    using var guard = Process.Start(start) ?? throw new InvalidOperationException("无法启动原生守护");
                    try
                    {
                        var watchesHost = scenario is "normal-stop" or "host-exit";
                        if (watchesHost)
                        {
                            Check(ready.WaitOne(5000) && !guard.HasExited, "原生守护应确认已监测正确的宿主");
                            if (scenario == "normal-stop") stop.Set();
                            else Release(host);
                        }
                        // 3 is the native guard's recovery decision with restoration suppressed.
                        var expected = scenario switch { "other-run" => 1, "normal-stop" => 0, _ => 3 };
                        Check(guard.WaitForExit(5000) && guard.ExitCode == expected, $"原生守护退出状态错误：{scenario}");
                        Check(watchesHost == ready.WaitOne(0) && File.ReadAllText(journalPath) == json,
                            "旧会话不能确认就绪，守护测试不能改写恢复记录");
                    }
                    finally
                    {
                        stop.Set();
                        guard.WaitForExit(5000);
                    }
                }
            }
            finally
            {
                if (!host.HasExited) Release(host);
            }
        }
        finally
        {
            File.Delete(journalPath);
            File.Delete(guardPath);
            directory.Delete();
        }
    }

    private static void DisplayTimeoutRecovery()
    {
        foreach (var (displayChanged, phase, exhausted) in new[]
        {
            (true, TaskbarHidePhase.Preparing, false),
            (true, TaskbarHidePhase.Confirming, false),
            (false, TaskbarHidePhase.Preparing, false),
            (false, TaskbarHidePhase.Confirming, false),
            (true, TaskbarHidePhase.Preparing, true),
            (true, TaskbarHidePhase.Auxiliary, false)
        })
        {
            var retry = displayChanged && !exhausted && phase != TaskbarHidePhase.Auxiliary;
            var recovery = new TaskbarGuardRecovery();
            var restored = false;
            using var controller = new TaskbarFullHideController(_ =>
            {
                Check(recovery.BlocksStart == retry, "必须在恢复开始前决定是否等待重试");
                return Task.FromResult(true);
            });
            var coordinator = (WidgetCoordinator)RuntimeHelpers.GetUninitializedObject(typeof(WidgetCoordinator));
            var type = typeof(WidgetCoordinator);
            var state = new AppState();
            state.Taskbar.FullHide = true;
            type.GetField("_state", Instance)!.SetValue(coordinator, state);
            type.GetField("_taskbarFullHide", Instance)!.SetValue(coordinator, controller);
            type.GetField("_fullHideGuardRecovery", Instance)!.SetValue(coordinator, recovery);
            controller.Failed += type.GetMethod("OnTaskbarFullHideFailed", Instance, [typeof(TaskbarFullHideFailure)])!
                .CreateDelegate<Action<TaskbarFullHideFailure>>(coordinator);
            controller.Restored += () => restored = true;
            Set(controller, "_journal", Journal(Guid.NewGuid()));
            var notify = type.GetMethod("OnShellSettingsOrDisplayChanged", Instance)!;
            notify.Invoke(coordinator, [displayChanged]);
            if (exhausted)
            {
                for (var i = 0; i < 2; i++)
                    Check(recovery.ReserveDisplayRestart(Environment.TickCount64)
                        && recovery.BeginDelayAfterRestore() is { } id && recovery.FinishDelay(id),
                        "同一轮唤醒应允许两次重试");
            }
            var timeout = (TaskbarHideTimeout)typeof(TaskbarFullHideController).GetField("_hideTimeout", Instance)!
                .GetValue(controller)!;
            timeout.HasExpired(Environment.TickCount64 - 5000, phase);
            typeof(TaskbarFullHideController).GetMethod("TrackResult", Instance)!.Invoke(controller, [false, phase]);
            var failure = type.GetField("_fullHideFailure", Instance)!;
            Check(restored && !controller.NeedsRestore && recovery.BeginDelayAfterRestore().HasValue == retry
                && (failure.GetValue(coordinator) is null) == retry,
                "只有唤醒或显示变化后的隐藏超时应在安全恢复后重启，普通设置通知和菜单超时除外");
            if (!retry)
            {
                notify.Invoke(coordinator, [false]);
                Check(!recovery.BlocksStart, "设置广播不能重新启用已失败的会话");
                if (exhausted)
                {
                    notify.Invoke(coordinator, [true]);
                    Check(!recovery.BlocksStart, "同一轮显示变化不能绕过重试上限");
                    typeof(TaskbarGuardRecovery).GetField("_lastDisplayChange", Instance)!
                        .SetValue(recovery, Environment.TickCount64 - 31000);
                }
                notify.Invoke(coordinator, [true]);
                Check(recovery.BlocksStart == (phase != TaskbarHidePhase.Auxiliary)
                    && (failure.GetValue(coordinator) is null) == recovery.BlocksStart
                    && recovery.BeginDelayAfterRestore() is null,
                    "恢复完成后才收到的唤醒通知应重试隐藏超时，但不能重试菜单失败");
                // Cancel the pending delay before it can start the real taskbar adapter.
                recovery.Reset();
            }
        }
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

    private static void DirectRestoreCompletesGuardRecovery(Action<Func<bool>, string> pumpUntil)
    {
        var attempts = 0;
        var restored = 0;
        using var controller = new TaskbarFullHideController(_ => Task.FromResult(++attempts > 1));
        using var guard = StartGuard();
        using var watched = Bind(controller, guard, Guid.NewGuid());
        controller.Restored += () => restored++;
        Release(guard);
        pumpUntil(() => attempts == 1, "应已尝试恢复一次");
        Check(controller.NeedsRestore && !controller.IsRestoring && restored == 0, "首次恢复失败应保留记录");
        // A mode apply can complete recovery before the next timer tick.
        Check(controller.StopAsync().GetAwaiter().GetResult() && !controller.NeedsRestore && restored == 1,
            "其他入口先完成恢复时，不能漏掉守护重启通知");
        Check(controller.StopAsync().GetAwaiter().GetResult() && restored == 1 && attempts == 2,
            "已恢复时再停止不能重复发送恢复通知");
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

    private static void RecheckAfterDelay(Action<Func<bool>, string> pumpUntil)
    {
        using var controller = new TaskbarFullHideController(_ => Task.FromResult(true));
        var waiting = new List<(WidgetCoordinator Coordinator, Task Restart, string Condition, TaskbarGuardRecovery Recovery)>();
        foreach (var condition in new[] { "reset", "exiting", "exit-requested", "session-end", "disabled", "unavailable", "tray-change" })
        {
            var coordinator = (WidgetCoordinator)RuntimeHelpers.GetUninitializedObject(typeof(WidgetCoordinator));
            void SetCoordinator(string field, object value) =>
                typeof(WidgetCoordinator).GetField(field, Instance)!.SetValue(coordinator, value);
            var recovery = new TaskbarGuardRecovery();
            SetCoordinator("_fullHideGuardRecovery", recovery);
            SetCoordinator("_taskbarFullHide", controller);
            SetCoordinator("_fullHideAvailable", true);
            SetCoordinator("_interactiveQa", true);
            var state = new AppState();
            state.Taskbar.FullHide = true;
            SetCoordinator("_state", state);
            Check(recovery.ReserveRestart(), "守护退出后等待恢复");
            var delayId = recovery.BeginDelayAfterRestore()!.Value;
            var retry = typeof(WidgetCoordinator).GetMethod("RestartTaskbarGuardAsync", Instance)!
                .CreateDelegate<Func<int, Task>>(coordinator)(delayId);
            Check(recovery.BlocksStart, "等待重启时必须继续阻止普通 Apply 路径提前启动");
            switch (condition)
            {
                case "reset":
                    recovery.Reset();
                    recovery.ReserveRestart();
                    recovery.BeginDelayAfterRestore();
                    break;
                case "exiting": SetCoordinator("_isExiting", true); break;
                case "exit-requested": SetCoordinator("_exitRequested", true); break;
                case "session-end": SetCoordinator("_sessionEndedHandled", true); break;
                case "disabled": state.Taskbar.FullHide = false; break;
                case "tray-change": SetCoordinator("_fullHideRequest", 2); break;
            }
            waiting.Add((coordinator, retry, condition, recovery));
        }
        pumpUntil(() => waiting.All(item => item.Restart.IsCompleted), "守护重启等待应有界");
        foreach (var item in waiting)
        {
            item.Restart.GetAwaiter().GetResult();
            var available = (bool)typeof(WidgetCoordinator).GetField("_fullHideAvailable", Instance)!.GetValue(item.Coordinator)!;
            Check(available == (item.Condition is not ("unavailable" or "tray-change")),
                "临时不可用应记录入口已暂停，退出和手动关闭不得继续应用：" + item.Condition);
            Check(item.Recovery.BlocksStart == (item.Condition == "reset"), "旧请求不能提前放行新一轮等待");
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
