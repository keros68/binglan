using System.Text.Json;
using System.Text.Json.Serialization;
using BingLan.Core.Services;

namespace BingLan.Core.Models;

/// <summary>
/// A hardware roll-call card. The card itself holds no inventory: a headless
/// companion process next to the app scans the machine's hardware against a
/// baseline and writes a status file; this card only shows one icon and one
/// status dot per hardware category. The card is a standing watch post, so —
/// unlike to-do and note cards — it has no timed auto-hide.
/// </summary>
public sealed class RollCallWidgetState
{
    private double _cornerRadius = WidgetAppearanceRules.DefaultCornerRadius;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = WidgetTitleRules.DefaultRollCallTitle;

    /// <summary>Whether this card is hidden from the desktop while keeping its settings.</summary>
    public bool IsHidden { get; set; }

    public bool IsLocked { get; set; }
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
