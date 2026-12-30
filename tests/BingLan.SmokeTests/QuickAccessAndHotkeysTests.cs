using System.Text.Json;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;
using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

internal static class QuickAccessAndHotkeysTests
{
    public static void Run()
    {
        TestGlobalHotkeyRulesAndDeduplication();
        TestFullScreenAvoidanceRules();
        TestSchemaV56MigrationAndRoundTrip();
        TestPinnedFoldersAndOpenCounts();
        TestLauncherDefaultTabAndFrequentApps();
        TestSearchFrequencyBoost();
        TestFileBoxAutoCollapsePinnedOpen();
    }

    private static void TestGlobalHotkeyRulesAndDeduplication()
    {
        var state = new GlobalHotkeysState();
        GlobalHotkeyRules.Normalize(state);
        Assert((int)GlobalHotkeyKind.Launcher == 0
            && (int)GlobalHotkeyKind.PeekFileBoxes == 1
            && (int)GlobalHotkeyKind.ToggleWidgets == 2
            && (int)GlobalHotkeyKind.QuickTodo == 3
            && (int)GlobalHotkeyKind.ToggleDesktopIcons == 4
            && (int)GlobalHotkeyKind.LauncherFiles == 5
            && (int)GlobalHotkeyKind.ToggleGameMode == 6
            && (int)GlobalHotkeyKind.LauncherGroups == 7,
            "新增快捷键必须追加在末尾且不改变 0–6 编号");
        Assert(state.LauncherGroups.Length == 0
            && GlobalHotkeyRules.DisplayName(GlobalHotkeyKind.LauncherGroups) == "打开我的分组",
            "「打开我的分组」快捷键默认不设");
        GlobalHotkeyRules.Set(state, GlobalHotkeyKind.LauncherGroups, "ctrl+alt+g");
        Assert(GlobalHotkeyRules.Get(state, GlobalHotkeyKind.LauncherGroups) == "Ctrl+Alt+G"
            && GlobalHotkeyRules.FindInternalConflict(state, GlobalHotkeyKind.LauncherFiles, "Ctrl+Alt+G") == GlobalHotkeyKind.LauncherGroups,
            "「打开我的分组」可设置，并参与快捷键冲突检查");
        GlobalHotkeyRules.Set(state, GlobalHotkeyKind.LauncherGroups, string.Empty);
        Assert(state.Launcher == "Ctrl+Alt+F", "默认总览卡热键为 Ctrl+Alt+F");
        Assert(state.PeekFileBoxes == "Ctrl+Alt+Space", "默认速览分组盒热键为 Ctrl+Alt+Space");
        Assert(state.ToggleWidgets == string.Empty
            && state.QuickTodo == string.Empty
            && state.ToggleDesktopIcons == string.Empty
            && state.LauncherFiles == string.Empty
            && state.ToggleGameMode == string.Empty, "其余热键（含常用文件夹与免打扰开关）默认留空");
        Assert(GlobalHotkeyRules.IsExemptFromSuspension(GlobalHotkeyKind.ToggleGameMode)
            && !GlobalHotkeyRules.IsExemptFromSuspension(GlobalHotkeyKind.Launcher)
            && !GlobalHotkeyRules.IsExemptFromSuspension(GlobalHotkeyKind.PeekFileBoxes)
            && !GlobalHotkeyRules.IsExemptFromSuspension(GlobalHotkeyKind.ToggleWidgets)
            && !GlobalHotkeyRules.IsExemptFromSuspension(GlobalHotkeyKind.QuickTodo)
            && !GlobalHotkeyRules.IsExemptFromSuspension(GlobalHotkeyKind.ToggleDesktopIcons)
            && !GlobalHotkeyRules.IsExemptFromSuspension(GlobalHotkeyKind.LauncherFiles),
            "免打扰或全屏暂停业务热键时仅豁免开关免打扰热键");
        Assert(GlobalHotkeyRules.DisplayName(GlobalHotkeyKind.ToggleGameMode) == "开关免打扰（游戏模式）",
            "开关免打扰热键显示名应清晰可读");

        // Invalid text on LauncherFiles normalizes back to empty string.
        state.LauncherFiles = "NotAValidKey";
        GlobalHotkeyRules.Normalize(state);
        Assert(state.LauncherFiles == string.Empty, "常用文件夹非法热键规范化后应回退为空");

        // Internal conflict check detects another slot holding the same combination, and
        // registered-map conflict distinguishes BingLan's own slots from other programs.
        Assert(GlobalHotkeyRules.FindInternalConflict(state, GlobalHotkeyKind.LauncherFiles, "ctrl+alt+f") == GlobalHotkeyKind.Launcher,
            "常用文件夹与总览卡使用同组合键应判为内部冲突");
        Assert(GlobalHotkeyRules.FindInternalConflict(state, GlobalHotkeyKind.QuickTodo, "ctrl+alt+f") == GlobalHotkeyKind.Launcher,
            "应检测到与总览卡热键的内部冲突");
        Assert(GlobalHotkeyRules.FindInternalConflict(state, GlobalHotkeyKind.Launcher, "Ctrl+Alt+F") is null,
            "重新录制同一槽位的原热键不算冲突");

        var registered = new Dictionary<GlobalHotkeyKind, string>
        {
            [GlobalHotkeyKind.Launcher] = "Ctrl+Alt+F",
            [GlobalHotkeyKind.PeekFileBoxes] = "Ctrl+Alt+Space"
        };
        var regConflict = GlobalHotkeyRules.FindRegisteredConflict(registered, GlobalHotkeyKind.LauncherFiles, "ctrl+alt+f");
        Assert(regConflict == GlobalHotkeyKind.Launcher, "已登记热键表应识别为冰蓝自身占用");
        var bingLanProbe = GlobalHotkeyProbeResult.OwnedByBingLan(regConflict!.Value);
        Assert(bingLanProbe.ConflictSource == GlobalHotkeyConflictSource.BingLan
            && GlobalHotkeyRules.FormatConflictHint(bingLanProbe) == "已被冰蓝的‘打开或收起冰蓝总览卡’使用",
            "冰蓝自身冲突提示文案应明确指出冲突项");
        Assert(GlobalHotkeyRules.DisplayName(GlobalHotkeyKind.PeekFileBoxes) == "临时浮起文件收纳盒",
            "文件收纳盒浮起快捷键显示名应使用通俗术语");
        Assert(GlobalHotkeyRules.FormatConflictHint(GlobalHotkeyProbeResult.OwnedByOtherProgram) == "已被其他程序占用",
            "外部程序占用提示文案应独立区分");
        Assert(GlobalHotkeyRules.FindRegisteredConflict(registered, GlobalHotkeyKind.Launcher, "Ctrl+Alt+F") is null,
            "重录同一槽位已登记热键不构成冲突");

        // Duplicate slots in state are deduplicated in enum order (earlier slot wins).
        state.ToggleWidgets = "Ctrl+Alt+Space";
        state.LauncherFiles = "Ctrl+Alt+F";
        GlobalHotkeyRules.Normalize(state);
        Assert(state.PeekFileBoxes == "Ctrl+Alt+Space" && state.ToggleWidgets == string.Empty
            && state.Launcher == "Ctrl+Alt+F" && state.LauncherFiles == string.Empty,
            "重复热键规范化时应保留靠前槽位并清空后续冲突槽位");

        // Explicit empty string disables a slot and survives normalization.
        GlobalHotkeyRules.Set(state, GlobalHotkeyKind.Launcher, string.Empty);
        GlobalHotkeyRules.Normalize(state);
        Assert(state.Launcher == string.Empty, "显式清空热键在规范化后应保持为空");

        // Machine-local hotkeys (including LauncherFiles and ToggleGameMode) must never leak into exported themes.
        var exportState = new AppState();
        GlobalHotkeyRules.Set(exportState.Hotkeys, GlobalHotkeyKind.LauncherFiles, "Ctrl+Alt+D");
        GlobalHotkeyRules.Set(exportState.Hotkeys, GlobalHotkeyKind.ToggleGameMode, "Ctrl+Alt+G");
        var exported = ThemeRules.Export(exportState, "热键隔离主题", new ThemeArea(0, 0, 1920, 1040), new Version(0, 3, 0));
        var exportedJson = JsonSerializer.Serialize(exported);
        Assert(!exportedJson.Contains("LauncherFiles", StringComparison.OrdinalIgnoreCase)
            && !exportedJson.Contains(nameof(AppState.AutomaticGameModeEnabled), StringComparison.OrdinalIgnoreCase)
            && !exportedJson.Contains("Ctrl+Alt+D", StringComparison.OrdinalIgnoreCase)
            && !exportedJson.Contains("ToggleGameMode", StringComparison.OrdinalIgnoreCase)
            && !exportedJson.Contains("Ctrl+Alt+G", StringComparison.OrdinalIgnoreCase),
            "主题导出不得包含 LauncherFiles、ToggleGameMode 等本机快捷键");
    }

    private static void TestFullScreenAvoidanceRules()
    {
        static GameModeStatus Resolve(GameModeStatus current, bool visible, bool? request = null, bool enabled = true)
            => FullScreenAvoidanceRules.ResolveGameMode(current, enabled, visible, request);
        var automatic = Resolve(GameModeStatus.Off, true);
        Assert(automatic == GameModeStatus.Automatic && Resolve(automatic, true) == automatic
            && Resolve(automatic, false) == GameModeStatus.Off, "全屏可见期间应自动免打扰，退出全屏后恢复");
        var paused = Resolve(automatic, true, false);
        Assert(paused == GameModeStatus.PausedForFullScreen && Resolve(paused, true) == paused
            && Resolve(paused, true, true) == automatic
            && Resolve(Resolve(paused, false), true) == automatic, "手动退出只暂停本次全屏，也可立即恢复");
        var manual = Resolve(GameModeStatus.Off, false, true);
        Assert(manual == GameModeStatus.Manual && Resolve(manual, true) == manual
            && Resolve(manual, false) == manual && Resolve(manual, true, enabled: false) == manual
            && Resolve(manual, false, false) == GameModeStatus.Off, "全屏变化和自动开关不能覆盖手动开启");
        Assert(Resolve(automatic, true, enabled: false) == GameModeStatus.Off
            && Resolve(GameModeStatus.Off, true, enabled: false) == GameModeStatus.Off
            && Resolve(GameModeStatus.Off, true, true, false) == manual, "关闭自动模式后仍可手动开启");

        Assert(!FullScreenAvoidanceRules.ShouldSuspendBusinessHotkeys(false, false),
            "普通桌面不应暂停业务热键");
        Assert(FullScreenAvoidanceRules.ShouldSuspendBusinessHotkeys(true, false),
            "手动开启免打扰时应暂停业务热键");
        Assert(FullScreenAvoidanceRules.ShouldSuspendBusinessHotkeys(false, true),
            "真全屏游戏在前台时应自动暂停业务热键");

        Assert(!FullScreenAvoidanceRules.ShouldSuppressCornerRevealOnMonitor(false, false, false),
            "普通桌面且无全屏时保留底边防误触条");
        Assert(FullScreenAvoidanceRules.ShouldSuppressCornerRevealOnMonitor(true, false, false),
            "手动免打扰时应撤除普通自动隐藏底边防误触条");
        Assert(FullScreenAvoidanceRules.ShouldSuppressCornerRevealOnMonitor(false, true, false),
            "某显示器存在可见真全屏时应撤除该屏底边防误触条");
        Assert(!FullScreenAvoidanceRules.ShouldSuppressCornerRevealOnMonitor(true, true, true),
            "完全隐藏任务栏接管底边期间不得绕过防唤出拦截");

        Assert(!FullScreenAvoidanceRules.ShouldDeferDisplayLayoutChange(false, false, topologyChanged: false),
            "普通桌面改分辨率或缩放应正常恢复布局");
        Assert(FullScreenAvoidanceRules.ShouldDeferDisplayLayoutChange(false, true, topologyChanged: false),
            "真全屏游戏切换分辨率时应延后桌面卡片重排与保存");
        Assert(FullScreenAvoidanceRules.ShouldDeferDisplayLayoutChange(true, false, topologyChanged: false),
            "免打扰模式期间仅分辨率变化应延后桌面卡片重排");
        Assert(!FullScreenAvoidanceRules.ShouldDeferDisplayLayoutChange(true, true, topologyChanged: true),
            "显示器真实插拔导致拓扑变化时不得延后恢复");

        Assert(FullScreenAvoidanceRules.ShouldDeferTaskbarRestoreOnGameMode(true, true, true),
            "全屏游戏进行中通过热键开启免打扰时应延后恢复完全隐藏的原生任务栏");
        Assert(!FullScreenAvoidanceRules.ShouldDeferTaskbarRestoreOnGameMode(true, true, false),
            "非全屏状态手动开启免打扰应立即先恢复原生任务栏");
        Assert(!FullScreenAvoidanceRules.ShouldDeferTaskbarRestoreOnGameMode(true, false, true),
            "未启用任务栏完全隐藏时无需延后恢复");

        var keyA = FullScreenAvoidanceRules.BuildDisplayTopologyKey([@"\\.\DISPLAY2", @"\\.\display1"]);
        var keyB = FullScreenAvoidanceRules.BuildDisplayTopologyKey([@"\\.\DISPLAY1", @"\\.\DISPLAY2", @"\\.\DISPLAY1"]);
        var keyC = FullScreenAvoidanceRules.BuildDisplayTopologyKey([@"\\.\DISPLAY1"]);
        Assert(keyA == keyB && keyA != keyC, "显示器拓扑指纹应忽略顺序和大小写，并能区分真实拔插屏");

        var monitor = new PixelRect(0, 0, 1920, 1080);
        var tinyCornerPopup = new PixelRect(1620, 880, 1900, 1060); // ~2.4% of monitor
        var crossMonitorBigWindow = new PixelRect(-400, 0, 1100, 1000); // >50% overlap on monitor
        var outsideWindow = new PixelRect(1920, 0, 3840, 1080);
        Assert(!FullScreenAvoidanceRules.IsSignificantMonitorObstruction(tinyCornerPopup, monitor, isForegroundWindow: false),
            "后台小角窗不应误判为遮挡全屏游戏");
        Assert(FullScreenAvoidanceRules.IsSignificantMonitorObstruction(tinyCornerPopup, monitor, isForegroundWindow: true),
            "前台普通窗口落在游戏屏上应视为有效遮挡");
        Assert(FullScreenAvoidanceRules.IsSignificantMonitorObstruction(crossMonitorBigWindow, monitor, isForegroundWindow: false),
            "跨屏大窗口遮住游戏屏四分之一以上应视为遮挡");
        Assert(!FullScreenAvoidanceRules.IsSignificantMonitorObstruction(outsideWindow, monitor, isForegroundWindow: true),
            "与该屏无交集的窗口不算遮挡");
    }

    private static void TestSchemaV56MigrationAndRoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "BingLanSmokeV56_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new LocalStateStore(dir);
            var initial = store.Load();
            initial.TopBar.SearchHotkey = "Alt+Q";
            var v55Node = JsonSerializer.SerializeToNode(initial)!;
            v55Node["SchemaVersion"] = 55;
            v55Node.AsObject().Remove("Hotkeys");
            File.WriteAllText(Path.Combine(dir, "widgets.json"), v55Node.ToJsonString());

            var upgraded = store.Load();
            Assert(upgraded.SchemaVersion == AppState.CurrentSchemaVersion, "v55 应迁移到 Schema v56");
            Assert(upgraded.Hotkeys.Launcher == "Alt+Q", "v56 迁移应承接用户原顶栏搜索热键");
            Assert(upgraded.Hotkeys.PeekFileBoxes == GlobalHotkeysState.DefaultPeekFileBoxesHotkey,
                "v56 迁移应初始化默认速览分组盒热键");

            // Clearing launcher hotkey and setting custom optional hotkeys must survive save/load.
            GlobalHotkeyRules.Set(upgraded.Hotkeys, GlobalHotkeyKind.Launcher, string.Empty);
            GlobalHotkeyRules.Set(upgraded.Hotkeys, GlobalHotkeyKind.QuickTodo, "Ctrl+Alt+T");
            GlobalHotkeyRules.Set(upgraded.Hotkeys, GlobalHotkeyKind.ToggleWidgets, "Ctrl+Alt+H");
            store.Save(upgraded);

            var reloaded = store.Load();
            Assert(reloaded.Hotkeys.Launcher == string.Empty, "清空的总览卡热键重载后应保持为空");
            Assert(reloaded.Hotkeys.QuickTodo == "Ctrl+Alt+T", "快速新建待办热键应持久化");
            Assert(reloaded.Hotkeys.ToggleWidgets == "Ctrl+Alt+H", "隐藏组件热键应持久化");
            // Old v56 state lacking LauncherFiles must load with LauncherFiles empty and keep existing hotkeys untouched.
            var legacyV56Node = JsonSerializer.SerializeToNode(reloaded)!;
            legacyV56Node["SchemaVersion"] = 56;
            legacyV56Node["Hotkeys"]!.AsObject().Remove("LauncherFiles");
            File.WriteAllText(Path.Combine(dir, "widgets.json"), legacyV56Node.ToJsonString());
            var fromLegacyV56 = store.Load();
            Assert(fromLegacyV56.Hotkeys.LauncherFiles == string.Empty
                && fromLegacyV56.Hotkeys.Launcher == string.Empty
                && fromLegacyV56.Hotkeys.QuickTodo == "Ctrl+Alt+T"
                && fromLegacyV56.Hotkeys.ToggleWidgets == "Ctrl+Alt+H",
                "缺少 LauncherFiles 字段的旧状态载入后该项缺省为空，且不改写其余快捷键");

            GlobalHotkeyRules.Set(fromLegacyV56.Hotkeys, GlobalHotkeyKind.LauncherFiles, "Ctrl+Alt+E");
            GlobalHotkeyRules.Set(fromLegacyV56.Hotkeys, GlobalHotkeyKind.ToggleGameMode, "Ctrl+Alt+G");
            store.Save(fromLegacyV56);
            var roundTripped = store.Load();
            Assert(roundTripped.Hotkeys.LauncherFiles == "Ctrl+Alt+E"
                && roundTripped.Hotkeys.ToggleGameMode == "Ctrl+Alt+G",
                "常用文件夹与开关免打扰快捷键应完整持久化往返");
            var v81 = JsonSerializer.SerializeToNode(roundTripped)!;
            v81["SchemaVersion"] = 81;
            v81.AsObject().Remove(nameof(AppState.AutomaticGameModeEnabled));
            v81["Dock"]!["ShowDateWidget"] = true;
            v81["Dock"]!["ShowTrayClockWidget"] = true;
            File.WriteAllText(store.StatePath, v81.ToJsonString());
            var migrated = store.Load();
            Assert(migrated.SchemaVersion == AppState.CurrentSchemaVersion && migrated.AutomaticGameModeEnabled
                && migrated.Dock.ShowClockWidget && !migrated.Dock.ShowTrayClockWidget && !migrated.Dock.ShowDateWidget
                && migrated.DesktopExperience.Components.Count == roundTripped.DesktopExperience.Components.Count,
                "v81 迁移默认开启全屏自动免打扰，旧的托盘时间改为时间和日期，不新增卡片");
            migrated.AutomaticGameModeEnabled = false;
            store.Save(migrated);
            Assert(!store.Load().AutomaticGameModeEnabled, "关闭自动游戏模式后重启仍应保留选择");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void TestLauncherDefaultTabAndFrequentApps()
    {
        var prefs = new LauncherPreferencesState { LastTab = LauncherMainTab.Files };
        Assert(prefs.DefaultTab == LauncherDefaultTab.Last && prefs.ResolveStartTab() == LauncherMainTab.Files,
            "默认页未指定时回到上次停留的页");
        prefs.DefaultTab = LauncherDefaultTab.Groups;
        Assert(prefs.ResolveStartTab() == LauncherMainTab.Groups, "指定默认页后不再看上次停留");
        prefs.DefaultTab = LauncherDefaultTab.Pinned;
        prefs.Normalize();
        Assert(prefs.ResolveStartTab() == LauncherMainTab.Pinned && prefs.LastTab == LauncherMainTab.Files,
            "已固定可作为默认页，不覆盖上次停留页");
        prefs.DefaultTab = (LauncherDefaultTab)99;
        prefs.Normalize();
        Assert(prefs.DefaultTab == LauncherDefaultTab.Last, "无效的默认页回到上次停留");
        Assert(new LauncherPreferencesState().AutoFrequentApps, "常用自动补齐默认开启");

        var counts = new Dictionary<string, int> { ["a"] = 1, ["b"] = 5, ["c"] = 3, ["d"] = 3, ["e"] = 0 };
        var picked = LauncherFrequentRules.PickAutomatic(
            new[] { "a", "b", "c", "d", "e" }, name => counts[name], freeSlots: 3);
        Assert(picked.SequenceEqual(["b", "c", "d"]),
            "按打开次数从高到低补位，次数相同保持原顺序，只打开过一次的不算常用");
        Assert(LauncherFrequentRules.PickAutomatic(new[] { "b" }, name => counts[name], freeSlots: 0).Count == 0
            && LauncherFrequentRules.PickAutomatic(new[] { "a", "e" }, name => counts[name], freeSlots: 5).Count == 0,
            "没有空位或没有达到次数的应用时不补");
    }

    private static void TestPinnedFoldersAndOpenCounts()
    {
        var prefs = new LauncherPreferencesState();
        Assert(prefs.PinFolder(@"C:\Projects\Alpha\"), "应允许收藏绝对路径文件夹");
        Assert(!prefs.PinFolder(@"c:\projects\alpha"), "忽略大小写与末尾斜杠去重");
        Assert(!prefs.PinFolder("relative/path"), "拒绝相对路径");
        Assert(prefs.IsFolderPinned(@"C:\Projects\Alpha"), "应能查询已收藏文件夹");

        // Cap enforcement at MaxPinnedFolders.
        for (var i = 0; i < LauncherPreferencesState.MaxPinnedFolders + 5; i++)
        {
            prefs.PinFolder($@"C:\Folders\Item{i}");
        }
        prefs.Normalize();
        Assert(prefs.PinnedFolders.Count == LauncherPreferencesState.MaxPinnedFolders,
            "常用收藏文件夹数量应受上限约束");

        Assert(prefs.UnpinFolder($@"C:\Folders\Item{LauncherPreferencesState.MaxPinnedFolders + 4}"),
            "应支持取消收藏文件夹");

        // Open counts increment and remain bounded.
        for (var i = 0; i < 8; i++)
        {
            prefs.RecordOpen(@"C:\Docs\Hot.docx");
        }
        Assert(prefs.GetOpenCount(@"c:\docs\hot.docx") == 8, "打开频次按路径忽略大小写累计");
        for (var i = 0; i < LauncherPreferencesState.MaxOpenCounts + 25; i++)
        {
            prefs.RecordOpen($@"C:\Docs\File{i}.txt");
        }
        Assert(prefs.OpenCounts.Count <= LauncherPreferencesState.MaxOpenCounts,
            "打开频次字典应自动衰减并保持在上限内");
    }

    private static void TestSearchFrequencyBoost()
    {
        var cold = new TopBarSearchCandidate(TopBarSearchItemKind.File, "Alpha Report", "Alpha Report.docx", @"C:\Docs\Alpha Report.docx");
        var hot = new TopBarSearchCandidate(TopBarSearchItemKind.File, "Beta Report", "Beta Report.docx", @"C:\Docs\Beta Report.docx");
        var exact = new TopBarSearchCandidate(TopBarSearchItemKind.File, "Report", "Report.docx", @"C:\Docs\Report.docx");

        var withoutCounts = TopBarSearchRules.Search([cold, hot], "report");
        Assert(withoutCounts[0] == cold, "无频次数据时按名称顺序 Alpha 在前");

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            [hot.Path] = 7
        };
        var withCounts = TopBarSearchRules.Search([cold, hot], "report", openCounts: counts);
        Assert(withCounts[0] == hot, "高频打开的文件在同等匹配下应排到前面");

        var withExact = TopBarSearchRules.Search([cold, hot, exact], "report", openCounts: counts);
        Assert(withExact[0] == exact, "精确匹配仍应高于高频部分匹配");
    }

    private static void TestFileBoxAutoCollapsePinnedOpen()
    {
        Assert(FileBoxAutoCollapseRules.ShouldRunCountdown(
            autoCollapseEnabled: true,
            isCollapsed: false,
            isPointerOver: false,
            isTitleEditing: false,
            isInteractionOpen: false,
            isDragging: false,
            isPinnedOpen: false), "未固定展开时离开应启动 5 秒自动收起计时");

        Assert(!FileBoxAutoCollapseRules.ShouldRunCountdown(
            autoCollapseEnabled: true,
            isCollapsed: false,
            isPointerOver: false,
            isTitleEditing: false,
            isInteractionOpen: false,
            isDragging: false,
            isPinnedOpen: true), "临时固定展开时不得启动自动收起计时");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
