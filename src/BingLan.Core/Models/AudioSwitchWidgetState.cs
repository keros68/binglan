using System.Text.Json;
using System.Text.Json.Serialization;
using BingLan.Core.Services;

namespace BingLan.Core.Models;

/// <summary>
/// An audio-switch card with two rows: the output row cycles the
/// computer's default playback device, the input row cycles the default
/// recording device (microphone). The card holds no device list of its
/// own — devices are enumerated live from the system, so the same card
/// works on any machine with any set of speakers, headsets and
/// microphones. The only per-card device data is which endpoints the
/// owner keeps out of each rotation.
/// </summary>
public sealed class AudioSwitchWidgetState
{
    private double _cornerRadius = WidgetAppearanceRules.DefaultCornerRadius;
    private int _autoHideMinutes;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = WidgetTitleRules.DefaultAudioSwitchTitle;

    /// <summary>Whether this card is hidden from the desktop while keeping its settings.</summary>
    public bool IsHidden { get; set; }

    /// <summary>
    /// Minutes the card may stay on the desktop after it appears before it hides itself;
    /// 0 disables timed auto-hide. Reappearing restarts the countdown. A switcher is a
    /// tool the owner reaches for, so unlike the standing information cards it does
    /// not auto-hide unless the owner turns the delay on.
    /// </summary>
    public int AutoHideMinutes
    {
        get => _autoHideMinutes;
        set => _autoHideMinutes = WidgetAutoHideRules.ClampMinutes(value);
    }

    /// <summary>
    /// Output (render) endpoint ids the owner keeps out of the click
    /// rotation (for example a monitor's HDMI audio that should never
    /// become the default by accident). Ids are machine-local endpoint
    /// identifiers; a stale id whose device is gone is simply ignored.
    /// Additive JSON field — older state files simply have none, so no
    /// schema migration is needed for the field itself.
    /// </summary>
    public List<string> ExcludedDeviceIds { get; set; } = [];

    /// <summary>
    /// Input (capture) endpoint ids kept out of the microphone rotation —
    /// the capture-side twin of <see cref="ExcludedDeviceIds"/>, and just
    /// as additive in the state file.
    /// </summary>
    public List<string> ExcludedInputDeviceIds { get; set; } = [];

    /// <summary>
    /// Output endpoint ids the owner has explicitly opted INTO the
    /// rotation although the built-in default rule would keep them out
    /// (today that rule covers only digital pass-through / S/PDIF
    /// endpoints — see AudioSwitchRules.IsExcludedByDefault). The rule
    /// applies only where the owner has expressed no preference: an id
    /// here beats the rule, an id in <see cref="ExcludedDeviceIds"/>
    /// beats both. Ids of ordinary devices never need to land here —
    /// leaving the exclusion list is their whole preference. Additive
    /// JSON field ("IncludedDeviceIds"), same as the exclusion lists.
    /// </summary>
    public List<string> IncludedDeviceIds { get; set; } = [];

    /// <summary>
    /// Input (capture) endpoint ids explicitly opted into the rotation —
    /// the capture-side twin of <see cref="IncludedDeviceIds"/>, stored
    /// as "IncludedInputDeviceIds".
    /// </summary>
    public List<string> IncludedInputDeviceIds { get; set; } = [];

    public bool IsLocked { get; set; }
    public WidgetAppearanceState Appearance { get; set; } = new();
    public double CornerRadius
    {
        get => _cornerRadius;
        set => _cornerRadius = WidgetAppearanceRules.CoerceCornerRadius(value);
    }
    public WindowPlacement Placement { get; set; } = new()
    {
        Left = 340,
        Top = 16,
        Width = 307,
        Height = 176
    };

    /// <summary>
    /// Stable hardware monitor key owning this card; null belongs to the primary screen.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScreenKey { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
