namespace BingLan.Core.TopBar;

/// <summary>
/// Pure validation and formatting rules for the power flyout's scheduled shutdown control.
/// </summary>
public static class ScheduledShutdownRules
{
    public const int MinMinutes = 1;
    public const int MaxMinutes = 1440;
    public const int DefaultCustomMinutes = 45;
    public const int CustomStepMinutes = 15;

    public static readonly int[] PresetMinutes = [15, 30, 60, 120, 180];

    public static int ClampMinutes(int minutes) => Math.Clamp(minutes, MinMinutes, MaxMinutes);

    public static int AdjustCustomMinutes(int currentMinutes, int deltaMinutes) =>
        ClampMinutes(ClampMinutes(currentMinutes) + deltaMinutes);

    public static int ToSeconds(int minutes) => ClampMinutes(minutes) * 60;

    public static string FormatPresetLabel(int minutes)
    {
        var clamped = ClampMinutes(minutes);
        if (clamped >= 60 && clamped % 60 == 0)
        {
            return $"{clamped / 60}小时";
        }
        return $"{clamped}分";
    }

    public static string FormatDurationMinutes(int minutes)
    {
        var clamped = ClampMinutes(minutes);
        var hours = clamped / 60;
        var rem = clamped % 60;
        if (hours > 0 && rem > 0)
        {
            return $"{hours} 小时 {rem} 分";
        }
        if (hours > 0)
        {
            return $"{hours} 小时";
        }
        return $"{rem} 分钟";
    }

    public static string FormatRemaining(DateTimeOffset targetUtc, DateTimeOffset nowUtc)
    {
        var remaining = targetUtc - nowUtc;
        if (remaining <= TimeSpan.Zero)
        {
            return "即将关机";
        }
        if (remaining.TotalSeconds < 60)
        {
            return $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds))} 秒";
        }
        var totalMinutes = (int)Math.Floor(remaining.TotalMinutes);
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        var seconds = remaining.Seconds;
        if (hours > 0)
        {
            return minutes > 0 ? $"{hours} 小时 {minutes} 分" : $"{hours} 小时";
        }
        return $"{minutes} 分 {seconds:D2} 秒";
    }

    public static string FormatTargetClock(DateTimeOffset targetLocal, DateTimeOffset nowLocal)
    {
        var dayDiff = (targetLocal.Date - nowLocal.Date).Days;
        var prefix = dayDiff switch
        {
            0 => "预计 ",
            1 => "预计 明天 ",
            _ => $"预计 {targetLocal:MM/dd} "
        };
        return $"{prefix}{targetLocal:HH:mm}";
    }

    public static string? FormatBatteryTooltipSummary(
        DateTimeOffset? targetUtc,
        DateTimeOffset nowUtc,
        TimeZoneInfo? timeZone = null)
    {
        if (targetUtc is not { } target || target <= nowUtc)
        {
            return null;
        }

        var tz = timeZone ?? TimeZoneInfo.Local;
        var targetLocal = TimeZoneInfo.ConvertTime(target, tz);
        var nowLocal = TimeZoneInfo.ConvertTime(nowUtc, tz);
        return $"定时关机：{FormatTargetClock(targetLocal, nowLocal)}（剩余 {FormatRemaining(target, nowUtc)}）";
    }
}
