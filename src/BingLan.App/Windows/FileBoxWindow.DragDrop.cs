using System.Windows;
using System.Windows.Controls;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class FileBoxWindow
{
    private static InternalBoxDragPayload? GetBoxDragPayload(System.Windows.DragEventArgs e) =>
        e.Data.GetDataPresent(InternalBoxDragFormat)
            ? e.Data.GetData(InternalBoxDragFormat) as InternalBoxDragPayload
            : null;

    private void Window_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        var payload = GetBoxDragPayload(e);
        if (payload?.SourceBoxId == State.Id)
        {
            e.Effects = System.Windows.DragDropEffects.None;
            if (GetFileReorderTarget(e, payload) is { } destination)
            {
                TrackFolderDrop(destination.Container, destination.Tile, destination.Center);
                if (FolderMoveIndicator.Visibility != Visibility.Visible)
                {
                    ShowFileReorderIndicator(destination.Container, destination.After);
                }
                e.Effects = System.Windows.DragDropEffects.Link;
            }
            else
            {
                ClearDropIndicators();
            }
            e.Handled = true;
            return;
        }

        ClearDropIndicators();
        if (RejectIncomingUnclaimedDrop(e, payload))
        {
            return;
        }

        if (payload is not null)
        {
            if (payload.MappingIds.Length == 0)
            {
                e.Effects = System.Windows.DragDropEffects.None;
                e.Handled = true;
                return;
            }

            // Plain drag between boxes transfers the mapping; holding Ctrl copies the mapping
            // while keeping it in the source box. Originals on disk are never touched.
            e.Effects = (e.KeyStates & System.Windows.DragDropKeyStates.ControlKey) != 0
                ? System.Windows.DragDropEffects.Copy
                : System.Windows.DragDropEffects.Link;
            e.Handled = true;
            return;
        }

        // A tile dragged within its own box is not a new item.
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] dragged
            && dragged.All(path => _items.Any(tile => string.Equals(tile.Path, path, StringComparison.OrdinalIgnoreCase))))
        {
            e.Effects = System.Windows.DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Link
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private bool RejectIncomingUnclaimedDrop(System.Windows.DragEventArgs e, InternalBoxDragPayload? payload)
    {
        if (IsFolderView && (payload is not null || e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)))
        {
            StatusText.Text = FolderViewDropStatus;
            e.Effects = System.Windows.DragDropEffects.None;
            e.Handled = true;
            return true;
        }
        if (!IsUnclaimedDesktop || payload?.SourceBoxId == State.Id
            || (payload is null && !e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)))
        {
            return false;
        }

        StatusText.Text = UnclaimedAddStatus;
        e.Effects = System.Windows.DragDropEffects.None;
        e.Handled = true;
        return true;
    }

    private async void Window_Drop(object sender, System.Windows.DragEventArgs e)
    {
        var ready = FolderMoveIndicator.Visibility == Visibility.Visible ? _folderHover : null;
        ClearDropIndicators();
        var restoreCollapse = BeginExternalDropCleanup();
        var payload = GetBoxDragPayload(e);
        if (RejectIncomingUnclaimedDrop(e, payload))
        {
            EndExternalDropCleanup(restoreCollapse);
            return;
        }
        if (payload is not null)
        {
            e.Handled = true;
            if (payload.SourceBoxId == State.Id)
            {
                if (GetFileReorderTarget(e, payload) is { } destination)
                {
                    if (ready is not null && destination.Center && ready.Tile == destination.Tile
                        && ready.Container == destination.Container && IsUnclaimedDesktop)
                    {
                        // 等 OLE 拖放退出后再打开确认框，不向外部目标提供 Move。
                        _pendingFolderMove = ready;
                        e.Effects = DragDropEffects.Link;
                    }
                    else
                    {
                        ReorderMappings(payload.MappingIds, destination.Tile.Mapping.Id, destination.After);
                    }
                }
            }
            else if (ResolveBoxAndTab(payload.SourceBoxId) is { } resolved)
            {
                var copyOnly = (e.KeyStates & System.Windows.DragDropKeyStates.ControlKey) != 0;
                TransferMappingIdsBetweenTabs(
                    resolved.Window,
                    resolved.Tab,
                    this,
                    State,
                    payload.MappingIds,
                    copyOnly);
            }
        }
        else if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths)
        {
            await AddMappingsWithStatusAsync(paths);
        }
        EndExternalDropCleanup(restoreCollapse);
    }

    private (FrameworkElement Container, FileTile Tile, bool After, bool Center)? GetFileReorderTarget(
        System.Windows.DragEventArgs e, InternalBoxDragPayload payload)
    {
        if (State.IsCollapsed || payload.MappingIds.Length == 0
            || (e.KeyStates & System.Windows.DragDropKeyStates.ControlKey) != 0
            || e.OriginalSource is not DependencyObject source
            || ItemsControl.ContainerFromElement(FileList, source) is not FrameworkElement container
            || FileList.ItemContainerGenerator.ItemFromContainer(container) is not FileTile tile
            || payload.MappingIds.Contains(tile.Mapping.Id))
        {
            return null;
        }

        var position = e.GetPosition(container);
        var list = State.ViewMode == FileBoxViewMode.List;
        var offset = list ? position.Y : position.X;
        var extent = list ? container.ActualHeight : container.ActualWidth;
        return (container, tile, offset >= extent / 2, UnclaimedDesktopRules.IsFolderDropZone(offset, extent));
    }

    private void ShowFileReorderIndicator(FrameworkElement container, bool after)
    {
        const double thickness = 2;
        var position = container.TranslatePoint(new System.Windows.Point(), FileReorderOverlay);
        var listMode = State.ViewMode == FileBoxViewMode.List;
        FileReorderIndicator.Width = listMode ? container.ActualWidth : thickness;
        FileReorderIndicator.Height = listMode ? thickness : container.ActualHeight;
        Canvas.SetLeft(FileReorderIndicator, position.X + (!listMode && after ? container.ActualWidth - thickness : 0));
        Canvas.SetTop(FileReorderIndicator, position.Y + (listMode && after ? container.ActualHeight - thickness : 0));
        FileReorderIndicator.Visibility = Visibility.Visible;
    }

    private void ReorderMappings(Guid[] mappingIds, Guid targetId, bool after)
    {
        CaptureState();
        if (FileMappingService.Reorder(State, mappingIds, targetId, after))
        {
            _pendingSorts.Remove(State.Id);
            ReloadItems();
            NotifyStateChanged();
        }
    }
}
