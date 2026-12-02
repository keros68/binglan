using BingLan.Core.Dock;

namespace BingLan.Core.Models;

/// <summary>
/// Snapshot of a file box window used to determine whether an expanded box visually
/// covers another file box on the same screen.
/// </summary>
public sealed record FileBoxOverlapEntry(
    Guid Id,
    string? ScreenKey,
    PixelRect Bounds,
    double DpiScaleX,
    double DpiScaleY,
    bool IsCollapsed,
    bool IsEligibleOccluder,
    bool IsEligibleTarget,
    long RecencyOrder);

/// <summary>
/// Pure rules for transiently hiding lower file boxes covered by an expanded file box.
/// Keeps occlusion session-only so persisted placement and hidden state are never altered.
/// </summary>
public static class FileBoxOverlapRules
{
    public const double MinOverlapWidthDip = 24d;
    public const double MinOverlapHeightDip = 12d;

    public static IReadOnlySet<Guid> ResolveOccludedBoxIds(IReadOnlyList<FileBoxOverlapEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count < 2)
        {
            return new HashSet<Guid>();
        }

        // Order expanded occluders by most recent expansion/interaction first so two expanded
        // boxes never mutually hide each other. Ties break deterministically by Top then Id.
        var occluders = entries
            .Where(entry => entry.IsEligibleOccluder && !entry.IsCollapsed && entry.Bounds.HasArea)
            .OrderByDescending(entry => entry.RecencyOrder)
            .ThenBy(entry => entry.Bounds.Top)
            .ThenBy(entry => entry.Id)
            .ToList();

        if (occluders.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var occluderRank = new Dictionary<Guid, int>(occluders.Count);
        for (var i = 0; i < occluders.Count; i++)
        {
            occluderRank[occluders[i].Id] = i;
        }

        var occluded = new HashSet<Guid>();
        for (var i = 0; i < occluders.Count; i++)
        {
            var occluder = occluders[i];
            if (occluded.Contains(occluder.Id))
            {
                continue;
            }

            foreach (var target in entries)
            {
                if (target.Id == occluder.Id
                    || !target.IsEligibleTarget
                    || !target.Bounds.HasArea
                    || occluded.Contains(target.Id)
                    || !SameScreen(occluder.ScreenKey, target.ScreenKey))
                {
                    continue;
                }

                // A lower-priority expanded box cannot occlude a higher-priority expanded box.
                if (occluderRank.TryGetValue(target.Id, out var targetRank) && targetRank < i)
                {
                    continue;
                }

                if (OverlapsSignificantly(occluder.Bounds, target.Bounds, target.DpiScaleX, target.DpiScaleY))
                {
                    occluded.Add(target.Id);
                }
            }
        }

        return occluded;
    }

    internal static bool OverlapsSignificantly(
        PixelRect occluder,
        PixelRect target,
        double targetDpiScaleX,
        double targetDpiScaleY)
    {
        var overlapWidth = Math.Min(occluder.Right, target.Right) - Math.Max(occluder.Left, target.Left);
        var overlapHeight = Math.Min(occluder.Bottom, target.Bottom) - Math.Max(occluder.Top, target.Top);
        if (overlapWidth <= 0 || overlapHeight <= 0)
        {
            return false;
        }

        var scaleX = double.IsFinite(targetDpiScaleX) && targetDpiScaleX > 0d ? targetDpiScaleX : 1d;
        var scaleY = double.IsFinite(targetDpiScaleY) && targetDpiScaleY > 0d ? targetDpiScaleY : 1d;
        var minWidth = Math.Min(target.Width, Math.Max(1, (int)Math.Round(MinOverlapWidthDip * scaleX)));
        var minHeight = Math.Min(target.Height, Math.Max(1, (int)Math.Round(MinOverlapHeightDip * scaleY)));
        return overlapWidth >= minWidth && overlapHeight >= minHeight;
    }

    private static bool SameScreen(string? first, string? second) =>
        string.Equals(first?.Trim() ?? string.Empty, second?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
}
