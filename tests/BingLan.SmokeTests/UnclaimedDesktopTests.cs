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
            TestFolderDrop(Path.Combine(temp.FullName, "folder-drop"));
            TestMigration(Path.Combine(temp.FullName, "state"));
            TestDisplayPreference(Path.Combine(temp.FullName, "display"));
            TestBatchCommitAndRelink(Path.Combine(temp.FullName, "batch"));
            TestOneBoxPerFile(Path.Combine(temp.FullName, "one-box"));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static void TestFolderDrop(string desktop)
    {
        var folder = Directory.CreateDirectory(Path.Combine(desktop, "资料")).FullName;
        var file = Path.Combine(desktop, "下载.txt");
        File.WriteAllText(file, "原件");
        var other = Path.Combine(desktop, "文件.pdf");
        File.WriteAllText(other, "第二份");
        var view = new FileBoxState { IsUnclaimedDesktop = true };
        void Refresh()
        {
            var (added, gone) = UnclaimedDesktopRules.Plan(view, FileMappingService.ReadDesktopEntries([desktop]), [view]);
            FileMappingService.RemoveGone(view, gone);
            FileMappingService.AddPrepared(view, added, explicitImport: false);
        }

        Assert(UnclaimedDesktopRules.IsFolderDropZone(35, 70)
            && !UnclaimedDesktopRules.IsFolderDropZone(7, 70)
            && !UnclaimedDesktopRules.IsFolderDropZone(26, 28)
            && !UnclaimedDesktopRules.IsFolderDropZone(0, 0), "只有中间区域能触发移入，边缘保留排序");
        Assert(UnclaimedDesktopRules.CanMoveIntoFolder(desktop, [file, other], folder), "多个桌面文件可一起移入文件夹");
        Assert(!UnclaimedDesktopRules.CanMoveIntoFolder(desktop, [file, folder], folder)
            && !UnclaimedDesktopRules.CanMoveIntoFolder(desktop, [file], other)
            && !UnclaimedDesktopRules.CanMoveIntoFolder(desktop, [], folder), "拒绝混选文件夹、空选择和非目录目标");
        Refresh();
        var folderId = view.Items.Single(item => item.Path == folder).Id;
        var inside = Path.Combine(folder, Path.GetFileName(file));
        File.Move(file, inside);
        Refresh();
        Assert(view.Items.Count == 2 && view.Items.All(item => item.Path != file)
            && !UnclaimedDesktopRules.CanMoveIntoFolder(desktop, [file], folder)
            && !UnclaimedDesktopRules.CanMoveIntoFolder(desktop, [inside], folder), "移动后失效和嵌套路径不能再次投放");
        File.Move(inside, file);
        Refresh();
        Assert(view.Items.Any(item => item.Path == file) && view.Items.Single(item => item.Path == folder).Id == folderId,
            "桌面撤销后文件应重新出现，保留已有文件夹映射");
        foreach (var name in new[] { "下载.crdownload", "目录.LNK", "网址.url" })
        {
            var excluded = Path.Combine(desktop, name);
            File.WriteAllText(excluded, "");
            Assert(!UnclaimedDesktopRules.CanMoveIntoFolder(desktop, [file, excluded], folder), "混选临时文件或快捷方式应整批拒绝");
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

        var state = new AppState
        {
            CleanDesktopEnabled = true,
            FileBoxAutomationEnabled = false,
            FileBoxes = [view, ordinary]
        };
        Assert(UnclaimedDesktopRules.ShouldWatchMappings(state)
            && UnclaimedDesktopRules.IsAutomationEffective(state)
            && !UnclaimedDesktopRules.ShouldAutoCollectIntoOrdinaryBoxes(state)
            && !state.FileBoxAutomationEnabled,
            "隐藏图标时应继续监听桌面刷新未归类，但不强制开启自动收纳到普通盒");
        state.CleanDesktopEnabled = false;
        Assert(!UnclaimedDesktopRules.ShouldWatchMappings(state)
            && !UnclaimedDesktopRules.ShouldAutoCollectIntoOrdinaryBoxes(state),
            "关闭隐藏图标后应停止监听并保持原开关");
        state.FileBoxAutomationEnabled = true;
        Assert(UnclaimedDesktopRules.ShouldWatchMappings(state)
            && UnclaimedDesktopRules.ShouldAutoCollectIntoOrdinaryBoxes(state),
            "显式开启自动刷新后应监听并自动收纳到普通盒");

        Assert(UnclaimedDesktopRules.ShouldUseFramelessIdleVisual(
            isUnclaimedDesktop: true, framelessEnabled: true, isHideWhenIdleEnabled: false,
            isEdgeDocked: false, isCollapsed: false, isHighContrast: false,
            isChromeRevealed: false, isInteractionActive: false, isDraggingOrResizing: false,
            isWidgetSelected: false, isKeyboardFocusWithin: false, isPeekRevealed: false,
            isSettingsRevealed: false),
            "未归类开启无底纹且空闲时应进入纯图标透明态");
        Assert(!UnclaimedDesktopRules.ShouldUseFramelessIdleVisual(
            isUnclaimedDesktop: false, framelessEnabled: true, isHideWhenIdleEnabled: false,
            isEdgeDocked: false, isCollapsed: false, isHighContrast: false,
            isChromeRevealed: false, isInteractionActive: false, isDraggingOrResizing: false,
            isWidgetSelected: false, isKeyboardFocusWithin: false, isPeekRevealed: false,
            isSettingsRevealed: false),
            "普通收纳盒不应进入未归类无底纹纯图标态");
        Assert(!UnclaimedDesktopRules.ShouldUseFramelessIdleVisual(
            isUnclaimedDesktop: true, framelessEnabled: true, isHideWhenIdleEnabled: false,
            isEdgeDocked: false, isCollapsed: false, isHighContrast: false,
            isChromeRevealed: true, isInteractionActive: false, isDraggingOrResizing: false,
            isWidgetSelected: false, isKeyboardFocusWithin: false, isPeekRevealed: false,
            isSettingsRevealed: false)
            && !UnclaimedDesktopRules.ShouldUseFramelessIdleVisual(
                isUnclaimedDesktop: true, framelessEnabled: true, isHideWhenIdleEnabled: false,
                isEdgeDocked: false, isCollapsed: false, isHighContrast: false,
                isChromeRevealed: false, isInteractionActive: true, isDraggingOrResizing: false,
                isWidgetSelected: false, isKeyboardFocusWithin: false, isPeekRevealed: false,
                isSettingsRevealed: false)
            && !UnclaimedDesktopRules.ShouldUseFramelessIdleVisual(
                isUnclaimedDesktop: true, framelessEnabled: true, isHideWhenIdleEnabled: false,
                isEdgeDocked: false, isCollapsed: false, isHighContrast: true,
                isChromeRevealed: false, isInteractionActive: false, isDraggingOrResizing: false,
                isWidgetSelected: false, isKeyboardFocusWithin: false, isPeekRevealed: false,
                isSettingsRevealed: false)
            && !UnclaimedDesktopRules.ShouldUseFramelessIdleVisual(
                isUnclaimedDesktop: true, framelessEnabled: true, isHideWhenIdleEnabled: true,
                isEdgeDocked: false, isCollapsed: false, isHighContrast: false,
                isChromeRevealed: false, isInteractionActive: false, isDraggingOrResizing: false,
                isWidgetSelected: false, isKeyboardFocusWithin: false, isPeekRevealed: false,
                isSettingsRevealed: false),
            "显形、交互、高对比度或整盒隐藏时应退出无底纹纯图标态");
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
            DesktopCategory = DesktopGroupCategory.Folders, IsHidden = true, HideWhenIdle = true,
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
            && restored.DesktopCategory == DesktopGroupCategory.None && !restored.IsHidden && !restored.HideWhenIdle
            && restored.Placement.Left == 155 && restored.Placement.Width == 400,
            "保存后应保留唯一的主屏视图和布局，并清除分类、组合和单卡隐藏设置");
    }

    private static void TestDisplayPreference(string dataDirectory)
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

        Assert(new AppState() is { UnclaimedDesktopEnabled: true, UnclaimedDesktopFrameless: true, UnclaimedDesktopDismissedPaths.Count: 0 },
            "新状态默认显示未归类文件且启用无底纹纯图标模式");
        var legacy = new AppState
        {
            SchemaVersion = 72, CleanDesktopEnabled = true, FileBoxes = [view],
            UnclaimedDesktopEnabled = false, UnclaimedDesktopDismissedPaths = [original]
        };
        File.WriteAllText(store.StatePath, System.Text.Json.JsonSerializer.Serialize(legacy));
        var state = store.Load();
        view = state.FileBoxes.Single();
        Assert(state.SchemaVersion == AppState.CurrentSchemaVersion
            && state.UnclaimedDesktopEnabled && state.UnclaimedDesktopDismissedPaths.Count == 0
            && view.Id == legacy.FileBoxes.Single().Id && view.Items.Single().Id == originalMapping
            && view is { IsCollapsed: true, ExpandedHeight: 332, Placement.Left: 155, Placement.Top: 85,
                EdgeDockSide: FileBoxEdgeDockSide.Left, EdgeDockOffsetDip: 148 },
            "版本 72 应迁移偏好，保留盒子标识、映射和布局");

        void Reconcile()
        {
            var entries = FileMappingService.ReadDesktopEntries([desktop]);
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
        Assert(UnclaimedDesktopRules.DescribeStatus(state, view).Short == "已暂时隐藏",
            "已暂时隐藏时设置里写明原因");
        UnclaimedDesktopRules.ClearDismissed(state);
        Assert(UnclaimedDesktopRules.DescribeStatus(state, view).Short == "显示中", "未隐藏时状态为显示中");
        Assert(UnclaimedDesktopRules.DescribeStatus(state, new FileBoxState()).Short == "暂无文件", "无文件时状态为暂无文件");
        state.UnclaimedDesktopEnabled = false;
        Assert(UnclaimedDesktopRules.DescribeStatus(state, view).Short == "已关闭", "关闭开关时状态为已关闭");
        state.CleanDesktopEnabled = false;
        Assert(UnclaimedDesktopRules.DescribeStatus(state, view).Short == "未启用", "未隐藏桌面图标时状态为未启用");
        state.CleanDesktopEnabled = true;
        state.UnclaimedDesktopEnabled = true;
        UnclaimedDesktopRules.Dismiss(state, view);

        var hintState = new AppState
        {
            FileBoxAutomationEnabled = false,
            FileBoxes = [new FileBoxState { CollectExtensions = [".xlsx"] }]
        };
        Assert(new AppState().FileBoxAutomationEnabled && !UnclaimedDesktopRules.ShouldShowAutoCollectHint(new AppState()),
            "新装默认开启自动归位且不弹升级提示");
        Assert(UnclaimedDesktopRules.ShouldShowAutoCollectHint(hintState), "仍关闭自动归位且有盒子能接收时提示一次");
        hintState.FileBoxAutoCollectHintShown = true;
        Assert(!UnclaimedDesktopRules.ShouldShowAutoCollectHint(hintState), "提示过或用户自己切换过就不再提示");
        hintState.FileBoxAutoCollectHintShown = false;
        hintState.FileBoxes = [new FileBoxState()];
        Assert(!UnclaimedDesktopRules.ShouldShowAutoCollectHint(hintState), "没有盒子设置收纳规则时不打扰");

        UnclaimedDesktopRules.SetEnabled(state, false);
        Assert(state.UnclaimedDesktopDismissedPaths.Count == 0, "切换开关清除暂时隐藏记录");
        var tracked = Path.Combine(desktop, "tracked.txt");
        File.WriteAllText(tracked, "tracked");
        Reconcile();
        Assert(view.Items.Any(item => item.Path == tracked) && !UnclaimedDesktopRules.ShouldShowWindow(state, view)
            && !UnclaimedDesktopRules.IsTemporarilyHidden(state, view), "关闭开关时仍在后台跟踪");
        store.Save(state);
        state = store.Load();
        view = state.FileBoxes.Single();
        Assert(!state.UnclaimedDesktopEnabled, "重启后保留关闭状态");
        UnclaimedDesktopRules.SetEnabled(state, true);
        Assert(UnclaimedDesktopRules.ShouldShowWindow(state, view), "重新开启时显示已跟踪的项目");
        UnclaimedDesktopRules.Dismiss(state, view);
        UnclaimedDesktopRules.ClearDismissed(state);
        Assert(UnclaimedDesktopRules.ShouldShowWindow(state, view), "现在显示清除暂时隐藏记录");

        File.WriteAllText(store.StatePath, """
            {"SchemaVersion":73,"UnclaimedDesktopMode":2,"unclaimedDesktopTargetBoxId":null,"FutureSetting":1}
            """);
        var preview = store.Load();
        Assert(preview.UnclaimedDesktopEnabled && preview.UnclaimedDesktopFrameless
            && preview.ExtensionData?.Keys.SequenceEqual(["FutureSetting"]) == true,
            "旧预览字段应清除，版本 73 迁移应默认开启无底纹模式并保留其他扩展字段");

        UnclaimedDesktopRules.SetFrameless(preview, false);
        store.Save(preview);
        Assert(!store.Load().UnclaimedDesktopFrameless, "关闭无底纹模式后重启应保留设置");

        File.WriteAllText(store.StatePath, """
            {"SchemaVersion":74,"CleanDesktopEnabled":true,"UnclaimedDesktopEnabled":false,"UnclaimedDesktopFrameless":false,"UnclaimedDesktopDismissedPaths":["C:\\demo\\a.txt"]}
            """);
        var upgradedFromV74 = store.Load();
        Assert(upgradedFromV74.SchemaVersion == AppState.CurrentSchemaVersion
            && upgradedFromV74.UnclaimedDesktopEnabled
            && upgradedFromV74.UnclaimedDesktopFrameless
            && upgradedFromV74.UnclaimedDesktopDismissedPaths.Count == 0,
            "版本 74 升级至新版应默认开启未归类与无底纹纯图标模式并清空历史隐藏列表");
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

        var desktopFolder = Directory.CreateDirectory(Path.Combine(desktop, "work-folder")).FullName;
        var folderCategory = new FileBoxState { Title = "文件夹", DesktopCategory = DesktopGroupCategory.Folders };
        mine.Items.Add(new FileMappingState { Path = desktopFolder + Path.DirectorySeparatorChar, Order = mine.Items.Count });
        var folderOrganised = FileMappingService.Distribute([desktopFolder], [folderCategory, mine, view]);
        Assert(folderOrganised.ByBox.Count == 0 && folderOrganised.Unclaimed.Count == 0,
            "带末尾分隔符的已收纳文件夹路径在自动整理时不应重复映射");

        folderCategory.Items.Add(new FileMappingState { Path = desktopFolder, Order = 0 });
        var folderDuplicates = FileMappingService.FindDuplicates([folderCategory, mine, view]);
        Assert(folderDuplicates.Count == 1
            && FileMappingService.RemoveDuplicates(folderDuplicates) == 1
            && folderCategory.Items.Count == 0
            && mine.Items.Any(item => item.Path == desktopFolder + Path.DirectorySeparatorChar),
            "带与不带末尾分隔符的重复文件夹映射应可被检出并成功清理");
        mine.Items.RemoveAll(item => item.Path.StartsWith(desktopFolder, StringComparison.OrdinalIgnoreCase));

        var plainSibling = Path.Combine(desktop, "item");
        var ideographicSpaceSibling = Path.Combine(desktop, "item\u3000");
        File.WriteAllText(plainSibling, "plain");
        File.WriteAllText(ideographicSpaceSibling, "space");
        var spaceBox = new FileBoxState { Title = "空白字符保护" };
        Assert(FileMappingService.AddExisting(spaceBox, [ideographicSpaceSibling]) == 1
            && spaceBox.Items.Single().Path == ideographicSpaceSibling
            && FileMappingService.NormalizePath(ideographicSpaceSibling) == ideographicSpaceSibling,
            "路径规范化不得裁剪文件名末尾合法的空白字符（如全角空格 U+3000）");

        var commonDesktop = @"C:\Users\Public\Desktop";
        var downloads = @"C:\Users\Alice\Downloads";
        var userDesktop = @"C:\Users\Alice\Desktop";
        Assert(FileMappingService.FormatSourceLocation(@"C:\Users\Alice\Desktop\报告.docx", userDesktop, commonDesktop, downloads) == "桌面"
            && FileMappingService.FormatSourceLocation(@"C:\Users\Public\Desktop\微信.lnk", userDesktop, commonDesktop, downloads) == "公共桌面"
            && FileMappingService.FormatSourceLocation(@"C:\Users\Alice\Downloads\安装包.exe", userDesktop, commonDesktop, downloads) == "下载"
            && FileMappingService.FormatSourceLocation(@"C:\Users\Alice\Desktop\项目\计划.pdf", userDesktop, commonDesktop, downloads) == @"桌面\项目"
            && FileMappingService.FormatSourceLocation(@"D:\工作\合同\草稿.docx", userDesktop, commonDesktop, downloads) == @"D:\工作\合同"
            && FileMappingService.FormatSourceLocation("shell:RecycleBinFolder", userDesktop, commonDesktop, downloads) == "系统位置",
            "映射来源位置格式化应将已知系统位置简写，并保留其他目录父路径");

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
        Assert(duplicate.Keep == other && duplicate.Others.Single() == category,
            "同一文件优先保留手工盒里的一份");
        var copyBox = new FileBoxState { Title = "复制到这里" };
        FileMappingService.AddPrepared(copyBox, [loose]);
        FileMappingService.AddPrepared(other, [loose]);
        var duplicates = FileMappingService.FindDuplicates([category, other, copyBox, view]);
        Assert(duplicates.Count == 2 && FileMappingService.RemoveDuplicates([]) == 0
            && category.Items.Count == 1 && copyBox.Items.Count == 1, "没有勾选时不移除任何映射");
        Assert(FileMappingService.RemoveDuplicates([duplicate]) == 1 && category.Items.Count == 0
            && other.Items.Count == 2 && copyBox.Items.Single().Path == loose
            && File.ReadAllText(placed) == "placed", "清理只移除选中文件的多余映射");
        FileMappingService.AddPrepared(category, [placed]);
        var stale = FileMappingService.FindDuplicates([category, other]).Single();
        other.Items.Clear();
        Assert(FileMappingService.RemoveDuplicates([stale]) == 0 && category.Items.Count == 1,
            "要保留的一份已被移走时不再删除剩下的映射");
    }

    private static void TestBatchCommitAndRelink(string root)
    {
        Directory.CreateDirectory(root);
        var moved = Path.Combine(root, "moved.txt");
        var loose = Path.Combine(root, "loose.txt");
        var alreadyHere = Path.Combine(root, "here.txt");
        var missing = Path.Combine(root, "missing.txt");
        File.WriteAllText(moved, "original");
        File.WriteAllText(loose, "loose");
        File.WriteAllText(alreadyHere, "here");

        var target = new FileBoxState();
        var other = new FileBoxState { ScreenKey = "secondary" };
        var unclaimed = new FileBoxState { IsUnclaimedDesktop = true };
        FileBoxState[] boxes = [target, other, unclaimed];
        FileMappingService.AddPrepared(target, [alreadyHere, missing]);
        FileMappingService.AddPrepared(unclaimed, [loose]);
        var prepared = FileMappingService.PrepareAutomaticDesktopEntries([moved, loose, alreadyHere]);
        Assert(prepared.Entries.Values.SelectMany(paths => paths).Contains(moved)
            && !FileMappingService.ClaimedPaths(boxes).Contains(moved),
            "准备时，待导入项目尚未归属其他盒子");

        FileMappingService.AddPrepared(other, [moved]);
        var sourceMapping = other.Items.Single();
        sourceMapping.Title = "原盒名称";
        var filtered = FileMappingService.WithoutPathsClaimedByOtherBoxes(boxes, target,
            [moved.ToUpperInvariant(), loose, alreadyHere]);
        Assert(filtered.SequenceEqual([loose, alreadyHere])
            && FileMappingService.AddPrepared(target, filtered, explicitImport: true) == 1
            && other.Items.Single() == sourceMapping
            && target.Items.All(item => item.Path != moved),
            "批量提交跳过异步准备期间归属其他屏幕盒的路径，保留其他条目的顺序");

        var invalid = target.Items.Single(item => item.Path == missing);
        Assert(FileMappingService.Relink(target, invalid.Id, moved), "失效映射应能定位到其他盒已有原文件");
        var sources = FileMappingService.ReleaseFromOtherBoxes(boxes, target, [invalid]);
        Assert(sources.SequenceEqual([other]) && other.Items.Count == 0
            && other.AutoCollectExcludedPaths.Contains(moved, StringComparer.OrdinalIgnoreCase)
            && invalid.Path == moved && invalid.Title == "原盒名称" && File.ReadAllText(moved) == "original",
            "重新定位应沿用移动规则，保留来源名称与原文件");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
