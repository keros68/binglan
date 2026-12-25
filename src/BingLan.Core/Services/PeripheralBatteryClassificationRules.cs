using System.Globalization;
using System.Text.RegularExpressions;
using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>One raw battery reading sampled from a device node before container grouping.</summary>
public sealed record PeripheralBatteryNodeSample(
    string ContainerKey,
    string InstanceId,
    string Name,
    int Percent,
    bool Charging,
    DateTimeOffset? UpdatedUtc);

/// <summary>
/// Pure classification, name-cleaning, Bluetooth-address grouping, connection filtering and
/// display-truncation rules shared by native Windows peripheral battery readers and unit tests.
/// </summary>
public static partial class PeripheralBatteryClassificationRules
{
    private static readonly Guid MachineBaseContainerId = new("00000000-0000-0000-ffff-ffffffffffff");

    /// <summary>Audio endpoints are only present while the sound device they belong to is live.</summary>
    public const string AudioEndpointPrefix = "SWD\\MMDEVAPI";

    /// <summary>Machine batteries are out of scope; they have their own system battery indicator.</summary>
    private static readonly string[] HostBatteryPrefixes = ["BATTERY\\", "COMPOSITE_BATTERY\\"];

    /// <summary>Bus branches that can describe a peripheral or its live audio endpoint.</summary>
    private static readonly string[] CandidateInstancePrefixes =
    [
        "BTHLE\\",
        "BTHLEDEVICE\\",
        "BTHENUM\\",
        "BTHHFENUM\\",
        "HID\\",
        "USB\\",
        AudioEndpointPrefix
    ];

    /// <summary>Device enumerators that imply a Bluetooth device instance context.</summary>
    private static readonly string[] BluetoothEnumeratorPrefixes =
    [
        "BTHLE\\",
        "BTHLEDEVICE\\",
        "BTHENUM\\",
        "BTHHFENUM\\",
        "BTH\\"
    ];

    /// <summary>Non-Bluetooth bus prefixes whose 12-hex segments (e.g. USB serials) are never BT MACs.</summary>
    private static readonly string[] NonBluetoothEnumeratorPrefixes =
    [
        "USB\\",
        "PCI\\",
        "ACPI\\",
        "SWD\\",
        "ROOT\\",
        "STORAGE\\",
        "BATTERY\\",
        "COMPOSITE_BATTERY\\"
    ];

    // Only for a missing connection property. A confirmed link can report the same level for days.
    private static readonly TimeSpan RecentActivityWindow = TimeSpan.FromMinutes(5);

    /// <summary>Name suffixes Windows appends to profile/service nodes of one device.</summary>
    private static readonly string[] NameSuffixes =
    [
        " Hands-Free AG Audio",
        " Hands-Free AG",
        " Hands-Free",
        " Avrcp 传输",
        " Stereo",
        " 音频",
        " Audio",
        " A2DP",
        " 免提",
        " 服务"
    ];

    private static readonly string[] GenericNodeTokens =
    [
        "服务",
        "service",
        "profile",
        "配置文件",
        "gatt",
        "avrcp",
        "rfcomm",
        "枚举器",
        "enumerator",
        "角色",
        "role",
        "传输",
        "transport"
    ];

    private static readonly string[] MouseAsciiTokens = ["mouse", "mice", "trackball"];
    private static readonly string[] MouseCjkTokens = ["鼠标"];

    private static readonly string[] KeyboardAsciiTokens = ["keyboard", "keyboards", "keypad"];
    private static readonly string[] KeyboardCjkTokens = ["键盘"];

    private static readonly string[] GamepadAsciiTokens =
    [
        "gamepad",
        "gamepads",
        "controller",
        "controllers",
        "joystick",
        "dualshock",
        "dualsense"
    ];
    private static readonly string[] GamepadCjkTokens = ["手柄", "摇杆"];

    private static readonly string[] HeadsetAsciiTokens =
    [
        "headset",
        "headsets",
        "headphone",
        "headphones",
        "earbud",
        "earbuds",
        "earphone",
        "earphones",
        "airpod",
        "airpods",
        "airdots",
        "freebuds",
        "buds"
    ];
    private static readonly string[] HeadsetCjkTokens = ["耳机", "耳塞", "耳麦"];

    private static readonly string[] PhoneAsciiTokens = ["phone", "phones", "iphone", "smartphone", "smartphones"];
    private static readonly string[] PhoneCjkTokens = ["手机"];

    public static bool IsHostBattery(ReadOnlySpan<char> instanceId)
    {
        foreach (var prefix in HostBatteryPrefixes)
        {
            if (instanceId.StartsWith(prefix.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static bool IsCandidateInstance(ReadOnlySpan<char> instanceId)
    {
        if (instanceId.IsEmpty || IsHostBattery(instanceId))
        {
            return false;
        }
        foreach (var prefix in CandidateInstancePrefixes)
        {
            if (instanceId.StartsWith(prefix.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static bool IsAudioEndpoint(ReadOnlySpan<char> instanceId) =>
        instanceId.StartsWith(AudioEndpointPrefix.AsSpan(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Extracts a 12-hex Bluetooth address only when the path carries Bluetooth device-instance
    /// context (<c>BTHENUM</c>, <c>BTHLE</c>, <c>BTHLEDEVICE</c>, <c>BTHHFENUM</c>, <c>BTH\</c>,
    /// or a <c>DEV_</c> token on a non-USB/PCI/ACPI/SWD path such as Bluetooth HID hardware IDs),
    /// preventing USB serial numbers from being misgrouped as Bluetooth addresses.
    /// </summary>
    public static string? TryExtractBluetoothAddress(string? instanceIdOrHardwareId)
    {
        if (string.IsNullOrWhiteSpace(instanceIdOrHardwareId))
        {
            return null;
        }

        var span = instanceIdOrHardwareId.AsSpan().Trim();
        if (!HasBluetoothDeviceContext(span))
        {
            return null;
        }

        var match = BluetoothAddressPattern().Match(instanceIdOrHardwareId);
        if (!match.Success)
        {
            return null;
        }

        var mac = match.Groups[1].Value;
        return mac.Equals("000000000000", StringComparison.Ordinal)
            ? null
            : mac.ToLowerInvariant();
    }

    private static bool HasBluetoothDeviceContext(ReadOnlySpan<char> text)
    {
        foreach (var excluded in NonBluetoothEnumeratorPrefixes)
        {
            if (text.StartsWith(excluded.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        foreach (var prefix in BluetoothEnumeratorPrefixes)
        {
            if (text.StartsWith(prefix.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return ContainsDevToken(text);
    }

    private static bool ContainsDevToken(ReadOnlySpan<char> text)
    {
        const string token = "DEV_";
        var offset = 0;
        while (offset <= text.Length - token.Length)
        {
            var relative = text[offset..].IndexOf(token.AsSpan(), StringComparison.OrdinalIgnoreCase);
            if (relative < 0)
            {
                return false;
            }

            var index = offset + relative;
            if (index == 0 || text[index - 1] is '\\' or '_' or '&')
            {
                return true;
            }

            offset = index + token.Length;
        }
        return false;
    }

    /// <summary>
    /// Computes the stable container key used to merge multiple Windows device nodes of one
    /// physical peripheral: Bluetooth MAC first, then non-base Windows container GUID, finally
    /// a sanitized instance-prefix fallback.
    /// </summary>
    public static string ResolveGroupKey(string instanceId, Guid? containerId)
    {
        ArgumentNullException.ThrowIfNull(instanceId);

        if (TryExtractBluetoothAddress(instanceId) is { } address)
        {
            return "bt:" + address;
        }

        if (containerId is { } container && IsPeripheralContainer(container))
        {
            return "container:" + container.ToString("N");
        }

        return "node:" + FallbackContainerKey(instanceId);
    }

    public static bool IsPeripheralContainer(Guid id) => id != Guid.Empty && id != MachineBaseContainerId;

    public static bool IsBluetoothNode(string containerKey, string instanceId) =>
        containerKey.StartsWith("bt:", StringComparison.Ordinal)
        || BluetoothEnumeratorPrefixes.Any(prefix => instanceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>Container IDs are missing on some service nodes; fall back to the device prefix.</summary>
    public static string FallbackContainerKey(string instanceId)
    {
        var separator = instanceId.LastIndexOf('\\');
        var key = separator > 0 ? instanceId[..separator] : instanceId;
        var enumerator = key.IndexOf('\\');
        if (enumerator > 0 && key.Length > enumerator + 1 && HasBluetoothDeviceContext(key.AsSpan()))
        {
            var lastUnderscore = key.LastIndexOf('_');
            if (lastUnderscore > 0 && lastUnderscore < key.Length - 1)
            {
                return key[(lastUnderscore + 1)..];
            }
        }
        return key;
    }

    /// <summary>
    /// Classifies a peripheral from its container names and device class using ASCII letter-boundary
    /// matching (so e.g. <c>microphone</c> never matches <c>phone</c>, and generic <c>audio</c>
    /// never classifies USB DACs or soundcards as headsets).
    /// </summary>
    public static PeripheralDeviceKind ClassifyKind(string? text, string? className)
    {
        var combined = string.IsNullOrEmpty(className)
            ? text ?? string.Empty
            : string.IsNullOrEmpty(text)
                ? className
                : string.Concat(text, " ", className);
        if (combined.Length == 0)
        {
            return PeripheralDeviceKind.Other;
        }

        var haystack = combined.AsSpan();
        if (ContainsAnyAsciiToken(haystack, MouseAsciiTokens) || ContainsAnySubstring(haystack, MouseCjkTokens))
        {
            return PeripheralDeviceKind.Mouse;
        }
        if (ContainsAnyAsciiToken(haystack, KeyboardAsciiTokens) || ContainsAnySubstring(haystack, KeyboardCjkTokens))
        {
            return PeripheralDeviceKind.Keyboard;
        }
        if (ContainsAnyAsciiToken(haystack, GamepadAsciiTokens) || ContainsAnySubstring(haystack, GamepadCjkTokens))
        {
            return PeripheralDeviceKind.Gamepad;
        }
        if (ContainsAnyAsciiToken(haystack, HeadsetAsciiTokens) || ContainsAnySubstring(haystack, HeadsetCjkTokens))
        {
            return PeripheralDeviceKind.Headset;
        }
        if (ContainsAnyAsciiToken(haystack, PhoneAsciiTokens) || ContainsAnySubstring(haystack, PhoneCjkTokens))
        {
            return PeripheralDeviceKind.Phone;
        }
        return PeripheralDeviceKind.Other;
    }

    /// <summary>Strips Windows Bluetooth/audio profile suffixes from a device display name.</summary>
    public static string CleanDeviceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var value = name.Trim();
        bool trimmed;
        do
        {
            trimmed = false;
            foreach (var suffix in NameSuffixes)
            {
                if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    value = value[..^suffix.Length].TrimEnd();
                    trimmed = true;
                }
            }
        } while (trimmed && value.Length > 0);

        return value;
    }

    /// <summary>Service/profile nodes describe a function rather than the physical device name.</summary>
    public static bool IsGenericNodeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var span = name.AsSpan();
        foreach (var token in GenericNodeTokens)
        {
            if (IsAscii(token))
            {
                if (ContainsAsciiToken(span, token))
                {
                    return true;
                }
            }
            else if (span.Contains(token.AsSpan(), StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public static string SelectDisplayName(string? ownName, IEnumerable<string>? candidateNames)
    {
        var cleanedOwn = CleanDeviceName(ownName);
        if (cleanedOwn.Length != 0 && !IsGenericNodeName(cleanedOwn))
        {
            return cleanedOwn;
        }

        if (candidateNames is not null)
        {
            foreach (var candidate in candidateNames)
            {
                var cleaned = CleanDeviceName(candidate);
                if (cleaned.Length != 0 && !IsGenericNodeName(cleaned))
                {
                    return cleaned;
                }
            }
        }

        return cleanedOwn.Length != 0 ? cleanedOwn : "未命名设备";
    }

    /// <summary>
    /// Truncates a peripheral name for narrow battery ring labels without splitting surrogate pairs
    /// or combining text elements.
    /// </summary>
    public static string TruncateDisplayName(string? name, int maxElements = 3)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var trimmed = name.Trim();
        if (maxElements <= 0)
        {
            return string.Empty;
        }

        var enumerator = StringInfo.GetTextElementEnumerator(trimmed);
        var count = 0;
        var cutIndex = 0;
        while (enumerator.MoveNext())
        {
            count++;
            if (count <= maxElements)
            {
                cutIndex = enumerator.ElementIndex + enumerator.GetTextElement().Length;
            }
            else
            {
                return string.Concat(trimmed.AsSpan(0, cutIndex), "…");
            }
        }

        return trimmed;
    }

    /// <summary>Extracts the readable tail from a Windows INF <c>DeviceDesc</c> registry string.</summary>
    public static string? ParseRegistryDeviceDescription(string? rawDeviceDesc)
    {
        if (string.IsNullOrWhiteSpace(rawDeviceDesc))
        {
            return null;
        }

        var separator = rawDeviceDesc.LastIndexOf(';');
        var text = (separator >= 0 ? rawDeviceDesc[(separator + 1)..] : rawDeviceDesc).Trim();
        return text.Length == 0 || text.StartsWith('@') ? null : text;
    }

    public static string DescribeTransport(string instanceId)
    {
        var span = instanceId.AsSpan();
        foreach (var prefix in BluetoothEnumeratorPrefixes)
        {
            if (span.StartsWith(prefix.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return "蓝牙";
            }
        }
        if (span.StartsWith("USB".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            return "USB";
        }
        if (span.StartsWith("HID".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            return "HID";
        }
        return "系统";
    }

    /// <summary>Conservative fallback for callers with only device nodes and audio endpoints.</summary>
    public static bool IsConnected(
        string containerKey,
        string displayName,
        IReadOnlyList<string>? containerNodes,
        IReadOnlyList<string>? liveEndpointNames) =>
        !IsBluetoothGroup(containerKey, containerNodes)
        || HasBluetoothActivity(displayName, containerNodes, liveEndpointNames ?? [], null, DateTimeOffset.UtcNow);

    private static bool IsBluetoothGroup(string key, IReadOnlyList<string>? nodes) =>
        key.StartsWith("bt:", StringComparison.Ordinal)
        || nodes?.Any(node => IsBluetoothNode(key, node)) == true;

    // Paired radio, GATT and HID nodes may all outlive the connection.
    private static bool HasBluetoothActivity(
        string displayName,
        IReadOnlyList<string>? containerNodes,
        IReadOnlyList<string> liveEndpointNames,
        DateTimeOffset? updatedUtc,
        DateTimeOffset nowUtc)
    {
        if (containerNodes is null || containerNodes.Count == 0)
        {
            return false;
        }

        // A live audio endpoint is separate evidence even when the headset rarely reports a new level.
        if (updatedUtc is { } updated && updated <= nowUtc && nowUtc - updated <= RecentActivityWindow)
        {
            if (containerNodes.Any(node => node.StartsWith("BTHLE\\", StringComparison.OrdinalIgnoreCase)
                || node.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        if (displayName.Length < 3 || liveEndpointNames.Count == 0)
        {
            return false;
        }

        foreach (var endpoint in liveEndpointNames)
        {
            var name = endpoint;
            var start = endpoint.LastIndexOf('(');
            if (start >= 0 && endpoint.EndsWith(')'))
            {
                name = endpoint[(start + 1)..^1];
            }
            if (CleanDeviceName(name).Equals(displayName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Groups raw battery samples by container key, selects the freshest reading, resolves clean
    /// display names and device kinds, filters disconnected Bluetooth devices, and sorts stably.
    /// </summary>
    public static IReadOnlyList<PeripheralDevice> BuildDevices(
        IReadOnlyList<PeripheralBatteryNodeSample> batteryNodes,
        IReadOnlyDictionary<string, List<string>> namesByContainer,
        IReadOnlyDictionary<string, string> classesByContainer,
        IReadOnlyDictionary<string, List<string>> nodesByContainer,
        IReadOnlyList<string> liveEndpointNames,
        Func<string, PeripheralDeviceKind, PeripheralDeviceKind>? rememberKind = null,
        StringComparer? sortComparer = null,
        IReadOnlyDictionary<string, bool?>? bluetoothConnections = null,
        DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(batteryNodes);
        ArgumentNullException.ThrowIfNull(namesByContainer);
        ArgumentNullException.ThrowIfNull(classesByContainer);
        ArgumentNullException.ThrowIfNull(nodesByContainer);
        ArgumentNullException.ThrowIfNull(liveEndpointNames);

        var devices = new List<PeripheralDevice>();
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        foreach (var group in batteryNodes.GroupBy(node => node.ContainerKey, StringComparer.Ordinal))
        {
            var newest = group
                .OrderByDescending(node => node.UpdatedUtc ?? DateTimeOffset.MinValue)
                .ThenByDescending(node => node.Percent)
                .First();

            var names = namesByContainer.TryGetValue(group.Key, out var collected) ? collected : null;
            var displayName = SelectDisplayName(newest.Name, names);

            nodesByContainer.TryGetValue(group.Key, out var containerNodes);
            bool? connected = null;
            var bluetooth = bluetoothConnections?.TryGetValue(group.Key, out connected) == true
                || IsBluetoothGroup(group.Key, containerNodes)
                || IsBluetoothNode(group.Key, newest.InstanceId);
            var inferred = bluetooth && !connected.HasValue;
            if (connected == false || (inferred && !HasBluetoothActivity(
                displayName, containerNodes, liveEndpointNames, newest.UpdatedUtc, now)))
            {
                continue;
            }

            var className = classesByContainer.TryGetValue(group.Key, out var cls) ? cls : string.Empty;
            var combinedNames = names is { Count: > 0 } ? string.Join(' ', names) : displayName;
            var classified = ClassifyKind(combinedNames, className);
            var kind = rememberKind is not null ? rememberKind(group.Key, classified) : classified;

            devices.Add(new PeripheralDevice(
                group.Key,
                displayName,
                kind,
                DescribeTransport(newest.InstanceId),
                newest.Percent,
                group.Any(node => node.Charging),
                Asleep: false,
                Connected: true) { ConnectionInferred = inferred });
        }

        var comparer = sortComparer ?? StringComparer.CurrentCulture;
        devices.Sort((left, right) => comparer.Compare(left.Name, right.Name));
        return devices;
    }

    private static bool ContainsAnyAsciiToken(ReadOnlySpan<char> haystack, string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (ContainsAsciiToken(haystack, token))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsAsciiToken(ReadOnlySpan<char> haystack, string token)
    {
        var needle = token.AsSpan();
        var offset = 0;
        while (offset <= haystack.Length - needle.Length)
        {
            var relative = haystack[offset..].IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (relative < 0)
            {
                return false;
            }

            var start = offset + relative;
            var end = start + needle.Length;
            var leftOk = start == 0 || !char.IsAsciiLetter(haystack[start - 1]);
            var rightOk = end == haystack.Length || !char.IsAsciiLetter(haystack[end]);
            if (leftOk && rightOk)
            {
                return true;
            }

            offset = start + 1;
        }
        return false;
    }

    private static bool ContainsAnySubstring(ReadOnlySpan<char> haystack, string[] needles)
    {
        foreach (var needle in needles)
        {
            if (haystack.Contains(needle.AsSpan(), StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsAscii(string value)
    {
        foreach (var ch in value)
        {
            if (ch > 0x7F)
            {
                return false;
            }
        }
        return true;
    }

    [GeneratedRegex(@"(?:DEV_|_|&)([0-9A-F]{12})(?:&|_|\\|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BluetoothAddressPattern();
}
