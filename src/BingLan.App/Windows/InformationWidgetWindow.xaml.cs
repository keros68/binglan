using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Microsoft.Win32;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Grid = System.Windows.Controls.Grid;

namespace BingLan.App.Windows;

public partial class InformationWidgetWindow : WidgetWindowBase
{
    private readonly IPerformanceSamplingService _sampler;
    private readonly WeatherService _weather;
    private readonly bool _usesLegacyAppearance;
    private readonly DesktopComponentKind? _componentKind;
    private readonly bool _subscribesSampler;
    private DesktopExperienceState _experience;
    private readonly DispatcherTimer _ambientTimer;
    private DateTimeOffset? _lastWeatherSuccess;
    private long _lastClockMinuteKey = long.MinValue;
    private bool _weatherInFlight;
    /// <summary>Extra uniform scale the isolated weather card applies on top of FontScale to fit its frame.</summary>
    private double _weatherFitScale = 1d;
    private bool _applyingWeatherFit;
    private bool _systemEventsHooked;
    private AudioSpectrumView? _spectrumView;
    private HwndSource? _spectrumWheelSource;

    public InformationWidgetWindow(
        InformationWidgetState state,
        IPerformanceSamplingService sampler,
        WeatherService weather,
        DesktopExperienceState? experience = null,
        DesktopComponentKind? componentKind = null)
    {
        State = state;
        _sampler = sampler;
        _weather = weather;
        _usesLegacyAppearance = experience is null;
        _componentKind = componentKind;
        _subscribesSampler = componentKind is null or DesktopComponentKind.Performance;
        _experience = experience ?? CreateExperienceFromLegacyAppearance(state);
        InitializeComponent();
        DataContext = state;
        ApplyAppearance(state.Appearance);
        ApplyPlacement(state.Placement, state.IsLocked);
        WidgetCornerRadius = state.CornerRadius;
        ApplyDesktopExperience(_experience);

        if (_subscribesSampler)
        {
            _sampler.Sampled += OnSampled;
        }
        _ambientTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _ambientTimer.Tick += OnAmbientTick;
        if (componentKind is null or DesktopComponentKind.TimeDate)
        {
            IsVisibleChanged += (_, _) =>
            {
                if (!IsLoaded || !State.ShowSeconds) return;
                if (IsVisible) UpdateClock();
                ArmAmbientTimer();
            };
        }
        Closed += (_, _) =>
        {
            if (_subscribesSampler)
            {
                _sampler.Sampled -= OnSampled;
            }
            _ambientTimer.Stop();
            if (_systemEventsHooked)
            {
                _systemEventsHooked = false;
                SystemEvents.TimeChanged -= OnSystemTimeChanged;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            }
            if (_spectrumWheelSource is not null)
            {
                _spectrumWheelSource.RemoveHook(SpectrumWheelForwardHook);
                _spectrumWheelSource = null;
            }
        };

        if (_componentKind == DesktopComponentKind.AudioVisualizer)
        {
            return;
        }

        UpdateClock(force: true);
        UpdatePerformance(new PerformanceSnapshot(0d, 0d, 0d, 0d, DateTimeOffset.Now));
        var cachedWeather = State.HasWeatherLocation
            ? _weather.GetLastSnapshot(
                State.WeatherCity,
                State.WeatherLatitude!.Value,
                State.WeatherLongitude!.Value)
            : null;
        if (cachedWeather is not null)
        {
            UpdateWeatherView(cachedWeather);
        }
        else
        {
            UpdateWeatherView(new WeatherSnapshot(
                State.HasWeatherLocation ? WeatherStatus.Failed : WeatherStatus.NoCity,
                State.WeatherCity.Trim(), null, null, null, null, "", false, null,
                State.HasWeatherLocation ? "等待首次更新" : null));
        }

        Loaded += (_, _) =>
        {
            // 时钟、问候和天气卡片无需启动性能采样。
            if (_componentKind is null or DesktopComponentKind.Performance && !_sampler.IsRunning)
            {
                _sampler.Start();
            }
            if (!_systemEventsHooked)
            {
                _systemEventsHooked = true;
                SystemEvents.TimeChanged += OnSystemTimeChanged;
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
            }
            if (_componentKind == DesktopComponentKind.Weather
                || (_componentKind is null && !_sampler.IsRunning))
            {
                MaybeRefreshWeather(false);
            }
            ArmAmbientTimer();
        };
    }

    public InformationWidgetState State { get; }
    public DesktopComponentKind? ComponentKind => _componentKind;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (_componentKind == DesktopComponentKind.AudioVisualizer && _spectrumWheelSource is null)
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle != 0)
            {
                _spectrumWheelSource = HwndSource.FromHwnd(handle);
                _spectrumWheelSource?.AddHook(SpectrumWheelForwardHook);
            }
        }
    }

    protected override void ApplyEffectiveCardShadow(CardShadow shadow)
    {
        if (_componentKind == DesktopComponentKind.AudioVisualizer)
        {
            base.ApplyEffectiveCardShadow(CardShadow.None);
            return;
        }

        if (_componentKind is DesktopComponentKind.TimeDate or DesktopComponentKind.Greeting
            && (_experience?.GetComponent(_componentKind.Value).Appearance.BackgroundOpacity
                ?? WidgetAppearance.BackgroundOpacity) <= WidgetAppearanceRules.MinimumBackgroundOpacity + 0.005d)
        {
            base.ApplyEffectiveCardShadow(CardShadow.None);
            return;
        }

        base.ApplyEffectiveCardShadow(shadow);
    }

    protected override void OnAppearanceRefreshed()
    {
        if (_experience is not null && Surface is not null)
        {
            ApplyDesktopExperience(_experience);
        }
    }

    private static DesktopExperienceState CreateExperienceFromLegacyAppearance(
        InformationWidgetState state)
    {
        var experience = DesktopExperienceRules.CreateDefault();
        foreach (var kind in new[]
                 {
                     DesktopComponentKind.TimeDate,
                     DesktopComponentKind.Greeting,
                     DesktopComponentKind.Weather,
                     DesktopComponentKind.Performance
                 })
        {
            var component = experience.GetComponent(kind);
            component.Appearance.BackgroundColor = state.Appearance.BackgroundColor;
            component.Appearance.BackgroundOpacity = state.Appearance.BackgroundOpacity;
            component.Appearance.TextColor = state.Appearance.TextColor;
            component.CornerRadius = state.CornerRadius;
        }
        return experience;
    }

    public void ReapplyDesktopExperience() => ApplyDesktopExperience(_experience);

    public void ApplyDesktopExperience(DesktopExperienceState experience)
    {
        DesktopExperienceRules.Normalize(experience);
        _experience = experience;

        KeepHorizontallyCentered = _componentKind is { } centredKind
            && experience.GetComponent(centredKind).KeepHorizontallyCentered;

        if (_componentKind == DesktopComponentKind.AudioVisualizer)
        {
            ApplyAudioSpectrum(experience.GetComponent(DesktopComponentKind.AudioVisualizer));
            return;
        }

        var timeDate = experience.GetComponent(DesktopComponentKind.TimeDate);
        var greeting = experience.GetComponent(DesktopComponentKind.Greeting);
        var performance = experience.GetComponent(DesktopComponentKind.Performance);
        var weather = experience.GetComponent(DesktopComponentKind.Weather);
        var lowChrome = experience.ActivePreset != DesktopLayoutPreset.GlacierWorkbench;
        var isolatedComponent = _componentKind is { } isolatedKind
            ? experience.GetComponent(isolatedKind)
            : null;

        var showTimeDate = timeDate.IsVisible &&
            (_componentKind is null or DesktopComponentKind.TimeDate);
        var showGreeting = greeting.IsVisible &&
            (_componentKind is null or DesktopComponentKind.Greeting);
        var showPerformance = performance.IsVisible &&
            (_componentKind is null or DesktopComponentKind.Performance);
        var showWeather = weather.IsVisible &&
            (_componentKind is null or DesktopComponentKind.Weather);

        ClockPanel.Visibility = showTimeDate || showGreeting
            ? Visibility.Visible
            : Visibility.Collapsed;
        TimeText.Visibility = showTimeDate ? Visibility.Visible : Visibility.Collapsed;
        DateText.Visibility = showTimeDate ? Visibility.Visible : Visibility.Collapsed;
        GreetingText.Visibility = showGreeting ? Visibility.Visible : Visibility.Collapsed;
        PerformanceCard.Visibility = showPerformance
            ? Visibility.Visible
            : Visibility.Collapsed;
        WeatherCard.Visibility = showWeather ? Visibility.Visible : Visibility.Collapsed;

        RenderedCardLook? isolatedRender = null;
        if (isolatedComponent is not null)
        {
            // A chosen font replaces the interface font for all of this card's text.
            if (isolatedComponent.FontFamily is { } fontName)
            {
                FontFamily = InstalledFontCatalog.Create(InstalledFontCatalog.Resolve(fontName));
            }
            else
            {
                ClearValue(FontFamilyProperty);
            }
            MinWidth = 180d;
            MinHeight = isolatedComponent.Kind == DesktopComponentKind.Weather
                ? DesktopExperienceRules.CalculateWeatherMinHeight(weather.FontScale, weather.Density)
                : 72d;
            Title = DesktopExperienceRules.GetComponentName(isolatedComponent.Kind);
            isolatedRender = DesktopStyleRules.ResolveRenderedCard(isolatedComponent, CurrentStyle);
            BodySurface.Background = AccessibilityThemeManager.IsHighContrastEnabled
                ? SystemColors.WindowBrush
                : CardBackingBrush(isolatedRender.BackgroundColor, isolatedRender.BackgroundOpacity, isolatedComponent.Appearance.TextColor);
            ApplyRenderedSurfaceOverrides(isolatedRender);
            ApplyEffectiveCardShadow(isolatedRender.EffectiveShadow);
            WidgetCornerRadius = isolatedComponent.CornerRadius;
        }
        else
        {
            MinWidth = 250d;
            MinHeight = DesktopExperienceRules.CalculateCombinedInformationMinHeight(
                experience,
                State.ClockLayout,
                State.ShowDate);
        }

        var (surfaceBorderBrush, surfaceBorderThickness) = isolatedRender is not null
            ? ResolveSurfaceBorder(isolatedRender.BackgroundColor, isolatedRender.BackgroundOpacity)
            : (WidgetBorderBrush, WidgetBorderThickness);
        Surface.BorderBrush = surfaceBorderBrush;
        Surface.BorderThickness = surfaceBorderThickness;

        ApplyClockLayout(timeDate, greeting, showTimeDate, showGreeting, lowChrome);
        SettingsButton.Foreground = GetComponentTextBrush(isolatedComponent ?? timeDate);

        var isIsolatedPerformance = _componentKind == DesktopComponentKind.Performance;
        var performanceRender = isIsolatedPerformance
            ? null
            : DesktopStyleRules.ResolveRenderedCard(
                _usesLegacyAppearance ? WidgetAppearance : performance.Appearance,
                CurrentStyle);
        var performanceBackingOpacity = isIsolatedPerformance
            ? isolatedRender!.BackgroundOpacity
            : performanceRender!.BackgroundOpacity;
        ApplyTextBrush(
            PerformanceCard,
            GetComponentTextBrush(performance),
            GetComponentSecondaryTextBrush(performance, performanceBackingOpacity));
        PerformanceCard.Background = isIsolatedPerformance
            ? System.Windows.Media.Brushes.Transparent
            : AccessibilityThemeManager.IsHighContrastEnabled
                ? SystemColors.ControlBrush
                : CreateBrush(performanceRender!.BackgroundColor, performanceRender.BackgroundOpacity);
        var (performanceBorderBrush, performanceBorderThickness) = isIsolatedPerformance
            ? (System.Windows.Media.Brushes.Transparent, new Thickness(0))
            : ResolveSurfaceBorder(performanceRender!.BackgroundColor, performanceRender.BackgroundOpacity);
        PerformanceCard.BorderBrush = performanceBorderBrush;
        PerformanceCard.BorderThickness = performanceBorderThickness;
        PerformanceCard.Effect = isIsolatedPerformance
            || AccessibilityThemeManager.IsHighContrastEnabled
            || BodySurface.Effect is not null
            ? null
            : CreateCardShadowEffect(performanceRender!.EffectiveShadow);
        PerformanceCard.CornerRadius = new CornerRadius(performance.CornerRadius);
        PerformanceCard.Padding = GetCardPadding(performance.Density, false);
        CpuValueText.FontSize = 19d * performance.FontScale;
        RamValueText.FontSize = 19d * performance.FontScale;
        UploadValueText.FontSize = 12d * performance.FontScale;
        DownloadValueText.FontSize = 12d * performance.FontScale;
        CpuLabelText.FontSize = 11d * performance.FontScale;
        RamLabelText.FontSize = 11d * performance.FontScale;
        NetworkLabelText.FontSize = 11d * performance.FontScale;
        UploadLabelText.FontSize = 12d * performance.FontScale;
        DownloadLabelText.FontSize = 12d * performance.FontScale;

        WeatherTopLine.Visibility = weather.ShowWeatherTopLine ? Visibility.Visible : Visibility.Collapsed;
        var isIsolatedWeather = _componentKind == DesktopComponentKind.Weather;
        var weatherRender = isIsolatedWeather
            ? null
            : DesktopStyleRules.ResolveRenderedCard(
                _usesLegacyAppearance ? WidgetAppearance : weather.Appearance,
                CurrentStyle);
        var weatherBackingOpacity = isIsolatedWeather
            ? isolatedRender!.BackgroundOpacity
            : weatherRender!.BackgroundOpacity;
        ApplyTextBrush(
            WeatherCard,
            GetComponentTextBrush(weather),
            GetComponentSecondaryTextBrush(weather, weatherBackingOpacity));
        WeatherCard.Background = isIsolatedWeather
            ? System.Windows.Media.Brushes.Transparent
            : AccessibilityThemeManager.IsHighContrastEnabled
                ? SystemColors.ControlBrush
                : CreateBrush(weatherRender!.BackgroundColor, weatherRender.BackgroundOpacity);
        var (weatherBorderBrush, weatherBorderThickness) = isIsolatedWeather
            ? (System.Windows.Media.Brushes.Transparent, new Thickness(0))
            : ResolveSurfaceBorder(weatherRender!.BackgroundColor, weatherRender.BackgroundOpacity);
        WeatherCard.BorderBrush = weatherBorderBrush;
        WeatherCard.BorderThickness = weatherBorderThickness;
        WeatherCard.Effect = isIsolatedWeather
            || AccessibilityThemeManager.IsHighContrastEnabled
            || BodySurface.Effect is not null
            ? null
            : CreateCardShadowEffect(weatherRender!.EffectiveShadow);
        WeatherCard.CornerRadius = new CornerRadius(weather.CornerRadius);
        WeatherCard.Padding = GetCardPadding(weather.Density, true);
        // Alone in its window the card takes the whole frame and the text scales cleanly into it;
        // as one section of the combined card it stays a strip that hugs its own content.
        WeatherCard.VerticalAlignment = isIsolatedWeather
            ? VerticalAlignment.Stretch
            : VerticalAlignment.Top;
        WeatherContent.VerticalAlignment = isIsolatedWeather
            ? VerticalAlignment.Center
            : VerticalAlignment.Top;
        ApplyWeatherFit();
        ApplyWeatherTypography(weather);
        ApplyTileLayout(showTimeDate || showPerformance || showWeather);
        UpdateClock();
        if (IsLoaded && _componentKind is null or DesktopComponentKind.TimeDate)
        {
            ArmAmbientTimer();
        }
        RefreshMinimumSizeFloor();
    }

    private void ApplyAudioSpectrum(DesktopComponentState component)
    {
        ClockPanel.Visibility = Visibility.Collapsed;
        PerformanceCard.Visibility = Visibility.Collapsed;
        WeatherCard.Visibility = Visibility.Collapsed;
        SpectrumHost.Visibility = component.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        SetFollowBottomDock(component.SpectrumFollowsDock);
        SpectrumHost.Margin = component.SpectrumFollowsDock ? new Thickness(12, 8, 12, 2) : new Thickness(12, 8, 12, 8);
        _spectrumView ??= new AudioSpectrumView();
        SpectrumHost.Content = _spectrumView;
        // Bars fade as a whole; the colour itself stays untouched so the theme text colour still
        // decides the hue.
        SpectrumHost.Opacity = component.SpectrumOpacity;
        _spectrumView.SpectrumBrush = GetComponentTextBrush(component);
        _spectrumView.BarWidth = component.SpectrumBarWidth;
        _spectrumView.SpectrumStyle = component.SpectrumStyle;
        _spectrumView.Rainbow = component.SpectrumRainbow;
        _spectrumView.ShowBaseline = component.ShowSpectrumBaseline;
        _spectrumView.BaselineThickness = component.SpectrumBaselineThickness;
        Title = DesktopExperienceRules.GetComponentName(component.Kind);
        MinWidth = 180d;
        MinHeight = 72d;
        ApplySpectrumHitSurface();
        Surface.BorderBrush = Brushes.Transparent;
        Surface.BorderThickness = new Thickness(0);
        WidgetCornerRadius = 0d;
        ApplyEffectiveCardShadow(CardShadow.None);
        SettingsButton.Foreground = _spectrumView.SpectrumBrush;
        RefreshMinimumSizeFloor();
    }

    private void ApplySpectrumHitSurface()
    {
        // A zero-alpha layered window cannot receive pointer input during silence.
        // The unlocked surface keeps the smallest nonzero alpha for dragging; locked gaps pass through.
        BodySurface.Background = IsWidgetLocked
            ? Brushes.Transparent
            : new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    }

    public void SetAudioSpectrumSuspended(bool suspended) => _spectrumView?.SetSuspended(suspended);

    private const int WmMouseWheel = 0x020A;

    private nint SpectrumWheelForwardHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmMouseWheel
            && _componentKind == DesktopComponentKind.AudioVisualizer
            && !IsWidgetLocked
            && !IsDraggingOrResizing
            && TryForwardSpectrumWheelBelow(hwnd, wParam, lParam))
        {
            handled = true;
        }
        return 0;
    }

    /// <summary>
    /// In unlocked audio-spectrum mode, the window keeps a 1/255 alpha drag hit surface across
    /// its full rect, which intercepts mouse-wheel input aimed at overlapping desktop cards
    /// underneath. Forward wheel scrolling directly to the first visible card below in Win32
    /// z-order so neighbouring cards remain scrollable without losing drag/resize on the spectrum.
    /// </summary>
    private bool TryForwardSpectrumWheelBelow(nint self, nint wParam, nint lParam)
    {
        var packed = lParam.ToInt64();
        var x = unchecked((short)(packed & 0xFFFF));
        var y = unchecked((short)((packed >> 16) & 0xFFFF));
        var delta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
        if (delta == 0)
        {
            return false;
        }

        var below = FindTopCardBelow(self, x, y, out var targetHandle);
        if (below is not null && TryScrollCardAtScreenPoint(below, x, y, delta))
        {
            return true;
        }

        return targetHandle != 0
            && DockNativeMethods.PostMessageW(targetHandle, (uint)WmMouseWheel, wParam, lParam);
    }

    private WidgetWindowBase? FindTopCardBelow(nint self, int screenX, int screenY, out nint targetHandle)
    {
        targetHandle = 0;
        var app = System.Windows.Application.Current;
        if (app is null)
        {
            return null;
        }

        var cardsByHandle = new Dictionary<nint, WidgetWindowBase>();
        foreach (Window window in app.Windows)
        {
            if (window is not WidgetWindowBase card
                || ReferenceEquals(card, this)
                || !card.IsVisible
                || card.IsOccludedByExpandedBox)
            {
                continue;
            }

            var handle = card.WindowHandle;
            if (handle != 0)
            {
                cardsByHandle[handle] = card;
            }
        }

        if (cardsByHandle.Count == 0)
        {
            return null;
        }

        for (var candidate = NativeMethods.GetWindow(self, NativeMethods.GwHwndNext);
             candidate != 0;
             candidate = NativeMethods.GetWindow(candidate, NativeMethods.GwHwndNext))
        {
            if (!cardsByHandle.TryGetValue(candidate, out var card))
            {
                continue;
            }

            if (!NativeMethods.IsWindowVisible(candidate)
                || NativeMethods.IsWindowCloaked(candidate)
                || !DockNativeMethods.GetWindowRect(candidate, out var rect)
                || screenX < rect.Left || screenX >= rect.Right
                || screenY < rect.Top || screenY >= rect.Bottom
                || !card.IsScreenPointInsideHitArea(screenX, screenY))
            {
                continue;
            }

            targetHandle = candidate;
            return card;
        }

        return null;
    }

    private static bool TryScrollCardAtScreenPoint(WidgetWindowBase card, int screenX, int screenY, int wheelDelta)
    {
        Point localPoint;
        try
        {
            localPoint = card.PointFromScreen(new Point(screenX, screenY));
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        var hit = VisualTreeHelper.HitTest(card, localPoint)?.VisualHit;
        if (hit is null)
        {
            return false;
        }

        // Dispatch through WPF's PreviewMouseWheel / MouseWheel routing on the hit element first
        // so card-specific handlers (e.g. TodoWidgetWindow drag guards and week-peek handlers)
        // keep full control before falling back to direct ScrollViewer offset adjustment.
        IInputElement? inputTarget = null;
        for (DependencyObject? node = hit; node is not null; node = GetParentObject(node))
        {
            if (node is IInputElement element)
            {
                inputTarget = element;
                break;
            }
        }

        if (inputTarget is not null)
        {
            var previewArgs = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, wheelDelta)
            {
                RoutedEvent = Mouse.PreviewMouseWheelEvent,
                Source = inputTarget
            };
            inputTarget.RaiseEvent(previewArgs);
            if (previewArgs.Handled)
            {
                return true;
            }

            var bubbleArgs = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, wheelDelta)
            {
                RoutedEvent = Mouse.MouseWheelEvent,
                Source = inputTarget
            };
            inputTarget.RaiseEvent(bubbleArgs);
            if (bubbleArgs.Handled)
            {
                return true;
            }
        }

        for (DependencyObject? current = hit; current is not null; current = GetParentObject(current))
        {
            if (current is not ScrollViewer scrollViewer || scrollViewer.ScrollableHeight <= 0d)
            {
                continue;
            }

            var scrollLines = Math.Max(1, SystemParameters.WheelScrollLines);
            var step = scrollViewer.CanContentScroll
                ? (wheelDelta / 120d) * scrollLines
                : (wheelDelta / 120d) * scrollLines * 16d;
            var targetOffset = Math.Clamp(scrollViewer.VerticalOffset - step, 0d, scrollViewer.ScrollableHeight);
            if (Math.Abs(targetOffset - scrollViewer.VerticalOffset) > 0.01d)
            {
                scrollViewer.ScrollToVerticalOffset(targetOffset);
            }
            return true;
        }

        return false;
    }

    private static DependencyObject? GetParentObject(DependencyObject child)
    {
        if (child is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            return VisualTreeHelper.GetParent(child);
        }
        return LogicalTreeHelper.GetParent(child);
    }

    private void ApplyClockLayout(
        DesktopComponentState timeDate,
        DesktopComponentState greeting,
        bool showTimeDate,
        bool showGreeting,
        bool lowChrome)
    {
        var isIsolatedTimeDate = _componentKind == DesktopComponentKind.TimeDate;
        var tiled = ActiveTile is not null;
        var bigClock = _experience.ActivePreset == DesktopLayoutPreset.CenterClock
            && isIsolatedTimeDate
            && !tiled;
        var preset = ClockLayoutRules.CoercePreset(State.ClockLayout);
        var effectiveBackgroundOpacity = isIsolatedTimeDate
            ? DesktopStyleRules.ResolveRenderedCard(timeDate, CurrentStyle).BackgroundOpacity
            : (_usesLegacyAppearance
                ? DesktopStyleRules.ResolveRenderedCard(WidgetAppearance, CurrentStyle).BackgroundOpacity
                : WidgetAppearanceRules.MinimumBackgroundOpacity);
        var spec = ClockLayoutRules.ResolveTypography(
            preset,
            timeDate.FontFamily,
            // A tile has a fixed size, so its text follows the card scale instead.
            tiled ? 1d : timeDate.FontScale,
            timeDate.Appearance.TextColor,
            bigClock,
            lowChrome,
            effectiveBackgroundOpacity,
            State.ClockAlignment);
        var hasCustomFont = !string.IsNullOrWhiteSpace(timeDate.FontFamily);

        ApplyClockElementFont(TimeText, spec.EffectiveTimeFontFamily, hasCustomFont, spec.TimeFontWeightOpenType, allowUiFallback: false);
        ApplyClockElementFont(DateText, spec.EffectiveDateFontFamily, hasCustomFont, spec.DateFontWeightOpenType, allowUiFallback: !hasCustomFont);
        ApplyClockElementFont(TimePeriodText, spec.EffectiveDateFontFamily, hasCustomFont, spec.DateFontWeightOpenType, allowUiFallback: !hasCustomFont);

        // Fit three stacked lines into the same height as the two-line layout.
        var digitScale = State.ShowSeconds && preset == ClockLayoutPreset.VerticalDigits ? 2d / 3d : 1d;
        TimeText.FontSize = spec.TimeFontSize * digitScale;
        DateText.FontSize = spec.DateFontSize;
        TimePeriodText.FontSize = spec.PeriodFontSize;
        if (spec.TimeLineHeight is { } timeLineHeight)
        {
            TimeText.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            TimeText.LineHeight = timeLineHeight * digitScale;
        }
        else
        {
            TimeText.LineStackingStrategy = LineStackingStrategy.MaxHeight;
            TimeText.LineHeight = double.NaN;
        }

        var hasVisibleCardBacking = isIsolatedTimeDate
            && timeDate.Appearance.BackgroundOpacity >= 0.05d;
        var textShadow = hasVisibleCardBacking || AccessibilityThemeManager.IsHighContrastEnabled
            ? null
            : (System.Windows.Media.Effects.Effect)FindResource("NakedTextContrastShadow");
        TimeText.Effect = textShadow;
        DateText.Effect = textShadow;
        TimePeriodText.Effect = textShadow;

        var textAlignment = spec.CenterHorizontally ? TextAlignment.Center : TextAlignment.Left;
        var horizontalAlignment = spec.CenterHorizontally
            ? System.Windows.HorizontalAlignment.Center
            : System.Windows.HorizontalAlignment.Left;
        TimeFitBox.HorizontalAlignment = horizontalAlignment;
        TimeFitBox.Stretch = State.ShowSeconds ? Stretch.Uniform : Stretch.None;
        switch (spec.Arrangement)
        {
            case ClockDateArrangement.MinimalCentered:
                ClockLayoutGrid.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                SetClockGridCell(TimeFitBox, row: 0, rowSpan: 1, column: 0, columnSpan: 2);
                TimeText.TextAlignment = textAlignment;
                TimeText.VerticalAlignment = System.Windows.VerticalAlignment.Top;

                SetClockGridCell(DateMetaPanel, row: 1, rowSpan: 1, column: 0, columnSpan: 2);
                System.Windows.Controls.DockPanel.SetDock(TimePeriodText, System.Windows.Controls.Dock.Left);
                DateMetaPanel.HorizontalAlignment = horizontalAlignment;
                DateMetaPanel.VerticalAlignment = System.Windows.VerticalAlignment.Top;
                DateMetaPanel.Margin = new Thickness(0d, 4d, 0d, 0d);
                DateText.TextAlignment = textAlignment;
                TimePeriodText.TextAlignment = textAlignment;
                break;

            case ClockDateArrangement.DateAboveTime:
                ClockLayoutGrid.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                SetClockGridCell(DateMetaPanel, row: 0, rowSpan: 1, column: 0, columnSpan: 2);
                System.Windows.Controls.DockPanel.SetDock(TimePeriodText, System.Windows.Controls.Dock.Left);
                DateMetaPanel.HorizontalAlignment = horizontalAlignment;
                DateMetaPanel.VerticalAlignment = System.Windows.VerticalAlignment.Top;
                DateMetaPanel.Margin = new Thickness(0d, 0d, 0d, 2d);

                SetClockGridCell(TimeFitBox, row: 1, rowSpan: 1, column: 0, columnSpan: 2);
                TimeText.TextAlignment = textAlignment;
                TimeText.VerticalAlignment = System.Windows.VerticalAlignment.Top;
                DateText.TextAlignment = textAlignment;
                TimePeriodText.TextAlignment = textAlignment;
                break;

            case ClockDateArrangement.VerticalSideBySide:
                ClockLayoutGrid.HorizontalAlignment = horizontalAlignment;
                SetClockGridCell(TimeFitBox, row: 0, rowSpan: 2, column: 0, columnSpan: 1);
                TimeText.TextAlignment = TextAlignment.Center;
                TimeText.VerticalAlignment = System.Windows.VerticalAlignment.Center;

                SetClockGridCell(DateMetaPanel, row: 0, rowSpan: 2, column: 1, columnSpan: 1);
                System.Windows.Controls.DockPanel.SetDock(TimePeriodText, System.Windows.Controls.Dock.Top);
                DateMetaPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                DateMetaPanel.VerticalAlignment = System.Windows.VerticalAlignment.Center;
                DateMetaPanel.Margin = new Thickness(14d, 0d, 0d, 0d);
                DateText.TextAlignment = TextAlignment.Left;
                TimePeriodText.TextAlignment = TextAlignment.Left;
                break;

            default:
                ClockLayoutGrid.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                SetClockGridCell(TimeFitBox, row: 0, rowSpan: 1, column: 0, columnSpan: 2);
                TimeText.TextAlignment = textAlignment;
                TimeText.VerticalAlignment = System.Windows.VerticalAlignment.Top;

                SetClockGridCell(DateMetaPanel, row: 1, rowSpan: 1, column: 0, columnSpan: 2);
                System.Windows.Controls.DockPanel.SetDock(TimePeriodText, System.Windows.Controls.Dock.Top);
                DateMetaPanel.HorizontalAlignment = horizontalAlignment;
                DateMetaPanel.VerticalAlignment = System.Windows.VerticalAlignment.Top;
                DateMetaPanel.Margin = new Thickness(0d);
                DateText.TextAlignment = textAlignment;
                TimePeriodText.TextAlignment = textAlignment;
                break;
        }

        var isolatedGreeting = _componentKind == DesktopComponentKind.Greeting;
        GreetingText.FontSize = (isolatedGreeting ? 34d : 15d) * greeting.FontScale;
        var defaultGreetingWeight = isolatedGreeting ? FontWeights.Light : FontWeights.Normal;
        GreetingText.FontWeight = greeting.FontFamily is { } greetingFontName
            ? InstalledFontCatalog.WeightOf(InstalledFontCatalog.Resolve(greetingFontName), defaultGreetingWeight)
            : defaultGreetingWeight;
        GreetingText.TextAlignment = isolatedGreeting ? TextAlignment.Center : TextAlignment.Left;
        GreetingText.HorizontalAlignment = isolatedGreeting
            ? System.Windows.HorizontalAlignment.Stretch
            : System.Windows.HorizontalAlignment.Left;

        if (isolatedGreeting)
        {
            Grid.SetRowSpan(ClockPanel, 3);
            ClockPanel.VerticalAlignment = System.Windows.VerticalAlignment.Center;
            ClockPanel.Margin = new Thickness(17d, 8d, 17d, 0d);
        }
        else if (isIsolatedTimeDate && (preset != ClockLayoutPreset.Classic || hasVisibleCardBacking || tiled))
        {
            Grid.SetRowSpan(ClockPanel, 3);
            ClockPanel.VerticalAlignment = System.Windows.VerticalAlignment.Center;
            ClockPanel.Margin = new Thickness(18d, 10d, 18d, 10d);
        }
        else
        {
            Grid.SetRowSpan(ClockPanel, isIsolatedTimeDate ? 3 : 1);
            ClockPanel.VerticalAlignment = System.Windows.VerticalAlignment.Top;
            ClockPanel.Margin = new Thickness(17d, 8d, 17d, 0d);
        }

        var primaryBrush = GetComponentTextBrush(timeDate);
        var secondaryBrush = GetComponentSecondaryTextBrush(timeDate, effectiveBackgroundOpacity);
        var dateBrush = spec.DateUsesPrimaryInk ? primaryBrush : secondaryBrush;
        TimeText.Foreground = primaryBrush;
        DateText.Foreground = dateBrush;
        TimePeriodText.Foreground = dateBrush;
        GreetingText.Foreground = GetComponentTextBrush(greeting);

        ClockDivider.Visibility = timeDate.ShowDivider && showTimeDate ? Visibility.Visible : Visibility.Collapsed;
        ClockDivider.Height = timeDate.DividerThickness;
        ClockDivider.RadiusY = timeDate.DividerThickness / 2d;
        ClockDivider.RadiusX = timeDate.DividerThickness / 2d;
        if (primaryBrush is SolidColorBrush { Color: var ink })
        {
            var faded = Color.FromArgb(0, ink.R, ink.G, ink.B);
            ClockDivider.Fill = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(faded, 0d),
                    new(Color.FromArgb(200, ink.R, ink.G, ink.B), 0.5d),
                    new(faded, 1d)
                },
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 0));
        }
    }

    private static void ApplyClockElementFont(
        System.Windows.Controls.TextBlock element,
        string? familyName,
        bool hasUserCustomFont,
        int defaultWeightOpenType,
        bool allowUiFallback)
    {
        var fallbackWeight = FontWeight.FromOpenTypeWeight(defaultWeightOpenType);
        if (string.IsNullOrWhiteSpace(familyName))
        {
            element.ClearValue(System.Windows.Controls.TextBlock.FontFamilyProperty);
            element.FontWeight = fallbackWeight;
            return;
        }

        var resolved = InstalledFontCatalog.Resolve(familyName);
        element.FontFamily = allowUiFallback
            ? InstalledFontCatalog.CreateWithUiFallback(resolved)
            : InstalledFontCatalog.Create(resolved);
        element.FontWeight = hasUserCustomFont
            ? InstalledFontCatalog.WeightOf(resolved, fallbackWeight)
            : fallbackWeight;
    }

    private static void SetClockGridCell(UIElement element, int row, int rowSpan, int column, int columnSpan)
    {
        Grid.SetRow(element, row);
        Grid.SetRowSpan(element, rowSpan);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, columnSpan);
    }

    private Brush GetComponentTextBrush(DesktopComponentState component) =>
        AccessibilityThemeManager.IsHighContrastEnabled
            ? SystemColors.WindowTextBrush
            : _usesLegacyAppearance
                ? WidgetTextBrush
                : CreateBrush(component.Appearance.TextColor, 1d);

    private Brush GetComponentSecondaryTextBrush(
        DesktopComponentState component,
        double renderedBackgroundOpacity) =>
        AccessibilityThemeManager.IsHighContrastEnabled
            ? SystemColors.WindowTextBrush
            : _usesLegacyAppearance
                ? WidgetSecondaryTextBrush
                : CreateBrush(
                    component.Appearance.TextColor,
                    ColorContrastRules.ResolveSecondaryTextAlpha(renderedBackgroundOpacity));

    private static SolidColorBrush CreateBrush(string colorValue, double opacity)
    {
        var color = (Color)ColorConverter.ConvertFromString(colorValue)!;
        color.A = (byte)Math.Round(Math.Clamp(opacity, 0d, 1d) * byte.MaxValue);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void WeatherCard_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ApplyWeatherFit();

    /// <summary>
    /// Scales the isolated weather card's typography uniformly from both its available content width
    /// and height against its reference dimensions (bounded to [0.85, 3.0]) so larger frames grow
    /// proportionally while narrower frames scale down cleanly instead of overflowing prematurely.
    /// </summary>
    private void ApplyWeatherFit()
    {
        if (_applyingWeatherFit || _componentKind != DesktopComponentKind.Weather)
        {
            return;
        }

        _applyingWeatherFit = true;
        try
        {
            var fit = MeasureWeatherFitScale();
            if (Math.Abs(fit - _weatherFitScale) < 0.02d)
            {
                return;
            }

            _weatherFitScale = fit;
            if (_experience?.GetComponent(DesktopComponentKind.Weather) is { } weather)
            {
                ApplyWeatherTypography(weather);
            }
        }
        finally
        {
            _applyingWeatherFit = false;
        }
    }

    private double MeasureWeatherFitScale()
    {
        var hostWidth = BodySurface?.ActualWidth ?? 0d;
        var hostHeight = BodySurface?.ActualHeight ?? 0d;
        if (hostWidth <= 1d || hostHeight <= 1d
            || _experience?.GetComponent(DesktopComponentKind.Weather) is not { } weather)
        {
            return _weatherFitScale;
        }

        // Fixed outer margin and card padding do not shrink with typography fit, so measure the
        // horizontal fit ratio against net content width rather than the outer frame width.
        var fixedHorizontalChrome = DesktopExperienceRules.GetWeatherHorizontalChromeWidth(weather.Density);
        var referenceWidth = DesktopExperienceRules.CalculateWeatherMinWidth(weather.FontScale, weather.Density);
        var referenceContentWidth = Math.Max(1d, referenceWidth - fixedHorizontalChrome);
        var availableContentWidth = Math.Max(1d, hostWidth - fixedHorizontalChrome);
        var referenceHeight = DesktopExperienceRules.CalculateWeatherMinHeight(weather.FontScale, weather.Density);
        return DesktopExperienceRules.CalculateFitScale(
            availableContentWidth,
            referenceContentWidth,
            hostHeight,
            referenceHeight,
            minScale: 0.85d,
            maxScale: 3d);
    }

    private void ApplyWeatherTypography(DesktopComponentState weather)
    {
        var fit = _componentKind == DesktopComponentKind.Weather ? _weatherFitScale : 1d;
        var scale = weather.FontScale * fit;
        // The temperature is already the largest element; letting it grow as fast as the rest
        // squeezes the condition text off the row, so it takes a gentler slope.
        var tempScale = weather.FontScale * (1d + ((fit - 1d) * 0.7d));
        WeatherCityText.FontSize = 15d * scale;
        WeatherTempText.FontSize = 46d * tempScale;
        WeatherIcon.Width = 24d * scale;
        WeatherIcon.Height = 24d * scale;
        WeatherIcon.Margin = new Thickness(0d, 0d, 8d * scale, 0d);
        WeatherConditionText.FontSize = 19d * scale;
        WeatherTempConditionGap.Margin = new Thickness(10d * scale, 0d, 0d, 0d);
        var metaSize = 12d * scale;
        WeatherHighText.FontSize = metaSize;
        WeatherLowText.FontSize = metaSize;
        WeatherHumidityText.FontSize = metaSize;
        WeatherUpdatedText.FontSize = metaSize;
        WeatherStatusText.FontSize = 11d * scale;
        WeatherTopLine.Margin = new Thickness(0d, 0d, 0d, 7d * scale);
        WeatherDetailsPanel.Margin = new Thickness(0d, 2d * scale, 0d, 0d);
        WeatherStatusText.Margin = new Thickness(0d, 1d * scale, 0d, 0d);
        WeatherRefreshButton.Width = 24d * fit;
        WeatherRefreshButton.Height = 22d * fit;
    }

    private static Thickness GetCardPadding(
        DesktopInformationDensity density,
        bool weather) => density switch
        {
            DesktopInformationDensity.Comfortable => weather
                ? new Thickness(14, 10, 14, 10)
                : new Thickness(14, 11, 14, 11),
            DesktopInformationDensity.Compact => weather
                ? new Thickness(9, 5, 9, 5)
                : new Thickness(10, 6, 10, 6),
            _ => weather
                ? new Thickness(12, 7, 12, 7)
                : new Thickness(12, 9, 12, 9)
        };

    private static void ApplyTextBrush(DependencyObject root, Brush primaryBrush, Brush secondaryBrush)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            switch (child)
            {
                case System.Windows.Controls.TextBlock { Tag: "Accent" }:
                    break;
                case System.Windows.Controls.TextBlock { Tag: "Secondary" } secondaryBlock:
                    secondaryBlock.Foreground = secondaryBrush;
                    break;
                case System.Windows.Controls.TextBlock textBlock:
                    textBlock.Foreground = primaryBrush;
                    break;
                case System.Windows.Controls.Control control:
                    control.Foreground = primaryBrush;
                    break;
                case System.Windows.Shapes.Path path:
                    path.Stroke = primaryBrush;
                    break;
            }
            ApplyTextBrush(child, primaryBrush, secondaryBrush);
        }
    }

    protected override void OnLockChanged(bool locked)
    {
        State.IsLocked = locked;
        if (_componentKind == DesktopComponentKind.AudioVisualizer && BodySurface is not null)
        {
            ApplySpectrumHitSurface();
        }
    }

    public void CaptureState()
    {
        if (_componentKind is { } kind)
        {
            var component = _experience.GetComponent(kind);
            CopyPlacementTo(component.Placement);
            component.CornerRadius = WidgetCornerRadius;
        }
        else
        {
            CopyPlacementTo(State.Placement);
            State.CornerRadius = WidgetCornerRadius;
        }
    }

    private void OnSampled(PerformanceSnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded)
            {
                return;
            }
            if (_componentKind is null && !ShowsSeconds)
            {
                UpdateClock(force: false);
            }
            if (_componentKind is null or DesktopComponentKind.Performance)
            {
                UpdatePerformance(snapshot);
            }
            if (_componentKind is null)
            {
                MaybeRefreshWeather(false);
            }
        });
    }

    private void OnAmbientTick(object? sender, EventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }
        var previousMinute = _lastClockMinuteKey;
        if (ShowsSeconds || _componentKind is DesktopComponentKind.TimeDate or DesktopComponentKind.Greeting
            || (_componentKind is null && !_sampler.IsRunning))
        {
            UpdateClock(force: false);
        }
        if (_componentKind == DesktopComponentKind.Weather
            || (_componentKind is null && !_sampler.IsRunning
                && (!ShowsSeconds || previousMinute != _lastClockMinuteKey || _weather.NextRetryAt <= DateTimeOffset.Now)))
        {
            MaybeRefreshWeather(false);
        }
        ArmAmbientTimer();
    }

    private bool ShowsSeconds => State.ShowSeconds && IsVisible
        && (_timeTile?.ShowsSeconds ?? TimeText.Visibility == Visibility.Visible);

    private void ArmAmbientTimer()
    {
        var now = DateTime.Now;
        var nowOffset = DateTimeOffset.Now;
        var delayMs = ClockLayoutRules.NextTickDelay(now, ShowsSeconds).TotalMilliseconds;
        if ((_componentKind is null or DesktopComponentKind.Weather)
            && State.HasWeatherLocation
            && !_weatherInFlight
            && _weather.NextRetryAt is { } retryAt
            && retryAt > nowOffset)
        {
            var retryMs = Math.Clamp((retryAt - nowOffset).TotalMilliseconds + 100d, 1000d, 60_050d);
            delayMs = Math.Min(delayMs, retryMs);
        }
        _ambientTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _ambientTimer.Start();
    }

    private void OnSystemTimeChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            if (_componentKind is null or DesktopComponentKind.TimeDate or DesktopComponentKind.Greeting)
            {
                UpdateClock();
            }
            ArmAmbientTimer();
        });

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            if (_componentKind is null or DesktopComponentKind.TimeDate or DesktopComponentKind.Greeting)
            {
                UpdateClock();
            }
            if (_componentKind is null or DesktopComponentKind.Weather)
            {
                MaybeRefreshWeather(false);
            }
            ArmAmbientTimer();
        });
    }

    private void UpdateClock(bool force = true)
    {
        var now = DateTime.Now;
        var minuteKey = now.Ticks / TimeSpan.TicksPerMinute;
        if (!force && minuteKey == _lastClockMinuteKey)
        {
            if (ShowsSeconds)
            {
                if (_timeTile is not null)
                {
                    _timeTile.Update(now);
                }
                else
                {
                    TimeText.Text = ClockLayoutRules.FormatClockParts(
                        now, State.ClockLayout, State.Use24HourClock, showDate: false, showSeconds: true).TimeText;
                }
            }
            return;
        }
        _lastClockMinuteKey = minuteKey;
        var showTimeDate = (_experience?.GetComponent(DesktopComponentKind.TimeDate).IsVisible ?? true)
            && (_componentKind is null or DesktopComponentKind.TimeDate);
        var parts = ClockLayoutRules.FormatClockParts(
            now,
            State.ClockLayout,
            State.Use24HourClock,
            State.ShowDate,
            State.ShowLunarDate,
            State.ShowSeconds);

        TimeText.Text = parts.TimeText;
        TimeText.Visibility = showTimeDate ? Visibility.Visible : Visibility.Collapsed;

        var showPeriod = showTimeDate && !string.IsNullOrEmpty(parts.PeriodText);
        TimePeriodText.Text = parts.PeriodText ?? string.Empty;
        TimePeriodText.Visibility = showPeriod ? Visibility.Visible : Visibility.Collapsed;

        var showDateText = showTimeDate && State.ShowDate && !string.IsNullOrEmpty(parts.DateText);
        DateText.Text = parts.DateText;
        DateText.Visibility = showDateText ? Visibility.Visible : Visibility.Collapsed;

        TimePeriodText.Margin = showPeriod && showDateText
            ? System.Windows.Controls.DockPanel.GetDock(TimePeriodText) == System.Windows.Controls.Dock.Left
                ? new Thickness(0d, 0d, 8d, 0d)
                : new Thickness(0d, 0d, 0d, 4d)
            : new Thickness(0d);
        DateMetaPanel.Visibility = showPeriod || showDateText
            ? Visibility.Visible
            : Visibility.Collapsed;

        GreetingText.Text = GreetingService.BuildGreeting(now, State.GreetingName, State.ShowTimeOfDayGreeting);
        _timeTile?.Update(now);
    }

    // 数值直接更新，不使用任何动画，天然遵守系统“减少动画”偏好；
    // CPU、RAM、上传、下载常驻可见，不以悬停为可见条件。
    private void UpdatePerformance(PerformanceSnapshot snapshot)
    {
        CpuValueText.Text = PerformanceSamplingRules.FormatPercent(snapshot.CpuPercent);
        RamValueText.Text = PerformanceSamplingRules.FormatPercent(snapshot.MemoryPercent);
        CpuBarScale.ScaleX = PerformanceSamplingRules.ClampPercent(snapshot.CpuPercent) / 100d;
        RamBarScale.ScaleX = PerformanceSamplingRules.ClampPercent(snapshot.MemoryPercent) / 100d;
        UploadValueText.Text = PerformanceSamplingRules.FormatRate(snapshot.UploadBytesPerSecond);
        DownloadValueText.Text = PerformanceSamplingRules.FormatRate(snapshot.DownloadBytesPerSecond);
        OnTilePerformance(snapshot);
    }

    public void RefreshConfiguredValues(bool refreshWeather)
    {
        UpdateClock();
        if (!refreshWeather ||
            (_componentKind is not null and not DesktopComponentKind.Weather))
        {
            return;
        }

        _lastWeatherSuccess = null;
        UpdateWeatherView(new WeatherSnapshot(
            State.HasWeatherLocation ? WeatherStatus.Failed : WeatherStatus.NoCity,
            State.WeatherCity.Trim(), null, null, null, null, "", false, null,
            State.HasWeatherLocation ? "等待首次更新" : null));
        MaybeRefreshWeather(true);
    }

    /// <summary>
    /// Ensures a secondary-monitor weather card triggers its initial automatic refresh even when
    /// the shared performance sampler is already running on another monitor; reuses cached
    /// <see cref="WeatherService"/> data within <see cref="WeatherService.SuccessRefreshInterval"/>.
    /// </summary>
    internal void RefreshWeatherIfNeeded()
    {
        if (_componentKind is null or DesktopComponentKind.Weather)
        {
            MaybeRefreshWeather(false);
        }
    }

    private void WeatherRefresh_Click(object sender, RoutedEventArgs e) => MaybeRefreshWeather(true);

    private void MaybeRefreshWeather(bool manual)
    {
        if (!State.HasWeatherLocation)
        {
            UpdateWeatherView(new WeatherSnapshot(
                WeatherStatus.NoCity, "", null, null, null, null, "", false, null, null));
            return;
        }
        if (_weatherInFlight)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        if (!_weather.ShouldAttemptRefresh(
                now,
                State.WeatherCity,
                State.WeatherLatitude!.Value,
                State.WeatherLongitude!.Value))
        {
            SetWeatherStatusText(_weather.NextRetryAt is { } retryAt
                ? $"上次刷新失败，{retryAt.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture)} 后重试"
                : "上次刷新失败，稍后重试");
            return;
        }
        // 只有成功后才等满刷新间隔；失败后的重试时机由服务的退避决定。
        if (!manual)
        {
            if (!_weather.IsAutomaticRefreshDue(
                    now,
                    State.WeatherCity,
                    State.WeatherLatitude!.Value,
                    State.WeatherLongitude!.Value)
                && _weather.GetLastSnapshot(
                    State.WeatherCity,
                    State.WeatherLatitude!.Value,
                    State.WeatherLongitude!.Value) is { } sharedSnapshot)
            {
                if (sharedSnapshot.Status == WeatherStatus.Fresh)
                {
                    _lastWeatherSuccess = sharedSnapshot.UpdatedAt ?? now;
                }
                UpdateWeatherView(sharedSnapshot);
                return;
            }
            if (_lastWeatherSuccess is { } last &&
                now - last < WeatherService.SuccessRefreshInterval)
            {
                return;
            }
        }

        _weatherInFlight = true;
        SetWeatherStatusText("更新中…");
        _ = RefreshWeatherAsync(manual);
    }

    // 网络请求在线程池上完成，UI 线程只负责展示结果。
    private async Task RefreshWeatherAsync(bool manual)
    {
        var requestedCity = State.WeatherCity;
        var requestedLatitude = State.WeatherLatitude!.Value;
        var requestedLongitude = State.WeatherLongitude!.Value;
        WeatherSnapshot snapshot;
        try
        {
            snapshot = await _weather.RefreshAsync(
                    requestedCity,
                    requestedLatitude,
                    requestedLongitude,
                    forceRefresh: manual,
                    currentTime: DateTimeOffset.Now)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            snapshot = new WeatherSnapshot(
                WeatherStatus.Failed, requestedCity.Trim(),
                null, null, null, null, "", false, null,
                $"刷新异常：{exception.GetType().Name}");
        }

        _ = Dispatcher.InvokeAsync(() =>
        {
            _weatherInFlight = false;
            if (!IsLoaded)
            {
                return;
            }

            var locationIsCurrent =
                string.Equals(State.WeatherCity, requestedCity, StringComparison.Ordinal) &&
                State.WeatherLatitude == requestedLatitude &&
                State.WeatherLongitude == requestedLongitude;
            if (locationIsCurrent)
            {
                if (snapshot.Status == WeatherStatus.Fresh)
                {
                    _lastWeatherSuccess = DateTimeOffset.Now;
                }
                UpdateWeatherView(snapshot);
            }
            else
            {
                MaybeRefreshWeather(true);
            }
        });
    }

    private void UpdateWeatherView(WeatherSnapshot snapshot)
    {
        OnTileWeather(snapshot);
        WeatherIcon.Kind = WeatherIconRules.FromCondition(snapshot.Condition, snapshot.IsDay);
        if (snapshot.Status == WeatherStatus.NoCity)
        {
            WeatherCityText.Text = "未设置城市";
            WeatherTempText.Text = "--";
            WeatherConditionText.Text = "";
            WeatherHighText.Text = "";
            WeatherLowText.Text = "";
            WeatherHumidityText.Text = "";
            WeatherDetailsPanel.Visibility = Visibility.Collapsed;
            WeatherUpdatedText.Text = "";
            SetWeatherStatusText("");
            return;
        }

        WeatherDetailsPanel.Visibility = Visibility.Visible;

        // "黑河 · 黑龙江 · 中国" reads as just "黑河"; the full place is in the tooltip.
        WeatherCityText.Text = WeatherSnapshot.CompactLocation(snapshot.City);
        WeatherCityText.ToolTip = snapshot.City;
        WeatherTempText.Text = snapshot.TemperatureCelsius is { } temperature
            ? $"{temperature:0.#}°"
            : "--";
        WeatherConditionText.Text = snapshot.Condition;
        var high = snapshot.DailyHighCelsius is { } h ? $"{h:0.#}°" : "--";
        var low = snapshot.DailyLowCelsius is { } l ? $"{l:0.#}°" : "--";
        var humidity = snapshot.HumidityPercent is { } value ? $"{value}%" : "--";
        WeatherHighText.Text = $"最高 {high}";
        WeatherLowText.Text = $"最低 {low}";
        WeatherHumidityText.Text = $"湿度 {humidity}";
        WeatherUpdatedText.Text = snapshot.UpdatedAt is { } updatedAt
            ? $"更新于 {updatedAt.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture)}"
            : "";
        SetWeatherStatusText(snapshot.Status switch
        {
            WeatherStatus.Fresh => "",
            WeatherStatus.CachedFallback => $"刷新失败（{snapshot.ErrorMessage}），显示缓存数据",
            WeatherStatus.Failed => $"刷新失败：{snapshot.ErrorMessage}",
            _ => ""
        });
    }

    private void SetWeatherStatusText(string text)
    {
        WeatherStatusText.Text = text;
        WeatherStatusText.Visibility = string.IsNullOrEmpty(text)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }
}
