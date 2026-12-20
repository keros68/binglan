using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.TopBar;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    // ---------------------------------------------------------------- 顶端信息条

    private void LoadTopBarSettings()
    {
        if (_topBarState is not { } state)
        {
            return;
        }

        _loadingTopBar = true;
        try
        {
            TopBarEnabledCheckBox.IsChecked = state.IsEnabled;
            TopBarOptionsPanel.IsEnabled = state.IsEnabled;
            TopBarSearchBehaviorGroup.IsEnabled = state.IsEnabled;
            TopBarAdvancedBehaviorPanel.IsEnabled = state.IsEnabled;
            TopBarReserveRadio.IsChecked = state.VisibilityMode == TopBarVisibilityMode.ReserveTopEdge;
            TopBarSmartHideRadio.IsChecked = state.VisibilityMode == TopBarVisibilityMode.SmartHide;
            TopBarHideWhenDesktopIconsVisibleCheckBox.IsChecked = state.HideWhenDesktopIconsVisible;
            UpdateTopBarDesktopIconsHint();
            TopBarPositionComboBox.SelectedIndex = state.ShowAtBottom ? 1 : 0;
            ApplyTopBarPositionWording(state.ShowAtBottom);
            TopBarHeightSlider.Value = Math.Clamp(
                double.IsFinite(state.Height) ? state.Height : TopBarState.DefaultHeightDip,
                TopBarState.MinimumHeightDip,
                TopBarState.MaximumHeightDip);
            LoadTopBarSearchHotkey();

            if (TopBarPage.Visibility == Visibility.Visible)
            {
                LoadSurfaceMonitorChoices(TopBarMonitorComboBox, state.MonitorKey);
            }

            LoadTopBarVisualEditor();
            LoadTopBarLook();
        }
        finally
        {
            _loadingTopBar = false;
        }
    }

    private void TopBarSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingTopBar || _updatingTopBarVisualEditor || _topBarState is not { } state
            || TopBarEnabledCheckBox is null || TopBarMonitorComboBox is null || TopBarPositionComboBox is null)
        {
            return;
        }

        if (ReferenceEquals(sender, TopBarAppMenuButtonCheckBox))
        {
            SetTopBarModuleEnabled(TopBarModuleKind.AppMenu, TopBarAppMenuButtonCheckBox.IsChecked == true);
            return;
        }

        state.IsEnabled = TopBarEnabledCheckBox.IsChecked == true;
        TopBarOptionsPanel.IsEnabled = state.IsEnabled;
        TopBarSearchBehaviorGroup.IsEnabled = state.IsEnabled;
        TopBarAdvancedBehaviorPanel.IsEnabled = state.IsEnabled;
        state.VisibilityMode = TopBarSmartHideRadio.IsChecked == true
            ? TopBarVisibilityMode.SmartHide
            : TopBarVisibilityMode.ReserveTopEdge;
        state.HideWhenDesktopIconsVisible = TopBarHideWhenDesktopIconsVisibleCheckBox?.IsChecked == true;
        UpdateTopBarDesktopIconsHint();
        if (ReferenceEquals(sender, TopBarPositionComboBox) && TopBarPositionComboBox.SelectedIndex >= 0)
        {
            state.ShowAtBottom = TopBarPositionComboBox.SelectedIndex == 1;
            ApplyTopBarPositionWording(state.ShowAtBottom);
        }
        if (ReferenceEquals(sender, TopBarMonitorComboBox)
            && TopBarMonitorComboBox.SelectedItem is ComboBoxItem { Tag: SurfaceMonitorChoice choice })
        {
            state.MonitorKey = choice.MonitorKey;
            state.MonitorDeviceName = null;
        }
        LoadTopBarVisualEditor();
        ApplyTopBarChange(state.IsEnabled ? "已应用" : "顶部信息条已关闭");
        RefreshAppearanceOverrides();
    }

    internal void RefreshTopBarDesktopIconsHint() => UpdateTopBarDesktopIconsHint();

    private void UpdateTopBarDesktopIconsHint()
    {
        if (TopBarHideDesktopIconsHintText is null)
        {
            return;
        }

        TopBarHideDesktopIconsHintText.Visibility = _taskbarState.FullHide
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ApplyTopBarPositionWording(bool atBottom)
    {
        TopBarReserveRadio.Content = atBottom ? "始终显示，预留底部空间" : "始终显示，预留顶部空间";
        AutomationProperties.SetName(TopBarReserveRadio, (string)TopBarReserveRadio.Content);
    }

    private void SelectTopBarSearchEngine(string? engineKey)
    {
        if (TopBarSearchEngineComboBox is null)
        {
            return;
        }
        var normalized = TopBarSearchRowRules.NormalizeEngineKey(engineKey);
        foreach (var entry in TopBarSearchEngineComboBox.Items)
        {
            if (entry is ComboBoxItem { Tag: string tag } item
                && string.Equals(tag, normalized, StringComparison.OrdinalIgnoreCase))
            {
                TopBarSearchEngineComboBox.SelectedItem = item;
                return;
            }
        }
        if (TopBarSearchEngineComboBox.Items.Count > 0)
        {
            TopBarSearchEngineComboBox.SelectedIndex = 0;
        }
    }

    private void UpdateTopBarSearchEngineUi(TopBarState state)
    {
        var inlineOn = state.SearchInline == true;
        var customSelected = TopBarSearchRowRules.NormalizeEngineKey(state.SearchEngine)
            == TopBarSearchRowRules.EngineCustom;
        TopBarSearchInlineRow.IsEnabled = state.Modules.Search;
        TopBarSearchEngineRow.Visibility = inlineOn ? Visibility.Visible : Visibility.Collapsed;
        TopBarSearchEngineRow.IsEnabled = state.Modules.Search && inlineOn;
        TopBarSearchCustomUrlRow.Visibility = inlineOn && customSelected ? Visibility.Visible : Visibility.Collapsed;
        TopBarSearchCustomUrlRow.IsEnabled = state.Modules.Search && inlineOn;
    }

    private void TopBarSearchCustomUrl_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitTopBarSearchCustomUrl();
            e.Handled = true;
        }
    }

    private void TopBarSearchCustomUrl_Commit(object sender, RoutedEventArgs e) =>
        CommitTopBarSearchCustomUrl();

    private void CommitTopBarSearchCustomUrl()
    {
        if (_loadingTopBar || _topBarState is not { } state || TopBarSearchCustomUrlTextBox is null)
        {
            return;
        }

        var raw = TopBarSearchCustomUrlTextBox.Text.Trim();
        if (raw.Length == 0)
        {
            SetTopBarSearchCustomUrlError(null);
            if (state.SearchCustomUrl is null)
            {
                return;
            }
            state.SearchCustomUrl = null;
            ApplyTopBarChange("已清空自定义网址，未填写时将回退到必应");
            return;
        }

        if (!TopBarSearchRowRules.IsValidCustomTemplate(raw))
        {
            const string message = "格式无效：需包含 {0} 占位符且为有效的 http/https 网址，当前未保存";
            SetTopBarSearchCustomUrlError(message);
            if (TopBarStatusText is not null)
            {
                TopBarStatusText.Text = message;
            }
            return;
        }

        SetTopBarSearchCustomUrlError(null);
        if (string.Equals(state.SearchCustomUrl, raw, StringComparison.Ordinal))
        {
            return;
        }

        state.SearchCustomUrl = raw;
        TopBarSearchCustomUrlTextBox.Text = raw;
        ApplyTopBarChange("已保存自定义搜索网址");
    }

    private void SetTopBarSearchCustomUrlError(string? message)
    {
        if (TopBarSearchCustomUrlErrorText is null)
        {
            return;
        }

        if (string.IsNullOrEmpty(message))
        {
            TopBarSearchCustomUrlErrorText.Text = string.Empty;
            TopBarSearchCustomUrlErrorText.Visibility = Visibility.Collapsed;
            return;
        }

        TopBarSearchCustomUrlErrorText.Text = message;
        TopBarSearchCustomUrlErrorText.Visibility = Visibility.Visible;
    }

    private static bool IsTopBarOrderModuleAvailable(TopBarModuleKind kind) =>
        kind != TopBarModuleKind.TrayOverflow || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    private static bool IsTopBarModuleVisible(TopBarState state, TopBarModuleKind kind) =>
        IsTopBarOrderModuleAvailable(kind) && TopBarRules.IsModuleOn(state, kind);

    private void MoveTopBarModule(TopBarModuleKind kind, int delta)
    {
        if (_topBarState is not { } state)
        {
            return;
        }

        if (!TopBarRules.MoveModule(state, kind, delta, item => IsTopBarModuleVisible(state, item)))
        {
            return;
        }

        LoadTopBarVisualEditor();
        ApplyTopBarChange($"已调整“{TopBarRules.ModuleLabel(kind)}”位置");
    }

    private void MoveTopBarModuleSide(TopBarModuleKind kind, TopBarModuleSide targetSide)
    {
        if (_topBarState is not { } state)
        {
            return;
        }

        if (!TopBarRules.MoveModuleToSide(state, kind, targetSide))
        {
            return;
        }

        LoadTopBarVisualEditor();
        var sideName = targetSide == TopBarModuleSide.Left ? "左侧" : "右侧";
        ApplyTopBarChange($"已将“{TopBarRules.ModuleLabel(kind)}”移到{sideName}");
    }

    private void TopBarResetOrder_Click(object sender, RoutedEventArgs e)
    {
        if (_topBarState is not { } state)
        {
            return;
        }
        TopBarRules.ResetOrder(state);
        LoadTopBarVisualEditor();
        ApplyTopBarChange("已恢复顶部信息条默认模块顺序");
    }

    private void LoadTopBarSearchHotkey()
    {
        if (TopBarSearchHotkeyButton is null || TopBarSearchHotkeyHint is null)
        {
            return;
        }
        var configured = _maintenance.Hotkeys.Launcher;
        TopBarSearchHotkeyHint.Text = string.Empty;
        TopBarSearchHotkeyButton.Content = string.IsNullOrWhiteSpace(configured)
            ? "未设置"
            : TopBarSearchRules.ParseHotkey(configured) is { } binding
                ? TopBarSearchRules.FormatHotkey(binding)
                : configured;
    }

    private void TopBarSearchHotkeyClear_Click(object sender, RoutedEventArgs e)
    {
        _recordingSearchHotkey = false;
        GlobalHotkeyRules.Set(_maintenance.Hotkeys, GlobalHotkeyKind.Launcher, string.Empty);
        if (_topBarState is not null)
        {
            _topBarState.SearchHotkey = string.Empty;
        }
        LoadTopBarSearchHotkey();
        _maintenance.ApplyGlobalHotkeys();
        ApplyTopBarChange("已清空总览卡快捷键");
    }

    private void TopBarSearchHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (_topBarState is null)
        {
            return;
        }
        _recordingSearchHotkey = !_recordingSearchHotkey;
        if (_recordingSearchHotkey)
        {
            TopBarSearchHotkeyHint.Text = string.Empty;
            TopBarSearchHotkeyButton.Content = "按下组合键…";
            TopBarSearchHotkeyButton.Focus();
        }
        else
        {
            LoadTopBarSearchHotkey();
        }
    }

    private void TopBarSearchHotkey_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_recordingSearchHotkey || _topBarState is not { } state)
        {
            return;
        }
        e.Handled = true;
        // With Alt held the real key arrives on SystemKey.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Escape)
        {
            StopSearchHotkeyRecording(state);
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None)
        {
            return;
        }
        if (HotkeyToken(key) is not { } token)
        {
            TopBarSearchHotkeyHint.Text = "这个键不能作为热键主键";
            return;
        }
        var parts = new List<string>(5);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            parts.Add("Ctrl");
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            parts.Add("Alt");
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            parts.Add("Shift");
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows))
        {
            parts.Add("Win");
        }
        if (parts.Count == 0)
        {
            TopBarSearchHotkeyHint.Text = "需要至少一个修饰键（Ctrl/Alt/Shift/Win）";
            return;
        }
        parts.Add(token);
        var text = string.Join("+", parts);
        if (TopBarSearchRules.ParseHotkey(text) is null)
        {
            TopBarSearchHotkeyHint.Text = "组合无效";
            return;
        }
        if (GlobalHotkeyRules.FindInternalConflict(_maintenance.Hotkeys, GlobalHotkeyKind.Launcher, text) is { } conflict)
        {
            TopBarSearchHotkeyHint.Text = GlobalHotkeyRules.FormatConflictHint(
                GlobalHotkeyProbeResult.OwnedByBingLan(conflict));
            return;
        }
        if (_probeTopBarSearchHotkey?.Invoke(text) is { IsAvailable: false } probe)
        {
            TopBarSearchHotkeyHint.Text = GlobalHotkeyRules.FormatConflictHint(probe);
            return;
        }
        GlobalHotkeyRules.Set(_maintenance.Hotkeys, GlobalHotkeyKind.Launcher, text);
        state.SearchHotkey = text;
        StopSearchHotkeyRecording(state);
        _maintenance.ApplyGlobalHotkeys();
        ApplyTopBarChange("已更新搜索热键");
    }

    private void TopBarSearchHotkey_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_recordingSearchHotkey && _topBarState is { } state)
        {
            StopSearchHotkeyRecording(state);
        }
    }

    private void StopSearchHotkeyRecording(TopBarState state)
    {
        _recordingSearchHotkey = false;
        LoadTopBarSearchHotkey();
    }

    private static string? HotkeyToken(Key key) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString(),
        >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(),
        >= Key.F1 and <= Key.F24 => key.ToString(),
        Key.Space => "Space",
        _ => null
    };

    private void LoadTopBarLook()
    {
        if (_topBarState is not { } state)
        {
            return;
        }

        _loadingTopBarLook = true;
        try
        {
            TopBarFollowLookRadio.IsChecked = state.FollowCardLook;
            TopBarCustomLookRadio.IsChecked = !state.FollowCardLook;
            TopBarCustomLookPanel.Visibility = state.FollowCardLook ? Visibility.Collapsed : Visibility.Visible;
            TopBarColorEditor.Text = state.SurfaceColor;
            TopBarOpacitySlider.Value = state.SurfaceOpacity;
            TopBarOpacityText.Text = $"{state.SurfaceOpacity * 100:0}%";
            TopBarAutoInkRadio.IsChecked = state.InkMode == TopBarInkMode.Auto;
            TopBarWhiteInkRadio.IsChecked = state.InkMode == TopBarInkMode.White;
            TopBarDarkInkRadio.IsChecked = state.InkMode == TopBarInkMode.Dark;
        }
        finally
        {
            _loadingTopBarLook = false;
        }
        RefreshAppearanceOverrides();
    }

    private void RefreshTopBarMaterialControls(TopBarState state)
    {
        if (TopBarColorPreview is null)
        {
            return;
        }

        var surface = DesktopStyleRules.TopBar(_maintenance.Style, state).Surface;
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(surface)!;
        var preview = new System.Windows.Media.SolidColorBrush(color);
        preview.Freeze();
        TopBarColorPreview.Background = preview;
    }

    private void TopBarLook_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingTopBarLook || _loadingTopBar || _topBarState is null || TopBarCustomLookRadio is null)
        {
            return;
        }

        _topBarState.FollowCardLook = TopBarFollowLookRadio.IsChecked == true;
        ApplyTopBarChange(_topBarState.FollowCardLook ? "信息条跟随卡片外观" : "信息条使用自定义外观");
        LoadTopBarLook();
    }

    private void TopBarInk_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingTopBarLook || _loadingTopBar || _topBarState is not { } state)
        {
            return;
        }

        state.InkMode = sender == TopBarWhiteInkRadio ? TopBarInkMode.White
            : sender == TopBarDarkInkRadio ? TopBarInkMode.Dark : TopBarInkMode.Auto;
        ApplyTopBarChange("已调整文字与图标颜色");
        RefreshAppearanceOverrides();
    }

    private void TopBarOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingTopBarLook || _loadingTopBar || _topBarState is not { FollowCardLook: false } state || TopBarOpacityText is null)
        {
            return;
        }

        state.SurfaceOpacity = e.NewValue;
        TopBarOpacityText.Text = $"{e.NewValue * 100:0}%";
        RefreshTopBarMaterialControls(state);
        ApplyTopBarChange("已调整信息条不透明度");
    }

    private void TopBarHeight_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TopBarHeightText is not null)
        {
            TopBarHeightText.Text = $"{e.NewValue:0} DIP";
        }
        // IsLoaded keeps the parse-time coercion (unset Value snapping to the minimum)
        // from counting as a user change before the window even exists.
        if (!IsLoaded || _loadingTopBar || _topBarState is null)
        {
            return;
        }

        _topBarState.Height = e.NewValue;
        ApplyTopBarChange("已调整信息条高度");
    }

    private void TopBarColorEditor_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            TopBarColorEditor_Commit(sender, e);
            e.Handled = true;
        }
    }

    private void TopBarColorEditor_Commit(object sender, RoutedEventArgs e)
    {
        if (_loadingTopBarLook || _topBarState is not { FollowCardLook: false } state)
        {
            return;
        }

        var color = WidgetAppearanceRules.CoerceColorOrDefault(TopBarColorEditor.Text, state.SurfaceColor);
        if (color != state.SurfaceColor)
        {
            state.SurfaceColor = color;
            ApplyTopBarChange("已调整信息条颜色");
        }
        LoadTopBarLook();
    }

    private void TopBarChooseColor_Click(object sender, RoutedEventArgs e)
    {
        if (_topBarState is not { FollowCardLook: false } state)
        {
            return;
        }

        var current = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(state.SurfaceColor)!;
        if (!NativeColorDialog.TryPickColor(this, current, out var chosen))
        {
            return;
        }

        state.SurfaceColor = chosen;
        ApplyTopBarChange("已调整信息条颜色");
        LoadTopBarLook();
    }

    private void ApplyTopBarChange(string status)
    {
        if (TopBarStatusText is not null)
        {
            TopBarStatusText.Text = status;
        }
        // Let the current input/selection message finish, and apply only the latest
        // slider or preset value if several events arrived in the same dispatcher turn.
        if (_topBarApplyQueued) return;
        _topBarApplyQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _topBarApplyQueued = false;
            _applyTopBar?.Invoke();
            LoadDesktopMode();
        }, DispatcherPriority.Background);
    }
}
