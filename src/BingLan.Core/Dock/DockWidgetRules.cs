using System.Globalization;
using BingLan.Core.Models;

namespace BingLan.Core.Dock;

public enum DockClockDisplayMode
{
    Off,
    DateOnly,
    TimeAndDate
}

/// <summary>
/// The widgets at the Dock's trailing end (music; weather, date, CPU and network speed; time
/// and date; the control center button) and how many icon cells each takes, so the Dock's length and icon fitting count them like
/// app icons. A horizontal Dock gives the wide widgets several cells; a vertical Dock keeps
/// every widget to one cell.
/// </summary>
public static class DockWidgetRules
{
    public const int MusicCellsHorizontal = 3;
    public const int ClockCellsHorizontal = 2;

    /// <summary>How long the music widget stays after playback ends, so a track change does not make the Dock jump.</summary>
    public static readonly TimeSpan MusicLinger = TimeSpan.FromSeconds(8);

    public static int MusicCells(bool vertical) => vertical ? 1 : MusicCellsHorizontal;

    public static int ClockCells(bool vertical) => vertical ? 1 : ClockCellsHorizontal;

    public static DockClockDisplayMode ClockDisplayMode(DockState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.ShowClockWidget || state.ShowTrayClockWidget ? DockClockDisplayMode.TimeAndDate
            : state.ShowDateWidget ? DockClockDisplayMode.DateOnly : DockClockDisplayMode.Off;
    }

    /// <summary>
    /// Turns a saved tray, time and date widget into time and date. The Dock's tray entry is the
    /// control center, so its button is switched on when the top bar offers no tray either.
    /// Goes by the saved field rather than a schema version, so restored backups convert as well.
    /// </summary>
    public static void RetireTrayClock(DockState state, bool topBarShowsTray)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.ShowTrayClockWidget)
        {
            return;
        }
        SetClockDisplayMode(state, DockClockDisplayMode.TimeAndDate);
        state.ShowControlCenterButton |= !topBarShowsTray;
    }

    public static void SetClockDisplayMode(DockState state, DockClockDisplayMode mode)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.ShowTrayClockWidget = false;
        state.ShowClockWidget = mode == DockClockDisplayMode.TimeAndDate;
        state.ShowDateWidget = mode == DockClockDisplayMode.DateOnly;
    }

    /// <summary>
    /// Cells the trailing group takes: the music widget when shown, the one-cell information
    /// widgets, time and date, and the control center button.
    /// </summary>
    public static int TrailingCells(bool vertical, bool music, bool clock, bool controlCenter, int infoWidgets = 0) =>
        (music ? MusicCells(vertical) : 0) + Math.Max(0, infoWidgets) + (clock ? ClockCells(vertical) : 0)
        + (controlCenter ? 1 : 0);

    /// <summary>The one-cell information widgets the user turned on.</summary>
    public static int InfoWidgetCount(DockState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return (state.ShowWeatherWidget ? 1 : 0) + (ClockDisplayMode(state) == DockClockDisplayMode.DateOnly ? 1 : 0)
            + (state.ShowCpuWidget ? 1 : 0) + (state.ShowNetSpeedWidget ? 1 : 0);
    }

    /// <summary>Whether a Dock widget needs the shared performance sampler.</summary>
    public static bool NeedsPerformance(DockState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.ShowCpuWidget || state.ShowNetSpeedWidget;
    }

    /// <summary>A temperature for the one-cell weather widget, such as "12°" or "-3°".</summary>
    public static string Temperature(double? celsius) =>
        celsius is { } value && double.IsFinite(value)
            ? $"{Math.Round(value, MidpointRounding.AwayFromZero):0}°"
            : "--";

    /// <summary>A network rate short enough for one cell: "0K", "190K", "2.1M", "1.2G".</summary>
    public static string CompactRate(double bytesPerSecond)
    {
        if (!double.IsFinite(bytesPerSecond) || bytesPerSecond < 0)
        {
            bytesPerSecond = 0;
        }
        const double kilo = 1024d;
        const double mega = kilo * 1024d;
        const double giga = mega * 1024d;
        return bytesPerSecond switch
        {
            < mega => $"{bytesPerSecond / kilo:0}K",
            < 10 * mega => $"{bytesPerSecond / mega:0.0}M",
            < giga => $"{bytesPerSecond / mega:0}M",
            _ => $"{bytesPerSecond / giga:0.0}G"
        };
    }

    /// <summary>The month on top of the date widget's calendar page, such as "12月".</summary>
    public static string DateMonth(DateTime now) => $"{now.Month}月";

    /// <summary>
    /// Whether the music widget shows: something is playing or paused, or playback ended less
    /// than <see cref="MusicLinger"/> ago.
    /// </summary>
    public static bool ShowMusic(bool enabled, bool hasSession, DateTimeOffset? sessionEndedAt, DateTimeOffset now) =>
        enabled && (hasSession || (sessionEndedAt is { } ended && now - ended < MusicLinger));

    /// <summary>One line for the music widget: "title · artist", or what is known of them.</summary>
    public static string MusicLine(string? title, string? artist)
    {
        var name = title?.Trim() ?? string.Empty;
        var by = artist?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            return by.Length == 0 ? "正在播放" : by;
        }
        return by.Length == 0 ? name : $"{name} · {by}";
    }

    /// <summary>Use the Windows time format, including the local AM/PM position.</summary>
    public static string ClockTime(DateTime now, CultureInfo culture, bool showSeconds = false)
    {
        if (!showSeconds) return now.ToString("t", culture);

        // A customized Windows long time pattern may omit seconds as well.
        var pattern = culture.DateTimeFormat.LongTimePattern;
        if (!pattern.Contains('s'))
        {
            var minute = pattern.LastIndexOf('m');
            pattern = minute >= 0 ? pattern.Insert(minute + 1, ":ss") : "HH:mm:ss";
        }
        return now.ToString(pattern, culture);
    }

    /// <summary>The date under the time, such as "12/11 周四".</summary>
    public static string ClockDate(DateTime now) =>
        $"{now.Month}/{now.Day} 周{"日一二三四五六"[(int)now.DayOfWeek]}";
}
