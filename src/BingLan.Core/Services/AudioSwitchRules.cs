namespace BingLan.Core.Services;

/// <summary>
/// The physical form factor Windows reports for an endpoint in
/// PKEY_AudioEndpoint_FormFactor (mmdeviceapi.h, EndpointFormFactor).
/// The numeric values mirror the OS enumeration one to one, so the App
/// layer casts the raw property value straight across; anything the OS
/// (or the property read) cannot classify lands on UnknownFormFactor.
/// </summary>
public enum AudioEndpointFormFactor
{
    RemoteNetworkDevice = 0,
    Speakers = 1,
    LineLevel = 2,
    Headphones = 3,
    Microphone = 4,
    Headset = 5,
    Handset = 6,
    UnknownDigitalPassthrough = 7,

    /// <summary>
    /// A digital pass-through output (S/PDIF optical/coaxial): the
    /// endpoint only forwards a digital stream to an external decoder
    /// and makes no sound of its own. Named SPDIF in current SDK
    /// headers, DigitalPassThru in older ones — same value, 8.
    /// </summary>
    DigitalPassThru = 8,

    /// <summary>HDMI / DisplayPort display audio (DigitalAudioDisplayDevice in the SDK).</summary>
    DigitalAudioDisplayDevice = 9,
    UnknownFormFactor = 10
}

/// <summary>One live audio endpoint (output or input), as enumerated from the system.</summary>
public sealed record AudioEndpointInfo(
    string Id,
    string Name,
    AudioEndpointFormFactor FormFactor = AudioEndpointFormFactor.UnknownFormFactor);

/// <summary>Which glyph the audio-switch card shows for an endpoint.</summary>
public enum AudioEndpointIconKind
{
    Speaker,
    Headphones,
    Headset,
    Monitor,
    Bluetooth,
    Microphone
}

/// <summary>
/// Pure rotation rules for the audio-switch card. The card enumerates the
/// machine's active endpoints live (App layer) — outputs for the top row,
/// inputs for the bottom row — and these rules decide where one click
/// lands: the next endpoint in enumeration order that takes part in the
/// rotation. An endpoint stays out when the owner excluded it, and —
/// by built-in default rule — when it is a digital pass-through device
/// (S/PDIF): switching to one of those silences the machine unless an
/// external decoder hangs off it, so it only joins the rotation when
/// the owner explicitly opts it in. Everything here is machine-agnostic
/// — no endpoint id or name is ever baked in, and the default rule keys
/// off the OS-reported form factor alone, never off name keywords.
/// </summary>
public static class AudioSwitchRules
{
    /// <summary>
    /// True when the built-in default rule keeps this endpoint out of
    /// the rotation: digital pass-through endpoints (S/PDIF optical /
    /// coaxial) only. Every physical device — speakers, headsets,
    /// microphones, HDMI/DP monitor audio — is untouched by the rule.
    /// </summary>
    public static bool IsExcludedByDefault(AudioEndpointInfo device) =>
        device.FormFactor == AudioEndpointFormFactor.DigitalPassThru;

    /// <summary>
    /// Whether an endpoint takes part in the rotation once the owner's
    /// explicit choices are layered over the default rule: an explicit
    /// exclusion always wins; an explicit inclusion (opt-in) beats the
    /// default rule; with neither, the default rule decides.
    /// </summary>
    public static bool ParticipatesInRotation(
        AudioEndpointInfo device,
        IReadOnlyCollection<string> excludedIds,
        IReadOnlyCollection<string> includedIds)
    {
        if (excludedIds.Contains(device.Id))
        {
            return false;
        }
        if (includedIds.Contains(device.Id))
        {
            return true;
        }
        return !IsExcludedByDefault(device);
    }

    /// <summary>
    /// The effective exclusion set for one flow: the owner's explicit
    /// exclusions plus every active endpoint the default rule keeps out
    /// that the owner has not explicitly opted back in. Feed the result
    /// to <see cref="Rotation"/> / <see cref="Next"/> in place of the raw
    /// exclusion list.
    /// </summary>
    public static IReadOnlyCollection<string> EffectiveExcludedIds(
        IReadOnlyList<AudioEndpointInfo> active,
        IReadOnlyCollection<string> excludedIds,
        IReadOnlyCollection<string> includedIds)
    {
        var effective = new HashSet<string>(excludedIds, StringComparer.Ordinal);
        var included = includedIds as HashSet<string>
            ?? new HashSet<string>(includedIds, StringComparer.Ordinal);
        foreach (var device in active)
        {
            if (IsExcludedByDefault(device) && !included.Contains(device.Id))
            {
                effective.Add(device.Id);
            }
        }
        return effective;
    }

    /// <summary>The endpoints taking part in the click rotation, in order.</summary>
    public static IReadOnlyList<AudioEndpointInfo> Rotation(
        IReadOnlyList<AudioEndpointInfo> active,
        IReadOnlyCollection<string> excludedIds)
    {
        if (active.Count == 0)
        {
            return [];
        }
        var excluded = excludedIds as HashSet<string>
            ?? new HashSet<string>(excludedIds, StringComparer.Ordinal);
        return active.Where(device => !excluded.Contains(device.Id)).ToList();
    }

    /// <summary>
    /// The endpoint one click should make the default: the one after the
    /// current default inside the rotation, wrapping around. When the
    /// current default is not part of the rotation (excluded, or a device
    /// the card has never seen), the rotation's first endpoint wins.
    /// Null when the rotation is empty or holds only the current device.
    /// </summary>
    public static AudioEndpointInfo? Next(
        IReadOnlyList<AudioEndpointInfo> active,
        IReadOnlyCollection<string> excludedIds,
        string? currentDefaultId)
    {
        var rotation = Rotation(active, excludedIds);
        if (rotation.Count == 0)
        {
            return null;
        }
        var index = -1;
        for (var i = 0; i < rotation.Count; i++)
        {
            if (string.Equals(rotation[i].Id, currentDefaultId, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }
        if (index < 0)
        {
            return rotation[0];
        }
        return rotation.Count == 1 ? null : rotation[(index + 1) % rotation.Count];
    }

    /// <summary>
    /// Icon kind from the endpoint's friendly name. Windows names carry the
    /// device family in plain words ("耳机", "Headphones", "HDMI", …), which
    /// is the only machine-independent signal available; anything unknown
    /// falls back to a plain speaker.
    /// </summary>
    public static AudioEndpointIconKind ClassifyIcon(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return AudioEndpointIconKind.Speaker;
        }
        if (ContainsAny(name, "Hands-Free", "Hands Free", "免提", "Eyewear", "眼镜"))
        {
            return AudioEndpointIconKind.Headset;
        }
        if (ContainsAny(name, "耳机", "Headphone", "Headset", "Earphone", "耳麦"))
        {
            return AudioEndpointIconKind.Headphones;
        }
        if (ContainsAny(name, "HDMI", "DisplayPort", "显示器", "Monitor"))
        {
            return AudioEndpointIconKind.Monitor;
        }
        if (ContainsAny(name, "蓝牙", "Bluetooth"))
        {
            return AudioEndpointIconKind.Bluetooth;
        }
        return AudioEndpointIconKind.Speaker;
    }

    /// <summary>
    /// Icon kind for a capture (input) endpoint, from its friendly name —
    /// the input-side twin of <see cref="ClassifyIcon"/>. Anything unknown
    /// falls back to a plain microphone, which is what most capture
    /// endpoints are.
    /// </summary>
    public static AudioEndpointIconKind ClassifyInputIcon(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return AudioEndpointIconKind.Microphone;
        }
        if (ContainsAny(name, "Hands-Free", "Hands Free", "免提", "Eyewear", "眼镜"))
        {
            return AudioEndpointIconKind.Headset;
        }
        if (ContainsAny(name, "耳机", "Headphone", "Headset", "Earphone", "耳麦"))
        {
            return AudioEndpointIconKind.Headphones;
        }
        if (ContainsAny(name, "蓝牙", "Bluetooth"))
        {
            return AudioEndpointIconKind.Bluetooth;
        }
        return AudioEndpointIconKind.Microphone;
    }

    private static bool ContainsAny(string text, params string[] needles) =>
        needles.Any(needle => text.Contains(needle, StringComparison.OrdinalIgnoreCase));
}
