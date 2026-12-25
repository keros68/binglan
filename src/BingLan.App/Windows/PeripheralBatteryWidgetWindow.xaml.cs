using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.TopBar;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using SystemColors = System.Windows.SystemColors;

namespace BingLan.App.Windows;

/// <summary>
/// Standalone desktop card displaying connected peripheral battery rings from the shared host
/// peripheral battery service. Instantiated only when the user enables the peripheral battery
/// desktop component, so disabled setups pay zero XAML/Effect cost.
/// </summary>
public sealed partial class PeripheralBatteryWidgetWindow : WidgetWindowBase
{
    private static readonly FontFamily StatusGlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly Func<PeripheralBatterySnapshot> _readPeripheralBattery;
    private readonly Action _requestPeripheralBatteryRefresh;
    private readonly Func<bool> _forcePeripheralBatteryRefresh;
    private readonly List<FrameworkElement> _items = [];

    private DesktopComponentState? _component;
    private DesktopInformationDensity _density = DesktopInformationDensity.Standard;
    private PeripheralBatterySnapshot? _snapshot;
    private double _fitScale = 1d;
    private double _itemExtent = DesktopExperienceRules.PeripheralBatteryItemWidth;
    private int _page;
    private bool _applyingFit;
    private bool _reapplyingStyle;

    private string? _cachedPrimaryColor;
    private Brush? _cachedPrimaryBrush;
    private string? _cachedSecondaryColor;
    private double _cachedSecondaryAlpha = -1d;
    private Brush? _cachedSecondaryBrush;

    public PeripheralBatteryWidgetWindow(
        Func<PeripheralBatterySnapshot> readPeripheralBattery,
        Action requestPeripheralBatteryRefresh,
        Func<bool> forcePeripheralBatteryRefresh)
    {
        _readPeripheralBattery = readPeripheralBattery ?? throw new ArgumentNullException(nameof(readPeripheralBattery));
        _requestPeripheralBatteryRefresh = requestPeripheralBatteryRefresh ?? throw new ArgumentNullException(nameof(requestPeripheralBatteryRefresh));
        _forcePeripheralBatteryRefresh = forcePeripheralBatteryRefresh ?? throw new ArgumentNullException(nameof(forcePeripheralBatteryRefresh));

        InitializeComponent();
        Title = DesktopExperienceRules.GetComponentName(DesktopComponentKind.PeripheralBattery);
        MinWidth = DesktopExperienceRules.PeripheralBatteryMinWidth;
        MinHeight = DesktopExperienceRules.CalculatePeripheralBatteryMinHeight(1d);

        Loaded += (_, _) =>
        {
            _requestPeripheralBatteryRefresh();
            UpdatePeripheralBatteryView(_readPeripheralBattery());
            ApplyFitScale();
        };

        UpdatePeripheralBatteryView(_readPeripheralBattery());
    }

    public DesktopComponentKind ComponentKind => DesktopComponentKind.PeripheralBattery;

    public void ApplyComponent(DesktopComponentState component)
    {
        ArgumentNullException.ThrowIfNull(component);
        _component = component;
        _density = component.Density;
        KeepHorizontallyCentered = component.KeepHorizontallyCentered;

        if (component.FontFamily is { } fontName)
        {
            FontFamily = InstalledFontCatalog.Create(InstalledFontCatalog.Resolve(fontName));
        }
        else
        {
            ClearValue(FontFamilyProperty);
        }

        Title = DesktopExperienceRules.GetComponentName(DesktopComponentKind.PeripheralBattery);
        MinWidth = DesktopExperienceRules.PeripheralBatteryMinWidth;
        MinHeight = DesktopExperienceRules.CalculatePeripheralBatteryMinHeight(
            component.FontScale,
            component.Density,
            component.ShowPeripheralBatteryHeader);

        _reapplyingStyle = true;
        try
        {
            SetWidgetBackgroundColor(component.Appearance.BackgroundColor);
            SetWidgetBackgroundOpacity(component.Appearance.BackgroundOpacity);
            SetWidgetTextColor(component.Appearance.TextColor);
            WidgetCornerRadius = component.CornerRadius;
        }
        finally
        {
            _reapplyingStyle = false;
        }

        var rendered = DesktopStyleRules.ResolveRenderedCard(component, CurrentStyle);
        BodySurface.Background = AccessibilityThemeManager.IsHighContrastEnabled
            ? SystemColors.WindowBrush
            : CardBackingBrush(rendered.BackgroundColor, rendered.BackgroundOpacity, component.Appearance.TextColor);
        ApplyRenderedSurfaceOverrides(rendered);
        ApplyEffectiveCardShadow(rendered.EffectiveShadow);

        var (borderBrush, borderThickness) =
            ResolveSurfaceBorder(rendered.BackgroundColor, rendered.BackgroundOpacity);
        Surface.BorderBrush = borderBrush;
        Surface.BorderThickness = borderThickness;

        var primaryBrush = GetPrimaryTextBrush(component);
        var secondaryBrush = GetSecondaryTextBrush(component, rendered.BackgroundOpacity);
        SettingsButton.Foreground = primaryBrush;
        PeripheralBatteryTitleText.Foreground = primaryBrush;
        PeripheralBatteryRefreshButton.Foreground = primaryBrush;
        PeripheralBatteryStatusText.Foreground = primaryBrush;
        PeripheralBatteryPrevButton.Foreground = primaryBrush;
        PeripheralBatteryNextButton.Foreground = primaryBrush;
        PeripheralBatteryUpdatedText.Foreground = secondaryBrush;

        PeripheralBatteryCard.Padding = GetCardPadding(component.Density);
        PeripheralBatteryTitleText.FontSize = 13d * component.FontScale;
        PeripheralBatteryUpdatedText.FontSize = 11d * component.FontScale;
        PeripheralBatteryStatusText.FontSize = 11d * component.FontScale;
        PeripheralBatteryHeaderRow.Visibility = component.ShowPeripheralBatteryHeader
            ? Visibility.Visible
            : Visibility.Collapsed;
        FitHeaderLabels();

        if (!TryApplyFitScale())
        {
            UpdatePeripheralBatteryRows();
        }
        RefreshMinimumSizeFloor();
    }

    public void RefreshPeripheralBatteryCard() =>
        UpdatePeripheralBatteryView(_readPeripheralBattery());

    protected override void OnAppearanceRefreshed()
    {
        base.OnAppearanceRefreshed();
        if (!_reapplyingStyle && _component is not null)
        {
            ApplyComponent(_component);
        }
    }

    protected override void OnResizeEnded()
    {
        base.OnResizeEnded();
        ApplyFitScale();
        SnapSingleDeviceWidth();
    }

    private void UpdatePeripheralBatteryView(PeripheralBatterySnapshot snapshot)
    {
        _snapshot = snapshot;
        PeripheralBatteryUpdatedText.Text = snapshot.UpdatedAt is { } updatedAt
            ? updatedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture)
            : string.Empty;
        FitHeaderLabels();

        var hasDevices = snapshot.Devices.Count > 0;
        PeripheralBatteryPager.Visibility = hasDevices
            ? Visibility.Visible
            : Visibility.Collapsed;
        Grid.SetRow(PeripheralBatteryStatusText, hasDevices ? 2 : 1);

        var status = BuildStatusText(snapshot);
        PeripheralBatteryStatusText.Text = status;
        PeripheralBatteryStatusText.Visibility = status.Length == 0
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (!TryApplyFitScale())
        {
            UpdatePeripheralBatteryRows();
        }
    }

    private static string BuildStatusText(PeripheralBatterySnapshot snapshot)
    {
        if (snapshot.Devices.Count > 0)
        {
            return snapshot.Status == PeripheralBatteryStatus.Stale && !string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                ? snapshot.ErrorMessage
                : string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
            return snapshot.ErrorMessage;

        return snapshot.Status switch
        {
            PeripheralBatteryStatus.SourceUnavailable => "暂不可用",
            PeripheralBatteryStatus.Stale => "显示上次数据",
            _ => "暂未读到外设电量"
        };
    }

    private void UpdatePeripheralBatteryRows()
    {
        if (PeripheralBatteryList is null)
        {
            return;
        }

        PeripheralBatteryList.Children.Clear();
        _items.Clear();
        _page = Math.Max(_page, 0);

        var snapshot = _snapshot;
        if (snapshot is null || snapshot.Devices.Count == 0)
        {
            if (Math.Abs(MinWidth - DesktopExperienceRules.PeripheralBatteryMinWidth) > 0.5d)
            {
                MinWidth = DesktopExperienceRules.PeripheralBatteryMinWidth;
            }
            LayoutPage();
            return;
        }

        var renderedOpacity = _component is not null
            ? DesktopStyleRules.ResolveRenderedCard(_component, CurrentStyle).BackgroundOpacity
            : WidgetAppearance.BackgroundOpacity;
        var primaryBrush = _component is not null
            ? GetPrimaryTextBrush(_component)
            : WidgetTextBrush;
        var secondaryBrush = _component is not null
            ? GetSecondaryTextBrush(_component, renderedOpacity)
            : WidgetSecondaryTextBrush;

        var scale = _fitScale;
        _itemExtent = DesktopExperienceRules.PeripheralBatteryItemWidth * scale;

        foreach (var device in snapshot.Devices)
        {
            _items.Add(BuildDeviceCell(device, scale, primaryBrush, secondaryBrush));
        }

        LayoutPage();
        SnapSingleDeviceWidth();
    }

    /// <summary>
    /// Pages by whole cells so a ring is never clipped at the right edge when several devices
    /// share a compact frame.
    /// </summary>
    private void LayoutPage()
    {
        if (PeripheralBatteryList is null || PeripheralBatteryPager is null)
        {
            return;
        }

        var count = _items.Count;
        var available = PeripheralBatteryPager.ActualWidth;
        var extent = _itemExtent <= 0d ? DesktopExperienceRules.PeripheralBatteryItemWidth : _itemExtent;

        var perPage = available <= 0d ? Math.Max(1, count) : Math.Max(1, (int)Math.Floor(available / extent));
        var overflow = count > perPage;
        if (overflow && available > 0d)
        {
            var arrowSpan = DesktopExperienceRules.PeripheralBatteryArrowWidth * 2d;
            perPage = Math.Max(1, (int)Math.Floor(Math.Max(available - arrowSpan, extent) / extent));
        }

        var pages = Math.Max(1, (int)Math.Ceiling(count / (double)perPage));
        _page = Math.Clamp(_page, 0, pages - 1);

        PeripheralBatteryList.Children.Clear();
        for (var index = _page * perPage; index < Math.Min(count, (_page + 1) * perPage); index++)
        {
            PeripheralBatteryList.Children.Add(_items[index]);
        }

        var paged = count > perPage;
        PeripheralBatteryPrevButton.Visibility = paged && _page > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        PeripheralBatteryNextButton.Visibility = paged && _page < pages - 1
            ? Visibility.Visible
            : Visibility.Collapsed;
        PeripheralBatteryList.HorizontalAlignment = HorizontalAlignment.Center;
    }

    private static FrameworkElement BuildDeviceCell(
        PeripheralDevice device,
        double scale,
        Brush primaryBrush,
        Brush secondaryBrush)
    {
        const double ringThickness = 4.5d;

        var size = DesktopExperienceRules.PeripheralBatteryRingSize * scale;
        var thickness = ringThickness * scale;
        var percent = device.Percent;

        var ring = new Grid
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = Brushes.Transparent
        };

        ring.Children.Add(new Ellipse
        {
            Width = size,
            Height = size,
            Stroke = secondaryBrush,
            StrokeThickness = thickness,
            Opacity = 0.35d
        });

        if (percent >= 0)
        {
            if (percent >= 100)
            {
                ring.Children.Add(new Ellipse
                {
                    Width = size,
                    Height = size,
                    Stroke = primaryBrush,
                    StrokeThickness = thickness
                });
            }
            else if (percent > 0)
            {
                ring.Children.Add(new Path
                {
                    Data = RingArcGeometry(size, thickness, percent),
                    Stroke = primaryBrush,
                    StrokeThickness = thickness,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                });
            }
        }

        var percentText = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            FontSize = 11d * scale,
            FontWeight = FontWeights.SemiBold,
            Foreground = primaryBrush,
            Text = percent < 0 ? "--" : percent.ToString(CultureInfo.InvariantCulture)
        };
        Typography.SetNumeralAlignment(percentText, FontNumeralAlignment.Tabular);
        ring.Children.Add(percentText);

        var label = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0d, 2.5d * scale, 0d, 0d)
        };
        label.Children.Add(new TextBlock
        {
            Text = KindGlyph(device.Kind),
            FontFamily = StatusGlyphFont,
            FontSize = 9.5d * scale,
            Foreground = secondaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        label.Children.Add(new TextBlock
        {
            Text = PeripheralBatteryClassificationRules.TruncateDisplayName(device.Name, 3),
            FontSize = 9.5d * scale,
            Margin = new Thickness(3d * scale, 0d, 0d, 0d),
            Foreground = secondaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        var cellWidth = (DesktopExperienceRules.PeripheralBatteryItemWidth - 6d) * scale;
        var item = new StackPanel
        {
            Width = cellWidth,
            Margin = new Thickness(3d * scale, 0d, 3d * scale, 0d),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        item.Children.Add(ring);
        item.Children.Add(label);

        var kindText = KindText(device.Kind);
        var tooltip = percent < 0
            ? $"{device.Name}（{kindText}）电量未知"
            : device.Charging
                ? $"{device.Name}（{kindText}）{percent}% 充电中"
                : $"{device.Name}（{kindText}）{percent}%";
        if (device.ConnectionInferred)
            tooltip += $" · {TopBarModuleRules.PeripheralConnectionLabel(device)}";
        item.ToolTip = tooltip;
        AutomationProperties.SetName(item, tooltip);
        return item;
    }

    private static Geometry RingArcGeometry(double size, double thickness, double percent)
    {
        var radius = Math.Max(0.5d, (size - thickness) / 2d);
        var center = size / 2d;
        var sweep = 360d * Math.Clamp(percent, 0d, 100d) / 100d;
        var start = PointOnCircle(center, radius, -90d);
        var end = PointOnCircle(center, radius, -90d + sweep);

        var figure = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(radius, radius),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = sweep > 180d
        });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        return geometry;
    }

    private static Point PointOnCircle(double center, double radius, double degrees)
    {
        var radians = degrees * Math.PI / 180d;
        return new Point(center + (radius * Math.Cos(radians)), center + (radius * Math.Sin(radians)));
    }

    private void PeripheralBatteryHeaderRow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) FitHeaderLabels();
    }

    private void FitHeaderLabels()
    {
        if (PeripheralBatteryHeaderRow.Visibility != Visibility.Visible || PeripheralBatteryHeaderRow.ActualWidth <= 0) return;
        var room = PeripheralBatteryHeaderRow.ActualWidth - PeripheralBatteryRefreshButton.Width;
        var unconstrained = new Size(double.PositiveInfinity, double.PositiveInfinity);
        PeripheralBatteryTitleText.Visibility = Visibility.Visible;
        PeripheralBatteryUpdatedText.Visibility = Visibility.Visible;
        PeripheralBatteryTitleText.Measure(unconstrained);
        PeripheralBatteryUpdatedText.Measure(unconstrained);
        var titleWidth = PeripheralBatteryTitleText.DesiredSize.Width;
        if (room < titleWidth + PeripheralBatteryUpdatedText.DesiredSize.Width)
            PeripheralBatteryUpdatedText.Visibility = Visibility.Collapsed;
        // The single-device card derives its width from the space below this row.
        if (room < titleWidth)
            PeripheralBatteryTitleText.Visibility = Visibility.Hidden;
    }

    private void PeripheralBatteryCard_SizeChanged(object sender, SizeChangedEventArgs e) =>
        _ = TryApplyFitScale();

    private void PeripheralBatteryPager_SizeChanged(object sender, SizeChangedEventArgs e) =>
        LayoutPage();

    private void ApplyFitScale() => _ = TryApplyFitScale();

    private bool TryApplyFitScale()
    {
        if (_applyingFit)
        {
            return false;
        }

        _applyingFit = true;
        try
        {
            var hostWidth = BodySurface?.ActualWidth ?? 0d;
            var hostHeight = BodySurface?.ActualHeight ?? 0d;
            if (hostWidth <= 1d || hostHeight <= 1d)
            {
                return false;
            }

            var headerHeight = PeripheralBatteryHeaderRow?.Visibility == Visibility.Visible
                ? PeripheralBatteryHeaderRow.ActualHeight
                : 0d;
            var deviceCount = _snapshot?.Devices.Count ?? 0;
            var fit = DesktopExperienceRules.CalculatePeripheralBatteryFitScale(
                hostWidth,
                hostHeight,
                headerHeight,
                _density,
                deviceCount);

            if (Math.Abs(fit - _fitScale) < 0.02d)
            {
                return false;
            }

            _fitScale = fit;
            UpdatePeripheralBatteryRows();
            return true;
        }
        finally
        {
            _applyingFit = false;
        }
    }

    private void SnapSingleDeviceWidth()
    {
        var deviceCount = _snapshot?.Devices.Count ?? 0;
        if (deviceCount != 1)
        {
            if (Math.Abs(MinWidth - DesktopExperienceRules.PeripheralBatteryMinWidth) > 0.5d)
            {
                MinWidth = DesktopExperienceRules.PeripheralBatteryMinWidth;
            }
            return;
        }

        if (IsDraggingOrResizing)
        {
            return;
        }

        var padding = GetCardPadding(_density);
        var target = Math.Max(
            DesktopExperienceRules.PeripheralBatteryMinWidth,
            Math.Ceiling(
                _itemExtent
                + DesktopExperienceRules.PeripheralBatteryOuterHorizontalMargin
                + padding.Left
                + padding.Right
                + 1d));

        if (Math.Abs(MinWidth - target) > 0.5d)
        {
            MinWidth = target;
        }
        if (Math.Abs(Width - target) > 3d)
        {
            Width = target;
        }
    }

    private static Thickness GetCardPadding(DesktopInformationDensity density)
    {
        var x = DesktopExperienceRules.GetPeripheralBatteryHorizontalPadding(density);
        var y = DesktopExperienceRules.GetPeripheralBatteryVerticalPadding(density);
        return new Thickness(x, y, x, y);
    }

    private Brush GetPrimaryTextBrush(DesktopComponentState component)
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            return SystemColors.WindowTextBrush;
        }

        var color = component.Appearance.TextColor;
        if (_cachedPrimaryBrush is not null
            && string.Equals(_cachedPrimaryColor, color, StringComparison.OrdinalIgnoreCase))
        {
            return _cachedPrimaryBrush;
        }

        _cachedPrimaryColor = color;
        _cachedPrimaryBrush = CreateFrozenBrush(color, 1d);
        return _cachedPrimaryBrush;
    }

    private Brush GetSecondaryTextBrush(DesktopComponentState component, double renderedBackgroundOpacity)
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            return SystemColors.WindowTextBrush;
        }

        var color = component.Appearance.TextColor;
        var alpha = ColorContrastRules.ResolveSecondaryTextAlpha(renderedBackgroundOpacity);
        if (_cachedSecondaryBrush is not null
            && string.Equals(_cachedSecondaryColor, color, StringComparison.OrdinalIgnoreCase)
            && Math.Abs(_cachedSecondaryAlpha - alpha) < 0.001d)
        {
            return _cachedSecondaryBrush;
        }

        _cachedSecondaryColor = color;
        _cachedSecondaryAlpha = alpha;
        _cachedSecondaryBrush = CreateFrozenBrush(color, alpha);
        return _cachedSecondaryBrush;
    }

    private static SolidColorBrush CreateFrozenBrush(string colorValue, double opacity)
    {
        var color = (Color)ColorConverter.ConvertFromString(colorValue)!;
        color.A = (byte)Math.Round(Math.Clamp(opacity, 0d, 1d) * byte.MaxValue);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void PeripheralBatteryPrev_Click(object sender, RoutedEventArgs e)
    {
        _page = Math.Max(_page - 1, 0);
        LayoutPage();
    }

    private void PeripheralBatteryNext_Click(object sender, RoutedEventArgs e)
    {
        _page++;
        LayoutPage();
    }

    private void PeripheralBatteryRefresh_Click(object sender, RoutedEventArgs e)
    {
        _forcePeripheralBatteryRefresh();
        UpdatePeripheralBatteryView(_readPeripheralBattery());
    }

    private static string KindGlyph(PeripheralDeviceKind kind) => kind switch
    {
        PeripheralDeviceKind.Mouse => "\uE962",
        PeripheralDeviceKind.Headset => "\uE95B",
        PeripheralDeviceKind.Keyboard => "\uE765",
        PeripheralDeviceKind.Gamepad => "\uE7FC",
        PeripheralDeviceKind.Phone => "\uE694",
        _ => "\uE996"
    };

    private static string KindText(PeripheralDeviceKind kind) => kind switch
    {
        PeripheralDeviceKind.Mouse => "鼠标",
        PeripheralDeviceKind.Headset => "耳机",
        PeripheralDeviceKind.Keyboard => "键盘",
        PeripheralDeviceKind.Gamepad => "手柄",
        PeripheralDeviceKind.Phone => "手机",
        _ => "外设"
    };
}
