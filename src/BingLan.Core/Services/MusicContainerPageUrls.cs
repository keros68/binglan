namespace BingLan.Core.Services;

/// <summary>
/// Relative page paths of the go-music-dl companion's discovery
/// (「发现」) surface, built from the container cards that
/// <see cref="MusicContainerPageParser"/> reads. Pure string work so
/// the App-side fetch wrappers stay one-liners and the shapes are
/// smoke-testable without a running companion. Page shapes verified
/// against the real companion 2026-12-02 (music-fusion/invest-p2.md §3):
/// container lists take a comma-joined enabled-source list; a toplist's
/// songs need source + toplist_id; a playlist's songs need id + source.
/// The user-playlists page is the exception (verified in
/// music-fusion/invest-myplaylists.md): its parameter is the PLURAL
/// "sources" as repeated parameters — a singular "source=" is ignored
/// and a comma-joined value is filtered out, both silently falling
/// back to the full default page — so BingLan always fetches it one
/// source at a time.
/// </summary>
public static class MusicContainerPageUrls
{
    /// <summary>
    /// The sources whose accounts expose user playlists upstream
    /// (netease/qq/kugou/soda — bilibili can QR-login but has
    /// no user-playlists support and must NOT be listed).
    /// </summary>
    public static readonly IReadOnlyList<string> UserPlaylistSources =
        ["netease", "qq", "kugou", "soda"];

    /// <summary>Whether a source supports the「我的歌单」page at all.</summary>
    public static bool SupportsUserPlaylists(string? source) =>
        source is not null
        && UserPlaylistSources.Contains(source.Trim().ToLowerInvariant());

    /// <summary>
    /// The「我的歌单」page (/music/user_playlists) for ONE source:
    /// a single "sources" value (the endpoint's repeated-parameter
    /// form with one entry). Never singular, never comma-joined.
    /// </summary>
    public static string UserPlaylistsPage(string source) =>
        $"/music/user_playlists?sources={Escape(source?.Trim().ToLowerInvariant())}";

    /// <summary>The chart list page (/music/toplists) for the enabled sources.</summary>
    public static string ToplistsPage(IEnumerable<string> sources) =>
        $"/music/toplists?sources={JoinSources(sources)}";

    /// <summary>The recommended-playlists page (/music/recommend) for the enabled sources.</summary>
    public static string RecommendPage(IEnumerable<string> sources) =>
        $"/music/recommend?sources={JoinSources(sources)}";

    /// <summary>The song page inside one chart (song cards parse with the search parser).</summary>
    public static string ToplistSongsPage(MusicToplistCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return $"/music/toplist_songs?source={Escape(card.Source)}&toplist_id={Escape(card.ToplistId)}";
    }

    /// <summary>The song page inside one recommended playlist.</summary>
    public static string PlaylistSongsPage(MusicPlaylistCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return $"/music/playlist?id={Escape(card.Id)}&source={Escape(card.Source)}";
    }

    private static string JoinSources(IEnumerable<string> sources) =>
        string.Join(",", sources.Select(Escape));

    private static string Escape(string? value) => Uri.EscapeDataString(value ?? string.Empty);
}
