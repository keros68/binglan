namespace BingLan.Core.Models;

/// <summary>
/// Rules for a card's timed auto-hide: how long the card may stay on the desktop
/// after it appears before it hides itself. Zero minutes disables the feature.
/// </summary>
public static class WidgetAutoHideRules
{
    /// <summary>The longest auto-hide delay a hand-edited file may request.</summary>
    public const int MaximumMinutes = 1440;

    public static int ClampMinutes(int minutes) => Math.Clamp(minutes, 0, MaximumMinutes);

    /// <summary>Whether the given delay should currently hide a card that appeared at <paramref name="shownAtTickMs"/>.</summary>
    public static bool IsDue(int minutes, long shownAtTickMs, long nowTickMs)
    {
        var clamped = ClampMinutes(minutes);
        return clamped > 0
            && nowTickMs - shownAtTickMs >= clamped * 60_000L;
    }
}
