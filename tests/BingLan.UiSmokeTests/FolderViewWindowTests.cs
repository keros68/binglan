using System.IO;
using System.Windows;
using System.Windows.Controls;
using BingLan.App.Windows;
using BingLan.Core.Models;

internal static class FolderViewWindowTests
{
    internal static void Run(Action<Window> show, Action pump, Action<Func<bool>, string> until)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"BingLan-folder-view-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(folder, "子文件夹"));
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        File.WriteAllText(Path.Combine(folder, "b.txt"), "b");
        File.WriteAllText(Path.Combine(folder, "~$锁.docx"), "lock");
        var ini = Path.Combine(folder, "desktop.ini");
        File.WriteAllText(ini, "[.ShellClassInfo]");
        var hidden = Path.Combine(folder, "隐藏.txt");
        File.WriteAllText(hidden, "h");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var outside = Path.Combine(Path.GetTempPath(), $"BingLan-folder-view-outside-{Guid.NewGuid():N}.txt");
        File.WriteAllText(outside, "x");

        var state = new FileBoxState { Title = "文件夹", SourceFolder = folder };
        var window = new FileBoxWindow(state);
        try
        {
            show(window);
            var list = (ItemsControl)window.FindName("FileList");
            until(() => list.Items.Count == 3, "文件夹收纳盒应列出子文件夹和两个普通文件");
            var names = list.Items.Cast<FileBoxWindow.FileTile>().Select(tile => tile.Name).ToList();
            Check(names[0] == "子文件夹" && names.Contains("a.txt") && names.Contains("b.txt"),
                $"应文件夹在前并跳过隐藏文件、desktop.ini 与 ~$ 锁文件，实际：{string.Join("、", names)}");

            window.CaptureState();
            Check(state.Items.Count == 0, "文件夹收纳盒的磁贴不得写进收纳盒的映射");

            var added = window.AddMappingsAsync([outside]);
            until(() => added.IsCompleted, "添加请求未结束");
            Check(added.Result == 0 && state.Items.Count == 0 && list.Items.Count == 3,
                "文件夹收纳盒不得接收放入的文件");

            var tile = list.Items.Cast<FileBoxWindow.FileTile>().First(item => item.Name == "a.txt");
            var menu = (ContextMenu)window.FindResource("FileTileContextMenu");
            menu.DataContext = tile;
            typeof(FileBoxWindow).GetMethod("FileTileContextMenu_Opened",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, [menu, new RoutedEventArgs()]);
            var visible = menu.Items.OfType<MenuItem>()
                .Where(item => item.Visibility == Visibility.Visible)
                .Select(item => item.Header?.ToString())
                .ToList();
            Check(visible.SequenceEqual(["打开", "打开方式…", "打开所在位置", "复制", "刷新图标"]),
                $"文件夹收纳盒右键只应保留打开、打开方式、打开所在位置、复制与刷新图标，实际：{string.Join("、", visible)}");
            Check(File.Exists(Path.Combine(folder, "a.txt")), "文件夹收纳盒不得改动原文件");

            File.WriteAllText(Path.Combine(folder, "c.txt"), "c");
            _ = window.RefreshFolderViewAsync();
            until(() => list.Items.Count == 4, "重新列出后应出现新文件");
        }
        finally
        {
            window.CanClose = true;
            window.Close();
            pump();
            File.SetAttributes(hidden, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
            File.Delete(outside);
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
