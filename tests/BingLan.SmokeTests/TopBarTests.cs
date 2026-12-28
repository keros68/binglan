using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;
using BingLan.Core.TopBar;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace BingLan.SmokeTests;

/// <summary>Top bar model, persistence, mode orchestration, geometry and module rules.</summary>
public static class TopBarTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void Run()
    {
        TestCaptionInteraction();
        TestDefaultsAndNormalize();
        TestAppMenuButton();
        TestFrostedScrimRule();
        TestPersistenceAndMigration();
        TestDesktopModeOrchestration();
        TestAttentionQueue();
        TestModuleRules();
        TestCapsuleSummary();
        TestRevealZoneAndTopEdge();
        TestReservationRecovery();
        TestThemeTopBarFields();
        TestModuleOrderAndMigration();
        TestTopBarInkModes();
        TestAdaptiveInkAndBackdropRules();
        TestScheduledShutdownRules();
        TestTrayAttentionMatchRules();
        TestTrayAccessibleFilterRules();
    }

    private static void TestReservationRecovery()
    {
        var recovery = new TopBarReservationRecovery();
        Assert(!recovery.TryBeginCheck(0), "正常运行时不应轮询工作区");
        recovery.Restart(100);
        recovery.Restart(500);
        Assert(!recovery.TryBeginCheck(1999) && recovery.TryBeginCheck(2000),
            "连续唤醒和显示变化应在最后一次通知后等待工作区稳定");
        recovery.Schedule(2100);
        Assert(!recovery.TryBeginCheck(5099) && recovery.TryBeginCheck(5100),
            "短重试用尽后应延长等待，不能重新获得整轮重试");
        recovery.Schedule(5200);
        Assert(!recovery.TryBeginCheck(11199) && recovery.TryBeginCheck(11200),
            "显示器分批恢复时允许第三次检查");
        recovery.Schedule(11300);
        Assert(!recovery.TryBeginCheck(100000), "预留持续失败时停止恢复，保留智能隐藏");
        recovery.Restart(100000);
        Assert(recovery.TryBeginCheck(101500), "新的唤醒应能重新启动恢复");
        recovery.Reset();
        Assert(!recovery.TryBeginCheck(120000), "恢复成功或用户切回智能隐藏后应取消待处理检查");
        recovery.Schedule(120000);
        Assert(recovery.TryBeginCheck(121500), "仅收到预留失败通知时也应有一次恢复机会");
    }

    private static void TestAppMenuButton()
    {
        var reordered = new TopBarState();
        Assert(TopBarRules.MoveModule(reordered, TopBarModuleKind.TodoSummary, -1)
            && TopBarRules.AppMenuPlacement(reordered) == (TopBarModuleSide.Left, 1),
            "待办应能左移到冰蓝菜单之前");
        const TopBarModuleKind menu = TopBarModuleKind.AppMenu;
        Assert(TopBarRules.MoveModule(reordered, menu, 1)
            && TopBarRules.ArrangeOrder(reordered).Left.SequenceEqual(
                [TopBarModuleKind.TodoSummary, TopBarModuleKind.Weather, menu, TopBarModuleKind.Performance]),
            "冰蓝菜单应能右移一位");
        Assert(TopBarRules.MoveModuleToSide(reordered, menu, TopBarModuleSide.Right)
            && TopBarRules.ArrangeOrder(reordered).Right[^1] == menu,
            "冰蓝菜单换边后应排在目标侧末尾");
        Assert(TopBarRules.PlaceModule(reordered, menu, TopBarModuleSide.Right, 1)
            && TopBarRules.PlaceModule(reordered, TopBarModuleKind.Weather, TopBarModuleSide.Right, 1)
            && TopBarRules.ArrangeOrder(reordered).Right[2] == menu,
            "拖动其他模块到冰蓝菜单前应顺延菜单位置");
        TopBarRules.SetModule(reordered, menu, false);
        Assert(!TopBarRules.IsModuleOn(reordered, menu) && reordered.ShowAppMenuButton == false,
            "隐藏菜单应写入本机开关");
        TopBarRules.SetModule(reordered, menu, true);
        Assert(TopBarRules.IsModuleOn(reordered, menu)
            && TopBarRules.AppMenuPlacement(reordered) == (TopBarModuleSide.Right, 2)
            && !TopBarRules.ResolveOrder(reordered).Right.Contains(menu),
            "重新启用菜单应保留位置，且菜单不进入主题的模块顺序");

        var centered = new TopBarState();
        TopBarRules.PlaceModule(centered, TopBarModuleKind.Search, TopBarModuleSide.Left, 0);
        TopBarRules.ApplyDensityPreset(centered, TopBarDensityPreset.Balanced);
        TopBarRules.Normalize(centered);
        Assert(TopBarRules.ArrangeOrder(centered).Left[0] == menu,
            "搜索从菜单之前移回居中时，菜单应留在待办之前");
        TopBarRules.PlaceModule(centered, menu, TopBarModuleSide.Left, 1);
        Assert(TopBarRules.AppMenuPlacement(centered) == (TopBarModuleSide.Left, 1)
            && TopBarRules.ArrangeOrder(centered).Left[1] == menu
            && centered.LeftOrder?.First() == TopBarModuleKind.Search,
            "搜索居中时菜单按侧边模块排序，保留搜索图标的位置");
        TopBarRules.ApplyDensityPreset(centered, TopBarDensityPreset.MacMinimal);
        Assert(TopBarRules.ArrangeOrder(centered).Left.Take(3).SequenceEqual(
            [TopBarModuleKind.Search, TopBarModuleKind.TodoSummary, menu]),
            "搜索从居中改回侧边时，菜单应留在待办之后");
        TopBarRules.ApplyDensityPreset(centered, TopBarDensityPreset.Balanced);
        TopBarRules.PlaceModule(centered, TopBarModuleKind.Search, TopBarModuleSide.Left, 1);
        Assert(TopBarRules.ArrangeOrder(centered).Left[2] == menu,
            "居中搜索拖到菜单之前后应与预览顺序一致");

        foreach (var side in new[] { TopBarModuleSide.Left, TopBarModuleSide.Right })
        {
            foreach (var menuFirst in new[] { true, false })
            {
                var adjacent = new TopBarState();
                TopBarRules.PlaceModule(adjacent, menu, side, 0);
                TopBarRules.PlaceModule(adjacent, TopBarModuleKind.Search, side, menuFirst ? 1 : 0);
                var before = TopBarRules.ArrangeOrder(adjacent);
                TopBarRules.SetSearchPlacement(adjacent, TopBarSearchPlacement.CenterBar);
                Assert(!TopBarRules.PlaceModule(adjacent, menu, side, 0),
                    "居中期间拖回原位不应交换菜单与搜索");
                var restored = JsonSerializer.Deserialize<TopBarState>(JsonSerializer.Serialize(adjacent))!;
                TopBarRules.Normalize(restored);
                TopBarRules.SetSearchPlacement(restored, TopBarSearchPlacement.SideIcon);
                var after = TopBarRules.ArrangeOrder(restored);
                Assert(before.Left.SequenceEqual(after.Left) && before.Right.SequenceEqual(after.Right),
                    $"搜索与菜单在 {side} 相邻时，居中、保存并切回图标后应保持顺序（菜单在前={menuFirst}）");
            }
        }

        var legacy = new TopBarState
        {
            LeftOrder = [TopBarModuleKind.Search, TopBarModuleKind.TodoSummary, TopBarModuleKind.Weather, TopBarModuleKind.Performance],
            SearchPlacement = TopBarSearchPlacement.CenterBar,
            AppMenuSide = TopBarModuleSide.Left,
            AppMenuIndex = 1
        };
        TopBarRules.Normalize(legacy);
        Assert(TopBarRules.ArrangeOrder(legacy).Left[1] == menu,
            "旧配置的菜单位置不计居中的搜索，升级后仍在待办之后");

        var neighbors = new TopBarState();
        TopBarRules.PlaceModule(neighbors, TopBarModuleKind.Search, TopBarModuleSide.Left, 2);
        var initial = TopBarRules.ArrangeOrder(neighbors).Left;
        TopBarRules.SetSearchPlacement(neighbors, TopBarSearchPlacement.CenterBar);
        Assert(!TopBarRules.PlaceModule(neighbors, TopBarModuleKind.TodoSummary, TopBarModuleSide.Left, 1),
            "搜索居中时将待办放回原位不应改变顺序");
        TopBarRules.SetSearchPlacement(neighbors, TopBarSearchPlacement.SideIcon);
        Assert(initial.SequenceEqual(TopBarRules.ArrangeOrder(neighbors).Left),
            "切回侧边图标时搜索仍应排在待办之后");

        var state = new TopBarState();
        Assert(TopBarRules.ShowsAppMenuButton(state), "新状态的顶栏应显示冰蓝菜单按钮，方便新用户找到设置");
        var shown = TopBarRules.LayoutSignature(state);
        state.ShowAppMenuButton = false;
        Assert(!TopBarRules.ShowsAppMenuButton(state), "关闭后不应显示冰蓝菜单按钮");
        Assert(TopBarRules.LayoutSignature(state) != shown, "开关冰蓝菜单按钮应触发顶栏重建");

        Assert(TopBarRules.AppMenuPlacement(state) == (TopBarModuleSide.Left, 0), "旧配置菜单默认位于左侧最前");
        state.ShowAppMenuButton = true;
        state.AppMenuSide = TopBarModuleSide.Right;
        state.AppMenuIndex = 3;
        Assert(TopBarRules.AppMenuPlacement(state) == (TopBarModuleSide.Right, 3), "菜单可放到右侧模块之间");
        Assert(TopBarRules.LayoutSignature(state) != shown, "移动菜单按钮应触发顶栏重建");
        var right = TopBarRules.ResolveOrder(state).Right;
        var arranged = TopBarRules.ArrangeOrder(state);
        Assert(arranged.Right.SequenceEqual(right.Take(3).Append(menu).Concat(right.Skip(3)))
            && !arranged.Left.Contains(menu),
            "菜单按钮应排在所选一侧的指定位置，且只出现一次");
        var moved = new TopBarState { AppMenuSide = TopBarModuleSide.Right, AppMenuIndex = 3 };
        Assert(!TopBarRules.IsDefaultOrder(moved) && TopBarRules.ResetOrder(moved) && TopBarRules.IsDefaultOrder(moved)
            && moved.AppMenuSide is null && moved.AppMenuIndex is null,
            "只移动过菜单按钮时也应能恢复默认顺序");
        state.Modules.Battery = false;
        Assert(TopBarRules.AppMenuPlacement(state) == (TopBarModuleSide.Right, 3), "关闭相邻模块应保留菜单顺序");
        state.AppMenuIndex = int.MaxValue;
        Assert(TopBarRules.AppMenuPlacement(state).Index == TopBarRules.ResolveOrder(state).Right.Count,
            "越界的菜单位置应位于对应一侧末尾");
        state.AppMenuSide = (TopBarModuleSide)99;
        state.AppMenuIndex = -3;
        TopBarRules.Normalize(state);
        Assert(TopBarRules.AppMenuPlacement(state) == (TopBarModuleSide.Left, 0), "无效菜单位置应恢复左侧最前");

        foreach (var setting in new[] { "TopBarAppMenuRow", "TopBarAppMenuButtonCheckBox", "TopBarAppMenuPositionRow", "TopBarAppMenuPositionComboBox" })
        {
            Assert(SettingsTabRules.TryGetTabForSetting(setting, out var tab) && tab == SettingsTabRules.TopBarModulesTab,
                "菜单按钮设置搜索应切换到模块编排标签");
        }

        var app = new AppState();
        app.TopBar.ShowAppMenuButton = false;
        app.TopBar.AppMenuSide = TopBarModuleSide.Right;
        app.TopBar.AppMenuIndex = 4;
        app.TopBar.AppMenuBeforeCenteredSearch = true;
        var json = System.Text.Json.JsonSerializer.Serialize(
            BingLan.Core.Themes.ThemeRules.Export(app, "菜单按钮", new BingLan.Core.Themes.ThemeArea(0, 0, 1920, 1040), new Version(1, 2, 0)));
        Assert(!json.Contains(nameof(TopBarState.ShowAppMenuButton), StringComparison.Ordinal), "冰蓝菜单按钮开关属于本机设置，不进主题包");
        Assert(!json.Contains(nameof(TopBarState.AppMenuSide), StringComparison.Ordinal)
            && !json.Contains(nameof(TopBarState.AppMenuBeforeCenteredSearch), StringComparison.Ordinal)
            && !json.Contains(nameof(TopBarState.AppMenuIndex), StringComparison.Ordinal), "冰蓝菜单位置属于本机设置，不进主题包");
    }
    private static void TestDefaultsAndNormalize()
    {
        var state = new TopBarState();
        Assert(!state.IsEnabled, "顶栏默认关闭");
        Assert(state.VisibilityMode == TopBarVisibilityMode.ReserveTopEdge, "默认预留顶边");
        Assert(!state.ShowAtBottom, "信息条位置默认在屏幕顶部");
        Assert(state.DisplayMode == TopBarDisplayMode.FullWidth, "默认整条布局");
        Assert(state.MonitorDeviceName is null, "默认主屏");
        Assert(Math.Abs(state.SurfaceOpacity - 0.82d) < 0.001d, "默认不透明度");
        Assert(state.SurfaceColor == TopBarState.DefaultSurfaceColor, "默认表面色");
        Assert(state.InkMode == TopBarInkMode.Auto, "顶栏默认根据背景选择字色");
        Assert(!state.FollowCardLook, "默认深色菜单栏外观，不跟随卡片");
        Assert(Math.Abs(state.Height - TopBarState.DefaultHeightDip) < 0.001d, "默认高度");
        Assert(!state.HideWhenDesktopIconsVisible, "显示桌面图标时隐藏顶栏默认关闭");
        Assert(TopBarRules.ModuleLabel(TopBarModuleKind.Power) == "电源", "电源模块标签应为电源");
        Assert(TopBarRules.DefaultRightOrder[^2] == TopBarModuleKind.Clock
            && TopBarRules.DefaultRightOrder[^1] == TopBarModuleKind.Power,
            "电源模块默认排在右侧时钟之后");
        foreach (var kind in TopBarRules.ModuleOrder)
        {
            // Fusion extension: the peripheral-battery module is opt-in, and power is opt-in.
            if (kind == TopBarModuleKind.PeripheralBattery)
            {
                Assert(!TopBarRules.IsModuleOn(state.Modules, kind), "外设电量模块默认关闭（融合扩展，需手动开启）");
                continue;
            }
            if (kind == TopBarModuleKind.Power)
            {
                Assert(!TopBarRules.IsModuleOn(state.Modules, kind), "电源模块默认关闭（按需开启）");
                continue;
            }
            Assert(TopBarRules.IsModuleOn(state, kind), $"模块 {kind} 默认开启");
        }

        state.VisibilityMode = (TopBarVisibilityMode)99;
        state.DisplayMode = (TopBarDisplayMode)99;
        state.InkMode = (TopBarInkMode)99;
        state.SurfaceOpacity = 5d;
        state.SurfaceColor = "not-a-color";
        state.Height = 500d;
        // A file from before the top bar carries no module node, which reads as null.
        state.Modules = JsonSerializer.Deserialize<TopBarState>("{}")!.Modules;
        TopBarRules.Normalize(state);
        Assert(state.VisibilityMode == TopBarVisibilityMode.ReserveTopEdge, "未知显示方式回退预留");
        Assert(state.DisplayMode == TopBarDisplayMode.FullWidth, "未知布局回退整条");
        Assert(state.InkMode == TopBarInkMode.Auto, "未知顶栏字色应回退自动");
        Assert(Math.Abs(state.SurfaceOpacity - 1d) < 0.001d, "不透明度钳制到 1");
        Assert(Math.Abs(state.Height - TopBarState.MaximumHeightDip) < 0.001d, "高度钳制到上限");
        Assert(state.Modules is not null, "模块开关缺失时补默认");

        TopBarRules.SetModule(state.Modules!, TopBarModuleKind.Volume, false);
        Assert(!TopBarRules.IsModuleOn(state.Modules!, TopBarModuleKind.Volume), "模块开关可关闭");
        Assert(TopBarRules.IsModuleOn(state.Modules!, TopBarModuleKind.Clock), "其他模块不受影响");
        TopBarRules.SetModule(state.Modules!, TopBarModuleKind.Power, true);
        Assert(TopBarRules.IsModuleOn(state.Modules!, TopBarModuleKind.Power), "电源模块开关可开启");
    }

    private static void TestFrostedScrimRule()
    {
        Assert(DesktopStyleRules.SupportsTopBarFrostedScrim("#D61E1F24"), "可见的深色表面应自动启用磨砂");
        Assert(DesktopStyleRules.SupportsTopBarFrostedScrim("#D6D8CFF0"), "可见的浅色表面也应自动启用磨砂");
        Assert(!DesktopStyleRules.SupportsTopBarFrostedScrim("#01FFFFFF"), "近透明表面应自动使用清透效果");
        Assert(!DesktopStyleRules.SupportsTopBarFrostedScrim("#00FFFFFF"), "全透明表面不应启用磨砂");
    }

    private static void TestPersistenceAndMigration()
    {
        var directory = Path.Combine(Path.GetTempPath(), "binglan-topbar-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new LocalStateStore(directory);
            var state = store.Load();
            Assert(state.SchemaVersion == AppState.CurrentSchemaVersion, "新状态为当前版本");
            Assert(state.TopBar is { IsEnabled: false }, "新状态顶栏默认关闭");

            state.TopBar.IsEnabled = true;
            state.TopBar.MonitorDeviceName = "\\\\.\\DISPLAY2";
            state.TopBar.VisibilityMode = TopBarVisibilityMode.SmartHide;
            state.TopBar.ShowAtBottom = true;
            state.TopBar.DisplayMode = TopBarDisplayMode.Capsule;
            state.TopBar.InkMode = TopBarInkMode.White;
            state.TopBar.HideWhenDesktopIconsVisible = true;
            state.TopBar.ShowAppMenuButton = false;
            state.TopBar.AppMenuSide = TopBarModuleSide.Right;
            state.TopBar.AppMenuIndex = 4;
            TopBarRules.SetModule(state.TopBar.Modules, TopBarModuleKind.Network, false);
            TopBarRules.SetModule(state.TopBar.Modules, TopBarModuleKind.Power, true);
            state.TodoWidgets.Add(new TodoWidgetState
            {
                Items =
                [
                    new TodoItemState { Text = "A" },
                    new TodoItemState { Text = "B", IsCompleted = true }
                ]
            });
            store.Save(state);

            var reloaded = store.Load();
            Assert(reloaded.TopBar.IsEnabled, "顶栏开关持久化");
            Assert(reloaded.TopBar.MonitorDeviceName == "\\\\.\\DISPLAY2", "显示器持久化");
            Assert(reloaded.TopBar.VisibilityMode == TopBarVisibilityMode.SmartHide, "显示方式持久化");
            Assert(reloaded.TopBar.ShowAtBottom, "底部信息条位置持久化");
            Assert(reloaded.TopBar.DisplayMode == TopBarDisplayMode.Capsule, "胶囊布局持久化");
            Assert(reloaded.TopBar.InkMode == TopBarInkMode.White, "固定白色应在重启后保留");
            Assert(reloaded.TopBar.HideWhenDesktopIconsVisible,
                "显示桌面图标时隐藏顶栏开关持久化");
            Assert(!TopBarRules.ShowsAppMenuButton(reloaded.TopBar)
                && TopBarRules.AppMenuPlacement(reloaded.TopBar) == (TopBarModuleSide.Right, 4),
                "菜单按钮显隐及位置应在重启后保留");
            Assert(!TopBarRules.IsModuleOn(reloaded.TopBar.Modules, TopBarModuleKind.Network), "模块开关持久化");
            Assert(TopBarRules.IsModuleOn(reloaded.TopBar.Modules, TopBarModuleKind.Power), "电源模块开关持久化");

            var v85 = JsonSerializer.SerializeToNode(state)!;
            v85["SchemaVersion"] = 85;
            v85["TopBar"]!.AsObject().Remove(nameof(TopBarState.InkMode));
            File.WriteAllText(store.StatePath, v85.ToJsonString());
            var upgraded = store.Load();
            Assert(upgraded.SchemaVersion == AppState.CurrentSchemaVersion
                && upgraded.TopBar.InkMode == TopBarInkMode.Auto && upgraded.TopBar.ShowAtBottom
                && upgraded.TopBar.IsEnabled && upgraded.TodoWidgets.Count == state.TodoWidgets.Count,
                "升级缺少字色的配置应默认自动，保留已有信息条和卡片");

            var v67 = JsonSerializer.SerializeToNode(state)!;
            v67["SchemaVersion"] = 67;
            v67["TopBar"]!.AsObject().Remove(nameof(TopBarState.ShowAtBottom));
            File.WriteAllText(store.StatePath, v67.ToJsonString());
            var oldPlacement = store.Load();
            Assert(oldPlacement.SchemaVersion == AppState.CurrentSchemaVersion
                && oldPlacement.TopBar.IsEnabled && !oldPlacement.TopBar.ShowAtBottom,
                "旧配置升级保留信息条开关，位置在顶部");

            var v32 = JsonSerializer.SerializeToNode(state)!;
            v32["SchemaVersion"] = 32;
            v32["TopBar"]!["Modules"]!.AsObject().Remove("TrayOverflow");
            File.WriteAllText(store.StatePath, v32.ToJsonString());
            var withTray = store.Load();
            Assert(withTray.SchemaVersion == AppState.CurrentSchemaVersion && withTray.TopBar.Modules.TrayOverflow,
                "v32 迁移后默认显示托盘入口");
            Assert(!withTray.TopBar.Modules.Network && withTray.TopBar.IsEnabled, "迁移保留其他顶栏设置");
            TopBarRules.SetModule(withTray.TopBar.Modules, TopBarModuleKind.TrayOverflow, false);
            store.Save(withTray);
            Assert(!store.Load().TopBar.Modules.TrayOverflow, "托盘入口关闭后持久化，不在重载时重新开启");

            // A v26 file has no TopBar node; loading gives a bar that is off.
            var v26 = JsonSerializer.SerializeToNode(state);
            v26!["SchemaVersion"] = 26;
            v26["TopBar"] = null;
            File.WriteAllText(
                Path.Combine(directory, "widgets.json"),
                v26.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            var migrated = store.Load();
            Assert(migrated.SchemaVersion == AppState.CurrentSchemaVersion, "v26 迁移到当前版本");
            Assert(migrated.TopBar is { IsEnabled: false }, "迁移后顶栏默认关闭");
            Assert(migrated.TodoWidgets.Count == state.TodoWidgets.Count, "迁移不改动待办");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static void TestDesktopModeOrchestration()
    {
        var dock = new DockState();
        var taskbar = new TaskbarState();
        var topBar = new TopBarState();
        var experience = DesktopExperienceRules.CreateDefault();

        topBar.Modules.TrayOverflow = false;
        topBar.Modules.Weather = false;
        DesktopModeRules.Apply(DesktopMode.AppleStyle, dock, taskbar, topBar, experience);
        Assert(taskbar.FullHide && topBar.Modules.TrayOverflow && !topBar.Modules.Weather,
            "主动选择苹果式时，完全隐藏所需的托盘入口应一起开启，保留其他模块偏好");
        topBar.Modules.TrayOverflow = false;
        _ = DesktopModeRules.Match(dock, taskbar, topBar);
        Assert(!topBar.Modules.TrayOverflow, "读取当前方案不能重新开启用户隐藏的托盘");
        DesktopModeRules.Apply(DesktopMode.AppleStyle, dock, taskbar, topBar, experience, supportsFullHide: false);
        Assert(!taskbar.FullHide && !topBar.Modules.TrayOverflow,
            "不支持完全隐藏时保留自动隐藏和用户的托盘偏好");
        DesktopModeRules.Apply(DesktopMode.AppleStyle, dock, taskbar, topBar, experience);
        Assert(topBar.IsEnabled, "苹果式开顶栏");
        Assert(taskbar.Mode == TaskbarMode.SmartHide, "苹果式任务栏智能隐藏（既有语义）");
        Assert(!experience.GetComponent(DesktopComponentKind.TimeDate).IsVisible, "苹果式关时间卡");
        Assert(!experience.GetComponent(DesktopComponentKind.Weather).IsVisible, "苹果式关天气卡");
        Assert(!experience.GetComponent(DesktopComponentKind.Performance).IsVisible, "苹果式关性能卡");
        Assert(experience.GetComponent(DesktopComponentKind.Greeting).IsVisible, "问候语不受影响");
        Assert(experience.GetComponent(DesktopComponentKind.Todo).IsVisible, "待办卡不受影响");

        // 顶栏开关不参与模式回显：苹果式关掉顶栏后仍回显苹果式（任务栏组合不变）。
        topBar.IsEnabled = false;
        Assert(DesktopModeRules.Detect(dock, taskbar) == DesktopMode.AppleStyle, "顶栏不参与 Detect");

        DesktopModeRules.Apply(DesktopMode.IceBlueHybrid, dock, taskbar, topBar, experience);
        Assert(!topBar.IsEnabled, "冰蓝混合关顶栏");
        Assert(taskbar.Mode == TaskbarMode.Transparent, "冰蓝混合任务栏透明");
        Assert(experience.GetComponent(DesktopComponentKind.TimeDate).IsVisible, "冰蓝混合恢复信息卡");

        DesktopModeRules.Apply(DesktopMode.WindowsNative, dock, taskbar, topBar, experience);
        Assert(!topBar.IsEnabled && !dock.IsEnabled, "Windows 原生关顶栏与 Dock");
        Assert(taskbar.Mode == TaskbarMode.SystemDefault, "Windows 原生任务栏默认");
        Assert(experience.GetComponent(DesktopComponentKind.Weather).IsVisible, "Windows 原生恢复信息卡");
        Assert(DesktopModeRules.Match(dock, taskbar, topBar) is { Mode: DesktopMode.WindowsNative, IsExact: true },
            "刚应用的方案应完全匹配");

        DesktopModeRules.Apply(DesktopMode.AppleStyle, dock, taskbar, topBar, experience);
        taskbar.Mode = TaskbarMode.Transparent;
        var drifted = DesktopModeRules.Match(dock, taskbar, topBar);
        Assert(drifted.Mode == DesktopMode.AppleStyle && drifted.Differences.SequenceEqual(["任务栏改为透明"]),
            "苹果式下改任务栏应显示为在苹果式基础上自定义，而不是误认成冰蓝混合");
        Assert(drifted is { TaskbarChanged: true, DockChanged: false, TopBarChanged: false },
            "方案摘要只把任务栏标为已自定义");
        taskbar.Mode = TaskbarMode.SmartHide;
        topBar.IsEnabled = false;
        drifted = DesktopModeRules.Match(dock, taskbar, topBar);
        Assert(drifted.Mode == DesktopMode.IceBlueHybrid && drifted.Differences.SequenceEqual(["任务栏改为自动隐藏"]),
            "没有顶栏的悬浮 Dock 按冰蓝混合描述，差异只剩任务栏样式");
        dock.IsEnabled = false;
        topBar.IsEnabled = true;
        taskbar.Mode = TaskbarMode.SystemDefault;
        taskbar.FullHide = false;
        drifted = DesktopModeRules.Match(dock, taskbar, topBar);
        Assert(drifted is { Mode: DesktopMode.WindowsNative, TopBarChanged: true, DockChanged: false, TaskbarChanged: false },
            "只开顶栏时按 Windows 原生描述，摘要只标出顶端信息条");

        DesktopModeRules.Apply(DesktopMode.AppleStyle, dock, taskbar, topBar, experience);
        Assert(DesktopModeRules.GetDockVisibilitySummary(dock) == "始终显示，保留底部空间",
            "方案默认应显示始终显示并保留底部空间");
        dock.ReleaseWhenMaximized = true;
        drifted = DesktopModeRules.Match(dock, taskbar, topBar);
        Assert(drifted is { Mode: DesktopMode.AppleStyle, DockChanged: true }
                && drifted.Differences.Contains("Dock 开启了最大化让出底部空间"),
            "开启最大化让出时应在偏离详情和 Dock 摘要标记中体现");
        Assert(DesktopModeRules.GetDockVisibilitySummary(dock) == "始终显示（最大化时让出底部空间）",
            "摘要应区分始终显示与最大化让出状态");
        DesktopModeRules.Apply(DesktopMode.AppleStyle, dock, taskbar, topBar, experience);
        Assert(!dock.ReleaseWhenMaximized, "重新应用桌面方案应复位最大化让出开关");

        dock.VisibilityMode = DockVisibilityMode.SmartHide;
        drifted = DesktopModeRules.Match(dock, taskbar, topBar);
        Assert(drifted is { Mode: DesktopMode.AppleStyle, DockChanged: true }
                && drifted.Differences.Contains("Dock 改为智能隐藏"),
            "切为智能隐藏时应体现 Dock 偏离");
        Assert(DesktopModeRules.GetDockVisibilitySummary(dock) == "智能隐藏",
            "智能隐藏摘要应显示智能隐藏");
    }

    private static void TestAttentionQueue()
    {
        var queue = new TopBarAttentionQueue();
        Assert(queue.Flashed(101, 1), "首次闪烁入队");
        Assert(!queue.Flashed(101, 1), "重复闪烁不重复入队");
        Assert(!queue.Flashed(0, 1), "空句柄忽略");
        Assert(
            queue.Flashed(202, 2) && queue.Flashed(303, 3) && queue.Flashed(404, 4) && queue.Flashed(505, 5),
            "多个窗口依次入队");
        Assert(
            queue.OrderedWindows.SequenceEqual([101, 202, 303, 404, 505]),
            "按请求先后排序");

        Assert(queue.Cleared(303), "激活清除");
        Assert(!queue.Cleared(999), "未入队清除返回假");
        Assert(queue.ProcessOf(101) == 1, "闪烁时记下进程供名字回退");
        queue.Flashed(303, 3);
        Assert(
            queue.OrderedWindows.SequenceEqual([101, 202, 404, 505, 303]),
            "再次闪烁排到队尾");

        // 只清真正销毁的句柄；隐藏消息窗不在任何枚举里，也不能被顺手删掉。
        queue.RemoveRange([202, 404]);
        Assert(
            queue.OrderedWindows.SequenceEqual([101, 505, 303]),
            "只移除已销毁的窗口");

        var (shown, overflow) = TopBarAttentionQueue.ResolveDisplay(queue.OrderedWindows, 3);
        Assert(shown.Count == 3 && overflow == 0, "刚好上限时全部显示");
        queue.Flashed(606, 6);
        queue.Flashed(707, 7);
        (shown, overflow) = TopBarAttentionQueue.ResolveDisplay(queue.OrderedWindows, 3);
        Assert(shown.SequenceEqual([101, 505, 303]), "显示前三个");
        Assert(overflow == 2, "剩余折叠计数");
        (shown, overflow) = TopBarAttentionQueue.ResolveDisplay([], 3);
        Assert(shown.Count == 0 && overflow == 0, "空队列无溢出");

        // 动态提醒容量应遵守居中搜索框对称约束，不挤塌居中搜索条，且不超过安全上限。
        Assert(TopBarAttentionQueue.ComputeDisplayCapacity(0, 1920, 200, 200, true, true) == 0, "无提醒时容量为 0");
        Assert(TopBarAttentionQueue.ComputeDisplayCapacity(8, 1920, 300, 200, true, true) == 8,
            "宽屏居中搜索图标样式可展示全部 8 条提醒");
        Assert(TopBarAttentionQueue.ComputeDisplayCapacity(20, 3840, 200, 200, true, true) == TopBarState.MaximumAttentionApps,
            "超大屏幕受安全上限 MaximumAttentionApps 约束");
        var tightCenteredCap = TopBarAttentionQueue.ComputeDisplayCapacity(8, 1280, 520, 100, true, iconOnly: false);
        Assert(tightCenteredCap == 1, $"居中搜索对称余量紧张时退回至少 1 条（实测 {tightCenteredCap}）");
        var nonCenteredCap = TopBarAttentionQueue.ComputeDisplayCapacity(8, 1280, 520, 100, centeredSearchActive: false, iconOnly: false);
        Assert(nonCenteredCap == 4, $"无居中搜索时可利用对侧余量显示更多提醒（实测 {nonCenteredCap}）");
        var overflowAwareCap = TopBarAttentionQueue.ComputeDisplayCapacity(5, 1920, 768, 100, centeredSearchActive: true, iconOnly: true);
        Assert(overflowAwareCap == 3, $"溢出显示 +N 时应扣除徽标宽度避免挤压搜索框（实测 {overflowAwareCap}）");

        // 同一应用的多个隐藏消息窗口闪烁时合并为一条，激活该应用的可见主窗口后一并清除。
        var dedupQueue = new TopBarAttentionQueue();
        Assert(dedupQueue.Flashed(9001, 42), "隐藏消息窗口首次闪烁入队");
        Assert(!dedupQueue.Flashed(9002, 42), "同一进程第二个隐藏消息窗口不重复生成消息项");
        Assert(dedupQueue.OrderedWindows.SequenceEqual([9001]), "同一应用只保留一条顶栏消息提示");
        Assert(dedupQueue.Closed(9001), "首个隐藏窗口销毁时顺延到仍存活的闪烁窗口");
        Assert(dedupQueue.OrderedWindows.SequenceEqual([9002]) && dedupQueue.ProcessOf(9002) == 42, "顺延后保留进程归属");
        Assert(dedupQueue.Cleared(3001, 42), "激活同进程的可见主窗口应清除隐藏窗口残留的消息提示");
        Assert(dedupQueue.OrderedWindows.Count == 0, "激活主窗口后顶栏不再残留消息提示");

        // 应用宿主共享进程（ApplicationFrameHost）按句柄独立计数，不跨应用误合并或误清。
        var frameHostPid = AttentionFlashRules.EffectiveProcessId(88, @"C:\Windows\System32\ApplicationFrameHost.exe");
        Assert(frameHostPid == 0, "ApplicationFrameHost 不参与按进程合并");
        Assert(dedupQueue.Flashed(7001, frameHostPid) && dedupQueue.Flashed(7002, frameHostPid), "两个打包应用窗口分别保留");
        Assert(dedupQueue.Cleared(7001, frameHostPid) && dedupQueue.OrderedWindows.SequenceEqual([7002]), "激活其中一个打包应用不清另一个");

        // 过滤系统外壳、通知宿主、输入法及已处于前台的应用自身的闪烁，避免产生无法消除的“消息”。
        Assert(!AttentionFlashRules.ShouldRecordFlash(
                8001, true, 50, 99, @"C:\Windows\SystemApps\ShellExperienceHost_cw5n1h2txyewy\ShellExperienceHost.exe",
                "Windows.UI.Core.CoreWindow", 200, 20, false),
            "系统通知宿主闪烁不应生成顶栏消息");
        Assert(!AttentionFlashRules.ShouldRecordFlash(
                8002, true, 51, 99, @"C:\Windows\explorer.exe", "Shell_TrayWnd", 200, 20, false),
            "任务栏自身闪烁不应生成顶栏消息");
        Assert(AttentionFlashRules.ShouldRecordFlash(
                8003, true, 51, 99, @"C:\Windows\explorer.exe", "CabinetWClass", 200, 20, false),
            "文件资源管理器窗口不在前台时的闪烁允许提示");
        Assert(!AttentionFlashRules.ShouldRecordFlash(
                9001, true, 42, 99, @"D:\Program Files\Tencent\Weixin\Weixin.exe", "Qt51514QWindowIcon",
                3001, 42, foregroundIsMinimized: false),
            "微信主窗口已处于前台未最小化时，其隐藏窗口闪烁不应挂出常驻消息");
        Assert(AttentionFlashRules.ShouldRecordFlash(
                9001, true, 42, 99, @"D:\Program Files\Tencent\Weixin\Weixin.exe", "Qt51514QWindowIcon",
                3001, 42, foregroundIsMinimized: true, isWindowVisible: false),
            "微信主窗口已最小化时，其隐藏窗口闪烁仍应提示");
        Assert(!AttentionFlashRules.ShouldRecordFlash(
                8101, true, 60, 99, @"C:\Program Files\WSL\msrdc.exe", "TscShellContainerClass",
                200, 20, false, isWindowVisible: true),
            "WSLg 后台 Remote Desktop 容器窗口闪烁不应生成顶栏常驻消息");
        Assert(!AttentionFlashRules.ShouldRecordFlash(
                8102, true, 60, 99,
                @"C:\Program Files\WindowsApps\MicrosoftCorporationII.WindowsSubsystemForLinux_2.3.26.0_x64__8wekyb3d8bbwe\msrdc.exe",
                "TscShellContainerClass", 200, 20, false, isWindowVisible: false),
            "Store 版 WSLg 后台 Remote Desktop 容器窗口闪烁应忽略");
        Assert(!AttentionFlashRules.ShouldRecordFlash(
                8103, true, 60, 99, @"C:\Program Files\WSL\msrdc.exe", "RAIL_WINDOW",
                200, 20, false, isWindowVisible: false),
            "WSLg 不可见的 RAIL_WINDOW 不应生成无法清除的顶栏消息");
        Assert(AttentionFlashRules.ShouldRecordFlash(
                8104, true, 60, 99, @"C:\Program Files\WSL\msrdc.exe", "RAIL_WINDOW",
                200, 20, false, isWindowVisible: true),
            "WSLg 可见的 Linux GUI 窗口闪烁允许提示");
        Assert(AttentionFlashRules.EffectiveProcessId(60, @"C:\Program Files\WSL\msrdc.exe") == 0,
            "WSLg msrdc.exe 作为多窗口共享宿主不按进程号合并");
        Assert(AttentionFlashRules.ChooseDisplayName(null, null, @"C:\Program Files\WSL\msrdc.exe", "gedit (Ubuntu)") == "gedit (Ubuntu)",
            "WSLg 可见窗口应显示自身窗口标题而非 msrdc");
        Assert(AttentionFlashRules.ShouldRecordFlash(
                8105, true, 61, 99, @"C:\Program Files\Remote Desktop\msrdc.exe", "TscShellContainerClass",
                200, 20, false, isWindowVisible: true),
            "独立安装的 Microsoft Remote Desktop 客户端闪烁不应被 WSLg 规则误伤");
        Assert(AttentionFlashRules.ShouldRecordFlash(
                8106, true, 62, 99, @"C:\Windows\System32\mstsc.exe", "TscShellContainerClass",
                200, 20, false, isWindowVisible: true),
            "Windows 原生远程桌面闪烁不应被 WSLg 规则误伤");
        Assert(AttentionFlashRules.ChooseDisplayName("微信", null, @"D:\App\Weixin.exe", "") == "微信",
            "托盘驻留无可见窗口时优先显示程序友好名称而非泛化的“消息”");
        Assert(AttentionFlashRules.ChooseDisplayName("Weixin", "Weixin", @"D:\Program Files\Tencent\Weixin\Weixin.exe", "") == "微信",
            "微信 4.x 的拼音 Weixin 应规范化为中文“微信”");
        Assert(AttentionFlashRules.ChooseDisplayName("WeChat Work", "WXWork", @"D:\Program Files\WXWork\WXWork.exe", "") == "企业微信",
            "企业微信的 WeChat Work / WXWork 应规范化为中文“企业微信”");
        Assert(AttentionFlashRules.ChooseDisplayName("DingtalkLauncher", null, @"D:\App\DingtalkLauncher.exe", "") == "钉钉",
            "钉钉启动器进程名应规范化为中文“钉钉”");
        Assert(AttentionFlashRules.ChooseDisplayName("Feishu", null, @"D:\App\Feishu.exe", "") == "飞书",
            "飞书英文名应规范化为中文“飞书”");
        Assert(AttentionFlashRules.ChooseDisplayName("Contoso Editor", null, @"D:\Tools\Code.exe", "") == "Contoso Editor",
            "已有明确程序描述名时不应被同名可执行文件名覆盖");
        Assert(AttentionFlashRules.ChooseDisplayName(null, null, @"D:\Tools\Code.exe", "") == "VS Code",
            "缺少程序描述名时应按可执行文件名规范化");
    }

    private static void TestModuleRules()
    {
        Assert(TopBarModuleRules.CountIncompleteTodos([]) == 0, "无待办卡计 0");

        var widgets = new List<TodoWidgetState>
        {
            new()
            {
                Items =
                [
                    new TodoItemState { Text = "A" },
                    new TodoItemState { Text = "B", IsCompleted = true },
                    new TodoItemState { Text = "" }
                ]
            },
            new()
            {
                Items =
                [
                    new TodoItemState { Text = "C" },
                    new TodoItemState { Text = "D" }
                ]
            }
        };
        Assert(TopBarModuleRules.CountIncompleteTodos(widgets) == 3, "统计未完成且有文字的项");

        Assert(
            TopBarModuleRules.ClassifyBattery(0, 1) == TopBarBatteryStatus.OnBattery,
            "AC 断开为电池供电");
        Assert(
            TopBarModuleRules.ClassifyBattery(1, 8) == TopBarBatteryStatus.Charging,
            "AC 接入且充电标志为充电");
        Assert(
            TopBarModuleRules.ClassifyBattery(1, 9) == TopBarBatteryStatus.Charging,
            "AC 接入且高电量+充电位为充电");
        Assert(
            TopBarModuleRules.ClassifyBattery(1, 2 | 8) == TopBarBatteryStatus.Charging,
            "AC 接入且低电量+充电位为充电");
        Assert(
            TopBarModuleRules.ClassifyBattery(1, 1) == TopBarBatteryStatus.PluggedIn,
            "AC 接入无充电标志为已接电源");
        Assert(
            TopBarModuleRules.ClassifyBattery(1, 255) == TopBarBatteryStatus.PluggedIn,
            "电池标志未知（255）时不得因位掩码全 1 误判为充电");
        Assert(
            TopBarModuleRules.ClassifyBattery(255, 255) == TopBarBatteryStatus.Unknown,
            "未知 AC 状态");
        Assert(TopBarModuleRules.IsBatteryPercentKnown(100), "100% 是已知电量");
        Assert(TopBarModuleRules.IsBatteryPercentKnown(0), "0% 是已知电量");
        Assert(!TopBarModuleRules.IsBatteryPercentKnown(128), "128 表示未知");
        Assert(!TopBarModuleRules.IsBatteryPercentKnown(255), "255 表示未知");

        // 电池字形（微软字形表）：普通 0~9 格 E850..E859、10 格 E83F；充电 0~8 格 E85A..E862、9 格 E83E、10 格 EA93。
        // E863..E86B / EA94 / EA95 是 BatterySaver（省电模式），不应出现在电池电源状态图标里。
        const string normalGlyphs = "\uE850\uE851\uE852\uE853\uE854\uE855\uE856\uE857\uE858\uE859\uE83F";
        const string chargingGlyphs = "\uE85A\uE85B\uE85C\uE85D\uE85E\uE85F\uE860\uE861\uE862\uE83E\uEA93";
        for (var percent = 0; percent <= 100; percent++)
        {
            var level = Math.Min(percent / 10, 10);
            var normal = normalGlyphs[level].ToString();
            var charging = chargingGlyphs[level].ToString();
            Assert(TopBarModuleRules.FormatBatteryGlyph(percent, TopBarBatteryStatus.OnBattery) == normal, $"使用电池 {percent}%");
            Assert(TopBarModuleRules.FormatBatteryGlyph(percent, TopBarBatteryStatus.Unknown) == normal, $"电源未知 {percent}%");
            Assert(TopBarModuleRules.FormatBatteryGlyph(percent, TopBarBatteryStatus.Charging) == charging, $"充电 {percent}%");
            Assert(TopBarModuleRules.FormatBatteryGlyph(percent, TopBarBatteryStatus.PluggedIn) == charging, $"插电未充电 {percent}%");
        }
        Assert(
            TopBarModuleRules.FormatBatteryGlyph(-1, TopBarBatteryStatus.Unknown) == TopBarModuleRules.BatteryUnknownGlyph
            && TopBarModuleRules.FormatBatteryGlyph(128, TopBarBatteryStatus.OnBattery) == TopBarModuleRules.BatteryUnknownGlyph,
            "未知电量显示 BatteryUnknown");

        var network = TopBarModuleRules.ClassifyNetwork([(true, true), (true, false)]);
        Assert(network is { Connected: true, Label: "WLAN" }, "无线优先命名");
        network = TopBarModuleRules.ClassifyNetwork([(true, false)]);
        Assert(network is { Connected: true, Label: "以太网" }, "仅有线为以太网");
        network = TopBarModuleRules.ClassifyNetwork([(false, true)]);

        // 未连 Wi-Fi 时，Windows 自带常驻 Up 的 WAN Miniport、WFP/QoS 过滤驱动与 WSL/VMware 虚拟网卡不得误报为有线连接。
        TopBarModuleRules.NetworkAdapterCandidate[] offlineWithPseudoAdapters =
        [
            new(IsUp: false, IsWireless: true, IsLoopbackOrTunnel: false, IsPpp: false, "WLAN", "Realtek WiFi 7", 0, false, false),
            new(IsUp: false, IsWireless: false, IsLoopbackOrTunnel: false, IsPpp: false, "以太网", "Realtek PCIe GbE", 0, false, false),
            new(IsUp: true, IsWireless: false, IsLoopbackOrTunnel: false, IsPpp: false, "本地连接* 6", "WAN Miniport (IP)", -1, false, false),
            new(IsUp: true, IsWireless: false, IsLoopbackOrTunnel: false, IsPpp: false, "本地连接* 6-QoS Packet Scheduler-0000", "WAN Miniport (IP)-QoS Packet Scheduler-0000", -1, false, false),
            new(IsUp: true, IsWireless: false, IsLoopbackOrTunnel: false, IsPpp: false, "vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", 10_000_000_000, false, true),
            new(IsUp: true, IsWireless: false, IsLoopbackOrTunnel: false, IsPpp: false, "VMnet8", "VMware Virtual Ethernet Adapter for VMnet8", 100_000_000, false, true),
        ];
        Assert(TopBarModuleRules.SelectActiveNetworkAdapterIndex(offlineWithPseudoAdapters) == -1,
            "Wi-Fi 断开且无物理有线连接时，WAN Miniport/过滤驱动/虚拟网卡不得误判为有线连接");

        TopBarModuleRules.NetworkAdapterCandidate[] wifiOnlyAdapters =
        [
            new(IsUp: true, IsWireless: false, IsLoopbackOrTunnel: false, IsPpp: false, "本地连接* 6", "WAN Miniport (IP)", -1, false, false),
            new(IsUp: true, IsWireless: true, IsLoopbackOrTunnel: false, IsPpp: false, "WLAN", "Realtek WiFi 7", 1_200_000_000, true, true),
            new(IsUp: true, IsWireless: true, IsLoopbackOrTunnel: false, IsPpp: false, "WLAN-QoS Packet Scheduler-0000", "Realtek WiFi 7-QoS Packet Scheduler-0000", 1_200_000_000, false, false),
        ];
        Assert(TopBarModuleRules.SelectActiveNetworkAdapterIndex(wifiOnlyAdapters) == 1,
            "仅连接无线网络时应准确选中真实 WLAN 网卡");

        TopBarModuleRules.NetworkAdapterCandidate[] wiredAndWifiAdapters =
        [
            new(IsUp: true, IsWireless: true, IsLoopbackOrTunnel: false, IsPpp: false, "WLAN", "Realtek WiFi 7", 1_200_000_000, true, true),
            new(IsUp: true, IsWireless: false, IsLoopbackOrTunnel: false, IsPpp: false, "以太网", "Realtek PCIe GbE", 1_000_000_000, true, true),
        ];
        Assert(TopBarModuleRules.SelectActiveNetworkAdapterIndex(wiredAndWifiAdapters) == 1,
            "同时存在带网关的物理有线与无线连接时优先识别为有线连接");

        var routedHyperV = new TopBarModuleRules.NetworkAdapterCandidate(
            true, false, false, false, "vEthernet (External)", "Hyper-V Virtual Ethernet Adapter",
            1_000_000_000, true, true);
        TopBarModuleRules.NetworkAdapterCandidate[] externalSwitchAdapters =
        [
            new(true, false, false, false, "以太网", "Realtek PCIe GbE", 1_000_000_000, false, false),
            routedHyperV,
        ];
        Assert(TopBarModuleRules.SelectActiveNetworkAdapterIndex(externalSwitchAdapters) == 1,
            "Hyper-V 外部交换机承载宿主 IP 与默认网关时应保留联网状态");
        Assert(TopBarModuleRules.SelectActiveNetworkAdapterIndex([routedHyperV, wifiOnlyAdapters[1]]) == 1,
            "带网关的无线连接应优先于 Hyper-V 宿主网卡回退");
        Assert(TopBarModuleRules.SelectActiveNetworkAdapterIndex([routedHyperV, wiredAndWifiAdapters[1]]) == 1,
            "物理有线连接应优先于 Hyper-V 宿主网卡回退");
        Assert(!TopBarModuleRules.IsUsableNetworkAdapter(routedHyperV with { HasDefaultGateway = false })
            && !TopBarModuleRules.IsUsableNetworkAdapter(routedHyperV with { HasUsableUnicastIp = false })
            && !TopBarModuleRules.IsUsableNetworkAdapter(routedHyperV with { Speed = 0 })
            && !TopBarModuleRules.IsUsableNetworkAdapter(routedHyperV with { IsUp = false }),
            "Hyper-V 宿主网卡回退须有活动链路、有效 IP 与默认网关");
        Assert(!TopBarModuleRules.IsUsableNetworkAdapter(routedHyperV with
            { Description = "Hyper-V Virtual Ethernet Adapter-QoS Packet Scheduler-0000" })
            && !TopBarModuleRules.IsUsableNetworkAdapter(routedHyperV with
            { Description = "Hyper-V Virtual Ethernet Adapter-WFP Filter Driver" })
            && !TopBarModuleRules.IsUsableNetworkAdapter(routedHyperV with
            { Name = "VMnet8", Description = "VMware Virtual Ethernet Adapter" }),
            "即使带 IP 与网关，过滤驱动与其他虚拟网卡也不得进入 Hyper-V 宿主回退");

        TopBarModuleRules.NetworkAdapterCandidate[] pppoeDialupAdapters =
        [
            new(IsUp: true, IsWireless: false, IsLoopbackOrTunnel: false, IsPpp: true, "宽带连接", "WAN Miniport (PPPOE)", 1_000_000_000, true, true),
        ];
        Assert(TopBarModuleRules.SelectActiveNetworkAdapterIndex(pppoeDialupAdapters) == 0,
            "真实接通带网关与 IP 的 PPPoE 宽带拨号应识别为已连接");

        var wifiDefault = TopBarModuleRules.DescribeNetwork(true, true, "Office-5G", 82);
        Assert(wifiDefault is { Connected: true, IsWireless: true, Label: "WLAN", Ssid: "Office-5G", SignalQuality: 82 }
            && wifiDefault.Tooltip == "WLAN：Office-5G（信号 82%）",
            "默认状态顶栏应只显示 WLAN，悬停保留名称与信号强度");
        Assert(TopBarModuleRules.FormatNetworkLabel(wifiDefault, showWifiName: false) == "WLAN"
            && TopBarModuleRules.FormatNetworkLabel(wifiDefault, showWifiName: true) == "Office-5G"
            && TopBarModuleRules.FormatNetworkLabel(wifiDefault, showWifiName: true, iconOnly: true) == string.Empty
            && TopBarModuleRules.FormatNetworkLabel(wifiDefault, showWifiName: false, iconOnly: true) == string.Empty,
            "按开关切换顶栏是否显示 Wi-Fi 名称及仅图标模式");
        Assert(new TopBarState().ShowWifiName is null or false && new TopBarState().NetworkIconOnly is null or false,
            "新状态默认不显示 Wi-Fi 名称且不隐藏网络文字");

        var wifiShown = TopBarModuleRules.DescribeNetwork(true, true, "Office-5G", 82, showWifiName: true);
        Assert(wifiShown is { Connected: true, IsWireless: true, Label: "Office-5G", SignalQuality: 82 }
            && wifiShown.Tooltip == "WLAN：Office-5G（信号 82%）",
            "开启显示名称后顶栏应展示 Wi-Fi 名称与信号提示");
        var longWifi = TopBarModuleRules.DescribeNetwork(true, true, "VeryLongHomeNetworkName5G", 40, showWifiName: true);
        Assert(longWifi.Label.Length == TopBarModuleRules.MaxNetworkSsidDisplayLength
            && longWifi.Label.EndsWith("…", StringComparison.Ordinal)
            && longWifi.Tooltip.Contains("VeryLongHomeNetworkName5G", StringComparison.Ordinal),
            "超长 SSID 在顶栏截断、悬停保留全称");
        var fallbackWifi = TopBarModuleRules.DescribeNetwork(true, true, "  \0 ", null, showWifiName: true);
        Assert(fallbackWifi is { Label: "WLAN", Ssid: null, Tooltip: "WLAN" },
            "无可读 SSID 时应安静回退 WLAN");
        Assert(TopBarModuleRules.WifiSignalBars(10) == 1
            && TopBarModuleRules.WifiSignalBars(35) == 2
            && TopBarModuleRules.WifiSignalBars(60) == 3
            && TopBarModuleRules.WifiSignalBars(90) == 4
            && TopBarModuleRules.WifiSignalBars(null) == 4,
            "信号格数档位映射正确");
        var eth = TopBarModuleRules.DescribeNetwork(true, false, "Ignored", 100, showWifiName: true);
        Assert(eth is { Connected: true, IsWireless: false, Label: "以太网", Tooltip: "以太网" },
            "有线连接不显示 Wi-Fi SSID");

        // SSID 解码：合法 UTF-8 优先，非法 UTF-8（如 GBK 路由器广播）回退系统 ANSI 不出乱码。
        var utf8Ssid = Encoding.UTF8.GetBytes("客厅WiFi");
        var fallbackInvoked = false;
        var decodedUtf8 = TopBarModuleRules.DecodeSsidBytes(utf8Ssid, _ => { fallbackInvoked = true; return "wrong"; });
        Assert(decodedUtf8 == "客厅WiFi" && !fallbackInvoked, "合法 UTF-8 SSID 不应触发 ANSI 回退");

        // "客厅WiFi" 的 GBK (CP936) 字节序列：客=BF CD，厅=CC FC，WiFi=57 69 46 69。
        byte[] gbkSsid = [0xBF, 0xCD, 0xCC, 0xFC, 0x57, 0x69, 0x46, 0x69];
        var decodedGbk = TopBarModuleRules.DecodeSsidBytes(gbkSsid, DecodeCodePage936);
        Assert(decodedGbk == "客厅WiFi" && !decodedGbk.Contains('\uFFFD'),
            "GBK 非 UTF-8 SSID 回退 CP936 解码后不应出乱码");
        var decodedWithoutFallback = TopBarModuleRules.DecodeSsidBytes(gbkSsid, null);
        Assert(decodedWithoutFallback is null, "缺少 ANSI 回退时非法 UTF-8 应安全返回 null 而非乱码");
        Assert(network is { Connected: false, Label: "未连接" }, "无可用接口为未连接");

        Assert(TopBarModuleRules.ExtractLanguageId(0x08040804) == 0x0804, "取 HKL 低字语言 ID");
        Assert(TopBarModuleRules.ExtractLanguageId(0x04090409) == 0x0409, "英文布局语言 ID");

        // 微软拼音式 HKL（变体在高 16 位），转换模式的本地文字位决定中/英徽标。
        Assert(TopBarModuleRules.DescribeInputMethod(unchecked((nint)0xE0200804), 0x0409) == "中", "中文 IME 本地模式显示中");
        Assert(TopBarModuleRules.DescribeInputMethod(unchecked((nint)0xE0200804), 0x0) == "英", "中文 IME 英文模式显示英");
        Assert(TopBarModuleRules.DescribeInputMethod(unchecked((nint)0xE0200804), 0x0408) == "英", "全角英文仍非本地模式");
        Assert(TopBarModuleRules.DescribeInputMethod(unchecked((nint)0xE0080404), 0x0401) == "繁", "繁中 IME 本地模式显示繁");
        Assert(TopBarModuleRules.DescribeInputMethod(unchecked((nint)0xE0200804), null) == "ZH", "IME 未答问时回退语言码不猜模式");
        Assert(TopBarModuleRules.DescribeInputMethod(0x00000409, 0x0401) == "EN", "普通布局不受转换模式影响");
        Assert(TopBarModuleRules.DescribeInputMethod(unchecked((nint)0xE0010411), 0x0001) == "JA", "非中文 IME 显示语言码");
        Assert(TopBarModuleRules.DescribeInputMethod(0, null) == "键盘", "无布局回退占位文案");
        Assert(TopBarModuleRules.DescribeInputMethod(unchecked((nint)0xE0200804), 0x0409, capsLock: true) == "英"
            && TopBarModuleRules.DescribeInputMethod(unchecked((nint)0xE0200804), null, capsLock: true) == "英"
            && TopBarModuleRules.DescribeInputMethod(unchecked((nint)0xE0080404), 0x0401, capsLock: true) == "英",
            "中文 IME 开启大写锁定时显示英，不论转换模式");
        Assert(TopBarModuleRules.DescribeInputMethod(0x00000409, 0x0001, capsLock: true) == "EN"
            && TopBarModuleRules.DescribeInputMethod(unchecked((nint)0xE0010411), 0x0001, capsLock: true) == "JA",
            "大写锁定不影响普通布局和非中文 IME 的语言码");

        // 64 位进程下符号扩展的 IMM32 HKL（如 0xFFFFFFFFE0200804）应只取低 32 位查注册表。
        var signExtendedIme = unchecked((nint)0xFFFFFFFFE0200804L);
        Assert(TopBarModuleRules.FormatLayoutRegistryCandidates(signExtendedIme).SequenceEqual(["E0200804", "0000E020", "00000804"]),
            "符号扩展的 IMM32 HKL 应规范化为 8 位注册表键名");
        Assert(TopBarModuleRules.FormatLayoutRegistryCandidates(0).Count == 0, "空 HKL 不生成注册表候选");
        Assert(TopBarModuleRules.IsLegacyImeLayout(signExtendedIme), "0xE0xx 高字应识别为传统 IMM32 输入法");
        Assert(!TopBarModuleRules.IsLegacyImeLayout(0x08040804), "0x08040804 不是传统 IMM32 输入法");
        Assert(!TopBarModuleRules.IsLegacyImeLayout(0x04090409), "英语键盘不是传统 IMM32 输入法");
        Assert(!TopBarModuleRules.IsLegacyImeLayout(unchecked((nint)0xFFFFFFFFF0010409L)), "0xF0xx 替代键盘布局不是传统 IMM32 输入法");
        Assert(TopBarModuleRules.ResolveInputMethodDisplayName("微信输入法", 0x08040804, "中文(简体) - 美式键盘") == "微信输入法",
            "TSF 输入法优先展示处理器名称");
        Assert(TopBarModuleRules.ResolveInputMethodDisplayName(null, signExtendedIme, "搜狗拼音输入法") == "搜狗拼音输入法",
            "无 TSF 名称时传统 IMM32 输入法回退注册表布局名");
        Assert(TopBarModuleRules.ResolveInputMethodDisplayName(null, 0x04090409, "美式键盘") is null,
            "普通键盘布局折叠名称仅留徽标与悬停提示");
        Assert(TopBarModuleRules.ResolveInputMethodDisplayName("微软拼音", 0x04090409, "美式键盘", 0x0804) is null,
            "跨语言前台窗口切到英文键盘时不应错配本线程残留的中文 TSF 输入法名");
        Assert(TopBarModuleRules.ResolveInputMethodDisplayName("微软拼音", 0x08040804, "中文(简体) - 美式键盘", 0x0804) == "微软拼音",
            "同语言 TSF 输入法应继续展示处理器名称");
        Assert(TopBarModuleRules.FormatInputMethodLanguageTag(0x0804) == "中"
            && TopBarModuleRules.FormatInputMethodLanguageTag(0x0404) == "繁"
            && TopBarModuleRules.FormatInputMethodLanguageTag(0x0409) == "EN",
            "输入法列表短标应区分简繁与外语");
        var msPinyin = new TopBarInputMethodOption(
            TopBarModuleRules.BuildInputMethodKey(true, 0x0804, Guid.Parse("81D4E9C9-1D3B-41BC-9E6C-4B40BF79E35E"), Guid.Parse("FA550B04-5AD7-411F-A5AC-CA038EC515D7"), 0x08040804),
            "微软拼音", "中", 0x0804, true, false, 0x08040804,
            Guid.Parse("81D4E9C9-1D3B-41BC-9E6C-4B40BF79E35E"), Guid.Parse("FA550B04-5AD7-411F-A5AC-CA038EC515D7"));
        var wechatIme = new TopBarInputMethodOption(
            TopBarModuleRules.BuildInputMethodKey(true, 0x0804, Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"), 0x08040804),
            " 微信输入法 ", "中", 0x0804, true, true, 0x08040804,
            Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var normalizedOptions = TopBarModuleRules.NormalizeInputMethodOptions([
            msPinyin,
            msPinyin with { IsActive = true },
            wechatIme,
            new TopBarInputMethodOption("bad", "   ", "EN", 0x0409, false, false, 0x04090409, Guid.Empty, Guid.Empty)
        ]);
        Assert(normalizedOptions.Count == 2
            && normalizedOptions[0].IsActive
            && normalizedOptions[1].DisplayName == "微信输入法"
            && msPinyin.Key != wechatIme.Key,
            "同 HKL 的不同中文 TSF 输入法应拥有独立标识、去重保留激活态并剔除空白项");

        Assert(TopBarModuleRules.VolumePercentFromScalar(0.42f) == 42, "音量换算百分比");
        Assert(TopBarModuleRules.VolumePercentFromScalar(1.3f) == 100, "音量钳制上限");
        Assert(TopBarModuleRules.VolumePercentFromScalar(-0.5f) == 0, "音量钳制下限");
        Assert(TopBarModuleRules.VolumePercentFromScalar(float.NaN) == 0, "非数值按 0");
    }

    private static void TestCapsuleSummary()
    {
        var now = new DateTime(2026, 11, 20, 10, 0, 0);
        var next = new TodoItemState { Text = "下一条", DeadlineDate = now.Date, DeadlineTime = new TimeOnly(11, 0) };
        var items = new TodoItemState[]
        {
            new() { Text = "已过期", DeadlineDate = now.Date, DeadlineTime = new TimeOnly(9, 0) },
            new() { Text = "明天", DeadlineDate = now.Date.AddDays(1), DeadlineTime = new TimeOnly(10, 30) },
            new() { Text = "已完成", IsCompleted = true, DeadlineDate = now.Date, DeadlineTime = new TimeOnly(10, 30) },
            new() { Text = "仅日期", DeadlineDate = now.Date },
            new() { Text = "行程", Kind = TodoItemKind.Event, DeadlineDate = now.Date, DeadlineTime = new TimeOnly(10, 30) },
            new() { Text = "稍后", DeadlineDate = now.Date, DeadlineTime = new TimeOnly(12, 0) },
            next
        };
        Assert(ReferenceEquals(TopBarModuleRules.NextTimedTodoToday(items, now), next), "胶囊选今日最近未完成定时待办");
        Assert(TopBarModuleRules.NextTimedTodoToday(items, now.AddHours(3)) is null, "无未来定时待办时不显示过期条目");
        Assert(JsonSerializer.Deserialize<TopBarState>("{}")!.DisplayMode == TopBarDisplayMode.FullWidth,
            "旧状态缺少布局字段时保持整条");
    }

    private static void TestRevealZoneAndTopEdge()
    {
        var monitor = new PixelRect(0, 0, 1920, 1080);

        Assert(TopBarRevealRules.IsInRevealZone(960, 0, monitor, 2), "贴顶命中唤出区");
        Assert(TopBarRevealRules.IsInRevealZone(960, 1, monitor, 2), "唤出区内");
        Assert(!TopBarRevealRules.IsInRevealZone(960, 2, monitor, 2), "唤出区外");
        Assert(!TopBarRevealRules.IsInRevealZone(1920, 0, monitor, 2), "横向越界不命中");
        Assert(TopBarRevealRules.IsInRevealZone(0, 0, monitor, 1), "最小深度仍为 1 像素条");
        // 副屏按各自边界判定：屏内命中，右边界外（主屏）不命中。
        // 现实中的副屏有真实宽度，右边界外（主屏）不命中。
        var secondaryReal = new PixelRect(-1920, 0, 1920, 1080);
        Assert(
            TopBarRevealRules.IsInRevealZone(-5, 1, secondaryReal, 2)
            && !TopBarRevealRules.IsInRevealZone(1920, 1, secondaryReal, 2),
            "副屏右边界外不命中");

        Assert(TopBarReserveRules.IsTopEdgeFree(monitor, new PixelRect(0, 0, 1920, 1040)), "工作区贴顶可预留");
        Assert(
            !TopBarReserveRules.IsTopEdgeFree(monitor, new PixelRect(0, 48, 1920, 1032)),
            "工作区下移（顶部任务栏）不可预留");

        // The bar's own reservation pushes the work area down; re-evaluating while
        // registered must not read that as a foreign taskbar and let go.
        var ownGap = new PixelRect(0, 32, 1920, 1000);
        Assert(
            TopBarReserveRules.ShouldReserve(true, true, monitor, ownGap),
            "已预留时重评估应保持预留（自身预留不是外来占用）");
        Assert(
            !TopBarReserveRules.ShouldReserve(false, true, monitor, ownGap),
            "切到智能隐藏仍应释放");
        Assert(
            !TopBarReserveRules.ShouldReserve(true, false, monitor, new PixelRect(0, 48, 1920, 1032)),
            "未注册且顶边被任务栏占用时不预留");
        Assert(
            TopBarReserveRules.ShouldReserve(true, false, monitor, new PixelRect(0, 0, 1920, 1040)),
            "未注册且顶边空闲时预留");

        // DockGeometry 的顶边条已是满宽，顶栏直接复用。
        var strip = DockGeometry.Calculate(monitor, DockEdge.Top, 40);
        Assert(strip is { Left: 0, Top: 0, Right: 1920, Bottom: 40 }, "顶边条满宽贴顶");

        // 智能隐藏右上角避让区：按实际重叠窗口右边缘计算，兼容右侧 Dock、半屏窗口与多 DPI。
        var fullBar = new PixelRect(0, 0, 1920, 32);
        var maximizedBrowser = new PixelRect(0, 0, 1920, 1040);
        var excluded100 = TopBarRevealRules.ComputeCaptionButtonExclusion(maximizedBrowser, fullBar, 160);
        Assert(excluded100 == (1760, 1920), "100% 缩放满屏最大化窗口排除最右 160 像素");
        Assert(!TopBarRevealRules.IsInRevealZone(1910, 0, fullBar, 2, excluded100), "右上角关闭按钮处不触发顶栏唤出");
        Assert(TopBarRevealRules.IsPointerOverBar(1910, 12, isVisible: true, fullBar),
            "顶栏已唤出时最右侧的模块应保持可点击");
        Assert(TopBarRevealRules.IsPointerOverBar(960, 12, isVisible: true, fullBar),
            "指针在顶栏中间正常区域时应保持顶栏显示");
        Assert(!TopBarRevealRules.IsPointerOverBar(960, 12, isVisible: false, fullBar),
            "顶栏已隐藏时 IsPointerOverBar 应返回 false");
        Assert(!TopBarRevealRules.IsInRevealZone(1760, 1, fullBar, 2, excluded100), "避让区左边界不触发唤出");
        Assert(TopBarRevealRules.IsInRevealZone(1759, 0, fullBar, 2, excluded100), "避让区左侧仍正常触顶唤出");
        Assert(TopBarRevealRules.IsInRevealZone(960, 0, fullBar, 2, excluded100), "屏幕顶边中部正常触顶唤出");

        var rightDockBrowser = new PixelRect(0, 0, 1820, 1080);
        var excludedWithRightDock = TopBarRevealRules.ComputeCaptionButtonExclusion(rightDockBrowser, fullBar, 240);
        Assert(excludedWithRightDock == (1580, 1820), "右侧 Dock 推窄最大化窗口时按窗口右缘而非屏幕右缘排除（150% DPI）");
        Assert(!TopBarRevealRules.IsInRevealZone(1800, 0, fullBar, 2, excludedWithRightDock), "右侧 Dock 场景下窗口关闭按钮不误唤出");
        Assert(TopBarRevealRules.IsInRevealZone(1850, 0, fullBar, 2, excludedWithRightDock), "窗口右侧空白区仍可唤出");

        var leftSnapped = new PixelRect(0, 0, 960, 1040);
        var excludedSnapped = TopBarRevealRules.ComputeCaptionButtonExclusion(leftSnapped, fullBar, 320);
        Assert(excludedSnapped == (640, 960), "左半屏贴顶窗口在 200% DPI 下按窗口右缘排除 320 像素");
        Assert(!TopBarRevealRules.IsInRevealZone(950, 0, fullBar, 2, excludedSnapped), "左半屏贴顶窗口关闭按钮不误唤出");

        var narrowWindow = new PixelRect(400, 0, 500, 400);
        Assert(TopBarRevealRules.ComputeCaptionButtonExclusion(narrowWindow, fullBar, 160) == (400, 500),
            "窄于排除宽度的窗口应钳制在窗口自身范围内");
        Assert(TopBarRevealRules.ComputeCaptionButtonExclusion(new PixelRect(0, 40, 1920, 1040), fullBar, 160) is null,
            "未与顶栏重叠的窗口不产生排除区");

        // 最大化窗口下先短暂停留。按住左键经过顶边时从松手后重新计时。
        long? revealSince = null;
        Assert(!TopBarRevealRules.ShouldTriggerRevealAfterDwell(
                inRevealZone: true,
                overlapIsMaximizedOrCovering: true,
                isCurrentlyShown: false,
                enteredRevealZoneSinceTickMs: ref revealSince,
                leftButtonDown: false,
                nowTickMs: 1000),
            "最大化窗口下首次进入顶边不应立即唤出顶栏");
        Assert(!TopBarRevealRules.ShouldTriggerRevealAfterDwell(
                true, true, false, ref revealSince, leftButtonDown: true, nowTickMs: 1400)
                && revealSince is null,
            "按住左键拖标签经过顶边时即使超过延迟也不唤出，并清除之前的停留计时");
        Assert(!TopBarRevealRules.ShouldTriggerRevealAfterDwell(
                true, true, false, ref revealSince, leftButtonDown: false, nowTickMs: 1500)
                && revealSince == 1500,
            "松开左键后从头计算顶边停留时间");
        Assert(TopBarRevealRules.ShouldTriggerRevealAfterDwell(
                inRevealZone: true,
                overlapIsMaximizedOrCovering: true,
                isCurrentlyShown: false,
                enteredRevealZoneSinceTickMs: ref revealSince,
                leftButtonDown: false,
                nowTickMs: 1500 + TopBarRevealRules.MaximizedOverlapRevealDelayMs),
            "松手后停留达到阈值应正常唤出顶栏");
        Assert(!TopBarRevealRules.ShouldTriggerRevealAfterDwell(
                false, true, false, ref revealSince, leftButtonDown: false, nowTickMs: 2000)
                && revealSince is null,
            "移出顶边应清除停留计时");
        Assert(!TopBarRevealRules.ShouldTriggerRevealAfterDwell(
                true, false, false, ref revealSince, leftButtonDown: true, nowTickMs: 2200),
            "拖动导致原窗口暂时不覆盖顶边时仍不从热区唤出顶栏");
        Assert(TopBarRevealRules.ShouldTriggerRevealAfterDwell(
                inRevealZone: true,
                overlapIsMaximizedOrCovering: false,
                isCurrentlyShown: false,
                enteredRevealZoneSinceTickMs: ref revealSince,
                leftButtonDown: false,
                nowTickMs: 2300),
            "桌面无重叠窗口时应即时响应唤出");
        Assert(TopBarRevealRules.ShouldTriggerRevealAfterDwell(
                inRevealZone: true,
                overlapIsMaximizedOrCovering: true,
                isCurrentlyShown: true,
                enteredRevealZoneSinceTickMs: ref revealSince,
                leftButtonDown: false,
                nowTickMs: 2300),
            "顶栏已显示时应持续保持显示");

        // 预留模式工作区实效校验与异常贴顶窗口检测。
        var reservedStrip = new PixelRect(0, 0, 1920, 31);
        Assert(TopBarReserveRules.IsStripAnchoredAtTop(reservedStrip, monitor),
            "紧贴显示器顶边的预留条应通过贴顶校验");
        Assert(!TopBarReserveRules.IsStripAnchoredAtTop(new PixelRect(0, 32, 1920, 63), monitor),
            "被僵尸或外部顶边 AppBar 下推的预留条不得接受为贴顶预留");
        Assert(TopBarReserveRules.IsStripAnchoredAtTop(new PixelRect(-1920, -1080, 0, -1049), new PixelRect(-1920, -1080, 0, 0)),
            "负坐标副屏贴顶预留条应通过贴顶校验");
        var unreservedHost = TopBarReserveRules.ResolveUnreservedHostArea(monitor, monitor);
        Assert(unreservedHost == monitor && DockGeometry.Calculate(unreservedHost, DockEdge.Top, 31).Top == 0,
            "无原生顶部任务栏时未预留顶栏应贴紧显示器顶边而非跟随残留工作区下移");
        var topTaskbarSafe = new PixelRect(0, 48, 1920, 1080);
        Assert(TopBarReserveRules.ResolveUnreservedHostArea(monitor, topTaskbarSafe).Top == 48,
            "存在已确认原生顶部任务栏时未预留顶栏仍应避让其下方");
        Assert(TopBarReserveRules.IsWorkAreaReserved(new PixelRect(0, 31, 1920, 1040), reservedStrip),
            "工作区顶边下移到预留条下沿应判已生效");
        Assert(TopBarReserveRules.IsWorkAreaReserved(new PixelRect(0, 60, 1920, 1040), reservedStrip),
            "下方叠放其他 AppBar 使工作区更低仍应判已生效");
        Assert(!TopBarReserveRules.IsWorkAreaReserved(new PixelRect(0, 0, 1920, 1040), reservedStrip),
            "工作区顶边仍在 0 时不应把预留判为成功");

        var negStrip = new PixelRect(-1920, -1080, 0, -1049);
        Assert(TopBarReserveRules.IsWorkAreaReserved(new PixelRect(-1920, -1049, 0, -40), negStrip),
            "负坐标副屏工作区顶边下移应判已生效");
        Assert(!TopBarReserveRules.IsWorkAreaReserved(new PixelRect(-1920, -1080, 0, -40), negStrip),
            "负坐标副屏工作区未下移应判失败");

        var bottomSafe = new PixelRect(-1920, -1080, 0, -48);
        var bottomHost = TopBarReserveRules.ResolveBottomHostArea(bottomSafe, -120);
        var bottomStrip = DockGeometry.Calculate(bottomHost, DockEdge.Bottom, 32);
        Assert(bottomHost.Bottom == -120 && bottomStrip == new PixelRect(-1920, -152, 0, -120),
            "智能隐藏底栏应在原生任务栏及同屏 Dock 上方，包括负坐标副屏");
        Assert(TopBarReserveRules.ResolveBottomHostArea(bottomSafe, null) == bottomSafe,
            "无底边 Dock 时将底栏贴至原生任务栏内侧边界");
        Assert(TopBarRevealRules.IsInRevealZone(-100, -121, bottomStrip, 2, null, DockEdge.Bottom)
            && !TopBarRevealRules.IsInRevealZone(-100, -120, bottomStrip, 2, null, DockEdge.Bottom)
            && !TopBarRevealRules.IsInRevealZone(-100, -152, bottomStrip, 2, null, DockEdge.Bottom),
            "底栏只从自己的下沿唤出，不抢相邻 Dock 的区域");
        Assert(TopBarReserveRules.IsWorkAreaReserved(bottomHost with { Bottom = -152 }, bottomStrip, DockEdge.Bottom)
            && !TopBarReserveRules.IsWorkAreaReserved(bottomHost, bottomStrip, DockEdge.Bottom),
            "只有工作区实际提升到底栏内沿才算预留成功");
        Assert(!TopBarReserveRules.IsWindowCoveringReservedBar(bottomHost with { Bottom = -151 }, bottomStrip, DockEdge.Bottom)
            && TopBarReserveRules.IsWindowCoveringReservedBar(bottomHost, bottomStrip, DockEdge.Bottom),
            "允许底栏缝隙贴合，但要让出明显侵入底栏的应用窗口");

        Assert(!TopBarReserveRules.IsWindowCoveringReservedBar(new PixelRect(0, 31, 1920, 1040), reservedStrip),
            "正常位于预留条下方的最大化窗口不算侵入顶栏");
        Assert(!TopBarReserveRules.IsWindowCoveringReservedBar(new PixelRect(0, 30, 1920, 1040), reservedStrip),
            "底部 1 像素无缝贴合不应误判为侵入顶栏");
        Assert(TopBarReserveRules.IsWindowCoveringReservedBar(new PixelRect(120, 20, 1400, 900), reservedStrip),
            "顶边侵入预留顶栏下半段超过衔接缝容差的窗口应判侵入，避免顶栏压住标签栏");
        Assert(TopBarReserveRules.IsWindowCoveringReservedBar(new PixelRect(0, 0, 1920, 1040), reservedStrip),
            "顶边仍贴在 y=0 的最大化浏览器应判侵入预留顶栏");
        Assert(!TopBarReserveRules.IsWindowCoveringReservedBar(new PixelRect(1920, 0, 3840, 1040), reservedStrip),
            "另一块显示器上的贴顶窗口不应触发当前屏顶栏退避");
        Assert(TopBarReserveRules.IsWindowCoveringReservedBar(new PixelRect(-1920, -1080, 0, -40), negStrip),
            "负坐标副屏上顶边侵入的窗口应判侵入");
        Assert(!TopBarReserveRules.IsWindowCoveringReservedBar(new PixelRect(-1920, -1049, 0, -40), negStrip),
            "负坐标副屏上位于预留条下方的窗口不判侵入");

        // 新开普通非最大化窗口若顶边钻进预留顶栏，应一次性下移到工作区顶边，且不影响全屏/最大化/弹窗/另一屏。
        var workArea = new PixelRect(0, 32, 1920, 1000);
        var nudged = TopBarReserveRules.ComputeNudgedWindowRect(
            visibleBounds: new PixelRect(100, 0, 1300, 800),
            windowRect: new PixelRect(93, 0, 1307, 807),
            barBounds: fullBar,
            workArea: workArea,
            isOnBarMonitor: true,
            isMaximized: false,
            isFullScreen: false,
            isTopmost: false,
            isToolOrPopup: false,
            hasOwner: false,
            hasCaption: true);
        Assert(nudged == new PixelRect(93, 32, 1307, 839),
            "新开普通窗口在 y=0 时应保持尺寸下移到工作区顶边，并保留 DWM 阴影边偏移");

        var tallNudged = TopBarReserveRules.ComputeNudgedWindowRect(
            visibleBounds: new PixelRect(100, 0, 1300, 995),
            windowRect: new PixelRect(93, 0, 1307, 1002),
            barBounds: fullBar,
            workArea: workArea,
            isOnBarMonitor: true,
            isMaximized: false,
            isFullScreen: false,
            isTopmost: false,
            isToolOrPopup: false,
            hasOwner: false,
            hasCaption: true);
        Assert(tallNudged == new PixelRect(93, 32, 1307, 1007),
            "下移后底边超出工作区时应按工作区底边收紧高度");

        var portraitBar = new PixelRect(-1440, 0, 0, 29);
        var portraitWork = new PixelRect(-1440, 29, 0, 2560);
        foreach (var left in new[] { -1, -8 })
        {
            var mainWindow = new PixelRect(left, 0, 2560, 1440);
            Assert(TopBarReserveRules.ComputeNudgedWindowRect(
                    mainWindow, mainWindow, portraitBar, portraitWork,
                    isOnBarMonitor: false, isMaximized: false, isFullScreen: false,
                    isTopmost: false, isToolOrPopup: false, hasOwner: false, hasCaption: true) is null,
                "主屏窗口边框跨入左侧副屏时，即使尚未进入最大化状态也不得下移");
        }
        var sideWindow = new PixelRect(-1440, 0, -100, 980);
        Assert(TopBarReserveRules.ComputeNudgedWindowRect(
                sideWindow, sideWindow, portraitBar, portraitWork,
                isOnBarMonitor: true, isMaximized: false, isFullScreen: false,
                isTopmost: false, isToolOrPopup: false, hasOwner: false, hasCaption: true) == new PixelRect(-1440, 29, -100, 1009),
            "同在左侧副屏的新开普通窗口应正常避让 29 像素");

        Assert(TopBarReserveRules.ComputeNudgedWindowRect(
                new PixelRect(100, 32, 1300, 800), new PixelRect(93, 32, 1307, 807),
                fullBar, workArea, isOnBarMonitor: true, false, false, false, false, false, true) is null,
            "已在顶栏下方的新窗口无需移动");
        Assert(TopBarReserveRules.ComputeNudgedWindowRect(
                new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1080),
                fullBar, workArea, isOnBarMonitor: true, false, true, false, false, false, true) is null,
            "全屏窗口不得移动");
        Assert(TopBarReserveRules.ComputeNudgedWindowRect(
                new PixelRect(0, 0, 1920, 1000), new PixelRect(0, 0, 1920, 1000),
                fullBar, workArea, isOnBarMonitor: true, true, false, false, false, false, true) is null,
            "最大化窗口不得移动");
        Assert(TopBarReserveRules.ComputeNudgedWindowRect(
                new PixelRect(100, 0, 600, 400), new PixelRect(100, 0, 600, 400),
                fullBar, workArea, isOnBarMonitor: true, false, false, true, false, false, true) is null,
            "置顶窗口不得移动");
        Assert(TopBarReserveRules.ComputeNudgedWindowRect(
                new PixelRect(100, 0, 600, 400), new PixelRect(100, 0, 600, 400),
                fullBar, workArea, isOnBarMonitor: true, false, false, false, true, false, false) is null,
            "无标题栏弹窗或工具窗口不得移动");
        Assert(TopBarReserveRules.ComputeNudgedWindowRect(
                new PixelRect(100, 0, 600, 400), new PixelRect(100, 0, 600, 400),
                fullBar, workArea, isOnBarMonitor: true, false, false, false, false, true, true) is null,
            "带宿主窗口的子对话框不得移动");
    }

    private static void TestThemeTopBarFields()
    {
        var state = new AppState();
        state.TopBar.IsEnabled = true;
        state.TopBar.VisibilityMode = TopBarVisibilityMode.SmartHide;
        TopBarRules.SetModule(state.TopBar.Modules, TopBarModuleKind.InputMethod, false);
        TopBarRules.SetModule(state.TopBar.Modules, TopBarModuleKind.TrayOverflow, false);
        TopBarRules.SetModule(state.TopBar.Modules, TopBarModuleKind.PeripheralBattery, true);
        TopBarRules.SetModule(state.TopBar.Modules, TopBarModuleKind.Power, true);
        state.TopBar.FollowCardLook = false;
        state.TopBar.SurfaceColor = "#112233";
        state.TopBar.SurfaceOpacity = 0.5d;
        state.TopBar.InkMode = TopBarInkMode.Dark;
        state.TopBar.ShowWifiName = true;
        state.TopBar.NetworkIconOnly = true;
        state.TopBar.HideWhenDesktopIconsVisible = true;
        state.Dock.PinnedApps.Clear();

        var area = new ThemeArea(0, 0, 1920, 1040);
        var package = ThemeRules.Export(state, "顶栏主题", area, new Version(0, 2, 13));
        Assert(package.Bindings.TopBarEnabled, "导出顶栏开关");
        Assert(package.Bindings.TopBarVisibility == TopBarVisibilityMode.SmartHide, "导出显示方式");
        Assert(!package.Bindings.TopBarModules!.InputMethod, "导出模块开关");
        Assert(!package.Bindings.TopBarModules.TrayOverflow, "导出托盘入口开关");
        Assert(package.Bindings.TopBarModules.PeripheralBattery, "导出外设电量模块开关");
        Assert(package.Bindings.TopBarModules.Power, "导出电源模块开关");
        Assert(!package.Bindings.TopBarFollowCardLook, "导出自定义外观");
        Assert(package.Bindings.TopBarSurfaceColor == "#112233", "导出自定义颜色");
        Assert(package.Bindings.TopBarInkMode == TopBarInkMode.Dark, "导出顶栏字色");

        // 主题不含显示器标识与本机隐私开关 ShowWifiName 等个人设置。
        var json = JsonSerializer.Serialize(package);
        Assert(!json.Contains("DISPLAY"), "主题不携带显示器标识");
        Assert(!json.Contains(state.TopBar.MonitorDeviceName ?? "null-marker"), "无显示器名");
        Assert(!json.Contains("ShowWifiName", StringComparison.OrdinalIgnoreCase), "主题不携带 ShowWifiName 本机设置");
        Assert(!json.Contains("NetworkIconOnly", StringComparison.OrdinalIgnoreCase), "主题不携带 NetworkIconOnly 本机设置");
        Assert(!json.Contains(nameof(TopBarState.HideWhenDesktopIconsVisible), StringComparison.Ordinal),
            "主题不携带显示桌面图标时隐藏顶栏本机设置");

        var target = new TopBarState();
        target.MonitorDeviceName = "\\\\.\\DISPLAY7";
        target.ShowWifiName = false;
        target.NetworkIconOnly = false;
        target.HideWhenDesktopIconsVisible = false;
        ThemeRules.ApplyTopBar(package, target);
        Assert(target.IsEnabled, "导入顶栏开关");
        Assert(target.InkMode == TopBarInkMode.Dark, "导入固定深色");
        Assert(target.VisibilityMode == TopBarVisibilityMode.SmartHide, "导入显示方式");
        Assert(!TopBarRules.IsModuleOn(target.Modules, TopBarModuleKind.InputMethod), "导入模块开关");
        Assert(!target.Modules.TrayOverflow, "导入保留托盘入口开关");
        Assert(target.Modules.PeripheralBattery, "导入外设电量模块开关");
        Assert(target.Modules.Power, "导入电源模块开关");
        Assert(target.MonitorDeviceName == "\\\\.\\DISPLAY7", "导入不动显示器");
        Assert(target.ShowWifiName == false, "导入不动本机 ShowWifiName 设置");
        Assert(target.NetworkIconOnly == false, "导入不动本机 NetworkIconOnly 设置");
        Assert(!target.HideWhenDesktopIconsVisible, "导入主题保留本机显示桌面图标隐藏设置");

        // 旧主题（无顶栏字段）导入：关闭顶栏、保留本机模块开关。
        var legacy = JsonSerializer.SerializeToNode(package)!;
        legacy["Bindings"] = JsonSerializer.SerializeToNode(new ThemeBindings());
        var legacyPackage = legacy.Deserialize<ThemePackage>()!;
        var kept = new TopBarState { InkMode = TopBarInkMode.White };
        TopBarRules.SetModule(kept.Modules, TopBarModuleKind.Battery, false);
        ThemeRules.ApplyTopBar(legacyPackage, kept);
        Assert(!kept.IsEnabled, "旧主题导入后顶栏关闭");
        Assert(kept.InkMode == TopBarInkMode.White, "缺少字色的主题保留当前选择");
        Assert(!TopBarRules.IsModuleOn(kept.Modules, TopBarModuleKind.Battery), "旧主题保留本机模块开关");

        // 越界值经 Normalize 钳制。
        package.Bindings.TopBarSurfaceOpacity = 7d;
        package.Bindings.TopBarInkMode = (TopBarInkMode)99;
        package.Bindings.TopBarVisibility = (TopBarVisibilityMode)50;
        ThemeRules.Normalize(package);
        Assert(Math.Abs(package.Bindings.TopBarSurfaceOpacity - 1d) < 0.001d, "主题顶栏不透明度钳制");
        Assert(package.Bindings.TopBarInkMode is null, "主题中的无效字色应忽略");
        Assert(
            package.Bindings.TopBarVisibility == TopBarVisibilityMode.ReserveTopEdge,
            "主题顶栏显示方式回退");
    }

    private static void TestModuleOrderAndMigration()
    {
        var state = new TopBarState();
        Assert(TopBarRules.IsDefaultOrder(state), "新建顶栏默认顺序");
        var (defaultLeft, defaultRight) = TopBarRules.ResolveOrder(state);
        Assert(defaultLeft.SequenceEqual(TopBarRules.DefaultLeftOrder), "默认左侧顺序");
        Assert(defaultRight.SequenceEqual(TopBarRules.DefaultRightOrder), "默认右侧顺序");

        // 左/右移与跨侧移动
        Assert(!TopBarRules.MoveModule(state, TopBarModuleKind.AppMenu, -1), "首位不能再左移");
        Assert(TopBarRules.MoveModule(state, TopBarModuleKind.Weather, -1), "天气应能左移到首位");
        var (afterLeftMove, _) = TopBarRules.ResolveOrder(state);
        Assert(afterLeftMove[0] == TopBarModuleKind.Weather && afterLeftMove[1] == TopBarModuleKind.TodoSummary,
            "左移后顺序应更新");

        Assert(TopBarRules.MoveModuleToSide(state, TopBarModuleKind.Clock, TopBarModuleSide.Left),
            "时钟应能移到左侧");
        var (withClockLeft, withoutClockRight) = TopBarRules.ResolveOrder(state);
        Assert(withClockLeft.Contains(TopBarModuleKind.Clock) && !withoutClockRight.Contains(TopBarModuleKind.Clock),
            "跨侧移动不应重复出现");
        Assert(!TopBarRules.MoveModuleToSide(state, TopBarModuleKind.Clock, TopBarModuleSide.Left),
            "已在目标侧时返回 false");
        Assert(!TopBarRules.MoveModule(state, TopBarModuleKind.Search, 1), "搜索入口固定居中，不参与排序");

        // 跳过不可用模块（模拟 Win10 隐藏 TrayOverflow）
        var win10State = new TopBarState();
        Assert(TopBarRules.MoveModule(
                win10State,
                TopBarModuleKind.Volume,
                1,
                kind => kind != TopBarModuleKind.TrayOverflow),
            "跳过不可用模块右移应成功");
        var (_, win10Right) = TopBarRules.ResolveOrder(win10State);
        var win10RightList = win10Right.ToList();
        Assert(win10RightList.IndexOf(TopBarModuleKind.Volume) > win10RightList.IndexOf(TopBarModuleKind.InputMethod),
            "右移应越过不可见的 TrayOverflow 排到输入法之后");

        // 异常数据规范化：去重、忽略 Search 与非法枚举、补齐缺失项
        var messy = new TopBarState
        {
            LeftOrder = [TopBarModuleKind.Clock, TopBarModuleKind.Search, (TopBarModuleKind)999, TopBarModuleKind.Clock],
            RightOrder = [TopBarModuleKind.Clock, TopBarModuleKind.Weather]
        };
        TopBarRules.Normalize(messy);
        var (cleanLeft, cleanRight) = TopBarRules.ResolveOrder(messy);
        Assert(cleanLeft[0] == TopBarModuleKind.Clock && !cleanLeft.Contains(TopBarModuleKind.Search),
            "规范化应保留有效项并剔除 Search 和非法枚举");
        Assert(!cleanRight.Contains(TopBarModuleKind.Clock) && cleanRight[0] == TopBarModuleKind.Weather,
            "重复模块以左侧优先");
        Assert(cleanLeft.Count + cleanRight.Count == TopBarRules.DefaultLeftOrder.Count + TopBarRules.DefaultRightOrder.Count,
            "缺失的可排序模块应自动补齐");

        // 老用户已保存自定义顺序不含新增的 Power 模块时，应保留原有相对顺序并将 Power 补齐到右侧末尾
        var legacyOrderState = new TopBarState
        {
            LeftOrder = [TopBarModuleKind.Weather, TopBarModuleKind.TodoSummary, TopBarModuleKind.Performance],
            RightOrder =
            [
                TopBarModuleKind.Clock,
                TopBarModuleKind.Battery,
                TopBarModuleKind.PeripheralBattery,
                TopBarModuleKind.Network,
                TopBarModuleKind.Volume,
                TopBarModuleKind.TrayOverflow,
                TopBarModuleKind.InputMethod,
                TopBarModuleKind.Attention
            ]
        };
        TopBarRules.Normalize(legacyOrderState);
        var (migratedLeft, migratedRight) = TopBarRules.ResolveOrder(legacyOrderState);
        Assert(migratedLeft.SequenceEqual([TopBarModuleKind.Weather, TopBarModuleKind.TodoSummary, TopBarModuleKind.Performance]),
            "旧自定义左侧顺序应原样保留");
        Assert(migratedRight.Take(8).SequenceEqual(
            [
                TopBarModuleKind.Clock,
                TopBarModuleKind.Battery,
                TopBarModuleKind.PeripheralBattery,
                TopBarModuleKind.Network,
                TopBarModuleKind.Volume,
                TopBarModuleKind.TrayOverflow,
                TopBarModuleKind.InputMethod,
                TopBarModuleKind.Attention
            ]) && migratedRight[^1] == TopBarModuleKind.Power,
            "旧自定义右侧顺序应原样保留，并将新增的电源模块追加到右侧末尾");

        // 允许清空一侧（非 null 空列表）
        var allRight = new TopBarState();
        foreach (var kind in TopBarRules.DefaultLeftOrder)
        {
            Assert(TopBarRules.MoveModuleToSide(allRight, kind, TopBarModuleSide.Right), $"应允许将 {kind} 移到右侧");
        }
        var (emptyLeft, fullRight) = TopBarRules.ResolveOrder(allRight);
        Assert(emptyLeft.Count == 0 && fullRight.Count == defaultLeft.Count + defaultRight.Count,
            "应允许左侧全部移到右侧");

        // 恢复默认顺序
        Assert(TopBarRules.ResetOrder(state), "自定义顺序应可恢复默认");
        Assert(TopBarRules.IsDefaultOrder(state) && state.LeftOrder is null && state.RightOrder is null,
            "恢复默认后回到空引用默认态");
        Assert(!TopBarRules.ResetOrder(state), "已是默认时再次恢复返回 false");

        // Schema v58 -> v59 迁移与持久化往返
        var folder = Path.Combine(Path.GetTempPath(), $"BingLanTopBarOrderTest-{Guid.NewGuid():N}");
        try
        {
            var store = new LocalStateStore(folder);
            var appState = new AppState { SchemaVersion = 58 };
            appState.TopBar.IsEnabled = true;
            TopBarRules.MoveModuleToSide(appState.TopBar, TopBarModuleKind.Clock, TopBarModuleSide.Left);
            TopBarRules.MoveModule(appState.TopBar, TopBarModuleKind.Weather, -1);
            store.Save(appState);

            var stateFile = Path.Combine(folder, "widgets.json");
            var raw = File.ReadAllText(stateFile);
            File.WriteAllText(stateFile, raw.Replace(
                $"\"SchemaVersion\": {AppState.CurrentSchemaVersion}",
                "\"SchemaVersion\": 58"));

            var reloaded = store.Load();
            Assert(reloaded.SchemaVersion == AppState.CurrentSchemaVersion, "v58 应迁移到当前 SchemaVersion");
            Assert(TopBarRules.OrderSignature(reloaded.TopBar) == TopBarRules.OrderSignature(appState.TopBar),
                "迁移并重载后应保留自定义顶栏模块顺序");

            // 主题包导出与导入保留顺序，老主题包保留本机顺序
            var exported = ThemeRules.Export(reloaded, "排序主题", new ThemeArea(0, 0, 1920, 1040), new Version(0, 4, 2));
            Assert(exported.Bindings.TopBarLeftOrder is not null && exported.Bindings.TopBarLeftOrder.Contains(TopBarModuleKind.Clock),
                "主题包应导出自定义顶栏顺序");
            var importedTarget = new TopBarState();
            ThemeRules.ApplyTopBar(exported, importedTarget);
            Assert(TopBarRules.OrderSignature(importedTarget) == TopBarRules.OrderSignature(reloaded.TopBar),
                "导入主题包应恢复顶栏模块顺序");

            var legacyBindings = new ThemePackage();
            ThemeRules.ApplyTopBar(legacyBindings, importedTarget);
            Assert(TopBarRules.OrderSignature(importedTarget) == TopBarRules.OrderSignature(reloaded.TopBar),
                "不含顺序字段的旧主题包不应覆盖本机模块顺序");
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private static void TestTopBarInkModes()
    {
        var clear = DesktopStyleRules.CustomDock("#FFFFFF", 0d);
        var sky = ColorContrastRules.ParseHex("#96B7C9");
        var white = ColorContrastRules.ParseHex("#FFFFFF");
        var grey = ColorContrastRules.ParseHex("#BCBCBC");
        ColorContrastRules.SrgbColor? accepted = null;
        var pending = false;
        bool Sample(ColorContrastRules.SrgbColor color)
        {
            (accepted, pending) = BarAdaptiveInkRules.FilterTopBarBackdrop(clear.Surface, accepted, color, pending);
            return BarAdaptiveInkRules.ResolveTopBarPalette(clear, false, accepted).UseDarkInk;
        }

        Assert(Sample(white) && !pending, "首次采到亮背景应立即显示深色");
        Assert(Sample(sky) && pending && !Sample(sky) && !pending,
            "回到亮度约 0.447 的蓝色壁纸，连续两次采样后应恢复白色");
        Assert(!Sample(white) && pending && !Sample(sky) && !pending,
            "一帧亮色窗口不应改变顶栏字色");
        Assert(!Sample(grey) && pending && Sample(grey) && !pending,
            "亮度稳定在 0.50 时应从白色恢复深色");
        Assert(Sample(sky) && Sample(grey) && Sample(sky) && Sample(grey),
            "亮度在阈值两侧交替时应保持字色");

        foreach (var glass in new[] { clear, DesktopStyleRules.CustomDock("#FFFFFF", 0.9d),
            DesktopStyleRules.CustomDock("#122C44", 0.9d) })
        {
            foreach (var backdrop in new[] { white, sky })
            {
                var acrylic = DesktopStyleRules.SupportsTopBarFrostedScrim(glass.Surface);
                var light = BarAdaptiveInkRules.ResolveTopBarPalette(glass, acrylic, backdrop, TopBarInkMode.White);
                var dark = BarAdaptiveInkRules.ResolveTopBarPalette(glass, acrylic, backdrop, TopBarInkMode.Dark);
                Assert(!light.UseDarkInk && light.Foreground == "#FFFFFF" && dark.UseDarkInk
                    && dark.Foreground == "#122C44" && light.MutedForeground != dark.MutedForeground
                    && light.Flyout == dark.Flyout, "固定字色应覆盖背景判断，浮层保留自身配色");
            }
        }
    }

    private static void TestAdaptiveInkAndBackdropRules()
    {
        var white = new ColorContrastRules.SrgbColor(1d, 1d, 1d, 1d);
        var black = new ColorContrastRules.SrgbColor(0d, 0d, 0d, 1d);

        // 1. Default dark acrylic top bar needs no sampling and stays light-ink.
        var defaultBar = DesktopStyleRules.TopBar(new DesktopStyleState(), new TopBarState());
        Assert(!BarAdaptiveInkRules.NeedsBackdropSampling(defaultBar.Surface, hasDarkAcrylicScrim: true),
            "默认深色磨砂顶栏不应采样壁纸");
        var defaultPalette = BarAdaptiveInkRules.ResolveTopBarPalette(defaultBar, hasAcrylicBackdrop: true, white);
        Assert(!defaultPalette.UseDarkInk && defaultPalette.Foreground == BarAdaptiveInkRules.LightInkColor,
            "深色磨砂顶栏应保持白字");

        // 2. Opaque light top bar (e.g. following light ice-blue glass) flips to dark ink without sampling.
        var lightBar = DesktopStyleRules.TopBar(new DesktopStyleState(), new TopBarState { FollowCardLook = true });
        Assert(!BarAdaptiveInkRules.NeedsBackdropSampling(lightBar.Surface, hasDarkAcrylicScrim: false),
            "不透明浅色顶栏不需要采样壁纸");
        var lightPalette = BarAdaptiveInkRules.ResolveTopBarPalette(lightBar, hasAcrylicBackdrop: false, black);
        Assert(lightPalette.UseDarkInk && lightPalette.Foreground == BarAdaptiveInkRules.DarkInkColor,
            "不透明浅色顶栏应使用深色文字与图标");
        Assert(ColorContrastRules.ParseHex(lightPalette.Flyout.Background).A >= BarAdaptiveInkRules.MinimumLightFlyoutOpacity - 0.01d,
            "浅色顶栏浮层应保持高不透明度");
        var lightFrostedPalette = BarAdaptiveInkRules.ResolveTopBarPalette(lightBar, hasAcrylicBackdrop: true, black);
        Assert(lightFrostedPalette == lightPalette, "可见的浅色顶栏开启磨砂后应保留深色文字与图标");

        // 3. Repro case: 0% transparent cyan top bar over pure white vs dark wallpaper.
        var clearCyanBar = DesktopStyleRules.TopBar(new DesktopStyleState(), new TopBarState
        {
            FollowCardLook = false,
            SurfaceColor = "#00FFFF",
            SurfaceOpacity = 0d
        });
        Assert(BarAdaptiveInkRules.NeedsBackdropSampling(clearCyanBar.Surface, hasDarkAcrylicScrim: false),
            "0% 透明顶栏需要采样底层壁纸亮度");
        var overWhiteBar = BarAdaptiveInkRules.ResolveTopBarPalette(clearCyanBar, hasAcrylicBackdrop: false, white);
        Assert(overWhiteBar.UseDarkInk && overWhiteBar.Foreground == BarAdaptiveInkRules.DarkInkColor,
            "纯白壁纸上的全透明顶栏应切深色字");
        Assert(overWhiteBar.BarBorderColor != "#00FFFFFF",
            "纯白壁纸上的全透明顶栏应补细暗色底边线");
        Assert(overWhiteBar.Flyout.UseDarkInk && overWhiteBar.Flyout.Background == BarAdaptiveInkRules.ClearLightFlyoutBackground,
            "纯白壁纸上全透明顶栏的弹出浮层应使用不透明浅色底板配深色文字");

        var overBlackBar = BarAdaptiveInkRules.ResolveTopBarPalette(clearCyanBar, hasAcrylicBackdrop: false, black);
        Assert(!overBlackBar.UseDarkInk && overBlackBar.Foreground == BarAdaptiveInkRules.LightInkColor,
            "切回暗色壁纸后全透明顶栏应切回白字");
        Assert(!overBlackBar.Flyout.UseDarkInk && overBlackBar.Flyout.Background == BarAdaptiveInkRules.ClearDarkFlyoutBackground,
            "暗色壁纸上全透明顶栏的弹出浮层应使用深色底板配白字");

        // 4. The Dock keeps its hysteresis around mid-grey dynamic wallpapers.
        var midGrey = new ColorContrastRules.SrgbColor(0.72d, 0.72d, 0.72d, 1d); // luminance ~0.48
        Assert(BarAdaptiveInkRules.ResolveUseDarkInk(clearCyanBar.Surface, false, midGrey, previousUseDarkInk: true),
            "临界灰下原深色字应保持深色防闪烁");
        Assert(!BarAdaptiveInkRules.ResolveUseDarkInk(clearCyanBar.Surface, false, midGrey, previousUseDarkInk: false),
            "临界灰下原白色字应保持白色防闪烁");

        // 5. Uncompositing removes translucent bar tint accurately.
        var tint = ColorContrastRules.ParseHex("#4000FFFF"); // ~25% cyan over black -> observed ~25% cyan
        var observed = ColorContrastRules.CompositeOver(tint, black);
        var recovered = BarAdaptiveInkRules.UncompositeOverSurface(observed, "#4000FFFF");
        Assert(recovered.R < 0.02d && recovered.G < 0.02d && recovered.B < 0.02d,
            "反混色应从半透明顶栏观测色中还原真实暗壁纸");

        // 6. Median luminance ignores outlier sample points (such as mouse cursor).
        var samples = new[] { white, white, white, black, white };
        var rep = BarAdaptiveInkRules.PickRepresentativeBackdropColor(samples);
        Assert(rep is { R: > 0.99d, G: > 0.99d, B: > 0.99d }, "中位数采样应忽略单个离群暗点");

        // 7. Repro case: 5% white custom Dock over pure white vs dark wallpaper.
        var lowWhiteDock = DesktopStyleRules.Dock(new DesktopStyleState(), new DockState
        {
            FollowCardLook = false,
            SurfaceColor = "#FFFFFF",
            SurfaceOpacity = 0.05d
        });
        Assert(BarAdaptiveInkRules.NeedsBackdropSampling(lowWhiteDock.Surface, hasDarkAcrylicScrim: false),
            "5% 不透明度 Dock 需要采样底层壁纸");
        var dockOverWhite = BarAdaptiveInkRules.ResolveDockAdaptiveColors(lowWhiteDock, white, null);
        Assert(dockOverWhite.UseDarkInk
            && dockOverWhite.RunningDot == BarAdaptiveInkRules.DarkRunningDotColor
            && dockOverWhite.Border == BarAdaptiveInkRules.LightSurfaceDarkBorderColor
            && dockOverWhite.Divider == BarAdaptiveInkRules.LightSurfaceDarkDividerColor,
            "纯白壁纸上的 5% 白色 Dock 应切深色功能图标、运行点、分割线与细轮廓边框");

        var dockOverBlack = BarAdaptiveInkRules.ResolveDockAdaptiveColors(lowWhiteDock, black, dockOverWhite.UseDarkInk);
        Assert(!dockOverBlack.UseDarkInk
            && dockOverBlack.RunningDot == BarAdaptiveInkRules.LightRunningDotColor
            && dockOverBlack.Border == "#BFFFFFFF",
            "暗色壁纸上的 5% 白色 Dock 应恢复白色图标、运行点与边框");

        // 8. Default opaque light ice-blue Dock keeps its signature white glass border highlight.
        var defaultDock = DesktopStyleRules.Dock(new DesktopStyleState());
        Assert(!BarAdaptiveInkRules.NeedsBackdropSampling(defaultDock.Surface, hasDarkAcrylicScrim: false),
            "默认 82% 浅色冰蓝 Dock 不需要采样壁纸");
        var defaultDockAdaptive = BarAdaptiveInkRules.ResolveDockAdaptiveColors(defaultDock, black, null);
        Assert(defaultDockAdaptive.UseDarkInk
            && defaultDockAdaptive.RunningDot == BarAdaptiveInkRules.DarkRunningDotColor
            && defaultDockAdaptive.Border == "#BFFFFFFF",
            "默认不透明冰蓝 Dock 应保留白色玻璃高光描边并使用深色图标与分割线");

        // 9. Clear (no-backing) Dock keeps transparent outer border while still flipping icons/divider on white wallpaper.
        var clearStyle = new DesktopStyleState { Glass = GlassMode.Clear };
        var clearDock = DesktopStyleRules.Dock(clearStyle);
        var clearDockOverWhite = BarAdaptiveInkRules.ResolveDockAdaptiveColors(clearDock, white, null);
        Assert(clearDockOverWhite.UseDarkInk
            && clearDockOverWhite.Border == "#00FFFFFF"
            && clearDockOverWhite.RunningDot == BarAdaptiveInkRules.DarkRunningDotColor
            && clearDockOverWhite.Divider == BarAdaptiveInkRules.LightSurfaceDarkDividerColor,
            "无底板 Dock 在纯白壁纸上不强加外框，同时切深色功能按钮、运行点与分割线");

        // 10. Dock external sample strip geometry stays strictly outside the dock bounds.
        var monitor = new PixelRect(0, 0, 2560, 1600);
        var bottomDock = new PixelRect(700, 1480, 1860, 1558);
        var bottomStrip = BarAdaptiveInkRules.ComputeDockSampleStrip(bottomDock, monitor, DockEdge.Bottom);
        Assert(bottomStrip is { Top: > 1558, Height: 1, Width: > 100 }, "底部留白 Dock 应在胶囊下方外侧采样");
        var flushBottomDock = new PixelRect(700, 1522, 1860, 1600);
        var flushStrip = BarAdaptiveInkRules.ComputeDockSampleStrip(flushBottomDock, monitor, DockEdge.Bottom);
        Assert(flushStrip is { Width: 1, Left: < 700 }, "贴底边 Dock 应在胶囊侧方外侧采样");
        var leftDock = new PixelRect(20, 400, 96, 1200);
        var leftStrip = BarAdaptiveInkRules.ComputeDockSampleStrip(leftDock, monitor, DockEdge.Left);
        Assert(leftStrip is { Width: 1, Left: < 20 }, "左侧 Dock 应在胶囊外侧采样");

        // 10b. Backdrop sampling exponential backoff and luminance-change threshold.
        Assert(BarAdaptiveInkRules.ResolveBackdropSampleIntervalMs(0) == 1500
            && BarAdaptiveInkRules.ResolveBackdropSampleIntervalMs(1) == 3000
            && BarAdaptiveInkRules.ResolveBackdropSampleIntervalMs(2) == 6000
            && BarAdaptiveInkRules.ResolveBackdropSampleIntervalMs(3) == 10000
            && BarAdaptiveInkRules.ResolveBackdropSampleIntervalMs(4) == 15000
            && BarAdaptiveInkRules.ResolveBackdropSampleIntervalMs(99) == 15000,
            "背景采样连续无变化时应按 1.5s→3s→6s→10s→15s 退避并封顶");
        var nearWhite = new ColorContrastRules.SrgbColor(0.995, 0.995, 0.995, 1);
        Assert(!BarAdaptiveInkRules.HasMeaningfulBackdropChange(white, nearWhite)
            && BarAdaptiveInkRules.HasMeaningfulBackdropChange(white, black)
            && BarAdaptiveInkRules.HasMeaningfulBackdropChange(null, white)
            && !BarAdaptiveInkRules.HasMeaningfulBackdropChange(null, null),
            "背景亮度差异阈值应过滤微小抖动并识别真实明暗变化");

        // 11. Top bar clock formatting: weekday carries "周", follows ShowDate and ShowLunarDate.
        var sampleDay = new DateTime(2026, 11, 24, 20, 24, 0); // Tuesday
        Assert(TopBarModuleRules.FormatClock(sampleDay.AddSeconds(9), true, true, true, TopBarClockStyle.Compact, true)
            == "周二 20:24:09", "紧凑顶栏应显示两位秒数");
        Assert(TopBarModuleRules.FormatClock(sampleDay, false, showDate: false, showSeconds: true)
            == sampleDay.ToString("hh:mm:ss tt"), "顶栏仅显示时间时应保留 12 小时制和秒数");
        var withLunar = TopBarModuleRules.FormatClock(sampleDay, use24HourClock: true, showDate: true, showLunarDate: true);
        var shortLunar = LunarDayText.ShortMonthDay(sampleDay);
        Assert(!string.IsNullOrEmpty(shortLunar) && !shortLunar.StartsWith("农历", StringComparison.Ordinal),
            "顶栏短农历不应带冗余“农历”前缀");
        Assert(withLunar == $"11月24日 周二 {shortLunar}  20:24",
            $"顶栏开启农历时应带周几“周”字与短农历，实际：{withLunar}");

        var dateOnly = TopBarModuleRules.FormatClock(sampleDay, use24HourClock: true, showDate: true, showLunarDate: false);
        Assert(dateOnly == "11月24日 周二  20:24",
            $"顶栏关闭农历时应显示带“周”字的公历与时间，实际：{dateOnly}");

        var timeOnly = TopBarModuleRules.FormatClock(sampleDay, use24HourClock: true, showDate: false, showLunarDate: true);
        Assert(timeOnly == "20:24",
            $"顶栏隐藏日期时应仅显示时间，实际：{timeOnly}");

        // 12. File box cross-box CopyMapping keeps source item, clones title, and skips duplicates.
        var boxA = new FileBoxState { Title = "盒A" };
        var boxB = new FileBoxState { Title = "盒B" };
        var mapping = new FileMappingState { Path = @"C:\Demo\report.docx", Title = "周报" };
        boxA.Items.Add(mapping);
        Assert(FileMappingService.CopyMapping(boxA, boxB, mapping.Id, out var copied)
            && copied is not null
            && copied.Id != mapping.Id
            && copied.Path == mapping.Path
            && copied.Title == "周报"
            && boxA.Items.Count == 1
            && boxB.Items.Count == 1,
            "跨盒复制映射应保留源盒项、复制路径与自定义标题并分配新 Id");
        Assert(!FileMappingService.CopyMapping(boxA, boxB, mapping.Id, out _),
            "目标盒已存在同路径映射时应跳过复制");

        // 13. Mac-style top bar module formatting, density presets, and drag placement (including Search SideIcon).
        Assert(TopBarModuleRules.FormatVolumeLabel(78, muted: false, TopBarVolumeStyle.IconAndPercent) == "78%",
            "非静音百分比档位应显示音量百分比");
        Assert(TopBarModuleRules.FormatVolumeLabel(78, muted: true, TopBarVolumeStyle.IconAndPercent) == string.Empty,
            "静音时即使在百分比档位也不应显示“静音”文字，仅保留静音图标");
        Assert(TopBarModuleRules.FormatVolumeLabel(78, muted: false, TopBarVolumeStyle.IconOnly) == string.Empty,
            "仅图标档位应隐藏音量百分比文字");
        Assert(TopBarModuleRules.FormatVolumeTooltip(78, muted: true) == "音量：静音（78%）",
            "静音悬停提示应保留静音状态与原音量");
        Assert(TopBarModuleRules.FormatBatteryLabel(85, TopBarBatteryStyle.IconOnly) == string.Empty
            && TopBarModuleRules.FormatBatteryLabel(85, TopBarBatteryStyle.IconAndPercent) == "85%",
            "电量样式应支持仅图标与百分比切换");
        var cpuOnlyPerf = TopBarModuleRules.FormatPerformanceLabel(
            new PerformanceSnapshot(12.4, 48.2, 1024, 2 * 1024 * 1024, DateTimeOffset.Now),
            TopBarPerformanceStyle.CpuOnly);
        Assert(cpuOnlyPerf == "CPU 12%", $"性能极简模式应只显示 CPU 占用，实际：{cpuOnlyPerf}");
        var compactPerf = TopBarModuleRules.FormatPerformanceLabel(
            new PerformanceSnapshot(12.4, 48.2, 1024, 2 * 1024 * 1024, DateTimeOffset.Now),
            TopBarPerformanceStyle.Compact);
        Assert(compactPerf.Contains("CPU", StringComparison.Ordinal)
            && compactPerf.Contains('↓')
            && !compactPerf.Contains("内存", StringComparison.Ordinal),
            $"性能精简模式应只显示 CPU 与下载速率，实际：{compactPerf}");
        var weatherSnap = new WeatherSnapshot(WeatherStatus.Fresh, "杭州市", 18.4, 22, 14, 55, "多云", false, DateTimeOffset.Now, null);
        var compactWeather = TopBarModuleRules.FormatWeatherLabel(weatherSnap, TopBarWeatherStyle.Compact);
        Assert(compactWeather == "18°", $"天气极简模式应仅显示温度，实际：{compactWeather}");
        var balancedWeather = TopBarModuleRules.FormatWeatherLabel(weatherSnap, TopBarWeatherStyle.TempAndCondition);
        Assert(balancedWeather == "18° 多云", $"天气简明模式应显示温度与天气现象，实际：{balancedWeather}");
        Assert(TopBarModuleRules.FormatClock(sampleDay, true, true, true, TopBarClockStyle.Compact) == "周二 20:24",
            "时钟极简模式应仅显示周几与时间");
        Assert(TopBarModuleRules.FormatClock(sampleDay, true, true, true, TopBarClockStyle.DateAndTime) == "11月24日 周二  20:24",
            "时钟标准模式应显示公历日期、周几与时间且不含农历");

        var freshDefault = LocalStateStore.CreateDefault();
        Assert(TopBarRules.DetectDensityPreset(freshDefault.TopBar) == TopBarDensityPreset.MacMinimal,
            "全新用户默认配置应采用 Mac 极简顶栏风格");
        var (freshLeft, freshRight) = TopBarRules.ResolveOrder(freshDefault.TopBar);
        Assert(!freshLeft.Contains(TopBarModuleKind.Search) && freshRight.Contains(TopBarModuleKind.Search),
            "Mac 极简下搜索应作为放大镜图标默认排入右侧区");

        var presetState = new TopBarState();
        TopBarRules.ApplyDensityPreset(presetState, TopBarDensityPreset.Balanced);
        Assert(TopBarRules.DetectDensityPreset(presetState) == TopBarDensityPreset.Balanced
            && TopBarRules.EffectiveSearchPlacement(presetState) == TopBarSearchPlacement.CenterBar,
            "均衡预设应可识别且保持居中搜索条");
        TopBarRules.ApplyDensityPreset(presetState, TopBarDensityPreset.Detailed);
        Assert(TopBarRules.DetectDensityPreset(presetState) == TopBarDensityPreset.Detailed,
            "信息流预设应可识别");

        // Dragging Search onto Left side automatically switches it to SideIcon and places it at index 0.
        Assert(TopBarRules.PlaceModule(presetState, TopBarModuleKind.Search, TopBarModuleSide.Left, 0)
            && TopBarRules.EffectiveSearchPlacement(presetState) == TopBarSearchPlacement.SideIcon,
            "拖放搜索到左侧应自动切换为侧边图标模式");
        var (searchLeft, searchRight) = TopBarRules.ResolveOrder(presetState);
        Assert(searchLeft[0] == TopBarModuleKind.Search && !searchRight.Contains(TopBarModuleKind.Search),
            "拖放到左侧首位后搜索应排在左侧第一项");
        Assert(TopBarRules.MoveModule(presetState, TopBarModuleKind.Search, 1),
            "侧边图标模式下搜索应支持左右移动");

        // Temporarily switching Search to CenterBar and back to SideIcon preserves its custom side position.
        TopBarRules.PlaceModule(presetState, TopBarModuleKind.Search, TopBarModuleSide.Left, 0);
        TopBarRules.ApplyDensityPreset(presetState, TopBarDensityPreset.Balanced);
        TopBarRules.Normalize(presetState);
        Assert(TopBarRules.EffectiveSearchPlacement(presetState) == TopBarSearchPlacement.CenterBar,
            "切到均衡预设应将搜索居中");
        TopBarRules.ApplyDensityPreset(presetState, TopBarDensityPreset.MacMinimal);
        TopBarRules.Normalize(presetState);
        var (restoredLeft, restoredRight) = TopBarRules.ResolveOrder(presetState);
        Assert(restoredLeft[0] == TopBarModuleKind.Search && !restoredRight.Contains(TopBarModuleKind.Search),
            "临时切到居中后再切回侧边图标应保留搜索原先在左侧的自定义位置");

        // Theme export/import round-trip preserves SideIcon placement, display styles, and custom Search side order.
        var themeSource = new AppState();
        themeSource.TopBar.IsEnabled = true;
        TopBarRules.ApplyDensityPreset(themeSource.TopBar, TopBarDensityPreset.MacMinimal);
        TopBarRules.PlaceModule(themeSource.TopBar, TopBarModuleKind.Search, TopBarModuleSide.Left, 0);
        var themePkg = ThemeRules.Export(themeSource, "Mac 顶栏主题", new ThemeArea(0, 0, 1920, 1040), new Version(0, 6, 2));
        ThemeRules.Normalize(themePkg);
        var themeTarget = new TopBarState();
        TopBarRules.ApplyDensityPreset(themeTarget, TopBarDensityPreset.Detailed);
        ThemeRules.ApplyTopBar(themePkg, themeTarget);
        var (importedLeft, importedRight) = TopBarRules.ResolveOrder(themeTarget);
        Assert(TopBarRules.EffectiveSearchPlacement(themeTarget) == TopBarSearchPlacement.SideIcon
            && importedLeft[0] == TopBarModuleKind.Search
            && !importedRight.Contains(TopBarModuleKind.Search)
            && themeTarget.VolumeStyle == TopBarVolumeStyle.IconOnly
            && themeTarget.BatteryStyle == TopBarBatteryStyle.IconOnly
            && themeTarget.InputMethodStyle == TopBarInputMethodStyle.BadgeOnly
            && themeTarget.WeatherStyle == TopBarWeatherStyle.Compact
            && themeTarget.PerformanceStyle == TopBarPerformanceStyle.CpuOnly
            && themeTarget.ClockStyle == TopBarClockStyle.Compact
            && themeTarget.AttentionStyle == TopBarAttentionStyle.IconOnly
            && themeTarget.TrayIconOnly == true,
            "主题导出与导入应保留搜索侧边图标形态、各模块三档显示风格与自定义左侧顺序");

        // Pre-v0.6.3 theme without ClockStyle/AttentionStyle restores legacy Full/IconAndName on a fresh MacMinimal profile.
        var oldTopBarTheme = ThemeRules.Export(new AppState { TopBar = { IsEnabled = true } }, "旧顶栏主题", new ThemeArea(0, 0, 1920, 1040), new Version(0, 6, 1));
        oldTopBarTheme.Bindings.TopBarSearchPlacement = null;
        oldTopBarTheme.Bindings.TopBarClockStyle = null;
        oldTopBarTheme.Bindings.TopBarAttentionStyle = null;
        var freshMacTarget = LocalStateStore.CreateDefault().TopBar;
        ThemeRules.ApplyTopBar(oldTopBarTheme, freshMacTarget);
        Assert(TopBarRules.EffectiveSearchPlacement(freshMacTarget) == TopBarSearchPlacement.CenterBar
            && TopBarRules.EffectiveClockStyle(freshMacTarget) == TopBarClockStyle.Full
            && TopBarRules.EffectiveAttentionStyle(freshMacTarget) == TopBarAttentionStyle.IconAndName,
            "导入不含 SearchPlacement/ClockStyle/AttentionStyle 的旧版顶栏主题应恢复居中搜索条与旧版完整时钟/文字消息");

        // AppleStyle desktop mode applies MacMinimal only when user has not set explicit display styles yet.
        var appleBarUntouched = new TopBarState();
        DesktopModeRules.Apply(DesktopMode.AppleStyle, new DockState(), new TaskbarState(), appleBarUntouched, DesktopExperienceRules.CreateDefault());
        Assert(TopBarRules.DetectDensityPreset(appleBarUntouched) == TopBarDensityPreset.MacMinimal,
            "首次应用苹果式方案时应为顶栏套用 Mac 极简风格");
        var appleBarLegacyDefaults = new TopBarState { NetworkIconOnly = false, ShowWifiName = false };
        DesktopModeRules.Apply(DesktopMode.AppleStyle, new DockState(), new TaskbarState(), appleBarLegacyDefaults, DesktopExperienceRules.CreateDefault());
        Assert(TopBarRules.DetectDensityPreset(appleBarLegacyDefaults) == TopBarDensityPreset.MacMinimal,
            "老版本默认落盘的 NetworkIconOnly=false/ShowWifiName=false 不应被误判为自定义样式");
        var appleBarCustomized = new TopBarState { VolumeStyle = TopBarVolumeStyle.IconAndPercent, WeatherStyle = TopBarWeatherStyle.Full };
        DesktopModeRules.Apply(DesktopMode.AppleStyle, new DockState(), new TaskbarState(), appleBarCustomized, DesktopExperienceRules.CreateDefault());
        Assert(appleBarCustomized.VolumeStyle == TopBarVolumeStyle.IconAndPercent,
            "已有显式顶栏样式偏好的老用户切苹果式时不应被覆盖样式");

        // System control flyout rules (Volume wheel, Battery text, Network link speed & Wi-Fi dedupe, Audio session normalization).
        Assert(TopBarControlRules.AdjustVolumeByWheelDelta(50, 120) == 54
            && TopBarControlRules.AdjustVolumeByWheelDelta(2, -120) == 0
            && TopBarControlRules.AdjustVolumeByWheelDelta(98, 120) == 100,
            "音量滚轮调节应按步长增减并限制在 0-100");
        Assert(TopBarControlRules.FormatBatteryRemaining(TopBarBatteryStatus.OnBattery, 64, 5400, false) == "预计可用 1 小时 30 分钟"
            && TopBarControlRules.FormatBatteryRemaining(TopBarBatteryStatus.Charging, 100, null, false) == "电池已充满"
            && TopBarControlRules.FormatBatteryRemaining(TopBarBatteryStatus.PluggedIn, -1, null, false) == "未检测到电池",
            "电池剩余时间与状态文案应准确区分放电、充满与无电池台式机");
        Assert(TopBarControlRules.FormatLinkSpeed(1_000_000_000L) == "1 Gbps"
            && TopBarControlRules.FormatLinkSpeed(866_000_000L) == "866 Mbps"
            && TopBarControlRules.FormatLinkSpeed(0) is null,
            "网络速率格式化应按 Gbps/Mbps 输出");
        var dedupedWifi = TopBarControlRules.DeduplicateAndSortWifiNetworks([
            new TopBarWifiNetwork("Guest", null, 95, false, false, true),
            new TopBarWifiNetwork("Office", "Office", 62, false, true, true),
            new TopBarWifiNetwork("Office", null, 80, false, false, true),
            new TopBarWifiNetwork("Home5G", "Home5G", 70, true, true, true),
            new TopBarWifiNetwork(" ", null, 99, false, false, false)
        ]);
        Assert(dedupedWifi.Count == 3
            && dedupedWifi[0].Ssid == "Home5G" && dedupedWifi[0].IsConnected
            && dedupedWifi[1].Ssid == "Office" && dedupedWifi[1].IsSaved && dedupedWifi[1].SignalQuality == 80 && dedupedWifi[1].ProfileName == "Office"
            && dedupedWifi[2].Ssid == "Guest" && !dedupedWifi[2].IsSaved,
            "WLAN 列表应合并重复 SSID 取最强信号并按已连接→已保存→信号强度排序");
        var distinctProfiles = TopBarControlRules.DeduplicateAndSortWifiNetworks([
            new TopBarWifiNetwork("Corp", "Corp-EAP", 80, false, true, true),
            new TopBarWifiNetwork("Corp", "Corp-PSK", 70, false, true, true),
            new TopBarWifiNetwork("Corp", null, 60, false, false, false)
        ]);
        Assert(distinctProfiles.Count == 3,
            "同 SSID 但不同配置或不同安全模式的 WLAN 项不应被错误合并");
        var mergedSessions = TopBarControlRules.NormalizeAudioSessions([
            new TopBarAudioSession(100, "Edge", 40, true, false),
            new TopBarAudioSession(100, "Edge", 70, false, true),
            new TopBarAudioSession(200, "微信", 100, false, false),
            new TopBarAudioSession(0, "System", 50, false, true)
        ]);
        Assert(mergedSessions.Count == 2
            && mergedSessions[0].ProcessId == 100 && mergedSessions[0].VolumePercent == 70 && !mergedSessions[0].IsMuted && mergedSessions[0].IsActive
            && mergedSessions[1].ProcessId == 200,
            "音频会话应按进程合并、活跃会话置前并过滤无效进程");
        Assert(!TopBarControlRules.ShouldAutoCloseFlyoutOnLeave(1000, 1000 + TopBarControlRules.FlyoutLeaveAutoCloseMs - 1, false, false),
            "鼠标移出未满宽限时间不应提前关闭弹层");
        Assert(TopBarControlRules.ShouldAutoCloseFlyoutOnLeave(1000, 1000 + TopBarControlRules.FlyoutLeaveAutoCloseMs, false, false),
            "鼠标持续移出弹层与顶栏按钮满宽限时间应自动收起");
        Assert(!TopBarControlRules.ShouldAutoCloseFlyoutOnLeave(1000, 5000, pointerInsideFlyoutOrAnchor: true, interactionBusy: false),
            "鼠标仍在弹层或锚点按钮内时不应自动收起");
        Assert(!TopBarControlRules.ShouldAutoCloseFlyoutOnLeave(1000, 5000, pointerInsideFlyoutOrAnchor: false, interactionBusy: true),
            "正在拖动滑条或扫描连接网络时不应自动收起");
    }

    private static void TestScheduledShutdownRules()
    {
        Assert(ScheduledShutdownRules.ClampMinutes(0) == 1
            && ScheduledShutdownRules.ClampMinutes(9999) == 1440
            && ScheduledShutdownRules.AdjustCustomMinutes(15, -15) == 1
            && ScheduledShutdownRules.AdjustCustomMinutes(45, 15) == 60,
            "定时关机分钟数应按 1..1440 钳制与步进");
        Assert(ScheduledShutdownRules.ToSeconds(30) == 1800, "30 分钟应换算为 1800 秒");
        Assert(ScheduledShutdownRules.FormatPresetLabel(30) == "30分"
            && ScheduledShutdownRules.FormatPresetLabel(60) == "1小时"
            && ScheduledShutdownRules.FormatDurationMinutes(90) == "1 小时 30 分",
            "预设与自定义时长文案应清晰可读");

        var nowUtc = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
        Assert(ScheduledShutdownRules.FormatRemaining(nowUtc.AddMinutes(30), nowUtc) == "30 分 00 秒",
            "一小时内倒计时应精确到秒");
        Assert(ScheduledShutdownRules.FormatRemaining(nowUtc.AddMinutes(90), nowUtc) == "1 小时 30 分",
            "超过一小时应显示小时与分钟");
        Assert(ScheduledShutdownRules.FormatRemaining(nowUtc.AddSeconds(-1), nowUtc) == "即将关机",
            "已到时应提示即将关机");

        var nowLocal = new DateTimeOffset(2026, 11, 30, 23, 30, 0, TimeSpan.FromHours(8));
        Assert(ScheduledShutdownRules.FormatTargetClock(nowLocal.AddMinutes(15), nowLocal) == "预计 23:45"
            && ScheduledShutdownRules.FormatTargetClock(nowLocal.AddMinutes(60), nowLocal) == "预计 明天 00:30",
            "跨日定时关机应标明明天");
        Assert(ScheduledShutdownRules.FormatBatteryTooltipSummary(null, nowUtc) is null
            && ScheduledShutdownRules.FormatBatteryTooltipSummary(nowUtc.AddSeconds(-5), nowUtc) is null
            && ScheduledShutdownRules.FormatBatteryTooltipSummary(nowUtc.AddMinutes(30), nowUtc, TimeZoneInfo.Utc) is { } summary
            && summary.Contains("定时关机：", StringComparison.Ordinal)
            && summary.Contains("10:30", StringComparison.Ordinal),
            "电量悬停摘要应只在存在有效定时关机时显示");
    }

    private static void TestTrayAttentionMatchRules()
    {
        const string wechatExe = @"C:\Program Files\Tencent\Weixin\Weixin.exe";
        const string qqExe = @"C:\Program Files\Tencent\QQ\QQ.exe";
        TrayAttentionCandidate[] dualWeChat =
        [
            new(0, 1001, wechatExe),
            new(1, 2002, wechatExe),
            new(2, 3003, qqExe)
        ];

        // 账号 2（PID 2002）收到消息时，应唯一命中索引 1，既能直接点击也能精确高亮。
        Assert(TrayAttentionMatchRules.FindUniqueTargetIndex(dualWeChat, new HashSet<uint> { 2002, 2099 }) == 1,
            "双开微信唯一匹配到闪烁进程时应返回精确图标索引");
        Assert(TrayAttentionMatchRules.FindUniqueTargetIndex(dualWeChat, new HashSet<uint> { 1001, 2002 }) == -1,
            "多个托盘图标同时命中目标进程集合时应判定歧义不盲点");

        var highlighted = TrayAttentionMatchRules.FindHighlightedIndices(
            dualWeChat,
            new HashSet<uint> { 2002 },
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { wechatExe });
        Assert(highlighted.Count == 1 && highlighted.Contains(1),
            "托盘高亮应只标亮正在闪烁的微信账号 2，不得误标账号 1");

        // 若双开微信都未能解析 PID，则不得按路径盲目把两个图标都标亮。
        TrayAttentionCandidate[] unresolvedDual =
        [
            new(0, 0, wechatExe),
            new(1, 0, wechatExe),
            new(2, 0, qqExe)
        ];
        var unresolvedHighlights = TrayAttentionMatchRules.FindHighlightedIndices(
            unresolvedDual,
            new HashSet<uint> { 2002 },
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { wechatExe, qqExe });
        Assert(!unresolvedHighlights.Contains(0) && !unresolvedHighlights.Contains(1) && unresolvedHighlights.Contains(2),
            "未解析 PID 时多图标应用不盲标，单图标应用可按路径回退标亮");
    }

    private static void TestTrayAccessibleFilterRules()
    {
        Assert(TrayAccessibleFilterRules.IsOverflowChevronName("显示隐藏的图标")
            && TrayAccessibleFilterRules.IsOverflowChevronName("Show hidden icons")
            && TrayAccessibleFilterRules.IsOverflowChevronName("  show hidden icons ")
            && TrayAccessibleFilterRules.IsOverflowChevronName("Notification Chevron")
            && !TrayAccessibleFilterRules.IsOverflowChevronName("QQ")
            && !TrayAccessibleFilterRules.IsOverflowChevronName("蓝牙设备")
            && !TrayAccessibleFilterRules.IsOverflowChevronName(""),
            "折叠箭头名称判定应准确拦截中英文折叠按钮并放行普通应用");

        var chevron = new TrayIconBounds(1500, 1032, 24, 48);
        var pinnedA = new TrayIconBounds(1524, 1032, 32, 48);
        var pinnedB = new TrayIconBounds(1556, 1032, 32, 48);
        Assert(TrayAccessibleFilterRules.FindClassicButton(pinnedB, [pinnedA, pinnedB]) == 1
            && TrayAccessibleFilterRules.FindClassicButton(new TrayIconBounds(1532, 1048, 16, 16), [pinnedA, pinnedB]) == 0,
            "Win10 托盘应按实时位置匹配唯一按钮，兼容图标小于按钮的情况");
        Assert(TrayAccessibleFilterRules.FindClassicButton(chevron, [pinnedA, pinnedB]) == -1
            && TrayAccessibleFilterRules.FindClassicButton(pinnedA, [pinnedA, pinnedA]) == -1
            && TrayAccessibleFilterRules.FindClassicButton(default, [pinnedA]) == -1
            && TrayAccessibleFilterRules.FindClassicButton(pinnedA, [new TrayIconBounds(1532, 1048, 16, 16)]) == -1,
            "折叠到箭头、重复按钮、缺失位置和越界图标均不得自动点击");
        var items = new (string Id, TrayIconBounds Bounds)[]
        {
            ("overflow-qq", chevron),
            ("overflow-bt", new TrayIconBounds(1501, 1032, 24, 48)),
            ("pinned-huorong-usb", pinnedA),
            ("pinned-huorong-main", pinnedB),
            ("empty-bounds", new TrayIconBounds(0, 0, 0, 0))
        };

        var filteredWithoutChevron = TrayAccessibleFilterRules.FilterExclusiveTaskbarCandidates(
            items, item => item.Bounds, chevronBounds: null);
        Assert(filteredWithoutChevron.Select(item => item.Id).SequenceEqual(["pinned-huorong-usb", "pinned-huorong-main"]),
            "未提供折叠箭头坐标时，共享同一矩形的多个折叠区图标应整簇排除，且保留相邻的同应用双常显图标");

        var singleOverflow = new (string Id, TrayIconBounds Bounds)[]
        {
            ("overflow-only-one", new TrayIconBounds(1500, 1033, 24, 48)),
            ("pinned-main", pinnedA)
        };
        var filteredWithChevron = TrayAccessibleFilterRules.FilterExclusiveTaskbarCandidates(
            singleOverflow, item => item.Bounds, chevronBounds: chevron);
        Assert(filteredWithChevron.Select(item => item.Id).SequenceEqual(["pinned-main"]),
            "仅有单个折叠区图标时，命中已知折叠箭头矩形应被排除，避免点击弹出原生托盘");
    }

    private static void TestCaptionInteraction()
    {
        var state = new TopBarCaptionInteraction();
        Assert(!state.Update(true, false, false), "中间悬停展开后保持显示");
        Assert(!state.Update(true, false, false) && !state.IsEngaged, "被动停留不解除窗口标题按钮保护");
        Assert(state.Update(true, true, false), "悬停后移到浏览器关闭按钮时立即让开");
        Assert(state.Update(true, true, false), "指针仍在标题按钮区时保持让位");
        Assert(!state.Update(true, false, false), "沿顶边滑回安全区域后允许正常停留唤出");
        long? revealSince = null;
        Assert(!TopBarRevealRules.ShouldTriggerRevealAfterDwell(true, true, false, ref revealSince, false, 1000),
            "返回安全顶边后从头等待，避免立刻闪现");
        Assert(!TopBarRevealRules.ShouldTriggerRevealAfterDwell(true, true, false, ref revealSince, false, 1200),
            "不足正常唤出延迟时保持收起");
        Assert(TopBarRevealRules.ShouldTriggerRevealAfterDwell(true, true, false, ref revealSince, false, 1350),
            "正常停留后重新展开");
        Assert(state.Update(true, true, false), "重新展开后仍保护标题按钮");
        state.Update(false, false, false);
        Assert(!state.IsEngaged, "移开后清除本次使用意图");
        state.Engage();
        Assert(!state.Update(true, true, false), "主动操作控件后可直接使用右侧模块");
        state.Reset();
        Assert(!state.Update(true, true, true), "菜单或浮层打开期间不因右上角避让而中断操作");
        state.Reset();
        Assert(state.Update(true, true, false), "新窗口或布局变更后恢复按钮避让");

        var secondaryBar = new PixelRect(-2560, -1440, 0, -1400);
        var secondaryWindow = new PixelRect(-2560, -1440, -320, 0);
        var span = TopBarRevealRules.ComputeCaptionButtonExclusion(secondaryWindow, secondaryBar, 240);
        Assert(span == (-560, -320), "负坐标副屏150%缩放按实际窗口右缘避让");
        Assert(!TopBarRevealRules.IsInRevealZone(-330, -1440, secondaryBar, 3, span), "副屏关闭按钮不触发顶栏");
        Assert(TopBarRevealRules.IsInRevealZone(-100, -1440, secondaryBar, 3, span), "副屏窗口右侧未覆盖区域仍可正常唤出");
        Assert(TopBarRevealRules.CaptionSafeBounds(new PixelRect(0, 0, 1920, 32), (1760, 1920))
            == new PixelRect(0, 0, 1760, 32), "右端按钮区外的连续区域供完整模块排布");
        Assert(TopBarRevealRules.CaptionSafeBounds(secondaryBar, span)
            == new PixelRect(-2560, -1440, -560, -1400), "副屏按窗口实际右缘保留较大的左侧区域");
        Assert(TopBarRevealRules.CaptionSafeBounds(new PixelRect(0, 0, 1920, 32), (400, 560))
            == new PixelRect(560, 0, 1920, 32), "窗口标题按钮位于屏幕中部时可使用右侧更大的连续区域");
        Assert(TopBarRevealRules.CaptionSafeBounds(secondaryBar, null) == secondaryBar,
            "没有重叠窗口时使用完整顶栏");
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int MultiByteToWideChar(
        uint codePage,
        uint flags,
        byte[] multiByteStr,
        int multiByteLength,
        [Out] char[]? wideCharStr,
        int wideCharLength);

    private static string? DecodeCodePage936(ReadOnlySpan<byte> bytes)
    {
        var raw = bytes.ToArray();
        var needed = MultiByteToWideChar(936, 0, raw, raw.Length, null, 0);
        if (needed <= 0) return null;
        var chars = new char[needed];
        var written = MultiByteToWideChar(936, 0, raw, raw.Length, chars, chars.Length);
        return written > 0 ? new string(chars, 0, written) : null;
    }
}
