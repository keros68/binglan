namespace BingLan.Core.Dock;

/// <summary>Use the existing divider spacing. Reject partially visible or overlapping segments.</summary>
public static class DockSegmentRules
{
    public const double GapDip = 8;

    public static bool Fits(double extent, double firstCenter, double? secondCenter)
    {
        const double minimum = DockLayoutMetrics.MinIconDip + GapDip;
        return double.IsFinite(extent) && double.IsFinite(firstCenter)
            && firstCenter >= minimum && extent - firstCenter >= minimum
            && (secondCenter is not { } second ||
                (double.IsFinite(second) && second - firstCenter >= minimum && extent - second >= minimum));
    }

    /// <summary>Only collapse optional single-cell widgets after fitting the requested app icon size.</summary>
    public static int VisibleWidgets(int requested, int otherCells, double iconSizeFloor, double dividersDip,
        double availableDip)
    {
        if (requested <= 0) return 0;
        var free = availableDip - 2 * DockLayoutMetrics.AxisPaddingDip - dividersDip;
        var cells = (int)Math.Floor(free / DockLayoutMetrics.ItemCell(iconSizeFloor));
        return Math.Clamp(cells - otherCells, 0, requested);
    }
}
