using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using BingLan.App.TopBar;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Microsoft.Win32;

namespace BingLan.App.Interop;

/// <summary>
/// Reads Windows-native Bluetooth and HID peripheral battery properties via CfgMgr32
/// (<c>DEVPKEY_Bluetooth_Battery</c> / AEP battery property set
/// <c>{104EA319-6EE2-4701-BD47-8DDBF425BBE5}</c>) without requiring external helper executables.
/// </summary>
public sealed class WindowsPeripheralBatteryReader
{
    public string? OctansPath { get; init; }

    private static readonly Guid BatteryPropertySet = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5");
    private const uint BatteryPercentId = 2;
    private const uint BatteryChargingId = 3;
    private const uint BatteryUpdatedId = 7;

    private static readonly Guid DevicePropertySet = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
    private const uint DeviceDescriptionId = 2;
    private const uint DeviceClassId = 9;
    private const uint DeviceFriendlyNameId = 14;

    private static readonly Guid ContainerPropertySet = new("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C");
    private const uint ContainerIdId = 2;
    private const uint DevObjectTypeDeviceContainer = 2;
    private static readonly DevPropCompKey ContainerConnected = new()
    {
        Key = new DevPropKey { FormatId = new Guid("78C34FC8-104A-4ACA-9EA4-524D52996E57"), PropertyId = 55 }
    };

    private const uint DevPropTypeByte = 3;
    private const uint DevPropTypeGuid = 0x0D;
    private const uint DevPropTypeFileTime = 0x10;
    private const uint DevPropTypeBoolean = 0x11;
    private const uint DevPropTypeString = 0x12;

    private const uint CmGetIdListFilterEnumerator = 0x00000001;
    private const uint CmGetIdListFilterPresent = 0x00000100;
    private const int CrSuccess = 0;
    private const int CrBufferSmall = 0x0000001A;

    private const uint MaxDeviceIdListChars = 262_144;
    private const int InitialPropertyScratchBytes = 512;
    private const int MaxPropertyBytes = 4096;
    private const int MaxKnownKindsEntries = 256;

    /// <summary>
    /// Peripheral enumerators queried individually so CfgMgr32 never enumerates the full system
    /// device tree (PCI, ACPI, storage, root) into an LOH buffer.
    /// </summary>
    private static readonly string[] PeripheralEnumerators =
    [
        "BTHLE",
        "BTHENUM",
        "BTHLEDEVICE",
        "BTHHFENUM",
        "HID",
        "USB",
        "SWD"
    ];

    /// <summary>Read-only device registry root storing Bluetooth HID collection descriptions.</summary>
    private const string RegistryHidRoot = @"SYSTEM\CurrentControlSet\Enum\HID";

    private static readonly Dictionary<string, PeripheralDeviceKind> KnownKinds = new(StringComparer.Ordinal);

    public PeripheralBatterySnapshot Read(CancellationToken cancellationToken = default)
    {
        var windows = ReadWindows(cancellationToken);
        if (string.IsNullOrEmpty(OctansPath)) return windows;
        cancellationToken.ThrowIfCancellationRequested();
        return OctansBatteryFile.Read(OctansPath, windows);
    }

    private static PeripheralBatterySnapshot ReadWindows(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new PeripheralBatterySnapshot(
                PeripheralBatteryStatus.SourceUnavailable,
                Array.Empty<PeripheralDevice>(),
                null,
                ErrorMessage: "仅支持在 Windows 上读取系统外设电量。");
        }

        byte[]? scratch = null;
        try
        {
            var presentIds = EnumeratePeripheralDeviceIds(cancellationToken);
            var namesByContainer = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var classesByContainer = new Dictionary<string, string>(StringComparer.Ordinal);
            var nodesByContainer = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var containerIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
            var bluetoothIds = new HashSet<Guid>();
            var liveEndpointNames = new List<string>();
            var batteryNodes = new List<PeripheralBatteryNodeSample>();

            scratch = ArrayPool<byte>.Shared.Rent(InitialPropertyScratchBytes);

            foreach (var instanceId in presentIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (CM_Locate_DevNodeW(out var devInst, instanceId, 0) != CrSuccess)
                {
                    continue;
                }

                var containerId = ReadGuid(devInst, ContainerPropertySet, ContainerIdId, ref scratch);
                var container = PeripheralBatteryClassificationRules.ResolveGroupKey(instanceId, containerId);
                if (containerId is { } id && PeripheralBatteryClassificationRules.IsPeripheralContainer(id))
                {
                    // Prefer the radio's physical container if a profile reports a different one.
                    if (instanceId.StartsWith(@"BTHLE\DEV_", StringComparison.OrdinalIgnoreCase)
                        || instanceId.StartsWith(@"BTHENUM\DEV_", StringComparison.OrdinalIgnoreCase))
                        containerIds[container] = id;
                    else
                        containerIds.TryAdd(container, id);
                    if (PeripheralBatteryClassificationRules.IsBluetoothNode(container, instanceId))
                        bluetoothIds.Add(id);
                }
                var className = ReadString(devInst, DevicePropertySet, DeviceClassId, ref scratch) ?? string.Empty;
                var friendly = ReadString(devInst, DevicePropertySet, DeviceFriendlyNameId, ref scratch);
                var description = ReadString(devInst, DevicePropertySet, DeviceDescriptionId, ref scratch);

                AddName(namesByContainer, container, friendly);
                AddName(namesByContainer, container, description);
                if (className.Length != 0)
                {
                    classesByContainer[container] = className;
                }

                if (!nodesByContainer.TryGetValue(container, out var nodes))
                {
                    nodesByContainer[container] = nodes = [];
                }
                nodes.Add(instanceId);

                if (PeripheralBatteryClassificationRules.IsAudioEndpoint(instanceId.AsSpan())
                    && friendly is { Length: > 0 })
                {
                    liveEndpointNames.Add(friendly);
                }

                var percent = ReadByte(devInst, BatteryPropertySet, BatteryPercentId, ref scratch);
                if (percent is null or > 100)
                {
                    continue;
                }

                batteryNodes.Add(new PeripheralBatteryNodeSample(
                    container,
                    instanceId,
                    friendly ?? description ?? string.Empty,
                    percent.Value,
                    ReadBoolean(devInst, BatteryPropertySet, BatteryChargingId, ref scratch) ?? false,
                    ReadFileTime(devInst, BatteryPropertySet, BatteryUpdatedId, ref scratch)));
            }

            // A HID child may share the Bluetooth container without carrying its address.
            var connections = new Dictionary<string, bool?>(StringComparer.Ordinal);
            var byId = new Dictionary<Guid, bool?>();
            foreach (var sample in batteryNodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!containerIds.TryGetValue(sample.ContainerKey, out var id) || !bluetoothIds.Contains(id))
                    continue;

                if (!byId.TryGetValue(id, out var connected))
                    byId[id] = connected = ReadContainerConnection(id);
                connections[sample.ContainerKey] = connected;
            }

            if (batteryNodes.Count > 0)
            {
                AddRegistryDeviceNames(namesByContainer, cancellationToken);
            }

            var devices = PeripheralBatteryClassificationRules.BuildDevices(
                batteryNodes,
                namesByContainer,
                classesByContainer,
                nodesByContainer,
                liveEndpointNames,
                RememberKind,
                bluetoothConnections: connections);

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
        finally
        {
            if (scratch is not null)
            {
                ArrayPool<byte>.Shared.Return(scratch);
            }
        }
    }

    public Task<PeripheralBatterySnapshot?> ReadSnapshotAsync(CancellationToken cancellationToken) =>
        Task.Run<PeripheralBatterySnapshot?>(() => Read(cancellationToken), cancellationToken);

    private static HashSet<string> EnumeratePeripheralDeviceIds(CancellationToken cancellationToken)
    {
        var results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const uint flags = CmGetIdListFilterEnumerator | CmGetIdListFilterPresent;

        foreach (var enumerator in PeripheralEnumerators)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectDeviceIdsForEnumerator(enumerator, flags, results, cancellationToken);
        }

        return results;
    }

    private static void CollectDeviceIdsForEnumerator(
        string enumerator,
        uint flags,
        HashSet<string> results,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CM_Get_Device_ID_List_SizeW(out var length, enumerator, flags) != CrSuccess
                || length <= 1
                || length > MaxDeviceIdListChars)
            {
                return;
            }

            var buffer = ArrayPool<char>.Shared.Rent((int)length);
            try
            {
                buffer[0] = '\0';
                var status = CM_Get_Device_ID_ListW(enumerator, buffer, (uint)buffer.Length, flags);
                if (status == CrBufferSmall)
                {
                    continue;
                }
                if (status != CrSuccess)
                {
                    return;
                }

                ParseMultiSzDeviceIds(buffer.AsSpan(0, buffer.Length), results);
                return;
            }
            finally
            {
                ArrayPool<char>.Shared.Return(buffer);
            }
        }
    }

    private static void ParseMultiSzDeviceIds(ReadOnlySpan<char> span, HashSet<string> results)
    {
        var remaining = span;
        while (!remaining.IsEmpty)
        {
            var terminator = remaining.IndexOf('\0');
            if (terminator <= 0)
            {
                break;
            }

            var entry = remaining[..terminator];
            if (PeripheralBatteryClassificationRules.IsCandidateInstance(entry))
            {
                results.Add(entry.ToString());
            }

            remaining = remaining[(terminator + 1)..];
        }
    }

    /// <summary>
    /// Adds read-only Bluetooth HID descriptions from the Windows device registry so sleeping
    /// Bluetooth peripherals retain their mouse/keyboard/gamepad classification.
    /// </summary>
    private static void AddRegistryDeviceNames(
        Dictionary<string, List<string>> namesByContainer,
        CancellationToken cancellationToken)
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(RegistryHidRoot, writable: false);
            if (root is null)
            {
                return;
            }

            foreach (var hardwareId in root.GetSubKeyNames())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (PeripheralBatteryClassificationRules.TryExtractBluetoothAddress(hardwareId) is not { } address)
                {
                    continue;
                }

                using var hardware = root.OpenSubKey(hardwareId, writable: false);
                if (hardware is null)
                {
                    continue;
                }

                var containerKey = "bt:" + address;
                foreach (var instanceId in hardware.GetSubKeyNames())
                {
                    using var instance = hardware.OpenSubKey(instanceId, writable: false);
                    var description = instance?.GetValue("DeviceDesc") as string;
                    if (PeripheralBatteryClassificationRules.ParseRegistryDeviceDescription(description) is { } text)
                    {
                        AddName(namesByContainer, containerKey, text);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // Registry hints are best effort; battery readings still work without them.
        }
    }

    private static PeripheralDeviceKind RememberKind(string containerKey, PeripheralDeviceKind kind)
    {
        lock (KnownKinds)
        {
            if (kind != PeripheralDeviceKind.Other)
            {
                if (KnownKinds.Count >= MaxKnownKindsEntries && !KnownKinds.ContainsKey(containerKey))
                {
                    KnownKinds.Clear();
                }
                KnownKinds[containerKey] = kind;
                return kind;
            }

            return KnownKinds.TryGetValue(containerKey, out var remembered) ? remembered : kind;
        }
    }

    private static void AddName(Dictionary<string, List<string>> names, string container, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }
        if (!names.TryGetValue(container, out var list))
        {
            names[container] = list = [];
        }
        if (!list.Contains(name, StringComparer.Ordinal))
        {
            list.Add(name);
        }
    }

    private static bool TryReadProperty(
        uint devInst,
        Guid propertySet,
        uint propertyId,
        ref byte[] scratch,
        out uint type,
        out int byteCount)
    {
        type = 0;
        byteCount = 0;
        var key = new DevPropKey { FormatId = propertySet, PropertyId = propertyId };
        var size = (uint)scratch.Length;
        var status = CM_Get_DevNode_PropertyW(devInst, ref key, out type, scratch, ref size, 0);
        if (status == CrSuccess)
        {
            if (size == 0 || size > MaxPropertyBytes || size > (uint)scratch.Length)
            {
                return false;
            }
            byteCount = (int)size;
            return true;
        }

        if (status != CrBufferSmall || size == 0 || size > MaxPropertyBytes)
        {
            return false;
        }

        var larger = ArrayPool<byte>.Shared.Rent((int)size);
        ArrayPool<byte>.Shared.Return(scratch);
        scratch = larger;
        size = (uint)scratch.Length;
        status = CM_Get_DevNode_PropertyW(devInst, ref key, out type, scratch, ref size, 0);
        if (status != CrSuccess || size == 0 || size > MaxPropertyBytes || size > (uint)scratch.Length)
        {
            return false;
        }

        byteCount = (int)size;
        return true;
    }

    private static int? ReadByte(uint devInst, Guid propertySet, uint propertyId, ref byte[] scratch) =>
        TryReadProperty(devInst, propertySet, propertyId, ref scratch, out var type, out var length)
        && length > 0
        && type == DevPropTypeByte
            ? scratch[0]
            : null;

    private static bool? ReadBoolean(uint devInst, Guid propertySet, uint propertyId, ref byte[] scratch) =>
        TryReadProperty(devInst, propertySet, propertyId, ref scratch, out var type, out var length)
        && length > 0
        && type == DevPropTypeBoolean
            ? scratch[0] != 0
            : null;

    private static DateTimeOffset? ReadFileTime(uint devInst, Guid propertySet, uint propertyId, ref byte[] scratch)
    {
        if (!TryReadProperty(devInst, propertySet, propertyId, ref scratch, out var type, out var length)
            || length < 8
            || type != DevPropTypeFileTime)
        {
            return null;
        }

        var fileTime = BitConverter.ToInt64(scratch.AsSpan(0, 8));
        if (fileTime <= 0)
        {
            return null;
        }

        try
        {
            return new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static string? ReadString(uint devInst, Guid propertySet, uint propertyId, ref byte[] scratch)
    {
        if (!TryReadProperty(devInst, propertySet, propertyId, ref scratch, out var type, out var length)
            || length <= 1
            || type != DevPropTypeString)
        {
            return null;
        }

        var value = Encoding.Unicode.GetString(scratch.AsSpan(0, length)).TrimEnd('\0');
        return value.Length == 0 ? null : value;
    }

    private static Guid? ReadGuid(uint devInst, Guid propertySet, uint propertyId, ref byte[] scratch) =>
        TryReadProperty(devInst, propertySet, propertyId, ref scratch, out var type, out var length)
        && length == 16
        && type == DevPropTypeGuid
            ? new Guid(scratch.AsSpan(0, 16))
            : null;

    // System.Devices.Connected belongs to the device container, not its retained devnodes.
    private static bool? ReadContainerConnection(Guid id)
    {
        try
        {
            var hr = DevGetObjectProperties(DevObjectTypeDeviceContainer, id.ToString("B"), 0, 1,
                in ContainerConnected, out var count, out var properties);
            if (hr < 0 || properties == 0) return null;
            try
            {
                if (count != 1) return null;
                var value = Marshal.PtrToStructure<DevProperty>(properties);
                return value.Type == DevPropTypeBoolean && value.BufferSize == 1 && value.Buffer != 0
                    ? Marshal.ReadByte(value.Buffer) != 0
                    : null;
            }
            finally
            {
                DevFreeObjectProperties(count, properties);
            }
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropCompKey
    {
        public DevPropKey Key;
        public uint Store;
        public nint LocaleName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevProperty
    {
        public DevPropCompKey CompKey;
        public uint Type;
        public uint BufferSize;
        public nint Buffer;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DevGetObjectProperties(uint objectType, string objectId, uint flags,
        uint requestedCount, in DevPropCompKey requested, out uint count, out nint properties);

    [DllImport("cfgmgr32.dll")]
    private static extern void DevFreeObjectProperties(uint count, nint properties);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(out uint length, string? filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, uint length, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string instanceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_DevNode_PropertyW")]
    private static extern int CM_Get_DevNode_PropertyW(
        uint devInst,
        ref DevPropKey key,
        out uint type,
        [Out] byte[]? buffer,
        ref uint size,
        uint flags);
}
