using BingLan.Core.Models;

namespace BingLan.Core.Dock;

/// <summary>
/// Rules for the read-only folder stack: clicking a pinned folder on the dock lists its
/// contents in a popup instead of opening Explorer. Two levels are browsable (the pinned
/// folder and one level of subfolders); deeper folders open in Explorer. The popup lists
/// at most <see cref="MaxRows"/> entries so one large folder cannot flood the shared
/// launcher icon cache; the rest is reached through "open in Explorer".
/// </summary>
public static class DockFolderStackRules
{
    /// <summary>Browsable levels, counting the pinned folder itself.</summary>
    public const int MaxLevels = 2;

    /// <summary>Most entries listed in one popup.</summary>
    public const int MaxRows = 80;

    /// <summary>
    /// Whether a click on this pin should try the folder stack. Only path pins with a
    /// full file-system path qualify; system places such as This PC and the Recycle Bin
    /// keep opening directly. Whether the path is a folder is decided later, off the UI thread.
    /// </summary>
    public static bool MayOpenAsStack(DockPinnedApp pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        return DockPinRules.IsPathPin(pin)
            && !DockPinRules.IsSystemPlace(pin.TargetPath)
            && Path.IsPathFullyQualified(pin.TargetPath!);
    }

    /// <summary>Whether a subfolder shown at <paramref name="level"/> (0 = pinned folder) opens as another level.</summary>
    public static bool CanBrowseInto(int level) => level >= 0 && level + 1 < MaxLevels;

    /// <summary>How many of <paramref name="total"/> entries to list.</summary>
    public static int VisibleCount(int total) => Math.Clamp(total, 0, MaxRows);

    /// <summary>Whether entries were left out, by the listing cap or by <see cref="MaxRows"/>.</summary>
    public static bool HasMore(int total, bool listingTruncated) => listingTruncated || total > MaxRows;
}
