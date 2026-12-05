using System.Runtime.InteropServices;
using System.Text;
using BingLan.Core.Models;
using Microsoft.Win32;

namespace BingLan.Core.Services;

/// <summary>
/// Reads the battery levels Windows itself already collected for Bluetooth and HID
/// peripherals (the same numbers Settings shows under “Bluetooth &amp; devices”), so the
/// top bar needs neither BatteryHub nor MyFinder.
/// </summary>
/// <remarks>
/// Windows keeps these readings as device properties, keyed by the AEP battery property set
/// <c>{104EA319-6EE2-4701-BD47-8DDBF425BBE5}</c>: id 2 is the percentage (byte), id 3 the
/// charging flag (boolean, optional) and id 7 the timestamp of the last update (FILETIME).
/// The values are cached by the Bluetooth/HID stack, so reading them is instant and never
/// triggers a new radio connection. A paired Bluetooth device keeps its node after it has been
/// switched off, so presence alone is not enough: its last reading would stay visible for days.
/// A device therefore only counts as connected when something of it is actually alive right now —
/// a live radio/GATT node, a HID collection, or an active audio endpoint carrying its name.
/// </remarks>
public sealed partial class WindowsPeripheralBatteryReader
{
    private static readonly Guid BatteryPropertySet = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5");
    private const uint BatteryPercentId = 2, BatteryChargingId = 3, BatteryUpdatedId = 7;

    private static readonly Guid DevicePropertySet = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
    private const uint DeviceDescriptionId = 2, DeviceClassId = 9, DeviceFriendlyNameId = 14;

    private static readonly Guid ContainerPropertySet = new("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C");
    private const uint ContainerIdId = 2;

    /// <summary>Audio endpoints are only present while the sound device they belong to is live.</summary>
    private const string AudioEndpointPrefix = "SWD\\MMDEVAPI";

    /// <summary>Nodes that only exist while a Bluetooth link (radio, GATT, HID) is established.</summary>
    private static readonly string[] LiveNodePrefixes = ["BTHLE", "HID\\", "USB\\"];

    private const uint DevPropTypeByte = 3, DevPropTypeFileTime = 0x10, DevPropTypeBoolean = 0x11,
        DevPropTypeString = 0x12, DevPropTypeGuid = 0x0D;
    private const uint CmGetIdListFilterPresent = 0x00000100;

    /// <summary>Name suffixes Windows appends to profile/service nodes of one device.</summary>
    private static readonly string[] NameSuffixes =
    [
        " Hands-Free AG Audio", " Hands-Free AG", " Hands-Free", " Avrcp 传输",
        " Stereo", " 音频", " Audio", " A2DP", " 免提", " 服务"
    ];

    /// <summary>Always treat the machine's own battery as out of scope; it has its own widget.</summary>
    private static readonly string[] HostBatteryPrefixes = ["BATTERY\\", "COMPOSITE_BATTERY\\"];

    /// <summary>
    /// Bus branches that can describe a peripheral. The device tree holds thousands of nodes
    /// (PCI, ACPI, root devices, software devices); only these can carry a peripheral battery,
    /// and skipping the rest keeps one scan in the low milliseconds instead of seconds.
    /// </summary>
    private static readonly string[] CandidateInstancePrefixes =
        ["BTHLE\\", "BTHENUM\\", "BTHHFENUM\\", "HID\\", "USB\\", "SWD\\MMDEVAPI"];

    /// <summary>
    /// A Bluetooth device only describes itself (its HID collection) while it is awake, so the
    /// kind it was last seen as is remembered per device instead of flipping back to "other"
    /// every time it goes idle.
    /// </summary>
    private static readonly Dictionary<string, PeripheralDeviceKind> KnownKinds = new(StringComparer.Ordinal);

    /// <summary>Device registry class that holds the HID collections of Bluetooth peripherals.</summary>
    private const string RegistryHidRoot = @"SYSTEM\CurrentControlSet\Enum\HID";

    public PeripheralBatterySnapshot Read(CancellationToken cancellationToken = default)
    {
        var devices = new List<PeripheralDevice>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            var presentIds = new HashSet<string>(EnumerateDeviceIds(presentOnly: true), StringComparer.OrdinalIgnoreCase);
            var namesByContainer = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var classesByContainer = new Dictionary<string, string>(StringComparer.Ordinal);
            var nodesByContainer = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var liveEndpointNames = new List<string>();
            var batteryNodes = new List<BatteryNode>();

            // Only live nodes can carry a reading, and the device tree holds thousands of nodes
            // (PCI, ACPI, root, software): walking just the live branches keeps a scan cheap.
            foreach (var instanceId in presentIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsHostBattery(instanceId)) continue;
                if (!IsCandidateInstance(instanceId)) continue;
                if (CM_Locate_DevNodeW(out var devInst, instanceId, 0) != 0) continue;

                var container = GroupKeyFor(instanceId, devInst);
                var className = ReadString(devInst, DevicePropertySet, DeviceClassId) ?? string.Empty;
                var friendly = ReadString(devInst, DevicePropertySet, DeviceFriendlyNameId);
                var description = ReadString(devInst, DevicePropertySet, DeviceDescriptionId);

                AddName(namesByContainer, container, friendly);
                AddName(namesByContainer, container, description);
                if (className.Length != 0) classesByContainer[container] = className;

                if (!nodesByContainer.TryGetValue(container, out var nodes))
                {
                    nodesByContainer[container] = nodes = [];
                }
                nodes.Add(instanceId);

                if (instanceId.StartsWith(AudioEndpointPrefix, StringComparison.OrdinalIgnoreCase)
                    && friendly is { Length: > 0 })
                {
                    liveEndpointNames.Add(friendly);
                }

                var percent = ReadByte(devInst, BatteryPropertySet, BatteryPercentId);
                if (percent is null or > 100) continue;

                batteryNodes.Add(new BatteryNode(
                    container,
                    instanceId,
                    friendly ?? description ?? string.Empty,
                    percent.Value,
                    ReadBoolean(devInst, BatteryPropertySet, BatteryChargingId) ?? false,
                    ReadFileTime(devInst, BatteryPropertySet, BatteryUpdatedId)));
            }

            // A sleeping Bluetooth mouse drops out of the enumerated device tree, so its HID
            // collections — the only place that says "mouse" — are unreadable at that moment.
            // The device registry keeps them, which is what tells the last seen kind from a
            // bare "other".
            AddRegistryDeviceNames(namesByContainer);

            foreach (var group in batteryNodes.GroupBy(node => node.ContainerKey, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var newest = group
                    .OrderByDescending(node => node.UpdatedUtc ?? DateTime.MinValue)
                    .ThenByDescending(node => node.Percent)
                    .First();

                var ownName = CleanName(newest.Name);
                var names = namesByContainer.TryGetValue(group.Key, out var collected) ? collected : [];
                var name = ownName.Length != 0 && !IsGenericNodeName(ownName)
                    ? ownName
                    : names.Select(CleanName).FirstOrDefault(candidate => candidate.Length != 0 && !IsGenericNodeName(candidate))
                        ?? (ownName.Length != 0 ? ownName : "未命名设备");

                var className = classesByContainer.TryGetValue(group.Key, out var value) ? value : string.Empty;
                var kind = RememberKind(group.Key, ClassifyKind(string.Join(' ', names), className));

                // A paired headset keeps its node (and its last reading) while it is switched off;
                // only list it again once part of the link is actually live.
                if (!IsConnected(group.Key, name, nodesByContainer, liveEndpointNames)) continue;

                if (!seenKeys.Add(group.Key)) continue;
                devices.Add(new PeripheralDevice(
                    group.Key,
                    name,
                    kind,
                    DescribeTransport(newest.InstanceId),
                    newest.Percent,
                    group.Any(node => node.Charging),
                    Asleep: false,
                    Connected: true));
            }

            devices.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.CurrentCulture));
            return new PeripheralBatterySnapshot(PeripheralBatteryStatus.Fresh, devices, DateTimeOffset.Now);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new PeripheralBatterySnapshot(
                PeripheralBatteryStatus.SourceUnavailable,
                Array.Empty<PeripheralDevice>(),
                null,
                ErrorMessage: "无法读取 Windows 设备电量。");
        }
    }

    public Task<PeripheralBatterySnapshot?> ReadSnapshotAsync(CancellationToken cancellationToken) =>
        Task.Run<PeripheralBatterySnapshot?>(() => Read(cancellationToken), cancellationToken);

    /// <summary>
    /// Decides whether a device is connected right now. Bluetooth devices stay enumerated while
    /// they are switched off, so they only count as connected when a live part of the link is
    /// present: a radio/GATT node, a HID collection, or an active audio endpoint under its name.
    /// Wired peripherals are connected as long as they are present.
    /// </summary>
    private static bool IsConnected(
        string containerKey,
        string name,
        Dictionary<string, List<string>> nodesByContainer,
        List<string> liveEndpointNames)
    {
        if (!containerKey.StartsWith("bt:", StringComparison.Ordinal)) return true;
        if (!nodesByContainer.TryGetValue(containerKey, out var nodes) || nodes.Count == 0) return false;

        if (nodes.Any(id => LiveNodePrefixes.Any(prefix => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))))
        {
            return true;
        }

        // A headset keeps its profile nodes while switched off, but its audio endpoints vanish.
        return name.Length >= 3
            && liveEndpointNames.Any(endpoint => endpoint.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Adds the descriptions of Bluetooth HID collections out of the device registry. Windows
    /// only keeps them in the live device tree while the device is awake, and they are the only
    /// hint that a Bluetooth address belongs to a mouse, a keyboard or a gamepad.
    /// </summary>
    private static void AddRegistryDeviceNames(Dictionary<string, List<string>> namesByContainer)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(RegistryHidRoot);
            if (root is null) return;

            foreach (var hardwareId in root.GetSubKeyNames())
            {
                if (BluetoothAddressPattern().Match(hardwareId) is not { Success: true } match) continue;
                using var hardware = root.OpenSubKey(hardwareId);
                if (hardware is null) continue;

                foreach (var instanceId in hardware.GetSubKeyNames())
                {
                    using var instance = hardware.OpenSubKey(instanceId);
                    var description = instance?.GetValue("DeviceDesc") as string;
                    if (description is null) continue;

                    // “@msmouse.inf,%hid.mousedevice%;HID-compliant mouse” → the readable tail.
                    var separator = description.LastIndexOf(';');
                    var text = separator >= 0 ? description[(separator + 1)..] : description;
                    if (text.StartsWith('@')) continue;

                    AddName(namesByContainer, "bt:" + match.Groups[1].Value.ToLowerInvariant(), text);
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            // Registry access is best effort: the reader still works without the kind hint.
        }
    }

    private static PeripheralDeviceKind RememberKind(string containerKey, PeripheralDeviceKind kind)
    {
        lock (KnownKinds)
        {
            if (kind != PeripheralDeviceKind.Other)
            {
                KnownKinds[containerKey] = kind;
                return kind;
            }
            return KnownKinds.TryGetValue(containerKey, out var remembered) ? remembered : kind;
        }
    }

    /// <summary>Classifies a device from every name and class in its container.</summary>
    public static PeripheralDeviceKind ClassifyKind(string text, string? className)
    {
        var haystack = (text + " " + (className ?? string.Empty)).ToLowerInvariant();
        if (Contains(haystack, "mouse", "鼠标")) return PeripheralDeviceKind.Mouse;
        if (Contains(haystack, "keyboard", "键盘")) return PeripheralDeviceKind.Keyboard;
        if (Contains(haystack, "gamepad", "controller", "手柄", "摇杆")) return PeripheralDeviceKind.Gamepad;
        if (Contains(haystack, "headset", "headphone", "earbud", "earphone", "airpod", "airdots",
                "buds", "耳机", "耳塞", "audio", "headset")) return PeripheralDeviceKind.Headset;
        if (Contains(haystack, "phone", "手机")) return PeripheralDeviceKind.Phone;
        return PeripheralDeviceKind.Other;
    }

    private static bool Contains(string haystack, params string[] needles) =>
        needles.Any(needle => haystack.Contains(needle, StringComparison.Ordinal));

    private static bool IsHostBattery(string instanceId) =>
        HostBatteryPrefixes.Any(prefix => instanceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static bool IsCandidateInstance(string instanceId) =>
        CandidateInstancePrefixes.Any(prefix => instanceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static void AddName(Dictionary<string, List<string>> names, string container, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        if (!names.TryGetValue(container, out var list))
        {
            names[container] = list = [];
        }
        if (!list.Contains(name, StringComparer.Ordinal)) list.Add(name);
    }

    private static string CleanName(string name)
    {
        var value = name.Trim();
        foreach (var suffix in NameSuffixes)
        {
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                value = value[..^suffix.Length].TrimEnd();
            }
        }
        return value;
    }

    /// <summary>Service/profile nodes describe a function, not the device the user picked.</summary>
    private static bool IsGenericNodeName(string name) =>
        Contains(name.ToLowerInvariant(), "服务", "service", "profile", "配置文件", "gatt", "avrcp",
            "rfcomm", "枚举器", "enumerator", "角色", "role", "传输", "transport");

    private static string DescribeTransport(string instanceId)
    {
        if (instanceId.StartsWith("BTHLE", StringComparison.OrdinalIgnoreCase)
            || instanceId.StartsWith("BTHENUM", StringComparison.OrdinalIgnoreCase)
            || instanceId.StartsWith("BTH\\", StringComparison.OrdinalIgnoreCase))
        {
            return "蓝牙";
        }
        if (instanceId.StartsWith("USB", StringComparison.OrdinalIgnoreCase)) return "USB";
        if (instanceId.StartsWith("HID", StringComparison.OrdinalIgnoreCase)) return "HID";
        return "系统";
    }

    /// <summary>
    /// Groups the nodes of one physical device. A Bluetooth address carries across the radio
    /// node, the GATT service nodes and the HID collection nodes, which is what lets a mouse be
    /// recognised as a mouse; USB devices fall back to their container id.
    /// </summary>
    private static string GroupKeyFor(string instanceId, uint devInst)
    {
        if (BluetoothAddressKey(instanceId) is { } address) return "bt:" + address;
        if (ReadGuid(devInst, ContainerPropertySet, ContainerIdId) is { } container
            && container != Guid.Empty
            && container.ToString("N") is not "0000000000000000ffffffffffffffff")
        {
            return "container:" + container.ToString("N");
        }
        return "node:" + FallbackContainerKey(instanceId);
    }

    private static string? BluetoothAddressKey(string instanceId)
    {
        var match = BluetoothAddressPattern().Match(instanceId);
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?:DEV_|_|&)([0-9A-F]{12})(?:&|_|\\|$)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex BluetoothAddressPattern();

    /// <summary>Container ids are missing on some service nodes; group by instance prefix then.</summary>
    private static string FallbackContainerKey(string instanceId)
    {
        var separator = instanceId.LastIndexOf('\\');
        var key = separator > 0 ? instanceId[..separator] : instanceId;
        var enumerator = key.IndexOf('\\');
        if (enumerator > 0 && key.Length > enumerator + 1)
        {
            // BTHENUM\{...}_DEV_VID&..._PID&..._REV&..._<bluetooth address>: the address is the device.
            var lastUnderscore = key.LastIndexOf('_');
            if (lastUnderscore > 0 && lastUnderscore < key.Length - 1) return key[(lastUnderscore + 1)..];
        }
        return key;
    }

    private static string[] EnumerateDeviceIds(bool presentOnly)
    {
        var flags = presentOnly ? CmGetIdListFilterPresent : 0u;
        if (CM_Get_Device_ID_List_SizeW(out var length, null, flags) != 0 || length == 0)
        {
            return [];
        }

        var buffer = new char[length];
        if (CM_Get_Device_ID_ListW(null, buffer, length, flags) != 0)
        {
            return [];
        }

        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static byte[]? ReadRaw(uint devInst, Guid propertySet, uint propertyId, out uint type)
    {
        type = 0;
        var key = new DevPropKey { FormatId = propertySet, PropertyId = propertyId };
        uint size = 0;
        // The first probe returns CR_BUFFER_SMALL and fills in the required size.
        _ = CM_Get_DevNode_PropertyW(devInst, ref key, out type, null, ref size, 0);
        if (size is 0 or > 4096)
        {
            return null;
        }

        var buffer = new byte[size];
        return CM_Get_DevNode_PropertyW(devInst, ref key, out type, buffer, ref size, 0) == 0 ? buffer : null;
    }

    private static int? ReadByte(uint devInst, Guid propertySet, uint propertyId)
    {
        var raw = ReadRaw(devInst, propertySet, propertyId, out var type);
        return raw is { Length: > 0 } && type == DevPropTypeByte ? raw[0] : null;
    }

    private static bool? ReadBoolean(uint devInst, Guid propertySet, uint propertyId)
    {
        var raw = ReadRaw(devInst, propertySet, propertyId, out var type);
        return raw is { Length: > 0 } && type == DevPropTypeBoolean ? raw[0] != 0 : null;
    }

    private static DateTimeOffset? ReadFileTime(uint devInst, Guid propertySet, uint propertyId)
    {
        var raw = ReadRaw(devInst, propertySet, propertyId, out var type);
        if (raw is not { Length: >= 8 } || type != DevPropTypeFileTime) return null;
        var fileTime = BitConverter.ToInt64(raw, 0);
        if (fileTime <= 0) return null;
        try
        {
            return new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static string? ReadString(uint devInst, Guid propertySet, uint propertyId)
    {
        var raw = ReadRaw(devInst, propertySet, propertyId, out var type);
        if (raw is not { Length: > 1 } || type != DevPropTypeString) return null;
        var value = Encoding.Unicode.GetString(raw).TrimEnd('\0');
        return value.Length == 0 ? null : value;
    }

    private static Guid? ReadGuid(uint devInst, Guid propertySet, uint propertyId)
    {
        var raw = ReadRaw(devInst, propertySet, propertyId, out var type);
        return raw is { Length: 16 } && type == DevPropTypeGuid ? new Guid(raw) : null;
    }

    private sealed record BatteryNode(
        string ContainerKey,
        string InstanceId,
        string Name,
        int Percent,
        bool Charging,
        DateTimeOffset? UpdatedUtc);

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(out uint length, string? filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string? filter, char[] buffer, uint length, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string instanceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_DevNode_PropertyW")]
    private static extern int CM_Get_DevNode_PropertyW(
        uint devInst, ref DevPropKey key, out uint type, byte[]? buffer, ref uint size, uint flags);
}
