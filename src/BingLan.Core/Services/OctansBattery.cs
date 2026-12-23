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

            var merged = windows.Devices.ToList();
            var nativeIndexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < merged.Count; i++)
                nativeIndexes.TryAdd($"{merged[i].Kind}:{merged[i].Name}", i);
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
                var identity = $"{kind}:{name}";
                var key = "octans:" + (string.IsNullOrWhiteSpace(id) ? identity : id);
                if (!keys.Add(key)) continue;

                var device = new PeripheralDevice(key, name, kind, "2.4G", (int)percent,
                    power == "charging", power == "sleeping", Connected: true);
                if (!nativeIndexes.TryGetValue(identity, out var index))
                    merged.Add(device);
                else if (merged[index].Percent < 0 || !merged[index].Connected)
                    merged[index] = device;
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
