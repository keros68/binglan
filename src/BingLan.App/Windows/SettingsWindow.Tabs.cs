using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using BingLan.Core.Models;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using RadioButton = System.Windows.Controls.RadioButton;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private bool _switchingTabs;
    private bool _inlinePreviewDarkWallpaper = true;

    private void SettingsTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_switchingTabs || sender is not RadioButton { Tag: string tabKey })
        {
            return;
        }
        ActivateTab(tabKey);
    }

    /// <summary>
    /// Switches the horizontal segmented tab for the given tab key (e.g. "General:Hotkeys").
    /// Used by user clicks, deep links, and settings search results.
    /// </summary>
    internal void ActivateTab(string? tabKey)
    {
        if (string.IsNullOrWhiteSpace(tabKey))
        {
            return;
        }

        _switchingTabs = true;
        try
        {
            switch (tabKey)
            {
                case SettingsTabRules.AppearanceGlobalTab:
                    SetTabGroup(
                        (AppearanceGlobalTabRadio, AppearanceGlobalTabPanel, true),
                        (AppearanceLayoutTabRadio, AppearanceLayoutTabPanel, false));
                    RefreshInlineAppearancePreview();
                    break;
                case SettingsTabRules.AppearanceLayoutTab:
                    SetTabGroup(
                        (AppearanceGlobalTabRadio, AppearanceGlobalTabPanel, false),
                        (AppearanceLayoutTabRadio, AppearanceLayoutTabPanel, true));
                    UpdatePresetPreview(GetSelectedPreset());
                    break;

                case SettingsTabRules.GeneralCommonTab:
                    SetTabGroup(
                        (GeneralCommonTabRadio, GeneralCommonTabPanel, true),
                        (GeneralHotkeysTabRadio, GeneralHotkeysTabPanel, false),
                        (GeneralBackupTabRadio, GeneralBackupTabPanel, false));
                    break;
                case SettingsTabRules.GeneralHotkeysTab:
                    SetTabGroup(
                        (GeneralCommonTabRadio, GeneralCommonTabPanel, false),
                        (GeneralHotkeysTabRadio, GeneralHotkeysTabPanel, true),
                        (GeneralBackupTabRadio, GeneralBackupTabPanel, false));
                    LoadGlobalHotkeys();
                    break;
                case SettingsTabRules.GeneralBackupTab:
                    SetTabGroup(
                        (GeneralCommonTabRadio, GeneralCommonTabPanel, false),
                        (GeneralHotkeysTabRadio, GeneralHotkeysTabPanel, false),
                        (GeneralBackupTabRadio, GeneralBackupTabPanel, true));
                    RefreshBackupList();
                    break;

                case SettingsTabRules.DockBasicTab:
                    SetTabGroup(
                        (DockBasicTabRadio, DockBasicTabPanel, true),
                        (DockAppsTabRadio, DockAppsTabPanel, false),
                        (DockAdvancedTabRadio, DockAdvancedTabPanel, false));
                    break;
                case SettingsTabRules.DockAppsTab:
                    SetTabGroup(
                        (DockBasicTabRadio, DockBasicTabPanel, false),
                        (DockAppsTabRadio, DockAppsTabPanel, true),
                        (DockAdvancedTabRadio, DockAdvancedTabPanel, false));
                    break;
                case SettingsTabRules.DockAdvancedTab:
                    SetTabGroup(
                        (DockBasicTabRadio, DockBasicTabPanel, false),
                        (DockAppsTabRadio, DockAppsTabPanel, false),
                        (DockAdvancedTabRadio, DockAdvancedTabPanel, true));
                    break;

                case SettingsTabRules.TopBarBasicTab:
                    SetTabGroup(
                        (TopBarBasicTabRadio, TopBarBasicTabPanel, true),
                        (TopBarModulesTabRadio, TopBarModulesTabPanel, false),
                        (TopBarAdvancedTabRadio, TopBarAdvancedTabPanel, false));
                    break;
                case SettingsTabRules.TopBarModulesTab:
                    SetTabGroup(
                        (TopBarBasicTabRadio, TopBarBasicTabPanel, false),
                        (TopBarModulesTabRadio, TopBarModulesTabPanel, true),
                        (TopBarAdvancedTabRadio, TopBarAdvancedTabPanel, false));
                    break;
                case SettingsTabRules.TopBarAdvancedTab:
                    SetTabGroup(
                        (TopBarBasicTabRadio, TopBarBasicTabPanel, false),
                        (TopBarModulesTabRadio, TopBarModulesTabPanel, false),
                        (TopBarAdvancedTabRadio, TopBarAdvancedTabPanel, true));
                    break;

                case SettingsTabRules.TaskbarModeTab:
                    SetTabGroup(
                        (TaskbarModeTabRadio, TaskbarModeTabPanel, true),
                        (TaskbarHideTabRadio, TaskbarHideTabPanel, false));
                    break;
                case SettingsTabRules.TaskbarHideTab:
                    SetTabGroup(
                        (TaskbarModeTabRadio, TaskbarModeTabPanel, false),
                        (TaskbarHideTabRadio, TaskbarHideTabPanel, true));
                    break;

                case SettingsTabRules.LauncherBasicTab:
                    SetTabGroup(
                        (LauncherBasicTabRadio, LauncherBasicTabPanel, true),
                        (LauncherContentTabRadio, LauncherContentTabPanel, false));
                    break;
                case SettingsTabRules.LauncherContentTab:
                    SetTabGroup(
                        (LauncherBasicTabRadio, LauncherBasicTabPanel, false),
                        (LauncherContentTabRadio, LauncherContentTabPanel, true));
                    break;

                case SettingsTabRules.ComponentContentTab:
                    SetTabGroup(
                        (ComponentContentTabRadio, ComponentContentTabPanel, true),
                        (ComponentLookTabRadio, ComponentLookTabPanel, false));
                    break;
                case SettingsTabRules.ComponentLookTab:
                    SetTabGroup(
                        (ComponentContentTabRadio, ComponentContentTabPanel, false),
                        (ComponentLookTabRadio, ComponentLookTabPanel, true));
                    break;

                case SettingsTabRules.WidgetBasicTab:
                    SetTabGroup(
                        (WidgetBasicTabRadio, WidgetBasicTabPanel, true),
                        (WidgetAutoTabRadio, WidgetAutoTabPanel, false),
                        (WidgetLookTabRadio, WidgetLookTabPanel, false));
                    break;
                case SettingsTabRules.WidgetAutoTab:
                    SetTabGroup(
                        (WidgetBasicTabRadio, WidgetBasicTabPanel, false),
                        (WidgetAutoTabRadio, WidgetAutoTabPanel, true),
                        (WidgetLookTabRadio, WidgetLookTabPanel, false));
                    break;
                case SettingsTabRules.WidgetLookTab:
                    SetTabGroup(
                        (WidgetBasicTabRadio, WidgetBasicTabPanel, false),
                        (WidgetAutoTabRadio, WidgetAutoTabPanel, false),
                        (WidgetLookTabRadio, WidgetLookTabPanel, true));
                    break;
            }
        }
        finally
        {
            _switchingTabs = false;
        }
    }

    private static void SetTabGroup(params (RadioButton? Radio, FrameworkElement? Panel, bool Active)[] items)
    {
        foreach (var (radio, panel, active) in items)
        {
            if (radio is not null && radio.IsChecked != active)
            {
                radio.IsChecked = active;
            }
            if (panel is not null)
            {
                panel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private void SyncWidgetTabsForSelection(FileBoxWindow? fileBox)
    {
        if (WidgetBasicTabRadio is null || WidgetAutoTabRadio is null || WidgetLookTabRadio is null)
        {
            return;
        }

        // The unclaimed box keeps its display and behavior options; its organizing and
        // original-file panels are hidden row by row (LoadFileBoxCollect).
        var isFileBox = fileBox is not null;
        WidgetBasicTabRadio.Visibility = isFileBox ? Visibility.Visible : Visibility.Collapsed;
        WidgetAutoTabRadio.Visibility = isFileBox ? Visibility.Visible : Visibility.Collapsed;
        WidgetTabBar.Visibility = isFileBox ? Visibility.Visible : Visibility.Collapsed;
        ActivateTab(isFileBox ? SettingsTabRules.WidgetBasicTab : SettingsTabRules.WidgetLookTab);
    }

    private void SyncBuiltInComponentTabsForSelection(DesktopComponentKind kind)
    {
        var hasContent = kind != DesktopComponentKind.Performance;
        if (ComponentNoExtraContentHint is not null)
        {
            ComponentNoExtraContentHint.Visibility = hasContent ? Visibility.Collapsed : Visibility.Visible;
        }
        ActivateTab(hasContent ? SettingsTabRules.ComponentContentTab : SettingsTabRules.ComponentLookTab);
    }

    private void AppearanceInlineBackdropToggle_Click(object sender, RoutedEventArgs e)
    {
        _inlinePreviewDarkWallpaper = !_inlinePreviewDarkWallpaper;
        RefreshInlineAppearancePreview();
    }

    private void RefreshInlineAppearancePreview()
    {
        if (AppearanceInlinePreviewWallpaper is null || AppearanceInlinePreviewCard is null)
        {
            return;
        }

        if (SystemParameters.HighContrast)
        {
            AppearanceInlinePreviewWallpaper.SetResourceReference(Border.BackgroundProperty, "SettingsMapWallpaperBrush");
            AppearanceInlinePreviewCard.SetResourceReference(Border.BackgroundProperty, "SettingsCardBrush");
            AppearanceInlinePreviewCard.SetResourceReference(Border.BorderBrushProperty, "SettingsCardBorderBrush");
            AppearanceInlinePreviewTime.SetResourceReference(TextBlock.ForegroundProperty, "IceInkBrush");
            AppearanceInlinePreviewSubtitle.SetResourceReference(TextBlock.ForegroundProperty, "IceMutedInkBrush");
            AppearanceInlinePreviewTime.Effect = null;
            AppearanceInlinePreviewSubtitle.Effect = null;
            return;
        }

        AppearanceInlinePreviewWallpaper.Background = _inlinePreviewDarkWallpaper
            ? new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#1E3C5C")!,
                (Color)ColorConverter.ConvertFromString("#0B1628")!,
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 1))
            : new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#DCEAF7")!,
                (Color)ColorConverter.ConvertFromString("#9CC5E6")!,
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 1));

        var style = _maintenance.Style;
        var appearance = DesktopStyleRules.Appearance(style);
        var bgColor = (Color)ColorConverter.ConvertFromString(appearance.BackgroundColor)!;
        var alpha = style.Glass == GlassMode.Clear
            ? (byte)0
            : (byte)Math.Clamp((int)Math.Round(appearance.BackgroundOpacity * 255), 0, 255);
        AppearanceInlinePreviewCard.Background = new SolidColorBrush(Color.FromArgb(alpha, bgColor.R, bgColor.G, bgColor.B));
        AppearanceInlinePreviewCard.BorderBrush = style.Glass == GlassMode.Clear
            ? System.Windows.Media.Brushes.Transparent
            : new SolidColorBrush(Color.FromArgb(64, 255, 255, 255));

        var textColor = (Color)ColorConverter.ConvertFromString(appearance.TextColor)!;
        var textBrush = new SolidColorBrush(textColor);
        var mutedBrush = new SolidColorBrush(Color.FromArgb(200, textColor.R, textColor.G, textColor.B));
        AppearanceInlinePreviewTime.Foreground = textBrush;
        AppearanceInlinePreviewSubtitle.Foreground = mutedBrush;

        Effect? shadow = style.CardShadow switch
        {
            CardShadow.Strong => new DropShadowEffect { BlurRadius = 8, ShadowDepth = 1.5, Opacity = 0.7, Color = Colors.Black },
            CardShadow.Soft => new DropShadowEffect { BlurRadius = 5, ShadowDepth = 1, Opacity = 0.45, Color = Colors.Black },
            _ => style.Glass == GlassMode.Clear
                ? new DropShadowEffect { BlurRadius = 5, ShadowDepth = 1, Opacity = 0.45, Color = Colors.Black }
                : null
        };
        AppearanceInlinePreviewTime.Effect = shadow;
        AppearanceInlinePreviewSubtitle.Effect = shadow;
    }

    private void ReplayOnboarding_Click(object sender, RoutedEventArgs e) =>
        _maintenance.ReplayOnboarding?.Invoke();
}
