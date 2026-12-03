namespace BingLan.Core.Services;

/// <summary>What the music card should do with one wheel event (see <see cref="WheelScrollMath.PlanAction"/>).</summary>
public enum WheelEventAction
{
    /// <summary>Leave the event alone: already handled, zero delta, owned by the search box or another scroller, or natively scrollable where it landed.</summary>
    Ignore,

    /// <summary>Deliver the delta exactly once to the current view's ScrollViewer (the F2 path).</summary>
    Forward,

    /// <summary>Buffer the delta until the switched-to view's content lands (the F3 path).</summary>
    Buffer
}

/// <summary>
/// Pure wheel-delta math for the card-level PreviewMouseWheel fallback
/// (scrollbar/wheel fix F2/F3): a wheel event that lands on a card area
/// with no ScrollViewer ancestor is forwarded to the card's currently
/// visible list. One standard notch (120 delta units) scrolls the
/// configured wheel line count (Windows default 3); high-resolution
/// wheels and trackpads emit sub-notch deltas, so the remainder is
/// accumulated across events instead of being dropped or rounded up.
///
/// The FORWARDING decision itself lives in <see cref="PlanForward"/>:
/// after supp-verify measured the forwarded scroll at exactly 3x the
/// list's own wheel response, the forward path no longer converts
/// delta to lines at all (that conversion multiplied by the system
/// wheel-line count on top of the target's own handling). A forward
/// is exactly ONE delivery of the ORIGINAL delta to the target
/// ScrollViewer, whose native wheel handling then produces exactly
/// the baseline amount — the same code path as wheeling over the
/// list itself. <see cref="LinesForDelta"/> remains for callers that
/// scroll programmatically line-by-line; the card fallback is not
/// one of them anymore.
/// </summary>
public static class WheelScrollMath
{
    /// <summary>
    /// The forwarding plan for one wheel event: whether to forward,
    /// the delta to deliver (always the original, unscaled), and how
    /// many deliveries to make (always exactly one — two mechanisms
    /// delivering the same event is precisely the F2 3x bug).
    /// </summary>
    public readonly record struct WheelForwardPlan(bool Forward, int Delta, int Deliveries);

    /// <summary>
    /// Decides one event. Blocked when the event was already handled,
    /// when its source already sits inside a ScrollViewer (that
    /// scroller owns the wheel; forwarding would double-scroll), or
    /// when the target cannot scroll yet (the caller buffers the
    /// delta instead — see the F3 view-switch handling).
    /// </summary>
    public static WheelForwardPlan PlanForward(
        int delta, bool eventHandled, bool sourceInsideScrollViewer, bool targetScrollable) =>
        !eventHandled && !sourceInsideScrollViewer && targetScrollable && delta != 0
            ? new WheelForwardPlan(true, delta, 1)
            : new WheelForwardPlan(false, 0, 0);

    /// <summary>
    /// Decides one wheel event for the card fallback (F3 rework after
    /// supp2; in-flight accounting added after supp3). The supp2 F3
    /// signature: the wheel arrived 13 ms after clicking a discover
    /// button, sourced INSIDE the incoming view's own ScrollViewer —
    /// which existed but was still empty (ScrollableHeight 0) while
    /// the fetch ran. The old guard treated every in-scroller source
    /// as "its scroller owns the wheel" and never buffered the event;
    /// the scroller owned nothing, so the wheel died. Now an
    /// in-scroller event whose scroller cannot scroll YET is buffered
    /// like any other unconsumed wheel during the switch/load window.
    /// The search box stays excluded in all cases (its own scroller
    /// owns its wheel, scrollable or not), and any OTHER scroller's
    /// events are left to that scroller.
    ///
    /// While a view load is IN FLIGHT (<paramref name="loadInFlight"/>:
    /// a discover/search load has started and its content has not
    /// landed yet), accounting takes priority over every other rule:
    /// any wheel reaching the card — whatever scroller would have
    /// consumed it, whatever it is sourced on, scrollable target or
    /// not — is BUFFERED into the current generation and replayed
    /// exactly once when the content lands. Nothing is forwarded live
    /// during the window, so the F2 instant-delivery path and the
    /// replay can never stack into a double scroll. The search box
    /// stays excluded even in flight (its wheel edits the query, it
    /// is not list navigation), as do handled and zero-delta events.
    /// </summary>
    public static WheelEventAction PlanAction(
        int delta,
        bool eventHandled,
        bool sourceInSearchBox,
        bool sourceInCurrentListScroller,
        bool sourceInOtherScroller,
        bool targetScrollable,
        bool loadInFlight)
    {
        if (delta == 0 || eventHandled || sourceInSearchBox)
        {
            return WheelEventAction.Ignore;
        }
        if (loadInFlight)
        {
            return WheelEventAction.Buffer;
        }
        if (sourceInOtherScroller)
        {
            return WheelEventAction.Ignore;
        }
        if (sourceInCurrentListScroller)
        {
            // The current view's own scroller: native handling owns
            // the wheel when it can scroll; when it cannot scroll yet
            // (view just switched, content still loading) nothing owns
            // the wheel, so buffer it for the landing flush.
            return targetScrollable ? WheelEventAction.Ignore : WheelEventAction.Buffer;
        }
        return targetScrollable ? WheelEventAction.Forward : WheelEventAction.Buffer;
    }

    /// <summary>
    /// Whether a buffered delta may be delivered now. The buffer's
    /// lifetime is scoped to the VIEW GENERATION, not the clock: the
    /// old 2 s expiry died long before a slow fetch (the 565 KB
    /// toplist page) landed, so a correctly buffered wheel was
    /// discarded before its content existed. A buffer lives until it
    /// is flushed on landing or discarded by the next view switch —
    /// there is deliberately no time input here.
    ///
    /// Two further gates (supp3 rework): the load must no longer be
    /// in flight — a flush attempt during the flight is a no-op that
    /// must NOT consume any retry budget, because the round-3 flush
    /// spun Render-priority retries from the moment of buffering and
    /// exhausted its budget long before the content landed — and the
    /// user's pointer must be over the target list area at replay
    /// time: the accounted wheel was aimed at that list, and
    /// replaying it after the pointer has moved elsewhere would
    /// scroll a list the user is no longer looking at (see
    /// <see cref="ShouldDropBuffer"/> for that case).
    /// </summary>
    public static bool ShouldFlushBuffer(
        int bufferedDelta, int bufferedGeneration, int currentGeneration,
        bool targetScrollable, bool loadInFlight, bool pointerOverTargetList) =>
        bufferedDelta != 0 && bufferedGeneration == currentGeneration
        && targetScrollable && !loadInFlight && pointerOverTargetList;

    /// <summary>
    /// Whether a buffered delta should be DROPPED at landing instead
    /// of replayed: every landing condition holds (same generation,
    /// content landed and scrollable, flight over) except the
    /// pointer is no longer over the target list area. Dropping —
    /// rather than holding — keeps a stale accounted wheel from
    /// firing later when the pointer happens to cross the list.
    /// </summary>
    public static bool ShouldDropBuffer(
        int bufferedDelta, int bufferedGeneration, int currentGeneration,
        bool targetScrollable, bool loadInFlight, bool pointerOverTargetList) =>
        bufferedDelta != 0 && bufferedGeneration == currentGeneration
        && targetScrollable && !loadInFlight && !pointerOverTargetList;

    /// <summary>
    /// Whether a buffered delta belongs to a view that has been
    /// switched away from (and must be dropped rather than delivered
    /// into whatever view replaced it).
    /// </summary>
    public static bool ShouldDiscardBuffer(int bufferedGeneration, int currentGeneration) =>
        bufferedGeneration != currentGeneration;

    /// <summary>One physical wheel notch, in MouseWheelEventArgs.Delta units.</summary>
    public const int DeltaPerNotch = 120;

    /// <summary>
    /// Whole lines to scroll for one event, given the leftover delta
    /// accumulated from earlier sub-notch events. Returns signed lines
    /// (positive = wheel up = scroll up) and the new leftover, which is
    /// always strictly inside one notch so motion is never invented.
    /// </summary>
    public static int LinesForDelta(
        int delta, int accumulatedDelta, int linesPerNotch, out int newAccumulatedDelta)
    {
        if (linesPerNotch <= 0)
        {
            linesPerNotch = 1;
        }
        var total = accumulatedDelta + delta;
        // Integer division truncates toward zero, so a sub-notch total
        // yields 0 lines and keeps its full remainder for the next event.
        var notches = total / DeltaPerNotch;
        newAccumulatedDelta = total - notches * DeltaPerNotch;
        return notches * linesPerNotch;
    }
}
