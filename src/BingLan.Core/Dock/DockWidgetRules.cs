using System.Globalization;

namespace BingLan.Core.Dock;

/// <summary>
/// The widgets at the Dock's trailing end (music, tray and time, the control center button)
/// and how many icon cells each takes, so the Dock's length and icon fitting count them like
/// app icons. A horizontal Dock gives the wide widgets several cells; a vertical Dock keeps
/// every widget to one cell.
/// </summary>
public static class DockWidgetRules
{
    public const int MusicCellsHorizontal = 3;
    public const int TrayClockCellsHorizontal = 2;

    /// <summary>How long the music widget stays after playback ends, so a track change does not make the Dock jump.</summary>
    public static readonly TimeSpan MusicLinger = TimeSpan.FromSeconds(8);

    public static int MusicCells(bool vertical) => vertical ? 1 : MusicCellsHorizontal;

    public static int TrayClockCells(bool vertical) => vertical ? 1 : TrayClockCellsHorizontal;

    /// <summary>Cells the trailing group takes: the music widget when shown, tray and time, and the control center button.</summary>
    public static int TrailingCells(bool vertical, bool music, bool trayClock, bool controlCenter) =>
        (music ? MusicCells(vertical) : 0) + (trayClock ? TrayClockCells(vertical) : 0) + (controlCenter ? 1 : 0);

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

    /// <summary>The time on the tray and time widget, in Windows' short time format.</summary>
    public static string ClockTime(DateTime now, CultureInfo culture) =>
        now.ToString(culture.DateTimeFormat.ShortTimePattern, culture);

    /// <summary>The date under the time, such as "12/11 周四".</summary>
    public static string ClockDate(DateTime now) =>
        $"{now.Month}/{now.Day} 周{"日一二三四五六"[(int)now.DayOfWeek]}";
}
