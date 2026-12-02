using System.Text.Json;
using System.Text.Json.Serialization;
using BingLan.Core.Services;

namespace BingLan.Core.Models;

/// <summary>
/// A clipboard-history card: the standing desktop face of the clipboard
/// history. The card holds no entries of its own — the App-side
/// <c>ClipboardHistoryService</c> owns the live list — it only carries the
/// usual card furniture (title, placement, appearance, timed auto-hide),
/// shaped exactly like the audio-switch card so the coordinator and the
/// settings page treat it the same way.
/// </summary>
public sealed class ClipboardWidgetState
{
    private double _cornerRadius = WidgetAppearanceRules.DefaultCornerRadius;
    private int _autoHideMinutes;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = WidgetTitleRules.DefaultClipboardTitle;

    /// <summary>Whether this card is hidden from the desktop while keeping its settings.</summary>
    public bool IsHidden { get; set; }

    /// <summary>
    /// Minutes the card may stay on the desktop after it appears before it hides itself;
    /// 0 disables timed auto-hide. Reappearing restarts the countdown. Like the
    /// audio-switch card it defaults to 0: the history is a tool the owner reaches
    /// for, so it stays put unless the owner turns the delay on.
    /// </summary>
    public int AutoHideMinutes
    {
        get => _autoHideMinutes;
        set => _autoHideMinutes = WidgetAutoHideRules.ClampMinutes(value);
    }

    public bool IsLocked { get; set; }
    public WidgetAppearanceState Appearance { get; set; } = new();
    public double CornerRadius
    {
        get => _cornerRadius;
        set => _cornerRadius = WidgetAppearanceRules.CoerceCornerRadius(value);
    }
    public WindowPlacement Placement { get; set; } = new()
    {
        Left = 664,
        Top = 16,
        Width = 340,
        Height = 300
    };

    /// <summary>
    /// Stable hardware monitor key owning this card; null belongs to the primary screen.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScreenKey { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
