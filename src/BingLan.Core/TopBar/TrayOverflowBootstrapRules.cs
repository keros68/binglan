namespace BingLan.Core.TopBar;

public enum TrayOverflowBootstrapDecision
{
    Skip,
    Attempt,
    OfferRetry
}

public readonly record struct TrayExplorerInstance(uint ProcessId, long? StartedUtcTicks);

public static class TrayOverflowBootstrapRules
{
    public static TrayOverflowBootstrapDecision Decide(
        TrayExplorerInstance explorer, bool hasReadableOverflow, bool? hasChevron,
        TrayExplorerInstance? lastAttempt, bool manualRetry, bool hasOverflowReadError = false)
    {
        if (hasReadableOverflow) return TrayOverflowBootstrapDecision.Skip;
        if (explorer.ProcessId == 0 || hasChevron != true)
            return manualRetry || hasOverflowReadError || hasChevron is null
                ? TrayOverflowBootstrapDecision.OfferRetry
                : TrayOverflowBootstrapDecision.Skip;
        if (!manualRetry && lastAttempt is { } previous && previous.ProcessId == explorer.ProcessId
            && (previous.StartedUtcTicks is null || explorer.StartedUtcTicks is null
                || previous.StartedUtcTicks == explorer.StartedUtcTicks))
            return TrayOverflowBootstrapDecision.OfferRetry;
        return TrayOverflowBootstrapDecision.Attempt;
    }

    public static bool IsOverflowReadable(bool hasSurface, bool hasReadError) => hasSurface && !hasReadError;

    public static bool NeedsRetry(bool nativeOverflowClosed, bool readSameExplorer, bool hasReadableOverflow) =>
        !nativeOverflowClosed || !readSameExplorer || !hasReadableOverflow;

    public static bool CanRestoreFocus(nint panel, nint foreground, bool shellHasFocus, bool userSwitchedAway) =>
        panel != 0 && !userSwitchedAway && (foreground == panel || shellHasFocus);
}
