using System.Text;
using System.Text.RegularExpressions;

namespace BingLan.Core.TopBar;

/// <summary>
/// Cleans track metadata reported by SMTC players for local/online lyric lookup and display formatting.
/// </summary>
public static partial class LyricTitleRules
{
    /// <summary>Removes version and quality decorations from a track title for lookup matching.</summary>
    public static string CleanTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var text = title.Trim();
        text = BracketPattern().Replace(text, match => IsDecoration(match.Groups["inner"].Value) ? " " : match.Value);
        text = BareDecorationPattern().Replace(text, " ");
        text = FeaturedArtistPattern().Replace(text, " ");
        text = WhitespacePattern().Replace(text, " ").Trim();
        return text.Trim('-', '—', '–', '_', '·', '|', '/', '、', ',', '，', ':', '：').Trim();
    }

    /// <summary>Normalizes an artist string for lyric matching.</summary>
    public static string CleanArtist(string? artist)
    {
        if (string.IsNullOrWhiteSpace(artist))
        {
            return string.Empty;
        }

        var text = FeaturedArtistPattern().Replace(artist, " ");
        return WhitespacePattern().Replace(text, " ").Trim();
    }

    /// <summary>Builds a search query combining cleaned title and artist without duplicating the artist.</summary>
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
    /// Formats the fallback display label shown in the top bar when lyrics are unavailable or disabled:
    /// <c>歌手 - 歌名</c> when both are present, or just the title when the artist is absent or already embedded.
    /// </summary>
    public static string FormatNowPlayingFallback(string? artist, string? title)
    {
        var cleanTitle = CollapseSingleLine(title);
        var cleanArtist = CollapseSingleLine(artist);
        if (cleanTitle.Length == 0)
        {
            return cleanArtist;
        }

        if (cleanArtist.Length == 0)
        {
            return cleanTitle;
        }

        if (cleanTitle.StartsWith($"{cleanArtist} -", StringComparison.OrdinalIgnoreCase)
            || cleanTitle.StartsWith($"{cleanArtist}-", StringComparison.OrdinalIgnoreCase)
            || cleanTitle.EndsWith($"- {cleanArtist}", StringComparison.OrdinalIgnoreCase))
        {
            return cleanTitle;
        }

        return $"{cleanArtist} - {cleanTitle}";
    }

    /// <summary>Whether a title looks like a web page or video title rather than a clean track title.</summary>
    public static bool LooksLikePageTitle(string? title) =>
        !string.IsNullOrWhiteSpace(title) && PageTitleHintPattern().IsMatch(title);

    /// <summary>Case- and width-insensitive compact form used when comparing titles/artists/filenames.</summary>
    public static string NormalizeForCompare(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Trim())
        {
            if (char.IsWhiteSpace(character))
            {
                continue;
            }

            var normalized = character is >= '\uFF01' and <= '\uFF5E'
                ? (char)(character - 0xFEE0)
                : character;
            builder.Append(char.ToLowerInvariant(normalized));
        }

        return builder.ToString();
    }

    private static string CollapseSingleLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return WhitespacePattern().Replace(value.Replace('\r', ' ').Replace('\n', ' '), " ").Trim();
    }

    private static bool IsDecoration(string inner)
    {
        var value = inner.Trim();
        if (value.Length == 0 || value.Length > 24)
        {
            return false;
        }

        return DecorationKeywordPattern().IsMatch(value) || QualityTagPattern().IsMatch(value);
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
