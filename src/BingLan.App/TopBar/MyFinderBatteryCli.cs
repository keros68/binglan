using System.IO;
using System.Text.Json;

namespace BingLan.App.TopBar;

/// <summary>
/// Reads MyFinder 的外设电量缓存（%LOCALAPPDATA%\MyFinderDeviceBattery\wireless-cache.json），
/// 转换成顶栏「外设电量」模块认识的 BatteryHub --json 数组格式，
/// 这样没有配置 BatteryHub 时也能直接显示 MyFinder 里的键鼠电量。
/// </summary>
internal static class MyFinderBatteryCli
{
    private const string FolderName = "MyFinderDeviceBattery";
    private const string CacheFileName = "wireless-cache.json";
    private const int MaxCacheBytes = 4 * 1024 * 1024;

    /// <summary>返回 MyFinder 电量缓存目录，不存在则返回 null。</summary>
    internal static string? GetCacheDirectory()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local))
        {
            return null;
        }

        var directory = Path.Combine(local, FolderName);
        try
        {
            return File.Exists(Path.Combine(directory, CacheFileName)) ? directory : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static Task<string?> ReadAsync(string cacheDirectory, CancellationToken cancellationToken) =>
        Task.Run(() => Read(cacheDirectory, cancellationToken), cancellationToken);

    private static string? Read(string cacheDirectory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.Combine(cacheDirectory, CacheFileName);
        byte[] bytes;
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= 0 || stream.Length > MaxCacheBytes)
            {
                return null;
            }

            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var document = JsonDocument.Parse(bytes);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("devices", out var devices)
            || devices.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var mapped = new List<Dictionary<string, object?>>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in devices.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (device.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var percent = ReadPercent(device);
            if (percent < 0)
            {
                continue;
            }

            var key = ReadString(device, "id");
            if (key.Length == 0 || !keys.Add(key))
            {
                continue;
            }

            var name = ReadString(device, "name");
            var online = ReadBool(device, "online");
            var approximate = ReadBool(device, "approximate");
            var kind = MapKind(ReadString(device, "kind"));
            // 只有“没在线且读数也放凉了”才算休眠；2.4G 键鼠经常是离线状态但读数还新鲜，
            // 这种情况按正常显示，避免把可用电量一直画成灰的。
            var asleep = !online && !IsRecentlyMeasured(device);
            mapped.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["key"] = key,
                ["name"] = name.Length > 0 ? (approximate ? $"{name}（约）" : name) : "未命名设备",
                ["kind"] = kind,
                ["via"] = ReadString(device, "transport"),
                ["percent"] = percent,
                ["charging"] = ReadBool(device, "charging"),
                ["asleep"] = asleep,
                ["connected"] = online
            });
        }

        if (mapped.Count == 0)
        {
            return null;
        }

        return JsonSerializer.Serialize(mapped);
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? string.Empty
            : string.Empty;

    private static int ReadPercent(JsonElement element) =>
        element.TryGetProperty("percent", out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var percent) && percent is >= 0 and <= 100
                ? percent
                : -1;

    private static bool ReadBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>MyFinder 的 measuredAtUtc 在 30 分钟内认为读数仍然有效。</summary>
    private static bool IsRecentlyMeasured(JsonElement element)
    {
        var text = ReadString(element, "measuredAtUtc");
        return DateTimeOffset.TryParse(
            text,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
            out var measured)
            && DateTimeOffset.UtcNow - measured <= TimeSpan.FromMinutes(30)
            && DateTimeOffset.UtcNow - measured >= TimeSpan.FromMinutes(-5);
    }

    private static string MapKind(string kind) => kind.ToLowerInvariant() switch
    {
        "mouse" => "mouse",
        "keyboard" => "keyboard",
        "headset" or "headphone" or "earphone" => "headset",
        "gamepad" or "controller" => "gamepad",
        "phone" => "phone",
        _ => "other"
    };
}
