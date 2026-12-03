namespace BingLan.Core.Dock;

public enum DockPreviewPresentation
{
    ThumbnailCards,
    CompactList
}

public enum DockPreviewThumbnailEligibility
{
    LiveThumbnail,
    MinimizedFallback,
    CloakedFallback,
    UnavailableFallback
}

public readonly record struct DockPreviewLayout(
    DockPreviewPresentation Presentation,
    double PanelWidthDip,
    double CardWidthDip,
    double ThumbnailHeightDip,
    double MaxListHeightDip);

/// <summary>
/// Pure geometry, layout, fallback, and timing rules for the Dock hover window preview.
/// Keeps sizing, monitor clamping, magnification clearance, and bridge hit-testing
/// deterministic and unit-testable without WPF or Win32 handles.
/// </summary>
public static class DockPreviewRules
{
    public const int InitialHoverDelayMs = 380;
    public const int SwitchAnchorDelayMs = 60;
    public const int LeaveGraceDelayMs = 240;
    public const int FastRefreshTicksAfterClose = 15;

    public const double DockGapDip = 8d;
    public const double ScreenMarginDip = 8d;
    public const double OuterPaddingDip = 8d;
    public const double CardSpacingDip = 8d;
    public const double CloseButtonSizeDip = 22d;

    public const double SingleCardWidthDip = 276d;
    public const double PreferredMultiCardWidthDip = 228d;
    public const double MinimumMultiCardWidthDip = 176d;
    public const double ThumbnailHeightDip = 136d;
    public const double MinimumThumbnailHeightDip = 92d;
    public const double MaximumThumbnailHeightDip = 160d;

    public const double CompactListWidthDip = 300d;
    public const double CompactListMinWidthDip = 184d;
    public const double CompactListMaxHeightDip = 360d;
    public const int MaximumThumbnailCardCount = 6;

    /// <summary>
    /// Initial hover waits to filter accidental sweeps across the Dock; once the preview
    /// is already open, gliding onto an adjacent running app switches almost immediately.
    /// </summary>
    public static int ResolveHoverDelayMs(bool previewAlreadyOpen) =>
        previewAlreadyOpen ? SwitchAnchorDelayMs : InitialHoverDelayMs;

    /// <summary>
    /// Closing a window from the preview keeps the flyout open whenever at least one sibling
    /// window remains, allowing the user to close multiple windows in one hover session.
    /// </summary>
    public static bool ShouldKeepPreviewOpenAfterClose(int remainingLiveWindowCount) =>
        remainingLiveWindowCount > 0;

    /// <summary>
    /// Determines whether a window should attempt a live DWM thumbnail. On Windows 10/11,
    /// DWM retains the last composed surface for minimized and virtual-desktop-cloaked
    /// windows, so we always attempt a live thumbnail when DWM composition is enabled and
    /// fall back to the state-specific placeholder only if registration or source size fails.
    /// </summary>
    public static DockPreviewThumbnailEligibility ResolveThumbnailEligibility(
        bool isMinimized,
        bool isCloaked,
        bool dwmCompositionEnabled)
    {
        if (dwmCompositionEnabled)
        {
            return DockPreviewThumbnailEligibility.LiveThumbnail;
        }
        return ResolveFallbackReason(isMinimized, isCloaked);
    }

    public static DockPreviewThumbnailEligibility ResolveFallbackReason(
        bool isMinimized,
        bool isCloaked)
    {
        if (isMinimized)
        {
            return DockPreviewThumbnailEligibility.MinimizedFallback;
        }
        if (isCloaked)
        {
            return DockPreviewThumbnailEligibility.CloakedFallback;
        }
        return DockPreviewThumbnailEligibility.UnavailableFallback;
    }

    /// <summary>
    /// Rejects empty thumbnail source sizes and tiny iconic titlebar stubs (for example
    /// 160x28 DIP when DWM has no saved surface for a minimized Win32 window, scaled by DPI).
    /// </summary>
    public static bool IsUsableThumbnailSourceSize(
        int sourceWidthPx,
        int sourceHeightPx,
        bool isMinimized,
        double dpiScale = 1d)
    {
        if (sourceWidthPx <= 0 || sourceHeightPx <= 0)
        {
            return false;
        }
        if (isMinimized)
        {
            var scale = NormalizeScale(dpiScale);
            var maxStubWidthPx = (int)Math.Ceiling(160d * scale);
            var maxStubHeightPx = (int)Math.Ceiling(48d * scale);
            if (sourceWidthPx <= maxStubWidthPx && sourceHeightPx <= maxStubHeightPx)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Computes the available horizontal room (in DIPs) for the preview on the active monitor,
    /// staying inside the monitor's working area and clearing both the Dock strip and any
    /// active hover-magnification overflow.
    /// </summary>
    public static double ComputeAvailableWidthDip(
        DockEdge edge,
        PixelRect dockStripPx,
        int magnificationOverflowPx,
        PixelRect workAreaPx,
        double dpiScale)
    {
        var scale = NormalizeScale(dpiScale);
        var area = workAreaPx.HasArea ? workAreaPx : dockStripPx;
        if (!area.HasArea)
        {
            return SingleCardWidthDip;
        }

        var overflow = Math.Max(0, magnificationOverflowPx);
        var marginPx = (int)Math.Round(ScreenMarginDip * scale);
        var gapPx = (int)Math.Round(DockGapDip * scale);
        var availablePx = DockEdgeRules.Normalize(edge) switch
        {
            DockEdge.Left => area.Right - (dockStripPx.Right + overflow + gapPx) - marginPx,
            DockEdge.Right => (dockStripPx.Left - overflow - gapPx) - area.Left - marginPx,
            _ => area.Width - (marginPx * 2)
        };
        return Math.Max(CompactListMinWidthDip, availablePx / scale);
    }

    /// <summary>
    /// Computes the available vertical room (in DIPs) for the preview on the active monitor.
    /// Left/Right docks use the full vertical working area rather than horizontal width.
    /// </summary>
    public static double ComputeAvailableHeightDip(
        DockEdge edge,
        PixelRect dockStripPx,
        int magnificationOverflowPx,
        PixelRect workAreaPx,
        double dpiScale)
    {
        var scale = NormalizeScale(dpiScale);
        var area = workAreaPx.HasArea ? workAreaPx : dockStripPx;
        if (!area.HasArea)
        {
            return CompactListMaxHeightDip;
        }

        var overflow = Math.Max(0, magnificationOverflowPx);
        var marginPx = (int)Math.Round(ScreenMarginDip * scale);
        var gapPx = (int)Math.Round(DockGapDip * scale);
        var availablePx = DockEdgeRules.Normalize(edge) switch
        {
            DockEdge.Bottom => (dockStripPx.Top - overflow - gapPx) - area.Top - marginPx,
            DockEdge.Top => area.Bottom - (dockStripPx.Bottom + overflow + gapPx) - marginPx,
            _ => area.Height - (marginPx * 2)
        };
        return Math.Max(120d, availablePx / scale);
    }

    /// <summary>
    /// Chooses between horizontal live thumbnail cards and a compact vertical window list
    /// when too many windows are open to fit cleanly in one row on the current monitor.
    /// </summary>
    public static DockPreviewLayout ComputeLayout(
        int windowCount,
        double availableWidthDip,
        double availableHeightDip)
    {
        var clampedHeight = Math.Clamp(availableHeightDip, 120d, CompactListMaxHeightDip);
        if (windowCount <= 0)
        {
            return new DockPreviewLayout(
                DockPreviewPresentation.ThumbnailCards,
                PanelWidthDip: 0d,
                CardWidthDip: 0d,
                ThumbnailHeightDip: ThumbnailHeightDip,
                MaxListHeightDip: clampedHeight);
        }

        var safeWidth = Math.Max(CompactListMinWidthDip, availableWidthDip);
        var thumbHeight = Math.Clamp(
            availableHeightDip - 56d,
            MinimumThumbnailHeightDip,
            ThumbnailHeightDip);

        if (windowCount == 1)
        {
            var cardWidth = Math.Clamp(
                safeWidth - (OuterPaddingDip * 2d),
                MinimumMultiCardWidthDip,
                SingleCardWidthDip);
            return new DockPreviewLayout(
                DockPreviewPresentation.ThumbnailCards,
                PanelWidthDip: cardWidth + (OuterPaddingDip * 2d),
                CardWidthDip: cardWidth,
                ThumbnailHeightDip: thumbHeight,
                MaxListHeightDip: clampedHeight);
        }

        var totalSpacing = (OuterPaddingDip * 2d) + ((windowCount - 1) * CardSpacingDip);
        var minRowWidth = totalSpacing + (windowCount * MinimumMultiCardWidthDip);
        if (windowCount <= MaximumThumbnailCardCount && minRowWidth <= safeWidth)
        {
            var cardWidth = Math.Clamp(
                (safeWidth - totalSpacing) / windowCount,
                MinimumMultiCardWidthDip,
                PreferredMultiCardWidthDip);
            var panelWidth = totalSpacing + (windowCount * cardWidth);
            return new DockPreviewLayout(
                DockPreviewPresentation.ThumbnailCards,
                PanelWidthDip: panelWidth,
                CardWidthDip: cardWidth,
                ThumbnailHeightDip: thumbHeight,
                MaxListHeightDip: clampedHeight);
        }

        var listWidth = Math.Clamp(safeWidth, CompactListMinWidthDip, CompactListWidthDip);
        return new DockPreviewLayout(
            DockPreviewPresentation.CompactList,
            PanelWidthDip: listWidth,
            CardWidthDip: listWidth - (OuterPaddingDip * 2d),
            ThumbnailHeightDip: 0d,
            MaxListHeightDip: clampedHeight);
    }

    /// <summary>
    /// Computes the aspect-ratio-preserving destination rectangle inside a thumbnail slot
    /// in window-client physical pixels.
    /// </summary>
    public static PixelRect FitThumbnailRect(PixelRect slotPx, int sourceWidthPx, int sourceHeightPx)
    {
        if (!slotPx.HasArea)
        {
            return default;
        }
        if (sourceWidthPx <= 0 || sourceHeightPx <= 0)
        {
            return slotPx;
        }

        var scale = Math.Min((double)slotPx.Width / sourceWidthPx, (double)slotPx.Height / sourceHeightPx);
        var fittedWidth = Math.Clamp((int)Math.Round(sourceWidthPx * scale), 1, slotPx.Width);
        var fittedHeight = Math.Clamp((int)Math.Round(sourceHeightPx * scale), 1, slotPx.Height);
        var left = slotPx.Left + ((slotPx.Width - fittedWidth) / 2);
        var top = slotPx.Top + ((slotPx.Height - fittedHeight) / 2);
        return new PixelRect(left, top, left + fittedWidth, top + fittedHeight);
    }

    /// <summary>
    /// Computes the preview window's final physical-pixel screen rectangle on the Dock's
    /// single monitor, clearing the Dock strip and any active hover-magnification overflow.
    /// </summary>
    public static PixelRect ComputePlacementPx(
        DockEdge edge,
        PixelRect dockStripPx,
        int magnificationOverflowPx,
        int anchorCenterX,
        int anchorCenterY,
        int previewWidthPx,
        int previewHeightPx,
        PixelRect workAreaPx,
        double dpiScale)
    {
        var scale = NormalizeScale(dpiScale);
        var width = Math.Max(1, previewWidthPx);
        var height = Math.Max(1, previewHeightPx);
        var overflow = Math.Max(0, magnificationOverflowPx);
        var gapPx = (int)Math.Round(DockGapDip * scale);
        var marginPx = (int)Math.Round(ScreenMarginDip * scale);
        var area = workAreaPx.HasArea ? workAreaPx : dockStripPx;

        var left = anchorCenterX - (width / 2);
        var top = anchorCenterY - (height / 2);
        switch (DockEdgeRules.Normalize(edge))
        {
            case DockEdge.Bottom:
                top = dockStripPx.Top - overflow - gapPx - height;
                break;
            case DockEdge.Top:
                top = dockStripPx.Bottom + overflow + gapPx;
                break;
            case DockEdge.Left:
                left = dockStripPx.Right + overflow + gapPx;
                break;
            case DockEdge.Right:
                left = dockStripPx.Left - overflow - gapPx - width;
                break;
        }

        if (area.HasArea)
        {
            var minLeft = area.Left + marginPx;
            var maxLeft = Math.Max(minLeft, area.Right - width - marginPx);
            var minTop = area.Top + marginPx;
            var maxTop = Math.Max(minTop, area.Bottom - height - marginPx);
            left = Math.Clamp(left, minLeft, maxLeft);
            top = Math.Clamp(top, minTop, maxTop);
        }

        return new PixelRect(left, top, left + width, top + height);
    }

    /// <summary>
    /// Computes the dynamic corridor between the Dock strip and the preview window so moving
    /// the pointer across any hover-magnification headroom never prematurely dismisses the preview.
    /// </summary>
    public static PixelRect ComputeSafeBridgeRect(
        DockEdge edge,
        PixelRect dockStripPx,
        PixelRect previewPx)
    {
        if (!dockStripPx.HasArea || !previewPx.HasArea)
        {
            return default;
        }

        return DockEdgeRules.Normalize(edge) switch
        {
            DockEdge.Bottom => previewPx.Bottom <= dockStripPx.Top
                ? new PixelRect(
                    Math.Min(dockStripPx.Left, previewPx.Left),
                    previewPx.Bottom,
                    Math.Max(dockStripPx.Right, previewPx.Right),
                    dockStripPx.Top)
                : default,
            DockEdge.Top => dockStripPx.Bottom <= previewPx.Top
                ? new PixelRect(
                    Math.Min(dockStripPx.Left, previewPx.Left),
                    dockStripPx.Bottom,
                    Math.Max(dockStripPx.Right, previewPx.Right),
                    previewPx.Top)
                : default,
            DockEdge.Left => dockStripPx.Right <= previewPx.Left
                ? new PixelRect(
                    dockStripPx.Right,
                    Math.Min(dockStripPx.Top, previewPx.Top),
                    previewPx.Left,
                    Math.Max(dockStripPx.Bottom, previewPx.Bottom))
                : default,
            DockEdge.Right => previewPx.Right <= dockStripPx.Left
                ? new PixelRect(
                    previewPx.Right,
                    Math.Min(dockStripPx.Top, previewPx.Top),
                    dockStripPx.Left,
                    Math.Max(dockStripPx.Bottom, previewPx.Bottom))
                : default,
            _ => default
        };
    }

    public static bool IsPointerInsidePreviewZone(
        int cursorX,
        int cursorY,
        DockEdge edge,
        PixelRect dockStripPx,
        PixelRect previewPx)
    {
        if (ContainsPoint(dockStripPx, cursorX, cursorY) || ContainsPoint(previewPx, cursorX, cursorY))
        {
            return true;
        }

        var bridge = ComputeSafeBridgeRect(edge, dockStripPx, previewPx);
        return ContainsPoint(bridge, cursorX, cursorY);
    }

    public static bool ContainsPoint(PixelRect rect, int x, int y) =>
        rect.HasArea && x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;

    private static double NormalizeScale(double dpiScale) =>
        double.IsFinite(dpiScale) && dpiScale > 0.1d ? dpiScale : 1d;
}
