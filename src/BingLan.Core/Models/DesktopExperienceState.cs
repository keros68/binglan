using System.Text.Json;
using System.Text.Json.Serialization;

namespace BingLan.Core.Models;

public enum DesktopLayoutPreset
{
    QuietInformation,
    GlacierWorkbench,
    TransparentApple,
    CenterClock,

    /// <summary>"晴雪"：右侧一列卡片，见 <see cref="SnowLayoutRules"/>。保存为数字，新预设只能追加在末尾。</summary>
    Snow
}

public enum DesktopComponentKind
{
    TimeDate,
    Greeting,
    Weather,
    Performance,
    Todo,
    AudioVisualizer,
    QuickLaunch,

    /// <summary>The battery levels of the Bluetooth/HID peripherals Windows reports.</summary>
    PeripheralBattery,

    /// <summary>Countdown, pomodoro cycle and repeating reminders, one standalone card.</summary>
    FocusAssistant,

    /// <summary>The overview card's apps kept on the desktop as a large icon board.</summary>
    ResidentLauncher
}

public enum DesktopInformationDensity
{
    Comfortable,
    Standard,
    Compact
}

public enum AudioSpectrumStyle
{
    Bars = 0,
    Mirror = 1,
    Curve = 2
}

public sealed class DesktopComponentState
{
    private double _fontScale = 1d;
    private double _cornerRadius = WidgetAppearanceRules.DefaultCornerRadius;
    private double _spectrumBarWidth = DesktopExperienceRules.DefaultSpectrumBarWidth;
    private AudioSpectrumStyle _spectrumStyle = AudioSpectrumStyle.Bars;
    private double _spectrumBaselineThickness = DesktopExperienceRules.DefaultSpectrumBaselineThickness;
    private double _spectrumOpacity = DesktopExperienceRules.DefaultSpectrumOpacity;

    public DesktopComponentKind Kind { get; set; }
    public bool IsVisible { get; set; } = true;
    /// <summary>Personal choice to show this card together with the same information in the top bar.</summary>
    public bool ShowAlongsideTopBar { get; set; }
    public bool IsLocked { get; set; }

    /// <summary>For the time card: a thin line under the date that fades out at both ends.</summary>
    public bool ShowDivider { get; set; }

    private double _dividerThickness = 2d;

    /// <summary>How thick that line is, from 1 to 6 DIPs.</summary>
    public double DividerThickness
    {
        get => _dividerThickness;
        set => _dividerThickness = double.IsFinite(value) ? Math.Clamp(value, 1d, 6d) : 2d;
    }

    /// <summary>For the weather card: the thin line above the city.</summary>
    public bool ShowWeatherTopLine { get; set; } = true;

    /// <summary>For the peripheral battery card: its title row with the refresh button.</summary>
    public bool ShowPeripheralBatteryHeader { get; set; } = true;

    /// <summary>Keeps the card in the horizontal middle of its screen.</summary>
    public bool KeepHorizontallyCentered { get; set; }

    public DesktopInformationDensity Density { get; set; } = DesktopInformationDensity.Standard;
    public WindowPlacement Placement { get; set; } = new();
    public WidgetAppearanceState Appearance { get; set; } = new();

    /// <summary>The font of the card's text; null keeps the app's interface font.</summary>
    public string? FontFamily { get; set; }

    public double FontScale
    {
        get => _fontScale;
        set => _fontScale = DesktopExperienceRules.CoerceFontScale(value);
    }

    public double CornerRadius
    {
        get => _cornerRadius;
        set => _cornerRadius = WidgetAppearanceRules.CoerceCornerRadius(value);
    }

    /// <summary>Audio spectrum column width as a fraction of its frequency band's slot.</summary>
    public double SpectrumBarWidth
    {
        get => _spectrumBarWidth;
        set => _spectrumBarWidth = DesktopExperienceRules.CoerceSpectrumBarWidth(value);
    }

    public AudioSpectrumStyle SpectrumStyle
    {
        get => _spectrumStyle;
        set => _spectrumStyle = DesktopExperienceRules.CoerceSpectrumStyle(value);
    }

    /// <summary>The resting line of the bar styles; the curve style has none.</summary>
    public bool ShowSpectrumBaseline { get; set; } = true;

    /// <summary>Draws the spectrum in rainbow colours across its width instead of the card's text colour.</summary>
    public bool SpectrumRainbow { get; set; }

    /// <summary>Temporarily align this screen's spectrum with its bottom Dock. Local layout only.</summary>
    public bool SpectrumFollowsDock { get; set; }

    /// <summary>How thick that line is, from 1 to 6 DIPs.</summary>
    public double SpectrumBaselineThickness
    {
        get => _spectrumBaselineThickness;
        set => _spectrumBaselineThickness = DesktopExperienceRules.CoerceSpectrumBaselineThickness(value);
    }

    /// <summary>How strongly the bars show, from 0.15 to 1; silent gaps stay fully transparent.</summary>
    public double SpectrumOpacity
    {
        get => _spectrumOpacity;
        set => _spectrumOpacity = DesktopExperienceRules.CoerceSpectrumOpacity(value);
    }

    /// <summary>The grid size of a tile card; null keeps the free size the card had before tiles.</summary>
    public CardTile? Tile { get; set; }

    /// <summary>Which layout the card uses at its tile; see <see cref="CardTileRules.StyleCount"/>.</summary>
    public int TileStyle { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class DesktopExperienceState
{
    private double _cardScale = CardTileRules.DefaultCardScale;

    public DesktopLayoutPreset ActivePreset { get; set; } =
        DesktopLayoutPreset.QuietInformation;
    public List<DesktopComponentState> Components { get; set; } =
        DesktopExperienceRules.CreateDefaultComponents();

    /// <summary>
    /// Size of tile cards on this screen relative to Windows display scaling (0.75–1.5, default 1).
    /// Machine-local: not part of a theme.
    /// </summary>
    public double CardScale
    {
        get => _cardScale;
        set => _cardScale = CardTileRules.CoerceCardScale(value);
    }

    /// <summary>The cards as they were before the snow layout; null while another layout is in use.</summary>
    public List<SnowRestoreEntry>? BeforeSnow { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public DesktopComponentState GetComponent(DesktopComponentKind kind) =>
        Components.First(component => component.Kind == kind);
}

public static class DesktopExperienceRules
{
    public const double MinimumFontScale = 0.7d;
    public const double MaximumFontScale = 2d;
    public const double DefaultSpectrumBarWidth = 0.4d;
    public const double MinimumSpectrumBarWidth = 0.25d;
    public const double MaximumSpectrumBarWidth = 0.8d;
    public const double DefaultSpectrumBaselineThickness = 1.25d;
    public const double MinimumSpectrumBaselineThickness = 1d;
    public const double MaximumSpectrumBaselineThickness = 6d;
    public const double DefaultSpectrumOpacity = 1d;
    public const double MinimumSpectrumOpacity = 0.15d;
    public const double MaximumSpectrumOpacity = 1d;
    public const double PresetColumnGap = 12d;
    public const double DefaultWeatherCardHeight = 137d;
    public const double DefaultPerformanceCardHeight = 86d;
    public const double DefaultPeripheralBatteryCardHeight = 128d;
    public const double DefaultFocusAssistantCardHeight = 196d;
    /// <summary>Right of the default card column and file box, so turning it on covers neither.</summary>
    public const double DefaultResidentLauncherLeft = 960d;
    public const double DefaultResidentLauncherWidth = 760d;
    public const double DefaultResidentLauncherHeight = 470d;
    public const double ResidentLauncherMinWidth = 240d;
    public const double ResidentLauncherMinHeight = 160d;

    /// <summary>Ring diameter of the focus card's dial.</summary>
    public const double FocusAssistantRingSize = 96d;

    /// <summary>Diameter of one battery ring in the peripheral battery card at scale 1.0.</summary>
    public const double PeripheralBatteryRingSize = 44d;

    /// <summary>Total width of one peripheral battery cell (44 DIP ring slot + 3 DIP side margins) at scale 1.0.</summary>
    public const double PeripheralBatteryItemWidth = 50d;

    /// <summary>Width of one paging arrow button on each side while devices span multiple pages.</summary>
    public const double PeripheralBatteryArrowWidth = 16d;

    /// <summary>Outer vertical margin reserved around the peripheral battery card (2 DIP top + 2 DIP bottom).</summary>
    public const double PeripheralBatteryOuterVerticalMargin = 4d;

    /// <summary>Outer horizontal margin reserved around the peripheral battery card (2 DIP left + 2 DIP right).</summary>
    public const double PeripheralBatteryOuterHorizontalMargin = 4d;

    public const double PeripheralBatteryMinFitScale = 0.85d;
    public const double PeripheralBatteryMaxFitScale = 3.4d;
    public const double PeripheralBatteryMinWidth = 72d;

    public static IReadOnlyList<DesktopComponentKind> ComponentOrder { get; } =
    [
        DesktopComponentKind.TimeDate,
        DesktopComponentKind.Greeting,
        DesktopComponentKind.Weather,
        DesktopComponentKind.Performance,
        DesktopComponentKind.Todo,
        DesktopComponentKind.AudioVisualizer,
        DesktopComponentKind.QuickLaunch,
        DesktopComponentKind.PeripheralBattery,
        DesktopComponentKind.FocusAssistant,
        DesktopComponentKind.ResidentLauncher
    ];

    public static DesktopExperienceState CreateDefault() => new()
    {
        Components = CreateDefaultComponents()
    };

    public static List<DesktopComponentState> CreateDefaultComponents() =>
        ComponentOrder.Select(CreateDefaultComponent).ToList();

    public static DesktopComponentState CreateDefaultComponent(DesktopComponentKind kind)
    {
        var state = new DesktopComponentState
        {
            Kind = kind,
            IsVisible = kind is not DesktopComponentKind.AudioVisualizer and
                not DesktopComponentKind.QuickLaunch and
                not DesktopComponentKind.PeripheralBattery and
                not DesktopComponentKind.FocusAssistant and
                not DesktopComponentKind.ResidentLauncher,
            Placement = kind switch
            {
                DesktopComponentKind.TimeDate => Placement(92, 92, 328, 166),
                DesktopComponentKind.Greeting => Placement(536, 856, 900, 115),
                DesktopComponentKind.Weather => Placement(92, 270, 328, DefaultWeatherCardHeight),
                DesktopComponentKind.Performance => Placement(92, 419, 328, DefaultPerformanceCardHeight),
                DesktopComponentKind.Todo => Placement(92, 517, 328, 300),
                DesktopComponentKind.AudioVisualizer => Placement(536, 720, 520, 96),
                DesktopComponentKind.QuickLaunch => Placement(92, 829, 328, 72),
                DesktopComponentKind.PeripheralBattery =>
                    Placement(536, 517, 328, DefaultPeripheralBatteryCardHeight),
                DesktopComponentKind.FocusAssistant =>
                    Placement(536, 270, 328, DefaultFocusAssistantCardHeight),
                DesktopComponentKind.ResidentLauncher =>
                    Placement(DefaultResidentLauncherLeft, 92, DefaultResidentLauncherWidth, DefaultResidentLauncherHeight),
                _ => new WindowPlacement()
            }
        };
        if (kind == DesktopComponentKind.Greeting)
        {
            state.Appearance.BackgroundOpacity = WidgetAppearanceRules.MinimumBackgroundOpacity;
            state.Appearance.HeaderOpacity = 0d;
            state.CornerRadius = 0d;
            state.Appearance.TextColor = "#FFFFFF";
        }
        else if (kind == DesktopComponentKind.ResidentLauncher)
        {
            var look = DesktopStyleRules.ComponentLook(kind, new DesktopStyleState(), 0d);
            state.Appearance.BackgroundColor = look.BackgroundColor;
            state.Appearance.BackgroundOpacity = look.BackgroundOpacity;
            state.Appearance.TextColor = look.TextColor;
            state.CornerRadius = 22d;
        }
        return state;
    }

    public static void Normalize(DesktopExperienceState state)
    {
        if (!Enum.IsDefined(state.ActivePreset))
        {
            state.ActivePreset = DesktopLayoutPreset.QuietInformation;
        }

        state.Components ??= [];
        foreach (var kind in ComponentOrder)
        {
            var component = state.Components.FirstOrDefault(candidate => candidate.Kind == kind);
            if (component is null)
            {
                state.Components.Add(CreateDefaultComponent(kind));
                continue;
            }

            component.Appearance ??= new WidgetAppearanceState();
            component.FontFamily = string.IsNullOrWhiteSpace(component.FontFamily)
                ? null
                : WidgetAppearanceRules.CoerceTitleFontFamily(component.FontFamily);
            component.Placement ??= CreateDefaultComponent(kind).Placement;
            component.FontScale = CoerceFontScale(component.FontScale);
            component.CornerRadius = WidgetAppearanceRules.CoerceCornerRadius(
                component.CornerRadius);
            component.Appearance.BackgroundColor =
                WidgetAppearanceRules.CoerceBackgroundColor(component.Appearance.BackgroundColor);
            component.Appearance.BackgroundOpacity =
                WidgetAppearanceRules.CoerceBackgroundOpacity(component.Appearance.BackgroundOpacity);
            component.Appearance.HeaderColor =
                WidgetAppearanceRules.CoerceHeaderColor(component.Appearance.HeaderColor);
            component.Appearance.HeaderOpacity =
                WidgetAppearanceRules.CoerceHeaderOpacity(component.Appearance.HeaderOpacity);
            component.Appearance.TextColor =
                WidgetAppearanceRules.CoerceTextColor(component.Appearance.TextColor);
            component.Appearance.TitleFontFamily =
                WidgetAppearanceRules.CoerceTitleFontFamily(component.Appearance.TitleFontFamily);
            if (!Enum.IsDefined(component.Density))
            {
                component.Density = DesktopInformationDensity.Standard;
            }
            CardTileRules.Normalize(component);
        }

        state.Components = ComponentOrder
            .Select(kind => state.Components.First(component => component.Kind == kind))
            .Concat(state.Components.Where(component => !ComponentOrder.Contains(component.Kind)))
            .ToList();
    }

    public static double CoerceFontScale(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return 1d;
        }
        return Math.Clamp(value, MinimumFontScale, MaximumFontScale);
    }

    public static double CoerceSpectrumBarWidth(double value) => double.IsFinite(value)
        ? Math.Clamp(value, MinimumSpectrumBarWidth, MaximumSpectrumBarWidth)
        : DefaultSpectrumBarWidth;

    public static double CoerceSpectrumBaselineThickness(double value) => double.IsFinite(value)
        ? Math.Clamp(value, MinimumSpectrumBaselineThickness, MaximumSpectrumBaselineThickness)
        : DefaultSpectrumBaselineThickness;

    public static double CoerceSpectrumOpacity(double value) => double.IsFinite(value)
        ? Math.Clamp(value, MinimumSpectrumOpacity, MaximumSpectrumOpacity)
        : DefaultSpectrumOpacity;

    public static AudioSpectrumStyle CoerceSpectrumStyle(AudioSpectrumStyle value) =>
        Enum.IsDefined(value) ? value : AudioSpectrumStyle.Bars;

    /// <summary>
    /// Evaluates whether the current foreground window constitutes an opaque true full-screen
    /// surface (global spectrum suspend) and/or an opaque full-monitor occluder (per-monitor
    /// spectrum suspend). Transparent, click-through, tool, and translucent layered windows that
    /// directly cover a monitor are excluded from both flags so desktop-layer spectrum bars
    /// visible behind overlays are not blanked, while transient dialogs/popups over an underlying
    /// game-like full-screen surface remain suspended.
    /// </summary>
    public static (bool OpaqueTrueFullScreen, bool OpaqueMonitorOccluded) ResolveForegroundOpaqueFullScreenState(
        bool directFullScreen,
        bool directTrueFullScreen,
        bool gameLikeFullScreen,
        bool foregroundIsOpaque)
    {
        var foregroundIsDirectOpaque = directFullScreen && foregroundIsOpaque;
        var opaqueGameLikeFullScreen = gameLikeFullScreen && (!directFullScreen || foregroundIsDirectOpaque);
        var opaqueTrueFullScreen = (directTrueFullScreen && foregroundIsDirectOpaque) || opaqueGameLikeFullScreen;
        var opaqueMonitorOccluded = foregroundIsDirectOpaque || opaqueGameLikeFullScreen;
        return (opaqueTrueFullScreen, opaqueMonitorOccluded);
    }

    /// <summary>
    /// Decides whether an audio spectrum card hosted on <paramref name="spectrumMonitorHandle"/>
    /// should suspend audio capture and rendering.
    /// Manual game mode and any foreground opaque true full-screen surface suspend all spectrum
    /// windows globally to protect full-screen frame pacing; otherwise only a spectrum whose own
    /// monitor is covered by an opaque full-monitor window (including an opaque maximized app when
    /// the taskbar is hidden) or an unobstructed visible full-screen surface suspends. A maximized
    /// app on a different monitor, or a transparent/tool/translucent full-screen overlay, never
    /// blanks a spectrum on this monitor.
    /// </summary>
    public static bool ShouldSuspendAudioSpectrum(
        bool gameModeActive,
        bool opaqueTrueFullScreenInFront,
        nint spectrumMonitorHandle,
        nint opaqueOccludedMonitorHandle,
        bool monitorHasVisibleFullScreen = false) =>
        gameModeActive
        || opaqueTrueFullScreenInFront
        || (spectrumMonitorHandle != 0
            && (opaqueOccludedMonitorHandle == spectrumMonitorHandle || monitorHasVisibleFullScreen));

    /// <summary>
    /// Determines whether a window covering a monitor is guaranteed to be an opaque occluder of
    /// desktop-layer cards beneath it. Hidden, cloaked, tool/click-through overlay windows, and
    /// translucent or per-pixel-alpha layered windows are not treated as opaque occluders.
    /// </summary>
    public static bool IsOpaqueOccludingWindowStyle(
        bool isVisible,
        bool isCloaked,
        bool isToolOrTransparent,
        bool isLayered,
        bool hasLayeredAttributes,
        bool usesColorKey,
        bool usesAlpha,
        byte layeredAlpha)
    {
        if (!isVisible || isCloaked || isToolOrTransparent)
        {
            return false;
        }

        if (!isLayered)
        {
            return true;
        }

        return hasLayeredAttributes && !usesColorKey && usesAlpha && layeredAlpha == byte.MaxValue;
    }

    /// <summary>
    /// Computes a uniform frame-adaptive scale factor from both available width and height
    /// against reference card dimensions, taking the tighter axis (<see cref="Math.Min(double, double)"/>)
    /// clamped to [<paramref name="minScale"/>, <paramref name="maxScale"/>] so taller-and-wider
    /// frames grow proportionally while narrow or short frames scale down symmetrically. Returns
    /// <c>1.0</c> clamped to [<paramref name="minScale"/>, <paramref name="maxScale"/>] when
    /// dimension inputs are non-finite or non-positive, or <c>1.0</c> when the scale bounds
    /// themselves are invalid.
    /// </summary>
    public static double CalculateFitScale(
        double availableWidth,
        double referenceWidth,
        double availableHeight,
        double referenceHeight,
        double minScale = 0.85d,
        double maxScale = 3d)
    {
        if (!double.IsFinite(minScale) || !double.IsFinite(maxScale)
            || minScale <= 0d || maxScale <= 0d || minScale > maxScale)
        {
            return 1d;
        }

        var fallback = Math.Clamp(1d, minScale, maxScale);
        if (!double.IsFinite(availableWidth) || !double.IsFinite(referenceWidth)
            || !double.IsFinite(availableHeight) || !double.IsFinite(referenceHeight)
            || availableWidth <= 0d || referenceWidth <= 0d
            || availableHeight <= 0d || referenceHeight <= 0d)
        {
            return fallback;
        }

        var widthRatio = availableWidth / referenceWidth;
        var heightRatio = availableHeight / referenceHeight;
        var ratio = Math.Min(widthRatio, heightRatio);
        return double.IsFinite(ratio)
            ? Math.Clamp(ratio, minScale, maxScale)
            : fallback;
    }

    private const double WeatherOuterHorizontalMargin = 20d;
    private const double WeatherBaseContentWidth = 236d;
    private const double WeatherSymmetricOuterVerticalMargin = 16d;
    private const double WeatherRuleHeight = 8d;
    private const double WeatherRefreshButtonHeight = 22d;
    private const double WeatherDetailsTopMargin = 2d;
    private const double PerformanceOuterVerticalMargin = 10d;
    private const double TypographicLineHeightFactor = 1.28d;

    public static double GetWeatherHorizontalPadding(DesktopInformationDensity density) => density switch
    {
        DesktopInformationDensity.Comfortable => 28d,
        DesktopInformationDensity.Compact => 18d,
        _ => 24d
    };

    /// <summary>
    /// Fixed horizontal margin and card padding (DIP) that do not scale with typography fit.
    /// </summary>
    public static double GetWeatherHorizontalChromeWidth(DesktopInformationDensity density) =>
        WeatherOuterHorizontalMargin + GetWeatherHorizontalPadding(density);

    /// <summary>
    /// Computes the reference DIP width needed by an isolated weather card at its configured font
    /// scale and density so frame-adaptive scaling stays bounded horizontally on narrow frames.
    /// </summary>
    public static double CalculateWeatherMinWidth(
        double fontScale,
        DesktopInformationDensity density = DesktopInformationDensity.Standard)
    {
        var scale = CoerceFontScale(fontScale);
        return Math.Ceiling(
            GetWeatherHorizontalChromeWidth(density)
            + (WeatherBaseContentWidth * scale));
    }

    public static double GetWeatherVerticalPadding(DesktopInformationDensity density) => density switch
    {
        DesktopInformationDensity.Comfortable => 20d,
        DesktopInformationDensity.Compact => 10d,
        _ => 14d
    };

    public static double GetPerformanceVerticalPadding(DesktopInformationDensity density) => density switch
    {
        DesktopInformationDensity.Comfortable => 22d,
        DesktopInformationDensity.Compact => 12d,
        _ => 18d
    };

    /// <summary>
    /// Computes the minimum DIP height needed by an isolated weather card from its font scale
    /// and density so the bottom detail row stays unclipped with balanced top and bottom breathing room.
    /// </summary>
    /// <remarks>
    /// Known upper bound: row heights are estimated from fixed font sizes multiplied by
    /// <see cref="TypographicLineHeightFactor"/> (1.28) without measuring user-selected custom
    /// fonts, so typefaces with unusually tall ascenders, descenders, or line spacing can exceed
    /// this estimate. Upgrade condition: replace the fixed-factor estimate with measurement of the
    /// actual rendered card content height if custom fonts cause clipping or visibly uneven vertical
    /// breathing room on the weather card.
    /// </remarks>
    public static double CalculateWeatherMinHeight(
        double fontScale,
        DesktopInformationDensity density = DesktopInformationDensity.Standard)
    {
        var scale = CoerceFontScale(fontScale);
        var headerRow = Math.Max(WeatherRefreshButtonHeight, 15d * scale * TypographicLineHeightFactor);
        var temperatureRow = 46d * scale * TypographicLineHeightFactor;
        var detailsRow = WeatherDetailsTopMargin + 12d * scale * TypographicLineHeightFactor;
        var contentHeight = WeatherSymmetricOuterVerticalMargin
            + GetWeatherVerticalPadding(density)
            + WeatherRuleHeight
            + headerRow
            + temperatureRow
            + detailsRow;
        return Math.Ceiling(contentHeight);
    }

    public static double GetPeripheralBatteryVerticalPadding(DesktopInformationDensity density) => density switch
    {
        DesktopInformationDensity.Compact => 4d,
        _ => 6d
    };

    public static double GetPeripheralBatteryHorizontalPadding(DesktopInformationDensity density) => 4d;

    /// <summary>
    /// Lowest DIP height the peripheral battery card stays readable at: the ring row plus its
    /// label, with the title row included only while enabled.
    /// </summary>
    public static double CalculatePeripheralBatteryMinHeight(
        double fontScale,
        DesktopInformationDensity density = DesktopInformationDensity.Standard,
        bool showHeader = true)
    {
        var scale = CoerceFontScale(fontScale);
        var padding = GetPeripheralBatteryVerticalPadding(density);
        var header = showHeader ? 21d * scale : 0d;
        var ring = PeripheralBatteryRingSize * Math.Clamp(scale, 0.85d, 1.6d);
        return Math.Ceiling(
            PeripheralBatteryOuterVerticalMargin
            + (padding * 2d)
            + header
            + 2d
            + ring
            + (15d * scale));
    }

    /// <summary>
    /// Computes the adaptive scale factor for the standalone peripheral battery card from BOTH
    /// available width and height via <see cref="CalculateFitScale"/> (bounded to
    /// [<see cref="PeripheralBatteryMinFitScale"/>, <see cref="PeripheralBatteryMaxFitScale"/>]),
    /// reserving paging arrow width when multiple devices require more than one page.
    /// </summary>
    public static double CalculatePeripheralBatteryFitScale(
        double hostWidth,
        double hostHeight,
        double headerHeight,
        DesktopInformationDensity density,
        int deviceCount)
    {
        if (!double.IsFinite(hostWidth) || !double.IsFinite(hostHeight)
            || hostWidth <= 1d || hostHeight <= 1d)
        {
            return 1d;
        }

        var horizontalPadding = GetPeripheralBatteryHorizontalPadding(density) * 2d;
        var verticalPadding = GetPeripheralBatteryVerticalPadding(density) * 2d;
        var safeHeader = double.IsFinite(headerHeight) && headerHeight > 0d ? headerHeight : 0d;
        var availableWidth = hostWidth - PeripheralBatteryOuterHorizontalMargin - horizontalPadding;
        var availableHeight = hostHeight - PeripheralBatteryOuterVerticalMargin - verticalPadding - safeHeader - 2d;
        if (availableWidth <= 0d || availableHeight <= 0d)
        {
            return PeripheralBatteryMinFitScale;
        }

        const double unitHeight = PeripheralBatteryRingSize + 15d;
        var scale = CalculateFitScale(
            availableWidth,
            PeripheralBatteryItemWidth,
            availableHeight,
            unitHeight,
            PeripheralBatteryMinFitScale,
            PeripheralBatteryMaxFitScale);

        if (deviceCount > 1 && availableWidth < (deviceCount * PeripheralBatteryItemWidth * scale))
        {
            var pagedWidth = Math.Max(1d, availableWidth - (PeripheralBatteryArrowWidth * 2d));
            scale = CalculateFitScale(
                pagedWidth,
                PeripheralBatteryItemWidth,
                availableHeight,
                unitHeight,
                PeripheralBatteryMinFitScale,
                PeripheralBatteryMaxFitScale);
        }

        return scale;
    }

    /// <summary>
    /// Lowest height the focus card stays readable at: the dial, the task line and the action
    /// button row.
    /// </summary>
    public static double CalculateFocusAssistantMinHeight(
        double fontScale,
        DesktopInformationDensity density = DesktopInformationDensity.Standard)
    {
        var scale = CoerceFontScale(fontScale);
        var padding = density switch
        {
            DesktopInformationDensity.Comfortable => 11d,
            DesktopInformationDensity.Compact => 6d,
            _ => 9d
        };
        var ring = FocusAssistantRingSize * Math.Clamp(scale, 0.85d, 1.3d);
        return Math.Ceiling((padding * 2d) + 18d + ring + (16d * scale) + 34d);
    }

    public static double CalculateCombinedInformationMinHeight(
        DesktopExperienceState experience,
        ClockLayoutPreset clockPreset = ClockLayoutPreset.Classic,
        bool showDate = true)
    {
        ArgumentNullException.ThrowIfNull(experience);
        var timeDate = experience.GetComponent(DesktopComponentKind.TimeDate);
        var greeting = experience.GetComponent(DesktopComponentKind.Greeting);
        var performance = experience.GetComponent(DesktopComponentKind.Performance);
        var weather = experience.GetComponent(DesktopComponentKind.Weather);
        var lowChrome = experience.ActivePreset != DesktopLayoutPreset.GlacierWorkbench;

        var total = 0d;
        if (timeDate.IsVisible || greeting.IsVisible)
        {
            total += 8d;
            if (timeDate.IsVisible)
            {
                var spec = ClockLayoutRules.ResolveTypography(
                    clockPreset,
                    timeDate.FontFamily,
                    timeDate.FontScale,
                    timeDate.Appearance.TextColor,
                    centerClockPreset: false,
                    lowChrome: lowChrome,
                    backgroundOpacity: timeDate.Appearance.BackgroundOpacity);
                var timeLineHeight = spec.TimeLineHeight ?? (spec.TimeFontSize * TypographicLineHeightFactor);
                var timeHeight = clockPreset == ClockLayoutPreset.VerticalDigits
                    ? timeLineHeight * 2d
                    : timeLineHeight;
                var dateHeight = showDate ? spec.DateFontSize * TypographicLineHeightFactor : 0d;
                total += spec.Arrangement == ClockDateArrangement.VerticalSideBySide
                    ? Math.Max(timeHeight, dateHeight)
                    : timeHeight + dateHeight;
                if (timeDate.ShowDivider)
                {
                    total += 20d + timeDate.DividerThickness;
                }
            }
            if (greeting.IsVisible)
            {
                total += 3d + 15d * CoerceFontScale(greeting.FontScale) * TypographicLineHeightFactor;
            }
        }
        if (performance.IsVisible)
        {
            var perfScale = CoerceFontScale(performance.FontScale);
            var barColumn = 30d * perfScale * TypographicLineHeightFactor + 8d;
            var networkColumn = 35d * perfScale * TypographicLineHeightFactor + 3d;
            total += PerformanceOuterVerticalMargin
                + GetPerformanceVerticalPadding(performance.Density)
                + Math.Max(barColumn, networkColumn);
        }
        if (weather.IsVisible)
        {
            total += CalculateWeatherMinHeight(weather.FontScale, weather.Density);
        }

        return Math.Ceiling(Math.Max(72d, total));
    }

    public static string GetPresetName(DesktopLayoutPreset preset) => preset switch
    {
        DesktopLayoutPreset.QuietInformation => "静谧信息层",
        DesktopLayoutPreset.GlacierWorkbench => "冰川工作台",
        DesktopLayoutPreset.TransparentApple => "通透苹果桌面",
        DesktopLayoutPreset.CenterClock => "居中时钟",
        DesktopLayoutPreset.Snow => "晴雪",
        _ => "静谧信息层"
    };

    public static string GetComponentName(DesktopComponentKind kind) => kind switch
    {
        DesktopComponentKind.TimeDate => "时间日期",
        DesktopComponentKind.Greeting => "问候语",
        DesktopComponentKind.Weather => "天气",
        DesktopComponentKind.Performance => "性能",
        DesktopComponentKind.Todo => "待办",
        DesktopComponentKind.AudioVisualizer => "音频频谱",
        DesktopComponentKind.QuickLaunch => "快捷入口",
        DesktopComponentKind.PeripheralBattery => "外设电量",
        DesktopComponentKind.FocusAssistant => "计时",
        DesktopComponentKind.ResidentLauncher => "常驻总览卡",
        _ => kind.ToString()
    };

    /// <summary>
    /// Where a layout preset puts each card inside a work area. Used both to apply a
    /// preset and to draw its preview, so the two always match.
    /// </summary>
    public static IReadOnlyDictionary<DesktopComponentKind, WindowPlacement> PresetPlacements(
        DesktopLayoutPreset preset,
        double left,
        double top,
        double right,
        double bottom,
        bool audioSpectrumVisible = false,
        double cardScale = CardTileRules.DefaultCardScale)
    {
        if (preset == DesktopLayoutPreset.Snow)
        {
            return SnowLayoutRules.Plan(left, top, right, bottom, cardScale)
                .ToDictionary(card => card.Kind, card => card.Placement);
        }
        var area = (Left: left, Top: top, Right: right, Bottom: bottom);
        if (bottom - top > right - left)
        {
            return PortraitPlacements(preset, left, top, right - left, bottom - top, audioSpectrumVisible);
        }
        var spectrumWidth = Math.Clamp(right - left - 32, 1, 520);
        var spectrum = Placement((left + right - spectrumWidth) / 2, Math.Max(top, bottom - 258), spectrumWidth, 96);
        if (preset == DesktopLayoutPreset.CenterClock)
        {
            // A large clock centred at the top, the greeting centred near the bottom, and
            // performance, weather and to-dos in one column at the top right.
            var center = (area.Left + area.Right) / 2d;
            var column = area.Right - 400;
            return FitLandscape(new Dictionary<DesktopComponentKind, WindowPlacement>
            {
                [DesktopComponentKind.TimeDate] = Placement(center - 280, area.Top + 56, 560, 200),
                [DesktopComponentKind.Greeting] = Placement(center - 320, area.Bottom - 150, 640, 84),
                [DesktopComponentKind.AudioVisualizer] = spectrum,
                [DesktopComponentKind.Performance] = Placement(column, area.Top + 30, 370, DefaultPerformanceCardHeight),
                [DesktopComponentKind.Weather] = Placement(column, area.Top + 116 + PresetColumnGap, 370, DefaultWeatherCardHeight),
                [DesktopComponentKind.Todo] = Placement(column, area.Top + 253 + PresetColumnGap * 2d, 370, 300)
            });
        }

        var (timeDate, greeting, weather, performance) = preset switch
        {
            DesktopLayoutPreset.GlacierWorkbench =>
            (
                Placement(area.Left + 62, area.Top + 70, 320, 170),
                Placement(area.Left + 430, area.Bottom - 138, 760, 100),
                Placement(area.Left + 62, area.Top + 240 + PresetColumnGap, 320, DefaultWeatherCardHeight),
                Placement(area.Left + 62, area.Top + 377 + PresetColumnGap * 2d, 320, DefaultPerformanceCardHeight)
            ),
            DesktopLayoutPreset.TransparentApple =>
            (
                Placement(area.Left + 70, area.Top + 60, 380, 170),
                Placement(area.Left + 510, area.Bottom - 130, 820, 96),
                Placement(area.Left + 70, area.Top + 230 + PresetColumnGap, 380, DefaultWeatherCardHeight),
                Placement(area.Left + 70, area.Top + 367 + PresetColumnGap * 2d, 380, DefaultPerformanceCardHeight)
            ),
            _ =>
            (
                Placement(area.Left + 70, area.Top + 70, 380, 176),
                Placement(area.Left + 500, area.Bottom - 132, 820, 96),
                Placement(area.Left + 70, area.Top + 246 + PresetColumnGap, 380, DefaultWeatherCardHeight),
                Placement(area.Left + 70, area.Top + 383 + PresetColumnGap * 2d, 380, DefaultPerformanceCardHeight)
            )
        };
        var todo = preset switch
        {
            DesktopLayoutPreset.GlacierWorkbench => Placement(area.Right - 390, area.Top + 110, 350, 420),
            DesktopLayoutPreset.TransparentApple => Placement(area.Right - 390, area.Top + 500, 350, 360),
            _ => Placement(area.Right - 370, area.Top + 86, 330, 410)
        };
        return FitLandscape(new Dictionary<DesktopComponentKind, WindowPlacement>
        {
            [DesktopComponentKind.TimeDate] = timeDate,
            [DesktopComponentKind.Greeting] = greeting,
            [DesktopComponentKind.AudioVisualizer] = spectrum,
            [DesktopComponentKind.Weather] = weather,
            [DesktopComponentKind.Performance] = performance,
            [DesktopComponentKind.Todo] = todo
        });

        IReadOnlyDictionary<DesktopComponentKind, WindowPlacement> FitLandscape(
            Dictionary<DesktopComponentKind, WindowPlacement> cards)
        {
            var visible = cards.Where(pair => audioSpectrumVisible || pair.Key != DesktopComponentKind.AudioVisualizer)
                .Select(pair => pair.Value).ToArray();
            if (visible.All(card => card.Left >= left && card.Top >= top
                && card.Left + card.Width <= right && card.Top + card.Height <= bottom
                && visible.All(other => card == other || card.Left + card.Width <= other.Left
                    || other.Left + other.Width <= card.Left || card.Top + card.Height <= other.Top
                    || other.Top + other.Height <= card.Top)))
            {
                return cards;
            }

            // On small logical desktops keep the two main columns. The greeting and
            // optional spectrum each have a separate bottom slot, clear of the to-do list.
            var margin = Math.Min(24d, Math.Min(right - left, bottom - top) / 12d);
            var columnWidth = Math.Max(1d, (right - left - margin * 3d) / 2d);
            var availableHeight = Math.Max(1d, bottom - top - 2d * margin);
            if (preset == DesktopLayoutPreset.CenterClock)
            {
                PlaceColumn(false, DesktopComponentKind.TimeDate, DesktopComponentKind.AudioVisualizer, DesktopComponentKind.Greeting);
                PlaceColumn(true, DesktopComponentKind.Performance, DesktopComponentKind.Weather, DesktopComponentKind.Todo);
            }
            else
            {
                PlaceColumn(false, DesktopComponentKind.TimeDate, DesktopComponentKind.Weather,
                    DesktopComponentKind.Performance, DesktopComponentKind.Greeting);
                PlaceColumn(true, DesktopComponentKind.Todo, DesktopComponentKind.AudioVisualizer);
            }
            return cards;

            void PlaceColumn(bool onRight, params DesktopComponentKind[] column)
            {
                var kinds = column.Where(kind => audioSpectrumVisible || kind != DesktopComponentKind.AudioVisualizer).ToArray();
                var heights = kinds.Select(kind => cards[kind].Height).ToArray();
                var gap = FitColumnHeights(kinds, heights, availableHeight);
                var y = top + margin;
                for (var i = 0; i < kinds.Length; i++)
                {
                    var card = cards[kinds[i]];
                    card.Width = Math.Min(card.Width, columnWidth);
                    card.Left = onRight ? right - margin - card.Width : left + margin;
                    card.Height = Math.Min(heights[i], availableHeight);
                    if (kinds[i] is DesktopComponentKind.Greeting or DesktopComponentKind.AudioVisualizer)
                    {
                        y = Math.Max(y, bottom - margin - heights.Skip(i).Sum() - gap * (kinds.Length - 1 - i));
                    }
                    card.Top = Math.Min(y, bottom - margin - card.Height);
                    y = card.Top + card.Height + gap;
                }
            }
        }
    }

    public static (double Width, double Height) GetMinimumComponentSize(
        DesktopComponentKind kind,
        double fontScale = 1d,
        DesktopInformationDensity density = DesktopInformationDensity.Standard,
        bool showPeripheralBatteryHeader = true) =>
        kind switch
        {
            DesktopComponentKind.Todo => (226d, 166d),
            DesktopComponentKind.Weather => (180d, CalculateWeatherMinHeight(fontScale, density)),
            DesktopComponentKind.PeripheralBattery => (
                PeripheralBatteryMinWidth,
                CalculatePeripheralBatteryMinHeight(fontScale, density, showPeripheralBatteryHeader)),
            DesktopComponentKind.FocusAssistant => (240d, CalculateFocusAssistantMinHeight(fontScale, density)),
            DesktopComponentKind.ResidentLauncher => (ResidentLauncherMinWidth,
                ResidentLauncherMinHeight),
            _ => (180d, 72d)
        };

    private static double FitColumnHeights(DesktopComponentKind[] kinds, double[] heights, double availableHeight)
    {
        var minimums = kinds.Select(kind => GetMinimumComponentSize(kind).Height).ToArray();
        var minimumHeight = minimums.Sum();
        var gapCount = kinds.Length - 1;
        var gap = gapCount == 0 ? 0d : Math.Clamp((availableHeight - minimumHeight) / gapCount, 0d, PresetColumnGap);
        var cardBudget = availableHeight - gap * gapCount;
        var desiredHeight = heights.Sum();
        if (desiredHeight > cardBudget)
        {
            var reduction = Math.Clamp((cardBudget - minimumHeight) / (desiredHeight - minimumHeight), 0d, 1d);
            for (var i = 0; i < kinds.Length; i++)
            {
                heights[i] = minimums[i] + (heights[i] - minimums[i]) * reduction;
            }
        }
        return gap;
    }

    private static IReadOnlyDictionary<DesktopComponentKind, WindowPlacement> PortraitPlacements(
        DesktopLayoutPreset preset, double left, double top, double width, double height, bool audioSpectrumVisible)
    {
        var margin = Math.Min(32d, Math.Max(0d, width / 12d));
        var availableWidth = Math.Max(1d, width - margin * 2d);
        var availableHeight = Math.Max(1d, height - margin * 2d);
        var kinds = preset == DesktopLayoutPreset.CenterClock
            ? new[] { DesktopComponentKind.TimeDate, DesktopComponentKind.Performance,
                DesktopComponentKind.Weather, DesktopComponentKind.Todo, DesktopComponentKind.AudioVisualizer, DesktopComponentKind.Greeting }
            : new[] { DesktopComponentKind.TimeDate, DesktopComponentKind.Weather,
                DesktopComponentKind.Performance, DesktopComponentKind.Todo, DesktopComponentKind.AudioVisualizer, DesktopComponentKind.Greeting };
        var heights = preset switch
        {
            DesktopLayoutPreset.GlacierWorkbench => new[] { 170d, DefaultWeatherCardHeight, DefaultPerformanceCardHeight, 420d, 96d, 100d },
            DesktopLayoutPreset.TransparentApple => new[] { 170d, DefaultWeatherCardHeight, DefaultPerformanceCardHeight, 360d, 96d, 96d },
            DesktopLayoutPreset.CenterClock => new[] { 200d, DefaultPerformanceCardHeight, DefaultWeatherCardHeight, 300d, 96d, 84d },
            _ => new[] { 176d, DefaultWeatherCardHeight, DefaultPerformanceCardHeight, 410d, 96d, 96d }
        };
        const DesktopComponentKind spectrum = DesktopComponentKind.AudioVisualizer;
        if (!audioSpectrumVisible)
        {
            var spectrumIndex = Array.IndexOf(kinds, spectrum);
            kinds = kinds.Where(kind => kind != spectrum).ToArray();
            heights = heights.Where((_, index) => index != spectrumIndex).ToArray();
        }
        var gap = FitColumnHeights(kinds, heights, availableHeight);

        // Below the combined card minimums, visibility takes priority; recovery may
        // overlap cards. Use a larger work area for a non-overlapping preset.
        var result = new Dictionary<DesktopComponentKind, WindowPlacement>();
        var y = top + margin;
        for (var index = 0; index < kinds.Length; index++)
        {
            var kind = kinds[index];
            var desiredWidth = kind switch
            {
                DesktopComponentKind.TimeDate => preset == DesktopLayoutPreset.CenterClock ? 560d : 380d,
                DesktopComponentKind.Greeting => 640d,
                DesktopComponentKind.AudioVisualizer => 520d,
                _ => 380d
            };
            var cardWidth = Math.Min(availableWidth, desiredWidth);
            var cardHeight = Math.Min(heights[index], availableHeight);
            result[kind] = Placement(left + (width - cardWidth) / 2d,
                Math.Min(y, top + height - margin - cardHeight), cardWidth, cardHeight);
            y += cardHeight + gap;
        }
        if (!audioSpectrumVisible)
        {
            // Keep a restorable position for the hidden spectrum without reserving a row.
            var spectrumWidth = Math.Min(availableWidth, 520d);
            var spectrumHeight = Math.Min(availableHeight, 96d);
            var spectrumTop = Math.Min(y, top + height - margin - spectrumHeight);
            result[spectrum] = Placement(left + (width - spectrumWidth) / 2d, spectrumTop, spectrumWidth, spectrumHeight);
        }
        return result;
    }

    private static WindowPlacement Placement(
        double left,
        double top,
        double width,
        double height) => new()
        {
            Left = left,
            Top = top,
            Width = width,
            Height = height
        };
}
