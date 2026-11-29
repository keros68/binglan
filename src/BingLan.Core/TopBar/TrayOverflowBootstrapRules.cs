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
        TrayExplorerInstance? lastAttempt, bool manualRetry, bool hasOverflowReadError = false,
        bool taskbarHidden = false, bool hasNewUnmatchedRegisteredIcons = false)
    {
        if (hasReadableOverflow && !hasNewUnmatchedRegisteredIcons) return TrayOverflowBootstrapDecision.Skip;
        if (explorer.ProcessId == 0)
            return manualRetry || hasOverflowReadError || hasChevron is null
                ? TrayOverflowBootstrapDecision.OfferRetry
                : TrayOverflowBootstrapDecision.Skip;
        var sameExplorerAttempt = lastAttempt is { } previous && previous.ProcessId == explorer.ProcessId
            && (previous.StartedUtcTicks is null || explorer.StartedUtcTicks is null
                || previous.StartedUtcTicks == explorer.StartedUtcTicks);
        if (hasChevron == false)
            return manualRetry || hasOverflowReadError
                ? TrayOverflowBootstrapDecision.OfferRetry
                : TrayOverflowBootstrapDecision.Skip;
        if (hasChevron is null)
        {
            if (!taskbarHidden) return TrayOverflowBootstrapDecision.OfferRetry;
            return !manualRetry && sameExplorerAttempt && !hasNewUnmatchedRegisteredIcons
                ? TrayOverflowBootstrapDecision.OfferRetry
                : TrayOverflowBootstrapDecision.Attempt;
        }
        if (!manualRetry && sameExplorerAttempt && !hasNewUnmatchedRegisteredIcons)
            return TrayOverflowBootstrapDecision.OfferRetry;
        return TrayOverflowBootstrapDecision.Attempt;
    }

    public static bool HasNewUnmatchedRegisteredIcons(
        IReadOnlyCollection<string> currentUnmatched, IReadOnlySet<string>? syncedKeys)
    {
        if (currentUnmatched.Count == 0) return false;
        if (syncedKeys is null || syncedKeys.Count == 0) return true;
        foreach (var key in currentUnmatched)
            if (!syncedKeys.Contains(key)) return true;
        return false;
    }

    public static bool IsOverflowReadable(bool hasSurface, bool hasReadError) => hasSurface && !hasReadError;

    public static bool NeedsRetry(bool nativeOverflowClosed, bool readSameExplorer, bool hasReadableOverflow) =>
        !nativeOverflowClosed || !readSameExplorer || !hasReadableOverflow;

    public static bool CanRestoreFocus(nint panel, nint foreground, bool shellHasFocus, bool userSwitchedAway) =>
        panel != 0 && !userSwitchedAway && (foreground == panel || shellHasFocus);
}
