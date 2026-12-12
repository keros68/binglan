namespace BingLan.Core.Dock;

/// <summary>Per-Dock activation order. Only window and process IDs survive between snapshots.</summary>
public sealed class RecentDockWindows
{
    private const int Limit = DockPreviewRules.MaximumThumbnailCardCount;
    private readonly Dictionary<(nint Handle, uint ProcessId), long> _lastUsed = [];
    private readonly HashSet<(nint Handle, uint ProcessId)> _live = [];
    private long _sequence;

    public void Observe(IReadOnlyList<DockItem> items)
    {
        _live.Clear();
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Group is not { } group) continue;
            for (var j = 0; j < group.Windows.Count; j++)
            {
                var window = group.Windows[j];
                var key = (window.Handle, window.ProcessId);
                _live.Add(key);
                if (window.IsForeground) _lastUsed[key] = ++_sequence;
            }
        }
        foreach (var key in _lastUsed.Keys)
        {
            if (!_live.Contains(key)) _lastUsed.Remove(key);
        }
    }

    public TrackedWindow[] Select(IReadOnlyList<DockItem> items, Func<TrackedWindow, bool>? isLive = null)
    {
        // Start with the Dock's current, filtered windows. Its existing order fills unused
        // slots until there have been enough activations in this session.
        var ordered = items.Where(item => item.Group is not null)
            .SelectMany(item => item.Group!.Windows)
            .DistinctBy(window => window.Handle)
            .OrderByDescending(window => _lastUsed.GetValueOrDefault((window.Handle, window.ProcessId)));
        return (isLive is null ? ordered : ordered.Where(isLive)).Take(Limit).ToArray();
    }
}
