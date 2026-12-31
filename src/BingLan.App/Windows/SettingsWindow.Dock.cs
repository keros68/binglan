using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    // The Dock page names the screen edge the Dock sits on, so its wording follows the setting.
    private void ApplyDockEdgeWording(DockEdge edge)
    {
        DockPageSubtitleText.Text = DockEdgeWording.PageSubtitle(edge);
        DockEnabledRow.Description = DockEdgeWording.EnabledDescription(edge);
        DockReserveRadio.Content = DockEdgeWording.ReserveLabel(edge);
        AutomationProperties.SetName(DockReserveRadio, DockEdgeWording.ReserveAutomationName(edge));
        DockGapRow.Header = DockEdgeWording.GapHeader(edge);
        DockGapRow.Description = DockEdgeWording.GapDescription(edge);
        AutomationProperties.SetName(DockBottomGapSlider, DockEdgeWording.GapAutomationName(edge));
        DockMaximizeReleaseRow.Header = DockEdgeWording.MaximizeReleaseHeader(edge);
        DockMaximizeReleaseRow.Description = DockEdgeWording.MaximizeReleaseDescription(edge);
        AutomationProperties.SetName(DockMaximizeReleaseCheckBox, DockEdgeWording.MaximizeReleaseHeader(edge));
        var vertical = DockEdgeRules.IsVertical(edge);
        DockControlCenterTrailingItem.Content = vertical ? "下端" : "右侧";
        DockControlCenterLeadingItem.Content = vertical ? "上端" : "左侧";
    }

    // 每屏独立桌面下某块屏单独设了显示方式时，这里的全局选项管不到它，需在此说明。
    private void RefreshDockScreenVisibilityNote()
    {
        if (DockVisibilityRow is null)
        {
            return;
        }
        var bridge = _maintenance.MultiScreen;
        DockVisibilityRow.Description = bridge?.IsEnabled() == true
            ? DesktopModeRules.GetScreenDockVisibilityNote(
                _dockState.VisibilityMode,
                bridge.GetScreens()
                    .Where(screen => screen.IsConnected)
                    .Select(screen => (screen.DisplayLabel, bridge.GetSurfacePreferences(screen.MonitorKey)?.DockVisibilityMode)))
                ?? string.Empty
            : string.Empty;
    }

    private void LoadDockSettings()
    {
        _loadingDock = true;
        try
        {
            DockEnabledCheckBox.IsChecked = _dockState.IsEnabled;
            DockOptionsPanel.IsEnabled = _dockState.IsEnabled;
            DockAdvancedBehaviorPanel.IsEnabled = _dockState.IsEnabled;
            DockReserveRadio.IsChecked =
                _dockState.VisibilityMode == DockVisibilityMode.ReserveWorkArea;
            DockSmartHideRadio.IsChecked =
                _dockState.VisibilityMode == DockVisibilityMode.SmartHide;
            RefreshDockScreenVisibilityNote();
            DockIconSizeSlider.Value = _dockState.IconSize;
            DockAutoIconSizeCheckBox.IsChecked = _dockState.AutoIconSize;
            DockHoverWindowPreviewCheckBox.IsChecked = _dockState.HoverWindowPreview;
            DockHoverMagnificationCheckBox.IsChecked = _dockState.HoverMagnification;
            var magScale = DockMagnificationRules.ClampScale(_dockState.HoverMagnificationScale);
            DockHoverMagnificationScaleSlider.Value = magScale;
            DockHoverMagnificationScaleText.Text = $"{magScale:0.00}×";
            DockHoverMagnificationScaleRow.IsEnabled = _dockState.HoverMagnification;
            RefreshDockHoverMagnificationHint();
            QuietTaskbarFlashCheckBox.IsChecked = !BingLan.App.Services.TaskbarFlashingSetting.IsEnabled();
            LoadDockLook();
            DockIconSizeText.Text = $"{_dockState.IconSize:0}";
            DockMaximizeReleaseCheckBox.IsChecked = _dockState.ReleaseWhenMaximized;
            DockMaximizeReleaseRow.IsEnabled =
                _dockState.VisibilityMode == DockVisibilityMode.ReserveWorkArea;
            DockBackgroundMaximizeCheckBox.IsChecked = _dockState.ReleaseForBackgroundMaximizedWindow;
            DockBackgroundMaximizeRow.IsEnabled = DockMaximizeReleaseRow.IsEnabled && _dockState.ReleaseWhenMaximized;
            DockAutoHideAlwaysCheckBox.IsChecked = _dockState.AutoHideAlways;
            DockRevealOnAttentionCheckBox.IsChecked = _dockState.RevealOnAttention;
            DockBounceOnAttentionCheckBox.IsChecked = _dockState.BounceOnAttention;
            DockAutoHideAlwaysRow.IsEnabled = DockRevealOnAttentionRow.IsEnabled =
                _dockState.VisibilityMode == DockVisibilityMode.SmartHide;
            DockRevealModeComboBox.SelectedItem = DockRevealModeComboBox.Items
                .OfType<ComboBoxItem>()
                .First(item => (string)item.Tag == _dockState.RevealMode.ToString());
            var normalizedEdge = DockEdgeRules.Normalize(_dockState.Edge);
            DockEdgeComboBox.SelectedItem = DockEdgeComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals((string)item.Tag, normalizedEdge.ToString(), StringComparison.Ordinal))
                ?? DockEdgeComboBox.Items.OfType<ComboBoxItem>().First();
            ApplyDockEdgeWording(normalizedEdge);
            DockStartMenuButtonCheckBox.IsChecked = _dockState.ShowStartMenuButton;
            DockLauncherButtonCheckBox.IsChecked = _dockState.ShowLauncherButton;
            DockShowDesktopButtonCheckBox.IsChecked = _dockState.ShowDesktopButton;
            DockTaskViewButtonCheckBox.IsChecked = _dockState.ShowTaskViewButton;
            DockRecentWindowsButtonCheckBox.IsChecked = _dockState.ShowRecentWindowsButton;
            DockQuickSettingsButtonCheckBox.IsChecked = _dockState.ShowQuickSettingsButton;
            DockControlCenterButtonCheckBox.IsChecked = _dockState.ShowControlCenterButton;
            DockControlCenterPositionComboBox.SelectedIndex = _dockState.ControlCenterOnLeft ? 1 : 0;
            DockControlCenterPositionRow.IsEnabled = _dockState.ShowControlCenterButton;
            DockWeatherWidgetCheckBox.IsChecked = _dockState.ShowWeatherWidget;
            SelectByTag(DockClockDisplayComboBox, DockWidgetRules.ClockDisplayMode(_dockState).ToString());
            DockClockSecondsCheckBox.IsChecked = _dockState.ShowClockSeconds;
            RefreshDockClockRows();
            DockCpuWidgetCheckBox.IsChecked = _dockState.ShowCpuWidget;
            DockNetSpeedWidgetCheckBox.IsChecked = _dockState.ShowNetSpeedWidget;
            DockShowRunningPinsSeparatelyCheckBox.IsChecked = _dockState.ShowRunningPinsSeparately;
            DockAllowElevatedWindowControlCheckBox.IsChecked = _dockState.AllowElevatedWindowControl;
            DockInnerPaddingSlider.Value = _dockState.InnerPaddingDip;
            DockInnerPaddingText.Text = $"{_dockState.InnerPaddingDip:0} DIP";
            DockBottomGapSlider.Value = _dockState.BottomGapDip;
            DockBottomGapText.Text = $"{_dockState.BottomGapDip:0} DIP";
            DockFlushWithMaximizedWindowsCheckBox.IsChecked = _dockState.FlushWithMaximizedWindows;

            if (DockPage.Visibility == Visibility.Visible)
            {
                LoadSurfaceMonitorChoices(DockMonitorComboBox, _dockState.MonitorKey);
            }

            RefreshDockPinnedList();
            RefreshDockHiddenList();
        }
        finally
        {
            _loadingDock = false;
        }
    }

    private sealed record SurfaceMonitorChoice(string? MonitorKey);

    private static void LoadSurfaceMonitorChoices(ComboBox combo, string? monitorKey)
    {
        combo.Items.Clear();
        var followsPrimary = SurfaceMonitorTargetRules.FollowsPrimary(monitorKey);
        var followItem = new ComboBoxItem
        {
            Content = "跟随 Windows 主显示器",
            Tag = new SurfaceMonitorChoice(null)
        };
        combo.Items.Add(followItem);
        if (followsPrimary)
        {
            combo.SelectedItem = followItem;
        }
        foreach (var monitor in MonitorIdentityResolver.ResolveConnected().Where(monitor => monitor.IsPersistentIdentity))
        {
            var item = new ComboBoxItem
            {
                Content = $"固定在 {monitor.DisplayLabel} · {monitor.ResolutionSummary}",
                Tag = new SurfaceMonitorChoice(monitor.MonitorKey)
            };
            combo.Items.Add(item);
            if (string.Equals(monitor.MonitorKey, monitorKey, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
            }
        }
        if (combo.SelectedItem is null)
        {
            var item = new ComboBoxItem
            {
                Content = "固定显示器未连接，连接后自动恢复",
                Tag = new SurfaceMonitorChoice(monitorKey)
            };
            combo.Items.Add(item);
            combo.SelectedItem = item;
        }
    }

    private void RefreshSurfaceMonitorChoices()
    {
        var loadingDock = _loadingDock;
        var loadingTopBar = _loadingTopBar;
        _loadingDock = _loadingTopBar = true;
        try
        {
            if (DockPage.Visibility == Visibility.Visible)
            {
                LoadSurfaceMonitorChoices(DockMonitorComboBox, _dockState.MonitorKey);
            }
            if (TopBarPage.Visibility == Visibility.Visible && _topBarState is { } state)
            {
                LoadSurfaceMonitorChoices(TopBarMonitorComboBox, state.MonitorKey);
            }
        }
        finally
        {
            _loadingDock = loadingDock;
            _loadingTopBar = loadingTopBar;
        }
    }

    private void RefreshDockPinnedList(DockPinnedApp? selected = null)
    {
        var entries = _dockState.PinnedApps
            .Select(app => new DockPinnedEntry(app))
            .ToList();
        DockPinnedList.ItemsSource = entries;
        DockPinnedList.SelectedItem = entries.FirstOrDefault(entry => ReferenceEquals(entry.App, selected));
        DockPinnedEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DockPinnedFoldText.Text = $"固定的应用（{entries.Count}）";
    }

    private void RefreshDockHiddenList()
    {
        var entries = _dockState.HiddenApps
            .Select(app => new DockPinnedEntry(app))
            .ToList();
        DockHiddenList.ItemsSource = entries;
        DockHiddenEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UnhideDockApp_Click(object sender, RoutedEventArgs e)
    {
        if (DockHiddenList.SelectedItem is not DockPinnedEntry entry)
        {
            DockStatusText.Text = "请先选择一个应用";
            return;
        }

        if (DockPinRules.Unhide(_dockState, DockPinRules.IdentityKey(entry.App)))
        {
            RefreshDockHiddenList();
            ApplyDockChange($"{entry.App.DisplayName} 会重新显示在 Dock 上");
        }
    }

    private void DockSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDock || DockEnabledCheckBox is null || DockMonitorComboBox is null || DockMaximizeReleaseRow is null
            || DockAutoHideAlwaysCheckBox is null || DockRevealOnAttentionCheckBox is null
            || DockBounceOnAttentionCheckBox is null || DockShowRunningPinsSeparatelyCheckBox is null
            || DockHoverWindowPreviewCheckBox is null || DockFlushWithMaximizedWindowsCheckBox is null
            || DockBackgroundMaximizeRow is null || DockBackgroundMaximizeCheckBox is null
            || DockQuickSettingsButtonCheckBox is null || DockAllowElevatedWindowControlCheckBox is null
            || DockControlCenterButtonCheckBox is null)
        {
            return;
        }

        _dockState.IsEnabled = DockEnabledCheckBox.IsChecked == true;
        DockOptionsPanel.IsEnabled = _dockState.IsEnabled;
        DockAdvancedBehaviorPanel.IsEnabled = _dockState.IsEnabled;
        var previousVisibility = _dockState.VisibilityMode;
        _dockState.VisibilityMode = DockSmartHideRadio.IsChecked == true
            ? DockVisibilityMode.SmartHide
            : DockVisibilityMode.ReserveWorkArea;
        if (previousVisibility == DockVisibilityMode.SmartHide
            && _dockState.VisibilityMode == DockVisibilityMode.ReserveWorkArea
            && ReferenceEquals(sender, DockReserveRadio))
        {
            _loadingDock = true;
            try
            {
                DockMaximizeReleaseCheckBox.IsChecked = false;
            }
            finally
            {
                _loadingDock = false;
            }
        }
        _dockState.ReleaseWhenMaximized = DockMaximizeReleaseCheckBox.IsChecked == true;
        DockMaximizeReleaseRow.IsEnabled =
            _dockState.VisibilityMode == DockVisibilityMode.ReserveWorkArea;
        _dockState.ReleaseForBackgroundMaximizedWindow = DockBackgroundMaximizeCheckBox.IsChecked == true;
        DockBackgroundMaximizeRow.IsEnabled = DockMaximizeReleaseRow.IsEnabled && _dockState.ReleaseWhenMaximized;
        _dockState.AutoHideAlways = DockAutoHideAlwaysCheckBox.IsChecked == true;
        _dockState.RevealOnAttention = DockRevealOnAttentionCheckBox.IsChecked == true;
        _dockState.BounceOnAttention = DockBounceOnAttentionCheckBox.IsChecked == true;
        _dockState.HoverWindowPreview = DockHoverWindowPreviewCheckBox.IsChecked == true;
        _dockState.FlushWithMaximizedWindows = DockFlushWithMaximizedWindowsCheckBox.IsChecked == true;
        DockAutoHideAlwaysRow.IsEnabled = DockRevealOnAttentionRow.IsEnabled =
            _dockState.VisibilityMode == DockVisibilityMode.SmartHide;
        RefreshDockScreenVisibilityNote();
        if (DockRevealModeComboBox?.SelectedItem is ComboBoxItem { Tag: string revealTag }
            && Enum.TryParse<DockRevealMode>(revealTag, out var revealMode))
        {
            _dockState.RevealMode = revealMode;
        }
        if (DockEdgeComboBox?.SelectedItem is ComboBoxItem { Tag: string edgeTag }
            && Enum.TryParse<DockEdge>(edgeTag, out var dockEdge))
        {
            _dockState.Edge = DockEdgeRules.Normalize(dockEdge);
            ApplyDockEdgeWording(_dockState.Edge);
        }
        _dockState.ShowStartMenuButton = DockStartMenuButtonCheckBox.IsChecked == true;
        _dockState.ShowLauncherButton = DockLauncherButtonCheckBox.IsChecked == true;
        _dockState.ShowDesktopButton = DockShowDesktopButtonCheckBox.IsChecked == true;
        _dockState.ShowTaskViewButton = DockTaskViewButtonCheckBox.IsChecked == true;
        _dockState.ShowRecentWindowsButton = DockRecentWindowsButtonCheckBox.IsChecked == true;
        _dockState.ShowQuickSettingsButton = DockQuickSettingsButtonCheckBox.IsChecked == true;
        _dockState.ShowControlCenterButton = DockControlCenterButtonCheckBox.IsChecked == true;
        _dockState.ControlCenterOnLeft = DockControlCenterPositionComboBox.SelectedIndex == 1;
        DockControlCenterPositionRow.IsEnabled = _dockState.ShowControlCenterButton;
        _dockState.ShowWeatherWidget = DockWeatherWidgetCheckBox.IsChecked == true;
        if (DockClockDisplayComboBox.SelectedItem is ComboBoxItem { Tag: string clockTag }
            && Enum.TryParse<DockClockDisplayMode>(clockTag, out var clockMode))
        {
            DockWidgetRules.SetClockDisplayMode(_dockState, clockMode);
        }
        _dockState.ShowClockSeconds = DockClockSecondsCheckBox.IsChecked == true;
        RefreshDockClockRows();
        _dockState.ShowCpuWidget = DockCpuWidgetCheckBox.IsChecked == true;
        _dockState.ShowNetSpeedWidget = DockNetSpeedWidgetCheckBox.IsChecked == true;
        _dockState.ShowRunningPinsSeparately = DockShowRunningPinsSeparatelyCheckBox.IsChecked == true;
        _dockState.AllowElevatedWindowControl = DockAllowElevatedWindowControlCheckBox.IsChecked == true;
        if (ReferenceEquals(sender, DockMonitorComboBox)
            && DockMonitorComboBox.SelectedItem is ComboBoxItem { Tag: SurfaceMonitorChoice choice })
        {
            _dockState.MonitorKey = choice.MonitorKey;
            _dockState.MonitorDeviceName = null;
        }
        ApplyDockChange(_dockState.IsEnabled ? "已应用" : "冰蓝 Dock 已关闭");
        LoadDesktopMode();
    }

    private void LoadDockLook()
    {
        _loadingDockLook = true;
        try
        {
            DockSegmentsRow.Header = UiText.Get("SegmentDock");
            DockSegmentsRow.Description = UiText.Get("SegmentNote");
            System.Windows.Automation.AutomationProperties.SetName(DockSegmentsCheckBox, DockSegmentsRow.Header);
            DockSegmentsCheckBox.IsChecked = _dockState.SegmentGroups;
            DockFrostedRadio.IsChecked = _dockState.FrostedGlass;
            DockClearGlassRadio.IsChecked = !_dockState.FrostedGlass;
            DockFollowLookRadio.IsChecked = _dockState.FollowCardLook;
            DockCustomLookRadio.IsChecked = !_dockState.FollowCardLook;
            DockCustomLookPanel.Visibility = _dockState.FollowCardLook ? Visibility.Collapsed : Visibility.Visible;
            DockColorEditor.Text = _dockState.SurfaceColor;
            DockOpacitySlider.Value = _dockState.SurfaceOpacity;
            DockOpacityText.Text = $"{_dockState.SurfaceOpacity * 100:0}%";
            var preview = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(_dockState.SurfaceColor)!);
            preview.Freeze();
            DockColorPreview.Background = preview;
            PaletteSwatches.Select(
                DockPaletteSwatches,
                _dockState.FollowCardLook
                    ? null
                    : DesktopStyleRules.Palettes.FirstOrDefault(palette => palette.Body == _dockState.SurfaceColor)?.Key);
        }
        finally
        {
            _loadingDockLook = false;
        }
        RefreshAppearanceOverrides();
    }

    private void DockLook_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDockLook || _loadingDock || DockCustomLookRadio is null)
        {
            return;
        }

        _dockState.FollowCardLook = DockFollowLookRadio.IsChecked == true;
        ApplyDockChange(_dockState.FollowCardLook ? "Dock 跟随卡片外观" : "Dock 使用自定义外观");
        LoadDockLook();
    }

    private void DockSegments_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDockLook || _loadingDock || DockSegmentsCheckBox is null) return;
        _dockState.SegmentGroups = DockSegmentsCheckBox.IsChecked == true;
        ApplyDockChange(UiText.Get(_dockState.SegmentGroups ? "SegmentOn" : "SegmentOff"));
    }

    private void DockFrosted_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDockLook || _loadingDock || DockFrostedRadio is null)
        {
            return;
        }

        _dockState.FrostedGlass = DockFrostedRadio.IsChecked == true;
        ApplyDockChange(_dockState.FrostedGlass ? "Dock 已切换为磨砂玻璃" : "Dock 已切换为清透玻璃");
    }

    private void DockOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingDockLook || _loadingDock || DockOpacityText is null)
        {
            return;
        }

        _dockState.SurfaceOpacity = e.NewValue;
        DockOpacityText.Text = $"{e.NewValue * 100:0}%";
        ApplyDockChange("已调整 Dock 玻璃浓度");
    }

    private void DockColorEditor_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            DockColorEditor_Commit(sender, e);
            e.Handled = true;
        }
    }

    private void DockColorEditor_Commit(object sender, RoutedEventArgs e)
    {
        if (_loadingDockLook)
        {
            return;
        }

        var color = WidgetAppearanceRules.CoerceColorOrDefault(DockColorEditor.Text, _dockState.SurfaceColor);
        if (color != _dockState.SurfaceColor)
        {
            _dockState.SurfaceColor = color;
            ApplyDockChange("已调整 Dock 颜色");
        }
        LoadDockLook();
    }

    private void DockChooseColor_Click(object sender, RoutedEventArgs e)
    {
        var current = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(_dockState.SurfaceColor)!;
        if (!NativeColorDialog.TryPickColor(this, current, out var chosen))
        {
            return;
        }

        _dockState.SurfaceColor = chosen;
        ApplyDockChange("已调整 Dock 颜色");
        LoadDockLook();
    }

    private void QuietTaskbarFlash_Click(object sender, RoutedEventArgs e)
    {
        var quiet = QuietTaskbarFlashCheckBox.IsChecked == true;
        try
        {
            BingLan.App.Services.TaskbarFlashingSetting.SetEnabled(!quiet);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException
            or System.Security.SecurityException or IOException)
        {
            QuietTaskbarFlashCheckBox.IsChecked = !quiet;
            TaskbarStatusText.Text = $"无法更改任务栏闪烁设置：{exception.Message}";
            return;
        }
        TaskbarStatusText.Text = quiet
            ? "已关闭任务栏应用闪烁，新消息只在 Dock 上标记"
            : "已恢复 Windows 默认的任务栏应用闪烁";
    }

    private void DockIconSize_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingDock || DockIconSizeText is null)
        {
            return;
        }

        _dockState.IconSize = e.NewValue;
        DockIconSizeText.Text = $"{e.NewValue:0}";
        ApplyDockChange("已调整图标大小");
    }

    private void DockAutoIconSize_Changed(object sender, RoutedEventArgs e)
    {
        // DockStatusText parses after this row; a null means XAML loading is still
        // running and the checked state is the initial one, not a user action.
        if (_loadingDock || DockAutoIconSizeCheckBox is null || DockStatusText is null)
        {
            return;
        }

        _dockState.AutoIconSize = DockAutoIconSizeCheckBox.IsChecked == true;
        ApplyDockChange(
            _dockState.AutoIconSize ? "已开启自动缩小图标" : "已关闭自动缩小图标");
    }

    private void DockHoverMagnification_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDock || DockHoverMagnificationCheckBox is null || DockHoverMagnificationScaleRow is null || DockStatusText is null)
        {
            return;
        }

        _dockState.HoverMagnification = DockHoverMagnificationCheckBox.IsChecked == true;
        DockHoverMagnificationScaleRow.IsEnabled = _dockState.HoverMagnification;
        RefreshDockHoverMagnificationHint();
        ApplyDockChange(DockMagnificationRules.ToggleStatusMessage(
            _dockState.HoverMagnification,
            _maintenance.Style.Motion,
            SystemParameters.ClientAreaAnimation));
    }

    private void RefreshDockHoverMagnificationHint()
    {
        if (DockHoverMagnificationRow is null)
        {
            return;
        }

        DockHoverMagnificationRow.Description = DockMagnificationRules.SettingDescription(
            _dockState.HoverMagnification,
            _maintenance.Style.Motion,
            SystemParameters.ClientAreaAnimation);
    }

    private void DockHoverMagnificationScale_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingDock || DockHoverMagnificationScaleText is null)
        {
            return;
        }

        var clamped = DockMagnificationRules.ClampScale(Math.Round(e.NewValue, 2));
        _dockState.HoverMagnificationScale = clamped;
        DockHoverMagnificationScaleText.Text = $"{clamped:0.00}×";
        ApplyDockChange("已调整悬停放大强度");
    }

    private void DockInnerPadding_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingDock || DockInnerPaddingText is null)
        {
            return;
        }

        _dockState.InnerPaddingDip = e.NewValue;
        DockInnerPaddingText.Text = $"{e.NewValue:0} DIP";
        ApplyDockChange("已调整 Dock 内边距");
    }

    private void DockBottomGap_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingDock || DockBottomGapText is null)
        {
            return;
        }

        _dockState.BottomGapDip = e.NewValue;
        DockBottomGapText.Text = $"{e.NewValue:0} DIP";
        ApplyDockChange("已调整距底部高度");
    }

    private void ImportTaskbarPins_Click(object sender, RoutedEventArgs e)
    {
        var added = _maintenance.ImportTaskbarPins();
        RefreshDockPinnedList();
        DockStatusText.Text = added > 0 ? $"已导入 {added} 个应用" : "任务栏上的应用都已在 Dock 中";
    }

    private void AddDockApp_Click(object sender, RoutedEventArgs e)
    {
        AppPickerDialog.Open(this, _dockState.PinnedApps, chosen =>
        {
            var pinned = chosen.Where(app => DockPinRules.Pin(_dockState, app)).ToList();
            RefreshDockPinnedList(pinned.LastOrDefault());
            ApplyDockChange(pinned.Count > 0 ? $"已固定 {pinned.Count} 个应用" : "所选应用已在 Dock 中");
        });
    }

    private void MoveDockAppUp_Click(object sender, RoutedEventArgs e) => MoveSelectedDockApp(-1);

    private void MoveDockAppDown_Click(object sender, RoutedEventArgs e) => MoveSelectedDockApp(1);

    private void MoveSelectedDockApp(int offset)
    {
        if (DockPinnedList.SelectedItem is not DockPinnedEntry entry)
        {
            DockStatusText.Text = "请先选择一个应用";
            return;
        }

        var key = DockPinRules.IdentityKey(entry.App);
        if (DockPinRules.Move(_dockState, key, DockPinRules.IndexOf(_dockState, key) + offset))
        {
            RefreshDockPinnedList(entry.App);
            ApplyDockChange("已调整顺序");
        }
    }

    private void UnpinDockApp_Click(object sender, RoutedEventArgs e)
    {
        if (DockPinnedList.SelectedItem is not DockPinnedEntry entry)
        {
            DockStatusText.Text = "请先选择一个应用";
            return;
        }

        if (DockPinRules.Unpin(_dockState, DockPinRules.IdentityKey(entry.App)))
        {
            RefreshDockPinnedList();
            ApplyDockChange($"已取消固定 {entry.App.DisplayName}");
        }
    }

    private void ApplyDockChange(string status)
    {
        _applyDock();
        DockStatusText.Text = status;
    }

    private void RefreshDockClockRows()
    {
        var showsTime = DockWidgetRules.ClockDisplayMode(_dockState) == DockClockDisplayMode.TimeAndDate;
        DockClockSecondsRow.IsEnabled = showsTime;
        DockClockDisplayRow.Description = showsTime && _topBarState is { IsEnabled: true, Modules.Clock: true }
            && _maintenance.IsTopBarHiddenForDesktopIcons?.Invoke() != true
            ? "点击日期或时间打开日历。顶栏已显示时间，可以关闭这里"
            : "点击日期或时间打开日历";
    }
}
