using System.IO;
using System.Windows;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Services;
using Button = System.Windows.Controls.Button;

namespace BingLan.App.Windows;

public partial class FileBoxWindow
{
    private void FileTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || _singleClickFileTiles.Remove(button))
        {
            return;
        }

        if (button.DataContext is not FileTile tile)
        {
            return;
        }

        if (!IsFolderView && !IsUnclaimedDesktop && tile.IsMissing && FileMappingService.IsMissing(tile.Mapping))
        {
            BeginRelink(tile);
            return;
        }

        Open(tile);
        ClearSelection();
        ClearTileFocus();
        ItemOpened?.Invoke();
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FileTile tile)
        {
            Open(tile);
            ClearSelection();
            ClearTileFocus();
            ItemOpened?.Invoke();
        }
    }

    private void OpenFileLocation_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FileTile tile || tile.IsShellEntry)
        {
            return;
        }
        StartShell(ShellLauncher.CreateSelectInExplorerRequest(tile.Path));
    }

    private void CopyFile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FileTile tile)
        {
            CopyToClipboard([tile]);
        }
    }

    private void BatchCopyFiles_Click(object sender, RoutedEventArgs e) => CopyToClipboard(SelectedTiles());

    /// <summary>
    /// Puts the originals on the clipboard as a file copy, the same as Ctrl+C in Explorer;
    /// pasting makes a copy and the original stays where it is.
    /// </summary>
    private static void CopyToClipboard(IEnumerable<FileTile> tiles)
    {
        var paths = new System.Collections.Specialized.StringCollection();
        foreach (var tile in tiles.Where(tile => !tile.IsShellEntry && !tile.IsMissing))
        {
            paths.Add(tile.Path);
        }
        if (paths.Count == 0)
        {
            return;
        }

        var data = new System.Windows.DataObject();
        data.SetFileDropList(paths);
        // DROPEFFECT_COPY, so Explorer pastes a copy rather than moving the file.
        data.SetData("Preferred DropEffect", new System.IO.MemoryStream(BitConverter.GetBytes(1)));
        try
        {
            System.Windows.Clipboard.SetDataObject(data, true);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another program holds the clipboard; the user can simply try again.
        }
    }

    private async void RefreshIcon_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FileTile tile)
        {
            return;
        }

        LauncherIconCache.Remove(LauncherIconCache.KeyForFileBoxPath(tile.Path));
        ShellIconProvider.InvalidateIconForPath(tile.Path);
        await ProbeTilesAsync([tile], loadMissingIcons: true, forceReloadIcon: true);
    }

    private void FileTileContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.ContextMenu { DataContext: FileTile tile } menu)
        {
            return;
        }

        // Shell namespace entries never resolve to a real path, so relocating or revealing
        // their location in Explorer does not apply to them.
        var locationVisibility = tile.IsShellEntry ? Visibility.Collapsed : Visibility.Visible;
        var deleteVisibility = CanOfferDeleteOriginals && !tile.IsShellEntry && !tile.IsMissing
            ? Visibility.Visible
            : Visibility.Collapsed;
        foreach (var element in menu.Items.OfType<FrameworkElement>()
                     .Where(element => Equals(element.Tag, "DeleteOriginal")))
        {
            element.Visibility = deleteVisibility;
            if (element is System.Windows.Controls.MenuItem delete)
                delete.InputGestureText = IsDeleteOriginalsEnabled() ? "Delete" : string.Empty;
        }
        foreach (var element in menu.Items.OfType<FrameworkElement>()
                     .Where(element => Equals(element.Tag, "RenameOriginal")))
        {
            element.Visibility = tile.IsShellEntry || tile.IsMissing ? Visibility.Collapsed : Visibility.Visible;
        }
        foreach (var element in menu.Items.OfType<FrameworkElement>()
                     .Where(element => Equals(element.Tag, "UnclaimedArea")))
        {
            if (element is System.Windows.Controls.MenuItem revealItem
                && Equals(revealItem.Header, "显示未归类边框与工具栏"))
            {
                revealItem.Visibility = IsUnclaimedDesktop && IsFramelessVisual
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            else
            {
                element.Visibility = IsUnclaimedDesktop ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        foreach (var item in menu.Items.OfType<System.Windows.Controls.MenuItem>())
        {
            if (Equals(item.Tag, "UnclaimedFrameless"))
            {
                item.Visibility = IsUnclaimedDesktop ? Visibility.Visible : Visibility.Collapsed;
                item.IsChecked = _unclaimedFramelessEnabled;
                item.IsEnabled = !IsEdgeDocked && !State.HideWhenIdle;
                continue;
            }
            if (Equals(item.Header, "在盒内打开"))
            {
                item.Visibility = IsFolderView && tile.CanBrowseFolder && !tile.IsMissing
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (Equals(item.Header, "打开所在位置"))
            {
                item.Visibility = locationVisibility;
            }
            else if (Equals(item.Header, "打开方式…"))
            {
                // Only a file has other apps to open it with.
                item.Visibility = !tile.IsShellEntry && !tile.IsMissing && File.Exists(tile.Path)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            else if (Equals(item.Header, "从收纳盒移除（不删文件）"))
            {
                item.Visibility = IsUnclaimedDesktop ? Visibility.Collapsed : Visibility.Visible;
            }
            else if (Equals(item.Header, "重新定位…"))
            {
                item.Visibility = IsUnclaimedDesktop ? Visibility.Collapsed : locationVisibility;
            }
            else if (Equals(item.Header, "移到其他收纳盒"))
            {
                PopulateTransferTargets(item, [tile]);
            }
        }
        if (IsFolderView)
        {
            // 文件夹收纳盒只提供只读操作。
            foreach (var element in menu.Items.OfType<FrameworkElement>())
            {
                if (element is not System.Windows.Controls.MenuItem { Header: "打开" or "在盒内打开" or "打开方式…" or "打开所在位置" or "复制" or "刷新图标" })
                {
                    element.Visibility = Visibility.Collapsed;
                }
            }
        }
    }

    // Windows' own "Open with" dialog: the user picks an app and it opens the file. The file
    // itself is untouched. The call waits until the dialog closes, so it runs on its own STA
    // thread: the cards and the Dock share this UI thread and must keep responding meanwhile.
    private void OpenWith_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FileTile tile || !File.Exists(tile.Path))
        {
            return;
        }
        var path = tile.Path;
        var owner = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var thread = new Thread(() =>
        {
            var info = new NativeMethods.OpenAsInfo { File = path, Flags = NativeMethods.OpenAsExec };
            var result = NativeMethods.SHOpenWithDialog(owner, ref info);
            Dispatcher.BeginInvoke(() =>
            {
                if (IsClosingOrClosed)
                {
                    return;
                }
                if (result >= 0)
                {
                    ItemOpened?.Invoke();
                }
                else if (result != NativeMethods.OpenAsCancelled)
                {
                    StatusText.Text = "无法打开“打开方式”对话框";
                }
            });
        })
        {
            IsBackground = true,
            Name = "BingLan OpenWith"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
}
