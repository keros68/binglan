using BingLan.Core.Dock;

namespace BingLan.Core.TopBar;

public readonly record struct TrayOverflowPlacement(
    int OuterX,
    int OuterY,
    PixelRect ExpectedVisible,
    bool PlacedAbove);

/// <summary>
/// Pure geometry and eligibility rules for relocating the Windows 11 native tray overflow
/// popup (<c>TopLevelWindowForOverflowXamlIsland</c>) next to a top-bar anchor button.
/// </summary>
public static class TrayOverflowPlacementRules
{
    public const int MinimumSupportedBuild = 22000;
    public const int MinimumValidOverflowExtentPixels = 40;
    public const int MaximumDwmFramePaddingPixels = 64;
    public const int DefaultPlacementTolerancePixels = 24;

    public static bool IsSupportedWindowsBuild(int buildNumber) =>
        buildNumber >= MinimumSupportedBuild;

    public static bool IsValidOverflowBounds(PixelRect outerWindow) =>
        outerWindow.Width >= MinimumValidOverflowExtentPixels
        && outerWindow.Height >= MinimumValidOverflowExtentPixels;

    /// <summary>
    /// Returns true when Explorer resized the relocated overflow window (for example after a
    /// cross-monitor <c>WM_DPICHANGED</c>), indicating one bounded re-clamp is needed.
    /// </summary>
    public static bool ShouldReclampAfterResize(PixelRect previousOuter, PixelRect currentOuter) =>
        IsValidOverflowBounds(currentOuter)
        && (previousOuter.Width != currentOuter.Width || previousOuter.Height != currentOuter.Height);

    public static bool IsNearTarget(
        PixelRect actualVisible,
        PixelRect expectedVisible,
        PixelRect workArea,
        int tolerancePx = DefaultPlacementTolerancePixels)
    {
        if (!actualVisible.HasArea)
        {
            return false;
        }
        var tol = Math.Max(0, tolerancePx);
        var edgesNear = Math.Abs(actualVisible.Left - expectedVisible.Left) <= tol
            && Math.Abs(actualVisible.Top - expectedVisible.Top) <= tol
            && Math.Abs(actualVisible.Right - expectedVisible.Right) <= tol
            && Math.Abs(actualVisible.Bottom - expectedVisible.Bottom) <= tol;
        if (!edgesNear)
        {
            return false;
        }
        if (workArea.HasArea)
        {
            if (actualVisible.Width <= workArea.Width
                && (actualVisible.Left < workArea.Left || actualVisible.Right > workArea.Right))
            {
                return false;
            }
            if (actualVisible.Height <= workArea.Height
                && (actualVisible.Top < workArea.Top || actualVisible.Bottom > workArea.Bottom))
            {
                return false;
            }
        }
        return true;
    }

    public static bool ShouldReclampAfterUpdate(
        PixelRect previousOuter,
        PixelRect currentOuter,
        PixelRect expectedVisible,
        PixelRect actualVisible,
        PixelRect workArea,
        int tolerancePx = DefaultPlacementTolerancePixels) =>
        IsValidOverflowBounds(currentOuter)
        && (ShouldReclampAfterResize(previousOuter, currentOuter)
            || !IsNearTarget(actualVisible, expectedVisible, workArea, tolerancePx));

    /// <summary>
    /// Computes outer window coordinates <c>(OuterX, OuterY)</c> for
    /// <c>SetWindowPos(SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS)</c>
    /// so the DWM extended visible frame sits adjacent to <paramref name="anchor"/> within
    /// <paramref name="workArea"/>.
    /// </summary>
    public static TrayOverflowPlacement Compute(
        PixelRect anchor,
        PixelRect outerWindow,
        PixelRect? extendedFrame,
        PixelRect workArea,
        int gapPx,
        int marginPx,
        bool preferAbove = false,
        bool alignRight = true)
    {
        var gap = Math.Max(0, gapPx);
        var margin = Math.Max(0, marginPx);
        var visible = extendedFrame is { } ef && IsReasonableExtendedFrame(outerWindow, ef)
            ? ef
            : outerWindow;
        var padLeft = visible.Left - outerWindow.Left;
        var padTop = visible.Top - outerWindow.Top;
        var visW = visible.Width;
        var visH = visible.Height;

        var marginX = Math.Min(margin, Math.Max(0, (workArea.Width - visW) / 2));
        var marginY = Math.Min(margin, Math.Max(0, (workArea.Height - visH) / 2));

        var minX = workArea.Left + marginX;
        var maxX = Math.Max(minX, workArea.Right - marginX - visW);
        var desiredVisX = alignRight ? anchor.Right - visW : anchor.Left;
        var visX = Math.Clamp(desiredVisX, minX, maxX);

        var minY = workArea.Top + marginY;
        var maxY = Math.Max(minY, workArea.Bottom - marginY - visH);
        var belowY = anchor.Bottom + gap;
        var aboveY = anchor.Top - gap - visH;
        var fitsBelow = belowY >= workArea.Top && belowY + visH <= workArea.Bottom - marginY;
        var fitsAbove = aboveY >= minY && aboveY + visH <= workArea.Bottom;

        bool placedAbove;
        int visY;
        if (preferAbove)
        {
            if (fitsAbove)
            {
                visY = aboveY;
                placedAbove = true;
            }
            else if (fitsBelow)
            {
                visY = belowY;
                placedAbove = false;
            }
            else
            {
                visY = Math.Clamp(aboveY, minY, maxY);
                placedAbove = true;
            }
        }
        else
        {
            if (fitsBelow)
            {
                visY = belowY;
                placedAbove = false;
            }
            else if (fitsAbove)
            {
                visY = aboveY;
                placedAbove = true;
            }
            else
            {
                visY = Math.Clamp(belowY, minY, maxY);
                placedAbove = false;
            }
        }

        var outerX = visX - padLeft;
        var outerY = visY - padTop;
        return new TrayOverflowPlacement(
            outerX,
            outerY,
            new PixelRect(visX, visY, visX + visW, visY + visH),
            placedAbove);
    }

    public static bool IsReasonableExtendedFrame(PixelRect outerWindow, PixelRect extendedFrame) =>
        extendedFrame.HasArea
        && extendedFrame.Left >= outerWindow.Left - MaximumDwmFramePaddingPixels
        && extendedFrame.Top >= outerWindow.Top - MaximumDwmFramePaddingPixels
        && extendedFrame.Right <= outerWindow.Right + MaximumDwmFramePaddingPixels
        && extendedFrame.Bottom <= outerWindow.Bottom + MaximumDwmFramePaddingPixels
        && Math.Abs(extendedFrame.Width - outerWindow.Width) <= MaximumDwmFramePaddingPixels * 2
        && Math.Abs(extendedFrame.Height - outerWindow.Height) <= MaximumDwmFramePaddingPixels * 2;
}
