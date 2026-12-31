using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;
using BingLan.Core.Taskbar;
using BingLan.Core.TopBar;

var failures = new List<string>();

static void TestDockSegments()
{
    Assert(DockSegmentRules.Fits(420, 100, 320) && DockSegmentRules.Fits(240, 80, null),
        "正常可见的两段和三段都应保留");
    Assert(!DockSegmentRules.Fits(180, 12, null) && !DockSegmentRules.Fits(180, 110, 104)
        && !DockSegmentRules.Fits(180, double.NaN, null), "窄屏或无效分隔点回退完整底板");
    const double available = 28 + 13 + 6 * 52;
    Assert(DockSegmentRules.VisibleWidgets(4, 4, 28, 13, available) == 2
        && DockSegmentRules.VisibleWidgets(4, 6, 28, 13, available) == 0
        && DockSegmentRules.VisibleWidgets(4, 4, 28, 13, 900) == 4,
        "先保留应用，再根据空间显示可选信息");
    var strip = new PixelRect(-2100, -1200, -1800, -1080);
    AssertEqual((60d, 80d), DockMorphMotion.RevealAnchor(strip, DockEdge.Bottom, 1.5, -2010, -1080),
        "负坐标副屏沿着实际触边位置展开");
    AssertEqual((0d, 20d), DockMorphMotion.RevealAnchor(strip, DockEdge.Left, 2, -2200, -1160),
        "竖向左侧 Dock 应使用指针纵坐标");
    AssertEqual((150d, 60d), DockMorphMotion.RevealAnchor(strip, DockEdge.Right, 2, -1750, 0),
        "远端把手应限制在当前条带内");
}
Run("Dock 与顶栏显示器目标：旧配置跟随主屏、固定设备、断开恢复", TestSurfaceMonitorTargets);
Run("性能消费者显隐、节能与恢复间隔", PerformanceDemandTests.DemandTransitions);
Run("分段布局、紧凑屏幕回退与触边原点", TestDockSegments);
Run("窗口预览跨屏移动保持 DIP 大小与目标工作区", DockWindowTransferTests.Run);
Run("Dock 与原生任务栏未前台触边展开及收拢", DockTaskbarCoexistenceTests.HoverExpansion);
Run("任务栏与 Dock 四边及多屏负坐标共存", DockTaskbarCoexistenceTests.MonitorsAndEdges);
Run("Dock 四边几何与负坐标", TestDockGeometry);
Run("Dock 最近窗口按激活顺序筛选，预留模式在现有留白内分配间距", TestRecentDockWindowsAndGap);
Run("原生任务栏四边占用与顶栏保留预留冲突", TestNativeTaskbarGeometry);
Run("Dock 非法厚度", TestInvalidThickness);
Run("断开的显示器位置恢复", TestPlacementRecovery);
Run("新排列首次出现的收拢布局", TestDisplayArrivalRules);
Run("卡片让出任务栏与 Dock 占用的屏幕边缘", TestKeepOutOfReservedEdges);
Run("拖动卡片在预留边停住、中心离屏时按最近的显示器约束且结果稳定", TestKeepDragOutOfReservedEdges);
Run("组件拖动吸附与参考线", TestSnapRules);
Run("窗口身份优先级", TestIdentityPriority);
Run("Dock 使用进程注册图标时保留独立窗口分组和启动标识", TestProcessIconFallback);
Run("同应用多窗口稳定分组", TestStableGrouping);
Run("每屏 Dock 按窗口归属分组并共享固定项", TestMonitorWindowGrouping);
Run("每屏 Dock 在移动、最小化与关闭快照之间不串屏", CompatibilityRegressionTests.MonitorTransitions);
Run("顶栏在 150% 与 175% 之间切换时更新预留和遮挡判断", CompatibilityRegressionTests.TopBarScalingTransitions);
Run("常显顶栏区分最大化资源管理器边框与实际遮挡", CompatibilityRegressionTests.MaximizedExplorerFrame);
Run("切屏后恢复副屏最大化窗口的高度与位置", CompatibilityRegressionTests.SecondaryMaximizedHeight);
Run("Windows 应用目录按包应用标识去重并保留同名应用", CompatibilityRegressionTests.PackagedApps);
Run("传统托盘在任务栏隐藏、切换应用与 Explorer 重建时按本次展开状态收起", CompatibilityRegressionTests.ClassicTrayLifecycle);
Run("传统托盘只唤回有未读提醒的微信账号", CompatibilityRegressionTests.ClassicUnreadAccount);
Run("托盘唤回在多开、身份不明与退出组合中保持账号边界", CompatibilityRegressionTests.TrayTargetSafety);
Run("空标题窗口显示名回退", TestUntitledWindowDisplayName);
Run("运行应用按首次出现顺序保持稳定", TestFirstSeenOrder);
Run("Dock 点击动作决策", TestWindowActionPolicy);
Run("Dock 刚最小化应用的再次点击冷却", TestDockToggleCooldown);
Run("未读数字角标的标题解析与上限", TestUnreadBadgeRules);
Run("托盘驻留应用的进程识别和唤回", TestTrayAppRevealRules);
Run("聊天应用按消息目标、最近使用和图标归属唤回", TestRecentTrayReveal);
Run("六款聊天应用共用窗口、托盘和账号选择规则", TestChatAppReveal);
Run("聊天应用启动器、进程别名和应用 ID 只对应一个 Dock 入口", TestChatAppLaunchers);
Run("Dock 内容尺寸边界", TestContentLengthBounds);
Run("Dock 图标大小决定按钮与高度并被钳制", TestDockIconSize);
Run("Dock 悬停余弦放大与设置规范化", TestDockHoverMagnification);
Run("Dock 左右停靠：几何、放大轴与内侧隆起、触发区、避让顶栏与任务栏、v58 迁移", TestDockSideDocking);
Run("Dock 设置页文案：底部保持原文，左右停靠时按边命名", TestDockEdgeWording);
Run("Dock 内边距按两侧改变厚度，保留按钮和边框空间", TestDockInnerPadding);
Run("Dock 距底部高度默认等于原固定间距并被钳制", TestDockBottomGap);
Run("Dock 隐藏把手几何：默认角位、钳制与左右展开锚定", TestDockHandleGeometry);
Run("Dock 隐藏把手位置状态规范化", TestDockHandleState);
Run("应用闪烁提醒在激活或关闭窗口后清除", TestDockAttention);
Run("异步处理 Dock 提醒时保留新收到的提醒", TestDiscardAttentionSnapshot);
Run("底部与顶部水平居中几何", TestHorizontalCentering);
Run("左右垂直几何", TestVerticalGeometry);
Run("固定/运行/活动/分组状态映射", TestDockItemStateMapping);
Run("固定项名称归一：保存名就是程序文件名时换成规范名称，其余名称与身份保持不变", TestPinnedNameCanonicalizedOnNormalize);
Run("固定应用关窗后保留后台运行指示，退出后清除", TestDockBackgroundRunning);
Run("固定应用可在运行时移入运行区，退出后恢复固定顺序", TestSeparateRunningPins);
Run("AppBar 预留、释放与重建路径", TestAppBarReservation);
Run("资源管理器阻塞时限制等待，迟到的预留先释放再重试", TestAppBarCallGate);
Run("AppBar 位置通知不与其他贴边工具栏互相抢占", TestAppBarPositionGuard);
Run("最大化让出预留空间的判定规则", TestDockVacateRules);
Run("固定应用身份键规则", TestDockPinIdentityKey);
Run("固定应用与运行分组匹配规则", TestDockPinMatches);
Run("可执行文件固定项优先匹配普通窗口分组", TestExecutablePinPrefersPlainGroup);
Run("Chrome 与网页应用按独立身份显示运行状态", TestBrowserAndWebAppDockPlacement);
Run("ChatGPT 固定与取消固定时在 Dock 两区间移动", TestPackagedAppDockPlacement);
Run("微信在窗口与托盘间切换时只显示一个运行项", TestTrayAppDockPlacement);
Run("从运行分组创建固定项", TestDockPinCreateFromGroup);
Run("从可执行文件创建固定项", TestDockPinCreateFromExecutable);
Run("固定操作去重、插入与钳制", TestDockPin);
Run("取消固定", TestDockUnpin);
Run("移动固定项顺序", TestDockMove);
Run("固定状态规范化", TestDockNormalize);
Run("Dock 自动隐藏初始为显示", TestDockAutoHideStartsShown);
Run("无重叠时保持显示", TestDockAutoHideNoOverlapStaysShown);
Run("托盘里的应用闪烁：固定图标显示提醒，激活后清除", TestDockAttentionForTrayApp);
Run("Dock 结束应用：保护系统与自身进程，匹配普通/子目录启动器与打包应用", TestDockQuitRules);
Run("固定的启动器图标匹配子目录里的真实进程，且不误吞同目录或系统程序", TestDockPinLauncherStub);
Run("固定的 Steam 认领 steamwebhelper 的窗口分组，不牵连同目录其他程序与未列入的程序", TestDockPinSteamWindowHost);
Run("WPS 启动器只合并本安装目录的目标窗口，保留独立固定项", TestDockPinWpsWindowHost);
Run("提醒弹跳：次数随动画档位、系统开关和设置变化，同一应用有间隔", TestDockBounceRules);
Run("始终自动隐藏：无重叠也收起，指针到边缘才出现", TestDockAutoHideAlways);
Run("从把手唤出正中 Dock：跨越期间保留宽限，进入条带或全屏立即清零", TestDockHandleRevealGrace);
Run("Dock 玻璃着色与回退规则：自定义使用完整浓度、省电与关闭实时毛玻璃自动回退", TestDockGlassRules);
Run("重叠超过延迟后才隐藏且仅触发一次", TestDockAutoHideDelay);
Run("指针进入唤出区域应立即显示并重置计时器", TestDockAutoHidePointerRevealResetsTimer);
Run("指针悬停在 Dock 上应立即显示", TestDockAutoHidePointerOverDockShowsImmediately);
Run("唤出区从悬空 Dock 底边延伸到屏幕底", TestDockRevealRules);
Run("前台全屏应立即隐藏", TestDockAutoHideFullScreenHidesImmediately);
Run("全屏优先于进行中的交互", TestDockAutoHideFullScreenOverridesInteraction);
Run("资源管理器桌面、任务栏与账户提示窗口不算全屏应用", TestShellSurfaceWindows);
Run("v12 状态迁移到 v13 应补齐 Dock 默认值", TestDockStateV12Migration);
Run("v24 状态迁移后应补 Dock 新设置默认值", TestDockStateV24Migration);
Run("v25 状态迁移后把手位置保持默认角位", TestDockStateV25Migration);
Run("v31 状态迁移保留个人内容并开启开始菜单入口", TestStartMenuMigration);
Run("Dock 状态保存与加载往返保留顺序与取值", TestDockStateRoundTrip);
Run("重复固定项保存后应去重", TestDockStateDuplicatePinsDeduped);
Run("隐藏的应用不出现在 Dock 且可恢复", TestDockHiddenApps);
Run("已固定应用不被跨身份隐藏项吞掉窗口组且隔离浏览器 PWA", TestDockHiddenPinnedCrossIdentity);
Run("总览卡和独立托盘临时持有前台时 Dock 评估原窗口", TestDockForegroundRules);
Run("文件夹与文件固定项：识别、去重、不匹配运行窗口", TestPathPins);
Run("Dock 文件夹栈：只对普通路径固定项生效，两级浏览与条目上限", TestFolderStackRules);
Run("Dock 拖动排序：点击后残留的按下记录不会让之后别处的按住滑动拖走该图标", TestPressDragTracker);
Run("文件夹与文件固定项保存往返且不进入主题导出", TestPathPinsPersistAndStayOutOfThemes);
Run("拖拽文件到应用判定是否直接打开及收集有效目标", TestDockFileDropCanOpenFilesAndDecide);
Run("拖拽文件命令行参数转义与悬停 500ms 唤起状态机", TestDockFileDropLaunchArgumentsAndHoverState);
Run("Dock 顶层窗口过滤规则：排除零尺寸、穿透阴影与无标题禁用辅助窗", TestTopLevelWindowFilterRules);
Run("顶栏提醒窗口直接激活判定：目录内无窗口可用时只接受可交互的外部顶层窗口", TestAttentionWindowDirectActivationRule);
Run("Dock 激活目标选择：WPS 最小化主窗优先于未最小化的禁用辅助窗", TestSelectActivationTarget);
Run("Dock 只在没有新输入或前台切换时重试激活", TestForegroundRequestRetry);
Run("Dock 权限隔离提示文案：区分目标提权、前台提权与常规拦截", TestActivationBlockedMessages);
Run("Dock 代表窗口解析：隐藏或工具窗弹窗不得连带丢弃主窗口", TestRepresentativeWindowResolution);
Run("Dock 选窗优先级：有标题最小化主窗优先于无标题辅助窗，且尊重最近最小化记录", TestSelectActivationTargetMinimizedTitleOverUntitledHelper);
Run("Dock 权限三态提示与最小化受阻文案：区分已提权与权限未知", TestElevationThreeStateAndMinimizeMessages);
Run("自身管理员模式告警规则：仅在资源管理器普通权限时提醒，UAC 关闭不误报", TestProcessElevationWarningRules);
Run("免激活右键菜单防闪退与外部点击收起状态机", TestMenuDismissState);
Run("智能隐藏瞬态右键菜单/弹窗宿主重叠与最大化合并规则", TestTransientPopupSmartHideRules);
Run("Dock 按任务栏和托盘的实际遮挡让位", TestSystemSurfaceYieldAndEdgeInference);
Run("最小化后被动聚焦自动隐藏任务栏的恢复守卫规则", TestTaskbarPassiveFocusRules);
Run("微信双开提醒：跨实例托盘闪烁、辅助进程归属和最近闪烁优先", TestDualWeChatAttentionAndReveal);
Run("微信辅助进程按父进程创建时间和最近的主程序归属", TestWeChatHelperProcessIdentity);
Run("微信托盘唤回区分已退出进程与未能读取身份的运行进程", TestRunningTrayCandidateSnapshot);
Run("Dock 结束应用：同目录托盘宿主/子进程/启动器联动清理与系统/多应用安全边界", TestDockQuitProcessTreeAndSafety);
Run("Dock 管理员窗口按需辅助规则：决策状态机、管道校验、Schema v75 迁移与主题隔离", TestElevatedWindowControlRulesAndPersistence);
Run("Dock 悬停窗口预览规则：双段延迟、放大避让、四边夹紧、紧凑列表降级、动态桥接与 Schema v76 迁移", TestDockHoverWindowPreviewRulesAndPersistence);
Run("静默托盘首次补齐期间 Dock 不对瞬态任务栏或折叠区让位，但保留全局系统菜单让位", TestSilentTrayBootstrapDockYieldSuppression);
Run("Dock 托盘闭环唤醒防连点自取消：覆盖双开微信、启动器路径差异与跨应用取代", TestRapidRepeatClickProtectionRules);
Run("Steam 跨模块归属一致性：SameApp、先隐藏后固定、隐藏过滤与后台运行小点", TestSteamCrossModuleConsistency);
Run("Dock 悬停预览高 DPI 最小化标题栏存根阈值过滤", TestDockPreviewHighDpiMinimizedStubThreshold);
Run("Dock 后台进程扫描退避规则：无变化递增至 10 秒，有活动立即回落 2 秒", TestDockBackgroundScanBackoffRules);
Run("Dock 控制中心磁贴：默认 7 项、可选通知中心、增删排序与上限、未知项丢弃", TestDockControlCenterTiles);
Run("Dock 小组件：占格、天气与时间文字", TestDockWidgets);
Run("游戏防误触：工作区覆盖需核验游戏身份，Dock 刚弹出时不接点击", TestGameGuards);

if (failures.Count > 0)
{
    Console.Error.WriteLine(string.Join(Environment.NewLine, failures));
    return 1;
}

Console.WriteLine("全部 Dock 核心测试通过。");
return 0;

void Run(string name, Action test)
{
    try
    {
        test();
        Console.WriteLine($"通过：{name}");
    }
    catch (Exception exception)
    {
        failures.Add($"失败：{name} - {exception}");
    }
}

static void TestDockGeometry()
{
    var monitor = new PixelRect(-1920, -100, 0, 980);

    AssertEqual(
        new PixelRect(-1920, -100, -1872, 980),
        DockGeometry.Calculate(monitor, DockEdge.Left, 48),
        "左侧 Dock 几何错误");
    AssertEqual(
        new PixelRect(-1920, -100, 0, -52),
        DockGeometry.Calculate(monitor, DockEdge.Top, 48),
        "顶部 Dock 几何错误");
    AssertEqual(
        new PixelRect(-48, -100, 0, 980),
        DockGeometry.Calculate(monitor, DockEdge.Right, 48),
        "右侧 Dock 几何错误");
    AssertEqual(
        new PixelRect(-1920, 932, 0, 980),
        DockGeometry.Calculate(monitor, DockEdge.Bottom, 48),
        "底部 Dock 几何错误");

    Assert(monitor.HasArea, "有效显示器矩形应有面积");
    Assert(monitor.Intersects(new PixelRect(-100, 0, 100, 100)), "负坐标矩形应正确相交");
    Assert(!monitor.Intersects(new PixelRect(0, 0, 100, 100)), "仅边缘接触不应视为相交");
}

static void TestNativeTaskbarGeometry()
{
    var monitor = new PixelRect(-1920, -100, 0, 980);
    foreach (var edge in Enum.GetValues<DockEdge>())
    {
        var taskbar = DockGeometry.Calculate(monitor, edge, 48);
        AssertEqual<DockEdge?>(edge, TaskbarLayoutRules.GetEdge(taskbar, monitor, monitor),
            "原生任务栏应识别所在边缘");
        var safe = TaskbarLayoutRules.AvoidTaskbar(monitor, monitor, taskbar, edge, 0);
        Assert(!safe.Intersects(taskbar), "安全区域应让出原生任务栏全部范围");
    }
    AssertEqual<DockEdge?>(null,
        TaskbarLayoutRules.GetEdge(new PixelRect(-1800, 200, -100, 248), monitor, monitor),
        "未知悬浮布局不应猜测任务栏边缘");
    var retainedWorkArea = monitor with { Top = -20 };
    var topTaskbarBelowExistingReservation = new PixelRect(-1920, -68, 0, -20);
    AssertEqual<DockEdge?>(DockEdge.Top,
        TaskbarLayoutRules.GetEdge(topTaskbarBelowExistingReservation, monitor, retainedWorkArea),
        "已有顶栏预留不能掩盖工作区边界上的原生顶部任务栏");
    Assert(!TopBarReserveRules.ShouldReserve(true, true, monitor, retainedWorkArea,
        nativeTopEdgeOccupied: true), "确认原生顶部任务栏后必须释放已有顶栏预留");
    Assert(TopBarReserveRules.ShouldReserve(true, true, monitor, retainedWorkArea),
        "仅有自己的预留时应保持原有行为");
    var hiddenTop = new PixelRect(-1920, -146, 0, -98);
    var inset = TaskbarLayoutRules.AvoidTaskbar(monitor, monitor, hiddenTop, DockEdge.Top, 8);
    AssertEqual(-92, inset.Top, "顶部自动隐藏时应保留原生唤出边缘");
    Assert(!TopBarRevealRules.IsInRevealZone(-1000, -100, inset, 2),
        "原生顶部唤出边缘不应同时唤出顶栏");
    Assert(TopBarRevealRules.IsInRevealZone(-1000, -92, inset, 2),
        "移到让出后的顶栏位置应可唤出");

    // 自动隐藏任务栏展开瞬间不应把 48px 整条当成常驻禁区：四边均应按 8px 唤出条避让。
    foreach (var edge in Enum.GetValues<DockEdge>())
    {
        var revealStrip = DockGeometry.Calculate(monitor, edge, 8);
        var autoHideSafe = TaskbarLayoutRules.AvoidTaskbar(monitor, monitor, revealStrip, edge, 8);
        var expected = edge switch
        {
            DockEdge.Left => monitor with { Left = monitor.Left + 8 },
            DockEdge.Top => monitor with { Top = monitor.Top + 8 },
            DockEdge.Right => monitor with { Right = monitor.Right - 8 },
            DockEdge.Bottom => monitor with { Bottom = monitor.Bottom - 8 },
            _ => monitor
        };
        AssertEqual(expected, autoHideSafe, $"自动隐藏任务栏在 {edge} 边应仅按 8px 唤出条避让");
    }
}

static void TestInvalidThickness()
{
    var monitor = new PixelRect(0, 0, 1920, 1080);
    AssertThrows<ArgumentOutOfRangeException>(
        () => DockGeometry.Calculate(monitor, DockEdge.Bottom, 0),
        "厚度 0 应被拒绝");
    AssertThrows<ArgumentOutOfRangeException>(
        () => DockGeometry.Calculate(monitor, DockEdge.Left, 1921),
        "垂直 Dock 厚度超过显示器宽度应被拒绝");
    AssertThrows<ArgumentOutOfRangeException>(
        () => DockGeometry.Calculate(monitor, DockEdge.Top, 1081),
        "水平 Dock 厚度超过显示器高度应被拒绝");
}

static void TestDockAttention()
{
    var chat = new WindowGroup("exe:chat", "微信", [Window(101, 1, "微信", null, @"C:\Apps\Weixin.exe")]);
    var browser = new WindowGroup("exe:browser", "浏览器", [Window(202, 2, "网页", null, @"C:\Apps\Browser.exe")]);
    var attention = new DockAttention();
    Assert(!attention.Wants(chat), "初始不应有提醒");
    Assert(attention.Flashed(101, 1), "闪烁应记录提醒");
    Assert(!attention.Flashed(101, 1), "重复闪烁不应重复记录");
    Assert(attention.Wants(chat) && !attention.Wants(browser), "只有闪烁窗口所属的应用有提醒");
    Assert(!attention.Flashed(0, 1), "空窗口句柄不应记录");
    Assert(attention.Cleared(101) && !attention.Wants(chat), "激活窗口后提醒应清除");
    attention.Flashed(101, 1);
    attention.Flashed(202, 2);
    attention.RemoveRange([101]);
    Assert(!attention.Wants(chat) && attention.Wants(browser), "已销毁的窗口不应保留提醒");

    // 聊天应用常从隐藏消息窗口发起闪烁：句柄不在枚举里，同进程的可见窗口也要亮标记。
    var hidden = new WindowGroup("exe:hidden", "聊天", [Window(301, 7, "聊天", null, @"C:\Apps\Chat.exe")]);
    attention.Flashed(999, 7);
    Assert(attention.Wants(hidden), "同进程的窗口应命中闪烁标记");
    Assert(
        attention.MarkedWindows.Contains(999),
        "不在枚举里的闪烁句柄应保留标记");
    Assert(!attention.Closed(888) && attention.Wants(hidden), "同进程无关辅助窗口销毁不应清掉未读提醒");
    Assert(attention.Cleared(301, 7) && !attention.Wants(hidden), "激活同进程的可见主窗口应清除隐藏消息窗口标记");

    attention.Flashed(999, 7);
    attention.RemoveRange([999]);
    Assert(!attention.Wants(hidden), "隐藏闪烁窗口销毁后标记清除");
}

static void TestDockIconSize()
{
    AssertEqual(DockLayoutMetrics.ItemCellDip, DockLayoutMetrics.ItemCell(DockState.DefaultIconSize), "默认图标大小应保持原单元宽度");
    AssertEqual(DockLayoutMetrics.DockThicknessDip, DockLayoutMetrics.Thickness(DockState.DefaultIconSize), "默认图标大小应保持原高度");
    AssertEqual(88d, DockLayoutMetrics.ItemCell(64), "64 图标的单元宽度");
    AssertEqual(92d, DockLayoutMetrics.Thickness(64), "64 图标的 Dock 高度（上下内边距收紧为 5）");
    Assert(
        DockLayoutMetrics.ContentLengthForItems(5, 64) > DockLayoutMetrics.ContentLengthForItems(5, 32),
        "图标越大 Dock 越宽");

    var state = new DockState { IconSize = 200 };
    DockPinRules.Normalize(state);
    AssertEqual(DockState.MaximumIconSize, state.IconSize, "过大的图标大小应钳制");
    state.IconSize = double.NaN;
    DockPinRules.Normalize(state);
    AssertEqual(DockState.DefaultIconSize, state.IconSize, "无效图标大小应回到默认值");
}

static void TestDockInnerPadding()
{
    var state = new DockState();
    AssertEqual(5d, state.InnerPaddingDip, "默认每侧留白");
    foreach (var size in new[] { 24d, 40d, 64d })
    {
        AssertEqual(size + 28, DockLayoutMetrics.Thickness(size, state.InnerPaddingDip), "默认 Dock 厚度");
        AssertEqual(size + 18, DockLayoutMetrics.Thickness(size, 0), "零留白应容纳按钮及两侧边框");
        AssertEqual(size + 42, DockLayoutMetrics.Thickness(size, DockState.MaximumInnerPaddingDip), "两侧各加 12 DIP");
    }
    foreach (var (value, expected) in new[] { (-1d, 0d), (100d, 12d), (double.NaN, 5d), (double.PositiveInfinity, 5d) })
    {
        state.InnerPaddingDip = value;
        DockPinRules.Normalize(state);
        AssertEqual(expected, state.InnerPaddingDip, "内边距越界或无效时应恢复到有效范围");
    }
}

static void TestDockBottomGap()
{
    AssertEqual(DockLayoutMetrics.EdgeGapDip, DockState.DefaultBottomGapDip, "默认距底高度应等于原固定间距");

    var state = new DockState { BottomGapDip = 200 };
    DockPinRules.Normalize(state);
    AssertEqual(DockState.MaximumBottomGapDip, state.BottomGapDip, "过大的距底高度应钳制");
    state.BottomGapDip = -12;
    DockPinRules.Normalize(state);
    AssertEqual(DockState.MinimumBottomGapDip, state.BottomGapDip, "负的距底高度应钳制");
    state.BottomGapDip = double.NaN;
    DockPinRules.Normalize(state);
    AssertEqual(DockState.DefaultBottomGapDip, state.BottomGapDip, "无效距底高度应回到默认值");
}

static void TestDockVacateRules()
{
    var defaults = new DockState();
    Assert(
        DockVacateRules.ShouldReleaseForMaximized(DockVisibilityMode.ReserveWorkArea, true, true),
        "保留模式且开启开关且前台在该显示器最大化时应让出");
    Assert(
        !DockVacateRules.ShouldReleaseForMaximized(DockVisibilityMode.ReserveWorkArea, true, false),
        "前台未最大化时不应让出");
    Assert(
        !DockVacateRules.ShouldReleaseForMaximized(DockVisibilityMode.ReserveWorkArea, false, true),
        "开关关闭时不应让出");
    Assert(
        !DockVacateRules.ShouldReleaseForMaximized(DockVisibilityMode.SmartHide, true, true),
        "智能隐藏模式无需让出规则");
    Assert(
        !defaults.ReleaseWhenMaximized,
        "DockState.ReleaseWhenMaximized 默认应关闭，避免始终显示模式下最大化窗口时误隐藏");
    Assert(
        DockVacateRules.ShouldReleaseForMaximized(DockVisibilityMode.ReserveWorkArea, true, false,
            defaults.ReleaseForBackgroundMaximizedWindow, backgroundMaximizedOnDockMonitor: true),
        "启用最大化让出后，焦点切到小窗口时默认继续为同屏后台最大化窗口让出空间");
    Assert(
        !DockVacateRules.ShouldReleaseForMaximized(DockVisibilityMode.ReserveWorkArea, true, false,
            releaseForBackgroundMaximizedWindow: false, backgroundMaximizedOnDockMonitor: true),
        "关闭后台选项后，焦点切到小窗口时应恢复预留");
    Assert(
        !DockVacateRules.ShouldReleaseForMaximized(DockVisibilityMode.ReserveWorkArea, true, false,
            releaseForBackgroundMaximizedWindow: true, backgroundMaximizedOnDockMonitor: false),
        "同屏最后一个最大化窗口还原后应恢复预留，其他屏幕最大化不影响 Dock");
    Assert(
        !DockVacateRules.ShouldReleaseForMaximized(DockVisibilityMode.ReserveWorkArea, false, false,
            releaseForBackgroundMaximizedWindow: true, backgroundMaximizedOnDockMonitor: true),
        "最大化让出总开关关闭时不采用后台选项");
    Assert(
        DockVacateRules.IsTrueFullScreen(true, false),
        "几何铺满且未最大化应视为真全屏");
    Assert(
        !DockVacateRules.IsTrueFullScreen(true, true),
        "最大化铺满（如任务栏自动隐藏时）不应视为真全屏");
    Assert(
        !DockVacateRules.IsTrueFullScreen(false, true),
        "未铺满显示器不是全屏");
    Assert(
        !DockVacateRules.IsTrueFullScreen(true, false, hasStandardWindowChrome: true, isToolOrOverlayWindow: false, isTopmost: false),
        "带标准标题栏与可调边框的非置顶满屏窗口不应误判为真全屏");
    Assert(
        DockVacateRules.IsTrueFullScreen(true, false, hasStandardWindowChrome: true, isToolOrOverlayWindow: false, isTopmost: true),
        "置顶全屏窗口（如部分全屏播放器/远程桌面）仍应视为真全屏");
    Assert(
        !DockVacateRules.IsTrueFullScreen(true, false, hasStandardWindowChrome: false, isToolOrOverlayWindow: true, isTopmost: true),
        "工具窗口或穿透遮罩即使铺满置顶也不应视为真全屏");
    Assert(
        DockVacateRules.IsEffectiveFullScreen(foregroundIsTrueFullScreen: false, backingWindowIsTrueFullScreen: true),
        "全屏应用弹出的下载气泡或另存为对话框抢占焦点时，背后全屏主窗仍应维持有效全屏态");
    Assert(
        !DockVacateRules.IsEffectiveFullScreen(foregroundIsTrueFullScreen: false, backingWindowIsTrueFullScreen: false),
        "前台与所属背后窗口均非全屏时不应误判为全屏");
    Assert(
        !DockVacateRules.ShouldRevealOnAttention(usesSmartHide: true, revealOnAttention: true, isFullScreen: true),
        "真全屏期间收到 HSHELL_FLASH 提醒不得弹出智能隐藏的 Dock");
    Assert(
        DockVacateRules.ShouldRevealOnAttention(usesSmartHide: true, revealOnAttention: true, isFullScreen: false),
        "非全屏且开启提醒唤出时允许智能隐藏 Dock 短暂显现");
    Assert(
        !DockVacateRules.ShouldRevealOnAttention(usesSmartHide: true, revealOnAttention: true, isFullScreen: false, isSuppressed: true),
        "关闭或抑制状态下不得因提醒弹出 Dock");

    // 只有瞬态弹窗/下载气泡/对话框才允许按同进程继承背后窗口的全屏态，切到同浏览器的普通窗口不得误继承。
    Assert(
        DockVacateRules.IsTransientFullScreenChildWindow(
            isZoomed: false, isPopup: true, isDialogClass: false, isToolWindow: false, hasStandardResizableFrame: false, isAppWindow: false),
        "无框下载气泡（WS_POPUP）应允许继承同进程背后全屏态");
    Assert(
        DockVacateRules.IsTransientFullScreenChildWindow(
            isZoomed: false, isPopup: false, isDialogClass: true, isToolWindow: false, hasStandardResizableFrame: true, isAppWindow: false),
        "另存为对话框（#32770）应允许继承全屏态");
    Assert(
        !DockVacateRules.IsTransientFullScreenChildWindow(
            isZoomed: false, isPopup: false, isDialogClass: false, isToolWindow: false, hasStandardResizableFrame: true, isAppWindow: false),
        "同浏览器进程的普通可调尺寸窗口不得误继承另一全屏窗口的全屏态");

    // 150%/125% 分数缩放下 DWM 扩展边框可能向内舍入 1-2 像素，仍应识别为铺满显示器。
    var monitor2560 = new PixelRect(0, 0, 2560, 1600);
    Assert(
        DockVacateRules.CoversMonitor(new PixelRect(0, 0, 2560, 1600), monitor2560),
        "精确贴合四边应判为铺满显示器");
    Assert(
        DockVacateRules.CoversMonitor(new PixelRect(1, 0, 2559, 1599), monitor2560),
        "150% 分数缩放向内舍入 1-2 像素的全屏视频仍应判为铺满显示器");
    Assert(
        !DockVacateRules.CoversMonitor(new PixelRect(0, 47, 2560, 1468), monitor2560),
        "遵守顶栏与底栏预留工作区的最大化窗口不应判为铺满显示器");
    Assert(
        !DockVacateRules.CoversMonitor(new PixelRect(0, 0, 2560, 1596), monitor2560),
        "距底边超过容差的窗口不应判为铺满显示器");
    Assert(
        DockVacateRules.CoversMonitor(new PixelRect(-1919, -1080, -1, -1), new PixelRect(-1920, -1080, 0, 0)),
        "负坐标副屏同样支持 1-2 像素舍入容差");

    // 预留模式下的 Dock 让位：全屏视频（即便仍带最大化或标准边框标记）、跨屏覆盖底边的网页应让出，
    // 遵守工作区的最大化窗口、拖到 Dock 附近的普通浮窗和透明覆盖层不应触发让位。
    var bottomDock = new PixelRect(520, 1474, 2040, 1558);
    Assert(
        DockVacateRules.ShouldReservedDockYield(
            isTrueFullScreen: false,
            coversMonitor: true,
            foregroundOwnProcess: false,
            isToolOrOverlayWindow: false,
            foregroundBounds: monitor2560,
            dockBounds: bottomDock,
            monitorBounds: monitor2560,
            edge: DockEdge.Bottom),
        "预留模式下铺满显示器的全屏视频即便未满足真全屏样式条件也应让出 Dock");
    Assert(
        DockVacateRules.ShouldReservedDockYield(
            isTrueFullScreen: false,
            coversMonitor: false,
            foregroundOwnProcess: false,
            isToolOrOverlayWindow: false,
            foregroundBounds: new PixelRect(0, 47, 2560, 1600),
            dockBounds: bottomDock,
            monitorBounds: monitor2560,
            edge: DockEdge.Bottom),
        "跨整条底边并盖过预留 Dock 的浏览器/全屏视频应让出 Dock");
    Assert(
        !DockVacateRules.ShouldReservedDockYield(
            isTrueFullScreen: false,
            coversMonitor: false,
            foregroundOwnProcess: false,
            isToolOrOverlayWindow: false,
            foregroundBounds: new PixelRect(0, 47, 2560, 1468),
            dockBounds: bottomDock,
            monitorBounds: monitor2560,
            edge: DockEdge.Bottom),
        "正常停在预留工作区上方的最大化窗口不得让出 Dock");
    Assert(
        !DockVacateRules.ShouldReservedDockYield(
            isTrueFullScreen: false,
            coversMonitor: false,
            foregroundOwnProcess: false,
            isToolOrOverlayWindow: false,
            foregroundBounds: new PixelRect(600, 700, 1700, 1590),
            dockBounds: bottomDock,
            monitorBounds: monitor2560,
            edge: DockEdge.Bottom),
        "用户拖到底部的小浮窗不应把预留 Dock 压到后面");
    Assert(
        !DockVacateRules.ShouldReservedDockYield(
            isTrueFullScreen: false,
            coversMonitor: true,
            foregroundOwnProcess: true,
            isToolOrOverlayWindow: false,
            foregroundBounds: monitor2560,
            dockBounds: bottomDock,
            monitorBounds: monitor2560,
            edge: DockEdge.Bottom),
        "冰蓝自身窗口（如总览卡）不应触发预留 Dock 让位");
    Assert(
        !DockVacateRules.ShouldReservedDockYield(
            isTrueFullScreen: false,
            coversMonitor: true,
            foregroundOwnProcess: false,
            isToolOrOverlayWindow: true,
            foregroundBounds: monitor2560,
            dockBounds: bottomDock,
            monitorBounds: monitor2560,
            edge: DockEdge.Bottom),
        "透明穿透工具覆盖层不应触发预留 Dock 让位");
    var leftDock = new PixelRect(42, 300, 126, 1300);
    Assert(
        DockVacateRules.ShouldReservedDockYield(
            isTrueFullScreen: false,
            coversMonitor: false,
            foregroundOwnProcess: false,
            isToolOrOverlayWindow: false,
            foregroundBounds: new PixelRect(0, 47, 2560, 1600),
            dockBounds: leftDock,
            monitorBounds: monitor2560,
            edge: DockEdge.Left),
        "左侧停靠且有顶栏时，跨屏覆盖左侧预留条的窗口应让出 Dock");
    Assert(
        !DockVacateRules.ShouldReservedDockYield(
            isTrueFullScreen: false,
            coversMonitor: false,
            foregroundOwnProcess: false,
            isToolOrOverlayWindow: false,
            foregroundBounds: new PixelRect(132, 47, 2560, 1600),
            dockBounds: leftDock,
            monitorBounds: monitor2560,
            edge: DockEdge.Left),
        "正常停在左侧预留区右侧的窗口不应让出左侧 Dock");
    Assert(
        !DockVacateRules.IsTransientFullScreenChildWindow(
            isZoomed: true, isPopup: true, isDialogClass: false, isToolWindow: false, hasStandardResizableFrame: false, isAppWindow: false),
        "最大化窗口不得作为瞬态弹窗继承全屏态");
}

static void TestDockHandleGeometry()
{
    var workArea = new PixelRect(0, 0, 1920, 1032);

    // 默认角位：工作区右端、与 Dock 同带（距底等于 Dock 的边距）。
    AssertEqual(
        new PixelRect(1860, 960, 1904, 1004),
        DockHandleGeometry.Default(workArea, 44, 16, 28),
        "默认把手角位错误");

    AssertEqual(
        new PixelRect(0, 0, 44, 44),
        DockHandleGeometry.Default(new PixelRect(0, 0, 0, 0), 44, 16, 28),
        "退化工作区应回退原点");

    // 拖出工作区被钳制回来并保持尺寸；工作区内不动。
    AssertEqual(
        new PixelRect(0, 0, 44, 44),
        DockHandleGeometry.ClampToWorkArea(new PixelRect(-50, -50, -6, -6), workArea),
        "拖出左上应钳制回工作区");
    AssertEqual(
        new PixelRect(1876, 988, 1920, 1032),
        DockHandleGeometry.ClampToWorkArea(new PixelRect(2000, 1100, 2044, 1144), workArea),
        "拖出右下应钳制回工作区");
    Assert(
        DockHandleGeometry.ClampToWorkArea(new PixelRect(600, 500, 644, 544), workArea)
            == new PixelRect(600, 500, 644, 544),
        "工作区内的把手不应被移动");

    // 右半屏把手：Dock 行在其左侧、底部对齐。
    AssertEqual(
        new PixelRect(1352, 928, 1852, 1004),
        DockHandleGeometry.ExpandedDock(new PixelRect(1860, 960, 1904, 1004), workArea, 76, 500, 8),
        "右半屏展开锚定错误");

    // 左半屏把手：Dock 行在其右侧。
    AssertEqual(
        new PixelRect(72, 928, 572, 1004),
        DockHandleGeometry.ExpandedDock(new PixelRect(20, 960, 64, 1004), workArea, 76, 500, 8),
        "左半屏展开锚定错误");

    // 展开行宽受 Dock 常规位置的 65% 上限钳制。
    var capped = DockHandleGeometry.ExpandedDock(new PixelRect(1860, 960, 1904, 1004), workArea, 76, 3000, 8);
    AssertEqual(1248, capped.Width, "展开行宽应受上限钳制");
    Assert(
        capped.Left >= workArea.Left && capped.Right <= workArea.Right,
        "展开行应留在工作区内");
}

static void TestDockHandleState()
{
    var state = new DockState { HiddenHandleLeftDip = 200, HiddenHandleTopDip = 300 };
    DockPinRules.Normalize(state);
    Assert(
        state.HiddenHandleLeftDip == 200 && state.HiddenHandleTopDip == 300,
        "有效把手位置应保留");

    state.HiddenHandleLeftDip = double.PositiveInfinity;
    DockPinRules.Normalize(state);
    Assert(
        state.HiddenHandleLeftDip is null && state.HiddenHandleTopDip is null,
        "非有限位置应回到默认角位");

    state.HiddenHandleLeftDip = 100;
    DockPinRules.Normalize(state);
    Assert(
        state.HiddenHandleLeftDip is null && state.HiddenHandleTopDip is null,
        "只有一侧的位置应整体作废");
}

static void TestKeepDragOutOfReservedEdges()
{
    var monitor = new PixelRect(0, 0, 2000, 1200);
    var none = (monitor, monitor);
    var bottom = (monitor, new PixelRect(0, 0, 2000, 1100));
    var top = (monitor, new PixelRect(0, 60, 2000, 1200));
    var left = (monitor, new PixelRect(80, 0, 2000, 1200));
    var right = (monitor, new PixelRect(0, 0, 1920, 1200));

    void Check(string name, (PixelRect Bounds, PixelRect WorkArea) area, PixelRect proposed, PixelRect expected)
    {
        var result = PlacementResolver.KeepDragOutOfReservedEdges(proposed, [area]);
        AssertEqual(expected, result, name);
        AssertEqual(
            result,
            PlacementResolver.KeepDragOutOfReservedEdges(result, [area]),
            name + "：再算一次不变");
        AssertEqual(
            result,
            PlacementResolver.KeepOutOfReservedEdges(result, area.Bounds, area.WorkArea),
            name + "：落位规则不再移动");
    }

    Check("底部预留", bottom, new PixelRect(300, 1000, 700, 1200), new PixelRect(300, 900, 700, 1100));
    Check("顶部预留", top, new PixelRect(300, 10, 700, 210), new PixelRect(300, 60, 700, 260));
    Check("左侧预留", left, new PixelRect(20, 300, 420, 500), new PixelRect(80, 300, 480, 500));
    Check("右侧预留", right, new PixelRect(1700, 300, 2100, 500), new PixelRect(1520, 300, 1920, 500));
    Check("无预留时可部分拖出屏幕", none, new PixelRect(-150, 1100, 250, 1300), new PixelRect(-150, 1100, 250, 1300));
    Check("底部预留时左侧无预留仍可越界", bottom, new PixelRect(-150, 1000, 250, 1200), new PixelRect(-150, 900, 250, 1100));
    Check("工作区内的位置不变", bottom, new PixelRect(300, 300, 700, 500), new PixelRect(300, 300, 700, 500));

    // The reported machine: 1234 px high with the work area ending at 1162, dragged to the lower-left corner.
    var reported = (new PixelRect(0, 0, 2194, 1234), new PixelRect(0, 27, 2194, 1162));
    Check("向左下角拖动停在工作区底边", reported, new PixelRect(10, 1100, 410, 1300), new PixelRect(10, 962, 410, 1162));
    Check("顶部预留，中心仍在屏内", reported, new PixelRect(10, 20, 410, 220), new PixelRect(10, 27, 410, 227));
    Check("顶部预留，中心移出屏幕时仍停在顶部预留边", reported, new PixelRect(10, -110, 410, 90), new PixelRect(10, 27, 410, 227));
    Check("底部预留，中心移出屏幕时仍停在工作区底边", reported, new PixelRect(10, 1140, 410, 1340), new PixelRect(10, 962, 410, 1162));
    Check("中心移出没有预留的一侧时不约束", reported, new PixelRect(-300, 400, 100, 600), new PixelRect(-300, 400, 100, 600));

    var leftScreen = (new PixelRect(0, 0, 1000, 800), new PixelRect(0, 0, 1000, 740));
    var rightScreen = (new PixelRect(1000, 0, 2000, 800), new PixelRect(1000, 0, 2000, 800));
    AssertEqual(
        new PixelRect(900, 650, 1300, 790),
        PlacementResolver.KeepDragOutOfReservedEdges(new PixelRect(900, 650, 1300, 790), [leftScreen, rightScreen]),
        "中心在无预留的屏幕上不受另一屏限制");

    // Centre in the gap between two monitors of different heights: the nearest monitor constrains it first.
    var gapLeft = (new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 980));
    var gapRight = (new PixelRect(1920, 0, 3200, 950), new PixelRect(1920, 0, 3200, 900));
    var gapRect = new PixelRect(1760, 965, 2160, 1115);
    var gapResult = PlacementResolver.KeepDragOutOfReservedEdges(gapRect, [gapLeft, gapRight]);
    AssertEqual(new PixelRect(1760, 750, 2160, 900), gapResult, "中心在显示器空隙时按最近的显示器约束");
    AssertEqual(
        gapResult,
        PlacementResolver.KeepDragOutOfReservedEdges(gapResult, [gapLeft, gapRight]),
        "显示器空隙的结果再算一次不变");
    AssertEqual(
        gapResult,
        PlacementResolver.KeepOutOfReservedEdges(gapResult, gapRight.Item1, gapRight.Item2),
        "显示器空隙的结果在所在显示器上不再移动");

    // Two monitors whose reserved edges push a wide card back and forth never settle: the capped result is
    // the last pass, and asking again gives the same answer.
    var swingUpper = (new PixelRect(0, 0, 1000, 1000), new PixelRect(0, 0, 900, 1000));
    var swingLower = (new PixelRect(100, 1000, 800, 2000), new PixelRect(200, 1000, 800, 2000));
    var swingRect = new PixelRect(0, 900, 1500, 1300);
    var swingResult = PlacementResolver.KeepDragOutOfReservedEdges(swingRect, [swingUpper, swingLower]);
    AssertEqual(swingRect, swingResult, "两屏预留边来回推挤时取最后一轮");
    AssertEqual(
        swingResult,
        PlacementResolver.KeepDragOutOfReservedEdges(swingResult, [swingUpper, swingLower]),
        "两屏预留边来回推挤时结果可重复");

    // The first constraint carries the centre onto another monitor, whose edges then apply.
    var upper = (new PixelRect(0, 0, 1000, 800), new PixelRect(0, 0, 1000, 700));
    var lower = (new PixelRect(0, 800, 1000, 1600), new PixelRect(0, 860, 1000, 1600));
    var chained = PlacementResolver.KeepDragOutOfReservedEdges(new PixelRect(100, -900, 500, 900), [upper, lower]);
    AssertEqual(new PixelRect(100, 860, 500, 2660), chained, "中心换屏后按新屏再约束");
    AssertEqual(
        chained,
        PlacementResolver.KeepDragOutOfReservedEdges(chained, [upper, lower]),
        "中心换屏后的结果再算一次不变");
    AssertEqual(
        new PixelRect(300, 540, 500, 740),
        PlacementResolver.KeepDragOutOfReservedEdges(new PixelRect(300, 600, 500, 800), [leftScreen, rightScreen]),
        "中心在有预留的屏幕上受限");
    AssertEqual(
        new PixelRect(300, 600, 500, 800),
        PlacementResolver.KeepDragOutOfReservedEdges(new PixelRect(300, 600, 500, 800), []),
        "没有显示器时原样返回");
}

static void TestKeepOutOfReservedEdges()
{
    // A 2560×1440 monitor whose bottom 190 px are reserved by the taskbar and the dock.
    var monitor = new PixelRect(0, 0, 2560, 1440);
    var workArea = new PixelRect(0, 0, 2560, 1250);

    AssertEqual(
        new PixelRect(640, 1130, 1660, 1250),
        PlacementResolver.KeepOutOfReservedEdges(new PixelRect(640, 1278, 1660, 1398), monitor, workArea),
        "落在 Dock 占用区域内的卡片应上移到工作区底边");
    AssertEqual(
        new PixelRect(640, 1130, 1660, 1250),
        PlacementResolver.KeepOutOfReservedEdges(new PixelRect(640, 1200, 1660, 1320), monitor, workArea),
        "被 Dock 盖住一部分的卡片也应完整回到工作区");

    var inside = new PixelRect(90, 90, 600, 300);
    AssertEqual(
        inside,
        PlacementResolver.KeepOutOfReservedEdges(inside, monitor, workArea),
        "工作区内的卡片不应移动");
    var parkedOffLeft = new PixelRect(-120, 200, 280, 500);
    AssertEqual(
        parkedOffLeft,
        PlacementResolver.KeepOutOfReservedEdges(parkedOffLeft, monitor, workArea),
        "没有被占用的屏幕边缘不应限制卡片");
    AssertEqual(
        new PixelRect(100, 0, 500, 1300),
        PlacementResolver.KeepOutOfReservedEdges(new PixelRect(100, 100, 500, 1400), monitor, workArea),
        "比工作区更高的卡片应贴齐工作区顶边");

    var leftTaskbar = new PixelRect(80, 0, 2560, 1440);
    AssertEqual(
        new PixelRect(80, 300, 480, 600),
        PlacementResolver.KeepOutOfReservedEdges(new PixelRect(20, 300, 420, 600), monitor, leftTaskbar),
        "左侧被占用时卡片应右移到工作区内");

    // Scrollable file boxes clamp height at the bottom edge instead of shifting Top upward.
    AssertEqual(
        new PixelRect(100, 300, 466, 1250),
        PlacementResolver.KeepOutOfReservedEdgesClampingBottom(
            new PixelRect(100, 300, 466, 1380), monitor, workArea, minimumHeight: 166, isLocked: false),
        "超长文件收纳盒顶到底部保留区时应保持顶边位置不变并收紧高度");
    AssertEqual(
        new PixelRect(100, 300, 466, 1250),
        PlacementResolver.KeepOutOfReservedEdgesClampingBottom(
            new PixelRect(100, 300, 466, 1380), monitor, workArea, minimumHeight: 166, isLocked: true),
        "锁定的超长文件收纳盒顶到底部保留区时更不得上移顶边");
    AssertEqual(
        new PixelRect(100, 1150, 466, 1316),
        PlacementResolver.KeepOutOfReservedEdgesClampingBottom(
            new PixelRect(100, 1150, 466, 1400), monitor, workArea, minimumHeight: 166, isLocked: true),
        "锁定状态下即便剩余高度小于最小高度也不应上移顶边");

    AssertEqual(
        new PixelRect(100, 700, 466, 1250),
        PlacementResolver.FitExpandedWithinWorkArea(
            new PixelRect(100, 700, 466, 1350), workArea, minimumHeight: 166, anchorTop: true, isLocked: false),
        "文件收纳盒向下展开顶到工作区底边时应锚定顶边并收缩高度");
    AssertEqual(
        new PixelRect(100, 1150, 466, 1316),
        PlacementResolver.FitExpandedWithinWorkArea(
            new PixelRect(100, 1150, 466, 1400), workArea, minimumHeight: 166, anchorTop: true, isLocked: true),
        "锁定的文件收纳盒展开触底时不得改变顶边位置");
    AssertEqual(
        new PixelRect(100, 1084, 466, 1250),
        PlacementResolver.FitExpandedWithinWorkArea(
            new PixelRect(100, 1150, 466, 1400), workArea, minimumHeight: 166, anchorTop: true, isLocked: false),
        "未锁定且剩余空间不足最小高度时仅按最小高度微调顶边，而非按原超长高度大跨度上移");
    AssertEqual(
        new PixelRect(100, 700, 466, 1250),
        PlacementResolver.ResolveShownBounds(
            new PixelRect(100, 700, 466, 1300),
            placement: null,
            currentLayout: null,
            workAreas: [workArea],
            fallback: workArea,
            minimumWidth: 226,
            minimumHeight: 166,
            anchorTop: true,
            isLocked: true),
        "首次显示恢复时超长文件收纳盒也应锚定顶边并收紧高度，不把顶边往上顶");

    var topReservedWork = new PixelRect(0, 48, 2560, 1250);
    AssertEqual(
        new PixelRect(100, 48, 466, 448),
        PlacementResolver.KeepOutOfReservedEdgesClampingBottom(
            new PixelRect(100, 0, 466, 400), monitor, topReservedWork, minimumHeight: 166, isLocked: true),
        "顶栏占用顶部空间时即便是锁定的收纳盒也应让出顶栏标题区域");

    var upperWork = new PixelRect(0, -1080, 1920, -80);
    var lowerWork = new PixelRect(0, 0, 1920, 1000);
    AssertEqual(
        new PixelRect(100, -400, 466, -80),
        PlacementResolver.ResolveShownBounds(
            new PixelRect(100, -400, 466, 500),
            placement: null,
            currentLayout: null,
            workAreas: [upperWork, lowerWork],
            fallback: lowerWork,
            minimumWidth: 226,
            minimumHeight: 166,
            anchorTop: true,
            isLocked: true),
        "上下双屏跨屏显示恢复时应按顶边所在上屏收紧高度，而非跳到下屏");
}

static void TestPlacementRecovery()
{
    var primary = new PixelRect(0, 0, 1920, 1040);
    var disconnected = new PixelRect(-1600, 120, -1200, 420);
    AssertEqual(
        new PixelRect(0, 120, 400, 420),
        PlacementResolver.EnsureVisible(disconnected, [primary], primary),
        "断屏后的窗口应夹取到最近可用工作区");

    var stillVisible = new PixelRect(-30, 80, 170, 280);
    AssertEqual(
        stillVisible,
        PlacementResolver.EnsureVisible(stillVisible, [primary], primary),
        "达到最小可见宽高时不应改变原位置");

    AssertEqual(
        new PixelRect(1620, 740, 1920, 1040),
        PlacementResolver.EnsureVisible(new PixelRect(3000, 2000, 3300, 2300), [], primary),
        "没有工作区快照时应使用回退工作区");

    AssertEqual(
        PerformanceSamplingMode.Reduced,
        PerformanceSamplingRules.ResolveMode(fullScreenInFront: true, desktopHidden: false),
        "全屏应用在前台时应降低采样频率");
    AssertEqual(
        PerformanceSamplingMode.Reduced,
        PerformanceSamplingRules.ResolveMode(fullScreenInFront: false, desktopHidden: true),
        "桌面组件隐藏时应降低采样频率");
    AssertEqual(
        PerformanceSamplingMode.Normal,
        PerformanceSamplingRules.ResolveMode(fullScreenInFront: false, desktopHidden: false),
        "普通状态应保持正常采样");
}

static void TestDisplayArrivalRules()
{
    var primary = new PixelRect(0, 0, 1536, 824);
    var kept = new PixelRect(96, 96, 396, 296);

    var firstUse = DisplayArrivalRules.Gather(
        [kept, kept, new PixelRect(840, 96, 1140, 296)],
        [primary], primary, [new PixelRect(900, 120, 1200, 320)]);
    AssertEqual(kept, firstUse[0], "新布局应保留第一张有空间的卡片");
    Assert(!firstUse[1].Intersects(firstUse[0]) && !firstUse[2].Intersects(firstUse[1])
        && !firstUse[2].Intersects(new PixelRect(900, 120, 1200, 320)),
        "即使 Windows 已把卡片全部推入工作区，首次摆放也应避开已占位置");

    // 两张卡在已拔掉的右侧屏上，一张半出剩余屏的右下角。
    var targets = DisplayArrivalRules.Gather(
        [
            new PixelRect(1920, 96, 2220, 296),
            new PixelRect(1920, 480, 2220, 680),
            new PixelRect(1300, 700, 1600, 900),
            kept
        ],
        [primary],
        primary);

    AssertEqual(kept, targets[3], "已在工作区内的卡片应保持原位");
    AssertEqual(new PixelRect(1224, 96, 1524, 296), targets[0], "拔掉屏上的卡片应收拢到最近工作区边缘");
    AssertEqual(new PixelRect(1224, 480, 1524, 680), targets[1], "第二张卡应收拢到下方且不与第一张堆叠");
    AssertEqual(new PixelRect(408, 0, 708, 200), targets[2], "半出界卡片应收拢到不压任何卡片的位置");
    foreach (var target in targets)
    {
        AssertEqual(
            true,
            target.Left >= primary.Left && target.Right <= primary.Right
            && target.Top >= primary.Top && target.Bottom <= primary.Bottom,
            $"收拢后的卡片应完全在工作区内：{target}");
    }

    var stacked = DisplayArrivalRules.Gather(
        [new PixelRect(1920, 96, 2220, 296), new PixelRect(1920, 96, 2220, 296)],
        [primary],
        primary);
    AssertEqual(false, stacked[0].Intersects(stacked[1]), "原位重叠的两张卡收拢后应错开");
    AssertEqual(true, stacked[0].Top <= stacked[1].Top, "收拢应保持卡片原有的阅读顺序");

    // 已回原位的卡不进收拢列表（reserved），但收拢落位必须避让它们的占位。
    var avoidReserved = DisplayArrivalRules.Gather(
        [new PixelRect(1920, 96, 2220, 296)],
        [primary],
        primary,
        [new PixelRect(1224, 96, 1524, 296)]);
    AssertEqual(new PixelRect(0, 120, 300, 320), avoidReserved[0], "收拢应避开已回原位卡片的位置");

    // 屏满放不下时先按比例缩小找空位；顶部整条被占，只有缩到 70% 才放得下。
    var shrink = DisplayArrivalRules.Gather(
        [new PixelRect(1920, 700, 2520, 1000)],
        [primary],
        primary,
        [new PixelRect(0, 0, 1536, 600)],
        [(200, 150)]);
    AssertEqual(new PixelRect(1104, 600, 1524, 810), shrink[0], "放不下时应缩小到能容身的尺寸并避让占位");
    AssertEqual(true, shrink[0].Width < 600, "收拢后的卡片宽度应已缩小");

    // 下限之内仍放不下时退回贴边全尺寸，允许重叠但保证完全可见。
    var floorKept = DisplayArrivalRules.Gather(
        [new PixelRect(1920, 700, 2520, 1300)],
        [primary],
        primary,
        [new PixelRect(0, 0, 1536, 600)],
        [(500, 450)]);
    AssertEqual(new PixelRect(936, 224, 1536, 824), floorKept[0], "高于下限仍放不下时应退回贴边全尺寸");

    // 不传下限时保持原行为：只按原尺寸找位，不做缩放。
    var noShrinkByDefault = DisplayArrivalRules.Gather(
        [new PixelRect(1920, 700, 2520, 1000)],
        [primary],
        primary,
        [new PixelRect(0, 0, 1536, 600)]);
    AssertEqual(new PixelRect(936, 524, 1536, 824), noShrinkByDefault[0], "未传下限时不应缩放，退回贴边全尺寸");

    AssertThrows<ArgumentException>(
        () => DisplayArrivalRules.Gather(
            [new PixelRect(0, 0, 300, 200)],
            [primary],
            primary,
            null,
            []),
        "下限数量与卡片数量不一致时应报参数错误");

    var oversized = DisplayArrivalRules.Gather(
        [new PixelRect(1920, 96, 3420, 1296)],
        [new PixelRect(0, 0, 1000, 600)],
        new PixelRect(0, 0, 1000, 600));
    AssertEqual(new PixelRect(0, 0, 1000, 600), oversized[0], "大于工作区的卡片应收拢为工作区大小");

    var fallback = DisplayArrivalRules.Gather(
        [new PixelRect(3000, 2000, 3300, 2200)],
        [],
        new PixelRect(0, 0, 1920, 1040));
    AssertEqual(new PixelRect(1608, 840, 1908, 1040), fallback[0], "没有工作区快照时应收拢进回退工作区");

    AssertThrows<ArgumentException>(
        () => DisplayArrivalRules.Gather([new PixelRect(0, 0, 10, 10)], [], default),
        "没有可用工作区且无回退时应报参数错误");
    AssertThrows<ArgumentException>(
        () => DisplayArrivalRules.Gather([default], [primary], primary),
        "零面积卡片应报参数错误");
}

static void TestSnapRules()
{
    var area = new PixelRect(0, 0, 1920, 1040);
    var other = new PixelRect(100, 100, 400, 300);

    var nearEdge = SnapRules.Snap(new PixelRect(6, 500, 206, 600), [other], area, threshold: 10, gap: 16, reach: 64);
    AssertEqual(new PixelRect(0, 500, 200, 600), nearEdge.Bounds, "靠近工作区左边缘时应吸附");
    Assert(nearEdge.Guides.Any(guide => guide.X1 == 0 && guide.X2 == 0), "吸附到左边缘应显示竖向参考线");

    var besideOther = SnapRules.Snap(new PixelRect(420, 106, 620, 206), [other], area, threshold: 10, gap: 16, reach: 64);
    AssertEqual(416, besideOther.Bounds.Left, "靠近其他卡片右侧时应按标准间距吸附");
    Assert(besideOther.Guides.Any(guide => guide.Kind == SnapGuideKind.Spacing), "间距吸附应显示间距参考线");
    AssertEqual(100, besideOther.Bounds.Top, "顶边接近其他卡片顶边时应对齐");

    var far = new PixelRect(700, 600, 900, 700);
    var free = SnapRules.Snap(far, [other], area, threshold: 10, gap: 16, reach: 64);
    AssertEqual(far, free.Bounds, "超出吸附距离时位置不变");
    AssertEqual(0, free.Guides.Count, "没有吸附时不显示参考线");

    // Left edges line up, but the other card is 300 px above: too far to matter.
    var alignedButDistant = new PixelRect(104, 600, 304, 700);
    AssertEqual(
        alignedButDistant,
        SnapRules.Snap(alignedButDistant, [other], area, threshold: 10, gap: 16, reach: 64).Bounds,
        "远处卡片的边缘不应吸附");
    var alignedAndNear = new PixelRect(104, 340, 304, 440);
    AssertEqual(
        100,
        SnapRules.Snap(alignedAndNear, [other], area, threshold: 10, gap: 16, reach: 64).Bounds.Left,
        "附近卡片的同侧边缘应对齐");

    // 3 px from touching the other card's right edge: cards snap to the standard gap,
    // never to a flush fit.
    var touching = new PixelRect(403, 120, 603, 220);
    AssertEqual(
        touching,
        SnapRules.Snap(touching, [other], area, threshold: 10, gap: 16, reach: 64).Bounds,
        "卡片不应贴边吸附到另一张卡片");

    // Grid alignment replaces edge snapping: leading edges land on lattice lines anchored
    // at the work-area corner and the size never changes.
    AssertEqual(
        new PixelRect(132, 72, 332, 272),
        SnapRules.SnapToGrid(new PixelRect(130, 70, 330, 270), originX: 100, originY: 40, cell: 16),
        "网格吸附应把左上角对齐到最近格点");
    AssertEqual(
        new PixelRect(100, 40, 200, 200),
        SnapRules.SnapToGrid(new PixelRect(105, 44, 205, 204), originX: 100, originY: 40, cell: 16),
        "离原点不到半格时应吸附到工作区角落的格线");
    AssertEqual(
        100,
        SnapRules.SnapToGrid(new PixelRect(108, 600, 308, 700), originX: 100, originY: 40, cell: 16).Left,
        "正中半格距离时取偶数条格线");
    AssertEqual(far, SnapRules.SnapToGrid(far, 0, 0, cell: 0), "无效格距不应改动位置");

    // The middle of the work area is a snap line of its own.
    var nearCentre = SnapRules.Snap(new PixelRect(866, 600, 1066, 700), [], area, threshold: 10, gap: 16, reach: 64);
    AssertEqual(new PixelRect(860, 600, 1060, 700), nearCentre.Bounds, "靠近屏幕中线时应吸附居中");
    Assert(nearCentre.Guides.Any(guide => guide.X1 == 960 && guide.X2 == 960 && guide.Y1 == 0 && guide.Y2 == 1040),
        "居中吸附应显示贯穿工作区的中线");
    var offCentre = new PixelRect(900, 600, 1100, 700);
    AssertEqual(offCentre, SnapRules.Snap(offCentre, [], area, threshold: 10, gap: 16, reach: 64).Bounds,
        "超出吸附距离时不应居中");
    var neighbour = new PixelRect(864, 480, 1164, 580);
    AssertEqual(864, SnapRules.Snap(new PixelRect(864, 600, 1064, 700), [neighbour], area,
        threshold: 10, gap: 16, reach: 64).Bounds.Left, "更近的卡片边缘应优先于中线");
    AssertEqual(new PixelRect(2820, 30, 3020, 130),
        SnapRules.CenterHorizontally(new PixelRect(1930, 30, 2130, 130), new PixelRect(1920, 0, 3920, 1040)),
        "水平居中应按所在屏幕工作区计算且不改变高度与纵向位置");
}

static void TestIdentityPriority()
{
    var allIdentities = Window(
        1,
        10,
        "浏览器",
        "Microsoft.Edge.Stable",
        @"C:\Program Files\Edge\msedge.exe");
    AssertEqual(
        "aumid:Microsoft.Edge.Stable",
        WindowGrouping.IdentityKey(allIdentities),
        "AUMID 应优先于路径和 PID");

    var byPath = Window(2, 20, "记事本", null, @"C:/Windows/System32/notepad.exe");
    AssertEqual(
        $"exe:{Path.GetFullPath(@"C:\Windows\System32\notepad.exe")}",
        WindowGrouping.IdentityKey(byPath),
        "可执行文件路径应被规范化");

    var byPid = Window(3, 30, "未知窗口", null, null);
    AssertEqual("pid:30", WindowGrouping.IdentityKey(byPid), "缺少应用身份时应回退 PID");
}

static void TestStableGrouping()
{
    var firstBrowser = Window(10, 100, "第一页", null, @"C:\Apps\Browser.exe");
    var editor = Window(20, 200, "文档", null, @"C:\Apps\Editor.exe");
    var secondBrowser = Window(11, 101, "第二页", null, @"c:\apps\BROWSER.EXE");
    var firstPackaged = Window(30, 300, "设置一", "Windows.Settings", null);
    var secondPackaged = Window(31, 301, "设置二", "windows.settings", null);
    var unknown = Window(40, 400, "工具窗口", null, null);

    var groups = WindowGrouping.Group(
        [firstBrowser, editor, secondBrowser, firstPackaged, secondPackaged, unknown]);

    AssertEqual(4, groups.Count, "应按应用身份合并为四组");
    AssertEqual("Browser", groups[0].DisplayName, "首组显示名应来自可执行文件名");
    AssertEqual(2, groups[0].Windows.Count, "同一路径的两个窗口应合并");
    AssertEqual(firstBrowser.Handle, groups[0].Windows[0].Handle, "组内窗口顺序应保持输入顺序");
    AssertEqual(secondBrowser.Handle, groups[0].Windows[1].Handle, "组内窗口顺序应保持输入顺序");
    AssertEqual("Editor", groups[1].DisplayName, "分组顺序应按首次出现保持稳定");
    AssertEqual("设置一", groups[2].DisplayName, "无路径的分组显示名应回退到标题");
    AssertEqual("工具窗口", groups[3].DisplayName, "PID 分组显示名应优先使用标题");
}

static void TestMonitorWindowGrouping()
{
    var first = Window(10, 100, "主屏网页", null, @"C:\Apps\Browser.exe", true) with { MonitorHandle = 1 };
    var second = first with { Handle = 11, Title = "副屏网页", MonitorHandle = 2, IsForeground = false, IsMinimized = true };
    var editor = Window(20, 200, "文档", null, @"C:\Apps\Editor.exe") with { MonitorHandle = 2 };
    TrackedWindow[] snapshot = [first, second, editor];
    var global = WindowGrouping.Group(snapshot);
    Assert(global.Count == 2 && global[0].Windows.Count == 2, "默认应合并所有屏幕的同应用窗口");
    var browser = DockPinRules.CreateFromExecutable(first.ExecutablePath!)!;
    var folder = DockPinRules.CreateFromPath(@"C:\Work")!;
    var file = DockPinRules.CreateFromPath(@"C:\Work\报告.docx")!;
    DockPinnedApp[] pinned = [browser, folder, file];
    var main = DockItemComposer.Compose(pinned, WindowGrouping.Group(snapshot, 1));
    var other = DockItemComposer.Compose(pinned, WindowGrouping.Group(snapshot, 2));
    Assert(main.Count == 3 && main[0].IsActive && main[0].Group!.Windows.Single() == first,
        "主屏只应关联本屏浏览器，副屏编辑器不应出现");
    Assert(other.Count == 4 && !other[0].IsActive && other[0].Group!.Windows.Single() == second
        && other[3].Group!.Windows.Single() == editor, "副屏应保留最小化窗口且不继承主屏的活动状态");
    Assert(main.Take(3).Select(item => item.Pinned).SequenceEqual(pinned)
        && other.Take(3).Select(item => item.Pinned).SequenceEqual(pinned), "固定应用、文件夹和文件应在每屏共享");

    Assert(AttentionFlashRules.HasLocalMessageTarget(other, editor.ProcessId)
        && !AttentionFlashRules.HasLocalMessageTarget(main, editor.ProcessId),
        "隐藏消息窗口应按同进程的实际窗口归属屏幕");
    snapshot[0] = first with { MonitorHandle = 2 };
    var moved = DockItemComposer.Compose(pinned, WindowGrouping.Group(snapshot, 1), showRunningPinsSeparately: true);
    Assert(!AttentionFlashRules.HasLocalMessageTarget(moved, first.ProcessId),
        "共享固定入口不能让其他屏幕的消息在本屏闪烁");
    Assert(moved.Count == 3 && moved.All(item => item.IsPinned && !item.IsRunning && !item.IsInRunningSection),
        "移走最后一个窗口后，原屏应只留固定入口");
    Assert(WindowGrouping.Group(snapshot, 2)[0].Windows.Count == 2, "移入屏应合并同一应用的两个窗口");
}

static void TestWindowActionPolicy()
{
    AssertEqual(
        DockClickAction.MinimizeForeground,
        WindowActionPolicy.Decide(groupContainsForeground: true, foregroundIsMinimized: false, targetIsMinimized: false),
        "点击当前前台应用应最小化");
    AssertEqual(
        DockClickAction.Activate,
        WindowActionPolicy.Decide(groupContainsForeground: false, foregroundIsMinimized: false, targetIsMinimized: false),
        "点击后台可见应用应激活");
    AssertEqual(
        DockClickAction.RestoreAndActivate,
        WindowActionPolicy.Decide(groupContainsForeground: false, foregroundIsMinimized: false, targetIsMinimized: true),
        "点击最小化应用应恢复并激活");
    AssertEqual(
        DockClickAction.RestoreAndActivate,
        WindowActionPolicy.Decide(groupContainsForeground: true, foregroundIsMinimized: true, targetIsMinimized: true),
        "前台指针还指着刚最小化的窗口时应恢复而不是再最小化");
}

static void TestDockToggleCooldown()
{
    var now = 0L;
    var cooldown = new DockToggleCooldown(() => now);
    Assert(!cooldown.RecentlyMinimized(101), "未记录过窗口不应命中冷却");

    cooldown.MarkMinimized(101);
    Assert(cooldown.RecentlyMinimized(101), "刚最小化的窗口应命中冷却");
    Assert(!cooldown.RecentlyMinimized(202), "其他窗口不应命中冷却");

    now = DockToggleCooldown.RetentionMs;
    Assert(!cooldown.RecentlyMinimized(101), "超过保留窗口后不应命中冷却");

    cooldown.MarkMinimized(101);
    now = 100;
    cooldown.Clear(101);
    Assert(!cooldown.RecentlyMinimized(101), "恢复后再点应允许最小化（冷却已清）");
}

static void TestUnreadBadgeRules()
{
    AssertEqual(3, UnreadBadgeRules.ParseCount("微信(3)"), "半角括号末尾计数应解析");
    AssertEqual(12, UnreadBadgeRules.ParseCount("微信（12）"), "全角括号计数应解析");
    AssertEqual(5, UnreadBadgeRules.ParseCount("App [5]"), "方括号计数应解析");
    AssertEqual< int?>(null, UnreadBadgeRules.ParseCount("记事本 (2) - 记事本"), "多实例副本标题不是未读");
    AssertEqual<int?>(null, UnreadBadgeRules.ParseCount("Chrome (64 位)"), "括号内非纯数字不是未读");
    AssertEqual<int?>(null, UnreadBadgeRules.ParseCount("微信"), "无括号标题无计数");
    AssertEqual<int?>(null, UnreadBadgeRules.ParseCount(""), "空标题无计数");
    AssertEqual<int?>(null, UnreadBadgeRules.ParseCount(null), "空引用无计数");
    AssertEqual<int?>(null, UnreadBadgeRules.ParseCount("微信(0)"), "零不计入未读");
    AssertEqual("99+", UnreadBadgeRules.BadgeText(100), "超过上限显示 99+");
    AssertEqual("7", UnreadBadgeRules.BadgeText(7), "上限内显示原数字");

    var chat = new WindowGroup("exe:chat", "聊天", [Window(501, 9, "聊天", null, @"C:\Apps\Chat.exe")]);
    var attention = new DockAttention();
    attention.Flashed(999, 9, UnreadBadgeRules.ParseCount("聊天(6)"));
    AssertEqual(6, attention.UnreadCount(chat), "同进程闪烁窗口发布的计数应显示");
    Assert(attention.UnreadCount(chat) > 0 && attention.Wants(chat), "有计数时同样命中注意标记");
    attention.Cleared(999);
    AssertEqual(0, attention.UnreadCount(chat), "闪烁清除后计数归零");
}

static void TestChatAppReveal()
{
    var history = new RecentTrayProcesses();
    var apps = new (string Name, string Path, string Label)[]
    {
        ("微信", @"D:\Apps\Weixin\Weixin.exe", "WeChat"),
        ("QQ", @"D:\Apps\QQ\QQNT.exe", "QQ"),
        ("TIM", @"D:\Apps\TIM\Bin\TIM.exe", "TIM"),
        ("飞书", @"D:\Apps\Feishu\app\Feishu.exe", "Feishu"),
        ("企业微信", @"D:\Apps\WXWork\WXWork.exe", "WeChat Work"),
        ("钉钉", @"D:\Apps\DingDing\main\current\DingTalk.exe", "DingTalk")
    };
    for (var i = 0; i < apps.Length; i++)
    {
        var (name, path, label) = apps[i];
        var profile = TrayAppProfile.ForExecutable(path.ToUpperInvariant())!;
        Assert(profile.DisplayName == name && profile.MatchesTrayLabel($" {label}\n状态")
            && profile.MatchesTrayLabel(name + "：账号") && !profile.MatchesTrayLabel(name + "会议"), name + " 名称和图标边界");
        Assert(!apps.Any(other => other.Name != name && profile.MatchesTrayLabel(other.Label)), name + " 不串用其他应用的托盘名");
        Assert(TrayAppRevealRules.PreventsRelaunchWhenRunning(path), name + " 运行中不重复启动");
        Assert(history.For(path) is null, name + " 首次使用没有其他应用的历史");
        var owner = (uint)(100 + i);
        ProcessHierarchyEntry[] tree = [new(10, 0, true, 9), new(owner, 0, true, 20), new(200, owner, true, 30)];
        TrayAttentionCandidate[] buttons = [new(0, 10, path), new(1, owner, path)];
        history.Observe(profile, owner, 20);
        var recent = TrayAppRevealRules.RecentTarget(path, tree, history.For(path), 0);
        var target = TrayAppRevealRules.InstanceProcessIdsFor(tree, recent);
        Assert(recent == owner && target.SetEquals([owner, 200u]), name + " 最近使用的实例及子进程");
        AssertEqual(1, TrayAppRevealRules.SelectTrayButton(buttons, target, recent), name + " 唤回最近账号");
        AssertEqual(0u, TrayAppRevealRules.RecentTarget(path, tree, history.For(path), 10), name + " 消息提醒优先");
        AssertEqual(0, TrayAppRevealRules.SelectTrayButton(buttons, new HashSet<uint> { 10 }, 10), name + " 唤回消息账号");
        AssertEqual(-1, TrayAppRevealRules.SelectTrayButton(buttons, null, 0), name + " 没有目标时不猜账号");
        Assert(TrayAppRevealRules.ShouldOfferChoice(profile, 2, 2)
            && !TrayAppRevealRules.ShouldOfferChoice(profile, 2, 1)
            && !TrayAppRevealRules.ShouldOfferChoice(profile, 1, 0), name + " 多账号可选，图标不全打开托盘");
        AssertEqual(TrayRevealAction.TryInvokeUniqueTrayIcon, TrayAppRevealRules.DecideWhenHidden(1), name + " 单开直接唤回");
        AssertEqual(TrayRevealAction.LaunchNewProcess, TrayAppRevealRules.DecideWhenHidden(0), name + " 未运行可正常启动");
    }
    for (var i = 0; i < apps.Length; i++)
        AssertEqual((uint)(100 + i), history.For(apps[i].Path)?.ProcessId ?? 0, "按应用保留最近账号");

    var sameTree = new HashSet<uint> { 10, 20 };
    TrayAttentionCandidate[] related = [new(0, 10, null), new(1, 20, null)];
    AssertEqual(1, TrayAppRevealRules.SelectTrayButton(related, sameTree, 20), "同一父进程下可凭独立图标确认账号");
    AssertEqual(-1, TrayAppRevealRules.SelectTrayButton([new(0, 10, null), new(1, 10, null)], sameTree, 10),
        "同一进程的多个图标不能自动选取");
    AssertEqual(-1, TrayAppRevealRules.SelectTrayButton([new(0, 10, null), new(1, 0, null)], sameTree, 0),
        "存在未绑定图标且无目标时应选择");
    AssertEqual(-1, TrayAppRevealRules.SelectTrayButton([], sameTree, 10), "空列表打开托盘面板");
    Assert(TrayAppProfile.ForExecutable("QQMusic.exe") is null && TrayAppProfile.ForExecutable("WeChatAppEx.exe") is null,
        "音乐播放器和聊天辅助进程不是独立的聊天账号");
}

static void TestChatAppLaunchers()
{
    foreach (var (launcher, process) in new[]
    {
        (@"D:\App\Feishu\Feishu.exe", @"D:\App\Feishu\app\launch\Feishu.exe"),
        (@"D:\App\Feishu\FeishuLauncher.exe", @"D:\App\Feishu\app\Feishu.exe"),
        (@"D:\App\QQ\QQ.exe", @"D:\App\QQ\QQNT.exe"),
        (@"D:\App\TIM\Bin\QQScLauncher.exe", @"D:\App\TIM\Bin\TIM.exe"),
        (@"D:\App\DingDing\DingtalkLauncher.exe", @"D:\App\DingDing\main\current\DingTalk.exe"),
        (@"D:\App\GRP\DingtalkLauncher.exe", @"D:\App\GRP\main\current\GRP.exe")
    })
    {
        Assert(TrayAppProfile.SameInstallation(launcher, process), launcher + " 与主程序匹配");
        var ownProfile = TrayAppProfile.ForExecutable(launcher)!;
        Assert(ownProfile.IsOwnProcessName("QQScLauncher") == false && ownProfile.IsOwnProcessName("GRP") == false
            && ownProfile.IsOwnProcessName(Path.GetFileNameWithoutExtension(ownProfile.Executables[0])),
            "读不到路径时，多个产品共用的启动器名不能算作该应用正在运行");
        Assert(TrayAppProfile.ForExecutable(launcher)!.ProcessNames().Contains(Path.GetFileNameWithoutExtension(process),
            StringComparer.OrdinalIgnoreCase), launcher + " 枚举主程序名");
        var pin = DockPinRules.CreateFromExecutable(launcher)!;
        var hidden = DockItemComposer.Compose([pin], [], runningTrayExecutables: [process, launcher]).Single();
        Assert(hidden.IsRunningInBackground && hidden.IsPinned, "固定项和后台主程序共用图标");
        var groups = WindowGrouping.Group([Window(80, 300, "窗口", null, process)]);
        var visible = DockItemComposer.Compose([pin], groups, runningTrayExecutables: [process, launcher]).Single();
        Assert(visible.IsPinned && visible.WindowCount == 1, "有可用窗口时不显示第二个托盘项");
        AssertEqual(0, DockItemComposer.Compose([], [], [pin], runningTrayExecutables: [process]).Count,
            "手动隐藏对同一安装目录的启动器和主程序都生效");
    }

    Assert(!TrayAppProfile.SameInstallation(@"D:\App\QQ\Bin\QQScLauncher.exe", @"D:\App\TIM\Bin\TIM.exe")
        && !TrayAppProfile.SameInstallation(@"D:\App\QQ\QQ.exe", @"D:\Other\QQ\QQNT.exe")
        && TrayAppProfile.ForExecutable(@"D:\Tools\QQScLauncher.exe") is null,
        "启动器必须能核实所属软件，不能跨安装目录");
    var idPin = new DockPinnedApp { DisplayName = "企业微信", AppUserModelId = "Corp.Chat" };
    const string exe = @"D:\Apps\WXWork\WXWork.exe";
    var matched = new DockBackgroundPinMatcher([idPin]).MatchProcesses([new(exe, "Corp.Chat")]);
    var item = DockItemComposer.Compose([idPin], [], backgroundMatches: matched, runningTrayExecutables: [exe]).Single();
    Assert(TrayAppRevealRules.ResolvePinnedExecutable(idPin, item.RunningTrayPath) == exe && idPin.ExecutablePath is null,
        "仅含应用 ID 的固定项按运行路径唤回，不改写配置");
    var updater = new DockPinnedApp { ExecutablePath = @"D:\App\Feishu\Update.exe", Arguments = "--processStart Feishu.exe" };
    AssertEqual(@"D:\App\Feishu\Feishu.exe", TrayAppRevealRules.ResolvePinnedExecutable(updater, null),
        "后台扫描完成前也能按启动参数识别聊天主程序");
    AssertEqual(@"D:\App\Feishu\Update.exe", updater.ExecutablePath, "启动仍保留原快捷方式");
}

static void TestRecentTrayReveal()
{
    const string path = @"D:\App\Weixin\Weixin.exe";
    var tree = TrayAppRevealRules.ConfirmRunningHierarchy(
        new Dictionary<uint, uint> { [10] = 1, [11] = 10, [20] = 2, [21] = 20 },
        new Dictionary<uint, TrayProcessIdentity?>
        {
            [10] = new(path, 100), [11] = new(path, 110), [20] = new(path, 200), [21] = new(path, 210)
        });
    var recent = new RecentTrayProcess(20, 200);
    var pid = TrayAppRevealRules.RecentTarget(path, tree, recent, 0);
    var target = TrayAppRevealRules.InstanceProcessIdsFor(tree, pid);
    Assert(target.SetEquals([20u, 21u]), "普通点击只唤回最近使用的第二个微信");
    AssertEqual(TrayRevealAction.TryInvokeUniqueTrayIcon,
        TrayAppRevealRules.DecideWhenHidden(2, hasPreferredInstance: true,
            preferredInstanceVerified: TrayAppRevealRules.IsVerifiedTargetInstance(tree, target, pid)),
        "两个窗口均收进托盘时，已确认最近进程应进入托盘唤回");
    AssertEqual(0u, TrayAppRevealRules.RecentTarget(path, tree, recent, 10), "最近记录不能覆盖明确的消息账号");
    AssertEqual(0u, TrayAppRevealRules.RecentTarget(path, tree, null, 0), "启动后没有前台记录时应选择账号");
    AssertEqual(0u, TrayAppRevealRules.RecentTarget(path, tree, new(20, 190), 0), "PID 复用不得继承历史账号");
    var history = new RecentTrayProcesses();
    var wechat = TrayAppProfile.ForExecutable(path)!;
    history.Observe(wechat, recent.ProcessId, recent.CreationTime);
    Assert(history.For("QQ.exe") is null, "微信记录不能影响其他应用");
    Assert(wechat.MatchesTrayLabel(" 微信") && !wechat.MatchesTrayLabel("微信输入法")
        && !wechat.MatchesTrayLabel("WeChat Work"),
        "识别带空格的微信按钮并排除同名前缀");
    AssertEqual(20u, TrayAppRevealRules.RemainingOwner(tree, [10, 0], [10]),
        "第一账号的常显图标已核验，唯一 GUID 折叠图标应归第二个账号");
    AssertEqual(10u, TrayAppRevealRules.RemainingOwner(tree, [20, 10], [20]),
        "常显位置和启动顺序不能决定账号归属");
    AssertEqual(0u, TrayAppRevealRules.RemainingOwner(tree, [10, 0], [0]), "两个按钮都无归属时不得猜测");
    AssertEqual(0u, TrayAppRevealRules.RemainingOwner(tree, [10], [10]), "注册信息缺失时不得补造账号");
    AssertEqual(0u, TrayAppRevealRules.RemainingOwner(tree, [10, 10], [10]), "同一账号两个图标不能分给另一账号");
    AssertEqual(0u, TrayAppRevealRules.RemainingOwner(tree, [10, 0], [20]), "按钮和注册信息冲突时不自动调用");
    AssertEqual(10u, TrayAppRevealRules.RemainingOwner(tree.Take(2).ToArray(), [0], []),
        "单开微信的唯一折叠图标可唤回");
    tree.Add(new(30, 0, false));
    AssertEqual(0u, TrayAppRevealRules.RecentTarget(path, tree, recent, 0), "无法核验全部候选时不选最近账号");
    AssertEqual(0u, TrayAppRevealRules.RemainingOwner(tree, [10, 0, 30], [10, 30]), "未知进程不能用于推定归属");
}

static void TestTrayAppRevealRules()
{
    var wechat = TrayAppProfile.ForExecutable(@"D:\App\Weixin\Weixin.exe");
    Assert(wechat is not null && wechat == TrayAppProfile.ForExecutable(@"C:\Program Files\Tencent\WeChat\WECHAT.EXE"),
        "微信 3.x 和 4.x 共用同一款软件的唤回规则");
    Assert(wechat != TrayAppProfile.ForExecutable("QQ.exe") && wechat != TrayAppProfile.ForExecutable("TIM.exe"),
        "不同聊天应用分别记录最近账号");
    Assert(TrayAppRevealRules.PreventsRelaunchWhenRunning(@"D:\App\QQ\QQ.exe"), "QQ 驻留托盘时左键不应重复拉起新登录窗");
    Assert(TrayAppRevealRules.PreventsRelaunchWhenRunning(@"D:\App\QQNT\QQNT.exe"), "QQNT 驻留托盘时左键不应重复拉起新登录窗");
    Assert(TrayAppRevealRules.PreventsRelaunchWhenRunning(@"D:\App\TIM\Bin\TIM.exe"), "TIM 驻留托盘时左键不应重复拉起新登录窗");
    Assert(TrayAppRevealRules.PreventsRelaunchWhenRunning(@"D:\App\Weixin\Weixin.exe"), "微信驻留托盘时左键不应重复拉起新登录窗");
    Assert(TrayAppRevealRules.PreventsRelaunchWhenRunning(@"D:\App\YY\yy.exe"), "YY 驻留后台时先查窗口和托盘，不重复启动");
    Assert(!TrayAppRevealRules.PreventsRelaunchWhenRunning(@"D:\App\YY\yy.exe.lnk"), "快捷方式名称不作为进程防重启依据");
    Assert(!TrayAppRevealRules.PreventsRelaunchWhenRunning(@"D:\App\YY\YYLauncher.exe"), "未确认的 YY 启动器沿用现有启动行为");
    AssertEqual(@"D:\App\TIM\Bin\TIM.exe",
        TrayAppRevealRules.ResolveRevealExecutable(@"D:\App\TIM\Bin\QQScLauncher.exe", @"D:\App\TIM\Bin\TIM.exe"),
        "TIM 提醒激活时应优先使用真实 TIM.exe 判定防重复启动");
    foreach (var name in new[] { "Feishu.exe", "FeishuLauncher.exe", "Lark.exe", "WXWork.exe", "DingTalk.exe", "DingtalkLauncher.exe" })
        Assert(TrayAppRevealRules.PreventsRelaunchWhenRunning(name), $"{name} 驻留后台时不能重新启动");
    Assert(!TrayAppRevealRules.PreventsRelaunchWhenRunning(@"D:\Tools\Weixin.exe.lnk"), "只按可执行文件名匹配");
    Assert(!TrayAppRevealRules.PreventsRelaunchWhenRunning(null), "无路径的固定项不推定为微信");

    // 单开多进程（例如微信 4.x / NTQQ 含渲染、OCR、GPU 子进程）必须只计为 1 个根实例。
    var singleWeixinWithChildren = new ProcessHierarchyEntry[]
    {
        new(14600, 18340),
        new(10632, 14600),
        new(12092, 14600),
        new(18348, 14600),
        new(15740, 14600)
    };
    AssertEqual(1, TrayAppRevealRules.CountRootInstances(singleWeixinWithChildren), "带子进程的单开微信应计为 1 个实例");

    var dualWeixin = new ProcessHierarchyEntry[]
    {
        new(14600, 18340),
        new(10632, 14600),
        new(24600, 18340),
        new(20632, 24600)
    };
    AssertEqual(2, TrayAppRevealRules.CountRootInstances(dualWeixin), "双开微信应计为 2 个根实例");
    AssertEqual(0, TrayAppRevealRules.CountRootInstances([]), "空进程列表应计为 0");

    // 给定某个隐藏辅助进程 PID，应解析到它所属根实例下的全部同实例进程，而不串到另一个双开实例。
    var firstInstancePids = TrayAppRevealRules.InstanceProcessIdsFor(dualWeixin, 10632);
    Assert(firstInstancePids.SetEquals([14600u, 10632u]), "辅助进程应归并到同实例的根与兄弟进程");
    var secondInstancePids = TrayAppRevealRules.InstanceProcessIdsFor(dualWeixin, 20632);
    Assert(secondInstancePids.SetEquals([24600u, 20632u]), "第二实例辅助进程不得混入第一实例进程");
    var unknownPid = TrayAppRevealRules.InstanceProcessIdsFor(dualWeixin, 99999);
    Assert(unknownPid.SetEquals([99999u]), "不在层次表中的 PID 应回退为自身");

    // 托盘隐藏态决策：未运行时启动，单实例直接调用托盘，多实例由用户选择。
    AssertEqual(TrayRevealAction.LaunchNewProcess, TrayAppRevealRules.DecideWhenHidden(0), "未运行时应启动新进程");
    AssertEqual(TrayRevealAction.NotifyTargetUnavailable,
        TrayAppRevealRules.DecideWhenHidden(0, hasPreferredInstance: true),
        "消息对应的实例已退出时不应另开登录窗口");
    AssertEqual(TrayRevealAction.NotifyTargetUnavailable,
        TrayAppRevealRules.DecideWhenHidden(2, hasPreferredInstance: true,
            preferredInstanceExited: true, ambiguousOwner: true),
        "原实例确认退出后应提示提醒已关闭，其他两个账号不应改变结果");
    AssertEqual(TrayRevealAction.NotifyTrayInstanceChoiceRequired,
        TrayAppRevealRules.DecideWhenHidden(1, hasPreferredInstance: true,
            ambiguousOwner: true),
        "目标身份不明且有其他进程存活时仍需由用户选择");
    AssertEqual(TrayRevealAction.TryInvokeUniqueTrayIcon, TrayAppRevealRules.DecideWhenHidden(1), "单实例应直接点击已校验进程的托盘图标");
    AssertEqual(TrayRevealAction.NotifyMultiInstanceInTray,
        TrayAppRevealRules.DecideWhenHidden(2, hasPreferredInstance: true), "未核验的多开目标需选择账号");
    AssertEqual(TrayRevealAction.TryInvokeUniqueTrayIcon,
        TrayAppRevealRules.DecideWhenHidden(2, hasPreferredInstance: true, preferredInstanceVerified: true),
        "明确提醒可按已核验账号唤回");
    AssertEqual(TrayRevealAction.NotifyTrayInstanceChoiceRequired,
        TrayAppRevealRules.DecideWhenHidden(2, hasPreferredInstance: true, ambiguousOwner: true, preferredInstanceVerified: true),
        "托盘归属不明时即使曾验证过账号也不能直接唤回");
    AssertEqual(TrayRevealAction.NotifyTargetUnavailable,
        TrayAppRevealRules.DecideWhenHidden(0, hasPreferredInstance: true, preferredInstanceVerified: true),
        "账号已退出时不得用旧提醒启动新进程");
    AssertEqual(TrayRevealAction.NotifyMultiInstanceInTray, TrayAppRevealRules.DecideWhenHidden(2), "多实例驻留托盘不得盲发全局热键");

    // 单实例且身份明确时允许直接点击对应托盘图标（避免每次点 QQ 都弹出托盘面板）；多实例或身份不明禁止自动点击。
    Assert(TrayAppRevealRules.AllowsDirectTrayInvoke(TrayRevealAction.TryInvokeUniqueTrayIcon, verifiedProcessCount: 4, ambiguousOwner: false),
        "单实例 QQ 等无默认全局热键的驻留应用应允许先按 PID 直接唤起托盘图标");
    Assert(TrayAppRevealRules.AllowsDirectTrayInvoke(TrayRevealAction.TryInvokeUniqueTrayIcon, verifiedProcessCount: 2, ambiguousOwner: false),
        "单实例微信直接按 PID 唤起托盘图标，不自动发送热键");
    Assert(!TrayAppRevealRules.AllowsDirectTrayInvoke(TrayRevealAction.NotifyMultiInstanceInTray, verifiedProcessCount: 4, ambiguousOwner: false),
        "多实例双开不得自动点击托盘图标，必须由用户选择");
    Assert(!TrayAppRevealRules.AllowsDirectTrayInvoke(TrayRevealAction.NotifyTrayInstanceChoiceRequired, verifiedProcessCount: 2, ambiguousOwner: true),
        "身份不明时不得自动点击托盘图标");
    Assert(!TrayAppRevealRules.AllowsDirectTrayInvoke(TrayRevealAction.TryInvokeUniqueTrayIcon, verifiedProcessCount: 0, ambiguousOwner: false),
        "没有已校验 PID 时不得自动点击托盘图标");
    Assert(!TrayAppRevealRules.AllowsDirectTrayInvoke(TrayRevealAction.TryInvokeUniqueTrayIcon, verifiedProcessCount: 2, ambiguousOwner: true),
        "归属存在歧义时不得自动点击托盘图标");
    Assert(!TrayAppRevealRules.AllowsDirectTrayInvoke(TrayRevealAction.LaunchNewProcess, verifiedProcessCount: 1, ambiguousOwner: false),
        "启动新进程分支不应走直接托盘点击");

    // 直接唤起托盘图标必须闭环确认窗口出现：仅返回 invoked 但窗口未弹出不算成功，允许重试一次，超次则回退托盘面板。
    Assert(TrayAppRevealRules.DidDirectTrayWakeSucceed(invoked: true, verificationRequired: true, windowAppeared: true),
        "触发托盘点击且确认可见窗口出现时应判定成功");
    Assert(!TrayAppRevealRules.DidDirectTrayWakeSucceed(invoked: true, verificationRequired: true, windowAppeared: false),
        "触发托盘点击但窗口未弹出（假成功/被吞点击）不得判定成功");
    Assert(!TrayAppRevealRules.DidDirectTrayWakeSucceed(invoked: false, verificationRequired: true, windowAppeared: true),
        "未触发成功时不得误判");
    Assert(TrayAppRevealRules.DidDirectTrayWakeSucceed(invoked: true, verificationRequired: false, windowAppeared: false),
        "关闭窗口校验时应以 invoked 为准");
    Assert(TrayAppRevealRules.ShouldRetryDirectTrayWake(completedAttempts: 1, windowAppeared: false, cancelled: false),
        "第 1 次触发后未出现窗口应允许自动补发重试一次");
    Assert(!TrayAppRevealRules.ShouldRetryDirectTrayWake(completedAttempts: TrayAppRevealRules.DirectTrayWakeMaxAttempts, windowAppeared: false, cancelled: false),
        "达到最大尝试次数后应停止重试并回退打开托盘面板");
    Assert(!TrayAppRevealRules.ShouldRetryDirectTrayWake(completedAttempts: 1, windowAppeared: true, cancelled: false),
        "窗口已出现不应重复点击");
    Assert(!TrayAppRevealRules.ShouldRetryDirectTrayWake(completedAttempts: 1, windowAppeared: false, cancelled: true),
        "调用已取消不应继续重试");

    // 同应用启动冷却：防止慢机器连点开出多个进程。
    long now = 10_000;
    var cooldown = new DockLaunchCooldown(() => now);
    Assert(cooldown.TryAcquire(@"D:\App\Weixin\Weixin.exe"), "首次启动应放行");
    Assert(!cooldown.TryAcquire(@"d:\app\weixin\weixin.exe"), "冷却期内重复点击同一应用应拦截（忽略大小写）");
    Assert(cooldown.TryAcquire(@"D:\App\QQ\QQ.exe"), "不同应用互不阻塞");
    now += DockLaunchCooldown.CooldownMs;
    Assert(cooldown.TryAcquire(@"D:\App\Weixin\Weixin.exe"), "冷却期结束后应重新放行");
}

static void TestProcessIconFallback()
{
    const string windowId = "OpenAI.Skydive.session";
    const string registeredId = "OpenAI.Codex_2p2nqsd0c76g0!Skydive";
    const string appId = "OpenAI.Codex_2p2nqsd0c76g0!App";
    var child = Window(41, 301, "Skydive", windowId, @"C:\Program Files\WindowsApps\Sample\Skydive.exe")
        with { ProcessAppUserModelId = registeredId };
    var main = Window(42, 302, "ChatGPT", appId, @"C:\Program Files\WindowsApps\Sample\ChatGPT.exe")
        with { ProcessAppUserModelId = appId };
    var items = DockItemComposer.Compose([], WindowGrouping.Group([child, main]));
    var separate = items.Single(item => item.Key == "aumid:" + windowId);
    Assert(items.Count == 2 && separate.FallbackIconAppUserModelId == registeredId
        && items.Single(item => item.Key == "aumid:" + appId).FallbackIconAppUserModelId is null,
        "独立窗口可使用对应的进程图标，主应用相同标识不重复解析");
    var pin = DockPinRules.CreateFromGroup(separate.Group!, separate.DisplayName)!;
    Assert(pin.AppUserModelId == windowId && pin.ExecutablePath == child.ExecutablePath,
        "图标来源不能影响固定项的启动目标");
    var second = child with { Handle = 43, ProcessId = 303 };
    DockItem Together(TrackedWindow other) =>
        DockItemComposer.Compose([pin], WindowGrouping.Group([child, other])).Single();
    Assert(Together(second).FallbackIconAppUserModelId == registeredId
        && Together(second with { ProcessAppUserModelId = appId }).FallbackIconAppUserModelId is null
        && Together(second with { ProcessAppUserModelId = null }).FallbackIconAppUserModelId is null,
        "同一组内进程登记不一致或缺失时不能借用其他窗口的图标");
    Assert(DockItemComposer.Compose([pin], []).Single().FallbackIconAppUserModelId is null,
        "关闭应用后不保留运行时图标来源");
}

static void TestUntitledWindowDisplayName()
{
    var packaged = Window(50, 500, string.Empty, "Package.Sample!App", null);
    var unknown = Window(51, 501, string.Empty, null, null);
    var groups = WindowGrouping.Group([packaged, unknown]);

    AssertEqual("Package.Sample!App", groups[0].DisplayName, "空标题打包应用应回退 AUMID");
    AssertEqual("PID 501", groups[1].DisplayName, "完全缺少身份时应回退 PID");
}

static void TestContentLengthBounds()
{
    AssertEqual(
        DockLayoutMetrics.EmptyLengthDip,
        DockLayoutMetrics.ContentLengthForItems(0),
        "0 个项目应使用空 Dock 最小长度");
    AssertEqual(
        DockLayoutMetrics.EmptyLengthDip,
        DockLayoutMetrics.ContentLengthForItems(-3),
        "负项目数应按 0 个项目处理");
    AssertEqual(
        (2 * DockLayoutMetrics.AxisPaddingDip) + (3 * DockLayoutMetrics.ItemCellDip),
        DockLayoutMetrics.ContentLengthForItems(3),
        "少量项目应按单元格线性增长");
    Assert(
        DockLayoutMetrics.ContentLengthForItems(12) > DockLayoutMetrics.ContentLengthForItems(3),
        "项目越多内容长度应越大");

    // Fitting: the preferred size stays while it fits, shrinks proportionally when it
    // does not, and never goes below the minimum.
    var preferred = 48d;
    var fewAvailable = DockLayoutMetrics.ContentLengthForItems(4, preferred);
    AssertEqual(
        preferred,
        DockLayoutMetrics.FitIconSize(4, 0, fewAvailable, preferred),
        "放得下时应保持首选图标大小");
    var many = 30;
    var shrinkAvailable = 1700d;
    var fitted = DockLayoutMetrics.FitIconSize(many, 0, shrinkAvailable, preferred);
    Assert(
        DockLayoutMetrics.MinIconDip <= fitted && fitted < preferred,
        "放不下时应按比例缩小且不低于下限");
    Assert(
        DockLayoutMetrics.ContentLengthForItems(many, fitted) <= shrinkAvailable,
        "缩小后的整行应放得下");
    AssertEqual(
        DockLayoutMetrics.MinIconDip,
        DockLayoutMetrics.FitIconSize(many, 0, 300d, preferred),
        "再挤也不能低于最小图标");
    AssertEqual(
        preferred,
        DockLayoutMetrics.FitIconSize(0, 0, 300d, preferred),
        "没有应用时保持首选大小");
    AssertEqual(
        24d,
        DockLayoutMetrics.FitIconSize(4, 0, fewAvailable, 24d),
        "首选图标设为 24 时不应被自动缩放拉大到 28");
    AssertEqual(
        24d,
        DockLayoutMetrics.FitIconSize(many, 0, 300d, 24d),
        "首选图标设为 24 且空间拥挤时应保持 24");

    var capped = FloatingDockGeometry.ClampExtent(
        (int)DockLayoutMetrics.ContentLengthForItems(500),
        1920,
        DockLayoutMetrics.MaxExtentFraction,
        (int)DockLayoutMetrics.EmptyLengthDip);
    AssertEqual(
        (int)Math.Floor(1920 * DockLayoutMetrics.MaxExtentFraction),
        capped,
        "大量项目应被工作区上限截断");

    var belowMinimum = FloatingDockGeometry.ClampExtent(
        10,
        1920,
        DockLayoutMetrics.MaxExtentFraction,
        (int)DockLayoutMetrics.EmptyLengthDip);
    AssertEqual(
        (int)DockLayoutMetrics.EmptyLengthDip,
        belowMinimum,
        "小于最小长度应回到空 Dock 长度");

    var unclamped = FloatingDockGeometry.ClampExtent(
        200,
        1920,
        DockLayoutMetrics.MaxExtentFraction,
        (int)DockLayoutMetrics.EmptyLengthDip);
    AssertEqual(200, unclamped, "上限内的内容长度应保持不变");
}

static void TestHorizontalCentering()
{
    var monitor = new PixelRect(0, 0, 1920, 1080);
    var bottomStrip = DockGeometry.Calculate(monitor, DockEdge.Bottom, 66);
    var bottom = FloatingDockGeometry.Calculate(bottomStrip, DockEdge.Bottom, 164, 56, 10);
    AssertEqual(
        new PixelRect(878, 1014, 1042, 1070),
        bottom,
        "底部 Dock 应水平居中并与屏幕边缘保持间距");

    var topStrip = DockGeometry.Calculate(monitor, DockEdge.Top, 66);
    var top = FloatingDockGeometry.Calculate(topStrip, DockEdge.Top, 164, 56, 10);
    AssertEqual(
        new PixelRect(878, 10, 1042, 66),
        top,
        "顶部 Dock 应水平居中并与屏幕边缘保持间距");

    var negativeMonitor = new PixelRect(-1920, -100, 0, 980);
    var negativeStrip = DockGeometry.Calculate(negativeMonitor, DockEdge.Bottom, 66);
    var negativeDock = FloatingDockGeometry.Calculate(negativeStrip, DockEdge.Bottom, 164, 56, 10);
    AssertEqual(
        new PixelRect(-1042, 914, -878, 970),
        negativeDock,
        "负坐标显示器上的底部 Dock 也应水平居中");
}

static void TestVerticalGeometry()
{
    var monitor = new PixelRect(0, 0, 1920, 1080);
    var leftStrip = DockGeometry.Calculate(monitor, DockEdge.Left, 66);
    var left = FloatingDockGeometry.Calculate(leftStrip, DockEdge.Left, 164, 56, 10);
    AssertEqual(
        new PixelRect(10, 458, 66, 622),
        left,
        "左侧 Dock 应垂直居中并与屏幕边缘保持间距");

    var rightStrip = DockGeometry.Calculate(monitor, DockEdge.Right, 66);
    var right = FloatingDockGeometry.Calculate(rightStrip, DockEdge.Right, 164, 56, 10);
    AssertEqual(
        new PixelRect(1854, 458, 1910, 622),
        right,
        "右侧 Dock 应垂直居中并与屏幕边缘保持间距");

    var clamped = FloatingDockGeometry.Calculate(leftStrip, DockEdge.Left, 5000, 56, 10);
    AssertEqual(
        new PixelRect(10, 0, 66, 1080),
        clamped,
        "内容长度超过工作区高度时应截断到条带范围");
}

static void TestDockItemStateMapping()
{
    var pinnedExplorer = new DockPinnedApp { DisplayName = "文件管理器", ExecutablePath = @"C:\Windows\explorer.exe" };
    var pinnedEditor = new DockPinnedApp { DisplayName = "编辑器", ExecutablePath = @"C:\Apps\Editor.exe" };
    var explorerWindow = Window(
        100,
        900,
        "文件夹",
        null,
        @"c:\windows\EXPLORER.EXE",
        isForeground: true);
    var firstBrowser = Window(200, 800, "第一页", null, @"C:\Apps\Browser.exe");
    var secondBrowser = Window(201, 801, "第二页", null, @"C:\Apps\Browser.exe");
    var groups = WindowGrouping.Group([explorerWindow, firstBrowser, secondBrowser]);

    var items = DockItemComposer.Compose([pinnedExplorer, pinnedEditor], groups);

    AssertEqual(3, items.Count, "固定项与未固定运行项应合并为一个列表");
    Assert(items[0].IsPinned && items[0].IsRunning, "固定的运行中应用应保持固定身份并合并窗口");
    AssertEqual("文件管理器", items[0].DisplayName, "固定运行中的应用应显示固定名称而非分组名称");
    AssertEqual(DockItemState.Active, items[0].State, "包含前台窗口的组应映射为活动状态");
    AssertEqual(DockItemState.Pinned, items[1].State, "未运行的固定应用应映射为仅固定状态");
    Assert(!items[1].IsRunning && items[1].WindowCount == 0, "未运行的固定应用不应携带窗口");
    AssertEqual(DockItemState.Running, items[2].State, "未固定的后台运行应用应映射为运行状态");
    Assert(items[2].HasMultipleWindows, "同应用多窗口应保留分组标记");
    AssertEqual(2, items[2].WindowCount, "分组窗口计数应与快照一致");
    Assert(!items[2].IsPinned, "未固定的运行应用不应误标为固定");

    var unpinnedOnly = DockItemComposer.Compose([], groups);
    AssertEqual(2, unpinnedOnly.Count, "没有固定项时只列出运行分组");
    Assert(!unpinnedOnly[0].IsPinned, "纯运行项不应有固定身份");
}

static void TestPinnedNameCanonicalizedOnNormalize()
{
    const string weixinPath = @"C:\Program Files\Tencent\Weixin\Weixin.exe";
    const string dingtalkPath = @"C:\Apps\DingDing\DingtalkLauncher.exe";
    const string weixinExeNamePath = @"D:\ExeSuffix\Weixin\Weixin.exe";
    const string workWeixinPath = @"D:\Work\Weixin\Weixin.exe";
    const string dualWeixinPath = @"D:\Dual\Weixin\Weixin.exe";
    const string launcherWeixinPath = @"D:\Launcher\Weixin\Weixin.exe";
    const string chatBridgePath = @"D:\Tools\ChatBridge.exe";
    const string portablePath = @"D:\Tools\Portable.exe";
    const string dingTalkClientPath = @"D:\Apps\DingTalkClient.exe";
    const string blankWeixinPath = @"D:\Blank\Weixin\Weixin.exe";
    const string paddedWorkWeixinPath = @"D:\Padded\Weixin\Weixin.exe";
    const string hiddenWeixinPath = @"D:\Hidden\Weixin\Weixin.exe";

    (string SavedName, string? ExecutablePath, string Expected)[] ruleCases =
    [
        ("Weixin", weixinPath, "微信"),
        ("DingtalkLauncher", dingtalkPath, "钉钉"),
        ("Weixin.exe", weixinExeNamePath, "微信"),
        ("  weixin.EXE  ", weixinExeNamePath, "微信"),
        ("工作微信", workWeixinPath, "工作微信"),
        ("  工作微信  ", paddedWorkWeixinPath, "  工作微信  "),
        ("Weixin 2", dualWeixinPath, "Weixin 2"),
        ("Launcher", launcherWeixinPath, "Launcher"),
        ("WeChat", chatBridgePath, "WeChat"),
        ("Portable", portablePath, "Portable"),
        ("DingtalkLauncher", dingTalkClientPath, "DingtalkLauncher"),
        ("Weixin", null, "Weixin"),
        ("  Weixin  ", null, "  Weixin  "),
        ("Weixin", "   ", "Weixin")
    ];
    foreach (var (savedName, executablePath, expected) in ruleCases)
    {
        AssertEqual(
            expected,
            DockPinRules.CanonicalizeDisplayName(savedName, executablePath),
            $"显示名归一结果不符合预期（saved={savedName}, exe={executablePath ?? "<null>"}）");
    }

    var state = new DockState
    {
        PinnedApps =
        [
            new DockPinnedApp { DisplayName = "Weixin", ExecutablePath = weixinPath },
            new DockPinnedApp { DisplayName = "DingtalkLauncher", ExecutablePath = dingtalkPath },
            new DockPinnedApp { DisplayName = "Weixin.exe", ExecutablePath = weixinExeNamePath },
            new DockPinnedApp { DisplayName = "工作微信", ExecutablePath = workWeixinPath },
            new DockPinnedApp { DisplayName = "Weixin 2", ExecutablePath = dualWeixinPath },
            new DockPinnedApp { DisplayName = "Launcher", ExecutablePath = launcherWeixinPath },
            new DockPinnedApp { DisplayName = "WeChat", ExecutablePath = chatBridgePath },
            new DockPinnedApp { DisplayName = "Portable", ExecutablePath = portablePath },
            new DockPinnedApp { DisplayName = "DingtalkLauncher", ExecutablePath = dingTalkClientPath },
            new DockPinnedApp { DisplayName = "Weixin", AppUserModelId = "Tencent.Weixin.Pin" },
            DockPinRules.CreateFromPath(@"D:\WeChat")!,
            new DockPinnedApp { DisplayName = "  ", ExecutablePath = blankWeixinPath },
            new DockPinnedApp { DisplayName = "  工作微信  ", ExecutablePath = paddedWorkWeixinPath },
            new DockPinnedApp { DisplayName = "  Weixin  ", AppUserModelId = "Tencent.Weixin.Padded" }
        ],
        HiddenApps =
        [
            new DockPinnedApp { DisplayName = "Weixin", ExecutablePath = hiddenWeixinPath }
        ]
    };
    string[] expectedNames =
    [
        "微信",
        "钉钉",
        "微信",
        "工作微信",
        "Weixin 2",
        "Launcher",
        "WeChat",
        "Portable",
        "DingtalkLauncher",
        "Weixin",
        "WeChat",
        "微信",
        "工作微信",
        "Weixin"
    ];

    var pinsBefore = state.PinnedApps.ToArray();
    var identityKeysBefore = pinsBefore.Select(DockPinRules.IdentityKey).ToArray();

    DockPinRules.Normalize(state);
    AssertEqual(pinsBefore.Length, state.PinnedApps.Count, "归一不应改变固定项数量");
    for (var index = 0; index < pinsBefore.Length; index++)
    {
        Assert(ReferenceEquals(pinsBefore[index], state.PinnedApps[index]), "归一应保留原固定项顺序与实例");
        AssertEqual(expectedNames[index], state.PinnedApps[index].DisplayName, "归一后的固定项显示名应符合规则");
        AssertEqual(identityKeysBefore[index], DockPinRules.IdentityKey(state.PinnedApps[index]), "归一不得改变固定项身份键");
    }
    AssertEqual("Weixin", state.HiddenApps.Single().DisplayName, "隐藏列表中的名称不应被固定项归一规则改写");

    DockPinRules.Normalize(state);
    AssertEqual(pinsBefore.Length, state.PinnedApps.Count, "重复归一不应改变固定项数量");
    Assert(state.PinnedApps.Select(pin => pin.DisplayName).SequenceEqual(expectedNames), "重复归一应保持幂等");
    Assert(state.PinnedApps.Select(DockPinRules.IdentityKey).SequenceEqual(identityKeysBefore), "重复归一不得改变身份键");
    AssertEqual("Weixin", state.HiddenApps.Single().DisplayName, "重复归一后隐藏列表名称应保持不变");

    var notRunning = DockItemComposer.Compose(state.PinnedApps, []);
    AssertEqual(state.PinnedApps.Count, notRunning.Count, "未运行时固定项数量应保持不变");
    for (var index = 0; index < state.PinnedApps.Count; index++)
    {
        Assert(notRunning[index].IsPinned && !notRunning[index].IsRunning, "未运行固定项状态应为仅固定");
        AssertEqual(expectedNames[index], notRunning[index].DisplayName, "未运行固定项应使用归一后的名称");
        Assert(ReferenceEquals(notRunning[index].Pinned, state.PinnedApps[index]), "组合结果应保留原固定项引用");
        AssertEqual(identityKeysBefore[index], notRunning[index].Key, "未运行固定项身份键应保持不变");
    }

    var groups = WindowGrouping.Group(
    [
        Window(101, 1001, "微信", null, weixinPath),
        Window(102, 1002, "钉钉", null, dingtalkPath),
        Window(103, 1003, "微信", null, weixinExeNamePath),
        Window(104, 1004, "微信", null, workWeixinPath),
        Window(105, 1005, "微信", null, dualWeixinPath),
        Window(106, 1006, "微信", null, launcherWeixinPath),
        Window(107, 1007, "ChatBridge", null, chatBridgePath),
        Window(108, 1008, "Portable", null, portablePath),
        Window(109, 1009, "DingTalkClient", null, dingTalkClientPath)
    ]);
    var running = DockItemComposer.Compose(state.PinnedApps, groups);
    AssertEqual(state.PinnedApps.Count, running.Count, "固定项匹配运行窗口后不应产生多余运行项");
    for (var index = 0; index < state.PinnedApps.Count; index++)
    {
        var shouldRun = index < 9;
        Assert(running[index].IsPinned && running[index].IsRunning == shouldRun, "固定项运行状态应与窗口快照一致");
        AssertEqual(expectedNames[index], running[index].DisplayName, "运行中与未运行固定项均应使用归一后的名称");
        Assert(ReferenceEquals(running[index].Pinned, state.PinnedApps[index]), "匹配窗口后应保留原固定项引用");
    }

    var trayRunning = DockItemComposer.Compose(state.PinnedApps, [], runningTrayExecutables: [weixinPath]);
    AssertEqual(state.PinnedApps.Count, trayRunning.Count, "托盘后台运行的固定项不应生成重复图标");
    Assert(trayRunning[0].IsPinned && trayRunning[0].IsRunning && trayRunning[0].IsRunningInBackground,
        "托盘驻留的固定微信应标为后台运行");
    AssertEqual("微信", trayRunning[0].DisplayName, "托盘驻留的固定微信应使用归一后的名称");

    var unnormalized = new DockPinnedApp { DisplayName = "Weixin", ExecutablePath = weixinPath };
    var direct = DockItemComposer.Compose([unnormalized], []);
    AssertEqual("Weixin", direct[0].DisplayName, "组合阶段应直接使用固定项已保存的显示名");

    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-dock-pin-name-{Guid.NewGuid():N}");
    try
    {
        Directory.CreateDirectory(temp);
        var store = new LocalStateStore(temp);
        File.WriteAllText(
            store.StatePath,
            $$"""
            {
              "SchemaVersion": {{AppState.CurrentSchemaVersion}},
              "Dock": {
                "PinnedApps": [
                  { "DisplayName": "Weixin", "ExecutablePath": "C:\\Program Files\\Tencent\\Weixin\\Weixin.exe" },
                  { "DisplayName": "工作微信", "ExecutablePath": "D:\\Work\\Weixin\\Weixin.exe" },
                  { "DisplayName": "  工作微信  ", "ExecutablePath": "D:\\Padded\\Weixin\\Weixin.exe" },
                  { "DisplayName": "  Weixin  ", "AppUserModelId": "Tencent.Weixin.Padded" }
                ],
                "HiddenApps": [
                  { "DisplayName": "Weixin", "ExecutablePath": "D:\\Hidden\\Weixin\\Weixin.exe" }
                ]
              }
            }
            """);
        var loaded = store.Load();
        AssertEqual(4, loaded.Dock.PinnedApps.Count, "加载状态文件应保留全部固定项");
        AssertEqual("微信", loaded.Dock.PinnedApps[0].DisplayName, "加载旧配置时应将程序文件名归一为规范名称");
        AssertEqual("工作微信", loaded.Dock.PinnedApps[1].DisplayName, "加载旧配置时应保留自定义名称");
        AssertEqual("工作微信", loaded.Dock.PinnedApps[2].DisplayName, "加载旧配置时应去掉自定义名称的首尾空白");
        AssertEqual("Weixin", loaded.Dock.PinnedApps[3].DisplayName, "加载旧配置时无程序路径固定项应去掉名称首尾空白");
        AssertEqual("Weixin", loaded.Dock.HiddenApps.Single().DisplayName, "加载旧配置时隐藏列表不应被改写名称");
    }
    finally
    {
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}

static void TestDockBackgroundRunning()
{
    var launcher = DockPinRules.CreateFromExecutable(@"C:\Apps\GRP\DingtalkLauncher.exe")!;
    var actualPath = @"C:\Apps\GRP\main\current\GRP.exe";
    var exact = DockPinRules.CreateFromExecutable(actualPath)!;
    var editor = DockPinRules.CreateFromExecutable(@"C:\Apps\Editor.exe")!;
    var explorer = DockPinRules.CreateFromExecutable(@"C:\Windows\explorer.exe")!;
    var folder = DockPinRules.CreateFromPath(@"C:\Apps")!;
    var webApp = new DockPinnedApp { AppUserModelId = "WebApp.Id", ExecutablePath = editor.ExecutablePath };
    var pinned = new[] { launcher, editor, explorer, folder, webApp };
    RunningAppProcess[] processes =
    [
        new(actualPath, null),
        new(editor.ExecutablePath, null),
        new(explorer.ExecutablePath, null),
        new(@"C:\Unrelated\Other.exe", null)
    ];

    static IReadOnlyList<DockItem> ComposeRunning(
        IReadOnlyList<DockPinnedApp> pins,
        IReadOnlyList<WindowGroup> groups,
        IReadOnlyList<RunningAppProcess> live) =>
        DockItemComposer.Compose(pins, groups, backgroundMatches: new DockBackgroundPinMatcher(pins).MatchProcesses(live));

    var matcher = new DockBackgroundPinMatcher(pinned);
    var foreground = WindowGrouping.Group([Window(42, 90, "地智通", null, actualPath, isForeground: true)]);
    var liveMatches = matcher.MatchProcesses(processes);
    var visible = DockItemComposer.Compose(pinned, foreground, backgroundMatches: liveMatches);
    Assert(visible[0].IsActive && visible[0].WindowCount == 1 && !visible[0].IsRunningInBackground,
        "存在地智通窗口时应使用原窗口分组和活动状态");

    var background = DockItemComposer.Compose(pinned, [], backgroundMatches: liveMatches);
    AssertEqual(pinned.Length, background.Count, "未固定的后台进程不应生成新图标");
    Assert(background[0].State == DockItemState.Running && background[0].Group is null
        && background[0].WindowCount == 0 && !background[0].IsActive,
        "地智通关窗后，启动器固定项应显示后台运行且没有可切换窗口");
    Assert(background[1].IsRunning && background.Skip(2).All(item => !item.IsRunning),
        "同路径应用应显示白点，资源管理器常驻进程、文件夹和仅共享程序路径的应用 ID 不应误亮");

    var withExactPin = ComposeRunning([launcher, exact], [], processes);
    Assert(!withExactPin[0].IsRunning && withExactPin[1].IsRunning, "同一后台进程优先匹配精确固定项");
    var withExactWindow = ComposeRunning([launcher, exact], foreground, processes);
    Assert(!withExactWindow[0].IsRunning && withExactWindow[1].IsActive,
        "精确固定项的窗口不应让启动器重复显示白点");

    var afterExit = DockItemComposer.Compose(pinned, [],
        backgroundMatches: matcher.MatchProcesses([new(@"C:\Unrelated\GRP.exe", null)]));
    Assert(!afterExit[0].IsRunning && afterExit[0].State == DockItemState.Pinned,
        "进程退出后应清除白点，其他目录的同名进程不应被认成地智通");
    const string nestedEditor = @"C:\Apps\GRP\main\current\IndependentEditor.exe";
    var independent = WindowGrouping.Group([Window(43, 91, "独立编辑器", null, nestedEditor)]);
    var withIndependentWindow = DockItemComposer.Compose([launcher], independent);
    Assert(withIndependentWindow.Count == 2 && !withIndependentWindow[0].IsRunning
        && withIndependentWindow[1].IsRunning, "启动器子目录里的独立应用应保留自己的 Dock 项");
    Assert(!ComposeRunning([launcher], [], [new(nestedEditor, null)])[0].IsRunning,
        "独立应用的后台进程不应点亮同安装目录的启动器");
    Assert(ComposeRunning([webApp], [], [new(editor.ExecutablePath, "webapp.id")])[0].IsRunning,
        "带应用 ID 的固定项可通过同一进程应用 ID 识别");

    var win32 = new DockPinnedApp
    {
        DisplayName = "飞书",
        AppUserModelId = "com.bytedance.feishu",
        ExecutablePath = @"C:\Apps\Feishu\Feishu.exe"
    };
    const string win32Version = @"C:\Apps\Feishu\app\Feishu.exe";
    Assert(ComposeRunning([win32], [], [new(win32.ExecutablePath, null)])[0].IsRunning
        && ComposeRunning([win32], [], [new(win32Version, null)])[0].IsRunning,
        "带自定义窗口应用 ID 的 Win32 应用可由准确的后台进程路径识别");
    var win32Group = WindowGrouping.Group([Window(46, 94, "飞书", win32.AppUserModelId, win32Version)]);
    Assert(new DockBackgroundPinMatcher([win32]).Match(win32Group, [new(win32Version, null)])
        .Contains(DockPinRules.IdentityKey(win32)), "本应用仍有窗口时也应缓存 Win32 后台运行键");
    Assert(!ComposeRunning([win32], [], [new(win32Version, "other.app")])[0].IsRunning,
        "明确的不同进程应用 ID 不应回退到路径推定");
    var otherOwner = WindowGrouping.Group([Window(44, 92, "另一个应用", "other.app", win32Version)]);
    Assert(!ComposeRunning([win32], otherOwner, [new(win32Version, null)])[0].IsRunning,
        "另一个窗口分组认领的路径不应点亮当前应用");
    var sameExecutable = new DockPinnedApp { AppUserModelId = "other.app", ExecutablePath = win32.ExecutablePath };
    Assert(ComposeRunning([win32, sameExecutable], [], [new(win32.ExecutablePath, null)]).All(item => !item.IsRunning),
        "多个应用 ID 共享一条路径时，不应用无 ID 进程推定后台归属");

    var discord = new DockPinnedApp
    {
        DisplayName = "Discord",
        ExecutablePath = @"C:\Apps\Discord\Update.exe",
        Arguments = "--processStart Discord.exe"
    };
    const string discordVersion = @"C:\Apps\Discord\app-1.0.9165\Discord.exe";
    var discordGroup = WindowGrouping.Group([Window(45, 93, "Discord", null, discordVersion)]);
    var discordMatcher = new DockBackgroundPinMatcher([discord]);
    var discordMatches = discordMatcher.MatchProcesses([new(discordVersion, null)]);
    Assert(DockItemComposer.Compose([discord], discordGroup, backgroundMatches: discordMatches).Single().WindowCount == 1
        && DockItemComposer.Compose([discord], [], backgroundMatches: discordMatches).Single().IsRunningInBackground,
        "Squirrel 应识别参数指定的版本进程，关掉最后窗口时无须等下一轮扫描");
    Assert(discordMatcher.Match([], [new(discord.ExecutablePath, null), new(@"C:\OtherApps\Discord.exe", null)]).Count == 0,
        "更新器自身和另一个安装目录中的同名进程不应点亮 Squirrel 固定项");
    discord.Arguments = "--processStart Other.exe";
    Assert(discordMatcher.Match([], [new(discordVersion, null)]).Contains(DockPinRules.IdentityKey(discord)),
        "后台匹配器应持有固定项快照");
    Assert(!DockItemComposer.Compose([discord], [], backgroundMatches: discordMatches).Single().IsRunningInBackground,
        "同一个固定项更换启动目标后不应继续采用旧进程证据");

    const string browserExe = @"C:\Apps\Edge\msedge.exe";
    var pwa = new DockPinnedApp { AppUserModelId = "MSEdge._crx_example", ExecutablePath = browserExe, Arguments = "--app-id=example" };
    var browser = DockPinRules.CreateFromExecutable(browserExe)!;
    var browserItems = ComposeRunning([pwa, browser], [], [new(browserExe, null)]);
    Assert(!browserItems[0].IsRunning && browserItems[1].IsRunning,
        "无应用 ID 的浏览器进程只应点亮浏览器自己的固定项");
}

static void TestAppBarPositionGuard()
{
    var guard = new AppBarPositionGuard();
    var strip = new PixelRect(0, 1380, 2560, 1440);
    Assert(guard.NeedsSubmit(strip), "首次定位必须提交位置");
    guard.Submitted(strip);
    Assert(!guard.NeedsSubmit(strip), "位置未变时不应再次提交，避免触发其他 AppBar 的通知");
    Assert(guard.NeedsSubmit(strip with { Top = 1340, Bottom = 1400 }), "位置变化后应重新提交");
    guard.Reset();
    Assert(guard.NeedsSubmit(strip), "重新注册后应重新提交位置");

    // 换到另一缩放的显示器后，资源管理器可能仍按旧尺寸保留空间。
    var check = new AppBarWorkAreaCheck();
    Assert(!check.NeedsResubmit(strip.Top, strip.Top), "工作区正好止于 Dock 上沿时无需重提");
    Assert(check.NeedsResubmit(1100, strip.Top), "资源管理器多保留了底部空间时应重提一次");
    Assert(!check.NeedsResubmit(1100, strip.Top), "同一工作区边界只重提一次，避免与相邻工具栏来回");
    Assert(check.NeedsResubmit(1400, strip.Top), "资源管理器少保留时同样应重提");
    Assert(!check.NeedsResubmit(strip.Top, strip.Top), "工作区恢复后不再重提");
    Assert(check.NeedsResubmit(1100, strip.Top), "再次出现偏差时应重新纠正");
    check.Reset();
    Assert(check.NeedsResubmit(1100, strip.Top), "重置后对同一边界应允许重新提交");

    long now = 10_000;
    for (var i = 0; i < AppBarPositionGuard.BurstLimit; i++)
    {
        Assert(guard.TryHandleNow(now + i * 10), $"突发上限内的第 {i + 1} 次通知应立即处理");
    }
    Assert(!guard.TryHandleNow(now + 100), "超过突发上限的通知应延后处理");
    Assert(!guard.TryHandleNow(now + 500), "持续来回通知期间仍应延后处理");
    var quiet = now + 500 + (long)AppBarPositionGuard.BurstWindow.TotalMilliseconds + 1;
    Assert(guard.TryHandleNow(quiet), "通知平息后应恢复立即处理");
}

static void TestAppBarCallGate()
{
    var gate = new AppBarCallGate();
    using var unblock = new ManualResetEventSlim();
    using var released = new ManualResetEventSlim();
    var completed = false;
    var cleanupOrdered = false;
    var calls = 0;
    var limit = TimeSpan.FromSeconds(3);
    Assert(gate.TryInvoke(() => 17, limit, out var result) && result == 17, "正常查询应返回实际结果");
    try
    {
        var started = Environment.TickCount64;
        Assert(!gate.TryInvoke(() =>
        {
            Interlocked.Increment(ref calls);
            completed = unblock.Wait(limit);
            return 99;
        }, TimeSpan.FromMilliseconds(30), out result, pending => gate.Release(() =>
        {
            cleanupOrdered = completed && pending.IsCompletedSuccessfully && pending.Result == 99;
            released.Set();
        }, TimeSpan.Zero)) && result == 0 && Environment.TickCount64 - started < 1500, "超时不应等待或采用迟到结果");
        for (var i = 0; i < 50; i++)
            Assert(!gate.TryInvoke(() => Interlocked.Increment(ref calls), limit, out _), "未完成时不排队重复请求");
        Assert(!released.IsSet && !gate.WaitUntilIdle(TimeSpan.Zero), "注册完成前不得提前释放或报告已完成");
    }
    finally
    {
        unblock.Set();
    }
    Assert(gate.WaitUntilIdle(limit) && released.IsSet && cleanupOrdered && calls == 1,
        "退出等待应覆盖迟到的注册及排在其后的释放");
    Assert(gate.TryInvoke(() => 42, limit, out result) && result == 42,
        "释放后允许新查询，不能复用旧结果");
}

static void TestAppBarReservation()
{
    var reservation = new AppBarReservationState();
    AssertEqual(
        AppBarMessage.Register,
        Single(reservation.Apply(true)),
        "首次预留应注册 AppBar");
    AssertEqual(0, reservation.Apply(true).Count, "重复预留不应重复注册");
    AssertEqual(
        AppBarMessage.Unregister,
        Single(reservation.Apply(false)),
        "关闭预留应发送释放");
    AssertEqual(0, reservation.Release().Count, "未注册时退出不应重复释放");

    reservation.Apply(true);
    AssertEqual(
        AppBarMessage.Unregister,
        Single(reservation.Release()),
        "退出路径必须释放已注册的工作区");
    Assert(!reservation.IsRegistered, "释放后状态应为未注册");

    reservation.Apply(true);
    var temporary = new PixelRect(0, 0, 1920, 1080);
    var restored = new PixelRect(0, 0, 3440, 1440);
    Assert(AppBarReservationState.HasMonitorTargetChanged("DISPLAY1", temporary, 120, "DISPLAY1", restored, 96)
        && reservation.Release().SequenceEqual([AppBarMessage.Unregister])
        && reservation.Release().Count == 0, "主屏亮起时即使收到重复广播也只释放一次临时屏预留");
    AssertEqual(
        AppBarMessage.Register,
        Single(reservation.Apply(true)),
        "TaskbarCreated 重置后应重新注册");
    var strip = DockGeometry.Calculate(restored, DockEdge.Bottom, 80);
    AssertEqual(new PixelRect(0, 1360, 3440, 1440), strip, "亮屏后应按恢复的主屏尺寸预留底部");

    reservation.MarkRegisterFailed();
    Assert(!reservation.IsRegistered, "注册失败后状态应回退为未注册");
    AssertEqual(
        AppBarMessage.Register,
        Single(reservation.Apply(true)),
        "注册失败后下一次预留应允许重试");

    AssertEqual(
        AppBarMessage.Unregister,
        Single(reservation.Release()),
        "重试注册成功后退出仍应释放一次");

    reservation.Apply(true);
    AssertEqual(0, reservation.Apply(true).Count, "已注册状态下重复预留保持安静");

    Assert(
        reservation.Apply(true, targetChanged: true).SequenceEqual([AppBarMessage.Unregister, AppBarMessage.Register]),
        "已注册时切换显示器应先释放旧屏再注册新屏");
    Assert(reservation.IsRegistered, "切换显示器重注册后应保持已注册状态");

    reservation.Release();
    AssertEqual(
        AppBarMessage.Register,
        Single(reservation.Apply(true, targetChanged: true)),
        "未注册时切换显示器只需注册一次");

    var monitor = new PixelRect(0, 0, 1920, 1080);
    var negativeTopMonitor = new PixelRect(0, -1080, 1920, 0);
    Assert(
        AppBarReservationState.IsValidStrip(new PixelRect(0, 976, 1920, 1080), monitor, 76),
        "落在目标显示器底部的正常预留条带应有效");
    Assert(
        AppBarReservationState.IsValidStrip(new PixelRect(0, -104, 1920, 0), negativeTopMonitor, 76),
        "上下叠屏上方显示器的负坐标底边条带应有效");
    Assert(
        !AppBarReservationState.IsValidStrip(new PixelRect(0, 1080, 1920, 1080), monitor, 76),
        "高度折叠为零的条带不应视为有效预留");
    Assert(
        !AppBarReservationState.IsValidStrip(new PixelRect(0, 1040, 1920, 1080), monitor, 76),
        "被系统挤压到小于 Dock 最小厚度的条带不应视为有效预留");
    Assert(
        !AppBarReservationState.IsValidStrip(new PixelRect(0, 0, 1920, 104), negativeTopMonitor, 76),
        "被推到相邻显示器上的越界条带不应视为有效预留");

    var builtInBounds = new PixelRect(0, 0, 2560, 1600);
    var externalBounds = new PixelRect(0, 0, 3840, 2160);
    Assert(
        !AppBarReservationState.HasMonitorTargetChanged(null, builtInBounds, 144, @"\\.\DISPLAY1", builtInBounds, 144),
        "首次应用显示器快照不应视为切换显示器");
    Assert(
        !AppBarReservationState.HasMonitorTargetChanged(@"\\.\DISPLAY1", builtInBounds, 144, @"\\.\display1", builtInBounds, 144),
        "同一显示器设备名、边界和 DPI 均未变化时不应触发重注册");
    Assert(
        AppBarReservationState.HasMonitorTargetChanged(@"\\.\DISPLAY1", builtInBounds, 144, @"\\.\DISPLAY2", builtInBounds, 144),
        "设备名变化时应判定为目标显示器变化");
    Assert(
        AppBarReservationState.HasMonitorTargetChanged(@"\\.\DISPLAY1", builtInBounds, 144, @"\\.\DISPLAY1", externalBounds, 144),
        "单屏切换复用同一设备名但分辨率边界变化时应触发重注册");
    Assert(
        AppBarReservationState.HasMonitorTargetChanged(@"\\.\DISPLAY1", externalBounds, 144, @"\\.\DISPLAY1", externalBounds, 168),
        "单屏切换复用同一设备名但有效 DPI 变化时应触发重注册");
    var laptopOnly = new[] { (@"\\.\DISPLAY1", builtInBounds, 144u) };
    var externalNow = new[] { (@"\\.\DISPLAY1", externalBounds, 168u) };
    Assert(
        !AppBarReservationState.IsSnapshotStale(@"\\.\display1", builtInBounds, 144, laptopOnly),
        "显示器设备名、范围和 DPI 均与当前一致时快照不算过时");
    Assert(
        AppBarReservationState.IsSnapshotStale(@"\\.\DISPLAY1", builtInBounds, 144, externalNow),
        "笔记本屏换成外接大屏后沿用同一设备名时，按笔记本屏记下的快照应判定过时，Dock 需按当前显示器重排");
    Assert(
        AppBarReservationState.IsSnapshotStale(@"\\.\DISPLAY1", externalBounds, 144, externalNow),
        "范围相同但缩放已变时快照应判定过时");
    Assert(
        AppBarReservationState.IsSnapshotStale(@"\\.\DISPLAY2", builtInBounds, 144, laptopOnly),
        "记下的显示器已不存在时快照应判定过时");

    int? failures = 0;
    for (var notice = 0; notice < 10; notice++)
    {
        failures = AppBarReservationState.CountReserveFailure(failures!.Value, retryPending: notice > 0, limit: 3);
    }
    Assert(failures == 1, "切换缩放时连续到达的通知只应计为一次预留失败，不得提前用完重试次数");
    failures = AppBarReservationState.CountReserveFailure(failures!.Value, retryPending: false, limit: 3);
    failures = AppBarReservationState.CountReserveFailure(failures!.Value, retryPending: false, limit: 3);
    Assert(failures == 3
        && AppBarReservationState.CountReserveFailure(3, retryPending: true, limit: 3) == 3
        && AppBarReservationState.CountReserveFailure(3, retryPending: false, limit: 3) is null,
        "每次到时重试仍失败才消耗一次机会，用完后应放弃预留");

    Assert(
        AppBarPositionGuard.ShouldNotifyWindowPosChanged(isRegistered: true, isPositioning: false, isUpdatingLayer: false),
        "已注册 AppBar 收到外部窗口位置变化时应通知 Explorer");
    Assert(
        !AppBarPositionGuard.ShouldNotifyWindowPosChanged(isRegistered: true, isPositioning: false, isUpdatingLayer: true),
        "仅重申 Z 序（UpdateWindowLayer）时不得发送 ABM_WINDOWPOSCHANGED，避免 Explorer 把 Shell_TrayWnd 重新抬到任务栏底边挡板之上");
    Assert(
        !AppBarPositionGuard.ShouldNotifyWindowPosChanged(isRegistered: true, isPositioning: true, isUpdatingLayer: false),
        "Position 主动移动期间不应重复发送 ABM_WINDOWPOSCHANGED");
    Assert(
        !AppBarPositionGuard.ShouldNotifyWindowPosChanged(isRegistered: false, isPositioning: false, isUpdatingLayer: false),
        "未注册 AppBar 时不应发送 ABM_WINDOWPOSCHANGED");
    Assert(
        !AppBarPositionGuard.ShouldNotifyWindowPosChanged(isRegistered: true, isPositioning: false, isUpdatingLayer: false, isZOrderOnly: true),
        "位置与尺寸未变化（SWP_NOMOVE | SWP_NOSIZE）的纯 Z 序消息不应发送 ABM_WINDOWPOSCHANGED");
    Assert(
        AppBarPositionGuard.IsZOrderOnlyWindowPosFlags(0x0001 | 0x0002),
        "仅带 SWP_NOSIZE | SWP_NOMOVE 时应判为纯 Z 序消息");
    Assert(
        !AppBarPositionGuard.IsZOrderOnlyWindowPosFlags(0x0001 | 0x0002 | 0x0040),
        "同时携带 SWP_SHOWWINDOW 时属于可见性变化，不得当成纯 Z 序忽略");
    Assert(
        !AppBarPositionGuard.IsZOrderOnlyWindowPosFlags(0x0001 | 0x0002 | 0x0080),
        "同时携带 SWP_HIDEWINDOW 时属于可见性变化，不得当成纯 Z 序忽略");
}

static void TestDockPinIdentityKey()
{
    var aumidPreferred = new DockPinnedApp
    {
        AppUserModelId = " Microsoft.Edge.Stable ",
        ExecutablePath = @"C:\Program Files\Edge\msedge.exe"
    };
    AssertEqual(
        "aumid:Microsoft.Edge.Stable",
        DockPinRules.IdentityKey(aumidPreferred),
        "AUMID 应优先于可执行文件路径");

    var exeOnly = new DockPinnedApp { ExecutablePath = @"C:/Windows/System32/notepad.exe" };
    AssertEqual(
        $"exe:{Path.GetFullPath(@"C:\Windows\System32\notepad.exe")}",
        DockPinRules.IdentityKey(exeOnly),
        "仅有可执行文件路径时应规范化路径");

    var neither = new DockPinnedApp();
    AssertEqual(string.Empty, DockPinRules.IdentityKey(neither), "缺少身份信息时应返回空字符串");
}

static void TestDockPinMatches()
{
    var browserWindow = Window(1, 100, "浏览器窗口", null, @"C:\Apps\Browser\msedge.exe");
    var plainExeGroup = WindowGrouping.Group([browserWindow])[0];

    var aumidPinned = new DockPinnedApp { AppUserModelId = "Contoso.WebApp" };
    Assert(
        !DockPinRules.Matches(aumidPinned, plainExeGroup),
        "AUMID 固定的应用不应匹配同一浏览器可执行文件的普通分组");

    var exePinned = new DockPinnedApp { ExecutablePath = @"C:\Apps\Browser\msedge.exe" };
    var aumidWindow = new BingLan.Core.Dock.TrackedWindow(
        (nint)2,
        200,
        "打包窗口",
        "Contoso.WebApp",
        @"C:\Apps\Browser\MSEDGE.EXE",
        false,
        false);
    var aumidKeyedGroup = WindowGrouping.Group([aumidWindow])[0];
    Assert(
        DockPinRules.Matches(exePinned, aumidKeyedGroup),
        "可执行文件固定的应用应匹配身份键为 AUMID 但窗口共享同一可执行文件的分组");
}

static void TestExecutablePinPrefersPlainGroup()
{
    var webApp = Window(1, 100, "网页应用", "Contoso.WebApp", @"C:\Apps\Browser\browser.exe");
    var browser = Window(2, 100, "浏览器", null, @"C:\Apps\Browser\browser.exe");
    var groups = WindowGrouping.Group([webApp, browser]);
    var pinned = new DockPinnedApp
    {
        DisplayName = "浏览器",
        ExecutablePath = @"C:\Apps\Browser\browser.exe"
    };

    var items = DockItemComposer.Compose([pinned], groups);
    AssertEqual(2, items.Count, "固定浏览器与网页应用应各占一个图标");
    AssertEqual(WindowGrouping.IdentityKey(browser), items[0].Key, "固定的浏览器应合并普通浏览器窗口");
    Assert(!items[1].IsPinned, "先出现的网页应用不应被浏览器固定项吸收");

    var onlyWebApp = DockItemComposer.Compose([pinned], WindowGrouping.Group([webApp]));
    AssertEqual(1, onlyWebApp.Count, "没有普通浏览器窗口时仍可回退匹配同一可执行文件");

    var windowWithAppId = browser with { AppUserModelId = "Contoso.Browser" };
    var webAppPin = new DockPinnedApp { AppUserModelId = webApp.AppUserModelId, DisplayName = "网页应用" };
    var bothFixed = DockItemComposer.Compose([pinned, webAppPin], WindowGrouping.Group([webApp, windowWithAppId]));
    AssertEqual(2, bothFixed.Count, "固定应用应先按精确身份分配，再回退到可执行文件路径");
    AssertEqual(WindowGrouping.IdentityKey(windowWithAppId), bothFixed[0].Group?.Key, "浏览器回退匹配剩余窗口");
    AssertEqual(WindowGrouping.IdentityKey(webApp), bothFixed[1].Group?.Key, "应用 ID 固定项保留自己的窗口");
}

static void TestBrowserAndWebAppDockPlacement()
{
    const string path = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
    const string webAppId = "Chrome._crx_abcdefghijklmnop";
    var chromePin = new DockPinnedApp { DisplayName = "Chrome", ExecutablePath = path };
    var webAppPin = new DockPinnedApp { DisplayName = "网页应用", AppUserModelId = webAppId, ExecutablePath = path };
    var webApp = Window(1, 100, "网页应用", webAppId, path);
    var chrome = Window(2, 100, "Chrome", "Chrome", path);

    var both = DockItemComposer.Compose([chromePin, webAppPin], WindowGrouping.Group([webApp, chrome]));
    AssertEqual(2, both.Count, "两个固定应用各有一个图标");
    AssertEqual(WindowGrouping.IdentityKey(chrome), both[0].Group?.Key, "Chrome 固定项只接普通窗口");
    AssertEqual(WindowGrouping.IdentityKey(webApp), both[1].Group?.Key, "独立网页应用保留自己的窗口");

    var matcher = new DockBackgroundPinMatcher([chromePin]);
    var lateBackground = matcher.MatchProcesses([new(path, null)]);
    var onlyWebApp = DockItemComposer.Compose([chromePin], WindowGrouping.Group([webApp]), backgroundMatches: lateBackground);
    AssertEqual(2, onlyWebApp.Count, "固定 Chrome 和未固定网页应用各保留一个图标");
    Assert(!onlyWebApp[0].IsRunning, "只有网页应用打开时 Chrome 不采用浏览器宿主的后台路径证据");
    Assert(!onlyWebApp[1].IsPinned && onlyWebApp[1].IsRunning, "未固定网页应用继续显示在运行区");
}

static void TestPackagedAppDockPlacement()
{
    const string appId = "OpenAI.ChatGPT_2p2nqsd0c76g0!App";
    var chatGpt = Window(1, 100, "ChatGPT", appId, @"C:\Program Files\WindowsApps\OpenAI.ChatGPT\app\ChatGPT.exe");
    var groups = WindowGrouping.Group([chatGpt]);
    var state = new DockState();
    var pin = DockPinRules.CreateFromGroup(groups[0], "ChatGPT")!;

    Assert(!DockItemComposer.Compose(state.PinnedApps, groups).Single().IsPinned, "未固定的 ChatGPT 显示在运行区");
    Assert(DockPinRules.Pin(state, pin), "可以固定 ChatGPT");
    var pinned = DockItemComposer.Compose(state.PinnedApps, groups).Single();
    Assert(pinned.IsPinned && pinned.IsRunning, "固定后运行指示跟随唯一图标");
    Assert(DockPinRules.Unpin(state, DockPinRules.IdentityKey(pin)), "可以取消固定 ChatGPT");
    Assert(!DockItemComposer.Compose(state.PinnedApps, groups).Single().IsPinned, "应用仍打开时回到运行区");
}

static void TestSeparateRunningPins()
{
    const string everythingPath = @"D:\Apps\Everything\Everything.exe";
    const string wechatPath = @"D:\Apps\Weixin\Weixin.exe";
    const string chromePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
    var everything = DockPinRules.CreateFromExecutable(everythingPath)!;
    var wechat = DockPinRules.CreateFromExecutable(wechatPath)!;
    var chrome = DockPinRules.CreateFromExecutable(chromePath)!;
    var folder = DockPinRules.CreateFromPath(@"D:\Work")!;
    DockPinnedApp[] pins = [everything, folder, wechat, chrome];
    var background = new DockBackgroundPinMatcher(pins).MatchProcesses([new(everythingPath, null)]);
    var chromeWindow = Window(1, 100, "Chrome", "Chrome", chromePath);
    var secondChromeWindow = Window(2, 100, "Chrome - Downloads", "Chrome", chromePath);
    var editorWindow = Window(3, 200, "编辑器", null, @"D:\Apps\Editor.exe");
    var groups = WindowGrouping.Group([chromeWindow, editorWindow, secondChromeWindow]);

    var items = DockItemComposer.Compose(pins, groups, backgroundMatches: background,
        runningTrayExecutables: [wechatPath]);
    Assert(items.Select(item => item.IsInRunningSection).SequenceEqual([false, false, false, false, true]),
        "默认布局只将未固定的应用放在运行区");
    Assert(items[0].IsRunningInBackground, "Everything 无窗口时应匹配后台进程");

    var separated = DockItemComposer.Compose(pins, groups, backgroundMatches: background,
        runningTrayExecutables: [wechatPath], previousRunningOrder: [WindowGrouping.IdentityKey(editorWindow)],
        showRunningPinsSeparately: true);
    AssertEqual(5, separated.Count, "移动布局应为每个应用保留一个图标");
    Assert(separated.Skip(1).All(item => item.IsInRunningSection) && !separated[0].IsInRunningSection
        && ReferenceEquals(folder, separated[0].Pinned), "只有未运行的固定项留在固定区");
    Assert(separated[1].Pinned is null && separated[1].Key == WindowGrouping.IdentityKey(editorWindow),
        "已有运行项的顺序应保持稳定");
    Assert(ReferenceEquals(everything, separated[2].Pinned) && separated[2].IsRunningInBackground
        && ReferenceEquals(wechat, separated[3].Pinned) && separated[3].IsRunningInBackground
        && ReferenceEquals(chrome, separated[4].Pinned) && separated[4].WindowCount == 2,
        "后台与窗口分组项应进入运行区并保留固定身份和分组窗口");

    var exited = DockItemComposer.Compose(pins, WindowGrouping.Group([editorWindow]), showRunningPinsSeparately: true);
    Assert(exited.Take(4).Select(item => item.Pinned).SequenceEqual(pins)
        && exited.Take(4).All(item => !item.IsInRunningSection), "退出后应按原固定顺序归位");
    Assert(exited[4].IsInRunningSection && !exited[4].IsPinned, "未固定的运行项继续留在运行区");
}

static void TestTrayAppDockPlacement()
{
    const string path = @"D:\Apps\Weixin\Weixin.exe";
    const string helper = @"D:\Apps\Weixin\WeChatAppEx.exe";
    const string appId = "Tencent.Weixin";
    var weixin = Window(1, 100, "微信", appId, path);
    var editor = Window(2, 200, "编辑器", null, @"D:\Apps\Editor.exe");
    var groups = WindowGrouping.Group([weixin, editor]);
    var trayExecutables = new[] { path, path.ToLowerInvariant(), helper };
    var pathPin = new DockPinnedApp { DisplayName = "微信", ExecutablePath = path };
    var idPin = new DockPinnedApp { DisplayName = "微信", AppUserModelId = appId };

    var visible = DockItemComposer.Compose([], groups, runningTrayExecutables: trayExecutables);
    AssertEqual(2, visible.Count, "有窗口时托盘进程不重复添加图标");
    var tray = DockItemComposer.Compose([], WindowGrouping.Group([editor]), runningTrayExecutables: trayExecutables,
        previousRunningOrder: visible.Select(item => item.RunningOrderKey).ToArray());
    AssertEqual(2, tray.Count, "未固定的微信缩到托盘后保留一个图标");
    Assert(tray[0].IsRunning && !tray[0].IsPinned && tray[0].WindowCount == 0, "微信在托盘中保留原位置");
    AssertEqual(path, tray[0].LaunchTarget?.ExecutablePath, "托盘项使用原程序身份唤回和固定");
    var revealed = DockItemComposer.Compose([], WindowGrouping.Group([editor, weixin]),
        runningTrayExecutables: trayExecutables, previousRunningOrder: tray.Select(item => item.RunningOrderKey).ToArray());
    AssertEqual(WindowGrouping.IdentityKey(weixin), revealed[0].Group?.Key, "应用 ID 窗口恢复后保持原来的运行区位置");
    Assert(DockQuitRules.CanOfferQuit(tray[0]), "托盘项仍可通过现有退出规则退出");
    const string document = @"D:\Files\photo.png";
    AssertEqual(DockFileDropAction.OpenWithApp,
        DockFileDropRules.Decide(tray[0], [new(document, document, IsDirectory: false, IsProgram: false)]),
        "拖普通文件到无窗口的微信图标按应用打开");

    var pinned = DockItemComposer.Compose([pathPin], [], runningTrayExecutables: trayExecutables).Single();
    Assert(pinned.IsPinned && pinned.IsRunningInBackground && pinned.WindowCount == 0, "固定微信缩到托盘后原位亮点");
    Assert(!DockItemComposer.Compose([pathPin], []).Single().IsRunning, "退出微信后固定项熄灭运行指示");
    AssertEqual(0, DockItemComposer.Compose([], []).Count, "退出微信后运行区移除图标");
    AssertEqual(0, DockItemComposer.Compose([], [], [pathPin], runningTrayExecutables: trayExecutables).Count,
        "手动隐藏也适用于托盘项");

    var idWithPath = new DockPinnedApp { DisplayName = "微信", AppUserModelId = appId, ExecutablePath = path };
    AssertEqual(0, DockItemComposer.Compose([], [], [idWithPath], runningTrayExecutables: trayExecutables).Count,
        "按应用 ID 隐藏的微信缩到托盘后继续隐藏");
    var justId = DockItemComposer.Compose([idPin], [],
        backgroundMatches: new DockBackgroundPinMatcher([idPin]).MatchProcesses([new(path, appId)]),
        runningTrayExecutables: trayExecutables).Single();
    Assert(justId.IsPinned && justId.IsRunningInBackground,
        "没有存储路径的应用 ID 固定项使用同一进程的路径接管托盘运行状态");

    var pinsSharingPath = new[] { pathPin, idPin };
    var matchBoth = new DockBackgroundPinMatcher(pinsSharingPath).MatchProcesses([new(path, appId), new(path, null)]);
    var deduplicated = DockItemComposer.Compose(pinsSharingPath, [], backgroundMatches: matchBoth,
        runningTrayExecutables: trayExecutables);
    Assert(deduplicated.Count == 2 && !deduplicated[0].IsRunning && deduplicated[1].IsRunningInBackground,
        "同一微信托盘路径的固定项与应用 ID 固定项由精确应用 ID 接管");
}

static void TestDockHiddenApps()
{
    var capsule = Window(1, 100, "M", null, @"C:\Users\me\AppData\Local\Metrik\metrik.exe");
    var editor = Window(2, 200, "文档", null, @"C:\Apps\Editor.exe");
    var groups = WindowGrouping.Group([capsule, editor]);
    var state = new DockState();
    var hidden = DockPinRules.CreateFromGroup(groups.First(group => group.Windows.Contains(capsule)), "Metrik")!;

    Assert(DockPinRules.Hide(state, hidden), "首次隐藏应成功");
    Assert(!DockPinRules.Hide(state, hidden), "重复隐藏应被忽略");
    var items = DockItemComposer.Compose(state.PinnedApps, groups, state.HiddenApps);
    AssertEqual(1, items.Count, "隐藏应用的窗口不应出现在 Dock");
    AssertEqual(WindowGrouping.IdentityKey(editor), items[0].Key, "其他应用不受影响");

    Assert(DockPinRules.Unhide(state, DockPinRules.IdentityKey(hidden)), "恢复显示应成功");
    AssertEqual(2, DockItemComposer.Compose(state.PinnedApps, groups, state.HiddenApps).Count, "恢复后窗口重新出现");

    DockPinRules.Hide(state, hidden);
    Assert(DockPinRules.Pin(state, DockPinRules.CreateFromGroup(groups.First(group => group.Windows.Contains(capsule)), "Metrik")!),
        "隐藏的应用仍可固定");
    AssertEqual(0, state.HiddenApps.Count, "固定应用后不再隐藏");

    state.HiddenApps.Add(new DockPinnedApp { ExecutablePath = @"C:\Apps\Tool.exe" });
    state.HiddenApps.Add(new DockPinnedApp { ExecutablePath = @"c:\apps\TOOL.EXE" });
    DockPinRules.Normalize(state);
    AssertEqual(1, state.HiddenApps.Count, "规范化应去重隐藏列表");
    AssertEqual("Tool", state.HiddenApps[0].DisplayName, "缺少名称时用可执行文件名");
}

static void TestDockHiddenPinnedCrossIdentity()
{
    const string chromeExe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
    const string doubaoStub = @"C:\Users\me\AppData\Local\Doubao\Doubao.exe";
    const string doubaoReal = @"C:\Users\me\AppData\Local\Doubao\app-1.2.3\Doubao.exe";

    var chromeWindow = Window(10, 1001, "Chrome - 文档", "Chrome", chromeExe, isForeground: false);
    var doubaoWindow = Window(11, 1002, "豆包", "Doubao.ChatApp", doubaoReal, isForeground: false);
    var pwaWindow = Window(12, 1003, "Web 应用", "Chrome._crx_demoapp", chromeExe, isForeground: false);
    var groups = WindowGrouping.Group([chromeWindow, doubaoWindow, pwaWindow]);

    // 存量脏配置：固定项存 exe / launcher stub，隐藏项存运行组 AUMID + exe
    var chromePin = new DockPinnedApp { DisplayName = "Chrome", ExecutablePath = chromeExe };
    var doubaoPin = new DockPinnedApp { DisplayName = "豆包", ExecutablePath = doubaoStub };
    var chromeHidden = DockPinRules.CreateFromGroup(groups.First(g => g.Windows.Contains(chromeWindow)), "Chrome")!;
    var doubaoHidden = DockPinRules.CreateFromGroup(groups.First(g => g.Windows.Contains(doubaoWindow)), "豆包")!;
    var pwaHidden = DockPinRules.CreateFromGroup(groups.First(g => g.Windows.Contains(pwaWindow)), "Web 应用")!;

    var composed = DockItemComposer.Compose(
        [chromePin, doubaoPin],
        groups,
        [chromeHidden, doubaoHidden, pwaHidden]);

    AssertEqual(2, composed.Count, "仅保留两个已固定应用，未固定的被隐藏 PWA 不应出现");
    Assert(composed[0].Group is not null && composed[0].IsRunning,
        "Chrome 固定项不应被跨身份残留隐藏项吞掉窗口组");
    Assert(composed[1].Group is not null && composed[1].IsRunning,
        "豆包启动器 stub 固定项不应被跨身份残留隐藏项吞掉窗口组");

    // Pin 清理跨身份隐藏项，但必须隔离浏览器本体与 PWA
    var state = new DockState();
    Assert(DockPinRules.Hide(state, chromeHidden), "隐藏未固定的 Chrome 应成功");
    Assert(DockPinRules.Hide(state, doubaoHidden), "隐藏未固定的豆包应成功");
    Assert(DockPinRules.Hide(state, pwaHidden), "隐藏未固定的 Chrome PWA 应成功");

    Assert(DockPinRules.Pin(state, chromePin), "按 exe 固定 Chrome 应成功");
    Assert(DockPinRules.Pin(state, doubaoPin), "按 stub 固定豆包应成功");
    AssertEqual(1, state.HiddenApps.Count, "固定 Chrome 与豆包应清除对应跨身份隐藏项，但保留 PWA 隐藏项");
    AssertEqual("Chrome._crx_demoapp", state.HiddenApps[0].AppUserModelId, "浏览器固定项不应误删 PWA 隐藏项");

    // 两个不同 AUMID 的同宿主 PWA 不应判为同一应用
    var otherPwa = new DockPinnedApp
    {
        DisplayName = "另一 PWA",
        AppUserModelId = "Chrome._crx_other",
        ExecutablePath = chromeExe
    };
    Assert(!DockPinRules.SameApp(pwaHidden, otherPwa), "不同 AUMID 的同宿主 PWA 不应判为同一应用");
    Assert(!DockPinRules.SameApp(chromePin, pwaHidden), "浏览器本体与 PWA 不应判为同一应用");

    // 快捷方式固定 PWA A（chrome_proxy.exe --app-id=alpha）不应与同宿主 PWA B（demoapp）或 Chrome 本体撞键
    const string chromeProxyExe = @"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe";
    var pwaAShortcut = new DockPinnedApp
    {
        DisplayName = "PWA A",
        ExecutablePath = chromeProxyExe,
        Arguments = "--profile-directory=Default --app-id=alpha"
    };
    var pwaBShortcut = new DockPinnedApp
    {
        DisplayName = "PWA B",
        ExecutablePath = chromeProxyExe,
        Arguments = "--profile-directory=Default --app-id=demoapp"
    };
    var pwaGenericShortcut = new DockPinnedApp
    {
        DisplayName = "通用网页应用",
        ExecutablePath = chromeExe,
        Arguments = "--app=https://example.com"
    };
    Assert(!DockPinRules.SameApp(pwaAShortcut, pwaHidden), "不同 app-id 的 PWA 快捷方式与运行中 PWA 不应判为同一应用");
    Assert(!DockPinRules.SameApp(pwaAShortcut, pwaBShortcut), "两个不同 app-id 的同宿主 PWA 快捷方式不应判为同一应用");
    Assert(!DockPinRules.SameApp(pwaGenericShortcut, pwaHidden), "无 app-id 的 --app 快捷方式不应误判为已隐藏的 PWA");
    Assert(DockPinRules.SameApp(pwaBShortcut, pwaHidden), "chrome_proxy.exe 同 app-id 快捷方式应识别为同一 PWA");

    // 无 AUMID 的普通 Chrome 窗口也不应被 PWA 快捷方式误命中
    var plainChromeWindow = Window(13, 1004, "普通浏览器", null, chromeExe, isForeground: false);
    var plainChromeGroup = WindowGrouping.Group([plainChromeWindow])[0];
    var pwaGroup = groups.First(g => g.Windows.Contains(pwaWindow));
    Assert(!DockPinRules.Matches(pwaAShortcut, plainChromeGroup), "PWA A 快捷方式不应命中无 AUMID 的普通 Chrome 窗口");
    Assert(!DockPinRules.Matches(pwaGenericShortcut, plainChromeGroup), "通用 --app 快捷方式不应命中无 AUMID 的普通 Chrome 窗口");
    Assert(DockPinRules.Matches(pwaBShortcut, pwaGroup), "chrome_proxy.exe PWA B 快捷方式应能匹配 chrome.exe 的运行窗口组");

    var pwaComposed = DockItemComposer.Compose([pwaAShortcut, pwaBShortcut], [pwaGroup, plainChromeGroup], [pwaHidden]);
    AssertEqual(3, pwaComposed.Count, "PWA A、PWA B 与普通 Chrome 窗口应分别独立存在");
    Assert(pwaComposed[0].Group is null, "PWA A 快捷方式绝不应吸附 PWA B 的窗口组");
    Assert(pwaComposed[1].Group == pwaGroup && pwaComposed[1].IsRunning, "PWA B 快捷方式应正确认领自己的运行窗口组");

    // 同一 DockState 内可以同时固定 Chrome 本体、PWA A 和 PWA B，互不撞身份键
    Assert(DockPinRules.Pin(state, pwaAShortcut), "已固定 Chrome 时仍应能固定 PWA A 快捷方式");
    AssertEqual(1, state.HiddenApps.Count, "固定 PWA A 不应误删 PWA B 的隐藏记录");
    Assert(DockPinRules.Pin(state, pwaBShortcut), "已固定 PWA A 时仍应能同时固定同宿主 PWA B 快捷方式");
    AssertEqual(0, state.HiddenApps.Count, "固定同 app-id 的 PWA B 应清除其跨身份隐藏记录");

    // 已固定应用不允许再被写入隐藏列表（包括跨身份调用）
    Assert(!DockPinRules.Hide(state, chromeHidden), "已固定的 Chrome 不应再被跨身份隐藏");
    Assert(!DockPinRules.Hide(state, doubaoHidden), "已固定的豆包不应再被跨身份隐藏");
    AssertEqual(0, state.HiddenApps.Count, "拒绝隐藏已固定应用后隐藏列表不应增长");
}

static void TestDockPinCreateFromGroup()
{
    var aumidWindow = Window(1, 10, "打包窗口", "Package.Sample!App", @"C:\Apps\Sample.exe");
    var aumidGroup = WindowGrouping.Group([aumidWindow])[0];

    var created = DockPinRules.CreateFromGroup(aumidGroup, string.Empty);
    Assert(created is not null, "AUMID 分组应可创建固定项");
    AssertEqual("Package.Sample!App", created!.AppUserModelId, "固定项应保留分组的 AUMID");
    AssertEqual(@"C:\Apps\Sample.exe", created.ExecutablePath, "固定项应保留首个窗口的可执行文件路径");
    AssertEqual("Sample", created.DisplayName, "缺少显示名时应回退到分组显示名");

    var withCustomName = DockPinRules.CreateFromGroup(aumidGroup, "  自定义名称  ");
    AssertEqual("自定义名称", withCustomName!.DisplayName, "提供显示名时应使用去除首尾空白后的显示名");

    var unknownWindow = Window(2, 20, "工具窗口", null, null);
    var unknownGroup = WindowGrouping.Group([unknownWindow])[0];
    Assert(
        DockPinRules.CreateFromGroup(unknownGroup, string.Empty) is null,
        "既无 AUMID 也无可执行文件路径时应返回 null");
}

static void TestDockPinCreateFromExecutable()
{
    var created = DockPinRules.CreateFromExecutable(@"C:/Apps/Sample Tool.exe");
    Assert(created is not null, "有效可执行文件路径应可创建固定项");
    AssertEqual(
        Path.GetFullPath(@"C:\Apps\Sample Tool.exe"),
        created!.ExecutablePath,
        "固定项应保留规范化后的可执行文件路径");
    AssertEqual("Sample Tool", created.DisplayName, "显示名应回退到不含扩展名的文件名");

    Assert(DockPinRules.CreateFromExecutable(string.Empty) is null, "空路径不应创建固定项");
    Assert(DockPinRules.CreateFromExecutable("   ") is null, "空白路径不应创建固定项");
}

static void TestDockPin()
{
    var state = new DockState();
    var a = new DockPinnedApp { DisplayName = "A", ExecutablePath = @"C:\Apps\A.exe" };
    var aCased = new DockPinnedApp { DisplayName = "A2", ExecutablePath = @"C:\APPS\A.EXE" };
    Assert(DockPinRules.Pin(state, a), "首次固定应成功");
    Assert(!DockPinRules.Pin(state, aCased), "大小写不同的重复身份不应重复固定");
    AssertEqual(1, state.PinnedApps.Count, "重复身份不应增加固定项数量");

    var withoutIdentity = new DockPinnedApp { DisplayName = "空身份" };
    Assert(!DockPinRules.Pin(state, withoutIdentity), "缺少身份信息的应用不应可固定");

    var b = new DockPinnedApp { DisplayName = "B", ExecutablePath = @"C:\Apps\B.exe" };
    var c = new DockPinnedApp { DisplayName = "C", ExecutablePath = @"C:\Apps\C.exe" };
    Assert(DockPinRules.Pin(state, b), "追加固定应成功");
    Assert(DockPinRules.Pin(state, c, 0), "指定索引固定应插入到对应位置");
    AssertEqual(3, state.PinnedApps.Count, "固定项数量应随固定操作增长");
    AssertEqual("C", state.PinnedApps[0].DisplayName, "指定索引 0 应插入到最前");

    var d = new DockPinnedApp { DisplayName = "D", ExecutablePath = @"C:\Apps\D.exe" };
    Assert(DockPinRules.Pin(state, d, 999), "越界的过大索引应被钳制");
    AssertEqual(state.PinnedApps.Count - 1, state.PinnedApps.IndexOf(d), "过大索引应被钳制到末尾");

    var e = new DockPinnedApp { DisplayName = "E", ExecutablePath = @"C:\Apps\E.exe" };
    Assert(DockPinRules.Pin(state, e, -5), "越界的负数索引应被钳制");
    AssertEqual(0, state.PinnedApps.IndexOf(e), "负数索引应被钳制到最前");
}

static void TestDockUnpin()
{
    var state = new DockState();
    var a = new DockPinnedApp { DisplayName = "A", ExecutablePath = @"C:\Apps\A.exe" };
    DockPinRules.Pin(state, a);
    var key = DockPinRules.IdentityKey(a);

    Assert(DockPinRules.Unpin(state, key), "应可取消固定已存在的应用");
    AssertEqual(0, state.PinnedApps.Count, "取消固定后应移除对应项");
    Assert(!DockPinRules.Unpin(state, key), "重复取消固定应返回 false");
    Assert(!DockPinRules.Unpin(state, "exe:not-exist"), "不存在的身份键取消固定应返回 false");
}

static void TestDockMove()
{
    var state = new DockState();
    var b = new DockPinnedApp { DisplayName = "B", ExecutablePath = @"C:\Apps\B.exe" };
    var c = new DockPinnedApp { DisplayName = "C", ExecutablePath = @"C:\Apps\C.exe" };
    var d = new DockPinnedApp { DisplayName = "D", ExecutablePath = @"C:\Apps\D.exe" };
    DockPinRules.Pin(state, b);
    DockPinRules.Pin(state, c);
    DockPinRules.Pin(state, d);

    Assert(DockPinRules.Move(state, DockPinRules.IdentityKey(d), 0), "应可移动到最前");
    AssertEqual(0, state.PinnedApps.IndexOf(d), "移动后应位于目标索引");

    Assert(!DockPinRules.Move(state, DockPinRules.IdentityKey(d), 0), "已在目标位置的移动应为空操作");
    Assert(!DockPinRules.Move(state, "exe:not-exist", 1), "不存在的身份键移动应返回 false");

    Assert(DockPinRules.Move(state, DockPinRules.IdentityKey(b), 999), "越界目标索引应被钳制到末尾");
    AssertEqual(state.PinnedApps.Count - 1, state.PinnedApps.IndexOf(b), "钳制后应移动到末尾");
}

static void TestDockNormalize()
{
    var state = new DockState
    {
        VisibilityMode = (DockVisibilityMode)99,
        MonitorDeviceName = "   ",
        PinnedApps =
        [
            null!,
            new DockPinnedApp { ExecutablePath = " C:\\Apps\\Foo.exe " },
            new DockPinnedApp { ExecutablePath = @"C:\Apps\FOO.EXE" },
            new DockPinnedApp { AppUserModelId = " ", ExecutablePath = "" },
            new DockPinnedApp { AppUserModelId = "Vendor.App" }
        ]
    };

    DockPinRules.Normalize(state);

    AssertEqual(
        DockVisibilityMode.ReserveWorkArea,
        state.VisibilityMode,
        "非法的可见性模式应回退为保留工作区");
    Assert(state.MonitorDeviceName is null, "空白显示器名应规范化为 null");
    AssertEqual(2, state.PinnedApps.Count, "应丢弃空项并按身份去重");
    AssertEqual("Foo", state.PinnedApps[0].DisplayName, "缺少显示名应回退为可执行文件名");
    AssertEqual("Vendor.App", state.PinnedApps[1].DisplayName, "缺少显示名应回退为 AUMID");
}

static void TestDockAutoHideStartsShown()
{
    var state = new DockAutoHideState();
    Assert(state.IsShown, "初始状态应为显示");
}

static void TestDockAutoHideNoOverlapStaysShown()
{
    var state = new DockAutoHideState();
    var now = DateTimeOffset.UtcNow;
    var changed = state.Update(new DockAutoHideInput(false, false, false, false, false, false), now);
    Assert(!changed, "无重叠时不应触发状态变化");
    Assert(state.IsShown, "无重叠时应保持显示");
}

static void TestDockAttentionForTrayApp()
{
    var launcher = new DockPinnedApp { DisplayName = "DingtalkLauncher", ExecutablePath = @"D:\App\GRP\DingtalkLauncher.exe" };
    var other = new DockPinnedApp { DisplayName = "微信", ExecutablePath = @"C:\Apps\Weixin.exe" };
    var items = DockItemComposer.Compose([launcher, other], []);
    var attention = new DockAttention();

    Assert(!attention.Wants(items[0]) && !attention.Wants(items[1]), "没有闪烁时都不应有提醒");

    // The app is in the tray: no visible window, so no running group, but its hidden
    // window flashed from the real exe below the launcher's folder.
    Assert(attention.Flashed(900, 31352, 2, @"D:\App\GRP\main\current\GRP.exe"), "隐藏窗口的闪烁应记录");
    Assert(attention.Wants(items[0]), "没有可见窗口时，固定的启动器图标应显示提醒");
    Assert(attention.UnreadCount(items[0]) == 2, "固定图标应带上闪烁时发布的未读数");
    Assert(!attention.Wants(items[1]), "其他固定图标不应被提醒");

    Assert(attention.Cleared(901, 31352), "激活该进程的窗口应清除提醒");
    Assert(!attention.Wants(items[0]), "清除后固定图标不应再显示提醒");

    var sameExe = new DockPinnedApp { DisplayName = "x", ExecutablePath = @"C:\Apps\Weixin.exe" };
    var exactItems = DockItemComposer.Compose([sameExe], []);
    attention.Flashed(902, 77, null, @"C:\Apps\Weixin.exe");
    Assert(attention.Wants(exactItems[0]), "同一个 exe 的闪烁应命中固定项");
}

static void TestDockPinLauncherStub()
{
    static WindowGroup Group(string exe) => WindowGrouping.Group(
        [new TrackedWindow(1, 100, "t", null, exe, false, false)]).Single();

    var launcher = new DockPinnedApp { DisplayName = "DingtalkLauncher", ExecutablePath = @"D:\App\GRP\DingtalkLauncher.exe" };
    var dingTalk = Group(@"D:\App\GRP\main\current\GRP.exe");

    Assert(!DockPinRules.Matches(launcher, dingTalk), "精确匹配不应命中启动器与真实进程");
    Assert(DockPinRules.MatchesLauncherStub(launcher, dingTalk), "名为 Launcher 的固定项应匹配其子目录里的真实进程");

    var items = DockItemComposer.Compose([launcher], [dingTalk]);
    Assert(items.Count == 1 && items[0].IsPinned && items[0].IsRunning, "启动器固定项应显示为运行中，且不再多出一个单独图标");

    var squirrel = new DockPinnedApp { DisplayName = "x", ExecutablePath = @"C:\Users\a\AppData\Local\X\x.exe" };
    Assert(DockPinRules.MatchesLauncherStub(squirrel, Group(@"C:\Users\a\AppData\Local\X\app-1.2.3\x.exe")), "同名 exe 在子目录应匹配");
    Assert(!DockPinRules.MatchesLauncherStub(squirrel, Group(@"C:\Users\a\AppData\Local\X\app-1.2.3\other.exe")), "非启动器且名字不同不应匹配");

    var excel = new DockPinnedApp { DisplayName = "Excel", ExecutablePath = @"C:\Program Files\Office\EXCEL.EXE" };
    Assert(!DockPinRules.MatchesLauncherStub(excel, Group(@"C:\Program Files\Office\WINWORD.EXE")), "同目录的另一个程序不应匹配");

    var cmd = new DockPinnedApp { DisplayName = "cmd Launcher", ExecutablePath = @"C:\Windows\System32\cmd.exe" };
    Assert(!DockPinRules.MatchesLauncherStub(cmd, Group(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe")), "Windows 目录下的固定项不应使用启动器匹配");

    var exact = new DockPinnedApp { DisplayName = "GRP", ExecutablePath = @"D:\App\GRP\main\current\GRP.exe" };
    var both = DockItemComposer.Compose([launcher, exact], [dingTalk]);
    Assert(both[1].IsRunning && !both[0].IsRunning, "精确固定项应优先于启动器匹配");
}

static void TestDockPinSteamWindowHost()
{
    static WindowGroup Group(string exe, string? appUserModelId = null, long handle = 1, uint pid = 100) =>
        WindowGrouping.Group([Window(handle, pid, "Steam", appUserModelId, exe)]).Single();

    static void AssertMerged(DockPinnedApp pin, WindowGroup group, string reason)
    {
        Assert(DockPinRules.MatchesLauncherStub(pin, group), $"{reason}：MatchesLauncherStub 应返回真");
        var items = DockItemComposer.Compose([pin], [group]);
        AssertEqual(1, items.Count, $"{reason}：Compose 应合并为单个条目");
        Assert(items[0].IsPinned && items[0].IsRunning, $"{reason}：合并条目应同时带固定项与运行状态");
        AssertEqual(group.Key, items[0].Group?.Key, $"{reason}：合并条目应认领对应窗口分组");
    }

    static void AssertNotMerged(DockPinnedApp pin, WindowGroup group, string reason)
    {
        Assert(!DockPinRules.MatchesLauncherStub(pin, group), $"{reason}：MatchesLauncherStub 应返回假");
        var items = DockItemComposer.Compose([pin], [group]);
        AssertEqual(2, items.Count, $"{reason}：Compose 应保持两个条目");
        Assert(items[0].IsPinned && items[0].Group is null, $"{reason}：固定项不应认领该窗口分组");
        Assert(!items[1].IsPinned && items[1].Group?.Key == group.Key, $"{reason}：窗口分组应单独留在运行区");
    }

    const string steamExe = @"C:\Program Files (x86)\Steam\steam.exe";
    const string win64Helper = @"C:\Program Files (x86)\Steam\bin\cef\cef.win64\steamwebhelper.exe";
    const string win7Helper = @"C:\Program Files (x86)\Steam\bin\cef\cef.win7x64\steamwebhelper.exe";

    var steamPin = new DockPinnedApp { DisplayName = "Steam", ExecutablePath = steamExe };

    // 应合并：win64、win7x64、窗口带 AUMID、其他目录与大小写不同。
    var win64Group = Group(win64Helper);
    AssertMerged(steamPin, win64Group, "固定 Steam 匹配 cef.win64 下的 steamwebhelper");
    AssertMerged(steamPin, Group(win7Helper), "固定 Steam 匹配 cef.win7x64 下的 steamwebhelper");

    var aumidHelperGroup = Group(win64Helper, appUserModelId: "Valve.Steam");
    Assert(aumidHelperGroup.Key.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase),
        "前置条件：带应用标识的窗口分组键应以 aumid: 开头");
    AssertMerged(steamPin, aumidHelperGroup, "窗口带应用标识、固定项无应用标识时应合并");

    var customSteamPin = new DockPinnedApp { DisplayName = "Steam", ExecutablePath = @"F:\steam\Steam.exe" };
    AssertMerged(customSteamPin, Group(@"F:\steam\bin\cef\cef.win64\SteamWebHelper.exe"),
        "安装路径与大小写不同时应合并");

    // 不应合并：固定项带 AUMID、辅助程序不在固定项目录之下、同目录下其他程序、未列入表的前缀程序。
    var steamPinWithAumid = new DockPinnedApp
    {
        DisplayName = "Steam",
        AppUserModelId = "Valve.Steam.Pinned",
        ExecutablePath = steamExe
    };
    AssertNotMerged(steamPinWithAumid, win64Group, "固定项带应用标识时不应合并");

    var otherDriveSteamPin = new DockPinnedApp { DisplayName = "Steam", ExecutablePath = @"C:\Games\Steam\steam.exe" };
    AssertNotMerged(otherDriveSteamPin, Group(@"D:\Other\bin\steamwebhelper.exe"),
        "steamwebhelper 不在固定项目录之下时不应合并");
    AssertNotMerged(otherDriveSteamPin, Group(@"C:\Games\Steam2\bin\steamwebhelper.exe"),
        "仅路径前缀相同但不在固定项目录之下时不应合并");

    AssertNotMerged(steamPin, Group(@"C:\Program Files (x86)\Steam\bin\gameoverlayui.exe"),
        "固定项目录下的 gameoverlayui 不应合并");
    AssertNotMerged(steamPin, Group(@"C:\Program Files (x86)\Steam\steamerrorreporter.exe"),
        "固定项目录下的 steamerrorreporter 不应合并");

    var keePassPin = new DockPinnedApp { DisplayName = "KeePass", ExecutablePath = @"D:\VaultClients\KeePass.exe" };
    AssertNotMerged(keePassPin, Group(@"D:\VaultClients\bin\KeePassXC.exe"),
        "未列入表的程序即使名字为前缀也不应合并");

    // steam.exe 自己有窗口分组时，固定项认领自己的分组，steamwebhelper 单独成项（两种顺序均成立）。
    var steamSelfGroup = Group(steamExe, handle: 1, pid: 100);
    var helperGroup = Group(win64Helper, handle: 2, pid: 101);
    WindowGroup[][] orders = [[steamSelfGroup, helperGroup], [helperGroup, steamSelfGroup]];
    foreach (var order in orders)
    {
        var withSelfWindow = DockItemComposer.Compose([steamPin], order);
        AssertEqual(2, withSelfWindow.Count, "steam 自身有窗口时应保持两个条目");
        Assert(withSelfWindow[0].IsPinned, "首项应为固定的 Steam");
        AssertEqual(steamSelfGroup.Key, withSelfWindow[0].Group?.Key, "固定的 Steam 应认领自身的窗口分组");
        Assert(!withSelfWindow[1].IsPinned, "steamwebhelper 分组应单独成项");
        AssertEqual(helperGroup.Key, withSelfWindow[1].Group?.Key, "单独成项的应为 steamwebhelper 分组");
    }

    // 同时固定 steam.exe 与 steamwebhelper.exe 时，窗口分组归 steamwebhelper 固定项。
    var helperPin = new DockPinnedApp { DisplayName = "Steam Helper", ExecutablePath = win64Helper };
    var bothPinned = DockItemComposer.Compose([steamPin, helperPin], [helperGroup]);
    AssertEqual(2, bothPinned.Count, "同时固定两者时应保持两个条目");
    Assert(bothPinned[0].IsPinned && bothPinned[0].Group is null, "steam 固定项不应抢占 steamwebhelper 固定项的分组");
    Assert(bothPinned[1].IsPinned && bothPinned[1].IsRunning, "steamwebhelper 固定项应显示运行中");
    AssertEqual(helperGroup.Key, bothPinned[1].Group?.Key, "窗口分组应归 steamwebhelper 固定项");

    // MatchesExecutablePath 不受此规则影响。
    Assert(!DockPinRules.MatchesExecutablePath(steamPin, win64Helper),
        "MatchesExecutablePath 对 steam.exe 与 steamwebhelper.exe 仍应返回假");
}

static void TestDockPinWpsWindowHost()
{
    const string root = @"D:\Program Files (x86)\Kingsoft\WPS Office";
    const string office = root + @"\12.1.0.15990\office6";
    const string writer = office + @"\wps.exe";
    var launcher = DockPinRules.CreateFromExecutable(root + @"\ksolaunch.exe")!;
    var other = DockPinRules.CreateFromExecutable(@"C:\Apps\Other.exe")!;
    var windows = WindowGrouping.Group([Window(1, 100, "WPS", "Kingsoft.WPS", writer)]);
    var items = DockItemComposer.Compose([launcher, other], windows);
    Assert(items.Count == 2 && items[0].Pinned == launcher && items[0].Group == windows[0]
        && items[0].IsRunning && !items[0].IsInRunningSection, "打开 WPS 后应只在固定位置亮点");
    var separated = DockItemComposer.Compose([launcher, other], windows, showRunningPinsSeparately: true);
    Assert(separated.Count == 2 && separated[1].Pinned == launcher && separated[1].IsInRunningSection,
        "开启移到运行区时 WPS 仍只显示一个图标");
    var pinnedWriter = DockPinRules.CreateFromExecutable(writer)!;
    var exact = DockItemComposer.Compose([launcher, pinnedWriter], windows);
    Assert(exact.Count == 2 && !exact[0].IsRunning && exact[1].Group == windows[0], "单独固定的文字程序优先");
    Assert(DockPinRules.SameApp(launcher, pinnedWriter)
        && DockItemComposer.Compose([], windows, hiddenApps: [launcher]).Count == 0, "隐藏与固定应使用相同的 WPS 归属");
    var background = new DockBackgroundPinMatcher([launcher]).MatchProcesses([new(writer, null)]);
    Assert(DockItemComposer.Compose([launcher], [], backgroundMatches: background).Single().IsRunningInBackground,
        "主程序转入后台后应保留 WPS 运行指示");
    Assert(!DockPinRules.MatchesExecutablePath(launcher, writer),
        "窗口归属不能扩大按启动器路径结束进程的范围");
    var unified = office + @"\wpsoffice.exe";
    var unifiedWindows = WindowGrouping.Group([Window(4, 103, "WPS Office", "Kingsoft.WPSOffice", unified)]);
    var unifiedItems = DockItemComposer.Compose([launcher, other], unifiedWindows);
    Assert(unifiedItems.Count == 2 && unifiedItems[0].Group == unifiedWindows[0] && unifiedItems[0].IsRunning,
        "WPS 统一主程序应合并到固定启动器");
    var unifiedSeparated = DockItemComposer.Compose([launcher, other], unifiedWindows, showRunningPinsSeparately: true);
    Assert(unifiedSeparated.Count == 2 && unifiedSeparated[1].Pinned == launcher && unifiedSeparated[1].IsInRunningSection,
        "WPS 统一主程序移到运行区后仍只显示一个图标");
    Assert(DockPinRules.SameApp(launcher, DockPinRules.CreateFromExecutable(unified)!)
        && DockItemComposer.Compose([], unifiedWindows, hiddenApps: [launcher]).Count == 0,
        "WPS 统一主程序的固定和隐藏使用相同归属");
    var unifiedBackground = new DockBackgroundPinMatcher([launcher]).MatchProcesses([new(unified, null)]);
    Assert(DockItemComposer.Compose([launcher], [], backgroundMatches: unifiedBackground).Single().IsRunningInBackground,
        "WPS 统一主程序转入后台后保留运行指示");
    Assert(!DockPinRules.MatchesExecutablePath(launcher, unified), "统一主程序匹配不能扩大结束进程的路径范围");
    foreach (var path in new[]
    {
        office + @"\et.exe", office + @"\wpp.exe", office + @"\wpscloudsvr.exe",
        root + @" 2\12.1.0.15990\office6\wps.exe", root + @"\Other\office6\wps.exe", root + @"\wps.exe",
        root + @" 2\12.1.0.15990\office6\wpsoffice.exe", root + @"\Other\office6\wpsoffice.exe", root + @"\wpsoffice.exe"
    })
    {
        Assert(!DockPinRules.SameApp(launcher, DockPinRules.CreateFromExecutable(path)!),
            $"WPS 主入口不能合并其他组件或安装目录：{path}");
    }
    launcher.Arguments = "/prometheus /fromksolaunch /from=startmenu";
    Assert(DockPinRules.MatchesLauncherStub(launcher, windows[0]), "WPS 统一入口应匹配主程序");
    launcher.Arguments = "/fromksolaunch /from=desktop /prometheus";
    Assert(DockPinRules.MatchesLauncherStub(launcher, windows[0]), "来源开关不应遮住后面的 WPS 主入口");
    launcher.Arguments = "/w";
    Assert(DockPinRules.MatchesLauncherStub(launcher, windows[0]), "未指定其他组件时应匹配 WPS 主程序");
    launcher.Arguments = "/other";
    Assert(!DockPinRules.MatchesLauncherStub(launcher, windows[0]), "未知启动目标不能认领 WPS 文字窗口");
    Assert(!DockPinRules.MatchesLauncherStub(launcher, unifiedWindows[0]), "未知启动目标不能认领 WPS 统一主程序");
    launcher.Arguments = "/wps /et";
    Assert(!DockPinRules.MatchesLauncherStub(launcher, windows[0]), "组件开关冲突时不应猜测窗口归属");
    launcher.Arguments = "/w /ET";
    Assert(!DockPinRules.MatchesLauncherStub(launcher, windows[0]), "表格快捷方式不能认领文字窗口");
    Assert(!DockPinRules.MatchesLauncherStub(launcher, unifiedWindows[0]), "表格快捷方式不能认领 WPS 统一主程序");
    Assert(DockPinRules.SameApp(launcher, DockPinRules.CreateFromExecutable(office + @"\et.exe")!),
        "指定表格组件的启动器仅匹配表格程序");
    launcher.Arguments = "/fromksolaunch /et /w";
    Assert(DockPinRules.SameApp(launcher, DockPinRules.CreateFromExecutable(office + @"\et.exe")!)
        && !DockPinRules.MatchesLauncherStub(launcher, windows[0]), "来源开关在前时仍应只匹配表格程序");
    var text = DockPinRules.Copy(launcher);
    text.Arguments = "/wps";
    var state = new DockState();
    Assert(!DockPinRules.SameApp(text, launcher) && DockPinRules.Pin(state, text) && DockPinRules.Pin(state, launcher),
        "同一路径上的 WPS 文字和表格应能分别固定");
    var duplicate = DockPinRules.Copy(launcher);
    duplicate.Arguments = "/w /ET";
    Assert(DockPinRules.SameApp(duplicate, launcher) && !DockPinRules.Pin(state, duplicate),
        "同一组件的不同来源应视为同一固定项");
    var sheets = office + @"\et.exe";
    var both = WindowGrouping.Group([Window(1, 100, "WPS", "Kingsoft.WPS", writer),
        Window(2, 101, "ET", "Kingsoft.ET", sheets)]);
    var components = DockItemComposer.Compose(state.PinnedApps, both);
    Assert(components.Count == 2 && components[0].Group?.Windows.Single().ExecutablePath == writer
        && components[1].Group?.Windows.Single().ExecutablePath == sheets, "同一启动器的两个组件应各自认领窗口");
    var matches = new DockBackgroundPinMatcher(state.PinnedApps).MatchProcesses([new(sheets, null)]);
    var idle = DockItemComposer.Compose(state.PinnedApps, [], backgroundMatches: matches);
    Assert(!idle[0].IsRunning && idle[1].IsRunningInBackground, "后台仅有表格时文字图标不应亮起");
    var shared = new RunningAppProcess(launcher.ExecutablePath, null);
    Assert(new DockBackgroundPinMatcher([launcher]).MatchProcesses([shared]).Count == 0
        && new DockBackgroundPinMatcher(state.PinnedApps).MatchProcesses([shared]).Count == 0,
        "共享启动器进程无法证明某个 WPS 组件正在后台运行");
    var splash = WindowGrouping.Group([Window(3, 102, "WPS", null, launcher.ExecutablePath!)]);
    Assert(!DockPinRules.Matches(launcher, splash[0]), "共享启动器窗口不能认领表格固定项");
    var custom = DockPinRules.Copy(launcher);
    custom.Arguments = "/other1";
    var variant = DockPinRules.Copy(custom);
    variant.Arguments = "/other2";
    Assert(!DockPinRules.SameApp(custom, variant) && DockPinRules.Pin(state, custom) && DockPinRules.Pin(state, variant)
        && !DockPinRules.Pin(state, DockPinRules.Copy(custom)) && !DockPinRules.MatchesLauncherStub(custom, windows[0]),
        "未知参数入口可分别固定，重复入口只保留一项且不猜测组件");
    duplicate.Arguments = "\"/et\" /from=\"WPS Office\"";
    Assert(DockPinRules.SameApp(duplicate, launcher) && DockPinRules.SameApp(duplicate, DockPinRules.CreateFromExecutable(sheets)!),
        "引号和来源参数中的空格不应改变 WPS 组件归属");
    var local = DockPinRules.CreateFromExecutable(office + @"\ksolaunch.exe")!;
    Assert(DockPinRules.MatchesLauncherStub(local, windows[0])
        && !DockPinRules.SameApp(local, DockPinRules.CreateFromExecutable(root + @"\12.2.0\office6\wps.exe")!),
        "组件目录内的启动器仅匹配该目录下的程序");
}

static void TestDockBounceRules()
{
    Assert(DockBounceRules.BounceCount(true, MotionLevel.Standard, true) == 3, "标准动画应弹跳 3 次");
    Assert(DockBounceRules.BounceCount(true, MotionLevel.Reduced, true) == 1, "减弱动画应只弹跳 1 次");
    Assert(DockBounceRules.BounceCount(true, MotionLevel.Off, true) == 0, "关闭动画不应弹跳");
    Assert(DockBounceRules.BounceCount(false, MotionLevel.Standard, true) == 0, "设置关闭时不应弹跳");
    Assert(DockBounceRules.BounceCount(true, MotionLevel.Standard, false) == 0, "系统动画关闭时不应弹跳");

    Assert(DockBounceRules.AmplitudeDip(10, MotionLevel.Standard) == DockBounceRules.MinAmplitudeDip, "小图标振幅应取下限");
    Assert(DockBounceRules.AmplitudeDip(200, MotionLevel.Standard) == DockBounceRules.MaxAmplitudeDip, "大图标振幅应取上限");
    Assert(
        DockBounceRules.AmplitudeDip(40, MotionLevel.Reduced) < DockBounceRules.AmplitudeDip(40, MotionLevel.Standard),
        "减弱动画的振幅应更小");

    var now = DateTimeOffset.UtcNow;
    Assert(DockBounceRules.IntervalElapsed(null, now), "从未弹跳过应允许");
    Assert(!DockBounceRules.IntervalElapsed(now - TimeSpan.FromSeconds(3), now), "间隔未到不应再次弹跳");
    Assert(DockBounceRules.IntervalElapsed(now - DockBounceRules.MinInterval, now), "间隔已到应允许");
    Assert(DockBounceRules.IntervalElapsed(now + TimeSpan.FromMinutes(1), now), "时钟回拨后应允许");
    Assert(!new DockState().BounceOnAttention, "弹跳提醒默认应关闭");

    // 老用户从 Schema v59 升级到 v60 时默认关闭弹跳提醒；升级后用户主动打开应持久化保留。
    var folder = Path.Combine(Path.GetTempPath(), $"BingLanDockBounce-{Guid.NewGuid():N}");
    try
    {
        var store = new LocalStateStore(folder);
        var legacy = new AppState();
        legacy.Dock.BounceOnAttention = true;
        store.Save(legacy);
        var raw = File.ReadAllText(store.StatePath)
            .Replace($"\"SchemaVersion\": {AppState.CurrentSchemaVersion}", "\"SchemaVersion\": 59", StringComparison.Ordinal);
        File.WriteAllText(store.StatePath, raw);

        var migrated = store.Load();
        AssertEqual(AppState.CurrentSchemaVersion, migrated.SchemaVersion, "v59 状态应迁移到当前 Schema");
        Assert(!migrated.Dock.BounceOnAttention, "v59 老用户升级后弹跳提醒应默认关闭");

        migrated.Dock.BounceOnAttention = true;
        store.Save(migrated);
        var reopened = store.Load();
        Assert(reopened.Dock.BounceOnAttention, "v60 用户主动开启弹跳提醒后重启应保持开启");
    }
    finally
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

static void TestDockAutoHideAlways()
{
    var state = new DockAutoHideState();
    var t0 = DateTimeOffset.UtcNow;
    Assert(!DockAutoHideState.TreatAsOverlapping(false, false), "未开启时无窗口重叠不应视为被遮挡");
    Assert(DockAutoHideState.TreatAsOverlapping(false, true), "未开启时窗口重叠仍视为被遮挡");
    Assert(DockAutoHideState.TreatAsOverlapping(true, false), "开启后无窗口重叠也应视为被遮挡");

    var idle = new DockAutoHideInput(
        DockAutoHideState.TreatAsOverlapping(true, false), false, false, false, false, false);
    Assert(!state.Update(idle, t0), "开启后应先经过隐藏延迟");
    Assert(state.Update(idle, t0 + DockAutoHideState.HideDelay), "开启后无窗口重叠也应在延迟后收起");
    Assert(!state.IsShown, "收起后应处于隐藏状态");

    var atEdge = new DockAutoHideInput(
        DockAutoHideState.TreatAsOverlapping(true, false), false, true, false, false, false);
    Assert(state.Update(atEdge, t0 + DockAutoHideState.HideDelay), "指针到屏幕边缘应唤出");
    Assert(state.IsShown, "唤出后应显示");
    var away = new DockAutoHideInput(
        DockAutoHideState.TreatAsOverlapping(true, false), false, false, false, false, false);
    Assert(!state.Update(away, t0 + DockAutoHideState.HideDelay), "指针离开后重新计时");
    Assert(
        state.Update(away, t0 + DockAutoHideState.HideDelay + DockAutoHideState.HideDelay),
        "指针离开一个延迟后应再次收起");
}

static void TestDockHandleRevealGrace()
{
    var t0 = DateTimeOffset.UtcNow;
    var deadline = DockAutoHideState.UpdateHandleRevealDeadline(
        DateTimeOffset.MinValue,
        t0,
        revealedFromHandle: true,
        pointerOverStrip: false,
        clearRequested: false);
    AssertEqual(t0 + TimeSpan.FromSeconds(1), deadline, "从把手唤出应保留一秒供指针移入 Dock");

    // 鼠标离开把手、正在移向正中 Dock：最大化窗口覆盖期间，宽限期内应保持显示。
    var state = new DockAutoHideState();
    var maximizedCovered = new DockAutoHideInput(
        WindowOverlapsDock: true,
        ForegroundIsFullScreen: false,
        PointerInRevealZone: false,
        PointerOverDock: false,
        InteractionActive: false,
        OverlapIsMaximizedWindow: true);
    Assert(state.Update(maximizedCovered, t0), "最大化覆盖时应先收起");
    Assert(!state.IsShown, "应已处于隐藏态");

    var tMid = t0 + TimeSpan.FromMilliseconds(500);
    deadline = DockAutoHideState.UpdateHandleRevealDeadline(
        deadline, tMid, revealedFromHandle: false, pointerOverStrip: false, clearRequested: false);
    Assert(tMid < deadline, "移动途中宽限尚未到期");
    var travellingToStrip = maximizedCovered with { InteractionActive = tMid < deadline };
    Assert(state.Update(travellingToStrip, tMid), "从把手唤出后的宽限期内正中 Dock 应保持展开");
    Assert(state.IsShown, "宽限期内正中 Dock 应保持显示");

    // 鼠标到达正中 Dock：宽限立即清零，之后离开正中 Dock 即可按常规规则收起。
    var tArrive = t0 + TimeSpan.FromMilliseconds(900);
    deadline = DockAutoHideState.UpdateHandleRevealDeadline(
        deadline, tArrive, revealedFromHandle: false, pointerOverStrip: true, clearRequested: false);
    AssertEqual(DateTimeOffset.MinValue, deadline, "指针到达正中 Dock 后应清除把手宽限");
    Assert(!state.Update(maximizedCovered with { PointerOverDock = true }, tArrive), "停在正中 Dock 上应保持显示");
    Assert(state.Update(maximizedCovered, tArrive + TimeSpan.FromMilliseconds(50)), "离开正中 Dock 后最大化覆盖应立即收起");

    // 真全屏或拖动把手请求清除时应立刻失效。
    var cleared = DockAutoHideState.UpdateHandleRevealDeadline(
        t0 + DockAutoHideState.HandleRevealGrace,
        tMid,
        revealedFromHandle: true,
        pointerOverStrip: false,
        clearRequested: true);
    AssertEqual(DateTimeOffset.MinValue, cleared, "全屏或拖动把手时应立即清除宽限");
}

static void TestDockGlassRules()
{
    // 自定义外观（如 #FFFFFF 96% -> A=245）不再被 0.24 压成 23% 灰雾。
    AssertEqual((byte)245, DockGlassRules.ComputeBackdropTintAlpha(245, fullTintOpacity: true),
        "自定义 Dock 应按完整不透明度着色，避免白色 96% 变成黑灰");
    AssertEqual((byte)59, DockGlassRules.ComputeBackdropTintAlpha(245, fullTintOpacity: false),
        "跟随卡片外观的默认 Dock 应保持 0.24 通透衰减");
    AssertEqual((byte)0, DockGlassRules.ComputeBackdropTintAlpha(0, fullTintOpacity: true),
        "零透明度保持 0");

    // 任一门控不满足（省电模式、关闭实时毛玻璃、Win10、关透明、高对比度、零透明）均应回退 WPF 半透明底。
    Assert(DockGlassRules.ShouldUseCompositionBackdrop(true, true, true, false, false, 200),
        "Win11 且未开省电、开启透明与毛玻璃时应启用原生合成背板");
    Assert(!DockGlassRules.ShouldUseCompositionBackdrop(true, true, true, batterySaverActive: true, false, 200),
        "笔记本省电模式下应自动回退半透明纯色，避免 HostBackdropBrush 发黑");
    Assert(!DockGlassRules.ShouldUseCompositionBackdrop(true, frostedGlassEnabled: false, true, false, false, 200),
        "关闭 Dock 实时毛玻璃开关时应回退半透明纯色");
    Assert(!DockGlassRules.ShouldUseCompositionBackdrop(isWindows11OrLater: false, true, true, false, false, 200),
        "Win10 不应启用 Win11 原生合成背板");
    Assert(!DockGlassRules.ShouldUseCompositionBackdrop(true, true, transparencyEnabled: false, false, false, 200),
        "系统透明效果关闭时应回退半透明纯色");
    Assert(!DockGlassRules.ShouldUseCompositionBackdrop(true, true, true, false, highContrastEnabled: true, 200),
        "高对比度下应回退系统色");
    Assert(!DockGlassRules.ShouldUseCompositionBackdrop(true, true, true, false, false, surfaceAlpha: 0),
        "无底板零透明时不启用合成背板");
    Assert(!DockGlassRules.ShouldUseCompositionBackdrop(true, true, true, false, false, surfaceAlpha: 1),
        "纯透明无底板占位色 #01FFFFFF（Alpha=1）不应启用磨砂合成背板");

    // 清透玻璃模式下跟随卡片外观应直接使用卡片玻璃浓度，与分组盒透明度一致。
    var lowDensityStyle = new DesktopStyleState { Glass = GlassMode.Light, GlassDensity = 0.30d };
    var clearGlassDock = new DockState { FollowCardLook = true, FrostedGlass = false };
    var frostedDock = new DockState { FollowCardLook = true, FrostedGlass = true };
    var clearSurface = DesktopStyleRules.Dock(lowDensityStyle, clearGlassDock).Surface;
    var frostedSurface = DesktopStyleRules.Dock(lowDensityStyle, frostedDock).Surface;
    Assert(clearSurface.StartsWith("#4C", StringComparison.OrdinalIgnoreCase),
        $"清透玻璃 Dock 跟随 30% 卡片浓度时应直接取 30% 不透明度，实际为 {clearSurface}");
    Assert(clearSurface != frostedSurface, "清透玻璃与磨砂玻璃在低卡片浓度下应有区分");

    // DockState.FrostedGlass 默认为 true 且可持久化关闭。
    var folder = Path.Combine(Path.GetTempPath(), $"BingLanDockFrosted-{Guid.NewGuid():N}");
    try
    {
        var store = new LocalStateStore(folder);
        var state = new AppState();
        Assert(state.Dock.FrostedGlass, "Dock 实时毛玻璃默认开启");
        Assert(!state.Dock.SegmentGroups, "默认布局不得改变");
        state.Dock.SegmentGroups = true;
        state.TopBar.ClockStyle = TopBarClockStyle.Activity;
        state.Dock.FrostedGlass = false;
        store.Save(state);
        var reloaded = store.Load();
        Assert(!reloaded.Dock.FrostedGlass, "关闭 Dock 实时毛玻璃后重载应保持关闭");
        Assert(reloaded.Dock.SegmentGroups && reloaded.TopBar.ClockStyle == TopBarClockStyle.Activity,
            "显式启用的分段和信息岛应正常持久化");
        var json = File.ReadAllText(store.StatePath)
            .Replace($"\"SchemaVersion\": {AppState.CurrentSchemaVersion}", "\"SchemaVersion\": 90", StringComparison.Ordinal);
        File.WriteAllText(store.StatePath, json);
        var legacy = store.Load();
        Assert(!legacy.Dock.SegmentGroups && legacy.SchemaVersion == AppState.CurrentSchemaVersion,
            "v90 升级保持完整底板，不隐式开启分段");
        Assert(TopBarRules.EffectiveClockStyle(legacy.TopBar) != TopBarClockStyle.Activity,
            "v90 中不识别的时钟枚举不得在升级后隐式开启信息岛");
        state.TopBar.ClockStyle = TopBarClockStyle.Compact;
        store.Save(state);
        File.WriteAllText(store.StatePath, File.ReadAllText(store.StatePath)
            .Replace($"\"SchemaVersion\": {AppState.CurrentSchemaVersion}", "\"SchemaVersion\": 90", StringComparison.Ordinal));
        Assert(TopBarRules.EffectiveClockStyle(store.Load().TopBar) == TopBarClockStyle.Compact,
            "旧版明确选择的时钟样式应保留");
    }
    finally
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

static void TestDockAutoHideDelay()
{
    var state = new DockAutoHideState();
    var t0 = DateTimeOffset.UtcNow;
    var overlapInput = new DockAutoHideInput(true, false, false, false, false, false);

    Assert(!state.Update(overlapInput, t0), "重叠发生瞬间不应立即隐藏");
    Assert(state.IsShown, "延迟期内应保持显示");

    Assert(
        !state.Update(overlapInput, t0 + DockAutoHideState.HideDelay - TimeSpan.FromMilliseconds(1)),
        "延迟结束前不应隐藏");
    Assert(state.IsShown, "延迟结束前应保持显示");

    Assert(
        state.Update(overlapInput, t0 + DockAutoHideState.HideDelay),
        "达到延迟阈值应隐藏且返回 true");
    Assert(!state.IsShown, "达到延迟后应处于隐藏状态");

    Assert(
        !state.Update(overlapInput, t0 + DockAutoHideState.HideDelay + TimeSpan.FromSeconds(1)),
        "已隐藏后重复满足重叠条件不应再次返回 true");
    Assert(!state.IsShown, "重复调用后应保持隐藏");
}

static void TestDockAutoHidePointerRevealResetsTimer()
{
    var state = new DockAutoHideState();
    var t0 = DateTimeOffset.UtcNow;
    var overlapInput = new DockAutoHideInput(true, false, false, false, false, false);
    state.Update(overlapInput, t0);

    var pointerInZone = t0 + TimeSpan.FromMilliseconds(300);
    Assert(
        !state.Update(new DockAutoHideInput(true, false, true, false, false, false), pointerInZone),
        "指针进入唤出区域时已处于显示状态不应报告变化");
    Assert(state.IsShown, "指针进入唤出区域应保持显示");

    var originalDeadline = t0 + DockAutoHideState.HideDelay + TimeSpan.FromMilliseconds(1);
    Assert(
        !state.Update(overlapInput, originalDeadline),
        "计时器被重置后原定延迟到达时不应隐藏");
    Assert(state.IsShown, "计时器被重置后原定延迟到达时应仍显示");

    // 计时器已在指针进入唤出区域时被清空；originalDeadline 处的重叠输入是重置后第一次
    // 令计时器重新起算的调用，因此新的隐藏时限应从 originalDeadline 起再等待一个 HideDelay。
    var beforeResetDeadline = originalDeadline + DockAutoHideState.HideDelay - TimeSpan.FromMilliseconds(1);
    Assert(!state.Update(overlapInput, beforeResetDeadline), "重新起算的延迟到达前不应隐藏");
    Assert(state.IsShown, "重新起算的延迟到达前应仍显示");

    var resetDeadline = originalDeadline + DockAutoHideState.HideDelay;
    Assert(state.Update(overlapInput, resetDeadline), "重置后重新起算的延迟到达应隐藏");
}

static void TestDockAutoHidePointerOverDockShowsImmediately()
{
    var state = new DockAutoHideState();
    var t0 = DateTimeOffset.UtcNow;
    state.Update(new DockAutoHideInput(true, false, false, false, false, false), t0);
    state.Update(new DockAutoHideInput(true, false, false, false, false, false), t0 + DockAutoHideState.HideDelay);
    Assert(!state.IsShown, "前置条件：延迟到达后应已隐藏");

    var t1 = t0 + DockAutoHideState.HideDelay + TimeSpan.FromSeconds(1);
    Assert(
        state.Update(new DockAutoHideInput(false, false, false, true, false, false), t1),
        "指针悬停在 Dock 上应立即显示");
    Assert(state.IsShown, "指针悬停在 Dock 上应处于显示状态");
}

static void TestDockRevealRules()
{
    var monitor = new PixelRect(0, 0, 1920, 1080);

    // 贴底 Dock：唤出区保持屏幕底部 2px 的窄条。
    var flush = new PixelRect(687, 1012, 1232, 1080);
    Assert(
        DockRevealRules.IsInRevealZone(960, 1079, flush, monitor, 2),
        "贴底 Dock 时屏幕底部 2px 应属于唤出区");
    Assert(
        !DockRevealRules.IsInRevealZone(960, 1076, flush, monitor, 2),
        "贴底 Dock 时边缘条上方不属于唤出区");
    Assert(
        !DockRevealRules.IsInRevealZone(400, 1079, flush, monitor, 2),
        "唤出区横向限制在 Dock 范围内");

    // 悬空 Dock（任务栏条、距底高度或让出残留）：Dock 底边到屏幕底都是唤出区，
    // 否则指针穿越空档时 Dock 会在 600ms 延迟后中途隐藏，图标点不到。
    var floating = new PixelRect(687, 944, 1232, 1012);
    Assert(
        DockRevealRules.IsInRevealZone(960, 1019, floating, monitor, 2),
        "悬空 Dock 下方空档应属于唤出区");
    Assert(
        DockRevealRules.IsInRevealZone(960, 1079, floating, monitor, 2),
        "悬空 Dock 时屏幕最底应属于唤出区");
    Assert(
        !DockRevealRules.IsInRevealZone(960, 1011, floating, monitor, 2),
        "Dock 矩形内部由悬停判定负责，不属于唤出区");
    Assert(
        !DockRevealRules.IsInRevealZone(600, 1079, floating, monitor, 2),
        "悬空 Dock 的唤出区同样限制横向范围");

    // 防御：零或负深度按 1px 处理；Dock 底边超出屏幕时钳回边缘条。
    Assert(
        !DockRevealRules.IsInRevealZone(960, 1075, flush, monitor, 0),
        "深度 0 应按 1px 边缘条处理");
    var overhang = new PixelRect(687, 1012, 1232, 1090);
    Assert(
        DockRevealRules.IsInRevealZone(960, 1079, overhang, monitor, 2),
        "底边超出屏幕的 Dock 仍应保留边缘条唤出区");

    // 原生任务栏常显时底边被占用：碰到任务栏不唤出 Dock；有把手时用把手，“只用底边”不显示把手、只认屏幕最底部窄条。
    var taskbarVisible = new PixelRect(0, 0, 1920, 1032);
    var taskbarHidden = new PixelRect(0, 0, 1920, 1080);
    Assert(!DockRevealRules.IsBottomEdgeFree(taskbarVisible, monitor), "任务栏常显时底边应视为被占用");
    Assert(DockRevealRules.IsBottomEdgeFree(taskbarHidden, monitor), "任务栏自动隐藏时底边应可用");
    AssertEqual(DockEdgeReveal.Zone, DockRevealRules.EdgeReveal(DockRevealMode.EdgeAndHandle, true), "默认应从底边唤出");
    AssertEqual(DockEdgeReveal.None, DockRevealRules.EdgeReveal(DockRevealMode.EdgeAndHandle, false), "默认模式下碰到常显任务栏不应唤出");
    AssertEqual(DockEdgeReveal.None, DockRevealRules.EdgeReveal(DockRevealMode.HandleOnly, true), "只用把手时底边不唤出");
    AssertEqual(DockEdgeReveal.Zone, DockRevealRules.EdgeReveal(DockRevealMode.EdgeOnly, true), "只用底边时从底边唤出");
    AssertEqual(DockEdgeReveal.EdgeStrip, DockRevealRules.EdgeReveal(DockRevealMode.EdgeOnly, false),
        "只用底边且任务栏常显时只认屏幕最底部窄条");
    Assert(DockRevealRules.UsesHandle(DockRevealMode.EdgeAndHandle), "默认应显示把手");
    Assert(DockRevealRules.UsesHandle(DockRevealMode.HandleOnly), "只用把手时显示把手");
    Assert(!DockRevealRules.UsesHandle(DockRevealMode.EdgeOnly), "只用底边时无论任务栏是否常显都不显示把手");

    // 窄条：Dock 悬在任务栏上方时，任务栏中部不算唤出区，屏幕最底部 2px 才算。
    var aboveTaskbar = new PixelRect(687, 940, 1232, 1004);
    var strip = aboveTaskbar with { Bottom = monitor.Bottom };
    Assert(!DockRevealRules.IsInRevealZone(960, 1050, strip, monitor, 2), "任务栏中部不应唤出");
    Assert(DockRevealRules.IsInRevealZone(960, 1079, strip, monitor, 2), "屏幕最底部窄条应唤出");
}

static void TestDockAutoHideFullScreenHidesImmediately()
{
    var state = new DockAutoHideState();
    Assert(
        state.Update(new DockAutoHideInput(false, true, true, false, false, false), DateTimeOffset.UtcNow),
        "全屏前台窗口即使指针在唤出区域也应立即隐藏");
    Assert(!state.IsShown, "全屏前台窗口应隐藏 Dock");
}

static void TestDockAutoHideFullScreenOverridesInteraction()
{
    var state = new DockAutoHideState();
    var t0 = DateTimeOffset.UtcNow;
    Assert(
        state.Update(new DockAutoHideInput(false, true, false, true, true, false), t0),
        "菜单或拖动进行中出现全屏窗口时也应隐藏 Dock");
    Assert(!state.IsShown, "全屏窗口在前台时 Dock 应保持隐藏");

    Assert(
        state.Update(new DockAutoHideInput(false, false, false, false, true, false), t0 + TimeSpan.FromSeconds(1)),
        "全屏结束后进行中的交互应让 Dock 重新显示");
    Assert(state.IsShown, "全屏结束后 Dock 应显示");
}

static void TestShellSurfaceWindows()
{
    const string desktop = "WorkerW";
    const string overflow = "NotifyIconOverflowWindow";
    var buffer = (overflow + "Tail").ToCharArray();
    Assert(ShellSurfaceWindows.IsTaskbarPopup(buffer.AsSpan(0, overflow.Length))
        && !ShellSurfaceWindows.IsTaskbarPopup(buffer.AsSpan()), "传统托盘类名只匹配当前窗口返回的完整字符");
    desktop.AsSpan().CopyTo(buffer);
    Assert(ShellSurfaceWindows.IsShellSurface(buffer.AsSpan(0, desktop.Length))
        && !ShellSurfaceWindows.IsShellSurface(buffer.AsSpan())
        && !ShellSurfaceWindows.IsShellSurface(ReadOnlySpan<char>.Empty), "桌面类名判断应忽略缓冲区中剩余的字符");

    foreach (var className in new[] { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Shell_OOBEProxy" })
    {
        Assert(ShellSurfaceWindows.IsShellSurface(className), $"{className} 不应被当作全屏应用");
    }

    foreach (var className in new[] { "Chrome_WidgetWin_1", "CabinetWClass", "UnityWndClass", "" })
    {
        Assert(!ShellSurfaceWindows.IsShellSurface(className), $"{className} 应参与全屏判断");
    }
}

static void TestDockStateV12Migration()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-dock-migration-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);
        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 12,
              "TodoWidgets": [],
              "NoteWidgets": [],
              "InformationWidgets": [],
              "FileBoxes": []
            }
            """);

        var migrated = store.Load();
        var dock = migrated.Dock;
        AssertEqual(AppState.CurrentSchemaVersion, migrated.SchemaVersion, "v12 状态未迁移到当前 Schema");
        Assert(!dock.IsEnabled, "迁移后 Dock 默认不应启用");
        AssertEqual(
            DockVisibilityMode.ReserveWorkArea,
            dock.VisibilityMode,
            "迁移后可见性模式应为保留工作区");
        AssertEqual(0, dock.PinnedApps.Count, "迁移后不应凭空产生固定项");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestDockStateV24Migration()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-dock-v24-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);
        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 24,
              "TodoWidgets": [],
              "NoteWidgets": [],
              "InformationWidgets": [],
              "FileBoxes": [],
              "Dock": {
                "IsEnabled": true,
                "VisibilityMode": 1,
                "IconSize": 48
              }
            }
            """);

        var migrated = store.Load();
        var dock = migrated.Dock;
        AssertEqual(AppState.CurrentSchemaVersion, migrated.SchemaVersion, "v24 状态未迁移到当前 Schema");
        Assert(dock.IsEnabled, "迁移后 Dock 启用状态未保留");
        AssertEqual(DockVisibilityMode.SmartHide, dock.VisibilityMode, "迁移后可见性模式未保留");
        AssertEqual(48d, dock.IconSize, "迁移后图标大小未保留");
        AssertEqual(5d, dock.InnerPaddingDip, "缺少内边距的旧配置应保留每侧 5 DIP");
        Assert(!dock.FlushWithMaximizedWindows, "旧配置默认在窗口与 Dock 之间保留间距");
        AssertEqual(DockState.DefaultBottomGapDip, dock.BottomGapDip, "迁移后距底高度应为默认值");
        Assert(!dock.ReleaseWhenMaximized, "迁移后最大化让出应为关闭");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestDockStateV25Migration()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-dock-v25-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);
        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 25,
              "TodoWidgets": [],
              "NoteWidgets": [],
              "InformationWidgets": [],
              "FileBoxes": [],
              "Dock": {
                "IsEnabled": true,
                "BottomGapDip": 44
              }
            }
            """);

        var migrated = store.Load();
        var dock = migrated.Dock;
        AssertEqual(AppState.CurrentSchemaVersion, migrated.SchemaVersion, "v25 状态未迁移到当前 Schema");
        Assert(dock.IsEnabled, "迁移后 Dock 启用状态未保留");
        AssertEqual(44d, dock.BottomGapDip, "迁移后距底高度未保留");
        Assert(
            dock.HiddenHandleLeftDip is null && dock.HiddenHandleTopDip is null,
            "v25 状态没有把手位置，迁移后应保持默认角位");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestStartMenuMigration()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-start-migration-{Guid.NewGuid():N}");
    try
    {
        Directory.CreateDirectory(temp);
        var store = new LocalStateStore(temp);
        File.WriteAllText(store.StatePath, """
            { "SchemaVersion": 31, "Dock": { "IsEnabled": true, "IconSize": 48,
              "PinnedApps": [{ "DisplayName": "应用", "ExecutablePath": "C:\\Apps\\Example.exe" }] },
              "OnboardingCompleted": true }
            """);
        var state = store.Load();
        AssertEqual(AppState.CurrentSchemaVersion, state.SchemaVersion, "应迁移到当前结构");
        Assert(state.Dock.ShowStartMenuButton, "开始菜单入口默认开启");
        Assert(state.Dock.ShowLauncherButton, "旧版本数据中没有的启动面板入口默认开启");
        Assert(state.Dock.ShowDesktopButton, "旧版本数据中没有的“显示桌面”按钮默认开启");
        Assert(!state.Dock.ShowTaskViewButton, "旧配置的任务视图按钮应默认关闭");
        Assert(!state.Dock.ShowRecentWindowsButton, "升级不应自动开启最近窗口");
        Assert(!state.Dock.ShowQuickSettingsButton, "旧配置的快速设置按钮应默认关闭");
        Assert(!state.Dock.ShowControlCenterButton && state.Dock.ControlCenterLargeTiles is null, "旧配置升级后不出现控制中心按钮，磁贴用默认布局");
        Assert(!state.Dock.ControlCenterOnLeft, "旧配置控制中心保留右端位置");
        Assert(!state.Dock.ShowTrayClockWidget && DockWidgetRules.InfoWidgetCount(state.Dock) == 0,
            "旧配置升级后不出现 Dock 小组件");
        Assert(state.Dock.ReleaseForBackgroundMaximizedWindow, "没有后台最大化设置的配置应使用默认开启");
        Assert(!state.Dock.ShowRunningPinsSeparately, "旧配置应保留固定应用在原位亮点的布局");
        AssertEqual(DockRevealMode.EdgeAndHandle, state.Dock.RevealMode, "旧版本迁移后唤出方式应为底边和把手");
        AssertEqual(48d, state.Dock.IconSize, "图标大小应保留");
        AssertEqual("C:\\Apps\\Example.exe", state.Dock.PinnedApps.Single().ExecutablePath!, "应用绑定应保留");
        Assert(state.OnboardingCompleted, "升级不应触发首次引导");
    }
    finally
    {
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
    }
}

static void TestDockStateRoundTrip()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-dock-roundtrip-{Guid.NewGuid():N}");
    try
    {
        var store = new LocalStateStore(temp);
        var state = LocalStateStore.CreateDefault();
        state.Dock.IsEnabled = true;
        state.Dock.ShowStartMenuButton = false;
        state.Dock.ShowLauncherButton = false;
        state.Dock.ShowDesktopButton = false;
        state.Dock.ShowTaskViewButton = true;
        state.Dock.ShowRecentWindowsButton = true;
        state.Dock.ShowQuickSettingsButton = true;
        state.Dock.ShowControlCenterButton = true;
        state.Dock.ControlCenterOnLeft = true;
        state.Dock.ShowClockWidget = true;
        state.Dock.ShowWeatherWidget = true;
        state.Dock.ShowNetSpeedWidget = true;
        DockControlCenterRules.Remove(state.Dock, DockControlCenterRules.Bluetooth);
        state.Dock.ShowRunningPinsSeparately = true;
        state.Dock.MonitorDeviceName = @"\\.\DISPLAY1";
        state.Dock.VisibilityMode = DockVisibilityMode.SmartHide;
        state.Dock.InnerPaddingDip = 0;
        state.Dock.BottomGapDip = 52;
        state.Dock.FlushWithMaximizedWindows = true;
        state.Dock.ReleaseWhenMaximized = true;
        state.Dock.ReleaseForBackgroundMaximizedWindow = false;
        state.Dock.RevealMode = DockRevealMode.EdgeOnly;
        state.Dock.HiddenHandleLeftDip = 120;
        state.Dock.HiddenHandleTopDip = 88;
        state.Dock.PinnedApps.Add(new DockPinnedApp
        {
            DisplayName = "Edge",
            AppUserModelId = "Microsoft.Edge.Stable"
        });
        state.Dock.PinnedApps.Add(new DockPinnedApp
        {
            DisplayName = "记事本",
            ExecutablePath = @"C:\Windows\System32\notepad.exe"
        });

        state.Dock.HiddenApps.Add(new DockPinnedApp
        {
            DisplayName = "Metrik",
            ExecutablePath = @"C:\Tools\metrik.exe"
        });

        store.Save(state);
        var loaded = store.Load();
        Assert(!loaded.Dock.ShowStartMenuButton, "关闭开始菜单入口的个人设置应保留");
        Assert(!loaded.Dock.ShowLauncherButton, "关闭启动面板入口的个人设置应保留");
        Assert(!loaded.Dock.ShowDesktopButton, "关闭“显示桌面”按钮的个人设置应保留");
        Assert(loaded.Dock.ShowTaskViewButton, "开启任务视图按钮的个人设置应保留");
        Assert(loaded.Dock.ShowRecentWindowsButton, "最近窗口按钮应保留本机设置");
        Assert(loaded.Dock.ShowQuickSettingsButton, "开启快速设置按钮的个人设置应保留");
        Assert(loaded.Dock.ShowControlCenterButton, "开启控制中心按钮的个人设置应保留");
        Assert(loaded.Dock.ControlCenterOnLeft, "控制中心左端位置应保存并恢复");
        Assert(loaded.Dock.ShowClockWidget && loaded.Dock.ShowWeatherWidget
            && loaded.Dock.ShowNetSpeedWidget && !loaded.Dock.ShowDateWidget && !loaded.Dock.ShowCpuWidget, "开启的 Dock 小组件应保留");
        AssertEqual("wifi,volume,shutdown-timer", string.Join(",", loaded.Dock.ControlCenterLargeTiles!), "控制中心磁贴布局应保留");
        Assert(loaded.Dock.ShowRunningPinsSeparately, "运行中的固定应用分组应保留");
        var theme = ThemeRules.Export(loaded, "测试", new ThemeArea(0, 0, 1920, 1040), new Version(0, 1, 0));
        var themeJson = System.Text.Json.JsonSerializer.Serialize(theme);
        Assert(!themeJson.Contains(nameof(DockState.ShowRunningPinsSeparately), StringComparison.Ordinal),
            "运行中的固定应用分组是本机设置，不进入主题包");
        Assert(!themeJson.Contains(nameof(DockState.ShowQuickSettingsButton), StringComparison.Ordinal)
            && !themeJson.Contains(nameof(DockState.FlushWithMaximizedWindows), StringComparison.Ordinal)
            && !themeJson.Contains(nameof(DockState.ReleaseForBackgroundMaximizedWindow), StringComparison.Ordinal)
            && !themeJson.Contains(nameof(DockState.ShowControlCenterButton), StringComparison.Ordinal)
            && !themeJson.Contains(nameof(DockState.ControlCenterOnLeft), StringComparison.Ordinal)
            && !themeJson.Contains(nameof(DockState.ControlCenterLargeTiles), StringComparison.Ordinal)
            && !themeJson.Contains(nameof(DockState.ShowTrayClockWidget), StringComparison.Ordinal)
            && !themeJson.Contains(nameof(DockState.ShowClockWidget), StringComparison.Ordinal)
            && !themeJson.Contains(nameof(DockState.ShowDateWidget), StringComparison.Ordinal)
            && !themeJson.Contains(nameof(DockState.ShowWeatherWidget), StringComparison.Ordinal)
            && !themeJson.Contains(nameof(DockState.ShowNetSpeedWidget), StringComparison.Ordinal),
            "快速设置按钮和后台最大化让出是本机设置，不进入主题包");

        Assert(loaded.Dock.IsEnabled, "Dock 启用状态未保留");
        AssertEqual(@"\\.\DISPLAY1", loaded.Dock.MonitorDeviceName, "显示器名称未保留");
        AssertEqual(DockVisibilityMode.SmartHide, loaded.Dock.VisibilityMode, "可见性模式未保留");
        AssertEqual(0d, loaded.Dock.InnerPaddingDip, "重启后应保留零内边距");
        AssertEqual(52d, loaded.Dock.BottomGapDip, "距底高度未保留");
        Assert(loaded.Dock.FlushWithMaximizedWindows, "重启后应保留贴合最大化窗口设置");
        Assert(loaded.Dock.ReleaseWhenMaximized, "最大化让出开关未保留");
        Assert(!loaded.Dock.ReleaseForBackgroundMaximizedWindow, "关闭后台最大化让出的个人设置应保留");
        AssertEqual(DockRevealMode.EdgeOnly, loaded.Dock.RevealMode, "唤出方式未保留");
        AssertEqual(120d, loaded.Dock.HiddenHandleLeftDip, "把手横坐标未保留");
        AssertEqual(88d, loaded.Dock.HiddenHandleTopDip, "把手纵坐标未保留");
        AssertEqual(2, loaded.Dock.PinnedApps.Count, "固定项数量未保留");
        AssertEqual("Edge", loaded.Dock.PinnedApps[0].DisplayName, "第一个固定项顺序或名称未保留");
        AssertEqual("Microsoft.Edge.Stable", loaded.Dock.PinnedApps[0].AppUserModelId, "AUMID 固定项未保留");
        AssertEqual("记事本", loaded.Dock.PinnedApps[1].DisplayName, "第二个固定项顺序或名称未保留");
        AssertEqual(
            Path.GetFullPath(@"C:\Windows\System32\notepad.exe"),
            loaded.Dock.PinnedApps[1].ExecutablePath,
            "可执行文件固定项未保留");
        AssertEqual(1, loaded.Dock.HiddenApps.Count, "隐藏的应用未保留");
        AssertEqual("Metrik", loaded.Dock.HiddenApps[0].DisplayName, "隐藏应用名称未保留");
    }
    finally
    {
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, true);
        }
    }
}

static void TestDockStateDuplicatePinsDeduped()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-dock-dedupe-{Guid.NewGuid():N}");
    try
    {
        var store = new LocalStateStore(temp);
        var state = LocalStateStore.CreateDefault();
        state.Dock.PinnedApps.Add(new DockPinnedApp
        {
            DisplayName = "Edge",
            AppUserModelId = "Microsoft.Edge.Stable"
        });
        state.Dock.PinnedApps.Add(new DockPinnedApp
        {
            DisplayName = "Edge 副本",
            AppUserModelId = "microsoft.edge.stable"
        });

        store.Save(state);
        var loaded = store.Load();

        AssertEqual(1, loaded.Dock.PinnedApps.Count, "大小写不同的重复固定项未去重");
        AssertEqual("Edge", loaded.Dock.PinnedApps[0].DisplayName, "去重后应保留先出现的固定项");
    }
    finally
    {
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, true);
        }
    }
}

static TMessage Single<TMessage>(IReadOnlyList<TMessage> messages)
{
    AssertEqual(1, messages.Count, "应恰好产生一条消息");
    return messages[0];
}

static void TestFirstSeenOrder()
{
    var browser = Window(1, 10, "浏览器", null, @"C:\Apps\Browser.exe");
    var editor = Window(2, 20, "编辑器", null, @"C:\Apps\Editor.exe");
    var chat = Window(3, 30, "聊天", null, @"C:\Apps\Chat.exe");
    var first = WindowGrouping.OrderByFirstSeen(WindowGrouping.Group([browser, editor]), []);
    var order = first.Select(group => group.Key).ToArray();

    // Activating the editor moves it to the top of the z-order and a new app appears.
    var reordered = WindowGrouping.OrderByFirstSeen(
        WindowGrouping.Group([chat, editor, browser]),
        order);
    AssertEqual(3, reordered.Count, "应保留全部运行分组");
    AssertEqual(WindowGrouping.IdentityKey(browser), reordered[0].Key, "已出现的应用不应因激活而换位");
    AssertEqual(WindowGrouping.IdentityKey(editor), reordered[1].Key, "已出现的应用应保持原顺序");
    AssertEqual(WindowGrouping.IdentityKey(chat), reordered[2].Key, "新出现的应用应追加到末尾");

    var closed = WindowGrouping.OrderByFirstSeen(
        WindowGrouping.Group([chat, browser]),
        reordered.Select(group => group.Key).ToArray());
    AssertEqual(WindowGrouping.IdentityKey(browser), closed[0].Key, "关闭应用后其余应用顺序不变");
    AssertEqual(WindowGrouping.IdentityKey(chat), closed[1].Key, "关闭应用后其余应用顺序不变");
}

static TrackedWindow Window(
    long handle,
    uint processId,
    string title,
    string? appUserModelId,
    string? executablePath,
    bool isForeground = false) =>
    new((nint)handle, processId, title, appUserModelId, executablePath, isForeground, false);

static void TestPathPins()
{
    var folder = DockPinRules.CreateFromPath(@"C:\Work\Reports\");
    var sameFolder = DockPinRules.CreateFromPath(@"c:/work/reports");
    var file = DockPinRules.CreateFromPath(@"C:\Work\报告.docx");
    var root = DockPinRules.CreateFromPath(@"C:\");
    Assert(folder is not null && sameFolder is not null && file is not null && root is not null, "路径应可创建固定项");
    AssertEqual(@"C:\Work\Reports", folder!.TargetPath, "文件夹路径应去掉末尾分隔符");
    AssertEqual("Reports", folder.DisplayName, "文件夹显示名应为文件夹名");
    AssertEqual("报告.docx", file!.DisplayName, "文件显示名应保留扩展名");
    AssertEqual(@"C:\", root!.TargetPath, "盘符根目录应保留分隔符");
    Assert(DockPinRules.IsPathPin(folder) && !DockPinRules.IsPathPin(new DockPinnedApp { ExecutablePath = @"C:\A.exe" }),
        "应区分路径固定项与应用固定项");
    Assert(DockPinRules.CreateFromPath("  ") is null, "空路径不应创建固定项");

    var state = new DockState();
    Assert(DockPinRules.Pin(state, folder), "文件夹应可固定");
    Assert(!DockPinRules.Pin(state, sameFolder!), "大小写或分隔符不同的同一文件夹应去重");
    Assert(DockPinRules.Pin(state, file), "文件应可固定");
    AssertEqual(2, state.PinnedApps.Count, "固定项数量错误");
    Assert(DockPinRules.Move(state, DockPinRules.IdentityKey(file), 0), "路径固定项应可排序");
    AssertEqual(0, state.PinnedApps.IndexOf(file), "排序后位置错误");

    // Explorer windows (and the program that opens a file) never attach to path pins.
    var explorer = Window(1, 10, "Reports", null, @"C:\Windows\explorer.exe");
    var editor = Window(2, 20, "报告", null, @"C:\Apps\Editor.exe");
    var groups = WindowGrouping.Group([explorer, editor]);
    var items = DockItemComposer.Compose(state.PinnedApps, groups);
    AssertEqual(4, items.Count, "路径固定项不应吸收运行窗口");
    Assert(items.Take(2).All(item => item.Group is null && item.IsPinned), "路径固定项应保持未运行状态");
    Assert(groups.All(group => !DockPinRules.Matches(folder, group)), "路径固定项不应匹配任何分组");

    Assert(DockPinRules.Unpin(state, DockPinRules.IdentityKey(folder)), "路径固定项应可移除");
    AssertEqual(1, state.PinnedApps.Count, "移除后数量错误");
}

static void TestPathPinsPersistAndStayOutOfThemes()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-dock-pathpin-{Guid.NewGuid():N}");
    try
    {
        var store = new LocalStateStore(temp);
        var state = LocalStateStore.CreateDefault();
        state.Dock.PinnedApps.Add(DockPinRules.CreateFromPath(@"C:\Work\Reports")!);
        state.Dock.PinnedApps.Add(new DockPinnedApp { DisplayName = "记事本", ExecutablePath = @"C:\Windows\System32\notepad.exe" });
        state.Dock.PinnedApps.Add(DockPinRules.CreateFromPath(@"C:\Work\报告.docx")!);
        var recycleBin = DockPinRules.CreateFromSystemPlace("::{645ff040-5081-101b-9f08-00aa002f954e}");
        var computer = DockPinRules.CreateFromSystemPlace(QuickPlaceRules.ComputerTarget);
        Assert(recycleBin is not null && computer is not null, "应支持回收站和此电脑系统入口");
        Assert(!DockPinRules.IsSystemPlace("shell:AppsFolder"), "应仅识别支持的系统入口");
        Assert(DockPinRules.Pin(state.Dock, recycleBin!), "回收站应可固定");
        Assert(!DockPinRules.Pin(state.Dock, DockPinRules.CreateFromSystemPlace(QuickPlaceRules.RecycleBinTarget)!),
            "拖入和选取的回收站应共用固定标识");
        Assert(DockPinRules.Pin(state.Dock, computer!), "此电脑应可固定");
        store.Save(state);
        var loaded = store.Load();
        AssertEqual(5, loaded.Dock.PinnedApps.Count, "路径和系统位置固定项未保留");
        AssertEqual(@"C:\Work\Reports", loaded.Dock.PinnedApps[0].TargetPath, "文件夹路径未保留");
        Assert(DockPinRules.IsPathPin(loaded.Dock.PinnedApps[2]), "文件固定项未保留");
        AssertEqual("报告.docx", loaded.Dock.PinnedApps[2].DisplayName, "文件显示名未保留");
        AssertEqual(QuickPlaceRules.RecycleBinTarget, loaded.Dock.PinnedApps[3].TargetPath, "回收站目标未保留");
        AssertEqual(QuickPlaceRules.ComputerTarget, loaded.Dock.PinnedApps[4].TargetPath, "此电脑目标未保留");
        var explorer = Window(1, 10, "资源管理器", null, @"C:\Windows\explorer.exe");
        var explorerGroup = WindowGrouping.Group([explorer]).Single();
        Assert(!DockPinRules.Matches(loaded.Dock.PinnedApps[3], explorerGroup), "回收站不应吸收资源管理器窗口");

        var package = ThemeRules.Export(loaded, "测试", new ThemeArea(0, 0, 1920, 1040), new Version(0, 1, 0));
        AssertEqual(1, package.Bindings.Apps.Count, "主题只应包含应用固定项");
        var json = System.Text.Json.JsonSerializer.Serialize(package);
        Assert(!json.Contains("Reports") && !json.Contains("报告") && !json.Contains("Work")
            && !json.Contains(QuickPlaceRules.RecycleBinTarget) && !json.Contains(QuickPlaceRules.ComputerTarget),
            "主题导出不应含文件夹、文件或系统位置固定项");
    }
    finally
    {
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, true);
        }
    }
}

static void TestDockForegroundRules()
{
    Assert(
        DockForegroundRules.EffectiveForeground(40, 40, 30) == 30,
        "总览卡或独立托盘持有前台时应评估借用前的原窗口");
    Assert(
        DockForegroundRules.EffectiveForeground(50, 40, 30) == 50,
        "从独立托盘打开其他应用后，应立即评估新的前台窗口");
    Assert(
        DockForegroundRules.EffectiveForeground(50, 0, 30) == 50,
        "没有会话持有者时不替换");
    Assert(
        DockForegroundRules.EffectiveForeground(40, 40, 0) == 40,
        "没有借用前的窗口时不替换");
}

static void TestDockFileDropCanOpenFilesAndDecide()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-dock-drop-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var sampleFile = Path.Combine(temp, "notes.txt");
        File.WriteAllText(sampleFile, "hello");

        var pinnedExe = new DockPinnedApp
        {
            DisplayName = "Photoshop",
            ExecutablePath = @"C:\Apps\Photoshop.exe"
        };
        var pinnedAumid = new DockPinnedApp
        {
            DisplayName = "Photos",
            AppUserModelId = "Microsoft.Windows.Photos_8wekyb3d8bbwe!App"
        };
        var pinnedFrameHostOnly = new DockPinnedApp
        {
            DisplayName = "宿主",
            ExecutablePath = @"C:\Windows\System32\ApplicationFrameHost.exe"
        };
        var pinnedFolder = DockPinRules.CreateFromPath(temp, "临时目录")!;
        var pinnedFile = DockPinRules.CreateFromPath(sampleFile, "笔记")!;

        var runningExeWindow = Window(10, 100, "画布", null, @"C:\Apps\Gimp.exe");
        var runningUwpWindow = Window(
            11,
            200,
            "计算器",
            "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
            @"C:\Windows\System32\ApplicationFrameHost.exe");
        var bareFrameHostWindow = Window(
            12,
            300,
            "未知宿主",
            null,
            @"C:\Windows\System32\ApplicationFrameHost.exe");

        var items = DockItemComposer.Compose(
            [pinnedExe, pinnedAumid, pinnedFolder, pinnedFile],
            WindowGrouping.Group([runningExeWindow, runningUwpWindow]));

        var psItem = items[0];
        var photosItem = items[1];
        var folderItem = items[2];
        var fileItem = items[3];
        var gimpItem = items[4];
        var calcItem = items[5];
        var barePinnedHostItem = DockItemComposer.Compose([pinnedFrameHostOnly], [])[0];
        var bareRunningHostItem = DockItemComposer.Compose(
            [],
            WindowGrouping.Group([bareFrameHostWindow]))[0];

        Assert(!DockFileDropRules.CanOpenFiles(null), "空目标（空白区域或功能按钮）不可作为打开目标");
        Assert(DockFileDropRules.CanOpenFiles(psItem), "固定桌面应用可接收拖拽文件打开");
        Assert(DockFileDropRules.CanOpenFiles(photosItem), "固定商店应用（AUMID）可接收拖拽文件打开");
        Assert(!DockFileDropRules.CanOpenFiles(barePinnedHostItem), "仅有 ApplicationFrameHost 而无 AUMID 的固定项不能打开文件");
        Assert(!DockFileDropRules.CanOpenFiles(folderItem), "固定文件夹不能接收拖拽文件打开");
        Assert(!DockFileDropRules.CanOpenFiles(fileItem), "固定文件不能接收拖拽文件打开");
        Assert(DockFileDropRules.CanOpenFiles(gimpItem), "仅运行中的桌面应用可接收拖拽文件打开");
        Assert(DockFileDropRules.CanOpenFiles(calcItem), "运行中的商店应用有 AUMID 时可接收拖拽文件打开");
        Assert(!DockFileDropRules.CanOpenFiles(bareRunningHostItem), "无 AUMID 的 ApplicationFrameHost 运行分组不能打开文件");

        var imageDrop = new DroppedPathInfo(@"C:\Pics\hero.psd", @"C:\Pics\hero.psd", false, false);
        var shortcutToImage = new DroppedPathInfo(@"C:\Desktop\hero.lnk", @"D:\Art\hero.psd", false, false);
        var duplicateCaseDrop = new DroppedPathInfo(@"d:/Art/HERO.PSD", @"d:/Art/HERO.PSD", false, false);
        var exeDrop = new DroppedPathInfo(@"C:\Tools\tool.exe", @"C:\Tools\tool.exe", false, true);
        var storeShortcutDrop = new DroppedPathInfo(@"C:\Desktop\App.lnk", string.Empty, false, true);
        var dirDrop = new DroppedPathInfo(@"C:\Projects", @"C:\Projects", true, false);

        AssertEqual(
            DockFileDropAction.None,
            DockFileDropRules.Decide(psItem, []),
            "无有效拖入路径时应返回 None");
        AssertEqual(
            DockFileDropAction.OpenWithApp,
            DockFileDropRules.Decide(psItem, [imageDrop]),
            "图片拖到 Photoshop 上应判定为打开文件");
        AssertEqual(
            DockFileDropAction.OpenWithApp,
            DockFileDropRules.Decide(psItem, [shortcutToImage]),
            "指向文件的快捷方式拖到应用上应按目标文件判定为打开");
        AssertEqual(
            DockFileDropAction.PinToDock,
            DockFileDropRules.Decide(psItem, [exeDrop]),
            "程序拖到应用图标上仍应保留固定到 Dock 语义");
        AssertEqual(
            DockFileDropAction.PinToDock,
            DockFileDropRules.Decide(psItem, [storeShortcutDrop]),
            "不可解析目标路径的程序快捷方式不应尝试当文档打开");
        AssertEqual(
            DockFileDropAction.PinToDock,
            DockFileDropRules.Decide(psItem, [dirDrop]),
            "目录拖到应用图标上仍应保留固定语义");
        AssertEqual(
            DockFileDropAction.PinToDock,
            DockFileDropRules.Decide(null, [imageDrop]),
            "拖到 Dock 空白处/分隔线/功能按钮应保留固定");
        AssertEqual(
            DockFileDropAction.PinToDock,
            DockFileDropRules.Decide(folderItem, [imageDrop]),
            "拖到固定文件夹上应保留固定语义");

        IReadOnlyList<DroppedPathInfo> mixedDrops =
        [
            shortcutToImage,
            duplicateCaseDrop,
            dirDrop,
            exeDrop,
            imageDrop
        ];
        AssertEqual(
            DockFileDropAction.OpenWithApp,
            DockFileDropRules.Decide(psItem, mixedDrops),
            "混合拖拽包含可打开文件与目录/程序时应选择打开可打开的文件");

        var targets = DockFileDropRules.SelectOpenTargets(mixedDrops);
        AssertEqual(2, targets.Count, "应过滤程序和目录并按路径去重");
        AssertEqual(Path.GetFullPath(@"D:\Art\hero.psd"), targets[0], "快捷方式应提取解析后的真实路径");
        AssertEqual(Path.GetFullPath(@"C:\Pics\hero.psd"), targets[1], "普通文件应规范化并保留顺序");
    }
    finally
    {
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, true);
        }
    }
}

static void TestDockFileDropLaunchArgumentsAndHoverState()
{
    AssertEqual(
        "\"C:\\Pics\\a.png\"",
        DockFileDropRules.QuoteArgument(@"C:\Pics\a.png"),
        "普通路径应加引号");
    AssertEqual(
        "\"C:\\My Pics\\hero photo.psd\"",
        DockFileDropRules.QuoteArgument(@"C:\My Pics\hero photo.psd"),
        "含空格路径应保持完整参数");
    AssertEqual(
        "\"D:\\\\\"",
        DockFileDropRules.QuoteArgument(@"D:\"),
        "结尾反斜杠应在闭合引号前成倍转义");
    AssertEqual(
        "\"a\\\\\\\"b\\\\\"",
        DockFileDropRules.QuoteArgument("a\\\"b\\"),
        "内部引号与反斜杠应按 CommandLineToArgvW 规则转义");

    AssertEqual(
        "\"C:\\a.png\" \"C:\\My Docs\\b.psd\"",
        DockFileDropRules.BuildLaunchArguments(null, [@"C:\a.png", @"C:\My Docs\b.psd"]),
        "多文件应依次加引号并空格拼接");
    AssertEqual(
        "--new-window \"C:\\a.png\"",
        DockFileDropRules.BuildLaunchArguments("  --new-window  ", [@"C:\a.png"]),
        "快捷方式原有参数应保留在文件路径之前");
    AssertEqual(
        "--flag",
        DockFileDropRules.BuildLaunchArguments("--flag", []),
        "无文件目标时只保留修剪后的原有参数");

    var hover = new DockDragHoverState();
    var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    Assert(!hover.Hover("exe:ps.exe", isRunning: true, t0), "刚进入运行应用图标不应立即抬起窗口");
    AssertEqual("exe:ps.exe", hover.HoveredKey, "应记录当前悬停的应用键");
    Assert(
        !hover.Hover("exe:ps.exe", isRunning: true, t0 + TimeSpan.FromMilliseconds(499)),
        "未满 500ms 不应触发窗口抬起");
    Assert(
        hover.Hover("exe:ps.exe", isRunning: true, t0 + DockDragHoverState.RaiseDelay),
        "悬停满 500ms 应触发一次窗口抬起");
    Assert(
        !hover.Hover("EXE:PS.EXE", isRunning: true, t0 + TimeSpan.FromMilliseconds(650)),
        "同一次连续悬停不应重复触发窗口抬起");

    Assert(
        !hover.Hover("exe:edge.exe", isRunning: true, t0 + TimeSpan.FromMilliseconds(800)),
        "切换到另一个运行应用应重新计时");
    AssertEqual("exe:edge.exe", hover.HoveredKey, "切换后应更新悬停键");
    Assert(
        !hover.Hover("exe:edge.exe", isRunning: true, t0 + TimeSpan.FromMilliseconds(1299)),
        "新应用未满 500ms 不应触发");
    Assert(
        hover.Hover("exe:edge.exe", isRunning: true, t0 + TimeSpan.FromMilliseconds(1300)),
        "新应用悬停满 500ms 应触发");

    Assert(!hover.Hover("exe:pinned-only.exe", isRunning: false, t0 + TimeSpan.FromSeconds(2)), "未运行的固定项不应保持悬停计时");
    Assert(hover.HoveredKey is null, "未运行项应清空悬停状态");

    Assert(!hover.Hover("exe:ps.exe", isRunning: true, t0 + TimeSpan.FromSeconds(3)), "重新进入运行项应从头计时");
    Assert(hover.Hover("exe:ps.exe", isRunning: true, t0 + TimeSpan.FromSeconds(3.5)), "满 500ms 后应触发");
    hover.Clear();
    Assert(hover.HoveredKey is null, "Clear 应清除悬停记录");
    Assert(!hover.Hover("exe:ps.exe", isRunning: true, t0 + TimeSpan.FromSeconds(4)), "Clear 后再次悬停应重新计时");
    Assert(hover.Hover("exe:ps.exe", isRunning: true, t0 + TimeSpan.FromSeconds(4.5)), "Clear 后再次满 500ms 应允许触发");
}

static void TestTopLevelWindowFilterRules()
{
    Assert(
        WindowActivationRules.ShouldIncludeTopLevelWindow(
            isAppWindow: false,
            isToolWindow: false,
            isNoActivate: false,
            isCloaked: false,
            isMinimized: false,
            isLayeredClickThrough: false,
            isDisabled: false,
            hasTitle: true,
            width: 1200,
            height: 800),
        "正常可见顶层窗口应纳入 Dock");

    Assert(
        WindowActivationRules.ShouldIncludeTopLevelWindow(
            isAppWindow: false,
            isToolWindow: false,
            isNoActivate: false,
            isCloaked: false,
            isMinimized: true,
            isLayeredClickThrough: false,
            isDisabled: false,
            hasTitle: true,
            width: 0,
            height: 0),
        "最小化窗口即使矩形为 0 也不应被尺寸规则过滤");

    Assert(
        WindowActivationRules.ShouldIncludeTopLevelWindow(
            isAppWindow: true,
            isToolWindow: true,
            isNoActivate: false,
            isCloaked: false,
            isMinimized: false,
            isLayeredClickThrough: false,
            isDisabled: true,
            hasTitle: false,
            width: 0,
            height: 0),
        "显式 WS_EX_APPWINDOW 未隐藏时应保留");

    Assert(
        !WindowActivationRules.ShouldIncludeTopLevelWindow(
            isAppWindow: true,
            isToolWindow: false,
            isNoActivate: false,
            isCloaked: true,
            isMinimized: false,
            isLayeredClickThrough: false,
            isDisabled: false,
            hasTitle: true,
            width: 800,
            height: 600),
        "DWM 隐藏（Cloaked）的窗口不应纳入");

    Assert(
        !WindowActivationRules.ShouldIncludeTopLevelWindow(
            isAppWindow: false,
            isToolWindow: false,
            isNoActivate: false,
            isCloaked: false,
            isMinimized: false,
            isLayeredClickThrough: false,
            isDisabled: false,
            hasTitle: true,
            width: 1,
            height: 1),
        "1x1 占位顶层窗口应被过滤");

    Assert(
        !WindowActivationRules.ShouldIncludeTopLevelWindow(
            isAppWindow: false,
            isToolWindow: false,
            isNoActivate: false,
            isCloaked: false,
            isMinimized: false,
            isLayeredClickThrough: true,
            isDisabled: false,
            hasTitle: true,
            width: 1200,
            height: 800),
        "分层鼠标穿透阴影/水印层不应纳入");

    Assert(
        !WindowActivationRules.ShouldIncludeTopLevelWindow(
            isAppWindow: false,
            isToolWindow: false,
            isNoActivate: false,
            isCloaked: false,
            isMinimized: false,
            isLayeredClickThrough: false,
            isDisabled: true,
            hasTitle: false,
            width: 300,
            height: 200),
        "禁用且无标题的辅助顶层窗口应被过滤");

    Assert(
        WindowActivationRules.ShouldIncludeTopLevelWindow(
            isAppWindow: false,
            isToolWindow: false,
            isNoActivate: false,
            isCloaked: false,
            isMinimized: false,
            isLayeredClickThrough: false,
            isDisabled: true,
            hasTitle: true,
            width: 1200,
            height: 800),
        "带标题的禁用主窗口（如模态框背后）应保留");

    Assert(
        !WindowActivationRules.ShouldIncludeTopLevelWindow(
            isAppWindow: false,
            isToolWindow: true,
            isNoActivate: false,
            isCloaked: false,
            isMinimized: false,
            isLayeredClickThrough: false,
            isDisabled: false,
            hasTitle: true,
            width: 800,
            height: 600),
        "无 WS_EX_APPWINDOW 的工具窗口不应纳入");
}

static void TestAttentionWindowDirectActivationRule()
{
    var externalToolDialog = new AttentionWindowFacts(
        Exists: true,
        IsVisible: true,
        IsCloaked: false,
        IsTopLevel: true,
        IsShellWindow: false,
        IsOwnProcess: false,
        IsNoActivate: false,
        IsMinimized: false,
        IsLayeredClickThrough: false,
        IsDisabled: false,
        HasTitle: false,
        Width: 480,
        Height: 600);

    Assert(
        WindowActivationRules.ShouldActivateAttentionWindowDirectly(externalToolDialog),
        "工具窗口样式、无标题、尺寸正常的外部顶层窗口（如系统对话框）应可直接激活");

    Assert(
        WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { IsMinimized = true, Width = 0, Height = 0 }),
        "已最小化的外部顶层正常窗口应可直接激活并还原");

    Assert(
        WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { IsDisabled = true, HasTitle = true }),
        "带标题的禁用外部顶层窗口应可直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { Exists = false }),
        "已销毁的窗口句柄即使其余属性仍为有效值也不应直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(default),
        "空窗口事实不应直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { IsVisible = false }),
        "不可见的窗口不应直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { IsCloaked = true }),
        "DWM cloaked 的窗口不应直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { IsTopLevel = false }),
        "子窗口（非顶层）不应直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { IsShellWindow = true }),
        "桌面外壳窗口不应直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { IsOwnProcess = true }),
        "冰蓝自身进程的窗口不应直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { IsNoActivate = true }),
        "带 WS_EX_NOACTIVATE 的窗口不应直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { IsLayeredClickThrough = true }),
        "未最小化的分层点击穿透窗口不应直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { IsDisabled = true, HasTitle = false }),
        "未最小化且禁用无标题的辅助窗口不应直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { Width = 1, Height = 1 }),
        "未最小化且尺寸不大于 1px 的窗口不应直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { Width = 0, Height = 600 }),
        "未最小化且宽度为 0 的窗口不应直接激活");

    Assert(
        !WindowActivationRules.ShouldActivateAttentionWindowDirectly(
            externalToolDialog with { Width = 480, Height = 0 }),
        "未最小化且高度为 0 的窗口不应直接激活");
}

static void TestSelectActivationTarget()
{
    nint ReadOwner(nint window) => window switch { 21 or 31 => 11, 22 => 21, _ => 0 };
    Assert(WindowActivationRules.IsWindowOrOwnedPopup(21, 22, ReadOwner), "禁用窗口的模态子窗口应视为有效激活目标");
    Assert(!WindowActivationRules.IsWindowOrOwnedPopup(21, 31, ReadOwner), "同根所有者下的另一个窗口不能视为目标窗口已经激活");

    Assert(WindowActivationRules.SelectActivationTarget([]) is null, "空候选列表应返回 null");
    AssertThrows<ArgumentNullException>(() => WindowActivationRules.SelectActivationTarget(null!), "null 候选列表应抛异常");

    var helperUnminimizedDisabled = new WindowCandidateInfo(100, IsMinimized: false, IsEnabled: false, HasEnabledPopup: false, HasTitle: false);
    var mainMinimized = new WindowCandidateInfo(200, IsMinimized: true, IsEnabled: true, HasEnabledPopup: false, HasTitle: true);
    AssertEqual(
        (nint)200,
        WindowActivationRules.SelectActivationTarget([helperUnminimizedDisabled, mainMinimized])?.Handle ?? 0,
        "WPS 主窗口最小化时应优先选它，而不是未最小化的禁用辅助窗");

    var mainWithModalPopup = new WindowCandidateInfo(300, IsMinimized: false, IsEnabled: false, HasEnabledPopup: true, HasTitle: true);
    AssertEqual(
        (nint)300,
        WindowActivationRules.SelectActivationTarget([mainMinimized, mainWithModalPopup])?.Handle ?? 0,
        "带可用模态弹窗的未最小化主窗应视为可直接激活");

    var unminimizedUntitled = new WindowCandidateInfo(400, IsMinimized: false, IsEnabled: true, HasEnabledPopup: false, HasTitle: false);
    var minimizedUntitled = new WindowCandidateInfo(500, IsMinimized: true, IsEnabled: true, HasEnabledPopup: false, HasTitle: false);
    AssertEqual(
        (nint)400,
        WindowActivationRules.SelectActivationTarget([minimizedUntitled, mainMinimized, unminimizedUntitled])?.Handle ?? 0,
        "未最小化可激活窗口应优先于最小化窗口");
    AssertEqual(
        (nint)200,
        WindowActivationRules.SelectActivationTarget([minimizedUntitled, mainMinimized])?.Handle ?? 0,
        "同为最小化可激活窗口时应优先选带标题的主窗");
    AssertEqual(
        (nint)100,
        WindowActivationRules.SelectActivationTarget([helperUnminimizedDisabled])?.Handle ?? 0,
        "全不可直接激活时应兜底返回首项");

    // 多开/多窗口组内存在正在闪烁提醒的窗口时，点 Dock 优先激活精确闪烁的那个句柄，优于同进程未闪烁窗口。
    var firstAccount = new WindowCandidateInfo(601, IsMinimized: false, IsEnabled: true, HasEnabledPopup: false, HasTitle: true);
    var secondFlashing = new WindowCandidateInfo(602, IsMinimized: true, IsEnabled: true, HasEnabledPopup: false, HasTitle: true);
    AssertEqual(
        (nint)602,
        WindowActivationRules.SelectActivationTarget([firstAccount, secondFlashing], handle => handle == 602 ? 2 : 0)?.Handle ?? 0,
        "进程回退找到精确提醒句柄时应优先还原它");
    AssertEqual(
        (nint)602,
        WindowActivationRules.SelectActivationTarget([firstAccount, secondFlashing], handle => handle == 602 ? 1 : 0)?.Handle ?? 0,
        "隐藏消息窗仅按进程匹配时也应优先激活匹配进程下的窗口");

    // 仅禁用无弹窗的辅助窗闪烁时，不应压过同组内可正常激活的主窗。
    var disabledFlashing = new WindowCandidateInfo(603, IsMinimized: false, IsEnabled: false, HasEnabledPopup: false, HasTitle: false);
    AssertEqual(
        (nint)601,
        WindowActivationRules.SelectActivationTarget([disabledFlashing, firstAccount], handle => handle == 603 ? 2 : 0)?.Handle ?? 0,
        "不可直接激活的闪烁窗口不应压过同组内可激活窗口");
}

static void TestDiscardAttentionSnapshot()
{
    const string path = @"C:\Apps\Chat\Chat.exe";
    var pin = DockPinRules.CreateFromExecutable(path)!;
    var item = new DockItem(DockPinRules.IdentityKey(pin), pin.DisplayName, pin, null);
    var attention = new DockAttention();
    attention.Flashed(100, 12, 1, path);
    var old = attention.EntriesFor(item).Single();
    attention.Flashed(100, 12, 1, path);
    Assert(!attention.Discard(old), "异步结果不能清除同窗口刚收到的提醒");

    var refreshed = attention.EntriesFor(item).Single();
    attention.Flashed(100, 24, 2, path);
    Assert(!attention.Discard(refreshed), "句柄被另一进程重用后，旧处理结果不能清除新进程的提醒");
    var reused = attention.EntriesFor(item).Single();
    AssertEqual(24u, reused.ProcessId, "重用的窗口句柄应关联到发出提醒的进程");

    attention.Flashed(200, 24, 3, path);
    Assert(attention.Discard(reused), "身份和序号仍一致时应移除本次处理的提醒");
    AssertEqual((nint)200, attention.EntriesFor(item).Single().Window, "同实例中的其他提醒应保留");
}

static void TestForegroundRequestRetry()
{
    Assert(WindowActivationRules.CanRetryForegroundRequest(1, 1, 100, 100), "原前台和输入均未变化时允许重试");
    Assert(WindowActivationRules.CanRetryForegroundRequest(1, 0, 100, 100), "窗口切换间的空前台允许重试");
    Assert(!WindowActivationRules.CanRetryForegroundRequest(1, 2, 100, 100), "资源管理器等其他窗口取得前台后应取消重试");
    Assert(!WindowActivationRules.CanRetryForegroundRequest(1, 1, 100, 101), "右 Alt 等新输入应取消重试");
    Assert(!WindowActivationRules.CanRetryForegroundRequest(1, 1, null, null), "读取不到输入时间时不得重试");
}

static void TestActivationBlockedMessages()
{
    var targetElevated = WindowActivationRules.FormatSwitchBlockedMessage("WPS Office", targetElevated: true, foregroundElevated: true);
    Assert(targetElevated.Contains("WPS Office", StringComparison.Ordinal), "目标提权提示应包含应用名");
    Assert(targetElevated.Contains("管理员", StringComparison.Ordinal), "目标提权提示应说明管理员权限原因");
    Assert(!targetElevated.Contains("已闪烁提醒", StringComparison.Ordinal), "目标提权时不得谎称已闪烁提醒");

    var foregroundElevated = WindowActivationRules.FormatSwitchBlockedMessage("WPS Office", targetElevated: false, foregroundElevated: true);
    Assert(foregroundElevated.Contains("前台", StringComparison.Ordinal) && foregroundElevated.Contains("管理员", StringComparison.Ordinal),
        "前台提权提示应说明前台程序为管理员");
    Assert(foregroundElevated.Contains("已闪烁提醒", StringComparison.Ordinal), "同权限目标窗口仍应提示已闪烁");

    AssertEqual(
        "Windows 阻止了切换到 WPS Office，已闪烁提醒",
        WindowActivationRules.FormatSwitchBlockedMessage("WPS Office", targetElevated: false, foregroundElevated: false),
        "常规拦截文案应保留既有格式并使用展示名");

    var taskbarElevated = WindowActivationRules.FormatStartMenuBlockedMessage(taskbarElevated: true, foregroundElevated: true);
    Assert(taskbarElevated.Contains("资源管理器", StringComparison.Ordinal) && taskbarElevated.Contains("Win", StringComparison.Ordinal),
        "任务栏提权时应提示资源管理器以管理员运行并引导键盘 Win 键");

    var startForegroundElevated = WindowActivationRules.FormatStartMenuBlockedMessage(taskbarElevated: false, foregroundElevated: true);
    Assert(startForegroundElevated.Contains("前台", StringComparison.Ordinal) && startForegroundElevated.Contains("管理员", StringComparison.Ordinal),
        "前台提权时应提示先切换窗口或按 Win 键");

    AssertEqual(
        "无法打开 Windows 开始菜单，请稍后重试。",
        WindowActivationRules.FormatStartMenuBlockedMessage(taskbarElevated: false, foregroundElevated: false),
        "常规开始菜单失败应保留既有提示");
}

static void TestRepresentativeWindowResolution()
{
    // 主窗口的 GetLastActivePopup 指向隐藏弹窗：弹窗不合格时必须回落到主窗口，不得两者一起落选。
    const nint mainWindow = 100;
    const nint hiddenPopup = 101;
    AssertEqual(
        mainWindow,
        WindowActivationRules.ResolveRepresentativeWindow(
            mainWindow,
            handle => handle == mainWindow ? hiddenPopup : handle,
            handle => handle == mainWindow),
        "隐藏弹窗不应顶替并丢弃主窗口");

    // GetLastActivePopup 指向可见但被样式过滤（如 WS_EX_TOOLWINDOW）的弹窗：同样回落到主窗口。
    const nint toolPopup = 102;
    AssertEqual(
        mainWindow,
        WindowActivationRules.ResolveRepresentativeWindow(
            mainWindow,
            handle => handle == mainWindow ? toolPopup : handle,
            handle => handle == mainWindow),
        "被过滤的工具弹窗不应顶替主窗口");

    // 真实可见且合格的模态对话框仍应作为代表窗口。
    const nint modalDialog = 103;
    AssertEqual(
        modalDialog,
        WindowActivationRules.ResolveRepresentativeWindow(
            mainWindow,
            handle => handle == mainWindow ? modalDialog : handle,
            handle => handle is mainWindow or modalDialog),
        "合格的可见模态对话框应继续作为代表窗口");

    // 隐藏 RootOwner 拥有真实可见主窗口时，应解析到该主窗口。
    const nint hiddenOwner = 200;
    const nint ownedMain = 201;
    AssertEqual(
        ownedMain,
        WindowActivationRules.ResolveRepresentativeWindow(
            hiddenOwner,
            handle => handle == hiddenOwner ? ownedMain : handle,
            handle => handle == ownedMain),
        "隐藏根所有者应解析到其可见主窗口");

    // 隐藏根所有者 H 同时拥有可见主窗 M 与被过滤的工具窗 T：GetLastActivePopup(H) 指向 T 时，
    // 算法必须从同根所有者的合格候选中选出 M，避免 M 被一起漏掉。
    const nint hiddenRoot = 300;
    const nint ownedMainWindow = 301;
    const nint ownedToolPopup = 302;
    AssertEqual(
        ownedMainWindow,
        WindowActivationRules.ResolveRepresentativeWindow(
            hiddenRoot,
            handle => handle == hiddenRoot ? ownedToolPopup : handle,
            handle => handle == ownedMainWindow,
            fallbackEligibleInRootOwner: [ownedMainWindow]),
        "隐藏根所有者的最近弹窗为工具窗时，应回落到同根下唯一可见主窗口");

    // 弹窗链形成环路时必须安全终止。
    AssertEqual(
        mainWindow,
        WindowActivationRules.ResolveRepresentativeWindow(
            mainWindow,
            handle => handle == mainWindow ? hiddenPopup : mainWindow,
            handle => handle == mainWindow),
        "环形弹窗链不得死循环且应回落到主窗口");
}

static void TestSelectActivationTargetMinimizedTitleOverUntitledHelper()
{
    var untitledHelper = new WindowCandidateInfo(10, IsMinimized: false, IsEnabled: true, HasEnabledPopup: false, HasTitle: false);
    var minimizedMain = new WindowCandidateInfo(20, IsMinimized: true, IsEnabled: true, HasEnabledPopup: false, HasTitle: true);
    var picked = WindowActivationRules.SelectActivationTarget(
        [untitledHelper, minimizedMain],
        preferredMinimizedHandle: minimizedMain.Handle);
    AssertEqual(minimizedMain, picked, "刚被最小化的有标题主窗口应优先于无标题未最小化辅助窗");

    var minimizedEarlier = new WindowCandidateInfo(21, IsMinimized: true, IsEnabled: true, HasEnabledPopup: false, HasTitle: true);
    var minimizedRecent = new WindowCandidateInfo(22, IsMinimized: true, IsEnabled: true, HasEnabledPopup: false, HasTitle: true);
    var preferred = WindowActivationRules.SelectActivationTarget(
        [minimizedEarlier, minimizedRecent],
        preferredMinimizedHandle: minimizedRecent.Handle);
    AssertEqual(minimizedRecent, preferred, "多个有标题最小化主窗时应优先还原最近最小化的窗口");

    var visibleMain = new WindowCandidateInfo(30, IsMinimized: false, IsEnabled: true, HasEnabledPopup: false, HasTitle: true);
    var multiWindow = WindowActivationRules.SelectActivationTarget(
        [minimizedRecent, visibleMain],
        preferredMinimizedHandle: minimizedRecent.Handle);
    AssertEqual(visibleMain, multiWindow, "同组已有未最小化的有标题主窗口时仍优先切到可见主窗口");
}

static void TestElevationThreeStateAndMinimizeMessages()
{
    var elevatedMinimized = WindowActivationRules.FormatSwitchBlockedMessage(
        "穿越火线",
        WindowElevationStatus.Elevated,
        WindowElevationStatus.Normal,
        stillMinimized: true);
    Assert(elevatedMinimized.Contains("管理员", StringComparison.Ordinal) && elevatedMinimized.Contains("Alt+Tab", StringComparison.Ordinal),
        "最小化管理员窗口受阻时应给出管理员说明与切换指引");

    var unknownMinimized = WindowActivationRules.FormatSwitchBlockedMessage(
        "WeGame",
        WindowElevationStatus.Unknown,
        WindowElevationStatus.Normal,
        stillMinimized: true);
    Assert(unknownMinimized.Contains("无法读取", StringComparison.Ordinal) && unknownMinimized.Contains("WeGame", StringComparison.Ordinal),
        "权限查询被拒时应提示权限未知而非断言一定为管理员");

    var unknownMinimize = WindowActivationRules.FormatMinimizeBlockedMessage("WeGame", WindowElevationStatus.Unknown);
    Assert(unknownMinimize.Contains("无法读取", StringComparison.Ordinal) && unknownMinimize.Contains("最小化", StringComparison.Ordinal),
        "最小化受阻且权限未知时应准确提示");

    Assert(
        WindowActivationRules.CanRetryForegroundRequest(1, 5, 100, 100, targetRoot: 5),
        "前台切换到了目标根窗口自身时不应误判为用户切走");
}

static void TestProcessElevationWarningRules()
{
    Assert(ProcessElevationWarningRules.ShouldWarnElevatedHost(currentProcessElevated: true, explorerElevated: false),
        "冰蓝提权且资源管理器为普通权限时应提醒");
    Assert(!ProcessElevationWarningRules.ShouldWarnElevatedHost(currentProcessElevated: true, explorerElevated: true),
        "UAC 关闭导致资源管理器本身也提权时不得误报");
    Assert(!ProcessElevationWarningRules.ShouldWarnElevatedHost(currentProcessElevated: false, explorerElevated: false),
        "普通权限运行时不应告警");
    Assert(ProcessElevationWarningRules.ShouldWarnElevatedHost(currentProcessElevated: true, explorerElevation: WindowElevationStatus.Normal),
        "仅当明确读到资源管理器为普通权限时才告警");
    Assert(!ProcessElevationWarningRules.ShouldWarnElevatedHost(currentProcessElevated: true, explorerElevation: WindowElevationStatus.Unknown),
        "无法读取资源管理器权限时不得误报");
    Assert(!ProcessElevationWarningRules.ShouldWarnElevatedHost(currentProcessElevated: true, explorerElevation: WindowElevationStatus.Elevated),
        "资源管理器同样提权时不得告警");
    Assert(!string.IsNullOrWhiteSpace(ProcessElevationWarningRules.BannerDescription)
        && !string.IsNullOrWhiteSpace(ProcessElevationWarningRules.CompatibilityHint)
        && !string.IsNullOrWhiteSpace(ProcessElevationWarningRules.RestartStillElevatedMessage),
        "管理员模式告警说明与兼容设置指引不得为空");
}

static void TestElevatedWindowControlRulesAndPersistence()
{
    // 1. Decision state machine
    AssertEqual(
        ElevatedHelperDecision.None,
        ElevatedWindowControlRules.DecideWhenBlocked(
            currentProcessElevated: true, settingEnabled: true, helperRunning: false,
            uacDeclinedThisSession: false, WindowElevationStatus.Elevated, ElevatedWindowOperation.RestoreAndFocus),
        "主进程本身已提权时不得再拉起提权辅助进程");

    AssertEqual(
        ElevatedHelperDecision.None,
        ElevatedWindowControlRules.DecideWhenBlocked(
            currentProcessElevated: false, settingEnabled: true, helperRunning: false,
            uacDeclinedThisSession: false, WindowElevationStatus.Normal, ElevatedWindowOperation.RestoreAndFocus),
        "非权限拦截不得触发提权辅助进程");

    AssertEqual(
        ElevatedHelperDecision.UseRunningHelper,
        ElevatedWindowControlRules.DecideWhenBlocked(
            currentProcessElevated: false, settingEnabled: true, helperRunning: true,
            uacDeclinedThisSession: false, WindowElevationStatus.Elevated, ElevatedWindowOperation.RestoreAndFocus),
        "辅助进程已在运行时应直接复用而不重复弹 UAC");

    AssertEqual(
        ElevatedHelperDecision.OfferEnableActionInHint,
        ElevatedWindowControlRules.DecideWhenBlocked(
            currentProcessElevated: false, settingEnabled: false, helperRunning: true,
            uacDeclinedThisSession: false, WindowElevationStatus.Elevated, ElevatedWindowOperation.RestoreAndFocus),
        "关闭开关后即使辅助进程尚未完全退出也不得继续复用");

    AssertEqual(
        ElevatedHelperDecision.PromptUacAndUseHelper,
        ElevatedWindowControlRules.DecideWhenBlocked(
            currentProcessElevated: false, settingEnabled: true, helperRunning: false,
            uacDeclinedThisSession: false, WindowElevationStatus.Elevated, ElevatedWindowOperation.Minimize),
        "已开启开关且本会话未拒绝 UAC 时应按需发起一次 UAC");

    AssertEqual(
        ElevatedHelperDecision.OfferEnableActionInHint,
        ElevatedWindowControlRules.DecideWhenBlocked(
            currentProcessElevated: false, settingEnabled: true, helperRunning: false,
            uacDeclinedThisSession: true, WindowElevationStatus.Elevated, ElevatedWindowOperation.RestoreAndFocus),
        "本会话已拒绝 UAC 后不得自动重复弹窗，应退回气泡动作按钮");

    AssertEqual(
        ElevatedHelperDecision.OfferEnableActionInHint,
        ElevatedWindowControlRules.DecideWhenBlocked(
            currentProcessElevated: false, settingEnabled: false, helperRunning: false,
            uacDeclinedThisSession: false, WindowElevationStatus.Unknown, ElevatedWindowOperation.RestoreAndFocus),
        "开关关闭且遇到未知/高权限拦截时应在气泡提供启用入口");

    AssertEqual(
        ElevatedWindowControlRules.EnableButtonLabel,
        ElevatedWindowControlRules.ActionButtonLabel(settingEnabled: false),
        "未开启开关时按钮文案应为开启入口");
    AssertEqual(
        ElevatedWindowControlRules.RetryAuthorizeButtonLabel,
        ElevatedWindowControlRules.ActionButtonLabel(settingEnabled: true),
        "已开启开关但取消 UAC 后按钮文案应为重新授权");

    // 2. Pipe name validation
    var pipe = ElevatedWindowControlRules.BuildPipeName(12345, Guid.Parse("0123456789abcdef0123456789abcdef"));
    Assert(ElevatedWindowControlRules.IsValidPipeName(pipe), "生成的命名管道名必须通过校验");
    Assert(!ElevatedWindowControlRules.IsValidPipeName("other.pipe"), "前缀不符的管道名应拒绝");
    Assert(!ElevatedWindowControlRules.IsValidPipeName($"{ElevatedWindowControlRules.PipeNamePrefix}..\\evil"), "含路径穿越字符的管道名应拒绝");
    Assert(!ElevatedWindowControlRules.IsValidPipeName(ElevatedWindowControlRules.PipeNamePrefix), "缺少实例后缀的管道名应拒绝");

    // 3. Schema v74 -> v75 migration, persistence, and theme isolation
    var tempDir = Path.Combine(Path.GetTempPath(), $"BingLanElevatedRuleTest_{Guid.NewGuid():N}");
    Directory.CreateDirectory(tempDir);
    try
    {
        var store = new LocalStateStore(tempDir);
        File.WriteAllText(store.StatePath, """{"SchemaVersion":74,"Dock":{"IsEnabled":true}}""");
        var migrated = store.Load();
        AssertEqual(AppState.CurrentSchemaVersion, migrated.SchemaVersion, "v74 配置应迁移到当前 Schema 版本");
        Assert(!migrated.Dock.AllowElevatedWindowControl, "旧配置迁移后管理员窗口辅助默认关闭");

        migrated.Dock.AllowElevatedWindowControl = true;
        store.Save(migrated);
        var reloaded = store.Load();
        Assert(reloaded.Dock.AllowElevatedWindowControl, "开启状态应正确持久化保存");

        var package = ThemeRules.Export(reloaded, "权限隔离测试主题", new ThemeArea(0, 0, 1920, 1040), new Version(0, 8, 5));
        var exportedJson = System.Text.Json.JsonSerializer.Serialize(package);
        Assert(!exportedJson.Contains("AllowElevatedWindowControl", StringComparison.OrdinalIgnoreCase),
            "主题导出包不得包含 AllowElevatedWindowControl 本机偏好");
    }
    finally
    {
        try { Directory.Delete(tempDir, recursive: true); } catch { }
    }
}

static void TestMenuDismissState()
{
    var folder = new MenuDismissState();
    bool Poll(nint foreground, bool systemMenu, bool outsideClick = false, bool escape = false) =>
        folder.ShouldCloseOnPoll(false, outsideClick, false, escape, false, foreground, 500, systemMenu, out _, out _);

    // Dock 不抢焦点，文件夹展开前后的前台可能一直是同一条原生任务栏。
    folder.Start(100, false, false, systemMenuForeground: true);
    Assert(!Poll(100, true) && !Poll(100, true), "原本就在前台的任务栏不应让文件夹菜单闪退");
    Assert(Poll(100, true, outsideClick: true) && folder.LastCloseReason == "mouse-latch-outside",
        "任务栏保留焦点时仍能点击外部收起");
    folder.Start(100, false, false, systemMenuForeground: true);
    Assert(Poll(100, true, escape: true) && folder.LastCloseReason == "escape", "任务栏保留焦点时 Esc 仍有效");
    folder.Start(100, false, false, systemMenuForeground: true);
    Assert(Poll(200, true) && folder.LastCloseReason == "system-menu-foreground", "另一个系统面板出现时应收起");
    folder.Start(100, false, false, systemMenuForeground: true);
    Assert(!Poll(100, false) && Poll(100, true), "同一句柄的系统面板隐藏后再次出现时应收起");
    folder.Start(100, false, false);
    Assert(Poll(100, true), "打开时未显示的系统面板出现时应收起");

    // 触屏本 / 精密触控板双指轻点打开菜单时，打开瞬间右键尚未完全松开：不得把同一次抬起当成外部点击闪退。
    var state = new MenuDismissState();
    state.Start(initialForeground: 100, anyMouseCurrentlyHeld: true, escapeCurrentlyHeld: false);
    Assert(!state.IsMouseArmed && state.IsEscapeArmed, "按键尚未松开时鼠标外部收起保持未就绪");
    Assert(
        !state.ShouldCloseOnPoll(
            anyMouseCurrentlyHeld: true,
            anyMousePressedLatch: false,
            escapeCurrentlyHeld: false,
            escapePressedLatch: false,
            pointerInsideMenu: false,
            currentForeground: 100,
            menuPopupHandle: 500,
            systemMenuForeground: false,
            out var armedMouse,
            out _),
        "打开点击尚未松开时菜单保持打开");
    Assert(!armedMouse, "仍按住时不提前就绪");

    Assert(
        !state.ShouldCloseOnPoll(
            anyMouseCurrentlyHeld: false,
            anyMousePressedLatch: false,
            escapeCurrentlyHeld: false,
            escapePressedLatch: false,
            pointerInsideMenu: false,
            currentForeground: 100,
            menuPopupHandle: 500,
            systemMenuForeground: false,
            out armedMouse,
            out _),
        "打开点击刚松开当拍只完成就绪并清空残余按键位，不关闭菜单");
    Assert(armedMouse && state.IsMouseArmed, "松开后进入外部点击监测就绪态");

    // 菜单内的点击不提前关掉弹窗，交由菜单项自身执行命令。
    Assert(
        !state.ShouldCloseOnPoll(
            anyMouseCurrentlyHeld: true,
            anyMousePressedLatch: true,
            escapeCurrentlyHeld: false,
            escapePressedLatch: false,
            pointerInsideMenu: true,
            currentForeground: 100,
            menuPopupHandle: 500,
            systemMenuForeground: false,
            out _,
            out _),
        "菜单内部按下左键不应由外部监测提前关闭");

    // 悬停在菜单内时后台窗口自然切换前台不误关菜单；移出菜单后点击外部或切换管理员窗口立即收起。
    Assert(
        !state.ShouldCloseOnPoll(
            anyMouseCurrentlyHeld: false,
            anyMousePressedLatch: false,
            escapeCurrentlyHeld: false,
            escapePressedLatch: false,
            pointerInsideMenu: true,
            currentForeground: 200,
            menuPopupHandle: 500,
            systemMenuForeground: false,
            out _,
            out _),
        "指针位于菜单内部时前台变化不误关菜单");

    Assert(
        state.ShouldCloseOnPoll(
            anyMouseCurrentlyHeld: false,
            anyMousePressedLatch: true,
            escapeCurrentlyHeld: false,
            escapePressedLatch: false,
            pointerInsideMenu: false,
            currentForeground: 200,
            menuPopupHandle: 500,
            systemMenuForeground: false,
            out _,
            out _),
        "松开就绪后在菜单外点击应立即收起菜单");

    // 逃逸键与点击提权窗口（UIPI 下无按键锁存但前台句柄变化）同样可收起。
    var escapeState = new MenuDismissState();
    escapeState.Start(initialForeground: 100, anyMouseCurrentlyHeld: false, escapeCurrentlyHeld: false);
    Assert(
        escapeState.ShouldCloseOnPoll(
            anyMouseCurrentlyHeld: false,
            anyMousePressedLatch: false,
            escapeCurrentlyHeld: false,
            escapePressedLatch: true,
            pointerInsideMenu: true,
            currentForeground: 100,
            menuPopupHandle: 500,
            systemMenuForeground: false,
            out _,
            out _),
        "按 Esc 应立即收起菜单");
    Assert(escapeState.LastCloseReason == "escape", "收起原因应记为 escape");

    var elevatedSwitchState = new MenuDismissState();
    elevatedSwitchState.Start(initialForeground: 100, anyMouseCurrentlyHeld: false, escapeCurrentlyHeld: false);
    Assert(
        elevatedSwitchState.ShouldCloseOnPoll(
            anyMouseCurrentlyHeld: false,
            anyMousePressedLatch: false,
            escapeCurrentlyHeld: false,
            escapePressedLatch: false,
            pointerInsideMenu: false,
            currentForeground: 300,
            menuPopupHandle: 500,
            systemMenuForeground: false,
            out _,
            out _),
        "指针在菜单外且前台切换到其他窗口时应立即收起菜单");
}

static void TestDockHoverMagnification()
{
    var state = new DockState();
    Assert(!state.HoverMagnification, "悬停放大应默认关闭");
    AssertEqual(DockState.DefaultHoverMagnificationScale, state.HoverMagnificationScale, "默认放大强度应为 1.5");

    // 规范化钳制范围 [1.2, 1.7] 与非法值回退。
    state.HoverMagnificationScale = 2.5d;
    DockPinRules.Normalize(state);
    AssertEqual(1.7d, state.HoverMagnificationScale, "超出上限的放大强度应钳制到 1.7");
    state.HoverMagnificationScale = 0.8d;
    DockPinRules.Normalize(state);
    AssertEqual(1.2d, state.HoverMagnificationScale, "低于下限的放大强度应钳制到 1.2");
    state.HoverMagnificationScale = double.NaN;
    DockPinRules.Normalize(state);
    AssertEqual(1.5d, state.HoverMagnificationScale, "NaN 放大强度应回退到默认值 1.5");

    // 余弦衰减：中心最大、对称、单调递减、边界精确为 1.0。
    const double radius = 140d;
    var peak = DockMagnificationRules.ComputeScale(0d, radius, 1.5d);
    var near = DockMagnificationRules.ComputeScale(35d, radius, 1.5d);
    var mid = DockMagnificationRules.ComputeScale(70d, radius, 1.5d);
    var far = DockMagnificationRules.ComputeScale(105d, radius, 1.5d);
    var edge = DockMagnificationRules.ComputeScale(radius, radius, 1.5d);
    var outside = DockMagnificationRules.ComputeScale(radius + 40d, radius, 1.5d);
    var symmetric = DockMagnificationRules.ComputeScale(-35d, radius, 1.5d);
    Assert(Math.Abs(peak - 1.5d) < 1e-6, "距离为 0 时应达到最大放大倍数");
    Assert(Math.Abs(mid - 1.25d) < 1e-6, "半半径处余弦权重应为 0.5");
    Assert(peak > near && near > mid && mid > far && far > 1d, "余弦衰减应随距离严格单调递减");
    Assert(Math.Abs(near - symmetric) < 1e-6, "左右两侧距离对称");
    AssertEqual(1d, edge, "影响半径边界处应精确回落到 1.0");
    AssertEqual(1d, outside, "超出影响半径应保持 1.0");

    // 动效档位与系统动画偏好：标准有缩放和位移，减弱缩短时长且零位移，关闭/系统关动画不放大。
    AssertEqual(1.5d, DockMagnificationRules.EffectiveMaxScale(true, 1.5d, MotionLevel.Standard, true), "标准档允许放大");
    AssertEqual(1.5d, DockMagnificationRules.EffectiveMaxScale(true, 1.5d, MotionLevel.Reduced, true), "减弱档允许放大");
    AssertEqual(1d, DockMagnificationRules.EffectiveMaxScale(true, 1.5d, MotionLevel.Off, true), "关闭档不放大");
    AssertEqual(1d, DockMagnificationRules.EffectiveMaxScale(true, 1.5d, MotionLevel.Standard, false), "系统关闭动画时不放大");
    AssertEqual(1d, DockMagnificationRules.EffectiveMaxScale(false, 1.5d, MotionLevel.Standard, true), "开关关闭时不放大");

    Assert(DockMagnificationRules.ComputeLiftDip(1.5d, 40d, MotionLevel.Standard) < 0d, "标准档应有向上位移");
    AssertEqual(0d, DockMagnificationRules.ComputeLiftDip(1.5d, 40d, MotionLevel.Reduced), "减弱档不得产生位移");
    AssertEqual(0d, DockMagnificationRules.ComputeLiftDip(1.5d, 40d, MotionLevel.Off), "关闭档不得产生位移");
    Assert(DockMagnificationRules.SmoothingRatePerSecond(MotionLevel.Reduced)
        > DockMagnificationRules.SmoothingRatePerSecond(MotionLevel.Standard),
        "减弱档收敛速率应快于标准档");
    Assert(DockMagnificationRules.ReturnDuration(MotionLevel.Reduced)
        < DockMagnificationRules.ReturnDuration(MotionLevel.Standard),
        "减弱档归位时长应短于标准档");

    // 顶部溢出缓冲区计算：开启时覆盖放大增量 + 抬升，关闭时为 0。
    var overflowStandard = DockMagnificationRules.RequiredTopOverflowDip(true, 1.7d, 64d, MotionLevel.Standard, true);
    var overflowReduced = DockMagnificationRules.RequiredTopOverflowDip(true, 1.7d, 64d, MotionLevel.Reduced, true);
    Assert(overflowStandard > (0.7d * 64d) && overflowStandard > overflowReduced, "标准档缓冲区应大于图标净增量且覆盖抬升");
    AssertEqual(0d, DockMagnificationRules.RequiredTopOverflowDip(false, 1.7d, 64d, MotionLevel.Standard, true), "关闭时不应预留顶部缓冲区");
    AssertEqual(0d, DockMagnificationRules.RequiredTopOverflowDip(true, 1.7d, 64d, MotionLevel.Off, true), "关闭动效时不应预留顶部缓冲区");

    // 命中区域（SetWindowRgn）与玻璃背景窗边界：常态完全排除顶部预留区，放大时才临时放开 Dock 窗口区域。
    var idleRegion = DockMagnificationRules.ComputeHitRegionRect(1425, 134, 44, isMagnificationActive: false, isMorphAnimating: false);
    Assert(idleRegion is { Left: 0, Top: 44, Right: 1425, Bottom: 134, Height: 90 },
        "常态下 Dock 命中区域必须排除顶部 44 px 预留区，仅覆盖 90 px 本体");
    Assert(DockMagnificationRules.ComputeHitRegionRect(1425, 134, 44, isMagnificationActive: true, isMorphAnimating: false) is null,
        "悬停放大进行中应放开窗口区域，避免裁切放大的图标");
    Assert(DockMagnificationRules.ComputeHitRegionRect(1425, 134, 44, isMagnificationActive: false, isMorphAnimating: true) is null,
        "形变动画期间不应限制窗口区域");
    Assert(DockMagnificationRules.ComputeHitRegionRect(1425, 90, 0, isMagnificationActive: false, isMorphAnimating: false) is null,
        "关闭放大无预留区时不应设置裁剪区域");

    var fullWindow = new PixelRect(567, 1424, 1992, 1558);
    var (backdropIdle, insetIdle) = DockMagnificationRules.ComputeBackdropSurfaceBounds(fullWindow, 44, isMorphAnimating: false);
    AssertEqual(44, insetIdle, "玻璃背景窗口应向下缩进 44 px 以避让预留区");
    Assert(backdropIdle == new PixelRect(567, 1468, 1992, 1558) && backdropIdle.Height == 90,
        "玻璃背景窗口的屏幕边界必须严格落在 Dock 本体 90 px 内，不得覆盖上方预留区");
    var (backdropMorph, insetMorph) = DockMagnificationRules.ComputeBackdropSurfaceBounds(fullWindow, 44, isMorphAnimating: true);
    AssertEqual(0, insetMorph, "形变动画期间玻璃背景应保留完整包围盒");
    Assert(backdropMorph == fullWindow, "形变动画期间玻璃背景边界不应缩进");

    // 运行中切换放大开关（关→开 / 开→关）需要重置槽位并剥离残余动画时钟；已开启状态下调整倍率不打断当前悬停。
    Assert(DockMagnificationRules.ShouldResetSlotsOnOverflowChange(0d, 44d),
        "悬停放大从关闭切换到开启时必须重置槽位以清除普通悬停 Zoom 留下的动画时钟");
    Assert(DockMagnificationRules.ShouldResetSlotsOnOverflowChange(44d, 0d),
        "悬停放大从开启切换到关闭时必须重置槽位");
    Assert(DockMagnificationRules.ShouldResetSlotsOnOverflowChange(0d, 0d),
        "保持关闭时允许重置槽位");
    Assert(!DockMagnificationRules.ShouldResetSlotsOnOverflowChange(44d, 52d),
        "保持开启仅改变放大倍率或尺寸时不应中断当前悬停放大");

    // 悬停放大受系统动画或动效档位限制时的设置页原因提示。
    Assert(DockMagnificationRules.InactiveReason(false, MotionLevel.Off, false) is null,
        "开关关闭时不应显示暂不生效提示");
    Assert(DockMagnificationRules.InactiveReason(true, MotionLevel.Standard, true) is null
            && DockMagnificationRules.InactiveReason(true, MotionLevel.Reduced, true) is null,
        "系统动画开启且动效非关闭时不应显示暂不生效提示");
    Assert(DockMagnificationRules.SettingDescription(true, MotionLevel.Standard, true)
            == DockMagnificationRules.DefaultSettingDescription,
        "正常生效时应保留默认说明文案");
    var osOffReason = DockMagnificationRules.InactiveReason(true, MotionLevel.Standard, false);
    Assert(osOffReason is not null && osOffReason.Contains("动画效果", StringComparison.Ordinal),
        "系统关闭动画时应明确提示开启 Windows 动画效果");
    var motionOffReason = DockMagnificationRules.InactiveReason(true, MotionLevel.Off, true);
    Assert(motionOffReason is not null && motionOffReason.Contains("动效", StringComparison.Ordinal),
        "Dock 动效设为关闭时应明确提示修改动效档位");
    var bothOffReason = DockMagnificationRules.InactiveReason(true, MotionLevel.Off, false);
    Assert(bothOffReason is not null
            && bothOffReason.Contains("动画效果", StringComparison.Ordinal)
            && bothOffReason.Contains("动效", StringComparison.Ordinal),
        "系统动画与 Dock 动效同时关闭时应同时提示两项原因");
    Assert(DockMagnificationRules.ToggleStatusMessage(true, MotionLevel.Standard, false).Contains("暂不生效", StringComparison.Ordinal)
            && DockMagnificationRules.ToggleStatusMessage(true, MotionLevel.Off, true).Contains("暂不生效", StringComparison.Ordinal)
            && DockMagnificationRules.ToggleStatusMessage(true, MotionLevel.Standard, true) == "已开启 Dock 悬停放大"
            && DockMagnificationRules.ToggleStatusMessage(false, MotionLevel.Off, false) == "已关闭 Dock 悬停放大",
        "切换悬停放大后的状态反馈应如实反映是否受动画设置限制");
}

static void TestDockEdgeWording()
{
    // Bottom keeps the original wording word for word.
    Assert(DockEdgeWording.PageSubtitle(DockEdge.Bottom) == "屏幕底部的应用栏：显示哪些应用、怎么出现、多大。", "底部副标题应保持原文");
    Assert(DockEdgeWording.EnabledDescription(DockEdge.Bottom) == "屏幕底部居中显示固定的应用和正在运行的应用", "底部启用说明应保持原文");
    Assert(DockEdgeWording.ReserveLabel(DockEdge.Bottom) == "始终显示，保留底部空间", "底部预留选项应保持原文");
    Assert(DockEdgeWording.ReserveAutomationName(DockEdge.Bottom) == "始终显示，并保留屏幕底部空间", "底部预留选项朗读名应保持原文");
    Assert(DockEdgeWording.GapHeader(DockEdge.Bottom) == "底部留白", "底部间距为预留条内的总留白");
    Assert(DockEdgeWording.MaximizeReleaseHeader(DockEdge.Bottom) == "最大化窗口时临时隐藏并释放底部空间", "底部最大化释放标题应保持原文");
    Assert(DockEdgeWording.MaximizeReleaseDescription(DockEdge.Bottom).Contains("鼠标移到屏幕底边或把手"), "底部最大化释放说明应保持原文");

    foreach (var (edge, side) in new[] { (DockEdge.Left, "左侧"), (DockEdge.Right, "右侧") })
    {
        var texts = new[]
        {
            DockEdgeWording.PageSubtitle(edge), DockEdgeWording.EnabledDescription(edge),
            DockEdgeWording.ReserveLabel(edge), DockEdgeWording.ReserveAutomationName(edge),
            DockEdgeWording.AdvancedCaption(edge), DockEdgeWording.GapHeader(edge),
            DockEdgeWording.GapDescription(edge), DockEdgeWording.GapAutomationName(edge),
            DockEdgeWording.MaximizeReleaseHeader(edge), DockEdgeWording.MaximizeReleaseDescription(edge)
        };
        Assert(texts.All(text => !text.Contains('底')), $"{side}停靠的设置文案不应再出现“底”字");
        Assert(DockEdgeWording.ReserveLabel(edge).Contains(side), $"{side}停靠的预留选项应写明{side}");
    }
}

static void TestDockSideDocking()
{
    // 1. 停靠位置规范化：仅支持底部、左侧、右侧；顶部及非法值回落到底部。
    AssertEqual(DockEdge.Bottom, DockEdgeRules.Normalize(DockEdge.Bottom), "底部停靠应保持");
    AssertEqual(DockEdge.Left, DockEdgeRules.Normalize(DockEdge.Left), "左侧停靠应保持");
    AssertEqual(DockEdge.Right, DockEdgeRules.Normalize(DockEdge.Right), "右侧停靠应保持");
    AssertEqual(DockEdge.Bottom, DockEdgeRules.Normalize(DockEdge.Top), "不支持顶部停靠（避免与顶部信息条冲突），应回落到底部");
    AssertEqual(DockEdge.Bottom, DockEdgeRules.Normalize((DockEdge)99), "非法停靠边枚举应回落到底部");
    Assert(!DockEdgeRules.IsVertical(DockEdge.Bottom), "底部为横向排布");
    Assert(DockEdgeRules.IsVertical(DockEdge.Left) && DockEdgeRules.IsVertical(DockEdge.Right), "左右为纵向排布");

    var normalizedState = new DockState { Edge = DockEdge.Top };
    DockPinRules.Normalize(normalizedState);
    AssertEqual(DockEdge.Bottom, normalizedState.Edge, "DockPinRules.Normalize 应把顶部停靠纠正为底部");

    // 2. 放大锚点与向屏幕内侧隆起方向。
    AssertEqual((0.5d, 1d), DockEdgeRules.MagnificationOrigin(DockEdge.Bottom), "底部锚点在底边中点");
    AssertEqual((0d, 0.5d), DockEdgeRules.MagnificationOrigin(DockEdge.Left), "左侧锚点在左边中点（向右放大）");
    AssertEqual((1d, 0.5d), DockEdgeRules.MagnificationOrigin(DockEdge.Right), "右侧锚点在右边中点（向左放大）");

    var bottomLift = DockEdgeRules.ComputeLiftVectorDip(DockEdge.Bottom, 1.5d, 40d, MotionLevel.Standard);
    var leftLift = DockEdgeRules.ComputeLiftVectorDip(DockEdge.Left, 1.5d, 40d, MotionLevel.Standard);
    var rightLift = DockEdgeRules.ComputeLiftVectorDip(DockEdge.Right, 1.5d, 40d, MotionLevel.Standard);
    Assert(bottomLift.X == 0d && bottomLift.Y < 0d, "底部停靠放大时应向上隆起");
    Assert(leftLift.X > 0d && leftLift.Y == 0d, "左侧停靠放大时应向右（屏幕内侧）隆起");
    Assert(rightLift.X < 0d && rightLift.Y == 0d, "右侧停靠放大时应向左（屏幕内侧）隆起");
    AssertEqual(Math.Abs(bottomLift.Y), Math.Abs(leftLift.X), "左右隆起幅度应与底部一致");
    AssertEqual((0d, 0d), DockEdgeRules.ComputeLiftVectorDip(DockEdge.Left, 1.5d, 40d, MotionLevel.Reduced), "减弱档不应产生位移");

    // 3. 放大透明留白扩展、SetWindowRgn 命中区域与玻璃背板裁剪。
    var monitor = new PixelRect(0, 0, 1920, 1080);
    var leftPlacement = new PixelRect(12, 240, 80, 840);
    var leftExpanded = DockEdgeRules.ExpandWindowForOverflow(leftPlacement, monitor, DockEdge.Left, 44);
    AssertEqual(new PixelRect(12, 240, 124, 840), leftExpanded, "左侧停靠放大留白应向右扩展");
    var leftRegion = DockMagnificationRules.ComputeHitRegionRect(leftExpanded.Width, leftExpanded.Height, DockEdge.Left, 44, false, false);
    AssertEqual(new PixelRect(0, 0, 68, 600), leftRegion!.Value, "左侧停靠常态命中区域应排除右侧 44px 透明留白");
    var (leftBackdrop, leftInsetX, leftInsetY) = DockMagnificationRules.ComputeBackdropSurfaceBounds(leftExpanded, 0, 0, 68, 600, false);
    AssertEqual(new PixelRect(12, 240, 80, 840), leftBackdrop, "左侧停靠玻璃背板应仅覆盖本体，不覆盖右侧透明留白");
    Assert(leftInsetX == 0 && leftInsetY == 0, "左侧停靠背板原点无偏移");

    var rightPlacement = new PixelRect(1840, 240, 1908, 840);
    var rightExpanded = DockEdgeRules.ExpandWindowForOverflow(rightPlacement, monitor, DockEdge.Right, 44);
    AssertEqual(new PixelRect(1796, 240, 1908, 840), rightExpanded, "右侧停靠放大留白应向左扩展");
    var rightRegion = DockMagnificationRules.ComputeHitRegionRect(rightExpanded.Width, rightExpanded.Height, DockEdge.Right, 44, false, false);
    AssertEqual(new PixelRect(44, 0, 112, 600), rightRegion!.Value, "右侧停靠常态命中区域应排除左侧 44px 透明留白");
    var (rightBackdrop, rightInsetX, rightInsetY) = DockMagnificationRules.ComputeBackdropSurfaceBounds(rightExpanded, 44, 0, 68, 600, false);
    AssertEqual(new PixelRect(1840, 240, 1908, 840), rightBackdrop, "右侧停靠玻璃背板应向右缩进 44px 仅覆盖本体");
    Assert(rightInsetX == 44 && rightInsetY == 0, "右侧停靠背板应记录 44px 左侧偏移");

    // 4. AppBar 预留校验、工作区边对齐与顶部信息条/底部任务栏共存避让。
    var leftStrip = new PixelRect(0, 32, 96, 1032);
    Assert(AppBarReservationState.IsValidStrip(leftStrip, monitor, 68, DockEdge.Left), "有效左侧预留条应通过校验");
    Assert(!AppBarReservationState.IsValidStrip(new PixelRect(0, 32, 20, 1032), monitor, 68, DockEdge.Left), "宽度不足的左侧预留条应判无效");
    AssertEqual(new PixelRect(0, 32, 96, 1032), DockEdgeRules.AdjustQueriedAppBarStrip(new PixelRect(0, 32, 120, 1032), DockEdge.Left, 96), "左侧查询结果应按左侧基准保留厚度");
    AssertEqual(new PixelRect(1824, 32, 1920, 1032), DockEdgeRules.AdjustQueriedAppBarStrip(new PixelRect(1800, 32, 1920, 1032), DockEdge.Right, 96), "右侧查询结果应按右侧基准保留厚度");
    AssertEqual((96, 96), DockEdgeRules.WorkAreaEdgesForCheck(new PixelRect(96, 32, 1920, 1032), leftStrip, DockEdge.Left), "左侧预留条应比对工作区 Left 与预留条 Right");
    AssertEqual((1824, 1824), DockEdgeRules.WorkAreaEdgesForCheck(new PixelRect(0, 32, 1824, 1032), new PixelRect(1824, 32, 1920, 1032), DockEdge.Right), "右侧预留条应比对工作区 Right 与预留条 Left");

    var safeVertical = DockEdgeRules.ComputeSafeVerticalBounds(
        monitor,
        liveWorkArea: new PixelRect(0, 0, 1920, 1032),
        nativeTaskbarSafeArea: new PixelRect(0, 0, 1920, 1032),
        topBarBottomPx: 40);
    AssertEqual(new PixelRect(0, 40, 1920, 1032), safeVertical, "左右 Dock 纵向范围应避开顶部信息条（Top=40）与底部任务栏（Bottom=1032）");
    var clippedLeft = DockEdgeRules.ClipStripCrossAxis(new PixelRect(0, 0, 96, 1080), safeVertical, DockEdge.Left);
    AssertEqual(new PixelRect(0, 40, 96, 1032), clippedLeft, "裁剪后的左侧预留条不得与顶栏或底栏重叠");
    AssertEqual(992, DockEdgeRules.AvailableExtentPixels(safeVertical, DockEdge.Left), "左右 Dock 可用长度应取纵向高度");

    // 5. 自动隐藏触发区与任务栏共存判定。
    var bottomTaskbarWorkArea = new PixelRect(0, 0, 1920, 1032);
    Assert(DockRevealRules.IsEdgeFree(bottomTaskbarWorkArea, monitor, DockEdge.Left), "底部任务栏不应视为占用左侧边缘");
    Assert(DockRevealRules.IsEdgeFree(bottomTaskbarWorkArea, monitor, DockEdge.Right), "底部任务栏不应视为占用右侧边缘");
    Assert(!DockRevealRules.IsEdgeFree(new PixelRect(60, 0, 1920, 1080), monitor, DockEdge.Left), "左侧任务栏应视为占用左侧边缘");

    Assert(DockRevealRules.IsInRevealZone(0, 500, leftPlacement, monitor, 2, DockEdge.Left), "指针贴屏幕左边缘应在左侧唤出区");
    Assert(DockRevealRules.IsInRevealZone(10, 500, leftPlacement, monitor, 2, DockEdge.Left), "指针穿越左缘与悬空 Dock 间空隙时应保持在唤出区");
    Assert(!DockRevealRules.IsInRevealZone(50, 500, leftPlacement, monitor, 2, DockEdge.Left), "深入屏幕内部不在左侧唤出区");
    Assert(!DockRevealRules.IsInRevealZone(0, 100, leftPlacement, monitor, 2, DockEdge.Left), "纵向超出 Dock 范围不应触发左侧唤出");
    Assert(DockRevealRules.IsInRevealZone(1919, 500, rightPlacement, monitor, 2, DockEdge.Right), "指针贴屏幕右边缘应在右侧唤出区");
    Assert(DockRevealRules.IsInRevealZone(1910, 500, rightPlacement, monitor, 2, DockEdge.Right), "指针穿越右缘与悬空 Dock 间空隙时应保持在唤出区");
    Assert(!DockRevealRules.IsInRevealZone(1860, 500, rightPlacement, monitor, 2, DockEdge.Right), "深入屏幕内部不在右侧唤出区");

    // 6. 隐藏把手默认角位与纵向展开、重现锚点、Y 轴拖拽排序索引。
    var leftHandle = DockHandleGeometry.Default(bottomTaskbarWorkArea, 44, 16, 28, DockEdge.Left);
    AssertEqual(new PixelRect(28, 972, 72, 1016), leftHandle, "左侧 Dock 默认把手应贴近左下工作区");
    var leftHandleExpanded = DockHandleGeometry.ExpandedDock(leftHandle, bottomTaskbarWorkArea, 68, 400, 8, DockEdge.Left);
    Assert(leftHandleExpanded.Width == 68 && leftHandleExpanded.Height == 400 && leftHandleExpanded.Bottom <= leftHandle.Top - 8,
        "左下把手展开左侧 Dock 时应纵向向上生长");
    AssertEqual((0d, 300d), DockEdgeRules.StripAnchorPointDip(leftPlacement, DockEdge.Left, 1d), "左侧重现锚点在左边中点");
    AssertEqual((68d, 300d), DockEdgeRules.StripAnchorPointDip(rightPlacement, DockEdge.Right, 1d), "右侧重现锚点在右边中点");

    AssertEqual(1, DockEdgeRules.ComputePinInsertIndex(1, pointerAxis: 10d, itemLength: 56d, pinnedCount: 4), "拖入上半格应插在目标之前");
    AssertEqual(2, DockEdgeRules.ComputePinInsertIndex(1, pointerAxis: 40d, itemLength: 56d, pinnedCount: 4), "拖入下半格应插在目标之后");
    AssertEqual(2, DockEdgeRules.ComputePinMoveIndex(sourceIndex: 0, targetIndex: 2, pointerAxis: 40d, itemLength: 56d, pinnedCount: 4), "从上方拖到目标下半格应落在目标位置");
    AssertEqual(1, DockEdgeRules.ComputePinMoveIndex(sourceIndex: 3, targetIndex: 1, pointerAxis: 10d, itemLength: 56d, pinnedCount: 4), "从下方拖到目标上半格应落在目标位置");

    // 7. Schema v57 -> v58 迁移与持久化往返。
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-dock-edge-{Guid.NewGuid():N}");
    try
    {
        Directory.CreateDirectory(temp);
        var store = new LocalStateStore(temp);
        File.WriteAllText(store.StatePath, """{ "SchemaVersion": 57, "Dock": { "IsEnabled": true, "IconSize": 48 } }""");
        var migrated = store.Load();
        AssertEqual(AppState.CurrentSchemaVersion, migrated.SchemaVersion, "v57 状态应迁移到最新 Schema 版本");
        AssertEqual(DockEdge.Bottom, migrated.Dock.Edge, "旧配置缺省停靠位置应迁移为底部");
        AssertEqual(48d, migrated.Dock.IconSize, "迁移不得丢失原有 Dock 设置");

        migrated.Dock.Edge = DockEdge.Right;
        store.Save(migrated);
        var reloaded = store.Load();
        AssertEqual(DockEdge.Right, reloaded.Dock.Edge, "右侧停靠设置应完整持久化往返");

        File.WriteAllText(store.StatePath, """{ "SchemaVersion": 58, "Dock": { "Edge": 1 } }""");
        var sanitized = store.Load();
        AssertEqual(DockEdge.Bottom, sanitized.Dock.Edge, "手工写入的顶部停靠枚举在加载时应被规范化为底部");
    }
    finally
    {
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, true);
        }
    }
}

static void TestDockQuitRules()
{
    Assert(DockQuitRules.IsProtectedExecutable(@"C:\Windows\explorer.exe"), "不能允许结束 explorer.exe");
    Assert(DockQuitRules.IsProtectedExecutable(@"C:\Windows\System32\ApplicationFrameHost.exe"), "不能允许结束 ApplicationFrameHost.exe");
    Assert(DockQuitRules.IsProtectedExecutable(@"C:\Users\demo\AppData\Local\Programs\BingLan\BingLan.exe"), "不能允许结束冰蓝桌面自身");
    Assert(!DockQuitRules.IsProtectedExecutable(@"D:\App\Weixin\Weixin.exe"), "普通桌面应用不应被保护拦截");

    var explorerPin = new DockPinnedApp { DisplayName = "资源管理器", ExecutablePath = @"C:\Windows\explorer.exe" };
    Assert(!DockQuitRules.CanOfferQuit(new DockItem("exe:explorer", "资源管理器", explorerPin, null)),
        "资源管理器不应显示结束应用入口");

    var pathPin = new DockPinnedApp { DisplayName = "下载", TargetPath = @"C:\Users\demo\Downloads" };
    Assert(!DockQuitRules.CanOfferQuit(new DockItem("path:dl", "下载", pathPin, null)),
        "固定文件/文件夹不应显示结束应用入口");

    var wechatPin = new DockPinnedApp { DisplayName = "微信", ExecutablePath = @"D:\App\Weixin\Weixin.exe" };
    Assert(DockQuitRules.CanOfferQuit(new DockItem("exe:weixin", "微信", wechatPin, null)),
        "固定在 Dock 的普通应用即使收进托盘也应提供结束后台应用入口");

    var dingTalkPin = new DockPinnedApp { DisplayName = "钉钉", ExecutablePath = @"D:\App\GRP\DingtalkLauncher.exe" };
    var emptySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    Assert(DockQuitRules.MatchesProcess(dingTalkPin, emptySet, emptySet, @"D:\App\GRP\main\current\GRP.exe", null),
        "启动器固定项应能匹配子目录中的真实进程");
    Assert(!DockQuitRules.MatchesProcess(dingTalkPin, emptySet, emptySet, @"C:\Windows\explorer.exe", null),
        "保护列表中的进程无论如何不得被匹配");

    var uwpPin = new DockPinnedApp { DisplayName = "ChatGPT", AppUserModelId = "OpenAI.Codex_2p2nqsd0c76g0!App" };
    Assert(DockQuitRules.CanOfferQuit(new DockItem("aumid:codex", "ChatGPT", uwpPin, null)),
        "普通商店/UWP 应用应允许提供结束应用入口");
    Assert(DockQuitRules.MatchesProcess(uwpPin, emptySet, emptySet, @"C:\Program Files\WindowsApps\OpenAI\Codex.exe", "OpenAI.Codex_2p2nqsd0c76g0!App"),
        "商店应用应按 AUMID 匹配真实进程而非宿主");
    Assert(!DockQuitRules.MatchesProcess(uwpPin, emptySet, emptySet, @"C:\Windows\System32\ApplicationFrameHost.exe", "OpenAI.Codex_2p2nqsd0c76g0!App"),
        "不得匹配 ApplicationFrameHost.exe 共享宿主");

    var edgePin = new DockPinnedApp { DisplayName = "Edge", ExecutablePath = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" };
    var pwaPin = new DockPinnedApp
    {
        DisplayName = "Notion PWA",
        ExecutablePath = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        Arguments = "--profile-directory=Default --app-id=abcdef"
    };
    var edgeItem = new DockItem("exe:msedge", "Edge", edgePin, null);
    var pwaItem = new DockItem("aumid:MSEdge._crx_abcdef", "Notion PWA", pwaPin, null);
    Assert(!DockQuitRules.CanOfferQuit(pwaItem),
        "浏览器 PWA 共享宿主进程，不得提供进程级结束应用以免误杀浏览器");
    Assert(!DockQuitRules.CanOfferQuit(edgeItem, [edgeItem, pwaItem]),
        "同一可执行文件被多个 Dock 项共享时不得按进程名全杀");
    Assert(DockQuitRules.CanOfferQuit(edgeItem, [edgeItem]),
        "没有其他共享项时普通浏览器项仍允许结束应用");
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void TestSurfaceMonitorTargets()
{
    SurfaceMonitorTarget[] initial = [new("device:A", true, true), new("device:B", false, true)];
    SurfaceMonitorTarget[] swapped = [new("device:B", true, true), new("device:A", false, true)];
    AssertEqual(0, SurfaceMonitorTargetRules.ResolveIndex(null, initial), "默认跟随当前主屏");
    AssertEqual(0, SurfaceMonitorTargetRules.ResolveIndex(null, swapped), "Windows 更换主屏后应跟随");
    AssertEqual(1, SurfaceMonitorTargetRules.ResolveIndex("device:B", initial), "可固定副屏");
    AssertEqual(0, SurfaceMonitorTargetRules.ResolveIndex("device:B", swapped), "固定设备成为主屏后仍指向同一设备");
    AssertEqual(1, SurfaceMonitorTargetRules.ResolveIndex("device:A", swapped), "固定原主屏不应跟随主屏变化");
    Assert(SurfaceMonitorTargetRules.ResolveIndex("device:B", [initial[0]]) is null, "固定设备断开不能回退其他屏幕");
    AssertEqual(1, SurfaceMonitorTargetRules.ResolveIndex("device:B", initial), "同一设备重连后恢复原选择");
    Assert(SurfaceMonitorTargetRules.ResolveIndex("slot:DISPLAY1", [new("slot:DISPLAY1", true, false)]) is null,
        "无持久身份的显示器不能用临时编号固定");
    Assert(SurfaceMonitorTargetRules.ResolveIndex("device:A", [initial[0], initial[0]]) is null,
        "身份有歧义时不能任意选中一台");
    Assert(SurfaceMonitorTargetRules.ResolveIndex(null, []) is null, "没有连接的主屏时保持隐藏");

    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-surface-target-{Guid.NewGuid():N}");
    try
    {
        var store = new LocalStateStore(temp);
        var state = LocalStateStore.CreateDefault();
        state.Dock.MonitorKey = "device:A";
        state.TopBar.MonitorKey = "device:B";
        store.Save(state);
        var loaded = store.Load();
        AssertEqual("device:A", loaded.Dock.MonitorKey, "Dock 的目标设备应保存");
        AssertEqual("device:B", loaded.TopBar.MonitorKey, "顶栏的目标设备应独立保存");
        var package = ThemeRules.Export(loaded, "目标隔离", new ThemeArea(0, 0, 1920, 1040), new Version(0, 1, 0));
        var json = System.Text.Json.JsonSerializer.Serialize(package);
        Assert(!json.Contains("device:A", StringComparison.Ordinal) && !json.Contains("device:B", StringComparison.Ordinal),
            "主题导出不得包含物理显示器身份");
        state.Dock.MonitorKey = null;
        state.Dock.MonitorDeviceName = @"\\.\DISPLAY2";
        state.TopBar.MonitorKey = null;
        state.TopBar.MonitorDeviceName = @"\\.\DISPLAY1";
        state.MultiScreen = new MultiScreenState { IsEnabled = true };
        DesktopModeRules.Apply(DesktopMode.AppleStyle, state.Dock, state.Taskbar, state.TopBar, state.DesktopExperience,
            updateInformationCards: false);
        store.Save(state);
        loaded = store.Load();
        AssertEqual(@"\\.\DISPLAY2", loaded.Dock.MonitorDeviceName, "兼容读取旧 Dock 目标名称");
        AssertEqual(@"\\.\DISPLAY1", loaded.TopBar.MonitorDeviceName, "兼容读取旧顶栏目标名称");
        Assert(loaded.Dock.MonitorKey is null && loaded.TopBar.MonitorKey is null, "旧名称不能自动迁移为当前连接设备");
        Assert(loaded.Dock.IsEnabled && loaded.TopBar.IsEnabled
            && SurfaceMonitorTargetRules.ResolveIndex(loaded.Dock.MonitorKey, initial) == 0
            && SurfaceMonitorTargetRules.ResolveIndex(loaded.TopBar.MonitorKey, initial) == 0,
            "苹果式下，两条栏只有旧目标名称时应都能跟随 Windows 主屏");
    }
    finally
    {
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
    }
}

static void TestTransientPopupSmartHideRules()
{
    Assert(DockVacateRules.IsTransientPopupForSmartHide(
            "#32768",
            isZoomed: false,
            isPopup: true,
            isToolWindow: false,
            hasStandardResizableFrame: false,
            isAppWindow: false),
        "Win32 右键菜单 #32768 应识别为瞬态弹窗");
    Assert(DockVacateRules.IsTransientPopupForSmartHide(
            "CorelPopupMenu",
            isZoomed: false,
            isPopup: true,
            isToolWindow: false,
            hasStandardResizableFrame: false,
            isAppWindow: false),
        "应用自绘无框 WS_POPUP 右键菜单应识别为瞬态弹窗");
    Assert(DockVacateRules.IsTransientPopupForSmartHide(
            "#32770",
            isZoomed: false,
            isPopup: true,
            isToolWindow: false,
            hasStandardResizableFrame: true,
            isAppWindow: false),
        "应用弹出的标准对话框 #32770 应识别为瞬态弹窗");
    Assert(!DockVacateRules.IsTransientPopupForSmartHide(
            "Notepad",
            isZoomed: false,
            isPopup: false,
            isToolWindow: false,
            hasStandardResizableFrame: true,
            isAppWindow: true),
        "普通可调大小的主应用窗口不得识别为瞬态弹窗");
    Assert(!DockVacateRules.IsTransientPopupForSmartHide(
            "CorelMainFrame",
            isZoomed: true,
            isPopup: true,
            isToolWindow: false,
            hasStandardResizableFrame: false,
            isAppWindow: false),
        "最大化窗口不得识别为瞬态弹窗");

    var merged = DockVacateRules.ResolveEffectiveSmartHideOverlap(
        foregroundOverlapsDock: false,
        foregroundMaximizedOnDockMonitor: false,
        backingOverlapsDock: true,
        backingMaximizedOnDockMonitor: true);
    Assert(merged is { WindowOverlapsDock: true, OverlapIsMaximizedWindow: true },
        "右键菜单自身不压 Dock 时应继承背后最大化宿主窗口的重叠与最大化状态");

    var nonOverlapping = DockVacateRules.ResolveEffectiveSmartHideOverlap(
        foregroundOverlapsDock: false,
        foregroundMaximizedOnDockMonitor: false,
        backingOverlapsDock: false,
        backingMaximizedOnDockMonitor: false);
    Assert(nonOverlapping is { WindowOverlapsDock: false, OverlapIsMaximizedWindow: false },
        "前台与宿主均未遮挡 Dock 时不应视为重叠");
}

static void TestSystemSurfaceYieldAndEdgeInference()
{
    var monitor = new PixelRect(0, 0, 1920, 1080);
    var dock = new PixelRect(650, 960, 1270, 1032);
    var dockAtScreenEdge = dock with { Top = 992, Bottom = 1064 };
    var taskbar = new PixelRect(0, 1032, 1920, 1080);
    var collapsedTaskbar = new PixelRect(0, 1078, 1920, 1126);
    var overflow = new PixelRect(1550, 880, 1850, 1032);
    var sameScreenOverlap = overflow with { Left = 1200 };
    var otherScreenPopup = new PixelRect(-450, 880, -150, 1032);

    var popup = ShellSurfaceWindows.ClassifySystemMenu("TopLevelWindowForOverflowXamlIsland", "explorer");
    const string coreWindow = "Windows.UI.Core.CoreWindow";
    var toast = new PixelRect(1326, 800, 1920, 1000);
    foreach (var surface in new[]
    {
        ShellSurfaceWindows.ClassifySystemMenu(coreWindow, "ShellExperienceHost", "新通知"),
        ShellSurfaceWindows.ClassifySystemMenu(coreWindow, "SHELLHOST", "New notification"),
        ShellSurfaceWindows.ClassifySystemMenu(coreWindow, "ShellExperienceHost", isPresented: false)
    })
    {
        Assert(surface == SystemSurfaceKind.PassiveShellWindow
            && !ShellSurfaceWindows.IsOpenSystemMenu(surface, toast)
            && !DockVacateRules.ShouldYieldToSystemSurface(surface, toast, monitor, dock)
            && !DockVacateRules.ShouldYieldToSystemSurface(surface, toast, monitor, dockAtScreenEdge with { Right = 1600 })
            && !DockVacateRules.ShouldYieldToSystemSurface(surface, default, monitor, dock)
            && TaskbarFullHideRules.Classify(coreWindow, surface) == TaskbarFullHideForeground.Ordinary,
            "普通通知即使获焦、覆盖 Dock 或收起后保留焦点，也不能触发 Dock 避让或唤出任务栏");
    }
    Assert(ShellSurfaceWindows.ClassifySystemMenu(coreWindow, "OtherApp", "新通知") == SystemSurfaceKind.None,
        "普通应用的同名窗口仍按应用处理");
    foreach (var (process, caption) in new[]
    {
        ("ShellExperienceHost", "开始"), ("ShellExperienceHost", "通知中心"),
        ("StartMenuExperienceHost", "开始"), ("SearchHost", "搜索")
    })
    {
        var panel = ShellSurfaceWindows.ClassifySystemMenu(coreWindow, process, caption);
        Assert(DockVacateRules.ShouldYieldToSystemSurface(panel, default, monitor, dock)
            && TaskbarFullHideRules.Classify(coreWindow, panel) == TaskbarFullHideForeground.Panel,
            $"原生交互面板仍应触发避让：{process}/{caption}");
    }
    Assert(!ShellSurfaceWindows.IsOpenSystemMenu(SystemSurfaceKind.Taskbar, default)
        && ShellSurfaceWindows.IsOpenSystemMenu(SystemSurfaceKind.Taskbar, taskbar),
        "完全隐藏的任务栏即使子窗口仍有焦点也不能关闭账号菜单，可见时仍应避让");
    Assert(!ShellSurfaceWindows.IsOpenSystemMenu(popup, default)
        && ShellSurfaceWindows.IsOpenSystemMenu(popup, overflow),
        "托盘浮层收起后即使保留前台也不能关掉微信选择菜单，真正打开时仍应避让");
    Assert(ShellSurfaceWindows.IsOpenSystemMenu(SystemSurfaceKind.GlobalSystemMenu, default),
        "开始菜单和快速设置不依赖托盘弹窗范围");
    Assert(!DockVacateRules.ShouldYieldToSystemSurface(SystemSurfaceKind.Taskbar, taskbar, monitor, dock),
        "获焦的同边任务栏与 Dock 并排时，Dock 保持显示");
    Assert(!DockVacateRules.ShouldYieldToSystemSurface(SystemSurfaceKind.Taskbar, collapsedTaskbar, monitor, dockAtScreenEdge),
        "自动隐藏任务栏只剩 2 像素时，获焦也不应收起 Dock");
    Assert(DockVacateRules.ShouldYieldToSystemSurface(SystemSurfaceKind.Taskbar, taskbar, monitor, dockAtScreenEdge),
        "原生任务栏滑入 Dock 区域时应获让位");
    Assert(!DockVacateRules.ShouldYieldToSystemSurface(SystemSurfaceKind.TaskbarPopup, overflow, monitor, dock),
        "同边的托盘弹窗在 Dock 旁边时应保持 Dock 显示");
    Assert(!DockVacateRules.ShouldYieldToSystemSurface(SystemSurfaceKind.TaskbarPopup, otherScreenPopup, monitor, dock),
        "左侧副屏的托盘弹窗不应收起主屏 Dock");
    Assert(DockVacateRules.ShouldYieldToSystemSurface(SystemSurfaceKind.TaskbarPopup, sameScreenOverlap, monitor, dock),
        "原生托盘弹窗实际遮挡 Dock 时应让位");
    Assert(!DockVacateRules.ShouldYieldToSystemSurface(SystemSurfaceKind.TaskbarPopup, monitor, monitor, dock),
        "全屏大小的托盘宿主矩形不能当作弹窗实际范围");
    Assert(!DockVacateRules.ShouldYieldToSystemSurface(SystemSurfaceKind.TaskbarPopup, default, monitor, dock),
        "未显示的托盘弹窗没有可见范围");
    Assert(!DockVacateRules.ShouldYieldToSystemSurface(SystemSurfaceKind.None, monitor, monitor, dock),
        "新取得前台的应用应按窗口遮挡规则评估");
    Assert(DockVacateRules.ShouldYieldToSystemSurface(SystemSurfaceKind.GlobalSystemMenu, default, monitor, dock),
        "开始菜单或快速设置继续触发系统面板让位");

    AssertEqual(
        DockEdge.Right,
        TaskbarLayoutRules.InferDockedEdge(new PixelRect(1856, 60, 1920, 1020), monitor),
        "非满高的右侧竖排任务栏应能推断为右侧边缘");
    AssertEqual(
        DockEdge.Left,
        TaskbarLayoutRules.InferDockedEdge(new PixelRect(0, 40, 64, 1040), monitor),
        "非满高的左侧竖排任务栏应能推断为左侧边缘");
    Assert(
        TaskbarLayoutRules.InferDockedEdge(new PixelRect(500, 300, 1100, 700), monitor) is null,
        "屏幕中央普通矩形不应误判为贴边任务栏");

    Assert(
        TaskbarLayoutRules.IsCollapsedAutoHideTaskbar(new PixelRect(0, 1078, 1920, 1080), monitor, DockEdge.Bottom),
        "底边 2px 细条应识别为已折叠自动隐藏任务栏");
    Assert(
        !TaskbarLayoutRules.IsCollapsedAutoHideTaskbar(new PixelRect(0, 1032, 1920, 1080), monitor, DockEdge.Bottom),
        "底边 48px 展开任务栏不应识别为已折叠");
    Assert(
        TaskbarLayoutRules.IsCollapsedAutoHideTaskbar(new PixelRect(1918, 0, 1920, 1080), monitor, DockEdge.Right),
        "右边 2px 细条应识别为已折叠自动隐藏任务栏");
    Assert(
        !TaskbarLayoutRules.IsCollapsedAutoHideTaskbar(new PixelRect(1860, 0, 1920, 1080), monitor, DockEdge.Right),
        "右边 60px 展开任务栏不应识别为已折叠");
}

static void TestTaskbarPassiveFocusRules()
{
    Assert(TaskbarPassiveFocusRules.ShouldRecordMinimize(isTaskbarOrShellWindow: false, pointerInTaskbar: false),
        "普通窗口在任务栏外最小化时应记录");
    Assert(!TaskbarPassiveFocusRules.ShouldRecordMinimize(isTaskbarOrShellWindow: true, pointerInTaskbar: false),
        "外壳或任务栏窗口自身最小化事件不应记录");
    Assert(!TaskbarPassiveFocusRules.ShouldRecordMinimize(isTaskbarOrShellWindow: false, pointerInTaskbar: true),
        "鼠标在任务栏内点击图标最小化时不应拦截任务栏焦点");

    var valid = new TaskbarPassiveFocusInput(
        IsTaskbarForeground: true,
        AutoHideEnabled: true,
        ElapsedSinceMinimizeMs: 120,
        MinimizedWindowStillIconic: true,
        HasNewUserInput: false,
        HasVisibleApplicationWindow: false,
        PointerInTaskbarOrEdge: false,
        AnyModifierHeld: false,
        AnyMouseButtonDown: false,
        HasAttentionFlash: false,
        SystemPopupOpen: false);
    Assert(TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(valid),
        "满足全部门禁时应将最小化后被动落到任务栏的焦点归还桌面");
    Assert(TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(valid with { ElapsedSinceMinimizeMs = TaskbarPassiveFocusRules.MinimizeGraceWindowMs }),
        "宽限窗口上界内仍应允许焦点归还");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(valid with { ElapsedSinceMinimizeMs = TaskbarPassiveFocusRules.MinimizeGraceWindowMs + 1 }),
        "超过最小化宽限窗口后不得干预任务栏焦点");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(valid with { MinimizedWindowStillIconic = false }),
        "应用开始还原后不得将焦点归还桌面");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(valid with { HasNewUserInput = true }),
        "最小化后收到明确的新主动输入标记时不得接管前台");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(valid with { HasVisibleApplicationWindow = true }),
        "仍有窗口可见时不得将焦点切回桌面");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(valid with { AutoHideEnabled = false }),
        "未开启系统自动隐藏时无需干预任务栏焦点");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(valid with { PointerInTaskbarOrEdge = true }),
        "光标靠近任务栏或屏幕边缘时不得夺走焦点");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(valid with { AnyModifierHeld = true }),
        "按下修饰键期间暂不立即夺走焦点");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(valid with { AnyMouseButtonDown = true }),
        "鼠标按键按下期间不得夺走焦点");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(valid with { HasAttentionFlash = true }),
        "存在应用闪烁提醒时不得压制任务栏");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(valid with { SystemPopupOpen = true }),
        "开始菜单或快速设置已打开时不得干预");

    Assert(TaskbarPassiveFocusRules.HasStationaryPostMinimizeInput(
            hadModifierAtMinimizeStart: false,
            inputTickAtMinimize: 1000,
            currentInputTick: 1080,
            originCursorX: 1850,
            originCursorY: 18,
            currentCursorX: 1850,
            currentCursorY: 18),
        "鼠标最小化后光标未动而输入时间戳推进（如按下并松开 Win+T/Win+B）应识别为主动新输入");
    Assert(!TaskbarPassiveFocusRules.HasStationaryPostMinimizeInput(
            hadModifierAtMinimizeStart: false,
            inputTickAtMinimize: 1000,
            currentInputTick: 1080,
            originCursorX: 1850,
            originCursorY: 18,
            currentCursorX: 1848,
            currentCursorY: 20),
        "鼠标最小化后手部远离任务栏的自然位移不应误判为主动放弃");
    Assert(!TaskbarPassiveFocusRules.HasStationaryPostMinimizeInput(
            hadModifierAtMinimizeStart: true,
            inputTickAtMinimize: 1000,
            currentInputTick: 1080,
            originCursorX: 960,
            originCursorY: 540,
            currentCursorX: 960,
            currentCursorY: 540),
        "键盘快捷键（如 Win+M / Win+Down）发起的最小化在松键刷新时间戳时不应自取消");

    Assert(TaskbarPassiveFocusRules.ShouldDeferWhileInputHeld(
            isTaskbarForeground: true,
            autoHideEnabled: true,
            elapsedMs: 120,
            targetGoneOrIconic: true,
            pointerInTaskbarOrEdge: false,
            anyModifierHeld: true,
            anyMouseButtonDown: false,
            systemPopupOpen: false),
        "快捷键（如 Win+M / Alt+F4）尚未松开时应延后复核而非永久放弃");
    Assert(!TaskbarPassiveFocusRules.ShouldDeferWhileInputHeld(
            isTaskbarForeground: true,
            autoHideEnabled: true,
            elapsedMs: 120,
            targetGoneOrIconic: true,
            pointerInTaskbarOrEdge: true,
            anyModifierHeld: true,
            anyMouseButtonDown: false,
            systemPopupOpen: false),
        "指针已靠近任务栏时不得延后抢焦点");

    var vanishValid = new TaskbarPassiveVanishInput(
        IsTaskbarForeground: true,
        AutoHideEnabled: true,
        ElapsedSinceVanishMs: 90,
        TrackedWindowGoneOrHidden: true,
        CameFromTaskbarNavigation: false,
        HasVisibleApplicationWindow: false,
        PointerInTaskbarOrEdge: false,
        AnyModifierHeld: false,
        AnyMouseButtonDown: false,
        HasAttentionFlash: false,
        SystemPopupOpen: false);
    Assert(TaskbarPassiveFocusRules.ShouldRestoreAfterWindowVanished(vanishValid),
        "空桌面最后一个应用关闭或隐藏到托盘被动落焦任务栏时应归还桌面焦点");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreAfterWindowVanished(vanishValid with { CameFromTaskbarNavigation = true }),
        "从 Win+B 任务栏键盘导航进入托盘菜单返回时不得打断任务栏焦点");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreAfterWindowVanished(vanishValid with { HasVisibleApplicationWindow = true }),
        "桌面仍有可见普通窗口时关闭子对话框不得把焦点拉回桌面");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreAfterWindowVanished(vanishValid with { TrackedWindowGoneOrHidden = false }),
        "活动窗口仍可见时（如按 Win+T）不得干预任务栏焦点");
    Assert(!TaskbarPassiveFocusRules.ShouldRestoreAfterWindowVanished(vanishValid with { HasNewUserInput = true }),
        "关闭最后一个窗口后若光标静止而收到新键盘输入（如按 Win+T/Win+B），不得抢回桌面焦点");
    var altF4ReleaseStationary = TaskbarPassiveFocusRules.HasStationaryPostMinimizeInput(
        hadModifierAtMinimizeStart: true,
        inputTickAtMinimize: 2000,
        currentInputTick: 2055,
        originCursorX: 960,
        originCursorY: 540,
        currentCursorX: 960,
        currentCursorY: 540);
    Assert(!altF4ReleaseStationary
        && TaskbarPassiveFocusRules.ShouldRestoreAfterWindowVanished(vanishValid with { HasNewUserInput = altF4ReleaseStationary }),
        "Alt+F4 或 Esc 关闭最后一个窗口后松开触发键刷新时间戳时，不应误判为静止新输入而取消焦点归还");

    var monitor = new PixelRect(0, 0, 1920, 1080);
    var bottomBar = new PixelRect(0, 1032, 1920, 1080);
    Assert(TaskbarPassiveFocusRules.IsPointerNearTaskbarOrEdge(960, 1050, bottomBar, monitor, DockEdge.Bottom),
        "光标在任务栏矩形内应判定为靠近任务栏");
    Assert(TaskbarPassiveFocusRules.IsPointerNearTaskbarOrEdge(960, 1075, new PixelRect(0, 1078, 1920, 1080), monitor, DockEdge.Bottom),
        "光标在底边窄带内应判定为靠近边缘");
    Assert(!TaskbarPassiveFocusRules.IsPointerNearTaskbarOrEdge(1800, 18, bottomBar, monitor, DockEdge.Bottom),
        "光标在窗口右上角最小化按钮处不应判定为靠近任务栏");
    Assert(TaskbarPassiveFocusRules.IsPointerNearTaskbarOrEdge(1915, 540, new PixelRect(1918, 0, 1920, 1080), monitor, DockEdge.Right),
        "右侧自动隐藏任务栏应检测右边缘窄带");
}

static void TestDualWeChatAttentionAndReveal()
{
    const string weixinExe = @"C:\Program Files\Tencent\Weixin\Weixin.exe";
    const string weixinVersionedExe = @"C:\Program Files\Tencent\Weixin\4.1.15\Weixin.exe";
    const string weixinHelperExe = @"C:\Program Files\Tencent\Weixin\4.1.15\WeChatAppEx.exe";
    const string wechat3Exe = @"C:\Program Files\Tencent\WeChat\WeChat.exe";

    var firstWindow = Window(1001, 14600, "微信", null, weixinExe);
    var secondWindow = Window(2001, 24600, "微信", null, weixinExe);
    var weixinPin = new DockPinnedApp { DisplayName = "微信", ExecutablePath = weixinExe };

    // 场景 1：微信 #1 可见，微信 #2 驻留托盘并收到新消息闪烁。
    var firstOnlyGroup = new WindowGroup($"exe:{weixinExe}", "微信", [firstWindow]);
    var pinnedWithFirstOpen = new DockItem(firstOnlyGroup.Key, "微信", weixinPin, firstOnlyGroup);
    var unpinnedWithFirstOpen = new DockItem(firstOnlyGroup.Key, "微信", null, firstOnlyGroup);

    var attention = new DockAttention();
    Assert(attention.Flashed(9201, 24600, 3, weixinExe), "第二实例隐藏消息窗闪烁应被记录");
    Assert(attention.Wants(pinnedWithFirstOpen), "第一实例可见时，第二实例在托盘闪烁仍须点亮 Dock 提醒");
    Assert(attention.Wants(unpinnedWithFirstOpen), "未固定场景下，第二实例在托盘闪烁也须点亮运行项提醒");
    AssertEqual(3, attention.UnreadCount(pinnedWithFirstOpen), "第二实例托盘未读数应汇总到 Dock 项");
    var entries = attention.EntriesFor(pinnedWithFirstOpen);
    AssertEqual(1, entries.Count, "应返回第二实例的提醒记录");
    AssertEqual(24600u, entries[0].ProcessId, "提醒记录应保留第二实例 PID 而非第一实例");

    // 场景 2：双开均在分组内，先闪烁 #1，再闪烁 #2，最近闪烁的 #2 必须排在最前。
    var dualGroup = new WindowGroup($"exe:{weixinExe}", "微信", [firstWindow, secondWindow]);
    var dualItem = new DockItem(dualGroup.Key, "微信", weixinPin, dualGroup);
    var recencyAttention = new DockAttention();
    recencyAttention.Flashed(1001, 14600, 1, weixinExe);
    recencyAttention.Flashed(9202, 24600, 1, weixinExe);
    var ordered = recencyAttention.EntriesFor(dualItem);
    AssertEqual(2, ordered.Count, "双开两个实例的提醒都应保留");
    AssertEqual(24600u, ordered[0].ProcessId, "后闪烁的微信 #2 应排在最前");
    Assert(recencyAttention.AttentionRank(secondWindow).CompareTo(recencyAttention.AttentionRank(firstWindow)) > 0,
        "后闪烁的 #2（即便来自隐藏消息窗）应优先于较早闪烁的 #1");

    // #1 再次闪烁（即便未读数未增加，Flashed 返回 false）后，最新顺序应更新到 #1。
    Assert(!recencyAttention.Flashed(1001, 14600, 1, weixinExe), "未读数未增加时重复闪烁不触发 UI 重建");
    AssertEqual(14600u, recencyAttention.EntriesFor(dualItem)[0].ProcessId, "再次闪烁的实例应成为最新提醒");

    // 场景 3：微信 4.x 多进程辅助子进程闪烁，按实例进程树匹配并仅清除对应实例。
    var dualHierarchy = new ProcessHierarchyEntry[]
    {
        new(14600, 500),
        new(10632, 14600),
        new(24600, 500),
        new(20632, 24600),
        new(20633, 24600)
    };
    var instance1Pids = TrayAppRevealRules.InstanceProcessIdsFor(dualHierarchy, 14600);
    var instance2Pids = TrayAppRevealRules.InstanceProcessIdsFor(dualHierarchy, 20633);
    AssertEqual(24600u, TrayAppRevealRules.ResolveRootProcessId(dualHierarchy, 20633), "辅助子进程应回溯到第二实例根 PID");
    Assert(instance2Pids.SetEquals([24600u, 20632u, 20633u]), "第二实例进程集不得串入第一实例");

    var helperAttention = new DockAttention();
    helperAttention.Flashed(9101, 10632, 1, weixinExe);
    helperAttention.Flashed(9203, 20633, 2, weixinVersionedExe);
    AssertEqual(1, helperAttention.AttentionPriority(secondWindow, instance2Pids), "辅助子进程闪烁应命中同实例主窗");
    Assert(helperAttention.HasMarkedExecutableMatching(weixinExe), "同应用/版本目录可执行文件应命中预筛");
    Assert(!helperAttention.HasMarkedExecutableMatching(@"C:\Program Files\Google\Chrome\Application\chrome.exe"), "无关应用不应命中预筛");
    Assert(helperAttention.Cleared(secondWindow.Handle, instance2Pids), "激活第二实例主窗应一并清除其辅助进程提醒");
    AssertEqual(0, helperAttention.AttentionPriority(secondWindow, instance2Pids), "清除后第二实例不再带提醒");
    AssertEqual(1, helperAttention.AttentionPriority(firstWindow, instance1Pids), "清除第二实例不得误清第一实例的提醒");

    var separateHelper = new DockAttention();
    separateHelper.Flashed(9204, 20633, 2, weixinHelperExe);
    AssertEqual(20633u, separateHelper.EntriesFor(pinnedWithFirstOpen).Single().ProcessId,
        "同安装目录下名称不同的微信辅助进程应保留其提醒 PID");
    AssertEqual(20633u, separateHelper.EntriesFor(unpinnedWithFirstOpen).Single().ProcessId,
        "未固定的微信也应关联辅助进程的提醒");
    AssertEqual(weixinVersionedExe, TrayAppRevealRules.ResolveRevealExecutable(weixinHelperExe, weixinVersionedExe),
        "点击辅助进程提醒时应使用对应实例的主程序");
    AssertEqual(weixinVersionedExe, TrayAppRevealRules.ResolveRevealExecutable(wechat3Exe, weixinVersionedExe),
        "点击不同安装版本的提醒时应优先使用消息所属实例的主程序");
    var unrelatedHelper = new DockAttention();
    unrelatedHelper.Flashed(9205, 30633, 1, @"D:\Other\WeChatAppEx.exe");
    AssertEqual(0, unrelatedHelper.EntriesFor(unpinnedWithFirstOpen).Count,
        "不同安装目录里同名的进程不应点亮此微信项");

    // 场景 4：浏览器 PWA 隔离不变量——普通 Edge 闪烁不得误点亮 PWA 固定项。
    var pwaPin = new DockPinnedApp
    {
        DisplayName = "Notion PWA",
        AppUserModelId = "MSEdge._crx_abcdef",
        ExecutablePath = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        Arguments = "--app-id=abcdef"
    };
    var pwaItem = new DockItem("aumid:MSEdge._crx_abcdef", "Notion PWA", pwaPin, null);
    var pwaAttention = new DockAttention();
    pwaAttention.Flashed(7001, 7777, 1, @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe");
    Assert(!pwaAttention.Wants(pwaItem), "普通浏览器闪烁不得误匹配带独立 AUMID 的 PWA 固定项");
}

static void TestWeChatHelperProcessIdentity()
{
    const string main = @"C:\Program Files\Tencent\Weixin\4.1.15\Weixin.exe";
    const string helper = @"C:\Program Files\Tencent\Weixin\4.1.15\WeChatAppEx.exe";
    var parents = new Dictionary<uint, uint>
    {
        [500] = 4, [501] = 500, [502] = 500, [600] = 500, [601] = 600, [602] = 601
    };
    var identities = new Dictionary<uint, TrayProcessIdentity>
    {
        [500] = new(main, 100), [501] = new(main, 110), [502] = new(helper, 120),
        [600] = new(main, 200), [601] = new(helper, 210), [602] = new(helper, 220)
    };
    TrayProcessIdentity? ReadIdentity(uint pid) => identities.TryGetValue(pid, out var identity) ? identity : null;

    var secondAccount = TrayAppRevealRules.ResolveAppInstance(602, parents, ReadIdentity);
    AssertEqual(main, secondAccount.RootExecutablePath, "微信辅助进程应追溯至最近的微信主程序");
    Assert(secondAccount.ProcessIds.SetEquals([600u, 601u, 602u]), "最近主程序由另一个主程序拉起时应只选择第二个实例");
    Assert(TrayAppRevealRules.IsVerifiedTargetInstance([new(500, 0), new(600, 500)], secondAccount.ProcessIds, 602),
        "辅助进程提醒可以确定第二个账号的唯一主进程");

    var firstAccount = TrayAppRevealRules.ResolveAppInstance(502, parents, ReadIdentity);
    Assert(firstAccount.ProcessIds.SetEquals([500u, 501u, 502u]), "首个实例的辅助提醒保留普通同名子进程，排除自己的辅助链足以标识的独立账号");
    Assert(TrayAppRevealRules.IsVerifiedTargetInstance([new(500, 0), new(501, 500)], firstAccount.ProcessIds, 502),
        "单实例下存在同名子进程不会阻止已确认的主程序唤回");
    Assert(!TrayAppRevealRules.IsVerifiedTargetInstance([new(500, 0), new(600, 500)], firstAccount.ProcessIds, 602),
        "第二个账号的提醒不能唤回首个账号");
    Assert(!TrayAppRevealRules.IsVerifiedTargetInstance([new(500, 0), new(501, 0)], firstAccount.ProcessIds, 502),
        "同一集合中存在两个独立主进程时不得猜测账号");
    var singleAccount = TrayAppRevealRules.ResolveAppInstance(501,
        new Dictionary<uint, uint> { [500] = 4, [501] = 500, [502] = 500 }, ReadIdentity);
    Assert(singleAccount.ProcessIds.SetEquals([500u, 501u, 502u]), "同名子进程仍可按已验证的父子链归并");

    identities[601] = new(helper, 300);
    var staleParent = TrayAppRevealRules.ResolveAppInstance(602, parents, ReadIdentity);
    Assert(staleParent.ProcessIds.SetEquals([602u]) && staleParent.RootExecutablePath == helper,
        "创建时间晚于辅助进程的复用父 PID 不能用于选择账号");

    var profileHelper = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Tencent", "xwechat", "xplugin", "plugins", "RadiumWMPF", "WeChatAppEx.exe");
    identities[601] = new(profileHelper, 210);
    identities[602] = new(profileHelper, 220);
    const string installedHelper = @"C:\Program Files\Tencent\Weixin\4.1.15\WeChatUtility.exe";
    identities[603] = new(installedHelper, 230);
    parents[603] = 600;
    var externalHelper = TrayAppRevealRules.ResolveAppInstance(602, parents, ReadIdentity);
    AssertEqual(main, externalHelper.RootExecutablePath, "位于用户插件目录的微信辅助进程应追溯到安装目录的微信主程序");
    Assert(externalHelper.ProcessIds.SetEquals([600u, 601u, 602u, 603u]),
        "共享插件首次向下遍历应按已核验的安装目录归并其它可执行程序");
    var firstActivated = TrayAppRevealRules.ResolveAppInstance(500, parents, ReadIdentity);
    Assert(!firstActivated.ProcessIds.Contains(602), "激活第一账号时不能清除第二账号的辅助进程提醒");

    var secondBeforePluginStarts = new Dictionary<uint, uint> { [500] = 4, [501] = 500, [502] = 500, [600] = 500 };
    var firstWithVisibleSecond = TrayAppRevealRules.ResolveAppInstance(502,
        secondBeforePluginStarts, ReadIdentity, (pid, _) => pid == 600);
    Assert(firstWithVisibleSecond.ProcessIds.SetEquals([500u, 501u, 502u]),
        "第二个进程即便尚未启动辅助进程，其独立窗口也应将它与第一个实例分开");

    var marked = new DockAttention();
    var app = DockPinRules.CreateFromExecutable(main)!;
    var item = new DockItem(DockPinRules.IdentityKey(app), "微信", app, null);
    marked.Flashed(6002, 602, 2, profileHelper);
    AssertEqual(0, marked.EntriesFor(item).Count, "解析父进程前，不能用共享插件路径猜测 Dock 项");
    Assert(!marked.UpdateExecutablePath(6002, 501, main), "迟到的归属结果不能更改其他进程的提醒");
    Assert(marked.UpdateExecutablePath(6002, 602, main), "解析父链后应把提醒关联到归属的应用");
    var entry = marked.EntriesFor(item).Single();
    AssertEqual(602u, entry.ProcessId, "更新应用路径后应保留原辅助进程 PID，用于账号定向激活");
    AssertEqual(2, entry.Unread, "更新应用路径后应保留未读数");
}

static void TestRunningTrayCandidateSnapshot()
{
    const string main = @"C:\Apps\Weixin\Weixin.exe";
    var readIdentities = new Dictionary<uint, TrayProcessIdentity?>
    {
        [51] = new(main, 100),
        [52] = new(main, 110),
        [53] = null
    };
    var stillRunning = new Dictionary<uint, uint> { [51] = 0, [52] = 51 };
    var afterExit = TrayAppRevealRules.ConfirmRunningHierarchy(stillRunning, readIdentities);
    AssertEqual(1, TrayAppRevealRules.CountRootInstances(afterExit), "已从完整快照消失的进程不应被当成第二个实例");
    Assert(TrayAppRevealRules.IsVerifiedTargetInstance(afterExit, new HashSet<uint> { 51, 52 }, 51),
        "子进程退出不影响当前已核验账号");

    stillRunning[53] = 51;
    var unreadableStillRunning = TrayAppRevealRules.ConfirmRunningHierarchy(stillRunning, readIdentities);
    Assert(unreadableStillRunning.Any(entry => entry.ProcessId == 53 && !entry.IsIdentityVerified),
        "仍在完整快照中但无法读取的进程应保留为未核验候选");
    Assert(!TrayAppRevealRules.IsVerifiedTargetInstance(unreadableStillRunning, new HashSet<uint> { 51, 52, 53 }, 51),
        "目标集合包含无法核验的进程时不得自动唤回");
    Assert(!TrayAppRevealRules.IsVerifiedTargetInstance(unreadableStillRunning, new HashSet<uint>(), 51),
        "目标集合为空时不得猜测唤回对象");

    var incompleteSnapshot = TrayAppRevealRules.ConfirmRunningHierarchy(null, readIdentities);
    Assert(incompleteSnapshot.Any(entry => entry.ProcessId == 53 && !entry.IsIdentityVerified),
        "快照失败时不能把无法读取的进程当作已退出");
    foreach (var hierarchy in new[] { unreadableStillRunning, incompleteSnapshot })
    {
        AssertEqual(TrayRevealAction.NotifyTrayInstanceChoiceRequired,
            TrayAppRevealRules.DecideWhenHidden(TrayAppRevealRules.CountRootInstances(hierarchy),
                ambiguousOwner: hierarchy.Any(entry => !entry.IsIdentityVerified)),
            "进程归属未知时应打开托盘选择，不能重启或猜测唤回对象");
    }
}

static void TestDockQuitProcessTreeAndSafety()
{
    // 1. 专用应用根目录解析：折叠内部/版本子目录，绝不爬进厂商目录或系统/共享容器目录。
    AssertEqual(@"C:\Program Files\Tencent\Weixin",
        DockQuitRules.ResolveDedicatedAppRoot(@"C:\Program Files\Tencent\Weixin\4.1.15\Weixin.exe"),
        "微信版本子目录应折叠到 Weixin 根目录，而非 Tencent 厂商目录");
    AssertEqual(@"C:\Program Files\Tencent\QQ",
        DockQuitRules.ResolveDedicatedAppRoot(@"C:\Program Files\Tencent\QQ\QQ.exe"),
        "QQ 应停在独立的 QQ 目录");
    AssertEqual(@"C:\Program Files\PowerToys",
        DockQuitRules.ResolveDedicatedAppRoot(@"C:\Program Files\PowerToys\WinUI3Apps\PowerToys.Settings.exe"),
        "PowerToys WinUI3Apps 子目录应折叠到 PowerToys 根目录");
    AssertEqual(@"C:\Program Files (x86)\Steam",
        DockQuitRules.ResolveDedicatedAppRoot(@"C:\Program Files (x86)\Steam\bin\cef\cef.win7x64\steamwebhelper.exe"),
        "Steam CEF 子目录应折叠到 Steam 根目录");
    AssertEqual(@"D:\App\DingDing",
        DockQuitRules.ResolveDedicatedAppRoot(@"D:\App\DingDing\main\current\DingTalk.exe"),
        "钉钉 main\\current 子目录应折叠到 DingDing 根目录");
    AssertEqual(@"C:\Users\demo\AppData\Local\Discord",
        DockQuitRules.ResolveDedicatedAppRoot(@"C:\Users\demo\AppData\Local\Discord\app-1.0.9165\Discord.exe"),
        "Discord app-版本子目录应折叠到 Discord 根目录");
    AssertEqual(@"D:\Program Files\WPS Office",
        DockQuitRules.ResolveDedicatedAppRoot(@"D:\Program Files\WPS Office\12.1.0.15990\office6\wps.exe"),
        "WPS 版本与 office6 子目录应折叠到 WPS Office 根目录");

    Assert(DockQuitRules.ResolveDedicatedAppRoot(@"C:\Windows\System32\notepad.exe") is null, "System32 不得作为专用应用根目录");
    Assert(DockQuitRules.ResolveDedicatedAppRoot(@"C:\Program Files\Standalone.exe") is null, "Program Files 顶层不得作为专用应用根目录");
    Assert(DockQuitRules.ResolveDedicatedAppRoot(@"C:\Program Files (x86)\Standalone.exe") is null, "Program Files (x86) 顶层不得作为专用应用根目录");
    Assert(DockQuitRules.ResolveDedicatedAppRoot(@"D:\Tools\Everything.exe") is null, "Tools 通用集合目录不得作为专用应用根目录");
    Assert(DockQuitRules.ResolveDedicatedAppRoot(@"C:\Users\demo\Desktop\MyApp.exe") is null, "Desktop 不得作为专用应用根目录");
    Assert(DockQuitRules.ResolveDedicatedAppRoot(@"C:\Users\demo\MyApp.exe") is null, "用户主目录不得作为专用应用根目录");
    Assert(DockQuitRules.ResolveDedicatedAppRoot(@"C:\Standalone.exe") is null, "盘符根目录不得作为专用应用根目录");

    var emptyStrings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    // 2. 托盘宿主拉起 UI 子窗（PowerToys / Steam）：结束应用必须向上命中托盘宿主并父先子后结束。
    var powerToysProcesses = new ProcessQuitCandidate[]
    {
        new(500, 4, @"C:\Windows\explorer.exe", null),
        new(1000, 500, @"C:\Program Files\PowerToys\PowerToys.exe", null),
        new(1001, 1000, @"C:\Program Files\PowerToys\WinUI3Apps\PowerToys.Settings.exe", null),
        new(1002, 1000, @"C:\Program Files\PowerToys\PowerToys.Awake.exe", null),
        new(2000, 500, @"C:\Program Files\Google\Chrome\Application\chrome.exe", null)
    };
    var ptTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: null,
        groupExecutablePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { @"C:\Program Files\PowerToys\WinUI3Apps\PowerToys.Settings.exe" },
        groupAumids: emptyStrings,
        runningProcesses: powerToysProcesses);
    AssertEqual(3, ptTargets.Count, "结束 PowerToys 设置窗应一并结束托盘宿主与模块子进程");
    AssertEqual(1000u, ptTargets[0], "必须先结束父托盘宿主 PowerToys.exe，防止子进程被拉起");
    Assert(!ptTargets.Contains(500u) && !ptTargets.Contains(2000u), "不得波及 explorer.exe 或无关浏览器");

    // 3. 代理/工具子进程（v2rayN -> bin\xray\xray.exe），且不波及 D:\Tools 下其他应用。
    var proxyProcesses = new ProcessQuitCandidate[]
    {
        new(500, 4, @"C:\Windows\explorer.exe", null),
        new(3000, 500, @"D:\Tools\v2rayN\v2rayN.exe", null),
        new(3001, 3000, @"D:\Tools\v2rayN\bin\xray\xray.exe", null),
        new(3002, 500, @"D:\Tools\Snipaste\Snipaste.exe", null),
        new(3003, 500, @"D:\Tools\Everything.exe", null)
    };
    var proxyTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: null,
        groupExecutablePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"D:\Tools\v2rayN\v2rayN.exe" },
        groupAumids: emptyStrings,
        runningProcesses: proxyProcesses);
    Assert(proxyTargets.SequenceEqual([3000u, 3001u]), "应结束 v2rayN 及其子目录内核进程，且不波及同在 D:\\Tools 下的其他应用");

    // 4. 微信 4.x 版本目录 + AppEx 辅助进程，绝不误杀同厂商 Tencent\QQ 或从微信打开的 Chrome/cmd。
    var weixinProcesses = new ProcessQuitCandidate[]
    {
        new(500, 4, @"C:\Windows\explorer.exe", null),
        new(4000, 500, @"C:\Program Files\Tencent\Weixin\Weixin.exe", null),
        new(4001, 4000, @"C:\Program Files\Tencent\Weixin\4.1.15\WeChatAppEx.exe", null),
        new(4002, 4000, @"C:\Program Files\Google\Chrome\Application\chrome.exe", null),
        new(4003, 4000, @"C:\Windows\System32\cmd.exe", null),
        new(4004, 500, @"C:\Program Files\Tencent\QQ\QQ.exe", null),
        new(4005, 500, @"C:\Users\demo\AppData\Local\Programs\BingLan\BingLan.exe", null)
    };
    var weixinTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: new DockPinnedApp { DisplayName = "微信", ExecutablePath = @"C:\Program Files\Tencent\Weixin\Weixin.exe" },
        groupExecutablePaths: emptyStrings,
        groupAumids: emptyStrings,
        runningProcesses: weixinProcesses);
    Assert(weixinTargets.SequenceEqual([4000u, 4001u]), "微信结束应用应清理主进程和 AppEx，绝不误杀同厂商 QQ、打开的浏览器、cmd 或冰蓝自身");

    // 5. 带显式窗口 AUMID 的 Win32 固定项（飞书/QQ/Electron）收进托盘后，仍应按可执行文件匹配后台进程与脱离的 Helper。
    var feishuPin = new DockPinnedApp
    {
        DisplayName = "飞书",
        AppUserModelId = "com.bytedance.feishu",
        ExecutablePath = @"C:\Users\demo\AppData\Local\Feishu\Feishu.exe"
    };
    var feishuProcesses = new ProcessQuitCandidate[]
    {
        new(5000, 500, @"C:\Users\demo\AppData\Local\Feishu\app\Feishu.exe", null),
        new(5001, 500, @"C:\Users\demo\AppData\Local\Feishu\app\FeishuHelper.exe", null)
    };
    var feishuTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: feishuPin,
        groupExecutablePaths: emptyStrings,
        groupAumids: emptyStrings,
        runningProcesses: feishuProcesses);
    Assert(feishuTargets.ToHashSet().SetEquals([5000u, 5001u]), "带 Win32 窗口 AUMID 的固定项在后台驻留时应匹配真实进程与 Helper");

    // 6. Squirrel Update.exe --processStart 固定项（如 Discord）驻留托盘时应匹配子目录真实进程。
    var discordPin = new DockPinnedApp
    {
        DisplayName = "Discord",
        ExecutablePath = @"C:\Users\demo\AppData\Local\Discord\Update.exe",
        Arguments = "--processStart Discord.exe"
    };
    AssertEqual("Discord.exe", DockQuitRules.ExtractSquirrelStartExecutable(discordPin), "应正确解析 Squirrel --processStart 目标");
    var discordTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: discordPin,
        groupExecutablePaths: emptyStrings,
        groupAumids: emptyStrings,
        runningProcesses: [new(6000, 500, @"C:\Users\demo\AppData\Local\Discord\app-1.0.9165\Discord.exe", null)]);
    Assert(discordTargets.SequenceEqual([6000u]), "Squirrel 固定项应匹配版本子目录里的真实托盘进程");

    // 7. 未固定的钉钉（窗口在 main\current）应反向匹配根目录 DingtalkLauncher.exe。
    var dingTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: null,
        groupExecutablePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"D:\App\DingDing\main\current\DingTalk.exe" },
        groupAumids: emptyStrings,
        runningProcesses:
        [
            new(7000, 500, @"D:\App\DingDing\DingtalkLauncher.exe", null),
            new(7001, 500, @"D:\App\DingDing\main\current\DingTalk.exe", null)
        ]);
    Assert(dingTargets.ToHashSet().SetEquals([7000u, 7001u]), "未固定子目录应用应反向清理根目录启动器");

    // 8. 多应用套件安全边界：Office16 中结束 Excel 不得误杀 Word；WPS 中结束 wps.exe 清理 wpscenter 但不误杀 et.exe。
    var officeTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: null,
        groupExecutablePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { @"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE" },
        groupAumids: emptyStrings,
        runningProcesses:
        [
            new(8001, 500, @"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE", null),
            new(8002, 500, @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE", null)
        ]);
    Assert(officeTargets.SequenceEqual([8001u]), "结束 Excel 不得误杀同套件目录的 Word");

    var wpsTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: null,
        groupExecutablePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { @"D:\Program Files\WPS Office\12.1.0.15990\office6\wps.exe" },
        groupAumids: emptyStrings,
        runningProcesses:
        [
            new(8101, 500, @"D:\Program Files\WPS Office\12.1.0.15990\office6\wps.exe", null),
            new(8102, 500, @"D:\Program Files\WPS Office\12.1.0.15990\office6\wpscenter.exe", null),
            new(8103, 500, @"D:\Program Files\WPS Office\12.1.0.15990\office6\et.exe", null)
        ]);
    Assert(wpsTargets.ToHashSet().SetEquals([8101u, 8102u]), "结束 WPS 文字应清理 wpscenter，但不得误杀独立的 WPS 表格 et.exe");

    // 9. System32 / 共享容器 / 其他 Dock 项保护：绝不误杀同目录其他进程。
    var sys32Targets = DockQuitRules.SelectProcessesToTerminate(
        pinned: null,
        groupExecutablePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Windows\System32\notepad.exe" },
        groupAumids: emptyStrings,
        runningProcesses:
        [
            new(9001, 500, @"C:\Windows\System32\notepad.exe", null),
            new(9002, 500, @"C:\Windows\System32\mspaint.exe", null),
            new(9003, 500, @"C:\Windows\System32\svchost.exe", null)
        ]);
    Assert(sys32Targets.SequenceEqual([9001u]), "System32 中仅允许结束精确匹配的记事本，绝不波及同目录其他进程");

    var otherDockItemExe = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { @"C:\Program Files\SuiteApp\SuiteHelper.exe" };
    var otherProtectedTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: null,
        groupExecutablePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Program Files\SuiteApp\SuiteApp.exe" },
        groupAumids: emptyStrings,
        runningProcesses:
        [
            new(9101, 500, @"C:\Program Files\SuiteApp\SuiteApp.exe", null),
            new(9102, 9101, @"C:\Program Files\SuiteApp\SuiteHelper.exe", null)
        ],
        otherItemExecutablePaths: otherDockItemExe);
    Assert(otherProtectedTargets.SequenceEqual([9101u]), "属于其他独立 Dock 项的可执行文件不得被连带结束");

    const string suiteLauncher = @"D:\Apps\Suite\SuiteLauncher.exe";
    const string nestedApp = @"D:\Apps\Suite\main\current\Suite.exe";
    ProcessQuitCandidate[] sharedInstallation =
    [
        new(9201, 500, suiteLauncher, null),
        new(9202, 9201, nestedApp, null),
        new(9203, 9202, @"D:\Apps\Suite\main\current\SuiteHelper.exe", null),
        new(9204, 9201, @"D:\Apps\Suite\IndependentEditor\Editor.exe", null),
        new(9205, 500, @"D:\Apps\Suite\main\current\OtherAppHelper.exe", null),
        new(9206, 9201, @"D:\Apps\Suite\main\current\RandomEditor.exe", null)
    ];
    var launcherTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: null,
        groupExecutablePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { suiteLauncher },
        groupAumids: emptyStrings,
        runningProcesses: sharedInstallation,
        otherItemExecutablePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { nestedApp });
    Assert(launcherTargets.SequenceEqual([9201u]),
        "启动器不应结束另一个 Dock 项、其子进程、独立子目录应用或共用目录的无主后台程序");

    var nestedAppTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: null,
        groupExecutablePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { nestedApp },
        groupAumids: emptyStrings,
        runningProcesses: sharedInstallation,
        otherItemExecutablePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { suiteLauncher });
    Assert(nestedAppTargets.SequenceEqual([9202u, 9203u]),
        "结束子目录应用时应保留另一个 Dock 项，并清理有直接从属关系的后台进程");

    var capturedWindow = new TrackedWindow(
        (nint)9201, 9201, "TargetApp", null, @"C:\Program Files\TargetApp\TargetApp.exe", false, false);
    var reusedPidTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: null,
        groupExecutablePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { capturedWindow.ExecutablePath! },
        groupAumids: emptyStrings,
        runningProcesses:
        [
            new(capturedWindow.ProcessId, 500, @"C:\Program Files\DocumentEditor\DocumentEditor.exe", null),
            new(9202, 9201, @"C:\Program Files\DocumentEditor\DocumentEditorHelper.exe", null),
            new(9203, 500, @"C:\Program Files\TargetApp\TargetApp.exe", null),
            new(9204, 9203, @"C:\Program Files\TargetApp\TargetAppHelper.exe", null)
        ]);
    Assert(reusedPidTargets.SequenceEqual([9203u, 9204u]),
        "窗口快照中的 PID 被其他应用复用时，只能结束身份仍匹配的应用及其辅助进程");

    var unidentifiedTargets = DockQuitRules.SelectProcessesToTerminate(
        pinned: null,
        groupExecutablePaths: emptyStrings,
        groupAumids: emptyStrings,
        runningProcesses:
        [
            new(9301, 500, @"C:\Program Files\DocumentEditor\DocumentEditor.exe", null),
            new(9302, 500, null, null)
        ]);
    Assert(unidentifiedTargets.Count == 0, "没有可执行路径或 AUMID 的窗口快照不能授权结束进程");
}

static void TestDockHoverWindowPreviewRulesAndPersistence()
{
    AssertEqual(DockPreviewRules.InitialHoverDelayMs, DockPreviewRules.ResolveHoverDelayMs(previewAlreadyOpen: false),
        "首次悬停应等待初始防误触延迟");
    AssertEqual(DockPreviewRules.SwitchAnchorDelayMs, DockPreviewRules.ResolveHoverDelayMs(previewAlreadyOpen: true),
        "预览已打开时滑向相邻图标应快速切换");
    Assert(DockPreviewRules.ShouldKeepPreviewOpenAfterClose(remainingLiveWindowCount: 2),
        "关闭预览中的单个窗口后仍有其余窗口时应保持预览打开以支持连续关闭");
    Assert(!DockPreviewRules.ShouldKeepPreviewOpenAfterClose(remainingLiveWindowCount: 0),
        "关闭最后一个窗口后应自动收起预览");

    AssertEqual(DockPreviewThumbnailEligibility.LiveThumbnail,
        DockPreviewRules.ResolveThumbnailEligibility(isMinimized: true, isCloaked: false, dwmCompositionEnabled: true),
        "DWM 可用时最小化窗口也应优先尝试 DWM 实时缩略图（利用系统保留的合成表面）");
    AssertEqual(DockPreviewThumbnailEligibility.LiveThumbnail,
        DockPreviewRules.ResolveThumbnailEligibility(isMinimized: false, isCloaked: true, dwmCompositionEnabled: true),
        "DWM 可用时 Cloaked 窗口也应优先尝试 DWM 缩略图");
    AssertEqual(DockPreviewThumbnailEligibility.LiveThumbnail,
        DockPreviewRules.ResolveThumbnailEligibility(isMinimized: false, isCloaked: false, dwmCompositionEnabled: true),
        "可见常规窗口应走 DWM 实时缩略图");
    AssertEqual(DockPreviewThumbnailEligibility.MinimizedFallback,
        DockPreviewRules.ResolveFallbackReason(isMinimized: true, isCloaked: false),
        "最小化窗口在 DWM 缩略图不可用时应回退最小化占位卡");
    AssertEqual(DockPreviewThumbnailEligibility.CloakedFallback,
        DockPreviewRules.ResolveFallbackReason(isMinimized: false, isCloaked: true),
        "Cloaked 窗口在 DWM 缩略图不可用时应回退后台占位卡");
    AssertEqual(DockPreviewThumbnailEligibility.UnavailableFallback,
        DockPreviewRules.ResolveThumbnailEligibility(isMinimized: false, isCloaked: false, dwmCompositionEnabled: false),
        "DWM 合成不可用时应降级为占位卡");
    Assert(!DockPreviewRules.IsUsableThumbnailSourceSize(160, 28, isMinimized: true),
        "最小化窗口仅返回经典标题栏占位尺寸时应判为不可用");
    Assert(DockPreviewRules.IsUsableThumbnailSourceSize(1280, 720, isMinimized: true),
        "最小化窗口返回真实窗口尺寸时应判为可用");

    // 1~3 窗口走横向缩略图，过多或窄屏自动切换紧凑垂直列表
    var single = DockPreviewRules.ComputeLayout(windowCount: 1, availableWidthDip: 1200d, availableHeightDip: 600d);
    AssertEqual(DockPreviewPresentation.ThumbnailCards, single.Presentation, "单窗口应展示缩略图卡片");
    Assert(single.CardWidthDip >= DockPreviewRules.MinimumMultiCardWidthDip, "单窗口卡片宽度应在合理范围内");

    var triple = DockPreviewRules.ComputeLayout(windowCount: 3, availableWidthDip: 1200d, availableHeightDip: 600d);
    AssertEqual(DockPreviewPresentation.ThumbnailCards, triple.Presentation, "三窗口宽屏应横排缩略图卡片");

    var crowded = DockPreviewRules.ComputeLayout(windowCount: 8, availableWidthDip: 1200d, availableHeightDip: 600d);
    AssertEqual(DockPreviewPresentation.CompactList, crowded.Presentation, "窗口过多时应自动切换紧凑垂直列表");

    var narrow = DockPreviewRules.ComputeLayout(windowCount: 3, availableWidthDip: 420d, availableHeightDip: 600d);
    AssertEqual(DockPreviewPresentation.CompactList, narrow.Presentation, "窄屏横向放不下时应自动切换紧凑列表");

    // 等比缩放居中适配
    var fittedWide = DockPreviewRules.FitThumbnailRect(new PixelRect(10, 20, 210, 120), sourceWidthPx: 1920, sourceHeightPx: 1080);
    Assert(fittedWide.Left >= 10 && fittedWide.Right <= 210 && fittedWide.Top >= 20 && fittedWide.Bottom <= 120,
        "16:9 缩略图应严格落在槽位内部");
    Assert(Math.Abs((double)fittedWide.Width / fittedWide.Height - (1920d / 1080d)) < 0.05d,
        "缩略图应保持源窗口宽高比");

    // 四边停靠 + 悬停放大溢出避让 + 左右可用高度 + 单屏工作区夹紧（含 150% DPI 与负坐标副屏）
    var workArea = new PixelRect(-1920, 0, 0, 1080);
    var bottomDock = new PixelRect(-1300, 1000, -620, 1068);
    var bottomPlaced = DockPreviewRules.ComputePlacementPx(
        DockEdge.Bottom,
        bottomDock,
        magnificationOverflowPx: 54,
        anchorCenterX: -1890,
        anchorCenterY: 1034,
        previewWidthPx: 420,
        previewHeightPx: 240,
        workArea,
        dpiScale: 1.5d);
    AssertEqual(bottomDock.Top - 54 - 12, bottomPlaced.Bottom, "底部预览底边应完整避开悬停放大溢出与间距");
    Assert(bottomPlaced.Left >= workArea.Left + 12 && bottomPlaced.Right <= workArea.Right - 12,
        "预览不得越出副屏负坐标工作区左右边界");

    var leftDock = new PixelRect(0, 240, 68, 840);
    var leftWork = new PixelRect(0, 0, 1920, 1080);
    var leftAvailHeight = DockPreviewRules.ComputeAvailableHeightDip(
        DockEdge.Left, leftDock, magnificationOverflowPx: 40, leftWork, dpiScale: 1.0d);
    Assert(leftAvailHeight >= 1000d, "左侧 Dock 预览可用高度应基于垂直工作区，而非水平宽度");
    var leftPlaced = DockPreviewRules.ComputePlacementPx(
        DockEdge.Left,
        leftDock,
        magnificationOverflowPx: 40,
        anchorCenterX: 34,
        anchorCenterY: 500,
        previewWidthPx: 300,
        previewHeightPx: 220,
        leftWork,
        dpiScale: 1.0d);
    AssertEqual(leftDock.Right + 40 + 8, leftPlaced.Left, "左侧预览左边应避开悬停放大向右溢出");

    // 动态桥接通道：即使悬停放大拉高了 54px 间距，从 Dock 移往预览途中也保持安全
    Assert(DockPreviewRules.IsPointerInsidePreviewZone(
            cursorX: -1200,
            cursorY: bottomDock.Top - 30,
            DockEdge.Bottom,
            bottomDock,
            bottomPlaced),
        "指针经过底部放大溢出桥接通道时不应触发离开关闭");
    Assert(!DockPreviewRules.IsPointerInsidePreviewZone(
            cursorX: -100,
            cursorY: 100,
            DockEdge.Bottom,
            bottomDock,
            bottomPlaced),
        "远离 Dock 与预览窗口的指针应判定为离开");

    // Schema v75 -> v76 向前迁移与持久化往返
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-dock-preview-{Guid.NewGuid():N}");
    try
    {
        Directory.CreateDirectory(temp);
        var store = new LocalStateStore(temp);
        File.WriteAllText(store.StatePath, """{ "SchemaVersion": 75, "Dock": { "IsEnabled": true } }""");
        var migrated = store.Load();
        AssertEqual(AppState.CurrentSchemaVersion, migrated.SchemaVersion, "v75 状态应迁移到当前 Schema 版本");
        Assert(migrated.Dock.HoverWindowPreview, "v75 迁移后 Dock 悬停预览应默认开启");

        migrated.Dock.HoverWindowPreview = false;
        store.Save(migrated);
        var reloaded = store.Load();
        Assert(!reloaded.Dock.HoverWindowPreview, "关闭悬停预览后应完整持久化往返");
    }
    finally
    {
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, true);
        }
    }
}

static void TestSilentTrayBootstrapDockYieldSuppression()
{
    var monitor = new PixelRect(0, 0, 1920, 1080);
    var dock = new PixelRect(600, 1010, 1320, 1076);
    var taskbar = new PixelRect(0, 1032, 1920, 1080);
    var overlappingOverflow = new PixelRect(1100, 820, 1360, 1032);

    Assert(DockVacateRules.ShouldYieldToSystemSurface(
            SystemSurfaceKind.Taskbar, taskbar, monitor, dock, silentTrayBootstrapActive: false),
        "常规模式下与 Dock 重叠的任务栏应触发让位");
    Assert(DockVacateRules.ShouldYieldToSystemSurface(
            SystemSurfaceKind.TaskbarPopup, overlappingOverflow, monitor, dock, silentTrayBootstrapActive: false),
        "常规模式下与 Dock 重叠的原生托盘折叠区应触发让位");

    Assert(!DockVacateRules.ShouldYieldToSystemSurface(
            SystemSurfaceKind.Taskbar, taskbar, monitor, dock, silentTrayBootstrapActive: true),
        "静默托盘首次补齐期间瞬态出现的任务栏不得令 Dock 闪隐");
    Assert(!DockVacateRules.ShouldYieldToSystemSurface(
            SystemSurfaceKind.TaskbarPopup, overlappingOverflow, monitor, dock, silentTrayBootstrapActive: true),
        "静默托盘首次补齐期间瞬态出现的原生折叠区不得令 Dock 闪隐");

    Assert(DockVacateRules.ShouldYieldToSystemSurface(
            SystemSurfaceKind.GlobalSystemMenu, default, monitor, dock, silentTrayBootstrapActive: true),
        "静默托盘补齐期间全局系统菜单仍应保持让位");
}

static void TestRapidRepeatClickProtectionRules()
{
    Assert(!TrayAppRevealRules.ShouldIgnoreRapidRepeatClick(
            revealPending: false,
            pendingItemKey: "exe:C:\\Program Files\\Tencent\\Weixin\\Weixin.exe",
            pendingExecutablePath: @"C:\Program Files\Tencent\Weixin\Weixin.exe",
            clickedItemKey: "exe:C:\\Program Files\\Tencent\\Weixin\\Weixin.exe",
            clickedExecutablePath: @"C:\Program Files\Tencent\Weixin\Weixin.exe"),
        "无在途唤醒时不得忽略点击");

    Assert(TrayAppRevealRules.ShouldIgnoreRapidRepeatClick(
            revealPending: true,
            pendingItemKey: "exe:C:\\Program Files\\Tencent\\Weixin\\Weixin.exe",
            pendingExecutablePath: @"C:\Program Files\Tencent\Weixin\4.1.15\Weixin.exe",
            clickedItemKey: "exe:C:\\Program Files\\Tencent\\Weixin\\Weixin.exe",
            clickedExecutablePath: @"C:\Program Files\Tencent\Weixin\Weixin.exe"),
        "同一 Dock 项（含双开微信或启动器子目录路径差异）连点应忽略而非取消在途唤醒");

    Assert(TrayAppRevealRules.ShouldIgnoreRapidRepeatClick(
            revealPending: true,
            pendingItemKey: "pin:qq",
            pendingExecutablePath: @"C:\Program Files\Tencent\QQNT\QQ.exe",
            clickedItemKey: "exe:qq",
            clickedExecutablePath: @"c:\program files\tencent\qqnt\qq.exe"),
        "相同可执行路径（忽略大小写）连点应忽略");

    Assert(!TrayAppRevealRules.ShouldIgnoreRapidRepeatClick(
            revealPending: true,
            pendingItemKey: "exe:C:\\Program Files\\Tencent\\QQNT\\QQ.exe",
            pendingExecutablePath: @"C:\Program Files\Tencent\QQNT\QQ.exe",
            clickedItemKey: "exe:C:\\Program Files\\Tencent\\Weixin\\Weixin.exe",
            clickedExecutablePath: @"C:\Program Files\Tencent\Weixin\Weixin.exe"),
        "唤醒应用 A 途中点击不同应用 B 不得被拦截");
}

static void TestSteamCrossModuleConsistency()
{
    var steamPin = new DockPinnedApp
    {
        DisplayName = "Steam",
        ExecutablePath = @"D:\Games\Steam\steam.exe"
    };
    var helperPin = new DockPinnedApp
    {
        DisplayName = "steamwebhelper",
        ExecutablePath = @"D:\Games\Steam\bin\cef\cef.win64\steamwebhelper.exe"
    };
    var otherDirHelperPin = new DockPinnedApp
    {
        DisplayName = "steamwebhelper",
        ExecutablePath = @"E:\Other\bin\cef\cef.win64\steamwebhelper.exe"
    };

    Assert(DockPinRules.SameApp(steamPin, helperPin), "同目录下 steam.exe 与 steamwebhelper.exe 应判为同一应用");
    Assert(DockPinRules.SameApp(helperPin, steamPin), "SameApp 对 steamwebhelper.exe 与 steam.exe 应对称");
    Assert(!DockPinRules.SameApp(steamPin, otherDirHelperPin), "不同目录下的 steamwebhelper.exe 不应误判为同一应用");

    var state = new DockState();
    DockPinRules.Hide(state, helperPin);
    Assert(state.HiddenApps.Count == 1, "应记录隐藏的 steamwebhelper 项");
    DockPinRules.Pin(state, steamPin);
    Assert(state.HiddenApps.Count == 0, "固定 steam.exe 时应自动清除已隐藏的 steamwebhelper 项");
    Assert(!DockPinRules.Hide(state, helperPin), "已固定 steam.exe 时不应再把同目录 steamwebhelper 写入隐藏列表");

    // 隐藏 steam.exe 后，运行中的 steamwebhelper 窗口组也应被隐藏过滤。
    var helperGroup = new WindowGroup(
        "exe:d:\\games\\steam\\bin\\cef\\cef.win64\\steamwebhelper.exe",
        "Steam",
        [new TrackedWindow(0x9001, 4200, "Steam", null, @"D:\Games\Steam\bin\cef\cef.win64\steamwebhelper.exe", true, false)]);
    var composed = DockItemComposer.Compose([], [helperGroup], [steamPin]);
    Assert(composed.Count == 0, "隐藏 steam.exe 后不应在 Dock 运行区再显示同目录 steamwebhelper 分组");

    // 后台运行小点匹配器：仅剩 steamwebhelper 运行时也能认领到已固定的 steam.exe。
    var matcher = new DockBackgroundPinMatcher([steamPin]);
    var matchedKeys = matcher.Match([], [new RunningAppProcess(@"D:\Games\Steam\bin\cef\cef.win64\steamwebhelper.exe", null)]);
    Assert(matchedKeys.Contains(DockPinRules.IdentityKey(steamPin)),
        "后台小点匹配器应把 steamwebhelper 归属到同目录 steam.exe 固定项");

    // 从运行中的 Steam 固定时记录主程序，关到托盘后才能再次打开。
    const string steamExe = @"D:\Games\Steam\steam.exe";
    var fromRunning = DockPinRules.CreateFromGroup(helperGroup, "Steam Client WebHelper")!;
    AssertEqual(steamExe, fromRunning.ExecutablePath, "从运行项固定 Steam 应记录 steam.exe");
    AssertEqual("Steam", fromRunning.DisplayName, "不应保留辅助程序的名称");
    AssertEqual(steamExe, DockPinRules.CreateFromExecutable(helperPin.ExecutablePath!)!.ExecutablePath,
        "按辅助程序路径创建固定项也应记录 steam.exe");
    var single = DockItemComposer.Compose([fromRunning], [helperGroup]);
    Assert(single.Count == 1 && single[0].IsRunning, "改记主程序后仍应认领运行中的 Steam 窗口");

    // 旧配置中已固定的辅助程序在读取时改为主程序，自定义名称和图标保留，重复项合并。
    var saved = new DockState
    {
        PinnedApps =
        [
            new DockPinnedApp { DisplayName = "我的 Steam", ExecutablePath = helperPin.ExecutablePath, IconFile = "a.png" },
            DockPinRules.Copy(steamPin)
        ]
    };
    DockPinRules.Normalize(saved);
    DockPinRules.Normalize(saved);
    AssertEqual(1, saved.PinnedApps.Count, "改正后与原有 Steam 重复的固定项应合并");
    AssertEqual(steamExe, saved.PinnedApps[0].ExecutablePath, "旧配置中的辅助程序应改为 steam.exe");
    AssertEqual("我的 Steam", saved.PinnedApps[0].DisplayName, "自定义名称应保留");
    AssertEqual("a.png", saved.PinnedApps[0].IconFile, "自定义图标应保留");

    Assert(DockPinRules.ResolveWindowHostLauncher(@"D:\Tools\steamwebhelper.exe") is null
        && DockPinRules.ResolveWindowHostLauncher(@"D:\bin\cef\cef.win64\other.exe") is null
        && DockPinRules.ResolveWindowHostLauncher(null) is null, "目录结构或文件名不符时不应改写");
    AssertEqual(steamExe, DockPinRules.ResolveTrayRelaunchExecutable(steamExe), "Steam 托盘图标应通过主程序打开");
    AssertEqual(steamExe, DockPinRules.ResolveTrayRelaunchExecutable(helperPin.ExecutablePath), "辅助程序的托盘图标也应通过主程序打开");
    Assert(DockPinRules.ResolveTrayRelaunchExecutable(@"C:\Apps\QQ.exe") is null
        && DockPinRules.ResolveTrayRelaunchExecutable(null) is null, "其他应用的托盘点击不受影响");
}

static void TestDockPreviewHighDpiMinimizedStubThreshold()
{
    Assert(!DockPreviewRules.IsUsableThumbnailSourceSize(0, 200, isMinimized: false, dpiScale: 1d), "零宽缩略图应拒绝");
    Assert(!DockPreviewRules.IsUsableThumbnailSourceSize(200, 0, isMinimized: false, dpiScale: 1d), "零高缩略图应拒绝");
    Assert(!DockPreviewRules.IsUsableThumbnailSourceSize(160, 28, isMinimized: true, dpiScale: 1d), "100% DPI 下 160x28 最小化存根应拒绝");
    Assert(!DockPreviewRules.IsUsableThumbnailSourceSize(240, 42, isMinimized: true, dpiScale: 1.5d), "150% DPI 下 240x42 最小化存根应拒绝");
    Assert(!DockPreviewRules.IsUsableThumbnailSourceSize(320, 56, isMinimized: true, dpiScale: 2d), "200% DPI 下 320x56 最小化存根应拒绝");
    Assert(DockPreviewRules.IsUsableThumbnailSourceSize(1280, 720, isMinimized: true, dpiScale: 2d), "200% DPI 下完整 DWM 保留画面应接受");
    Assert(DockPreviewRules.IsUsableThumbnailSourceSize(160, 28, isMinimized: false, dpiScale: 1d), "非最小化小窗口不应被存根规则误拒");
}

static void TestFolderStackRules()
{
    Assert(DockFolderStackRules.MayOpenAsStack(DockPinRules.CreateFromPath(@"D:\Work")!), "普通文件夹固定项应尝试文件夹栈");
    Assert(DockFolderStackRules.MayOpenAsStack(DockPinRules.CreateFromPath(@"\\server\share\docs")!), "网络路径应尝试文件夹栈");
    Assert(!DockFolderStackRules.MayOpenAsStack(DockPinRules.CreateFromSystemPlace(QuickPlaceRules.ComputerTarget)!), "此电脑应直接打开");
    Assert(!DockFolderStackRules.MayOpenAsStack(DockPinRules.CreateFromSystemPlace(QuickPlaceRules.RecycleBinTarget)!), "回收站应直接打开");
    Assert(!DockFolderStackRules.MayOpenAsStack(new DockPinnedApp { DisplayName = "记事本", ExecutablePath = @"C:\Windows\notepad.exe" }),
        "应用固定项不应走文件夹栈");
    Assert(!DockFolderStackRules.MayOpenAsStack(new DockPinnedApp { DisplayName = "x", TargetPath = "shell:Downloads" }),
        "shell 位置应直接打开");

    Assert(DockFolderStackRules.CanBrowseInto(0), "第一级里的子文件夹应可进入");
    Assert(!DockFolderStackRules.CanBrowseInto(1), "第二级里的子文件夹应改为在资源管理器中打开");
    Assert(!DockFolderStackRules.CanBrowseInto(-1), "非法层级不可进入");

    AssertEqual(0, DockFolderStackRules.VisibleCount(0), "空文件夹不列条目");
    AssertEqual(12, DockFolderStackRules.VisibleCount(12), "未超上限时全部列出");
    AssertEqual(DockFolderStackRules.MaxRows, DockFolderStackRules.VisibleCount(300), "超出上限时截断");
    Assert(!DockFolderStackRules.HasMore(DockFolderStackRules.MaxRows, listingTruncated: false), "恰好等于上限不提示更多");
    Assert(DockFolderStackRules.HasMore(DockFolderStackRules.MaxRows + 1, listingTruncated: false), "超出上限应提示更多");
    Assert(DockFolderStackRules.HasMore(5, listingTruncated: true), "读取已截断时应提示更多");
}

static void TestPressDragTracker()
{
    var buttonA = new object();
    var buttonFirst = new object();
    var appA = DockPinRules.CreateFromPath(@"D:\A")!;

    // Click on A: press then release without moving.
    var tracker = new DockPressDragTracker<DockPinnedApp>();
    tracker.Press(buttonA, appA, 300, 20);
    tracker.Reset();
    Assert(!tracker.HasPress, "松开鼠标后应结束按下记录");
    // Later: press on a blank part of the dock and slide over the first icon.
    Assert(tracker.TryStart(buttonFirst, 40, 20, leftButtonPressed: true, 4, 4) is null,
        "点击过的图标不应被之后在别处的按住滑动拖走");

    // Even if the release was missed, a move over another icon must not drag A.
    tracker.Press(buttonA, appA, 300, 20);
    Assert(tracker.TryStart(buttonFirst, 40, 20, leftButtonPressed: true, 4, 4) is null,
        "只有在按下的那个图标上移动才可开始拖动");
    // A move with the left button already up ends the stale press.
    Assert(tracker.TryStart(buttonA, 330, 20, leftButtonPressed: false, 4, 4) is null && !tracker.HasPress,
        "左键已松开时应丢弃按下记录");

    // A real drag of A still starts once past the threshold.
    tracker.Press(buttonA, appA, 300, 20);
    Assert(tracker.TryStart(buttonA, 302, 21, leftButtonPressed: true, 4, 4) is null, "未超过拖动阈值不应开始拖动");
    Assert(ReferenceEquals(tracker.TryStart(buttonA, 306, 20, leftButtonPressed: true, 4, 4), appA), "超过阈值应拖动按下的图标");
    Assert(!tracker.HasPress, "开始拖动后应清除按下记录");
}

static void TestDockBackgroundScanBackoffRules()
{
    AssertEqual(2_000, DockBackgroundScanRules.ResolveIntervalMs(-1), "负数计数应返回活跃间隔");
    AssertEqual(2_000, DockBackgroundScanRules.ResolveIntervalMs(0), "首次或重置后应为 2 秒");
    AssertEqual(4_000, DockBackgroundScanRules.ResolveIntervalMs(1), "连续 1 次无变化应退避至 4 秒");
    AssertEqual(6_000, DockBackgroundScanRules.ResolveIntervalMs(2), "连续 2 次无变化应退避至 6 秒");
    AssertEqual(10_000, DockBackgroundScanRules.ResolveIntervalMs(3), "连续 3 次无变化应退避至 10 秒");
    AssertEqual(10_000, DockBackgroundScanRules.ResolveIntervalMs(20), "后台扫描退避应封顶 10 秒");
}

static void AssertEqual<T>(T expected, T actual, string message)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"{message}。期望：{expected}；实际：{actual}");
    }
}

static void AssertThrows<TException>(Action action, string message)
    where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException(message);
}

static void TestRecentDockWindowsAndGap()
{
    var recent = new RecentDockWindows();
    var windows = Enumerable.Range(1, 9).Select(i => Window(i, (uint)i, $"窗口 {i}", null, null)
        with { MonitorHandle = 10, IsMinimized = i == 7 }).ToArray();
    DockItem Item(params TrackedWindow[] list) => new("app", "应用", null, new WindowGroup("app", "应用", list));
    foreach (var index in new[] { 3, 5, 3, 6 })
        recent.Observe([Item(windows.Select((w, i) => w with { IsForeground = i == index }).ToArray())]);
    for (var temp = 10; temp < 19; temp++)
    {
        recent.Observe([Item(windows), Item(Window(temp, (uint)temp, "临时窗口", null, null, true))]);
        recent.Observe([Item(windows)]);
    }
    var selected = recent.Select([Item(windows), Item(windows[6])]);
    AssertEqual(6, selected.Length, "最多六个窗口");
    Assert(selected.Take(3).Select(window => window.Handle).SequenceEqual(new nint[] { 7, 4, 6 })
        && selected[0].IsMinimized, "连续打开并关闭临时窗口后，保留现有窗口的激活顺序及最小化窗口");
    AssertEqual(6, selected.DistinctBy(window => window.Handle).Count(), "重复映射合并");
    var remaining = recent.Select([Item(windows)], window => window.Handle != 7);
    Assert(remaining.Length == 6 && remaining[0].Handle == 4 && remaining.All(window => window.Handle != 7),
        "快照刷新前关闭的窗口不占用六个预览名额");
    var reused = windows[6] with { ProcessId = 80 };
    var current = recent.Select([Item(reused, windows[3])]);
    Assert(current.Length == 2 && current[0].Handle == 4, "移除已关闭窗口，复用句柄的不同进程不继承最近顺序");
    AssertEqual(0, recent.Select([]).Length, "隐藏应用不会留在面板里");
    recent.Observe([Item(windows[3])]);
    AssertEqual((nint)4, recent.Select([Item(windows[6], windows[3])])[0].Handle,
        "隐藏或移出本屏后，重新出现的窗口不继承旧顺序");
    foreach (var dpi in new uint[] { 96, 120, 144, 192 })
    {
        var gap = (int)Math.Round(28d * dpi / 96);
        var thickness = (int)Math.Round(68d * dpi / 96);
        var strip = new PixelRect(-1920, -thickness - gap, 0, 0);
        var outer = FloatingDockGeometry.OuterGapPixels(DockEdge.Bottom, true, gap, dpi, new DockState().FlushWithMaximizedWindows);
        var dock = FloatingDockGeometry.Calculate(strip, DockEdge.Bottom, 400, thickness, outer);
        AssertEqual((int)Math.Round(6d * dpi / 96), dock.Top - strip.Top, "窗口和 Dock 间距跟随 DPI");
        AssertEqual(gap, dock.Top - strip.Top + strip.Bottom - dock.Bottom, "总预留高度不变");
        var flushGap = FloatingDockGeometry.OuterGapPixels(DockEdge.Bottom, true, gap, dpi, true);
        var flush = FloatingDockGeometry.Calculate(strip, DockEdge.Bottom, 400, thickness, flushGap);
        AssertEqual(strip.Top, flush.Top, "贴合时 Dock 上沿与最大化窗口下沿重合");
        AssertEqual(gap, strip.Bottom - flush.Bottom, "贴合时总留白全部在下方");
        AssertEqual(dock.Height, flush.Height, "贴合不改变底板厚度");
        AssertEqual(3, FloatingDockGeometry.OuterGapPixels(DockEdge.Bottom, true, 5, dpi, false), "小间距上方最多占一半");
        foreach (var enabled in new[] { false, true })
        {
            AssertEqual(gap, FloatingDockGeometry.OuterGapPixels(DockEdge.Left, true, gap, dpi, enabled), "左侧保留原间距");
            AssertEqual(gap, FloatingDockGeometry.OuterGapPixels(DockEdge.Right, true, gap, dpi, enabled), "右侧保留原间距");
            AssertEqual(gap, FloatingDockGeometry.OuterGapPixels(DockEdge.Bottom, false, gap, dpi, enabled), "智能隐藏不分配间距");
            AssertEqual(0, FloatingDockGeometry.OuterGapPixels(DockEdge.Bottom, true, 0, dpi, enabled), "零间距保持贴边");
        }
    }
}

static void TestGameGuards()
{
    const string game = @"D:\Riot Games\League of Legends\Game\League of Legends.exe";
    Assert(DockVacateRules.IsKnownGameExecutable(game), "准确匹配英雄联盟游戏主程序");
    Assert(DockVacateRules.IsKnownGameExecutable(@"E:\Games\League of Legends\Game\LEAGUE OF LEGENDS.EXE"),
        "用户安装目录和大小写不影响游戏身份");
    foreach (var path in new[] { @"D:\Games\LeagueClient.exe", @"D:\Games\LeagueClientUx.exe",
        @"D:\Games\RiotClientServices.exe", @"D:\Apps\Editor.exe", game + ".lnk", null })
    {
        Assert(!DockVacateRules.IsKnownGameExecutable(path), "客户端、启动器和普通软件不能获得游戏专用工作区保护");
        Assert(!DockVacateRules.IsGameCoveringWorkArea(true, DockVacateRules.IsKnownGameExecutable(path), false),
            "普通无边框窗口铺满工作区不能导致 Dock 持续吞点击");
    }
    Assert(DockVacateRules.IsGameCoveringWorkArea(true, DockVacateRules.IsKnownGameExecutable(game), false),
        "已核验游戏覆盖工作区时保护不依赖标题栏、细边框或最大化标记");
    Assert(!DockVacateRules.IsGameCoveringWorkArea(true, true, isToolOrOverlayWindow: true),
        "工具窗口或穿透覆盖层不能启用游戏工作区保护");
    Assert(!DockVacateRules.IsGameCoveringWorkArea(false, true, false), "游戏普通小窗口不启用工作区保护");

    var recorded = DockVacateRules.GamePaths([@"F:\Games\Wow\_retail_\Wow.exe", "\"F:/Games/Dota 2/dota2.exe\"", null, " ", "Wow.exe", @"F:\Games\readme.txt"]);
    AssertEqual(2, recorded.Count, "只保留可执行文件的记录");
    Assert(DockVacateRules.IsKnownGameExecutable(@"f:\games\wow\_retail_\WOW.EXE", recorded), "Windows 记录过的游戏按完整路径识别，不分大小写");
    Assert(DockVacateRules.IsKnownGameExecutable(@"F:\Games\Dota 2\dota2.exe", recorded), "带引号和斜杠的记录也能识别");
    Assert(!DockVacateRules.IsKnownGameExecutable(@"D:\Tools\Wow.exe", recorded), "其他位置的同名程序不算游戏");
    Assert(!DockVacateRules.IsKnownGameExecutable(@"F:\Steam\steamapps\common\Blender\blender.exe", recorded), "商店目录里的普通软件不算游戏");
    Assert(!DockVacateRules.IsKnownGameExecutable(@"F:\Games\Wow\_retail_\Wow.exe"), "没有 Windows 记录时不认未知游戏");
    Assert(DockVacateRules.IsKnownGameExecutable(game, recorded), "有 Windows 记录时仍识别英雄联盟");
    Assert(!DockVacateRules.IsKnownGameExecutable(null, recorded), "读不到程序路径时不算游戏");
    Assert(DockVacateRules.IsTrueFullScreen(true, false, false, false),
        "未识别程序仍保留真正全屏保护");
    Assert(DockVacateRules.IgnoresPressAfterReveal(revealedAtTicks: 10_000, nowTicks: 10_150), "Dock 刚弹出时的按键不生效");
    Assert(!DockVacateRules.IgnoresPressAfterReveal(10_000, 10_000 + (long)DockVacateRules.RevealClickGuard.TotalMilliseconds),
        "过了防误触时间后按键照常");
    Assert(!DockVacateRules.IgnoresPressAfterReveal(0, 150), "从未弹出过时不拦截");
}

static void TestDockWidgets()
{
    var clockState = new DockState { ShowDateWidget = true, ShowTrayClockWidget = true };
    Assert(!clockState.ShowClockSeconds, "Dock 时钟默认沿用短时间格式");
    clockState.ShowClockSeconds = true;
    AssertEqual(DockClockDisplayMode.TimeAndDate, DockWidgetRules.ClockDisplayMode(clockState),
        "旧配置的托盘、时间和日期按时间和日期显示");
    AssertEqual(0, DockWidgetRules.InfoWidgetCount(clockState), "显示时间时不重复占用日历图标格");
    DockPinRules.Normalize(clockState);
    Assert(clockState.ShowClockWidget && !clockState.ShowDateWidget && !clockState.ShowTrayClockWidget,
        "旧配置归一后只保留时间和日期");
    foreach (var topBarShowsTray in new[] { true, false })
    {
        var retired = new DockState { ShowTrayClockWidget = true };
        DockWidgetRules.RetireTrayClock(retired, topBarShowsTray);
        Assert(retired is { ShowClockWidget: true, ShowTrayClockWidget: false }
            && retired.ShowControlCenterButton == !topBarShowsTray,
            "旧的托盘、时间和日期换成时间和日期，顶栏没有托盘时打开控制中心");
        retired.ShowControlCenterButton = false;
        DockWidgetRules.RetireTrayClock(retired, topBarShowsTray: false);
        Assert(!retired.ShowControlCenterButton, "只转换一次，之后关闭控制中心不再打开");
    }
    var untouched = new DockState { ShowClockWidget = true };
    DockWidgetRules.RetireTrayClock(untouched, topBarShowsTray: false);
    Assert(!untouched.ShowControlCenterButton, "没用过托盘时间的配置不改动");
    foreach (var mode in Enum.GetValues<DockClockDisplayMode>())
    {
        DockWidgetRules.SetClockDisplayMode(clockState, mode);
        var loadedClock = System.Text.Json.JsonSerializer.Deserialize<DockState>(
            System.Text.Json.JsonSerializer.Serialize(clockState))!;
        AssertEqual(mode, DockWidgetRules.ClockDisplayMode(loadedClock), "日期与时间三档应保存并恢复");
        Assert(loadedClock.ShowClockSeconds, "切换日期与时间模式后保留显示秒偏好");
        AssertEqual(mode == DockClockDisplayMode.DateOnly ? 1 : 0, DockWidgetRules.InfoWidgetCount(loadedClock),
            "只有仅日期模式显示红白日期图标");
        AssertEqual(mode == DockClockDisplayMode.Off ? 0 : 1,
            (loadedClock.ShowDateWidget ? 1 : 0) + (loadedClock.ShowClockWidget ? 1 : 0), "日期与时间只启用所选的一种样式");
    }
    AssertEqual(3, DockWidgetRules.TrailingCells(vertical: false, clock: true, controlCenter: true),
        "横向 Dock：时间和日期 2 格、控制中心 1 格");
    AssertEqual(2, DockWidgetRules.TrailingCells(vertical: true, clock: true, controlCenter: true),
        "竖向 Dock 每个小组件只占 1 格");
    AssertEqual(0, DockWidgetRules.TrailingCells(false, false, false), "都关闭时不占位");
    AssertEqual(4, DockWidgetRules.TrailingCells(false, false, false, infoWidgets: 4), "天气、日期、CPU、网速各占 1 格");
    var widgets = new DockState { ShowWeatherWidget = true, ShowCpuWidget = true };
    AssertEqual(2, DockWidgetRules.InfoWidgetCount(widgets), "只数开启的信息小组件");
    Assert(DockWidgetRules.NeedsPerformance(widgets), "CPU 小组件需要共享性能采样");
    Assert(!DockWidgetRules.NeedsPerformance(new DockState { ShowWeatherWidget = true, ShowDateWidget = true }),
        "只有天气和日期时不启动性能采样");
    AssertEqual("12°", DockWidgetRules.Temperature(12.4), "温度取整");
    AssertEqual("-3°", DockWidgetRules.Temperature(-2.5), "负温四舍五入远离零");
    AssertEqual("--", DockWidgetRules.Temperature(null), "没有温度时显示 --");
    AssertEqual("0K", DockWidgetRules.CompactRate(100), "很小的网速显示 0K");
    AssertEqual("190K", DockWidgetRules.CompactRate(190 * 1024), "KB 级网速");
    AssertEqual("2.1M", DockWidgetRules.CompactRate(2.1 * 1024 * 1024), "10 MB 以下保留一位小数");
    AssertEqual("102M", DockWidgetRules.CompactRate(102.4 * 1024 * 1024), "10 MB 以上取整");
    AssertEqual("0K", DockWidgetRules.CompactRate(double.NaN), "异常读数按 0 显示");
    AssertEqual("12月", DockWidgetRules.DateMonth(new DateTime(2026, 12, 11)), "日期小组件的月份");
    AssertEqual("12/11 周五", DockWidgetRules.ClockDate(new DateTime(2026, 12, 11)), "日期带星期");
    // The built-in zh-CN short time pattern differs between Windows versions (H:mm or
    // HH:mm), so the test sets the pattern and checks that it is followed.
    var shortTime = (System.Globalization.CultureInfo)new System.Globalization.CultureInfo("zh-CN").Clone();
    shortTime.DateTimeFormat.ShortTimePattern = "H:mm";
    AssertEqual("9:05", DockWidgetRules.ClockTime(new DateTime(2026, 12, 11, 9, 5, 0), shortTime),
        "时间按系统短时间格式");
    shortTime.DateTimeFormat.ShortTimePattern = "HH:mm";
    AssertEqual("09:05", DockWidgetRules.ClockTime(new DateTime(2026, 12, 11, 9, 5, 0), shortTime),
        "系统设为两位小时时跟随");
    shortTime.DateTimeFormat.LongTimePattern = "tt h:mm:ss";
    shortTime.DateTimeFormat.PMDesignator = "下午";
    AssertEqual("下午 9:05:03", DockWidgetRules.ClockTime(new DateTime(2026, 12, 11, 21, 5, 3), shortTime, true),
        "显示秒时跟随系统时段标记和小时制");
    shortTime.DateTimeFormat.LongTimePattern = "h:mm tt";
    AssertEqual("9:05:00 下午", DockWidgetRules.ClockTime(new DateTime(2026, 12, 11, 21, 5, 0), shortTime, true),
        "系统长时间未包含秒时应在分钟后补齐秒数");
}

static void TestDockControlCenterTiles()
{
    var dock = new DockState();
    AssertEqual("wifi,bluetooth,volume,shutdown-timer", string.Join(",", DockControlCenterRules.EffectiveLarge(dock)), "默认大磁贴");
    AssertEqual("screenshot,projection,show-desktop", string.Join(",", DockControlCenterRules.EffectiveSmall(dock)), "默认小按钮");
    AssertEqual("microphone,dnd,lock,touch-keyboard,notification-center", string.Join(",", DockControlCenterRules.Available(dock)), "通知中心默认仅列为候选");
    DockControlCenterRules.Normalize(dock);
    Assert(dock.ControlCenterLargeTiles is null && dock.ControlCenterSmallTiles is null, "没改过的布局保持默认，不写入配置");

    Assert(DockControlCenterRules.Add(dock, DockControlCenterRules.Lock), "可加入候选项");
    AssertEqual("screenshot,projection,show-desktop,lock", string.Join(",", dock.ControlCenterSmallTiles!), "大磁贴满 4 个时加入小按钮");
    Assert(!DockControlCenterRules.Add(dock, DockControlCenterRules.Lock), "已加入的不能重复加入");
    Assert(DockControlCenterRules.Remove(dock, DockControlCenterRules.Bluetooth), "可移除");
    Assert(DockControlCenterRules.Add(dock, DockControlCenterRules.TouchKeyboard), "可再加入");
    AssertEqual("wifi,volume,shutdown-timer,touch-keyboard", string.Join(",", dock.ControlCenterLargeTiles!), "大磁贴有空位时先放大磁贴");
    Assert(DockControlCenterRules.Move(dock, DockControlCenterRules.TouchKeyboard, 0), "可在本行内移动");
    AssertEqual("touch-keyboard,wifi,volume,shutdown-timer", string.Join(",", dock.ControlCenterLargeTiles!), "移动后的顺序");
    Assert(!DockControlCenterRules.Move(dock, "unknown", 0), "不在布局里的不能移动");

    var saved = new DockState
    {
        ControlCenterLargeTiles = ["wifi", "future-tile", "wifi", "dnd", "lock", "hotspot", "screenshot", "projection"],
        ControlCenterSmallTiles = ["dnd", "projection"]
    };
    DockControlCenterRules.Normalize(saved);
    AssertEqual("wifi,dnd,lock,screenshot", string.Join(",", saved.ControlCenterLargeTiles!), "未知项、已删除的热点和重复项丢弃，大磁贴最多 4 个");
    AssertEqual("projection", string.Join(",", saved.ControlCenterSmallTiles!), "已在大磁贴里的不再出现在小按钮");
    const string notifications = "notification-center";
    Assert(DockControlCenterRules.Add(saved, notifications)
        && DockControlCenterRules.Move(saved, notifications, 0), "可添加并移动通知中心");
    DockControlCenterRules.Normalize(saved);
    AssertEqual("notification-center,projection", string.Join(",", saved.ControlCenterSmallTiles!), "校验后保留通知中心和自定义顺序");
    Assert(DockControlCenterRules.DisplayName(notifications) == "通知中心" && !DockControlCenterRules.IsToggle(notifications)
        && DockControlCenterRules.Remove(saved, notifications), "通知中心为可移除的一次性操作");

    var half = new DockState { ControlCenterLargeTiles = ["screenshot"] };
    DockControlCenterRules.Normalize(half);
    AssertEqual("projection,show-desktop", string.Join(",", half.ControlCenterSmallTiles!), "只存了一行时另一行用默认并去重");

    DockControlCenterRules.Reset(saved);
    Assert(saved.ControlCenterLargeTiles is null && saved.ControlCenterSmallTiles is null, "恢复默认布局");

    var now = new DateTimeOffset(2026, 12, 11, 20, 0, 0, TimeSpan.FromHours(8));
    var off = new DockControlCenterSnapshot(false, null, false, null, null);
    AssertEqual("未连接", DockControlCenterRules.StatusText(DockControlCenterRules.Wifi, off, now), "未连 WLAN");
    AssertEqual("没有麦克风", DockControlCenterRules.StatusText(DockControlCenterRules.Microphone, off, now), "没有麦克风");
    AssertEqual("未设置", DockControlCenterRules.StatusText(DockControlCenterRules.ShutdownTimer, off, now), "未定时");
    Assert(DockControlCenterRules.StatusText(DockControlCenterRules.Screenshot, off, now) is null, "一次性操作没有状态行");
    var on = new DockControlCenterSnapshot(true, "Home-5G", true, true, now.AddHours(1).ToUniversalTime());
    AssertEqual("Home-5G", DockControlCenterRules.StatusText(DockControlCenterRules.Wifi, on, now), "显示网络名");
    AssertEqual("提醒暂不弹出", DockControlCenterRules.StatusText(DockControlCenterRules.DoNotDisturb, on, now), "免打扰开");
    AssertEqual("已静音", DockControlCenterRules.StatusText(DockControlCenterRules.Microphone, on, now), "麦克风静音");
    AssertEqual("没有输出设备", DockControlCenterRules.StatusText(DockControlCenterRules.Volume, off, now), "没有扬声器");
    AssertEqual("45%", DockControlCenterRules.StatusText(DockControlCenterRules.Volume, on with { VolumePercent = 45, SpeakerMuted = false }, now), "音量百分比");
    AssertEqual("已静音", DockControlCenterRules.StatusText(DockControlCenterRules.Volume, on with { VolumePercent = 45, SpeakerMuted = true }, now), "扬声器静音");
    AssertEqual("预计 21:00 关机", DockControlCenterRules.StatusText(DockControlCenterRules.ShutdownTimer, on, now), "按本地时间显示关机时刻");
    Assert(DockControlCenterRules.IsOn(DockControlCenterRules.Wifi, on) && DockControlCenterRules.IsOn(DockControlCenterRules.ShutdownTimer, on)
        && !DockControlCenterRules.IsOn(DockControlCenterRules.Wifi, off), "磁贴亮起状态");
}
