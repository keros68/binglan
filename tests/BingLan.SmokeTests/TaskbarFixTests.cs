using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Taskbar;
using BingLan.Core.Themes;

namespace BingLan.SmokeTests;

internal static class TaskbarFixTests
{
    internal static void Run()
    {
        TestStuckRectsClearAutoHideBit();
        TestXamlGuardPreInjectionAndStabilityWindow();
        TestXamlGuardStartupReconcilesHostAndExplorerCrashes();
        TestXamlGuardCompositeKeyPersistenceAutoClearAndManualReset();
        TestXamlGuardPerExplorerPidSingleAttemptCap();
        TestXamlKnownBadBlocklistAndNonBlocklistedWin11Builds();
        TestXamlFailFastFaultInjectionZeroCrashLoopStateMachine();
        TestXamlGuardUnreadableExistingFileFailsClosedWithoutOverwrite();
        TestXamlGuardCorruptAndFutureSchemaFailClosedAndRecovery();
        TestXamlGuardTransientNullStartTimeDoesNotFalseTrip();
        TestXamlGuardNotExportedInTheme();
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
                && blocked.UserMessage.Contains("安全连接上限", StringComparison.Ordinal),
                "同一 Explorer PID 第二次尝试必须被拦截并给出安全连接上限提示");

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

    private static void TestXamlKnownBadBlocklistAndNonBlocklistedWin11Builds()
    {
        var ready = new TaskbarEnvironment(26100, false, false, true, null, WindowsUpdateRevision: 3912);

        // All standard Win11 builds (22000/22621/22631/26100/26200/26300) are allowed when not blocklisted/tripped/exhausted.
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
        Check(badUbr is { IsSupported: true, SubstituteMode: TaskbarMode.Blur } && badUbr.Reason.Length > 0,
            "命中黑名单的 Build+UBR 应回退到 Blur");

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
        Check(badWholeBuild is { IsSupported: true, SubstituteMode: TaskbarMode.Blur },
            "命中整 Build 黑名单时任意 UBR 均应回退到 Blur");

        // Tripped & PID-exhausted flags in TaskbarEnvironment also cleanly substitute Blur on Win11.
        var tripped = TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { IsXamlKeyTripped = true });
        Check(tripped is { IsSupported: true, SubstituteMode: TaskbarMode.Blur }
            && tripped.Reason == TaskbarXamlGuardRules.TrippedUserMessage,
            "IsXamlKeyTripped=true 应回退到 Blur 并提示可重试透明");

        var pidExhausted = TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { IsExplorerPidExhausted = true });
        Check(pidExhausted is { IsSupported: true, SubstituteMode: TaskbarMode.Blur }
            && pidExhausted.Reason == TaskbarXamlGuardRules.ExplorerPidExhaustedUserMessage,
            "IsExplorerPidExhausted=true 应回退到 Blur 并提示安全连接上限");

        // Non-transparent modes are unaffected by blocklist / tripped / pid-exhausted.
        Check(TaskbarCompatibility.Assess(TaskbarMode.SmartHide, ready with { IsXamlKeyTripped = true, IsExplorerPidExhausted = true }, blocklist)
            is { IsSupported: true, SubstituteMode: null },
            "SmartHide 不受 XAML 熔断或黑名单影响");
        Check(TaskbarCompatibility.Assess(TaskbarMode.Blur, ready with { IsXamlKeyTripped = true, IsExplorerPidExhausted = true }, blocklist)
            is { IsSupported: true, SubstituteMode: null },
            "Blur 模式不受 XAML 熔断或黑名单影响");
    }

    private static void TestXamlFailFastFaultInjectionZeroCrashLoopStateMachine()
    {
        var temp = CreateTempDir("xaml-guard-failfast");
        try
        {
            var guardPath = TaskbarXamlGuardStore.PathForDataDirectory(temp);
            var env = new TaskbarEnvironment(26100, false, false, true, null, WindowsUpdateRevision: 3912);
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
                if (decision.SubstituteMode == TaskbarMode.Blur)
                {
                    return TaskbarMode.Blur;
                }

                var pending = new TaskbarXamlPendingAttempt(key, explorerPid, explorerStartTicks, hostPid, nowTicks);
                if (!store.TryRecordPreInjectionAttempt(pending, out _))
                {
                    return TaskbarMode.Blur;
                }

                initCalls++;
                var ok = nativeConnect();
                if (!ok)
                {
                    store.Trip(key, "ExplorerFailFast", nowTicks);
                    return TaskbarMode.Blur;
                }

                return TaskbarMode.Transparent;
            }

            // Attempt 1: Native connect triggers immediate Explorer fail-fast death -> count == 1, falls back to Blur.
            var store1 = new TaskbarXamlGuardStore(guardPath);
            var mode1 = SimulateApplyTransparent(store1, 5001, 500_000, hostPid: 9001, t0, () =>
            {
                // Pre-injection record MUST already exist on disk before native call runs.
                var onDisk = new TaskbarXamlGuardStore(guardPath).Load();
                Check(onDisk.PendingAttempt is { ExplorerPid: 5001, ExplorerStartUtcTicks: 500_000 },
                    "故障注入点触发时 PendingAttempt 必须已在磁盘上");
                return false;
            });
            Check(initCalls == 1 && mode1 == TaskbarMode.Blur,
                "故障注入首次失败后调用次数应为 1 且立即回退 Blur");

            // Attempt 2: Retry Apply(Transparent) on same Explorer / new Explorer PID -> 0 additional calls.
            var mode2 = SimulateApplyTransparent(store1, 5002, 501_000, hostPid: 9001, t0 + 1000, () => true);
            Check(initCalls == 1 && mode2 == TaskbarMode.Blur,
                "Explorer 重启后仍必须保持 Blur 且 0 次额外注入（不形成崩溃循环）");

            // Attempt 3: Brand new process / store instance reading taskbar-xaml-guard.json -> 0 additional calls.
            var store2 = new TaskbarXamlGuardStore(guardPath);
            var mode3 = SimulateApplyTransparent(store2, 5003, 502_000, hostPid: 9002, t0 + 2000, () => true);
            Check(initCalls == 1 && mode3 == TaskbarMode.Blur,
                "重新启动后读取持久化熔断记录仍必须 0 次额外注入并回退 Blur");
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
