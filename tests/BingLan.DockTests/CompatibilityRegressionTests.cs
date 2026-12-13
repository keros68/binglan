using BingLan.Core.Dock;
using BingLan.Core.TopBar;

internal static class CompatibilityRegressionTests
{
    internal static void TopBarScalingTransitions()
    {
        var reservation = new AppBarReservationState();
        var laptop = new PixelRect(0, 0, 2560, 1600);
        var external = new PixelRect(-3840, -560, 0, 1600);
        var previous = (Bounds: laptop, Dpi: 144u);
        Check(reservation.Apply(true).SequenceEqual([AppBarMessage.Register]), "首次预留应注册一次");
        // A display switch can reuse both the device name and the previous scale for one notice.
        foreach (var (bounds, dpi, height) in new[]
            { (external, 144u, 48), (external, 168u, 56), (laptop, 168u, 56), (laptop, 144u, 48) })
        {
            var changed = AppBarReservationState.HasMonitorTargetChanged("DISPLAY1", previous.Bounds, previous.Dpi,
                "DISPLAY1", bounds, dpi);
            Check(reservation.Apply(true, changed).SequenceEqual([AppBarMessage.Unregister, AppBarMessage.Register]),
                "范围与缩放分次到达时，每次变化都应先释放旧预留");
            Check(reservation.Apply(true).Count == 0, "重复通知不应叠加预留");
            var strip = bounds with { Bottom = bounds.Top + height };
            var work = bounds with { Top = strip.Bottom };
            Check(AppBarReservationState.IsValidStrip(strip, bounds, height, DockEdge.Top)
                && TopBarReserveRules.IsStripAnchoredAtTop(strip, bounds)
                && TopBarReserveRules.IsWorkAreaReserved(work, strip)
                && !TopBarReserveRules.IsWorkAreaReserved(bounds, strip), "仅工作区实际让出顶栏才算成功");
            Check(!TopBarReserveRules.IsWindowCoveringReservedBar(work, strip)
                && TopBarReserveRules.IsWindowCoveringReservedBar(bounds, strip), "最大化窗口应与当前屏顶栏边缘比较");
            previous = (bounds, dpi);
        }
        reservation.ResetRegistration();
        Check(reservation.Apply(true).SequenceEqual([AppBarMessage.Register])
            && reservation.Release().SequenceEqual([AppBarMessage.Unregister]) && reservation.Release().Count == 0,
            "Explorer 重建后应重新注册一次，退出只释放一次");
    }

    internal static void MonitorTransitions()
    {
        var browser = new TrackedWindow(10, 100, "browser", null, @"C:\Apps\Browser.exe", true, false)
            { MonitorHandle = 1 };
        var second = browser with { Handle = 11, IsForeground = false, IsMinimized = true, MonitorHandle = 2 };
        var editor = new TrackedWindow(20, 200, "editor", null, @"C:\Apps\Editor.exe", false, false)
            { MonitorHandle = 2 };
        var unresolved = editor with { Handle = 21, MonitorHandle = 0 };
        var pin = DockPinRules.CreateFromExecutable(browser.ExecutablePath!)!;
        TrackedWindow[][] snapshots =
        [
            [browser, second, editor, unresolved],
            [browser with { MonitorHandle = 2 }, second, editor, unresolved],
            [browser with { MonitorHandle = 2, IsMinimized = true }, second, editor],
            [second, editor],
            [second with { MonitorHandle = 1, IsMinimized = false, IsForeground = true }, editor],
            []
        ];

        var previous = WindowGrouping.Group(snapshots[0], 1);
        foreach (var snapshot in snapshots)
        {
            foreach (var monitor in new nint[] { 1, 2, 3 })
            {
                var groups = WindowGrouping.Group(snapshot, monitor);
                var actual = groups.SelectMany(group => group.Windows).ToArray();
                var expected = snapshot.Where(window => window.MonitorHandle == monitor).ToArray();
                Check(actual.Select(window => window.Handle).ToHashSet().SetEquals(expected.Select(window => window.Handle)),
                    "每屏快照必须包含且仅包含本屏窗口，包括最小化窗口");
                Check(actual.All(window => expected.Contains(window)), "筛选不能改写窗口活动、最小化或所属屏状态");

                foreach (var separate in new[] { false, true })
                {
                    var items = DockItemComposer.Compose([pin], groups, showRunningPinsSeparately: separate);
                    Check(items.Count(item => item.IsPinned) == 1 && items.First(item => item.IsPinned).Pinned == pin,
                        "窗口跨屏移动或全部关闭不应移除共享固定入口");
                    Check(items.Where(item => item.Group is not null).SelectMany(item => item.Group!.Windows)
                        .All(window => window.MonitorHandle == monitor), "固定项与运行区均不得关联其他屏幕窗口");
                    Check(items.Any(item => item.IsActive) == expected.Any(window => window.IsForeground),
                        "活动标记仅跟随本屏前台窗口");
                }
            }
            Check(WindowGrouping.Group(snapshot).SelectMany(group => group.Windows).Count() == snapshot.Length,
                "关闭每屏筛选应恢复全局窗口，包括暂未解析所属屏的窗口");
        }
        Check(previous.Single().Windows.Single() == browser, "后续屏幕快照不能修改此前已交给预览和菜单的分组");
    }

    internal static void TrayTargetSafety()
    {
        foreach (var roots in new[] { 0, 1, 2, 4 })
        foreach (var preferred in new[] { false, true })
        foreach (var exited in new[] { false, true })
        foreach (var ambiguous in new[] { false, true })
        foreach (var verified in new[] { false, true })
        {
            var decision = TrayAppRevealRules.DecideWhenHidden(roots, preferred, exited, ambiguous, verified);
            if (decision == TrayRevealAction.LaunchNewProcess)
                Check(roots == 0 && !preferred && !exited && !ambiguous,
                    "仅确认尚未运行且没有指定账号时才能启动新进程");
            if (roots > 0 || preferred || exited || ambiguous)
                Check(decision != TrayRevealAction.LaunchNewProcess, "驻留或身份不明时不能退回启动另一个登录窗口");
            if (decision == TrayRevealAction.TryInvokeUniqueTrayIcon)
                Check(roots > 0 && !exited && !ambiguous && (roots == 1 || preferred && verified),
                    "直接唤回只能指向唯一账号或明确核验的目标账号");

            foreach (var pids in new[] { 0, 1, 3 })
            {
                var invoke = TrayAppRevealRules.AllowsDirectTrayInvoke(decision, pids, ambiguous);
                if (exited || ambiguous || roots == 0 || roots > 1 && !(preferred && verified) || pids == 0)
                    Check(!invoke, "不确定目标、已退出账号或空进程集不能触发自动托盘点击");
            }
        }

        ProcessHierarchyEntry[] twoAccounts = [new(10, 1), new(11, 10), new(20, 1), new(21, 20)];
        var target = TrayAppRevealRules.InstanceProcessIdsFor(twoAccounts, 11);
        Check(target.SetEquals([10u, 11u]) && TrayAppRevealRules.IsVerifiedTargetInstance(twoAccounts, target, 11),
            "子进程消息必须解析为所属账号，不包含另一个账号");
        Check(!TrayAppRevealRules.IsVerifiedTargetInstance(twoAccounts, target, 21), "另一个账号不能借用已验证目标");
        twoAccounts[1] = twoAccounts[1] with { IsIdentityVerified = false };
        Check(!TrayAppRevealRules.IsVerifiedTargetInstance(twoAccounts, target, 11), "进程身份无法验证时必须停止自动唤回");

        var visible = new TrayIconBounds(-80, 1048, 24, 24);
        Check(TrayAccessibleFilterRules.FindClassicButton(visible, [visible]) == 0,
            "负坐标屏幕中的唯一经典托盘按钮仍可匹配");
        Check(TrayAccessibleFilterRules.FindClassicButton(visible, [visible, visible]) == -1,
            "经典托盘同时出现两个同位置候选时不能选择任意一个");
        Check(TrayAccessibleFilterRules.FindClassicButton(default, [visible]) == -1,
            "折叠区尚无有效矩形时必须保留打开原生折叠区的回退");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
