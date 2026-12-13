namespace BingLan.Core.Models;

public enum WeatherStatus
{
    NoCity,
    Fresh,
    CachedFallback,
    Failed
}

public sealed record PerformanceSnapshot(
    double CpuPercent,
    double MemoryPercent,
    double UploadBytesPerSecond,
    double DownloadBytesPerSecond,
    DateTimeOffset CapturedAt);

public sealed record WeatherSnapshot(
    WeatherStatus Status,
    string City,
    double? TemperatureCelsius,
    double? DailyHighCelsius,
    double? DailyLowCelsius,
    int? HumidityPercent,
    string Condition,
    bool FromCache,
    DateTimeOffset? UpdatedAt,
    string? ErrorMessage)
{
    private static readonly char[] HierarchySeparators = ['·', '•', ',', '，', '/'];

    /// <summary>Daylight at the selected location when the observation was taken.</summary>
    public bool? IsDay { get; init; }

    /// <summary>The next few hours from the current one, from the same forecast request; empty when not sent.</summary>
    public IReadOnlyList<WeatherHour> Hours { get; init; } = [];

    /// <summary>Today and the next days from the same forecast request; empty when not sent.</summary>
    public IReadOnlyList<WeatherDay> Days { get; init; } = [];

    /// <summary>
    /// Extracts the most specific location name (e.g. "南岗区" from "南岗区 · 黑龙江省·哈尔滨市 · 中国")
    /// for compact surfaces such as the top bar and weather header, while tooltips keep the full string.
    /// </summary>
    public static string CompactLocation(string? city)
    {
        if (string.IsNullOrWhiteSpace(city))
        {
            return string.Empty;
        }

        var trimmed = city.Trim();
        var separatorIndex = trimmed.IndexOfAny(HierarchySeparators);
        if (separatorIndex > 0)
        {
            var head = trimmed[..separatorIndex].Trim();
            if (head.Length > 0)
            {
                return head;
            }
        }

        var dashIndex = trimmed.IndexOf('-');
        if (dashIndex > 0)
        {
            var head = trimmed[..dashIndex].Trim();
            if (head.Length > 0)
            {
                return head;
            }
        }

        return trimmed;
    }
}

/// <summary>One hour of the forecast: local time, temperature and condition.</summary>
public sealed record WeatherHour(DateTime Time, double TemperatureCelsius, string Condition, bool? IsDay = null);

/// <summary>One day of the forecast: date, high and low, and the day's condition.</summary>
public sealed record WeatherDay(DateTime Date, double HighCelsius, double LowCelsius, string Condition);
