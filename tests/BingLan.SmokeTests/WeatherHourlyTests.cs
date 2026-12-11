using BingLan.Core.Services;

namespace BingLan.SmokeTests;

/// <summary>Hourly forecast for the weather tile, read from the same request as the current weather.</summary>
internal static class WeatherHourlyTests
{
    public static void Run()
    {
        const string withHours = """
            {
              "current": { "time": "2026-12-11T14:30", "temperature_2m": 12.4, "relative_humidity_2m": 62, "weather_code": 0 },
              "hourly": {
                "time": ["2026-12-11T13:00", "2026-12-11T14:00", "2026-12-11T15:00", "2026-12-11T16:00",
                         "2026-12-11T17:00", "2026-12-11T18:00", "2026-12-11T19:00", "2026-12-11T20:00"],
                "temperature_2m": [11.0, 12.0, 14.0, null, 11.0, 9.0, 8.0, 7.0],
                "weather_code": [0, 0, 0, 2, 3, 61, 61, 61]
              },
              "daily": { "temperature_2m_max": [16.0], "temperature_2m_min": [5.0] }
            }
            """;
        var snapshot = WeatherService.ParseForecast(withHours, "杭州", DateTimeOffset.Now);
        Check(snapshot.Hours.Count == WeatherService.HourlyCount, "取到 6 个小时");
        Check(snapshot.Hours[0].Time.Hour == 14, "从当前小时开始，跳过已经过去的小时");
        Check(snapshot.Hours.All(hour => hour.Time.Hour != 16), "缺值的小时跳过");
        Check(snapshot.Hours[0].Condition == "晴" && snapshot.Hours[^1].Condition == "小雨", "每小时的天气按代码描述");
        Check(snapshot.DailyHighCelsius == 16d && snapshot.TemperatureCelsius == 12.4d, "原有字段不受影响");

        const string withoutHours = """
            { "current": { "temperature_2m": 3.0, "weather_code": 3 }, "daily": { "temperature_2m_max": [5.0], "temperature_2m_min": [1.0] } }
            """;
        var older = WeatherService.ParseForecast(withoutHours, "北京", DateTimeOffset.Now);
        Check(older.Hours.Count == 0 && older.Condition == "阴", "回复里没有逐小时数据时照常解析，逐小时为空");
        Check((older with { FromCache = true }).Hours.Count == 0 && (snapshot with { FromCache = true }).Hours.Count == 6,
            "缓存回退沿用同一份逐小时数据");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
