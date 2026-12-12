using System.IO;
using System.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;
using WpfOpenFolderDialog = Microsoft.Win32.OpenFolderDialog;

namespace BingLan.App.Windows;

/// <summary>
/// A file box that shows a folder's contents read-only. The tiles come from the folder, not
/// from the box's mappings, so nothing here may write them back into <see cref="State"/>:
/// <see cref="CaptureState"/> skips the items, and adding, removing, reordering, renaming and
/// deleting are all switched off. Opening, copying and dragging out keep working.
/// </summary>
public partial class FileBoxWindow
{
    private const string FolderViewDropStatus = "文件夹收纳盒只显示文件夹里的内容，不能放入文件";
    private const string FolderViewUnavailableStatus = "文件夹当前不可用";
    private long _folderViewRevision;

    /// <summary>Whether this box shows a folder instead of its own mappings.</summary>
    internal bool IsFolderView => State.SourceFolder is not null;

    /// <summary>The user chose a folder for a new folder box.</summary>
    internal event Action<FileBoxWindow, string>? NewFolderBoxRequested;

    /// <summary>The box started or stopped showing a folder; the watched folders change.</summary>
    internal event Action<FileBoxWindow>? FolderViewChanged;

    /// <summary>Lists the folder again, off the UI thread; a newer request wins.</summary>
    internal async Task RefreshFolderViewAsync()
    {
        if (State.SourceFolder is not { } folder || IsClosingOrClosed)
        {
            return;
        }
        var revision = ++_folderViewRevision;
        var newestFirst = State.SourceFolderNewestFirst;
        var token = _closeCts.Token;
        FolderListing listing;
        try
        {
            listing = await Task.Run(() => ReadFolder(folder, newestFirst, token), token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (revision != _folderViewRevision || IsClosingOrClosed || State.SourceFolder != folder)
        {
            return;
        }

        _items.Clear();
        ClearSelection();
        if (listing.Unavailable)
        {
            RefreshCount();
            StatusText.Text = FolderViewUnavailableStatus;
            return;
        }
        var tiles = listing.Entries
            .Select((entry, order) => CreateTile(new FileMappingState { Path = entry.FullPath, Order = order }, icon: null))
            .ToList();
        foreach (var tile in tiles)
        {
            _items.Add(tile);
        }
        RefreshCount();
        StatusText.Text = FolderViewRules.FormatOverflow(tiles.Count, listing.Total, listing.CountCapped) ?? string.Empty;
        await ProbeTilesAsync(tiles, loadMissingIcons: true);
    }

    private sealed record FolderListing(IReadOnlyList<FolderViewEntry> Entries, int Total, bool CountCapped, bool Unavailable);

    private static FolderListing ReadFolder(string folder, bool newestFirst, CancellationToken token)
    {
        try
        {
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists)
            {
                return new FolderListing([], 0, false, Unavailable: true);
            }
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = 0
            };
            // Reads the whole folder once, keeping only the entries that will show, so the
            // order covers every entry and memory stays bounded.
            var collector = new FolderViewCollector(newestFirst);
            var capped = false;
            foreach (var info in directory.EnumerateFileSystemInfos("*", options))
            {
                token.ThrowIfCancellationRequested();
                var isDirectory = (info.Attributes & FileAttributes.Directory) != 0;
                if (FolderViewRules.ShouldSkip(info.Name, info.Attributes, isDirectory))
                {
                    continue;
                }
                if (collector.Total >= FolderViewRules.CountCeiling)
                {
                    capped = true;
                    break;
                }
                collector.Add(new FolderViewEntry(info.Name, info.FullName, isDirectory, info.LastWriteTimeUtc));
            }
            return new FolderListing(collector.Shown, collector.Total, capped, Unavailable: false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Security.SecurityException or ArgumentException)
        {
            return new FolderListing([], 0, false, Unavailable: true);
        }
    }

    private string? PickFolder(string title)
    {
        var dialog = new WpfOpenFolderDialog { Title = title };
        return RunModalInteraction(() => dialog.ShowDialog(this) == true) ? dialog.FolderName : null;
    }

    private void NewFolderBox_Click(object sender, RoutedEventArgs e)
    {
        if (PickFolder("选择要在新收纳盒里显示的文件夹") is { } folder)
        {
            NewFolderBoxRequested?.Invoke(this, folder);
        }
    }

    private void ShowFolderInBox()
    {
        if (!FolderViewRules.CanShowFolder(State)
            || PickFolder("选择要在这个收纳盒里显示的文件夹") is not { } folder)
        {
            return;
        }
        var keepTitle = !WidgetTitleRules.IsDefaultFileBoxTitle(State.Title);
        FolderViewRules.ShowFolder(State, folder);
        if (!keepTitle)
        {
            ApplyWidgetTitle(FolderViewRules.TitleFor(folder));
        }
        EnterFolderView();
    }

    private void StopShowingFolder()
    {
        if (!IsFolderView)
        {
            return;
        }
        State.SourceFolder = null;
        State.SourceFolderNewestFirst = false;
        _folderViewRevision++;
        _items.Clear();
        StatusText.Text = string.Empty;
        ApplyFolderViewChrome();
        RefreshCount();
        NotifyStateChanged();
        FolderViewChanged?.Invoke(this);
    }

    /// <summary>Applies a newly chosen folder: chrome, listing, saving and watching.</summary>
    internal void EnterFolderView()
    {
        ApplyFolderViewChrome();
        NotifyStateChanged();
        FolderViewChanged?.Invoke(this);
        _ = RefreshFolderViewAsync();
    }

    private void SetFolderSort(bool newestFirst)
    {
        State.SourceFolderNewestFirst = newestFirst;
        NotifyStateChanged();
        _ = RefreshFolderViewAsync();
    }

    private void OpenSourceFolder()
    {
        if (State.SourceFolder is { } folder)
        {
            StartShell(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
    }

    /// <summary>Shows only the controls that make sense for the current kind of box.</summary>
    private void ApplyFolderViewChrome()
    {
        var folderView = IsFolderView;
        AutoOrganizeButton.Visibility = folderView ? Visibility.Collapsed : Visibility.Visible;
        AddButton.ToolTip = folderView ? "在资源管理器中打开或新建收纳盒" : "添加文件、文件夹或桌面项目，也可新建收纳盒";
        AddButton.ContextMenu?.Items.OfType<FrameworkElement>().ToList().ForEach(element =>
        {
            var tag = element.Tag as string;
            element.Visibility = tag switch
            {
                "AddContent" => folderView ? Visibility.Collapsed : Visibility.Visible,
                "FolderViewOnly" => folderView ? Visibility.Visible : Visibility.Collapsed,
                _ => element.Visibility
            };
        });
        SortButton.ContextMenu?.Items.OfType<FrameworkElement>().ToList().ForEach(element =>
        {
            var tag = element.Tag as string;
            element.Visibility = tag switch
            {
                "MappingSort" => folderView ? Visibility.Collapsed : Visibility.Visible,
                "FolderSort" => folderView ? Visibility.Visible : Visibility.Collapsed,
                _ => element.Visibility
            };
        });
    }

    private void FolderSortName_Click(object sender, RoutedEventArgs e) => SetFolderSort(newestFirst: false);

    private void FolderSortNewest_Click(object sender, RoutedEventArgs e) => SetFolderSort(newestFirst: true);

    private void OpenSourceFolder_Click(object sender, RoutedEventArgs e) => OpenSourceFolder();
}
