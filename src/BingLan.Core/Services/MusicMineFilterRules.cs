namespace BingLan.Core.Services;

/// <summary>
/// Platform filter of the「我的歌单」view (主人 2026-12-02 13:37):
/// beside「全部」, one chip per platform that BOTH supports user
/// playlists upstream (<see cref="MusicContainerPageUrls.UserPlaylistSources"/>)
/// AND is logged in on this machine — logged-out platforms get no
/// chip and no placeholder. Chips follow the owner's source order,
/// not the whitelist order. Filtering itself is a pure local pass
/// over the cards already fetched source by source; switching chips
/// never refetches. A null filter means「全部」(every card, in the
/// fetched grouping).
/// </summary>
public static class MusicMineFilterRules
{
    /// <summary>The chip sources: supported ∩ logged-in, in source order.</summary>
    public static IReadOnlyList<string> FilterSources(
        IEnumerable<string> loggedSources, IReadOnlyList<string> sourceOrder)
    {
        ArgumentNullException.ThrowIfNull(loggedSources);
        ArgumentNullException.ThrowIfNull(sourceOrder);
        var logged = new HashSet<string>(
            loggedSources
                .Select(source => source?.Trim().ToLowerInvariant())
                .Where(key => key is { Length: > 0 })
                .Cast<string>(),
            StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var raw in sourceOrder)
        {
            var key = raw?.Trim().ToLowerInvariant();
            if (key is { Length: > 0 }
                && logged.Contains(key)
                && MusicContainerPageUrls.SupportsUserPlaylists(key)
                && !result.Contains(key))
            {
                result.Add(key);
            }
        }
        // A supported, logged-in source missing from the order still
        // earns its chip, behind the ordered ones (whitelist order).
        foreach (var known in MusicContainerPageUrls.UserPlaylistSources)
        {
            if (logged.Contains(known) && !result.Contains(known))
            {
                result.Add(known);
            }
        }
        return result;
    }

    /// <summary>Whether one card survives the filter (null filter =「全部」).</summary>
    public static bool Matches(string? cardSource, string? filterSource) =>
        string.IsNullOrWhiteSpace(filterSource)
        || string.Equals(
            cardSource?.Trim(), filterSource.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The cards surviving the filter, in their original order.</summary>
    public static IReadOnlyList<T> Apply<T>(
        IEnumerable<T> cards, Func<T, string?> sourceOf, string? filterSource)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(sourceOf);
        return cards.Where(card => Matches(sourceOf(card), filterSource)).ToList();
    }
}
