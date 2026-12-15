using System.Windows;
using System.Windows.Input;
using BingLan.App.Interop;
using BingLan.Core.Models;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private bool _loadingLauncherLook;
    private bool _loadingLauncherEnabled = true;
    private bool _loadingResidentLauncher;

    private void InitializeLauncherLook()
    {
        LoadLauncherEnabled();
        if (LauncherPage is not null)
        {
            LauncherPage.IsVisibleChanged += (_, _) =>
            {
                if (!_isClosed && LauncherPage.IsVisible)
                {
                    RefreshLauncherHiddenAppsUi();
                }
            };
        }
        Activated += (_, _) =>
        {
            if (!_isClosed && LauncherPage?.IsVisible == true)
            {
                RefreshLauncherHiddenAppsUi();
            }
        };
        PaletteSwatches.Fill(LauncherPaletteSwatches, palette => ApplyLauncherColor(palette.Body));
        LoadLauncherLook();
    }

    private void LoadLauncherEnabled()
    {
        _loadingLauncherEnabled = true;
        try
        {
            var enabled = _maintenance.IsLauncherEnabled();
            LauncherEnabledCheckBox.IsChecked = enabled;
            DockLauncherButtonCheckBox.IsEnabled = enabled;
            if (LauncherRecentFilesCheckBox is not null)
            {
                LauncherRecentFilesCheckBox.IsChecked = _maintenance.IsLauncherShowRecentFiles();
                LauncherRecentFilesCheckBox.IsEnabled = enabled;
            }
            if (LauncherEverythingCheckBox is not null)
            {
                LauncherEverythingCheckBox.IsChecked = _maintenance.IsLauncherUseEverything();
                LauncherEverythingCheckBox.IsEnabled = enabled;
            }
            if (LauncherDefaultTabComboBox is not null)
            {
                LauncherDefaultTabComboBox.SelectedIndex = (int)_maintenance.GetLauncherDefaultTab();
                LauncherDefaultTabComboBox.IsEnabled = enabled;
            }
            if (LauncherIconSizeComboBox is not null)
            {
                SelectIconSize(LauncherIconSizeComboBox, _maintenance.GetLauncherIconSize());
                LauncherIconSizeComboBox.IsEnabled = enabled;
            }
            if (LauncherAutoFrequentCheckBox is not null)
            {
                LauncherAutoFrequentCheckBox.IsChecked = _maintenance.IsLauncherAutoFrequentApps();
                LauncherAutoFrequentCheckBox.IsEnabled = enabled;
            }
            if (LauncherHideSystemToolsCheckBox is not null)
            {
                LauncherHideSystemToolsCheckBox.IsChecked = _maintenance.IsLauncherHideSystemTools();
                LauncherHideSystemToolsCheckBox.IsEnabled = enabled;
            }
            LauncherHiddenSidebarCheckBox.IsChecked = _maintenance.ShowLauncherHiddenAppsInSidebar();
            LauncherHiddenSidebarCheckBox.IsEnabled = enabled;
            RefreshLauncherHiddenAppsUi(enabled);
            if (LauncherFavoriteModeComboBox is not null)
            {
                LauncherFavoriteModeComboBox.SelectedIndex = (int)_maintenance.GetLauncherFavoriteMode();
                LauncherFavoriteModeComboBox.IsEnabled = enabled;
            }
            if (LauncherBackdropModeComboBox is not null)
            {
                LauncherBackdropModeComboBox.SelectedIndex = (int)_maintenance.GetLauncherBackdropMode();
                LauncherBackdropModeComboBox.IsEnabled = enabled;
            }
            if (TopBarSearchHotkeyButton is not null)
            {
                TopBarSearchHotkeyButton.IsEnabled = enabled && _topBarState is not null;
            }
            LoadResidentLauncher();
        }
        finally
        {
            _loadingLauncherEnabled = false;
        }
    }

    private void LauncherEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherEnabled) return;

        _maintenance.SetLauncherEnabled(LauncherEnabledCheckBox.IsChecked == true);
        LoadLauncherEnabled();
    }

    private void LauncherRecentFiles_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherEnabled) return;

        _maintenance.SetLauncherShowRecentFiles(LauncherRecentFilesCheckBox.IsChecked == true);
        LoadLauncherEnabled();
    }

    private void LauncherEverything_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherEnabled) return;

        _maintenance.SetLauncherUseEverything(LauncherEverythingCheckBox.IsChecked == true);
        LoadLauncherEnabled();
    }

    private void LauncherDefaultTab_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherEnabled || LauncherDefaultTabComboBox is null) return;
        var index = LauncherDefaultTabComboBox.SelectedIndex;
        if (!Enum.IsDefined((LauncherDefaultTab)index)) return;
        _maintenance.SetLauncherDefaultTab((LauncherDefaultTab)index);
        LoadLauncherEnabled();
    }

    private void LauncherIconSize_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherEnabled || ReadIconSize(LauncherIconSizeComboBox) is not { } level) return;
        _maintenance.SetLauncherIconSize(level);
    }

    private static void SelectIconSize(System.Windows.Controls.ComboBox comboBox, IconSizeLevel level) =>
        comboBox.SelectedItem = comboBox.Items.OfType<System.Windows.Controls.ComboBoxItem>()
            .FirstOrDefault(item => item.Tag is string tag && tag == ((int)IconSizeRules.Normalize(level)).ToString());

    private static IconSizeLevel? ReadIconSize(System.Windows.Controls.ComboBox? comboBox) =>
        comboBox?.SelectedItem is System.Windows.Controls.ComboBoxItem { Tag: string tag } && int.TryParse(tag, out var value)
            && Enum.IsDefined((IconSizeLevel)value)
            ? (IconSizeLevel)value
            : null;

    private void LauncherAutoFrequent_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherEnabled) return;

        _maintenance.SetLauncherAutoFrequentApps(LauncherAutoFrequentCheckBox.IsChecked == true);
        LoadLauncherEnabled();
    }

    private void LauncherHideSystemTools_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherEnabled) return;

        _maintenance.SetLauncherHideSystemTools(LauncherHideSystemToolsCheckBox.IsChecked == true);
        LoadLauncherEnabled();
    }

    private void LauncherHiddenSidebar_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherEnabled) return;
        _maintenance.SetLauncherHiddenAppsInSidebar(LauncherHiddenSidebarCheckBox.IsChecked == true);
        RefreshLauncherHiddenAppsUi();
    }

    private void LauncherRestoreHiddenApps_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherEnabled) return;

        _maintenance.ClearLauncherHiddenApps();
        RefreshLauncherHiddenAppsUi();
    }

    private void RefreshLauncherHiddenAppsUi(bool? launcherEnabled = null)
    {
        if (LauncherHiddenAppsRow is null && LauncherRestoreHiddenAppsButton is null)
        {
            return;
        }
        var enabled = launcherEnabled ?? _maintenance.IsLauncherEnabled();
        var hiddenCount = Math.Max(0, _maintenance.GetLauncherHiddenAppCount());
        if (LauncherHiddenAppsRow is not null)
        {
            LauncherHiddenAppsRow.Description = hiddenCount > 0
                ? $"已隐藏 {hiddenCount} 个应用"
                : "在总览卡中右键应用可隐藏，支持多选";
        }
        if (LauncherRestoreHiddenAppsButton is not null)
        {
            LauncherRestoreHiddenAppsButton.IsEnabled = enabled && hiddenCount > 0;
        }
    }

    private void LauncherFavoriteMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherEnabled || LauncherFavoriteModeComboBox is null) return;
        var index = LauncherFavoriteModeComboBox.SelectedIndex;
        var mode = index switch
        {
            1 => LauncherFavoriteMode.Independent,
            2 => LauncherFavoriteMode.Off,
            _ => LauncherFavoriteMode.FollowDock
        };
        _maintenance.SetLauncherFavoriteMode(mode);
        LoadLauncherEnabled();
    }

    private void LoadResidentLauncher()
    {
        if (ResidentLauncherVisibleCheckBox is null)
        {
            return;
        }
        _loadingResidentLauncher = true;
        try
        {
            LoadResidentLauncherValues();
        }
        finally
        {
            _loadingResidentLauncher = false;
        }
    }

    private void LoadResidentLauncherValues()
    {
        var resident = _maintenance.GetLauncherResidentPreferences();
        ResidentLauncherVisibleCheckBox.IsChecked = _maintenance.IsResidentLauncherVisible();
        ResidentIconSizeSlider.Value = resident.IconSize;
        ResidentGapXSlider.Value = resident.GapX;
        ResidentGapYSlider.Value = resident.GapY;
        ResidentLabelSizeSlider.Value = resident.LabelSize;
        ResidentLabelModeComboBox.SelectedIndex = (int)resident.LabelMode;
        ResidentChromeModeComboBox.SelectedIndex = (int)resident.ChromeMode;
        ResidentHighResolutionCheckBox.IsChecked = resident.HighResolutionIcons;
        ResidentNormalizeCheckBox.IsChecked = resident.NormalizeIcons;
        UpdateResidentLauncherValueTexts();
    }

    private void UpdateResidentLauncherValueTexts()
    {
        ResidentIconSizeText.Text = $"{ResidentIconSizeSlider.Value:0} px";
        ResidentGapXText.Text = $"{ResidentGapXSlider.Value:0}";
        ResidentGapYText.Text = $"{ResidentGapYSlider.Value:0}";
        ResidentLabelSizeText.Text = $"{ResidentLabelSizeSlider.Value:0.#}";
    }

    private void ResidentLauncherVisible_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherEnabled || _loadingResidentLauncher) return;
        _maintenance.SetResidentLauncherVisible(ResidentLauncherVisibleCheckBox.IsChecked == true);
    }

    private void ResidentLauncherSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ResidentLabelSizeText is null) return;
        UpdateResidentLauncherValueTexts();
        SaveResidentLauncher();
    }

    private void ResidentLauncherOption_Changed(object sender, RoutedEventArgs e) => SaveResidentLauncher();

    private void SaveResidentLauncher()
    {
        if (_loadingLauncherEnabled || _loadingResidentLauncher || ResidentNormalizeCheckBox is null) return;
        var resident = _maintenance.GetLauncherResidentPreferences();
        resident.IconSize = ResidentIconSizeSlider.Value;
        resident.GapX = ResidentGapXSlider.Value;
        resident.GapY = ResidentGapYSlider.Value;
        resident.LabelSize = ResidentLabelSizeSlider.Value;
        resident.LabelMode = (ResidentLabelMode)Math.Max(0, ResidentLabelModeComboBox.SelectedIndex);
        resident.ChromeMode = (ResidentChromeMode)Math.Max(0, ResidentChromeModeComboBox.SelectedIndex);
        resident.HighResolutionIcons = ResidentHighResolutionCheckBox.IsChecked == true;
        resident.NormalizeIcons = ResidentNormalizeCheckBox.IsChecked == true;
        _maintenance.SaveLauncherResidentPreferences();
    }

    private void LauncherBackdropMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherEnabled || LauncherBackdropModeComboBox is null) return;
        var index = LauncherBackdropModeComboBox.SelectedIndex;
        var mode = index switch
        {
            1 => LauncherBackdropMode.WallpaperCanvas,
            2 => LauncherBackdropMode.ShowDesktop,
            _ => LauncherBackdropMode.LiveWindow
        };
        _maintenance.SetLauncherBackdropMode(mode);
        LoadLauncherEnabled();
    }

    private void LoadLauncherLook()
    {
        var look = _maintenance.LauncherAppearance;
        _loadingLauncherLook = true;
        try
        {
            LauncherFollowLookRadio.IsChecked = look.FollowCardLook;
            LauncherCustomLookRadio.IsChecked = !look.FollowCardLook;
            LauncherCustomLookPanel.Visibility = look.FollowCardLook ? Visibility.Collapsed : Visibility.Visible;
            LauncherColorEditor.Text = look.SurfaceColor;
            var preview = new SolidColorBrush((Color)ColorConverter.ConvertFromString(look.SurfaceColor));
            preview.Freeze();
            LauncherColorPreview.Background = preview;
            LauncherOpacitySlider.Value = look.SurfaceOpacity;
            LauncherOpacityText.Text = $"{look.SurfaceOpacity:P0}";
            LauncherCornerRadiusSlider.Value = look.CornerRadius;
            LauncherCornerRadiusText.Text = $"{look.CornerRadius:0} DIP";
            PaletteSwatches.Select(LauncherPaletteSwatches, look.FollowCardLook ? null
                : DesktopStyleRules.Palettes.FirstOrDefault(palette => palette.Body == look.SurfaceColor)?.Key);
        }
        finally
        {
            _loadingLauncherLook = false;
        }
        RefreshAppearanceOverrides();
    }

    private void LauncherLook_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherLook || LauncherCustomLookPanel is null) return;

        _maintenance.LauncherAppearance.FollowCardLook = LauncherFollowLookRadio.IsChecked == true;
        _maintenance.ApplyLauncherAppearance();
        LoadLauncherLook();
    }

    private void LauncherOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingLauncherLook || LauncherOpacityText is null) return;

        _maintenance.LauncherAppearance.SurfaceOpacity = e.NewValue;
        LauncherOpacityText.Text = $"{_maintenance.LauncherAppearance.SurfaceOpacity:P0}";
        _maintenance.ApplyLauncherAppearance();
    }

    private void LauncherCornerRadius_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingLauncherLook || LauncherCornerRadiusText is null) return;

        _maintenance.LauncherAppearance.CornerRadius = e.NewValue;
        LauncherCornerRadiusText.Text = $"{_maintenance.LauncherAppearance.CornerRadius:0} DIP";
        _maintenance.ApplyLauncherAppearance();
    }

    private void LauncherColorEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        LauncherColorEditor_Commit(sender, e);
        e.Handled = true;
    }

    private void LauncherColorEditor_Commit(object sender, RoutedEventArgs e)
    {
        if (_loadingLauncherLook || _maintenance.LauncherAppearance.FollowCardLook) return;

        ApplyLauncherColor(WidgetAppearanceRules.CoerceColorOrDefault(LauncherColorEditor.Text.Trim(),
            _maintenance.LauncherAppearance.SurfaceColor));
    }

    private void LauncherChooseColor_Click(object sender, RoutedEventArgs e)
    {
        var current = (Color)ColorConverter.ConvertFromString(_maintenance.LauncherAppearance.SurfaceColor);
        if (NativeColorDialog.TryPickColor(this, current, out var chosen))
        {
            ApplyLauncherColor(chosen);
        }
    }

    private void ApplyLauncherColor(string color)
    {
        if (color != _maintenance.LauncherAppearance.SurfaceColor)
        {
            _maintenance.LauncherAppearance.SurfaceColor = color;
            _maintenance.ApplyLauncherAppearance();
        }
        LoadLauncherLook();
    }
}
