namespace BingLan.Core.Services;

/// <summary>
/// Sizes the roll-call detail layer so its viewport always ends on a whole
/// line. The owner reads the whole list at a glance, so the expanded card
/// grows to the full content height — the caller passes a cap derived
/// from the screen (the space between the card's top and the bottom of
/// the work area), and scrolling is only the fallback when the content
/// genuinely exceeds the screen. Even then the viewport snaps to the
/// largest whole-line prefix that fits the cap instead of landing
/// mid-line — a fixed pixel cap alone left the last visible row cut in
/// half (the line count varies with the machine).
/// </summary>
public static class RollCallDetailLayout
{
    /// <summary>Detail panel chrome around the scroll viewport: 6px top +
    /// 6px bottom padding plus the 10px bottom margin.</summary>
    public const double PanelChrome = 22d;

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
