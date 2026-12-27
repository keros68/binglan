using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Taskbar;
using BingLan.Core.Themes;

namespace BingLan.SmokeTests;

internal static class TaskbarFixTests
{
    internal static void Run()
    {
        TestTaskbarBatchRecoveryContinuesAcrossDisplays();
        TestTaskbarHideTimeout();
        TestStuckRectsClearAutoHideBit();
        TestStoredAutoHideCleanupMarker();
        TestXamlGuardPreInjectionAndStabilityWindow();
        TestXamlGuardStartupReconcilesHostAndExplorerCrashes();
        TestXamlGuardCompositeKeyPersistenceAutoClearAndManualReset();
        TestXamlGuardPerExplorerPidSingleAttemptCap();
        TestXamlGuardWithdrawsFirstLoadThatNeverStarted();
        TestXamlResidentAttachPlanAndRendezvousLayout();
        TestXamlKnownBadBlocklistAndNonBlocklistedWin11Builds();
        TestXamlFailFastFaultInjectionZeroCrashLoopStateMachine();
        TestXamlGuardUnreadableExistingFileFailsClosedWithoutOverwrite();
        TestXamlGuardCorruptAndFutureSchemaFailClosedAndRecovery();
        TestXamlGuardTransientNullStartTimeDoesNotFalseTrip();
        TestXamlGuardNotExportedInTheme();
        TestXamlGuardStartupLazyFingerprintPolicyAndPendingTrip();
    }

    private static void TestTaskbarBatchRecoveryContinuesAcrossDisplays()
    {
        var displays = new[] { "primary", "secondary", "third" };
        var pending = displays.ToHashSet();
        var visited = new List<string>();
        var firstReady = false;
        bool Restore(string display)
        {
            visited.Add(display);
            if (display == "primary" && !firstReady) return false;
            pending.Remove(display);
            return true;
        }

        Check(!TaskbarFullHideRules.ApplyToAll(displays, Restore), "首屏恢复失败时整批不能报告成功");
        Check(visited.SequenceEqual(displays), "首屏失败仍必须尝试其余两屏");
        Check(pending.SetEquals(["primary"]), "次屏和第三屏恢复成功后不继续保留遮罩");

        firstReady = true;
        visited.Clear();
        Check(TaskbarFullHideRules.ApplyToAll(displays, Restore) && pending.Count == 0,
            "下轮首屏恢复后整批应成功");
        Check(visited.SequenceEqual(displays), "重试仍覆盖所有当前屏幕");

        var fallback = new List<string>();
        visited.Clear();
        Check(!TaskbarFullHideRules.ApplyToAll(displays, display =>
        {
            visited.Add(display);
            if (display == "secondary") return false;
            fallback.Add(display);
            return true;
        }), "中间屏仍有本应用遮罩时应保留恢复状态");
        Check(visited.SequenceEqual(displays) && fallback.SequenceEqual(["primary", "third"]),
            "失败屏前后的安全隐藏回退均需保留");
        Check(TaskbarFullHideRules.ApplyToAll(Array.Empty<string>(), _ => throw new InvalidOperationException()),
            "没有当前任务栏时不执行窗口操作");
    }

    private static void TestTaskbarHideTimeout()
    {
        const TaskbarHidePhase preparing = TaskbarHidePhase.Preparing;
        const TaskbarHidePhase confirming = TaskbarHidePhase.Confirming;
        const TaskbarHidePhase auxiliary = TaskbarHidePhase.Auxiliary;
        var timeout = new TaskbarHideTimeout();
        Check(TaskbarFullHideRules.HidePhase(true, true, false) == preparing
            && TaskbarFullHideRules.HidePhase(true, false, true) == preparing
            && TaskbarFullHideRules.HidePhase(false, true, true) == preparing
            && TaskbarFullHideRules.HidePhase(true, true, true) == confirming,
            "任一屏输入、系统设置或遮罩尚未就绪都不能提前开始确认");
        Check(!timeout.HasExpired(0, preparing), "双屏后台准备开始");
        Check(!timeout.HasExpired(754, confirming), "完成输入切换，开始等异步隐藏");
        Check(!timeout.HasExpired(1500, preparing), "副屏尚未隐藏，定时复查不能提前判失败");
        Check(!timeout.HasExpired(2253, confirming) && timeout.HasExpired(2254, preparing),
            "反复核对不能重置首次隐藏的确认期限");

        timeout.Reset();
        Check(!timeout.HasExpired(3000, preparing) && !timeout.HasExpired(3100, auxiliary)
            && !timeout.HasExpired(4900, preparing) && !timeout.HasExpired(6000, confirming)
            && !timeout.HasExpired(7499, confirming) && timeout.HasExpired(7500, confirming),
            "短暂的菜单或异常不能提前启动确认计时，准备满三秒时就绪仍可确认");
        timeout.Reset();
        Check(!timeout.HasExpired(8000, preparing) && timeout.HasExpired(11000, preparing),
            "准备一直未完成也必须恢复任务栏");
        timeout.Reset();
        Check(!timeout.HasExpired(12000, confirming) && timeout.HasExpired(13500, confirming),
            "已就绪的隐藏仍使用原有期限");
        timeout.Reset();
        Check(!timeout.HasExpired(14000, preparing) && !timeout.HasExpired(16500, auxiliary)
            && !timeout.HasExpired(17999, auxiliary) && timeout.HasExpired(18000, auxiliary),
            "准备中切换菜单时，单独核对输入期限");
        timeout.Reset();
        Check(!timeout.HasExpired(19000, preparing) && !timeout.HasExpired(22000, confirming)
            && !timeout.HasExpired(23300, auxiliary) && timeout.HasExpired(23500, auxiliary),
            "切换输入模式不能突破总期限");
        timeout.Reset();
        Check(!timeout.HasExpired(24000, auxiliary) && !timeout.HasExpired(24500, preparing)
            && !timeout.HasExpired(27000, preparing) && timeout.HasExpired(27500, preparing),
            "首次核对遇到异常时，后续普通隐藏仍有独立的准备时间");
    }

    private static void TestStuckRectsClearAutoHideBit()
    {
        // Null / short arrays return false and never throw.
        Check(!TaskbarStuckRectsRules.TryClearAutoHideBit(null, out var updatedNull) && updatedNull.Length == 0,
            "null 数组应返回 false");
        Check(!TaskbarStuckRectsRules.TryClearAutoHideBit([], out var updatedEmpty) && updatedEmpty.Length == 0,
            "空数组应返回 false");
        Check(!TaskbarStuckRectsRules.TryClearAutoHideBit(new byte[8], out var updatedLen8) && updatedLen8.Length == 0,
            "长度为 8（无索引 8）的数组应返回 false");

        // Bit 0 unset returns false.
        var alreadyClear = new byte[48];
        alreadyClear[0] = 0x30;
        alreadyClear[8] = 0x02; // bit 1 set (always on top), bit 0 clear
        alreadyClear[12] = 0x03; // bottom edge
        Check(!TaskbarStuckRectsRules.TryClearAutoHideBit(alreadyClear, out _),
            "bit 0 未置位时应返回 false");

        // Bit 0 set returns cloned array with ONLY bit 0 cleared and all other bits/bytes intact.
        var original = new byte[48];
        for (var i = 0; i < original.Length; i++)
        {
            original[i] = (byte)(i * 3 + 5);
        }
        original[8] = 0b1010_0111; // bit 0 set along with bits 1,2,5,7
        var snapshot = (byte[])original.Clone();

        Check(TaskbarStuckRectsRules.TryClearAutoHideBit(original, out var cleared),
            "bit 0 已置位时应返回 true");
        Check(original.SequenceEqual(snapshot), "输入原数组不得被原地修改");
        Check(!ReferenceEquals(original, cleared), "输出必须是独立克隆数组");
        Check(cleared.Length == original.Length, "输出长度必须与输入一致");
        Check(cleared[8] == 0b1010_0110, $"仅 bit 0 应清零（实际=0x{cleared[8]:X2}）");
        for (var i = 0; i < original.Length; i++)
        {
            if (i == 8) continue;
            Check(cleared[i] == original[i], $"字节索引 {i} 不得被改动");
        }

        // Minimum valid length (9 bytes).
        var minLen = new byte[9];
        minLen[8] = 0x01;
        Check(TaskbarStuckRectsRules.TryClearAutoHideBit(minLen, out var minCleared) && minCleared[8] == 0x00,
            "长度为 9 且 bit 0 置位时应正常清零");
    }

    private static void TestXamlGuardPreInjectionAndStabilityWindow()
    {
        var temp = CreateTempDir("xaml-guard-stability");
        try
        {
            var store = new TaskbarXamlGuardStore(TaskbarXamlGuardStore.PathForDataDirectory(temp));
            var fp = SampleFingerprint();
            var key = fp.ToKey();
            var t0 = new DateTime(2026, 12, 7, 8, 0, 0, DateTimeKind.Utc).Ticks;

            // (a) Pre-injection atomic write persists PendingAttempt + AttemptedExplorers on disk.
            var attempt = new TaskbarXamlPendingAttempt(key, ExplorerPid: 1001, ExplorerStartUtcTicks: 50_000, HostPid: 4200, StartedAtUtcTicks: t0);
            Check(store.TryRecordPreInjectionAttempt(attempt, out var decision) && decision.Allowed,
                "首次注入前写入应成功并允许继续");
            Check(File.Exists(store.FilePath), "应已落盘 taskbar-xaml-guard.json");

            var reloaded = new TaskbarXamlGuardStore(store.FilePath).Load();
            Check(reloaded.SchemaVersion == TaskbarXamlGuardState.CurrentSchemaVersion, "SchemaVersion 应为 1");
            Check(reloaded.PendingAttempt == attempt, "PendingAttempt 应在注入前准确持久化");
            Check(TaskbarXamlGuardRules.HasAttemptedExplorer(reloaded, 1001, 50_000),
                "已尝试的 Explorer (PID, StartTicks) 应持久化记录");

            // (b) Within 15s: still alive -> Pending; Explorer exits even if new PID 1002 comes up -> ExplorerExited.
            var t5s = t0 + TimeSpan.FromSeconds(5).Ticks;
            Check(TaskbarXamlGuardRules.EvaluateLiveStability(attempt, 1001, 50_000, true, true, t5s)
                == TaskbarXamlStabilityOutcome.Pending,
                "稳定窗口内且 Explorer 存活应保持 Pending");
            Check(TaskbarXamlGuardRules.EvaluateLiveStability(attempt, 1002, 60_000, false, false, t5s)
                == TaskbarXamlStabilityOutcome.ExplorerExited,
                "15 秒内 Explorer 退出且新 Explorer 已启动时必须判为 ExplorerExited");
            Check(TaskbarXamlGuardRules.EvaluateLiveStability(attempt, 1001, 60_000, true, true, t5s)
                == TaskbarXamlStabilityOutcome.ExplorerExited,
                "PID 复用但启动时间变化时也必须判为 ExplorerExited");

            // Surviving past 15s with active session and same Explorer confirms stability and clears PendingAttempt.
            var t16s = t0 + TimeSpan.FromSeconds(16).Ticks;
            Check(TaskbarXamlGuardRules.EvaluateLiveStability(attempt, 1001, 50_000, true, false, t16s)
                == TaskbarXamlStabilityOutcome.Pending,
                "会话不活跃时不得确认稳定");
            Check(TaskbarXamlGuardRules.EvaluateLiveStability(attempt, 1001, 50_000, true, true, t16s)
                == TaskbarXamlStabilityOutcome.ConfirmedStable,
                "超过 15 秒且同 Explorer 存活与会话活跃时应确认稳定");
            Check(store.ConfirmStability(attempt), "确认稳定应成功清除 PendingAttempt");
            var afterConfirm = new TaskbarXamlGuardStore(store.FilePath).Load();
            Check(afterConfirm.PendingAttempt is null && afterConfirm.TrippedFingerprintKey is null,
                "确认稳定后 PendingAttempt 应清空且不触发熔断");
            Check(TaskbarXamlGuardRules.HasAttemptedExplorer(afterConfirm, 1001, 50_000),
                "确认稳定后仍保留该 Explorer PID 的单次尝试记录");

            // Corrupt and future schema JSON are classified distinctly and never parsed as valid.
            Check(!TaskbarXamlGuardState.TryParse("{bad json", out var badState, out var badStatus)
                && badState is null
                && badStatus == TaskbarXamlGuardLoadStatus.Corrupt
                && TaskbarXamlGuardState.Parse("{bad json") is null,
                "损坏 JSON 应判为 Corrupt 并返回 null");
            Check(!TaskbarXamlGuardState.TryParse("""{"SchemaVersion":99,"AttemptedExplorers":{"v2":true}}""", out var futureState, out var futureStatus)
                && futureState is null
                && futureStatus == TaskbarXamlGuardLoadStatus.FutureSchema
                && TaskbarXamlGuardState.Parse("""{"SchemaVersion":99}""") is null,
                "未来 SchemaVersion 应判为 FutureSchema 并返回 null");
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private static void TestXamlGuardStartupReconcilesHostAndExplorerCrashes()
    {
        var temp = CreateTempDir("xaml-guard-crash");
        try
        {
            var fp = SampleFingerprint();
            var key = fp.ToKey();
            var t0 = new DateTime(2026, 12, 7, 8, 10, 0, DateTimeKind.Utc).Ticks;

            // (b1) Explorer exited before restart while PendingAttempt was unconfirmed.
            var path1 = Path.Combine(temp, "case1-guard.json");
            var store1 = new TaskbarXamlGuardStore(path1);
            var attempt1 = new TaskbarXamlPendingAttempt(key, 2001, 70_000, HostPid: 5000, StartedAtUtcTicks: t0);
            Check(store1.TryRecordPreInjectionAttempt(attempt1, out _), "写入 case1 PendingAttempt");

            var nextStart1 = new TaskbarXamlGuardStore(path1);
            var state1 = nextStart1.ReconcileStartup(
                currentHostPid: 5001,
                isSameExplorerRunning: (pid, start) => false,
                nowUtcTicks: t0 + TimeSpan.FromSeconds(4).Ticks,
                currentFingerprintKey: key);
            Check(state1.PendingAttempt is null
                && TaskbarXamlGuardRules.IsTrippedForKey(state1, key)
                && state1.TrippedReason == "ExplorerExitedDuringPendingAttempt",
                "启动时发现 Explorer 已退出的未确认 PendingAttempt 必须立即熔断该键");

            // (b2) BingLan host crashed/killed while Explorer survived during stability window.
            var path2 = Path.Combine(temp, "case2-guard.json");
            var store2 = new TaskbarXamlGuardStore(path2);
            var attempt2 = new TaskbarXamlPendingAttempt(key, 2002, 80_000, HostPid: 6000, StartedAtUtcTicks: t0);
            Check(store2.TryRecordPreInjectionAttempt(attempt2, out _), "写入 case2 PendingAttempt");

            var nextStart2 = new TaskbarXamlGuardStore(path2);
            var state2 = nextStart2.ReconcileStartup(
                currentHostPid: 6001,
                isSameExplorerRunning: (pid, start) => pid == 2002 && start == 80_000,
                nowUtcTicks: t0 + TimeSpan.FromSeconds(6).Ticks,
                currentFingerprintKey: key);
            Check(state2.PendingAttempt is null
                && TaskbarXamlGuardRules.IsTrippedForKey(state2, key)
                && state2.TrippedReason == "HostUncleanExitDuringStabilityWindow",
                "宿主在稳定窗口内异常退出后，下次启动即使 Explorer 仍存活也必须立即熔断该键");

            // Clean stop before 15s while Explorer is healthy clears PendingAttempt without tripping;
            // clean stop when Explorer already died trips immediately.
            var path3 = Path.Combine(temp, "case3-guard.json");
            var store3 = new TaskbarXamlGuardStore(path3);
            var attempt3 = new TaskbarXamlPendingAttempt(key, 2003, 90_000, HostPid: 7000, StartedAtUtcTicks: t0);
            Check(store3.TryRecordPreInjectionAttempt(attempt3, out _), "写入 case3 PendingAttempt");
            Check(store3.CancelPendingOnCleanStop(attempt3, explorerStillRunningSameStart: true, t0 + 1000, out var trippedHealthy)
                && !trippedHealthy,
                "Explorer 存活时的正常切出/退出应清空 PendingAttempt 且不熔断");
            Check(store3.Load() is { PendingAttempt: null, TrippedFingerprintKey: null },
                "正常停止后不应残留 PendingAttempt 或熔断键");

            var attempt4 = new TaskbarXamlPendingAttempt(key, 2004, 91_000, HostPid: 7000, StartedAtUtcTicks: t0);
            Check(store3.TryRecordPreInjectionAttempt(attempt4, out _), "写入 case4 PendingAttempt");
            Check(store3.CancelPendingOnCleanStop(attempt4, explorerStillRunningSameStart: false, t0 + 2000, out var trippedDead)
                && trippedDead
                && TaskbarXamlGuardRules.IsTrippedForKey(store3.Load(), key),
                "正常停止时若发现原 Explorer 已退出仍必须熔断");
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private static void TestXamlGuardCompositeKeyPersistenceAutoClearAndManualReset()
    {
        var temp = CreateTempDir("xaml-guard-keys");
        try
        {
            var path = TaskbarXamlGuardStore.PathForDataDirectory(temp);
            var store = new TaskbarXamlGuardStore(path);
            var baseline = SampleFingerprint();
            var baseKey = baseline.ToKey();
            var now = new DateTime(2026, 12, 7, 8, 20, 0, DateTimeKind.Utc).Ticks;

            store.Trip(baseKey, "FailFast", now);

            // Same key stays tripped across fresh store instances (restarts).
            var restarted = new TaskbarXamlGuardStore(path);
            var sameDecision = TaskbarXamlGuardRules.Evaluate(restarted.Load(), baseKey, 3001, 100_000);
            Check(!sameDecision.Allowed && sameDecision.BlockReason == TaskbarXamlGuardBlockReason.Tripped,
                "相同复合指纹键跨重启必须保持永久熔断");

            // Changing ANY of the 5 composite dimensions generates a new key and automatically clears the trip.
            TaskbarXamlFingerprint[] mutatedFingerprints =
            [
                baseline with { WindowsBuild = 26200 },
                baseline with { WindowsUpdateRevision = 9999 },
                baseline with { ExplorerFileVersion = "10.0.26100.4000" },
                baseline with { TaskbarModuleVersion = "10.0.26100.4000" },
                baseline with { DllSha256 = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB" }
            ];
            foreach (var mutated in mutatedFingerprints)
            {
                var mutatedKey = mutated.ToKey();
                Check(mutatedKey != baseKey, $"指纹变更必须生成新键：{mutated}");
                var stateCopy = TaskbarXamlGuardState.Parse(restarted.Load().Serialize())!;
                Check(TaskbarXamlGuardRules.ClearTrippedIfKeyChanged(stateCopy, mutatedKey),
                    $"指纹变化后应自动清除旧熔断键：{mutated}");
                Check(TaskbarXamlGuardRules.Evaluate(stateCopy, mutatedKey, 3002, 101_000).Allowed,
                    $"清除旧熔断键后新指纹应允许透明：{mutated}");
            }

            // Manual reset clears current key while preserving AttemptedExplorers.
            var attemptState = restarted.Load();
            TaskbarXamlGuardRules.RecordAttemptedExplorer(attemptState, 3001, 100_000);
            Check(restarted.TrySave(attemptState), "保存已尝试 PID");
            Check(restarted.ResetTrippedForKey(baseKey), "手动重试应清除当前键熔断");
            var afterReset = new TaskbarXamlGuardStore(path).Load();
            Check(!TaskbarXamlGuardRules.IsTrippedForKey(afterReset, baseKey),
                "手动重置后当前键不再处于熔断状态");
            Check(TaskbarXamlGuardRules.HasAttemptedExplorer(afterReset, 3001, 100_000),
                "手动重置不得抹除已尝试过的 Explorer PID 上限记录");
            Check(TaskbarXamlGuardRules.Evaluate(afterReset, baseKey, 3002, 102_000).Allowed,
                "手动重置后对新 Explorer PID 应允许重试透明");
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private static void TestXamlGuardPerExplorerPidSingleAttemptCap()
    {
        var temp = CreateTempDir("xaml-guard-pid-cap");
        try
        {
            var path = TaskbarXamlGuardStore.PathForDataDirectory(temp);
            var store = new TaskbarXamlGuardStore(path);
            var key = SampleFingerprint().ToKey();
            var t0 = new DateTime(2026, 12, 7, 8, 30, 0, DateTimeKind.Utc).Ticks;

            var first = new TaskbarXamlPendingAttempt(key, ExplorerPid: 4001, ExplorerStartUtcTicks: 111_000, HostPid: 8000, StartedAtUtcTicks: t0);
            Check(store.TryRecordPreInjectionAttempt(first, out _), "同一 Explorer PID 首次尝试应允许");
            Check(store.ConfirmStability(first), "确认稳定");

            // Second attempt on the exact same (PID, StartTicks) MUST be blocked, even from a new store instance.
            var storeReloaded = new TaskbarXamlGuardStore(path);
            var secondSame = new TaskbarXamlPendingAttempt(key, ExplorerPid: 4001, ExplorerStartUtcTicks: 111_000, HostPid: 8001, StartedAtUtcTicks: t0 + 1000);
            Check(!storeReloaded.TryRecordPreInjectionAttempt(secondSame, out var blocked)
                && blocked.BlockReason == TaskbarXamlGuardBlockReason.ExplorerPidExhausted
                && blocked.UserMessage == TaskbarXamlGuardRules.ExplorerPidExhaustedUserMessage,
                "同一 Explorer PID 第二次加载必须被拦截并给出提示");

            // Handing a new session to the component already loaded in that Explorer is not a
            // second load: it is allowed, recorded as pending, and watched like a first load.
            Check(storeReloaded.TryRecordPreRebindAttempt(secondSame, out var rebindDecision) && rebindDecision.Allowed,
                "组件已在该 Explorer 内时，重连不受单次加载上限拦截");
            var afterRebindRecord = new TaskbarXamlGuardStore(path).Load();
            Check(afterRebindRecord.PendingAttempt == secondSame
                && TaskbarXamlGuardRules.HasAttemptedExplorer(afterRebindRecord, 4001, 111_000),
                "重连前必须先落盘 PendingAttempt，并保留该 Explorer 的已加载记录");
            var nextHostStart = new TaskbarXamlGuardStore(path).ReconcileStartup(
                currentHostPid: 8002,
                isSameExplorerRunning: (_, _) => false,
                nowUtcTicks: t0 + 2000,
                currentFingerprintKey: key);
            Check(TaskbarXamlGuardRules.IsTrippedForKey(nextHostStart, key),
                "重连后稳定窗口内 Explorer 退出，下次启动必须熔断该键");
            Check(!new TaskbarXamlGuardStore(path).TryRecordPreRebindAttempt(
                    secondSame with { StartedAtUtcTicks = t0 + 3000 }, out var trippedRebind)
                && trippedRebind.BlockReason == TaskbarXamlGuardBlockReason.Tripped,
                "熔断命中当前指纹时重连同样被拦截");
            Check(new TaskbarXamlGuardStore(path).ResetTrippedForKey(key), "清除熔断以继续后续断言");

            // New Explorer PID is allowed.
            var newPid = new TaskbarXamlPendingAttempt(key, ExplorerPid: 4002, ExplorerStartUtcTicks: 112_000, HostPid: 8001, StartedAtUtcTicks: t0 + 2000);
            Check(storeReloaded.TryRecordPreInjectionAttempt(newPid, out var allowedNewPid) && allowedNewPid.Allowed,
                "新的 Explorer PID 应允许首次连接");
            Check(storeReloaded.ConfirmStability(newPid), "确认新 PID 稳定");

            // Same PID with different StartUtcTicks (OS PID reuse after Explorer restart) is also allowed.
            var reusedPidNewStart = new TaskbarXamlPendingAttempt(key, ExplorerPid: 4001, ExplorerStartUtcTicks: 222_000, HostPid: 8001, StartedAtUtcTicks: t0 + 3000);
            Check(storeReloaded.TryRecordPreInjectionAttempt(reusedPidNewStart, out var allowedReuse) && allowedReuse.Allowed,
                "Explorer 重启后即使 PID 被系统复用但启动时间不同，应视为新会话允许连接");
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private static void TestXamlGuardWithdrawsFirstLoadThatNeverStarted()
    {
        var temp = CreateTempDir("xaml-guard-withdraw");
        try
        {
            var path = TaskbarXamlGuardStore.PathForDataDirectory(temp);
            var store = new TaskbarXamlGuardStore(path);
            var key = SampleFingerprint().ToKey();
            var t0 = new DateTime(2026, 12, 7, 8, 45, 0, DateTimeKind.Utc).Ticks;

            // The record is written before Explorer is touched. When the load then never starts
            // (cancelled first, or the per-process gate was not obtained), Explorer is untouched.
            var attempt = new TaskbarXamlPendingAttempt(key, ExplorerPid: 6001, ExplorerStartUtcTicks: 600_000, HostPid: 9100, StartedAtUtcTicks: t0);
            Check(store.TryRecordPreInjectionAttempt(attempt, out _), "写入首次加载记录");
            Check(store.ReleaseAttemptedExplorer(6001, 600_000), "未开始的首次加载应可撤销记录");
            var withdrawn = new TaskbarXamlGuardStore(path).Load();
            Check(withdrawn.PendingAttempt is null
                && withdrawn.TrippedFingerprintKey is null
                && !TaskbarXamlGuardRules.HasAttemptedExplorer(withdrawn, 6001, 600_000),
                "撤销后不得残留 PendingAttempt、熔断键或该 Explorer 的已加载记录");

            // The untouched Explorer process keeps its one load.
            var retry = attempt with { HostPid = 9101, StartedAtUtcTicks = t0 + 1000 };
            Check(new TaskbarXamlGuardStore(path).TryRecordPreInjectionAttempt(retry, out var retryDecision) && retryDecision.Allowed,
                "撤销后同一 Explorer PID 仍可进行首次加载");

            // Withdrawing leaves other Explorer processes' records alone and reports when there is nothing to withdraw.
            var other = new TaskbarXamlPendingAttempt(key, ExplorerPid: 6002, ExplorerStartUtcTicks: 601_000, HostPid: 9101, StartedAtUtcTicks: t0 + 2000);
            Check(store.ConfirmStability(retry), "确认稳定以清空 PendingAttempt");
            Check(store.TryRecordPreInjectionAttempt(other, out _), "写入另一个 Explorer 的记录");
            Check(!store.ReleaseAttemptedExplorer(7777, 1), "没有对应记录时撤销应返回 false");
            var untouched = new TaskbarXamlGuardStore(path).Load();
            Check(untouched.PendingAttempt == other
                && TaskbarXamlGuardRules.HasAttemptedExplorer(untouched, 6001, 600_000)
                && TaskbarXamlGuardRules.HasAttemptedExplorer(untouched, 6002, 601_000),
                "撤销不得影响其他 Explorer 的记录与进行中的尝试");
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private static void TestXamlResidentAttachPlanAndRendezvousLayout()
    {
        // A component already in Explorer is reused whatever the records say.
        Check(TaskbarXamlResidentRules.PlanAttach(residentAvailable: true, explorerAttempted: false, componentLoaded: false)
                == TaskbarXamlAttachPlan.Rebind
            && TaskbarXamlResidentRules.PlanAttach(residentAvailable: true, explorerAttempted: true, componentLoaded: true)
                == TaskbarXamlAttachPlan.Rebind,
            "常驻组件可用时一律重连，不再加载");
        // Never loaded before: the one permitted load.
        Check(TaskbarXamlResidentRules.PlanAttach(residentAvailable: false, explorerAttempted: false, componentLoaded: false)
                == TaskbarXamlAttachPlan.Inject,
            "该 Explorer 从未加载过组件时才允许首次加载");
        // Loaded before but unreachable (on record, or an older version's image is present).
        Check(TaskbarXamlResidentRules.PlanAttach(residentAvailable: false, explorerAttempted: true, componentLoaded: false)
                == TaskbarXamlAttachPlan.Unavailable
            && TaskbarXamlResidentRules.PlanAttach(residentAvailable: false, explorerAttempted: false, componentLoaded: true)
                == TaskbarXamlAttachPlan.Unavailable,
            "已加载过但无法重连（有记录，或旧版本组件映像仍在 Explorer 内）时不得再次加载");

        const uint explorer = 4321;
        Check(TaskbarXamlResidentRules.MappingName(explorer) == @"Local\BingLan.Taskbar.Xaml.Resident.4321"
            && TaskbarXamlResidentRules.WakeEventName(explorer) == @"Local\BingLan.Taskbar.Xaml.Resident.4321.Wake"
            && TaskbarXamlResidentRules.BindMutexName(explorer) == @"Local\BingLan.Taskbar.Xaml.Resident.4321.Bind",
            "常驻握手对象按 Explorer PID 命名，与原生组件一致");
        Check(TaskbarXamlResidentRules.MappingSize == TaskbarXamlResidentRules.SessionNameOffset
                + (TaskbarXamlResidentRules.SessionNameCapacity * sizeof(char)),
            "握手内存大小等于头部加会话名缓冲区");

        Check(TaskbarXamlResidentRules.IsAvailable(TaskbarXamlResidentRules.Protocol, explorer, explorer, TaskbarXamlResidentRules.StateReady)
            && TaskbarXamlResidentRules.IsAvailable(TaskbarXamlResidentRules.Protocol, explorer, explorer, TaskbarXamlResidentRules.StateBound),
            "就绪或已绑定的常驻组件可重连");
        Check(!TaskbarXamlResidentRules.IsAvailable(TaskbarXamlResidentRules.Protocol, explorer, explorer, TaskbarXamlResidentRules.StateStarting)
            && !TaskbarXamlResidentRules.IsAvailable(TaskbarXamlResidentRules.Protocol, explorer, explorer, 3)
            && !TaskbarXamlResidentRules.IsAvailable(TaskbarXamlResidentRules.Protocol + 1, explorer, explorer, TaskbarXamlResidentRules.StateReady)
            && !TaskbarXamlResidentRules.IsAvailable(TaskbarXamlResidentRules.Protocol, explorer + 1, explorer, TaskbarXamlResidentRules.StateReady)
            && !TaskbarXamlResidentRules.IsAvailable(TaskbarXamlResidentRules.Protocol, 0, 0, TaskbarXamlResidentRules.StateReady),
            "启动中、失败、协议不符、PID 不符或 PID 为 0 时不可重连");
        Check(TaskbarXamlResidentRules.IsPublishedBy(TaskbarXamlResidentRules.Protocol, explorer, explorer)
            && !TaskbarXamlResidentRules.IsPublishedBy(0, explorer, explorer),
            "任何状态的握手对象都说明该 Explorer 已加载过组件");
        Check(TaskbarXamlResidentRules.CanRebind(TaskbarXamlResidentRules.StateStarting)
            && TaskbarXamlResidentRules.CanRebind(TaskbarXamlResidentRules.StateReady)
            && TaskbarXamlResidentRules.CanRebind(TaskbarXamlResidentRules.StateBound)
            && !TaskbarXamlResidentRules.CanRebind(3)
            && !TaskbarXamlResidentRules.IsAvailable(TaskbarXamlResidentRules.StateStarting),
            "刚加载、仍在启动中的组件按重连处理并等待其就绪；报告失败的组件不可重连");

        var sessionName = @"Local\BingLan.Taskbar.Xaml." + Guid.NewGuid().ToString("N");
        Check(TaskbarXamlResidentRules.FitsSessionName(sessionName)
            && !TaskbarXamlResidentRules.FitsSessionName(string.Empty)
            && !TaskbarXamlResidentRules.FitsSessionName(new string('x', TaskbarXamlResidentRules.SessionNameCapacity)),
            "会话名须非空且连同结束符放得进握手缓冲区");
    }

    private static void TestXamlKnownBadBlocklistAndNonBlocklistedWin11Builds()
    {
        var ready = new TaskbarEnvironment(26300, false, false, true, null, WindowsUpdateRevision: 9974);

        // All standard Win11 builds are allowed when not blocklisted/tripped/exhausted.
        foreach (var build in new[] { 22000, 22621, 22631, 26100, 26200, 26300 })
        {
            var result = TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { WindowsBuild = build });
            Check(result is { IsSupported: true, SubstituteMode: null },
                $"未在黑名单中的 Windows 11 Build {build} 应支持原生 XAML 透明");
        }

        // Known-bad blocklist supports both specific (Build, Ubr) and build-wide (Build, null).
        var blocklist = new HashSet<(int Build, int? Ubr)>
        {
            (26300, 9999),
            (25999, null)
        };
        var badUbr = TaskbarCompatibility.Assess(
            TaskbarMode.Transparent,
            ready with { WindowsBuild = 26300, WindowsUpdateRevision = 9999 },
            blocklist);
        Check(badUbr is { IsSupported: true, SubstituteMode: TaskbarMode.SystemDefault } && badUbr.Reason.Length > 0,
            "命中黑名单的 Build+UBR 应保持系统默认");

        var goodSiblingUbr = TaskbarCompatibility.Assess(
            TaskbarMode.Transparent,
            ready with { WindowsBuild = 26300, WindowsUpdateRevision = 9974 },
            blocklist);
        Check(goodSiblingUbr is { IsSupported: true, SubstituteMode: null },
            "未命中黑名单的同 Build 其他 UBR 应保持支持透明");

        var badWholeBuild = TaskbarCompatibility.Assess(
            TaskbarMode.Transparent,
            ready with { WindowsBuild = 25999, WindowsUpdateRevision = 1234 },
            blocklist);
        Check(badWholeBuild is { IsSupported: true, SubstituteMode: TaskbarMode.SystemDefault },
            "命中整 Build 黑名单时任意 UBR 均应保持系统默认");

        // Tripped & PID-exhausted flags in TaskbarEnvironment also cleanly substitute SystemDefault on Win11.
        var tripped = TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { IsXamlKeyTripped = true });
        Check(tripped is { IsSupported: true, SubstituteMode: TaskbarMode.SystemDefault }
            && tripped.Reason == TaskbarXamlGuardRules.TrippedUserMessage,
            "IsXamlKeyTripped=true 应保持系统默认并提示可重试透明");

        var pidExhausted = TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { IsExplorerPidExhausted = true });
        Check(pidExhausted is { IsSupported: true, SubstituteMode: TaskbarMode.SystemDefault }
            && pidExhausted.Reason == TaskbarXamlGuardRules.ExplorerPidExhaustedUserMessage,
            "IsExplorerPidExhausted=true 应保持系统默认并给出对应提示");

        // Modes without XAML sessions remain available when XAML is blocked.
        Check(TaskbarCompatibility.Assess(TaskbarMode.SmartHide, ready with { IsXamlKeyTripped = true, IsExplorerPidExhausted = true }, blocklist)
            is { IsSupported: true, SubstituteMode: null },
            "SmartHide 不受 XAML 熔断或黑名单影响");
        Check(TaskbarCompatibility.Assess(TaskbarMode.SystemDefault, ready with { IsXamlKeyTripped = true, IsExplorerPidExhausted = true }, blocklist)
            is { IsSupported: true, SubstituteMode: null },
            "系统默认不受 XAML 熔断或黑名单影响");
    }

    private static void TestXamlFailFastFaultInjectionZeroCrashLoopStateMachine()
    {
        var temp = CreateTempDir("xaml-guard-failfast");
        try
        {
            var guardPath = TaskbarXamlGuardStore.PathForDataDirectory(temp);
            var env = new TaskbarEnvironment(26300, false, false, true, null, WindowsUpdateRevision: 9974);
            var key = SampleFingerprint().ToKey();
            var t0 = new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc).Ticks;
            var initCalls = 0;

            TaskbarMode SimulateApplyTransparent(
                TaskbarXamlGuardStore store,
                uint explorerPid,
                long explorerStartTicks,
                int hostPid,
                long nowTicks,
                Func<bool> nativeConnect)
            {
                var state = store.ReconcileStartup(hostPid, (_, _) => false, nowTicks, key);
                var decision = TaskbarCompatibility.Assess(
                    TaskbarMode.Transparent,
                    env with
                    {
                        IsXamlKeyTripped = TaskbarXamlGuardRules.IsTrippedForKey(state, key),
                        IsExplorerPidExhausted = TaskbarXamlGuardRules.HasAttemptedExplorer(state, explorerPid, explorerStartTicks)
                    });
                if (decision.SubstituteMode == TaskbarMode.SystemDefault)
                {
                    return TaskbarMode.SystemDefault;
                }

                var pending = new TaskbarXamlPendingAttempt(key, explorerPid, explorerStartTicks, hostPid, nowTicks);
                if (!store.TryRecordPreInjectionAttempt(pending, out _))
                {
                    return TaskbarMode.SystemDefault;
                }

                initCalls++;
                var ok = nativeConnect();
                if (!ok)
                {
                    store.Trip(key, "ExplorerFailFast", nowTicks);
                    return TaskbarMode.SystemDefault;
                }

                return TaskbarMode.Transparent;
            }

            // Attempt 1: Native connect triggers immediate Explorer fail-fast death -> count == 1, falls back to SystemDefault.
            var store1 = new TaskbarXamlGuardStore(guardPath);
            var mode1 = SimulateApplyTransparent(store1, 5001, 500_000, hostPid: 9001, t0, () =>
            {
                // Pre-injection record MUST already exist on disk before native call runs.
                var onDisk = new TaskbarXamlGuardStore(guardPath).Load();
                Check(onDisk.PendingAttempt is { ExplorerPid: 5001, ExplorerStartUtcTicks: 500_000 },
                    "故障注入点触发时 PendingAttempt 必须已在磁盘上");
                return false;
            });
            Check(initCalls == 1 && mode1 == TaskbarMode.SystemDefault,
                "故障注入首次失败后调用次数应为 1 且立即回退 SystemDefault");

            // Attempt 2: Retry Apply(Transparent) on same Explorer / new Explorer PID -> 0 additional calls.
            var mode2 = SimulateApplyTransparent(store1, 5002, 501_000, hostPid: 9001, t0 + 1000, () => true);
            Check(initCalls == 1 && mode2 == TaskbarMode.SystemDefault,
                "Explorer 重启后仍必须保持 SystemDefault 且 0 次额外注入（不形成崩溃循环）");

            // Attempt 3: Brand new process / store instance reading taskbar-xaml-guard.json -> 0 additional calls.
            var store2 = new TaskbarXamlGuardStore(guardPath);
            var mode3 = SimulateApplyTransparent(store2, 5003, 502_000, hostPid: 9002, t0 + 2000, () => true);
            Check(initCalls == 1 && mode3 == TaskbarMode.SystemDefault,
                "重新启动后读取持久化熔断记录仍必须 0 次额外注入并回退 SystemDefault");
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private static void TestXamlGuardUnreadableExistingFileFailsClosedWithoutOverwrite()
    {
        var temp = CreateTempDir("xaml-guard-locked");
        try
        {
            var guardPath = TaskbarXamlGuardStore.PathForDataDirectory(temp);
            var store = new TaskbarXamlGuardStore(guardPath);
            var fpKey = SampleFingerprint().ToKey();
            var t0 = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc).Ticks;

            Check(store.Trip(fpKey, "FailFast", t0), "应先落盘已熔断记录");
            var beforeBytes = File.ReadAllText(guardPath);

            using (var exclusiveLock = new FileStream(guardPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Check(!store.TryLoad(out _), "已有熔断文件不可读时 TryLoad 必须返回 false");
                Check(!store.TryReconcileStartup(9100, (_, _) => true, t0 + 1000, out _, fpKey),
                    "已有熔断文件不可读时 TryReconcileStartup 必须返回 false");

                var attempt = new TaskbarXamlPendingAttempt(fpKey, 6100, 700_000, 9100, t0 + 2000);
                Check(!store.TryRecordPreInjectionAttempt(attempt, out var blocked)
                    && blocked.BlockReason == TaskbarXamlGuardBlockReason.PersistenceFailed,
                    "已有熔断文件读取发生 I/O 锁定错误时必须 fail-closed（PersistenceFailed），不得按空状态放行");
                Check(!store.ResetTrippedForKey(fpKey), "不可读时重置必须返回 false");
                Check(!store.ConfirmStability(attempt), "不可读时确认稳定必须返回 false");
                Check(!store.CancelPendingOnCleanStop(attempt, true, t0 + 3000, out var tripped) && !tripped,
                    "不可读时清理 pending 必须返回 false");
            }

            var afterBytes = File.ReadAllText(guardPath);
            Check(afterBytes == beforeBytes, "读取失败期间不得覆盖或清空磁盘上原有的 taskbar-xaml-guard.json");
            Check(store.TryLoad(out var reloaded) && TaskbarXamlGuardRules.IsTrippedForKey(reloaded, fpKey),
                "锁释放后原熔断记录仍完整有效");
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private static void TestXamlGuardCorruptAndFutureSchemaFailClosedAndRecovery()
    {
        var temp = CreateTempDir("xaml-guard-corrupt-future");
        try
        {
            var fpKey = SampleFingerprint().ToKey();
            var t0 = new DateTime(2026, 12, 7, 12, 30, 0, DateTimeKind.Utc).Ticks;

            // (1) Corrupt JSON file must fail closed on every operation and NEVER be overwritten until ResetTrippedForKey.
            var corruptPath = Path.Combine(temp, "corrupt", TaskbarXamlGuardRules.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(corruptPath)!);
            const string corruptPayload = "{not valid json!!!";
            File.WriteAllText(corruptPath, corruptPayload);
            var corruptStore = new TaskbarXamlGuardStore(corruptPath);

            Check(!corruptStore.TryLoad(out _, out var corruptStatus)
                && corruptStatus == TaskbarXamlGuardLoadStatus.Corrupt,
                "损坏的 taskbar-xaml-guard.json 必须 TryLoad == false 且状态为 Corrupt");
            Check(!corruptStore.TryReconcileStartup(9200, (_, _) => true, t0, out _, fpKey),
                "损坏文件时 TryReconcileStartup 必须 fail-closed 返回 false");

            var corruptAttempt = new TaskbarXamlPendingAttempt(fpKey, 6200, 710_000, 9200, t0);
            Check(!corruptStore.TryRecordPreInjectionAttempt(corruptAttempt, out var corruptBlocked)
                && corruptBlocked.BlockReason == TaskbarXamlGuardBlockReason.PersistenceFailed,
                "损坏文件时 TryRecordPreInjectionAttempt 必须返回 PersistenceFailed");
            Check(!corruptStore.Trip(fpKey, "FailFast", t0 + 1000),
                "损坏文件时 Trip 必须 fail-closed 返回 false，不得覆写原文件");
            Check(!corruptStore.ConfirmStability(corruptAttempt),
                "损坏文件时 ConfirmStability 必须返回 false");
            Check(!corruptStore.CancelPendingOnCleanStop(corruptAttempt, true, t0 + 2000, out var corruptTripped)
                && !corruptTripped,
                "损坏文件时 CancelPendingOnCleanStop 必须返回 false");
            Check(!corruptStore.TrySave(new TaskbarXamlGuardState()),
                "损坏文件时 TrySave 必须返回 false，不得静默覆盖");
            Check(File.ReadAllText(corruptPath) == corruptPayload,
                "fail-closed 期间不得修改损坏文件内容");

            // Manual ResetTrippedForKey moves corrupt file aside to .corrupt and creates a fresh clean state.
            Check(corruptStore.ResetTrippedForKey(fpKey),
                "用户手动重试时 ResetTrippedForKey 应恢复损坏文件");
            Check(File.Exists(corruptPath + ".corrupt") && File.ReadAllText(corruptPath + ".corrupt") == corruptPayload,
                "损坏文件应备份至 taskbar-xaml-guard.json.corrupt 且内容完整保留");
            Check(corruptStore.TryLoad(out var recoveredState, out var recoveredStatus)
                && recoveredStatus == TaskbarXamlGuardLoadStatus.Valid
                && recoveredState.TrippedFingerprintKey is null
                && recoveredState.PendingAttempt is null,
                "恢复后主文件应为全新有效状态");
            Check(corruptStore.TryRecordPreInjectionAttempt(corruptAttempt, out var allowedAfterRecover)
                && allowedAfterRecover.Allowed,
                "恢复损坏文件后应允许重新记录注入尝试");

            // (2) Future schema (SchemaVersion = 99) must fail closed on EVERY operation INCLUDING ResetTrippedForKey and TrySave.
            var futurePath = Path.Combine(temp, "future", TaskbarXamlGuardRules.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(futurePath)!);
            const string futurePayload = """{"SchemaVersion":99,"TrippedFingerprintKey":"future-key","AttemptedExplorers":{"format":"v99"}}""";
            File.WriteAllText(futurePath, futurePayload);
            var futureStore = new TaskbarXamlGuardStore(futurePath);

            Check(!futureStore.TryLoad(out _, out var futureStatus)
                && futureStatus == TaskbarXamlGuardLoadStatus.FutureSchema,
                "SchemaVersion=99 文件必须 TryLoad == false 且状态为 FutureSchema");
            Check(!futureStore.TryReconcileStartup(9300, (_, _) => true, t0, out _, fpKey),
                "FutureSchema 文件时 TryReconcileStartup 必须返回 false");

            var futureAttempt = new TaskbarXamlPendingAttempt(fpKey, 6300, 720_000, 9300, t0);
            Check(!futureStore.TryRecordPreInjectionAttempt(futureAttempt, out var futureBlocked)
                && futureBlocked.BlockReason == TaskbarXamlGuardBlockReason.PersistenceFailed,
                "FutureSchema 文件时 TryRecordPreInjectionAttempt 必须返回 PersistenceFailed");
            Check(!futureStore.Trip(fpKey, "FailFast", t0 + 1000),
                "FutureSchema 文件时 Trip 必须返回 false");
            Check(!futureStore.ConfirmStability(futureAttempt),
                "FutureSchema 文件时 ConfirmStability 必须返回 false");
            Check(!futureStore.CancelPendingOnCleanStop(futureAttempt, true, t0 + 2000, out var futureTripped)
                && !futureTripped,
                "FutureSchema 文件时 CancelPendingOnCleanStop 必须返回 false");
            Check(!futureStore.TrySave(new TaskbarXamlGuardState()),
                "FutureSchema 文件时 TrySave 必须拒绝覆盖并返回 false");
            Check(!futureStore.ResetTrippedForKey(fpKey),
                "FutureSchema 文件时 ResetTrippedForKey 必须拒绝覆盖并返回 false");
            Check(File.ReadAllText(futurePath) == futurePayload && !File.Exists(futurePath + ".corrupt"),
                "FutureSchema 文件在所有操作后必须原封不动保留且不得被重命名为 .corrupt");
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private static void TestXamlGuardTransientNullStartTimeDoesNotFalseTrip()
    {
        var key = SampleFingerprint().ToKey();
        var t0 = new DateTime(2026, 12, 7, 13, 0, 0, DateTimeKind.Utc).Ticks;
        var attempt = new TaskbarXamlPendingAttempt(key, ExplorerPid: 7001, ExplorerStartUtcTicks: 88_000, HostPid: 9400, StartedAtUtcTicks: t0);

        // Live Explorer owning Shell_TrayWnd with transient null start-time read MUST stay alive / Pending (no false trip).
        Check(TaskbarXamlGuardRules.IsSameExplorerAlive(
                expectedExplorerPid: 7001,
                expectedStartUtcTicks: 88_000,
                isProcessRunning: true,
                currentTaskbarExplorerPid: 7001,
                actualStartUtcTicks: null),
            "同 PID 存活且仍持有任务栏时，瞬时 null 启动时间应判为存活而非退出");
        Check(TaskbarXamlGuardRules.EvaluateLiveStability(
                attempt,
                currentExplorerPid: 7001,
                currentExplorerStartUtcTicks: null,
                recordedExplorerStillRunning: true,
                sessionActive: true,
                nowUtcTicks: t0 + TimeSpan.FromSeconds(5).Ticks)
            == TaskbarXamlStabilityOutcome.Pending,
            "稳定窗口内瞬时 null 启动时间不得误判 ExplorerExited");
        Check(TaskbarXamlGuardRules.EvaluateLiveStability(
                attempt,
                currentExplorerPid: 7001,
                currentExplorerStartUtcTicks: null,
                recordedExplorerStillRunning: true,
                sessionActive: true,
                nowUtcTicks: t0 + TimeSpan.FromSeconds(16).Ticks)
            == TaskbarXamlStabilityOutcome.Pending,
            "超过 15 秒但启动时间瞬时为 null 时应继续等待确认而不误判退出");
        Check(TaskbarXamlGuardRules.EvaluateLiveStability(
                attempt,
                currentExplorerPid: 7001,
                currentExplorerStartUtcTicks: 88_000,
                recordedExplorerStillRunning: true,
                sessionActive: true,
                nowUtcTicks: t0 + TimeSpan.FromSeconds(17).Ticks)
            == TaskbarXamlStabilityOutcome.ConfirmedStable,
            "启动时间恢复读取且匹配后应正常确认稳定");

        // Real exit / PID change / start-time mismatch MUST still be detected as exited.
        Check(!TaskbarXamlGuardRules.IsSameExplorerAlive(7001, 88_000, isProcessRunning: false, currentTaskbarExplorerPid: 7001, actualStartUtcTicks: null),
            "进程已退出时即使启动时间为 null 也必须判为退出");
        Check(!TaskbarXamlGuardRules.IsSameExplorerAlive(7001, 88_000, isProcessRunning: true, currentTaskbarExplorerPid: 7002, actualStartUtcTicks: null),
            "任务栏归属 PID 已变化时必须判为退出");
        Check(!TaskbarXamlGuardRules.IsSameExplorerAlive(7001, 88_000, isProcessRunning: true, currentTaskbarExplorerPid: 7001, actualStartUtcTicks: 99_000),
            "同 PID 但启动时间变化（PID 复用）必须判为退出");
        Check(TaskbarXamlGuardRules.EvaluateLiveStability(
                attempt,
                currentExplorerPid: 7002,
                currentExplorerStartUtcTicks: null,
                recordedExplorerStillRunning: true,
                sessionActive: true,
                nowUtcTicks: t0 + TimeSpan.FromSeconds(5).Ticks)
            == TaskbarXamlStabilityOutcome.ExplorerExited,
            "currentExplorerPid 变化时即使启动时间为 null 也必须判为 ExplorerExited");
    }

    private static void TestXamlGuardNotExportedInTheme()
    {
        var state = LocalStateStore.CreateDefault();
        state.Taskbar.Mode = TaskbarMode.Transparent;
        var package = ThemeRules.Export(state, "guard-test", new ThemeArea(0, 0, 1920, 1040), new Version(0, 2, 0));
        using var stream = new MemoryStream();
        ThemeArchive.Write(stream, package);
        var bytes = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        Check(!bytes.Contains("taskbar-xaml-guard", StringComparison.OrdinalIgnoreCase)
            && !bytes.Contains("TrippedFingerprintKey", StringComparison.OrdinalIgnoreCase)
            && !bytes.Contains("AttemptedExplorers", StringComparison.OrdinalIgnoreCase),
            "运行缓存熔断状态不得进入主题导出包");
    }

    private static TaskbarXamlFingerprint SampleFingerprint() => new(
        WindowsBuild: 26100,
        WindowsUpdateRevision: 3912,
        ExplorerFileVersion: "10.0.26100.3912",
        TaskbarModuleVersion: "10.0.10011.16384",
        DllSha256: "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");

    private static void TestStoredAutoHideCleanupMarker()
    {
        var temp = CreateTempDir("autohide-marker");
        try
        {
            var marker = Path.Combine(temp, TaskbarStoredAutoHideCleanup.MarkerFileName);
            var taskbar = true;
            var liveOn = false;
            var stored = true;
            var writable = false;
            var clears = 0;
            var probe = new StoredAutoHideProbe(
                () => taskbar,
                () => liveOn,
                () => stored,
                () =>
                {
                    clears++;
                    if (writable)
                    {
                        stored = false;
                    }
                    return writable;
                });

            Check(TaskbarStoredAutoHideCleanup.TryRunPending(marker, probe) && clears == 0,
                "没有标记时不应动注册表");

            TaskbarStoredAutoHideCleanup.MarkPending(marker);
            Check(File.Exists(marker), "清不掉存储位时应留下待清理标记");

            Check(!TaskbarStoredAutoHideCleanup.TryRunPending(marker, probe) && File.Exists(marker) && clears == 1,
                "注册表仍写不进时应保留标记，下次再试");

            taskbar = false;
            Check(!TaskbarStoredAutoHideCleanup.TryRunPending(marker, probe) && clears == 1,
                "找不到任务栏时无法判断用户设置，应等待而不清除");
            taskbar = true;

            writable = true;
            Check(TaskbarStoredAutoHideCleanup.TryRunPending(marker, probe) && !stored && !File.Exists(marker),
                "可写入后应清除存储位并删除标记");

            // The user turned auto-hide on again themselves: their choice is kept.
            TaskbarStoredAutoHideCleanup.MarkPending(marker);
            stored = true;
            liveOn = true;
            var clearsBefore = clears;
            Check(TaskbarStoredAutoHideCleanup.TryRunPending(marker, probe) && stored && clears == clearsBefore
                && !File.Exists(marker),
                "用户自己重新开启自动隐藏时应删除标记且不改存储位");
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private static void TestXamlGuardStartupLazyFingerprintPolicyAndPendingTrip()
    {
        var temp = CreateTempDir("xaml-guard-lazy-fp");
        try
        {
            var fpKey = SampleFingerprint().ToKey();
            var t0 = new DateTime(2026, 12, 9, 9, 0, 0, DateTimeKind.Utc).Ticks;

            // (1) No residual PendingAttempt + SystemDefault -> skip fingerprint computation.
            var cleanState = new TaskbarXamlGuardState();
            Check(!TaskbarXamlGuardRules.ShouldComputeFingerprintOnStartup(TaskbarMode.SystemDefault, cleanState),
                "无残留 PendingAttempt 且为 SystemDefault 时不应计算指纹");
            Check(TaskbarXamlGuardRules.ShouldComputeFingerprintOnStartup(TaskbarMode.Transparent, cleanState),
                "请求 Transparent 时必须计算指纹");
            Check(TaskbarXamlGuardRules.ShouldComputeFingerprintOnStartup(TaskbarMode.Blur, cleanState),
                "XAML 模糊启动时应计算指纹并执行安全保护");

            // (2) Residual PendingAttempt on disk + SystemDefault -> MUST compute fingerprint and trip.
            var guardPath = TaskbarXamlGuardStore.PathForDataDirectory(temp);
            var store = new TaskbarXamlGuardStore(guardPath);
            var pending = new TaskbarXamlPendingAttempt(fpKey, ExplorerPid: 6200, ExplorerStartUtcTicks: 810_000, HostPid: 9101, StartedAtUtcTicks: t0);
            Check(store.TryRecordPreInjectionAttempt(pending, out _), "应能写入待确认尝试记录");

            var reloadedStore = new TaskbarXamlGuardStore(guardPath);
            Check(reloadedStore.TryLoad(out var loaded) && loaded.PendingAttempt is not null,
                "重启加载应读出残留 PendingAttempt");
            Check(TaskbarXamlGuardRules.ShouldComputeFingerprintOnStartup(TaskbarMode.SystemDefault, loaded),
                "存在残留 PendingAttempt 时即使为 SystemDefault 也必须计算指纹并核对");

            var fingerprintComputations = 0;
            string? key = null;
            if (TaskbarXamlGuardRules.ShouldComputeFingerprintOnStartup(TaskbarMode.SystemDefault, loaded))
            {
                fingerprintComputations++;
                key = fpKey;
                Check(reloadedStore.TryReconcileStartup(
                        currentHostPid: 9202,
                        (_, _) => false,
                        t0 + 2_000,
                        out var reconciled,
                        key),
                    "残留 PendingAttempt 启动核对应成功");
                Check(reconciled.PendingAttempt is null && TaskbarXamlGuardRules.IsTrippedForKey(reconciled, fpKey),
                    "残留 PendingAttempt 经启动核对后必须立即熔断该指纹键并清空 PendingAttempt");
            }
            Check(fingerprintComputations == 1 && key == fpKey, "残留 PendingAttempt 分支必须实际计算指纹");
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private static string CreateTempDir(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"BingLan-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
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
