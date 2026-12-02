namespace BingLan.Core.Services;

/// <summary>One track to insert into the visible list at <see cref="Index"/> (its position in the merged list).</summary>
public sealed record MusicSearchInsertion(int Index, MusicOnlineTrack Track);

/// <summary>
/// What one source batch changed in the merged search results:
/// <see cref="Removed"/> rows leave the list first (displaced
/// lower-priority duplicates), then each of <see cref="Insertions"/>
/// goes in at its index, ascending — applying a delta in that order
/// reproduces <see cref="MusicSearchResultMerger.Results"/> exactly.
/// </summary>
public sealed record MusicSearchMergeDelta(
    IReadOnlyList<MusicSearchInsertion> Insertions,
    IReadOnlyList<MusicOnlineTrack> Removed)
{
    public bool IsEmpty => Insertions.Count == 0 && Removed.Count == 0;

    public static readonly MusicSearchMergeDelta Empty = new([], []);
}

/// <summary>
/// Merges the per-source batches of one progressive online search into
/// a single list ordered by the owner's source order (主人 2026-12-02
/// 13:35 定版): a source's tracks form one contiguous group, groups
/// follow the configured SourceOrder, and inside a group the server's
/// own page order is kept untouched. Batches still merge the moment
/// they land — a later batch from an earlier-ordered source inserts
/// ahead of the groups already shown, never waits for the rest.
///
/// De-duplication (same key as always, see
/// <see cref="MusicSearchPageParser.DedupeKey"/>): the surviving copy
/// of a song is the one from the EARLIEST source in the order, not the
/// first to arrive. A later batch from an earlier-ordered source
/// therefore REPLACES the copy already shown (the delta reports the
/// old copy under Removed and the new one at its group position); a
/// later batch from a later-ordered source is dropped. Within one
/// source the first card on the page wins, as before.
/// </summary>
public sealed class MusicSearchResultMerger
{
    private readonly IReadOnlyList<string> _sourceOrder;
    private readonly List<MusicOnlineTrack> _results = [];
    private readonly Dictionary<string, MusicOnlineTrack> _byKey = new(StringComparer.Ordinal);

    public MusicSearchResultMerger(IReadOnlyList<string> sourceOrder)
    {
        _sourceOrder = sourceOrder ?? [];
    }

    /// <summary>The merged list so far, in display order.</summary>
    public IReadOnlyList<MusicOnlineTrack> Results => _results;

    /// <summary>
    /// Position of a source in the configured order (case-insensitive).
    /// A source missing from the order ranks behind every listed one.
    /// </summary>
    public int RankOf(string? source)
    {
        var key = source?.Trim();
        if (key is { Length: > 0 })
        {
            for (var i = 0; i < _sourceOrder.Count; i++)
            {
                if (string.Equals(_sourceOrder[i]?.Trim(), key, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }
        return _sourceOrder.Count;
    }

    /// <summary>
    /// Merges one source's page (in page order) and returns the delta
    /// the visible list needs. Tracks are grouped by their own Source
    /// field, which the companion stamps on every card.
    /// </summary>
    public MusicSearchMergeDelta MergeBatch(IReadOnlyList<MusicOnlineTrack> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        var before = _results.ToList();
        foreach (var track in tracks)
        {
            var key = MusicSearchPageParser.DedupeKey(track);
            if (_byKey.TryGetValue(key, out var existing))
            {
                if (RankOf(track.Source) >= RankOf(existing.Source))
                {
                    // The copy already shown comes from an earlier (or
                    // the same) source in the order: it stays.
                    continue;
                }
                // This batch's source outranks the shown copy: the
                // shown copy leaves and this one takes its place at
                // its own group's position below.
                _results.Remove(existing);
                _byKey.Remove(key);
            }
            InsertGrouped(track);
            _byKey[key] = track;
        }
        if (before.Count == _results.Count
            && before.SequenceEqual(_results))
        {
            return MusicSearchMergeDelta.Empty;
        }
        var beforeSet = new HashSet<MusicOnlineTrack>(before, ReferenceEqualityComparer.Instance);
        var afterSet = new HashSet<MusicOnlineTrack>(_results, ReferenceEqualityComparer.Instance);
        var removed = before.Where(track => !afterSet.Contains(track)).ToList();
        var insertions = new List<MusicSearchInsertion>();
        for (var i = 0; i < _results.Count; i++)
        {
            if (!beforeSet.Contains(_results[i]))
            {
                insertions.Add(new MusicSearchInsertion(i, _results[i]));
            }
        }
        return new MusicSearchMergeDelta(insertions, removed);
    }

    /// <summary>
    /// Inserts at the head of this track's source group: just before
    /// the first shown track whose source ranks later. Tracks of the
    /// same source already shown keep their relative order because the
    /// new track lands behind them (rank equal, not later).
    /// </summary>
    private void InsertGrouped(MusicOnlineTrack track)
    {
        var rank = RankOf(track.Source);
        var index = _results.Count;
        for (var i = 0; i < _results.Count; i++)
        {
            if (RankOf(_results[i].Source) > rank)
            {
                index = i;
                break;
            }
        }
        _results.Insert(index, track);
    }
}
