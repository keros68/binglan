using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfOpenFolderDialog = Microsoft.Win32.OpenFolderDialog;

namespace BingLan.App.Windows;

public partial class FileBoxWindow
{
    private void RenameMapping_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FileTile tile)
        {
            return;
        }

        PromptRenameMapping(tile);
    }

    private void PromptRenameMapping(FileTile tile)
    {
        var dialog = new TextPromptDialog(
            "修改显示名称",
            "只修改收纳盒中显示的名称，原文件名不变。留空则恢复原名称。",
            tile.Name)
        {
            Owner = this
        };
        if (RunModalInteraction(() => dialog.ShowDialog() == true))
        {
            RenameMapping(tile, dialog.Value);
        }
    }

    private async void RenameOriginal_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FileTile tile)
        {
            await RenameOriginalAsync(tile);
        }
    }

    protected override bool HandleRenameKey()
    {
        if (!IsTitleEditing && IsFolderView
            && Keyboard.FocusedElement is FrameworkElement { DataContext: FileTile } inFolder
            && FileList.IsAncestorOf(inFolder))
        {
            return true;
        }
        if (!IsTitleEditing
            && Keyboard.FocusedElement is FrameworkElement { DataContext: FileTile focusedTile } focused
            && FileList.IsAncestorOf(focused))
        {
            var selected = SelectedTiles();
            if (selected.Count <= 1 || !_selectedIds.Contains(focusedTile.Mapping.Id))
            {
                // F2 renames the original like Explorer; system entries and missing items
                // have no file to rename, so for them it changes the display name.
                if (focusedTile.IsShellEntry || focusedTile.IsMissing)
                {
                    PromptRenameMapping(focusedTile);
                }
                else
                {
                    _ = RenameOriginalAsync(focusedTile);
                }
                return true;
            }
        }

        return base.HandleRenameKey();
    }

    /// <summary>
    /// Renames the original file or folder on disk, then points every mapping of it (in
    /// all boxes, and of anything inside a renamed folder) at the new path. Renaming
    /// deletes nothing and is reversed by renaming again.
    /// </summary>
    internal async Task<bool> RenameOriginalAsync(FileTile tile)
    {
        if (_renamingOriginal || _deletingOriginal || _movingOriginal)
        {
            return false;
        }

        var oldPath = tile.Path;
        (bool Exists, bool IsDirectory) probe;
        _renamingOriginal = true;
        try
        {
            // An offline network path can take long to answer, so the check runs off the UI thread.
            probe = await Task.Run(() =>
            {
                var directory = Directory.Exists(oldPath);
                return (directory || File.Exists(oldPath), directory);
            }).WaitAsync(RenameProbeTimeout);
        }
        catch (TimeoutException)
        {
            StatusText.Text = "此位置暂时无法访问，请稍后再试";
            return false;
        }
        finally
        {
            _renamingOriginal = false;
        }

        // The box may have closed, or the item gone, while the check ran.
        if (_closeCts.IsCancellationRequested || !State.Items.Any(mapping => mapping.Id == tile.Mapping.Id))
        {
            return false;
        }

        var isDirectory = probe.IsDirectory;
        var block = OriginalFileRenameRules.Check(oldPath, probe.Exists, RecycleBin.ProtectedFolders());
        if (block != OriginalFileRenameBlock.None)
        {
            StatusText.Text = OriginalFileRenameRules.Describe(block);
            return false;
        }

        var parts = OriginalFileRenameRules.SplitName(oldPath, isDirectory);
        var description = isDirectory
            ? "修改文件夹在磁盘上的名称，收纳盒同步更新。"
            : "修改文件在磁盘上的名称，收纳盒同步更新。";
        string? newPath = null;
        var input = parts.Editable;
        int? selectLength = parts.SelectLength;
        while (newPath is null)
        {
            var dialog = new TextPromptDialog("重命名", description, input, selectLength)
            {
                Owner = this
            };
            if (!RunModalInteraction(() => dialog.ShowDialog() == true))
            {
                return false;
            }
            input = dialog.Value;
            selectLength = null;
            newPath = OriginalFileRenameRules.BuildTargetPath(oldPath, input, parts.HiddenSuffix, out var error);
            if (newPath is null)
            {
                if (error is null)
                {
                    return false;
                }
                // Ask again with the reason in place of the explanation.
                description = error;
            }
        }

        _renamingOriginal = true;
        OriginalFileRenameResult result;
        string? strandedPath = null;
        try
        {
            result = await Task.Run(() =>
            {
                var outcome = OriginalFileRenameRules.Rename(oldPath, newPath, Directory.Move, out var stranded);
                strandedPath = stranded;
                return outcome;
            });
        }
        finally
        {
            _renamingOriginal = false;
        }
        if (result != OriginalFileRenameResult.Renamed)
        {
            StatusText.Text = result == OriginalFileRenameResult.NameTaken
                ? $"已有名为“{Path.GetFileName(newPath)}”的项目，未重命名"
                : strandedPath is not null
                    ? $"未能重命名，文件夹暂时名为“{Path.GetFileName(strandedPath)}”，请在资源管理器中改回“{Path.GetFileName(oldPath)}”"
                    : "未能重命名，文件可能正在使用或没有权限";
            return false;
        }

        // The rename is done; rewrite before any further await, so the desktop watcher's next
        // pass already sees the new path as mapped instead of importing it again.
        // Every open box first saves its visible tiles into its state, so the rewrite (which
        // may also drop duplicates) is not undone by a later capture.
        // The file is renamed either way; a box closed meanwhile still gets its mappings rewritten.
        var open = !_closeCts.IsCancellationRequested;
        var others = OtherBoxes();
        if (open)
        {
            CaptureState();
        }
        foreach (var other in others)
        {
            other.CaptureState();
        }
        OriginalFileRenameRules.RewritePaths(AllBoxStates(), oldPath, newPath);
        foreach (var other in others)
        {
            other.ReloadAfterOriginalRename();
        }
        NotifyStateChanged();
        if (open)
        {
            ReloadItems();
            PruneSelection();
            StatusText.Text = $"已重命名为“{FileMappingService.GetDisplayName(newPath)}”";
        }
        return true;
    }

    /// <summary>Redraws the visible tab after another box renamed an original it maps.</summary>
    internal void ReloadAfterOriginalRename()
    {
        ReloadItems();
        PruneSelection();
    }

    internal void RenameMapping(FileTile tile, string displayName)
    {
        CaptureState();
        if (FileMappingService.Rename(State, tile.Mapping.Id, displayName))
        {
            tile.RefreshName();
            NotifyStateChanged();
        }
    }

    /// <summary>
    /// Moves this PC, the Recycle Bin, Downloads and the desktop folder to the given box;
    /// they are places, not apps or files.
    /// </summary>
    internal void MoveSystemPlacesTo(FileBoxWindow target) =>
        MoveSystemPlacesToTab(target, target.State);

    internal void MoveSystemPlacesToTab(FileBoxWindow targetWindow, FileBoxState targetTab)
    {
        CaptureState();
        var places = new[] { KnownFolders.GetDownloadsPath(), DesktopFolderPath() };
        foreach (var sourceTab in _tabs.ToList())
        {
            if (sourceTab.Id == targetTab.Id)
            {
                continue;
            }

            var matchingIds = sourceTab.Items
                .Where(item => FileMappingService.IsShellEntry(item.Path)
                    || places.Any(place => string.Equals(place, item.Path, StringComparison.OrdinalIgnoreCase)))
                .Select(item => item.Id)
                .ToList();
            if (matchingIds.Count > 0)
            {
                TransferMappingIdsBetweenTabs(
                    this,
                    sourceTab,
                    targetWindow,
                    targetTab,
                    matchingIds,
                    copyOnly: false);
            }
        }
    }

    internal void TransferMapping(FileTile tile, FileBoxWindow target)
    {
        CaptureState();
        target.CaptureState();
        if (!FileMappingService.Transfer(State, target.State, tile.Mapping.Id))
        {
            StatusText.Text = $"“{target.State.Title}”中已有这个项目";
            return;
        }
        _tabIconCache.Remove(tile.Mapping);

        _items.Remove(tile);
        _selectedIds.Remove(tile.Mapping.Id);
        RefreshCount();
        NotifyStateChanged();
        var transferred = target.CreateTile(tile.Mapping, tile.Icon);
        transferred.IsMissing = tile.IsMissing;
        target._items.Add(transferred);
        target.RefreshCount();
        target.NotifyStateChanged();
        StatusText.Text = $"已转移到“{target.State.Title}”";
    }

    private void RelinkFile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FileTile tile)
        {
            BeginRelink(tile);
        }
    }

    private void RelinkFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FileTile tile)
        {
            return;
        }

        var dialog = new WpfOpenFolderDialog
        {
            Title = "选择用于重新定位的文件夹"
        };
        if (RunModalInteraction(() => dialog.ShowDialog(this) == true))
        {
            ApplyRelink(tile, dialog.FolderName);
        }
    }

    private void BeginRelink(FileTile tile)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = "选择用于重新定位的文件",
            CheckFileExists = true
        };
        if (RunModalInteraction(() => dialog.ShowDialog(this) == true))
        {
            ApplyRelink(tile, dialog.FileName);
        }
    }

    private void ApplyRelink(FileTile tile, string newPath)
    {
        CaptureState();
        if (!FileMappingService.Relink(State, tile.Mapping.Id, newPath))
        {
            StatusText.Text = "重新定位失败，请确认所选项目存在";
            return;
        }

        var movedFrom = ReleaseFromOtherBoxes(State, [tile.Mapping]);
        ReloadItems();
        NotifyStateChanged();
        StatusText.Text = "已重新定位映射" + FormatMovedFrom(movedFrom);
    }

    private void Open(FileTile tile)
    {
        if (tile.IsShellEntry)
        {
            StartShell(new ProcessStartInfo("explorer.exe", tile.Path) { UseShellExecute = true });
            return;
        }

        var exists = File.Exists(tile.Path) || Directory.Exists(tile.Path);
        if (exists == tile.IsMissing)
        {
            // The item appeared or disappeared since the card was drawn; redraw its state.
            RefreshTile(tile);
        }
        if (!exists)
        {
            StatusText.Text = IsUnclaimedDesktop || IsFolderView
                ? "原文件或文件夹当前不可用"
                : "原文件或文件夹已不存在，已标记为“已失效”，可重新定位或移除";
            return;
        }
        StartShell(new ProcessStartInfo(tile.Path) { UseShellExecute = true });
    }

    // Opening can fail (no app for the file type, the elevation prompt declined); the card
    // says so instead of the app closing.
    private async void StartShell(ProcessStartInfo start)
    {
        if (await ShellLauncher.StartAsync(start) is { } failure)
        {
            StatusText.Text = ShellLauncher.OpenFailureMessage(failure);
        }
    }

    // “+”是用户找“新建盒子”时最先看的地方，这里和卡片右键菜单的「新建」走同一入口。
    private void NewFileBox_Click(object sender, RoutedEventArgs e) => RequestNewWidget(NewWidgetKind.FileBox);

    private void MarqueeNewFileBox_Click(object sender, RoutedEventArgs e) => RequestMarqueeFileBox();

    private async void AddSystemEntryMyComputer_Click(object sender, RoutedEventArgs e) =>
        await AddSystemEntryAsync(MyComputerEntry, "此电脑");

    private async void AddSystemEntryRecycleBin_Click(object sender, RoutedEventArgs e) =>
        await AddSystemEntryAsync(RecycleBinEntry, "回收站");

    private async void AddSystemEntryDownloads_Click(object sender, RoutedEventArgs e)
    {
        var path = KnownFolders.GetDownloadsPath();
        if (string.IsNullOrEmpty(path))
        {
            StatusText.Text = "无法定位下载文件夹";
            return;
        }
        await AddSystemEntryAsync(path, "下载");
    }

    private async void AddSystemEntryDesktop_Click(object sender, RoutedEventArgs e) =>
        await AddSystemEntryAsync(DesktopFolderPath(), "桌面");

    internal Func<string> DesktopFolderPath { get; init; } = static () =>
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>Adds a folder or system location under a fixed display name, such as “下载”.</summary>
    internal Task<bool> AddNamedEntryAsync(string path, string title) => AddSystemEntryAsync(path, title);

    private async Task<bool> AddSystemEntryAsync(string path, string title)
    {
        if (IsFolderView)
        {
            StatusText.Text = FolderViewDropStatus;
            return false;
        }
        var targetTab = State;
        var (icon, isMissing) = await Task.Run(() => (
            ShellIconProvider.GetIcon(path),
            !FileMappingService.IsShellEntry(path) && !File.Exists(path) && !Directory.Exists(path)));
        if (_closeCts.IsCancellationRequested || !ContainsBox(targetTab.Id))
        {
            return false;
        }
        CaptureState();
        var added = FileMappingService.AddSystemEntry(targetTab, path, title);
        if (added == 0)
        {
            StatusText.Text = "该系统入口已存在";
            return false;
        }

        var mapping = targetTab.Items.Single(item => item.Path == path);
        if (targetTab.Id == State.Id)
        {
            var tile = new FileTile(mapping, icon) { IsMissing = isMissing };
            _items.Add(tile);
            RefreshCount();
            NotifyStateChanged();
            if (IsLoaded)
            {
                AnimateTileEnter([tile]);
            }
            StatusText.Text = $"已添加“{title}”";
        }
        else
        {
            if (icon is not null)
            {
                _tabIconCache.Store(mapping, icon, isMissing);
            }
            RefreshTabStripItems();
            NotifyStateChanged();
            StatusText.Text = $"已向“{targetTab.Title}”添加“{title}”";
        }
        return true;
    }
}
