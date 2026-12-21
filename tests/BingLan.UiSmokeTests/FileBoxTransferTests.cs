using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

internal static class FileBoxTransferTests
{
    internal static void TestNativeFolderMove()
    {
        var desktop = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "BingLan-Verify", $"move-{Guid.NewGuid():N}"));
        try
        {
            var folder = desktop.CreateSubdirectory("资料 1").FullName;
            var paths = new[] { "page.htm", "二.txt" }.Select(name => Path.Combine(desktop.FullName, name)).ToArray();
            var resource = Path.Combine(desktop.CreateSubdirectory("page_files").FullName, "style.css");
            File.WriteAllText(resource, "body {}");
            var conflict = Path.Combine(folder, "二.txt");
            foreach (var path in paths)
            {
                File.WriteAllText(path, path);
            }
            var identity = DirectoryIdentity.Read(folder) ?? throw new IOException("未能读取测试文件夹标识");
            FolderMoveResult Move() => ShellFileOperation.MoveAsync(desktop.FullName, paths, folder, identity, 0)
                .GetAwaiter().GetResult().Status;
            File.WriteAllText(conflict, "保留");
            Assert(Move() == FolderMoveResult.Conflict && paths.All(File.Exists) && File.ReadAllText(conflict) == "保留",
                "同名冲突应在系统移动前整批停止，保留目标内容");
            File.Delete(conflict);
            Assert(Move() == FolderMoveResult.Moved && paths.All(path =>
                !File.Exists(path) && File.ReadAllText(Path.Combine(folder, Path.GetFileName(path))) == path),
                "Windows 应一次移入两个真实文件，保留内容");
            Assert(File.ReadAllText(resource) == "body {}", "未选中的网页配套文件夹应留在原处");
            Assert(Move() == FolderMoveResult.Unavailable, "源文件消失后应拒绝再次移动");
            TestFolderMoveRaces(desktop);
        }
        finally
        {
            desktop.Delete(recursive: true);
        }
    }

    private static void TestFolderMoveRaces(DirectoryInfo desktop)
    {
        var folder = desktop.CreateSubdirectory("待整理").FullName;
        var renamed = Path.Combine(desktop.FullName, "改名后");
        var source = Path.Combine(desktop.FullName, "报告.txt");
        var destination = Path.Combine(folder, "报告.txt");
        File.WriteAllText(source, "原件");
        var identity = DirectoryIdentity.Read(folder) ?? throw new IOException("未能读取测试文件夹标识");
        FolderMoveOutcome Move(ShellFileOperation.Execute? execute = null) =>
            ShellFileOperation.MoveAsync(desktop.FullName, [source], folder, identity, 0, execute).GetAwaiter().GetResult();

        Directory.Move(folder, renamed);
        Assert(Move().Status == FolderMoveResult.Unavailable && File.Exists(source), "确认期间目标被改名应停止");
        Directory.CreateDirectory(folder);
        Assert(Move().Status == FolderMoveResult.Unavailable && File.Exists(source) && !File.Exists(destination),
            "同名新目录不能代替原目标");
        Directory.Delete(folder);
        Directory.Move(renamed, folder);

        // 在预检与真正的系统调用之间尝试改名，直接验证 Windows 的共享方式。
        int RenameDuringMove(ref NativeMethods.ShFileOperation operation)
        {
            Assert((operation.Flags & NativeMethods.FofAllowUndo) != 0, "移动应请求资源管理器记录撤销信息");
            try
            {
                Directory.Move(folder, renamed);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return NativeMethods.SHFileOperation(ref operation);
        }
        var moved = Move(RenameDuringMove);
        Assert(moved.Status == FolderMoveResult.Moved && moved.Renamed is { Count: 0 }
            && Directory.Exists(folder) && File.ReadAllText(destination) == "原件",
            "移动期间目标目录不能被改名，也不能把原文件改成无扩展名的目录名");
        Directory.Move(folder, renamed);
        Directory.Move(renamed, folder);

        File.Move(destination, source);
        int CreateConflict(ref NativeMethods.ShFileOperation operation)
        {
            File.WriteAllText(destination, "同步文件");
            return NativeMethods.SHFileOperation(ref operation);
        }
        var collision = Move(CreateConflict);
        Assert(File.ReadAllText(destination) == "同步文件" && collision.Status == FolderMoveResult.Moved
            && collision.Renamed is [var change] && change.Original == "报告.txt" && change.Actual != change.Original
            && File.ReadAllText(Path.Combine(folder, change.Actual)) == "原件" && !File.Exists(source),
            "执行期间同名文件应保留，结果应提供 Windows 实际使用的文件名");
    }

    internal static void TestFolderHover(Action<Window> show, Action<Func<bool>, string> pumpUntil)
    {
        var desktop = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "BingLan-Verify", $"hover-{Guid.NewGuid():N}"));
        FileBoxWindow? window = null;
        try
        {
            var file = Path.Combine(desktop.FullName, "下载.txt");
            File.WriteAllText(file, "原件");
            var folder = desktop.CreateSubdirectory("资料").FullName;
            var box = new FileBoxState { IsUnclaimedDesktop = true };
            FileMappingService.AddExisting(box, [file, folder]);
            window = new FileBoxWindow(box) { DesktopFolderPath = () => desktop.FullName };
            string? prompt = null;
            window.ConfirmFolderMove = text => { prompt = text; return false; };
            show(window);
            var list = (ItemsControl)window.FindName("FileList");
            var hint = (Border)window.FindName("FolderMoveHint");
            var line = (Border)window.FindName("FileReorderIndicator");
            var target = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(1);
            var center = new Point(target.ActualWidth / 2, target.ActualHeight / 2);
            var tile = Tiles(window).Single(item => item.Path == file);
            window.DragTilesAsync([tile], data =>
            {
                void Over(Point point) => RaiseDrop(target, data, point, DragDropKeyStates.LeftMouseButton, DragDrop.DragOverEvent);
                Over(center);
                Assert(!hint.IsVisible && line.IsVisible, "刚经过文件夹时仍显示排序线");
                pumpUntil(() => hint.IsVisible && !line.IsVisible, "悬停后应提示移动");
                window.UpdateLayout();
                Assert(hint.TranslatePoint(new Point(), window).Y >= target.TranslatePoint(new Point(0, target.ActualHeight), window).Y
                    && ((TextBlock)hint.Child).Text.Contains(Path.GetFileName(folder)), "移动提示应标明目标且不遮挡文件夹名称");
                Over(new Point(1, center.Y));
                Assert(!hint.IsVisible && line.IsVisible, "移到边缘应立即回到排序");
                Over(center);
                Assert(!hint.IsVisible, "再次进入应重新计时");
                pumpUntil(() => hint.IsVisible, "重新悬停应显示移动提示");
                RaiseDrop(target, data, center, DragDropKeyStates.None);
                Assert(prompt is null && !hint.IsVisible, "结束系统拖放前不应弹出确认框");
            }).GetAwaiter().GetResult();
            Assert(prompt?.Contains(folder) == true && prompt.Contains("下载.txt")
                && File.ReadAllText(file) == "原件" && !Directory.EnumerateFileSystemEntries(folder).Any()
                && box.Items.Select(item => item.Path).SequenceEqual([file, folder]),
                "确认应指明目标和原文件，取消后不移动也不排序");
        }
        finally
        {
            if (window is not null)
            {
                window.CanClose = true;
                window.Close();
            }
            desktop.Delete(recursive: true);
        }
    }

    internal static void Run(Action<Window> show, Action pump)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-file-transfer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        FileBoxWindow? source = null;
        FileBoxWindow? target = null;
        FileBoxWindow? unclaimed = null;
        try
        {
            var paths = Enumerable.Range(1, 4)
                .Select(index => Path.Combine(directory, $"项目{index}.txt")).ToArray();
            foreach (var path in paths)
            {
                File.WriteAllText(path, $"原文件：{Path.GetFileName(path)}");
            }
            var sourceState = new FileBoxState { Title = "来源" };
            var targetState = new FileBoxState { Title = "目标", IsLocked = true };
            FileMappingService.AddExisting(sourceState, paths);
            FileMappingService.AddExisting(targetState, paths.Take(2));
            var first = sourceState.Items[0];
            var second = sourceState.Items[1];
            var moved = sourceState.Items[2];
            var copied = sourceState.Items[3];
            moved.Title = "转移显示名称";
            copied.Title = "复制显示名称";
            var originalTargetIds = targetState.Items.Select(item => item.Id).ToArray();
            source = new FileBoxWindow(sourceState);
            target = new FileBoxWindow(targetState);
            target.OtherBoxes = () => [source];
            show(source);
            show(target);

            source.TransferMappingsByIdsTo([first.Id], target);
            pump();
            Assert(sourceState.Items.Contains(first) && targetState.Items.Count == 2,
                "单项同路径转移应保留源映射，目标不应增加副本");
            Assert(Status(target) == "所选项目已在此收纳盒中",
                "单项重复转移不应显示转入成功");

            source.TransferMappingsByIdsTo([first.Id, second.Id], target);
            pump();
            Assert(sourceState.Items.Count == 4
                && targetState.Items.Select(item => item.Id).SequenceEqual(originalTargetIds),
                "全部重复的批量转移应保留两个盒子的映射");
            Assert(Status(target) == "所选项目已在此收纳盒中",
                "全部重复的批量转移不应显示转入成功");

            var sourceIcons = (FileBoxTabIconCache)typeof(FileBoxWindow)
                .GetField("_tabIconCache", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(source)!;
            sourceIcons.Store(moved, new System.Windows.Media.DrawingImage(), false);
            source.TransferMappingsByIdsTo([first.Id, moved.Id], target);
            Assert(sourceIcons.Get(moved) is null, "跨盒移动后，来源应释放已移出映射的旧图标");
            pump();
            Assert(sourceState.Items.Count == 3 && sourceState.Items.Contains(first)
                && !sourceState.Items.Contains(moved) && targetState.Items.Count == 3,
                "混合批量转移应只移走未重复项，重复项留在来源");
            Assert(ReferenceEquals(targetState.Items.Single(item => item.Id == moved.Id), moved)
                && moved.Title == "转移显示名称",
                "转移应保留映射 Id 和显示名称");
            Assert(Status(target) == "已从“来源”转入 1 项（跳过 1 项重复）",
                "混合批量转移应提示实际转入和重复数量");

            DropWithControl(source, target, [copied.Id]);
            pump();
            var clone = targetState.Items.Single(item => item.Path == copied.Path);
            Assert(sourceState.Items.Contains(copied) && sourceState.Items.Count == 3
                && targetState.Items.Count == 4,
                "Ctrl 拖入应保留来源并在目标新增映射");
            Assert(!ReferenceEquals(clone, copied) && clone.Id != copied.Id
                && clone.Title == copied.Title && clone.Path == copied.Path,
                "Ctrl 拖入应创建新 Id 并保留路径与显示名称");
            Assert(Status(target) == "已从“来源”复制 1 项",
                "Ctrl 拖入应显示复制结果");
            clone.Title = "目标独立名称";
            Assert(copied.Title == "复制显示名称", "复制后修改目标名称不应改变来源");

            DropWithControl(source, target, [copied.Id]);
            pump();
            Assert(sourceState.Items.Count == 3 && targetState.Items.Count == 4
                && Status(target) == "所选项目已在此收纳盒中",
                "Ctrl 拖入相同路径应保留来源并拒绝重复映射");
            Assert(Tiles(source).Select(tile => tile.Mapping.Id)
                    .SequenceEqual(sourceState.Items.Select(item => item.Id))
                && Tiles(target).Select(tile => tile.Mapping.Id)
                    .SequenceEqual(targetState.Items.Select(item => item.Id)),
                "转移与复制后的可见项目应与盒子状态一致");
            Assert(sourceState.Items.Select(item => item.Order).SequenceEqual(Enumerable.Range(0, 3))
                && targetState.Items.Select(item => item.Order).SequenceEqual(Enumerable.Range(0, 4)),
                "转移与复制后的映射顺序应连续");

            var sort = typeof(FileBoxWindow).GetMethod("ApplySort", BindingFlags.Instance | BindingFlags.NonPublic)!;
            ((Task)sort.Invoke(target, [FileMappingSortMode.Name])!).GetAwaiter().GetResult();
            pump();
            var fileList = (ItemsControl)target.FindName("FileList");
            var tileTarget = (FrameworkElement)fileList.ItemContainerGenerator.ContainerFromIndex(0);
            var originalOrder = Tiles(target).Select(tile => tile.Mapping.Id).ToArray();
            var orderChanges = 0;
            target.WidgetChanged += _ => orderChanges++;
            RaiseDrop(target, tileTarget, [originalOrder[1]], new Point(tileTarget.ActualWidth * 3 / 4, tileTarget.ActualHeight / 2));
            Assert(orderChanges == 0, "拖到原位置不应提交多余的排序变更");
            RaiseDrop(target, tileTarget, [originalOrder[3]], new Point(tileTarget.ActualWidth / 4, tileTarget.ActualHeight / 2));
            pump();
            var tiledOrder = Tiles(target).Select(tile => tile.Mapping.Id).ToArray();
            Assert(tiledOrder.SequenceEqual([originalOrder[3], originalOrder[0], originalOrder[1], originalOrder[2]])
                && targetState.Items.Select(item => item.Id).SequenceEqual(tiledOrder),
                "锁定盒位置后仍可在图标视图拖动条目到目标左侧，顺序应同步保存");

            target.SetViewMode(FileBoxViewMode.List);
            pump();
            var rowTarget = (FrameworkElement)fileList.ItemContainerGenerator.ContainerFromIndex(2);
            var rowPoint = new Point(rowTarget.ActualWidth / 2, rowTarget.ActualHeight * 3 / 4);
            RaiseDrop(target, rowTarget, [tiledOrder[0]], rowPoint, DragDropKeyStates.ControlKey);
            Assert(Tiles(target).Select(tile => tile.Mapping.Id).SequenceEqual(tiledOrder),
                "同盒 Ctrl 拖动不应复制或重排映射");
            RaiseDrop(target, rowTarget, [tiledOrder[0]], rowPoint);
            pump();
            Assert(Tiles(target).Select(tile => tile.Mapping.Id)
                    .SequenceEqual([tiledOrder[1], tiledOrder[2], tiledOrder[0], tiledOrder[3]]),
                "列表视图应按目标行的下半部分将条目插到目标行之后");

            unclaimed = new FileBoxWindow(new FileBoxState { IsUnclaimedDesktop = true });
            show(unclaimed);
            var unclaimedHandle = new WindowInteropHelper(unclaimed).Handle;
            Assert((NativeMethods.GetExStyleOf(unclaimedHandle) & NativeMethods.WsExAcceptFiles) == 0,
                "未归类窗口应禁用旧式文件投放回退");
            var externalFile = new DataObject(DataFormats.FileDrop, paths.Take(1).ToArray());
            var rejected = RaiseDrop(unclaimed, externalFile, new Point(), DragDropKeyStates.None);
            Assert(rejected.Handled && rejected.Effects == DragDropEffects.None
                && unclaimed.State.Items.Count == 0,
                "向未归类投放外部文件时，拖动来源应收到拒绝结果");

            Assert(Directory.GetFiles(directory).Order().SequenceEqual(paths.Order())
                && paths.All(path => File.ReadAllText(path) == $"原文件：{Path.GetFileName(path)}"),
                "转移、复制和排序映射不应移动、复制或修改磁盘原文件");
        }
        finally
        {
            if (unclaimed is not null)
            {
                unclaimed.CanClose = true;
                unclaimed.Close();
            }
            if (source is not null)
            {
                source.CanClose = true;
                source.Close();
            }
            if (target is not null)
            {
                target.CanClose = true;
                target.Close();
            }
            pump();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void DropWithControl(FileBoxWindow source, FileBoxWindow target, Guid[] ids)
        => RaiseDrop(source, target, ids, new Point(), DragDropKeyStates.ControlKey);

    private static void RaiseDrop(FileBoxWindow source, FrameworkElement target, Guid[] ids, Point position,
        DragDropKeyStates keys = DragDropKeyStates.None)
    {
        // WPF does not expose a DragEventArgs constructor; raise the real routed event
        // with its internal constructor so the modifier branch is checked as well.
        var payloadType = typeof(FileBoxWindow).GetNestedType("InternalBoxDragPayload", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("找不到分组盒拖放数据类型");
        var payload = Activator.CreateInstance(payloadType, [source.State.Id, ids])
            ?? throw new InvalidOperationException("无法创建分组盒拖放数据");
        var data = new DataObject();
        data.SetData("BingLan.FileBoxMappings", payload);
        RaiseDrop(target, data, position, keys);
    }

    private static DragEventArgs RaiseDrop(FrameworkElement target, DataObject data, Point position,
        DragDropKeyStates keys, RoutedEvent? routedEvent = null)
    {
        var args = (DragEventArgs?)Activator.CreateInstance(typeof(DragEventArgs),
            BindingFlags.Instance | BindingFlags.NonPublic, binder: null,
            args: [data, keys, DragDropEffects.Copy | DragDropEffects.Link, target, position],
            culture: null) ?? throw new InvalidOperationException("无法创建 WPF 拖放事件");
        args.RoutedEvent = routedEvent ?? DragDrop.DropEvent;
        target.RaiseEvent(args);
        return args;
    }

    private static string Status(FileBoxWindow window) => ((TextBlock)window.FindName("StatusText")).Text;

    private static IEnumerable<FileBoxWindow.FileTile> Tiles(FileBoxWindow window) =>
        ((ItemsControl)window.FindName("FileList")).Items.Cast<FileBoxWindow.FileTile>();

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
