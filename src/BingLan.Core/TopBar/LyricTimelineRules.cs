namespace BingLan.Core.TopBar;

/// <summary>
/// Picks which lyric line belongs to a playback position.
/// </summary>
/// <remarks>
/// The bar needs the line that has already started and not yet been replaced, so this is a
/// "last line at or before the position" search. Timestamps come from the player and can
/// sit a second or two off the audio, hence the user-tunable offset.
/// </remarks>
public static class LyricTimelineRules
{
    /// <summary>Position where the first line is considered to have started, minus a small lead.</summary>
    private static readonly TimeSpan LeadIn = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Index of the active line, or -1 when the position is still before the first line or
    /// the document is empty.
    /// </summary>
    /// <param name="lines">Lines sorted by start time.</param>
    /// <param name="position">Current playback position.</param>
    /// <param name="offsetMilliseconds">
    /// User tuning. Positive delays the lyric (the player runs ahead of the file), negative
    /// advances it.
    /// </param>
    public static int ResolveIndex(IReadOnlyList<LyricLine> lines, TimeSpan position, int offsetMilliseconds = 0)
    {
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
    /// Whether a lyric plausibly belongs to a track of the given length. Search can return a
    /// different song that happens to share a title, and a wrong lyric is worse than none,
    /// so the span has to overlap the audio.
    /// </summary>
    public static bool IsPlausibleForDuration(IReadOnlyList<LyricLine> lines, TimeSpan duration)
    {
        if (lines.Count == 0 || duration <= TimeSpan.Zero)
        {
            // 没有时长信息时无法判断，交给别的信号决定。
            return true;
        }

        var lastLine = lines[^1].Time;
        var tolerance = TimeSpan.FromSeconds(120);

        // 歌词应当在这首歌的时长附近结束：既不能比歌长太多（拿到加长版/串烧），
        // 也不能只覆盖开头一半不到（拿到同名副歌片段或别的版本）。
        return lastLine <= duration + tolerance
            && lastLine >= duration * 0.5;
    }

    /// <summary>
    /// Time until the next line starts, or <c>null</c> on the last line. The bar uses this
    /// to schedule a single wake-up per line instead of polling the clock every frame.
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
