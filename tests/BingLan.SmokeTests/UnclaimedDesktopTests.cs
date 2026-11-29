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
            TestDisplayModes(Path.Combine(temp.FullName, "modes"));
            TestTargetAppendTitles(temp.FullName);
            TestOneBoxPerFile(Path.Combine(temp.FullName, "one-box"));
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

        state.UnclaimedDesktopDismissedPaths = [Path.Combine(desktop, "dismissed-private.txt")];
        var package = ThemeRules.Export(state, "测试", new ThemeArea(0, 0, 1920, 1080), new Version(1, 0));
        using var theme = new MemoryStream();
        ThemeArchive.Write(theme, package);
        theme.Position = 0;
        using var archive = new System.IO.Compression.ZipArchive(theme);
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            var content = reader.ReadToEnd();
            Assert(!content.Contains("keep.txt", StringComparison.OrdinalIgnoreCase)
                && !content.Contains("dismissed-private.txt", StringComparison.OrdinalIgnoreCase)
                && !content.Contains("UnclaimedDesktop", StringComparison.OrdinalIgnoreCase),
                "主题包不应包含未归类项目、隐藏路径或显示设置");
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

    private static void TestDisplayModes(string dataDirectory)
    {
        var desktop = Directory.CreateDirectory(Path.Combine(dataDirectory, "desktop")).FullName;
        var store = new LocalStateStore(Path.Combine(dataDirectory, "settings"));
        Directory.CreateDirectory(Path.GetDirectoryName(store.StatePath)!);
        var original = Path.Combine(desktop, "old.txt");
        var newcomer = Path.Combine(desktop, "new.txt");
        File.WriteAllText(original, "contents");
        var view = new FileBoxState
        {
            IsUnclaimedDesktop = true, IsCollapsed = true, ExpandedHeight = 332,
            EdgeDockSide = FileBoxEdgeDockSide.Left, EdgeDockOffsetDip = 148,
            Placement = new WindowPlacement { Left = 155, Top = 85, Width = 400, Height = 45 }
        };
        FileMappingService.AddPrepared(view, [original]);
        var originalMapping = view.Items.Single().Id;

        Assert(new AppState() is { UnclaimedDesktopMode: UnclaimedDesktopMode.ShowOnNewItems,
            UnclaimedDesktopTargetBoxId: null, UnclaimedDesktopDismissedPaths.Count: 0 },
            "新状态默认有新文件时显示，且未配置目标和隐藏记录");
        var legacy = new AppState
        {
            SchemaVersion = 72, CleanDesktopEnabled = true, FileBoxes = [view],
            UnclaimedDesktopMode = UnclaimedDesktopMode.Hidden,
            UnclaimedDesktopTargetBoxId = Guid.NewGuid(), UnclaimedDesktopDismissedPaths = [original]
        };
        File.WriteAllText(store.StatePath, System.Text.Json.JsonSerializer.Serialize(legacy));
        var state = store.Load();
        view = state.FileBoxes.Single();
        Assert(state.SchemaVersion == AppState.CurrentSchemaVersion
            && state.UnclaimedDesktopMode == UnclaimedDesktopMode.ShowOnNewItems
            && state.UnclaimedDesktopTargetBoxId is null && state.UnclaimedDesktopDismissedPaths.Count == 0
            && view.Id == legacy.FileBoxes.Single().Id && view.Items.Single().Id == originalMapping
            && view is { IsCollapsed: true, ExpandedHeight: 332, Placement.Left: 155, Placement.Top: 85,
                EdgeDockSide: FileBoxEdgeDockSide.Left, EdgeDockOffsetDip: 148 },
            "版本 72 应迁移偏好，保留盒子标识、映射和布局");

        void Reconcile()
        {
            var entries = FileMappingService.ReadDesktopEntries([desktop]);
            if (UnclaimedDesktopRules.FindTarget(state) is { } target)
            {
                foreach (var (boxId, paths) in UnclaimedDesktopRules.PlanRoute(view,
                    FileMappingService.PrepareAutomaticDesktopEntries(entries.Entries), state.FileBoxes, target))
                {
                    UnclaimedDesktopRules.AppendToTarget(view, state.FileBoxes.Single(box => box.Id == boxId), paths);
                }
            }
            var (append, remove) = UnclaimedDesktopRules.Plan(view, entries, state.FileBoxes);
            FileMappingService.RemoveGone(view, remove);
            FileMappingService.AddPrepared(view, append, explicitImport: false);
            UnclaimedDesktopRules.PruneDismissedPaths(state, view);
        }

        Assert(!UnclaimedDesktopRules.ShouldShowWindow(state, new FileBoxState()), "空盒不可见");
        Assert(UnclaimedDesktopRules.ShouldShowWindow(state, view), "默认显示未隐藏的项目");
        UnclaimedDesktopRules.Dismiss(state, view);
        state.UnclaimedDesktopDismissedPaths.AddRange([" ", original.ToUpperInvariant(), null!]);
        store.Save(state);
        state = store.Load();
        view = state.FileBoxes.Single();
        Reconcile();
        Assert(state.UnclaimedDesktopDismissedPaths.SequenceEqual([original])
            && UnclaimedDesktopRules.IsTemporarilyHidden(state, view),
            "重启后保留隐藏记录，清除空白并忽略路径大小写去重");

        File.WriteAllText(newcomer, "new");
        Reconcile();
        Assert(UnclaimedDesktopRules.ShouldShowWindow(state, view)
            && view.Items.Select(item => item.Path).ToHashSet().SetEquals([original, newcomer]),
            "新项目唤回整个盒子");
        UnclaimedDesktopRules.Dismiss(state, view);
        File.Delete(original);
        Reconcile();
        Assert(state.UnclaimedDesktopDismissedPaths.SequenceEqual([newcomer])
            && !UnclaimedDesktopRules.ShouldShowWindow(state, view), "删除后清掉对应隐藏记录");
        File.WriteAllText(original, "recreated");
        Reconcile();
        Assert(UnclaimedDesktopRules.ShouldShowWindow(state, view), "同路径重建应唤回");
        UnclaimedDesktopRules.Dismiss(state, view);
        File.Delete(original);
        File.WriteAllText(original, "recreated");
        Reconcile();
        Assert(UnclaimedDesktopRules.IsTemporarilyHidden(state, view),
            "保存时先删后写不应让已暂时隐藏的项目唤回盒子");

        var targetBox = new FileBoxState { GroupId = Guid.NewGuid(), AutoCollectExcludedPaths = [newcomer] };
        var claimedBox = new FileBoxState { GroupId = targetBox.GroupId };
        var onOtherScreen = new FileBoxState { ScreenKey = "secondary" };
        state.FileBoxes.AddRange([targetBox, claimedBox, onOtherScreen]);
        Assert(UnclaimedDesktopRules.EligibleTargets(state.FileBoxes).SequenceEqual([targetBox, claimedBox]),
            "组合标签页可作目标，只列主屏普通盒");
        var alreadyMapped = Path.Combine(desktop, "claimed.txt");
        File.WriteAllText(alreadyMapped, "");
        FileMappingService.AddPrepared(onOtherScreen, [alreadyMapped]);

        UnclaimedDesktopRules.SetPreference(state, UnclaimedDesktopMode.RouteToBox, targetBox.Id);
        Assert(state.UnclaimedDesktopDismissedPaths.Count == 0, "切换模式清除隐藏记录");
        Reconcile();
        Assert(targetBox.Items.Single().Path == original && view.Items.Single().Path == newcomer
            && UnclaimedDesktopRules.ShouldShowWindow(state, view), "分配未认领项目，排除项目回到未归类");
        UnclaimedDesktopRules.Dismiss(state, view);
        Reconcile();
        Assert(UnclaimedDesktopRules.IsTemporarilyHidden(state, view), "排除项目适用暂时隐藏");
        Assert(FileMappingService.Transfer(view, targetBox, view.Items.Single().Id)
            && targetBox.AutoCollectExcludedPaths.Count == 0, "手动放回目标盒解除排除");
        Reconcile();

        var documents = new FileBoxState { CollectExtensions = [".pdf"] };
        state.FileBoxes.Add(documents);
        var report = Path.Combine(desktop, "report.pdf");
        var note = Path.Combine(desktop, "note.md");
        File.WriteAllText(report, "");
        File.WriteAllText(note, "");
        Reconcile();
        Assert(documents.Items.Single().Path == report && targetBox.Items.Any(item => item.Path == note)
            && targetBox.Items.All(item => item.Path != report),
            "指定盒模式下匹配收纳类型的项目进对应盒，其余进指定盒");
        File.Delete(report);
        File.Delete(note);
        FileMappingService.Remove(targetBox, targetBox.Items.Single(item => item.Path == note).Id);
        documents.Items.Clear();
        state.FileBoxes.Remove(documents);
        Reconcile();

        UnclaimedDesktopRules.SetPreference(state, UnclaimedDesktopMode.Hidden, null);
        var hidden = Path.Combine(desktop, "tracked.txt");
        File.WriteAllText(hidden, "");
        Reconcile();
        Assert(view.Items.Single().Path == hidden && !UnclaimedDesktopRules.ShouldShowWindow(state, view)
            && !UnclaimedDesktopRules.IsTemporarilyHidden(state, view) && targetBox.Items.Count == 2,
            "不显示模式持续跟踪，已转入目标的映射保留");
        Assert(File.ReadAllText(original) == "recreated", "分配只增加映射");

        UnclaimedDesktopRules.SetPreference(state, UnclaimedDesktopMode.RouteToBox, targetBox.Id);
        state.FileBoxes.Remove(targetBox);
        Assert(UnclaimedDesktopRules.NormalizePreference(state)
            && state.UnclaimedDesktopMode == UnclaimedDesktopMode.ShowOnNewItems
            && state.UnclaimedDesktopTargetBoxId is null, "删除目标盒后回到默认项");
        foreach (var invalidTarget in new[] { view, onOtherScreen })
        {
            UnclaimedDesktopRules.SetPreference(state, UnclaimedDesktopMode.RouteToBox, invalidTarget.Id);
            Assert(UnclaimedDesktopRules.NormalizePreference(state) && UnclaimedDesktopRules.FindTarget(state) is null,
                "未归类与副屏盒不可设为目标");
        }
        state.UnclaimedDesktopMode = (UnclaimedDesktopMode)99;
        store.Save(state);
        Assert(store.Load().UnclaimedDesktopMode == UnclaimedDesktopMode.ShowOnNewItems, "非法枚举值回到默认项");
    }

    private static void TestOneBoxPerFile(string root)
    {
        var desktop = Directory.CreateDirectory(root).FullName;
        var placed = Path.Combine(desktop, "placed.pdf");
        var loose = Path.Combine(desktop, "loose.pdf");
        File.WriteAllText(placed, "placed");
        File.WriteAllText(loose, "loose");
        var category = new FileBoxState { Title = "文件", DesktopCategory = DesktopGroupCategory.Files };
        var mine = new FileBoxState { Title = "手工" };
        var view = new FileBoxState { IsUnclaimedDesktop = true };
        FileMappingService.AddPrepared(mine, [placed]);
        FileMappingService.AddPrepared(view, [loose]);
        FileBoxState[] boxes = [category, mine, view];

        var organised = FileMappingService.Distribute([placed.ToUpperInvariant(), loose], boxes);
        Assert(organised.ByBox.Single().Value.Single() == loose && organised.Unclaimed.Count == 0,
            "整理只分配还没进任何盒子的项目，未归类视图不算归属");
        var elsewhere = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { loose };
        Assert(FileMappingService.Distribute([loose], [category], elsewhere).ByBox.Count == 0,
            "其他屏幕盒子里的项目也不再分配");

        // Adding by hand moves the item and keeps its custom name.
        mine.Items.Single().Title = "我的名称";
        var other = new FileBoxState { Title = "另一个" };
        FileMappingService.AddPrepared(other, [placed]);
        var released = FileMappingService.ReleaseFromOtherBoxes([category, mine, view, other], other,
            other.Items.ToList());
        Assert(released.Single() == mine && mine.Items.Count == 0
            && other.Items.Single().Title == "我的名称"
            && mine.AutoCollectExcludedPaths.Contains(placed, StringComparer.OrdinalIgnoreCase)
            && view.Items.Count == 1, "手动添加应从原盒移走并保留名称，未归类视图由扫描维护");

        FileMappingService.AddPrepared(category, [placed]);
        var duplicate = FileMappingService.FindDuplicates([category, other, view]).Single();
        Assert(duplicate.Keep == other && duplicate.Others.Single() == category && duplicate.SuggestRemove,
            "整理产生的重复应保留手工盒里的一份并默认清理分类盒");
        var copyBox = new FileBoxState { Title = "复制到这里" };
        FileMappingService.AddPrepared(copyBox, [placed]);
        Assert(!FileMappingService.FindDuplicates([other, copyBox]).Single().SuggestRemove,
            "两个手工盒之间的重复默认不清理");
        Assert(FileMappingService.RemoveDuplicates([duplicate]) == 1 && category.Items.Count == 0
            && other.Items.Count == 1 && File.ReadAllText(placed) == "placed",
            "清理只删除多余映射，不改原文件");
        FileMappingService.AddPrepared(category, [placed]);
        var stale = FileMappingService.FindDuplicates([category, other]).Single();
        other.Items.Clear();
        Assert(FileMappingService.RemoveDuplicates([stale]) == 0 && category.Items.Count == 1,
            "要保留的一份已被移走时不再删除剩下的映射");
    }

    private static void TestTargetAppendTitles(string root)
    {
        var existing = new FileMappingState { Path = Path.Combine(root, "existing.txt"), Title = "目标里的名称", Order = 100 };
        var target = new FileBoxState { Items = [existing] };
        var named = new FileMappingState { Path = Path.Combine(root, "named.txt"), Title = "未归类里的名称" };
        var plain = Path.Combine(root, "plain.txt");
        var view = new FileBoxState { Items = [named] };

        Assert(UnclaimedDesktopRules.AppendToTarget(view, target, [named.Path, plain]) == 2
            && target.Items.Last().Id == existing.Id && existing.Title == "目标里的名称"
            && target.Items.Single(item => item.Path == named.Path).Title == named.Title
            && FileMappingService.GetDisplayName(target.Items.Single(item => item.Path == plain)) == "plain.txt",
            "追加并重排后，旧映射保留名称，转入项继承自定义名称，新文件使用文件名");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
