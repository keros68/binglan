using System.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class TodoWidgetWindow
{
    // ------------------------------------------------------------------
    // Linked documents: files or folders an entry keeps one click away.

    // Handled on the row so the text box below never pastes a dropped path into the
    // entry's text.
    private void TodoRow_PreviewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            && (sender as FrameworkElement)?.DataContext is TodoItemState)
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            e.Handled = true;
            return;
        }
        e.Effects = System.Windows.DragDropEffects.None;
    }

    private void TodoRow_PreviewDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            || (sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        e.Handled = true;
        LinkDroppedPaths(item, e.Data);
    }

    /// <summary>Links the files of one drop to an entry; the seam the drop handler uses.</summary>
    internal void LinkDroppedPaths(TodoItemState item, System.Windows.IDataObject data)
    {
        if (data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths
            && TodoService.AddLinkedPaths(item, paths) > 0)
        {
            NotifyStateChanged();
        }
    }

    private void LinkFiles_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "关联文件",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true && TodoService.AddLinkedPaths(item, dialog.FileNames) > 0)
        {
            NotifyStateChanged();
        }
    }

    private void LinkFolders_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "关联文件夹",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true && TodoService.AddLinkedPaths(item, dialog.FolderNames) > 0)
        {
            NotifyStateChanged();
        }
    }

    private void LinkedPath_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is string path)
        {
            _ = OpenLinkedPathAsync(path);
        }
    }

    // A missing target fails quietly: the entry keeps the link, so the user can drop
    // the moved file again instead of losing anything.
    private static async System.Threading.Tasks.Task OpenLinkedPathAsync(string path) =>
        await Services.ShellLauncher.StartAsync(new System.Diagnostics.ProcessStartInfo(path)
        {
            UseShellExecute = true
        });

    private void RemoveLinkedPath_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not string path)
        {
            return;
        }
        if (OwningItem(element) is { } item && TodoService.RemoveLinkedPath(item, path))
        {
            NotifyStateChanged();
        }
    }
}
