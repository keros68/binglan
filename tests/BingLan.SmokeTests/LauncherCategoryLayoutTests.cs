using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;

namespace BingLan.SmokeTests;

internal static class LauncherCategoryLayoutTests
{
    internal static void Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "BingLan-Verify", "categories-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new LocalStateStore(directory);
            // v83 writes known preferences and preserves the newer category data as JSON extension data.
            File.WriteAllText(store.StatePath, """
                {"SchemaVersion":83,"LauncherAppCategoryOverrides":{"changed":7,"alias":7},
                 "LauncherPreferences":{"Categories":{"Items":[
                    {"Name":"AI_Tools","Id":"e78e2c78-aafd-412b-8837-7ea1db7082ef"},
                    {"BuiltIn":1,"Name":"办公学习","Removed":true},
                    {"BuiltIn":6,"Name":"编程工具"}],
                  "CustomAssignments":{"p":"e78e2c78-aafd-412b-8837-7ea1db7082ef",
                    "changed":"e78e2c78-aafd-412b-8837-7ea1db7082ef","merged":"e78e2c78-aafd-412b-8837-7ea1db7082ef"}}}}
                """);
            var restored = store.Load();
            var kept = restored.LauncherPreferences.Categories;
            Check(kept.Active.First().Name == "AI_Tools" && kept.CustomAssignments["p"] == kept.Active.First().Id
                && !kept.Active.Any(item => item.BuiltIn == LauncherAppCategory.Office)
                && kept.Active.Any(item => item.BuiltIn == LauncherAppCategory.Development && item.Name == "编程工具"),
                "回退旧版保存后再升级应保留自建分类、顺序、手动归属、改名和删除记录");
            var resolved = kept.Resolve([
                ("changed", ["changed"], LauncherAppCategory.Unclassified),
                ("merged", ["merged", "alias"], LauncherAppCategory.Unclassified),
                ("p", ["p"], LauncherAppCategory.Unclassified)
            ], restored.LauncherAppCategoryOverrides, new HashSet<string>(), false);
            Check(!kept.CustomAssignments.ContainsKey("changed") && resolved["changed"].BuiltIn == LauncherAppCategory.Games
                && resolved["merged"].BuiltIn == LauncherAppCategory.Games && resolved["p"].Id == kept.Active.First().Id,
                "旧版新选的内置类别应优先于保留的自建归属，包括同一应用合并的别名");
            var deleted = store.Load();
            var categories = deleted.LauncherPreferences.Categories;
            Check(categories.Remove(categories.Active.First(), deleted.LauncherAppCategoryOverrides), "应能直接删除自建分类");
            store.Save(deleted);
            deleted = store.Load();
            categories = deleted.LauncherPreferences.Categories;
            var afterDelete = categories.Resolve([
                ("merged", ["merged", "alias"], LauncherAppCategory.Unclassified),
                ("p", ["p"], LauncherAppCategory.Unclassified)
            ], deleted.LauncherAppCategoryOverrides, new HashSet<string> { "p" }, false);
            Check(afterDelete["merged"].BuiltIn == LauncherAppCategory.Games
                && afterDelete["p"].BuiltIn == LauncherAppCategory.Unclassified,
                "直接删除自建分类并重启后，已通过别名改到游戏的应用应留在游戏，原成员归入其他应用");
            var replacement = categories.SaveName(null, "新分类")!;
            categories.Assign("second-entry", ["second-entry"], replacement, deleted.LauncherAppCategoryOverrides);
            var combined = new (string Key, IReadOnlyList<string> Aliases, LauncherAppCategory Automatic)[]
            {
                ("p", ["p", "second-entry"], LauncherAppCategory.Unclassified)
            };
            var variants = new HashSet<string> { "p" };
            Check(categories.Resolve(combined, deleted.LauncherAppCategoryOverrides, variants, false)["p"] == replacement,
                "后合并的自建归属应优先于删除分类产生的其他应用记录");
            categories.Assign("p", combined[0].Aliases, null, deleted.LauncherAppCategoryOverrides);
            Check(categories.Resolve(combined, deleted.LauncherAppCategoryOverrides, variants, false)["p"].BuiltIn
                == LauncherAppCategory.Auxiliary, "恢复自动分类应清理合并应用的全部归类记录");
            Check(kept.Assign("merged", ["merged", "alias"], kept.Active.First(), restored.LauncherAppCategoryOverrides)
                && !restored.LauncherAppCategoryOverrides.ContainsKey("alias"), "升级后仍能重新指定自建分类");
            kept.Remove(kept.Active.First(), restored.LauncherAppCategoryOverrides);
            Check(restored.LauncherAppCategoryOverrides["changed"] == LauncherAppCategory.Games,
                "删除自建分类不能覆盖旧版中已更改的归属");
            var protectedItems = new LauncherCategoryLayout();
            var valid = protectedItems.SaveName(null, "项目资料")!;
            protectedItems.CustomAssignments["example"] = valid.Id;
            protectedItems.Items.RemoveAll(item => item.BuiltIn == LauncherAppCategory.Unclassified);
            protectedItems.Items.Insert(0, new(LauncherAppCategory.Unclassified, valid.Name));
            protectedItems.Normalize();
            Check(protectedItems.Active.Contains(valid) && protectedItems.CustomAssignments["example"] == valid.Id
                && protectedItems.Active.First().Name == "其他应用", "受保护分类的异常名称不能挤掉合法的自建分类或归属");
            File.WriteAllText(store.StatePath, """
                {"SchemaVersion":83,"LauncherAppCategoryOverrides":{"old":1},
                 "LauncherPreferences":{"HiddenAppKeys":["hidden"],"HideSystemToolsInOverview":true,
                    "Resident":{"SelectedGroup":"cat:Office"}}}
                """);
            var state = store.Load();
            var prefs = state.LauncherPreferences;
            var overrides = state.LauncherAppCategoryOverrides;
            var layout = prefs.Categories;
            Check(state.SchemaVersion == AppState.CurrentSchemaVersion && prefs.HideSystemToolsInOverview
                && prefs.HiddenAppKeys.SequenceEqual(["hidden"]) && prefs.Resident.SelectedGroup == "cat:Office"
                && overrides["old"] == LauncherAppCategory.Office, "升级应保留隐藏范围、常驻选择与手动归类");
            Check(layout.Active.Select(item => item.BuiltIn!.Value).SequenceEqual(LauncherAppCategoryRules.OrderedCategories),
                "旧配置应沿用内置顺序");
            var apps = new (string, IReadOnlyList<string>, LauncherAppCategory)[]
            {
                ("first", ["first", "old"], LauncherAppCategory.Games),
                ("second", ["second"], LauncherAppCategory.Office),
                ("third", ["third"], LauncherAppCategory.Office),
                ("fourth", ["fourth"], LauncherAppCategory.Office),
                ("variant", ["variant"], LauncherAppCategory.Unclassified)
            };
            Dictionary<string, LauncherCategory> Resolve() =>
                layout.Resolve(apps, overrides, new HashSet<string> { "variant" }, prefs.HideSystemToolsInOverview);
            var office = Resolve()["first"];
            Check(office.Key == "cat:Office" && Resolve()["variant"].BuiltIn == LauncherAppCategory.Auxiliary,
                "合并入口的手动归类和辅助入口规则应保留");
            var renamed = layout.SaveName(office, "  项目办公  ")!;
            var staleOverrides = new Dictionary<string, LauncherAppCategory>();
            Check(layout.Assign("app", ["app"], office, staleOverrides) && staleOverrides["app"] == LauncherAppCategory.Office,
                "改名后的旧菜单应按稳定标识归类");
            Check(renamed.Key == office.Key && Resolve()["second"].Name == "项目办公", "改名不能改变分类身份");
            var custom = layout.SaveName(null, "Personal Tools")!;
            Check(layout.SaveName(null, "personal tools") is null && layout.SaveName(null, "办公学习") is null
                && layout.SaveName(custom, "  ") is null && layout.SaveName(null, new string('a', 33)) is null,
                "重名、保留名称、空名称和超长名称应拒绝");
            Check(layout.Move(custom, renamed) && layout.Active.First() == custom, "自建分类可排在内置分类前");
            Check(layout.Assign("first", ["first", "old"], custom, overrides)
                && !overrides.ContainsKey("old") && Resolve()["first"] == custom, "归类应处理合并项的全部标识");
            var hidden = new HashSet<string>(StringComparer.Ordinal) { "first", "second" };
            var visible = layout.Resolve(apps, overrides, new HashSet<string>(), false, hidden);
            Check(visible["first"] == custom && visible["second"] == renamed
                && visible["third"].BuiltIn == LauncherAppCategory.Unclassified,
                "已隐藏应用应显示自建分类和改名结果，且不计入可见分类的折叠门槛");
            overrides["second"] = LauncherAppCategory.Office;
            Check(layout.Remove(renamed, overrides) && Resolve()["second"].BuiltIn == LauncherAppCategory.Unclassified
                && Resolve()["third"].BuiltIn == LauncherAppCategory.Unclassified
                && layout.Active.All(item => item.BuiltIn != LauncherAppCategory.Office),
                "删除内置分类应将手动和自动归类的应用留在其他应用");
            var other = Resolve()["second"];
            Check(layout.Resolve(apps, overrides, new HashSet<string>(), false, hidden)["second"] == other,
                "已隐藏应用不能显示已删除的分类");
            var invalid = new Dictionary<string, LauncherAppCategory> { ["third"] = (LauncherAppCategory)999 };
            Check(layout.Resolve(apps, invalid, new HashSet<string>(), false)["third"] == other,
                "未知分类值不能导致目录渲染失败");
            Check(!layout.Remove(other, overrides) && !layout.Remove(Resolve()["variant"], overrides)
                && layout.SaveName(other, "不可改") is null, "其他应用和辅助入口应保留");
            prefs.Resident.SelectedGroup = custom.Key;
            store.Save(state);
            state = new LocalStateStore(directory).Load();
            prefs = state.LauncherPreferences;
            layout = prefs.Categories;
            overrides = state.LauncherAppCategoryOverrides;
            Check(layout.Active.First() == custom && prefs.Resident.SelectedGroup == custom.Key
                && Resolve()["first"] == custom && Resolve()["third"] == other, "重启后应保留顺序、归属和删除状态");
            var package = ThemeRules.Export(state, "CategoryPrivacy", new ThemeArea(0, 0, 1920, 1080), new Version(1, 0));
            var json = JsonSerializer.Serialize(package);
            Check(!json.Contains(custom.Name) && !json.Contains(custom.Id.ToString()) && !json.Contains("CustomAssignments"),
                "主题包不能包含分类名、分类标识或应用关联");
            layout.RestoreDefaults();
            Check(Resolve()["first"] == custom && Resolve()["second"] == office
                && layout.Active.First() == office && overrides["second"] == LauncherAppCategory.Office,
                "恢复默认应保留自建分类与人工选择");
            Check(layout.Remove(custom, overrides) && Resolve()["first"] == other && layout.CustomAssignments.Count == 0,
                "删除自建分类后成员应归到其他应用");
            Check(!layout.Assign("first", ["first"], custom, overrides) && Resolve()["first"] == other,
                "旧菜单不能将成员移回已删分类");
            layout.Assign("first", ["first"], null, overrides);
            Check(!overrides.ContainsKey("first") && !layout.OtherFallbackKeys.Contains("first"),
                "恢复自动分类应清掉人工选择和删除分类产生的其他应用记录");
            var tools = layout.Active.Single(item => item.BuiltIn == LauncherAppCategory.SystemTools);
            var toolApps = new (string, IReadOnlyList<string>, LauncherAppCategory)[]
            {
                ("tool", ["tool"], LauncherAppCategory.SystemTools)
            };
            Check(layout.Remove(tools, overrides)
                && layout.Resolve(toolApps, overrides, new HashSet<string>(), hideSystemTools: true)["tool"].BuiltIn == LauncherAppCategory.SystemTools
                && layout.Resolve(toolApps, overrides, new HashSet<string>(), hideSystemTools: false)["tool"] == other,
                "删除系统工具分类不能让隐藏的应用通过小类折叠出现在总览，关闭隐藏后应归入其他应用");
            layout.Items.AddRange([null!, office, new(null, "无标识"), new((LauncherAppCategory)999, "未知")]);
            layout.CustomAssignments["dangling"] = Guid.NewGuid();
            layout.Normalize();
            Check(layout.Items.Count == LauncherAppCategoryRules.OrderedCategories.Length && layout.CustomAssignments.Count == 0,
                "异常记录应被清理，不能重复生成分类");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
