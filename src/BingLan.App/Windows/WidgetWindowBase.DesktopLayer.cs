using BingLan.App.Interop;

namespace BingLan.App.Windows;

public partial class WidgetWindowBase
{
    // Explicit lifts (peek, edge boxes and reminders) own their order until they end.
    internal bool IsRestingOnDesktop => !_raisedAboveDesktop && IsVisible && WindowHandle != 0;

    internal static void RestoreRestingOrder(IReadOnlyList<WidgetWindowBase> windows) =>
        ReturnBelowOrdinaryWindows(windows.Where(window => window.IsRestingOnDesktop).ToArray());

    /// <summary>
    /// Puts the card behind all ordinary windows without activating it. Does nothing
    /// while the card is raised for "show desktop": the bottom of the ordinary band
    /// is behind the raised desktop surface there, so dropping would hide the card
    /// until the next toggle. <see cref="ReturnBelowOrdinaryWindows"/> ends the state.
    /// </summary>
    internal void SendToBack()
    {
        if (_raisedAboveDesktop)
        {
            return;
        }
        SendToBackCore();
    }

    /// <summary>
    /// Ends the raised state and puts the card back below every ordinary window, for
    /// when the shell stops showing the desktop. Also runs for hidden cards, so a
    /// card hidden while raised cannot keep the state and float when re-shown.
    /// </summary>
    internal void ReturnBelowOrdinaryWindows()
    {
        _raisedAboveDesktop = false;
        SendToBackCore();
    }

    internal static void ReturnBelowOrdinaryWindows(IReadOnlyList<WidgetWindowBase> windows)
    {
        if (windows.Count == 0)
        {
            return;
        }

        // Clear the desktop-layer flags before Win32 applies the shared Z-order change.
        foreach (var window in windows)
        {
            window._raisedAboveDesktop = false;
        }

        const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
        var batch = NativeMethods.BeginDeferWindowPos(windows.Count);
        foreach (var window in windows)
        {
            if (batch == 0)
            {
                break;
            }
            if (window.WindowHandle is var handle && handle != 0)
            {
                batch = NativeMethods.DeferWindowPos(batch, handle, DockNativeMethods.HwndBottom, 0, 0, 0, 0, flags);
            }
        }
        if (batch != 0 && NativeMethods.EndDeferWindowPos(batch))
        {
            return;
        }

        foreach (var window in windows)
        {
            window.SendToBackCore();
        }
    }

    private void SendToBackCore()
    {
        if (_source is { IsDisposed: false } source)
        {
            NativeMethods.SetWindowPos(
                source.Handle,
                DockNativeMethods.HwndBottom,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
        }
    }

    /// <summary>The card's window handle; 0 before the window exists or after it closed.</summary>
    internal nint WindowHandle => _source is { IsDisposed: false } source ? source.Handle : 0;

    /// <summary>
    /// Places the card above the wallpaper in the shell desktop's current Z-order band.
    /// </summary>
    internal void RaiseAboveDesktop(nint insertAfter, bool topmost = true, bool keepDesktopOrder = false)
    {
        if (insertAfter == DockNativeMethods.HwndBottom)
        {
            ReturnBelowOrdinaryWindows();
            return;
        }

        _raisedAboveDesktop = true;
        _keepRaisedDesktopOrder = false;
        if (_source is { IsDisposed: false } source)
        {
            if (NativeMethods.IsIconic(source.Handle) || !NativeMethods.IsWindowVisible(source.Handle))
            {
                NativeMethods.ShowWindow(source.Handle, NativeMethods.SwShowNoActivate);
            }

            NativeMethods.PutAboveDesktop(source.Handle, insertAfter, topmost);
        }
        _keepRaisedDesktopOrder = keepDesktopOrder;
    }
}
