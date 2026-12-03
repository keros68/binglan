using System.Globalization;
using System.Text.RegularExpressions;

namespace BingLan.Core.Services;

/// <summary>One timed lyric line from an .lrc file.</summary>
public sealed record LrcLine(TimeSpan Time, string Text);

/// <summary>
/// A parsed .lrc document: the timed lines in play order plus the metadata
/// tags (ti/ar/al/by) when present. The document-level [offset:] shift is
/// already applied to every line time (clamped at zero).
/// </summary>
public sealed record LrcDocument(
    IReadOnlyList<LrcLine> Lines,
    string? Title,
    string? Artist);

/// <summary>
/// Pure .lrc parsing: [mm:ss.xx] text lines, several time tags on one line,
/// metadata tags, and the [offset:] shift. Anything unparsable is skipped,
/// never thrown — a malformed lyric file must not break playback. Lines
/// come back sorted by time so <see cref="FindCurrentLineIndex"/> can
/// binary-search the line that is current at a playback position.
/// </summary>
public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex TimeTagRegex();

    [GeneratedRegex(@"^\[(ti|ar|al|by|offset)\s*:\s*(.*?)\]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex MetadataTagRegex();

    public static LrcDocument Parse(string? content)
    {
        var lines = new List<LrcLine>();
        string? title = null;
        string? artist = null;
        var offset = TimeSpan.Zero;
        if (!string.IsNullOrWhiteSpace(content))
        {
            foreach (var rawLine in content.Replace("\r\n", "\n").Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0)
                {
                    continue;
                }
                var metadata = MetadataTagRegex().Match(line);
                if (metadata.Success)
                {
                    var value = metadata.Groups[2].Value.Trim();
                    switch (metadata.Groups[1].Value.ToLowerInvariant())
                    {
                        case "ti": title = value; break;
                        case "ar": artist = value; break;
                        case "offset":
                            if (double.TryParse(value, NumberStyles.Float,
                                    CultureInfo.InvariantCulture, out var offsetMs))
                            {
                                offset = TimeSpan.FromMilliseconds(offsetMs);
                            }
                            break;
                    }
                    continue;
                }
                var matches = TimeTagRegex().Matches(line);
                if (matches.Count == 0)
                {
                    continue;
                }
                var text = TimeTagRegex().Replace(line, string.Empty).Trim();
                foreach (Match match in matches)
                {
                    var minutes = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                    var seconds = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                    var fraction = TimeSpan.Zero;
                    if (match.Groups[3].Success)
                    {
                        var digits = match.Groups[3].Value;
                        var milliseconds = int.Parse(digits, CultureInfo.InvariantCulture)
                            * (digits.Length == 2 ? 10 : digits.Length == 1 ? 100 : 1);
                        fraction = TimeSpan.FromMilliseconds(milliseconds);
                    }
                    lines.Add(new LrcLine(
                        new TimeSpan(0, minutes, seconds) + fraction, text));
                }
            }
        }
        if (offset != TimeSpan.Zero)
        {
            for (var i = 0; i < lines.Count; i++)
            {
                var shifted = lines[i].Time + offset;
                lines[i] = lines[i] with { Time = shifted < TimeSpan.Zero ? TimeSpan.Zero : shifted };
            }
        }
        lines.Sort((a, b) => a.Time.CompareTo(b.Time));
        return new LrcDocument(lines, title, artist);
    }

    /// <summary>
    /// Removes the karaoke tail tag from lines shaped
    /// <c>[mm:ss.xx]text[mm:ss.xx]</c> — the form the music companion's
    /// download_lrc endpoint returns (X-Lyric-Format: karaoke), where the
    /// trailing tag is the NEXT line's start time. <see cref="Parse"/>
    /// never renders that tag as text (it strips every tag), but it does
    /// turn it into a second entry carrying the same text at the tail
    /// time, so the current-line lookup can resurrect the previous line.
    /// Stripping the tail before saving keeps one entry per lyric line.
    /// Lines that do not start AND end with a time tag (plain lines,
    /// multi-tag prefixes like [t1][t2]text, metadata) pass untouched.
    /// </summary>
    public static string StripKaraokeTailTags(string? content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return string.Empty;
        }
        var lines = content.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            var matches = TimeTagRegex().Matches(line);
            if (matches.Count < 2)
            {
                continue;
            }
            var first = matches[0];
            var last = matches[^1];
            if (first.Index == 0 && last.Index + last.Length == line.Length)
            {
                lines[i] = line[..last.Index].TrimEnd();
            }
        }
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Index of the lyric line current at <paramref name="position"/>: the
    /// last line whose time has been reached, or -1 before the first line.
    /// </summary>
    public static int FindCurrentLineIndex(IReadOnlyList<LrcLine> lines, TimeSpan position)
    {
        var lo = 0;
        var hi = lines.Count - 1;
        var result = -1;
        while (lo <= hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (lines[mid].Time <= position)
            {
                result = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return result;
    }
}
