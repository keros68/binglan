using System.Windows;
using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;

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

    private FileBoxWindow ShowFileBoxGroup(IReadOnlyList<FileBoxState> members, bool autoPlace = false)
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
        window.EnableDeleteOriginals = EnableFileBoxDeleteOriginals;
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
            ShowRootWindow(window, autoPlace);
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
        window.NewFolderBoxRequested += (source, folder) => RunWhenDesktopReady(() => CreateFolderBox(source, folder));
        window.FolderViewChanged += _ => RefreshFolderViewWatch();
        window.Closed += (_, _) => RefreshFolderViewWatch();
        if (window.IsFolderView)
        {
            window.Dispatcher.BeginInvoke(RefreshFolderViewWatch);
        }
        window.DetachTabRequested += (host, tab) => DetachFileBoxTab(host, tab);
        window.SplitGroupRequested += SplitFileBoxGroup;
        window.DeleteTabRequested += DeleteFileBoxTab;
        window.DragMoveEvaluated += OnFileBoxDragMoveEvaluated;
        window.DragMoveFinished += OnFileBoxDragMoveFinished;
        window.OverlapLayoutChanged += _ => RefreshFileBoxOverlapOcclusion();
        window.Closed += (_, _) => RefreshFileBoxOverlapOcclusion();
    }

    private bool AnyFoldInFlight() =>
        _windows.Any(window => window.IsLoaded && window switch
        {
            FileBoxWindow box => box.IsFoldAnimating,
            TodoWidgetWindow todo => todo.IsFoldAnimating,
            _ => false
        });

    // 用户在收纳盒里点“删除到回收站”并同意开启后调用；与设置页的开关是同一项。
    private void EnableFileBoxDeleteOriginals()
    {
        _state.FileBoxDeleteOriginalsEnabled = true;
        ScheduleSave();
        _settingsWindow?.RefreshFileBoxAutomationSettings();
    }

    // 文件夹收纳盒：监视它们显示的文件夹，文件夹有变化时只刷新显示该文件夹的盒子。
    private void RefreshFolderViewWatch() =>
        _folderViewWatcher.Watch(_windows.OfType<FileBoxWindow>()
            .Where(window => !window.IsClosingOrClosed && window.DisplayedFolder is not null)
            .Select(window => window.DisplayedFolder!));

    private void RefreshFolderBoxes(string folder)
    {
        foreach (var window in _windows.OfType<FileBoxWindow>().Where(window => !window.IsClosingOrClosed
                     && string.Equals(window.DisplayedFolder, folder, StringComparison.OrdinalIgnoreCase)))
        {
            _ = window.RefreshFolderViewAsync();
        }
    }

    // 新建一个显示所选文件夹的收纳盒；从副屏卡片发起时建在那块屏上。
    private void CreateFolderBox(FileBoxWindow source, string folder)
    {
        FileBoxWindow? window = null;
        if (_multiScreen is { } host)
        {
            var primary = host.ConnectedMonitors.FirstOrDefault(monitor => monitor.IsPrimary && monitor.IsPersistentIdentity);
            var screenKey = host.TryGetScreenKey(source)
                ?? (primary is not null ? host.GetScreenKeyForMonitor(primary) : null);
            if (screenKey is not null)
            {
                window = host.AddWidgetOnScreen(screenKey, NewWidgetKind.FileBox) as FileBoxWindow;
            }
        }
        window ??= AddRootFileBox();
        FolderViewRules.ShowFolder(window.State, folder);
        window.ApplyWidgetTitle(FolderViewRules.TitleFor(folder));
        window.EnterFolderView();
    }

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
            var entries = new List<FileBoxOverlapEntry>(boxes.Count);
            foreach (var box in boxes)
            {
                if (box.TryCreateOverlapEntry() is { } entry)
                {
                    entries.Add(entry);
                }
            }

            var todos = UnfoldedTodos(entries);
            entries.AddRange(todos.Select(todo => todo.Entry));
            var occludedIds = FileBoxOverlapRules.ResolveOccludedBoxIds(entries);
            foreach (var box in boxes)
            {
                box.SetOccludedByExpandedBox(occludedIds.Contains(box.State.Id));
            }

            ApplyCardOcclusion(boxes, todos);
        }
        finally
        {
            _refreshingFileBoxOverlap = false;
        }
    }

    /// <summary>
    /// The to-do cards the user has unfolded over their neighbours. One that a more recently opened
    /// file box covers is left out: that box hides it, so it must not hide the box in turn.
    /// </summary>
    private List<(TodoWidgetWindow Window, FileBoxOverlapEntry Entry)> UnfoldedTodos(List<FileBoxOverlapEntry> boxes)
    {
        var result = new List<(TodoWidgetWindow, FileBoxOverlapEntry)>();
        foreach (var todo in _windows.OfType<TodoWidgetWindow>())
        {
            if (todo.UnfoldedAt is not { } unfolded
                || todo.State.IsCollapsed
                || !todo.IsVisible
                || !todo.IsLoaded
                || todo.IsDraggingOrResizing
                || todo.WindowHandle == 0
                || !BingLan.App.Interop.DockNativeMethods.GetWindowRect(todo.WindowHandle, out var rect))
            {
                continue;
            }
            var bounds = new BingLan.Core.Dock.PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(todo);
            if (!bounds.HasArea || boxes.Any(box => box.IsEligibleOccluder && box.RecencyOrder > unfolded
                && WidgetOcclusionRules.IsCoveredByExpandedBox(box.Bounds, bounds, dpi.DpiScaleX, dpi.DpiScaleY)))
            {
                continue;
            }
            result.Add((todo, new FileBoxOverlapEntry(todo.State.Id, todo.State.ScreenKey, bounds, dpi.DpiScaleX, dpi.DpiScaleY,
                IsCollapsed: false, IsEligibleOccluder: true, IsEligibleTarget: false, RecencyOrder: unfolded)));
        }
        return result;
    }

    /// <summary>
    /// Temporarily hides non-file-box desktop cards (weather, quick entry, notes, todos) that an
    /// expanded, visible file box or a to-do card the user has unfolded covers by at least half their area, while keeping actively
    /// dragged, focused, or selected cards visible.
    /// Desktop cards are pinned via KeepOnDesktopLayer (HWND_BOTTOM), so clicking or dragging a
    /// file box sinks it behind static sibling cards in Win32 z-order; match FileBoxOverlapRules
    /// by using geometric coverage plus interaction state rather than raw z-order.
    /// </summary>
    private void ApplyCardOcclusion(
        IReadOnlyList<FileBoxWindow> boxes, IReadOnlyList<(TodoWidgetWindow Window, FileBoxOverlapEntry Entry)> todos)
    {
        var occluders = new List<(BingLan.Core.Dock.PixelRect Bounds, WidgetWindowBase Card)>(boxes.Count + todos.Count);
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
                occluders.Add((bounds, box));
            }
        }

        var occluderBounds = occluders.Select(occluder => occluder.Bounds).ToList();
        foreach (var box in boxes.Where(box => box.IsUnclaimedDesktop))
        {
            box.ApplyIconOcclusion(occluderBounds);
        }
        occluders.AddRange(todos.Select(todo => (todo.Entry.Bounds, (WidgetWindowBase)todo.Window)));

        var demandChanged = false;
        void ApplyOcclusion(WidgetWindowBase card, bool covered)
        {
            if (card.IsOccludedByExpandedBox == covered) return;
            card.SetOccludedByExpandedBox(covered);
            demandChanged |= card is InformationWidgetWindow;
        }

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
                ApplyOcclusion(window, false);
                continue;
            }

            var target = new BingLan.Core.Dock.PixelRect(targetRect.Left, targetRect.Top, targetRect.Right, targetRect.Bottom);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
            var covered = occluders.Any(occluder =>
                !ReferenceEquals(occluder.Card, window) && WidgetOcclusionRules.IsCoveredByExpandedBox(
                    occluder.Bounds,
                    target,
                    dpi.DpiScaleX,
                    dpi.DpiScaleY));
            ApplyOcclusion(window, covered);
        }
        if (demandChanged) UpdateSamplingMode();
    }

    private void OnFileBoxDragMoveEvaluated(FileBoxWindow dragged, PixelRect bounds, bool altHeld)
    {
        if (altHeld || dragged.IsEdgeDocked || dragged.IsUnclaimedDesktop || dragged.IsFolderView)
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
                || candidate.IsFolderView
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
        target.SetOperationStatus(target.IsSectionLayout
            ? "已合成分组收纳盒（分区显示）"
            : $"已合并为 {combined.Count} 页分组收纳盒");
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
        detachedWindow.SetOperationStatus($"已从分组收纳盒移出“{tab.Title}”");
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
            remaining[0].GroupLayout = null;
            remaining[0].IsSectionCollapsed = false;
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
