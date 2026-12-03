using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace BingLan.Core.Services;

/// <summary>
/// One chart (toplist) card from the companion's /music/toplists page.
/// All fields come from the card link's query string — the card carries
/// no data-* attributes (verified against a real page captured
/// 2026-12-02, see the SmokeTests fixtures).
/// </summary>
public sealed record MusicToplistCard(
    string Source,
    string ToplistId,
    string Name,
    string Cover,
    string Link,
    string Description,
    int TrackCount,
    string UpdateFrequency);

/// <summary>
/// One recommended-playlist card from the companion's /music/recommend
/// page. The playlist URL hides inside the card's onclick handler as a
/// JS-escaped navigateTo('...') string; the fields below are its query
/// parameters after unescaping (verified against a real page captured
/// 2026-12-02, see the SmokeTests fixtures).
/// </summary>
public sealed record MusicPlaylistCard(
    string Id,
    string Source,
    string Name,
    string Creator,
    string Cover,
    string Link,
    int TrackCount);

/// <summary>
/// Parses the container cards of the go-music-dl companion's discovery
/// pages (/music/toplists and /music/recommend). Song lists inside a
/// container are the same song-card markup as the search page and stay
/// with <see cref="MusicSearchPageParser.ParseSongCards"/> — this parser
/// only handles the two container card shapes. Pure string work, same
/// contract as the song parser: incomplete cards are skipped, never thrown.
/// </summary>
public static partial class MusicContainerPageParser
{
    public static IReadOnlyList<MusicToplistCard> ParseToplistCards(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return [];
        }

        var cards = new List<MusicToplistCard>();
        foreach (Match tag in ToplistCardTagRegex().Matches(html))
        {
            var attributes = ParseAttributes(tag.Value);
            var href = Get(attributes, "href");
            if (href.Length == 0)
            {
                continue;
            }
            var query = ParseQuery(href);
            var source = Get(query, "source");
            var toplistId = Get(query, "toplist_id");
            var name = Get(query, "toplist_name");
            if (name.Length == 0)
            {
                name = Get(query, "name");
            }
            if (source.Length == 0 || toplistId.Length == 0 || name.Length == 0)
            {
                continue;
            }
            _ = int.TryParse(Get(query, "track_count"), out var trackCount);
            cards.Add(new MusicToplistCard(
                source,
                toplistId,
                name,
                Get(query, "cover"),
                Get(query, "link"),
                Get(query, "description"),
                Math.Max(0, trackCount),
                Get(query, "update_frequency")));
        }
        return cards;
    }

    public static IReadOnlyList<MusicPlaylistCard> ParsePlaylistCards(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return [];
        }

        var cards = new List<MusicPlaylistCard>();
        foreach (Match tag in PlaylistCardTagRegex().Matches(html))
        {
            var attributes = ParseAttributes(tag.Value);
            var onclick = Get(attributes, "onclick");
            var navigate = NavigateToRegex().Match(onclick);
            if (!navigate.Success)
            {
                continue;
            }
            var url = UnescapeJavaScriptString(navigate.Groups[1].Value);
            var query = ParseQuery(url);
            var id = Get(query, "id");
            var source = Get(query, "source");
            var name = Get(query, "name");
            if (id.Length == 0 || source.Length == 0 || name.Length == 0)
            {
                continue;
            }
            _ = int.TryParse(Get(query, "track_count"), out var trackCount);
            cards.Add(new MusicPlaylistCard(
                id,
                source,
                name,
                Get(query, "creator"),
                Get(query, "cover"),
                Get(query, "link"),
                Math.Max(0, trackCount)));
        }
        return cards;
    }

    /// <summary>
    /// Reverses the escaping the companion's templates apply inside the
    /// single-quoted navigateTo('...') argument: \/ → /, \u0026 → &amp;,
    /// \\, \' and the usual control escapes.
    /// </summary>
    internal static string UnescapeJavaScriptString(string value)
    {
        if (!value.Contains('\\'))
        {
            return value;
        }
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c != '\\' || i + 1 >= value.Length)
            {
                builder.Append(c);
                continue;
            }
            var next = value[++i];
            switch (next)
            {
                case 'u' when i + 4 < value.Length
                    && int.TryParse(value.AsSpan(i + 1, 4),
                        System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out var codePoint):
                    builder.Append((char)codePoint);
                    i += 4;
                    break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                default: builder.Append(next); break;
            }
        }
        return builder.ToString();
    }

    /// <summary>Parses the query part of a (already unescaped) URL into a name/value map.</summary>
    private static Dictionary<string, string> ParseQuery(string url)
    {
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var start = url.IndexOf('?');
        if (start < 0 || start == url.Length - 1)
        {
            return query;
        }
        foreach (var pair in url[(start + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            var key = equals < 0 ? pair : pair[..equals];
            var raw = equals < 0 ? string.Empty : pair[(equals + 1)..];
            // Query values are form-encoded: '+' means a space and the
            // rest is percent-escaped UTF-8.
            query[Uri.UnescapeDataString(key.Replace('+', ' '))] =
                Uri.UnescapeDataString(raw.Replace('+', ' '));
        }
        return query;
    }

    private static Dictionary<string, string> ParseAttributes(string tagText)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in AttributeRegex().Matches(tagText))
        {
            var name = match.Groups[1].Value;
            var value = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
            attributes[name] = WebUtility.HtmlDecode(value ?? string.Empty).Trim();
        }
        return attributes;
    }

    private static string Get(Dictionary<string, string> values, string name) =>
        values.TryGetValue(name, out var value) ? value : string.Empty;

    // An <a ...> opening tag whose class list contains toplist-card.
    [GeneratedRegex("""<a\b[^>]*\bclass\s*=\s*"[^"]*\btoplist-card\b[^"]*"[^>]*>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ToplistCardTagRegex();

    // A <div ...> opening tag whose class list contains playlist-card.
    [GeneratedRegex("""<div\b[^>]*\bclass\s*=\s*"[^"]*\bplaylist-card\b[^"]*"[^>]*>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PlaylistCardTagRegex();

    // navigateTo('<js-escaped url>') — the argument may contain escaped
    // quotes/backslashes, so it is matched as escape-aware content.
    [GeneratedRegex("""navigateTo\(\s*'((?:\\.|[^'\\])*)'\s*\)""", RegexOptions.Singleline)]
    private static partial Regex NavigateToRegex();

    // name="double-quoted" or name='single-quoted'.
    [GeneratedRegex("""([\w-]+)\s*=\s*(?:"([^"]*)"|'([^']*)')""")]
    private static partial Regex AttributeRegex();
}
