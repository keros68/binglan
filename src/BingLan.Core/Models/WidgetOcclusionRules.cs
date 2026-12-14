using BingLan.Core.Dock;

namespace BingLan.Core.Models;

/// <summary>
/// Pure rules for hiding a card that an expanded file box, or a to-do card the user has just
/// unfolded, visually covers. A weather card or a note never hides a neighbour.
/// </summary>
public static class WidgetOcclusionRules
{
    /// <summary>
    /// How much of the covered card must be behind the box before it is hidden. A box that
    /// only clips a corner leaves the card readable, so it stays.
    /// </summary>
    public const double MinimumCoveredRatio = 0.5d;

    public static bool IsCoveredByExpandedBox(
        PixelRect occluder,
        PixelRect target,
        double targetDpiScaleX,
        double targetDpiScaleY)
    {
        if (!occluder.HasArea || !target.HasArea)
        {
            return false;
        }

        var overlapWidth = Math.Min(occluder.Right, target.Right) - Math.Max(occluder.Left, target.Left);
        var overlapHeight = Math.Min(occluder.Bottom, target.Bottom) - Math.Max(occluder.Top, target.Top);
        if (overlapWidth <= 0 || overlapHeight <= 0)
        {
            return false;
        }

        var scaleX = double.IsFinite(targetDpiScaleX) && targetDpiScaleX > 0d ? targetDpiScaleX : 1d;
        var scaleY = double.IsFinite(targetDpiScaleY) && targetDpiScaleY > 0d ? targetDpiScaleY : 1d;
        var minWidth = Math.Min(target.Width, Math.Max(1, (int)Math.Round(FileBoxOverlapRules.MinOverlapWidthDip * scaleX)));
        var minHeight = Math.Min(target.Height, Math.Max(1, (int)Math.Round(FileBoxOverlapRules.MinOverlapHeightDip * scaleY)));
        if (overlapWidth < minWidth || overlapHeight < minHeight)
        {
            return false;
        }

        var covered = (double)overlapWidth * overlapHeight;
        var area = (double)target.Width * target.Height;
        return area > 0d && covered / area >= MinimumCoveredRatio;
    }
}
