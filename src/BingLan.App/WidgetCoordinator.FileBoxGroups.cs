using System.Windows;
using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private FileBoxWindow? _dragMergeTarget;
    private (FileBoxWindow Box, int CursorX, int CursorY)? _pendingEdgeDockRelease;
    private bool _refreshingFileBoxOverlap;
    private bool _overlapRefreshPending;
    private System.Windows.Threading.DispatcherTimer? _overlapRefreshTimer;

    private void StopOverlapRefreshTimer()
    {
        _overlapRefreshTimer?.Stop();
        _overlapRefreshTimer = null;
        _overlapRefreshPending = false;
    }

    private FileBoxWindow? FindFileBoxWindow(Guid boxId) =>
        _windows.OfType<FileBoxWindow>()
            .FirstOrDefault(window => window.ContainsBox(boxId));

    private FileBoxWindow? FindPrimaryFileBoxWindow(Guid boxId) =>
        _windows.OfType<FileBoxWindow>()
            .FirstOrDefault(window => !IsSecondaryWindow(window) && window.ContainsBox(boxId));

    private FileBoxWindow ShowFileBoxGroup(IReadOnlyList<FileBoxState> members)
    {
        var ordered = members.OrderBy(m => m.TabOrder).ToList();
        var lead = ordered.FirstOrDefault(m => m.IsActiveTab) ?? ordered[0];
        SanitizeRootPlacement(lead.Placement);
        if (ordered.Count > 1)
        {
            FileBoxGroupRules.SyncGroupSharedProperties(lead, ordered);
        }

        var window = new FileBoxWindow(ordered)
        {
            ShowInTaskbar = false
        };
        window.OtherBoxes = () => _windows
            .OfType<FileBoxWindow>()
            .Where(other => !ReferenceEquals(other, window))
            .ToList();
        window.SameKindOtherTitles = () => _state.FileBoxes
            .Where(other => other.Id != window.State.Id)
            .Select(other => other.Title);
        window.IsDeleteOriginalsEnabled = () => _state.FileBoxDeleteOriginalsEnabled;
        WireFileBoxWindowEvents(window);
        if (window.IsUnclaimedDesktop)
        {
            window.SetUnclaimedFramelessEnabled(_state.UnclaimedDesktopFrameless);
            window.FramelessModeToggled += SetUnclaimedDesktopFrameless;
            window.TemporarilyHideRequested += TemporarilyHideUnclaimedDesktop;
            window.StopShowingRequested += () => SetUnclaimedDesktopEnabled(false);
        }
        Wire(window);
        _windows.Add(window);
        if (!window.State.IsHidden)
        {
            ShowRootWindow(window);
            if (window.IsEdgeDocked)
            {
                _edgeDock.ApplyAll();
            }
            RefreshFileBoxOverlapOcclusion();
        }
        return window;
    }

    private void WireFileBoxWindowEvents(FileBoxWindow window)
    {
        WireFileBoxMappings(window);
        window.EdgeDockToggled += (box, enabled) =>
        {
            _edgeDock.ToggleEdgeDock(box, enabled);
            RefreshFileBoxOverlapOcclusion();
        };
        window.EdgeDockFileDragNear += box => _edgeDock.RevealImmediatelyForDrag(box);
        window.MergeRequested += (source, target) => MergeFileBoxes(source, target);
        window.DetachTabRequested += (host, tab) => DetachFileBoxTab(host, tab);
        window.SplitGroupRequested += SplitFileBoxGroup;
        window.DeleteTabRequested += DeleteFileBoxTab;
        window.DragMoveEvaluated += OnFileBoxDragMoveEvaluated;
        window.DragMoveFinished += OnFileBoxDragMoveFinished;
        window.OverlapLayoutChanged += _ => RefreshFileBoxOverlapOcclusion();
        window.Closed += (_, _) => RefreshFileBoxOverlapOcclusion();
    }

    private bool AnyFoldInFlight() =>
        _windows.OfType<FileBoxWindow>().Any(box => box.IsFoldAnimating && box.IsLoaded);

    private void RefreshFileBoxOverlapOcclusion()
    {
        if (_refreshingFileBoxOverlap || _isExiting)
        {
            return;
        }

        // Hiding or restoring cards under a box repaints whole windows; defer until active
        // fold transitions land so the animation keeps a smooth frame budget.
        if (AnyFoldInFlight())
        {
            ScheduleOverlapRefreshAfterFold();
            return;
        }

        if (_overlapRefreshPending)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher
            ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;
        if (dispatcher.HasShutdownStarted)
        {
            return;
        }

        _overlapRefreshPending = true;
        dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            _overlapRefreshPending = false;
            if (!_isExiting)
            {
                ApplyOverlapOcclusion();
            }
        }));
    }

    private void ScheduleOverlapRefreshAfterFold()
    {
        if (_overlapRefreshTimer is not null || _isExiting)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher
            ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;
        if (dispatcher.HasShutdownStarted)
        {
            return;
        }

        var timer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background,
            dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(60)
        };
        timer.Tick += (_, _) =>
        {
            if (_isExiting)
            {
                StopOverlapRefreshTimer();
                return;
            }

            if (AnyFoldInFlight())
            {
                return;
            }

            timer.Stop();
            _overlapRefreshTimer = null;
            RefreshFileBoxOverlapOcclusion();
        };
        _overlapRefreshTimer = timer;
        timer.Start();
    }

    private void ApplyOverlapOcclusion()
    {
        if (_refreshingFileBoxOverlap || _isExiting)
        {
            return;
        }

        _refreshingFileBoxOverlap = true;
        try
        {
            var boxes = _windows.OfType<FileBoxWindow>().ToList();
            if (boxes.Count == 0)
            {
                // The last box is gone; ensure no card remains occluded.
                ApplyCardOcclusion(boxes);
                return;
            }

            var entries = new List<FileBoxOverlapEntry>(boxes.Count);
            foreach (var box in boxes)
            {
                if (box.TryCreateOverlapEntry() is { } entry)
                {
                    entries.Add(entry);
                }
            }

            var occludedIds = FileBoxOverlapRules.ResolveOccludedBoxIds(entries);
            foreach (var box in boxes)
            {
                box.SetOccludedByExpandedBox(occludedIds.Contains(box.State.Id));
            }

            ApplyCardOcclusion(boxes);
        }
        finally
        {
            _refreshingFileBoxOverlap = false;
        }
    }

    /// <summary>
    /// Temporarily hides non-file-box desktop cards (weather, quick entry, notes, todos) that an
    /// expanded, visible file box covers by at least half their area, while keeping actively
    /// dragged, focused, or selected cards visible.
    /// </summary>
    private void ApplyCardOcclusion(IReadOnlyList<FileBoxWindow> boxes)
    {
        var occluders = new List<(BingLan.Core.Dock.PixelRect Bounds, FileBoxWindow Box, nint Handle)>(boxes.Count);
        foreach (var box in boxes)
        {
            if (box.State.IsCollapsed
                || !box.IsVisible
                || box.IsOccludedByExpandedBox
                || box.IsEdgeDocked
                || box.IsUnclaimedDesktop
                || box.IsFoldAnimating
                || box.IsIdleHiddenVisual
                || box.IsDraggingOrResizing
                || box.WindowHandle == 0
                || !BingLan.App.Interop.DockNativeMethods.GetWindowRect(box.WindowHandle, out var rect))
            {
                continue;
            }

            var bounds = new BingLan.Core.Dock.PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
            if (bounds.HasArea)
            {
                occluders.Add((bounds, box, box.WindowHandle));
            }
        }

        var zOrder = occluders.Count > 0 ? CaptureCardZOrder() : null;
        foreach (var window in _windows)
        {
            if (window is FileBoxWindow || !window.CanBeOccludedByExpandedBox)
            {
                continue;
            }

            var visible = window.IsVisible && window.IsLoaded && !window.IsOcclusionInteractionActive;
            if (!visible
                || occluders.Count == 0
                || window.WindowHandle == 0
                || !BingLan.App.Interop.DockNativeMethods.GetWindowRect(window.WindowHandle, out var targetRect)
                || targetRect.Right <= targetRect.Left
                || targetRect.Bottom <= targetRect.Top)
            {
                window.SetOccludedByExpandedBox(false);
                continue;
            }

            var target = new BingLan.Core.Dock.PixelRect(targetRect.Left, targetRect.Top, targetRect.Right, targetRect.Bottom);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
            var targetZ = 0;
            var hasTargetZ = zOrder is not null && zOrder.TryGetValue(window.WindowHandle, out targetZ);
            var covered = occluders.Any(occluder =>
            {
                if (hasTargetZ
                    && zOrder!.TryGetValue(occluder.Handle, out var occluderZ)
                    && occluderZ >= targetZ)
                {
                    // A card intentionally stacked above the expanded box is not covered by it.
                    return false;
                }

                return WidgetOcclusionRules.IsCoveredByExpandedBox(
                    occluder.Bounds,
                    target,
                    dpi.DpiScaleX,
                    dpi.DpiScaleY);
            });
            window.SetOccludedByExpandedBox(covered);
        }
    }

    private Dictionary<nint, int> CaptureCardZOrder()
    {
        var tracked = new HashSet<nint>();
        foreach (var window in _windows)
        {
            if (window.WindowHandle is var handle && handle != 0)
            {
                tracked.Add(handle);
            }
        }

        var order = new Dictionary<nint, int>(tracked.Count);
        if (tracked.Count == 0)
        {
            return order;
        }

        var index = 0;
        BingLan.App.Interop.DockNativeMethods.EnumWindows((handle, _) =>
        {
            if (tracked.Contains(handle))
            {
                order[handle] = index++;
                if (order.Count == tracked.Count)
                {
                    return false;
                }
            }
            return true;
        }, 0);
        return order;
    }

    private void OnFileBoxDragMoveEvaluated(FileBoxWindow dragged, PixelRect bounds, bool altHeld)
    {
        if (altHeld || dragged.IsEdgeDocked || dragged.IsUnclaimedDesktop)
        {
            ClearDragMergeHighlight();
            return;
        }

        FileBoxWindow? matched = null;
        foreach (var candidate in _windows.OfType<FileBoxWindow>())
        {
            if (ReferenceEquals(candidate, dragged)
                || !candidate.IsVisible
                || candidate.IsOccludedByExpandedBox
                || candidate.IsEdgeDocked
                || candidate.IsUnclaimedDesktop
                || candidate.WindowHandle == 0
                || !DockNativeMethods.GetWindowRect(candidate.WindowHandle, out var rect))
            {
                continue;
            }

            var targetRect = new PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
            if (FileBoxGroupRules.CanMergeOnDrop(bounds, targetRect, altHeld: false))
            {
                matched = candidate;
                break;
            }
        }

        if (!ReferenceEquals(_dragMergeTarget, matched))
        {
            _dragMergeTarget?.SetMergeDropHighlight(false);
            _dragMergeTarget = matched;
            _dragMergeTarget?.SetMergeDropHighlight(true);
        }
    }

    private void OnFileBoxDragMoveFinished(FileBoxWindow dragged, bool wasMoving, bool altHeld)
    {
        var target = _dragMergeTarget;
        ClearDragMergeHighlight();
        _pendingEdgeDockRelease = null;
        if (wasMoving
            && !altHeld
            && target is not null
            && !target.IsOccludedByExpandedBox
            && !ReferenceEquals(dragged, target)
            && _windows.Contains(dragged)
            && _windows.Contains(target))
        {
            MergeFileBoxes(dragged, target);
            return;
        }

        if (wasMoving
            && !altHeld
            && !dragged.IsEdgeDocked
            && !dragged.State.IsLocked
            && _windows.Contains(dragged)
            && BingLan.App.Interop.DockNativeMethods.GetCursorPos(out var cursor))
        {
            // Defer docking until OnWindowDragCompleted has finished multi-screen ownership
            // reconciliation so cross-monitor drags never clear the newly docked state.
            _pendingEdgeDockRelease = (dragged, cursor.X, cursor.Y);
        }
        RefreshFileBoxOverlapOcclusion();
    }

    private void ClearDragMergeHighlight()
    {
        if (_dragMergeTarget is not null)
        {
            _dragMergeTarget.SetMergeDropHighlight(false);
            _dragMergeTarget = null;
        }
    }

    internal FileBoxWindow? MergeFileBoxes(FileBoxWindow source, FileBoxWindow target)
    {
        if (ReferenceEquals(source, target)
            || !_windows.Contains(source)
            || !_windows.Contains(target)
            || source.IsUnclaimedDesktop
            || target.IsUnclaimedDesktop
            || source.IsEdgeDocked
            || target.IsEdgeDocked)
        {
            return null;
        }

        ClearDragMergeHighlight();
        source.CaptureState();
        target.CaptureState();

        var activateId = source.State.Id;
        var groupId = FileBoxGroupRules.Merge(source.Tabs, target.Tabs, activateFirstMergedSource: true);

        _multiScreen?.UntrackSecondaryWindow(source);
        _windows.Remove(source);
        _windowsHiddenFromTray.Remove(source);
        source.CanClose = true;
        source.Close();

        var combined = _state.FileBoxes
            .Where(box => box.GroupId == groupId)
            .OrderBy(box => box.TabOrder)
            .ToList();
        target.SyncTabsFromStates(combined, activateBoxId: activateId);
        target.SetOperationStatus($"已合并为 {combined.Count} 页组合收纳盒");
        NotifyMultiScreenUiChanged(refreshComponentList: false);
        _settingsWindow?.RefreshWidgetsAfterGroupChange(target);
        SaveNow();
        return target;
    }

    internal FileBoxWindow? DetachFileBoxTab(FileBoxWindow host, FileBoxState tab)
    {
        if (!host.IsGrouped || !host.ContainsBox(tab.Id) || !_windows.Contains(host))
        {
            return null;
        }

        host.CaptureState();
        var secondaryKey = _multiScreen?.TryGetScreenKey(host);
        var remaining = FileBoxGroupRules.Detach(tab, host.Tabs);
        host.SyncTabsFromStates(remaining);
        var detachedWindow = secondaryKey is not null
            ? _multiScreen!.ShowDetachedFileBoxOnScreen(secondaryKey, tab) ?? ShowFileBox(tab)
            : ShowFileBox(tab);
        detachedWindow.SetOperationStatus($"已从组合收纳盒移出“{tab.Title}”");
        NotifyMultiScreenUiChanged(refreshComponentList: false);
        _settingsWindow?.RefreshWidgetsAfterGroupChange(host);
        SaveNow();
        return detachedWindow;
    }

    internal void SplitFileBoxGroup(FileBoxWindow host)
    {
        if (!host.IsGrouped || !_windows.Contains(host))
        {
            return;
        }

        host.CaptureState();
        var secondaryKey = _multiScreen?.TryGetScreenKey(host);
        var splitBoxes = FileBoxGroupRules.SplitAll(host.Tabs);
        if (splitBoxes.Count == 0)
        {
            return;
        }

        host.SyncTabsFromStates([splitBoxes[0]]);
        for (var i = 1; i < splitBoxes.Count; i++)
        {
            if (secondaryKey is not null)
            {
                _ = _multiScreen!.ShowDetachedFileBoxOnScreen(secondaryKey, splitBoxes[i])
                    ?? ShowFileBox(splitBoxes[i]);
            }
            else
            {
                ShowFileBox(splitBoxes[i]);
            }
        }
        host.SetOperationStatus($"已拆分为 {splitBoxes.Count} 个独立收纳盒");
        NotifyMultiScreenUiChanged(refreshComponentList: false);
        _settingsWindow?.RefreshWidgetsAfterGroupChange(host);
        SaveNow();
    }

    private void DeleteFileBoxTab(FileBoxWindow host, FileBoxState tab)
    {
        if (!host.IsGrouped)
        {
            DeleteWidget(host);
            return;
        }

        if (!host.ContainsBox(tab.Id) || !_windows.Contains(host))
        {
            return;
        }

        var answer = System.Windows.MessageBox.Show(
            $"将删除标签页“{tab.Title}”及其中的映射（不删除原文件）。继续吗？",
            "删除标签页",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        host.CaptureState();
        _state.FileBoxes.RemoveAll(box => box.Id == tab.Id);
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
        if (_state.CleanDesktopEnabled)
        {
            _mappingWatcher.RequestSweep();
        }
        if (tab.DesktopCategory != DesktopGroupCategory.None
            && !_state.DismissedDesktopCategories.Contains(tab.DesktopCategory))
        {
            _state.DismissedDesktopCategories.Add(tab.DesktopCategory);
        }

        var remaining = host.Tabs
            .Where(candidate => candidate.Id != tab.Id)
            .OrderBy(candidate => candidate.TabOrder)
            .ToList();
        if (remaining.Count == 0)
        {
            RemoveWidget(host);
            return;
        }

        if (remaining.Count == 1)
        {
            remaining[0].GroupId = null;
            remaining[0].TabOrder = 0;
            remaining[0].IsActiveTab = false;
            remaining[0].HoverSwitchTabs = false;
        }
        else
        {
            var nextActive = remaining.FirstOrDefault(candidate => candidate.IsActiveTab) ?? remaining[0];
            for (var i = 0; i < remaining.Count; i++)
            {
                remaining[i].TabOrder = i;
                remaining[i].IsActiveTab = ReferenceEquals(remaining[i], nextActive);
            }
            FileBoxGroupRules.SyncGroupSharedProperties(host.State, remaining);
        }

        host.SyncTabsFromStates(remaining);
        _settingsWindow?.RefreshWidgetsAfterGroupChange(host);
        SaveNow();
    }
}
