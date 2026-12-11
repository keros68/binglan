using System.IO;
using System.Windows;
using System.Windows.Controls;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

internal static class FileBoxSectionTests
{
    internal static void Run(Action<Window> show, Action pump, Action<Func<bool>, string> until)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"BingLan-sections-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string Make(string name)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, name);
            return path;
        }

        var groupId = Guid.NewGuid();
        FileBoxState Tab(string title, int order, bool active, params string[] files)
        {
            var tab = new FileBoxState
            {
                Title = title,
                GroupId = groupId,
                TabOrder = order,
                IsActiveTab = active,
                GroupLayout = FileBoxGroupLayout.Sections
            };
            FileMappingService.AddExisting(tab, files.Select(Make));
            return tab;
        }

        var first = Tab("第一", 0, active: false, "1a.txt", "1b.txt");
        var second = Tab("第二", 1, active: true, "2a.txt");
        var third = Tab("第三", 2, active: false, "3a.txt", "3b.txt", "3c.txt");
        third.IsSectionCollapsed = true;
        var window = new FileBoxWindow([first, second, third]);
        try
        {
            show(window);
            var before = (ItemsControl)window.FindName("SectionsBefore");
            var after = (ItemsControl)window.FindName("SectionsAfter");
            var header = (ContentControl)window.FindName("ActiveSectionHeader");
            var list = (ItemsControl)window.FindName("FileList");
            var strip = (FrameworkElement)window.FindName("TabStripHost");
            until(() => before.Items.Count == 1 && after.Items.Count == 1, "分区显示应把当前分区以外的分区排在上下");

            var above = (FileBoxWindow.SectionView)before.Items[0]!;
            var below = (FileBoxWindow.SectionView)after.Items[0]!;
            Check(above.Title == "第一" && below.Title == "第三" && header.Visibility == Visibility.Visible
                && strip.Visibility == Visibility.Collapsed,
                "分区按顺序上下排列、当前分区显示标题、不显示标签条");
            Check(above.Tiles.Count == 2 && below.Tiles.Count == 0,
                "展开的分区列出磁贴，收起的分区不生成磁贴");
            Check(list.Items.Count == 1, "当前分区仍由原来的列表承载");

            window.SwitchActiveTab(first.Id);
            pump();
            Check(before.Items.Count == 0 && after.Items.Count == 2 && list.Items.Count == 2
                && ((FileBoxWindow.SectionView)after.Items[0]!).Title == "第二",
                "切换当前分区后仍保持分区顺序");

            // 右键其他分区的项目：切到该分区，并对同一项弹出标准单项菜单。
            var target = second.Items[0];
            var secondTile = FindAll<Border>(after).First(border => border.Name == "SectionTile"
                && border.DataContext is FileBoxWindow.FileTile tile && tile.Mapping.Id == target.Id);
            secondTile.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Right)
            {
                RoutedEvent = UIElement.MouseRightButtonUpEvent
            });
            var menu = (ContextMenu)window.FindResource("FileTileContextMenu");
            until(() => menu.IsOpen, "右键其他分区的项目应弹出标准菜单");
            Check(window.State.Id == second.Id
                && menu.PlacementTarget is FrameworkElement { DataContext: FileBoxWindow.FileTile opened } && opened.Mapping.Id == target.Id
                && menu.DataContext is FileBoxWindow.FileTile { } bound && bound.Mapping.Id == target.Id,
                "右键后当前分区换成该项所在分区，菜单作用在同一项上");
            menu.IsOpen = false;
            pump();
            window.SwitchActiveTab(first.Id);
            pump();

            window.SetGroupLayout(FileBoxGroupLayout.Tabs);
            pump();
            Check(before.Items.Count == 0 && after.Items.Count == 0 && header.Visibility == Visibility.Collapsed
                && strip.Visibility == Visibility.Visible && first.GroupLayout == FileBoxGroupLayout.Tabs
                && third.GroupLayout == FileBoxGroupLayout.Tabs,
                "改回标签页后与原来一致：没有分区元素、显示标签条，整组同步");
        }
        finally
        {
            window.CanClose = true;
            window.Close();
            pump();
            Directory.Delete(folder, recursive: true);
        }
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }
            foreach (var nested in FindAll<T>(child))
            {
                yield return nested;
            }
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
