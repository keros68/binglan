using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Automation;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using BingLan.Core.TopBar;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace BingLan.App.Tray;

internal sealed record TrayActivationOwner(nint Window, uint ProcessId, uint IconId, string ExecutablePath);
internal sealed record TrayContextMenuOwner(nint Window, uint ProcessId, bool StandardMenusOnly = false,
    string? ObservationExecutablePath = null, Guid ObservationIconGuid = default, Rect? ObservationTrayBounds = null);
internal sealed record TrayRegisteredIcon(nint Owner, uint ProcessId, uint IconId, Guid IconGuid, Rect Bounds)
{
    internal string Key => IconGuid != Guid.Empty ? $"msaa.guid.{IconGuid:N}" : $"msaa.window.{Owner:X}.{ProcessId}.{IconId}";
}

internal static class TrayIconArtwork
{
    internal const string ClashVergeName = "Clash Verge";
    internal const string ClashVergeVersion = "2.5.10";
    private const int MaximumSnapshotBytes = 128 * 1024;
    private const int MaximumTotalBytes = 8 * 1024 * 1024;
    private const int MaximumDimension = 256;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const string BluetoothTrayOwnerClass = "BluetoothNotificationAreaIconWindowClass";
    private const int MaximumOverflowBindingEntries = 256;
    private const int MaximumWindowTitlesPerProcessPath = 6;
    private static readonly object OverflowBindingGate = new();
    private static uint _overflowBindingExplorerPid;
    private static readonly Dictionary<string, CachedOverflowBinding> OverflowBindings = new(StringComparer.Ordinal);
    private static BitmapSource? _ownBrandArtwork;
    private sealed record CachedOverflowBinding(
        string RegistrationKey,
        nint Owner,
        uint ProcessId,
        uint? Uid,
        Guid IconGuid,
        string SubKeyName,
        string CapturedFirstLine);
    internal sealed record Snapshot(string SubKeyName, string Tooltip, string FirstLine, string Application, string Path, uint? Uid, Guid IconGuid, bool? IsPromoted = null);
    internal sealed record LocatedIcon(Snapshot Icon, Rect Bounds, nint Owner, uint ProcessId, string OwnerWindowTitle = "")
    {
        internal string RegistrationKey => Icon.IconGuid != Guid.Empty
            ? $"msaa.guid.{Icon.IconGuid:N}"
            : $"msaa.window.{Owner:X}.{ProcessId}.{Icon.Uid.GetValueOrDefault()}";
    }

    internal sealed record Artwork(
        string Name,
        BitmapSource? Image,
        TrayActivationOwner? ActivationOwner = null,
        uint OwnerProcessId = 0,
        string? ExecutablePath = null);
    internal sealed record LoadResult(
        IReadOnlyDictionary<string, Artwork> Artworks,
        string[] PendingRegistrationKeys,
        int RegisteredIconCount,
        bool HasUnresolvedOverflowArtwork = false);

    internal static IReadOnlyDictionary<string, Artwork> Load(IReadOnlyList<TrayEntry> entries) =>
        LoadWithDiagnostics(entries).Artworks;

    internal static LoadResult LoadWithDiagnostics(IReadOnlyList<TrayEntry> entries)
    {
        var result = new Dictionary<string, Artwork>(StringComparer.Ordinal);
        var pendingRegistrations = Array.Empty<string>();
        var registeredIconCount = 0;
        var hasUnresolvedOverflowArtwork = false;
        try
        {
            var snapshots = ReadSnapshots();
            var running = ReadRunningProcesses(snapshots);
            var runningPaths = running.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var located = LocateRegisteredIcons(snapshots, running, out var processWindowTitlesByPath);
            var liveKeys = located.Select(item => item.RegistrationKey).Distinct(StringComparer.Ordinal).ToArray();
            registeredIconCount = liveKeys.Length;
            if (entries.Count == 0) return new LoadResult(result, liveKeys, registeredIconCount);

            var locatedPaths = located.Select(item => item.Icon.Path)
                .Where(path => path.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var locatedSubKeys = located.Select(item => item.Icon.SubKeyName)
                .ToHashSet(StringComparer.Ordinal);
            var ownerTitlesBySubKey = located
                .Where(item => item.OwnerWindowTitle.Length > 0)
                .GroupBy(item => item.Icon.SubKeyName, StringComparer.Ordinal)
                .ToDictionary(group => group.Key,
                    group => group.Select(item => item.OwnerWindowTitle).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    StringComparer.Ordinal);
            var registrationCandidates = new Dictionary<string, string[]>(StringComparer.Ordinal);
            var taskbarClaimedRegistrationKeys = new HashSet<string>(StringComparer.Ordinal);
            var unmatchedOverflowEntries = new List<(TrayEntry Entry, TrayActivationOwner? Owner, uint ResolvedPid, string? ResolvedExecutable)>();
            var pngCache = new Dictionary<string, (byte[] Bytes, string Digest)>(StringComparer.Ordinal);
            var aliasCache = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            var pathExistsCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var totalBytes = 0;

            using var notifyRoot = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", writable: false);
            var aliasSnapshot = TrayLocalAliases.CaptureSnapshot();

            (byte[] Bytes, string Digest) ReadPng(Snapshot snapshot)
            {
                if (pngCache.TryGetValue(snapshot.SubKeyName, out var cached)) return cached;
                if (notifyRoot is null || totalBytes >= MaximumTotalBytes) return pngCache[snapshot.SubKeyName] = ([], "");
                try
                {
                    using var key = notifyRoot.OpenSubKey(snapshot.SubKeyName, writable: false);
                    var bytes = key is null ? [] : ReadSnapshot(key) ?? [];
                    if (totalBytes + bytes.Length > MaximumTotalBytes) bytes = [];
                    totalBytes += bytes.Length;
                    var digest = bytes.Length == 0 ? "" : Convert.ToHexString(SHA256.HashData(bytes));
                    return pngCache[snapshot.SubKeyName] = (bytes, digest);
                }
                catch (Exception exception) when (IsReadFailure(exception))
                {
                    return pngCache[snapshot.SubKeyName] = ([], "");
                }
            }

            TrayLocalAliases.PeMetadata ReadMetadata(string path)
            {
                if (path.Length == 0) return TrayLocalAliases.PeMetadata.Empty;
                if (!runningPaths.Contains(path) && !locatedPaths.Contains(path)) return TrayLocalAliases.PeMetadata.Empty;
                return TrayLocalAliases.ReadPeMetadata(path);
            }

            bool LocalPathExists(string path)
            {
                if (path.Length == 0 || !TrayLocalAliases.IsLocalFilePath(path)) return false;
                if (pathExistsCache.TryGetValue(path, out var exists)) return exists;
                return pathExistsCache[path] = File.Exists(path);
            }

            string[] ReadAliases(Snapshot snapshot, TrayLocalAliases.PeMetadata metadata)
            {
                var path = snapshot.Path;
                string[] baseAliases;
                if (path.Length == 0)
                {
                    baseAliases = [];
                }
                else if (!aliasCache.TryGetValue(path, out baseAliases!))
                {
                    baseAliases = TrayLocalAliases.CollectAliases(aliasSnapshot, path, metadata);
                    aliasCache[path] = baseAliases;
                }

                if (!ownerTitlesBySubKey.TryGetValue(snapshot.SubKeyName, out var titles) || titles.Length == 0)
                    return baseAliases;
                if (baseAliases.Length == 0) return titles;
                var combined = new List<string>(baseAliases.Length + titles.Length);
                combined.AddRange(baseAliases);
                foreach (var title in titles)
                {
                    if (!combined.Contains(title, StringComparer.OrdinalIgnoreCase)) combined.Add(title);
                }
                return combined.ToArray();
            }

            IReadOnlyList<string>? ReadProcessWindowTitles(Snapshot snapshot)
            {
                if (snapshot.Path.Length == 0) return null;
                return processWindowTitlesByPath.TryGetValue(snapshot.Path, out var titles) && titles.Count > 0
                    ? titles : null;
            }

            BitmapSource? ResolveImageFromSnapshots(IReadOnlyList<Snapshot> candidates, uint resolvedPid = 0)
            {
                if (candidates.Count == 0) return null;
                if (ResolveLiveExecutableArtwork(resolvedPid, candidates.Select(snapshot => snapshot.Path).ToArray()) is { } liveArtwork)
                {
                    return liveArtwork;
                }
                var loaded = candidates.Select(snapshot => (Snapshot: snapshot, Png: ReadPng(snapshot))).ToArray();
                var withBytes = loaded.Where(item => item.Png.Bytes.Length > 0).ToArray();
                if (withBytes.Length > 0
                    && withBytes.Select(item => item.Png.Digest).Distinct(StringComparer.Ordinal).Take(2).Count() == 1)
                {
                    return Decode(withBytes[0].Png.Bytes);
                }

                var products = candidates.Select(snapshot => Product(snapshot.Application))
                    .Where(product => product.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (products.Length == 1)
                {
                    var locatedWithBytes = withBytes.Where(item => locatedSubKeys.Contains(item.Snapshot.SubKeyName)).ToArray();
                    if (locatedWithBytes.Length > 0
                        && locatedWithBytes.Select(item => item.Png.Digest).Distinct(StringComparer.Ordinal).Take(2).Count() == 1)
                    {
                        return Decode(locatedWithBytes[0].Png.Bytes);
                    }

                    var runningWithBytes = withBytes.Where(item => runningPaths.Contains(item.Snapshot.Path)).ToArray();
                    if (runningWithBytes.Length > 0
                        && runningWithBytes.Select(item => item.Png.Digest).Distinct(StringComparer.Ordinal).Take(2).Count() == 1)
                    {
                        return Decode(runningWithBytes[0].Png.Bytes);
                    }

                    var candidatePaths = candidates.Select(snapshot => snapshot.Path)
                        .Where(path => path.Length > 0 && runningPaths.Contains(path))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    if (candidatePaths.Length == 0)
                    {
                        candidatePaths = runningPaths.Where(path => Product(Normalize(Path.GetFileNameWithoutExtension(path)))
                            .Equals(products[0], StringComparison.OrdinalIgnoreCase)).ToArray();
                    }
                    if (candidatePaths.Length == 0)
                    {
                        candidatePaths = candidates.Select(snapshot => snapshot.Path)
                            .Where(LocalPathExists)
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    }
                    if (candidatePaths.Length == 1 && ExtractApplicationIcon(candidatePaths[0]) is { } extracted)
                    {
                        return extracted;
                    }
                    if (locatedWithBytes.Length > 0 && Decode(locatedWithBytes[0].Png.Bytes) is { } locatedSnapshot)
                    {
                        return locatedSnapshot;
                    }
                    if (runningWithBytes.Length > 0 && Decode(runningWithBytes[0].Png.Bytes) is { } runningSnapshot)
                    {
                        return runningSnapshot;
                    }
                    if (candidatePaths.Length > 1)
                    {
                        var distinctNames = candidatePaths.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count();
                        if (distinctNames == 1 && ExtractApplicationIcon(candidatePaths[0]) is { } extractedSame)
                        {
                            return extractedSame;
                        }
                    }
                    var existingWithBytes = withBytes.Where(item => LocalPathExists(item.Snapshot.Path)).ToArray();
                    if (existingWithBytes.Length > 0 && Decode(existingWithBytes[0].Png.Bytes) is { } existingSnapshot)
                    {
                        return existingSnapshot;
                    }
                    if (withBytes.Length > 0 && Decode(withBytes[0].Png.Bytes) is { } anySnapshot)
                    {
                        return anySnapshot;
                    }
                }
                return null;
            }

            // Shared artwork or a common tooltip cannot identify several buttons at once.
            void RecordMatch(TrayEntry entry, IEnumerable<LocatedIcon> candidates)
            {
                var keys = candidates.Select(item => item.RegistrationKey).Distinct(StringComparer.Ordinal).ToArray();
                if (keys.Length == 0) return;
                if (registrationCandidates.TryGetValue(entry.Key, out var direct))
                {
                    keys = direct.Intersect(keys, StringComparer.Ordinal).ToArray();
                    if (keys.Length == 0) return;
                }
                registrationCandidates[entry.Key] = keys;
                if (entry.Source == "taskbar" && keys.Length == 1) taskbarClaimedRegistrationKeys.Add(keys[0]);
            }

            foreach (var entry in entries)
            {
                if (entry.Name.Length > 4096) continue;
                var name = Normalize(entry.Name);
                if (TrayArtworkMatchRules.IsMissingName(name))
                {
                    if (ResolveUnnamed(entry, located, ReadPng, taskbarClaimedRegistrationKeys, out var matchedUnnamed) is { } resolved)
                    {
                        result[entry.Key] = resolved;
                        RecordMatch(entry, matchedUnnamed);
                    }
                    continue;
                }
                var firstLine = Normalize(FirstLine(entry.Name));
                var owner = IsClashVergeTooltip(entry.Name) ? ResolveClashVergeOwner(entry, located) : null;
                if (owner is not null) result[entry.Key] = new Artwork(entry.Name, null, owner);
                LocatedIcon[] directMatches;
                if (entry.Source == "existing-overflow")
                {
                    var overflowVisible = TrayReader.IsVisibleOverflowWindow(entry.ExplorerProcessId);
                    directMatches = overflowVisible
                        ? MatchLocatedForEntry(entry, located, allowVisibleOverflowGuidArtwork: true)
                        : [];
                    if (overflowVisible && directMatches.Length > 0)
                    {
                        RememberOverflowBindings(entry, firstLine, directMatches);
                    }
                    else if (directMatches.Length == 0)
                    {
                        directMatches = ResolveCachedOverflowMatches(entry, firstLine, located, taskbarClaimedRegistrationKeys);
                    }
                }
                else
                {
                    directMatches = MatchLocatedForEntry(entry, located);
                }
                // A hidden Bluetooth button needs a visible registration match before its left click
                // can open a menu. Keep the registration pending for the normal bounded overflow load.
                var needsBinding = NeedsBluetoothOverflowBinding(entry, directMatches);
                // The Bluetooth button has a system glyph and no stored tooltip. Count only
                // a unique shell registration after confirming its live Explorer owner.
                if (!needsBinding && directMatches.Length == 0 && IsBluetoothContextMenuLabel(entry.Name))
                {
                    var shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    var candidates = located.Where(item => item.Icon.IconGuid != Guid.Empty
                        && item.Icon.Path.Equals(shell, StringComparison.OrdinalIgnoreCase))
                        .DistinctBy(item => item.RegistrationKey).Take(2).ToArray();
                    if (candidates.Length == 1 && ResolveBluetoothContextMenuOwner(entry) is not null)
                        RecordMatch(entry, candidates);
                }
                var (resolvedPid, resolvedExecutable) = ResolveUniqueOwnerIdentity(entry, directMatches, owner);
                if (IsOneDriveAccountName(firstLine))
                {
                    result[entry.Key] = new Artwork(entry.Name, CreateOneDriveArtwork(), owner, resolvedPid, resolvedExecutable);
                    RecordMatch(entry, directMatches.Length > 0 ? directMatches : located.Where(item =>
                        Product(item.Icon.Application).Equals("OneDrive", StringComparison.OrdinalIgnoreCase)));
                    continue;
                }

                // Prefer direct registration/bounds match for live tiles before falling back to tooltip text.
                if (directMatches.Length > 0)
                {
                    RecordMatch(entry, directMatches);
                    var directProducts = directMatches.Select(item => Product(item.Icon.Application))
                        .Where(product => product.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    if (directProducts.Length == 1)
                    {
                        if (directProducts[0].Equals("OneDrive", StringComparison.OrdinalIgnoreCase))
                        {
                            result[entry.Key] = new Artwork(entry.Name, CreateOneDriveArtwork(), owner, resolvedPid, resolvedExecutable);
                            continue;
                        }
                        if (ResolveImageFromSnapshots(directMatches.Select(item => item.Icon).ToArray(), resolvedPid) is { } directImage)
                        {
                            result[entry.Key] = new Artwork(entry.Name, directImage, owner, resolvedPid, resolvedExecutable);
                            continue;
                        }
                    }
                }

                var matches = new List<(Snapshot Snapshot, int Score)>();
                var rankedCandidates = new List<TrayMatchCandidate>();
                for (var i = 0; i < snapshots.Count; i++)
                {
                    var snapshot = snapshots[i];
                    if (snapshot.Path.Length == 0 && snapshot.Tooltip.Length == 0) continue;
                    var meta = ReadMetadata(snapshot.Path);
                    var aliases = ReadAliases(snapshot, meta);
                    var windowTitles = ReadProcessWindowTitles(snapshot);
                    var score = Match(name, firstLine, snapshot, meta.Product, meta.Description, aliases, windowTitles);
                    if (score <= 0) continue;
                    var matchIndex = matches.Count;
                    matches.Add((snapshot, score));
                    var isLocated = locatedSubKeys.Contains(snapshot.SubKeyName);
                    var isRunning = runningPaths.Contains(snapshot.Path);
                    rankedCandidates.Add(new TrayMatchCandidate(matchIndex, score, isLocated, isRunning, isRunning));
                }
                if (matches.Count == 0)
                {
                    if (resolvedPid != 0)
                    {
                        result[entry.Key] = new Artwork(entry.Name, null, owner, resolvedPid, resolvedExecutable);
                    }
                    if (entry.Source == "existing-overflow" && !TrayArtworkMatchRules.IsKnownSystemGlyphLabel(name))
                    {
                        unmatchedOverflowEntries.Add((entry, owner, resolvedPid, resolvedExecutable));
                    }
                    continue;
                }

                var selectedIndices = TrayArtworkMatchRules.SelectBestCandidateIndices(
                    rankedCandidates,
                    index => LocalPathExists(matches[index].Snapshot.Path));
                var best = selectedIndices.Select(index => matches[index].Snapshot).ToArray();
                var liveLocatedBest = best.Where(snapshot => locatedSubKeys.Contains(snapshot.SubKeyName)).ToArray();
                if (liveLocatedBest.Length > 0) best = liveLocatedBest;
                else
                {
                    var liveLocatedPathBest = best.Where(snapshot => locatedPaths.Contains(snapshot.Path)).ToArray();
                    if (liveLocatedPathBest.Length > 0) best = liveLocatedPathBest;
                    else
                    {
                        var liveRunningBest = best.Where(snapshot => runningPaths.Contains(snapshot.Path)).ToArray();
                        if (liveRunningBest.Length > 0) best = liveRunningBest;
                    }
                }

                var products = best.Select(snapshot => Product(snapshot.Application))
                    .Where(product => product.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                // OneDrive snapshots contain historical sync/account state, not neutral artwork.
                if (products.Any(product => product.Equals("OneDrive", StringComparison.OrdinalIgnoreCase))) continue;
                if (products.Length == 1)
                {
                    // Preserve higher-scored located snapshots already in `best` (for example two
                    // distinct tray icons from the same exe). Only widen to other matches of the
                    // same product when `best` itself has no live located or running snapshot.
                    var bestLocated = best.Where(snapshot => locatedSubKeys.Contains(snapshot.SubKeyName)).ToArray();
                    if (bestLocated.Length > 0)
                    {
                        best = bestLocated;
                    }
                    else
                    {
                        var bestRunning = best.Where(snapshot => runningPaths.Contains(snapshot.Path)).ToArray();
                        if (bestRunning.Length > 0)
                        {
                            best = bestRunning;
                        }
                        else
                        {
                            var currentLocated = matches.Select(match => match.Snapshot).Where(snapshot =>
                                Product(snapshot.Application).Equals(products[0], StringComparison.OrdinalIgnoreCase)
                                && locatedSubKeys.Contains(snapshot.SubKeyName)).ToArray();
                            if (currentLocated.Length > 0)
                            {
                                best = currentLocated;
                            }
                            else
                            {
                                var currentRunning = matches.Select(match => match.Snapshot).Where(snapshot =>
                                    Product(snapshot.Application).Equals(products[0], StringComparison.OrdinalIgnoreCase)
                                    && runningPaths.Contains(snapshot.Path)).ToArray();
                                if (currentRunning.Length > 0) best = currentRunning;
                            }
                        }
                    }
                }

                if (!needsBinding && (!registrationCandidates.TryGetValue(entry.Key, out var directKeys) || directKeys.Length > 1))
                    RecordMatch(entry, located.Where(item => best.Any(snapshot => item.Icon.SubKeyName == snapshot.SubKeyName)));

                if (ResolveImageFromSnapshots(best, resolvedPid) is { } image)
                {
                    var pathFallback = resolvedExecutable ?? best.Select(snapshot => snapshot.Path).FirstOrDefault(path => path.Length > 0);
                    result[entry.Key] = new Artwork(entry.Name, image, owner, resolvedPid, pathFallback);
                }
                else
                {
                    if (resolvedPid != 0)
                    {
                        result[entry.Key] = new Artwork(entry.Name, null, owner, resolvedPid, resolvedExecutable);
                    }
                    if (entry.Source == "existing-overflow" && !TrayArtworkMatchRules.IsKnownSystemGlyphLabel(name))
                    {
                        unmatchedOverflowEntries.Add((entry, owner, resolvedPid, resolvedExecutable));
                    }
                }
            }

            hasUnresolvedOverflowArtwork = unmatchedOverflowEntries
                .Any(item => !Normalize(item.Entry.Name).Equals("冰蓝桌面", StringComparison.Ordinal));

            pendingRegistrations = TrayOverflowBootstrapRules.PendingRegistrationKeys(
                liveKeys, registrationCandidates.Values.ToArray());
        }
        catch (Exception exception) when (IsReadFailure(exception)) { }
        return new LoadResult(result, pendingRegistrations, registeredIconCount, hasUnresolvedOverflowArtwork);
    }

    private static (uint ProcessId, string? ExecutablePath) ResolveUniqueOwnerIdentity(
        TrayEntry entry,
        LocatedIcon[] directMatches,
        TrayActivationOwner? owner)
    {
        if (owner is { ProcessId: > 0 })
        {
            return (owner.ProcessId, owner.ExecutablePath);
        }
        if (entry.Registration is { ProcessId: > 0 } registered)
        {
            var path = directMatches.FirstOrDefault(item => item.ProcessId == registered.ProcessId)?.Icon.Path;
            return (registered.ProcessId, string.IsNullOrWhiteSpace(path) ? null : path);
        }
        // Reject ambiguous rectangles where any overlapping live registration has unknown PID (0)
        // or belongs to a different process, so one icon can never inherit another icon's PID.
        if (directMatches.Length == 0 || directMatches.Any(item => item.ProcessId == 0))
        {
            return (0, null);
        }
        var distinctPids = directMatches.Select(item => item.ProcessId).Distinct().Take(2).ToArray();
        if (distinctPids is [var uniquePid])
        {
            var path = directMatches.FirstOrDefault(item => item.ProcessId == uniquePid)?.Icon.Path;
            return (uniquePid, string.IsNullOrWhiteSpace(path) ? null : path);
        }
        return (0, null);
    }

    // A wake needs live buttons and registrations only. Avoid reading unrelated application
    // artwork, shortcuts and aliases on the click path.
    internal static TrayPanelEntry[] ReadAppButtons(IReadOnlyList<TrayEntry> entries, TrayAppRequest request)
    {
        try
        {
            var snapshots = ReadSnapshots().Where(icon => TrayAppProfile.ForExecutable(icon.Path) == request.Profile).ToArray();
            var located = LocateRegisteredIcons(snapshots, ReadRunningProcesses(snapshots), requireComplete: true);
            var sameInstallation = located.Count > 0 && located.All(icon =>
                TrayAppProfile.SameInstallation(request.ExecutablePath, icon.Icon.Path));
            var buttons = new List<TrayPanelEntry>();
            var overflowVisible = entries.Count > 0 && TrayReader.IsVisibleOverflowWindow(entries[0].ExplorerProcessId);
            foreach (var button in entries)
            {
                var matches = button.Source == "existing-overflow" && !overflowVisible
                    ? [] : MatchLocatedForEntry(button, located);
                if (matches.Length == 0 && button.Source == "existing-overflow")
                    matches = ResolveCachedOverflowMatches(button, Normalize(FirstLine(button.Name)), located, null);
                var (pid, _) = ResolveUniqueOwnerIdentity(button, matches, owner: null);
                if (pid != 0
                    ? !request.Hierarchy.Any(entry => entry.IsIdentityVerified && entry.ProcessId == pid)
                    : !sameInstallation || !request.Profile.MatchesTrayLabel(button.Name))
                    continue;
                buttons.Add(new TrayPanelEntry(button.Identity, button.Name, button.Source, null,
                    OwnerProcessId: pid, ExecutablePath: request.ExecutablePath));
            }
            if (sameInstallation && buttons.Count(button => button.OwnerProcessId == 0) == 1)
            {
                var owners = located.DistinctBy(icon => icon.RegistrationKey).Select(icon => icon.ProcessId).ToArray();
                var siblings = buttons.Where(button => button.OwnerProcessId != 0).Select(button => button.OwnerProcessId).ToArray();
                var remaining = TrayAppRevealRules.RemainingOwner(request.Hierarchy, owners, siblings);
                var index = buttons.FindIndex(button => button.OwnerProcessId == 0);
                buttons[index] = buttons[index] with { OwnerProcessId = remaining };
            }
            return buttons.ToArray();
        }
        catch (Exception exception) when (IsReadFailure(exception)) { return []; }
    }

    internal static LocatedIcon[] MatchLocatedForEntry(
        TrayEntry entry,
        List<LocatedIcon> located,
        bool allowVisibleOverflowGuidArtwork = false)
    {
        if (located.Count == 0) return [];
        if (entry.Registration is { } reg)
        {
            // Icon positions can change between the accessibility and registration
            // reads. A replacement at the old coordinates belongs to a different app.
            var key = reg.Key;
            return located.Where(item => item.RegistrationKey == key).ToArray();
        }
        if (ReadBounds(entry) is not { } bounds) return [];
        var byBounds = located.Where(item => MatchBounds(bounds, item.Bounds)).ToArray();
        if (entry.Source == "taskbar") return byBounds;
        if (byBounds.Length == 0) return [];
        // For overflow icons, require every matching live registration at this rectangle to
        // have a known non-zero PID belonging to the same single process (no unknown GUID
        // entries sharing a collapsed chevron rectangle).
        if (byBounds.All(item => item.ProcessId != 0))
        {
            var distinctPids = byBounds.Select(item => item.ProcessId).Distinct().Take(2).ToArray();
            return distinctPids.Length == 1 ? byBounds : [];
        }
        // While the native overflow popup is visibly open, a unique GUID icon at this tile's
        // rectangle can be bound for artwork only (ResolveUniqueOwnerIdentity / SelectContextMenuOwner
        // still ignore ProcessId == 0).
        if (allowVisibleOverflowGuidArtwork && byBounds.All(item => item.Icon.IconGuid != Guid.Empty))
        {
            var distinctGuids = byBounds.Select(item => item.Icon.IconGuid).Distinct().Take(2).ToArray();
            return distinctGuids.Length == 1 ? byBounds : [];
        }
        return [];
    }

    internal static void CaptureVisibleOverflowBindings(IReadOnlyList<TrayEntry> overflowEntries, Func<bool> isStillValid)
    {
        if (overflowEntries.Count == 0 || !isStillValid()) return;
        try
        {
            var snapshots = ReadSnapshots();
            var running = ReadRunningProcesses(snapshots);
            if (!isStillValid()) return;
            var located = LocateRegisteredIcons(snapshots, running);
            if (located.Count == 0 || !isStillValid()) return;
            foreach (var entry in overflowEntries)
            {
                if (!isStillValid()) return;
                if (entry.Source != "existing-overflow" || entry.Name.Length > 4096) continue;
                var direct = MatchLocatedForEntry(entry, located, allowVisibleOverflowGuidArtwork: true);
                if (direct.Length > 0 && isStillValid())
                {
                    RememberOverflowBindings(entry, Normalize(FirstLine(entry.Name)), direct);
                }
            }
        }
        catch (Exception exception) when (IsReadFailure(exception)) { }
    }

    private static void RememberOverflowBindings(TrayEntry entry, string firstLine, LocatedIcon[] directMatches)
    {
        if (entry.ExplorerProcessId == 0 || directMatches.Length == 0) return;
        var distinctKeys = directMatches.Select(item => item.RegistrationKey).Distinct(StringComparer.Ordinal).Take(2).ToArray();
        if (distinctKeys.Length != 1) return;
        var match = directMatches[0];
        var binding = new CachedOverflowBinding(
            match.RegistrationKey,
            match.Owner,
            match.ProcessId,
            match.Icon.Uid,
            match.Icon.IconGuid,
            match.Icon.SubKeyName,
            firstLine);
        lock (OverflowBindingGate)
        {
            if (_overflowBindingExplorerPid != entry.ExplorerProcessId)
            {
                OverflowBindings.Clear();
                _overflowBindingExplorerPid = entry.ExplorerProcessId;
            }
            else if (OverflowBindings.Count >= MaximumOverflowBindingEntries && !OverflowBindings.ContainsKey(entry.Key))
            {
                OverflowBindings.Clear();
            }
            OverflowBindings[entry.Key] = binding;
        }
    }

    private static LocatedIcon[] ResolveCachedOverflowMatches(
        TrayEntry entry,
        string currentFirstLine,
        List<LocatedIcon> located,
        HashSet<string>? taskbarClaimedRegistrationKeys)
    {
        if (entry.ExplorerProcessId == 0 || located.Count == 0) return [];
        CachedOverflowBinding? cached;
        lock (OverflowBindingGate)
        {
            if (_overflowBindingExplorerPid != entry.ExplorerProcessId
                || !OverflowBindings.TryGetValue(entry.Key, out cached))
            {
                return [];
            }
        }

        var cachedLabel = cached.CapturedFirstLine;
        if ((cachedLabel.Length == 0) != (currentFirstLine.Length == 0)
            || (cachedLabel.Length > 0 && !TrayArtworkMatchRules.MatchesSameAppLabel(currentFirstLine, cachedLabel)))
        {
            if (cachedLabel.Length == 0
                || (currentFirstLine.Length > 0 && !TrayArtworkMatchRules.MatchesSameAppLabel(currentFirstLine, cachedLabel)))
            {
                lock (OverflowBindingGate)
                {
                    if (_overflowBindingExplorerPid == entry.ExplorerProcessId) OverflowBindings.Remove(entry.Key);
                }
            }
            return [];
        }

        var live = located.Where(item =>
            (cached.IconGuid != Guid.Empty && item.Icon.IconGuid == cached.IconGuid)
            || (cached.Owner != 0 && item.Owner == cached.Owner && item.ProcessId == cached.ProcessId
                && item.Icon.Uid == cached.Uid)).ToArray();
        if (live.Length == 0
            || (taskbarClaimedRegistrationKeys is not null
                && live.Any(item => taskbarClaimedRegistrationKeys.Contains(item.RegistrationKey))))
        {
            return [];
        }
        return live;
    }

    internal static uint[] ReadClassicIconIds(string executablePath)
    {
        try
        {
            // These are search hints only. The live window, process and button must all match.
            return TrayButtonRules.ClassicIconIds(ReadSnapshots()
                .Where(icon => icon.Uid.HasValue && icon.IconGuid == Guid.Empty
                    && TrayAppProfile.SameInstallation(executablePath, icon.Path))
                .Select(icon => icon.Uid.GetValueOrDefault()));
        }
        catch (Exception exception) when (IsReadFailure(exception)) { return TrayButtonRules.ClassicIconIds([]); }
    }

    internal static TrayRegisteredIcon[]? ReadRegisteredIcons()
    {
        try
        {
            var snapshots = ReadSnapshots();
            return LocateRegisteredIcons(snapshots, ReadRunningProcesses(snapshots))
                .Select(icon => new TrayRegisteredIcon(icon.Owner, icon.ProcessId, icon.Icon.Uid.GetValueOrDefault(), icon.Icon.IconGuid, icon.Bounds))
                .DistinctBy(icon => icon.Key)
                .ToArray();
        }
        catch (Exception exception) when (IsReadFailure(exception)) { return null; }
    }

    internal static TrayContextMenuOwner? ResolveContextMenuOwner(TrayEntry entry, TrayPanelEntry? displayed,
        IReadOnlyList<TrayEntry>? currentEntries = null)
    {
        if (IsBluetoothContextMenuLabel(entry.Name)) return ResolveBluetoothContextMenuOwner(entry);
        if (entry.Registration is { Owner: not 0, ProcessId: not 0 } registered)
            return new TrayContextMenuOwner(registered.Owner, registered.ProcessId);
        if (displayed is not null && VerifyActivationOwner(displayed, entry) is { } activation)
            return new TrayContextMenuOwner(activation.Window, activation.ProcessId);
        var tooltip = Normalize(entry.Name);
        try
        {
            // Overflow registrations may share the chevron's rectangle.
            var snapshots = ReadSnapshots();
            var running = ReadRunningProcesses(snapshots);
            var locations = LocateRegisteredIcons(snapshots, running, out var processWindowTitlesByPath,
                readTitles: entry.Source == "existing-overflow" && tooltip.Length != 0);
            var named = tooltip.Length == 0 ? [] : locations.Where(icon => icon.Icon.Tooltip == tooltip).ToArray();
            // Prefer direct taskbar bounds or cached overflow binding before tooltip matching so
            // multi-instance apps sharing one tooltip (e.g. dual WeChat) do not collide or cross-assign PIDs.
            LocatedIcon[] candidates = [];
            if (entry.Source == "taskbar" && ReadBounds(entry) is { } bounds)
                candidates = locations.Where(icon => MatchBounds(bounds, icon.Bounds)).ToArray();
            if (candidates.Length == 0 && entry.Source == "existing-overflow")
            {
                var firstLine = Normalize(FirstLine(entry.Name));
                candidates = ResolveCachedOverflowMatches(entry, firstLine, locations, taskbarClaimedRegistrationKeys: null);
            }
            if (candidates.Length == 0)
                candidates = named;
            if (candidates.Length == 0 && entry.Source == "existing-overflow" && tooltip.Length != 0)
            {
                var firstLine = Normalize(FirstLine(entry.Name));
                // Exact labels and strong aliases (>= 2) take priority over localized status suffixes.
                // Never use weak score-1 heuristics (concise CJK brand substring / loose exe prefix)
                // to identify a context menu owner; dispatch still uses the UIA item.
                var aliasSnapshot = TrayLocalAliases.CaptureSnapshot();
                var scored = locations.Select(icon =>
                {
                    var meta = TrayLocalAliases.ReadPeMetadata(icon.Icon.Path);
                    var aliases = TrayLocalAliases.CollectAliases(aliasSnapshot, icon.Icon.Path, meta,
                        icon.OwnerWindowTitle.Length > 0 ? [icon.OwnerWindowTitle] : null);
                    processWindowTitlesByPath.TryGetValue(icon.Icon.Path, out var windowTitles);
                    return (Icon: icon, Score: Match(tooltip, firstLine, icon.Icon, meta.Product, meta.Description, aliases, windowTitles));
                }).Where(item => item.Score >= 2).ToArray();
                if (scored.Length > 0)
                {
                    var maxScore = scored.Max(item => item.Score);
                    candidates = scored.Where(item => item.Score == maxScore).Select(item => item.Icon).ToArray();
                }
                if (candidates.Length == 0)
                    candidates = locations.Where(icon => IsContextMenuTooltipPrefix(entry.Name, icon.Icon.Tooltip)).ToArray();
            }
            var owner = SelectContextMenuOwner(candidates.Select(icon => new TrayRegisteredIcon(icon.Owner, icon.ProcessId,
                icon.Icon.Uid.GetValueOrDefault(), icon.Icon.IconGuid, icon.Bounds)));
            if (owner is not null) return new TrayContextMenuOwner(owner.Owner, owner.ProcessId);
            if (entry.Source != "taskbar" || entry.Element is null || entry.Registration is not null
                || currentEntries is null || ReadBounds(entry) is not { } tile) return null;
            var matchingTiles = currentEntries.Where(candidate => candidate.Source == "taskbar"
                    && candidate.Element is not null && ReadBounds(candidate) is { } candidateBounds
                    && MatchBounds(tile, candidateBounds)).Take(2).ToArray();
            return SelectGuidMenuObservation(tile, matchingTiles is [var matchingTile] && ReferenceEquals(matchingTile, entry),
                locations.Select(icon => (icon.Icon.IconGuid, icon.Icon.Path, icon.Bounds)), running.Values);
        }
        catch (Exception exception) when (IsReadFailure(exception)) { return null; }
    }

    internal static bool IsGuidMenuObservationIdentity(string executablePath, Guid iconGuid)
    {
        if (iconGuid == Guid.Empty || !Path.IsPathFullyQualified(executablePath)) return false;
        try
        {
            var fullPath = Path.GetFullPath(executablePath);
            var appDirectory = Path.GetDirectoryName(fullPath);
            var packageDirectory = appDirectory is null ? null : Path.GetDirectoryName(appDirectory);
            if (packageDirectory is null || !Path.GetFileName(fullPath).Equals("ChatGPT.exe", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFileName(appDirectory), "app", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetDirectoryName(packageDirectory),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"),
                    StringComparison.OrdinalIgnoreCase)) return false;
            const string prefix = "OpenAI.Codex_";
            const string suffix = "_x64__2p2nqsd0c76g0";
            var package = Path.GetFileName(packageDirectory);
            return package.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && package.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                && package.Length > prefix.Length + suffix.Length
                && Version.TryParse(package[prefix.Length..^suffix.Length], out var version) && version.Revision >= 0;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    internal static bool IsCurrentGuidMenuObservation(TrayContextMenuOwner owner)
    {
        if (owner is not { Window: 0, ProcessId: 0, ObservationExecutablePath: { } path, ObservationTrayBounds: { } tile }
            || !HasFiniteArea(tile) || !IsGuidMenuObservationIdentity(path, owner.ObservationIconGuid)) return false;
        var dpi = SetThreadDpiAwarenessContext(-4);
        try
        {
            return ReadRegisteredBounds(0, 0, owner.ObservationIconGuid) is { } current && MatchBounds(tile, current);
        }
        finally { if (dpi != 0) SetThreadDpiAwarenessContext(dpi); }
    }

    private static bool HasFiniteArea(Rect bounds) => !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0
        && double.IsFinite(bounds.Left) && double.IsFinite(bounds.Top)
        && double.IsFinite(bounds.Right) && double.IsFinite(bounds.Bottom);

    internal static TrayContextMenuOwner? SelectGuidMenuObservation(Rect tile, bool hasExclusiveTaskbarUiaTile,
        IEnumerable<(Guid IconGuid, string ExecutablePath, Rect Bounds)> candidates, IEnumerable<string> runningPaths)
    {
        if (!hasExclusiveTaskbarUiaTile || !HasFiniteArea(tile)) return null;
        var matching = candidates.Where(candidate => MatchBounds(tile, candidate.Bounds))
            .Select(candidate => (candidate.IconGuid, candidate.ExecutablePath)).Distinct().Take(2).ToArray();
        if (matching is not [var identity] || !IsGuidMenuObservationIdentity(identity.ExecutablePath, identity.IconGuid)
            || !runningPaths.Contains(identity.ExecutablePath, StringComparer.OrdinalIgnoreCase)) return null;
        // A verified GUID and executable authorize observation only, without a callback HWND or dispatch target.
        return new TrayContextMenuOwner(0, 0, ObservationExecutablePath: identity.ExecutablePath,
            ObservationIconGuid: identity.IconGuid, ObservationTrayBounds: tile);
    }

    internal static bool IsBluetoothContextMenuLabel(string tooltip) =>
        tooltip.Trim().Equals("蓝牙设备", StringComparison.Ordinal)
        || tooltip.Trim().Equals("Bluetooth Devices", StringComparison.OrdinalIgnoreCase);

    internal static bool NeedsBluetoothOverflowBinding(TrayEntry entry, IReadOnlyList<LocatedIcon> matches) =>
        entry.Source == "existing-overflow" && matches.Count == 0 && IsBluetoothContextMenuLabel(entry.Name);

    internal static TrayContextMenuOwner? ResolveBluetoothLeftClickOwner(TrayEntry entry, TrayPanelEntry? displayed,
        IReadOnlyList<TrayEntry> currentEntries)
    {
        if (displayed is null || displayed.Identity != entry.Identity || displayed.Source != entry.Source
            || !IsBluetoothContextMenuLabel(displayed.Name) || !IsBluetoothContextMenuLabel(entry.Name)
            || currentEntries.Any(other => other.Identity != entry.Identity && IsBluetoothContextMenuLabel(other.Name)))
            return null;

        try
        {
            // UI Automation reports Explorer for every tray icon. Require the button's own live
            // registration, not just the presence of a Bluetooth window somewhere in Explorer.
            var snapshots = ReadSnapshots();
            var located = LocateRegisteredIcons(snapshots, ReadRunningProcesses(snapshots), requireComplete: true);
            var matches = entry.Source == "existing-overflow" && !TrayReader.IsVisibleOverflowWindow(entry.ExplorerProcessId)
                ? ResolveCachedOverflowMatches(entry, Normalize(FirstLine(entry.Name)), located, null)
                : MatchLocatedForEntry(entry, located, allowVisibleOverflowGuidArtwork: true);
            return IsShellBluetoothRegistration(displayed, matches) ? ResolveBluetoothContextMenuOwner(entry) : null;
        }
        catch (Exception exception) when (IsReadFailure(exception)) { return null; }
    }

    internal static bool IsShellBluetoothRegistration(TrayPanelEntry displayed, IReadOnlyList<LocatedIcon> matches)
    {
        var shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        return (displayed.OwnerProcessId == 0 || displayed.OwnerProcessId == displayed.Identity.ExplorerProcessId)
            && displayed.ActivationOwner is null
            && (string.IsNullOrEmpty(displayed.ExecutablePath) || displayed.ExecutablePath.Equals(shell, StringComparison.OrdinalIgnoreCase))
            && matches.Count > 0 && matches[0].Icon.IconGuid != Guid.Empty
            && matches.All(match => match.Icon.IconGuid == matches[0].Icon.IconGuid
                && (match.ProcessId == 0 || match.ProcessId == displayed.Identity.ExplorerProcessId)
                && match.Icon.Path.Equals(shell, StringComparison.OrdinalIgnoreCase));
    }

    private static TrayContextMenuOwner? ResolveBluetoothContextMenuOwner(TrayEntry entry)
    {
        uint CurrentShellPid()
        {
            var shell = Native.FindWindowW("Shell_TrayWnd", null);
            return shell != 0 && Native.GetWindowThreadProcessId(shell, out var pid) != 0 ? pid : 0;
        }

        var shellPid = CurrentShellPid();
        if (shellPid == 0 || shellPid != entry.ExplorerProcessId) return null;
        var owners = new HashSet<nint>();
        void CheckOwner(nint window)
        {
            if (Native.GetWindowThreadProcessId(window, out var pid) != 0 && pid == shellPid
                && Native.ClassName(window) == BluetoothTrayOwnerClass) owners.Add(window);
        }

        if (!Native.EnumWindows((window, _) => { CheckOwner(window); return owners.Count < 2; }, 0)) return null;
        nint message = 0;
        for (var count = 0; owners.Count < 2; count++)
        {
            // Fail closed if an unexpected number of matching message windows is exposed.
            if (count == 4096) return null;
            message = FindWindowExW(-3, message, BluetoothTrayOwnerClass, null);
            if (message == 0) break;
            CheckOwner(message);
        }
        if (CurrentShellPid() != shellPid) return null;
        return SelectBluetoothContextMenuOwner(entry.Name, entry.ExplorerProcessId, shellPid,
            owners.Select(window =>
            {
                Native.GetWindowThreadProcessId(window, out var pid);
                return (window, pid, Native.ClassName(window));
            }));
    }

    internal static TrayContextMenuOwner? SelectBluetoothContextMenuOwner(string tooltip, uint explorerPid,
        uint currentShellPid, IEnumerable<(nint Window, uint ProcessId, string ClassName)> candidates)
    {
        if (!IsBluetoothContextMenuLabel(tooltip) || currentShellPid == 0 || explorerPid != currentShellPid) return null;
        var windows = candidates.Where(candidate => candidate.Window != 0 && candidate.ProcessId == currentShellPid
                && candidate.ClassName == BluetoothTrayOwnerClass)
            .Select(candidate => candidate.Window).Distinct().Take(2).ToArray();
        // This HWND identifies only the standard-menu observer; it is not an icon registration.
        return windows is [var window] ? new TrayContextMenuOwner(window, currentShellPid, StandardMenusOnly: true) : null;
    }

    internal static bool IsContextMenuTooltipPrefix(string currentTooltip, string registeredTooltip)
    {
        var current = Normalize(FirstLine(currentTooltip));
        var registered = Normalize(FirstLine(registeredTooltip));
        // Dynamic status may follow a localized product name. Require a complete label
        // and a visible separator; never use this fallback for dispatch or artwork.
        return registered.Length >= 4 && current.Length > registered.Length
            && current.StartsWith(registered, StringComparison.OrdinalIgnoreCase)
            && (char.IsWhiteSpace(current[registered.Length])
                || current[registered.Length] is ':' or '：' or '-' or '–' or '—' or '|' or '·' or '(' or '（');
    }

    internal static TrayRegisteredIcon? SelectContextMenuOwner(IEnumerable<TrayRegisteredIcon> candidates)
    {
        var matches = candidates.Where(icon => icon.Owner != 0 && icon.ProcessId != 0)
            .DistinctBy(icon => icon.Key).Take(2).ToArray();
        return matches is [var match] ? match : null;
    }

    private static List<Snapshot> ReadSnapshots()
    {
        var result = new List<Snapshot>();
        using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", writable: false);
        if (root is null) return result;
        // This is a bounded, on-demand cache lookup; it does not enumerate executable files.
        foreach (var name in root.GetSubKeyNames().Take(2048))
        {
            try
            {
                using var key = root.OpenSubKey(name, writable: false);
                if (key is null) continue;
                var tooltip = key.GetValue("InitialTooltip", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                var path = key.GetValue("ExecutablePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                if (tooltip.Length > 4096 || path.Length > 32768) continue;
                // Taking only the filename also handles unresolved known-folder GUID paths.
                // Use executable resources only for paths confirmed against a running process or recorded path.
                var application = Normalize(Path.GetFileNameWithoutExtension(path));
                result.Add(new Snapshot(name, Normalize(tooltip), Normalize(FirstLine(tooltip)), application, ResolvePath(path),
                    key.GetValue("UID") is int uid ? unchecked((uint)uid) : null,
                    Guid.TryParse(key.GetValue("IconGuid") as string, out var guid) ? guid : Guid.Empty,
                    key.GetValue("IsPromoted") is int promoted ? promoted != 0 : null));
            }
            catch (Exception exception) when (IsReadFailure(exception)) { }
        }
        return result;
    }

    private static List<LocatedIcon> LocateRegisteredIcons(
        IReadOnlyList<Snapshot> snapshots, Dictionary<uint, string> running, bool requireComplete = false) =>
        LocateRegisteredIcons(snapshots, running, out _, requireComplete, readTitles: false);

    internal static List<LocatedIcon> LocateRegisteredIcons(
        IReadOnlyList<Snapshot> snapshots,
        Dictionary<uint, string> running,
        out Dictionary<string, List<string>> processWindowTitlesByPath,
        bool requireComplete = false,
        bool readTitles = true)
    {
        var locations = new List<LocatedIcon>();
        var windowTitlesByPath = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var byPath = snapshots.ToLookup(icon => icon.Path, StringComparer.OrdinalIgnoreCase);
        var dpi = SetThreadDpiAwarenessContext(-4); // UI Automation supplies physical screen coordinates.
        try
        {
            void Locate(Snapshot icon, nint owner, uint processId, bool readTitle)
            {
                if (ReadRegisteredBounds(owner, icon.Uid.GetValueOrDefault(), icon.IconGuid) is { } bounds)
                {
                    var ownerTitle = readTitle && owner != 0
                        && !TrayArtworkMatchRules.IsMultiDocumentProcessName(Path.GetFileName(icon.Path))
                        ? ReadUsableWindowTitle(owner)
                        : "";
                    locations.Add(new LocatedIcon(icon, bounds, owner, processId, ownerTitle));
                }
            }

            // Probe every registered IconGuid once against Explorer — Shell_NotifyIconGetRect
            // does not need a process handle for GUID icons, so elevated/UWP/MSIX icons are discovered too.
            // When a GUID has running snapshots, narrow to them; otherwise retain all snapshots for that
            // GUID so downstream matching can disambiguate historical versions cleanly.
            var runningPaths = running.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var guidGroup in snapshots.Where(icon => icon.IconGuid != Guid.Empty).GroupBy(icon => icon.IconGuid))
            {
                if (ReadRegisteredBounds(0, 0, guidGroup.Key) is not { } bounds) continue;
                var runningIcons = guidGroup.Where(icon => runningPaths.Contains(icon.Path)).ToArray();
                var selected = runningIcons.Length > 0 ? runningIcons : guidGroup.ToArray();
                foreach (var icon in selected)
                {
                    locations.Add(new LocatedIcon(icon, bounds, 0, 0, ""));
                }
            }

            void RecordProcessWindowTitle(string executablePath, nint window)
            {
                var exeName = Path.GetFileName(executablePath);
                if (TrayArtworkMatchRules.IsMultiDocumentProcessName(exeName)) return;
                if (windowTitlesByPath.TryGetValue(executablePath, out var existing)
                    && existing.Count >= MaximumWindowTitlesPerProcessPath)
                {
                    return;
                }
                var title = ReadUsableWindowTitle(window);
                if (title.Length == 0) return;
                if (existing is null)
                {
                    windowTitlesByPath[executablePath] = [title];
                }
                else if (!existing.Contains(title, StringComparer.OrdinalIgnoreCase))
                {
                    existing.Add(title);
                }
            }

            void CheckOwner(nint window, bool topLevel)
            {
                Native.GetWindowThreadProcessId(window, out var pid);
                if (!running.TryGetValue(pid, out var path)) return;
                // GetWindowTextW sends synchronous WM_GETTEXT to our own windows.
                // A worker's hidden window may not pump messages while resolving an icon.
                var readTitle = readTitles && pid != Environment.ProcessId;
                if (readTitle && topLevel) RecordProcessWindowTitle(path, window);
                foreach (var icon in byPath[path])
                    if (icon.IconGuid == Guid.Empty && icon.Uid.HasValue) Locate(icon, window, pid, readTitle);
            }
            var topLevelComplete = Native.EnumWindows((window, _) => { CheckOwner(window, topLevel: true); return true; }, 0);
            var messagesComplete = Native.VisitMessageWindows(window =>
            {
                CheckOwner(window, topLevel: false);
                return true;
            });
            // Artwork may use partial metadata. Automatic activation needs an unambiguous owner.
            if (requireComplete && (!topLevelComplete || !messagesComplete)) locations.Clear();
        }
        finally { if (dpi != 0) SetThreadDpiAwarenessContext(dpi); }
        processWindowTitlesByPath = windowTitlesByPath;
        return locations;
    }

    internal static TrayActivationOwner? VerifyActivationOwner(TrayPanelEntry displayed, TrayEntry current)
    {
        if (displayed.ActivationOwner is not { } owner || displayed.Identity != current.Identity
            || displayed.Source != current.Source
            || ReadBounds(current) is not { } bounds
            || Native.GetWindowThreadProcessId(owner.Window, out var processId) == 0 || processId != owner.ProcessId)
        {
            return null;
        }

        if (IsClashVergeExecutable(owner.ExecutablePath))
        {
            if (!IsClashVergeTooltip(current.Name) || !IsClashVergeOwner(owner.Window, owner.IconId)
                || !IsCurrentUserProcess(owner)) return null;
        }
        else if (!string.IsNullOrWhiteSpace(current.Name))
        {
            return null;
        }

        var dpi = SetThreadDpiAwarenessContext(-4);
        try
        {
            return ReadRegisteredBounds(owner.Window, owner.IconId, Guid.Empty) is { } registered
                && MatchBounds(bounds, registered)
                && Native.GetWindowThreadProcessId(owner.Window, out processId) != 0 && processId == owner.ProcessId
                ? owner : null;
        }
        finally { if (dpi != 0) SetThreadDpiAwarenessContext(dpi); }
    }

    private static TrayActivationOwner? ResolveClashVergeOwner(TrayEntry entry, List<LocatedIcon> locations)
    {
        if (ReadBounds(entry) is not { } bounds) return null;
        var matches = locations.Where(icon => MatchBounds(bounds, icon.Bounds)).Distinct().Take(2).ToArray();
        return matches is [var match] && match.ProcessId != 0 && match.Icon.Uid is { } uid
            && IsClashVergeExecutable(match.Icon.Path) && IsClashVergeOwner(match.Owner, uid)
            ? new TrayActivationOwner(match.Owner, match.ProcessId, uid, match.Icon.Path) : null;
    }

    private static bool IsClashVergeOwner(nint window, uint id) =>
        window != 0 && id == 2 && Native.ClassName(window) == "tray_icon_app";

    internal static bool IsClashVergeExecutable(string path) =>
        Path.GetFileName(path).Equals("clash-verge.exe", StringComparison.OrdinalIgnoreCase);

    internal static bool IsClashVergeTooltip(string tooltip) =>
        FirstLine(tooltip).Trim() == $"{ClashVergeName} {ClashVergeVersion}";

    private static bool IsCurrentUserProcess(TrayActivationOwner owner)
    {
        try
        {
            using var process = OpenProcess(ProcessQueryLimitedInformation, false, owner.ProcessId);
            var path = new StringBuilder(32768);
            var length = (uint)path.Capacity;
            if (process.IsInvalid || !QueryFullProcessImageNameW(process, 0, path, ref length)
                || !string.Equals(path.ToString(), owner.ExecutablePath, StringComparison.OrdinalIgnoreCase)
                || !OpenProcessToken(process, TokenQuery, out var token)) return false;
            using (token)
            using (var caller = WindowsIdentity.GetCurrent())
            using (var target = new WindowsIdentity(token.DangerousGetHandle()))
                return caller.User is { } user && target.User is { } targetUser && user.Equals(targetUser);
        }
        catch (Exception exception) when (IsReadFailure(exception) || exception is System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    internal static Rect? ReadRegisteredBounds(nint owner, uint iconId, Guid iconGuid)
    {
        var id = new IconIdentifier { Size = (uint)Marshal.SizeOf<IconIdentifier>(), Owner = owner, Uid = iconId, Guid = iconGuid };
        return Shell_NotifyIconGetRect(ref id, out var rect) == 0 && rect.Right > rect.Left && rect.Bottom > rect.Top
            ? new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top) : null;
    }

    internal static Rect? ReadBounds(TrayEntry entry)
    {
        try
        {
            var bounds = entry.Element?.Current.BoundingRectangle ?? entry.Registration?.Bounds ?? Rect.Empty;
            return bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0 ? null : bounds;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { return null; }
    }

    // Explorer's accessibility and shell rectangles can differ by a few physical pixels
    // at mixed DPI or for Electron tray icons inset within the same overflow tile.
    private const double TrayBoundsTolerance = 4;
    internal static bool MatchBounds(Rect bounds, Rect registered) =>
        Math.Abs(registered.Left - bounds.Left) <= TrayBoundsTolerance
        && Math.Abs(registered.Top - bounds.Top) <= TrayBoundsTolerance
        && Math.Abs(registered.Right - bounds.Right) <= TrayBoundsTolerance
        && Math.Abs(registered.Bottom - bounds.Bottom) <= TrayBoundsTolerance;

    internal static Artwork? ResolveUnnamed(TrayEntry entry, List<LocatedIcon> locations,
        Func<Snapshot, (byte[] Bytes, string Digest)> readPng,
        HashSet<string>? taskbarClaimedRegistrationKeys, out LocatedIcon[] matchingLocations)
    {
        var overflowVisible = entry.Source == "existing-overflow"
            && TrayReader.IsVisibleOverflowWindow(entry.ExplorerProcessId);
        matchingLocations = MatchLocatedForEntry(entry, locations, allowVisibleOverflowGuidArtwork: overflowVisible);
        if (matchingLocations.Length == 0 && entry.Source == "existing-overflow" && !overflowVisible)
            matchingLocations = ResolveCachedOverflowMatches(entry, "", locations, taskbarClaimedRegistrationKeys);
        if (matchingLocations.Length == 0) return null;
        var first = matchingLocations[0];
        var icon = first.Icon;
        // Duplicate snapshots can describe the same live icon after an update.
        // A shared overflow rectangle alone cannot distinguish two registrations.
        if (matchingLocations.Any(item => item.RegistrationKey != first.RegistrationKey
            || !item.Icon.Path.Equals(icon.Path, StringComparison.OrdinalIgnoreCase))) return null;
        if (overflowVisible) RememberOverflowBindings(entry, "", matchingLocations);
        var metadata = TrayLocalAliases.ReadPeMetadata(icon.Path);
        var displayName = TrayArtworkMatchRules.ApplicationLabel(icon.Path, metadata.Product, metadata.Description);
        var app = TrayAppProfile.ForExecutable(icon.Path);
        var owner = matchingLocations is [var match] && match.Owner != 0 && match.ProcessId != 0
            && icon.Uid is { } uid && icon.Tooltip.Length == 0
            && app?.MainWindowClass is not null
            ? new TrayActivationOwner(match.Owner, match.ProcessId, uid, icon.Path) : null;
        var resolvedPid = owner?.ProcessId ?? (matchingLocations is [var onlyMatch] ? onlyMatch.ProcessId : 0u);
        var bytes = readPng(icon).Bytes;
        var image = IsOneDriveAccountName(icon.Application) ? CreateOneDriveArtwork()
            : ResolveLiveExecutableArtwork(resolvedPid, [icon.Path])
              ?? (bytes.Length > 0 ? Decode(bytes) : null)
              ?? ExtractApplicationIcon(icon.Path);
        return new Artwork(displayName, image, owner, resolvedPid, string.IsNullOrWhiteSpace(icon.Path) ? null : icon.Path);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconIdentifier { internal uint Size; internal nint Owner; internal uint Uid; internal Guid Guid; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenRect { internal int Left, Top, Right, Bottom; }
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int Shell_NotifyIconGetRect(ref IconIdentifier identifier, out ScreenRect location);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowExW(nint parent, nint after, string? className, string? title);
    internal static nint SetThreadDpiAwarenessContext(nint context) =>
        DockNativeMethods.SetThreadDpiAwarenessContext(context);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);

    private static int Match(string name, string firstLine, Snapshot snapshot, string? productName, string? fileDescription,
        IReadOnlyList<string>? aliases = null, IReadOnlyList<string>? windowTitles = null) =>
        TrayArtworkMatchRules.MatchLabel(name, firstLine, snapshot.Tooltip, snapshot.FirstLine,
            snapshot.Application, productName, fileDescription, aliases, windowTitles);

    private static string ReadUsableWindowTitle(nint window)
    {
        var buffer = new StringBuilder(256);
        var length = Interop.DockNativeMethods.GetWindowTextW(window, buffer, buffer.Capacity);
        if (length <= 0) return "";
        var raw = buffer.ToString();
        return TrayArtworkMatchRules.IsUsableProcessWindowTitle(raw) ? Normalize(FirstLine(raw)) : "";
    }

    private static string Normalize(string value) => TrayArtworkMatchRules.Normalize(value);
    private static string FirstLine(string value) => TrayArtworkMatchRules.FirstLine(value);
    private static string Product(string application) => TrayArtworkMatchRules.Product(application);

    private static bool IsOneDriveAccountName(string firstLine)
    {
        const string product = "OneDrive";
        if (firstLine.Equals(product, StringComparison.OrdinalIgnoreCase)) return true;
        if (!firstLine.StartsWith(product, StringComparison.OrdinalIgnoreCase)) return false;
        var account = firstLine[product.Length..].TrimStart();
        return account.Length > 1 && account[0] is '-' or '–' or '—'
            && !string.IsNullOrWhiteSpace(account[1..]);
    }

    private static BitmapSource CreateOneDriveArtwork()
    {
        // This cloud identifies the product; it does not describe account or sync status.
        var cloud = Geometry.Parse("M8,25 C4.7,25 2,22.5 2,19.4 C2,16.5 4.2,14 7,13.6 C7.3,9.8 10.5,7 14.3,7 C17.5,7 20.3,9 21.4,11.9 C22.2,11.6 23.1,11.4 24,11.4 C27.3,11.4 30,14.1 30,17.4 C30,21.6 27.3,25 23.4,25 Z");
        var brush = new LinearGradientBrush(Color.FromRgb(62, 165, 245), Color.FromRgb(17, 101, 202), new Point(0, 0), new Point(0.7, 1));
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.PushTransform(new ScaleTransform(2, 2));
            drawing.DrawGeometry(brush, null, cloud);
            drawing.Pop();
        }
        var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static string ResolvePath(string path)
    {
        if (path.StartsWith('{'))
        {
            var end = path.IndexOf('}');
            if (end > 0 && Guid.TryParse(path[..(end + 1)], out var folder))
            {
                nint buffer = 0;
                try
                {
                    if (SHGetKnownFolderPath(ref folder, 0, 0, out buffer) == 0 && buffer != 0)
                        path = Path.Combine(Marshal.PtrToStringUni(buffer)!, path[(end + 1)..].TrimStart('\\', '/'));
                }
                finally { if (buffer != 0) Marshal.FreeCoTaskMem(buffer); }
            }
        }
        return Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : path;
    }

    private static Dictionary<uint, string> ReadRunningProcesses(IReadOnlyList<Snapshot> snapshots)
    {
        var result = new Dictionary<uint, string>();
        var applications = snapshots.Select(snapshot => snapshot.Application).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var path = new StringBuilder(32768);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (!applications.Contains(Normalize(process.ProcessName))) continue;
                    var processId = (uint)process.Id;
                    using var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
                    var length = (uint)path.Capacity;
                    if (!handle.IsInvalid && QueryFullProcessImageNameW(handle, 0, path, ref length))
                        result[processId] = Path.GetFullPath(path.ToString());
                }
                catch (Exception exception) when (IsReadFailure(exception) || exception is System.ComponentModel.Win32Exception) { }
            }
        }
        return result;
    }

    private static BitmapSource? ResolveLiveExecutableArtwork(uint resolvedProcessId, IReadOnlyList<string> candidatePaths)
    {
        var preference = TrayArtworkMatchRules.ResolveLiveArtworkPreference(
            resolvedProcessId,
            unchecked((uint)Environment.ProcessId),
            Environment.ProcessPath,
            candidatePaths);
        switch (preference)
        {
            case LiveTrayArtworkPreference.CurrentAppBrand:
                return LoadOwnBrandArtwork();
            case LiveTrayArtworkPreference.ExecutableResource:
                var distinctPaths = candidatePaths
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                foreach (var path in distinctPaths)
                {
                    if (ExtractExecutableResourceIcon(path) is { } extracted)
                    {
                        return extracted;
                    }
                }
                return distinctPaths.Length > 0 && distinctPaths.All(TrayArtworkMatchRules.IsBingLanExecutablePath)
                    ? LoadOwnBrandArtwork()
                    : null;
            default:
                return null;
        }
    }

    private static BitmapSource? LoadOwnBrandArtwork()
    {
        var cached = Volatile.Read(ref _ownBrandArtwork);
        if (cached is not null) return cached;
        try
        {
            if (Application.Current is not null)
            {
                var resource = Application.GetResourceStream(
                    new Uri("pack://application:,,,/BingLan;component/Assets/Brand/BingLan.ico", UriKind.Absolute));
                if (resource is not null)
                {
                    using var stream = resource.Stream;
                    var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    var frame = decoder.Frames
                        .Where(item => item.PixelWidth is > 0 and <= MaximumDimension
                            && item.PixelHeight is > 0 and <= MaximumDimension)
                        .OrderBy(item => item.PixelWidth >= 64 ? item.PixelWidth - 64 : (64 - item.PixelWidth) * 4)
                        .ThenByDescending(item => item.PixelWidth)
                        .FirstOrDefault();
                    if (frame is not null)
                    {
                        var converted = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
                        var stride = converted.PixelWidth * 4;
                        var pixels = new byte[stride * converted.PixelHeight];
                        converted.CopyPixels(pixels, stride, 0);
                        var bitmap = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96,
                            PixelFormats.Pbgra32, null, pixels, stride);
                        bitmap.Freeze();
                        Volatile.Write(ref _ownBrandArtwork, bitmap);
                        return bitmap;
                    }
                }
            }
        }
        catch (Exception exception) when (IsReadFailure(exception) || exception is UriFormatException)
        {
        }

        if (Environment.ProcessPath is { Length: > 0 } currentPath
            && ExtractExecutableResourceIcon(currentPath) is { } extracted)
        {
            Volatile.Write(ref _ownBrandArtwork, extracted);
            return extracted;
        }
        return null;
    }

    private static BitmapSource? ExtractExecutableResourceIcon(string path)
    {
        if (!TrayLocalAliases.IsLocalFilePath(path) || !File.Exists(path)) return null;
        var large = new nint[1];
        try
        {
            if (ExtractIconExW(path, 0, large, null, 1) == 0 || large[0] == 0) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(large[0], System.Windows.Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(32, 32));
            if (!image.CanFreeze) return null;
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (IsReadFailure(exception)) { return null; }
        finally { if (large[0] != 0) DockNativeMethods.DestroyIcon(large[0]); }
    }

    internal static BitmapSource? ExtractApplicationIcon(string path)
    {
        // Packaged app executable resources commonly expose only a generic icon.
        // Their current-install tray snapshot remains preferable to that resource.
        if (path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) return null;
        var info = new ShellFileInfo();
        try
        {
            if (SHGetFileInfoW(path, 0, ref info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x100) == 0 || info.Icon == 0) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, System.Windows.Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(32, 32));
            if (!image.CanFreeze) return null;
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (IsReadFailure(exception)) { return null; }
        finally { if (info.Icon != 0) DockNativeMethods.DestroyIcon(info.Icon); }
    }

    private static byte[]? ReadSnapshot(RegistryKey key)
    {
        uint size = 0;
        if (RegQueryValueExW(key.Handle, "IconSnapshot", 0, out var kind, null, ref size) != 0
            || kind != 3 || size < 24 || size > MaximumSnapshotBytes) return null;
        var bytes = new byte[size];
        if (RegQueryValueExW(key.Handle, "IconSnapshot", 0, out kind, bytes, ref size) != 0 || kind != 3 || size != bytes.Length) return null;
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!bytes.AsSpan(0, 8).SequenceEqual(signature) || !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return null;
        var width = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20, 4));
        return width is > 0 and <= MaximumDimension && height is > 0 and <= MaximumDimension ? bytes : null;
    }

    private static BitmapSource? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count != 1) return null;
            var image = decoder.Frames[0];
            if (image.PixelWidth is <= 0 or > MaximumDimension || image.PixelHeight is <= 0 or > MaximumDimension || !image.CanFreeze) return null;
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (IsReadFailure(exception)) { return null; }
    }

    private static bool IsReadFailure(Exception exception) => exception is IOException or UnauthorizedAccessException
        or SecurityException or ArgumentException or InvalidOperationException or NotSupportedException or COMException or FormatException;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, string valueName,
        nint reserved, out uint type, byte[]? data, ref uint dataSize);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, nint token, out nint path);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint SHGetFileInfoW(string path, uint attributes, ref ShellFileInfo info, uint size, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ExtractIconExW(string fileName, int iconIndex, nint[]? largeIcons, nint[]? smallIcons, uint iconCount);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        internal nint Icon;
        internal int IconIndex;
        internal uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] internal string TypeName;
    }
}
