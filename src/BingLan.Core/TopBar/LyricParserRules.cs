using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BingLan.Core.TopBar;

/// <summary>
/// Turns raw lyric text into <see cref="LyricDocument"/>.
/// </summary>
/// <remarks>
/// Both formats are handled with one pass because they share the same line timestamp:
/// an LRC line is <c>[mm:ss.xx]text</c>, a YRC line is <c>[mm:ss.mmm]text(word,word)</c>
/// where the parenthesised groups carry per-word timings. Dropping those groups leaves the
/// same line text, so word timing needs no separate parser.
/// </remarks>
public static partial class LyricParserRules
{
    /// <summary>Parses lyric text, auto-detecting LRC versus word-timed YRC.</summary>
    public static LyricDocument Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return LyricDocument.Empty;
        }

        var lines = new List<LyricLine>();
        var isWordTimed = false;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            var times = ReadTimestamps(line);
            if (times.Count == 0)
            {
                continue;
            }

            var body = TimestampPattern().Replace(line, string.Empty).Trim();
            if (WordTimingPattern().IsMatch(body))
            {
                isWordTimed = true;
                body = WordTimingPattern().Replace(body, string.Empty).Trim();
            }

            if (body.Length == 0)
            {
                continue;
            }

            foreach (var time in times)
            {
                lines.Add(new LyricLine(time, body));
            }
        }

        if (lines.Count == 0)
        {
            return LyricDocument.Empty;
        }

        // Duplicated tags (the same line sung twice) and players that emit lines out of
        // order both end up here, so the result is sorted once instead of trusting input.
        lines.Sort(static (left, right) => left.Time.CompareTo(right.Time));
        return new LyricDocument(lines, isWordTimed ? LyricFormat.Yrc : LyricFormat.Lrc);
    }

    /// <summary>Reads every <c>[mm:ss.xx]</c> tag on a line, in order of appearance.</summary>
    private static List<TimeSpan> ReadTimestamps(string line)
    {
        var times = new List<TimeSpan>(1);
        foreach (Match match in TimestampPattern().Matches(line))
        {
            if (TryParseTimestamp(match.Groups["minute"].Value, match.Groups["second"].Value, out var time))
            {
                times.Add(time);
            }
        }

        return times;
    }

    private static bool TryParseTimestamp(string minuteText, string secondText, out TimeSpan time)
    {
        time = default;
        if (!int.TryParse(minuteText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
        {
            return false;
        }

        if (!double.TryParse(secondText, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            return false;
        }

        if (seconds < 0 || seconds >= 60)
        {
            return false;
        }

        time = TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds);
        return true;
    }

    [GeneratedRegex(@"\[(?<minute>\d{1,3}):(?<second>\d{1,2}(?:\.\d{1,3})?)\]", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampPattern();

    [GeneratedRegex(@"\(\s*\d+\s*,\s*\d+\s*,\s*-?\d+\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex WordTimingPattern();
}
