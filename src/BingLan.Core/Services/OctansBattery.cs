using System.Text.Json;
using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>Octans CLI API v3. Both list and watch emit a compact JSON object per line.</summary>
public static class OctansBattery
{
    private const long MaxAgeMs = 5 * 60 * 1000;

    public static PeripheralBatterySnapshot Merge(
        PeripheralBatterySnapshot windows, ReadOnlySpan<byte> tail, long uptimeMs)
    {
        try
        {
            var lines = tail.TrimEnd(" \r\n\t"u8);
            var start = lines.LastIndexOf((byte)'\n') + 1;
            // Only an incomplete final object permits fallback. An empty device list
            // or a malformed record must never resurrect old devices.
            using var document = ParseRecord(lines[start..])
                ?? (start > 0 ? ParseLastComplete(lines[..start]) : null);
            if (document is null) return Unavailable(windows);
            var root = document.RootElement;
            if (!Number(root, "api_version", out var version) || version != 3
                || !root.TryGetProperty("devices", out var devices) || devices.ValueKind != JsonValueKind.Array
                || !Number(root, "count", out var count) || count != devices.GetArrayLength() || count > 128)
                return Unavailable(windows);

            var receivers = new List<PeripheralDevice>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var expired = false;
            foreach (var item in devices.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || Text(item, "conn") != "2.4g")
                    continue;
                var power = Text(item, "power_state");
                if (power is not ("discharging" or "charging" or "full" or "sleeping")
                    || !Number(item, "battery_percent", out var percent) || percent is < 0 or > 100)
                    continue;
                // updated_ms is GetTickCount64 at the last valid sample, not Unix time.
                if (!Number(item, "updated_ms", out var updated) || updated <= 0
                    || updated > uptimeMs || uptimeMs - updated > MaxAgeMs)
                {
                    expired = true;
                    continue;
                }

                var name = Text(item, "name")?.Trim();
                if (string.IsNullOrEmpty(name) || name.Length > 128 || name.Any(char.IsControl))
                    continue;
                var kind = Text(item, "kind") switch
                {
                    "mouse" => PeripheralDeviceKind.Mouse,
                    "keyboard" => PeripheralDeviceKind.Keyboard,
                    "headset" => PeripheralDeviceKind.Headset,
                    "gamepad" => PeripheralDeviceKind.Gamepad,
                    _ => PeripheralDeviceKind.Other
                };
                var id = Text(item, "id");
                // Older exports can omit id. Keep distinct slots within this snapshot in that case.
                var key = string.IsNullOrWhiteSpace(id)
                    ? $"octans:slot:{receivers.Count}:{kind}:{name}"
                    : "octans:" + id;
                if (!keys.Add(key)) continue;

                receivers.Add(new PeripheralDevice(key, name, kind, "2.4G", (int)percent,
                    power == "charging", power == "sleeping", Connected: true));
            }

            // A model name is usable only for a one-to-one match across the two sources.
            var merged = windows.Devices.Where(device => device.Connected).ToList();
            var nativeIndexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < merged.Count; i++)
            {
                var identity = Identity(merged[i]);
                if (!nativeIndexes.TryAdd(identity, i)) nativeIndexes[identity] = -1;
            }
            foreach (var group in receivers.GroupBy(Identity, StringComparer.OrdinalIgnoreCase))
            {
                if (!nativeIndexes.TryGetValue(group.Key, out var index) || index < 0 || group.Count() != 1)
                    merged.AddRange(group);
                else if (windows.Status != PeripheralBatteryStatus.Fresh || merged[index].ConnectionInferred
                    || merged[index].Percent is < 0 or > 100)
                    merged[index] = group.First();
            }

            if (merged.Count == windows.Devices.Count && merged.SequenceEqual(windows.Devices))
                return expired ? Unavailable(windows, "Octans 电量已过期，请更新数据文件。") : WithoutExternal(windows);
            return new PeripheralBatterySnapshot(PeripheralBatteryStatus.Fresh, merged, DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return Unavailable(windows);
        }
    }

    private static string Identity(PeripheralDevice device) => $"{device.Kind}:{device.Name}";

    private static JsonDocument? ParseLastComplete(ReadOnlySpan<byte> lines)
    {
        lines = lines.TrimEnd(" \r\n\t"u8);
        return ParseRecord(lines[(lines.LastIndexOf((byte)'\n') + 1)..]);
    }

    private static JsonDocument? ParseRecord(ReadOnlySpan<byte> bytes)
    {
        bytes = bytes.TrimStart(" \t"u8);
        if (bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..].TrimStart(" \t"u8);
        if (!bytes.StartsWith("{"u8)) throw new JsonException();
        var reader = new Utf8JsonReader(bytes, isFinalBlock: false,
            new JsonReaderState(new JsonReaderOptions { MaxDepth = 8 }));
        if (!JsonDocument.TryParseValue(ref reader, out var document)) return null;
        if (reader.BytesConsumed == bytes.Length) return document;
        document.Dispose();
        throw new JsonException();
    }

    // The shared service retains the entire previous snapshot on SourceUnavailable.
    // An enabled file source must never keep expired devices alive on a Windows error.
    private static PeripheralBatterySnapshot WithoutExternal(PeripheralBatterySnapshot windows) =>
        windows.Status == PeripheralBatteryStatus.SourceUnavailable
            ? windows with { Status = PeripheralBatteryStatus.NoData }
            : windows;

    public static PeripheralBatterySnapshot Unavailable(PeripheralBatterySnapshot windows,
        string error = "暂时无法读取 Octans，请检查本地文件和输出格式。") =>
        WithoutExternal(windows) with { ErrorMessage = error };

    private static bool Number(JsonElement item, string key, out long value)
    {
        value = 0;
        return item.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number
            && field.TryGetInt64(out value);
    }

    private static string? Text(JsonElement item, string key) =>
        item.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() : null;
}
