using System.IO;
using System.Windows;
using BingLan.App.Services;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class FileBoxWindow
{
    private async void BatchDeleteOriginals_Click(object sender, RoutedEventArgs e)
    {
        await DeleteOriginalsAsync(SelectedTiles());
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        ClearSelection();
        ClearTileFocus();
    }

    /// <summary>
    /// Moves the item's original to the Recycle Bin after the user confirms, then removes
    /// its mapping. Locations that cannot be recycled are refused, never deleted outright.
    /// </summary>
    internal async Task<bool> DeleteOriginalAsync(FileTile tile)
    {
        if (_deletingOriginal || _renamingOriginal || _movingOriginal || !CanOfferDeleteOriginals)
        {
            return false;
        }

        var exists = File.Exists(tile.Path) || Directory.Exists(tile.Path);
        var block = OriginalFileDeleteRules.Check(
            tile.Path,
            exists,
            RecycleBin.IsOnFixedLocalDrive(tile.Path),
            RecycleBin.ProtectedFolders());
        if (block != OriginalFileDeleteBlock.None)
        {
            StatusText.Text = OriginalFileDeleteRules.Describe(block);
            return false;
        }

        if (!TryEnableDeleteOriginals(1) || !RunModalInteraction(() => ConfirmDeleteOriginal(tile)))
        {
            return false;
        }

        var targetTab = State;
        _deletingOriginal = true;
        RecycleResult result;
        try
        {
            result = await RecycleOriginal(tile.Path, new System.Windows.Interop.WindowInteropHelper(this).Handle);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
            or DllNotFoundException or EntryPointNotFoundException)
        {
            result = RecycleResult.Failed;
        }
        finally
        {
            _deletingOriginal = false;
        }

        if (result != RecycleResult.Recycled)
        {
            StatusText.Text = result == RecycleResult.Cancelled
                ? "已取消，原文件未删除"
                : "未能删除，文件可能正在使用或没有权限";
            return false;
        }

        if (targetTab.Id == State.Id)
        {
            AnimateTileExit(tile);
            _items.Remove(tile);
            _selectedIds.Remove(tile.Mapping.Id);
        }
        FileMappingService.Remove(targetTab, tile.Mapping.Id, excludeFromAutomaticCollection: false);
        CaptureState();
        if (targetTab.Id == State.Id)
        {
            RefreshCount();
        }
        RefreshTabStripItems();
        NotifyStateChanged();
        StatusText.Text = $"已将“{tile.Name}”移到回收站";
        return true;
    }

    /// <summary>
    /// Moves several originals to the Recycle Bin after one summary confirmation. Items the
    /// safety rules refuse are skipped up front and reported; like the single-item flow,
    /// locations that cannot be recycled are never deleted outright, and a cancellation
    /// stops the remaining items.
    /// </summary>
    internal async Task<int> DeleteOriginalsAsync(IReadOnlyList<FileTile> tiles)
    {
        if (_deletingOriginal || _renamingOriginal || _movingOriginal || !CanOfferDeleteOriginals || tiles.Count == 0)
        {
            return 0;
        }

        var eligible = new List<FileTile>();
        var blocked = 0;
        foreach (var tile in tiles)
        {
            var exists = File.Exists(tile.Path) || Directory.Exists(tile.Path);
            var block = OriginalFileDeleteRules.Check(
                tile.Path,
                exists,
                RecycleBin.IsOnFixedLocalDrive(tile.Path),
                RecycleBin.ProtectedFolders());
            if (block == OriginalFileDeleteBlock.None)
            {
                eligible.Add(tile);
            }
            else
            {
                blocked++;
            }
        }

        if (eligible.Count == 0)
        {
            if (blocked > 0)
            {
                StatusText.Text = "所选项目都不能移到回收站，未做任何更改";
            }
            return 0;
        }

        if (!TryEnableDeleteOriginals(eligible.Count) || !RunModalInteraction(() => ConfirmDeleteOriginals(eligible)))
        {
            return 0;
        }

        var targetTab = State;
        _deletingOriginal = true;
        var recycled = 0;
        var failed = 0;
        var cancelled = false;
        try
        {
            foreach (var tile in eligible)
            {
                RecycleResult result;
                try
                {
                    result = await RecycleOriginal(
                        tile.Path, new System.Windows.Interop.WindowInteropHelper(this).Handle);
                }
                catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
                    or DllNotFoundException or EntryPointNotFoundException)
                {
                    result = RecycleResult.Failed;
                }

                if (result == RecycleResult.Recycled)
                {
                    if (targetTab.Id == State.Id)
                    {
                        AnimateTileExit(tile);
                        _items.Remove(tile);
                        _selectedIds.Remove(tile.Mapping.Id);
                    }
                    FileMappingService.Remove(targetTab, tile.Mapping.Id, excludeFromAutomaticCollection: false);
                    recycled++;
                }
                else if (result == RecycleResult.Cancelled)
                {
                    cancelled = true;
                    break;
                }
                else
                {
                    failed++;
                }
            }
        }
        finally
        {
            _deletingOriginal = false;
        }

        if (recycled > 0)
        {
            if (targetTab.Id == State.Id)
            {
                ClearSelection();
                RefreshCount();
            }
            CaptureState();
            RefreshTabStripItems();
            NotifyStateChanged();
        }
        StatusText.Text = cancelled
            ? $"已取消，已移到回收站 {recycled} 项，其余未删除"
            : failed > 0
                ? $"已移到回收站 {recycled} 项；{failed} 项未能删除，可能正在使用或没有权限"
                : recycled > 0
                    ? $"已将 {recycled} 项移到回收站"
                    : "未能删除，文件可能正在使用或没有权限";
        return recycled;
    }

    private bool AskDeleteOriginals(IReadOnlyList<FileTile> tiles)
    {
        var names = string.Join("\n", tiles.Select(tile => $"· {tile.Name}").Take(8));
        if (tiles.Count > 8)
        {
            names += $"\n… 共 {tiles.Count} 项";
        }
        return System.Windows.MessageBox.Show(
                this,
                $"将 {tiles.Count} 个项目移到回收站吗？\n\n{names}\n\n删除的是原文件，可以从回收站恢复。",
                "删除到回收站",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private bool TryEnableDeleteOriginals(int count)
    {
        if (IsDeleteOriginalsEnabled())
        {
            return true;
        }
        if (EnableDeleteOriginals is null || !RunModalInteraction(() => ConfirmEnableDeleteOriginals(count)))
        {
            return false;
        }
        EnableDeleteOriginals();
        return IsDeleteOriginalsEnabled();
    }

    private bool AskEnableDeleteOriginals(int count) =>
        System.Windows.MessageBox.Show(
            this,
            "文件收纳盒默认只记录文件位置，“从收纳盒移除”不会动原文件。\n\n"
                + $"“删除到回收站”会把{(count > 1 ? $"这 {count} 个" : "这个")}原文件放进 Windows 回收站，可以从回收站还原。"
                + "\n\n开启后，按住 Ctrl 逐个点选，或按住 Shift 连选，再按 Delete。每次删除前都会请你确认。"
                + "\n可在“设置 → 桌面卡片”中关闭“允许删除原文件到回收站”。\n\n现在开启并继续吗？",
            "开启删除原文件",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    private bool AskDeleteOriginal(FileTile tile)
    {
        var what = Directory.Exists(tile.Path)
            ? $"将文件夹“{tile.Name}”及其中所有内容移到回收站吗？"
            : $"将“{tile.Name}”移到回收站吗？";
        return System.Windows.MessageBox.Show(
                this,
                $"{what}\n\n位置：{tile.Path}\n\n删除的是原文件，可以从回收站恢复。",
                "删除到回收站",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes;
    }
}
