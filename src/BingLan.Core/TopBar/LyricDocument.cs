namespace BingLan.Core.TopBar;

/// <summary>Which lyric format a document was parsed from.</summary>
public enum LyricFormat
{
    /// <summary>No lyric was available.</summary>
    None,

    /// <summary>Line-by-line timestamps, the format every player falls back to.</summary>
    Lrc,

    /// <summary>Word-by-word timestamps (NetEase YRC / Kugou KRC), reduced to lines here.</summary>
    Yrc
}

/// <summary>One line of lyric text and when it starts.</summary>
/// <param name="Time">Offset from the start of the track.</param>
/// <param name="Text">The line itself, already trimmed.</param>
public readonly record struct LyricLine(TimeSpan Time, string Text);

/// <summary>
/// A parsed lyric track. Only line-level timing is kept: the bar shows one line at a time,
/// so per-word timings would be parsed and then thrown away.
/// </summary>
public sealed class LyricDocument
{
    /// <summary>A document with no lines; callers render nothing for it.</summary>
    public static LyricDocument Empty { get; } = new([], LyricFormat.None);

    public LyricDocument(IReadOnlyList<LyricLine> lines, LyricFormat format)
    {
        Lines = lines;
        Format = format;
    }

    /// <summary>Lines in ascending start order; empty when there is no lyric.</summary>
    public IReadOnlyList<LyricLine> Lines { get; }

    /// <summary>Format the lines came from.</summary>
    public LyricFormat Format { get; }

    /// <summary>Whether there is anything to show.</summary>
    public bool HasLines => Lines.Count > 0;
}
