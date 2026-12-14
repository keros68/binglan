namespace BingLan.Core.Models;

/// <summary>One card of the snow layout: where it goes, its grid size and style, and whether it fits this screen.</summary>
public sealed record SnowCard(
    DesktopComponentKind Kind, WindowPlacement Placement, CardTile? Tile, bool IsShown, int TileStyle = 0);

/// <summary>A card's switch and tile from before the snow layout, so another layout can bring them back.</summary>
public sealed class SnowRestoreEntry
{
    public DesktopComponentKind Kind { get; set; }
    public bool WasVisible { get; set; }
    public bool SnowVisible { get; set; }
    public CardTile? Tile { get; set; }
    public int TileStyle { get; set; }
    public bool WasCentered { get; set; }
}

/// <summary>
/// The "晴雪" layout: time, weather, performance and to-dos in one tidy column on the right, all on
/// the card grid, with the rest of the desktop left free. Unlike the older layouts it also sets
/// which cards show and their grid size; leaving it puts those back.
/// </summary>
public static class SnowLayoutRules
{
    public const double EdgeMargin = 24d;

    // Styles of the two-cell cards: large digits with the day's progress, hourly weather, thin bars.
    private const int WideTimeStyle = 6;
    private const int WideWeatherStyle = 2;
    private const int WidePerformanceStyle = 1;

    private static readonly DesktopComponentKind[] ManagedKinds =
    [
        DesktopComponentKind.TimeDate,
        DesktopComponentKind.Greeting,
        DesktopComponentKind.Weather,
        DesktopComponentKind.Performance,
        DesktopComponentKind.Todo
    ];

    /// <summary>
    /// Lays the column out in a work area. With less height, weather and performance share a row,
    /// then the to-do card shrinks, then it and the weather and performance row are left out.
    /// </summary>
    public static IReadOnlyList<SnowCard> Plan(double left, double top, double right, double bottom, double cardScale = 1d)
    {
        var scale = CardTileRules.CoerceCardScale(cardScale);
        var gap = CardTileRules.CellGap * scale;
        var (cell, _) = CardTileRules.Size(CardTile.Small, scale);
        var (columnWidth, doubleCell) = CardTileRules.Size(CardTile.Large, scale);
        var height = bottom - top;
        var margin = Math.Max(0d, Math.Min(EdgeMargin, Math.Min((right - left - columnWidth) / 2d, (height - cell) / 2d)));
        var available = height - margin * 2d;
        var x = Math.Max(left, right - margin - columnWidth);
        var y = top + margin;

        var full = available >= cell * 3d + doubleCell + gap * 3d - 0.5d;
        var paired = full || available >= cell * 2d + gap - 0.5d;
        var todoHeight = full
            ? doubleCell
            : Math.Min(doubleCell, available - (cell * 2d + gap * 2d));
        var showTodo = todoHeight >= cell - 0.5d;

        var cards = new List<SnowCard>
        {
            new(DesktopComponentKind.TimeDate, At(x, y, columnWidth, cell), CardTile.Standard, true, WideTimeStyle)
        };
        y += cell + gap;
        if (full)
        {
            cards.Add(new(DesktopComponentKind.Weather, At(x, y, columnWidth, cell), CardTile.Standard, true, WideWeatherStyle));
            y += cell + gap;
            cards.Add(new(DesktopComponentKind.Performance, At(x, y, columnWidth, cell), CardTile.Standard, true, WidePerformanceStyle));
        }
        else
        {
            cards.Add(new(DesktopComponentKind.Weather, At(x, y, cell, cell), CardTile.Small, paired));
            cards.Add(new(DesktopComponentKind.Performance, At(x + cell + gap, y, cell, cell), CardTile.Small, paired));
        }
        y += cell + gap;
        cards.Add(new(DesktopComponentKind.Todo, At(x, y, columnWidth, showTodo ? todoHeight : cell), null, showTodo));

        // Switched off here, but a card turned on later still needs a place on the screen.
        var centre = (left + right) / 2d;
        var spectrumWidth = Math.Clamp(right - left - 32d, 1d, 520d);
        var greetingWidth = Math.Clamp(right - left - 32d, 1d, 640d);
        cards.Add(new(DesktopComponentKind.AudioVisualizer, At(centre - spectrumWidth / 2d, bottom - 258d, spectrumWidth, 96d), null, false));
        cards.Add(new(DesktopComponentKind.Greeting, At(centre - greetingWidth / 2d, bottom - 132d, greetingWidth, 96d), null, false));
        return cards;

        WindowPlacement At(double cardLeft, double cardTop, double width, double cardHeight) => new()
        {
            Left = cardLeft,
            Top = Math.Max(top, Math.Min(cardTop, bottom - cardHeight)),
            Width = width,
            Height = cardHeight
        };
    }

    /// <summary>
    /// Switches cards and tiles for the layout about to be applied. The snow layout sets its own and
    /// remembers what was there; any other layout restores that, except for switches the user has
    /// changed since. Positions are applied separately.
    /// </summary>
    public static void ApplyCards(
        DesktopExperienceState experience,
        DesktopLayoutPreset preset,
        IReadOnlyList<SnowCard> plan,
        ClockLayoutPreset clockLayout)
    {
        ArgumentNullException.ThrowIfNull(experience);
        ArgumentNullException.ThrowIfNull(plan);
        if (preset != DesktopLayoutPreset.Snow)
        {
            Restore(experience);
            return;
        }

        var isFirst = experience.BeforeSnow is null;
        if (isFirst)
        {
            experience.BeforeSnow = ManagedKinds.Select(kind =>
            {
                var component = experience.GetComponent(kind);
                return new SnowRestoreEntry
                {
                    Kind = kind,
                    WasVisible = component.IsVisible,
                    Tile = component.Tile,
                    TileStyle = component.TileStyle,
                    WasCentered = component.KeepHorizontallyCentered
                };
            }).ToList();
        }
        foreach (var card in plan.Where(card => ManagedKinds.Contains(card.Kind)))
        {
            var component = experience.GetComponent(card.Kind);
            component.IsVisible = card.IsShown;
            component.KeepHorizontallyCentered = false;
            if (card.Tile is { } tile && component.Tile != tile)
            {
                CardTileRules.SetTile(component, tile, clockLayout);
                component.TileStyle = CardTileRules.CoerceStyle(component.Kind, tile, card.TileStyle);
            }
            if (experience.BeforeSnow!.FirstOrDefault(entry => entry.Kind == card.Kind) is { } saved)
            {
                saved.SnowVisible = card.IsShown;
            }
        }
    }

    private static void Restore(DesktopExperienceState experience)
    {
        if (experience.BeforeSnow is not { } saved)
        {
            return;
        }
        experience.BeforeSnow = null;
        foreach (var entry in saved.Where(entry => ManagedKinds.Contains(entry.Kind)))
        {
            var component = experience.GetComponent(entry.Kind);
            if (component.IsVisible == entry.SnowVisible)
            {
                component.IsVisible = entry.WasVisible;
            }
            component.Tile = entry.Tile;
            component.TileStyle = entry.TileStyle;
            component.KeepHorizontallyCentered = entry.WasCentered;
            CardTileRules.Normalize(component);
        }
    }
}
