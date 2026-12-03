namespace BingLan.Core.TopBar;

public readonly record struct TrayAttentionCandidate(int Index, uint ProcessId, string? ExecutablePath, string? Name = null);

/// <summary>
/// Precomputed instance PIDs and candidate application labels (resolved off the UI thread)
/// used to highlight a uniquely matching GUID-only orphan tray icon (OwnerProcessId == 0)
/// when an alerting instance owns no PID-bound icon in the panel.
/// </summary>
public readonly record struct TrayAttentionOrphanHint(
    IReadOnlySet<uint> InstanceProcessIds,
    IReadOnlyList<string> Labels);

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
        IReadOnlySet<string>? attentionExecutables = null,
        IReadOnlyList<TrayAttentionOrphanHint>? orphanHints = null)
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

        if (orphanHints is { Count: > 0 })
        {
            foreach (var hint in orphanHints)
            {
                if (hint.Labels is null || hint.Labels.Count == 0)
                {
                    continue;
                }

                var instanceAlreadyMatched = hint.InstanceProcessIds is { Count: > 0 } instancePids
                    && candidates.Any(candidate =>
                        candidate.ProcessId != 0
                        && highlighted.Contains(candidate.Index)
                        && instancePids.Contains(candidate.ProcessId));
                if (instanceAlreadyMatched)
                {
                    continue;
                }

                var uniqueOrphanIndex = -1;
                var ambiguous = false;
                foreach (var candidate in candidates)
                {
                    if (candidate.ProcessId != 0 || highlighted.Contains(candidate.Index))
                    {
                        continue;
                    }
                    if (!MatchesAnyAttentionLabel(candidate.Name, hint.Labels))
                    {
                        continue;
                    }
                    if (uniqueOrphanIndex >= 0)
                    {
                        ambiguous = true;
                        break;
                    }
                    uniqueOrphanIndex = candidate.Index;
                }

                if (!ambiguous && uniqueOrphanIndex >= 0)
                {
                    highlighted.Add(uniqueOrphanIndex);
                }
            }
        }

        return highlighted;
    }

    /// <summary>
    /// Matches a tray tooltip label with a word/delimiter boundary so e.g. "微信" matches
    /// "微信", "微信: 张三" or "微信 - 2条新消息", but never "微信输入法".
    /// </summary>
    public static bool MatchesAttentionLabel(string? entryName, string? label)
    {
        if (string.IsNullOrWhiteSpace(entryName) || string.IsNullOrWhiteSpace(label))
        {
            return false;
        }
        var trimmedEntry = entryName.Trim();
        var trimmedLabel = label.Trim();
        if (trimmedLabel.Length < 2 || !trimmedEntry.StartsWith(trimmedLabel, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (trimmedEntry.Length == trimmedLabel.Length)
        {
            return true;
        }
        var next = trimmedEntry[trimmedLabel.Length];
        return char.IsWhiteSpace(next)
            || next is ':' or '：' or '-' or '—' or '–' or '(' or '（' or '[' or '【' or '/';
    }

    private static bool MatchesAnyAttentionLabel(string? entryName, IReadOnlyList<string> labels)
    {
        for (var i = 0; i < labels.Count; i++)
        {
            if (MatchesAttentionLabel(entryName, labels[i]))
            {
                return true;
            }
        }
        return false;
    }
}
