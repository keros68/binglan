using System.IO;
using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;

namespace BingLan.SmokeTests;

internal static class SettingsNavigationRulesTests
{
    public static void Run()
    {
        // 1. 精简后的 4 项一级侧栏：主体 3 项（桌面方案 / 桌面模块 / 外观主题）+ 底部 1 项（通用设置）。
        var groups = SettingsNavigationRules.Groups;
        Check(groups.Count == 2, $"导航分组应为 2 组，实际 {groups.Count} 组");
        Check(groups.Select(group => group.GroupKey).SequenceEqual(
                [SettingsNavigationRules.MainGroupKey, SettingsNavigationRules.FooterGroupKey]),
            "导航分组顺序应为：主体页面、通用设置");

        Check(groups[0].Pages.Select(page => (page.PageKey, page.Title)).SequenceEqual([
                (SettingsNavigationRules.SchemePageKey, "桌面方案"),
                (SettingsNavigationRules.ModulesPageKey, "桌面模块"),
                (SettingsNavigationRules.AppearancePageKey, "外观主题")
            ]),
            "主体页面清单应精简为 3 项：桌面方案、桌面模块、外观主题");
        Check(groups[1].Pages.Select(page => (page.PageKey, page.Title)).SequenceEqual([
                (SettingsNavigationRules.GeneralPageKey, "通用设置")
            ]),
            "末尾分组应仅保留通用设置");

        var flatPages = SettingsNavigationRules.Pages;
        Check(flatPages.Count == 4, $"一级导航应为 4 页，实际 {flatPages.Count} 页");
        Check(flatPages.SequenceEqual(groups.SelectMany(group => group.Pages)),
            "Pages 清单必须与 Groups 展开顺序完全一致");

        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in flatPages)
        {
            Check(!string.IsNullOrWhiteSpace(page.PageKey), "页面键不能为空");
            Check(seenKeys.Add(page.PageKey), $"页面键不得重复：{page.PageKey}");
            Check(SettingsNavigationRules.IsKnownPageKey(page.PageKey),
                $"IsKnownPageKey 应识别已登记一级页面键：{page.PageKey}");
            Check(!string.IsNullOrWhiteSpace(page.Title), $"页面 {page.PageKey} 标题不能为空");
            Check(!string.IsNullOrWhiteSpace(page.Subtitle), $"页面 {page.PageKey} 副标题不能为空");
            Check(!UserFacingTerms.ContainsInternalIdentifier(page.Title)
                    && !UserFacingTerms.ContainsInternalIdentifier(page.Subtitle),
                $"页面 {page.PageKey} 标题或副标题不得包含内部英文标识");
        }
        Check(!SettingsNavigationRules.IsKnownPageKey(SettingsNavigationRules.LegacyBarsPageKey),
            "旧页面键 Bars 不应再作为现行一级页面键");
        Check(SettingsNavigationRules.IsModuleSubViewKey(SettingsNavigationRules.DockPageKey)
                && SettingsNavigationRules.IsModuleSubViewKey(SettingsNavigationRules.TopBarPageKey)
                && SettingsNavigationRules.IsModuleSubViewKey(SettingsNavigationRules.TaskbarPageKey)
                && SettingsNavigationRules.IsModuleSubViewKey(SettingsNavigationRules.LauncherPageKey)
                && SettingsNavigationRules.IsModuleSubViewKey(SettingsNavigationRules.ComponentsPageKey)
                && SettingsNavigationRules.IsModuleSubViewKey(SettingsNavigationRules.DisplaysPageKey),
            "6 个单层模块子页键必须被 IsModuleSubViewKey 识别");

        // 2. 页面键规范化：旧模块键归口 Modules，旧诊断键归口 General，未知键回退 Scheme。
        Check(SettingsNavigationRules.NormalizePageKey(null) == SettingsNavigationRules.SchemePageKey
                && SettingsNavigationRules.NormalizePageKey("") == SettingsNavigationRules.SchemePageKey
                && SettingsNavigationRules.NormalizePageKey("   ") == SettingsNavigationRules.SchemePageKey
                && SettingsNavigationRules.NormalizePageKey("UnknownPage") == SettingsNavigationRules.SchemePageKey,
            "空值或未知页面键必须回退到首页 Scheme");

        Check(SettingsNavigationRules.NormalizePageKey("Bars") == SettingsNavigationRules.ModulesPageKey
                && SettingsNavigationRules.NormalizePageKey("Dock") == SettingsNavigationRules.ModulesPageKey
                && SettingsNavigationRules.NormalizePageKey("TopBar") == SettingsNavigationRules.ModulesPageKey
                && SettingsNavigationRules.NormalizePageKey("Taskbar") == SettingsNavigationRules.ModulesPageKey
                && SettingsNavigationRules.NormalizePageKey("Components") == SettingsNavigationRules.ModulesPageKey
                && SettingsNavigationRules.NormalizePageKey("Displays") == SettingsNavigationRules.ModulesPageKey,
            "旧模块页面键必须平滑归一化到 Modules");
        Check(SettingsNavigationRules.NormalizePageKey("Diagnostics") == SettingsNavigationRules.GeneralPageKey,
            "旧诊断反馈页面键必须平滑归一化到 General");

        foreach (var page in flatPages)
        {
            Check(SettingsNavigationRules.NormalizePageKey(page.PageKey) == page.PageKey,
                $"合法一级页面键 {page.PageKey} 规范化后应保持不变");
            Check(SettingsNavigationRules.NormalizePageKey(page.PageKey.ToLowerInvariant()) == page.PageKey,
                $"大小写不同的合法页面键 {page.PageKey} 应规范化为标准大小写");
        }

        // 3. 路由与深链解析：旧深链全部精确映射到一级页 + 单层子页/分页标签。
        Check(SettingsNavigationRules.ResolveRoute("Bars") == new SettingsRoute("Modules", "Dock", null),
            "旧入口 Bars 应直达桌面模块下的 Dock 子页");
        Check(SettingsNavigationRules.ResolveRoute("Dock") == new SettingsRoute("Modules", "Dock", null)
                && SettingsNavigationRules.ResolveRoute("TopBar") == new SettingsRoute("Modules", "TopBar", null)
                && SettingsNavigationRules.ResolveRoute("Taskbar") == new SettingsRoute("Modules", "Taskbar", null)
                && SettingsNavigationRules.ResolveRoute("Launcher") == new SettingsRoute("Modules", "Launcher", null)
                && SettingsNavigationRules.ResolveRoute("Components") == new SettingsRoute("Modules", "Components", null)
                && SettingsNavigationRules.ResolveRoute("Displays") == new SettingsRoute("Modules", "Displays", null),
            "各模块深链应直达 Modules 下的对应单层子页");
        Check(SettingsNavigationRules.ResolveRoute("TopBar", topBarAvailable: false)
                == new SettingsRoute("Modules", "Dock", null),
            "顶部信息条不可用时 TopBar 深链应回退到 Dock 子页");
        Check(SettingsNavigationRules.ResolveRoute("Layout") == new SettingsRoute("Appearance", null, "Layout")
                && SettingsNavigationRules.ResolveRoute("Theme") == new SettingsRoute("Appearance", null, "Layout")
                && SettingsNavigationRules.ResolveRoute("CleanDesktop") == new SettingsRoute("Scheme", null, "CleanDesktop")
                && SettingsNavigationRules.ResolveRoute("Hotkeys") == new SettingsRoute("General", null, "Hotkeys")
                && SettingsNavigationRules.ResolveRoute("Diagnostics") == new SettingsRoute("General", null, "Diagnostics")
                && SettingsNavigationRules.ResolveRoute("Feedback") == new SettingsRoute("General", null, "Diagnostics")
                && SettingsNavigationRules.ResolveRoute("Backup") == new SettingsRoute("General", null, "Backup")
                && SettingsNavigationRules.ResolveRoute("Privacy") == new SettingsRoute("General", null, "Privacy")
                && SettingsNavigationRules.ResolveRoute("About") == new SettingsRoute("General", null, null),
            "全部既有与新增深链应准确落到目标页与分段标签");
        Check(SettingsNavigationRules.ResolveRoute("NoSuchPage") == new SettingsRoute("Scheme", null, null),
            "未知深链应安全回退首页 Scheme");

        // 4. 键盘上下/Home/End 跳过不可点击分隔线。
        bool[] sidebar = [true, true, true, false, true];
        Check(SettingsNavigationRules.FindNextSelectableIndex(sidebar, 2, +1) == 4,
            "从外观主题按向下应跳过分隔线落到通用设置");
        Check(SettingsNavigationRules.FindNextSelectableIndex(sidebar, 4, -1) == 2,
            "从通用设置按向上应跳过分隔线回到外观主题");
        Check(SettingsNavigationRules.FindNextSelectableIndex(sidebar, 0, -1) == 0,
            "首项按向上应停在首项");
        Check(SettingsNavigationRules.FindNextSelectableIndex(sidebar, 4, +1) == 4,
            "末项按向下应停在末项");
        Check(SettingsNavigationRules.FindEdgeSelectableIndex(sidebar, fromStart: true) == 0
                && SettingsNavigationRules.FindEdgeSelectableIndex(sidebar, fromStart: false) == 4,
            "Home/End 应分别落到首末可选导航项");

        // 5. 本地持久化 LastSettingsPage 迁移（旧键平滑归口且不进入主题包）。
        var tempDir = Path.Combine(Path.GetTempPath(), $"BingLan-nav-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new LocalStateStore(tempDir);
            var statePath = store.StatePath;

            File.WriteAllText(statePath, """{"SchemaVersion":57,"LastSettingsPage":"Bars"}""");
            Check(store.Load().LastSettingsPage == SettingsNavigationRules.ModulesPageKey,
                "旧持久化值 Bars 应迁移为 Modules");

            File.WriteAllText(statePath, """{"SchemaVersion":57,"LastSettingsPage":"Diagnostics"}""");
            Check(store.Load().LastSettingsPage == SettingsNavigationRules.GeneralPageKey,
                "旧持久化值 Diagnostics 应迁移为 General");

            File.WriteAllText(statePath, """{"SchemaVersion":57,"LastSettingsPage":"NonExistentPage"}""");
            Check(store.Load().LastSettingsPage == SettingsNavigationRules.SchemePageKey,
                "未知持久化页面键应回退到 Scheme");

            var validState = new AppState { LastSettingsPage = SettingsNavigationRules.ModulesPageKey };
            store.Save(validState);
            Check(store.Load().LastSettingsPage == SettingsNavigationRules.ModulesPageKey,
                "合法一级页面键保存重载后应保持不变");

            var theme = ThemeRules.Export(validState, "NavTest", new ThemeArea(0, 0, 1920, 1080), new Version(0, 3, 0));
            var themeJson = JsonSerializer.Serialize(theme);
            Check(!themeJson.Contains("LastSettingsPage", StringComparison.OrdinalIgnoreCase),
                "导出主题不得包含本机导航页记忆 LastSettingsPage");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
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
