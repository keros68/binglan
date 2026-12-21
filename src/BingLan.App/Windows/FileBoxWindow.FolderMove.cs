using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using BingLan.App.Services;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class FileBoxWindow
{
    private sealed record FolderDrop(FrameworkElement Container, FileTile Tile, string[] Files,
        DirectoryIdentity? Identity = null);

    private string[]? _draggedDesktopFiles;
    private FolderDrop? _folderHover;
    private FolderDrop? _pendingFolderMove;
    private bool _movingOriginal;
    internal Func<string, bool> ConfirmFolderMove { get; set; }

    private void ClearDropIndicators()
    {
        _folderHover = null;
        FolderMoveHint.Visibility = Visibility.Collapsed;
        FolderMoveIndicator.Visibility = Visibility.Collapsed;
        FileReorderIndicator.Visibility = Visibility.Collapsed;
    }

    private async void TrackFolderDrop(FrameworkElement container, FileTile tile, bool center)
    {
        if (!center || !IsUnclaimedDesktop || _draggedDesktopFiles is not { Length: > 0 } files
            || tile.IsMissing || tile.IsShellEntry || _movingOriginal || _deletingOriginal || _renamingOriginal)
        {
            ClearDropIndicators();
            return;
        }
        if (_folderHover?.Container == container && _folderHover.Tile == tile)
        {
            return;
        }

        ClearDropIndicators();
        var hover = _folderHover = new FolderDrop(container, tile, files);
        // OLE 拖动时鼠标停住也要显示提示。离开后即使回到同一格，也要重新计时。
        await Task.Delay(500);
        if (!ReferenceEquals(_folderHover, hover))
        {
            return;
        }
        var identity = await Task.Run(() =>
        {
            var desktop = DesktopFolderPath();
            return RecycleBin.IsOnFixedLocalDrive(desktop)
                && UnclaimedDesktopRules.CanMoveIntoFolder(desktop, files, tile.Path)
                ? DirectoryIdentity.Read(tile.Path) : null;
        });
        if (identity is null || !ReferenceEquals(_folderHover, hover)
            || FileList.ItemContainerGenerator.ItemFromContainer(container) != tile)
        {
            return;
        }

        _folderHover = hover with { Identity = identity };
        var origin = container.TranslatePoint(new Point(), FileReorderOverlay);
        FileReorderIndicator.Visibility = Visibility.Collapsed;
        FolderMoveIndicator.Width = container.ActualWidth;
        FolderMoveIndicator.Height = container.ActualHeight;
        Canvas.SetLeft(FolderMoveIndicator, origin.X);
        Canvas.SetTop(FolderMoveIndicator, origin.Y);
        FolderMoveIndicator.Visibility = Visibility.Visible;
        FolderMoveLabel.Text = $"移动到此文件夹 · {Path.GetFileName(tile.Path)}";
        FolderMoveHint.Visibility = Visibility.Visible;
    }

    private async Task MoveDesktopFilesAsync(FolderDrop move)
    {
        if (!IsUnclaimedDesktop || IsClosingOrClosed || _movingOriginal || _deletingOriginal || _renamingOriginal
            || move.Identity is not { } identity || !_items.Contains(move.Tile))
        {
            return;
        }

        var folder = move.Tile.Path;
        var files = move.Files;
        var names = string.Join("\n", files.Take(8).Select(path => $"· {Path.GetFileName(path)}"));
        if (files.Length > 8)
        {
            names += $"\n… 共 {files.Length} 个文件";
        }
        var prompt = $"将以下原文件从桌面移动到此文件夹吗？\n{folder}\n\n{names}\n\n移动后可在资源管理器中按 Ctrl+Z 撤销。";
        if (!RunModalInteraction(() => ConfirmFolderMove(prompt)))
        {
            return;
        }

        _movingOriginal = true;
        FolderMoveOutcome result;
        try
        {
            result = await ShellFileOperation.MoveAsync(DesktopFolderPath(), files, folder, identity,
                new WindowInteropHelper(this).Handle);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            result = new(FolderMoveResult.Incomplete);
        }
        finally
        {
            _movingOriginal = false;
        }

        // 桌面监听统一同步移动、部分成功和资源管理器撤销后的实际内容。
        if (IsClosingOrClosed)
        {
            return;
        }
        if (result.Status == FolderMoveResult.Moved)
        {
            StatusText.Text = $"已移入“{Path.GetFileName(folder)}”，可在资源管理器中按 Ctrl+Z 撤销";
            if (result.Renamed is not { Count: > 0 })
            {
                return;
            }
        }
        var message = result.Status switch
        {
            FolderMoveResult.Moved => StatusText.Text,
            FolderMoveResult.Conflict => "目标文件夹已有同名项目，未移动任何文件。",
            FolderMoveResult.Unavailable => "文件或目标文件夹已更改或不可用，未移动任何文件。",
            _ => "移动未全部完成，请在资源管理器中检查桌面和目标文件夹。"
        };
        if (result.Renamed is { Count: > 0 } renamed)
        {
            var changes = string.Join("\n", renamed.Take(8).Select(pair => $"{pair.Original} → {pair.Actual}"));
            message += $"\n\n移动时出现同名项目，Windows 为 {renamed.Count} 个文件另取了名称。\n{changes}";
            if (renamed.Count > 8)
            {
                message += $"\n其余 {renamed.Count - 8} 个请在目标文件夹中查看。";
            }
        }
        RunModalInteraction(() => MessageBox.Show(this, message, "移动原文件", MessageBoxButton.OK, MessageBoxImage.Information));
    }
}
