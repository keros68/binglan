using System.Text.RegularExpressions;

namespace BingLan.Core.TopBar;

/// <summary>
/// Cleans the track metadata a player reports so it can be used as a lyric search key.
/// </summary>
/// <remarks>
/// Players do not agree on how to name a track: desktop clients send the album version,
/// browser tabs send things like <c>【4K】周杰伦 - 晴天 官方MV</c>, and everything in
/// between carries <c>(Live)</c>, <c>(伴奏)</c>, <c>feat.</c> and similar decorations.
/// The cleaned title is only ever used as a search key, never displayed.
/// </remarks>
public static partial class LyricTitleRules
{
    /// <summary>Removes version and quality decorations from a track title.</summary>
    public static string CleanTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var text = title.Trim();

        // Bracketed decorations are the common case; the content decides whether it is a
        // version tag ("Live", "伴奏", "1080P") or part of the real title ("(500 Miles)").
        text = BracketPattern().Replace(text, match => IsDecoration(match.Groups["inner"].Value) ? " " : match.Value);

        // Bare decorations that browsers append without brackets.
        text = BareDecorationPattern().Replace(text, " ");

        // Featured artists are not part of the title for search purposes.
        text = FeaturedArtistPattern().Replace(text, " ");

        text = WhitespacePattern().Replace(text, " ").Trim();
        return text.Trim('-', '—', '–', '_', '·', '|', '/', '、', ',', '，', ':', '：').Trim();
    }

    /// <summary>Normalizes an artist string for use in a search query.</summary>
    public static string CleanArtist(string? artist)
    {
        if (string.IsNullOrWhiteSpace(artist))
        {
            return string.Empty;
        }

        var text = FeaturedArtistPattern().Replace(artist, " ");
        return WhitespacePattern().Replace(text, " ").Trim();
    }

    /// <summary>
    /// Builds the query used to look the lyric up: title first, then the artist unless the
    /// title already contains it.
    /// </summary>
    public static string BuildSearchQuery(string? title, string? artist)
    {
        var cleanTitle = CleanTitle(title);
        var cleanArtist = CleanArtist(artist);
        if (cleanTitle.Length == 0)
        {
            return cleanArtist;
        }

        if (cleanArtist.Length == 0
            || cleanTitle.Contains(cleanArtist, StringComparison.OrdinalIgnoreCase))
        {
            return cleanTitle;
        }

        return $"{cleanTitle} {cleanArtist}";
    }

    /// <summary>
    /// Whether a title looks like a page or video name rather than a track name, which
    /// tells the caller the metadata is too noisy to trust without the artist.
    /// </summary>
    public static bool LooksLikePageTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        return PageTitleHintPattern().IsMatch(title);
    }

    /// <summary>Case and width insensitive form used when comparing two titles.</summary>
    public static string NormalizeForCompare(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var character in value.Trim())
        {
            if (char.IsWhiteSpace(character))
            {
                continue;
            }

            // Full-width ASCII is common in Chinese titles; fold it so both forms match.
            var normalized = character is >= '\uFF01' and <= '\uFF5E' ? (char)(character - 0xFEE0) : character;
            builder.Append(char.ToLowerInvariant(normalized));
        }

        return builder.ToString();
    }

    private static bool IsDecoration(string inner)
    {
        var value = inner.Trim();
        if (value.Length == 0 || value.Length > 24)
        {
            return false;
        }

        if (DecorationKeywordPattern().IsMatch(value))
        {
            return true;
        }

        // Pure quality or format tags: 4K, 1080P, FLAC, 320K, HQ.
        return QualityTagPattern().IsMatch(value);
    }

    [GeneratedRegex(@"【(?<inner>[^】]*)】|（(?<inner>[^）]*)）|\((?<inner>[^)]*)\)|\[(?<inner>[^\]]*)\]", RegexOptions.CultureInvariant)]
    private static partial Regex BracketPattern();

    [GeneratedRegex(
        @"(?:\s*[-—–|]\s*)?(?:官方\s*)?(?:MV|M/V|高音质|无损音质|完整版|高清版|超清|歌词版|动态歌词|纯享版?|现场版?|伴奏版?|翻唱版?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareDecorationPattern();

    [GeneratedRegex(@"[\s,，、]*\b(?:feat|ft)\.?\s*[^,，、()（）\[\]【】]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeaturedArtistPattern();

    [GeneratedRegex(@"(?:live|现场|演唱会|伴奏|纯音乐|instrumental|remix|dj|混音|重制|remaster(?:ed)?|acoustic|不插电|demo|片段|试听|翻自|翻唱|cover|女声|男声|和声|伴唱|升调|降调|加速|降速|慢速|抖音|热歌|完整版|纯享|高音质|无损|音频|官方)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DecorationKeywordPattern();

    [GeneratedRegex(@"^(?:\d{1,4}\s*[pkKP]|\d{1,4}p)$", RegexOptions.CultureInvariant)]
    private static partial Regex QualityTagPattern();

    [GeneratedRegex(@"【|】|官方MV|动态歌词|完整版|高清|1080P|4K|音乐视频", RegexOptions.CultureInvariant)]
    private static partial Regex PageTitleHintPattern();

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespacePattern();
}
