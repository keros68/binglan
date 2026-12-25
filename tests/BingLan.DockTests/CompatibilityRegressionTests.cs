using BingLan.Core.Dock;
using BingLan.Core.TopBar;

internal static class CompatibilityRegressionTests
{
    internal static void PackagedApps()
    {
        const string calculator = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
        const string first = "Demo.Tools_123456789abcd!One";
        const string second = "Demo.Tools_123456789abcd!Two";
        (string Id, string Name)[] entries =
        [
            (first, "工具"), (first.ToLowerInvariant(), "别名"), (second, "工具"), (calculator, "计算器"),
            (@"C:\Tools\app.exe", "程序"), ("Vendor.Desktop", "桌面应用"), ("bad!id", "无效入口"),
            (first + "!extra", "重复分隔符"), (first + @"\file", "路径"), (first + "X", " ")
        ];
        var pins = PackagedAppRules.AdditionalApps(entries, hasCalculator: true).ToArray();
        Check(pins.Select(pin => pin.AppUserModelId).SequenceEqual([first, second])
            && pins.All(pin => pin.ExecutablePath is null && pin.Arguments is null && pin.TargetPath is null)
            && !DockPinRules.SameApp(pins[0], pins[1]), "只纳入独立的包应用，按启动标识区分同名入口");
        pins[0].DisplayName = "自定义";
        var fresh = PackagedAppRules.AdditionalApps(entries, hasCalculator: false).ToArray();
        Check(fresh.Length == 3 && fresh[0].DisplayName == "工具" && fresh[2].AppUserModelId == calculator,
            "缓存不应共享用户修改，缺少 calc.exe 时保留打包计算器");
    }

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
        Check(reservation.Release().SequenceEqual([AppBarMessage.Unregister]),
            "任务栏重建广播可能来自同一 Explorer，顶栏必须先释放自己的旧预留");
        Check(reservation.Apply(true).SequenceEqual([AppBarMessage.Register])
            && reservation.Release().SequenceEqual([AppBarMessage.Unregister]) && reservation.Release().Count == 0,
            "Explorer 重建后应重新注册一次，退出只释放一次");
    }

    internal static void MaximizedExplorerFrame()
    {
        Check(ShellSurfaceWindows.IsExplorerFolder("CabinetWClass") && ShellSurfaceWindows.IsExplorerFolder("ExploreWClass")
            && !ShellSurfaceWindows.IsExplorerFolder("WorkerW") && !ShellSurfaceWindows.IsExplorerFolder("#32770")
            && !ShellSurfaceWindows.IsExplorerFolder("Chrome_WidgetWin_1"), "仅资源管理器文件夹窗口适用边框判断");
        var strip = new PixelRect(0, 0, 2560, 34);
        var work = new PixelRect(0, 34, 2560, 1440);
        var folder = work with { Top = 25 };
        Check(!TopBarReserveRules.IsWindowCoveringReservedBar(folder, strip, DockEdge.Top, (work, 9)),
            "125% 缩放下，最大化资源管理器向上伸入的 9 像素边框不应压下常显顶栏");
        Check(TopBarReserveRules.IsWindowCoveringReservedBar(folder, strip)
            && TopBarReserveRules.IsWindowCoveringReservedBar(folder, strip, DockEdge.Top, (work, 8))
            && TopBarReserveRules.IsWindowCoveringReservedBar(folder, strip, DockEdge.Top, (work, 0)),
            "普通窗口、超出边框或无法确认边框时应继续退让");
        Check(TopBarReserveRules.IsWindowCoveringReservedBar(folder, strip, DockEdge.Top, (work with { Top = 0 }, 9))
            && TopBarReserveRules.IsWindowCoveringReservedBar(folder, strip, DockEdge.Top, (work with { Top = 48 }, 9))
            && TopBarReserveRules.IsWindowCoveringReservedBar(folder with { Right = 1280 }, strip, DockEdge.Top, (work, 9)),
            "预留失效或窗口未贴合工作区时不可忽略遮挡");
        Check(TopBarReserveRules.IsWindowCoveringReservedBar(work with { Top = 0 }, strip, DockEdge.Top, (work, 9))
            && TopBarReserveRules.IsWindowCoveringReservedBar(work with { Top = 1 }, strip, DockEdge.Top, (work, 48)),
            "全屏覆盖或异常边框值不能掩盖实际遮挡");
        var bottom = new PixelRect(0, 1406, 2560, 1440);
        Check(TopBarReserveRules.IsWindowCoveringReservedBar(work with { Bottom = 1415 }, bottom, DockEdge.Bottom,
            (work with { Bottom = 1406 }, 9)), "底部信息条沿用原有避让规则");
        var external = new PixelRect(-3840, -560, 0, -512);
        var desktop = new PixelRect(-3840, -512, 0, 1600);
        var frame = new PixelRect(-3852, -524, 12, 1612);
        Check(!TopBarReserveRules.IsWindowCoveringReservedBar(frame, external, DockEdge.Top, (desktop, 12))
            && TopBarReserveRules.IsWindowCoveringReservedBar(frame with { Top = -525 }, external, DockEdge.Top, (desktop, 12)),
            "负坐标副屏按本屏边框判定，超出一像素就退让");
    }

    internal static void SecondaryMaximizedHeight()
    {
        var work = new PixelRect(3440, 0, 4520, 1920);
        var shortWindow = work with { Bottom = 1088 };
        PixelRect? Recover(PixelRect bounds, bool maximized = true, uint dpi = 120) =>
            AppBarWorkAreaCheck.RecoveredBounds(work, bounds, maximized, 1360, 96, dpi, 10, work.Left);

        Check(Recover(shortWindow) == work && Recover(shortWindow with { Bottom = 1090 }) == work,
            "主屏 1360 像素的预留内边按 125% 换算为 1088，竖屏应使用本屏物理高度");
        Check(Recover(new PixelRect(3430, -10, 4530, 1098)) == new PixelRect(3430, -10, 4530, 1930)
            && Recover(new PixelRect(3431, -10, 4530, 1099)) == new PixelRect(3431, -10, 4530, 1930)
            && Recover(new PixelRect(3432, -10, 4530, 1099)) is null,
            "最大化窗口保留上下不可见边框，左右边缘只容许一个像素的缩放取整误差");
        Check(Recover(work) is null && Recover(shortWindow, false) is null
            && Recover(shortWindow with { Right = 3980 }) is null
            && Recover(shortWindow with { Top = 60 }) is null
            && Recover(shortWindow with { Bottom = 960 }) is null
            && Recover(shortWindow with { Bottom = 1880 }) is null
            && Recover(shortWindow, dpi: 96) is null && Recover(shortWindow, dpi: 0) is null,
            "已恢复、贴靠、普通窗口和无关的高度或缩放不应被调整");
        var shifted = new PixelRect(4291, -9, 5389, 1089);
        var target = new PixelRect(3431, -9, 4529, 1929);
        Check(Recover(shifted) == target && Recover(shifted with { Left = 4290, Right = 5390 }) == target
            && Recover(new PixelRect(4300, 0, 5380, 1088)) == work && Recover(target) is null,
            "主屏宽 3440、副屏 125% 时，半高窗口右移 860 像素应同时恢复位置和高度，且只恢复一次");
        Check(Recover(shifted, false) is null && Recover(shifted with { Bottom = 1929 }) is null
            && Recover(shifted with { Right = 5391 }) is null && Recover(shifted with { Left = 4289 }) is null
            && Recover(shifted with { Left = 4171, Right = 5269 }) is null
            && Recover(shifted with { Top = 12 }) is null && Recover(shifted, dpi: 96) is null,
            "仅有偏移或仅有一边匹配、位置改变、非最大化及同缩放窗口均保留原位");
        var left = new PixelRect(-1080, -450, 0, 1380);
        Check(AppBarWorkAreaCheck.RecoveredBounds(left, left with { Bottom = 750 },
            true, 1440, 120, 144, 12, -1080) == left
            && AppBarWorkAreaCheck.RecoveredBounds(left, new PixelRect(-1296, -450, -216, 750),
                true, 1440, 120, 144, 12, -1080) == left,
            "负坐标副屏按实际缩放比向右恢复，保留本屏工作区上下留白");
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

    internal static void ClassicTrayLifecycle()
    {
        Check(new[] { "no-visible-button", "unresolved-owner", "element-unavailable" }
                .All(TrayButtonRules.NeedsVisibleTrayLookup)
            && !new[] { "invoked", "invoke-pending", "already-visible", "owner-changed", "action-in-progress", "unavailable" }
                .Any(TrayButtonRules.NeedsVisibleTrayLookup),
            "隐藏任务栏时仅在尚未发出操作且无法定位图标时才显示任务栏重查");
        Check(TrayButtonRules.CanInvokeTrayButton(true, true, true)
            && TrayButtonRules.CanInvokeTrayButton(true, false, false)
            && !TrayButtonRules.CanInvokeTrayButton(true, true, false)
            && !TrayButtonRules.CanInvokeTrayButton(false, true, true)
            && !TrayButtonRules.CanInvokeTrayButton(false, false, true),
            "完全隐藏恢复输入后允许操作已核实的常显图标和传统托盘箭头，禁用的按钮不能触发");
        var shell = new TrayExplorerInstance(42, 100);
        var panel = new ClassicTraySession(shell, 55);
        Check(!panel.TryClaim(0) && panel.TryClaim(123) && !panel.TryClaim(124)
            && !new ClassicTraySession(new(42, null), 55).TryClaim(123),
            "只有确认 Explorer 身份和本次展开的窗口后才能跟踪一次");
        Check(panel.Matches(shell, 123) && !panel.Matches(shell, 124)
            && !panel.Matches(new(42, 101), 123) && !panel.Matches(new(43, 100), 123),
            "传统托盘只能收起本次打开的窗口，Explorer 重建或面板替换后必须放弃");
        Check(!panel.TryBeginDismiss(55, "Chrome_WidgetWin_1", false, false)
            && !panel.TryBeginDismiss(123, "NotifyIconOverflowWindow", false, false)
            && !panel.TryBeginDismiss(124, "#32768", false, true)
            && !panel.TryBeginDismiss(125, "Qt672QWindowPopupSaveBits", false, true)
            && !panel.TryBeginDismiss(55, "Chrome_WidgetWin_1", true, true),
            "打开时前台未变、正在操作托盘或右键菜单时应保持面板");
        Check(panel.TryBeginDismiss(55, "Chrome_WidgetWin_1", false, false),
            "从托盘切回原先的应用也应收起");
        var desktop = new ClassicTraySession(shell, 55);
        Check(desktop.TryClaim(123) && desktop.TryBeginDismiss(55, "WorkerW", false, true)
            && desktop.TryBeginDismiss(60, "CabinetWClass", false, false),
            "同一桌面点击空白或切换到其他应用都应收起");
        desktop.ObserveHidden();
        Check(!desktop.Matches(shell, 123), "Explorer 复用同一窗口重新展开时不得误关用户打开的面板");
        var interrupted = new ClassicTraySession(shell, 55);
        interrupted.ObserveHidden();
        Check(!interrupted.TryClaim(123), "展开请求确认前已经收起时不得接管后续打开的面板");
        Check(!desktop.Active && !desktop.CanAutoClose && !desktop.TryBeginDismiss(60, "CabinetWClass", false, true),
            "收到隐藏事件后应立即放弃旧面板，不能等待下一次轮询");
        var retry = new ClassicTraySession(shell, 55);
        Check(retry.TryClaim(123) && retry.TryBeginDismiss(55, "WorkerW", false, true)
            && !retry.TryBeginDismiss(55, "WorkerW", true, false)
            && retry.TryBeginDismiss(55, "WorkerW", false, false)
            && retry.TryBeginDismiss(55, "WorkerW", false, false)
            && !retry.TryBeginDismiss(55, "WorkerW", false, false),
            "准备阶段失败时保留外部点击，菜单期间暂停，自动收起最多尝试三次");
        var resumed = new ClassicTraySession(shell, 55);
        Check(resumed.TryClaim(123) && resumed.TryBeginDismiss(60, "CabinetWClass", false, false)
            && !resumed.TryBeginDismiss(123, "NotifyIconOverflowWindow", false, false)
            && !resumed.TryBeginDismiss(123, "NotifyIconOverflowWindow", false, false)
            && resumed.TryBeginDismiss(55, "WorkerW", false, true)
            && !resumed.TryBeginDismiss(100, "Shell_TrayWnd", false, false),
            "收起准备失败后回到面板或任务栏应取消旧重试，下一次点击外部仍可收起");
        var unchanged = new ClassicTraySession(shell, 55);
        Check(unchanged.TryClaim(123) && unchanged.TryBeginDismiss(123, "NotifyIconOverflowWindow", false, true)
            && unchanged.TryBeginDismiss(123, "NotifyIconOverflowWindow", false, false)
            && !unchanged.TryBeginDismiss(123, "NotifyIconOverflowWindow", false, false, clickedInside: true)
            && !unchanged.TryBeginDismiss(123, "NotifyIconOverflowWindow", false, false),
            "点击外部但前台未变时仍可重试，面板内点击须取消待处理的收起请求");
        var menu = new ClassicTraySession(shell, 55);
        Check(menu.TryClaim(123) && menu.TryBeginDismiss(123, "NotifyIconOverflowWindow", false, true)
            && !menu.TryBeginDismiss(145, "#32768", true, false, clickedInside: true)
            && !menu.TryBeginDismiss(123, "NotifyIconOverflowWindow", false, false),
            "右击面板打开菜单应取消旧的外部点击，关菜单后不能误收起");
        Check(menu.TryBeginDismiss(123, "NotifyIconOverflowWindow", false, true)
            && !menu.TryBeginDismiss(145, "#32768", true, false)
            && !menu.TryBeginDismiss(123, "NotifyIconOverflowWindow", false, false),
            "用键盘打开菜单后按 Esc 返回面板不能重试之前的收起操作");
        panel.MarkCloseIssued();
        Check(!panel.CanAutoClose && !panel.TryBeginDismiss(60, "CabinetWClass", false, true),
            "系统开关已触发但结果未确认时不能重复操作");
    }

    internal static void ClassicUnreadAccount()
    {
        const string path = @"C:\Apps\Weixin\Weixin.exe";
        var parents = new Dictionary<uint, uint> { [10] = 4, [20] = 10, [21] = 20 };
        TrayProcessIdentity? Read(uint pid) => parents.ContainsKey(pid) ? new(path, pid) : null;
        // The second account has no visible window. Only its tray callback separates it.
        var account = TrayAppRevealRules.ResolveAppInstance(21, parents, Read, (pid, verified) => verified == path && pid == 20);
        Check(account.ProcessIds.SetEquals([20u, 21u]), "仅有托盘回调的独立账号不能合并到启动它的账号");
        ProcessHierarchyEntry[] hierarchy = [new(10, 0), new(20, 0), new(21, 20), new(30, 0, false)];
        var target = account.ProcessIds;
        Check(TrayAppRevealRules.IsVerifiedTargetInstance(hierarchy, target, 21), "未读提醒应锁定第二个微信实例");
        Check(TrayAppRevealRules.MissingClassicTarget([], target)
            && TrayAppRevealRules.MissingClassicTarget([10u, 10u], target)
            && !TrayAppRevealRules.MissingClassicTarget([10u, 20u], target)
            && !TrayAppRevealRules.MissingClassicTarget([20u, 20u], target),
            "折叠区只读到其他账号时应重读，目标出现后停止等待");
        Check(TrayAppRevealRules.SelectTrayButton([new(0, 10, path)], target, 21) == -1
            && TrayAppRevealRules.SelectTrayButton([new(0, 10, path), new(1, 20, path)], target, 21) == 1
            && TrayAppRevealRules.SelectTrayButton([new(0, 20, path), new(1, 20, path)], target, 21) == -1,
            "仅允许唤回未读账号的唯一图标");
        Check(TrayAppRevealRules.SelectTrayButton([new(0, 20, path), new(1, 21, path)], target, 20) == 0
            && TrayAppRevealRules.SelectTrayButton([new(0, 20, path), new(1, 20, path), new(2, 21, path)], target, 20) == -1,
            "明确指定图标所属进程时，其他进程不能改变唯一匹配，同进程有额外图标仍须手选");
        target.UnionWith(Enumerable.Range(30, 80).Select(pid => (uint)pid));
        Check(TrayAppRevealRules.ClassicRegistrationOwners(hierarchy).SetEquals([10u, 20u, 21u])
            && TrayAppRevealRules.ClassicRegistrationOwners(hierarchy, target).SetEquals([20u, 21u]),
            "复核图标只检查首次搜索中已确认的目标进程，辅助进程不占用图标查找额度");
    }

    internal static void TrayTargetSafety()
    {
        var ids = TrayButtonRules.ClassicIconIds([0u, 7u, 7u, 23u]);
        Check(ids.SequenceEqual([0u, 1u, 7u, 23u]) && TrayButtonRules.ClassicIconIds([]).SequenceEqual([0u, 1u]),
            "传统托盘保留默认编号，并逐一核对同安装目录下去重的额外编号");
        var history = Enumerable.Range(2, 70).Select(i => (uint)i).ToArray();
        Check(TrayButtonRules.ClassicIconIds(history).SequenceEqual(new uint[] { 0, 1 }.Concat(history)),
            "历史编号超过八个时仍应查询默认编号和全部去重候选，避免漏掉第二个图标");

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

        // Windows 11 can retain an empty classic toolbar beside live taskbar icons.
        var weixin = new TrayIconBounds(2500, 1720, 64, 64);
        var neighbour = weixin with { Left = 2564 };
        Check(TrayAccessibleFilterRules.FindPinnedFallback(weixin, [], [neighbour, weixin]) == 1
            && TrayAccessibleFilterRules.FindPinnedFallback(visible, [neighbour], [visible]) == 0,
            "传统工具栏没有目标时应找到任务栏常显区唯一匹配的微信图标");
        Check(TrayAccessibleFilterRules.FindPinnedFallback(weixin, [weixin, weixin], [weixin]) == -1
            && TrayAccessibleFilterRules.FindPinnedFallback(weixin, [], [weixin, weixin]) == -1
            && TrayAccessibleFilterRules.FindPinnedFallback(weixin, [], [neighbour]) == -1
            && TrayAccessibleFilterRules.FindPinnedFallback(weixin, [], [default]) == -1,
            "传统按钮有歧义、常显按钮重复、错位或缺失时不能自动点击");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
