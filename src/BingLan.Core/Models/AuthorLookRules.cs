using System.Text.Json;
using System.Text.Json.Nodes;

namespace BingLan.Core.Models;

/// <summary>
/// The appearance of a whole desktop: cards, Dock, top bar and clock. Holds looks and positions only,
/// never apps, files, to-dos, the city or a monitor.
/// </summary>
public sealed class DesktopLook
{
    public DesktopStyleState Style { get; set; } = new();
    public List<DesktopComponentState> Components { get; set; } = [];
    public JsonObject Dock { get; set; } = [];
    public JsonObject TopBar { get; set; } = [];
    public JsonObject Clock { get; set; } = [];
}

/// <summary>The desktop as it was before the author's look, for undoing it in one step.</summary>
public sealed class DesktopLookBackup
{
    public DesktopLook Look { get; set; } = new();
    public JsonObject Taskbar { get; set; } = [];
    public DesktopLayoutPreset Preset { get; set; }
    public List<SnowRestoreEntry>? BeforeSnow { get; set; }
    public bool CleanDesktop { get; set; }
    public Guid? TodoId { get; set; }
    public bool TodoCollapsed { get; set; }
    public double TodoExpandedHeight { get; set; }
    public WindowPlacement? TodoPlacement { get; set; }

    /// <summary>The colours and places of the user's own file boxes.</summary>
    public List<FileBoxLook> Boxes { get; set; } = [];

    /// <summary>The user's box that was moved out of a card's way; placed again with the cards.</summary>
    public Guid? MovedBox { get; set; }

    /// <summary>File boxes the look added; undoing removes these and leaves the user's own.</summary>
    public List<Guid> AddedBoxes { get; set; } = [];
}

/// <summary>How one file box looked and where it was.</summary>
public sealed class FileBoxLook
{
    public Guid Id { get; set; }
    public WidgetAppearanceState Appearance { get; set; } = new();
    public double CornerRadius { get; set; }
    public WindowPlacement Placement { get; set; } = new();
}

/// <summary>
/// "作者同款": the desktop from the author's videos, bundled with the app. Its look is copied as it is;
/// positions are fitted to the screen, and the apps and files stay the user's own.
/// </summary>
public static class AuthorLookRules
{
    public const double CardGap = 16d;
    private const double SideColumnWidth = 331d;
    private const double MinimumCentreWidth = 320d;

    /// <summary>The cards the look shows and places.</summary>
    public static IReadOnlyList<DesktopComponentKind> Kinds { get; } =
    [
        DesktopComponentKind.TimeDate, DesktopComponentKind.Weather, DesktopComponentKind.Performance,
        DesktopComponentKind.Todo, DesktopComponentKind.AudioVisualizer, DesktopComponentKind.QuickLaunch
    ];

    private static readonly string[] DockFields =
    [
        nameof(DockState.IsEnabled), nameof(DockState.Edge), nameof(DockState.VisibilityMode), nameof(DockState.ReleaseWhenMaximized),
        nameof(DockState.ShowStartMenuButton), nameof(DockState.ShowLauncherButton), nameof(DockState.ShowDesktopButton),
        nameof(DockState.ShowTaskViewButton), nameof(DockState.ShowRecentWindowsButton), nameof(DockState.ShowQuickSettingsButton),
        nameof(DockState.ShowControlCenterButton), nameof(DockState.ControlCenterOnLeft), nameof(DockState.ShowMusicWidget),
        nameof(DockState.ShowClockWidget), nameof(DockState.ShowClockSeconds), nameof(DockState.ShowWeatherWidget),
        nameof(DockState.ShowDateWidget), nameof(DockState.ShowCpuWidget), nameof(DockState.ShowNetSpeedWidget),
        nameof(DockState.IconSize), nameof(DockState.AutoIconSize), nameof(DockState.BottomGapDip),
        nameof(DockState.HoverMagnification), nameof(DockState.HoverMagnificationScale), nameof(DockState.FollowCardLook),
        nameof(DockState.FrostedGlass), nameof(DockState.SurfaceColor), nameof(DockState.SurfaceOpacity)
    ];

    private static readonly string[] TopBarFields =
    [
        nameof(TopBarState.IsEnabled), nameof(TopBarState.Height), nameof(TopBarState.VisibilityMode), nameof(TopBarState.ShowAtBottom),
        nameof(TopBarState.DisplayMode), nameof(TopBarState.Modules), nameof(TopBarState.LeftOrder), nameof(TopBarState.RightOrder),
        nameof(TopBarState.FollowCardLook), nameof(TopBarState.SurfaceColor), nameof(TopBarState.SurfaceOpacity),
        nameof(TopBarState.InkMode), nameof(TopBarState.ShowWifiName), nameof(TopBarState.NetworkIconOnly),
        nameof(TopBarState.SearchInline), nameof(TopBarState.SearchPlacement), nameof(TopBarState.VolumeStyle),
        nameof(TopBarState.BatteryStyle), nameof(TopBarState.InputMethodStyle), nameof(TopBarState.WeatherStyle),
        nameof(TopBarState.PerformanceStyle), nameof(TopBarState.ClockStyle), nameof(TopBarState.AttentionStyle),
        nameof(TopBarState.TrayIconOnly)
    ];

    private static readonly string[] ClockFields =
    [
        nameof(InformationWidgetState.ClockLayout), nameof(InformationWidgetState.ClockAlignment),
        nameof(InformationWidgetState.ShowDate), nameof(InformationWidgetState.ShowLunarDate), nameof(InformationWidgetState.ShowSeconds)
    ];

    private static readonly string[] TaskbarFields =
    [
        nameof(TaskbarState.Mode), nameof(TaskbarState.FullHide), nameof(TaskbarState.EdgeRevealMode), nameof(TaskbarState.RevealOnlyAtCorners)
    ];

    /// <summary>The bundled look, read again on every call because applying it hands its objects out.</summary>
    public static DesktopLook Load()
    {
        using var stream = typeof(AuthorLookRules).Assembly.GetManifestResourceStream("BingLan.Core.Assets.author-look.json")
            ?? throw new InvalidOperationException("The bundled author look is missing.");
        return JsonSerializer.Deserialize<DesktopLook>(stream)!;
    }

    /// <summary>
    /// Where the cards go in a work area, in DIPs. The left and right columns keep their distance from
    /// the top, the spectrum its distance from the bottom; what does not fit is left out, the spectrum
    /// first and then the weather. While the desktop icons show, which fill the screen from the left, the
    /// left column goes under the right one instead.
    /// </summary>
    public static IReadOnlyDictionary<DesktopComponentKind, (WindowPlacement Placement, bool IsShown)> Plan(
        double left, double top, double right, double bottom, bool iconsVisible = false)
    {
        var width = right - left;
        var height = bottom - top;
        var side = Math.Min(SideColumnWidth, Math.Max(180d, (width - CardGap) / 2d));
        var rightWidth = Math.Min(348d, side + 17d);
        var rightLeft = right - rightWidth - 6d;
        var centreRoom = width - 2d * (rightWidth + 6d + CardGap);
        // On a narrow screen the clock has no room between the columns and goes below the right one,
        // beside the left column.
        var clockInMiddle = centreRoom >= MinimumCentreWidth;
        var besideLeft = width - side - CardGap - 6d;
        var clockWidth = Math.Min(520d, clockInMiddle ? centreRoom : besideLeft);
        var clockLeft = clockInMiddle
            ? (left + right - clockWidth) / 2d
            : iconsVisible ? Math.Max(left, rightLeft - CardGap - clockWidth)
            : left + side + CardGap + (besideLeft - clockWidth) / 2d;
        var (stackLeft, stackWidth) = iconsVisible ? (rightLeft, rightWidth) : (left, side);
        var todoTop = top + BoxTop(2, iconsVisible);
        var weatherTop = todoTop + 48d + CardGap;
        var weatherShown = weatherTop + 168d <= bottom;
        var leftBottom = weatherShown ? weatherTop + 168d : weatherTop - CardGap;
        var clockTop = top + (clockInMiddle || iconsVisible ? 33d : 70d + 86d + CardGap);
        var clockHeight = Math.Min(178d, Math.Max(72d, height - (clockTop - top)));
        var clockShown = clockTop + 120d <= bottom;
        // Kept between the columns while that leaves a useful width, so a box under the weather fits beside it.
        var betweenColumns = width - 2d * (Math.Max(side, rightWidth + 6d) + CardGap);
        var spectrumWidth = Math.Min(716d, betweenColumns >= MinimumCentreWidth ? betweenColumns : width - 2d * CardGap);
        var spectrumTop = bottom - 173d - 220d;
        var overlapsSides = (width - spectrumWidth) / 2d < Math.Max(side, rightWidth + 6d);
        var spectrumShown = spectrumTop >= clockTop + clockHeight + CardGap
            && (!overlapsSides || spectrumTop >= leftBottom + CardGap);

        return new Dictionary<DesktopComponentKind, (WindowPlacement, bool)>
        {
            [DesktopComponentKind.Todo] = (At(stackLeft, todoTop, stackWidth, 48d), true),
            [DesktopComponentKind.Weather] = (At(stackLeft, weatherTop, stackWidth, 168d), weatherShown),
            [DesktopComponentKind.QuickLaunch] = (At(rightLeft, top + 18d, rightWidth, 48.7d), true),
            [DesktopComponentKind.Performance] = (At(rightLeft, top + 70d, rightWidth, 86d), true),
            [DesktopComponentKind.TimeDate] = (At(clockLeft, clockTop, clockWidth, clockHeight), clockShown),
            [DesktopComponentKind.AudioVisualizer] =
                (At((left + right - spectrumWidth) / 2d, spectrumTop, spectrumWidth, 220d), spectrumShown)
        };

        WindowPlacement At(double x, double y, double cardWidth, double cardHeight) => new()
        {
            Left = x,
            Top = Math.Max(top, Math.Min(y, bottom - cardHeight)),
            Width = cardWidth,
            Height = cardHeight
        };
    }

    /// <summary>The top of one of the folded bars in the stack: two file boxes, then the to-dos.</summary>
    public static double BoxTop(int index, bool iconsVisible = false) =>
        (iconsVisible ? 70d + 86d : 0d) + 16d + index * (48d + CardGap);

    /// <summary>
    /// Applies the look to the root desktop and remembers what was there. Applying it again keeps the
    /// first memory, so undoing always returns to the user's own desktop. Hiding the desktop icons is
    /// left to the caller, which has to change Explorer for it and says how they were before.
    /// </summary>
    public static void Apply(
        AppState state,
        (double Left, double Top, double Right, double Bottom) area,
        bool hideTaskbar,
        string? layoutKey = null,
        bool iconsVisible = false,
        bool? iconsHiddenBefore = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        DesktopExperienceRules.Normalize(state.DesktopExperience);
        var todo = state.TodoWidgets.FirstOrDefault(item => ScreenProfileAccessor.IsPrimary(item.ScreenKey));
        if (state.BeforeAuthorLook is null)
        {
            state.BeforeAuthorLook = Capture(state, todo);
            state.BeforeAuthorLook.CleanDesktop = iconsHiddenBefore ?? state.CleanDesktopEnabled;
        }

        var look = Load();
        Write(state.Dock, look.Dock);
        Write(state.TopBar, look.TopBar);
        if (hideTaskbar)
        {
            state.Taskbar.Mode = TaskbarMode.SmartHide;
            state.Taskbar.FullHide = true;
            state.Taskbar.EdgeRevealMode = TaskbarEdgeRevealMode.CornersOnly;
            state.Taskbar.RevealOnlyAtCorners = true;
        }
        if (state.InformationWidgets.FirstOrDefault() is { } clock)
        {
            Write(clock, look.Clock);
        }
        Write(state.Style, JsonSerializer.SerializeToNode(look.Style)!.AsObject());
        DesktopStyleRules.Normalize(state.Style);

        var experience = state.DesktopExperience;
        experience.ActivePreset = DesktopLayoutPreset.CenterClock;
        experience.BeforeSnow = null;
        experience.GetComponent(DesktopComponentKind.Greeting).IsVisible = false;
        var plan = Plan(area.Left, area.Top, area.Right, area.Bottom, iconsVisible);
        foreach (var source in look.Components)
        {
            var target = experience.GetComponent(source.Kind);
            var (placement, shown) = plan[source.Kind];
            CopyLook(source, target);
            target.IsVisible = shown;
            target.KeepHorizontallyCentered &= Math.Abs(placement.Left + placement.Width / 2d - (area.Left + area.Right) / 2d) < 1d;
            BingLan.Core.Dock.DisplayLayoutRules.ApplyPresetPlacement(target, placement, layoutKey);
        }
        if (todo is not null)
        {
            if (!todo.IsCollapsed)
            {
                todo.ExpandedHeight = Math.Max(todo.Placement.Height, 300d);
            }
            todo.IsCollapsed = true;
            todo.Placement = experience.GetComponent(DesktopComponentKind.Todo).Placement;
        }
        ArrangeOwnBoxes(state, look, plan, area, layoutKey);
        AddBoxes(state, look, plan[DesktopComponentKind.Todo].Placement, layoutKey);
        DesktopExperienceRules.Normalize(experience);
    }

    /// <summary>Puts the remembered desktop back. Returns whether the desktop icons were hidden then, or null without a memory.</summary>
    public static bool? Undo(AppState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.BeforeAuthorLook is not { } saved)
        {
            return null;
        }
        state.BeforeAuthorLook = null;
        Write(state.Dock, saved.Look.Dock);
        Write(state.TopBar, saved.Look.TopBar);
        Write(state.Taskbar, saved.Taskbar);
        if (state.InformationWidgets.FirstOrDefault() is { } clock)
        {
            Write(clock, saved.Look.Clock);
        }
        Write(state.Style, JsonSerializer.SerializeToNode(saved.Look.Style)!.AsObject());
        var experience = state.DesktopExperience;
        experience.ActivePreset = saved.Preset;
        experience.BeforeSnow = saved.BeforeSnow;
        foreach (var source in saved.Look.Components)
        {
            var target = experience.GetComponent(source.Kind);
            CopyLook(source, target);
            target.IsVisible = source.IsVisible;
            target.Placement = source.Placement;
        }
        if (saved.TodoId is { } id && state.TodoWidgets.FirstOrDefault(item => item.Id == id) is { } todo)
        {
            todo.IsCollapsed = saved.TodoCollapsed;
            todo.ExpandedHeight = saved.TodoExpandedHeight;
            todo.Placement = saved.TodoPlacement ?? todo.Placement;
        }
        // Only mappings go; the files stay where they are.
        state.FileBoxes.RemoveAll(box => saved.AddedBoxes.Contains(box.Id));
        foreach (var look in saved.Boxes)
        {
            if (state.FileBoxes.FirstOrDefault(item => item.Id == look.Id) is { } box)
            {
                Write(box.Appearance, JsonSerializer.SerializeToNode(look.Appearance)!.AsObject());
                box.CornerRadius = look.CornerRadius;
                box.Placement = look.Placement;
            }
        }
        DesktopExperienceRules.Normalize(experience);
        return saved.CleanDesktop;
    }

    private static DesktopLookBackup Capture(AppState state, TodoWidgetState? todo) => Copy(new DesktopLookBackup
    {
        Look = new DesktopLook
        {
            Style = state.Style,
            Components = state.DesktopExperience.Components,
            Dock = Read(state.Dock, DockFields),
            TopBar = Read(state.TopBar, TopBarFields),
            Clock = state.InformationWidgets.FirstOrDefault() is { } clock ? Read(clock, ClockFields) : []
        },
        Taskbar = Read(state.Taskbar, TaskbarFields),
        Preset = state.DesktopExperience.ActivePreset,
        BeforeSnow = state.DesktopExperience.BeforeSnow,
        CleanDesktop = state.CleanDesktopEnabled,
        TodoId = todo?.Id,
        TodoCollapsed = todo?.IsCollapsed ?? false,
        TodoExpandedHeight = todo?.ExpandedHeight ?? 0d,
        TodoPlacement = todo?.Placement,
        Boxes = RootBoxes(state).Select(box => new FileBoxLook
        {
            Id = box.Id,
            Appearance = box.Appearance,
            CornerRadius = box.CornerRadius,
            Placement = box.Placement
        }).ToList()
    });

    private static IEnumerable<FileBoxState> RootBoxes(AppState state) =>
        ScreenProfileAccessor.FilterPrimaryFileBoxes(state.FileBoxes).Where(box => !box.IsUnclaimedDesktop);

    // The user's own boxes take the look's colours. The first one in the way of a card moves under the
    // weather, where the author keeps an open box, or else under the clock; the others stay where the user put them.
    private static void ArrangeOwnBoxes(
        AppState state,
        DesktopLook look,
        IReadOnlyDictionary<DesktopComponentKind, (WindowPlacement Placement, bool IsShown)> plan,
        (double Left, double Top, double Right, double Bottom) area,
        string? layoutKey)
    {
        var todo = look.Components.First(component => component.Kind == DesktopComponentKind.Todo);
        var weather = plan[DesktopComponentKind.Weather];
        var clock = plan[DesktopComponentKind.TimeDate].Placement;
        // On a short screen nothing fits under the weather; the next best place is under the clock.
        var slot = (weather.IsShown ? Under(weather.Placement) : null) ?? Under(clock);
        // The spectrum is the first to go when there is too little room.
        var dropsSpectrum = slot is null;
        slot ??= Under(clock, besidesSpectrum: true);
        var newBoxes = WantedBoxes(state, plan[DesktopComponentKind.Todo].Placement).Where(wanted => wanted.Existing is null).ToList();
        foreach (var box in RootBoxes(state).Where(box => !state.BeforeAuthorLook!.AddedBoxes.Contains(box.Id)).ToList())
        {
            Write(box.Appearance, JsonSerializer.SerializeToNode(todo.Appearance)!.AsObject());
            box.CornerRadius = todo.CornerRadius;
            var moved = state.BeforeAuthorLook!.MovedBox;
            if (slot is null || box.IsHidden || (moved is { } id
                ? id != box.Id
                : !plan.Values.Any(card => card.IsShown && Overlaps(card.Placement, box.Placement))
                    && !newBoxes.Any(wanted => Covers(box, wanted.Place))))
            {
                continue;
            }
            state.BeforeAuthorLook!.MovedBox = box.Id;
            if (dropsSpectrum)
            {
                state.DesktopExperience.GetComponent(DesktopComponentKind.AudioVisualizer).IsVisible = false;
            }
            var component = new DesktopComponentState { Placement = box.Placement };
            BingLan.Core.Dock.DisplayLayoutRules.ApplyPresetPlacement(component, slot, layoutKey);
            box.Placement = component.Placement;
            slot = null;
        }

        // The room below a card, down to the next one; null when too low for a box.
        WindowPlacement? Under(WindowPlacement card, bool besidesSpectrum = false)
        {
            var place = new WindowPlacement { Left = card.Left, Top = card.Top + card.Height + CardGap, Width = Math.Min(card.Width, 366d) };
            var end = plan
                .Where(entry => !besidesSpectrum || entry.Key != DesktopComponentKind.AudioVisualizer)
                .Select(entry => entry.Value)
                .Where(other => other.IsShown && other.Placement.Top + other.Placement.Height > place.Top
                    && other.Placement.Left < place.Left + place.Width && place.Left < other.Placement.Left + other.Placement.Width)
                .Select(other => other.Placement.Top)
                .Append(area.Bottom)
                .Min();
            place.Height = Math.Min(306d, end - CardGap - place.Top);
            return place.Height >= 166d ? place : null;
        }
    }

    private static bool Overlaps(WindowPlacement a, WindowPlacement b) =>
        a.Left < b.Left + b.Width && b.Left < a.Left + a.Width && a.Top < b.Top + b.Height && b.Top < a.Top + a.Height;

    // A folded box may still store the height it has when open.
    private static bool Covers(FileBoxState box, WindowPlacement place) => !box.IsHidden && Overlaps(new WindowPlacement
    {
        Left = box.Placement.Left,
        Top = box.Placement.Top,
        Width = box.Placement.Width,
        Height = box.IsCollapsed ? Math.Min(48d, box.Placement.Height) : box.Placement.Height
    }, place);

    // The boxes for files and programs above the to-do card, with the one the user already has: sorted
    // by category, or made by hand under the same name.
    private static List<(DesktopGroupCategory Category, string Title, WindowPlacement Place, FileBoxState? Existing)> WantedBoxes(
        AppState state, WindowPlacement todo)
    {
        var wanted = new[] { (DesktopGroupCategory.Files, "桌面文件"), (DesktopGroupCategory.Applications, "软件") };
        return wanted.Select((item, index) => (item.Item1, item.Item2, new WindowPlacement
        {
            Left = todo.Left,
            Top = todo.Top - (wanted.Length - index) * (48d + CardGap),
            Width = todo.Width,
            Height = 48d
        }, state.FileBoxes.FirstOrDefault(box => box.DesktopCategory == item.Item1)
            ?? RootBoxes(state).FirstOrDefault(box => !box.IsHidden && box.Title == item.Item2))).ToList();
    }

    // Two folded boxes for programs and files, unless the user already has them or keeps another box there.
    private static void AddBoxes(
        AppState state, DesktopLook look, WindowPlacement todo, string? layoutKey)
    {
        var appearance = look.Components.First(component => component.Kind == DesktopComponentKind.Todo).Appearance;
        foreach (var (category, title, placement, own) in WantedBoxes(state, todo))
        {
            if (own is { } existing)
            {
                if (state.BeforeAuthorLook!.AddedBoxes.Contains(existing.Id))
                {
                    // One the user has opened since keeps its height.
                    placement.Height = existing.IsCollapsed ? 48d : existing.Placement.Height;
                    var component = new DesktopComponentState { Placement = existing.Placement };
                    BingLan.Core.Dock.DisplayLayoutRules.ApplyPresetPlacement(component, placement, layoutKey);
                    existing.Placement = component.Placement;
                }
                continue;
            }
            if (RootBoxes(state).Any(box => Covers(box, placement)))
            {
                continue;
            }
            placement.Height = 306d;
            var box = new FileBoxState
            {
                Title = title,
                DesktopCategory = category,
                // Folders have no box of their own in this look.
                CollectFolders = category == DesktopGroupCategory.Files,
                IsCollapsed = true,
                Appearance = Copy(appearance),
                Placement = placement
            };
            state.FileBoxes.Add(box);
            state.BeforeAuthorLook!.AddedBoxes.Add(box.Id);
        }
    }

    private static void CopyLook(DesktopComponentState source, DesktopComponentState target)
    {
        target.ShowAlongsideTopBar = source.ShowAlongsideTopBar;
        target.ShowDivider = source.ShowDivider;
        target.DividerThickness = source.DividerThickness;
        target.ShowWeatherTopLine = source.ShowWeatherTopLine;
        target.ShowPeripheralBatteryHeader = source.ShowPeripheralBatteryHeader;
        target.KeepHorizontallyCentered = source.KeepHorizontallyCentered;
        target.Density = source.Density;
        target.Appearance = source.Appearance;
        target.FontFamily = source.FontFamily;
        target.FontScale = source.FontScale;
        target.CornerRadius = source.CornerRadius;
        target.SpectrumBarWidth = source.SpectrumBarWidth;
        target.SpectrumStyle = source.SpectrumStyle;
        target.ShowSpectrumBaseline = source.ShowSpectrumBaseline;
        target.SpectrumRainbow = source.SpectrumRainbow;
        target.SpectrumBaselineThickness = source.SpectrumBaselineThickness;
        target.SpectrumOpacity = source.SpectrumOpacity;
        target.Tile = source.Tile;
        target.TileStyle = source.TileStyle;
    }

    private static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    private static JsonObject Read<T>(T source, string[] fields) where T : class
    {
        var all = JsonSerializer.SerializeToNode(source)!.AsObject();
        var result = new JsonObject();
        foreach (var field in fields)
        {
            if (all.TryGetPropertyValue(field, out var value))
            {
                result[field] = value?.DeepClone();
            }
        }
        return result;
    }

    // Settings pages hold these objects by reference, so the values are written in place.
    private static void Write<T>(T target, JsonObject values) where T : class
    {
        foreach (var (name, value) in values)
        {
            if (typeof(T).GetProperty(name) is { CanWrite: true } property)
            {
                property.SetValue(target, value.Deserialize(property.PropertyType));
            }
        }
    }
}
