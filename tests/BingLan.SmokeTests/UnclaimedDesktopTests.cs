using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;

namespace BingLan.SmokeTests;

internal static class UnclaimedDesktopTests
{
    public static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("BingLan-Unclaimed-");
        try
        {
            TestReconciliation(temp.FullName);
            TestMigration(Path.Combine(temp.FullName, "state"));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static void TestReconciliation(string temp)
    {
        var desktop = Directory.CreateDirectory(Path.Combine(temp, "desktop")).FullName;
        var common = Directory.CreateDirectory(Path.Combine(temp, "common")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(desktop, "new-folder")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "nested"));
        var keep = Path.Combine(common, "keep.txt");
        File.WriteAllText(keep, "original");
        File.WriteAllText(Path.Combine(desktop, "in-progress.crdownload"), "");
        var hidden = Path.Combine(desktop, "hidden.txt");
        File.WriteAllText(hidden, "");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var system = Path.Combine(common, "system.txt");
        File.WriteAllText(system, "");
        File.SetAttributes(system, FileAttributes.System);

        var view = new FileBoxState { IsUnclaimedDesktop = true, Title = UnclaimedDesktopRules.Title };
        var ordinary = new FileBoxState { CollectExtensions = [".pdf"], Title = UnclaimedDesktopRules.Title };
        FileBoxState[] boxes = [view, ordinary];
        DesktopEntrySnapshot Scan() => FileMappingService.ReadDesktopEntries([desktop, common]);
        DesktopDistribution Route(params string[] paths) => FileMappingService.DistributePreparedAutomatically(
            FileMappingService.PrepareAutomaticDesktopEntries(paths), boxes, boxes);
        void Refresh()
        {
            var (append, remove) = UnclaimedDesktopRules.Plan(view, Scan(), boxes);
            FileMappingService.RemoveGone(view, remove);
            FileMappingService.AddPrepared(view, append, explicitImport: false);
        }

        Assert(Route(folder).ByBox.Count == 0, "无匹配的新文件夹不应自动进普通盒");
        Refresh();
        Assert(view.Items.Select(item => item.Path).ToHashSet().SetEquals([folder, keep]),
            "未归类应包含两个桌面的可见直接子项，并跳过临时、隐藏、系统和嵌套项目");
        var folderId = view.Items.Single(item => item.Path == folder).Id;
        var keepId = view.Items.Single(item => item.Path == keep).Id;
        Assert(FileMappingService.Rename(view, keepId, "保留显示名"), "应可修改显示名称");
        FileMappingService.Sort(view, FileMappingSortMode.Name);
        var order = view.Items.OrderBy(item => item.Order).Select(item => item.Id).ToArray();
        Refresh();
        Assert(view.Items.OrderBy(item => item.Order).Select(item => item.Id).SequenceEqual(order), "对账应保留已有映射与顺序");

        ordinary.CollectFolders = true;
        Assert(Route(folder).ByBox[ordinary.Id].Single() == folder,
            "未归类中的映射不应阻止匹配的桌面事件进入普通盒");
        Assert(FileMappingService.Transfer(view, ordinary, folderId), "应可转移出未归类");
        Refresh();
        Assert(view.Items.Single().Id == keepId, "已转移项目应从未归类消失");
        Assert(FileMappingService.Remove(ordinary, folderId), "应可从普通盒移出");
        Assert(Route(folder).ByBox.Count == 0, "已排除的路径不应自动回到原盒");
        Refresh();
        Assert(view.Items[0].Title == "保留显示名" && view.Items[1].Path == folder,
            "移出的项目应回到未归类末尾，保留其他项目的显示名");

        var renamed = Path.Combine(desktop, "renamed");
        Directory.Move(folder, renamed);
        Refresh();
        Assert(view.Items[1].Path == renamed && FileMappingService.GetDisplayName(view.Items[1]) == "renamed",
            "重命名后应替换旧路径并显示新名称");
        Directory.Delete(renamed, recursive: true);
        Refresh();
        Assert(view.Items.Single().Id == keepId, "已删除的原文件夹应从未归类消失");

        var secondary = new FileBoxState { ScreenKey = "secondary" };
        FileMappingService.AddPrepared(secondary, [keep]);
        var claimed = UnclaimedDesktopRules.Plan(view, Scan(), [view, secondary]);
        Assert(claimed.Remove.ContainsKey(keepId), "其他屏幕盒子已映射的项目也应排除");

        // Model an attribute lookup failure for an enumerated entry in an otherwise readable root.
        var unreadable = Scan() with
        {
            Entries = [],
            UnreadableEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { keep }
        };
        var uncertain = UnclaimedDesktopRules.Plan(view, unreadable, boxes);
        Assert(uncertain.Remove.Count == 0 && uncertain.Append.Count == 0,
            "目录可读但项目属性无法确认时应保留已有映射");
        var claimedWhileUnreadable = UnclaimedDesktopRules.Plan(view, unreadable, [view, secondary]);
        Assert(claimedWhileUnreadable.Remove.ContainsKey(keepId), "已转入其他盒的项目仍应移除");
        var unmapped = UnclaimedDesktopRules.Plan(new FileBoxState(), unreadable, boxes);
        Assert(unmapped.Append.Count == 0, "属性无法确认时不应新增映射");

        var offline = Path.Combine(temp, "offline");
        Directory.Move(common, offline);
        Refresh();
        Assert(view.Items.Single().Id == keepId, "桌面根暂不可读时应保留映射");
        Directory.Move(offline, common);
        File.SetAttributes(keep, FileAttributes.Hidden);
        Refresh();
        Assert(view.Items.Count == 0, "桌面项目变为隐藏后应从未归类消失");
        File.SetAttributes(keep, FileAttributes.Normal);
        Refresh();

        var state = new AppState { CleanDesktopEnabled = true, FileBoxes = [view, ordinary] };
        Assert(UnclaimedDesktopRules.IsAutomationEffective(state) && !state.FileBoxAutomationEnabled,
            "隐藏图标时应使用有效开关，不应改写已保存的自动刷新开关");
        state.CleanDesktopEnabled = false;
        Assert(!UnclaimedDesktopRules.IsAutomationEffective(state), "关闭隐藏图标后应恢复原开关");
        state.FileBoxAutomationEnabled = true;
        Assert(UnclaimedDesktopRules.IsAutomationEffective(state), "原开关开启时应继续刷新");
        view.CollectExtensions = [".txt"];
        view.DesktopCategory = DesktopGroupCategory.Files;
        var distribution = FileMappingService.Distribute([keep], boxes);
        Assert(distribution.ByBox.Count == 0 && distribution.Unclaimed[DesktopGroupCategory.Files].Single() == keep,
            "关闭隐藏图标后未归类不应成为整理目标");
        Assert(File.ReadAllText(keep) == "original", "对账和转移应保留原文件");

        var package = ThemeRules.Export(state, "测试", new ThemeArea(0, 0, 1920, 1080), new Version(1, 0));
        using var theme = new MemoryStream();
        ThemeArchive.Write(theme, package);
        theme.Position = 0;
        using var archive = new System.IO.Compression.ZipArchive(theme);
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            Assert(!reader.ReadToEnd().Contains("keep.txt", StringComparison.OrdinalIgnoreCase),
                "主题包不应包含未归类项目的路径");
        }
    }

    private static void TestMigration(string path)
    {
        var store = new LocalStateStore(path);
        Directory.CreateDirectory(path);
        File.WriteAllText(store.StatePath, """
            { "SchemaVersion": 70, "CleanDesktopEnabled": true, "FileBoxAutomationEnabled": false,
              "FileBoxes": [
                { "Title": "未归类", "CollectFolders": true },
                { "Title": "旧版文档", "IsUnclaimedDesktop": true, "CollectExtensions": [".pdf"] }
              ] }
            """);

        var state = store.Load();
        Assert(state.SchemaVersion == AppState.CurrentSchemaVersion && state.CleanDesktopEnabled && !state.FileBoxAutomationEnabled,
            "版本 70 应向前迁移并保留隐藏图标和自动刷新设置");
        Assert(state.FileBoxes[0] is { Title: "未归类", IsUnclaimedDesktop: false, CollectFolders: true },
            "旧版未设置标记的同名用户盒应保留为普通收纳盒");
        Assert(state.FileBoxes[1] is { Title: "旧版文档", IsUnclaimedDesktop: false }
            && state.FileBoxes[1].CollectExtensions.SequenceEqual([".pdf"]),
            "旧版配置中的新标记应清除，保留普通盒标题和收纳规则");

        var view = new FileBoxState
        {
            IsUnclaimedDesktop = true, Title = "旧标题", CollectFolders = true,
            CollectExtensions = [".txt"], GroupId = Guid.NewGuid(), IsActiveTab = true,
            DesktopCategory = DesktopGroupCategory.Folders, IsHidden = true,
            Placement = new WindowPlacement { Left = 155, Top = 85, Width = 400, Height = 280 }
        };
        state.FileBoxes.Add(view);
        state.FileBoxes.Add(new FileBoxState { IsUnclaimedDesktop = true, ScreenKey = "secondary" });
        state.CleanDesktopEnabled = false;
        store.Save(state);
        var restored = store.Load().FileBoxes.Single(box => box.IsUnclaimedDesktop);
        Assert(restored.Id == view.Id && restored.Title == UnclaimedDesktopRules.Title
            && restored.ScreenKey is null && restored.GroupId is null && !restored.IsActiveTab
            && !restored.CollectFolders && restored.CollectExtensions.Count == 0
            && restored.DesktopCategory == DesktopGroupCategory.None && !restored.IsHidden
            && restored.Placement.Left == 155 && restored.Placement.Width == 400,
            "保存后应保留唯一的主屏视图和布局，并清除分类、组合和单卡隐藏设置");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
