using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private bool _unclaimedDesktopNeedsScan = true;
    private bool _unclaimedDesktopScanned;
    private readonly HashSet<string> _unclaimedHighlightPaths = new(StringComparer.OrdinalIgnoreCase);

    private FileBoxState? UnclaimedDesktopBox =>
        _state.FileBoxes.FirstOrDefault(box => box.IsUnclaimedDesktop);

    private (bool Enabled, bool Frameless, bool TemporarilyHidden) ReadUnclaimedDesktopSettings() =>
        (_state.UnclaimedDesktopEnabled, _state.UnclaimedDesktopFrameless,
            UnclaimedDesktopRules.IsTemporarilyHidden(_state, UnclaimedDesktopBox));

    private (string Short, string Detail) ReadUnclaimedDesktopStatus() =>
        UnclaimedDesktopRules.DescribeStatus(_state, UnclaimedDesktopBox);

    private void SetUnclaimedDesktopFrameless(bool frameless)
    {
        if (frameless == _state.UnclaimedDesktopFrameless)
        {
            return;
        }

        UnclaimedDesktopRules.SetFrameless(_state, frameless);
        if (_windows.OfType<FileBoxWindow>().FirstOrDefault(box => box.IsUnclaimedDesktop) is { } window)
        {
            window.SetUnclaimedFramelessEnabled(frameless);
        }
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
        ScheduleSave();
    }

    private void SetUnclaimedDesktopEnabled(bool enabled)
    {
        if (enabled == _state.UnclaimedDesktopEnabled)
        {
            return;
        }

        UnclaimedDesktopRules.SetEnabled(_state, enabled);
        _unclaimedHighlightPaths.Clear();
        SyncUnclaimedDesktopWindow();
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
        ScheduleSave();
    }

    private void ShowUnclaimedDesktopNow()
    {
        UnclaimedDesktopRules.ClearDismissed(_state);
        SyncUnclaimedDesktopWindow();
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
        ScheduleSave();
    }

    private void TemporarilyHideUnclaimedDesktop(FileBoxWindow window)
    {
        if (window.State.Items.Count == 0)
        {
            return;
        }
        UnclaimedDesktopRules.Dismiss(_state, window.State);
        _unclaimedHighlightPaths.Clear();
        SyncUnclaimedDesktopWindow();
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
        ScheduleSave();
    }

    private void RefreshUnclaimedDesktopMappings(DesktopEntrySnapshot desktop)
    {
        var view = EnsureUnclaimedDesktopBox();
        if (view is null)
        {
            return;
        }

        var (append, remove) = UnclaimedDesktopRules.Plan(view, desktop, _state.FileBoxes);
        if (_unclaimedDesktopScanned && _state.UnclaimedDesktopEnabled
            && append.Count > 0)
        {
            var previousPaths = view.Items.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _unclaimedHighlightPaths.UnionWith(append.Where(path => !previousPaths.Contains(path)));
        }
        var changed = FileMappingService.RemoveGone(view, remove) > 0;
        changed |= FileMappingService.AddPrepared(view, append, explicitImport: false) > 0;
        changed |= UnclaimedDesktopRules.PruneDismissedPaths(_state, view);
        if (changed)
        {
            ScheduleSave();
            FindPrimaryFileBoxWindow(view.Id)?.RefreshDesktopReconciledItems(view);
        }

        if (_unclaimedHighlightPaths.Count > 0)
        {
            _unclaimedHighlightPaths.IntersectWith(view.Items.Select(item => item.Path));
        }
        _unclaimedDesktopScanned = true;
        _unclaimedDesktopNeedsScan = false;
        SyncUnclaimedDesktopWindow(delayEmptyClose: true);
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
    }

    private void SyncUnclaimedDesktopWindow(bool delayEmptyClose = false)
    {
        if (_isExiting || _exitRequested)
        {
            return;
        }
        var view = UnclaimedDesktopBox;
        var window = _windows.OfType<FileBoxWindow>().FirstOrDefault(box => box.IsUnclaimedDesktop);
        var hasVisibleItems = !_unclaimedDesktopNeedsScan && UnclaimedDesktopRules.ShouldShowWindow(_state, view);
        if (!_rootWindowsRestored || !CanPresentRootWidgets || !hasVisibleItems)
        {
            if (window is null)
            {
                return;
            }
            if (_rootWindowsRestored && _state.CleanDesktopEnabled && !_unclaimedDesktopNeedsScan
                && _state.UnclaimedDesktopEnabled && view is { Items.Count: 0 }
                && window.IsVisible && (delayEmptyClose || window.IsWaitingToCloseEmpty))
            {
                window.CloseWhenEmptyAfterInteraction(() => SyncUnclaimedDesktopWindow());
                return;
            }

            if (hasVisibleItems)
            {
                _unclaimedHighlightPaths.UnionWith(window.PendingUnclaimedHighlightPaths);
            }
            Capture(window);
            _windows.Remove(window);
            _windowsHiddenFromTray.Remove(window);
            window.CanClose = true;
            using (window.SuppressPlacementCapture())
            {
                window.Close();
            }
            _edgeDock.ApplyAll();
            _settingsWindow?.RefreshWidgetsAfterGroupChange(null);
            ScheduleSave();
            return;
        }

        window?.CancelEmptyClose();
        if (_desktopHidden || _temporaryNativeDesktopActive || IsManualGameMode)
        {
            return;
        }
        if (window is null)
        {
            window = ShowFileBox(view!);
            _settingsWindow?.RefreshWidgetsAfterGroupChange(null);
        }
        else if (!window.IsVisible)
        {
            window.SetUnclaimedFramelessEnabled(_state.UnclaimedDesktopFrameless);
            ShowRootWindow(window);
            _edgeDock.ApplyAll();
        }
        else
        {
            window.SetUnclaimedFramelessEnabled(_state.UnclaimedDesktopFrameless);
        }
        if (_unclaimedHighlightPaths.Count > 0)
        {
            window.HighlightNewUnclaimedItems(_unclaimedHighlightPaths);
            _unclaimedHighlightPaths.Clear();
        }
        else
        {
            window.RefreshUnclaimedHighlights();
        }
    }
}
