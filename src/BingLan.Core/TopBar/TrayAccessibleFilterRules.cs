namespace BingLan.Core.TopBar;

public readonly record struct TrayIconBounds(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public bool HasArea => Width > 0 && Height > 0
        && double.IsFinite(Left) && double.IsFinite(Top)
        && double.IsFinite(Width) && double.IsFinite(Height);
}

/// <summary>
/// Filters MSAA fallback candidates so overflow icons whose shell rectangle collapses onto
/// the taskbar's "show hidden icons" chevron are never mistaken for pinned taskbar buttons.
/// </summary>
public static class TrayAccessibleFilterRules
{
    private const double SameSlotTolerancePixels = 2d;

    private static readonly string[] KnownChevronNames =
    [
        "显示隐藏的图标",
        "Show hidden icons",
        "通知 V 形标记",
        "Notification Chevron"
    ];

    public static bool IsOverflowChevronName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var trimmed = name.Trim();
        foreach (var known in KnownChevronNames)
        {
            if (trimmed.Equals(known, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static bool MatchesSameSlot(TrayIconBounds a, TrayIconBounds b) =>
        a.HasArea && b.HasArea
        && Math.Abs(a.Left - b.Left) <= SameSlotTolerancePixels
        && Math.Abs(a.Top - b.Top) <= SameSlotTolerancePixels
        && Math.Abs(a.Right - b.Right) <= SameSlotTolerancePixels
        && Math.Abs(a.Bottom - b.Bottom) <= SameSlotTolerancePixels;

    /// <summary>Match a live shell icon to exactly one button on the classic notification toolbar.</summary>
    public static int FindClassicButton(TrayIconBounds icon, IReadOnlyList<TrayIconBounds> buttons)
    {
        if (!icon.HasArea) return -1;
        var match = -1;
        for (var i = 0; i < buttons.Count; i++)
        {
            var button = buttons[i];
            // The shell can report just the artwork inside a padded toolbar button.
            if (!button.HasArea
                || Math.Abs((icon.Left + icon.Right - button.Left - button.Right) / 2) > SameSlotTolerancePixels
                || Math.Abs((icon.Top + icon.Bottom - button.Top - button.Bottom) / 2) > SameSlotTolerancePixels
                || icon.Width > button.Width + 2 * SameSlotTolerancePixels
                || icon.Height > button.Height + 2 * SameSlotTolerancePixels) continue;
            if (match >= 0) return -1;
            match = i;
        }
        return match;
    }

    public static int FindPinnedFallback(TrayIconBounds icon, IReadOnlyList<TrayIconBounds> classic,
        IReadOnlyList<TrayIconBounds> pinned)
    {
        // A classic miss can also mean two overlapping buttons. Require uniqueness across both sources.
        var index = FindClassicButton(icon, [.. classic, .. pinned]);
        return index >= classic.Count ? index - classic.Count : -1;
    }

    /// <summary>
    /// Keeps only candidates that occupy an exclusive slot distinct from the overflow chevron.
    /// Every overflow icon reports the chevron's rectangle while the native overflow popup is
    /// closed, so both direct chevron-bounds matches and any multi-icon shared rectangle cluster
    /// are excluded.
    /// </summary>
    public static T[] FilterExclusiveTaskbarCandidates<T>(
        IReadOnlyList<T> candidates,
        Func<T, TrayIconBounds> readBounds,
        TrayIconBounds? chevronBounds = null)
    {
        if (candidates.Count == 0)
        {
            return [];
        }

        var rects = new TrayIconBounds[candidates.Count];
        for (var i = 0; i < candidates.Count; i++)
        {
            rects[i] = readBounds(candidates[i]);
        }

        var result = new List<T>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            var rect = rects[i];
            if (!rect.HasArea)
            {
                continue;
            }
            if (chevronBounds is { HasArea: true } chevron && MatchesSameSlot(rect, chevron))
            {
                continue;
            }

            var sharedSlot = false;
            for (var j = 0; j < candidates.Count; j++)
            {
                if (i != j && MatchesSameSlot(rect, rects[j]))
                {
                    sharedSlot = true;
                    break;
                }
            }
            if (!sharedSlot)
            {
                result.Add(candidates[i]);
            }
        }
        return result.ToArray();
    }
}
