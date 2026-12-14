using System.Windows;
using BingLan.App.Dock;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.App.Windows;
using BingLan.Core.Models;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private void ApplyWidgetLock(WidgetWindowBase window, bool isLocked)
    {
        if (_multiScreen?.TryApplyWidgetLock(window, isLocked) == true)
        {
            SaveNow();
            return;
        }

        window.ApplyWidgetLock(isLocked);
        switch (window)
        {
            case InformationWidgetWindow { ComponentKind: { } kind }:
                _state.DesktopExperience.GetComponent(kind).IsLocked = isLocked;
                break;
            case PeripheralBatteryWidgetWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).IsLocked = isLocked;
                break;
            case FocusWidgetWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant).IsLocked = isLocked;
                break;
            case ResidentLauncherWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher).IsLocked = isLocked;
                break;
            case TodoWidgetWindow todo
                when IsPrimaryTodo(todo.State):
                _state.DesktopExperience
                    .GetComponent(DesktopComponentKind.Todo)
                    .IsLocked = isLocked;
                break;
        }
        SaveNow();
    }

    private bool HasVisibleInformationComponent() =>
        InformationComponentKinds.Any(
            kind => _state.DesktopExperience.GetComponent(kind).IsVisible);

    private void ApplyPresetPlacements(DesktopLayoutPreset preset)
    {
        _state.DesktopExperience.GetComponent(DesktopComponentKind.Greeting).Appearance.TextColor = "#FFFFFF";
        var layout = WindowScreenRecovery.CurrentLayout();
        var area = SystemParameters.WorkArea;
        SnowLayoutRules.ApplyCards(
            _state.DesktopExperience,
            preset,
            SnowLayoutRules.Plan(area.Left, area.Top, area.Right, area.Bottom, _state.DesktopExperience.CardScale),
            InformationState().ClockLayout);
        foreach (var (kind, placement) in PresetPlacements(preset))
        {
            DisplayLayoutRules.ApplyPresetPlacement(_state.DesktopExperience.GetComponent(kind), placement, layout);
            WindowScreenRecovery.CommitEditedPlacement(placement);
        }
        if (_state.TodoWidgets.FirstOrDefault(item => ScreenProfileAccessor.IsPrimary(item.ScreenKey)) is { } todo)
        {
            todo.Placement = _state.DesktopExperience.GetComponent(DesktopComponentKind.Todo).Placement;
        }
    }

    private IReadOnlyDictionary<DesktopComponentKind, WindowPlacement> PresetPlacements(DesktopLayoutPreset preset)
    {
        var area = SystemParameters.WorkArea;
        return DesktopExperienceRules.PresetPlacements(preset, area.Left, area.Top, area.Right, area.Bottom,
            _state.DesktopExperience.GetComponent(DesktopComponentKind.AudioVisualizer).IsVisible,
            _state.DesktopExperience.CardScale);
    }

    /// <summary>Moves one card back to where the current layout preset puts it.</summary>
    private bool ResetWidgetPlacement(WidgetWindowBase? window, DesktopComponentKind? kind)
    {
        var area = SystemParameters.WorkArea;
        var activePreset = _state.DesktopExperience.ActivePreset;
        var rootMonitor = _rootMonitor;
        var layoutKey = _multiScreen is { } host ? MultiScreenHost.CurrentLayoutKey(host.ConnectedMonitors) : null;
        var presets = rootMonitor is { } monitor
            ? ScreenProfileAccessor.ComputePresetPlacementsForMonitor(activePreset, monitor.WorkingArea, monitor.Dpi, layoutKey,
                    _state.DesktopExperience.GetComponent(DesktopComponentKind.AudioVisualizer).IsVisible,
                    _state.DesktopExperience.CardScale)
                .ToDictionary(entry => entry.Key, entry => entry.Value.Placement)
            : PresetPlacements(activePreset);
        if (kind is { } componentKind && presets.TryGetValue(componentKind, out var preset))
        {
            DisplayLayoutRules.ApplyPresetPlacement(_state.DesktopExperience.GetComponent(componentKind),
                preset, layoutKey ?? WindowScreenRecovery.CurrentLayout());
            if (rootMonitor is null)
                WindowScreenRecovery.CommitEditedPlacement(preset);
            if (componentKind == DesktopComponentKind.Todo
                && _state.TodoWidgets.FirstOrDefault(item => ScreenProfileAccessor.IsPrimary(item.ScreenKey)) is { } todo)
            {
                todo.Placement = preset;
            }
            ApplyDesktopExperience(_state.DesktopExperience);
            return true;
        }

        var resolvedKind = kind ?? window switch
        {
            PeripheralBatteryWidgetWindow => DesktopComponentKind.PeripheralBattery,
            FocusWidgetWindow => DesktopComponentKind.FocusAssistant,
            ResidentLauncherWindow => DesktopComponentKind.ResidentLauncher,
            _ => (DesktopComponentKind?)null
        };
        if (resolvedKind is DesktopComponentKind.PeripheralBattery or DesktopComponentKind.FocusAssistant
            or DesktopComponentKind.ResidentLauncher)
        {
            var component = _state.DesktopExperience.GetComponent(resolvedKind.Value);
            var (defaultLeft, defaultTop, defaultW, defaultH) = resolvedKind.Value switch
            {
                DesktopComponentKind.PeripheralBattery => (536d, 517d, 328d, DesktopExperienceRules.DefaultPeripheralBatteryCardHeight),
                DesktopComponentKind.ResidentLauncher => (DesktopExperienceRules.DefaultResidentLauncherLeft, 92d, DesktopExperienceRules.DefaultResidentLauncherWidth,
                    DesktopExperienceRules.DefaultResidentLauncherHeight),
                _ => (536d, 270d, 328d, DesktopExperienceRules.DefaultFocusAssistantCardHeight)
            };
            var targetWindow = window ?? resolvedKind.Value switch
            {
                DesktopComponentKind.PeripheralBattery =>
                    (WidgetWindowBase?)_windows.OfType<PeripheralBatteryWidgetWindow>().FirstOrDefault(win => !IsSecondaryWindow(win)),
                DesktopComponentKind.ResidentLauncher =>
                    _windows.OfType<ResidentLauncherWindow>().FirstOrDefault(win => !IsSecondaryWindow(win)),
                _ => _windows.OfType<FocusWidgetWindow>().FirstOrDefault(win => !IsSecondaryWindow(win))
            };
            var targetPlacement = component.Placement;
            if (targetWindow is not null)
            {
                Capture(targetWindow);
            }
            var widthDip = targetPlacement.Width > 0 ? targetPlacement.Width : defaultW;
            var heightDip = targetPlacement.Height > 0 ? targetPlacement.Height : defaultH;
            if (rootMonitor is { } target)
            {
                var bounds = ScreenProfileAccessor.LocalDipToPhysicalBounds(defaultLeft, defaultTop,
                    widthDip, heightDip, target.WorkingArea, target.Dpi);
                if (targetWindow is not null)
                {
                    using (targetWindow.SuppressPlacementCapture())
                    {
                        MultiScreenHost.ApplyPhysicalBounds(targetWindow, bounds, target.Dpi, targetPlacement, layoutKey, target.WorkingArea, userInitiated: true);
                    }
                }
                else
                {
                    MultiScreenHost.RecordPlacementFromPhysicalBounds(targetPlacement, bounds, target.Dpi, layoutKey, target.WorkingArea, userInitiated: true);
                }
            }
            else
            {
                targetPlacement.Left = area.Left + defaultLeft;
                targetPlacement.Top = area.Top + defaultTop;
                targetPlacement.Width = widthDip;
                targetPlacement.Height = heightDip;
                WindowScreenRecovery.CommitEditedPlacement(targetPlacement);
                targetWindow?.ApplyPlacement(targetPlacement, targetWindow.IsWidgetLocked);
            }
            SaveNow();
            return true;
        }

        var (placement, defaultLeftOther, defaultTopOther) = window switch
        {
            NoteWidgetWindow note => (note.State.Placement, 232d, 148d),
            FileBoxWindow box => (box.State.Placement, 432d, 92d),
            TodoWidgetWindow todoWindow => (todoWindow.State.Placement, 92d, 92d),
            _ => (null, 0d, 0d)
        };
        if (window is null || placement is null)
        {
            return false;
        }

        Capture(window);
        if (rootMonitor is { } targetOther)
        {
            var bounds = ScreenProfileAccessor.LocalDipToPhysicalBounds(defaultLeftOther, defaultTopOther,
                placement.Width, placement.Height, targetOther.WorkingArea, targetOther.Dpi);
            using (window.SuppressPlacementCapture())
            {
                MultiScreenHost.ApplyPhysicalBounds(window, bounds, targetOther.Dpi, placement, layoutKey, targetOther.WorkingArea, userInitiated: true);
            }
        }
        else
        {
            placement.Left = area.Left + defaultLeftOther;
            placement.Top = area.Top + defaultTopOther;
            WindowScreenRecovery.CommitEditedPlacement(placement);
            window.ApplyPlacement(placement, window.IsWidgetLocked);
        }
        SaveNow();
        return true;
    }

    private void SetWidgetVisibility(WidgetWindowBase window, bool visible)
    {
        if (_isExiting || window.IsClosingOrClosed || !_windows.Contains(window)
            || window is FileBoxWindow { IsUnclaimedDesktop: true })
        {
            return;
        }

        switch (window)
        {
            case FileBoxWindow box:
                box.State.IsHidden = !visible;
                box.SyncGroupSharedProperties();
                if (visible)
                {
                    _windowsHiddenFromTray.Remove(box);
                    if (IsSecondaryWindow(box))
                    {
                        if (_multiScreen?.TryShowSecondaryWindow(box) != true)
                        {
                            box.State.IsHidden = true;
                            box.SyncGroupSharedProperties();
                            return;
                        }
                    }
                    else
                    {
                        ShowRootWindow(box);
                    }
                    if (box.IsEdgeDocked)
                    {
                        _edgeDock.ApplyAll();
                    }
                }
                else
                {
                    _windowsHiddenFromTray.Remove(box);
                    box.HideFromApp();
                    if (box.IsEdgeDocked)
                    {
                        _edgeDock.ApplyAll();
                    }
                }
                break;
            case NoteWidgetWindow note:
                note.State.IsHidden = !visible;
                _windowsHiddenFromTray.Remove(note);
                if (visible)
                {
                    if (IsSecondaryWindow(note))
                    {
                        if (_multiScreen?.TryShowSecondaryWindow(note) != true)
                        {
                            note.State.IsHidden = true;
                            return;
                        }
                    }
                    else
                    {
                        ShowRootWindow(note);
                    }
                }
                else
                {
                    note.HideFromApp();
                }
                break;
            default:
                return;
        }

        UpdateSamplingMode();
        ScheduleSave();
    }

    private void DeleteWidget(WidgetWindowBase window)
    {
        if (window is FileBoxWindow { IsUnclaimedDesktop: true })
        {
            return;
        }

        var message = window switch
        {
            NoteWidgetWindow => "将删除此便签及其中的文字。继续吗？",
            InformationWidgetWindow { ComponentKind: { } kind } =>
                $"将从桌面隐藏“{DesktopExperienceRules.GetComponentName(kind)}”。继续吗？",
            QuickPlacesWindow => "将从桌面隐藏“快捷入口”。继续吗？",
            PeripheralBatteryWidgetWindow => "将从桌面隐藏“外设电量”。继续吗？",
            FocusWidgetWindow => "将从桌面隐藏“计时”。继续吗？",
            ResidentLauncherWindow => "将从桌面隐藏“常驻总览卡”。继续吗？",
            InformationWidgetWindow => "将删除此桌面信息组件及其本机设置。继续吗？",
            TodoWidgetWindow => "将删除此待办及其中的项目。继续吗？",
            FileBoxWindow box when box.IsGrouped =>
                $"将删除此分组收纳盒中的全部 {box.Tabs.Count} 个标签页及其映射（不删除原文件）。继续吗？",
            FileBoxWindow => "将删除此文件收纳盒及其中的映射。继续吗？",
            _ => "将删除此组件。继续吗？"
        };
        var answer = System.Windows.MessageBox.Show(
            message,
            "删除组件",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        RemoveWidget(window);
    }

    private void RemoveWidget(WidgetWindowBase window)
    {
        if (window is FileBoxWindow { IsUnclaimedDesktop: true })
        {
            return;
        }
        if (window is FileBoxWindow && _state.CleanDesktopEnabled)
        {
            _mappingWatcher.RequestSweep();
        }

        if (_multiScreen?.TryRemoveSecondaryWindow(window) == true)
        {
            return;
        }

        switch (window)
        {
            case TodoWidgetWindow todo:
                var wasPrimary = IsPrimaryTodo(todo.State);
                _state.TodoWidgets.RemoveAll(x => x.Id == todo.State.Id);
                var remainingPrimary = ScreenProfileAccessor.GetTodosForScreen(_state, screenKey: null);
                // With the last one gone the to-do card is off, so a later settings change
                // does not bring back an empty one.
                if (remainingPrimary.Count == 0)
                {
                    _state.DesktopExperience.GetComponent(DesktopComponentKind.Todo).IsVisible = false;
                    _settingsWindow?.RefreshDesktopExperience();
                }
                else if (wasPrimary)
                {
                    SyncComponentFromTodo(
                        _state.DesktopExperience.GetComponent(DesktopComponentKind.Todo),
                        remainingPrimary[0]);
                    _settingsWindow?.RefreshDesktopExperience();
                }
                break;
            case NoteWidgetWindow note:
                _state.NoteWidgets.RemoveAll(x => x.Id == note.State.Id);
                break;
            case QuickPlacesWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch).IsVisible = false;
                _settingsWindow?.RefreshDesktopExperience();
                break;
            case PeripheralBatteryWidgetWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible = false;
                _topBarEnvironment.UpdatePeripheralBatterySource();
                _settingsWindow?.RefreshDesktopExperience();
                break;
            case FocusWidgetWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible = false;
                _settingsWindow?.RefreshDesktopExperience();
                break;
            case ResidentLauncherWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher).IsVisible = false;
                _settingsWindow?.RefreshDesktopExperience();
                break;
            case InformationWidgetWindow information:
                if (information.ComponentKind is { } kind)
                {
                    _state.DesktopExperience.GetComponent(kind).IsVisible = false;
                    _settingsWindow?.RefreshDesktopExperience();
                }
                else
                {
                    _state.InformationWidgets.RemoveAll(x => x.Id == information.State.Id);
                    _settingsWindow?.Close();
                }
                break;
            case FileBoxWindow box:
                var tabIds = box.Tabs.Select(tab => tab.Id).ToHashSet();
                _state.FileBoxes.RemoveAll(x => tabIds.Contains(x.Id));
                _settingsWindow?.RefreshUnclaimedDesktopSettings();
                // Category boxes the user deleted are not created again by organising.
                foreach (var tab in box.Tabs)
                {
                    if (tab.DesktopCategory != DesktopGroupCategory.None
                        && !_state.DismissedDesktopCategories.Contains(tab.DesktopCategory))
                    {
                        _state.DismissedDesktopCategories.Add(tab.DesktopCategory);
                    }
                }
                break;
        }
        _windows.Remove(window);
        window.CanClose = true;
        window.Close();
        if (window is PeripheralBatteryWidgetWindow)
        {
            _topBarEnvironment.UpdatePeripheralBatterySource();
        }
        UpdateSamplingMode();
        SaveNow();
    }

    // A rough bound over all monitors; Start then moves any card that lands between or off
    // monitors onto the nearest work area.
    private static void SanitizePlacement(WindowPlacement placement) =>
        SanitizePlacement(placement, MonitorCatalog.GetAll());

    internal static void SanitizePlacement(
        WindowPlacement placement,
        IReadOnlyList<MonitorSnapshot> monitors)
    {
        if (monitors.Count == 0)
        {
            var area = new Rect(
                SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth,
                SystemParameters.VirtualScreenHeight);
            if (!double.IsFinite(placement.Width)) placement.Width = 320d;
            if (!double.IsFinite(placement.Height)) placement.Height = 240d;
            if (!double.IsFinite(placement.Left)) placement.Left = area.Left;
            if (!double.IsFinite(placement.Top)) placement.Top = area.Top;
            placement.Width = Math.Clamp(placement.Width, 226, Math.Max(226, area.Width));
            placement.Height = Math.Clamp(placement.Height, 72, Math.Max(72, area.Height));
            placement.Left = Math.Clamp(placement.Left, area.Left - placement.Width + 80, area.Right - 80);
            placement.Top = Math.Clamp(placement.Top, area.Top, area.Bottom - 60);
            return;
        }

        var primary = monitors.FirstOrDefault(monitor => monitor.IsPrimary) ?? monitors[0];
        var primaryScale = primary.Dpi > 0 ? primary.Dpi / 96d : 1d;
        var minLeft = double.PositiveInfinity;
        var minTop = double.PositiveInfinity;
        var maxRight = double.NegativeInfinity;
        var maxBottom = double.NegativeInfinity;
        var maxMonitorWidth = 226d;
        var maxMonitorHeight = 72d;

        foreach (var monitor in monitors)
        {
            var scale = monitor.Dpi > 0 ? monitor.Dpi / 96d : primaryScale;
            var work = monitor.WorkingArea.HasArea ? monitor.WorkingArea : monitor.Bounds;
            var bounds = monitor.Bounds.HasArea ? monitor.Bounds : work;
            // Encompass both the monitor's own DPI coordinate space and the primary-DPI
            // projection so mixed-DPI secondary monitors and negative offsets stay uncropped.
            minLeft = Math.Min(minLeft, Math.Min(bounds.Left / scale, bounds.Left / primaryScale));
            minTop = Math.Min(minTop, Math.Min(bounds.Top / scale, bounds.Top / primaryScale));
            maxRight = Math.Max(maxRight, Math.Max(bounds.Right / scale, bounds.Right / primaryScale));
            maxBottom = Math.Max(maxBottom, Math.Max(bounds.Bottom / scale, bounds.Bottom / primaryScale));
            maxMonitorWidth = Math.Max(maxMonitorWidth, work.Width / scale);
            maxMonitorHeight = Math.Max(maxMonitorHeight, work.Height / scale);
        }

        if (!double.IsFinite(placement.Width)) placement.Width = 320d;
        if (!double.IsFinite(placement.Height)) placement.Height = 240d;
        if (!double.IsFinite(placement.Left)) placement.Left = primary.WorkingArea.Left / primaryScale;
        if (!double.IsFinite(placement.Top)) placement.Top = primary.WorkingArea.Top / primaryScale;

        var totalWidth = Math.Max(maxMonitorWidth, maxRight - minLeft);
        var totalHeight = Math.Max(maxMonitorHeight, maxBottom - minTop);
        placement.Width = Math.Clamp(placement.Width, 226d, Math.Max(226d, totalWidth));
        placement.Height = Math.Clamp(placement.Height, 72d, Math.Max(72d, totalHeight));
        placement.Left = Math.Clamp(placement.Left, minLeft - placement.Width + 80d, maxRight - 80d);
        placement.Top = Math.Clamp(placement.Top, minTop, maxBottom - 60d);
    }
}
