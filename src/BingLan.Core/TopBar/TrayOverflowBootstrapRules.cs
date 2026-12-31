namespace BingLan.Core.TopBar;

public enum TrayOverflowBootstrapDecision
{
    Skip,
    Attempt,
    OfferRetry
}

public readonly record struct TrayExplorerInstance(uint ProcessId, long? StartedUtcTicks);

public sealed record TrayOverflowAttempt(TrayExplorerInstance Explorer, IReadOnlySet<string> Keys, bool NeedsRetry)
{
    public bool Covers(TrayExplorerInstance explorer, IReadOnlyCollection<string> currentKeys, bool missingButtons) =>
        Explorer.ProcessId == explorer.ProcessId
        && (Explorer.StartedUtcTicks is null || explorer.StartedUtcTicks is null
            || Explorer.StartedUtcTicks == explorer.StartedUtcTicks)
        && (NeedsRetry || !missingButtons)
        && (currentKeys.Count == 0 ? Keys.Count == 0 : Keys.IsSupersetOf(currentKeys));
}

public static class TrayOverflowBootstrapRules
{
    public static TrayOverflowBootstrapDecision Decide(
        TrayExplorerInstance explorer, bool hasReadableOverflow, bool? hasChevron,
        bool manualRetry, bool hasOverflowReadError = false,
        bool taskbarHidden = false, bool hasMissingRegisteredIcons = false, bool? previousAttemptNeedsRetry = null)
    {
        if (hasReadableOverflow && !hasMissingRegisteredIcons) return TrayOverflowBootstrapDecision.Skip;
        if (!manualRetry && previousAttemptNeedsRetry is { } retry)
            return retry ? TrayOverflowBootstrapDecision.OfferRetry : TrayOverflowBootstrapDecision.Skip;
        if (explorer.ProcessId == 0 || hasChevron == false)
            return manualRetry || hasOverflowReadError || hasMissingRegisteredIcons || hasChevron is null
                ? TrayOverflowBootstrapDecision.OfferRetry
                : TrayOverflowBootstrapDecision.Skip;
        // Full hide can disable the taskbar's accessibility tree until input is enabled.
        // The same applies to a slow or failed chevron probe at boot: when there is
        // evidence of hidden icons (registration shortfall or read error), let the
        // bootstrap confirm the button itself instead of silently offering retry.
        if (hasChevron is null && !taskbarHidden && !hasMissingRegisteredIcons && !hasOverflowReadError)
            return TrayOverflowBootstrapDecision.OfferRetry;
        return TrayOverflowBootstrapDecision.Attempt;
    }

    // Only count coverage here. Ambiguous labels must never decide which app receives a click.
    // At most 128 buttons per snapshot, which also bounds the depth of an augmenting path.
    public static string[] PendingRegistrationKeys(IEnumerable<string> liveKeys, IReadOnlyList<string[]> candidates)
    {
        var covered = new Dictionary<string, int>(StringComparer.Ordinal);
        bool Assign(int button, HashSet<string> visited)
        {
            foreach (var key in candidates[button])
            {
                if (!visited.Add(key)) continue;
                if (covered.TryGetValue(key, out var other) && !Assign(other, visited)) continue;
                covered[key] = button;
                return true;
            }
            return false;
        }

        for (var i = 0; i < candidates.Count; i++) Assign(i, new HashSet<string>(StringComparer.Ordinal));
        return liveKeys.Except(covered.Keys, StringComparer.Ordinal).ToArray();
    }

    public static bool IsOverflowReadable(bool hasButtons, bool hasReadError) => hasButtons && !hasReadError;

    // A slow Explorer may recover, so a timed-out search is retried on the next open, but only
    // twice in a row. After that the user gets the manual retry instead of repeated waits.
    public const int MaxConsecutiveSearchTimeouts = 3;

    public static bool ShouldForgetAttempt(string result, int consecutiveSearchTimeouts) =>
        WasInterrupted(result) && (result != "search-timeout" || consecutiveSearchTimeouts < MaxConsecutiveSearchTimeouts);

    public static bool WasInterrupted(string result) => result is "focus-changed" or "cancelled" or "busy" or "search-timeout";

    public static bool NeedsRetry(bool nativeOverflowClosed, bool readSameExplorer, bool buttonsReady,
        string result, bool unverifiedRegistrations, bool hasUnresolvedArtwork = false)
    {
        if (!nativeOverflowClosed || !readSameExplorer || !buttonsReady) return true;
        return result switch
        {
            "opened" or "no-chevron" => false,
            "pending" or "toggle-unconfirmed" => unverifiedRegistrations || hasUnresolvedArtwork,
            _ => true
        };
    }

    public static bool CanRestoreFocus(nint panel, nint foreground, bool shellHasFocus, bool userSwitchedAway) =>
        panel != 0 && !userSwitchedAway && (foreground == panel || shellHasFocus);
}
