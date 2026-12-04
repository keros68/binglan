namespace BingLan.Core.Models;

public static class LauncherFrequentRules
{
    /// <summary>An app opened once is a try-out, not yet a habit.</summary>
    public const int MinimumOpens = 2;

    /// <summary>
    /// The most-opened candidates for the free slots of the "常用" row, most opened first.
    /// Candidates keep their given order among equal counts, and ones opened fewer than
    /// <see cref="MinimumOpens"/> times are left out.
    /// </summary>
    public static IReadOnlyList<T> PickAutomatic<T>(
        IEnumerable<T> candidates, Func<T, int> openCount, int freeSlots)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(openCount);
        if (freeSlots <= 0)
        {
            return [];
        }
        return candidates
            .Select((item, index) => (item, index, count: openCount(item)))
            .Where(entry => entry.count >= MinimumOpens)
            .OrderByDescending(entry => entry.count)
            .ThenBy(entry => entry.index)
            .Take(freeSlots)
            .Select(entry => entry.item)
            .ToList();
    }
}
