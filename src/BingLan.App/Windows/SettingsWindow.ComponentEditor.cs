using System.Diagnostics.CodeAnalysis;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private void DesktopComponentList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (DesktopComponentList?.SelectedItem is not DesktopComponentSettingsEntry entry
            || SelectedComponentVisibleCheckBox is null)
        {
            return;
        }

        // A change typed for the previous card is saved before its editor is replaced.
        CommitPendingTitleEdits();
        if (_componentApplyTimer.IsEnabled)
        {
            _componentApplyTimer.Stop();
            ApplySelectedComponent(refreshList: false);
        }
        _selectedComponentEntry = entry;
        UpdateSettingsRevealedFileBox(entry.Window as FileBoxWindow);
        ScrollSelectedComponentIntoView(entry);
        UnclaimedDesktopPanel.Visibility = entry.IsUnclaimedDesktop ? Visibility.Visible : Visibility.Collapsed;
        if (entry.IsUnclaimedPlaceholder)
        {
            SelectedWidgetAppearanceHost.Content = null;
            FileBoxCollectPanel.Visibility = Visibility.Collapsed;
            FileBoxDesktopHintPanel.Visibility = Visibility.Collapsed;
            BuiltInComponentHeaderBar.Visibility = Visibility.Collapsed;
            BuiltInComponentEditorPanel.Visibility = Visibility.Collapsed;
            SelectedWidgetHeaderBar.Visibility = Visibility.Collapsed;
            SelectedWidgetEditorPanel.Visibility = Visibility.Collapsed;
            UpdateMoveScreenControls(null);
            RefreshUnclaimedDesktopSettings();
            UpdateBreadcrumbBar();
            ComponentsPage.ScrollToTop();
            return;
        }
        if (entry.Kind is { } kind)
        {
            SelectedWidgetAppearanceHost.Content = null;
            FileBoxCollectPanel.Visibility = Visibility.Collapsed;
            FileBoxDesktopHintPanel.Visibility = Visibility.Collapsed;
            SelectedWidgetHeaderBar.Visibility = Visibility.Collapsed;
            SelectedWidgetEditorPanel.Visibility = Visibility.Collapsed;
            BuiltInComponentHeaderBar.Visibility = Visibility.Visible;
            BuiltInComponentEditorPanel.Visibility = Visibility.Visible;
            LoadSelectedComponentEditor(kind, entry.Window);
            UpdateBuiltInHeaderBarState(kind, entry);
            ResetComponentMoreFolds();
            UpdateOwnLookSummary(kind);
            SyncBuiltInComponentTabsForSelection(kind);
            // 待办卡片自身走内置组件分支（DesktopExperience 有 Todo 组件项），
            // 周历设置面板必须在这里点亮；其余内置组件保持隐藏。
            if (kind == DesktopComponentKind.Todo && entry.Window is TodoWidgetWindow todoWindow)
            {
                LoadTodoSettings(todoWindow);
            }
            else
            {
                TodoSettingsPanel.Visibility = Visibility.Collapsed;
            }
            DisplayContentSettingsCard.Visibility = kind is DesktopComponentKind.TimeDate or
                DesktopComponentKind.Greeting
                ? Visibility.Visible
                : Visibility.Collapsed;
            var isTimeDate = kind == DesktopComponentKind.TimeDate;
            ShowTimeOfDayGreetingRow.Visibility = kind == DesktopComponentKind.Greeting ? Visibility.Visible : Visibility.Collapsed;
            ShowClockSecondsRow.Visibility = isTimeDate ? Visibility.Visible : Visibility.Collapsed;
            ShowClockDateRow.Visibility = isTimeDate ? Visibility.Visible : Visibility.Collapsed;
            ShowClockLunarDateRow.Visibility = isTimeDate ? Visibility.Visible : Visibility.Collapsed;
            ClockLayoutRow.Visibility = isTimeDate ? Visibility.Visible : Visibility.Collapsed;
            ClockAlignmentRow.Visibility = isTimeDate ? Visibility.Visible : Visibility.Collapsed;
            ClockDividerRow.Visibility = isTimeDate ? Visibility.Visible : Visibility.Collapsed;
            LoadCardTileSettings(kind);
            _loadingDisplaySettings = true;
            ShowClockSecondsCheckBox.IsChecked = _informationState.ShowSeconds;
            ShowClockDateCheckBox.IsChecked = _informationState.ShowDate;
            ShowClockLunarDateCheckBox.IsChecked = _informationState.ShowLunarDate;
            ShowClockLunarDateCheckBox.IsEnabled = _informationState.ShowDate;
            SelectByTag(ClockLayoutSelector, ClockLayoutRules.CoercePreset(_informationState.ClockLayout).ToString());
            SelectByTag(ClockAlignmentSelector, _informationState.ClockAlignment.ToString());
            _loadingDisplaySettings = false;
            _loadingDivider = true;
            var clock = ActiveDesktopExperience.GetComponent(DesktopComponentKind.TimeDate);
            ClockDividerCheckBox.IsChecked = clock.ShowDivider;
            ClockDividerThicknessSlider.Value = clock.DividerThickness;
            ClockDividerThicknessText.Text = $"{clock.DividerThickness:0.#} px";
            _loadingDivider = false;
            WeatherContentSettingsCard.Visibility = kind == DesktopComponentKind.Weather
                ? Visibility.Visible
                : Visibility.Collapsed;
            QuickPlacesSettingsCard.Visibility = kind == DesktopComponentKind.QuickLaunch
                ? Visibility.Visible
                : Visibility.Collapsed;
            // Quick launch shows only icon glyphs, and only the weather and performance
            // cards lay out by density, so the other components hide options that do nothing.
            var isSpectrum = kind == DesktopComponentKind.AudioVisualizer;
            SpectrumSettingsCard.Visibility = isSpectrum ? Visibility.Visible : Visibility.Collapsed;
            var materialVisibility = isSpectrum ? Visibility.Collapsed : Visibility.Visible;
            ComponentMaterialRow.Visibility = materialVisibility;
            // The resident card's name size lives with its icon settings on the overview card page.
            ComponentFontScaleRow.Visibility = kind == DesktopComponentKind.ResidentLauncher
                ? Visibility.Collapsed
                : materialVisibility;
            ComponentPaletteRow.Visibility = materialVisibility;
            ComponentBackgroundColorRow.Visibility = materialVisibility;
            ComponentOpacityRow.Visibility = materialVisibility;
            ComponentCornerRadiusRow.Visibility = materialVisibility;
            ComponentTextColorRow.Header = isSpectrum ? "频谱颜色" : "文字颜色";
            AutomationProperties.SetName(SelectedComponentTextColorEditor, ComponentTextColorRow.Header);
            SelectedComponentFontRow.Visibility = isSpectrum || kind is DesktopComponentKind.QuickLaunch
                    or DesktopComponentKind.ResidentLauncher
                ? Visibility.Collapsed
                : Visibility.Visible;
            SelectedComponentDensityRow.Visibility = kind is DesktopComponentKind.Weather or
                DesktopComponentKind.Performance
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (kind == DesktopComponentKind.QuickLaunch)
            {
                ReloadQuickPlaces();
            }
            UpdateMoveScreenControls(entry);
            UpdateBreadcrumbBar();
            ComponentsPage.ScrollToTop();
            return;
        }

        if (entry.Window is null)
        {
            return;
        }

        var panel = new WidgetAppearancePanel { SharedStyle = _maintenance.Style };
        panel.Attach(entry.Window);
        panel.AppearanceEdited += () =>
        {
            if (ReferenceEquals(_selectedComponentEntry?.Window, entry.Window))
            {
                UpdateSelectedWidgetOwnLookSummary(entry.Window);
                RefreshAppearanceOverrides();
            }
        };
        var fileBox = entry.Window as FileBoxWindow;
        LoadFileBoxViewMode(fileBox);
        LoadFileBoxCollect(fileBox);
        LoadTodoSettings(entry.Window as TodoWidgetWindow);
        SelectedWidgetAppearanceHost.Content = panel;
        UpdateSelectedWidgetHeaderBarState(entry);
        ResetComponentMoreFolds();
        UpdateSelectedWidgetOwnLookSummary(entry.Window);
        SyncWidgetTabsForSelection(fileBox);
        BuiltInComponentHeaderBar.Visibility = Visibility.Collapsed;
        BuiltInComponentEditorPanel.Visibility = Visibility.Collapsed;
        SelectedWidgetHeaderBar.Visibility = Visibility.Visible;
        SelectedWidgetEditorPanel.Visibility = Visibility.Visible;
        DisplayContentSettingsCard.Visibility = Visibility.Collapsed;
        WeatherContentSettingsCard.Visibility = Visibility.Collapsed;
        QuickPlacesSettingsCard.Visibility = Visibility.Collapsed;
        HideFocusSettingsSection();
        UpdateMoveScreenControls(entry);
        UpdateBreadcrumbBar();
        ComponentsPage.ScrollToTop();
    }

    private bool IsSecondaryTodoWindow(
        WidgetWindowBase? window,
        [NotNullWhen(true)] out TodoWidgetWindow? todoWindow)
    {
        var primaryId = GetActivePrimaryTodoId()
            ?? GetActiveScreenWindows().OfType<TodoWidgetWindow>().FirstOrDefault()?.State.Id;
        if (window is TodoWidgetWindow candidate
            && primaryId is { } id
            && id != candidate.State.Id)
        {
            todoWindow = candidate;
            return true;
        }

        todoWindow = null;
        return false;
    }

    private void LoadSelectedComponentEditor(
        DesktopComponentKind kind,
        WidgetWindowBase? targetWindow)
    {
        _loadingComponentEditor = true;
        try
        {
            var component = ActiveDesktopExperience.GetComponent(kind);
            TodoWidgetWindow? secondaryTodo = null;
            var isSecondaryTodo = kind == DesktopComponentKind.Todo
                && IsSecondaryTodoWindow(targetWindow, out secondaryTodo);
            var appearance = isSecondaryTodo ? secondaryTodo!.State.Appearance : component.Appearance;
            var fontScale = isSecondaryTodo ? secondaryTodo!.State.FontScale : component.FontScale;
            var fontFamily = isSecondaryTodo ? secondaryTodo!.State.FontFamily : component.FontFamily;
            var cornerRadius = isSecondaryTodo ? secondaryTodo!.State.CornerRadius : component.CornerRadius;
            var placement = isSecondaryTodo ? secondaryTodo!.State.Placement : component.Placement;

            SelectedComponentVisibleCheckBox.IsChecked = IsComponentShown(kind);
            SelectedComponentLockedCheckBox.IsChecked =
                targetWindow?.IsWidgetLocked ?? component.IsLocked;
            SelectedComponentFontScaleSlider.Value = fontScale;
            SpectrumBarWidthSlider.Value = component.SpectrumBarWidth;
            SpectrumBarWidthValueText.Text = $"{component.SpectrumBarWidth * 100:0}%";
            SpectrumStyleSelector.SelectedIndex = (int)component.SpectrumStyle;
            SpectrumBaselineCheckBox.IsChecked = component.ShowSpectrumBaseline;
            SpectrumRainbowCheckBox.IsChecked = component.SpectrumRainbow;
            SpectrumFollowsDockCheckBox.IsChecked = component.SpectrumFollowsDock;
            SpectrumBaselineThicknessSlider.Value = component.SpectrumBaselineThickness;
            SpectrumBaselineThicknessText.Text = $"{component.SpectrumBaselineThickness:0.##} px";
            SpectrumOpacitySlider.Value = component.SpectrumOpacity;
            SpectrumOpacityText.Text = $"{component.SpectrumOpacity * 100:0}%";
            UpdateSpectrumStyleEditor();
            WeatherTopLineCheckBox.IsChecked = component.ShowWeatherTopLine;
            LoadPeripheralBatteryComponentEditor(kind, component);
            LoadFocusSettingsSection(kind);
            SelectedComponentCenteredCheckBox.IsChecked = component.KeepHorizontallyCentered;
            SelectedComponentFontPicker.SelectedItem = fontFamily is { } font
                ? InstalledFontCatalog.Resolve(font)
                : DefaultFontLabel;
            SelectedComponentTextColorEditor.Text = appearance.TextColor;
            SelectedComponentBackgroundColorEditor.Text =
                appearance.BackgroundColor;
            SelectedComponentOpacitySlider.Value = appearance.BackgroundOpacity;
            // 标题栏设置只在有标题栏的组件（待办卡片）上显示；裸文字信息卡没有
            // 这一层，隐藏不等于不可调。
            SelectedComponentHeaderRows.Visibility = kind == DesktopComponentKind.Todo
                ? Visibility.Visible
                : Visibility.Collapsed;
            SelectedComponentHeaderColorEditor.Text = appearance.HeaderColor;
            SelectedComponentHeaderOpacitySlider.Value = appearance.HeaderOpacity;
            SelectedComponentCornerRadiusSlider.Value = cornerRadius;
            SelectedComponentWidthEditor.Text = $"{placement.Width:0.#}";
            SelectedComponentHeightEditor.Text = $"{placement.Height:0.#}";
            SelectedComponentDensitySelector.SelectedIndex = component.Density switch
            {
                DesktopInformationDensity.Comfortable => 0,
                DesktopInformationDensity.Compact => 2,
                _ => 1
            };
            // The segment shows which material this card wears; custom colours read as
            // the nearer of light and dark glass.
            var inferredLook = InferLook(appearance);
            ComponentLookLightRadio.IsChecked = inferredLook == GlassMode.Light;
            ComponentLookDarkRadio.IsChecked = inferredLook == GlassMode.Dark;
            ComponentLookClearRadio.IsChecked = inferredLook == GlassMode.Clear;
            RefreshComponentColorChips();
            UpdateComponentStyleValueText();
            SelectedComponentHeadingText.Text =
                _selectedComponentEntry?.Name ?? DesktopExperienceRules.GetComponentName(kind);
        }
        finally
        {
            _loadingComponentEditor = false;
        }
    }

    private void ScheduleComponentApply()
    {
        if (_loadingComponentEditor || _selectedComponentEntry?.Kind is null)
        {
            return;
        }
        _componentApplyTimer.Stop();
        _componentApplyTimer.Start();
    }

    /// <summary>Applies any change still waiting for its typing pause.</summary>
    public void CommitPendingChanges()
    {
        CommitPendingTitleEdits();
        if (_componentApplyTimer.IsEnabled)
        {
            _componentApplyTimer.Stop();
            ApplySelectedComponent(refreshList: false);
        }
        if (_displaySettingsTimer.IsEnabled)
        {
            _displaySettingsTimer.Stop();
            ApplyDisplaySettings();
        }
    }

    private void ComponentEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        // The swatches follow the boxes so a typed colour shows before it applies.
        RefreshComponentColorChips();
        ScheduleComponentApply();
    }

    private const string DefaultFontLabel = "默认（界面字体）";

    private void ComponentFont_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingComponentEditor && _selectedComponentEntry?.Kind is not null)
        {
            _componentApplyTimer.Stop();
            ApplySelectedComponent(refreshList: false);
        }
    }

    // One card takes light glass, dark glass or no backing without changing the others.
    // The segmented radios also show the current material while the editor loads.
    private void ComponentLook_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingComponentEditor
            || sender is not FrameworkElement { Tag: string tag }
            || !Enum.TryParse<GlassMode>(tag, out var mode))
        {
            return;
        }

        var look = CardLook(mode, _maintenance.Style, SelectedComponentOpacitySlider.Value);
        SelectedComponentBackgroundColorEditor.Text = look.BackgroundColor;
        SelectedComponentTextColorEditor.Text = look.TextColor;
        SelectedComponentOpacitySlider.Value = look.BackgroundOpacity;
        SelectedComponentHeaderColorEditor.Text = look.HeaderColor;
        SelectedComponentHeaderOpacitySlider.Value = look.HeaderOpacity;
        _componentApplyTimer.Stop();
        ApplySelectedComponent(refreshList: false);
    }

    /// <summary>
    /// The colours of one card in a material, keeping the card's opacity when it has a
    /// visible body and falling back to the shared glass density when it had none.
    /// </summary>
    internal static GlassAppearance CardLook(GlassMode mode, DesktopStyleState shared, double currentOpacity)
    {
        var density = mode == GlassMode.Clear || currentOpacity >= 0.05d ? currentOpacity : shared.GlassDensity;
        return DesktopStyleRules.Appearance(new DesktopStyleState
        {
            Glass = mode,
            Palette = shared.Palette,
            GlassDensity = density,
            TextInk = TextInk.Auto
        });
    }

    /// <summary>
    /// Which material a card currently wears, for the segment control's checked state;
    /// a custom colour reads as whichever of light or dark glass it is closest to.
    /// </summary>
    internal static GlassMode InferLook(WidgetAppearanceState look)
    {
        if (string.IsNullOrWhiteSpace(look.BackgroundColor) || look.BackgroundOpacity < 0.05d)
        {
            return GlassMode.Clear;
        }

        try
        {
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter
                .ConvertFromString(look.BackgroundColor)!;
            var luminance = (0.2126d * color.R + 0.7152d * color.G + 0.0722d * color.B) / 255d;
            return luminance > 0.5d ? GlassMode.Light : GlassMode.Dark;
        }
        catch (FormatException)
        {
            return GlassMode.Light;
        }
    }

    // A colour dialog for one card's own colour field; cancel keeps the typed value.
    private void ComponentColorPicker_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string target })
        {
            return;
        }

        var editor = target switch
        {
            "Background" => SelectedComponentBackgroundColorEditor,
            "Header" => SelectedComponentHeaderColorEditor,
            _ => SelectedComponentTextColorEditor
        };
        var current = System.Windows.Media.Colors.White;
        try
        {
            if (!string.IsNullOrWhiteSpace(editor.Text))
            {
                current = (System.Windows.Media.Color)System.Windows.Media.ColorConverter
                    .ConvertFromString(editor.Text)!;
            }
        }
        catch (FormatException)
        {
        }

        if (!NativeColorDialog.TryPickColor(this, current, out var chosen))
        {
            return;
        }

        editor.Text = chosen;
    }

    private void RefreshComponentColorChips()
    {
        if (SelectedComponentTextColorChip is null)
        {
            return;
        }

        SetColorChip(SelectedComponentTextColorChip, SelectedComponentTextColorEditor.Text);
        SetColorChip(SelectedComponentBackgroundChip, SelectedComponentBackgroundColorEditor.Text);
        SetColorChip(SelectedComponentHeaderChip, SelectedComponentHeaderColorEditor.Text);
    }

    private static void SetColorChip(Border chip, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            chip.Background = null;
            return;
        }

        try
        {
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(value)!;
            var brush = new System.Windows.Media.SolidColorBrush(color);
            brush.Freeze();
            chip.Background = brush;
        }
        catch (FormatException)
        {
            // Keep the last valid swatch while a colour is still being typed.
        }
    }

    private void ComponentDensity_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingComponentEditor && _selectedComponentEntry?.Kind is not null)
        {
            _componentApplyTimer.Stop();
            ApplySelectedComponent(refreshList: false);
        }
    }

    // Showing or locking a card changes its label in the list, so the list is refreshed.
    private void ComponentToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingComponentEditor && _selectedComponentEntry?.Kind is not null)
        {
            if (sender == SelectedComponentVisibleCheckBox
                && !IsSecondaryTodoWindow(_selectedComponentEntry.Window, out _))
            {
                DesktopModeRules.SetCardVisibility(ActiveDesktopExperience.GetComponent(_selectedComponentEntry.Kind.Value),
                    SelectedComponentVisibleCheckBox.IsChecked == true);
            }
            _componentApplyTimer.Stop();
            ApplySelectedComponent(refreshList: true);
        }
    }

    private void DisplaySettings_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _loadingDisplaySettings)
        {
            return;
        }
        _displaySettingsTimer.Stop();
        if (sender is CheckBox)
        {
            ApplyDisplaySettings();
        }
        else
        {
            _displaySettingsTimer.Start();
        }
    }

    private void ClockSettings_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _loadingDisplaySettings)
        {
            return;
        }
        _displaySettingsTimer.Stop();
        ApplyDisplaySettings();
    }

    private void LoadCardTileSettings(DesktopComponentKind kind)
    {
        var tiles = CardTileRules.SupportsTiles(kind);
        CardTileSettingsCard.Visibility = tiles ? Visibility.Visible : Visibility.Collapsed;
        _cardTileKind = tiles ? kind : null;
        if (!tiles)
        {
            return;
        }
        _loadingCardTile = true;
        try
        {
            var experience = ActiveDesktopExperience;
            var component = experience.GetComponent(kind);
            CardTileSizeSelector.Items.Clear();
            CardTileSizeSelector.Items.Add(new ComboBoxItem { Content = "自由尺寸", Tag = null });
            foreach (var option in Enum.GetValues<CardTile>().Where(option => CardTileRules.SupportsTile(kind, option)))
            {
                CardTileSizeSelector.Items.Add(new ComboBoxItem { Content = CardTileRules.DisplayName(option), Tag = option });
            }
            CardTileSizeSelector.SelectedItem = CardTileSizeSelector.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => Equals(item.Tag, component.Tile));
            CardTileStyleSelector.Items.Clear();
            CardTileStyleRow.Visibility = component.Tile is null ? Visibility.Collapsed : Visibility.Visible;
            if (component.Tile is { } tile)
            {
                for (var index = 0; index < CardTileRules.StyleCount(kind, tile); index++)
                {
                    CardTileStyleSelector.Items.Add(new ComboBoxItem { Content = CardTileRules.StyleName(kind, tile, index), Tag = index });
                }
                CardTileStyleSelector.SelectedIndex = CardTileRules.CoerceStyle(kind, tile, component.TileStyle);
            }
            CardScaleSlider.Value = experience.CardScale;
            CardScaleText.Text = $"{experience.CardScale * 100:0}%";
        }
        finally
        {
            _loadingCardTile = false;
        }
    }

    private void CardTileSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingCardTile || _cardTileKind is not { } kind || CardTileSizeSelector.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        var experience = ActiveDesktopExperience;
        CardTileRules.SetTile(experience.GetComponent(kind), item.Tag as CardTile?, _informationState.ClockLayout);
        ApplyCardTileChange(experience, kind);
    }

    private void CardTileStyle_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingCardTile || _cardTileKind is not { } kind || CardTileStyleSelector.SelectedItem is not ComboBoxItem { Tag: int style })
        {
            return;
        }
        var experience = ActiveDesktopExperience;
        if (CardTileRules.SetStyle(experience.GetComponent(kind), style) is { } clockLayout)
        {
            _informationState.ClockLayout = clockLayout;
            _loadingDisplaySettings = true;
            SelectByTag(ClockLayoutSelector, clockLayout.ToString());
            _loadingDisplaySettings = false;
        }
        ApplyCardTileChange(experience, kind);
        if (kind == DesktopComponentKind.TimeDate)
        {
            ApplyDisplaySettings();
        }
    }

    private void CardScale_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingCardTile || CardScaleText is null || _cardTileKind is not { } kind)
        {
            return;
        }
        var experience = ActiveDesktopExperience;
        experience.CardScale = CardScaleSlider.Value;
        CardScaleText.Text = $"{experience.CardScale * 100:0}%";
        ApplyCardTileChange(experience, kind);
    }

    private void ApplyCardTileChange(DesktopExperienceState experience, DesktopComponentKind kind)
    {
        ApplyActiveDesktopExperience(experience);
        foreach (var information in _widgetProvider().OfType<InformationWidgetWindow>())
        {
            information.ApplyDesktopExperience(GetExperienceForInformationWindow(information));
        }
        LoadCardTileSettings(kind);
        DisplaySettingsStatusText.Text = "已保存";
    }

    private void ClockDivider_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDivider || ClockDividerThicknessText is null)
        {
            return;
        }
        var activeExperience = ActiveDesktopExperience;
        var clock = activeExperience.GetComponent(DesktopComponentKind.TimeDate);
        clock.ShowDivider = ClockDividerCheckBox.IsChecked == true;
        clock.DividerThickness = ClockDividerThicknessSlider.Value;
        ClockDividerThicknessText.Text = $"{clock.DividerThickness:0.#} px";
        ApplyActiveDesktopExperience(activeExperience);
        DisplaySettingsStatusText.Text = "已保存";
    }

    private void ApplyDisplaySettings()
    {
        var greetingName = GreetingNameEditor.Text.Trim();
        var use24HourClock = Use24HourClockCheckBox.IsChecked == true;
        _informationState.GreetingName = greetingName;
        _informationState.ShowTimeOfDayGreeting = ShowTimeOfDayGreetingCheckBox.IsChecked == true;
        _informationState.Use24HourClock = use24HourClock;
        _informationState.ShowSeconds = ShowClockSecondsCheckBox.IsChecked == true;
        _informationState.ShowDate = ShowClockDateCheckBox.IsChecked == true;
        _informationState.ShowLunarDate = ShowClockLunarDateCheckBox.IsChecked == true;
        ShowClockLunarDateCheckBox.IsEnabled = _informationState.ShowDate;
        if (ClockLayoutSelector.SelectedItem is ComboBoxItem { Tag: string layoutTag }
            && Enum.TryParse<ClockLayoutPreset>(layoutTag, out var clockLayout))
        {
            _informationState.ClockLayout = ClockLayoutRules.CoercePreset(clockLayout);
        }
        if (ClockAlignmentSelector.SelectedItem is ComboBoxItem { Tag: string alignmentTag }
            && Enum.TryParse<ClockHorizontalAlignment>(alignmentTag, out var alignment))
        {
            _informationState.ClockAlignment = alignment;
        }

        _applyDisplaySettings(greetingName, use24HourClock);
        foreach (var information in _widgetProvider().OfType<InformationWidgetWindow>())
        {
            information.ApplyDesktopExperience(GetExperienceForInformationWindow(information));
            information.RefreshConfiguredValues(false);
        }
        DisplaySettingsStatusText.Text = "已保存";
    }

    private void ComponentStyleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loadingComponentEditor &&
            SelectedComponentFontScaleSlider is not null &&
            SelectedComponentFontScaleValueText is not null &&
            SelectedComponentOpacitySlider is not null &&
            SelectedComponentOpacityValueText is not null &&
            SelectedComponentHeaderOpacitySlider is not null &&
            SelectedComponentHeaderOpacityValueText is not null &&
            SelectedComponentCornerRadiusSlider is not null &&
            SelectedComponentCornerRadiusValueText is not null)
        {
            UpdateComponentStyleValueText();
            ScheduleComponentApply();
        }
    }

    private void UpdateComponentStyleValueText()
    {
        SelectedComponentFontScaleValueText.Text =
            $"{SelectedComponentFontScaleSlider.Value * 100:0}%";
        SelectedComponentOpacityValueText.Text =
            $"{SelectedComponentOpacitySlider.Value * 100:0}%";
        SelectedComponentHeaderOpacityValueText.Text =
            $"{SelectedComponentHeaderOpacitySlider.Value * 100:0}%";
        SelectedComponentCornerRadiusValueText.Text =
            $"{SelectedComponentCornerRadiusSlider.Value:0}px";
    }

    private void QuickTextColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string color })
        {
            SelectedComponentTextColorEditor.Text = color;
        }
    }

    private void QuickBackgroundColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string color })
        {
            SelectedComponentBackgroundColorEditor.Text = color;
        }
    }

    private void QuickHeaderColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string color })
        {
            SelectedComponentHeaderColorEditor.Text = color;
        }
    }

    private (string Layout, PixelRect Bounds)? CommitEditedSize(WindowPlacement placement, WidgetWindowBase? window)
    {
        if (WindowScreenRecovery.ProfileFor(WindowScreenRecovery.CurrentLayout()) is not { } profile) return null;
        var ownerKey = profile.Independent && !profile.Remote
            ? _activeScreenKey ?? _multiScreenOptions.FirstOrDefault(option => option.IsConnected && option.ScreenKey is null)?.MonitorKey
            : null;
        var original = window?.DisplacedFrom(profile.LayoutKey);
        var live = window is { IsVisible: true, WindowState: WindowState.Normal }
            ? MultiScreenHost.TryReadWindowPixelBounds(window) : null;
        return WindowScreenRecovery.CommitEditedSize(placement, profile, ownerKey, live, original);
    }

    private void ApplySelectedComponent(bool refreshList)
    {
        if (_selectedComponentEntry?.Kind is not { } kind)
        {
            return;
        }

        var activeExperience = ActiveDesktopExperience;
        var component = activeExperience.GetComponent(kind);
        var density = SelectedComponentDensitySelector.SelectedIndex switch
        {
            0 => DesktopInformationDensity.Comfortable,
            2 => DesktopInformationDensity.Compact,
            _ => DesktopInformationDensity.Standard
        };
        var showPeripheralHeader = kind == DesktopComponentKind.PeripheralBattery
            ? PeripheralBatteryHeaderCheckBox.IsChecked == true
            : component.ShowPeripheralBatteryHeader;
        var (minimumWidth, minimumHeight) = DesktopExperienceRules.GetMinimumComponentSize(
            kind,
            SelectedComponentFontScaleSlider.Value,
            density,
            showPeripheralHeader);
        var fontFamily = SelectedComponentFontPicker.SelectedItem is string font && font != DefaultFontLabel
            ? font
            : null;

        var editedWindow = _selectedComponentEntry.Window;
        (string Layout, PixelRect Bounds)? displacedSize = null;
        if (kind == DesktopComponentKind.Todo
            && IsSecondaryTodoWindow(editedWindow, out var secondaryTodo))
        {
            var visibilityChanged = component.IsVisible != (SelectedComponentVisibleCheckBox.IsChecked == true);
            component.IsVisible = SelectedComponentVisibleCheckBox.IsChecked == true;
            var todoState = secondaryTodo.State;
            todoState.FontScale = SelectedComponentFontScaleSlider.Value;
            todoState.FontFamily = fontFamily;
            todoState.Appearance.TextColor = WidgetAppearanceRules.CoerceTextColor(
                SelectedComponentTextColorEditor.Text);
            todoState.Appearance.BackgroundColor = WidgetAppearanceRules.CoerceBackgroundColor(
                SelectedComponentBackgroundColorEditor.Text);
            todoState.Appearance.BackgroundOpacity =
                WidgetAppearanceRules.CoerceBackgroundOpacity(
                    SelectedComponentOpacitySlider.Value);
            todoState.Appearance.HeaderColor = WidgetAppearanceRules.CoerceHeaderColor(
                SelectedComponentHeaderColorEditor.Text);
            todoState.Appearance.HeaderOpacity =
                WidgetAppearanceRules.CoerceHeaderOpacity(
                    SelectedComponentHeaderOpacitySlider.Value);
            todoState.CornerRadius = SelectedComponentCornerRadiusSlider.Value;
            var oldSize = (todoState.Placement.Width, todoState.Placement.Height);
            todoState.Placement.Width = ParseSize(
                SelectedComponentWidthEditor.Text,
                todoState.Placement.Width,
                minimumWidth,
                1600d);
            todoState.Placement.Height = ParseSize(
                SelectedComponentHeightEditor.Text,
                todoState.Placement.Height,
                minimumHeight,
                1200d);

            if (oldSize != (todoState.Placement.Width, todoState.Placement.Height))
                displacedSize = CommitEditedSize(todoState.Placement, secondaryTodo);
            secondaryTodo.SetWidgetBackgroundColor(todoState.Appearance.BackgroundColor);
            secondaryTodo.SetWidgetBackgroundOpacity(todoState.Appearance.BackgroundOpacity);
            secondaryTodo.SetWidgetHeaderColor(todoState.Appearance.HeaderColor);
            secondaryTodo.SetWidgetHeaderOpacity(todoState.Appearance.HeaderOpacity);
            secondaryTodo.SetWidgetTextColor(todoState.Appearance.TextColor);
            secondaryTodo.SetContentFontScale(todoState.FontScale);
            secondaryTodo.SetContentFontFamily(todoState.FontFamily);
            secondaryTodo.WidgetCornerRadius = todoState.CornerRadius;
            secondaryTodo.ApplyPlacement(todoState.Placement, SelectedComponentLockedCheckBox.IsChecked == true);
            if (visibilityChanged)
            {
                ApplyActiveDesktopExperience(activeExperience);
            }
            _applyWidgetLock(secondaryTodo, SelectedComponentLockedCheckBox.IsChecked == true);
        }
        else
        {
            component.FontScale = SelectedComponentFontScaleSlider.Value;
            if (kind == DesktopComponentKind.AudioVisualizer)
            {
                component.SpectrumBarWidth = SpectrumBarWidthSlider.Value;
                component.SpectrumStyle = (AudioSpectrumStyle)SpectrumStyleSelector.SelectedIndex;
                component.ShowSpectrumBaseline = SpectrumBaselineCheckBox.IsChecked == true;
                component.SpectrumRainbow = SpectrumRainbowCheckBox.IsChecked == true;
                component.SpectrumFollowsDock = SpectrumFollowsDockCheckBox.IsChecked == true;
                component.SpectrumBaselineThickness = SpectrumBaselineThicknessSlider.Value;
                component.SpectrumOpacity = SpectrumOpacitySlider.Value;
            }
            if (kind == DesktopComponentKind.Weather)
            {
                component.ShowWeatherTopLine = WeatherTopLineCheckBox.IsChecked == true;
            }
            ApplyPeripheralBatteryComponentSettings(kind, component);
            if (CanKeepCentered(kind))
            {
                component.KeepHorizontallyCentered = SelectedComponentCenteredCheckBox.IsChecked == true;
            }
            component.FontFamily = fontFamily;
            component.Appearance.TextColor = WidgetAppearanceRules.CoerceTextColor(
                SelectedComponentTextColorEditor.Text);
            component.Appearance.BackgroundColor = WidgetAppearanceRules.CoerceBackgroundColor(
                SelectedComponentBackgroundColorEditor.Text);
            component.Appearance.BackgroundOpacity =
                WidgetAppearanceRules.CoerceBackgroundOpacity(
                    SelectedComponentOpacitySlider.Value);
            component.Appearance.HeaderColor = WidgetAppearanceRules.CoerceHeaderColor(
                SelectedComponentHeaderColorEditor.Text);
            component.Appearance.HeaderOpacity =
                WidgetAppearanceRules.CoerceHeaderOpacity(
                    SelectedComponentHeaderOpacitySlider.Value);
            component.CornerRadius = SelectedComponentCornerRadiusSlider.Value;
            var previousWidth = component.Placement.Width;
            var previousHeight = component.Placement.Height;
            component.Placement.Width = ParseSize(
                SelectedComponentWidthEditor.Text,
                component.Placement.Width,
                minimumWidth,
                1600d);
            if (ShouldApplyEditedHeight(SelectedComponentHeightEditor.Text, component.Placement.Height))
            {
                component.Placement.Height = ParseSize(
                    SelectedComponentHeightEditor.Text,
                    component.Placement.Height,
                    minimumHeight,
                    1200d);
            }
            var sizeEdited = Math.Abs(component.Placement.Width - previousWidth) > 0.5d
                || Math.Abs(component.Placement.Height - previousHeight) > 0.5d;
            if (sizeEdited)
            {
                if (component.Placement.MonitorLocal is { } editedLocal)
                {
                    editedLocal.WidthDip = component.Placement.Width;
                    editedLocal.HeightDip = component.Placement.Height;
                }
                displacedSize = CommitEditedSize(component.Placement, editedWindow);
            }
            component.Density = density;
            if (_selectedComponentEntry.Window is { } targetWindow)
            {
                component.IsLocked = SelectedComponentLockedCheckBox.IsChecked == true;
                // 先应用组件状态、再应用锁定：ApplyWidgetLock 会触发窗口状态回写，
                // 把窗口当前尺寸写回组件 Placement。放在后面时窗口已拿到上面写入的
                // 新尺寸，回写与设置一致；若本次把卡片设为隐藏导致窗口已关闭，则跳过
                // 窗口回调避免把已退休的副屏窗口误判为主屏。
                ApplyActiveDesktopExperience(activeExperience);
                if (component.IsVisible && !targetWindow.IsClosingOrClosed)
                {
                    _applyWidgetLock(
                        targetWindow,
                        SelectedComponentLockedCheckBox.IsChecked == true);
                }
            }
            else
            {
                component.IsLocked = SelectedComponentLockedCheckBox.IsChecked == true;
                ApplyActiveDesktopExperience(activeExperience);
            }
        }
        // Applying the component can move the HWND and clear its temporary displacement.
        // Recheck the reserved edge with the new size at the same original corner.
        if (displacedSize is { } resized && editedWindow is { IsVisible: true, IsClosingOrClosed: false }
            && resized.Layout == WindowScreenRecovery.CurrentLayout())
        {
            editedWindow.ApplyReservedEdges(WindowScreenRecovery.ReservedEdgeTarget, resized.Layout, resized.Bounds);
        }
        ComponentSettingsStatusText.Text = $"已保存“{_selectedComponentEntry.Name}”设置";
        UpdateOwnLookSummary(kind);
        RefreshAppearanceOverrides();
        if (refreshList)
        {
            RefreshComponentList(_selectedComponentEntry.Window, kind);
        }
    }

    /// <summary>
    /// Says in the fold header whether the card follows the shared look, and offers the
    /// way back when it does not. Returns whether the card has its own colours.
    /// </summary>
    private bool UpdateOwnLookSummary(DesktopComponentKind kind)
    {
        var own = kind == DesktopComponentKind.Todo
            && IsSecondaryTodoWindow(_selectedComponentEntry?.Window, out var secondaryTodo)
            ? !DesktopStyleRules.FollowsSharedCardLook(secondaryTodo.State.Appearance, _maintenance.Style)
            : HasOwnLook(kind);
        ComponentOwnLookSummaryText.Text = own
            ? "已独立设置颜色，不跟随全局外观"
            : "跟随全局外观，展开后可为这张卡片独立设置";
        ComponentFollowSharedLookRow.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        ComponentQuickFollowGlobalButton.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        ComponentUnifiedLookGuideRow.Description = FormatUnifiedLookGuideDescription(
            own,
            "时间、问候、天气等桌面卡片");
        return own;
    }

    private bool UpdateSelectedWidgetOwnLookSummary(WidgetWindowBase window)
    {
        var own = !DesktopStyleRules.FollowsSharedCardLook(window.WidgetAppearance, _maintenance.Style);
        SelectedWidgetOwnLookSummaryText.Text = own
            ? "已独立设置颜色，不跟随全局外观"
            : "跟随全局外观，展开后可为这张卡片独立设置";
        SelectedWidgetFollowSharedLookRow.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        SelectedWidgetQuickFollowGlobalButton.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        SelectedWidgetUnifiedLookGuideRow.Description = FormatUnifiedLookGuideDescription(
            own,
            "所有卡片");
        return own;
    }

    private string FormatUnifiedLookGuideDescription(bool own, string scopeNoun)
    {
        var summary = DesktopStyleRules.DescribeSharedLookSummary(_maintenance.Style);
        return own
            ? $"已单独设置颜色，不随全局变化（当前全局：{summary}）。可点右侧恢复跟随，或前往调整全局统一配色"
            : $"当前跟随全局（{summary}）。{scopeNoun}可在“外观样式”页统一改色；单独定制此卡片请展开下方“独立外观”";
    }

    private bool HasOwnLook(DesktopComponentKind kind) =>
        HasOwnLook(ActiveDesktopExperience, kind);

    private bool HasOwnLook(DesktopExperienceState experience, DesktopComponentKind kind) =>
        !DesktopStyleRules.FollowsSharedLook(
            experience.GetComponent(kind),
            _maintenance.Style,
            QuickPlacesWindow.ClearBarOpacity);

    // Gives one card the colours of the shared material again, as applying the global
    // material would.
    private void FollowSharedLook(DesktopComponentKind kind)
    {
        var activeExperience = ActiveDesktopExperience;
        var component = activeExperience.GetComponent(kind);
        var look = DesktopStyleRules.ComponentLook(kind, _maintenance.Style, QuickPlacesWindow.ClearBarOpacity);
        component.Appearance.BackgroundColor = look.BackgroundColor;
        component.Appearance.BackgroundOpacity = look.BackgroundOpacity;
        component.Appearance.TextColor = look.TextColor;
        if (kind == DesktopComponentKind.Todo)
        {
            var glass = DesktopStyleRules.Appearance(_maintenance.Style);
            component.Appearance.HeaderColor = glass.HeaderColor;
            component.Appearance.HeaderOpacity = glass.HeaderOpacity;
        }
        ApplyActiveDesktopExperience(activeExperience);
        if (_selectedComponentEntry?.Kind == kind)
        {
            _componentApplyTimer.Stop();
            LoadSelectedComponentEditor(kind, _selectedComponentEntry.Window);
            UpdateOwnLookSummary(kind);
        }
        ComponentSettingsStatusText.Text = $"“{DesktopExperienceRules.GetComponentName(kind)}”已恢复跟随全局外观";
        RefreshAppearanceOverrides();
    }

    private void ApplySharedCardAppearanceToWindow(WidgetWindowBase window)
    {
        var glass = DesktopStyleRules.Appearance(_maintenance.Style);
        window.SetWidgetBackgroundColor(glass.BackgroundColor);
        window.SetWidgetBackgroundOpacity(glass.BackgroundOpacity);
        window.SetWidgetHeaderColor(glass.HeaderColor);
        window.SetWidgetHeaderOpacity(glass.HeaderOpacity);
        window.SetWidgetTextColor(glass.TextColor);
        if (window is NoteWidgetWindow note)
        {
            note.SetBodyColor(glass.TextColor);
        }
    }

    private void FollowSecondaryTodoSharedLook(TodoWidgetWindow todoWindow)
    {
        ApplySharedCardAppearanceToWindow(todoWindow);
        if (ReferenceEquals(_selectedComponentEntry?.Window, todoWindow))
        {
            _componentApplyTimer.Stop();
            LoadSelectedComponentEditor(DesktopComponentKind.Todo, todoWindow);
            UpdateOwnLookSummary(DesktopComponentKind.Todo);
        }
        ComponentSettingsStatusText.Text = $"“{todoWindow.State.Title}”已恢复跟随全局外观";
        RefreshAppearanceOverrides();
    }

    private void FollowWidgetSharedLook(WidgetWindowBase window)
    {
        ApplySharedCardAppearanceToWindow(window);
        if (ReferenceEquals(_selectedComponentEntry?.Window, window))
        {
            if (SelectedWidgetAppearanceHost.Content is WidgetAppearancePanel panel)
            {
                panel.RefreshValues();
            }
            UpdateSelectedWidgetOwnLookSummary(window);
        }
        ComponentSettingsStatusText.Text = $"“{GetWidgetName(window)}”已恢复跟随全局外观";
        RefreshAppearanceOverrides();
    }

    private void ComponentFollowSharedLook_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Kind == DesktopComponentKind.Todo
            && IsSecondaryTodoWindow(_selectedComponentEntry.Window, out var secondaryTodo))
        {
            FollowSecondaryTodoSharedLook(secondaryTodo);
            return;
        }
        if (_selectedComponentEntry?.Kind is { } kind)
        {
            FollowSharedLook(kind);
        }
    }

    private void SelectedWidgetFollowSharedLook_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Window is { } window && _selectedComponentEntry.Kind is null)
        {
            FollowWidgetSharedLook(window);
        }
    }

    private void GoToUnifiedAppearance_Click(object sender, RoutedEventArgs e)
    {
        SelectNavigationPage("Appearance");
        AppearancePage.ScrollToTop();
    }

    public void ShowWidgetSettings(WidgetWindowBase window)
    {
        SyncActiveScreenForTargetWindow(window);
        SelectNavigationPage(SettingsNavigationRules.ComponentsPageKey);
        RefreshComponentList(window);
        UpdateBreadcrumbBar();
    }

    public void ShowUnclaimedDesktopSettings()
    {
        SelectNavigationPage(SettingsNavigationRules.ComponentsPageKey);
        RefreshComponentList();
        if (DesktopComponentList.ItemsSource is IEnumerable<DesktopComponentSettingsEntry> entries
            && entries.FirstOrDefault(entry => entry.IsUnclaimedDesktop) is { } unclaimed)
        {
            DesktopComponentList.SelectedItem = unclaimed;
            ScrollSelectedComponentIntoView(unclaimed);
        }
        UpdateBreadcrumbBar();
    }

    public void ShowComponentSettings(DesktopComponentKind kind)
    {
        var previousSelection = _selectedComponentEntry;
        SelectNavigationPage(SettingsNavigationRules.ComponentsPageKey);
        RefreshComponentList(null, kind);
        if (kind == DesktopComponentKind.QuickLaunch
            && previousSelection?.Kind == kind
            && ReferenceEquals(_selectedComponentEntry, previousSelection))
        {
            ReloadQuickPlaces();
        }
        UpdateBreadcrumbBar();
    }
}
