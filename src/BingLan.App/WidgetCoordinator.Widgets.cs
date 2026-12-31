using System.Windows;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private bool IsPrimaryTodo(TodoWidgetState state) =>
        ScreenProfileAccessor.GetPrimaryTodoId(_state, screenKey: null) == state.Id;

    private TodoWidgetWindow CreateTodoWindow(TodoWidgetState state)
    {
        SanitizeRootPlacement(state.Placement);
        var window = new TodoWidgetWindow(state)
        {
            ShowInTaskbar = false
        };
        window.SameKindOtherTitles = () => _state.TodoWidgets
            .Where(other => other.Id != state.Id)
            .Select(other => other.Title);
        if (IsPrimaryTodo(state))
        {
            var component = _state.DesktopExperience.GetComponent(DesktopComponentKind.Todo);
            CopyTodoLookFromComponent(state, component);
            ApplyTodoComponent(window, component);
        }
        Wire(window);
        _windows.Add(window);
        return window;
    }

    private TodoWidgetWindow ShowTodo(TodoWidgetState state)
    {
        var window = CreateTodoWindow(state);
        ShowRootWindow(window);
        return window;
    }

    // The primary todo card follows the built-in Todo component; extra todo cards start
    // with the component's look and keep their own settings afterwards.
    private static void ApplyTodoComponent(TodoWidgetWindow window, DesktopComponentState component)
    {
        window.SetWidgetBackgroundColor(component.Appearance.BackgroundColor);
        window.SetWidgetBackgroundOpacity(component.Appearance.BackgroundOpacity);
        window.SetWidgetHeaderColor(component.Appearance.HeaderColor);
        window.SetWidgetHeaderOpacity(component.Appearance.HeaderOpacity);
        window.SetWidgetTextColor(component.Appearance.TextColor);
        window.SetContentFontScale(component.FontScale);
        window.SetContentFontFamily(component.FontFamily);
        window.WidgetCornerRadius = component.CornerRadius;
    }

    private static void CopyTodoLookFromComponent(TodoWidgetState target, DesktopComponentState component)
    {
        target.Appearance.BackgroundColor = component.Appearance.BackgroundColor;
        target.Appearance.BackgroundOpacity = component.Appearance.BackgroundOpacity;
        target.Appearance.HeaderColor = component.Appearance.HeaderColor;
        target.Appearance.HeaderOpacity = component.Appearance.HeaderOpacity;
        target.Appearance.TextColor = component.Appearance.TextColor;
        target.Appearance.TitleFontFamily = component.Appearance.TitleFontFamily;
        target.Appearance.TitleFontBold = component.Appearance.TitleFontBold;
        target.Appearance.TitleFontItalic = component.Appearance.TitleFontItalic;
        target.CornerRadius = component.CornerRadius;
        target.FontScale = component.FontScale;
        target.FontFamily = component.FontFamily;
    }

    private static void SyncComponentFromTodo(DesktopComponentState component, TodoWidgetState source)
    {
        component.Placement = new WindowPlacement
        {
            Left = source.Placement.Left,
            Top = source.Placement.Top,
            Width = source.Placement.Width,
            Height = source.Placement.Height,
            DisplayLayouts = (source.Placement.DisplayLayouts ?? [])
                .Select(entry => new DisplayLayoutPlacement
                {
                    Layout = entry.Layout,
                    IsAutomatic = entry.IsAutomatic,
                    Source = entry.Source,
                    Left = entry.Left,
                    Top = entry.Top,
                    Right = entry.Right,
                    Bottom = entry.Bottom
                })
                .ToList()
        };
        component.IsLocked = source.IsLocked;
        component.Appearance.BackgroundColor = source.Appearance.BackgroundColor;
        component.Appearance.BackgroundOpacity = source.Appearance.BackgroundOpacity;
        component.Appearance.HeaderColor = source.Appearance.HeaderColor;
        component.Appearance.HeaderOpacity = source.Appearance.HeaderOpacity;
        component.Appearance.TextColor = source.Appearance.TextColor;
        component.Appearance.TitleFontFamily = source.Appearance.TitleFontFamily;
        component.Appearance.TitleFontBold = source.Appearance.TitleFontBold;
        component.Appearance.TitleFontItalic = source.Appearance.TitleFontItalic;
        component.CornerRadius = source.CornerRadius;
        component.FontScale = source.FontScale;
        component.FontFamily = source.FontFamily;
    }

    private FileBoxWindow ShowFileBox(FileBoxState state) => ShowFileBoxGroup([state]);

    private void ShowNote(NoteWidgetState state)
    {
        SanitizeRootPlacement(state.Placement);
        var window = new NoteWidgetWindow(state)
        {
            ShowInTaskbar = false
        };
        window.SameKindOtherTitles = () => _state.NoteWidgets
            .Where(other => other.Id != state.Id)
            .Select(other => other.Title);
        Wire(window);
        _windows.Add(window);
        if (!state.IsHidden)
        {
            ShowRootWindow(window);
        }
    }

    private InformationWidgetWindow CreateInformationWindow(
        InformationWidgetState state,
        DesktopComponentKind componentKind)
    {
        var component = _state.DesktopExperience.GetComponent(componentKind);
        SanitizeRootPlacement(component.Placement);
        var window = new InformationWidgetWindow(
            state,
            _performanceSampler,
            _weatherService,
            _state.DesktopExperience,
            componentKind)
        {
            ShowInTaskbar = false,
            TodoMarksSource = SummarizeTodoMarks
        };
        ApplyInitialAudioSpectrumSuspension(window);
        Wire(window);
        _windows.Add(window);
        return window;
    }

    /// <summary>To-do days for the time card's calendar tiles, summed across every to-do card.</summary>
    private TodoCalendarMarks SummarizeTodoMarks(DateTime from, DateTime to) =>
        TodoCalendarRules.Summarize(_state.TodoWidgets, DateTime.Today, from, to);

    private InformationWidgetWindow ShowInformation(
        InformationWidgetState state,
        DesktopComponentKind componentKind)
    {
        var component = _state.DesktopExperience.GetComponent(componentKind);
        var window = CreateInformationWindow(state, componentKind);
        window.ApplyPlacement(component.Placement, component.IsLocked);
        ShowRootWindow(window);
        return window;
    }

    private void Wire(WidgetWindowBase window)
    {
        if (window.SupportsWallpaperInk)
        {
            window.Loaded += (_, _) => UpdateWallpaperService();
            window.Unloaded += (_, _) => UpdateWallpaperService();
        }
        window.ApplyStyle(_state.Style);
        window.HeaderToolsOnHover = _state.HeaderToolsOnHover;
        if (window is FocusWidgetWindow focusWindow)
        {
            WireFocusWindow(focusWindow);
        }
        // A card that appears while the desktop is shown would be covered by the
        // raised desktop surface; lift it with the others.
        window.IsVisibleChanged += (_, e) =>
        {
            if (window is InformationWidgetWindow) UpdateSamplingMode();
            if (e.NewValue is true)
            {
                if (_desktopSurfaceWatcher.IsDesktopShown)
                {
                    PlaceCardAboveShellDesktop(window);
                }
                else
                {
                    window.ReturnBelowOrdinaryWindows();
                }
            }
        };
        window.ContentRendered += (_, _) =>
        {
            if (_desktopSurfaceWatcher.IsDesktopShown && window.IsVisible)
            {
                PlaceCardAboveShellDesktop(window);
            }
        };
        window.ShellRecovered += recovered =>
        {
            if (_desktopSurfaceWatcher.IsDesktopShown && recovered.IsVisible)
            {
                PlaceCardAboveShellDesktop(recovered);
            }
            _desktopSurfaceWatcher.ScheduleCheck();
        };
        window.WidgetChanged += OnWindowStateChanged;
        window.PlacementCommitted += RememberUserPlacement;
        window.DragCompleted += OnWindowDragCompleted;
        window.Selected += selected =>
        {
            foreach (var candidate in _windows)
            {
                candidate.ApplySelection(ReferenceEquals(candidate, selected));
            }
            RefreshFileBoxOverlapOcclusion();
        };
        if (window is not FileBoxWindow)
        {
            window.SelectionChanged += (_, isSelected) =>
            {
                if (!isSelected)
                {
                    RefreshFileBoxOverlapOcclusion();
                }
            };
            window.IsKeyboardFocusWithinChanged += (_, _) => RefreshFileBoxOverlapOcclusion();
            window.LocationChanged += (_, _) => RefreshFileBoxOverlapOcclusion();
            window.SizeChanged += (_, _) => RefreshFileBoxOverlapOcclusion();
            window.IsVisibleChanged += (_, _) => RefreshFileBoxOverlapOcclusion();
            window.Closed += (_, _) => RefreshFileBoxOverlapOcclusion();
        }
        window.OrganizeDesktopRequested += () =>
            _ = window is FileBoxWindow fileBox ? OrganizeFromBoxAsync(fileBox) : OrganizeDesktopAsync();
        window.OpenAppSettingsRequested += OpenSettings;
        window.DeleteRequested += DeleteWidget;
        window.ExitRequested += Exit;
        window.NewWidgetRequested += kind => RunWhenDesktopReady(() =>
        {
            // 每屏独立桌面下，从副屏卡片新建的卡片留在那块屏上。
            if (_multiScreen?.TryGetScreenKey(window) is { } screenKey
                && _multiScreen.AddWidgetOnScreen(screenKey, kind) is not null)
            {
                return;
            }
            switch (kind)
            {
                case NewWidgetKind.Note:
                    AddNote();
                    break;
                case NewWidgetKind.FileBox:
                    AddFileBox();
                    break;
                default:
                    AddTodo();
                    break;
            }
        });
        window.MarqueeFileBoxRequested += () => RunWhenDesktopReady(StartMarqueeFileBox);
    }

    private void CollectDesktopHandles(HashSet<nint> restingCards, HashSet<nint>? protectedSurfaces)
    {
        foreach (var window in _windows)
        {
            if (window.IsVisible && window.WindowHandle is var handle && handle != 0)
            {
                if (window.IsRestingOnDesktop) restingCards.Add(handle);
                protectedSurfaces?.Add(handle);
            }
        }
        if (protectedSurfaces is null) return;
        if (_topBar is not null)
        {
            protectedSurfaces.UnionWith(_topBar.ActiveDesktopHandles());
        }
        if (_dock is not null)
        {
            protectedSurfaces.UnionWith(_dock.ActiveDesktopHandles());
        }
    }

    /// <summary>
    /// The shell just showed or stopped showing the desktop. While it is shown, the
    /// raised desktop surface (<c>WorkerW</c> or <c>Progman</c>) would cover desktop
    /// cards and bars behind the wallpaper. Cards are lifted within the desktop
    /// surface's band, and TopBar/Dock re-assert their own layers.
    /// </summary>
    private void OnDesktopSurfaceChanged()
    {
        if (_peek.IsActive)
        {
            _peek.End(restoreForeground: false);
        }
        _edgeDock.CollapseAllExpanded();
        if (_desktopSurfaceWatcher.IsDesktopShown)
        {
            WallpaperFrostService.RecheckLiveWallpaper();
            SyncUnclaimedDesktopWindow();
            var slot = RaiseCardsAboveDesktop();
            _topBar.SetDesktopShown(true, slot, _desktopSurfaceWatcher.IsTopmostLayerRequired);
            _cornerReveal.Raise();
            _dock.EnsureAboveDesktop();
            return;
        }
        WidgetWindowBase.ReturnBelowOrdinaryWindows(_windows);
        _topBar.SetDesktopShown(false, 0, topmost: false);
        SyncUnclaimedDesktopWindow();
    }

    private nint RaiseCardsAboveDesktop()
    {
        // Start directly above the wallpaper, then stack the cards in their layout order.
        var slot = FindCardRaiseSlot();
        foreach (var window in _windows.Where(window => window.IsVisible))
        {
            window.RaiseAboveDesktop(slot, _desktopSurfaceWatcher.IsTopmostLayerRequired, keepDesktopOrder: true);
            var handle = window.WindowHandle;
            if (slot != DockNativeMethods.HwndBottom && handle != 0)
            {
                slot = handle;
            }
        }
        return slot;
    }

    private void PlaceCardAboveShellDesktop(WidgetWindowBase window) =>
        window.RaiseAboveDesktop(FindCardRaiseSlot(), _desktopSurfaceWatcher.IsTopmostLayerRequired, keepDesktopOrder: true);

    private nint FindCardRaiseSlot()
    {
        var desktopSurface = DesktopSurfaceWatcher.FindDesktopSurfaceWindow(out _);
        return NativeMethods.GetWindowAboveInBand(desktopSurface, _desktopSurfaceWatcher.IsTopmostLayerRequired);
    }

    private void OnWindowDragCompleted(WidgetWindowBase window)
    {
        var pendingEdgeDock = _pendingEdgeDockRelease;
        if (pendingEdgeDock is { } pending && ReferenceEquals(pending.Box, window))
        {
            _pendingEdgeDockRelease = null;
        }
        else
        {
            pendingEdgeDock = null;
        }

        if (_isApplyingDesktopExperience || window.IsClosingOrClosed || !_windows.Contains(window))
        {
            return;
        }

        if (_multiScreen?.ReconcileWindowScreenAfterMove(window) == true)
        {
            Capture(window);
            ScheduleSave();
        }

        if (pendingEdgeDock is { } edgeDockCandidate
            && !edgeDockCandidate.Box.IsClosingOrClosed
            && _windows.Contains(edgeDockCandidate.Box))
        {
            _edgeDock.TryDockOnDragRelease(
                edgeDockCandidate.Box,
                edgeDockCandidate.CursorX,
                edgeDockCandidate.CursorY);
        }

        RefreshFileBoxOverlapOcclusion();
    }

    private void OnWindowStateChanged(WidgetWindowBase window)
    {
        if (_isApplyingDesktopExperience || window.IsClosingOrClosed || !_windows.Contains(window))
        {
            return;
        }

        Capture(window);
        ScheduleSave();
        if (window is TodoWidgetWindow)
        {
            RefreshTodoIndicators();
        }
        if (window is FileBoxWindow { IsUnclaimedDesktop: true } view)
        {
            UnclaimedDesktopRules.PruneDismissedPaths(_state, view.State);
            SyncUnclaimedDesktopWindow(delayEmptyClose: true);
        }
        else if (window is FileBoxWindow && UnclaimedDesktopRules.IsAutomationEffective(_state))
        {
            // Box membership changed; keep the watched folders and the gone sweep current.
            _mappingWatcher.RequestSweep();
        }
    }

    private void RefreshTodoIndicators()
    {
        _topBar.RefreshTodoSummary();
        foreach (var information in _windows.OfType<InformationWidgetWindow>())
        {
            information.RefreshTodoMarks();
        }
        SyncTodoReminderRuntime(evaluateNow: false);
    }

    private void Capture(WidgetWindowBase window)
    {
        if (window.IsClosingOrClosed || !_windows.Contains(window))
        {
            return;
        }

        if (_multiScreen?.TryCaptureSecondaryWindow(window) == true)
        {
            return;
        }

        if (IsModelOwnedBySecondaryScreen(window))
        {
            return;
        }

        var independent = UsesPhysicalDesktops;
        var transitioning = independent && WindowScreenRecovery.IsLayoutTransitioning();
        if (transitioning)
        {
            WindowScreenRecovery.NotifyLayoutChangedIfNeeded();
        }
        using var suppressPlacement = independent
            && (_rootMonitor is null || transitioning
                || !MonitorIdentityResolver.IsDeviceConnected(_rootMonitor.DeviceName))
            ? window.SuppressPlacementCapture()
            : null;
        switch (window)
        {
            case TodoWidgetWindow todo:
                todo.CaptureState();
                if (IsPrimaryTodo(todo.State))
                {
                    var component = _state.DesktopExperience
                        .GetComponent(DesktopComponentKind.Todo);
                    component.Placement = todo.State.Placement;
                    component.IsLocked = todo.State.IsLocked;
                }
                break;
            case NoteWidgetWindow note:
                note.CaptureState();
                break;
            case InformationWidgetWindow information when information.IsVisible:
                information.CaptureState();
                if (information.ComponentKind is { } kind)
                {
                    var component = _state.DesktopExperience.GetComponent(kind);
                    information.CopyPlacementTo(component.Placement);
                    component.IsLocked = information.IsWidgetLocked;
                }
                break;
            case FileBoxWindow box:
                box.CaptureState();
                break;
            case QuickPlacesWindow places:
                var quick = _state.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch);
                places.CopyPlacementTo(quick.Placement);
                quick.IsLocked = places.IsWidgetLocked;
                break;
            case PeripheralBatteryWidgetWindow batteryWindow:
                var battery = _state.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery);
                batteryWindow.CopyPlacementTo(battery.Placement);
                battery.IsLocked = batteryWindow.IsWidgetLocked;
                break;
            case FocusWidgetWindow focus:
                CaptureFocusWindow(focus);
                break;
            case ResidentLauncherWindow resident:
                var residentComponent = _state.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher);
                resident.CopyPlacementTo(residentComponent.Placement);
                residentComponent.IsLocked = resident.IsWidgetLocked;
                break;
        }
        if (suppressPlacement is null)
        {
            CaptureRootLocalPosition(window);
        }
    }

    private static bool IsModelOwnedBySecondaryScreen(WidgetWindowBase window) =>
        window switch
        {
            TodoWidgetWindow todo => !ScreenProfileAccessor.IsPrimary(todo.State.ScreenKey),
            NoteWidgetWindow note => !ScreenProfileAccessor.IsPrimary(note.State.ScreenKey),
            FileBoxWindow box => !ScreenProfileAccessor.IsPrimary(box.State.ScreenKey),
            _ => false
        };

    // Both the top bar and overview can target a card without a visible window.
    private void AddTodayTodo(TodoWidgetState todo, string text, string? linkedPath = null)
    {
        var today = DateTime.Today;
        if (_windows.OfType<TodoWidgetWindow>().FirstOrDefault(window => window.State == todo && !window.IsClosingOrClosed) is { } card)
        {
            card.AddDatedItem(today, text, linkedPath);
            return;
        }
        TodoService.Add(todo, text, today, linkedPath);
        TodoService.NormalizeTodayCompletionOrder(todo, today);
        RefreshTodoIndicators();
        ScheduleSave();
    }

    private void AddTodo()
    {
        if (!TryAddWidgetOnCurrentMainScreen(NewWidgetKind.Todo))
        {
            AddRootTodo();
        }
    }

    private void AddRootTodo()
    {
        var todoComponent = _state.DesktopExperience.GetComponent(DesktopComponentKind.Todo);
        todoComponent.IsVisible = true;
        var primaryTodoCount = ScreenProfileAccessor.GetTodosForScreen(_state, screenKey: null).Count;
        var offset = primaryTodoCount * 24;
        var state = TodoService.CreateDefaultWidget();
        state.Title = WidgetTitleRules.NextTitle(state.Title, _state.TodoWidgets.Select(todo => todo.Title));
        CopyTodoLookFromComponent(state, todoComponent);
        if (primaryTodoCount == 0)
        {
            state.IsLocked = todoComponent.IsLocked;
        }
        state.Placement = primaryTodoCount == 0
            ? todoComponent.Placement
            : new WindowPlacement
            {
                Left = 92 + offset,
                Top = 92 + offset,
                Width = 286,
                Height = 336
            };
        _state.TodoWidgets.Add(state);
        ShowTodo(state);
        ScheduleSave();
    }

    private void AddFileBox()
    {
        if (!TryAddWidgetOnCurrentMainScreen(NewWidgetKind.FileBox))
        {
            AddRootFileBox();
        }
    }

    private FileBoxWindow AddRootFileBox(WindowPlacement? placement = null)
    {
        var offset = ScreenProfileAccessor.GetFileBoxesForScreen(_state, screenKey: null).Count * 24;
        var state = new FileBoxState
        {
            Placement = placement ?? new WindowPlacement
            {
                Left = 432 + offset,
                Top = 92 + offset,
                Width = 366,
                Height = 306
            }
        };
        InitializeFileBox(state);
        // A marquee specifies the box's exact rectangle, even when it crosses another card.
        var window = ShowFileBoxGroup([state], autoPlace: placement is null);
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
        ScheduleSave();
        return window;
    }

    private void InitializeFileBox(FileBoxState state)
    {
        state.Title = WidgetTitleRules.NextTitle(state.Title, _state.FileBoxes.Select(box => box.Title));
        UseSharedLook(state.Appearance);
        _state.FileBoxes.Add(state);
    }

    private bool TryAddWidgetOnCurrentMainScreen(NewWidgetKind kind)
    {
        if (_multiScreen is not { } host)
        {
            return false;
        }

        var monitor = host.ConnectedMonitors.FirstOrDefault(candidate => candidate.IsPrimary);
        if (monitor is { IsPersistentIdentity: true })
        {
            var key = host.GetScreenKeyForMonitor(monitor);
            if (key is null)
            {
                return false;
            }

            host.AddWidgetOnScreen(key, kind);
        }
        return true;
    }

    // 框选新建：托盘发起的瞬态全屏遮罩。用户拖出的矩形就是新分组盒的位置与尺寸；
    // 遮罩自己负责取消路径（Esc、右键、失焦），这里只接收最终矩形。
    private void StartMarqueeFileBox()
    {
        var overlay = new BoxMarqueeOverlay();
        overlay.BoxSelected += rect =>
        {
            var placement = new WindowPlacement
            {
                Left = rect.Left,
                Top = rect.Top,
                // 小于分组盒最小可读尺寸的框选按最小值补齐，锚点保持在框选左上角。
                Width = Math.Max(rect.Width, 226),
                Height = Math.Max(rect.Height, 166)
            };
            if (WidgetWindowBase.GridSnapEnabled)
            {
                var cell = DesktopStyleRules.GridCellDip;
                placement.Left = Math.Round(placement.Left / cell) * cell;
                placement.Top = Math.Round(placement.Top / cell) * cell;
            }
            if (_multiScreen is null)
            {
                SanitizePlacement(placement);
                AddRootFileBox(placement);
            }
        };
        overlay.PhysicalBoxSelected += physical => AddMarqueeFileBox(physical);
        overlay.Show();
    }

    internal FileBoxWindow? AddMarqueeFileBox(PixelRect physical)
    {
        if (!physical.HasArea)
        {
            return null;
        }

        var monitors = _multiScreen?.ConnectedMonitors.Select(screen => new MonitorSnapshot(
            screen.MonitorHandle, screen.DeviceName, screen.Bounds, screen.WorkingArea, screen.IsPrimary, screen.Dpi)).ToArray()
            ?? MonitorCatalog.GetAll();
        var centerX = physical.Left + physical.Width / 2;
        var centerY = physical.Top + physical.Height / 2;
        var monitor = monitors.FirstOrDefault(screen =>
            screen.Bounds.ContainsPoint(centerX, centerY));
        if (monitor is null)
        {
            return null;
        }

        var scale = ScreenProfileAccessor.ResolveScale(monitor.Dpi);
        var minWidth = (int)Math.Ceiling(226d * scale);
        var minHeight = (int)Math.Ceiling(166d * scale);
        var work = monitor.WorkingArea;
        var left = physical.Left;
        var top = physical.Top;
        if (WidgetWindowBase.GridSnapEnabled)
        {
            var cell = DesktopStyleRules.GridCellDip * scale;
            left = work.Left + (int)Math.Round(Math.Round((left - work.Left) / cell) * cell);
            top = work.Top + (int)Math.Round(Math.Round((top - work.Top) / cell) * cell);
        }

        var width = Math.Clamp(physical.Width, minWidth, Math.Max(minWidth, work.Width));
        var height = Math.Clamp(physical.Height, minHeight, Math.Max(minHeight, work.Height));
        left = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Right - width));
        top = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - height));
        var bounds = new PixelRect(left, top, left + width, top + height);
        var placement = new WindowPlacement
        {
            Left = left / scale,
            Top = top / scale,
            Width = width / scale,
            Height = height / scale
        };

        if (_multiScreen is { } host)
        {
            var target = host.ConnectedMonitors.FirstOrDefault(candidate => candidate.IsPersistentIdentity
                && candidate.MonitorHandle == monitor.MonitorHandle
                && string.Equals(candidate.DeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                return null;
            }

            if (!MonitorIdentityResolver.IsDeviceConnected(target.DeviceName)
                || WindowScreenRecovery.IsLayoutTransitioning())
            {
                return null;
            }

            ScreenProfileAccessor.RecordMonitorLocalPlacement(placement, bounds, work, target.Dpi);
            DisplayLayoutRules.Remember(placement, MultiScreenHost.CurrentLayoutKey(host.ConnectedMonitors), bounds);
            if (host.GetScreenKeyForMonitor(target) is { } key)
            {
                ScreenProfileAccessor.EnsureScreenProfile(
                    _state, key, target.DeviceName, target.DisplayLabel, target.HardwareId, target.FriendlyName);
                var state = new FileBoxState { ScreenKey = key, Placement = placement };
                InitializeFileBox(state);
                var window = host.ShowDetachedFileBoxOnScreen(key, state);
                NotifyMultiScreenUiChanged(refreshComponentList: true);
                ScheduleSave();
                return window;
            }

            return AddRootFileBox(placement);
        }

        var rootWindow = AddRootFileBox(placement);
        MultiScreenHost.ApplyPhysicalBounds(rootWindow, bounds, monitor.Dpi, placement,
            WindowScreenRecovery.CurrentLayout());
        return rootWindow;
    }

    // A new card starts in the shared card look, like the cards already on the desktop.
    private void UseSharedLook(WidgetAppearanceState appearance)
    {
        var glass = DesktopStyleRules.Appearance(_state.Style);
        appearance.BackgroundColor = glass.BackgroundColor;
        appearance.BackgroundOpacity = glass.BackgroundOpacity;
        appearance.HeaderColor = glass.HeaderColor;
        appearance.HeaderOpacity = glass.HeaderOpacity;
        appearance.TextColor = glass.TextColor;
    }

    private void AddNote()
    {
        if (!TryAddWidgetOnCurrentMainScreen(NewWidgetKind.Note))
        {
            AddRootNote();
        }
    }

    private void AddRootNote()
    {
        var offset = ScreenProfileAccessor.GetNotesForScreen(_state, screenKey: null).Count * 24;
        var state = NoteService.CreateDefaultWidget();
        state.Title = WidgetTitleRules.NextTitle(state.Title, _state.NoteWidgets.Select(note => note.Title));
        UseSharedLook(state.Appearance);
        state.BodyTypography.Color = state.Appearance.TextColor;
        state.Placement = new WindowPlacement
        {
            Left = 232 + offset,
            Top = 148 + offset,
            Width = 306,
            Height = 266
        };
        _state.NoteWidgets.Add(state);
        ShowNote(state);
        ScheduleSave();
    }

    private void AddInformation()
    {
        foreach (var kind in InformationComponentKinds.Where(kind => kind != DesktopComponentKind.AudioVisualizer))
        {
            _state.DesktopExperience.GetComponent(kind).IsVisible = true;
        }

        var state = _state.InformationWidgets.FirstOrDefault();
        if (state is null)
        {
            state = new InformationWidgetState();
            _state.InformationWidgets.Add(state);
        }

        InformationWidgetWindow? first = null;
        foreach (var kind in InformationComponentKinds.Where(kind => kind != DesktopComponentKind.AudioVisualizer))
        {
            var existing = _windows.OfType<InformationWidgetWindow>()
                .FirstOrDefault(window =>
                    window.State.Id == state.Id && window.ComponentKind == kind);
            if (existing is null)
            {
                existing = ShowInformation(state, kind);
            }
            existing.Show();
            first ??= existing;
        }

        if (first is not null)
        {
            if (first.WindowState == WindowState.Minimized)
            {
                first.WindowState = WindowState.Normal;
            }
            first.Activate();
        }
        UpdateSamplingMode();
        ScheduleSave();
    }
}
