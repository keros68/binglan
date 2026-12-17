using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.Core.Dock;

/// <summary>Process/parent pair used to count independent top-level app instances.</summary>
public readonly record struct ProcessHierarchyEntry(
    uint ProcessId, uint ParentProcessId, bool IsIdentityVerified = true, long CreationTime = 0);

public sealed record RecentTrayProcess(uint ProcessId, long CreationTime);

/// <summary>One foreground identity per supported app, shared by the Dock windows in this session.</summary>
public sealed class RecentTrayProcesses
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<TrayAppProfile, RecentTrayProcess> _recent = new();

    public void Observe(TrayAppProfile app, uint pid, long creationTime)
    {
        if (!app.SupportsAccounts) return;
        if (pid != 0 && creationTime > 0) _recent[app] = new(pid, creationTime);
        else _recent.TryRemove(app, out _);
    }

    public RecentTrayProcess? For(string? path) =>
        TrayAppProfile.ForExecutable(path) is { } app && _recent.TryGetValue(app, out var recent) ? recent : null;
}

public readonly record struct TrayProcessIdentity(string ExecutablePath, long CreationTime);

/// <summary>Decision for restoring a tray app when no visible window is found.</summary>
public enum TrayRevealAction
{
    LaunchNewProcess,
    TryInvokeUniqueTrayIcon,
    NotifyMultiInstanceInTray,
    NotifyTargetUnavailable,
    NotifyTrayInstanceChoiceRequired
}

/// <summary>
/// Known tray-resident apps keep hidden windows whose state belongs to the app. A single
/// verified instance is opened through its own tray icon, with the tray panel as fallback.
/// Global hotkey ownership cannot be verified, so automatic wake uses process identity.
/// Other apps retain their own single-instance launch behavior and launch cooldown.
/// </summary>
public static class TrayAppRevealRules
{
    /// <summary>How long each direct tray-icon wake attempt waits to confirm a visible window.</summary>
    public static readonly TimeSpan DirectTrayWakeConfirmTimeout = TimeSpan.FromMilliseconds(900);

    /// <summary>Polling interval while waiting for a tray-woken window to appear.</summary>
    public static readonly TimeSpan DirectTrayWakePollInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>Brief settle pause before issuing a single retry when a tray click is silently dropped.</summary>
    public static readonly TimeSpan DirectTrayWakeRetryDelay = TimeSpan.FromMilliseconds(80);

    /// <summary>Maximum direct tray-icon clicks before falling back to opening the tray panel.</summary>
    public const int DirectTrayWakeMaxAttempts = 2;

    // Scan the actual executable while keeping the original pin and its launch arguments intact.
    public static string? ResolvePinnedExecutable(DockPinnedApp pin, string? runningTrayPath)
    {
        if (PreventsRelaunchWhenRunning(pin.ExecutablePath)) return pin.ExecutablePath;
        if (PreventsRelaunchWhenRunning(runningTrayPath)) return runningTrayPath;
        if (DockQuitRules.ExtractSquirrelStartExecutable(pin) is { } target
            && PreventsRelaunchWhenRunning(target) && Path.GetDirectoryName(pin.ExecutablePath) is { Length: > 0 } directory)
            return Path.Combine(directory, target);
        return pin.ExecutablePath;
    }

    /// <summary>Uses the alert instance's main executable to reveal an account from its tray.</summary>
    public static string? ResolveRevealExecutable(string? pinnedExecutable, string? instanceRootExecutable) =>
        PreventsRelaunchWhenRunning(instanceRootExecutable) ? instanceRootExecutable : pinnedExecutable;

    public static (HashSet<uint> ProcessIds, string? RootExecutablePath) ResolveAppInstance(
        uint processId,
        IReadOnlyDictionary<uint, uint> parentByPid,
        Func<uint, TrayProcessIdentity?> readIdentity,
        Func<uint, string, bool>? hasIndependentWindow = null)
    {
        if (processId == 0 || readIdentity(processId) is not { } seed)
        {
            return ([], null);
        }

        if (DockQuitRules.IsProtectedExecutable(seed.ExecutablePath)
            || DockQuitRules.IsGenericShellExecutable(seed.ExecutablePath))
        {
            return ([processId], seed.ExecutablePath);
        }

        var seedDirectory = DockQuitRules.ResolveDedicatedAppRoot(seed.ExecutablePath);
        var main = TrayAppProfile.ForExecutable(seed.ExecutablePath);
        var helper = TrayAppProfile.ForHelper(seed.ExecutablePath);
        var app = main ?? helper;
        var identities = new Dictionary<uint, TrayProcessIdentity?> { [processId] = seed };
        TrayProcessIdentity? ReadSameApp(uint pid, string reference, string? appRoot)
        {
            if (pid <= 4)
            {
                return null;
            }
            if (!identities.TryGetValue(pid, out var identity))
            {
                identity = readIdentity(pid);
                identities[pid] = identity;
            }
            if (identity is not { } candidate
                || DockQuitRules.IsProtectedExecutable(candidate.ExecutablePath)
                || DockQuitRules.IsGenericShellExecutable(candidate.ExecutablePath))
            {
                return null;
            }
            if (app is not null)
            {
                var candidateApp = TrayAppProfile.ForExecutable(candidate.ExecutablePath)
                    ?? TrayAppProfile.ForHelper(candidate.ExecutablePath);
                if (candidateApp is not null && candidateApp != app) return null;
                if (candidateApp == app && (TrayAppProfile.IsProfileHelper(reference)
                    || TrayAppProfile.IsProfileHelper(candidate.ExecutablePath))) return candidate;
            }
            return DockQuitRules.MatchesExecutableOrVersionSibling(reference, candidate.ExecutablePath)
                || (appRoot is not null && string.Equals(appRoot,
                    DockQuitRules.ResolveDedicatedAppRoot(candidate.ExecutablePath), StringComparison.OrdinalIgnoreCase))
                ? candidate
                : null;
        }

        var children = parentByPid.ToLookup(pair => pair.Value, pair => pair.Key);
        bool IsIndependentInstance(uint pid, TrayProcessIdentity identity)
        {
            if (app is not { SupportsAccounts: true } || TrayAppProfile.ForExecutable(identity.ExecutablePath) != app)
            {
                return false;
            }
            if (hasIndependentWindow?.Invoke(pid, identity.ExecutablePath) == true)
            {
                return true;
            }
            var directory = DockQuitRules.ResolveDedicatedAppRoot(identity.ExecutablePath);
            return children[pid].Any(childPid => ReadSameApp(childPid, identity.ExecutablePath, directory) is { } child
                && TrayAppProfile.ForHelper(child.ExecutablePath) == app
                && child.CreationTime >= identity.CreationTime);
        }

        var rootPid = processId;
        var root = seed;
        var visited = new HashSet<uint> { processId };
        while ((helper is null || TrayAppProfile.ForExecutable(root.ExecutablePath) != helper)
            && (main is null || !IsIndependentInstance(rootPid, root))
            && parentByPid.TryGetValue(rootPid, out var parentPid)
            && visited.Add(parentPid)
            && ReadSameApp(parentPid, seed.ExecutablePath, seedDirectory) is { } parent
            && parent.CreationTime <= root.CreationTime)
        {
            rootPid = parentPid;
            root = parent;
        }

        if (helper is not null && TrayAppProfile.ForExecutable(root.ExecutablePath) != helper)
        {
            return ([processId], seed.ExecutablePath);
        }

        var rootDirectory = DockQuitRules.ResolveDedicatedAppRoot(root.ExecutablePath);
        var instancePids = new HashSet<uint> { rootPid };
        var pending = new Queue<(uint Pid, TrayProcessIdentity Identity)>();
        pending.Enqueue((rootPid, root));
        while (pending.TryDequeue(out var ancestor))
        {
            foreach (var childPid in children[ancestor.Pid])
            {
                if (!instancePids.Contains(childPid)
                    && ReadSameApp(childPid, root.ExecutablePath, rootDirectory) is { } child
                    && child.CreationTime >= ancestor.Identity.CreationTime
                    && !IsIndependentInstance(childPid, child))
                {
                    instancePids.Add(childPid);
                    pending.Enqueue((childPid, child));
                }
            }
        }

        return (instancePids, root.ExecutablePath);
    }

    public static List<ProcessHierarchyEntry> ConfirmRunningHierarchy(
        IReadOnlyDictionary<uint, uint>? parentSnapshot,
        IReadOnlyDictionary<uint, TrayProcessIdentity?> identities)
    {
        var entries = new List<ProcessHierarchyEntry>(identities.Count);
        foreach (var (pid, identity) in identities)
        {
            uint parentPid = 0;
            if (parentSnapshot is not null && !parentSnapshot.TryGetValue(pid, out parentPid))
            {
                continue;
            }
            var hasConfirmedParent = parentSnapshot is not null && parentSnapshot.ContainsKey(parentPid)
                && identity is { } child
                && identities.TryGetValue(parentPid, out var parentIdentity) && parentIdentity is { } parent
                && parent.CreationTime <= child.CreationTime;
            entries.Add(new ProcessHierarchyEntry(pid, hasConfirmedParent ? parentPid : 0,
                identity is not null, identity?.CreationTime ?? 0));
        }
        return entries;
    }

    /// <summary>
    /// Returns true for tray-resident apps whose running instance must be restored through
    /// its own window or tray icon rather than by starting another process.
    /// </summary>
    public static bool PreventsRelaunchWhenRunning(string? executablePath) =>
        TrayAppProfile.ForExecutable(executablePath) is not null;

    // A remembered foreground process is only a preference for an ordinary click.
    // A recycled PID, an incomplete tree or an explicit alert cannot use this preference.
    public static uint RecentTarget(string? executablePath, IReadOnlyList<ProcessHierarchyEntry> hierarchy,
        RecentTrayProcess? recent, uint alertProcessId)
    {
        if (alertProcessId != 0 || TrayAppProfile.ForExecutable(executablePath) is not { SupportsAccounts: true }
            || recent is not { ProcessId: > 0, CreationTime: > 0 }
            || hierarchy.Any(entry => !entry.IsIdentityVerified)
            || !hierarchy.Any(entry => entry.ProcessId == recent.ProcessId
                && entry.CreationTime == recent.CreationTime))
        {
            return 0;
        }
        return recent.ProcessId;
    }

    // Shell registrations identified by a GUID have no owner PID. Only the last unbound
    // button can be inferred, with one live registration and one button per account.
    public static uint RemainingOwner(
        IReadOnlyList<ProcessHierarchyEntry> hierarchy,
        IReadOnlyList<uint> registrationOwners, IReadOnlyList<uint> otherButtonOwners)
    {
        if (hierarchy.Count == 0 || hierarchy.Any(entry => !entry.IsIdentityVerified)
            || registrationOwners.Count != otherButtonOwners.Count + 1)
        {
            return 0;
        }
        var roots = hierarchy.Where(entry => entry.ParentProcessId == 0)
            .Select(entry => entry.ProcessId).ToHashSet();
        if (roots.Count != registrationOwners.Count)
        {
            return 0;
        }
        var remaining = registrationOwners.ToHashSet();
        if (remaining.Count != registrationOwners.Count) return 0;
        foreach (var pid in otherButtonOwners)
        {
            if (pid == 0 || !roots.Remove(pid) || !remaining.Remove(pid))
            {
                return 0;
            }
        }
        var owner = remaining.Single();
        return owner == 0 || roots.Contains(owner) ? roots.Single() : 0;
    }

    /// <summary>
    /// Counts independent root instances among processes running the same executable.
    /// Multi-process apps (WeChat 4.x, NTQQ/Electron, Chromium) spawn child helpers whose
    /// ParentProcessId points to their own main process; only root processes count as instances.
    /// </summary>
    public static int CountRootInstances(IReadOnlyList<ProcessHierarchyEntry> sameExecutableProcesses)
    {
        ArgumentNullException.ThrowIfNull(sameExecutableProcesses);
        if (sameExecutableProcesses.Count == 0)
        {
            return 0;
        }

        var pids = new HashSet<uint>(sameExecutableProcesses.Count);
        foreach (var entry in sameExecutableProcesses)
        {
            if (entry.ProcessId != 0)
            {
                pids.Add(entry.ProcessId);
            }
        }

        if (pids.Count == 0)
        {
            return 0;
        }

        var roots = 0;
        foreach (var entry in sameExecutableProcesses)
        {
            if (entry.ProcessId != 0
                && (entry.ParentProcessId == 0 || !pids.Contains(entry.ParentProcessId)))
            {
                roots++;
            }
        }

        return Math.Max(1, roots);
    }

    public static HashSet<uint> InstanceProcessIdsFor(
        IReadOnlyList<ProcessHierarchyEntry> sameExecutableProcesses,
        uint processId)
    {
        ArgumentNullException.ThrowIfNull(sameExecutableProcesses);
        if (processId == 0)
        {
            return [];
        }

        var parentByPid = new Dictionary<uint, uint>(sameExecutableProcesses.Count);
        foreach (var entry in sameExecutableProcesses)
        {
            if (entry.ProcessId != 0)
            {
                parentByPid[entry.ProcessId] = entry.ParentProcessId;
            }
        }

        if (!parentByPid.ContainsKey(processId))
        {
            return [processId];
        }

        uint FindRoot(uint pid)
        {
            var current = pid;
            var visited = new HashSet<uint> { current };
            while (parentByPid.TryGetValue(current, out var parent)
                && parent != 0
                && parentByPid.ContainsKey(parent)
                && visited.Add(parent))
            {
                current = parent;
            }
            return current;
        }

        var targetRoot = FindRoot(processId);
        var instancePids = new HashSet<uint> { processId };
        foreach (var pid in parentByPid.Keys)
        {
            if (FindRoot(pid) == targetRoot)
            {
                instancePids.Add(pid);
            }
        }

        return instancePids;
    }

    /// <summary>
    /// Walks up <paramref name="sameExecutableProcesses"/> to locate the root process ID of
    /// the instance containing <paramref name="processId"/>, or returns <paramref name="processId"/>
    /// when it is not present in the hierarchy.
    /// </summary>
    public static uint ResolveRootProcessId(
        IReadOnlyList<ProcessHierarchyEntry> sameExecutableProcesses,
        uint processId)
    {
        ArgumentNullException.ThrowIfNull(sameExecutableProcesses);
        if (processId == 0)
        {
            return 0;
        }

        var parentByPid = new Dictionary<uint, uint>(sameExecutableProcesses.Count);
        foreach (var entry in sameExecutableProcesses)
        {
            if (entry.ProcessId != 0)
            {
                parentByPid[entry.ProcessId] = entry.ParentProcessId;
            }
        }

        if (!parentByPid.ContainsKey(processId))
        {
            return processId;
        }

        var current = processId;
        var visited = new HashSet<uint> { current };
        while (parentByPid.TryGetValue(current, out var parent)
            && parent != 0
            && parentByPid.ContainsKey(parent)
            && visited.Add(parent))
        {
            current = parent;
        }

        return current;
    }

    /// <summary>Verifies that an explicit alert resolves to one known process-tree instance.</summary>
    public static bool IsVerifiedTargetInstance(
        IReadOnlyList<ProcessHierarchyEntry> hierarchy,
        IReadOnlySet<uint> targetInstance,
        uint preferredProcessId)
    {
        if (preferredProcessId == 0 || !targetInstance.Contains(preferredProcessId))
        {
            return false;
        }
        var targetEntries = hierarchy.Where(entry => targetInstance.Contains(entry.ProcessId)).ToArray();
        return targetEntries.Length > 0
            && targetEntries.All(entry => entry.IsIdentityVerified)
            && CountRootInstances(targetEntries) == 1;
    }

    /// <summary>
    /// Decides how to restore a known tray app when no visible window exists.
    /// Multiple instances require an explicit verified target, otherwise the user selects a tray icon.
    /// </summary>
    public static TrayRevealAction DecideWhenHidden(
        int rootInstanceCount,
        bool hasPreferredInstance = false,
        bool preferredInstanceExited = false,
        bool ambiguousOwner = false,
        bool preferredInstanceVerified = false)
    {
        if (preferredInstanceExited)
        {
            return TrayRevealAction.NotifyTargetUnavailable;
        }
        if (ambiguousOwner)
        {
            return TrayRevealAction.NotifyTrayInstanceChoiceRequired;
        }
        if (rootInstanceCount <= 0)
        {
            return hasPreferredInstance
                ? TrayRevealAction.NotifyTargetUnavailable
                : TrayRevealAction.LaunchNewProcess;
        }

        if (rootInstanceCount > 1 && !(hasPreferredInstance && preferredInstanceVerified))
        {
            return TrayRevealAction.NotifyMultiInstanceInTray;
        }

        return TrayRevealAction.TryInvokeUniqueTrayIcon;
    }

    /// <summary>
    /// Returns whether a single verified tray-resident instance can safely attempt a direct
    /// PID-verified tray icon click. Ambiguous targets require the tray panel.
    /// </summary>
    public static bool AllowsDirectTrayInvoke(
        TrayRevealAction decision,
        int verifiedProcessCount,
        bool ambiguousOwner) =>
        !ambiguousOwner
        && verifiedProcessCount > 0
        && decision == TrayRevealAction.TryInvokeUniqueTrayIcon;

    /// <summary>
    /// Confirms whether a direct tray-icon invocation actually succeeded. When window
    /// verification is required, an UIA/MSAA "invoked" result alone is not enough — a real
    /// window must appear, otherwise the click was silently dropped and must retry or fall back.
    /// </summary>
    public static bool DidDirectTrayWakeSucceed(
        bool invoked,
        bool verificationRequired,
        bool windowAppeared) =>
        invoked && (!verificationRequired || windowAppeared);

    /// <summary>
    /// Returns whether a direct tray-icon wake should issue one retry after the previous attempt
    /// failed to produce a visible window.
    /// </summary>
    public static bool ShouldRetryDirectTrayWake(
        int completedAttempts,
        bool windowAppeared,
        bool cancelled) =>
        !cancelled
        && !windowAppeared
        && completedAttempts > 0
        && completedAttempts < DirectTrayWakeMaxAttempts;

    /// <summary>
    /// Returns whether a rapid repeat click on the same Dock item while its tray-resident wake
    /// loop is still in flight should be ignored rather than cancelling the active wake and
    /// swallowing both clicks. Matches by Dock item key (covering dual-instance apps with both
    /// a visible window and a flashing tray instance, as well as transient launcher-stub pins)
    /// or by executable path; clicking a different app returns false so it can supersede.
    /// </summary>
    public static bool ShouldIgnoreRapidRepeatClick(
        bool revealPending,
        string? pendingItemKey,
        string? pendingExecutablePath,
        string? clickedItemKey,
        string? clickedExecutablePath)
    {
        if (!revealPending)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(pendingItemKey)
            && !string.IsNullOrWhiteSpace(clickedItemKey)
            && string.Equals(pendingItemKey, clickedItemKey, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(pendingExecutablePath)
            && !string.IsNullOrWhiteSpace(clickedExecutablePath)
            && string.Equals(pendingExecutablePath, clickedExecutablePath, StringComparison.OrdinalIgnoreCase);
    }

    // An alert can include helper processes that never owned a button in the initial search.
    public static HashSet<uint> ClassicRegistrationOwners(
        IReadOnlyList<ProcessHierarchyEntry> hierarchy, IReadOnlySet<uint>? target = null) =>
        hierarchy.Where(entry => entry.IsIdentityVerified && entry.ProcessId != 0
            && (target is null || target.Contains(entry.ProcessId))).Select(entry => entry.ProcessId).ToHashSet();

    // Another account's pinned button can be ready before the requested overflow button.
    public static bool MissingClassicTarget(IEnumerable<uint> buttonOwners, IReadOnlySet<uint> target) =>
        target.Count > 0 && !buttonOwners.Any(target.Contains);

    // An app may host several accounts under a single process tree. Only an exact
    // owner can break a tie between buttons in that tree. Shared owners require a choice.
    public static int SelectTrayButton(IReadOnlyList<TrayAttentionCandidate> buttons,
        IReadOnlySet<uint>? target, uint preferredPid)
    {
        if (target is not { Count: > 0 }) return -1;
        if (buttons.Count > 1 && preferredPid == 0) return -1;
        if (preferredPid != 0 && target.Contains(preferredPid))
        {
            var exact = TrayAttentionMatchRules.FindUniqueTargetIndex(buttons, new HashSet<uint> { preferredPid });
            if (exact >= 0) return exact;
        }
        return TrayAttentionMatchRules.FindUniqueTargetIndex(buttons, target);
    }

    public static bool ShouldOfferChoice(TrayAppProfile profile, int rootCount, int buttonCount) =>
        profile.SupportsAccounts && buttonCount > 1 && buttonCount >= rootCount;

    public static string FormatChooseTrayInstanceHint(string displayName) =>
        $"请从系统托盘打开对应的 {displayName} 账号";

    public static string FormatTrayRevealHint(string displayName) =>
        $"{displayName} 已驻留托盘，请从系统托盘打开（需多开请右键“启动新实例”）";
}
