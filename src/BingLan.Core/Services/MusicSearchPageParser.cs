using System.Net;
using System.Text.RegularExpressions;

namespace BingLan.Core.Services;

/// <summary>
/// One song card from the companion's server-rendered search page.
/// <see cref="Extra"/> is the raw extra JSON string the companion expects
/// back on inspect/download calls ("" when the card carries none).
/// </summary>
public sealed record MusicOnlineTrack(
    string Id,
    string Source,
    string Name,
    string Artist,
    string Album,
    string AlbumId,
    string Cover,
    int DurationSeconds,
    string Extra);

/// <summary>
/// Parses the go-music-dl companion's /music/search HTML page. The page is
/// server-rendered: every result is an
/// <c>&lt;li class="song-card" data-id data-source data-name data-artist
/// data-album data-album-id data-cover data-duration data-extra&gt;</c>
/// element (verified against a real page captured 2026-12-01, see the
/// SmokeTests fixture). Pure string work — no HTML library — so it is
/// fully unit-testable; anything that does not look like a complete card
/// is skipped rather than throwing.
/// </summary>
public static partial class MusicSearchPageParser
{
    public static IReadOnlyList<MusicOnlineTrack> ParseSongCards(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return [];
        }

        var tracks = new List<MusicOnlineTrack>();
        foreach (Match tag in SongCardTagRegex().Matches(html))
        {
            var attributes = ParseAttributes(tag.Value);
            var id = Get(attributes, "data-id");
            var source = Get(attributes, "data-source");
            var name = Get(attributes, "data-name");
            if (id.Length == 0 || source.Length == 0 || name.Length == 0)
            {
                continue;
            }
            var durationText = Get(attributes, "data-duration");
            _ = int.TryParse(durationText, out var durationSeconds);
            tracks.Add(new MusicOnlineTrack(
                id,
                source,
                name,
                Get(attributes, "data-artist"),
                Get(attributes, "data-album"),
                Get(attributes, "data-album-id"),
                Get(attributes, "data-cover"),
                Math.Max(0, durationSeconds),
                Get(attributes, "data-extra")));
        }
        return tracks;
    }

    /// <summary>
    /// Cross-source de-duplication key: the same (name, artist) from
    /// another source is the same song for list purposes. Which copy
    /// survives is <see cref="MusicSearchResultMerger"/>'s call (the
    /// earliest source in the configured order wins, replacing a
    /// lower-priority copy already shown); this key only decides
    /// sameness and has not changed since P1.
    /// </summary>
    public static string DedupeKey(MusicOnlineTrack track) =>
        (track.Name.Trim() + "\n" + track.Artist.Trim()).ToUpperInvariant();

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

    private static string Get(Dictionary<string, string> attributes, string name) =>
        attributes.TryGetValue(name, out var value) ? value : string.Empty;

    // An <li ...> opening tag whose class list contains song-card. The tag
    // may span lines and carry the data-* attributes in any order.
    [GeneratedRegex("""<li\b[^>]*\bclass\s*=\s*"[^"]*\bsong-card\b[^"]*"[^>]*>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SongCardTagRegex();

    // name="double-quoted" or name='single-quoted' (data-extra is a
    // single-quoted, entity-encoded JSON blob on real pages).
    [GeneratedRegex("""([\w-]+)\s*=\s*(?:"([^"]*)"|'([^']*)')""")]
    private static partial Regex AttributeRegex();
}
