using System.Text.Json;
using System.Text.Json.Serialization;
using BingLan.Core.Services;

namespace BingLan.Core.Models;

/// <summary>
/// A hardware roll-call card. The card itself holds no inventory: a headless
/// companion process next to the app scans the machine's hardware against a
/// baseline and writes a status file; this card shows one icon, one short
/// label and one status dot per hardware category. Like the to-do, note and
/// notice cards it carries a timed auto-hide (the owner asked for the same
/// setting on every standing card); hiding is session-only, so the watch
/// post is back on the next launch.
/// </summary>
public sealed class RollCallWidgetState
{
    private double _cornerRadius = WidgetAppearanceRules.DefaultCornerRadius;
    private int _autoHideMinutes = 180;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = WidgetTitleRules.DefaultRollCallTitle;

    /// <summary>Whether this card is hidden from the desktop while keeping its settings.</summary>
    public bool IsHidden { get; set; }

    /// <summary>
    /// Minutes the card may stay on the desktop after it appears before it
    /// hides itself; 0 disables timed auto-hide. Reappearing restarts the
    /// countdown. Defaults to 180, matching the note and notice cards.
    /// Additive JSON field — older state files simply have none and pick
    /// up the default, so no schema migration is needed.
    /// </summary>
    public int AutoHideMinutes
    {
        get => _autoHideMinutes;
        set => _autoHideMinutes = WidgetAutoHideRules.ClampMinutes(value);
    }

    public bool IsLocked { get; set; }

    /// <summary>
    /// Category keys the owner chose not to show on the card face (settings
    /// toggles; empty = show everything). Display only: a hidden category
    /// is still compared against the baseline every round, still turns the
    /// overall lamp red when it goes missing, and is still named in the
    /// detail layer. Additive JSON field — older state files simply have
    /// none, so no schema migration is needed.
    /// </summary>
    public List<string> HiddenCategories { get; set; } = [];
    public WidgetAppearanceState Appearance { get; set; } = new();
    public double CornerRadius
    {
        get => _cornerRadius;
        set => _cornerRadius = WidgetAppearanceRules.CoerceCornerRadius(value);
    }
    public WindowPlacement Placement { get; set; } = new()
    {
        Left = 16,
        Top = 476,
        Width = 307,
        Height = 204
    };

    /// <summary>
    /// Stable hardware monitor key owning this card; null belongs to the primary screen.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScreenKey { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
