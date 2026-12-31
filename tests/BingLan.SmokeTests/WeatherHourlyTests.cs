using BingLan.Core.Services;

namespace BingLan.SmokeTests;

/// <summary>Hourly forecast for the weather tile, read from the same request as the current weather.</summary>
internal static class WeatherHourlyTests
{
    public static void Run()
    {
        const string withHours = """
            {
              "current": { "time": "2026-12-11T14:30", "temperature_2m": 12.4, "relative_humidity_2m": 62, "weather_code": 0, "is_day": 1 },
              "hourly": {
                "time": ["2026-12-11T13:00", "2026-12-11T14:00", "2026-12-11T15:00", "2026-12-11T16:00",
                         "2026-12-11T17:00", "2026-12-11T18:00", "2026-12-11T19:00", "2026-12-11T20:00"],
                "temperature_2m": [11.0, 12.0, 14.0, null, 11.0, 9.0, 8.0, 7.0],
                "weather_code": [0, 0, 0, 2, 3, 61, 61, 61],
                "is_day": [1, 1, 1, 1, 0, 0, null, 2]
              },
              "daily": { "time": ["2026-12-11", "2026-12-12", "2026-12-13"], "temperature_2m_max": [16.0, 14.0, null],
                         "temperature_2m_min": [5.0, 7.0, 4.0], "weather_code": [0, 3, 61] }
            }
            """;
        var snapshot = WeatherService.ParseForecast(withHours, "杭州", DateTimeOffset.Now);
        Check(snapshot.Hours.Count == WeatherService.HourlyCount, "取到 6 个小时");
        Check(snapshot.Hours[0].Time.Hour == 14, "从当前小时开始，跳过已经过去的小时");
        Check(snapshot.Hours.All(hour => hour.Time.Hour != 16), "缺值的小时跳过");
        Check(snapshot.IsDay == true && snapshot.Hours.Select(hour => hour.IsDay).SequenceEqual([true, true, false, false, null, null]),
            "逐小时昼夜标记按原时间对齐，缺失或无效的标记保留为空");
        const string sunset = """
            { "current": { "time": "2026-12-11T17:45", "temperature_2m": 9, "weather_code": 0, "is_day": 0 },
              "hourly": { "time": ["2026-12-11T17:00", "2026-12-11T18:00"], "temperature_2m": [10, 8], "is_day": [1] } }
            """;
        var night = WeatherService.ParseForecast(sunset, "杭州", DateTimeOffset.Now);
        Check(night.IsDay == false && night.Hours[0].IsDay == false && night.Hours[1].IsDay == null,
            "日落后当前小时采用实况昼夜标记，后续小时不沿用实况");
        Check(snapshot.Hours[0].Condition == "晴" && snapshot.Hours[^1].Condition == "小雨", "每小时的天气按代码描述");
        Check(snapshot.DailyHighCelsius == 16d && snapshot.TemperatureCelsius == 12.4d, "原有字段不受影响");
        Check(snapshot.Days.Count == 2 && snapshot.Days[1].Date == new DateTime(2026, 12, 12)
                && snapshot.Days[1].HighCelsius == 14d && snapshot.Days[1].Condition == "阴",
            "同一次请求里读出今天和之后几天，缺值的那天跳过");
        var url = WeatherService.BuildRequestUrl(30.25, 120.16);
        Check(url.Contains("forecast_days=3", StringComparison.Ordinal)
                && url.Contains("temperature_2m_min,weather_code", StringComparison.Ordinal)
                && url.Contains("current=temperature_2m,relative_humidity_2m,weather_code,is_day", StringComparison.Ordinal)
                && url.Contains("hourly=temperature_2m,weather_code,is_day", StringComparison.Ordinal),
            "实况、逐小时昼夜标记和三天预报在同一个请求里");
        var recent = new RecentValues(3);
        foreach (var value in new[] { 1d, double.NaN, 2d, 3d, 4d })
        {
            recent.Add(value);
        }
        Check(recent.ToList().SequenceEqual([2d, 3d, 4d]), "最近读数只留最后几个，忽略无效值");
        var minute = new RecentValues(60, TimeSpan.FromMinutes(1));
        var start = DateTimeOffset.UnixEpoch;
        for (var i = 0; i <= 4; i++) minute.Add(i, start.AddSeconds(15 * i));
        Check(minute.ToList().SequenceEqual([1d, 2d, 3d, 4d]), "节能采样只绘制一分钟以内的读数");
        minute.Add(9, start.AddMinutes(10));
        Check(minute.ToList().SequenceEqual([9d]), "亮屏后不连接休眠前的曲线");
        minute.Add(6, start);
        Check(minute.ToList().SequenceEqual([6d]), "时钟回拨后重新记录曲线");

        const string withoutHours = """
            { "current": { "temperature_2m": 3.0, "weather_code": 3 }, "daily": { "temperature_2m_max": [5.0], "temperature_2m_min": [1.0] } }
            """;
        var older = WeatherService.ParseForecast(withoutHours, "北京", DateTimeOffset.Now);
        Check(older.IsDay == null && older.Hours.Count == 0 && older.Days.Count == 0 && older.Condition == "阴", "回复里没有昼夜和逐小时数据时照常解析");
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
