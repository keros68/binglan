namespace BingLan.Core.TopBar;

/// <summary>
/// Picks which lyric line belongs to a playback position and validates lyric duration fit.
/// </summary>
public static class LyricTimelineRules
{
    /// <summary>Small lead-in so lines flip right on beat without feeling sluggish.</summary>
    private static readonly TimeSpan LeadIn = TimeSpan.FromMilliseconds(200);

    /// <summary>Clamps a resolved playback position into <c>[0, duration]</c> when duration is known.</summary>
    public static TimeSpan ClampPosition(TimeSpan position, TimeSpan duration)
    {
        if (position <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        if (duration > TimeSpan.Zero && position > duration)
        {
            return duration;
        }

        return position;
    }

    /// <summary>
    /// Index of the active line, or -1 when the position is still before the first line or
    /// the document is empty.
    /// </summary>
    public static int ResolveIndex(IReadOnlyList<LyricLine> lines, TimeSpan position, int offsetMilliseconds = 0)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
        {
            return -1;
        }

        var adjusted = position - TimeSpan.FromMilliseconds(offsetMilliseconds) + LeadIn;
        if (adjusted < lines[0].Time)
        {
            return -1;
        }

        var low = 0;
        var high = lines.Count - 1;
        var result = 0;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            if (lines[middle].Time <= adjusted)
            {
                result = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return result;
    }

    /// <summary>Text of the active line, or <c>null</c> before the first line.</summary>
    public static string? ResolveText(IReadOnlyList<LyricLine> lines, TimeSpan position, int offsetMilliseconds = 0)
    {
        var index = ResolveIndex(lines, position, offsetMilliseconds);
        return index < 0 ? null : lines[index].Text;
    }

    /// <summary>
    /// Whether a lyric document plausibly belongs to a track of the given duration.
    /// </summary>
    public static bool IsPlausibleForDuration(IReadOnlyList<LyricLine> lines, TimeSpan duration)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0 || duration <= TimeSpan.Zero)
        {
            return true;
        }

        var lastLine = lines[^1].Time;
        var tolerance = TimeSpan.FromSeconds(120);
        return lastLine <= duration + tolerance && lastLine >= duration * 0.5;
    }

    /// <summary>
    /// Remaining time until the next lyric line starts, or <c>null</c> when already on the last line.
    /// </summary>
    public static TimeSpan? TimeToNextLine(
        IReadOnlyList<LyricLine> lines,
        TimeSpan position,
        int offsetMilliseconds = 0)
    {
        var index = ResolveIndex(lines, position, offsetMilliseconds);
        var next = index + 1;
        if (next >= lines.Count)
        {
            return null;
        }

        var remaining = lines[next].Time - (position - TimeSpan.FromMilliseconds(offsetMilliseconds));
        return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
    }
}
