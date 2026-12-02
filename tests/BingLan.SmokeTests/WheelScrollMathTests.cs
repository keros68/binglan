using BingLan.Core.Services;

namespace BingLan.SmokeTests;

/// <summary>
/// Wheel-delta conversion behind the music card's PreviewMouseWheel
/// fallback (scrollbar fix F2/F3): standard notches map to the wheel
/// line count, sub-notch deltas accumulate instead of vanishing, and
/// direction reversals cancel the leftover instead of double-scrolling.
/// </summary>
internal static class WheelScrollMathTests
{
    internal static void Run()
    {
        // One full notch down/up scrolls exactly the configured line count.
        Assert(WheelScrollMath.LinesForDelta(-120, 0, 3, out var rem) == -3 && rem == 0,
            "one notch down = -3 lines, no remainder");
        Assert(WheelScrollMath.LinesForDelta(120, 0, 3, out rem) == 3 && rem == 0,
            "one notch up = +3 lines, no remainder");
        Assert(WheelScrollMath.LinesForDelta(-240, 0, 3, out rem) == -6 && rem == 0,
            "two notches = -6 lines");

        // Sub-notch deltas accumulate: 40 + 40 + 40 reaches one notch.
        var acc = 0;
        Assert(WheelScrollMath.LinesForDelta(-40, acc, 3, out acc) == 0 && acc == -40,
            "first sub-notch delta only accumulates");
        Assert(WheelScrollMath.LinesForDelta(-40, acc, 3, out acc) == 0 && acc == -80,
            "second sub-notch delta only accumulates");
        Assert(WheelScrollMath.LinesForDelta(-40, acc, 3, out acc) == -3 && acc == 0,
            "third sub-notch delta completes the notch");

        // A partial remainder after a notch is kept, not rounded away.
        Assert(WheelScrollMath.LinesForDelta(-150, 0, 3, out rem) == -3 && rem == -30,
            "150 delta = one notch plus -30 remainder");

        // Reversing direction cancels the leftover instead of scrolling twice.
        Assert(WheelScrollMath.LinesForDelta(40, -80, 3, out rem) == 0 && rem == -40,
            "opposite delta shrinks the accumulated remainder");
        Assert(WheelScrollMath.LinesForDelta(200, -80, 3, out rem) == 3 && rem == 0,
            "opposite delta past zero scrolls the other way");

        // Degenerate configuration falls back to one line per notch.
        Assert(WheelScrollMath.LinesForDelta(-120, 0, 0, out rem) == -1 && rem == 0,
            "linesPerNotch <= 0 coerces to 1");

        // Forwarding plan (F2 regression guard): a forwardable event is
        // delivered EXACTLY ONCE and with its delta UNSCALED — the old
        // path multiplied by the system wheel-line count (3) on top of
        // the target's own handling and landed at exactly 3x baseline.
        var plan = WheelScrollMath.PlanForward(-120, eventHandled: false, sourceInsideScrollViewer: false, targetScrollable: true);
        Assert(plan.Forward && plan.Deliveries == 1 && plan.Delta == -120,
            "one notch forwards once, delta unscaled");
        plan = WheelScrollMath.PlanForward(-360, eventHandled: false, sourceInsideScrollViewer: false, targetScrollable: true);
        Assert(plan.Forward && plan.Deliveries == 1 && plan.Delta == -360,
            "a 3-notch event still forwards once with the original delta (no per-notch fan-out)");
        plan = WheelScrollMath.PlanForward(120, eventHandled: false, sourceInsideScrollViewer: false, targetScrollable: true);
        Assert(plan.Forward && plan.Deliveries == 1 && plan.Delta == 120,
            "wheel up forwards once, delta unscaled");

        // Blocked cases never forward and never deliver.
        Assert(!WheelScrollMath.PlanForward(-120, eventHandled: true, sourceInsideScrollViewer: false, targetScrollable: true).Forward,
            "an already-handled event is not forwarded");
        Assert(!WheelScrollMath.PlanForward(-120, eventHandled: false, sourceInsideScrollViewer: true, targetScrollable: true).Forward,
            "an event sourced inside a ScrollViewer is not forwarded (its scroller owns it)");
        Assert(!WheelScrollMath.PlanForward(-120, eventHandled: false, sourceInsideScrollViewer: false, targetScrollable: false).Forward,
            "an unscrollable target is not forwarded (caller buffers for the F3 flush)");
        Assert(!WheelScrollMath.PlanForward(0, eventHandled: false, sourceInsideScrollViewer: false, targetScrollable: true).Forward,
            "a zero delta is not forwarded");
        var blocked = WheelScrollMath.PlanForward(-120, eventHandled: false, sourceInsideScrollViewer: true, targetScrollable: true);
        Assert(blocked.Deliveries == 0 && blocked.Delta == 0,
            "a blocked plan carries no delivery and no delta");

        // F3 buffer decisions (supp2 residual three): the wheel 13 ms
        // after clicking a discover button is sourced INSIDE the
        // incoming view's own ScrollViewer, which exists but cannot
        // scroll yet — it must BUFFER (the old guard ignored every
        // in-scroller source, so it was never stored at all).
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: false, sourceInSearchBox: false,
                sourceInCurrentListScroller: true, sourceInOtherScroller: false, targetScrollable: false,
                loadInFlight: false)
            == WheelEventAction.Buffer,
            "in the current list's scroller but not scrollable yet = buffer (supp2 F3 signature)");
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: false, sourceInSearchBox: false,
                sourceInCurrentListScroller: true, sourceInOtherScroller: false, targetScrollable: true,
                loadInFlight: false)
            == WheelEventAction.Ignore,
            "in the current list's scroller and scrollable = native handling owns it");
        // The search box is excluded in every state (never buffered,
        // never forwarded).
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: false, sourceInSearchBox: true,
                sourceInCurrentListScroller: false, sourceInOtherScroller: true, targetScrollable: false,
                loadInFlight: false)
            == WheelEventAction.Ignore,
            "search box wheel is never buffered");
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: false, sourceInSearchBox: true,
                sourceInCurrentListScroller: false, sourceInOtherScroller: true, targetScrollable: true,
                loadInFlight: false)
            == WheelEventAction.Ignore,
            "search box wheel is never forwarded");
        // Any other scroller owns its wheel too.
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: false, sourceInSearchBox: false,
                sourceInCurrentListScroller: false, sourceInOtherScroller: true, targetScrollable: false,
                loadInFlight: false)
            == WheelEventAction.Ignore,
            "another scroller's wheel is left to that scroller");
        // Outside any scroller: forward when the target can scroll,
        // buffer while the switch/load window is still in flight.
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: false, sourceInSearchBox: false,
                sourceInCurrentListScroller: false, sourceInOtherScroller: false, targetScrollable: true,
                loadInFlight: false)
            == WheelEventAction.Forward,
            "outside a scroller with a scrollable target = forward once");
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: false, sourceInSearchBox: false,
                sourceInCurrentListScroller: false, sourceInOtherScroller: false, targetScrollable: false,
                loadInFlight: false)
            == WheelEventAction.Buffer,
            "outside a scroller with an unscrollable target = buffer for the landing flush");
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: true, sourceInSearchBox: false,
                sourceInCurrentListScroller: false, sourceInOtherScroller: false, targetScrollable: false,
                loadInFlight: false)
            == WheelEventAction.Ignore,
            "an already-handled event is never buffered");
        Assert(WheelScrollMath.PlanAction(0, eventHandled: false, sourceInSearchBox: false,
                sourceInCurrentListScroller: false, sourceInOtherScroller: false, targetScrollable: false,
                loadInFlight: false)
            == WheelEventAction.Ignore,
            "a zero delta is never buffered");

        // In-flight accounting (supp3 rework): while a discover /
        // search load is in flight, EVERY wheel reaching the card is
        // buffered for the landing replay — whichever scroller would
        // have consumed it, scrollable target or not — and NOTHING is
        // forwarded live, so the instant F2 path and the replay can
        // never stack into a double scroll.
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: false, sourceInSearchBox: false,
                sourceInCurrentListScroller: true, sourceInOtherScroller: false, targetScrollable: true,
                loadInFlight: true)
            == WheelEventAction.Buffer,
            "in flight: a wheel inside the current list's (already scrollable) scroller is accounted, not left to native handling");
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: false, sourceInSearchBox: false,
                sourceInCurrentListScroller: false, sourceInOtherScroller: true, targetScrollable: true,
                loadInFlight: true)
            == WheelEventAction.Buffer,
            "in flight: a wheel another scroller would have consumed is accounted too");
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: false, sourceInSearchBox: false,
                sourceInCurrentListScroller: false, sourceInOtherScroller: false, targetScrollable: true,
                loadInFlight: true)
            == WheelEventAction.Buffer,
            "in flight: no live forward even with a scrollable target (forwarding resumes only after landing)");
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: false, sourceInSearchBox: false,
                sourceInCurrentListScroller: true, sourceInOtherScroller: false, targetScrollable: false,
                loadInFlight: true)
            == WheelEventAction.Buffer,
            "in flight: the supp3 signature (inside the incoming view's empty scroller) is accounted");
        // The exclusions survive the flight: search box, handled and
        // zero-delta events are never accounted.
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: false, sourceInSearchBox: true,
                sourceInCurrentListScroller: false, sourceInOtherScroller: true, targetScrollable: false,
                loadInFlight: true)
            == WheelEventAction.Ignore,
            "in flight: the search box stays excluded");
        Assert(WheelScrollMath.PlanAction(-360, eventHandled: true, sourceInSearchBox: false,
                sourceInCurrentListScroller: false, sourceInOtherScroller: false, targetScrollable: false,
                loadInFlight: true)
            == WheelEventAction.Ignore,
            "in flight: an already-handled event is never accounted");
        Assert(WheelScrollMath.PlanAction(0, eventHandled: false, sourceInSearchBox: false,
                sourceInCurrentListScroller: false, sourceInOtherScroller: false, targetScrollable: false,
                loadInFlight: true)
            == WheelEventAction.Ignore,
            "in flight: a zero delta is never accounted");

        // Buffer lifetime is generation-scoped, not clock-scoped: it
        // flushes only into the SAME view once that view can scroll,
        // and a view switch discards it (no time input exists in
        // these decisions by construction — a slow fetch outlasting
        // any fixed expiry still gets its flush on landing).
        Assert(WheelScrollMath.ShouldFlushBuffer(-360, bufferedGeneration: 3, currentGeneration: 3,
                targetScrollable: true, loadInFlight: false, pointerOverTargetList: true),
            "same-generation buffer flushes once the target can scroll");
        Assert(!WheelScrollMath.ShouldFlushBuffer(-360, bufferedGeneration: 3, currentGeneration: 3,
                targetScrollable: false, loadInFlight: false, pointerOverTargetList: true),
            "no flush while the target still cannot scroll");
        Assert(!WheelScrollMath.ShouldFlushBuffer(-360, bufferedGeneration: 2, currentGeneration: 3,
                targetScrollable: true, loadInFlight: false, pointerOverTargetList: true),
            "a stale-generation buffer never flushes into the new view");
        Assert(!WheelScrollMath.ShouldFlushBuffer(0, bufferedGeneration: 3, currentGeneration: 3,
                targetScrollable: true, loadInFlight: false, pointerOverTargetList: true),
            "an empty buffer never flushes");
        Assert(WheelScrollMath.ShouldDiscardBuffer(bufferedGeneration: 2, currentGeneration: 3),
            "a view switch discards the previous view's buffer");
        Assert(!WheelScrollMath.ShouldDiscardBuffer(bufferedGeneration: 3, currentGeneration: 3),
            "the current view's buffer is kept until landing");

        // Replay gates (supp3): no flush while the load is still in
        // flight (a mid-flight attempt must be a no-op that spends
        // nothing — the round-3 flush burned its retry budget before
        // landing), and no flush once the pointer has left the list
        // area; that case DROPS the buffer instead, so a stale
        // accounted wheel cannot fire later.
        Assert(!WheelScrollMath.ShouldFlushBuffer(-360, bufferedGeneration: 3, currentGeneration: 3,
                targetScrollable: true, loadInFlight: true, pointerOverTargetList: true),
            "no flush while the load is still in flight");
        Assert(!WheelScrollMath.ShouldFlushBuffer(-360, bufferedGeneration: 3, currentGeneration: 3,
                targetScrollable: true, loadInFlight: false, pointerOverTargetList: false),
            "no flush when the pointer has left the target list area");
        Assert(WheelScrollMath.ShouldDropBuffer(-360, bufferedGeneration: 3, currentGeneration: 3,
                targetScrollable: true, loadInFlight: false, pointerOverTargetList: false),
            "landed and scrollable but pointer gone = drop the accounted wheel");
        Assert(!WheelScrollMath.ShouldDropBuffer(-360, bufferedGeneration: 3, currentGeneration: 3,
                targetScrollable: true, loadInFlight: false, pointerOverTargetList: true),
            "pointer still over the list = replay, not drop");
        Assert(!WheelScrollMath.ShouldDropBuffer(-360, bufferedGeneration: 3, currentGeneration: 3,
                targetScrollable: true, loadInFlight: true, pointerOverTargetList: false),
            "still in flight = keep accounting, never drop");
        Assert(!WheelScrollMath.ShouldDropBuffer(-360, bufferedGeneration: 3, currentGeneration: 3,
                targetScrollable: false, loadInFlight: false, pointerOverTargetList: false),
            "not scrollable yet = keep waiting for layout, never drop");
        Assert(!WheelScrollMath.ShouldDropBuffer(-360, bufferedGeneration: 2, currentGeneration: 3,
                targetScrollable: true, loadInFlight: false, pointerOverTargetList: false),
            "a stale-generation buffer is the discard path's job, not the landing drop");
        Assert(!WheelScrollMath.ShouldDropBuffer(0, bufferedGeneration: 3, currentGeneration: 3,
                targetScrollable: true, loadInFlight: false, pointerOverTargetList: false),
            "an empty buffer is never dropped (nothing to drop)");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
