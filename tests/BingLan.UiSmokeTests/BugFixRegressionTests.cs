using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using BingLan.App;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.App.Windows;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.TopBar;

/// <summary>
/// Regression tests for PR-2 fixes: background WinEvent pump & non-Explorer event burst
/// filtering, LauncherPanelWindow GC collection after close, bad-directory watcher resilience,
/// mixed-DPI + negative-coordinate placement, WidgetCoordinator.Dispose cleanup, and
/// UiDiagnostics untracked description text.
/// </summary>
internal static class BugFixRegressionTests
{
    internal static void Run(Action<Window> show, Action pump, Action<Func<bool>, string> pumpUntil)
    {
        TestBackgroundWinEventPumpLifecycle();
        TestDesktopSurfaceWatcherNormalModeHasNoGlobalShowHookAndFiltersStorms(show, pump);
        TestTaskbarAdapterFiltersChildWinEvents(show, pump);
        TestLauncherPanelWindowCollectsAfterClose(show, pump);
        TestFileMappingWatchServiceSkipsBadDirectoryAndWatchesValidOnes(pump, pumpUntil);
        TestFileMappingWatchServiceRunsDuringAttributeChanges(pumpUntil);
        TestFileMappingWatchServiceRecordsRenamesForSweep(pump, pumpUntil);
        TestFileMappingWatchServiceRejectsReplacedDirectories(pump, pumpUntil);
        TestFileMappingWatchServiceFollowsRenamedParent(pump, pumpUntil);
        TestSaveBeforeHandoff();
        TestMixedDpiAndNegativeOffsetPlacementRules();
        TestBoxMarqueePhysicalPlacement(pump, pumpUntil);
        TestWidgetCoordinatorDisposeStopsTimerAndDisposesServices(pump, pumpUntil);
        TestUiDiagnosticsUntrackedDescription();
        TestUiDiagnosticsActiveSpanDescription();
        TestTsfInputProcessorSessionReuse();
        TestUiDiagnosticsKeepsSystemEventsHealthy(pump, pumpUntil);
        TestInteractiveQaCleanDesktopIsolation(pump);
        TestTaskbarAdapterDisposeSerializesInFlightAutoHideWrite(pump, pumpUntil);
        TestTaskbarAdapterReconcileSerializesWithSystemDefaultSwitch(pump, pumpUntil);
        TestTaskbarAdapterCompetitorTakeoverKeepsCheckpointUntilRollbackSucceeds(pump, pumpUntil);
        TestTaskbarAdapterSmartHideTakeoverViaKeepAlive(pump, pumpUntil);
        TestTaskbarAdapterSmartHideResume(pump, pumpUntil);
        TestTaskbarAdapterSmartHideCompetitorRestoresAutoHide(pump, pumpUntil);
        RunTaskbarXamlTests(pump, pumpUntil);
        TestBackgroundWinEventPumpRetiringThreadDoesNotConsumeNewThreadQueue();
    }

    internal static void RunTaskbarXamlTests(Action pump, Action<Func<bool>, string> pumpUntil)
    {
        TestTaskbarAdapterXamlBlurSwitchAndExplorerReconnect(pump, pumpUntil);
        TestTaskbarAdapterXamlFailFastZeroCrashLoop(pump, pumpUntil);
        TestTaskbarAdapterXamlCleanCancelDuringConnectDoesNotFalseTrip(pump, pumpUntil);
        TestTaskbarAdapterXamlExplorerExitWithinStabilityWindowTripsWithoutReconnect(pump, pumpUntil);
        TestTaskbarAdapterXamlGuardFailClosedRetryAndNullStartTime(pump, pumpUntil);
        TestTaskbarAdapterSystemDefaultLazyFingerprintAndPendingReconcile(pump, pumpUntil);
    }

    internal static void TestDesktopVisibilityTimeoutKeepsShellSerialized()
    {
        using var firstStarted = new ManualResetEventSlim();
        using var finishFirst = new ManualResetEventSlim();
        var activeRead = CleanDesktopAdapter.ReadVisibilityWithTimeoutAsync(() =>
        {
            firstStarted.Set();
            finishFirst.Wait();
            return DesktopIconsVisibility.Hidden;
        }, TimeSpan.FromMilliseconds(500));
        var nextReadRan = 0;
        try
        {
            Check(firstStarted.Wait(TimeSpan.FromSeconds(3)), "测试应先让第一个 Shell 查询进入执行");
            Check(activeRead.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult() == DesktopIconsVisibility.Unknown,
                "执行中的 Shell 查询超时后，应向调用方返回未知状态");
            var queued = CleanDesktopAdapter.ReadVisibilityWithTimeoutAsync(() =>
            {
                Interlocked.Increment(ref nextReadRan);
                return DesktopIconsVisibility.Visible;
            }, TimeSpan.FromMilliseconds(100));
            Check(queued.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult() == DesktopIconsVisibility.Unknown,
                "Shell 正忙时，排队的查询也应限时返回");
        }
        finally
        {
            finishFirst.Set();
        }

        var recovered = CleanDesktopAdapter.ReadVisibilityWithTimeoutAsync(
            static () => DesktopIconsVisibility.Visible, TimeSpan.FromSeconds(3));
        Check(recovered.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult() == DesktopIconsVisibility.Visible
            && Volatile.Read(ref nextReadRan) == 0,
            "Shell 恢复后应允许新查询，已经超时的排队查询不得执行");
    }

    private static void TestBackgroundWinEventPumpLifecycle()
    {
        using var pump = new BackgroundWinEventPump();
        Check(!pump.IsRunning && pump.ActiveHookCount == 0, "零订阅时后台 WinEvent 泵不应启动线程");

        var sub = pump.Subscribe(
            DockNativeMethods.EventSystemForeground,
            DockNativeMethods.EventSystemForeground,
            static m => m.ChildId == 0,
            static _ => { });
        try
        {
            Check(sub.IsActive, "有效订阅应成功安装钩子");
            Check(pump.IsRunning && pump.ActiveHookCount == 1, "存在订阅时后台泵线程应运行且计数为 1");
        }
        finally
        {
            sub.Dispose();
        }

        Check(!pump.IsRunning && pump.ActiveHookCount == 0, "最后一个订阅释放后后台泵应自动退出线程");

        // Verify the pump restarts cleanly on a subsequent subscription.
        using var sub2 = pump.Subscribe(
            DockNativeMethods.EventSystemForeground,
            DockNativeMethods.EventSystemForeground,
            static m => m.ChildId == 0,
            static _ => { });
        Check(sub2.IsActive && pump.IsRunning && pump.ActiveHookCount == 1, "再次订阅应能重新拉起后台泵");
    }

    private static void TestDesktopSurfaceWatcherNormalModeHasNoGlobalShowHookAndFiltersStorms(
        Action<Window> show,
        Action pump)
    {
        using var bgPump = new BackgroundWinEventPump();
        var watcher = new DesktopSurfaceWatcher((_, _) => { }, bgPump);
        var host = new Window
        {
            Width = 240,
            Height = 160,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        show(host);
        var hwnd = new WindowInteropHelper(host).Handle;
        using var child = new HwndSource(new HwndSourceParameters("冰蓝PR2测试子控件", 32, 20)
        {
            ParentWindow = hwnd,
            WindowStyle = unchecked((int)(NativeMethods.WsChild | 0x10000000))
        });

        try
        {
            var desktopReorder = new WinEventMessage(
                DockNativeMethods.EventObjectReorder, DockNativeMethods.GetDesktopWindow(), -4, 0, 0, 0);
            var childReorder = new WinEventMessage(DockNativeMethods.EventObjectReorder, hwnd, -4, 0, 0, 0);
            Check(watcher.ShouldForwardReorder(desktopReorder),
                "初次检查前应接收桌面根窗口的 Z 序变化，即使外部应用未激活");
            Check(!watcher.ShouldForwardReorder(childReorder),
                "应用内部控件的排序事件不应触发桌面层检查");

            watcher.Start();
            pump();
            Check(!watcher.HasRaisedGlobalObjectHook, "常态不得安装显示桌面专用的全局窗口钩子");

            // Simulate 5,000 high-frequency Taskmgr-style child/UIA EVENT_OBJECT_SHOW notifications:
            // every single one must be dropped on the background filter before touching UI.
            var passed = 0;
            for (var i = 0; i < 5_000; i++)
            {
                var nonWindowObj = new WinEventMessage(
                    DockNativeMethods.EventObjectShow, hwnd, -4, 0, 0, (uint)i);
                var childItem = new WinEventMessage(
                    DockNativeMethods.EventObjectShow, hwnd, 0, 1, 0, (uint)i);
                var childControl = new WinEventMessage(
                    DockNativeMethods.EventObjectShow, child.Handle, 0, 0, 0, (uint)i);

                if (DesktopSurfaceWatcher.ShouldForwardRaisedObjectEvent(nonWindowObj, 0)
                    || DesktopSurfaceWatcher.ShouldForwardRaisedObjectEvent(childItem, 0)
                    || DesktopSurfaceWatcher.ShouldForwardRaisedObjectEvent(childControl, 0)
                    || DesktopSurfaceWatcher.ShouldForwardShellObjectEvent(nonWindowObj)
                    || DesktopSurfaceWatcher.ShouldForwardShellObjectEvent(childItem)
                    || DesktopSurfaceWatcher.ShouldForwardShellObjectEvent(childControl))
                {
                    passed++;
                }
            }
            Check(passed == 0, $"高频子对象/子控件 EVENT_OBJECT_SHOW 必须 100% 在后台过滤，实际放行 {passed} 次");

            // Verify Explorer PID rebinding works without leaking hooks.
            var originalPid = watcher.ShellHookProcessId;
            watcher.RefreshShellShowHook((uint)Environment.ProcessId);
            Check(watcher.ShellHookProcessId == (uint)Environment.ProcessId, "Explorer PID 变更时应能重绑进程级钩子");
            watcher.RefreshShellShowHook(originalPid);
        }
        finally
        {
            watcher.Dispose();
            host.Close();
            pump();
        }

        Check(!bgPump.IsRunning && bgPump.ActiveHookCount == 0, "DesktopSurfaceWatcher 释放后后台泵应清空钩子并退出");
    }

    private static void TestTaskbarAdapterFiltersChildWinEvents(Action<Window> show, Action pump)
    {
        var host = new Window
        {
            Width = 200,
            Height = 140,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        show(host);
        var hwnd = new WindowInteropHelper(host).Handle;
        using var child = new HwndSource(new HwndSourceParameters("冰蓝任务栏测试子控件", 20, 20)
        {
            ParentWindow = hwnd,
            WindowStyle = unchecked((int)(NativeMethods.WsChild | 0x10000000))
        });

        try
        {
            Check(!TaskbarAdapter.ShouldForwardWinEvent(
                    new WinEventMessage(TaskbarNativeMethods.EventObjectShow, hwnd, -4, 0, 0, 0)),
                "非窗口对象 EVENT_OBJECT_SHOW 应被 TaskbarAdapter 过滤");
            Check(!TaskbarAdapter.ShouldForwardWinEvent(
                    new WinEventMessage(TaskbarNativeMethods.EventObjectShow, hwnd, 0, 1, 0, 0)),
                "非零 childId 的 EVENT_OBJECT_SHOW 应被 TaskbarAdapter 过滤");
            Check(!TaskbarAdapter.ShouldForwardWinEvent(
                    new WinEventMessage(TaskbarNativeMethods.EventObjectShow, child.Handle, 0, 0, 0, 0)),
                "子窗口控件的 EVENT_OBJECT_SHOW 应被 TaskbarAdapter 过滤");
            Check(TaskbarAdapter.ShouldForwardWinEvent(
                    new WinEventMessage(TaskbarNativeMethods.EventObjectShow, hwnd, 0, 0, 0, 0)),
                "顶层窗口的 EVENT_OBJECT_SHOW 应通过 TaskbarAdapter 过滤");
        }
        finally
        {
            host.Close();
            pump();
        }
    }

    private static void TestLauncherPanelWindowCollectsAfterClose(Action<Window> show, Action pump)
    {
        var weakRef = CreateOpenAndCloseLauncherPanel(show, pump);

        // Give WPF dispatcher (including SystemIdle cleanup) and GC multiple full passes
        // to collect the closed window. Never call weakRef.TryGetTarget(out _) in the same
        // frame as GC.Collect: its address-exposed discard slot stays rooted by RyuJIT for
        // the whole method lifetime.
        for (var pass = 0; pass < 6 && IsWeakTargetAlive(weakRef); pass++)
        {
            pump();
            DrainIdle();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            DrainIdle();
        }

        Check(!IsWeakTargetAlive(weakRef),
            "LauncherPanelWindow 关闭后必须可被 GC 回收（不得因 DependencyPropertyDescriptor.AddValueChanged 或未停定时器永久泄漏）");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsWeakTargetAlive<T>(WeakReference<T> weakRef) where T : class =>
        weakRef.TryGetTarget(out _);

    private static void DrainIdle()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.SystemIdle,
            new System.Windows.Threading.DispatcherOperationCallback(state =>
            {
                ((System.Windows.Threading.DispatcherFrame)state).Continue = false;
                return null;
            }),
            frame);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<LauncherPanelWindow> CreateOpenAndCloseLauncherPanel(
        Action<Window> show,
        Action pump)
    {
        var monitor = MonitorCatalog.GetAll().FirstOrDefault()
            ?? new MonitorSnapshot(0, @"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), true, 96);
        var entry = new LauncherPanelEntry(
            new TopBarSearchCandidate(TopBarSearchItemKind.File, "演示", "demo.txt", @"C:\demo.txt"),
            "桌面");
        var snapshot = new LauncherPanelSnapshot([entry], [], false);
        var panel = new LauncherPanelWindow(
            () => Task.FromResult(snapshot),
            static (_, _, _) => { },
            static () => Array.Empty<(Guid, string)>(),
            static (_, _) => Task.FromResult(string.Empty),
            0,
            monitor);
        show(panel);
        panel.SetStatusText("已复制路径：演示");
        pump();
        panel.Close();
        pump();
        return new WeakReference<LauncherPanelWindow>(panel);
    }

    private static void TestFileMappingWatchServiceSkipsBadDirectoryAndWatchesValidOnes(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var root = Path.Combine(Path.GetTempPath(), $"BingLan-watch-resilience-{Guid.NewGuid():N}");
        var validDir = Path.Combine(root, "valid");
        var missingDir = Path.Combine(root, "does-not-exist-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(validDir);
        var seedFile = Path.Combine(validDir, "sample.txt");
        File.WriteAllText(seedFile, "ok");

        var sweepCount = 0;
        using var watcher = new FileMappingWatchService(
            () =>
            {
                Interlocked.Increment(ref sweepCount);
                return Task.CompletedTask;
            },
            static _ => Task.FromResult<IReadOnlySet<string>>(System.Collections.Frozen.FrozenSet<string>.Empty));
        try
        {
            // Place missing directory BEFORE valid directory: missing directory must NOT abort
            // watcher registration for subsequent valid directories.
            watcher.UpdateWatchedDirectories([missingDir, validDir]);
            WaitForWatchers(watcher, pumpUntil);
            pump();

            File.Delete(seedFile);
            pumpUntil(() => Volatile.Read(ref sweepCount) >= 1,
                "坏目录在前时，后续合法目录仍应建立 FileSystemWatcher 并触发删除清理回调");
        }
        finally
        {
            watcher.Dispose();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private static void TestFileMappingWatchServiceRecordsRenamesForSweep(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var root = Directory.CreateTempSubdirectory("BingLan-watch-renames-");
        var first = Path.Combine(root.FullName, "a.txt");
        var second = Path.Combine(root.FullName, "b.txt");
        var third = Path.Combine(root.FullName, "c.txt");
        File.WriteAllText(first, "");

        var renames = new List<(string OldPath, string NewPath)>();
        FileMappingWatchService? watcher = null;
        watcher = new FileMappingWatchService(
            () =>
            {
                renames.AddRange(watcher!.TakeRenames());
                return Task.CompletedTask;
            },
            static _ => Task.FromResult<IReadOnlySet<string>>(System.Collections.Frozen.FrozenSet<string>.Empty));
        try
        {
            watcher.UpdateWatchedDirectories([root.FullName]);
            WaitForWatchers(watcher, pumpUntil);
            pump();
            File.Move(first, second);
            File.Move(second, third);
            pumpUntil(() => renames.Count >= 2, "外部改名应记录下来交给失效清理处理");
            Check(renames.SequenceEqual([(first, second), (second, third)]),
                "改名记录应保持发生顺序，供映射一路跟到最后的名字");
            Check(watcher.TakeRenames().Count == 0, "取走后改名记录应清空");
            Check(OriginalFileRenameRules.ResolveExternalRenames(renames, [first], File.Exists)
                    .SequenceEqual([(first, third)]),
                "真实改名记录应把映射解析到磁盘上的新名字");
        }
        finally
        {
            watcher.Dispose();
            try { root.Delete(true); } catch (IOException) { }
        }
    }

    private static void TestSaveBeforeHandoff()
    {
        // Exercise the real coordinator gate without constructing a tray, Shell adapters or windows.
        var root = Directory.CreateTempSubdirectory("BingLan-save-handoff-");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        var coordinator = (WidgetCoordinator)RuntimeHelpers.GetUninitializedObject(typeof(WidgetCoordinator));
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        void Set(string name, object value) => typeof(WidgetCoordinator).GetField(name, flags)!.SetValue(coordinator, value);
        bool Read(string name) => (bool)typeof(WidgetCoordinator).GetField(name, flags)!.GetValue(coordinator)!;
        var start = typeof(WidgetCoordinator).GetMethod("TrySaveAndLaunch", flags)!
            .CreateDelegate<Func<Action, bool>>(coordinator);
        try
        {
            var store = new LocalStateStore(root.FullName);
            store.Save(new AppState { NoteWidgets = [new NoteWidgetState { Content = "保存前" }] });
            var state = store.Load();
            Set("_state", state);
            Set("_store", store);
            Set("_saveTimer", timer);
            Set("_windows", new List<WidgetWindowBase>());
            Set("_trayIcon", RuntimeHelpers.GetUninitializedObject(typeof(TrayIconHost)));
            state.NoteWidgets.Single().Content = "最后的编辑";
            var launches = 0;
            using (File.Open(store.StatePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Check(!start(() => launches++) && launches == 0 && timer.IsEnabled && !Read("_exitRequested"),
                    "主文件被占用时不允许交接，且必须继续处理自动保存");
                coordinator.RequestExit();
                Check(!Read("_isExiting") && !Read("_exitRequested"), "外部请求也必须保留编辑现场");
            }
            try
            {
                start(() => throw new IOException("launch failed"));
                throw new InvalidOperationException("启动失败必须通知调用方");
            }
            catch (IOException) { }
            Check(!Read("_exitRequested") && timer.IsEnabled, "启动失败必须恢复自动保存并允许重试");
            state.NoteWidgets.Single().Content = "重试前的编辑";
            var deferred = store.SaveDeferred(state);
            state.NoteWidgets.Single().Content = "等待后台保存时的更新";
            Check(start(() =>
            {
                Check(deferred.IsCompletedSuccessfully && deferred.Result is null, "交接前必须等待后台写入");
                Check(new LocalStateStore(root.FullName).Load().NoteWidgets.Single().Content == "等待后台保存时的更新",
                    "必须先保存最后一次编辑再启动安装器");
                Check(!start(() => launches++), "交接期间不应重复触发");
                launches++;
            }) && launches == 1 && !timer.IsEnabled, "解锁后应能重试且只启动一次");

            Set("_exitRequested", false);
            var fallback = new LocalStateStore(Path.Combine(root.FullName, "fallback"));
            fallback.Save(new AppState { NoteWidgets = [new NoteWidgetState { Content = "原始备份" }] });
            var automatic = fallback.StatePath + ".bak";
            File.Move(fallback.StatePath, automatic, overwrite: true);
            var original = File.ReadAllBytes(automatic);
            using (File.Open(automatic, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var recovered = fallback.Load();
                recovered.NoteWidgets.Add(new NoteWidgetState { Content = "回退会话中的编辑" });
                Set("_state", recovered);
                Set("_store", fallback);
                Check(fallback.RequiresReloadBeforeSaving && !start(() => launches++),
                    "唯一自动备份不可读时仍应阻止普通更新");
                var restore = typeof(WidgetCoordinator).GetMethod("TryLaunchBeforeExit", flags)!
                    .CreateDelegate<Func<Action, bool, bool>>(coordinator);
                string? confirmation = null;
                Check(restore(() => confirmation = fallback.ScheduleRestore(store.StatePath, recovered), true)
                    && !File.Exists(fallback.StatePath), "确认恢复可以独立备份当前会话，不能先覆盖主文件");
                var sessionCopy = new LocalStateStore(Path.Combine(root.FullName, "verify"));
                Directory.CreateDirectory(sessionCopy.DataDirectory);
                File.Copy(fallback.ListBackups().Single(), sessionCopy.StatePath);
                Check(sessionCopy.Load().NoteWidgets.Last().Content == "回退会话中的编辑"
                    && new LocalStateStore(fallback.DataDirectory).Load(confirmation).NoteWidgets.Single().Content
                        == "等待后台保存时的更新", "恢复应保护未保存的会话并加载指定备份");
            }
            Check(original.AsSpan().SequenceEqual(File.ReadAllBytes(automatic)), "恢复不能修改被占用的自动备份");
        }
        finally
        {
            timer.Stop();
            root.Delete(true);
        }
    }

    private static void WaitForWatchers(FileMappingWatchService watcher, Action<Func<bool>, string> pumpUntil)
    {
        var ready = watcher.WaitForWatchersAsync();
        pumpUntil(() => ready.IsCompleted, "后台目录身份读取和监听注册应完成");
        ready.GetAwaiter().GetResult();
    }

    private static void TestFileMappingWatchServiceRejectsReplacedDirectories(
        Action pump, Action<Func<bool>, string> pumpUntil)
    {
        var root = Directory.CreateTempSubdirectory("BingLan-watch-replaced-");
        var directory = Path.Combine(root.FullName, "A");
        var moved = Path.Combine(root.FullName, "B");
        Directory.CreateDirectory(directory);
        var oldPath = Path.Combine(directory, "x.txt");
        var targetPath = Path.Combine(directory, "y.txt");
        using var watcher = new FileMappingWatchService(static () => Task.CompletedTask,
            static _ => Task.FromResult<IReadOnlySet<string>>(System.Collections.Frozen.FrozenSet<string>.Empty));
        try
        {
            for (var round = 0; round < 20; round++)
            {
                File.WriteAllText(oldPath, "original");
                watcher.UpdateWatchedDirectories([directory]);
                WaitForWatchers(watcher, pumpUntil);
                var handles = (Dictionary<string, FileSystemWatcher>)typeof(FileMappingWatchService)
                    .GetField("_watchers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(watcher)!;
                var previous = handles[directory];
                var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                previous.Renamed += (_, _) => observed.TrySetResult();
                Directory.Move(directory, moved);
                Directory.CreateDirectory(directory);
                File.WriteAllText(targetPath, "unrelated");
                File.Move(Path.Combine(moved, "x.txt"), Path.Combine(moved, "y.txt"));
                Check(observed.Task.Wait(TimeSpan.FromSeconds(3)), "旧目录中的真实改名事件应已送达");
                if (round % 2 == 0) watcher.UpdateWatchedDirectories([directory]);
                var refreshed = watcher.RefreshWatchersAsync();
                pumpUntil(() => refreshed.IsCompleted, "目录被替换后应完成身份核对和监听重建");
                refreshed.GetAwaiter().GetResult();
                Check(watcher.TakeRenames().Count == 0 && watcher.IsUncertainMappingPath(oldPath),
                    "旧目录的改名不得修改新目录映射，缺失的旧映射须留待核对");
                Check(!ReferenceEquals(previous, handles[directory]), "相同路径更换目录对象后应重建监听");
                if (round == 0)
                {
                    var coordinator = (WidgetCoordinator)RuntimeHelpers.GetUninitializedObject(typeof(WidgetCoordinator));
                    var box = new FileBoxState { Items = [new FileMappingState { Path = oldPath }] };
                    SetField("_mappingWatcher", watcher);
                    var otherPath = Path.Combine(root.FullName, "unaffected.txt");
                    var other = new FileBoxState { Items = [new FileMappingState { Id = box.Items[0].Id, Path = otherPath }] };
                    SetField("_state", new AppState { FileBoxes = [box, other] });
                    SetField("_uncertainFileMappings", new Dictionary<string, Dictionary<object, DirectoryIdentity>>(StringComparer.OrdinalIgnoreCase));
                    var update = typeof(WidgetCoordinator).GetMethod("UpdateUncertainFileMappings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var uncertain = typeof(WidgetCoordinator).GetMethod("IsUncertainFileMappingPath", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    update.Invoke(coordinator, null);
                    Check((bool)uncertain.Invoke(coordinator, [oldPath])!
                        && !(bool)uncertain.Invoke(coordinator, [otherPath])!,
                        "不同收纳盒中相同编号的文件映射应按路径分别核对");
                    var verified = coordinator.VerifyDirectoryRenamesAsync([(oldPath, targetPath)]);
                    pumpUntil(() => verified.IsCompleted, "目录替换后的候选改写应完成身份核对");
                    Check(verified.GetAwaiter().GetResult().Count == 0,
                        "同名重建目录不能借用旧目录身份允许改写");
                    box.Items = [new FileMappingState { Path = oldPath }];
                    update.Invoke(coordinator, null);
                    Check(!(bool)uncertain.Invoke(coordinator, [oldPath])!, "用户移除并重新添加映射后应恢复自动跟随");
                    void SetField(string name, object value) => typeof(WidgetCoordinator)
                        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(coordinator, value);
                }
                typeof(FileMappingWatchService).GetMethod("RecordRename", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(watcher, [directory, previous, oldPath, targetPath]);
                pump();
                Check(watcher.TakeRenames().Count == 0, "重建后排队的旧实例事件应被拒绝");
                var fresh = Path.Combine(directory, "fresh.txt");
                var renamed = Path.Combine(directory, "renamed.txt");
                File.WriteAllText(fresh, "fresh");
                File.Move(fresh, renamed);
                var renames = new List<(string OldPath, string NewPath)>();
                pumpUntil(() => { renames.AddRange(watcher.TakeRenames()); return renames.Count > 0; },
                    "新目录注册后应继续收到真实改名");
                Check(renames.SequenceEqual([(fresh, renamed)]), "新目录改名只应出现一次");
                Check(File.ReadAllText(targetPath) == "unrelated"
                    && File.ReadAllText(Path.Combine(moved, "y.txt")) == "original", "监听校验不得改动原件");
                watcher.UpdateWatchedDirectories([]);
                Check(!watcher.IsUncertainMappingPath(oldPath), "关闭监听后应清理运行期目录状态");
                Directory.Delete(moved, true);
                foreach (var path in Directory.GetFiles(directory)) File.Delete(path);
            }
            // No file notification in the moved folder. A normal refresh must still rebind.
            watcher.UpdateWatchedDirectories([directory]);
            WaitForWatchers(watcher, pumpUntil);
            Directory.Move(directory, moved);
            var missing = watcher.RefreshWatchersAsync();
            pumpUntil(() => missing.IsCompleted, "暂时缺失目录时应完成核对");
            missing.GetAwaiter().GetResult();
            Check(watcher.IsUncertainMappingPath(oldPath), "目录暂不可读取时不能清理映射");
            Directory.CreateDirectory(directory);
            var restored = watcher.RefreshWatchersAsync();
            pumpUntil(() => restored.IsCompleted, "目录重新出现后应重建监听");
            restored.GetAwaiter().GetResult();
            File.WriteAllText(oldPath, "fresh");
            File.Move(oldPath, targetPath);
            var latest = new List<(string OldPath, string NewPath)>();
            pumpUntil(() => { latest.AddRange(watcher.TakeRenames()); return latest.Count != 0; },
                "未收到旧目录事件也应恢复监听");
            Check(latest.SequenceEqual([(oldPath, targetPath)]), "恢复后应只跟随新目录真实改名");
        }
        finally
        {
            watcher.Dispose();
            root.Delete(true);
        }
    }

    private static void TestFileMappingWatchServiceFollowsRenamedParent(
        Action pump, Action<Func<bool>, string> pumpUntil)
    {
        CheckParentRename(false, pump, pumpUntil);
        CheckParentRename(true, pump, pumpUntil);
    }

    private static void CheckParentRename(bool mapParent, Action pump, Action<Func<bool>, string> pumpUntil)
    {
        var root = Directory.CreateTempSubdirectory("BingLan-watch-parent-");
        var before = Path.Combine(root.FullName, "before");
        var after = Path.Combine(root.FullName, "after");
        Directory.CreateDirectory(before);
        var oldPath = Path.Combine(before, "note.txt");
        var newPath = Path.Combine(after, "note.txt");
        File.WriteAllText(oldPath, "original");
        using var watcher = new FileMappingWatchService(static () => Task.CompletedTask,
            static _ => Task.FromResult<IReadOnlySet<string>>(System.Collections.Frozen.FrozenSet<string>.Empty));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        var coordinator = (WidgetCoordinator)RuntimeHelpers.GetUninitializedObject(typeof(WidgetCoordinator));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        void Set(string name, object value) => typeof(WidgetCoordinator).GetField(name, flags)!.SetValue(coordinator, value);
        try
        {
            var item = new FileMappingState { Path = oldPath };
            var box = new FileBoxState { Items = [item] };
            var other = new FileBoxState();
            Set("_state", new AppState { FileBoxAutomationEnabled = true, FileBoxes = [box, other] });
            Set("_mappingWatcher", watcher);
            Set("_windows", new List<WidgetWindowBase>());
            Set("_saveTimer", timer);
            Set("_uncertainFileMappings", new Dictionary<string, Dictionary<object, DirectoryIdentity>>(StringComparer.OrdinalIgnoreCase));
            Set("_renameEnds", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
            Set("_renameCarryRounds", new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
            Set("_renamesInFlight", new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            watcher.UpdateWatchedDirectories([before]);
            WaitForWatchers(watcher, pumpUntil);
            void Refresh()
            {
                var refresh = watcher.RefreshWatchersAsync();
                pumpUntil(() => refresh.IsCompleted, "等待目录恢复或替换");
                refresh.GetAwaiter().GetResult();
                typeof(WidgetCoordinator).GetMethod("UpdateUncertainFileMappings", flags)!.Invoke(coordinator, null);
            }
            bool NeedsReview() => (bool)typeof(WidgetCoordinator)
                .GetMethod("IsUncertainFileMappingPath", flags)!.Invoke(coordinator, [oldPath])!;
            Directory.Move(before, after);
            Refresh();
            Check(NeedsReview(), "目录暂缺时应保留其映射");
            Directory.Move(after, before);
            Refresh();
            Check(!NeedsReview(), "同一目录回到原路径时应继续跟随改名");

            var previous = Path.Combine(root.FullName, "previous");
            Directory.Move(before, previous);
            Directory.CreateDirectory(before);
            File.WriteAllText(oldPath, "replacement");
            Refresh();
            Check(NeedsReview(), "原路径上的替代目录不得继承映射");
            Directory.Move(before, after);
            Directory.Move(previous, before);
            Refresh();
            Check(!NeedsReview(), "替代目录移走，原目录回到同一路径时应恢复跟随");
            Directory.Move(before, previous);
            Directory.Move(after, before);
            Refresh();
            Check(NeedsReview(), "再次替换时应重新保护原映射");
            other.Items.Add(new FileMappingState { Id = item.Id, Path = oldPath });
            Refresh();
            Directory.Move(before, after);
            Directory.Move(previous, before);
            Refresh();
            Check(NeedsReview(), "原目录归位后另一收纳盒中针对替代目录的映射仍需核对");
            other.Items.Clear();
            Refresh();
            Check(!NeedsReview(), "移除替代目录的映射后原映射应解除保护");
            var protectedPath = Path.Combine(before, "keep.txt");
            File.WriteAllText(protectedPath, "keep original");
            var retained = new FileMappingState { Path = protectedPath };
            other.Items.Add(retained);
            box.AutoCollectExcludedPaths.Add(protectedPath);
            Directory.Move(before, previous);
            Directory.Move(after, before);
            File.WriteAllText(protectedPath, "unrelated");
            Refresh();
            item = new FileMappingState { Path = oldPath };
            box.Items = [item];
            Refresh();
            Check(!NeedsReview(), "用户重新添加后应使用新目录身份");
            if (mapParent) other.Items.Add(new FileMappingState { Path = before });
            watcher.UpdateImportDirectories([root.FullName]);
            WaitForWatchers(watcher, pumpUntil);
            var handles = (Dictionary<string, FileSystemWatcher>)typeof(FileMappingWatchService)
                .GetField("_watchers", flags)!.GetValue(watcher)!;
            var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            handles[root.FullName].Renamed += (_, _) => observed.TrySetResult();
            Directory.Move(before, after);
            Check(observed.Task.Wait(TimeSpan.FromSeconds(3)), "父目录真实改名应送达桌面监听");
            pump();
            var follow = (Task)typeof(WidgetCoordinator).GetMethod("FollowPendingRenamesAsync", flags)!.Invoke(coordinator, null)!;
            pumpUntil(() => follow.IsCompleted, "父目录改名应通过原目录身份跟随子文件映射");
            follow.GetAwaiter().GetResult();
            Check(item.Path == newPath && File.ReadAllText(newPath) == "replacement" && !File.Exists(oldPath)
                && File.ReadAllText(Path.Combine(previous, "note.txt")) == "original",
                "重新添加的子文件应跟随新父目录改名，保留两份文件内容");
            Check(!mapParent || other.Items.Any(mapping => mapping.Path == after), "父目录映射应跟随真实改名");
            Check(retained.Path == protectedPath && box.AutoCollectExcludedPaths.SequenceEqual([protectedPath]),
                "父目录改名不得连带改写另一目录的子文件映射或排除项");
            Check(timer.IsEnabled, "跟随后的映射应安排保存");
        }
        finally
        {
            timer.Stop();
            watcher.Dispose();
            root.Delete(true);
        }
    }

    private static void TestFileMappingWatchServiceRunsDuringAttributeChanges(
        Action<Func<bool>, string> pumpUntil)
    {
        var root = Directory.CreateTempSubdirectory("BingLan-watch-attribute-changes-");
        var existing = Path.Combine(root.FullName, "existing.txt");
        var added = Path.Combine(root.FullName, "added.txt");
        var removed = Path.Combine(root.FullName, "removed.txt");
        File.WriteAllText(existing, "");
        File.WriteAllText(removed, "");

        var swept = false;
        var imported = false;
        using var watcher = new FileMappingWatchService(
            () =>
            {
                swept = true;
                return Task.CompletedTask;
            },
            paths =>
            {
                imported |= paths.Contains(added, StringComparer.OrdinalIgnoreCase);
                return Task.FromResult<IReadOnlySet<string>>(System.Collections.Frozen.FrozenSet<string>.Empty);
            });
        var attributes = FileAttributes.Archive;
        var changes = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        changes.Tick += (_, _) =>
        {
            attributes = attributes == FileAttributes.Archive ? FileAttributes.Normal : FileAttributes.Archive;
            File.SetAttributes(existing, attributes);
            File.SetAttributes(added, attributes);
        };

        try
        {
            watcher.UpdateImportDirectories([root.FullName]);
            WaitForWatchers(watcher, pumpUntil);
            File.WriteAllText(added, "");
            File.Delete(removed);
            changes.Start();
            pumpUntil(() => swept && imported, "持续的桌面属性变化期间应完成清理和新项目导入");
        }
        finally
        {
            changes.Stop();
            watcher.Dispose();
            root.Delete(recursive: true);
        }
    }

    private static void TestMixedDpiAndNegativeOffsetPlacementRules()
    {
        // Primary 150% (2560x1440) + Secondary 100% (1920x1080) placed to the right with negative Y = -50.
        var monitors = new[]
        {
            new MonitorSnapshot(1, @"\\.\DISPLAY2",
                new PixelRect(0, 0, 2560, 1440), new PixelRect(0, 0, 2560, 1392), true, 144),
            new MonitorSnapshot(2, @"\\.\DISPLAY1",
                new PixelRect(2560, -50, 4480, 1030), new PixelRect(2560, -50, 4480, 990), false, 96)
        };

        var secondaryCard = new WindowPlacement { Left = 3900, Top = -40, Width = 360, Height = 300 };
        WidgetCoordinator.SanitizePlacement(secondaryCard, monitors);
        Check(Math.Abs(secondaryCard.Left - 3900) < 0.01 && Math.Abs(secondaryCard.Top - (-40)) < 0.01,
            $"混合 DPI + 负 Y 副屏卡片不应被 SanitizePlacement 错裁，实际 ({secondaryCard.Left}, {secondaryCard.Top})");

        var wildlyOffscreen = new WindowPlacement { Left = 99999, Top = -99999, Width = double.NaN, Height = 300 };
        WidgetCoordinator.SanitizePlacement(wildlyOffscreen, monitors);
        Check(double.IsFinite(wildlyOffscreen.Width) && wildlyOffscreen.Left < 4480 && wildlyOffscreen.Top >= -50,
            "极端越界或 NaN 位置仍应被安全钳制到多屏包围盒内");

        // BoxMarqueeOverlay union covers full physical area including negative Y, and hint
        // host maps inside the target monitor's visible work area (never clipped above Y=0).
        var union = BoxMarqueeOverlay.ComputePhysicalUnion(monitors);
        Check(union == new PixelRect(0, -50, 4480, 1440),
            $"物理虚拟屏并集应包含副屏负 Y 与完整右边界，实际 {union}");
        var primaryHintSlot = BoxMarqueeOverlay.ComputeHintHostRect(union!.Value, monitors[0], overlayScale: 1.5d);
        Check(primaryHintSlot is { } slot && Math.Abs(slot.Top - (50d / 1.5d)) < 0.01 && Math.Abs(slot.Left) < 0.01,
            $"负 Y 错位双屏下主屏提示条应下移至主屏可见工作区内，实际 {primaryHintSlot}");

        // TodoWidgetWindow toggle on secondary monitor with negative Y and 150% DPI.
        var secondaryWork = new PixelRect(2560, -75, 5120, 1465);
        var currentListPx = new PixelRect(4700, 1100, 5100, 1450);
        var weeklyPx = TodoWidgetWindow.ComputeToggledMonitorPixelBounds(
            currentListPx, targetWidthDip: 640, targetHeightDip: 520, secondaryWork, scale: 1.5d, savedAnchorPx: null);
        Check(weeklyPx.Left >= secondaryWork.Left && weeklyPx.Right <= secondaryWork.Right
            && weeklyPx.Top >= secondaryWork.Top && weeklyPx.Bottom <= secondaryWork.Bottom,
            $"副屏切周视图目标矩形必须完整留在目标屏工作区内，实际 {weeklyPx}");

        var restoredListPx = TodoWidgetWindow.ComputeToggledMonitorPixelBounds(
            weeklyPx, targetWidthDip: 286, targetHeightDip: 336, secondaryWork, scale: 1.5d, savedAnchorPx: (4700, -60));
        Check(restoredListPx.Top == -60 && restoredListPx.Left >= secondaryWork.Left,
            $"副屏负 Y 锚点切回列表时应精确恢复原物理位置，实际 {restoredListPx}");
    }

    private static void TestBoxMarqueePhysicalPlacement(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var monitors = MonitorCatalog.GetAll();
        var target = monitors.FirstOrDefault(m => !m.IsPrimary && m.WorkingArea.HasArea)
            ?? monitors.FirstOrDefault(m => m.WorkingArea.HasArea);
        if (target is null)
        {
            return;
        }

        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-marquee-phys-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: temp);
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        var previousGridSnap = WidgetWindowBase.GridSnapEnabled;
        WidgetWindowBase.GridSnapEnabled = false;
        try
        {
            coordinator.Start();
            pumpUntil(
                () => Application.Current.Windows.OfType<WidgetWindowBase>().Any(w => w.IsLoaded),
                "物理框选回归测试启动后应至少打开一张卡片");
            var appState = (AppState)typeof(WidgetCoordinator).GetField("_state", Private)!.GetValue(coordinator)!;
            var boxesBefore = appState.FileBoxes.Count;

            typeof(WidgetCoordinator).GetMethod("StartMarqueeFileBox", Private)!.Invoke(coordinator, []);
            BoxMarqueeOverlay? overlay = null;
            pumpUntil(
                () => (overlay = Application.Current.Windows.OfType<BoxMarqueeOverlay>().SingleOrDefault()) != null,
                "物理框选回归测试遮罩应打开");

            var work = target.WorkingArea;
            var scale = target.Dpi > 0 ? target.Dpi / 96d : 1d;
            var startX = work.Left + Math.Min(60, Math.Max(10, work.Width / 8));
            var startY = work.Top + Math.Min(16, Math.Max(4, work.Height / 16));
            var widthPx = Math.Min((int)Math.Round(360d * scale), Math.Max((int)Math.Ceiling(226d * scale), work.Width - 80));
            var heightPx = Math.Min((int)Math.Round(280d * scale), Math.Max((int)Math.Ceiling(166d * scale), work.Height - 80));

            overlay!.BeginPhysicalMarquee(startX, startY);
            overlay.UpdatePhysicalMarquee(startX + widthPx, startY + heightPx);
            overlay.CompleteMarquee();
            pump();

            Check(appState.FileBoxes.Count == boxesBefore + 1, "物理坐标框选完成后应新建一个分组盒");
            var createdState = appState.FileBoxes[^1];
            var createdWindow = Application.Current.Windows.OfType<FileBoxWindow>()
                .LastOrDefault(w => w.State.Id == createdState.Id);
            Check(createdWindow is not null, "物理坐标框选后应打开对应分组盒窗口");
            var handle = new WindowInteropHelper(createdWindow!).Handle;
            Check(handle != 0, "新建分组盒应已创建窗口句柄");
            Check(DockNativeMethods.GetWindowRect(handle, out var actual),
                "新建分组盒应能读取真实物理矩形");
            Check(Math.Abs(actual.Left - startX) <= 2 && Math.Abs(actual.Top - startY) <= 2,
                $"物理框选新建分组盒应精确落在目标屏（含负坐标）物理起点 ({startX}, {startY})，实际 ({actual.Left}, {actual.Top})");
            Check(Math.Abs((actual.Right - actual.Left) - widthPx) <= 2
                && Math.Abs((actual.Bottom - actual.Top) - heightPx) <= 2,
                $"物理框选新建分组盒尺寸应匹配 ({widthPx}x{heightPx})，实际 ({actual.Right - actual.Left}x{actual.Bottom - actual.Top})");
        }
        finally
        {
            WidgetWindowBase.GridSnapEnabled = previousGridSnap;
            coordinator.Dispose();
            foreach (var window in Application.Current.Windows.OfType<WidgetWindowBase>().ToList())
            {
                window.CanClose = true;
                window.Close();
            }
            pump();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestWidgetCoordinatorDisposeStopsTimerAndDisposesServices(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-dispose-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: temp);
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            coordinator.Start();
            pumpUntil(
                () => Application.Current.Windows.OfType<WidgetWindowBase>().Any(window => window.IsLoaded),
                "启动后应打开至少一张卡片");

            typeof(WidgetCoordinator).GetMethod("ScheduleSave", Private)!.Invoke(coordinator, []);
            var saveTimer = (DispatcherTimer)typeof(WidgetCoordinator).GetField("_saveTimer", Private)!.GetValue(coordinator)!;
            Check(saveTimer.IsEnabled, "调用 ScheduleSave 后保存定时器应处于运行态");

            coordinator.Dispose();

            Check(!saveTimer.IsEnabled, "WidgetCoordinator.Dispose() 必须停止 _saveTimer");
            var peek = typeof(WidgetCoordinator).GetField("_peek", Private)!.GetValue(coordinator)!;
            var peekDisposed = (bool)peek.GetType().GetField("_disposed", Private)!.GetValue(peek)!;
            Check(peekDisposed, "WidgetCoordinator.Dispose() 必须释放 _peek");
        }
        finally
        {
            foreach (var window in Application.Current.Windows.OfType<WidgetWindowBase>().ToList())
            {
                window.CanClose = true;
                window.Close();
            }
            pump();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestUiDiagnosticsUntrackedDescription()
    {
        var untracked = UiDiagnostics.FormatDescription(
            operation: null,
            hooksAttached: false,
            lastActivity: (int)UiActivity.DesktopEvent,
            currentStarted: 0,
            now: 1000);
        Check(untracked.Contains("未启用调度追踪", StringComparison.Ordinal)
            && !untracked.Contains("不在调度任务中", StringComparison.Ordinal),
            $"未启用调度钩子时应明确提示「未启用调度追踪」，实际：{untracked}");

        var tracked = UiDiagnostics.FormatDescription(
            operation: null,
            hooksAttached: true,
            lastActivity: -1,
            currentStarted: 0,
            now: 1000);
        Check(tracked.Contains("不在调度任务中", StringComparison.Ordinal),
            $"启用调度钩子且当前无活动任务时应提示「不在调度任务中」，实际：{tracked}");
    }

    private static void TestUiDiagnosticsActiveSpanDescription()
    {
        var withSpan = UiDiagnostics.FormatDescription(
            operation: null,
            hooksAttached: true,
            lastActivity: (int)UiActivity.GlassSync,
            currentStarted: 0,
            now: 3200,
            activeSpan: "Dock 玻璃同步",
            activeSpanStarted: 1000);
        Check(withSpan.Contains("正在段：Dock 玻璃同步（已运行 2.2 秒）", StringComparison.Ordinal)
            && withSpan.Contains("最近计数路径：玻璃同步", StringComparison.Ordinal),
            $"卡顿描述应包含正在运行的慢段名称与持续时间，实际：{withSpan}");

        Check(UiDiagnostics.ShouldTrackOperations(null, isPreviewBuild: true)
            && !UiDiagnostics.ShouldTrackOperations(null, isPreviewBuild: false)
            && UiDiagnostics.ShouldTrackOperations("1", isPreviewBuild: false)
            && !UiDiagnostics.ShouldTrackOperations("0", isPreviewBuild: true),
            "调度追踪应仅在预览版默认开启，并尊重 BINGLAN_DIAG_HOOKS 显式开关");
    }

    private static void TestTsfInputProcessorSessionReuse()
    {
        TsfInputProcessorInterop.ReleaseThreadCache();
        try
        {
            var before = TsfInputProcessorInterop.CachedSessionCreationsForDiagnostics;
            for (var i = 0; i < 20; i++)
            {
                _ = TsfInputProcessorInterop.ReadActiveInputProcessor();
            }
            var afterReads = TsfInputProcessorInterop.CachedSessionCreationsForDiagnostics;
            Check(afterReads - before <= 1,
                $"STA 线程连续读取活动输入法应复用同一 TSF 会话，实际新建次数：{afterReads - before}");

            var sub = TsfInputProcessorInterop.SubscribeProfileActivation(static () => { });
            sub?.Dispose();
            _ = TsfInputProcessorInterop.ReadActiveInputProcessor();
            var afterSubDispose = TsfInputProcessorInterop.CachedSessionCreationsForDiagnostics;
            Check(afterSubDispose == afterReads,
                $"释放输入法切换订阅后不应破坏已缓存的 TSF 会话，期望 {afterReads}，实际 {afterSubDispose}");
        }
        finally
        {
            TsfInputProcessorInterop.ReleaseThreadCache();
        }
    }

    private static void TestUiDiagnosticsKeepsSystemEventsHealthy(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-uidiag-sysevents-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        EventHandler dummyDisplayHandler = static (_, _) => { };
        try
        {
            // Start diagnostics before subscribing to DisplaySettingsChanged (mirroring
            // WidgetCoordinator's constructor order) and confirm SystemEvents' hidden
            // broadcast window remains responsive on a live message loop.
            UiDiagnostics.Start(Dispatcher.CurrentDispatcher, temp, trackOperations: false);
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += dummyDisplayHandler;

            var invoked = 0;
            Microsoft.Win32.SystemEvents.InvokeOnEventsThread((Action)(() => Interlocked.Exchange(ref invoked, 1)));
            pumpUntil(() => Volatile.Read(ref invoked) == 1,
                "UiDiagnostics.Start 后进程级 SystemEvents 消息泵必须保持健康并能正常分发回调");
            pump();
        }
        finally
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= dummyDisplayHandler;
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestInteractiveQaCleanDesktopIsolation(Action pump)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-cleandesktop-qa-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var checkpointPath = WidgetCoordinator.CleanDesktopCheckpointPath(temp);
            var adapter = new CleanDesktopAdapter(checkpointPath, disableShellMutations: true);
            Check(adapter.IsShellMutationDisabled, "启用 disableShellMutations 时只读隔离属性必须为 true");

            var resume = adapter.ResumeOrEnableAsync().GetAwaiter().GetResult();
            Check(resume.Succeeded && resume.RestoredWhenFailed && resume.OriginalStateKnown && resume.Problem.Length == 0
                && adapter.IsActive,
                "QA 隔离模式下 ResumeOrEnableAsync 应直接成功返回且不创建检查点");
            Check(!File.Exists(checkpointPath), "QA 隔离模式严禁写入桌面图标检查点文件");

            var enableErr = adapter.EnableAsync().GetAwaiter().GetResult();
            Check(enableErr.Length == 0 && adapter.IsActive && !File.Exists(checkpointPath),
                "QA 隔离模式下 EnableAsync 不得写入检查点或调用 Shell");

            var hiddenNow = adapter.AreIconsHiddenNowAsync().GetAwaiter().GetResult();
            Check(!hiddenNow, "QA 隔离模式下 AreIconsHiddenNowAsync 应安全返回 false");

            var restoredFromSettings = adapter.RestoreIconsFromSettingsAsync().GetAwaiter().GetResult();
            Check(restoredFromSettings, "QA 隔离模式下 RestoreIconsFromSettingsAsync 应安全返回 true");

            var disabled = adapter.DisableAsync().GetAwaiter().GetResult();
            Check(disabled && !adapter.IsActive, "QA 隔离模式下 DisableAsync 应安全返回 true 并清除激活状态");

            adapter.Dispose();
            Check(!File.Exists(checkpointPath), "QA 隔离模式下 Dispose 不得写删检查点或恢复真实桌面图标");
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }

        var coordinatorDir = Path.Combine(Path.GetTempPath(), $"BingLan-qa-coord-{Guid.NewGuid():N}");
        Directory.CreateDirectory(coordinatorDir);
        var sentinelCheckpoint = WidgetCoordinator.CleanDesktopCheckpointPath(coordinatorDir);
        const string sentinelContent = "sentinel-qa-do-not-touch";
        File.WriteAllText(sentinelCheckpoint, sentinelContent);
        new BingLan.Core.Services.LocalStateStore(coordinatorDir).Save(new AppState { CleanDesktopEnabled = true });
        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: coordinatorDir);
        try
        {
            coordinator.Start();
            pump();
            Check(File.Exists(sentinelCheckpoint) && File.ReadAllText(sentinelCheckpoint) == sentinelContent,
                "interactive-QA WidgetCoordinator 不得触碰或清除预置桌面图标检查点");
            var cleanDesktop = (CleanDesktopAdapter)typeof(WidgetCoordinator)
                .GetField("_cleanDesktop", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(coordinator)!;
            Check(cleanDesktop.IsShellMutationDisabled,
                "interactive-QA WidgetCoordinator 的 _cleanDesktop 必须启用 Shell 变更隔离");
        }
        finally
        {
            coordinator.Dispose();
            foreach (var window in Application.Current.Windows.OfType<WidgetWindowBase>().ToList())
            {
                window.CanClose = true;
                window.Close();
            }
            pump();
            try { Directory.Delete(coordinatorDir, true); } catch (IOException) { }
        }
    }

    private static void TestTaskbarAdapterDisposeSerializesInFlightAutoHideWrite(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tb-dispose-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            // Case 1: Dispose runs while SetAutoHide(true) is in flight on a worker thread.
            var cp1 = Path.Combine(temp, "case1.json");
            var autoHideState = false;
            var setCalls = new List<bool>();
            var enterSetTrue = new ManualResetEventSlim(false);
            var releaseSetTrue = new ManualResetEventSlim(false);
            var ops1 = new TaskbarPlatformOps
            {
                GetAutoHide = () => Volatile.Read(ref autoHideState),
                SetAutoHide = value =>
                {
                    if (value)
                    {
                        enterSetTrue.Set();
                        releaseSetTrue.Wait(TimeSpan.FromSeconds(5));
                    }
                    lock (setCalls) { setCalls.Add(value); }
                    Volatile.Write(ref autoHideState, value);
                    return true;
                },
                HasTaskbarWindow = () => true,
                ReadTaskbarIdentity = () => (100, 200),
                IsSystemTransparencyEnabled = () => true,
                TryWriteSystemTransparency = _ => true,
                ReadEnvironment = _ => new BingLan.Core.Taskbar.TaskbarEnvironment(26200, false, false, true, null),
                FindTaskbars = () => [100],
                TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) => { error = string.Empty; return true; }
            };

            var adapter1 = new TaskbarAdapter(cp1, ops: ops1);
            var applyTask1 = adapter1.ApplyAsync(TaskbarMode.SmartHide);
            pumpUntil(() => enterSetTrue.IsSet, "Case1: SetAutoHide(true) 已进入后台写入");

            _ = Task.Run(() =>
            {
                Thread.Sleep(50);
                releaseSetTrue.Set();
            });
            adapter1.Dispose();
            pumpUntil(() => applyTask1.IsCompleted, "Case1: ApplyAsync 随 Dispose 收尾完成");
            lock (setCalls)
            {
                Check(setCalls.SequenceEqual([true, false]),
                    $"Case1: Dispose 必须等待在途写入结束再恢复（实际调用={string.Join(",", setCalls)}）");
            }
            Check(!Volatile.Read(ref autoHideState) && !File.Exists(cp1),
                "Case1: Dispose 返回后任务栏不得滞留自动隐藏且检查点必须已删除");

            // Case 2: Dispose wins the lock before queued SetAutoHide(true) runs.
            var cp2 = Path.Combine(temp, "case2.json");
            var autoHideState2 = false;
            var setCalls2 = new List<bool>();
            var enterGet = new ManualResetEventSlim(false);
            var releaseGet = new ManualResetEventSlim(false);
            var ops2 = new TaskbarPlatformOps
            {
                GetAutoHide = () =>
                {
                    enterGet.Set();
                    releaseGet.Wait(TimeSpan.FromSeconds(5));
                    return Volatile.Read(ref autoHideState2);
                },
                SetAutoHide = value =>
                {
                    lock (setCalls2) { setCalls2.Add(value); }
                    Volatile.Write(ref autoHideState2, value);
                    return true;
                },
                HasTaskbarWindow = () => true,
                ReadTaskbarIdentity = () => (100, 200),
                IsSystemTransparencyEnabled = () => true,
                TryWriteSystemTransparency = _ => true,
                ReadEnvironment = _ => new BingLan.Core.Taskbar.TaskbarEnvironment(26200, false, false, true, null),
                FindTaskbars = () => [100],
                TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) => { error = string.Empty; return true; }
            };

            var adapter2 = new TaskbarAdapter(cp2, ops: ops2);
            var applyTask2 = adapter2.ApplyAsync(TaskbarMode.SmartHide);
            pumpUntil(() => enterGet.IsSet, "Case2: ApplyAutoHide 初始 GetAutoHide 已开始");
            adapter2.Dispose();
            releaseGet.Set();
            pumpUntil(() => applyTask2.IsCompleted, "Case2: ApplyAsync 取消并结束");
            pump();
            lock (setCalls2)
            {
                Check(setCalls2.Count == 0,
                    $"Case2: Dispose 之后排队的后台任务严禁再写入 SetAutoHide(true)（实际调用={setCalls2.Count}）");
            }
            Check(!Volatile.Read(ref autoHideState2) && !File.Exists(cp2),
                "Case2: 未写入系统状态且无残留检查点");
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestTaskbarAdapterReconcileSerializesWithSystemDefaultSwitch(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tb-reconcile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var cp = Path.Combine(temp, "reconcile.json");
        var autoHideState = false;
        var setTrueDuringReconcile = 0;
        var blockNextGet = false;
        var enterReconcileGet = new ManualResetEventSlim(false);
        var releaseReconcileGet = new ManualResetEventSlim(false);

        var ops = new TaskbarPlatformOps
        {
            GetAutoHide = () =>
            {
                if (blockNextGet)
                {
                    blockNextGet = false;
                    enterReconcileGet.Set();
                    releaseReconcileGet.Wait(TimeSpan.FromSeconds(5));
                    return false;
                }
                return Volatile.Read(ref autoHideState);
            },
            SetAutoHide = value =>
            {
                if (value)
                {
                    Interlocked.Increment(ref setTrueDuringReconcile);
                }
                Volatile.Write(ref autoHideState, value);
                return true;
            },
            HasTaskbarWindow = () => true,
            ReadTaskbarIdentity = () => (300, 400),
            IsSystemTransparencyEnabled = () => true,
            TryWriteSystemTransparency = _ => true,
            ReadEnvironment = _ => new BingLan.Core.Taskbar.TaskbarEnvironment(26200, false, false, true, null),
            FindTaskbars = () => [300],
            TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) => { error = string.Empty; return true; }
        };

        using var adapter = new TaskbarAdapter(cp, ops: ops);
        try
        {
            var enableTask = adapter.ApplyAsync(TaskbarMode.SmartHide);
            pumpUntil(() => enableTask.IsCompleted, "初始开启 SmartHide 完成");
            Check(Volatile.Read(ref autoHideState) && File.Exists(cp), "SmartHide 已启用且写入检查点");

            // Reset counter and simulate Explorer restart reconcile racing with ApplyAsync(SystemDefault).
            Interlocked.Exchange(ref setTrueDuringReconcile, 0);
            Volatile.Write(ref autoHideState, false);
            blockNextGet = true;

            var reconcileTask = adapter.ReconcileAutoHideForTestsAsync();
            pumpUntil(() => enterReconcileGet.IsSet, "ReconcileAutoHideAsync 已进入后台检查");

            var disableTask = adapter.ApplyAsync(TaskbarMode.SystemDefault);
            releaseReconcileGet.Set();
            pumpUntil(() => reconcileTask.IsCompleted && disableTask.IsCompleted, "恢复与切回默认均已完成");
            pump();

            Check(Volatile.Read(ref setTrueDuringReconcile) == 0,
                $"切回系统默认后 Reconcile 写入前版本校验必须拦截 SetAutoHide(true)（实际={setTrueDuringReconcile}）");
            Check(!Volatile.Read(ref autoHideState) && !File.Exists(cp) && adapter.ActiveMode == TaskbarMode.SystemDefault,
                "切回系统默认后任务栏保持非自动隐藏且检查点清理干净");
        }
        finally
        {
            adapter.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestTaskbarAdapterCompetitorTakeoverKeepsCheckpointUntilRollbackSucceeds(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tb-competitor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var cp = Path.Combine(temp, "competitor.json");
        var systemTransparency = false;
        string? customizer = null;
        var rollbackSuccess = false;
        var blockFalseWrite = false;
        var enterRollback = new ManualResetEventSlim(false);
        var releaseRollback = new ManualResetEventSlim(false);
        var accentDisabledCalls = 0;

        var ops = new TaskbarPlatformOps
        {
            GetAutoHide = () => false,
            SetAutoHide = _ => true,
            HasTaskbarWindow = () => true,
            ReadTaskbarIdentity = () => (100, 200),
            IsSystemTransparencyEnabled = () => Volatile.Read(ref systemTransparency),
            TryWriteSystemTransparency = enabled =>
            {
                if (!enabled && blockFalseWrite)
                {
                    enterRollback.Set();
                    releaseRollback.Wait(TimeSpan.FromSeconds(5));
                    if (!rollbackSuccess)
                    {
                        return false;
                    }
                }
                Volatile.Write(ref systemTransparency, enabled);
                return true;
            },
            ReadEnvironment = look => new BingLan.Core.Taskbar.TaskbarEnvironment(
                22000,
                false,
                false,
                Volatile.Read(ref systemTransparency),
                look ? customizer : null),
            FindTaskbars = () => [500],
            TrySetAccent = (IReadOnlyList<nint> _, int state, out string error) =>
            {
                if (state == TaskbarNativeMethods.AccentDisabled)
                {
                    Interlocked.Increment(ref accentDisabledCalls);
                }
                error = string.Empty;
                return true;
            }
        };

        try
        {
            // ApplyAsync(Blur) via WindowsBuild 19045 uses Win32 accent & sets OriginalSystemTransparency=false.
            var opsWin10 = new TaskbarPlatformOps
            {
                GetAutoHide = ops.GetAutoHide,
                SetAutoHide = ops.SetAutoHide,
                HasTaskbarWindow = ops.HasTaskbarWindow,
                ReadTaskbarIdentity = ops.ReadTaskbarIdentity,
                IsSystemTransparencyEnabled = ops.IsSystemTransparencyEnabled,
                TryWriteSystemTransparency = ops.TryWriteSystemTransparency,
                ReadEnvironment = look => new BingLan.Core.Taskbar.TaskbarEnvironment(
                    19045,
                    false,
                    false,
                    Volatile.Read(ref systemTransparency),
                    look ? customizer : null),
                FindTaskbars = ops.FindTaskbars,
                TrySetAccent = ops.TrySetAccent
            };
            using var adapterWin10 = new TaskbarAdapter(cp, ops: opsWin10);
            var blurTask = adapterWin10.ApplyAsync(TaskbarMode.Blur);
            pumpUntil(() => blurTask.IsCompleted, "Blur 模式应用完成");
            Check(Volatile.Read(ref systemTransparency) && File.Exists(cp),
                "初始 Blur 模式开启系统透明并落盘检查点");

            Interlocked.Exchange(ref accentDisabledCalls, 0);
            customizer = "TranslucentTB";
            blockFalseWrite = true;
            rollbackSuccess = false;

            adapterWin10.RunKeepAliveForTests(forceTickCount: 9);
            pumpUntil(() => enterRollback.IsSet, "竞品接管已发起后台系统透明回滚");

            // While rollback is still in flight: checkpoint stays on disk with TransparencyApplied=false.
            Check(File.Exists(cp), "回滚在途时检查点不得被提前删除");
            var midCp = BingLan.Core.Taskbar.TaskbarCheckpoint.Parse(File.ReadAllText(cp));
            Check(midCp is { TransparencyApplied: false, OriginalSystemTransparency: false },
                "回滚在途检查点必须清除 TransparencyApplied 并保留 OriginalSystemTransparency=false");

            // Release rollback with failure: checkpoint must still stay so next run retries.
            releaseRollback.Set();
            pumpUntil(() => adapterWin10.WaitForPendingRollbackForTests().IsCompleted, "失败回滚任务结束");
            Check(File.Exists(cp) && Volatile.Read(ref systemTransparency),
                "系统透明回滚失败时必须保留检查点以便下次启动重试");
            Check(Volatile.Read(ref accentDisabledCalls) == 0,
                "竞品接管让步期间不得重置竞品的任务栏 Accent");

            // Now confirm recovery succeeds when system transparency rollback works.
            blockFalseWrite = false;
            var recovered = TaskbarAdapter.RecoverFromCheckpoint(cp, opsWin10);
            Check(recovered && !Volatile.Read(ref systemTransparency) && !File.Exists(cp),
                "回滚确认成功后清除系统透明并删除检查点");
            Check(Volatile.Read(ref accentDisabledCalls) == 0,
                "仅恢复系统透明的检查点不得调用 TrySetAccent(AccentDisabled)");
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestTaskbarAdapterSmartHideTakeoverViaKeepAlive(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tb-takeover-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var initiallyHidden in new[] { false, true })
            {
                var cp = Path.Combine(temp, $"takeover-{initiallyHidden}.json");
                var autoHideState = initiallyHidden;
                var setTrueCalls = 0;
                uint explorerPid = 200;
                nint taskbarWindow = 100;
                var takenOverCount = 0;

                var ops = new TaskbarPlatformOps
                {
                    GetAutoHide = () => Volatile.Read(ref autoHideState),
                    SetAutoHide = value =>
                    {
                        if (value) Interlocked.Increment(ref setTrueCalls);
                        Volatile.Write(ref autoHideState, value);
                        return true;
                    },
                    HasTaskbarWindow = () => true,
                    ReadTaskbarIdentity = () => (taskbarWindow, explorerPid),
                    IsSystemTransparencyEnabled = () => true,
                    TryWriteSystemTransparency = _ => true,
                    ReadEnvironment = _ => new BingLan.Core.Taskbar.TaskbarEnvironment(26300, false, false, true, null, 9974),
                    FindTaskbars = () => [taskbarWindow],
                    TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) => { error = string.Empty; return true; }
                };

                using var adapter = new TaskbarAdapter(cp, ops: ops);
                adapter.AutoHideTakenOver += () => takenOverCount++;

                var applyTask = adapter.ApplyAsync(TaskbarMode.SmartHide);
                pumpUntil(() => applyTask.IsCompleted, $"SmartHide(initiallyHidden={initiallyHidden}) 应用完成");
                Check(adapter.ActiveMode == TaskbarMode.SmartHide, "应处于 SmartHide 模式");
                Check(adapter.IsKeepAliveTimerEnabledForTests,
                    $"SmartHide(initiallyHidden={initiallyHidden}) 必须启动 _keepAliveTimer 以便无 WM_SETTINGCHANGE 时检测用户接管");

                // Simulate user turning off auto-hide in Windows 11 Settings without WM_SETTINGCHANGE.
                Interlocked.Exchange(ref setTrueCalls, 0);
                Volatile.Write(ref autoHideState, false);
                adapter.RunKeepAliveForTests();
                pumpUntil(() => adapter.WaitForPendingReconcileForTests().IsCompleted, "KeepAlive 接管检测完成");
                pump();

                Check(takenOverCount == 1, $"KeepAlive 检测到 GetAutoHide==false 后应触发 AutoHideTakenOver（initiallyHidden={initiallyHidden}）");
                Check(adapter.ActiveMode == TaskbarMode.SystemDefault, "接管后应切回 SystemDefault");
                Check(!adapter.IsKeepAliveTimerEnabledForTests, "接管后必须停止 _keepAliveTimer");
                Check(!File.Exists(cp), "接管后必须删除任务栏检查点");

                // Simulate Explorer restart afterwards: must never re-enable auto-hide.
                explorerPid = 201;
                taskbarWindow = 101;
                adapter.RunKeepAliveForTests();
                pump();
                Check(Volatile.Read(ref setTrueCalls) == 0 && !Volatile.Read(ref autoHideState),
                    "用户接管后 Explorer 重启不得重新开启自动隐藏");
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestTaskbarAdapterSmartHideResume(
        Action pump, Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tb-resume-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var initiallyHidden in new[] { false, true })
            foreach (var resetOnResume in new[] { false, true })
            foreach (var pendingCheck in new[] { false, true })
            {
                if (pendingCheck && (initiallyHidden || !resetOnResume)) continue;
                var cp = Path.Combine(temp, $"resume-{initiallyHidden}-{resetOnResume}-{pendingCheck}.json");
                var autoHide = initiallyHidden;
                var writes = 0;
                var takeovers = 0;
                using var reading = new ManualResetEventSlim();
                using var resume = new ManualResetEventSlim(true);
                var ops = new TaskbarPlatformOps
                {
                    GetAutoHide = () =>
                    {
                        if (!resume.IsSet)
                        {
                            reading.Set();
                            Check(resume.Wait(TimeSpan.FromSeconds(5)), "等待模拟唤醒超时");
                        }
                        return Volatile.Read(ref autoHide);
                    },
                    SetAutoHide = value =>
                    {
                        Interlocked.Increment(ref writes);
                        Volatile.Write(ref autoHide, value);
                        return true;
                    },
                    HasTaskbarWindow = () => true,
                    ReadTaskbarIdentity = () => ((nint)100, 200u),
                    IsSystemTransparencyEnabled = () => true,
                    TryWriteSystemTransparency = _ => true,
                    ReadEnvironment = _ => new BingLan.Core.Taskbar.TaskbarEnvironment(26300, false, false, true, null, 10251),
                    FindTaskbars = () => [(nint)100],
                    TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) => { error = string.Empty; return true; }
                };
                using var adapter = new TaskbarAdapter(cp, ops: ops);
                adapter.AutoHideTakenOver += () => takeovers++;
                var apply = adapter.ApplyAsync(TaskbarMode.SmartHide);
                pumpUntil(() => apply.IsCompleted, "休眠恢复测试初始启用完成");
                nint ResumeSubscription() => (nint)typeof(TaskbarAdapter)
                    .GetField("_resumeNotification", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(adapter)!;
                Check(!initiallyHidden || ResumeSubscription() == 0, "系统原本已隐藏时不应订阅自动隐藏恢复");
                Interlocked.Exchange(ref writes, 0);
                var watch = typeof(TaskbarAdapter).GetMethod("WatchTaskbar", BindingFlags.Instance | BindingFlags.NonPublic)!;
                try
                {
                    if (pendingCheck)
                    {
                        resume.Reset();
                        adapter.RunKeepAliveForTests();
                        pumpUntil(() => reading.IsSet, "休眠前的自动隐藏检查已开始");
                    }
                    Volatile.Write(ref autoHide, !resetOnResume);
                    watch.Invoke(adapter, [nint.Zero, TaskbarNativeMethods.WmPowerBroadcast,
                        (nint)TaskbarNativeMethods.PbtApmResumeAutomatic, nint.Zero, false]);
                }
                finally { resume.Set(); }
                if (pendingCheck)
                {
                    pumpUntil(() => adapter.WaitForPendingReconcileForTests().IsCompleted, "休眠前的检查返回");
                    Check(takeovers == 0, "恢复期间返回的旧查询不应误判为手动接管");
                }
                adapter.RunKeepAliveForTests();
                pumpUntil(() => adapter.WaitForPendingReconcileForTests().IsCompleted, "恢复后的状态核对完成");
                pump();
                var shouldRecover = !initiallyHidden && resetOnResume;
                Check(autoHide == (shouldRecover || !resetOnResume),
                    "仅恢复冰蓝主动开启的自动隐藏，不接管原来已开启的系统设置");
                Check(writes == (shouldRecover ? 1 : 0), "状态仍有效时不得写入；恢复仅写一次");
                if (initiallyHidden && resetOnResume)
                {
                    Check(adapter.ActiveMode == TaskbarMode.SystemDefault && takeovers == 1,
                        "没有自动隐藏所有权时，恢复后继续尊重系统设置");
                    continue;
                }
                Check(adapter.ActiveMode == TaskbarMode.SmartHide && takeovers == 0,
                    $"恢复后模式仍有效，不应误判为用户接管 initial={initiallyHidden} reset={resetOnResume} mode={adapter.ActiveMode} takeovers={takeovers} problem={adapter.Problem}");
                // Windows can report user presence after the automatic resume. It must
                // not reopen a recovery window once auto-hide has already been verified.
                Volatile.Write(ref autoHide, false);
                Interlocked.Exchange(ref writes, 0);
                watch.Invoke(adapter, [nint.Zero, TaskbarNativeMethods.WmPowerBroadcast,
                    (nint)0x0007, nint.Zero, false]);
                adapter.RunKeepAliveForTests();
                pumpUntil(() => adapter.WaitForPendingReconcileForTests().IsCompleted, "恢复后手动关闭检测完成");
                pump();
                Check(!autoHide && writes == 0 && takeovers == 1 && adapter.ActiveMode == TaskbarMode.SystemDefault,
                    "第一次核对成功后，用户关闭自动隐藏仍须立即生效");
                Check(ResumeSubscription() == 0, "用户接管后应取消自动隐藏的唤醒订阅");
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestTaskbarAdapterXamlBlurSwitchAndExplorerReconnect(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tb-xaml-blur-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var mappings = new List<System.IO.MemoryMappedFiles.MemoryMappedFile>();
        var views = new List<System.IO.MemoryMappedFiles.MemoryMappedViewAccessor>();
        try
        {
            var checkpoint = Path.Combine(temp, "taskbar-recovery.json");
            var guardPath = BingLan.Core.Taskbar.TaskbarXamlGuardStore.PathForDataDirectory(temp);
            uint explorerPid = 8801;
            long explorerStart = 980_000;
            var residentPid = 0u;
            var connectCalls = 0;
            var rebindCalls = 0;
            var nonDefaultAccentCalls = 0;
            var nowTicks = new DateTime(2026, 12, 27, 11, 0, 0, DateTimeKind.Utc).Ticks;
            var fingerprint = new BingLan.Core.Taskbar.TaskbarXamlFingerprint(
                26300, 10251, "10.0.26100.1710", "2610.27000.0.0", "1234ABCD");
            var requestedProtocols = new List<int>();
            var missingFill = false;
            var delayStopConfirmation = false;

            void Attach(string mappingName)
            {
                var pending = new BingLan.Core.Taskbar.TaskbarXamlGuardStore(guardPath).Load().PendingAttempt;
                Check(pending is not null && pending.ExplorerPid == explorerPid,
                    "透明与模糊在加载或重连之前均须写入持久化尝试记录");
                var mapping = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(mappingName);
                var view = mapping.CreateViewAccessor(0, 32);
                mappings.Add(mapping);
                views.Add(view);
                requestedProtocols.Add(view.ReadInt32(0));
                if (missingFill && requestedProtocols[^1] == 0x424c0002)
                {
                    view.Write(20, TaskbarXamlSession.BlurUnavailable);
                    view.Write(8, 0);
                    view.Write(16, 1);
                    return;
                }
                view.Write(12, 1);
                if (delayStopConfirmation) return;
                _ = Task.Run(() =>
                {
                    try
                    {
                        while (view.ReadInt32(8) == 1) Thread.Sleep(10);
                        view.Write(12, 0);
                        view.Write(16, 1);
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                });
            }

            var ops = new TaskbarPlatformOps
            {
                GetAutoHide = () => false,
                SetAutoHide = _ => true,
                HasTaskbarWindow = () => true,
                ReadTaskbarIdentity = () => ((nint)18801, explorerPid),
                IsTaskbarResponsive = () => true,
                IsProcessRunning = pid => pid == explorerPid,
                ReadExplorerStartUtcTicks = pid => pid == explorerPid ? explorerStart : null,
                ReadXamlFingerprint = _ => fingerprint,
                CanRebindXamlResident = pid => pid == residentPid,
                IsXamlComponentLoaded = _ => false,
                UtcNowTicks = () => nowTicks,
                CurrentHostPid = () => 7801,
                IsSystemTransparencyEnabled = () => true,
                TryWriteSystemTransparency = _ => true,
                ReadEnvironment = _ => new BingLan.Core.Taskbar.TaskbarEnvironment(26300, false, false, true, null, 10251),
                FindTaskbars = () => [(nint)18801],
                TrySetAccent = (IReadOnlyList<nint> _, int accent, out string error) =>
                {
                    if (accent != TaskbarNativeMethods.AccentDisabled) nonDefaultAccentCalls++;
                    error = string.Empty;
                    return true;
                },
                ConnectXamlForTests = session =>
                {
                    connectCalls++;
                    Attach(session.MappingName);
                    residentPid = explorerPid;
                    return 0;
                },
                RebindXamlResident = (_, mappingName, _) =>
                {
                    rebindCalls++;
                    Attach(mappingName);
                    return 0;
                }
            };
            using var adapter = new TaskbarAdapter(checkpoint, ops: ops);
            var blur = adapter.ApplyAsync(TaskbarMode.Blur);
            pumpUntil(() => blur.IsCompleted, "XAML 模糊启用完成");
            blur.GetAwaiter().GetResult();
            Check(adapter.ActiveMode == TaskbarMode.Blur && requestedProtocols.SequenceEqual([0x424c0002])
                && connectCalls == 1 && nonDefaultAccentCalls == 0,
                "Windows 11 模糊须请求原生 XAML 模糊协议，不能通过旧窗口模糊接口报告生效");

            var transparent = adapter.ApplyAsync(TaskbarMode.Transparent);
            pumpUntil(() => transparent.IsCompleted, "模糊切换透明完成");
            transparent.GetAwaiter().GetResult();
            Check(adapter.ActiveMode == TaskbarMode.Transparent && requestedProtocols[^1] == 0x424c0001
                && connectCalls == 1 && rebindCalls == 1,
                "同一 Explorer 从模糊切换透明应重连常驻组件并使用透明协议");

            var blurAgain = adapter.ApplyAsync(TaskbarMode.Blur);
            pumpUntil(() => blurAgain.IsCompleted, "透明切换模糊完成");
            blurAgain.GetAwaiter().GetResult();
            Check(adapter.ActiveMode == TaskbarMode.Blur && requestedProtocols[^1] == 0x424c0002
                && connectCalls == 1 && rebindCalls == 2 && nonDefaultAccentCalls == 0,
                "同一 Explorer 从透明切换模糊应重连常驻组件并保持单次加载");
            nowTicks += TimeSpan.FromSeconds(16).Ticks;
            adapter.RunKeepAliveForTests();
            pumpUntil(() => new BingLan.Core.Taskbar.TaskbarXamlGuardStore(guardPath).Load().PendingAttempt is null,
                "模糊稳定窗口确认完成");

            explorerPid++;
            explorerStart += 10_000;
            adapter.RunKeepAliveForTests();
            pumpUntil(() => connectCalls == 2 && adapter.ActiveMode == TaskbarMode.Blur,
                "Explorer 重启后重连模糊完成");
            pump();
            Check(adapter.ActiveMode == TaskbarMode.Blur && requestedProtocols[^1] == 0x424c0002
                && nonDefaultAccentCalls == 0,
                "模糊稳定后 Explorer 重启应重新请求模糊，不得切换成透明或旧窗口模糊");
            views[^1].Write(20, TaskbarXamlSession.BlurUnavailable);
            adapter.RunKeepAliveForTests();
            pumpUntil(() => adapter.WaitForPendingXamlFallbackForTests().IsCompleted, "外壳接管背景后停止模糊");
            Check(adapter.ActiveMode == TaskbarMode.SystemDefault && !adapter.IsXamlTransparentTripped
                && !File.Exists(checkpoint) && new BingLan.Core.Taskbar.TaskbarXamlGuardStore(guardPath).Load().PendingAttempt is null,
                "外壳改写画刷应清理尝试记录且不触发崩溃保护");

            missingFill = true;
            var before = rebindCalls;
            var unavailable = adapter.ApplyAsync(TaskbarMode.Blur);
            pumpUntil(() => unavailable.IsCompleted, "背景模板缺少填充时限次重连");
            Check(rebindCalls == before + 2 && connectCalls == 2 && !adapter.IsXamlTransparentTripped
                && adapter.ActiveMode == TaskbarMode.SystemDefault && adapter.Problem.Contains("模糊")
                && new BingLan.Core.Taskbar.TaskbarXamlGuardStore(guardPath).Load().PendingAttempt is null,
                "模糊模板不匹配时仅重试一次且不熔断透明");
            var stillTransparent = adapter.ApplyAsync(TaskbarMode.Transparent);
            pumpUntil(() => stillTransparent.IsCompleted, "背景填充不匹配后仍可使用透明");
            Check(adapter.ActiveMode == TaskbarMode.Transparent && connectCalls == 2,
                "模糊不可用不应影响透明或重复加载组件");
            var restore = adapter.ApplyAsync(TaskbarMode.SystemDefault);
            pumpUntil(() => restore.IsCompleted, "XAML 模糊恢复系统默认完成");
            restore.GetAwaiter().GetResult();
            Check(adapter.ActiveMode == TaskbarMode.SystemDefault && !File.Exists(checkpoint),
                "离开模糊应确认恢复原背景并清理恢复记录");

            missingFill = false;
            delayStopConfirmation = true;
            var delayed = adapter.ApplyAsync(TaskbarMode.Blur);
            pumpUntil(() => delayed.IsCompleted, "启用延迟确认恢复的模糊会话");
            Check(adapter.ActiveMode == TaskbarMode.Blur, "延迟恢复前应处于模糊模式");
            views[^1].Write(20, TaskbarXamlSession.BlurUnavailable);
            adapter.RunKeepAliveForTests();
            pumpUntil(() => adapter.WaitForPendingXamlFallbackForTests().IsCompleted, "等待模糊恢复超时");
            var guard = new BingLan.Core.Taskbar.TaskbarXamlGuardStore(guardPath);
            var retained = File.Exists(checkpoint) && guard.Load().PendingAttempt?.ExplorerPid == explorerPid;
            views[^1].Write(12, 0);
            views[^1].Write(16, 1);
            Check(retained, "恢复超时后应同时保留恢复记录和未确认的崩溃保护记录");
            var confirmed = adapter.ApplyAsync(TaskbarMode.SystemDefault);
            pumpUntil(() => confirmed.IsCompleted, "补收模糊恢复确认");
            Check(!File.Exists(checkpoint) && guard.Load().PendingAttempt is null && !adapter.IsXamlTransparentTripped,
                "同一 Explorer 补发恢复确认后应清理记录且不触发保护");
            residentPid = 0;
            var blockedBlur = adapter.ApplyAsync(TaskbarMode.Blur);
            pumpUntil(() => blockedBlur.IsCompleted, "无法重连模糊时保持系统默认完成");
            blockedBlur.GetAwaiter().GetResult();
            Check(adapter.ActiveMode == TaskbarMode.SystemDefault && connectCalls == 2
                && nonDefaultAccentCalls == 0 && adapter.Problem.Length > 0,
                "模糊无法重连时应保持系统默认并给出提示，不得调用旧模糊接口或再次加载组件");

            explorerPid++;
            explorerStart += 10_000;
            var beforeExit = adapter.ApplyAsync(TaskbarMode.Blur);
            pumpUntil(() => beforeExit.IsCompleted, "新 Explorer 启用模糊");
            Check(adapter.ActiveMode == TaskbarMode.Blur, "退出前应处于模糊模式");
            views[^1].Write(20, TaskbarXamlSession.BlurUnavailable);
            adapter.RunKeepAliveForTests();
            pumpUntil(() => adapter.WaitForPendingXamlFallbackForTests().IsCompleted, "等待 Explorer 退出前恢复超时");
            views[^1].Dispose();
            mappings[^1].Dispose();
            explorerPid++;
            explorerStart += 10_000;
            var afterExit = adapter.ApplyAsync(TaskbarMode.Transparent);
            pumpUntil(() => afterExit.IsCompleted, "恢复未确认时 Explorer 退出后检查保护");
            Check(adapter.IsXamlTransparentTripped && guard.Load().TrippedFingerprintKey == fingerprint.ToKey()
                && adapter.ActiveMode == TaskbarMode.SystemDefault && connectCalls == 3,
                "恢复超时后 Explorer 退出必须持久化熔断并阻止再次加载");
        }
        finally
        {
            foreach (var view in views) view.Dispose();
            foreach (var mapping in mappings) mapping.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestTaskbarAdapterXamlFailFastZeroCrashLoop(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tb-xaml-failfast-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var cp = Path.Combine(temp, "taskbar-recovery.json");
            var guardPath = BingLan.Core.Taskbar.TaskbarXamlGuardStore.PathForDataDirectory(temp);
            uint explorerPid = 3001;
            long explorerStart = 500_000;
            nint taskbarHandle = 9001;
            var aliveExplorers = new HashSet<uint> { explorerPid };
            var explorerStarts = new Dictionary<uint, long> { [explorerPid] = explorerStart };
            var connectCalls = 0;
            var rebindCalls = 0;
            var failFastMode = true;
            var residentReachable = true;
            var rebindFails = false;
            var residentExplorers = new HashSet<uint>();
            var nowTicks = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc).Ticks;
            var fp = new BingLan.Core.Taskbar.TaskbarXamlFingerprint(26100, 3912, "10.0.26100.3912", "10.0.10011.16384", "DEADBEEF");
            var openMappings = new List<System.IO.MemoryMappedFiles.MemoryMappedFile>();
            var openViews = new List<System.IO.MemoryMappedFiles.MemoryMappedViewAccessor>();

            // Stands in for the component inside Explorer taking a session: one armed target,
            // given back when the host stops requesting it.
            void SimulateAttach(string mappingName)
            {
                var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(mappingName);
                var view = mmf.CreateViewAccessor(0, 32);
                openMappings.Add(mmf);
                openViews.Add(view);
                view.Write(12, 1); // activeTargets = 1
                _ = Task.Run(() =>
                {
                    try
                    {
                        while (view.ReadInt32(8) == 1) Thread.Sleep(10);
                        view.Write(12, 0);
                        view.Write(16, 1); // stopped = 1 (restored)
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                });
            }

            TaskbarPlatformOps CreateOps(int hostPid) => new()
            {
                GetAutoHide = () => false,
                SetAutoHide = _ => true,
                HasTaskbarWindow = () => true,
                ReadTaskbarIdentity = () => (taskbarHandle, explorerPid),
                IsTaskbarResponsive = () => true,
                IsProcessRunning = pid => aliveExplorers.Contains(pid),
                ReadExplorerStartUtcTicks = pid => explorerStarts.TryGetValue(pid, out var start) ? start : null,
                ReadXamlFingerprint = _ => fp,
                CanRebindXamlResident = pid => residentReachable && residentExplorers.Contains(pid),
                IsXamlComponentLoaded = _ => false,
                RebindXamlResident = (pid, mappingName, _) =>
                {
                    Interlocked.Increment(ref rebindCalls);
                    var onDisk = new BingLan.Core.Taskbar.TaskbarXamlGuardStore(guardPath).Load();
                    Check(onDisk.PendingAttempt is { ExplorerPid: var pendingPid } && pendingPid == pid,
                        "重连握手之前必须已落盘 PendingAttempt");
                    if (rebindFails)
                    {
                        return unchecked((int)0x80070490);
                    }
                    SimulateAttach(mappingName);
                    return 0;
                },
                UtcNowTicks = () => nowTicks,
                CurrentHostPid = () => hostPid,
                IsSystemTransparencyEnabled = () => true,
                TryWriteSystemTransparency = _ => true,
                ReadEnvironment = _ => new BingLan.Core.Taskbar.TaskbarEnvironment(26300, false, false, true, null, 9974),
                FindTaskbars = () => [taskbarHandle],
                TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) => { error = string.Empty; return true; },
                XamlTargetWaitTimeoutForTests = TimeSpan.FromMilliseconds(300),
                ConnectXamlForTests = session =>
                {
                    Interlocked.Increment(ref connectCalls);
                    var onDisk = new BingLan.Core.Taskbar.TaskbarXamlGuardStore(guardPath).Load();
                    Check(onDisk.PendingAttempt is { ExplorerPid: var pendingPid } && pendingPid == explorerPid,
                        "调用 InitializeXamlDiagnosticsEx 之前必须已落盘 PendingAttempt");

                    if (failFastMode)
                    {
                        // Simulate immediate Explorer fail-fast death & Windows auto-restarting a new Explorer.
                        aliveExplorers.Remove(explorerPid);
                        explorerPid++;
                        explorerStart += 10_000;
                        taskbarHandle++;
                        aliveExplorers.Add(explorerPid);
                        explorerStarts[explorerPid] = explorerStart;
                        return unchecked((int)0x80004005); // E_FAIL
                    }

                    // A healthy load: the component settles into this Explorer process.
                    SimulateAttach(session.MappingName);
                    residentExplorers.Add(explorerPid);
                    return 0;
                }
            };

            try
            {
                using (var adapter1 = new TaskbarAdapter(cp, ops: CreateOps(hostPid: 7001)))
                {
                    var first = adapter1.ApplyAsync(TaskbarMode.Transparent);
                    pumpUntil(() => first.IsCompleted, "故障注入首次透明应用完成");

                    Check(connectCalls == 1, $"首次故障注入必须只调用 1 次原生连接（实际={connectCalls}）");
                    Check(adapter1.ActiveMode == TaskbarMode.SystemDefault, $"故障注入后必须保持系统默认（实际={adapter1.ActiveMode}）");
                    Check(adapter1.IsXamlTransparentTripped, "故障注入后熔断标记必须为 true");

                    // Subsequent ApplyAsync(Transparent) calls 0 additional times.
                    var second = adapter1.ApplyAsync(TaskbarMode.Transparent);
                    pumpUntil(() => second.IsCompleted, "同实例再次申请透明完成");
                    Check(connectCalls == 1 && adapter1.ActiveMode == TaskbarMode.SystemDefault,
                        "熔断后同实例再次申请透明必须 0 次额外注入并维持系统默认");

                    // Explorer restart + KeepAlive calls 0 additional times.
                    aliveExplorers.Remove(explorerPid);
                    explorerPid++;
                    explorerStart += 10_000;
                    taskbarHandle++;
                    aliveExplorers.Add(explorerPid);
                    explorerStarts[explorerPid] = explorerStart;
                    adapter1.RunKeepAliveForTests();
                    pump();
                    Check(connectCalls == 1 && adapter1.ActiveMode == TaskbarMode.SystemDefault,
                        "熔断后 Explorer 重启必须 0 次额外注入并维持系统默认");
                }

                // New TaskbarAdapter instance (simulated restart) calls 0 additional times.
                using var adapter2 = new TaskbarAdapter(cp, ops: CreateOps(hostPid: 7002));
                var third = adapter2.ApplyAsync(TaskbarMode.Transparent);
                pumpUntil(() => third.IsCompleted, "新实例读取持久化熔断完成");
                Check(connectCalls == 1 && adapter2.ActiveMode == TaskbarMode.SystemDefault && adapter2.IsXamlTransparentTripped,
                    "新实例跨重启必须读取 taskbar-xaml-guard.json，0 次额外注入并维持系统默认");

                // Manual reset allows retry on the new Explorer PID (now healthy).
                failFastMode = false;
                Check(adapter2.ResetXamlBreakerForCurrentKey(), "手动重试应清除当前指纹熔断");
                var retried = adapter2.ApplyAsync(TaskbarMode.Transparent);
                pumpUntil(() => retried.IsCompleted, "手动重置后重试透明完成");
                Check(connectCalls == 2 && adapter2.ActiveMode == TaskbarMode.Transparent && adapter2.Problem.Length == 0,
                    "手动重置后在新 Explorer PID 上应成功启用透明");

                // Calling ApplyAsync(Transparent) while already cleanly active must be a no-op (no teardown/re-inject).
                var noop = adapter2.ApplyAsync(TaskbarMode.Transparent);
                pumpUntil(() => noop.IsCompleted, "重复 ApplyAsync(Transparent) no-op 完成");
                Check(connectCalls == 2 && adapter2.ActiveMode == TaskbarMode.Transparent,
                    "已清洁处于透明状态时再次调用 ApplyAsync(Transparent) 不得拆会话重注入");

                // Switching away and back on the SAME Explorer PID while its component cannot be
                // reached -> SystemDefault, no second load and no hand-over.
                residentReachable = false;
                var toDefault = adapter2.ApplyAsync(TaskbarMode.SystemDefault);
                pumpUntil(() => toDefault.IsCompleted, "切至系统默认完成");
                var backToTransparent = adapter2.ApplyAsync(TaskbarMode.Transparent);
                pumpUntil(() => backToTransparent.IsCompleted, "同 PID 切回透明完成");
                Check(connectCalls == 2 && rebindCalls == 0 && adapter2.ActiveMode == TaskbarMode.SystemDefault
                    && adapter2.Problem == BingLan.Core.Taskbar.TaskbarXamlGuardRules.ExplorerPidExhaustedUserMessage,
                    "组件无法重连时，同 Explorer PID 切走再切回透明不得第二次调用 InitializeXamlDiagnosticsEx，应保持系统默认并给出提示");
                residentReachable = true;

                // Restarting Explorer after ExplorerPidExhausted fallback must automatically re-enable Transparent on the new PID.
                aliveExplorers.Remove(explorerPid);
                explorerPid++;
                explorerStart += 10_000;
                taskbarHandle++;
                aliveExplorers.Add(explorerPid);
                explorerStarts[explorerPid] = explorerStart;
                adapter2.RunKeepAliveForTests();
                pumpUntil(() => adapter2.WaitForPendingXamlFallbackForTests().IsCompleted, "Explorer 重启后自动重连透明完成");
                pump();
                Check(connectCalls == 3 && adapter2.ActiveMode == TaskbarMode.Transparent && adapter2.Problem.Length == 0,
                    $"因无法重连保持系统默认后，Explorer 重启必须自动恢复透明（connectCalls={connectCalls}, mode={adapter2.ActiveMode}, problem={adapter2.Problem}）");

                // The component of this Explorer PID can be reached: switching away and back hands it
                // a new session, with no second load.
                var awayWithResident = adapter2.ApplyAsync(TaskbarMode.SystemDefault);
                pumpUntil(() => awayWithResident.IsCompleted, "组件可重连时切至系统默认完成");
                var backWithResident = adapter2.ApplyAsync(TaskbarMode.Transparent);
                pumpUntil(() => backWithResident.IsCompleted, "组件可重连时同 PID 切回透明完成");
                Check(connectCalls == 3 && rebindCalls == 1 && adapter2.ActiveMode == TaskbarMode.Transparent && adapter2.Problem.Length == 0,
                    $"组件可重连时，同 Explorer PID 切走再切回应重连为透明且不再加载（connectCalls={connectCalls}, rebindCalls={rebindCalls}, mode={adapter2.ActiveMode}, problem={adapter2.Problem}）");

                // Passing stability window + immediate Dispose must leave PendingAttempt cleared on disk (no false trip on next start).
                nowTicks += TimeSpan.FromSeconds(16).Ticks;
                adapter2.RunKeepAliveForTests();
                adapter2.Dispose();
                var afterCleanDispose = new BingLan.Core.Taskbar.TaskbarXamlGuardStore(guardPath).Load();
                Check(afterCleanDispose.PendingAttempt is null && afterCleanDispose.TrippedFingerprintKey is null,
                    "通过稳定窗口后立刻退出不得在磁盘残留未确认 PendingAttempt 或误触发熔断");

                // A restarted host takes over the component of the same Explorer PID, again without a load.
                using var adapter3 = new TaskbarAdapter(cp, ops: CreateOps(hostPid: 7003));
                var afterHostRestart = adapter3.ApplyAsync(TaskbarMode.Transparent);
                pumpUntil(() => afterHostRestart.IsCompleted, "宿主重启后重连完成");
                Check(connectCalls == 3 && rebindCalls == 2 && adapter3.ActiveMode == TaskbarMode.Transparent && adapter3.Problem.Length == 0,
                    $"宿主重启后应重连同一 Explorer PID 内的组件且不再加载（connectCalls={connectCalls}, rebindCalls={rebindCalls}, mode={adapter3.ActiveMode}, problem={adapter3.Problem}）");

                // A hand-over that fails while Explorer keeps running keeps the system default without tripping the breaker.
                rebindFails = true;
                var awayBeforeFailure = adapter3.ApplyAsync(TaskbarMode.SystemDefault);
                pumpUntil(() => awayBeforeFailure.IsCompleted, "重连失败前切至系统默认完成");
                var failedRebind = adapter3.ApplyAsync(TaskbarMode.Transparent);
                pumpUntil(() => failedRebind.IsCompleted, "重连失败回退完成");
                Check(connectCalls == 3 && rebindCalls == 3 && adapter3.ActiveMode == TaskbarMode.SystemDefault
                    && !adapter3.IsXamlTransparentTripped
                    && adapter3.Problem == BingLan.Core.Taskbar.TaskbarXamlGuardRules.ExplorerPidExhaustedUserMessage,
                    $"重连失败且 Explorer 仍在时应保持系统默认、不熔断、不加载（connectCalls={connectCalls}, rebindCalls={rebindCalls}, mode={adapter3.ActiveMode}, tripped={adapter3.IsXamlTransparentTripped}, problem={adapter3.Problem}）");
                var afterFailedRebind = new BingLan.Core.Taskbar.TaskbarXamlGuardStore(guardPath).Load();
                Check(afterFailedRebind.PendingAttempt is null && afterFailedRebind.TrippedFingerprintKey is null,
                    "重连失败后不得残留 PendingAttempt 或熔断键");
            }
            finally
            {
                foreach (var view in openViews) view.Dispose();
                foreach (var mmf in openMappings) mmf.Dispose();
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestTaskbarAdapterSmartHideCompetitorRestoresAutoHide(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tb-smarthide-comp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var restoreSucceeds in new[] { true, false })
            {
                var cp = Path.Combine(temp, $"comp-{restoreSucceeds}.json");
                var autoHideState = false;
                var setFalseCalls = 0;
                var accentCalls = 0;
                string? competitor = null;

                var ops = new TaskbarPlatformOps
                {
                    GetAutoHide = () => Volatile.Read(ref autoHideState),
                    SetAutoHide = value =>
                    {
                        if (!value)
                        {
                            Interlocked.Increment(ref setFalseCalls);
                            if (!restoreSucceeds) return false;
                        }
                        Volatile.Write(ref autoHideState, value);
                        return true;
                    },
                    HasTaskbarWindow = () => true,
                    ReadTaskbarIdentity = () => ((nint)100, 200u),
                    IsSystemTransparencyEnabled = () => true,
                    TryWriteSystemTransparency = _ => true,
                    ReadEnvironment = look => new BingLan.Core.Taskbar.TaskbarEnvironment(
                        26300, false, false, true, look ? Volatile.Read(ref competitor) : null, 9974),
                    FindTaskbars = () => [(nint)100],
                    TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) =>
                    {
                        Interlocked.Increment(ref accentCalls);
                        error = string.Empty;
                        return true;
                    }
                };

                using var adapter = new TaskbarAdapter(cp, ops: ops);
                var applyTask = adapter.ApplyAsync(TaskbarMode.SmartHide);
                pumpUntil(() => applyTask.IsCompleted, "SmartHide 应用完成");
                Check(adapter.ActiveMode == TaskbarMode.SmartHide && Volatile.Read(ref autoHideState) && File.Exists(cp),
                    "SmartHide 应开启自动隐藏并写入检查点");

                // Competitor tool starts; KeepAlive tick 10 detects it.
                Volatile.Write(ref competitor, "TranslucentTB");
                adapter.RunKeepAliveForTests(forceTickCount: 9);
                pumpUntil(() => adapter.WaitForPendingRollbackForTests().IsCompleted, "竞品让出恢复完成");
                pump();

                Check(Volatile.Read(ref setFalseCalls) >= 1, "SmartHide 期间检测到竞品必须调用 SetAutoHide(false) 还原自动隐藏");
                Check(Volatile.Read(ref accentCalls) == 0, "SmartHide 让出不得触碰竞品的任务栏外观（WCA accent）");
                Check(adapter.ActiveMode == TaskbarMode.SystemDefault, "让出后应切回 SystemDefault");
                if (restoreSucceeds)
                {
                    Check(!Volatile.Read(ref autoHideState) && !File.Exists(cp),
                        "还原成功时应关闭自动隐藏并删除检查点");
                }
                else
                {
                    Check(File.Exists(cp) && adapter.Problem.Contains("等待任务栏恢复确认", StringComparison.Ordinal),
                        "还原失败时必须保留检查点并提示等待恢复确认，不得悄悄删掉检查点");
                }
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestTaskbarAdapterXamlCleanCancelDuringConnectDoesNotFalseTrip(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tb-xaml-cancel-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var cp = Path.Combine(temp, "taskbar-recovery.json");
            var guardPath = BingLan.Core.Taskbar.TaskbarXamlGuardStore.PathForDataDirectory(temp);
            uint explorerPid = 5101;
            long explorerStart = 700_000;
            nint taskbarHandle = 9601;
            var fp = new BingLan.Core.Taskbar.TaskbarXamlFingerprint(26100, 3912, "10.0.26100.3912", "10.0.10011.16384", "1234ABCD");
            using var connectEntered = new ManualResetEventSlim();

            var ops = new TaskbarPlatformOps
            {
                GetAutoHide = () => false,
                SetAutoHide = _ => true,
                HasTaskbarWindow = () => true,
                ReadTaskbarIdentity = () => (taskbarHandle, explorerPid),
                IsTaskbarResponsive = () => true,
                IsProcessRunning = pid => pid == explorerPid,
                ReadExplorerStartUtcTicks = pid => pid == explorerPid ? explorerStart : null,
                ReadXamlFingerprint = _ => fp,
                CanRebindXamlResident = _ => false,
                IsXamlComponentLoaded = _ => false,
                UtcNowTicks = () => new DateTime(2026, 12, 7, 13, 0, 0, DateTimeKind.Utc).Ticks,
                CurrentHostPid = () => 7300,
                IsSystemTransparencyEnabled = () => true,
                TryWriteSystemTransparency = _ => true,
                ReadEnvironment = _ => new BingLan.Core.Taskbar.TaskbarEnvironment(26300, false, false, true, null, 9974),
                FindTaskbars = () => [taskbarHandle],
                TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) => { error = string.Empty; return true; },
                ConnectXamlForTests = session =>
                {
                    connectEntered.Set();
                    using var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(session.MappingName);
                    using var view = mmf.CreateViewAccessor(0, 32);
                    var deadline = DateTime.UtcNow.AddSeconds(3);
                    while (view.ReadInt32(8) == 1 && DateTime.UtcNow < deadline)
                    {
                        Thread.Sleep(10);
                    }
                    // Simulate Tap::SetSite returning HRESULT_FROM_WIN32(ERROR_CANCELLED) on clean RequestStop().
                    return unchecked((int)0x800704C7);
                }
            };

            using var adapter = new TaskbarAdapter(cp, ops: ops);
            var applyTransparent = adapter.ApplyAsync(TaskbarMode.Transparent);
            pumpUntil(() => connectEntered.IsSet, "原生 XAML 连接已进入");

            // User switches to SystemDefault while StartAsync is in flight (Explorer stays healthy).
            var switchToDefault = adapter.ApplyAsync(TaskbarMode.SystemDefault);
            pumpUntil(() => switchToDefault.IsCompleted && applyTransparent.IsCompleted, "切回系统默认完成");
            pump();

            Check(!adapter.IsXamlTransparentTripped,
                "正常切换模式取消连接且 Explorer 存活时不得误触发持久化 XAML 熔断");
            Check(adapter.ActiveMode == TaskbarMode.SystemDefault, "切换后应处于 SystemDefault");
            var onDisk = new BingLan.Core.Taskbar.TaskbarXamlGuardStore(guardPath).Load();
            Check(onDisk.TrippedFingerprintKey is null && onDisk.PendingAttempt is null,
                "正常取消连接后磁盘上既不得有 TrippedFingerprintKey 也不得残留 PendingAttempt");
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestTaskbarAdapterXamlExplorerExitWithinStabilityWindowTripsWithoutReconnect(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tb-xaml-stab-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var cp = Path.Combine(temp, "taskbar-recovery.json");
            uint explorerPid = 4001;
            long explorerStart = 600_000;
            nint taskbarHandle = 9501;
            var aliveExplorers = new HashSet<uint> { explorerPid };
            var explorerStarts = new Dictionary<uint, long> { [explorerPid] = explorerStart };
            var connectCalls = 0;
            var nowTicks = new DateTime(2026, 12, 7, 11, 0, 0, DateTimeKind.Utc).Ticks;
            var fp = new BingLan.Core.Taskbar.TaskbarXamlFingerprint(26100, 3912, "10.0.26100.3912", "10.0.10011.16384", "CAFEBABE");
            var openMappings = new List<System.IO.MemoryMappedFiles.MemoryMappedFile>();
            var openViews = new List<System.IO.MemoryMappedFiles.MemoryMappedViewAccessor>();

            var ops = new TaskbarPlatformOps
            {
                GetAutoHide = () => false,
                SetAutoHide = _ => true,
                HasTaskbarWindow = () => true,
                ReadTaskbarIdentity = () => (taskbarHandle, explorerPid),
                IsTaskbarResponsive = () => true,
                IsProcessRunning = pid => aliveExplorers.Contains(pid),
                ReadExplorerStartUtcTicks = pid => explorerStarts.TryGetValue(pid, out var start) ? start : null,
                ReadXamlFingerprint = _ => fp,
                CanRebindXamlResident = _ => false,
                IsXamlComponentLoaded = _ => false,
                UtcNowTicks = () => nowTicks,
                CurrentHostPid = () => 7100,
                IsSystemTransparencyEnabled = () => true,
                TryWriteSystemTransparency = _ => true,
                ReadEnvironment = _ => new BingLan.Core.Taskbar.TaskbarEnvironment(26300, false, false, true, null, 9974),
                FindTaskbars = () => [taskbarHandle],
                TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) => { error = string.Empty; return true; },
                ConnectXamlForTests = session =>
                {
                    Interlocked.Increment(ref connectCalls);
                    var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(session.MappingName);
                    var view = mmf.CreateViewAccessor(0, 32);
                    openMappings.Add(mmf);
                    openViews.Add(view);
                    view.Write(12, 1);
                    return 0;
                }
            };

            try
            {
                using var adapter = new TaskbarAdapter(cp, ops: ops);
                var apply = adapter.ApplyAsync(TaskbarMode.Transparent);
                pumpUntil(() => apply.IsCompleted, "初始透明启用完成");
                Check(connectCalls == 1 && adapter.ActiveMode == TaskbarMode.Transparent, "初始透明应成功激活");

                // Explorer crashes 3s after injection and a new Explorer PID 4002 immediately starts.
                nowTicks += TimeSpan.FromSeconds(3).Ticks;
                aliveExplorers.Remove(4001);
                explorerPid = 4002;
                explorerStart = 610_000;
                taskbarHandle = 9502;
                aliveExplorers.Add(explorerPid);
                explorerStarts[explorerPid] = explorerStart;

                adapter.RunKeepAliveForTests();
                pumpUntil(() => adapter.WaitForPendingXamlFallbackForTests().IsCompleted, "稳定窗口内 Explorer 退出触发回退完成");
                pump();

                Check(connectCalls == 1, $"15 秒稳定窗口内 Explorer 退出不得重连新 PID（实际注入次数={connectCalls}）");
                Check(adapter.ActiveMode == TaskbarMode.SystemDefault && adapter.IsXamlTransparentTripped,
                    "15 秒稳定窗口内 Explorer 退出必须立即熔断并保持系统默认");
            }
            finally
            {
                foreach (var view in openViews) view.Dispose();
                foreach (var mmf in openMappings) mmf.Dispose();
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestTaskbarAdapterXamlGuardFailClosedRetryAndNullStartTime(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tb-xaml-p2p3-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            // (1) Same Explorer PID tripped without Explorer restart: ResetXamlBreakerForCurrentKeyAsync clears trip,
            // next Transparent apply reports RetryClearedAwaitingExplorerRestartUserMessage (0 extra native calls),
            // and restarting Explorer afterwards automatically resumes Transparent.
            var samePidDir = Path.Combine(temp, "same-pid-retry");
            Directory.CreateDirectory(samePidDir);
            var cp1 = Path.Combine(samePidDir, "taskbar-recovery.json");
            uint explorerPid = 8101;
            long explorerStart = 910_000;
            nint taskbarHandle = 9801;
            var aliveExplorers = new HashSet<uint> { explorerPid };
            var explorerStarts = new Dictionary<uint, long?> { [explorerPid] = explorerStart };
            var connectCalls = 0;
            var failConnect = true;
            var nowTicks = new DateTime(2026, 12, 7, 14, 0, 0, DateTimeKind.Utc).Ticks;
            var fp = new BingLan.Core.Taskbar.TaskbarXamlFingerprint(26100, 3912, "10.0.26100.3912", "2609.12001.100.0+10.0.10011.16384", "AABBCCDD");
            var openMappings = new List<System.IO.MemoryMappedFiles.MemoryMappedFile>();
            var openViews = new List<System.IO.MemoryMappedFiles.MemoryMappedViewAccessor>();

            var ops = new TaskbarPlatformOps
            {
                GetAutoHide = () => false,
                SetAutoHide = _ => true,
                HasTaskbarWindow = () => true,
                ReadTaskbarIdentity = () => (taskbarHandle, explorerPid),
                IsTaskbarResponsive = () => true,
                IsProcessRunning = pid => aliveExplorers.Contains(pid),
                ReadExplorerStartUtcTicks = pid => explorerStarts.TryGetValue(pid, out var start) ? start : null,
                ReadXamlFingerprint = _ => fp,
                CanRebindXamlResident = _ => false,
                IsXamlComponentLoaded = _ => false,
                UtcNowTicks = () => nowTicks,
                CurrentHostPid = () => 7400,
                IsSystemTransparencyEnabled = () => true,
                TryWriteSystemTransparency = _ => true,
                ReadEnvironment = _ => new BingLan.Core.Taskbar.TaskbarEnvironment(26300, false, false, true, null, 9974),
                FindTaskbars = () => [taskbarHandle],
                TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) => { error = string.Empty; return true; },
                XamlTargetWaitTimeoutForTests = TimeSpan.FromMilliseconds(300),
                ConnectXamlForTests = session =>
                {
                    Interlocked.Increment(ref connectCalls);
                    if (failConnect)
                    {
                        return unchecked((int)0x80004005); // Explorer stays alive while connect fails
                    }

                    var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(session.MappingName);
                    var view = mmf.CreateViewAccessor(0, 32);
                    openMappings.Add(mmf);
                    openViews.Add(view);
                    view.Write(12, 1);
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            while (view.ReadInt32(8) == 1) Thread.Sleep(10);
                            view.Write(12, 0);
                            view.Write(16, 1);
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                    });
                    return 0;
                }
            };

            try
            {
                using var adapter = new TaskbarAdapter(cp1, ops: ops);
                var first = adapter.ApplyAsync(TaskbarMode.Transparent);
                pumpUntil(() => first.IsCompleted, "同 PID 首次连接失败回退完成");
                Check(connectCalls == 1 && adapter.ActiveMode == TaskbarMode.SystemDefault && adapter.IsXamlTransparentTripped,
                    "连接失败后应触发熔断并保持系统默认");
                Check(adapter.Problem == BingLan.Core.Taskbar.TaskbarXamlGuardRules.TrippedUserMessage,
                    $"熔断提示应使用更新后的准确文案（实际={adapter.Problem}）");

                // Click retry while Explorer has NOT restarted -> breaker clears, but PID cap still applies.
                failConnect = false;
                var resetTask = adapter.ResetXamlBreakerForCurrentKeyAsync();
                pumpUntil(() => resetTask.IsCompleted, "异步清除熔断完成");
                var resetOutcome = resetTask.GetAwaiter().GetResult();
                Check(resetOutcome.Cleared && resetOutcome.CurrentExplorerPidExhausted && !resetOutcome.BlockedByFutureSchema,
                    "Explorer 未重启且组件无法重连时，手动重试应回报已清除但当前 Explorer 不可用");

                var reapplySamePid = adapter.ApplyAsync(TaskbarMode.Transparent);
                pumpUntil(() => reapplySamePid.IsCompleted, "同 PID 重试应用完成");
                Check(connectCalls == 1 && adapter.ActiveMode == TaskbarMode.SystemDefault && !adapter.IsXamlTransparentTripped,
                    "同 PID 手动重试后不得再次调用 InitializeXamlDiagnosticsEx，应保持系统默认且不再显示熔断状态");
                Check(adapter.Problem == BingLan.Core.Taskbar.TaskbarXamlGuardRules.RetryClearedAwaitingExplorerRestartUserMessage,
                    $"同 PID 重试后应给出清晰等待 Explorer 重启提示（实际={adapter.Problem}）");

                // Explorer restarts -> automatically resumes Transparent.
                aliveExplorers.Remove(explorerPid);
                explorerPid++;
                explorerStart += 10_000;
                taskbarHandle++;
                aliveExplorers.Add(explorerPid);
                explorerStarts[explorerPid] = explorerStart;
                adapter.RunKeepAliveForTests();
                pumpUntil(() => adapter.WaitForPendingXamlFallbackForTests().IsCompleted, "Explorer 重启后自动恢复透明完成");
                pump();
                Check(connectCalls == 2 && adapter.ActiveMode == TaskbarMode.Transparent && adapter.Problem.Length == 0,
                    $"Explorer 重启后应自动恢复透明（connectCalls={connectCalls}, mode={adapter.ActiveMode}, problem={adapter.Problem}）");

                // (2) Transient null from ReadExplorerStartUtcTicks on live Explorer MUST NOT false-trip.
                nowTicks += TimeSpan.FromSeconds(5).Ticks;
                explorerStarts[explorerPid] = null;
                adapter.RunKeepAliveForTests();
                pump();
                Check(adapter.ActiveMode == TaskbarMode.Transparent && !adapter.IsXamlTransparentTripped,
                    "存活 Explorer 的瞬时 null 启动时间不得误触发熔断保持系统默认");

                // Start-time read recovers past 15s -> confirms stability cleanly.
                explorerStarts[explorerPid] = explorerStart;
                nowTicks += TimeSpan.FromSeconds(12).Ticks;
                adapter.RunKeepAliveForTests();
                pump();
                Check(adapter.ActiveMode == TaskbarMode.Transparent && !adapter.IsXamlTransparentTripped,
                    "启动时间恢复后应保持透明并完成稳定确认");
            }
            finally
            {
                foreach (var view in openViews) view.Dispose();
                foreach (var mmf in openMappings) mmf.Dispose();
            }

            // (3) Corrupt vs FutureSchema taskbar-xaml-guard.json on TaskbarAdapter.
            var corruptDir = Path.Combine(temp, "corrupt-adapter");
            Directory.CreateDirectory(corruptDir);
            var corruptCp = Path.Combine(corruptDir, "taskbar-recovery.json");
            var corruptGuard = BingLan.Core.Taskbar.TaskbarXamlGuardStore.PathForDataDirectory(corruptDir);
            File.WriteAllText(corruptGuard, "{corrupt");
            var corruptConnects = 0;
            var corruptOps = new TaskbarPlatformOps
            {
                GetAutoHide = () => false,
                SetAutoHide = _ => true,
                HasTaskbarWindow = () => true,
                ReadTaskbarIdentity = () => ((nint)9901, 8201u),
                IsTaskbarResponsive = () => true,
                IsProcessRunning = pid => pid == 8201u,
                ReadExplorerStartUtcTicks = _ => 920_000,
                ReadXamlFingerprint = _ => fp,
                CanRebindXamlResident = _ => false,
                IsXamlComponentLoaded = _ => false,
                UtcNowTicks = () => nowTicks,
                CurrentHostPid = () => 7401,
                IsSystemTransparencyEnabled = () => true,
                TryWriteSystemTransparency = _ => true,
                ReadEnvironment = _ => new BingLan.Core.Taskbar.TaskbarEnvironment(26300, false, false, true, null, 9974),
                FindTaskbars = () => [(nint)9901],
                TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) => { error = string.Empty; return true; },
                ConnectXamlForTests = _ => { Interlocked.Increment(ref corruptConnects); return 0; }
            };
            using (var corruptAdapter = new TaskbarAdapter(corruptCp, ops: corruptOps))
            {
                var applyCorrupt = corruptAdapter.ApplyAsync(TaskbarMode.Transparent);
                pumpUntil(() => applyCorrupt.IsCompleted, "损坏保护记录保持系统默认完成");
                Check(corruptConnects == 0 && corruptAdapter.ActiveMode == TaskbarMode.SystemDefault && corruptAdapter.CanRetryXamlTransparent,
                    "损坏保护记录必须 fail-closed 保持系统默认（0 次注入）且允许手动重试恢复");
                Check(File.ReadAllText(corruptGuard) == "{corrupt", "回退期间不得覆盖损坏文件");

                var recoverTask = corruptAdapter.ResetXamlBreakerForCurrentKeyAsync();
                pumpUntil(() => recoverTask.IsCompleted, "恢复损坏保护记录完成");
                Check(recoverTask.GetAwaiter().GetResult().Cleared && File.Exists(corruptGuard + ".corrupt"),
                    "手动重试应将损坏文件移至 .corrupt 并重建干净保护记录");
            }

            var futureDir = Path.Combine(temp, "future-adapter");
            Directory.CreateDirectory(futureDir);
            var futureCp = Path.Combine(futureDir, "taskbar-recovery.json");
            var futureGuard = BingLan.Core.Taskbar.TaskbarXamlGuardStore.PathForDataDirectory(futureDir);
            const string futureJson = """{"SchemaVersion":99}""";
            File.WriteAllText(futureGuard, futureJson);
            using (var futureAdapter = new TaskbarAdapter(futureCp, ops: corruptOps))
            {
                var applyFuture = futureAdapter.ApplyAsync(TaskbarMode.Transparent);
                pumpUntil(() => applyFuture.IsCompleted, "未来版本保护记录保持系统默认完成");
                Check(corruptConnects == 0 && futureAdapter.ActiveMode == TaskbarMode.SystemDefault && !futureAdapter.CanRetryXamlTransparent,
                    "未来 SchemaVersion 必须 fail-closed 保持系统默认（0 次注入）且不得显示重试按钮");
                var futureReset = futureAdapter.ResetXamlBreakerForCurrentKeyAsync();
                pumpUntil(() => futureReset.IsCompleted, "未来版本保护记录拒绝重置完成");
                var futureOutcome = futureReset.GetAwaiter().GetResult();
                Check(!futureOutcome.Cleared && futureOutcome.BlockedByFutureSchema && File.ReadAllText(futureGuard) == futureJson,
                    "未来 SchemaVersion 拒绝覆盖并原样保留文件");
            }

            // (4) ReadTaskbarModuleVersion returns "none" on empty root and resolves real SystemApps\Client.Core + System32 on host.
            var emptyWinDir = Path.Combine(temp, "fake-windows");
            Directory.CreateDirectory(emptyWinDir);
            Check(TaskbarAdapter.ReadTaskbarModuleVersion(emptyWinDir) == "none",
                "空 Windows 目录应返回 none");
            var realModuleVer = TaskbarAdapter.ReadTaskbarModuleVersion(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            Check(!string.IsNullOrWhiteSpace(realModuleVer) && realModuleVer != "none",
                $"真实 Windows 目录应读出任务栏模块版本（实际={realModuleVer}）");
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static void TestBackgroundWinEventPumpRetiringThreadDoesNotConsumeNewThreadQueue()
    {
        using var pump = new BackgroundWinEventPump(TimeSpan.FromMilliseconds(50));
        var sub1 = pump.Subscribe(
            DockNativeMethods.EventSystemForeground,
            DockNativeMethods.EventSystemForeground,
            static m => m.ChildId == 0,
            static _ => { });
        Check(sub1.IsActive, "首个订阅应成功激活");
        var firstTid = pump.CurrentThreadManagedIdForTests;
        Check(firstTid is > 0, "首个泵线程应已运行");

        var releaseOldThread = new ManualResetEventSlim(false);
        pump.BlockCurrentPumpForTests(releaseOldThread);

        // Trigger Unsubscribe + StopThreadLocked(50ms timeout) while old thread stays blocked past CommandTimeout.
        _ = Task.Run(() =>
        {
            Thread.Sleep(2400);
            releaseOldThread.Set();
        });
        sub1.Dispose();

        // Immediately subscribe on a fresh successor pump thread while the old thread is still retiring.
        var sub2 = pump.Subscribe(
            DockNativeMethods.EventSystemForeground,
            DockNativeMethods.EventSystemForeground,
            static m => m.ChildId == 0,
            static _ => { });
        try
        {
            var secondTid = pump.CurrentThreadManagedIdForTests;
            Check(sub2.IsActive && pump.IsRunning && pump.ActiveHookCount == 1,
                "旧线程超时退役期间的新订阅必须成功落到新线程并激活");
            Check(secondTid is > 0 && secondTid != firstTid,
                $"新订阅应运行在独立新线程（old={firstTid}, new={secondTid}）");

            // Wait for old retiring thread to finish its finally block, then verify sub2 survives intact.
            Check(releaseOldThread.Wait(TimeSpan.FromSeconds(5)), "旧线程释放门应在超时内触发");
            Thread.Sleep(150);
            Check(sub2.IsActive && pump.IsRunning && pump.ActiveHookCount == 1,
                "退役旧线程退出收尾后不得影响新线程队列或卸载新订阅");
        }
        finally
        {
            releaseOldThread.Set();
            sub2.Dispose();
        }
    }

    private static void TestTaskbarAdapterSystemDefaultLazyFingerprintAndPendingReconcile(
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tb-lazy-fp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var fp = new BingLan.Core.Taskbar.TaskbarXamlFingerprint(26300, 9974, "10.0.26300.9974", "2609.12001.100.0+10.0.10011.16384", "AABBCCDD");
            var fpKey = fp.ToKey();
            var nowTicks = new DateTime(2026, 12, 9, 9, 30, 0, DateTimeKind.Utc).Ticks;

            // Case 1: SystemDefault with NO residual PendingAttempt -> 0 competitor scans and 0 SHA-256 fingerprint reads.
            var cleanDir = Path.Combine(temp, "clean");
            Directory.CreateDirectory(cleanDir);
            var cleanCompetitorScans = 0;
            var cleanFingerprintReads = 0;
            var cleanOps = new TaskbarPlatformOps
            {
                GetAutoHide = () => false,
                SetAutoHide = _ => true,
                HasTaskbarWindow = () => true,
                ReadTaskbarIdentity = () => (9901, 8201),
                IsTaskbarResponsive = () => true,
                IsProcessRunning = _ => true,
                ReadExplorerStartUtcTicks = _ => 920_000,
                ReadXamlFingerprint = _ =>
                {
                    Interlocked.Increment(ref cleanFingerprintReads);
                    return fp;
                },
                UtcNowTicks = () => nowTicks,
                CurrentHostPid = () => 7501,
                IsSystemTransparencyEnabled = () => true,
                TryWriteSystemTransparency = _ => true,
                ReadEnvironment = lookForCompetitors =>
                {
                    if (lookForCompetitors) Interlocked.Increment(ref cleanCompetitorScans);
                    return new BingLan.Core.Taskbar.TaskbarEnvironment(26300, false, false, true, null, 9974);
                },
                FindTaskbars = () => [9901],
                TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) => { error = string.Empty; return true; }
            };
            using (var cleanAdapter = new TaskbarAdapter(
                Path.Combine(cleanDir, "taskbar-recovery.json"),
                ops: cleanOps))
            {
                var applyTask = cleanAdapter.ApplyAsync(TaskbarMode.SystemDefault);
                pumpUntil(() => applyTask.IsCompleted, "SystemDefault 启动应用应完成");
                applyTask.GetAwaiter().GetResult();
                pump();
                Check(Volatile.Read(ref cleanCompetitorScans) == 0,
                    $"SystemDefault 启动不应扫描竞品进程（实际 {cleanCompetitorScans}）");
                Check(Volatile.Read(ref cleanFingerprintReads) == 0,
                    $"无残留 PendingAttempt 且为 SystemDefault 时不应计算 XAML 指纹（实际 {cleanFingerprintReads}）");
                Check(!cleanAdapter.IsXamlTransparentTripped, "干净状态下不应误熔断");
            }

            // Case 2: SystemDefault WITH residual PendingAttempt in taskbar-xaml-guard.json -> MUST compute fingerprint and trip.
            var pendingDir = Path.Combine(temp, "pending");
            Directory.CreateDirectory(pendingDir);
            var guardPath = BingLan.Core.Taskbar.TaskbarXamlGuardStore.PathForDataDirectory(pendingDir);
            var seedStore = new BingLan.Core.Taskbar.TaskbarXamlGuardStore(guardPath);
            Check(seedStore.TryRecordPreInjectionAttempt(
                new BingLan.Core.Taskbar.TaskbarXamlPendingAttempt(fpKey, 8202, 921_000, 7500, nowTicks - 5_000),
                out _), "应先写入残留 PendingAttempt");

            var pendingCompetitorScans = 0;
            var pendingFingerprintReads = 0;
            var pendingOps = new TaskbarPlatformOps
            {
                GetAutoHide = () => false,
                SetAutoHide = _ => true,
                HasTaskbarWindow = () => true,
                ReadTaskbarIdentity = () => (9902, 8203), // Explorer PID changed -> exited during pending attempt
                IsTaskbarResponsive = () => true,
                IsProcessRunning = pid => pid == 8203,
                ReadExplorerStartUtcTicks = pid => pid == 8203 ? 922_000 : null,
                ReadXamlFingerprint = _ =>
                {
                    Interlocked.Increment(ref pendingFingerprintReads);
                    return fp;
                },
                UtcNowTicks = () => nowTicks,
                CurrentHostPid = () => 7502,
                IsSystemTransparencyEnabled = () => true,
                TryWriteSystemTransparency = _ => true,
                ReadEnvironment = lookForCompetitors =>
                {
                    if (lookForCompetitors) Interlocked.Increment(ref pendingCompetitorScans);
                    return new BingLan.Core.Taskbar.TaskbarEnvironment(26300, false, false, true, null, 9974);
                },
                FindTaskbars = () => [9902],
                TrySetAccent = (IReadOnlyList<nint> _, int _, out string error) => { error = string.Empty; return true; }
            };
            using (var pendingAdapter = new TaskbarAdapter(
                Path.Combine(pendingDir, "taskbar-recovery.json"),
                ops: pendingOps))
            {
                var applyTask = pendingAdapter.ApplyAsync(TaskbarMode.SystemDefault);
                pumpUntil(() => applyTask.IsCompleted, "含残留 PendingAttempt 的 SystemDefault 启动应用应完成");
                applyTask.GetAwaiter().GetResult();
                pump();
                Check(Volatile.Read(ref pendingCompetitorScans) == 0,
                    $"SystemDefault 启动仍不应扫描竞品进程（实际 {pendingCompetitorScans}）");
                Check(Volatile.Read(ref pendingFingerprintReads) == 1,
                    $"存在残留 PendingAttempt 时启动必须计算指纹完成核对（实际 {pendingFingerprintReads}）");
                Check(pendingAdapter.IsXamlTransparentTripped,
                    "存在残留 PendingAttempt 时核对后必须立即进入熔断状态");
                var verifyStore = new BingLan.Core.Taskbar.TaskbarXamlGuardStore(guardPath);
                Check(verifyStore.TryLoad(out var persisted)
                    && persisted.PendingAttempt is null
                    && BingLan.Core.Taskbar.TaskbarXamlGuardRules.IsTrippedForKey(persisted, fpKey),
                    "熔断结果与清理后的 PendingAttempt 必须持久化落盘");
            }
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, true);
            }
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
