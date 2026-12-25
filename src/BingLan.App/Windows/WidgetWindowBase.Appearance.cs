using System.Windows;
using System.Windows.Media;
using BingLan.App.Services;
using BingLan.Core.Models;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using SystemColors = System.Windows.SystemColors;

namespace BingLan.App.Windows;

public partial class WidgetWindowBase
{
    private Brush? _managedControlBorderBrush;
    private Brush? _managedSubtleControlBorderBrush;
    private Brush? _managedSubtleRimBrush;

    internal static (Brush Brush, Thickness Thickness) ResolveSurfaceBorder(
        WidgetAppearanceState appearance) =>
        ResolveSurfaceBorder(appearance.BackgroundColor, appearance.BackgroundOpacity);

    internal static (Brush Brush, Thickness Thickness) ResolveSurfaceBorder(
        string backgroundColor,
        double backgroundOpacity,
        bool? darkInk = null)
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            return (SystemColors.WindowTextBrush, new Thickness(1));
        }

        if (backgroundOpacity <= WidgetAppearanceRules.MinimumBackgroundOpacity + 0.005d)
        {
            return (Brushes.Transparent, new Thickness(0));
        }

        if (darkInk == true)
        {
            var lit = LitRimEnabled && backgroundOpacity >= DesktopStyleRules.MinimumGlassDensity;
            var edge = new LinearGradientBrush(
                Color.FromArgb(lit ? (byte)0x72 : (byte)0x50, 0x12, 0x2C, 0x44),
                Color.FromArgb(0x2E, 0x12, 0x2C, 0x44), new Point(0, 0), new Point(0, 1));
            edge.Freeze();
            return (edge, new Thickness(1));
        }
        var isDark = darkInk == false || ColorContrastRules.RelativeLuminance(backgroundColor) < 0.25d;
        if (LitRimEnabled && backgroundOpacity >= DesktopStyleRules.MinimumGlassDensity)
        {
            // A bright top edge that fades into a faint ice tint around the rest of the card;
            // drawn inside the border, so neighbouring cards do not glow into each other.
            var tint = isDark ? Color.FromArgb(0x29, 0x8C, 0xD2, 0xFF) : Color.FromArgb(0x38, 0x1E, 0xA9, 0xFF);
            var rim = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(isDark ? Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF) : Colors.White, 0d),
                    new(tint, 0.18d),
                    new(tint, 1d)
                },
                new Point(0, 0),
                new Point(0, 1));
            rim.Freeze();
            return (rim, new Thickness(1));
        }
        var top = (Color)System.Windows.Media.ColorConverter.ConvertFromString(isDark ? "#38FFFFFF" : "#99FFFFFF")!;
        var bottom = (Color)System.Windows.Media.ColorConverter.ConvertFromString(isDark ? "#18FFFFFF" : "#4DFFFFFF")!;
        var brush = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return (brush, new Thickness(1));
    }

    private void RefreshAppearanceBrushes()
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            _wallpaperInk = null;
            SetValue(WidgetBorderBrushPropertyKey, SystemColors.WindowTextBrush);
            SetValue(WidgetBorderThicknessPropertyKey, new Thickness(1));
            SetValue(WidgetBackgroundBrushPropertyKey, SystemColors.WindowBrush);
            SetValue(WidgetHeaderBrushPropertyKey, SystemColors.ControlBrush);
            SetValue(WidgetTextBrushPropertyKey, SystemColors.WindowTextBrush);
            SetValue(WidgetSecondaryTextBrushPropertyKey, SystemColors.WindowTextBrush);
            SetValue(WidgetDisabledTextBrushPropertyKey, SystemColors.WindowTextBrush);
            SetValue(WidgetDividerBrushPropertyKey, SystemColors.WindowTextBrush);
            ClearManagedSurfaceOverrides();
            ApplyEffectiveCardShadow(CardShadow.None);
            OnCardInkChanged();
            OnAppearanceRefreshed();
            return;
        }

        var rendered = DesktopStyleRules.ResolveRenderedCard(WidgetAppearance, _currentStyle);
        _wallpaperInk = ReadWallpaperInk(rendered,
            CanSampleInk ? MultiScreenHost.TryReadWindowPixelBounds(this) ?? default : default);
        ApplyCardBrushes(rendered);
        OnAppearanceRefreshed();
    }

    private void ApplyCardBrushes(RenderedCardLook rendered)
    {
        rendered = _wallpaperInk?.Look ?? rendered;
        var text = EffectiveWidgetTextColor;
        var (borderBrush, borderThickness) = ResolveSurfaceBorder(
            rendered.BackgroundColor,
            rendered.BackgroundOpacity,
            _wallpaperInk?.IsDark);
        SetValue(WidgetBorderBrushPropertyKey, borderBrush);
        SetValue(WidgetBorderThicknessPropertyKey, borderThickness);
        SetValue(
            WidgetBackgroundBrushPropertyKey,
            CardBackingBrush(
                rendered.BackgroundColor,
                rendered.BackgroundOpacity,
                text));
        SetValue(
            WidgetHeaderBrushPropertyKey,
            CreateAppearanceBrush(
                WidgetAppearance.HeaderColor,
                WidgetAppearance.HeaderOpacity));
        SetValue(
            WidgetTextBrushPropertyKey,
            CreateAppearanceBrush(text, 1d));
        SetValue(
            WidgetSecondaryTextBrushPropertyKey,
            CreateAppearanceBrush(text, _wallpaperInk?.SecondaryAlpha ?? rendered.SecondaryTextAlpha));
        SetValue(
            WidgetDisabledTextBrushPropertyKey,
            CreateAppearanceBrush(text, ColorContrastRules.DisabledTextAlpha));
        var isClear = rendered.BackgroundOpacity <= WidgetAppearanceRules.MinimumBackgroundOpacity + 0.005d;
        SetValue(
            WidgetDividerBrushPropertyKey,
            isClear ? Brushes.Transparent : CreateAppearanceBrush(text, 0.14d));
        ApplyRenderedSurfaceOverrides(rendered);
        ApplyEffectiveCardShadow(rendered.EffectiveShadow);
        OnCardInkChanged();
    }

    protected virtual void OnCardInkChanged()
    {
    }

    protected void ApplyRenderedSurfaceOverrides(RenderedCardLook rendered)
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            ClearManagedSurfaceOverrides();
            return;
        }

        var global = DesktopStyleRules.ResolveRenderedCard(_currentStyle);
        if (_wallpaperInk is { IsDark: true })
        {
            RefreshManagedBrushOverride(ref _managedControlBorderBrush, "WidgetControlBorderBrush", "#4D122C44", "#66FFFFFF");
            RefreshManagedBrushOverride(ref _managedSubtleControlBorderBrush, "WidgetSubtleControlBorderBrush", "#38122C44", "#52FFFFFF");
            RefreshManagedBrushOverride(ref _managedSubtleRimBrush, "CardRimSubtleBorderBrush", "#38122C44", "#66FFFFFF");
        }
        else
        {
            ClearManagedInkOverrides();
        }
        RefreshManagedBrushOverride(
            ref _managedItemSurfaceBrush,
            "WidgetItemSurfaceBrush",
            rendered.ItemSurfaceColor,
            global.ItemSurfaceColor);
        RefreshManagedBrushOverride(
            ref _managedNoteBodySurfaceBrush,
            "WidgetNoteBodySurfaceBrush",
            rendered.NoteBodySurfaceColor,
            global.NoteBodySurfaceColor);
        RefreshManagedBrushOverride(
            ref _managedSubtleControlBrush,
            "WidgetSubtleControlBrush",
            rendered.SubtleControlColor,
            global.SubtleControlColor);
        RefreshManagedBrushOverride(
            ref _managedControlBrush,
            "WidgetControlBrush",
            rendered.ControlColor,
            global.ControlColor);
    }

    private void RefreshManagedBrushOverride(
        ref Brush? managedBrush,
        string resourceKey,
        string resolvedColor,
        string globalColor)
    {
        if (Resources.Contains(resourceKey)
            && !ReferenceEquals(Resources[resourceKey], managedBrush))
        {
            return;
        }

        var parsedResolved = (Color)System.Windows.Media.ColorConverter.ConvertFromString(resolvedColor)!;
        var matchesAppResource =
            System.Windows.Application.Current?.TryFindResource(resourceKey) is SolidColorBrush appBrush
            && appBrush.Color == parsedResolved;

        if (string.Equals(resolvedColor, globalColor, StringComparison.OrdinalIgnoreCase)
            && matchesAppResource)
        {
            ClearManagedBrushOverride(ref managedBrush, resourceKey);
            return;
        }

        managedBrush = CreateHexBrush(resolvedColor);
        Resources[resourceKey] = managedBrush;
    }

    private void ClearManagedInkOverrides()
    {
        ClearManagedBrushOverride(ref _managedControlBorderBrush, "WidgetControlBorderBrush");
        ClearManagedBrushOverride(ref _managedSubtleControlBorderBrush, "WidgetSubtleControlBorderBrush");
        ClearManagedBrushOverride(ref _managedSubtleRimBrush, "CardRimSubtleBorderBrush");
    }

    private void ClearManagedSurfaceOverrides()
    {
        ClearManagedInkOverrides();
        ClearManagedBrushOverride(ref _managedItemSurfaceBrush, "WidgetItemSurfaceBrush");
        ClearManagedBrushOverride(ref _managedNoteBodySurfaceBrush, "WidgetNoteBodySurfaceBrush");
        ClearManagedBrushOverride(ref _managedSubtleControlBrush, "WidgetSubtleControlBrush");
        ClearManagedBrushOverride(ref _managedControlBrush, "WidgetControlBrush");
    }

    private void ClearManagedBrushOverride(ref Brush? managedBrush, string resourceKey)
    {
        if (managedBrush is not null
            && Resources.Contains(resourceKey)
            && ReferenceEquals(Resources[resourceKey], managedBrush))
        {
            Resources.Remove(resourceKey);
        }
        managedBrush = null;
    }

    private static Brush CreateHexBrush(string value)
    {
        var color = (Color)System.Windows.Media.ColorConverter.ConvertFromString(value)!;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    protected virtual void OnAppearanceRefreshed()
    {
    }

    private void AccessibilityThemeManager_HighContrastChanged(object? sender, EventArgs e)
    {
        RefreshAppearanceBrushes();
        RefreshBackdrop();
    }

    private void RefreshTitleTypography()
    {
        var family = InstalledFontCatalog.Resolve(WidgetAppearance.TitleFontFamily);
        SetValue(WidgetTitleFontFamilyPropertyKey, InstalledFontCatalog.Create(family));
        SetValue(
            WidgetTitleFontWeightPropertyKey,
            WidgetAppearance.TitleFontBold
                ? FontWeights.Bold
                : InstalledFontCatalog.WeightOf(family, FontWeights.Normal));
        SetValue(
            WidgetTitleFontStylePropertyKey,
            WidgetAppearance.TitleFontItalic ? FontStyles.Italic : FontStyles.Normal);
    }

    private static Brush CreateAppearanceBrush(string value, double opacity)
    {
        var color = (Color)System.Windows.Media.ColorConverter.ConvertFromString(value)!;
        color.A = (byte)Math.Round(Math.Clamp(opacity, 0d, 1d) * byte.MaxValue);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    protected void ApplyAppearance(WidgetAppearanceState appearance)
    {
        WidgetAppearance = appearance;
        WidgetAppearance.BackgroundColor = WidgetAppearance.BackgroundColor;
        WidgetAppearance.BackgroundOpacity = WidgetAppearance.BackgroundOpacity;
        WidgetAppearance.HeaderColor = WidgetAppearance.HeaderColor;
        WidgetAppearance.HeaderOpacity = WidgetAppearance.HeaderOpacity;
        WidgetAppearance.TextColor = WidgetAppearance.TextColor;
        WidgetAppearance.TitleFontFamily = InstalledFontCatalog.Resolve(
            WidgetAppearance.TitleFontFamily);
        RefreshAppearanceBrushes();
        RefreshTitleTypography();
    }

    public void SetWidgetBackgroundColor(string value)
    {
        WidgetAppearance.BackgroundColor = value;
        RefreshAppearanceBrushes();
        NotifyAppearanceChanged();
    }

    public void SetWidgetHeaderColor(string value)
    {
        WidgetAppearance.HeaderColor = value;
        RefreshAppearanceBrushes();
        NotifyAppearanceChanged();
    }

    public void SetWidgetBackgroundOpacity(double value)
    {
        WidgetAppearance.BackgroundOpacity = value;
        RefreshAppearanceBrushes();
        NotifyAppearanceChanged();
    }

    public void SetWidgetHeaderOpacity(double value)
    {
        WidgetAppearance.HeaderOpacity = value;
        RefreshAppearanceBrushes();
        NotifyAppearanceChanged();
    }

    public void SetWidgetTextColor(string value)
    {
        WidgetAppearance.TextColor = value;
        RefreshAppearanceBrushes();
        NotifyAppearanceChanged();
    }

    public void SetWidgetTitleFontFamily(string value)
    {
        WidgetAppearance.TitleFontFamily = InstalledFontCatalog.Resolve(value);
        RefreshTitleTypography();
        NotifyAppearanceChanged();
    }

    public void SetWidgetTitleFontBold(bool value)
    {
        WidgetAppearance.TitleFontBold = value;
        RefreshTitleTypography();
        NotifyAppearanceChanged();
    }

    public void SetWidgetTitleFontItalic(bool value)
    {
        WidgetAppearance.TitleFontItalic = value;
        RefreshTitleTypography();
        NotifyAppearanceChanged();
    }

    public void ResetWidgetAppearance()
    {
        WidgetAppearance.BackgroundColor = WidgetAppearanceRules.DefaultBackgroundColor;
        WidgetAppearance.BackgroundOpacity = WidgetAppearanceRules.DefaultBackgroundOpacity;
        WidgetAppearance.HeaderColor = WidgetAppearanceRules.DefaultHeaderColor;
        WidgetAppearance.HeaderOpacity = WidgetAppearanceRules.DefaultHeaderOpacity;
        WidgetAppearance.TextColor = WidgetAppearanceRules.DefaultTextColor;
        WidgetAppearance.TitleFontFamily = InstalledFontCatalog.Resolve(
            WidgetAppearanceRules.DefaultTitleFontFamily);
        WidgetAppearance.TitleFontBold = WidgetAppearanceRules.DefaultTitleFontBold;
        WidgetAppearance.TitleFontItalic = WidgetAppearanceRules.DefaultTitleFontItalic;
        WidgetCornerRadius = WidgetAppearanceRules.DefaultCornerRadius;
        RefreshAppearanceBrushes();
        RefreshTitleTypography();
        NotifyAppearanceChanged();
    }
}
