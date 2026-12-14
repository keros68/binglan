using System.IO;
using System.Windows;
using System.Windows.Controls;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.Themes;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    internal void LoadStyle()
    {
        _loadingStyle = true;
        try
        {
            SelectByTag(CardShadowSelector, _maintenance.Style.CardShadow.ToString());
            SelectByTag(MotionSelector, _maintenance.Style.Motion.ToString());
            var spacing = CardSpacingSelector.Items.OfType<ComboBoxItem>()
                .OrderBy(item => Math.Abs(double.Parse((string)item.Tag, System.Globalization.CultureInfo.InvariantCulture)
                    - _maintenance.Style.CardSpacing))
                .First();
            CardSpacingSelector.SelectedItem = spacing;
            var style = _maintenance.Style;
            GridSnapCheckBox.IsChecked = style.GridSnap;
            LitRimCheckBox.IsChecked = style.LitRim;
            CardBackingFrostedRadio.IsChecked = style.CardBacking == CardBacking.Frosted;
            CardBackingTranslucentRadio.IsChecked = style.CardBacking == CardBacking.Translucent;
            CardBackingRow.IsEnabled = style.Glass != GlassMode.Clear;
            GlassLightRadio.IsChecked = style.Glass == GlassMode.Light;
            GlassDarkRadio.IsChecked = style.Glass == GlassMode.Dark;
            GlassClearRadio.IsChecked = style.Glass == GlassMode.Clear;
            TextInkAutoRadio.IsChecked = style.TextInk == TextInk.Auto;
            TextInkWhiteRadio.IsChecked = style.TextInk == TextInk.White;
            TextInkDarkRadio.IsChecked = style.TextInk == TextInk.Dark;
            TextInkCustomRadio.IsChecked = style.TextInk == TextInk.Custom;
            CustomTextColorChip.Background = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(style.CustomTextColor)!);
            GlassDensitySlider.Value = style.GlassDensity;
            GlassDensityText.Text = $"{style.GlassDensity * 100:0}%";
            GlassDensityPanel.IsEnabled = style.Glass != GlassMode.Clear;
            ItemSurfaceLightRadio.IsChecked = style.ItemSurfaceTone == SurfaceTone.Light;
            ItemSurfaceDarkRadio.IsChecked = style.ItemSurfaceTone == SurfaceTone.Dark;
            ItemSurfaceStrengthSlider.Value = style.ItemSurfaceStrength;
            ItemSurfaceStrengthText.Text = $"{style.ItemSurfaceStrength * 100:0}%";
            ItemSurfacePanel.IsEnabled = style.Glass == GlassMode.Light;
            PaletteSwatches.Select(GlassPaletteSwatches, style.Glass == GlassMode.Light ? style.Palette : null);
        }
        finally
        {
            _loadingStyle = false;
        }
        UpdatePresetPreview(GetSelectedPreset());
        RefreshAppearanceOverrides();
        RefreshInlineAppearancePreview();
        if (_selectedComponentEntry?.Kind is { } kind)
        {
            UpdateOwnLookSummary(kind);
        }
        else if (_selectedComponentEntry?.Window is { } selectedWidget)
        {
            if (SelectedWidgetAppearanceHost.Content is WidgetAppearancePanel panel)
            {
                panel.RefreshValues();
            }
            UpdateSelectedWidgetOwnLookSummary(selectedWidget);
        }
    }

    private void AppearancePreview_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AppearancePreviewWindow(_maintenance.Style) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.AppliedAppearance is { } selection)
        {
            selection.ApplyTo(_maintenance.Style);
            _maintenance.ApplyGlass();
            LoadStyle();
        }
    }

    private void Glass_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingStyle || GlassClearRadio is null || TextInkCustomRadio is null)
        {
            return;
        }

        var style = _maintenance.Style;
        style.Glass = GlassDarkRadio.IsChecked == true
            ? GlassMode.Dark
            : GlassClearRadio.IsChecked == true ? GlassMode.Clear : GlassMode.Light;
        style.TextInk = TextInkCustomRadio.IsChecked == true
            ? TextInk.Custom
            : TextInkDarkRadio.IsChecked == true
                ? TextInk.Dark
                : TextInkWhiteRadio.IsChecked == true ? TextInk.White : TextInk.Auto;
        _maintenance.ApplyGlass();
        LoadStyle();
    }

    private void RecommendedClearLook_Click(object sender, RoutedEventArgs e)
    {
        DesktopStyleRules.ApplyRecommendedClearLook(_maintenance.Style);
        _maintenance.ApplyGlass();
        _maintenance.ApplyStyle();
        LoadStyle();
    }

    // Reads a skin's look, shows what will change and applies it after a yes.
    private async void ImportRainmeterLook_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择一个 Rainmeter 皮肤文件夹",
            InitialDirectory = BingLan.App.Themes.RainmeterSkinFiles.SkinsFolder() ?? string.Empty
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var folder = dialog.FolderName;
        var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar));
        RainmeterImportStatusText.Text = "正在读取…";
        var look = await Task.Run(() => RainmeterSkinReader.Read(BingLan.App.Themes.RainmeterSkinFiles.Collect(folder)));
        if (look.IsEmpty)
        {
            RainmeterImportStatusText.Text = $"“{name}”中没有找到字体或颜色设置";
            return;
        }

        var lines = new List<string>();
        if (look.FontFace is { } font) lines.Add($"字体：{font}");
        if (look.TextColor is { } text) lines.Add($"文字颜色：{text}");
        if (look.BackgroundColor is { } backing) lines.Add($"卡片底色：{backing}，不透明度 {look.BackgroundOpacity:P0}");
        if (look.AccentColor is { } accent) lines.Add($"强调色：{accent}");
        if (look.CornerRadius is { } radius) lines.Add($"圆角：{radius:0}");
        var answer = System.Windows.MessageBox.Show(
            this,
            $"将按“{name}”调整所有卡片：\n\n{string.Join("\n", lines)}\n\n当前设置会先备份，可在“通用设置”页的备份中恢复。继续吗？",
            "从 Rainmeter 皮肤导入外观",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            RainmeterImportStatusText.Text = "已取消";
            return;
        }

        RainmeterImportStatusText.Text = _maintenance.ImportRainmeterLook(look, name);
        LoadStyle();
    }

    // Picking a colour also switches the cards to it.
    private void CustomTextColor_Click(object sender, RoutedEventArgs e)
    {
        var style = _maintenance.Style;
        var current = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(style.CustomTextColor)!;
        if (!NativeColorDialog.TryPickColor(this, current, out var chosen))
        {
            return;
        }

        style.CustomTextColor = chosen;
        style.TextInk = TextInk.Custom;
        _maintenance.ApplyGlass();
        LoadStyle();
    }

    private void GlassDensity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingStyle || GlassDensityText is null)
        {
            return;
        }

        _maintenance.Style.GlassDensity = e.NewValue;
        GlassDensityText.Text = $"{_maintenance.Style.GlassDensity * 100:0}%";
        _maintenance.ApplyGlass();
        UpdatePresetPreview(GetSelectedPreset());
        if (_topBarState is { FollowCardLook: true } topBar)
        {
            RefreshTopBarMaterialControls(topBar);
        }
    }

    // Inner surfaces only change the shared brushes, so the cards keep their own colours.
    private void ItemSurfaceTone_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingStyle || ItemSurfaceDarkRadio is null)
        {
            return;
        }

        _maintenance.Style.ItemSurfaceTone = ItemSurfaceDarkRadio.IsChecked == true
            ? SurfaceTone.Dark
            : SurfaceTone.Light;
        _maintenance.ApplyStyle();
    }

    private void ItemSurfaceStrength_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingStyle || ItemSurfaceStrengthText is null)
        {
            return;
        }

        _maintenance.Style.ItemSurfaceStrength = e.NewValue;
        ItemSurfaceStrengthText.Text = $"{_maintenance.Style.ItemSurfaceStrength * 100:0}%";
        _maintenance.ApplyStyle();
    }

    private static void SelectByTag(System.Windows.Controls.ComboBox selector, string tag) =>
        selector.SelectedItem = selector.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals((string)item.Tag, tag, StringComparison.Ordinal));

    private void StyleSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingStyle
            || CardShadowSelector.SelectedItem is not ComboBoxItem { Tag: string shadowTag }
            || CardSpacingSelector.SelectedItem is not ComboBoxItem { Tag: string spacingTag }
            || MotionSelector.SelectedItem is not ComboBoxItem { Tag: string motionTag })
        {
            return;
        }

        _maintenance.Style.CardShadow = Enum.Parse<CardShadow>(shadowTag);
        _maintenance.Style.CardSpacing = double.Parse(spacingTag, System.Globalization.CultureInfo.InvariantCulture);
        _maintenance.Style.Motion = Enum.Parse<MotionLevel>(motionTag);
        _maintenance.ApplyStyle();
        RefreshDockHoverMagnificationHint();
    }

    private void GridSnapCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingStyle || GridSnapCheckBox is null)
        {
            return;
        }

        _maintenance.Style.GridSnap = GridSnapCheckBox.IsChecked == true;
        _maintenance.ApplyStyle();
    }

    private void CardBacking_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingStyle || CardBackingFrostedRadio is null)
        {
            return;
        }

        _maintenance.Style.CardBacking = CardBackingFrostedRadio.IsChecked == true
            ? CardBacking.Frosted
            : CardBacking.Translucent;
        _maintenance.ApplyStyle();
    }

    private void LitRimCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingStyle || LitRimCheckBox is null)
        {
            return;
        }

        _maintenance.Style.LitRim = LitRimCheckBox.IsChecked == true;
        _maintenance.ApplyStyle();
    }
}
