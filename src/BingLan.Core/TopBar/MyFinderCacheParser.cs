using System.Globalization;
using System.Text;
using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.Core.TopBar;

/// <summary>
/// Single-pass UTF-8 parser for upstream MyFinder Device Battery wireless cache files
/// (<c>%LOCALAPPDATA%\MyFinderDeviceBattery\wireless-cache.json</c>, schema 1 &amp; 2).
/// </summary>
public static class MyFinderCacheParser
{
    public const int MaxDeviceCount = 64;
    public const int MaxCacheBytes = 128 * 1024;
    public const string StaleCacheErrorMessage = "MyFinder 缓存已过期，请确认 MyFinder 正在运行";

    public static readonly TimeSpan DefaultStaleWindow = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan FutureClockSkewTolerance = TimeSpan.FromMinutes(5);

    private const int MaxNameLength = 80;
    private const int MaxViaLength = 32;

    /// <summary>
    /// Parses UTF-8 cache bytes directly into a <see cref="PeripheralBatterySnapshot"/>
    /// using the default 30-minute staleness window.
    /// </summary>
    public static PeripheralBatterySnapshot Parse(
        ReadOnlySpan<byte> utf8,
        DateTimeOffset fileLastWriteUtc,
        DateTimeOffset nowUtc) =>
        ParseCache(utf8, fileLastWriteUtc).ToSnapshot(nowUtc, DefaultStaleWindow);

    /// <summary>
    /// Parses UTF-8 cache bytes directly into a <see cref="PeripheralBatterySnapshot"/>
    /// using a custom staleness window.
    /// </summary>
    public static PeripheralBatterySnapshot Parse(
        ReadOnlySpan<byte> utf8,
        DateTimeOffset fileLastWriteUtc,
        DateTimeOffset nowUtc,
        TimeSpan staleWindow) =>
        ParseCache(utf8, fileLastWriteUtc).ToSnapshot(nowUtc, staleWindow);

    /// <summary>
    /// Parses UTF-8 cache bytes into a reusable <see cref="MyFinderParsedCache"/> so callers
    /// can re-evaluate staleness against <c>nowUtc</c> when the file on disk is unchanged.
    /// </summary>
    public static MyFinderParsedCache ParseCache(
        ReadOnlySpan<byte> utf8,
        DateTimeOffset fileLastWriteUtc)
    {
        if (utf8.Length > MaxCacheBytes)
        {
            throw new JsonException("MyFinder cache exceeds maximum supported size.");
        }

        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
        {
            utf8 = utf8[3..];
        }

        if (utf8.IsEmpty)
        {
            throw new JsonException("MyFinder cache is empty.");
        }

        var options = new JsonReaderOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 32
        };
        var reader = new Utf8JsonReader(utf8, options);

        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("MyFinder cache root must be a JSON object.");
        }

        var hasSchema = false;
        var schemaValid = false;
        var hasDevices = false;
        string? topLevelError = null;
        DateTimeOffset? rootTimestampUtc = null;
        var rootTimestampPriority = int.MaxValue;
        var devices = new List<MyFinderCachedDeviceEntry>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException("Expected property name in MyFinder cache root.");
            }

            var isSchema = reader.ValueTextEquals("schema"u8);
            var isDevices = !isSchema && reader.ValueTextEquals("devices"u8);
            var isError = !isSchema && !isDevices && reader.ValueTextEquals("error"u8);
            var timestampPriority = !isSchema && !isDevices && !isError
                ? GetRootTimestampPriority(ref reader)
                : 0;

            if (!reader.Read())
            {
                throw new JsonException("Unexpected end of MyFinder cache JSON.");
            }

            if (isSchema)
            {
                hasSchema = true;
                schemaValid = reader.TokenType == JsonTokenType.Number
                    && reader.TryGetInt32(out var version)
                    && version is 1 or 2;
                reader.Skip();
            }
            else if (isDevices)
            {
                if (reader.TokenType != JsonTokenType.StartArray)
                {
                    throw new JsonException("MyFinder cache 'devices' field must be an array.");
                }

                hasDevices = true;
                ReadDevicesArray(ref reader, devices, seenKeys);
            }
            else if (isError)
            {
                if (reader.TokenType == JsonTokenType.String)
                {
                    var text = reader.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        topLevelError = text.Trim();
                    }
                }
                else
                {
                    reader.Skip();
                }
            }
            else if (timestampPriority > 0)
            {
                if (reader.TokenType == JsonTokenType.String
                    && timestampPriority < rootTimestampPriority
                    && TryParseUtcTimestamp(reader.GetString()) is { } parsed)
                {
                    rootTimestampUtc = parsed;
                    rootTimestampPriority = timestampPriority;
                }
                else
                {
                    reader.Skip();
                }
            }
            else
            {
                reader.Skip();
            }
        }

        if (reader.Read())
        {
            throw new JsonException("Unexpected trailing tokens in MyFinder cache JSON.");
        }

        if (hasSchema && !schemaValid)
        {
            throw new JsonException("Unsupported MyFinder cache schema version.");
        }

        if (!string.IsNullOrEmpty(topLevelError))
        {
            throw new JsonException("MyFinder cache reported an upstream error.");
        }

        if (!hasDevices)
        {
            throw new JsonException("MyFinder cache is missing required 'devices' array.");
        }

        return new MyFinderParsedCache(
            devices.AsReadOnly(),
            rootTimestampUtc,
            fileLastWriteUtc.ToUniversalTime());
    }

    private static void ReadDevicesArray(
        ref Utf8JsonReader reader,
        List<MyFinderCachedDeviceEntry> devices,
        HashSet<string> seenKeys)
    {
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                return;
            }

            if (devices.Count >= MaxDeviceCount || reader.TokenType != JsonTokenType.StartObject)
            {
                reader.Skip();
                continue;
            }

            if (ReadDeviceObject(ref reader) is { } entry && seenKeys.Add(entry.Key))
            {
                devices.Add(entry);
            }
        }

        throw new JsonException("Unterminated 'devices' array in MyFinder cache.");
    }

    private static MyFinderCachedDeviceEntry? ReadDeviceObject(ref Utf8JsonReader reader)
    {
        var key = string.Empty;
        var name = string.Empty;
        var kindText = string.Empty;
        var via = string.Empty;
        var percent = -1;
        var approximate = false;
        DateTimeOffset? readingTimestampUtc = null;
        var timestampPriority = int.MaxValue;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                if (key.Length == 0)
                {
                    return null;
                }

                return new MyFinderCachedDeviceEntry(
                    key,
                    name.Length > 0 ? name : "未命名设备",
                    PeripheralBatteryService.ParseKind(kindText),
                    via,
                    percent,
                    approximate,
                    readingTimestampUtc);
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException("Expected property name in MyFinder device entry.");
            }

            var prop = ClassifyDeviceProperty(ref reader, out var tsPriority);
            if (!reader.Read())
            {
                throw new JsonException("Unexpected end of MyFinder device entry.");
            }

            switch (prop)
            {
                case DeviceProperty.Id:
                    if (reader.TokenType == JsonTokenType.String)
                    {
                        key = SanitizeText(reader.GetString(), 128);
                    }
                    else
                    {
                        reader.Skip();
                    }
                    break;

                case DeviceProperty.Name:
                    if (reader.TokenType == JsonTokenType.String)
                    {
                        name = SanitizeText(reader.GetString(), MaxNameLength);
                    }
                    else
                    {
                        reader.Skip();
                    }
                    break;

                case DeviceProperty.Kind:
                    if (reader.TokenType == JsonTokenType.String)
                    {
                        kindText = reader.GetString()?.Trim() ?? string.Empty;
                    }
                    else
                    {
                        reader.Skip();
                    }
                    break;

                case DeviceProperty.Transport:
                    if (reader.TokenType == JsonTokenType.String)
                    {
                        via = SanitizeText(reader.GetString(), MaxViaLength);
                    }
                    else
                    {
                        reader.Skip();
                    }
                    break;

                case DeviceProperty.Percent:
                    if (reader.TokenType == JsonTokenType.Number
                        && reader.TryGetInt32(out var value)
                        && value is >= 0 and <= 100)
                    {
                        percent = value;
                    }
                    else
                    {
                        percent = -1;
                        reader.Skip();
                    }
                    break;

                case DeviceProperty.Approximate:
                    approximate = reader.TokenType == JsonTokenType.True;
                    reader.Skip();
                    break;

                case DeviceProperty.Timestamp:
                    if (reader.TokenType == JsonTokenType.String
                        && tsPriority < timestampPriority
                        && TryParseUtcTimestamp(reader.GetString()) is { } parsed)
                    {
                        readingTimestampUtc = parsed;
                        timestampPriority = tsPriority;
                    }
                    else
                    {
                        reader.Skip();
                    }
                    break;

                default:
                    reader.Skip();
                    break;
            }
        }

        throw new JsonException("Unterminated device object in MyFinder cache.");
    }

    private enum DeviceProperty
    {
        Other,
        Id,
        Name,
        Kind,
        Transport,
        Percent,
        Approximate,
        Timestamp
    }

    private static DeviceProperty ClassifyDeviceProperty(ref Utf8JsonReader reader, out int timestampPriority)
    {
        timestampPriority = int.MaxValue;
        if (reader.ValueTextEquals("id"u8)) return DeviceProperty.Id;
        if (reader.ValueTextEquals("name"u8)) return DeviceProperty.Name;
        if (reader.ValueTextEquals("kind"u8)) return DeviceProperty.Kind;
        if (reader.ValueTextEquals("transport"u8)) return DeviceProperty.Transport;
        if (reader.ValueTextEquals("percent"u8)) return DeviceProperty.Percent;
        if (reader.ValueTextEquals("approximate"u8)) return DeviceProperty.Approximate;

        if (reader.ValueTextEquals("confirmedAtUtc"u8))
        {
            timestampPriority = 1;
            return DeviceProperty.Timestamp;
        }
        if (reader.ValueTextEquals("measuredAtUtc"u8))
        {
            timestampPriority = 2;
            return DeviceProperty.Timestamp;
        }
        if (reader.ValueTextEquals("updatedAtUtc"u8))
        {
            timestampPriority = 3;
            return DeviceProperty.Timestamp;
        }
        if (reader.ValueTextEquals("timestampUtc"u8))
        {
            timestampPriority = 4;
            return DeviceProperty.Timestamp;
        }
        if (reader.ValueTextEquals("timestamp"u8))
        {
            timestampPriority = 5;
            return DeviceProperty.Timestamp;
        }
        if (reader.ValueTextEquals("queriedAtUtc"u8))
        {
            timestampPriority = 6;
            return DeviceProperty.Timestamp;
        }

        return DeviceProperty.Other;
    }

    private static int GetRootTimestampPriority(ref Utf8JsonReader reader)
    {
        if (reader.ValueTextEquals("checkedAtUtc"u8)) return 1;
        if (reader.ValueTextEquals("updatedAtUtc"u8)) return 2;
        if (reader.ValueTextEquals("timestampUtc"u8)) return 3;
        if (reader.ValueTextEquals("timestamp"u8)) return 4;
        return 0;
    }

    private static DateTimeOffset? TryParseUtcTimestamp(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            text.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
            out var parsed)
            && parsed > DateTimeOffset.MinValue
            ? parsed
            : null;
    }

    private static string SanitizeText(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(raw.Length, maxLength));
        foreach (var ch in raw)
        {
            if (char.IsControl(ch))
            {
                continue;
            }
            builder.Append(ch);
            if (builder.Length >= maxLength)
            {
                break;
            }
        }

        return builder.ToString().Trim();
    }

    internal static bool IsUsableTimestamp(DateTimeOffset candidate, DateTimeOffset nowUtc) =>
        candidate > DateTimeOffset.MinValue && candidate <= nowUtc + FutureClockSkewTolerance;

    internal static bool IsFreshReading(DateTimeOffset readingUtc, DateTimeOffset nowUtc, TimeSpan staleWindow) =>
        IsUsableTimestamp(readingUtc, nowUtc) && (nowUtc - readingUtc) <= staleWindow;
}

/// <summary>One parsed device entry from a MyFinder wireless cache file.</summary>
public sealed record MyFinderCachedDeviceEntry(
    string Key,
    string Name,
    PeripheralDeviceKind Kind,
    string Via,
    int Percent,
    bool IsApproximate,
    DateTimeOffset? ReadingTimestampUtc);

/// <summary>
/// Parsed representation of a MyFinder cache file whose staleness can be re-evaluated
/// against a new <c>nowUtc</c> without re-reading or re-parsing JSON.
/// </summary>
public sealed class MyFinderParsedCache
{
    internal MyFinderParsedCache(
        IReadOnlyList<MyFinderCachedDeviceEntry> entries,
        DateTimeOffset? rootTimestampUtc,
        DateTimeOffset fileLastWriteUtc)
    {
        Entries = entries;
        RootTimestampUtc = rootTimestampUtc;
        FileLastWriteUtc = fileLastWriteUtc;
    }

    public IReadOnlyList<MyFinderCachedDeviceEntry> Entries { get; }
    public DateTimeOffset? RootTimestampUtc { get; }
    public DateTimeOffset FileLastWriteUtc { get; }

    public PeripheralBatterySnapshot ToSnapshot(DateTimeOffset nowUtc, TimeSpan? staleWindow = null)
    {
        var now = nowUtc.ToUniversalTime();
        var window = staleWindow ?? MyFinderCacheParser.DefaultStaleWindow;
        var fallbackUtc = RootTimestampUtc is { } root && MyFinderCacheParser.IsUsableTimestamp(root, now)
            ? root
            : FileLastWriteUtc;

        if (Entries.Count == 0)
        {
            var isFreshEmpty = MyFinderCacheParser.IsFreshReading(fallbackUtc, now, window);
            return new PeripheralBatterySnapshot(
                isFreshEmpty ? PeripheralBatteryStatus.Fresh : PeripheralBatteryStatus.Stale,
                Array.Empty<PeripheralDevice>(),
                fallbackUtc > DateTimeOffset.MinValue ? fallbackUtc : null,
                ErrorMessage: isFreshEmpty ? null : MyFinderCacheParser.StaleCacheErrorMessage,
                IsCachedSource: true);
        }

        var devices = new List<PeripheralDevice>(Entries.Count);
        DateTimeOffset? newestTimestampUtc = null;

        foreach (var entry in Entries)
        {
            var effectiveTimeUtc = entry.ReadingTimestampUtc is { } deviceTs
                && MyFinderCacheParser.IsUsableTimestamp(deviceTs, now)
                ? deviceTs
                : fallbackUtc;

            if (effectiveTimeUtc > DateTimeOffset.MinValue
                && (newestTimestampUtc is null || effectiveTimeUtc > newestTimestampUtc.Value))
            {
                newestTimestampUtc = effectiveTimeUtc;
            }

            var isRecent = MyFinderCacheParser.IsFreshReading(effectiveTimeUtc, now, window);
            devices.Add(new PeripheralDevice(
                entry.Key,
                entry.Name,
                entry.Kind,
                entry.Via,
                entry.Percent,
                Charging: false,
                Asleep: !isRecent,
                Connected: false,
                IsCachedReading: true,
                IsApproximate: entry.IsApproximate));
        }

        var snapshotFresh = newestTimestampUtc is { } latest
            && MyFinderCacheParser.IsFreshReading(latest, now, window);

        return new PeripheralBatterySnapshot(
            snapshotFresh ? PeripheralBatteryStatus.Fresh : PeripheralBatteryStatus.Stale,
            devices.AsReadOnly(),
            newestTimestampUtc,
            ErrorMessage: snapshotFresh ? null : MyFinderCacheParser.StaleCacheErrorMessage,
            IsCachedSource: true);
    }
}
