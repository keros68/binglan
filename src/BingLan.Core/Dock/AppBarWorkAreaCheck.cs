namespace BingLan.Core.Dock;

/// <summary>
/// Explorer can keep an older rectangle for an AppBar — seen after moving from a laptop
/// screen to an external monitor with a different scale — while the bar's own strip is
/// unchanged, so a bar that skips unchanged strips would never correct it. The bar
/// compares the monitor's work-area edge with the inner edge of its strip and submits
/// again on a mismatch. Each distinct work-area edge is answered once: another bar
/// stacked beside this one keeps the gap and is not answered again.
/// </summary>
public sealed class AppBarWorkAreaCheck
{
    private int? _answeredEdge;

    public bool NeedsResubmit(int workAreaEdge, int stripInnerEdge)
    {
        if (workAreaEdge == stripInnerEdge)
        {
            _answeredEdge = null;
            return false;
        }

        if (_answeredEdge == workAreaEdge)
        {
            return false;
        }

        _answeredEdge = workAreaEdge;
        return true;
    }

    public void Reset() => _answeredEdge = null;

    // A taller secondary can retain the primary dock's inner edge scaled to its
    // own DPI. Match that signature, not an arbitrary fraction of the screen.
    public static int? RecoveredHeight(
        PixelRect work, PixelRect window, bool maximized, int primaryDockOffset,
        uint primaryDpi, uint secondaryDpi, int frame)
    {
        if (!maximized || !work.HasArea || !window.HasArea || primaryDockOffset <= 0
            || primaryDpi == 0 || secondaryDpi <= primaryDpi || frame is < 0 or > 64
            || work.Height <= primaryDockOffset)
            return null;

        // GetWindowRect includes the invisible resize border of a maximized window.
        var border = work.Top - window.Top;
        if (border < 0 || border > frame || Math.Abs(work.Left - window.Left - border) > 1
            || Math.Abs(window.Right - work.Right - border) > 1)
            return null;

        var staleHeight = Math.Round(primaryDockOffset * (double)primaryDpi / secondaryDpi);
        var visibleHeight = window.Height - 2 * border;
        if (Math.Abs(visibleHeight - staleHeight) > frame + 2
            || work.Height - visibleHeight < work.Height / 5)
            return null;

        return work.Height + 2 * border;
    }
}
