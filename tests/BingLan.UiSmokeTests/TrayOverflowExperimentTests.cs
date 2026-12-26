using BingLan.App.Taskbar;
using BingLan.App.Interop;
using BingLan.App;
using BingLan.App.Tray;
using BingLan.App.Services;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

internal static class TrayOverflowExperimentTests
{
    internal static int ReadLiveSnapshot()
    {
        var read = TrayReader.ReadSnapshotAsync().WaitAsync(TrayReader.OperationTimeout).GetAwaiter().GetResult();
        if (read is null)
        {
            Console.Error.WriteLine("Tray snapshot unavailable.");
            return 1;
        }
        var snapshot = read.Entries;
        var taskbar = snapshot.Where(entry => entry.Source == "taskbar").ToArray();
        var msaa = taskbar.Count(entry => entry.Identity.RuntimeId.StartsWith("msaa.", StringComparison.Ordinal));
        var clash = taskbar.FirstOrDefault(entry => TrayIconArtwork.IsClashVergeTooltip(entry.Name));
        var weixin = taskbar.Any(entry => entry.Name.Trim().StartsWith("微信", StringComparison.Ordinal));
        Console.WriteLine($"Taskbar={taskbar.Length}; Overflow={snapshot.Length - taskbar.Length}; "
            + $"MSAA={msaa}; Clash={clash is not null}; ClashDirect={clash?.ActivationOwner is not null}; Weixin={weixin}; "
            + $"Registered={read.RegisteredIconCount}; Unmatched={read.PendingRegistrationKeys?.Length ?? 0}; "
            + $"ReadError={read.HasOverflowReadError}; NeedsHiddenIcons={read.NeedsHiddenIcons}; "
            + $"Distinct={snapshot.Select(entry => entry.Identity).Distinct().Count()}");
        return 0;
    }

    // Opt-in integration test against the user's running Clash Verge with its default tray action.
    internal static int ClashCloseToTray()
    {
        const uint wmClose = 0x0010;
        var entries = TrayReader.RefreshSnapshotAsync().GetAwaiter().GetResult();
        var entry = entries?.SingleOrDefault(item => TrayIconArtwork.IsClashVergeTooltip(item.Name));
        if (entry?.ActivationOwner is not { } owner
            || !TrayPanelWindow.UsesClashVergeMainWindowAction(owner.ExecutablePath)
            || TrayPanelWindow.FindClashVergeMainWindow(owner.ProcessId) is not { } window
            || NativeMethods.IsWindowVisible(window))
        {
            Console.Error.WriteLine("请先将使用默认托盘动作的 Clash Verge 2.5.10 主窗口收回托盘。");
            return 1;
        }

        using var app = System.Diagnostics.Process.GetProcessById((int)owner.ProcessId);
        for (var round = 1; round <= 3; round++)
        {
            var result = TrayReader.InvokeAsync(entry.Identity, activateApp: TrayPanelWindow.ActivateTrayAppAsync,
                displayedEntry: entry).GetAwaiter().GetResult();
            Assert(result == "invoked" && SpinWait.SpinUntil(() => NativeMethods.IsWindowVisible(window),
                TimeSpan.FromSeconds(3)), "托盘点击应显示同一 Clash 窗口");
            Assert(TrayPanelWindow.FindClashVergeMainWindow(owner.ProcessId) == window
                && DockNativeMethods.PostMessageW(window, wmClose, 0, 0), "向该窗口请求关闭");
            Assert(SpinWait.SpinUntil(() => !NativeMethods.IsWindowVisible(window),
                TimeSpan.FromSeconds(3)) && !app.HasExited, "关闭后主窗口应隐藏，原进程应继续运行");
            // Clash 2.5.10 coalesces show requests within 625 ms. Observe the hidden window through that interval.
            Assert(!SpinWait.SpinUntil(() => NativeMethods.IsWindowVisible(window), TimeSpan.FromMilliseconds(750)),
                "收回托盘后主窗口应保持隐藏");
            Console.WriteLine($"通过：第 {round} 次打开 Clash 并收回托盘");
        }
        return 0;
    }

    internal static void Run(Action pump)
    {
        ActionLifetime();
        using (var canceledTrayFallback = new CancellationTokenSource())
        {
            canceledTrayFallback.Cancel();
            Assert(!ClassicTrayOverflow.TryOpenAsync(canceledTrayFallback.Token).GetAwaiter().GetResult(),
                "取消的传统托盘回退不能展开系统面板");
            Assert(!ClassicTrayOverflow.TryCloseAsync(canceledTrayFallback.Token).GetAwaiter().GetResult(),
                "取消的收起请求不得触发传统托盘按钮");
        }
        if (!ClassicTrayOverflow.IsVisible && !ClassicTrayOverflow.IsSupported)
            Assert(ClassicTrayOverflow.TryCloseAsync(CancellationToken.None).GetAwaiter().GetResult(),
                "未展开的传统托盘应保持关闭");
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) && !ClassicTrayOverflow.IsSupported)
        {
            Assert(!ClassicTrayOverflow.TryOpenAsync(CancellationToken.None).GetAwaiter().GetResult(),
                "Win11 未识别出传统工具栏时不能调用传统托盘按钮");
        }
        var feishu = BingLan.Core.Dock.TrayAppProfile.ForExecutable("Feishu.exe")!;
        Assert(feishu.MatchesMainWindow("飞书", "Chrome_WidgetWin_1"), "飞书主窗口应匹配实测标题和窗口类");
        Assert(!feishu.MatchesMainWindow("飞书会议", "Chrome_WidgetWin_1"), "独立会议窗口应保留 Explorer 默认动作");
        Assert(!feishu.MatchesMainWindow("文档 - 飞书", "Chrome_WidgetWin_1"), "文档窗口应保留 Explorer 默认动作");
        Assert(!feishu.MatchesMainWindow("飞书", "未知窗口类"), "未知窗口类应保留 Explorer 默认动作");
        Assert(TrayIconArtwork.IsClashVergeTooltip("Clash Verge 2.5.10\n系统代理: 开启"), "Clash Verge 托盘提示应按首行确认版本");
        Assert(!TrayIconArtwork.IsClashVergeTooltip("Clash Verge 2.5.100"), "未核验的 Clash Verge 构建应保留 Explorer 默认动作");
        Assert(TrayPanelWindow.IsClashVergeMainWindow("Clash Verge", "Tauri Window"), "Clash Verge 应匹配已核验的主窗口");
        Assert(!TrayPanelWindow.IsClashVergeMainWindow("Clash Verge", "tray_icon_app"), "托盘回调窗口不能当成主窗口");
        foreach (var setting in new[] { "tray_event: null", "tray_event: main_window" })
        {
            using var config = new StringReader($"# Clash Verge Config\n{setting}\n");
            Assert(TrayPanelWindow.ReadsClashVergeMainWindowAction(config), "主窗口设置应允许直接切换");
        }
        foreach (var setting in new[] { "tray_event: tray_menu", "tray_event: system_proxy", "tray_event: tun_mode",
            "tray_event: disable", "tray_event: ~", "config:\n  tray_event: null", "", "tray_event: null\ntray_event: tray_menu" })
        {
            using var config = new StringReader(setting);
            Assert(!TrayPanelWindow.ReadsClashVergeMainWindowAction(config), "自定义或未知点击行为应交给原生托盘");
        }

        // Controlled pending work verifies the single-flight gates without issuing a native
        // toggle. Actual Explorer behavior is checked in the opt-in preview.
        using var experiment = new TrayOverflowController();
        var type = typeof(TrayOverflowController);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callField = type.GetField("_uiaCall", flags)!;
        var invoke = type.GetMethod("InvokeAsync", flags)!;
        callField.SetValue(experiment, pending.Task);
        Assert(experiment.OpenAsync().GetAwaiter().GetResult() == "pending", "未返回期间不能再次发出通知区域快捷键");

        foreach (var expectedVisible in new[] { false, true })
        {
            var request = (Task<string>)invoke.Invoke(experiment, [expectedVisible, CancellationToken.None])!;
            Assert(request.IsCompletedSuccessfully && request.Result == "pending",
                "调用未返回时，新请求应立即报告 pending，不排队执行反向切换");
            Assert(ReferenceEquals(callField.GetValue(experiment), pending.Task), "新请求不能替换未完成调用");
        }
        pending.SetResult("invoked");

        using (var toggle = new TrayOverflowController())
        {
            Assert(!toggle.OwnsPanel, "新控制器没有面板会话");
            var ownsField = type.GetField("_ownsPanel", flags)!;
            ownsField.SetValue(toggle, true);
            if (!TrayOverflowController.IsVisible)
            {
                Assert(!toggle.OwnsPanel, "原生面板未显示时控制器不应继续声称归属");
                Assert(toggle.CloseOwnedPanelAsync().GetAwaiter().GetResult(), "面板已消失时收起操作应幂等成功");
                Assert(!(bool)ownsField.GetValue(toggle)!, "幂等收起后应清除内部归属标记");
            }
        }

        var directory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "BingLan-tray-lifetime-" + Guid.NewGuid().ToString("N")));
        try
        {
            using var owner = new WidgetCoordinator(interactiveQa: true, dataDirectory: directory);
            var environment = (BingLan.App.Windows.ITopBarEnvironment)typeof(WidgetCoordinator)
                .GetField("_topBarEnvironment", flags)!.GetValue(owner)!;
            TrayPanelRefresh(owner, environment, pump);
            var partial = new TraySnapshot(1, [], HasReadableOverflow: true, PendingRegistrationKeys: ["new"]);
            var probe = new TaskCompletionSource<(uint, bool?, long?)>(TaskCreationOptions.RunContinuationsAsynchronously);
            typeof(WidgetCoordinator).GetField("_hiddenTrayProbePid", flags)!.SetValue(owner, partial.ExplorerProcessId);
            typeof(WidgetCoordinator).GetField("_hiddenTrayProbe", flags)!.SetValue(owner, probe.Task);
            var passive = environment.LoadHiddenTrayIconsAsync(0, partial, manualRetry: false, () => true, CancellationToken.None);
            probe.SetException(new TimeoutException());
            var readDeadline = DateTime.UtcNow.AddSeconds(3);
            while (!passive.IsCompleted && DateTime.UtcNow < readDeadline) pump();
            Assert(passive.IsCompletedSuccessfully && passive.Result.NeedsRetry,
                "已读到部分图标但探测超时时应保留手动加载入口");
            var controller = new TrayOverflowController();
            var cleanupCall = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            callField.SetValue(controller, cleanupCall.Task);
            typeof(WidgetCoordinator).GetField("_trayOverflow", flags)!.SetValue(owner, controller);
            var first = owner.CloseTrayOverflowAsync();
            Assert(ReferenceEquals(first, owner.CloseTrayOverflowAsync()), "模块关闭与退出应复用同一次清理");
            var retry = environment.LoadHiddenTrayIconsAsync(0, partial, manualRetry: true, () => true, CancellationToken.None);
            Assert(retry.IsCompletedSuccessfully && retry.Result.NeedsRetry, "控制器清理中应保留手动加载入口");
            pump();
            Assert(controller.IsStopping, "宿主清理应先取消唤出");
            cleanupCall.SetResult("cancelled");
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (!first.IsCompleted && DateTime.UtcNow < deadline) pump();
            Assert(first.IsCompletedSuccessfully && first.Result == "closed", "未发出按钮调用的任务返回后应完成宿主清理");
            Assert(typeof(WidgetCoordinator).GetField("_trayOverflow", flags)!.GetValue(owner) is null,
                "成功清理后释放控制器，以便重新开启模块");
        }
        finally
        {
            if (directory.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static void TrayPanelRefresh(WidgetCoordinator owner, BingLan.App.Windows.ITopBarEnvironment environment, Action pump)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var controller = typeof(WidgetCoordinator).GetField("_trayOverflow", flags)!;
        var version = typeof(TrayPanelWindow).GetField("_refreshVersion", flags)!;
        var refreshing = typeof(TrayPanelWindow).GetField("_refreshing", flags)!;
        var previousController = controller.GetValue(owner);
        var nativeRequested = false;
        var missingButtons = false;
        var protectedFromDismissal = true;
        TrayPanelWindow? panel = null;
        panel = new TrayPanelWindow(anchored: true)
        {
            OpenWindowsTray = () => nativeRequested = true,
            LoadHiddenIconsAsync = (handle, snapshot, manual, beginLoading, token) =>
            {
                nativeRequested |= manual;
                missingButtons |= snapshot.ShouldCheckHiddenIcons;
                protectedFromDismissal &= panel is { IsLoadingHiddenIcons: false }
                    && panel.Entries.IsEnabled && panel.Refresh.IsEnabled;
                return environment.LoadHiddenTrayIconsAsync(handle, snapshot, manual, () =>
                {
                    if (!beginLoading()) return false;
                    protectedFromDismissal &= panel is { IsLoadingHiddenIcons: true }
                        && !panel.Entries.IsEnabled && !panel.Refresh.IsEnabled && panel.Status.Text.Contains("正在加载");
                    return true;
                }, token);
            }
        };
        panel.ReturnFocusOnClose(DockNativeMethods.GetForegroundWindow());
        try
        {
            panel.Show();
            panel.Activate();
            CheckRead(1);
            previousController = controller.GetValue(owner);
            missingButtons = false;
            panel.Refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckRead(2);
        }
        finally
        {
            panel.Close();
            var cleanup = owner.CloseTrayOverflowAsync();
            var deadline = DateTime.UtcNow.AddSeconds(12);
            while (!cleanup.IsCompleted && DateTime.UtcNow < deadline) pump();
            Assert(cleanup.IsCompletedSuccessfully && cleanup.Result == "closed", "自动补齐完成后应能释放托盘会话");
        }

        void CheckRead(int expected)
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (((int)version.GetValue(panel)! < expected || (bool)refreshing.GetValue(panel)!)
                && DateTime.UtcNow < deadline)
            {
                pump();
                Thread.Sleep(10);
            }
            Assert((int)version.GetValue(panel)! == expected && !(bool)refreshing.GetValue(panel)!,
                "首次打开和普通刷新均应完成读取");
            Assert(!nativeRequested && (missingButtons || ReferenceEquals(previousController, controller.GetValue(owner))),
                "打开和刷新使用自动补齐，图标齐全时不展开原生托盘");
            Assert(protectedFromDismissal && !panel.IsLoadingHiddenIcons && panel.Entries.IsEnabled && panel.Refresh.IsEnabled,
                "自动补齐期间应允许 Explorer 临时接收焦点，完成后恢复正常关闭");
            if (TrayReader.CachedSnapshot is { } entries)
                Assert(panel.Entries.Children.Count == entries.Length, "面板应显示最近一次读取的常显和折叠图标");
            panel.UpdateLayout();
            Assert(panel.PanelTitle.ActualWidth >= 56, "标题栏应保留完整的系统托盘标题");
            Console.WriteLine($"托盘读取 {expected}，图标 {panel.Entries.Children.Count}，手动加载入口 {panel.RetryHiddenIconsLink.IsVisible}，面板活动 {panel.IsActive}");
        }
    }

    internal static void ActionLifetime()
    {
        AllTrayIconsVisible();
        ContextMenuPlacement();
        TrayContextOwnerMatchingTests.Run();
        TraySnapshotRecoveryTests.Run();
        VerifyTaskbarCreatedDefersRegistration();
        foreach (var error in new[] { 0x80004005u, 0x80070057u, 0x80004001u, 0x80070005u })
        {
            var exception = Marshal.GetExceptionForHR(unchecked((int)error));
            Assert(exception is not null && TrayAccessibleIcons.IsRecoverableAccessibilityFailure(exception),
                $"托盘辅助功能提供程序错误 0x{error:X8} 应安静降级");
        }
        Assert(!TrayAccessibleIcons.IsRecoverableAccessibilityFailure(new OperationCanceledException()),
            "取消仍应按操作取消路径处理");
        Assert(TrayAccessibleIcons.ContextMenuResult(unchecked((int)0x8004B101)) == "invoke-unavailable",
            "原生助手发出菜单请求前发现输入禁用，应允许恢复隐藏任务栏输入后重试");
        Assert(TrayAccessibleIcons.ContextMenuResult(0) == "context-requested",
            "成功发出的菜单请求不得重试");
        foreach (var error in new[] { 0x80040200u, 0x80040201u, 0x80004001u, 0x80004005u, 0x800704C7u })
            Assert(TrayAccessibleIcons.ContextMenuResult(unchecked((int)error)) == $"context-error-0x{error:X8}",
                "菜单提供程序的失败或取消不代表请求未发出，不得再次请求菜单");
        Task.Run(() => AssertActionRetainsWaitHandleAsync(cancel: true)).GetAwaiter().GetResult();
        Task.Run(() => AssertActionRetainsWaitHandleAsync(cancel: false)).GetAwaiter().GetResult();
        Task.Run(RegistrationTimeoutAsync).GetAwaiter().GetResult();
    }

    private static async Task RegistrationTimeoutAsync()
    {
        var idle = TimeSpan.FromMilliseconds(500);
        var deadline = Environment.TickCount64 + 5000;
        var result = await TrayReader.RunActionAsync(async (token, progress) =>
        {
            for (var i = 0; i < 6; i++)
            {
                await Task.Delay(110, token);
                progress();
            }
            return "complete";
        }, CancellationToken.None, idle, deadline);
        Assert(result == "complete", "持续取得进展的注册查询可以超过单次空闲时限");

        var lateAction = false;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var end = Environment.TickCount64 + 750;
        try
        {
            await TrayReader.RunActionAsync(async (token, progress) =>
            {
                try
                {
                    for (var i = 0; i < 20; i++)
                    {
                        await Task.Delay(70, token);
                        progress();
                    }
                    lateAction = true;
                    return "late";
                }
                finally { stopped.TrySetResult(); }
            }, CancellationToken.None, idle, end);
            throw new InvalidOperationException("查询进度不能延长同一阶段的总时限");
        }
        catch (OperationCanceledException) { }
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert(!lateAction, "超时后不能触发后续点击");
    }

    private static void ContextMenuPlacement()
    {
        var screen = new System.Windows.Rect(0, 55, 3840, 2105);
        var tile = new System.Windows.Rect(3310, 232, 67, 67);
        var menu = new System.Windows.Size(369, 441);
        var below = TrayContextMenuPlacement.Place(tile, menu, screen, 7);
        Assert(below == new System.Windows.Point(3310, 306), "175% 下菜单应紧邻来源图标下沿，且不覆盖图标");
        var bottom = new System.Windows.Rect(3310, 2000, 67, 67);
        Assert(TrayContextMenuPlacement.Place(bottom, menu, screen, 7) == new System.Windows.Point(3310, 1552),
            "下方空间不足时应紧邻图标上沿");
        var leftMonitor = new System.Windows.Rect(-1920, -1200, 1920, 1160);
        Assert(TrayContextMenuPlacement.Place(new System.Windows.Rect(-30, -1150, 28, 28),
            new System.Windows.Size(300, 400), leftMonitor, 4) == new System.Windows.Point(-300, -1118),
            "负坐标显示器应按同屏工作区钳制，不移到主屏");
        Assert(TrayContextMenuPlacement.Place(tile, new System.Windows.Size(5000, 3000), screen, 7)
            == new System.Windows.Point(0, 55), "菜单超出工作区时应保留可见的左上角");
        var shortScreen = new System.Windows.Rect(0, 0, 1000, 600);
        var tallMenu = new System.Windows.Size(200, 550);
        var upperTile = new System.Windows.Rect(400, 100, 40, 40);
        var beside = TrayContextMenuPlacement.Place(upperTile, tallMenu, shortScreen, 4);
        Assert(beside == new System.Windows.Point(444, 50),
            $"上下均不足时应选择相邻侧面而非覆盖图标，实际 {beside}");
        Assert(TrayContextMenuPlacement.Place(new System.Windows.Rect(850, 100, 40, 40), tallMenu, shortScreen, 4)
            == new System.Windows.Point(646, 50), "右侧不足时应在左侧避开图标");
        Assert(TrayContextMenuPlacement.Place(new System.Windows.Rect(400, 300, 40, 40),
            new System.Windows.Size(950, 300), shortScreen, 4) == new System.Windows.Point(50, 0),
            "四面均不足时应选覆盖图标最少的可见位置");
        Assert(TrayContextMenuPlacement.Place(new System.Windows.Rect(-600, -500, 40, 40), tallMenu,
            new System.Windows.Rect(-1000, -600, 1000, 600), 4) == new System.Windows.Point(-556, -550),
            "侧向避让应保持负坐标显示器工作区");
        var owner = new TrayContextMenuOwner(0, 0);
        var calls = 0;
        var result = TrayContextMenuPlacement.InvokeAsync(owner, new TrayMenuAnchor(tile, 1.75), () =>
            { calls++; return "context-requested"; }, CancellationToken.None).GetAwaiter().GetResult();
        Assert(result == "context-unconfirmed" && calls == 1, "无法确认菜单归属时只发出一次请求，并提供系统托盘入口");
        Assert(TrayContextMenuPlacement.Place(new System.Windows.Rect(200, 400, 50, 50), menu, screen, 7, preferAbove: true)
            == new System.Windows.Point(200, 457), "上方空间不足时底栏菜单应能向下避让");
        Assert(TrayContextMenuPlacement.Place(new System.Windows.Rect(200, 800, 50, 50), menu, screen, 7, preferAbove: true)
            == new System.Windows.Point(200, 352), "上下均有空间时底栏菜单优先向上");
        Assert(TrayContextMenuPlacement.IsNativeMenuPosition(tile, new Rect(3000, 250, 350, 400), screen)
            && TrayContextMenuPlacement.IsNativeMenuPosition(tile, new Rect(3350, 250, 350, 400), screen)
            && TrayContextMenuPlacement.IsNativeMenuPosition(bottom, new Rect(3000, 1625, 350, 400), screen),
            "无法移动的应用菜单可保留整体可见且角点落在来源图标内的原生位置");
        Assert(!TrayContextMenuPlacement.IsNativeMenuPosition(tile, new Rect(3000, 100, 600, 600), screen)
            && !TrayContextMenuPlacement.IsNativeMenuPosition(tile, new Rect(3400, 250, 350, 400), screen)
            && !TrayContextMenuPlacement.IsNativeMenuPosition(tile, new Rect(-100, 250, 3450, 400), screen)
            && !TrayContextMenuPlacement.IsNativeMenuPosition(tile, Rect.Empty, screen),
            "部分遮住图标、远离图标、超出工作区及空菜单不得当成可用原生位置");
        Assert(TrayContextMenuPlacement.IsQtPopup("Qt6120QWindowPopupSaveBits")
            && TrayContextMenuPlacement.IsQtPopup("Qt51514QWindowPopupSaveBits")
            && !TrayContextMenuPlacement.IsQtPopup("Qt6120QWindowIcon")
            && !TrayContextMenuPlacement.IsQtPopup("QtQWindowPopupSaveBits")
            && !TrayContextMenuPlacement.IsQtPopup("Qt51514QWindowToolTipSaveBits"),
            "Qt 菜单识别应排除主窗口、提示窗口和未知类名");
        Assert(TrayContextMenuPlacement.IsKnownAppPopup("OneDriveReactNativeWin32WindowClass", @"C:\Apps\OneDrive.exe")
            && TrayContextMenuPlacement.IsKnownAppPopup("LenovoTrayMenuV2", @"C:\Apps\LENOVOTRAY.EXE")
            && TrayContextMenuPlacement.IsKnownAppPopup("MenuWnd", @"C:\Apps\cloudmusic.exe"),
            "已核验专用托盘窗口应匹配精确类名及实际程序文件名");
        foreach (var (className, path) in new[]
        {
            ("OneDriveReactNativeWin32WindowClass", @"C:\Apps\Other.exe"),
            ("LenovoTrayMenuV2", @"C:\Apps\OneDrive.exe"),
            ("LenovoTrayMenuV2", @"C:\Apps\LenovoTrayHelper.exe"),
            ("PerryShadowWnd", @"C:\Apps\LenovoTray.exe"),
            ("OneDriveReactNativeWin32WindowClassOther", @"C:\Apps\OneDrive.exe"),
            ("Chrome_WidgetWin_1", @"C:\Apps\OneDrive.exe"),
            ("MenuWnd", @"C:\Apps\Other.exe"),
            ("MenuWnd", @"C:\Apps\cloudmusic-helper.exe"),
            ("MenuWndOther", @"C:\Apps\cloudmusic.exe"),
            ("LenovoTrayMenuV2", "")
        })
            Assert(!TrayContextMenuPlacement.IsKnownAppPopup(className, path),
                "普通窗口、阴影、不同程序与相似名称均不得被认作已核验托盘菜单");
        Assert(TrayContextMenuPlacement.MatchesKnownAppPopupOwner("MenuWnd", 101, 101)
            && !TrayContextMenuPlacement.MatchesKnownAppPopupOwner("MenuWnd", 101, 102)
            && !TrayContextMenuPlacement.MatchesKnownAppPopupOwner("MenuWnd", 101, 0)
            && !TrayContextMenuPlacement.MatchesKnownAppPopupOwner("MenuWnd", 0, 0),
            "云音乐通用菜单类必须具有属于同一已注册进程的窗口所有者");
        const long wsPopup = 0x80000000L;
        const long wsThickFrame = 0x00040000L;
        const long wsMinMax = 0x00030000L;
        const long wsExTool = 0x00000080L;
        const long wsExApp = 0x00040000L;
        Assert(TrayContextMenuPlacement.IsMenuShapedPopupMetrics(
                "Chrome_WidgetWin_1", wsPopup | wsThickFrame | wsMinMax, wsExTool, false,
                256, 868, 3840, 2034, 1.75),
            "Electron 窄条托盘菜单（如 QQ Chrome_WidgetWin_1）即使带框架样式位也应允许归位");
        Assert(!TrayContextMenuPlacement.IsMenuShapedPopupMetrics(
                "Chrome_WidgetWin_1", wsPopup | wsThickFrame | wsMinMax, wsExTool, false,
                1400, 900, 3840, 2034, 1.75),
            "Electron 宽主窗不得被误识别为托盘菜单");
        Assert(!TrayContextMenuPlacement.IsMenuShapedPopupMetrics(
                "Chrome_WidgetWin_1", wsPopup, wsExApp | wsExTool, false,
                256, 400, 3840, 2034, 1.75),
            "带 WS_EX_APPWINDOW 的窗口不得被当作托盘菜单搬动");
        var systemOwner = new TrayContextMenuOwner((nint)100, 101, StandardMenusOnly: true);
        Assert(TrayContextMenuPlacement.AllowsMenuClass(systemOwner, "#32768")
            && TrayContextMenuPlacement.MatchesStandardMenuOwner(systemOwner, (nint)100)
            && !TrayContextMenuPlacement.MatchesStandardMenuOwner(systemOwner, (nint)200)
            && !TrayContextMenuPlacement.MatchesStandardMenuOwner(systemOwner, 0)
            && !TrayContextMenuPlacement.MatchesStandardMenuOwner(owner, 0),
            "系统托盘菜单必须属于已确认的回调窗口，不能仅凭同属 Explorer 进程确认");
        foreach (var className in new[] { "Qt6120QWindowPopupSaveBits", "OneDriveReactNativeWin32WindowClass",
            "LenovoTrayMenuV2", "MenuWnd", "PerryShadowWnd", "Unknown" })
            Assert(!TrayContextMenuPlacement.AllowsMenuClass(systemOwner, className),
                "系统蓝牙只允许标准菜单，不得沿用同进程的 Qt 或应用专用弹窗");
        Assert(TrayContextMenuPlacement.AllowsMenuClass(owner, "#32768")
            && TrayContextMenuPlacement.AllowsMenuClass(owner, "Qt6120QWindowPopupSaveBits")
            && TrayContextMenuPlacement.AllowsMenuClass(owner, "MenuWnd")
            && !TrayContextMenuPlacement.AllowsMenuClass(owner, "Unknown"),
            "正常注册仍保留已核验的标准菜单与应用弹窗路径");
        Assert(TrayContextMenuPlacement.IsObservationPopup("Chrome_WidgetWin_1", 0x96000000, 0x200088),
            "只观察路径应匹配已实测 Chrome 前台透明工具弹窗样式");
        foreach (var (className, style, extendedStyle) in new (string, long, long)[]
        {
            ("Chrome_WidgetWin_1", 0x16CF0000, 0x40000),
            ("Chrome_WidgetWin_1", 0x96CF0000, 0x200088),
            ("Chrome_WidgetWin_1", 0xD6000000, 0x200088),
            ("Chrome_WidgetWin_1", 0x96000000, 0x200008),
            ("Chrome_WidgetWin_1", 0x96000000, 0x88),
            ("Chrome_WidgetWin_1", 0x96000000, 0x200080),
            ("Chrome_WidgetWin_1", 0x96000000, 0x240088),
            ("Chrome_WidgetWin_2", 0x96000000, 0x200088)
        })
            Assert(!TrayContextMenuPlacement.IsObservationPopup(className, style, extendedStyle),
                "普通文档、主窗口、子窗口及缺少已核验透明工具弹窗样式的窗口不得确认");
        var observedTile = new Rect(2062, 142, 57, 57);
        var observedPopup = new Rect(1271, 152, 856, 829);
        var observedWorkArea = new Rect(0, 40, 2560, 1360);
        Assert(!TrayContextMenuPlacement.IsNativeMenuPosition(observedTile, observedPopup, observedWorkArea)
            && TrayContextMenuPlacement.IsObservationMenuPosition(observedTile, observedPopup, observedWorkArea, 1.5),
            "ChatGPT 实测透明阴影可使 HWND 角点离图标 8px，8DIP 上限内仍可确认贴源");
        Assert(!TrayContextMenuPlacement.IsObservationMenuPosition(observedTile,
                new Rect(1271, 152, 870, 829), observedWorkArea, 1.5)
            && !TrayContextMenuPlacement.IsObservationMenuPosition(observedTile,
                new Rect(1200, 100, 1000, 1000), observedWorkArea, 1.5)
            && !TrayContextMenuPlacement.IsObservationMenuPosition(observedTile,
                new Rect(-20, 152, 2147, 829), observedWorkArea, 1.5)
            && !TrayContextMenuPlacement.IsObservationMenuPosition(Rect.Empty, observedPopup, observedWorkArea, 1.5)
            && !TrayContextMenuPlacement.IsObservationMenuPosition(observedTile, observedPopup, observedWorkArea, double.NaN),
            "观察路径必须拒绝超过阴影容差、仅遮挡图标、越屏、空锚点及无效缩放");
        var bottomTile = new Rect(2096, 1283, 57, 57);
        var bottomPopup = new Rect(1299, 578, 861, 787);
        var bottomClick = new Point(2124, 1310);
        Assert(TrayContextMenuPlacement.IsObservationMenuPosition(bottomTile, bottomPopup, observedWorkArea, 1.5, bottomClick)
            && TrayContextMenuPlacement.IsObservationMenuPosition(bottomTile, bottomPopup, observedWorkArea, 1.5,
                new Point(2130, 1310))
            && TrayContextMenuPlacement.IsObservationMenuPosition(new Rect(439, 1283, 57, 57),
                new Rect(419, 591, 862, 786), observedWorkArea, 1.5, new Point(455, 1324)),
            "已核验的上弹菜单应按可见角点关联实际点击位置，覆盖图标两侧及非居中点击");
        Assert(TrayContextMenuPlacement.IsObservationMenuPosition(new Rect(-1490, 865, 48, 48),
                new Rect(-1500, 365, 680, 580), new Rect(-1920, 0, 1920, 1080), 1.25, new Point(-1470, 900)),
            "副屏负坐标上的点击和菜单角点必须按所在屏缩放匹配");
        Assert(!TrayContextMenuPlacement.IsObservationMenuPosition(bottomTile, bottomPopup, observedWorkArea, 1.5)
            && !TrayContextMenuPlacement.IsObservationMenuPosition(bottomTile, bottomPopup, observedWorkArea, 1.5,
                new Point(2144, 1310))
            && !TrayContextMenuPlacement.IsObservationMenuPosition(new Rect(2130, 1283, 57, 57), bottomPopup,
                observedWorkArea, 1.5, bottomClick)
            && !TrayContextMenuPlacement.IsObservationMenuPosition(bottomTile, bottomPopup,
                new Rect(0, 40, 2560, 1300), 1.5, bottomClick),
            "没有落在图标内的匹配点击、弹窗偏移或阴影越界时不能扩大原有识别范围");
        var unverifiedCalls = 0;
        var unverifiedObservation = new TrayContextMenuOwner(0, 0,
            ObservationExecutablePath: @"C:\Apps\ChatGPT.exe", ObservationIconGuid: Guid.NewGuid());
        Assert(TrayContextMenuPlacement.InvokeAsync(unverifiedObservation, new TrayMenuAnchor(observedTile, 1.5),
                () => { unverifiedCalls++; return "context-requested"; }, CancellationToken.None).GetAwaiter().GetResult()
            == "context-unconfirmed" && unverifiedCalls == 1,
            "没有当前严格观察身份的 GUID 不得被当成回调窗口或已确认菜单");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var canceledCall = TrayContextMenuPlacement.InvokeAsync(owner, new TrayMenuAnchor(tile, 1.75), () =>
            { calls++; return "context-requested"; }, canceled.Token);
        Assert(canceledCall.IsCanceled && calls == 1, "调用前已取消时，不得继续发出原生菜单请求");
    }

    private static void AllTrayIconsVisible()
    {
        var nativeOpens = 0;
        var panel = new TrayPanelWindow(anchored: true)
        {
            OpenWindowsTray = () => nativeOpens++,
            LoadHiddenIconsAsync = (_, _, _, _, _) => throw new InvalidOperationException("显示现有图标不应请求展开系统托盘")
        };
        try
        {
            var entries = Enumerable.Range(1, 8).Select(i => new TrayPanelEntry(
                new TrayIdentity(1, i.ToString()), $"应用 {i}", i <= 5 ? "taskbar" : "existing-overflow", null)).ToArray();
            var snapshot = new TraySnapshot(1, entries, HasReadableOverflow: true, HasUnresolvedOverflowArtwork: true);
            var loaded = snapshot.HiddenIconKeys().ToHashSet(StringComparer.Ordinal);
            Assert(!snapshot.NeedsHiddenIcons && loaded.Count == 3,
                "折叠区按钮已齐时，缩略图缺失只能手动加载");
            var uncertain = snapshot with { PendingRegistrationKeys = ["new"], RegisteredIconCount = entries.Length };
            Assert(uncertain.ShouldCheckHiddenIcons && !uncertain.NeedsHiddenIcons,
                "注册身份不明时应核对一次，不能据此断言缺少按钮");
            Assert((uncertain with { RegisteredIconCount = entries.Length + 1 }).NeedsHiddenIcons,
                "折叠区可读但实时按钮未齐时仍需自动补齐");
            panel.ShowEntries(null);
            Assert(panel.NativeTrayLink.Visibility == Visibility.Visible && panel.Status.Text.Contains("无法读取")
                && nativeOpens == 0, "首次读取失败时应显示恢复入口，等待用户操作");
            panel.ShowEntries([]);
            Assert(panel.NativeTrayLink.Visibility == Visibility.Visible && panel.Status.Visibility == Visibility.Visible
                && nativeOpens == 0, "空列表应提供手动打开 Windows 托盘的入口");
            panel.NativeTrayLink.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(nativeOpens == 1, "手动点击应只打开一次 Windows 托盘");
            panel.ShowEntries(entries[..5]);
            panel.ShowEntries(entries);
            Assert(panel.NativeTrayLink.Visibility == Visibility.Collapsed && panel.Status.Visibility == Visibility.Collapsed,
                "读到图标后应收起空状态提示和系统入口");
            panel.ShowEntries(null);
            Assert(panel.NativeTrayLink.Visibility == Visibility.Visible && panel.Entries.Children.Count == entries.Length,
                "刷新暂时失败时应保留已显示的图标并提供恢复入口");
            panel.ShowEntries(entries);
            Assert(panel.NativeTrayLink.Visibility == Visibility.Collapsed && panel.Status.Visibility == Visibility.Collapsed,
                "重新读到相同图标也应收起错误提示");
            var apply = typeof(TrayPanelWindow).GetMethod("ApplyHiddenIconResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
            apply.Invoke(panel, [0, (entries, true), false]);
            Assert(panel.RetryHiddenIconsLink.Visibility == Visibility.Visible
                && panel.RetryHiddenIconsLink.Parent == panel.Refresh.Parent
                && panel.Status.Visibility == Visibility.Collapsed && panel.NativeTrayLink.Visibility == Visibility.Collapsed
                && nativeOpens == 1, "有未匹配图标时只在标题行提供手动加载，不额外展开提示或系统托盘");
            apply.Invoke(panel, [0, ((TrayPanelEntry[]?)null, true), true]);
            Assert(panel.Status.Text.Contains("未能加载") && panel.NativeTrayLink.Visibility == Visibility.Visible
                && panel.Entries.Children.Count == entries.Length && nativeOpens == 1,
                "手动加载失败时保留图标、提示失败并提供原生托盘入口");
            apply.Invoke(panel, [0, (entries, false), true]);
            Assert(panel.RetryHiddenIconsLink.Visibility == Visibility.Collapsed && panel.Status.Visibility == Visibility.Collapsed
                && panel.NativeTrayLink.Visibility == Visibility.Collapsed, "补齐后收起加载入口和失败提示");
            var buttons = panel.Entries.Children.Cast<Button>().ToArray();
            Assert(buttons.Length == entries.Length && buttons.All(button => button.Visibility == Visibility.Visible)
                && buttons.Select(AutomationProperties.GetName).SequenceEqual(entries.Select(entry => entry.Name)),
                "托盘应按快照顺序直接显示常显区和折叠区的全部图标，每个图标对应一个按钮");

            var classic = new TrayPanelEntry[]
            {
                new(new TrayIdentity(1, "classic:1:10:0:Item 1"), "微信（工作）", "taskbar", null),
                new(new TrayIdentity(1, "classic:1:20:0:Item 1"), "微信（个人）", "existing-overflow", null)
            };
            panel.ShowEntries(classic);
            Assert(panel.Entries.Children.Cast<Button>().Select(AutomationProperties.GetName)
                    .SequenceEqual(classic.Select(entry => entry.Name))
                && panel.NativeTrayLink.Visibility == Visibility.Visible && nativeOpens == 1
                && panel.RetryHiddenIconsLink.Visibility == Visibility.Collapsed,
                "两处传统工具栏的同编号项目应分开呈现，仅在用户选择时打开原生托盘");
        }
        finally { panel.Close(); }
    }

    private static void VerifyTaskbarCreatedDefersRegistration()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var calls = 0;
        var pending = TrayIconHost.QueueTaskbarRestore(dispatcher, null, () => calls++);
        var duplicate = TrayIconHost.QueueTaskbarRestore(dispatcher, pending, () => calls++);
        Assert(calls == 0 && pending.Status == DispatcherOperationStatus.Pending && ReferenceEquals(pending, duplicate),
            "TaskbarCreated 回调应先返回，同轮广播只排一次托盘恢复");
        dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert(calls == 1, "调度器继续处理消息后应执行一次托盘恢复");

        var canceled = TrayIconHost.QueueTaskbarRestore(dispatcher, pending, () => calls++);
        Assert(!ReferenceEquals(canceled, pending) && canceled.Abort(), "已完成的恢复不应阻止后续恢复，待执行的恢复可取消");
        dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert(calls == 1, "取消之后不能再次进入托盘恢复");
    }

    private static async Task AssertActionRetainsWaitHandleAsync(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkedHandle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var testTimeout = TimeSpan.FromSeconds(5);
        var wait = TrayReader.RunActionAsync(async token =>
        {
            started.SetResult();
            await release.Task.WaitAsync(testTimeout);
            try
            {
                var handle = token.WaitHandle;
                checkedHandle.SetResult(!handle.SafeWaitHandle.IsClosed && handle.WaitOne(0));
            }
            catch (Exception exception)
            {
                checkedHandle.SetException(exception);
            }
            return "invoked";
        }, cancellation.Token, cancel ? testTimeout : TimeSpan.FromMilliseconds(150));

        try
        {
            await started.Task.WaitAsync(testTimeout);
            if (cancel) cancellation.Cancel();
            try
            {
                await wait;
                throw new InvalidOperationException("关闭面板或超时应结束外层等待");
            }
            catch (OperationCanceledException) { }

            var busy = await TrayReader.RunActionAsync(_ => Task.FromResult("unexpected-action"),
                CancellationToken.None, testTimeout);
            Assert(busy == "action-in-progress", "后台托盘操作结束前应拒绝新动作");
        }
        finally
        {
            release.TrySetResult();
        }

        Assert(await checkedHandle.Task.WaitAsync(testTimeout), "外层等待结束后，后台操作仍应能读取已触发的取消句柄");
        var deadline = Environment.TickCount64 + (long)testTimeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            var next = await TrayReader.RunActionAsync(_ => Task.FromResult("invoked"),
                CancellationToken.None, testTimeout);
            if (next == "invoked") return;
            await Task.Delay(10);
        }
        throw new InvalidOperationException("后台托盘操作结束后应允许下一次动作");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
