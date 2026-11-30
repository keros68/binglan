namespace BingLan.Core.TopBar;

public readonly record struct TrayAttentionCandidate(int Index, uint ProcessId, string? ExecutablePath);

/// <summary>
/// Matches active flashing/attention process IDs to tray panel icons so multi-instance apps
/// (such as dual WeChat) can either be activated directly when uniquely identified or marked
/// clearly inside the BingLan tray panel without highlighting the wrong account.
/// </summary>
public static class TrayAttentionMatchRules
{
    /// <summary>
    /// Returns the index of the single tray icon whose resolved process ID belongs to
    /// <paramref name="targetProcessIds"/>, or <c>-1</c> if zero or multiple icons match.
    /// </summary>
    public static int FindUniqueTargetIndex(
        IReadOnlyList<TrayAttentionCandidate> candidates,
        IReadOnlySet<uint>? targetProcessIds)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (targetProcessIds is null || targetProcessIds.Count == 0)
        {
            return -1;
        }

        var matchedIndex = -1;
        foreach (var candidate in candidates)
        {
            if (candidate.ProcessId == 0 || !targetProcessIds.Contains(candidate.ProcessId))
            {
                continue;
            }
            if (matchedIndex >= 0)
            {
                // Ambiguous: more than one tray icon belongs to the target PID set.
                return -1;
            }
            matchedIndex = candidate.Index;
        }
        return matchedIndex;
    }

    /// <summary>
    /// Computes which tray icon indices should render an attention dot. Exact PID matches always
    /// qualify; executable-path fallback only applies when an executable has exactly one icon in
    /// the panel (never highlighting multiple dual-opened icons ambiguously).
    /// </summary>
    public static HashSet<int> FindHighlightedIndices(
        IReadOnlyList<TrayAttentionCandidate> candidates,
        IReadOnlySet<uint>? attentionProcessIds,
        IReadOnlySet<string>? attentionExecutables = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var highlighted = new HashSet<int>();
        if (candidates.Count == 0)
        {
            return highlighted;
        }

        if (attentionProcessIds is { Count: > 0 })
        {
            foreach (var candidate in candidates)
            {
                if (candidate.ProcessId != 0 && attentionProcessIds.Contains(candidate.ProcessId))
                {
                    highlighted.Add(candidate.Index);
                }
            }
        }

        if (attentionExecutables is { Count: > 0 })
        {
            var countsByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in candidates)
            {
                if (!string.IsNullOrWhiteSpace(candidate.ExecutablePath))
                {
                    countsByPath[candidate.ExecutablePath] =
                        countsByPath.TryGetValue(candidate.ExecutablePath, out var existing) ? existing + 1 : 1;
                }
            }

            foreach (var candidate in candidates)
            {
                if (candidate.ProcessId == 0
                    && !string.IsNullOrWhiteSpace(candidate.ExecutablePath)
                    && attentionExecutables.Contains(candidate.ExecutablePath)
                    && countsByPath.TryGetValue(candidate.ExecutablePath, out var count)
                    && count == 1)
                {
                    highlighted.Add(candidate.Index);
                }
            }
        }

        return highlighted;
    }
}
