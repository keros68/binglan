using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

internal static class FileTileNameFitTests
{
    internal static void Run(Action<Window> show, Action pump)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-tile-name-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        FileBoxWindow? box = null;
        try
        {
            var path = Path.Combine(directory, "一个很长很长需要折成两行显示的文件名称示例.txt");
            File.WriteAllText(path, "x");
            var state = new FileBoxState { Title = "文件名高度" };
            FileMappingService.AddExisting(state, [path]);
            box = new FileBoxWindow(state);
            show(box);

            foreach (var level in new[] { IconSizeLevel.Small, IconSizeLevel.Standard, IconSizeLevel.Large })
            {
                box.SetIconSize(level);
                box.UpdateLayout();
                pump();
                var name = FindVisualChildren<TextBlock>(box).Single(text => text.Name == "TileName");
                var host = (FrameworkElement)VisualTreeHelper.GetParent(name);
                var lines = IconSizeRules.FileBoxNameLineHeight(level) * IconSizeRules.FileBoxNameMaxLines;
                Assert(Math.Abs(name.FontSize - IconSizeRules.FileBoxNameFontSize(level)) < 0.01,
                    $"{level} 档文件名字号应为 {IconSizeRules.FileBoxNameFontSize(level)}，实际 {name.FontSize}");
                var actualDpi = VisualTreeHelper.GetDpi(box);
                CheckLines(actualDpi.DpiScaleY);
                // Apply fractional DPI only to this window's visual tree, never to Windows.
                foreach (var scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0, 2.25 })
                {
                    VisualTreeHelper.SetRootDpi(box, new DpiScale(scale, scale));
                    name.InvalidateMeasure();
                    box.UpdateLayout();
                    CheckLines(scale);
                }
                VisualTreeHelper.SetRootDpi(box, actualDpi);

                void CheckLines(double scale)
                {
                    Assert(Math.Abs(name.ActualHeight - lines) < 0.5,
                        $"{level} 档在 {scale:P0} 下长文件名应折成两行，实际高度 {name.ActualHeight}");
                    Assert(host.ActualHeight + 0.5 >= name.ActualHeight,
                        $"{level} 档在 {scale:P0} 下文件名区域只有 {host.ActualHeight}，放不下 {name.ActualHeight} 高的两行文字");
                }
            }
        }
        finally
        {
            if (box is not null)
            {
                box.CanClose = true;
                box.Close();
            }
            pump();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }
            foreach (var nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
