using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private bool _unclaimedDesktopNeedsScan = true;
    private bool _unclaimedDesktopRoutePending;
    private bool _unclaimedDesktopScanned;
    private readonly HashSet<string> _unclaimedHighlightPaths = new(StringComparer.OrdinalIgnoreCase);

    private FileBoxState? UnclaimedDesktopBox =>
        _state.FileBoxes.FirstOrDefault(box => box.IsUnclaimedDesktop);

    private (UnclaimedDesktopMode Mode, Guid? TargetId, bool TemporarilyHidden, IReadOnlyList<FileBoxState> Targets)
        ReadUnclaimedDesktopSettings() =>
        (_state.UnclaimedDesktopMode, _state.UnclaimedDesktopTargetBoxId,
            UnclaimedDesktopRules.IsTemporarilyHidden(_state, UnclaimedDesktopBox),
            UnclaimedDesktopRules.EligibleTargets(_state.FileBoxes).ToList());

    private void SetUnclaimedDesktopPreference(UnclaimedDesktopMode mode, Guid? targetId)
    {
        if (mode == _state.UnclaimedDesktopMode && targetId == _state.UnclaimedDesktopTargetBoxId)
        {
            return;
        }
        UnclaimedDesktopRules.SetPreference(_state, mode, targetId);
        UnclaimedDesktopRules.NormalizePreference(_state);
        _unclaimedDesktopRoutePending = _state.UnclaimedDesktopMode == UnclaimedDesktopMode.RouteToBox;
        _unclaimedHighlightPaths.Clear();
        if (_state.CleanDesktopEnabled)
        {
            _mappingWatcher.RequestSweep();
        }
        SyncUnclaimedDesktopWindow();
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
        ScheduleSave();
    }

    private void SyncUnclaimedDesktopPreferenceAfterBoxChange()
    {
        if (UnclaimedDesktopRules.NormalizePreference(_state))
        {
            _unclaimedDesktopRoutePending = false;
            if (_state.CleanDesktopEnabled)
            {
                _mappingWatcher.RequestSweep();
            }
            SyncUnclaimedDesktopWindow();
            ScheduleSave();
        }
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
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

    private void RefreshUnclaimedDesktopMappings(DesktopEntrySnapshot desktop, PreparedDesktopEntries? prepared)
    {
        var view = EnsureUnclaimedDesktopBox();
        if (view is null)
        {
            return;
        }

        SyncUnclaimedDesktopPreferenceAfterBoxChange();
        if (UnclaimedDesktopRules.FindTarget(_state) is { } target)
        {
            if (prepared is null)
            {
                // The target was chosen after this scan started; the next one reads the file types.
                _mappingWatcher.RequestSweep();
                return;
            }
            foreach (var (boxId, paths) in UnclaimedDesktopRules.PlanRoute(view, prepared, _state.FileBoxes, target))
            {
                var box = _state.FileBoxes.First(candidate => candidate.Id == boxId);
                if (UnclaimedDesktopRules.AppendToTarget(view, box, paths) > 0)
                {
                    FindPrimaryFileBoxWindow(box.Id)?.RefreshDesktopReconciledItems(box);
                    ScheduleSave();
                }
            }
        }

        var (append, remove) = UnclaimedDesktopRules.Plan(view, desktop, _state.FileBoxes);
        if (_unclaimedDesktopScanned && _state.UnclaimedDesktopMode != UnclaimedDesktopMode.Hidden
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
        _unclaimedDesktopRoutePending = false;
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
        var shouldShow = _rootWindowsRestored && CanPresentRootWidgets && !_unclaimedDesktopNeedsScan
            && UnclaimedDesktopRules.ShouldShowWindow(_state, view);
        if (!shouldShow)
        {
            if (window is null)
            {
                return;
            }
            if (_rootWindowsRestored && _state.CleanDesktopEnabled && !_unclaimedDesktopNeedsScan
                && _state.UnclaimedDesktopMode != UnclaimedDesktopMode.Hidden && view is { Items.Count: 0 }
                && window.IsVisible && (delayEmptyClose || window.IsWaitingToCloseEmpty))
            {
                window.CloseWhenEmptyAfterInteraction(() => SyncUnclaimedDesktopWindow());
                return;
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
        if (_desktopHidden || _temporaryNativeDesktopActive || _gameModeActive || _desktopSurfaceWatcher.IsDesktopShown)
        {
            return;
        }
        if (window?.IsVisible != true && _unclaimedDesktopRoutePending)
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
            ShowRootWindow(window);
            _edgeDock.ApplyAll();
        }
        if (_unclaimedHighlightPaths.Count > 0)
        {
            window.HighlightNewUnclaimedItems(_unclaimedHighlightPaths);
            _unclaimedHighlightPaths.Clear();
        }
    }
}
