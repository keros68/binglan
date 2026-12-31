using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.App.Tray;
using BingLan.Core.Dock;
using BingLan.Core.TopBar;

internal static class TraySnapshotRecoveryTests
{
    internal static void Run()
    {
        Check(ClassicTrayOverflow.IsIconControl(ControlType.Button)
            && ClassicTrayOverflow.IsIconControl(ControlType.MenuItem)
            && !ClassicTrayOverflow.IsIconControl(ControlType.ToolBar)
            && !ClassicTrayOverflow.IsIconControl(ControlType.Separator),
            "传统托盘面板和 Dock 唤回都应识别菜单项与按钮，不能把容器或分隔线当作图标");
        SourceRecovery();
        ClassicPinnedRecovery();
        EmptyClassicPanelRecovery();
        ClassicButtonArtwork();
        ClassicInputUnavailable();
        ClassicExecutableArtwork();
        MessageWindowRecovery();
        AccessibleSourceRecovery();
        UnnamedRegistration();
        CacheRecovery();
        ExplorerReplacement();
    }

    private static void ClassicButtonArtwork()
    {
        var panel = new TrayPanelWindow(anchored: true);
        try
        {
            var entry = new TrayPanelEntry(new TrayIdentity(1, "classic:1:10:0:Item 1"),
                "华为控制中心", "taskbar", null);
            var overflow = entry with { Identity = new TrayIdentity(1, "classic:1:20:0:Item 1"),
                Name = "Snipaste 2.9.2", Source = "existing-overflow" };
            var bluetooth = entry with { Identity = new TrayIdentity(1, "classic:1:10:1:Item 2"), Name = "蓝牙设备" };
            panel.ShowEntries([entry, overflow, bluetooth]);
            var buttons = panel.Entries.Children.Cast<Button>().ToArray();
            static bool HasInitial(Button button, string initial, string name) =>
                button.Content is StackPanel { Children.Count: 2 } row
                && row.Children[0] is Border { Child: TextBlock letter } && letter.Text == initial
                && row.Children[1] is TextBlock text && text.Text == name
                && AutomationProperties.GetName(button) == name;
            Check(HasInitial(buttons[0], "华", entry.Name) && HasInitial(buttons[1], "S", overflow.Name),
                "传统托盘常显区和折叠区缺图时应保留首字徽标和完整名称");
            Check(buttons[2].Content is StackPanel { Children.Count: 2 } system
                && system.Children[0] is TextBlock { Text: "\uE702" }, "蓝牙应继续使用系统图形");

            var index = new ClassicTrayArtworkIndex();
            index.Add("Snipaste", "capture");
            index.Add("蓝牙设备", "duplicate");
            var bitmap = (BitmapSource)panel.FindResource("BingLanMark");
            TrayPanelEntry[] original = [entry, overflow, bluetooth];
            var decorated = ClassicTrayPanel.WithArtwork(original, index, key =>
                key == "capture" ? bitmap : throw new InvalidOperationException("不应覆盖系统图形"));
            Check(ReferenceEquals(original[1], overflow) && overflow.Thumbnail is null
                && decorated[1] == (overflow with { Thumbnail = bitmap })
                && ReferenceEquals(decorated[0], entry) && ReferenceEquals(decorated[2], bluetooth),
                "补图只应改变缩略图，不能变更原始按钮、名称、顺序或点击身份");
            panel.ShowEntries(decorated);
            Check(buttons.SequenceEqual(panel.Entries.Children.Cast<Button>())
                && buttons[1].Content is StackPanel { Children.Count: 2 } updated
                && (updated.Children[0] is Image || updated.Children[0] is Border { Child: Image })
                && AutomationProperties.GetName(buttons[1]) == overflow.Name,
                "图标到达后应原位替换占位图，不重建按钮");
            Check(ReferenceEquals(decorated, ClassicTrayPanel.WithArtwork(decorated, index,
                _ => throw new InvalidOperationException("不应重复提取已有图标"))), "已补图的按钮不重复加载");
            var modern = entry with { Identity = new TrayIdentity(1, "modern") };
            panel.ShowEntries([modern]);
            Check(!ClassicTrayPanel.NeedsArtwork(modern)
                && ((Button)panel.Entries.Children[0]).Content is Border { Child: TextBlock { Text: "华" } },
                "现代托盘应保留紧凑的首字图标");
        }
        finally { panel.Close(); }
    }

    private static void ClassicInputUnavailable()
    {
        var previous = ShellSurfaceService.PrepareHiddenTaskbarInput;
        var attempts = 0;
        var releases = 0;
        var panel = new TrayPanelWindow(anchored: true) { OpenWindowsTray = () => throw new InvalidOperationException() };
        try
        {
            ShellSurfaceService.PrepareHiddenTaskbarInput = () =>
            {
                attempts++;
                return Task.FromResult<TaskbarFullHideController.Reveal?>(new(() => releases++, ready: false));
            };
            panel.ShowEntries([new TrayPanelEntry(new TrayIdentity(123, "classic:test"), "Example", "taskbar", null)]);
            var button = (Button)panel.Entries.Children[0];
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(attempts == 1 && releases == 1 && panel.Status.Text.Contains("任务栏暂不可用"),
                "左键应在发送操作前确认隐藏任务栏输入可用，失败时释放准备状态");
            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent });
            Check(attempts == 2 && releases == 2 && !panel.IsRequestingContextMenu
                && panel.NativeTrayLink.Visibility == Visibility.Visible && panel.Status.Text.Contains("任务栏暂不可用"),
                "右键准备失败不能继续等待菜单或自动展开 Windows 托盘，应保留手动入口");
        }
        finally
        {
            ShellSurfaceService.PrepareHiddenTaskbarInput = previous;
            panel.Close();
        }
    }

    private static void ClassicExecutableArtwork()
    {
        var path = System.IO.Path.ChangeExtension(typeof(TrayPanelWindow).Assembly.Location, ".exe");
        var item = new TrayPanelEntry(new TrayIdentity(1, "classic:1:20:0:Item 1"), "BingLan 1.2.3",
            "existing-overflow", null);
        TrayPanelEntry[] entries = [item];
        RunningAppProcess[] processes = [new(path, null), new(path, null)];
        TrayPanelEntry[] Load() => ClassicTrayPanel.WithApplicationArtwork(entries, processes, CancellationToken.None);
        var first = Task.Run(Load).GetAwaiter().GetResult()[0];
        var second = Task.Run(Load).GetAwaiter().GetResult()[0];
        Check(first.Thumbnail is { IsFrozen: true } && ReferenceEquals(first.Thumbnail, second.Thumbnail)
            && first == (item with { Thumbnail = first.Thumbnail }) && item.Thumbnail is null,
            "未固定到 Dock 的应用可从本地程序读取并复用冻结图标，保留原始工具栏身份");
        RunningAppProcess[] invalid = [new(@"\\server\share\BingLan.exe", null), new("BingLan.exe", null)];
        Check(ReferenceEquals(entries, ClassicTrayPanel.WithApplicationArtwork(entries, invalid, CancellationToken.None)),
            "缺少可信的本地运行路径时不得根据标签或旧缓存补图");
    }

    private static void EmptyClassicPanelRecovery()
    {
        const uint explorer = 100;
        var empty = new TraySnapshot(explorer, [], IsClassic: true);
        var modern = new TraySnapshot(explorer, Entries(explorer));
        Check(ReferenceEquals(ClassicTrayPanel.SelectSnapshot(empty, modern), modern)
            && modern.ShouldCheckHiddenIcons && !modern.Entries[0].Identity.IsClassic,
            "传统工具栏空壳应回退本次现代图标，沿现代点击路径并允许加载隐藏图标");
        var complete = modern with { HasReadableOverflow = true };
        Check(ReferenceEquals(ClassicTrayPanel.SelectSnapshot(empty, complete), complete)
            && !complete.ShouldCheckHiddenIcons,
            "本次已读到隐藏区时应保留其完整性，无需重复展开");
        var pending = modern with { Entries = [], PendingRegistrationKeys = ["hidden"] };
        Check(ReferenceEquals(ClassicTrayPanel.SelectSnapshot(empty, pending), pending)
            && pending.ShouldCheckHiddenIcons, "现代列表暂为空时也应保留待加载的隐藏注册项");
        Check(ClassicTrayPanel.SelectSnapshot(empty, null) is null
            && ClassicTrayPanel.SelectSnapshot(empty, modern with { ExplorerProcessId = explorer + 1 }) is null
            && ClassicTrayPanel.SelectSnapshot(empty, modern with { Entries = Entries(explorer + 1) }) is null
            && ClassicTrayPanel.SelectSnapshot(empty, modern with { Entries = Entries(explorer, "classic:old") }) is null,
            "备用读取失败、Explorer 更换或混入旧身份时应报告失败，不能发表空成功或错用图标");
        var populated = empty with { Entries = Entries(explorer, "classic:1:10:0:Item 1") };
        Check(ReferenceEquals(ClassicTrayPanel.SelectSnapshot(populated, modern), populated),
            "真正可读的传统工具栏继续使用其本次按钮");
    }

    private static void ClassicPinnedRecovery()
    {
        const uint explorer = 100;
        var icon = new TrayRegisteredIcon(200, 201, 1, Guid.Empty, new Rect(2500, 1720, 64, 64));
        var live = new TrayEntry(icon.Key, "微信", "taskbar", explorer, null, icon);
        TrayEntry? Resolve(params TrayEntry[] entries) =>
            ClassicTrayOverflow.FindPinnedEntry(icon, [], Read(explorer, [], entries), out _);

        Check(Resolve(live) == live, "传统工具栏为空时应能通过常显区的已核实注册项唤回微信");
        Check(Resolve(live with { ExplorerProcessId = explorer + 1 }) is null
            && Resolve(live with { Source = "existing-overflow" }) is null
            && Resolve(live with { Name = "显示隐藏的图标" }) is null,
            "资源管理器已更换、折叠区项和展开按钮不能作为常显图标");
        var other = icon with { ProcessId = 202, Owner = 203 };
        Check(Resolve(live with { Registration = other, Key = other.Key }) is null
            && Resolve(live with { Registration = icon with { Bounds = new Rect(2564, 1720, 64, 64) } }) is null,
            "同名账号占据原位置或原图标移位后必须停止点击");
    }

    private static void MessageWindowRecovery()
    {
        var visited = new List<nint>();
        bool Visit(nint window) { visited.Add(window); return true; }
        var pass = 0;
        Check(Native.VisitWindowSnapshot(Visit, previous =>
        {
            if (previous == 0) return (++pass == 1 ? 10 : 20, 0);
            return previous == 10 ? (0, 1400) : (0, 0);
        }) && pass == 2 && visited.SequenceEqual(new nint[] { 20 }),
            "句柄失效时从头重读，不能把失败前的窗口拼入新快照");
        visited.Clear();
        Check(!Native.VisitWindowSnapshot(Visit, previous => previous == 0 ? (10, 0) : (0, 1400))
            && visited.Count == 0, "持续枚举失败不能把第一个账号当成唯一账号");
        Check(Native.VisitWindowSnapshot(Visit, previous => previous < 4097 ? (previous + 1, 0) : (0, 0))
            && visited.Count == 4097, "无关消息窗口数量不应截断完整快照");
        Check(!Native.VisitWindowSnapshot(_ => false, previous => previous == 0 ? (10, 0) : (0, 0)),
            "调用方取消时不能发布不完整结果");
    }

    private static void SourceRecovery()
    {
        const uint explorer = 100;
        var primary = Surface("taskbar", "Shell_TrayWnd", explorer);
        var failedPrimary = primary with { Error = "provider disconnected" };
        var failedOverflow = Surface("existing-overflow", "TopLevelWindowForOverflowXamlIsland", explorer, "provider disconnected");
        var icon = new TrayEntry("live-uia", "应用", "taskbar", explorer, null);
        var registration = new TrayRegisteredIcon((nint)200, 201, 1, Guid.Empty, Rect.Empty);
        var fallback = new TrayEntry(registration.Key, "应用", "taskbar", explorer, null, registration);

        Check(TrayReader.SelectSnapshotEntries(Read(explorer, [primary], [icon])) is [var normal]
            && normal.Identity == icon.Identity, "成功读取应发表本次实时身份");
        Check(TrayReader.SelectSnapshotEntries(Read(explorer, [failedPrimary], [fallback])) is [var recovered]
            && recovered.Identity == fallback.Identity, "UIA 失败时，当前 Explorer 已核对的 MSAA 图标仍应可发表");
        Check(TrayReader.SelectSnapshotEntries(Read(explorer, [primary, failedOverflow], [])) is null,
            "任何已发现源读取失败时，空列表不能被当作完整结果发表");
        Check(TrayReader.SelectSnapshotEntries(Read(explorer, [failedPrimary], [])) is null
            && TrayReader.SelectSnapshotEntries(Read(explorer, [], [])) is null
            && TrayReader.SelectSnapshotEntries(Read(0, [], [])) is null,
            "缺少可信主任务栏、全部失联或 Explorer 不存在时应报告读取失败");
        Check(TrayReader.SelectSnapshotEntries(Read(explorer, [primary], [])) is { Length: 0 },
            "来源完整且没有图标时，应允许清空旧列表");
        Check(TrayReader.SelectSnapshotEntries(Read(explorer, [primary, failedOverflow], [icon])) is [var partial]
            && partial.Identity == icon.Identity, "局部失联只能发表本次仍有效的身份");
        Check(TrayReader.SelectSnapshotEntries(Read(explorer, [primary], [icon with { ExplorerProcessId = explorer - 1 }]))
            is null, "其他 Explorer 的条目不能进入新列表，也不能被当作合法空读取");
    }

    private static void AccessibleSourceRecovery()
    {
        const uint explorer = 100;
        var primary = Surface("taskbar", "Shell_TrayWnd", explorer);
        var unavailable = Surface("taskbar", "MSAA", explorer, "registered buttons unavailable");
        var candidate = new TrayRegisteredIcon((nint)200, 201, 1, Guid.Empty, Rect.Empty);
        var calls = 0;
        var entries = TrayAccessibleIcons.ReadCandidates([], icon => { calls++; return null; }, out var failed);
        Check(!failed && entries.Length == 0 && calls == 0
            && TrayReader.SelectSnapshotEntries(Read(explorer, [primary], entries)) is { Length: 0 },
            "没有适用的备用来源时不应制造读取失败，完整 UIA 空结果仍应可发表");
        entries = TrayAccessibleIcons.ReadCandidates([candidate], _ => null, out failed);
        Check(failed && entries.Length == 0
            && TrayReader.SelectSnapshotEntries(Read(explorer, [primary, unavailable], entries)) is null,
            "存在当前注册候选但无法读取按钮时，不能把临时失败发表为合法空");
        entries = TrayAccessibleIcons.ReadCandidates([candidate, candidate with { IconId = 2 }], icon =>
        {
            if (icon.IconId == 1) throw new System.Runtime.InteropServices.COMException("disconnected");
            return new TrayEntry(icon.Key, "应用", "taskbar", explorer, null, icon);
        }, out failed);
        Check(failed && entries is [var recovered] && recovered.Registration?.IconId == 2
            && TrayReader.SelectSnapshotEntries(Read(explorer, [primary, unavailable], entries)) is { Length: 1 },
            "单个备用按钮失联后仍应读取并发表其余实时按钮");
    }

    private static void UnnamedRegistration()
    {
        var oldBounds = new Rect(100, 100, 48, 72);
        var registration = new TrayRegisteredIcon((nint)200, 201, 3, Guid.Empty, oldBounds);
        var entry = new TrayEntry(registration.Key, "", "taskbar", 100, null, registration);
        var qq = new TrayIconArtwork.Snapshot("1", "", "", "QQ", "QQ.exe", 3, Guid.Empty);
        var moved = new TrayIconArtwork.LocatedIcon(qq, new Rect(106, 106, 48, 72), registration.Owner, 201);
        var replacement = new TrayIconArtwork.LocatedIcon(qq with { Uid = 4 }, oldBounds, registration.Owner, 201);
        Check(TrayIconArtwork.MatchLocatedForEntry(entry, [replacement, moved]) is [var match] && match == moved,
            "托盘名称为空且图标已移动时，按窗口、进程和图标编号找回原注册");
        Check(TrayIconArtwork.MatchLocatedForEntry(entry, [replacement, moved with { ProcessId = 202 }]).Length == 0,
            "旧位置被复用或进程变化时，不能借用其他账号的托盘图标");
        var guid = Guid.NewGuid();
        var guidRegistration = registration with { Owner = 0, ProcessId = 0, IconGuid = guid };
        var wps = new TrayIconArtwork.LocatedIcon(
            new TrayIconArtwork.Snapshot("2", "", "", "WPS", "wps.exe", null, guid), moved.Bounds, 0, 0);
        var guidEntry = entry with { Key = guidRegistration.Key, Registration = guidRegistration };
        Check(TrayIconArtwork.MatchLocatedForEntry(guidEntry, [replacement, wps]) is [var selected] && selected == wps,
            "仅有 GUID 的无名托盘图标也应按注册身份识别");
        var overflowTile = new Rect(2537, 2029, 90, 90);
        Check(TrayIconArtwork.MatchBounds(overflowTile, new Rect(2535, 2029, 88, 90))
                && !TrayIconArtwork.MatchBounds(overflowTile, new Rect(2447, 2029, 90, 90)),
            "Explorer 与 Electron 托盘图标的注册矩形相差几像素时仍应匹配，相邻图标不能串位");

        const uint overflowExplorer = 424242;
        var path = Path.Combine(Path.GetTempPath(), "TrayUnnamedOverflowTest.exe");
        var unnamedSnapshot = new TrayIconArtwork.Snapshot("5047538174925919178", "", "", "hyperConnect", path, 3, Guid.Empty);
        var unnamed = new TrayIconArtwork.LocatedIcon(unnamedSnapshot, new Rect(2518, 2158, 72, 108), (nint)600, 601);
        var overflowEntry = new TrayEntry("test-unnamed-overflow", "", "existing-overflow", overflowExplorer, null);
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.Static;
        var remember = typeof(TrayIconArtwork).GetMethod("RememberOverflowBindings", hidden)!;
        var resolveCached = typeof(TrayIconArtwork).GetMethod("ResolveCachedOverflowMatches", hidden)!;
        remember.Invoke(null, [overflowEntry, "", new[] { unnamed }]);
        Check(TrayIconArtwork.ResolveUnnamed(overflowEntry, [unnamed], _ => ([], ""),
                [unnamed.RegistrationKey], out _) is null,
            "未命名折叠区图标已被常显区占用时不能复用缓存的注册");
        var resolvedUnnamed = TrayIconArtwork.ResolveUnnamed(overflowEntry, [unnamed], _ => ([], ""), [], out var cachedMatch);
        Check(resolvedUnnamed is not null && cachedMatch is [var cached]
                && cached.RegistrationKey == unnamed.RegistrationKey,
            "折叠区收起后，未命名图标仍应按展开时绑定的注册找到应用图标");
        var mismatched = (Array)resolveCached.Invoke(null, [overflowEntry, "小米互联服务", new List<TrayIconArtwork.LocatedIcon> { unnamed }, null])!;
        Check(mismatched.Length == 0
                && TrayIconArtwork.ResolveUnnamed(overflowEntry, [unnamed], _ => ([], ""), [], out _) is null,
            "未命名图标后来出现名称时，不能继续沿用名称缺失时记录的注册绑定");
    }

    private static void CacheRecovery()
    {
        uint explorer = 100;
        var entries = Entries(explorer);
        var calls = 0;
        TraySnapshot? next = null;
        var cache = new TraySnapshotCache(() => explorer, () =>
        {
            Interlocked.Increment(ref calls);
            return next;
        });
        Check(Result(cache.ReadAsync(refresh: false)) is null && cache.CachedSnapshot is null,
            "首次暖读失败时不能制造可用快照");
        next = new TraySnapshot(explorer, entries);
        Check(ReferenceEquals(Result(cache.ReadAsync(refresh: false)), entries) && calls == 2,
            "失败后的暖读应重新读取并恢复");
        Check(ReferenceEquals(Result(cache.ReadAsync(refresh: false)), entries) && calls == 2,
            "成功暖读应复用当前 Explorer 的缓存");
        next = null;
        Check(Result(cache.ReadAsync(refresh: true)) is null && calls == 3,
            "刷新失败应返回失败而不是把缓存伪装成刷新结果");
        var recovered = Entries(explorer, "fresh");
        next = new TraySnapshot(explorer, recovered);
        Check(ReferenceEquals(Result(cache.ReadAsync(refresh: false)), recovered) && calls == 4,
            "刷新失败后，暖读仍应允许重试");
        next = new TraySnapshot(explorer, []);
        Check(Result(cache.ReadAsync(refresh: true)) is { Length: 0 }
            && cache.CachedSnapshot is { Length: 0 }, "完整空快照应替换缓存并清除旧身份");
        explorer++;
        Check(cache.CachedSnapshot is null, "空快照同样必须按 Explorer 身份失效");

        var classic = Entries(explorer, "classic:1:10:0:Item 1");
        next = new TraySnapshot(explorer, classic, IsClassic: true);
        Check(!next.ShouldCheckHiddenIcons && ReferenceEquals(Result(cache.ReadAsync(refresh: true)), classic)
            && cache.CachedSnapshot is null, "传统托盘只读本次按钮，不触发 XAML 折叠区加载或保留位置缓存");
        recovered = Entries(explorer, "classic:1:10:0:Item 2");
        next = new TraySnapshot(explorer, recovered, IsClassic: true);
        Check(ReferenceEquals(Result(cache.ReadAsync(refresh: false)), recovered) && cache.CachedSnapshot is null,
            "传统工具栏关闭后位置可复用，重新打开必须重读");
    }

    private static void ExplorerReplacement()
    {
        uint explorer = 100;
        var first = Entries(explorer);
        var next = new TraySnapshot(explorer, first);
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var block = false;
        var calls = 0;
        var cache = new TraySnapshotCache(() => Volatile.Read(ref explorer), () =>
        {
            Interlocked.Increment(ref calls);
            var captured = next;
            if (block)
            {
                started.Set();
                if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("测试未释放后台读取");
            }
            return captured;
        });
        Check(ReferenceEquals(Result(cache.ReadAsync(refresh: false)), first), "当前 Explorer 的暖读应成功");
        block = true;
        var pending = cache.ReadAsync(refresh: true);
        try
        {
            Check(started.Wait(TimeSpan.FromSeconds(5)), "后台读取应已开始");
            Check(ReferenceEquals(pending, cache.ReadAsync(refresh: false))
                && ReferenceEquals(pending, cache.ReadAsync(refresh: true)), "读取过程中暖读和刷新应共用同一个任务");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            try
            {
                Result(pending.WaitAsync(cancellation.Token));
                throw new InvalidOperationException("已取消的等待不应完成");
            }
            catch (OperationCanceledException) { }
            Volatile.Write(ref explorer, 101);
            Check(cache.CachedSnapshot is null, "Explorer 更换时旧图标必须立即失效");
            Check(ReferenceEquals(pending, cache.ReadAsync(refresh: true)) && calls == 2,
                "等待取消和 Explorer 更换都不能启动第二个并行提供程序调用");
        }
        finally { release.Set(); }
        Check(Result(pending) is null && cache.CachedSnapshot is null,
            "旧 Explorer 的迟到结果不得成为新列表");
        block = false;
        var replacement = Entries(explorer, "new-explorer");
        next = new TraySnapshot(explorer, replacement);
        Check(ReferenceEquals(Result(cache.ReadAsync(refresh: false)), replacement) && calls == 3,
            "旧读取结束后应能读取新 Explorer 并恢复");
        Volatile.Write(ref explorer, 0);
        Check(cache.CachedSnapshot is null, "Explorer 失联时不能返回旧身份缓存");
    }

    private static TrayPanelEntry[] Entries(uint explorer, string key = "icon") =>
        [new TrayPanelEntry(new TrayIdentity(explorer, key), "应用", "taskbar", null)];

    private static SurfaceReport Surface(string source, string windowClass, uint explorer, string? error = null) =>
        new(source, (int)explorer, windowClass, [], [], error);

    private static TrayRead Read(uint explorer, SurfaceReport[] surfaces, TrayEntry[] entries) =>
        new(new TrayReport("test", 1, true, surfaces, entries.Length, ""), entries, explorer);

    private static TrayPanelEntry[]? Result(Task<TraySnapshot?> task) =>
        task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult()?.Entries;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
