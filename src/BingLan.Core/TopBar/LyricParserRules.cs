using System.Globalization;
using System.Text.RegularExpressions;

namespace BingLan.Core.TopBar;

/// <summary>
/// Parses raw LRC and word-timed YRC lyric text into a sorted <see cref="LyricDocument"/>.
/// </summary>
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

            // Support millisecond-pair YRC line headers: [startMs,durationMs](wStart,wDur,0)word...
            var yrcHeader = YrcLineHeaderPattern().Match(line);
            if (yrcHeader.Success
                && long.TryParse(yrcHeader.Groups["start"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var startMs)
                && startMs >= 0)
            {
                var yrcBody = line[yrcHeader.Length..];
                if (WordTimingPattern().IsMatch(yrcBody))
                {
                    isWordTimed = true;
                    yrcBody = WordTimingPattern().Replace(yrcBody, string.Empty);
                }

                yrcBody = yrcBody.Trim();
                if (yrcBody.Length > 0)
                {
                    isWordTimed = true;
                    lines.Add(new LyricLine(TimeSpan.FromMilliseconds(startMs), yrcBody));
                }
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

        lines.Sort(static (left, right) => left.Time.CompareTo(right.Time));
        return new LyricDocument(lines, isWordTimed ? LyricFormat.Yrc : LyricFormat.Lrc);
    }

    /// <summary>
    /// Whether the lyric is a single-line placeholder such as "暂无歌词"/"纯音乐" rather than real lyrics.
    /// </summary>
    public static bool IsPlaceholder(LyricDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Lines.Count != 1)
        {
            return false;
        }

        var text = document.Lines[0].Text.Trim();
        if (text.Length > 18)
        {
            return false;
        }

        return text.Contains("暂无歌词", StringComparison.Ordinal)
            || text.Contains("纯音乐", StringComparison.Ordinal)
            || text.Contains("请欣赏", StringComparison.Ordinal)
            || text.Contains("没有歌词", StringComparison.Ordinal)
            || string.Equals(text, "instrumental", StringComparison.OrdinalIgnoreCase);
    }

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
        if (!int.TryParse(minuteText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) || minutes < 0)
        {
            return false;
        }

        if (!double.TryParse(secondText, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            return false;
        }

        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0d || seconds >= 60d)
        {
            return false;
        }

        time = TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds);
        return true;
    }

    [GeneratedRegex(@"^\[(?<start>\d+),(?<duration>\d+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex YrcLineHeaderPattern();

    [GeneratedRegex(@"\[(?<minute>\d{1,3}):(?<second>\d{1,2}(?:\.\d{1,3})?)\]", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampPattern();

    [GeneratedRegex(@"\(\s*\d+\s*,\s*\d+\s*,\s*-?\d+\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex WordTimingPattern();
}
