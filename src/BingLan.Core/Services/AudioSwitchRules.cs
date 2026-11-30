namespace BingLan.Core.Services;

/// <summary>One live audio endpoint (output or input), as enumerated from the system.</summary>
public sealed record AudioEndpointInfo(string Id, string Name);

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
/// lands: the next endpoint in enumeration order that the owner has not
/// excluded. Everything here is machine-agnostic — no endpoint id or
/// name is ever baked in.
/// </summary>
public static class AudioSwitchRules
{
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
