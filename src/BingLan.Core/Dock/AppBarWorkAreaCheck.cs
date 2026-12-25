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
    public static PixelRect? RecoveredBounds(
        PixelRect work, PixelRect window, bool maximized, int primaryDockOffset,
        uint primaryDpi, uint secondaryDpi, int frame, int monitorLeft)
    {
        if (!maximized || !work.HasArea || !window.HasArea || primaryDockOffset <= 0
            || primaryDpi == 0 || secondaryDpi <= primaryDpi || frame is < 0 or > 64
            || work.Height <= primaryDockOffset)
            return null;

        // GetWindowRect includes the invisible resize border of a maximized window.
        var border = work.Top - window.Top;
        if (border < 0 || border > frame) return null;

        var staleHeight = Math.Round(primaryDockOffset * (double)primaryDpi / secondaryDpi);
        var visibleHeight = window.Height - 2 * border;
        if (Math.Abs(visibleHeight - staleHeight) > frame + 2
            || work.Height - visibleHeight < work.Height / 5)
            return null;

        var left = work.Left - border;
        var right = work.Right + border;
        bool AlignedAt(double dx) => Math.Abs((double)window.Left - left - dx) <= 1
            && Math.Abs((double)window.Right - right - dx) <= 1;
        if (AlignedAt(0))
            return window with { Bottom = work.Bottom + border };

        // On wake the monitor origin can also be scaled a second time, e.g.
        // x=3440 at 125% moves both edges 860 px to the right. Require the
        // same short height and an exact translation, never just an off-screen edge.
        var shift = Math.Round(monitorLeft * ((double)secondaryDpi / primaryDpi - 1));
        if (Math.Abs(shift) <= frame + 1 || Math.Abs(shift) >= work.Width
            || !work.Intersects(window) || !AlignedAt(shift))
            return null;

        return new PixelRect(left, window.Top, right, work.Bottom + border);
    }
}
