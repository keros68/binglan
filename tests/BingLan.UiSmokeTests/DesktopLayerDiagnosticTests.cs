using System.Reflection;
using System.Windows.Threading;
using BingLan.App.Services;

internal static class DesktopLayerDiagnosticTests
{
    internal static void Run()
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        var watcherType = typeof(DesktopSurfaceWatcher);
        var update = watcherType.GetMethod("UpdateDesktopState", instance)!;
        var tick = watcherType.GetMethod("OnEvaluateTick", instance)!;
        var shown = watcherType.GetField("<IsDesktopShown>k__BackingField", instance)!;
        var pending = watcherType.GetField("_lowerLayerDiagnosticSession", instance)!;
        var timerField = watcherType.GetField("_evaluateTimer", instance)!;
        // Exercise the recorder's enabled branch without starting a file writer or
        // changing the process's data directory. Tests run serially on the UI thread.
        var recording = typeof(RuntimeDiagnostics).GetField("_detailedRecording",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousRecording = RuntimeDiagnostics.IsDetailedRecordingEnabled;
        try
        {
            foreach (var enabled in new[] { false, true })
            {
                recording.SetValue(null, enabled);
                var reads = 0;
                var changed = 0;
                using var watcher = new DesktopSurfaceWatcher(() =>
                {
                    reads++;
                    return [];
                });
                watcher.Changed += () => changed++;
                shown.SetValue(watcher, true);
                update.Invoke(watcher, [false, false, false]);
                var timer = (DispatcherTimer)timerField.GetValue(watcher)!;
                Check(changed == 1, "回落动作仅通知一次");
                Check(reads == (enabled ? 1 : 0), "仅详细诊断开启时读取回落后的真实层级");
                Check(timer.IsEnabled == enabled && (pending.GetValue(watcher) is not null) == enabled,
                    "仅详细诊断开启时安排单次后续观测");
                if (!enabled) continue;

                tick.Invoke(watcher, [null, EventArgs.Empty]);
                Check(reads == 2 && changed == 1, "仅由诊断触发时应只观测一次，不额外执行层级评估");
                Check(!timer.IsEnabled && pending.GetValue(watcher) is null,
                    "后续观测完成后必须停止计时并清除待观测状态");
                // A real shell event sharing that tick must still be evaluated.
                shown.SetValue(watcher, true);
                update.Invoke(watcher, [false, false, false]);
                watcher.ScheduleCheck();
                tick.Invoke(watcher, [null, EventArgs.Empty]);
                Check(reads == 5 && !timer.IsEnabled, "诊断与正常评估合并时各执行一次");

                shown.SetValue(watcher, true);
                update.Invoke(watcher, [false, false, false]);
                var beforeDisable = reads;
                recording.SetValue(null, false);
                tick.Invoke(watcher, [null, EventArgs.Empty]);
                Check(reads == beforeDisable && !timer.IsEnabled && pending.GetValue(watcher) is null,
                    "关闭诊断后待执行的单独观测不再读取组件");
                recording.SetValue(null, true);

                shown.SetValue(watcher, true);
                update.Invoke(watcher, [false, false, false]);
                var beforeDispose = reads;
                watcher.Dispose();
                tick.Invoke(watcher, [null, EventArgs.Empty]);
                Check(reads == beforeDispose && !timer.IsEnabled && pending.GetValue(watcher) is null,
                    "退出时取消尚未执行的观测，不再读取桌面");
            }
        }
        finally
        {
            recording.SetValue(null, previousRecording);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
