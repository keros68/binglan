namespace BingLan.Core.Services;

/// <summary>
/// Sizes the roll-call detail layer so its viewport always ends on a whole
/// line. The expanded card grows by exactly the visible lines plus the
/// panel chrome, and anything beyond the cap stays reachable by scrolling
/// one whole line at a time. A fixed pixel cap alone lands mid-line — the
/// last visible row showed cut in half — so the height is snapped to the
/// largest whole-line prefix that fits the cap instead of hard-coding a
/// taller fixed height (the line count varies with the machine).
/// </summary>
public static class RollCallDetailLayout
{
    /// <summary>Detail panel chrome around the scroll viewport: 6px top +
    /// 6px bottom padding plus the 10px bottom margin.</summary>
    public const double PanelChrome = 22d;

    /// <summary>Longest the detail viewport may grow before scrolling.</summary>
    public const double MaxViewportHeight = 176d;

    /// <summary>
    /// Largest whole-line prefix of <paramref name="itemHeights"/> that fits
    /// in <paramref name="maxViewportHeight"/> (at least the first line, so
    /// a single very tall wrapped line still shows its head and scrolls).
    /// Zero or negative entries are skipped.
    /// </summary>
    public static double SnapViewportHeight(IReadOnlyList<double> itemHeights, double maxViewportHeight)
    {
        if (itemHeights.Count == 0 || maxViewportHeight <= 0)
        {
            return 0;
        }
        var total = 0d;
        foreach (var height in itemHeights)
        {
            if (height <= 0)
            {
                continue;
            }
            if (total > 0 && total + height > maxViewportHeight)
            {
                break;
            }
            total += height;
        }
        return total > 0 ? Math.Min(total, maxViewportHeight) : Math.Min(itemHeights[0], maxViewportHeight);
    }

    /// <summary>How much taller the card gets while the detail layer is open.</summary>
    public static double ExpandedDelta(double viewportHeight) => viewportHeight + PanelChrome;
}
