using System.Buffers.Binary;
using System.Collections.Concurrent;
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
    private const int MaximumMetadataCacheEntries = 256;
    private static readonly ConcurrentDictionary<string, (string Product, string Description)> FileMetadataCache = new(StringComparer.OrdinalIgnoreCase);
    private sealed record Snapshot(string SubKeyName, string Tooltip, string FirstLine, string Application, string Path, uint? Uid, Guid IconGuid);
    private sealed record LocatedIcon(Snapshot Icon, Rect Bounds, nint Owner, uint ProcessId)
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
    internal sealed record LoadResult(IReadOnlyDictionary<string, Artwork> Artworks, string[] UnmatchedRegisteredKeys);

    internal static IReadOnlyDictionary<string, Artwork> Load(IReadOnlyList<TrayEntry> entries) =>
        LoadWithDiagnostics(entries).Artworks;

    internal static LoadResult LoadWithDiagnostics(IReadOnlyList<TrayEntry> entries)
    {
        var result = new Dictionary<string, Artwork>(StringComparer.Ordinal);
        var unmatchedRegistered = Array.Empty<string>();
        try
        {
            var snapshots = ReadSnapshots();
            var running = ReadRunningProcesses(snapshots);
            var runningPaths = running.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var located = LocateRegisteredIcons(snapshots, running);
            if (entries.Count == 0)
            {
                unmatchedRegistered = located.Select(item => item.RegistrationKey)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                return new LoadResult(result, unmatchedRegistered);
            }

            var locatedPaths = located.Select(item => item.Icon.Path)
                .Where(path => path.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var matchedRegistrationKeys = new HashSet<string>(StringComparer.Ordinal);
            var matchedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pngCache = new Dictionary<string, (byte[] Bytes, string Digest)>(StringComparer.Ordinal);
            var totalBytes = 0;

            using var notifyRoot = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", writable: false);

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

            (string Product, string Description) ReadMetadata(string path)
            {
                if (path.Length == 0) return ("", "");
                if (FileMetadataCache.TryGetValue(path, out var cached)) return cached;
                if (!runningPaths.Contains(path) && !locatedPaths.Contains(path)) return ("", "");
                try
                {
                    var info = FileVersionInfo.GetVersionInfo(path);
                    var metadata = (info.ProductName?.Trim() ?? "", info.FileDescription?.Trim() ?? "");
                    if (FileMetadataCache.Count >= MaximumMetadataCacheEntries) FileMetadataCache.Clear();
                    FileMetadataCache[path] = metadata;
                    return metadata;
                }
                catch (Exception exception) when (IsReadFailure(exception) || exception is System.ComponentModel.Win32Exception)
                {
                    return ("", "");
                }
            }

            BitmapSource? ResolveImageFromSnapshots(IReadOnlyList<Snapshot> candidates)
            {
                if (candidates.Count == 0) return null;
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
                            .Where(path => path.Length > 0 && Path.IsPathFullyQualified(path) && File.Exists(path))
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    }
                    if (candidatePaths.Length == 1 && ExtractApplicationIcon(candidatePaths[0]) is { } extracted)
                    {
                        return extracted;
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
                }
                return null;
            }

            foreach (var entry in entries)
            {
                if (entry.Name.Length > 4096) continue;
                var name = Normalize(entry.Name);
                if (name.Length == 0)
                {
                    if (ResolveUnnamed(entry, located, ReadPng, out var matchedUnnamed) is { } resolved)
                    {
                        result[entry.Key] = resolved;
                        foreach (var item in matchedUnnamed)
                        {
                            matchedRegistrationKeys.Add(item.RegistrationKey);
                            if (item.Icon.Path.Length > 0) matchedPaths.Add(item.Icon.Path);
                        }
                    }
                    continue;
                }
                var owner = IsClashVergeTooltip(entry.Name) ? ResolveClashVergeOwner(entry, located) : null;
                if (owner is not null) result[entry.Key] = new Artwork(entry.Name, null, owner);
                var directMatches = MatchLocatedForEntry(entry, located);
                var (resolvedPid, resolvedExecutable) = ResolveUniqueOwnerIdentity(entry, directMatches, owner);
                var firstLine = Normalize(FirstLine(entry.Name));
                if (IsOneDriveAccountName(firstLine))
                {
                    result[entry.Key] = new Artwork(entry.Name, CreateOneDriveArtwork(), owner, resolvedPid, resolvedExecutable);
                    foreach (var item in located.Where(item => Product(item.Icon.Application).Equals("OneDrive", StringComparison.OrdinalIgnoreCase)))
                        matchedRegistrationKeys.Add(item.RegistrationKey);
                    continue;
                }

                // Prefer direct registration/bounds match for live taskbar tiles before falling back to tooltip text.
                if (directMatches.Length > 0)
                {
                    foreach (var item in directMatches)
                    {
                        matchedRegistrationKeys.Add(item.RegistrationKey);
                        if (item.Icon.Path.Length > 0) matchedPaths.Add(item.Icon.Path);
                    }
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
                        if (ResolveImageFromSnapshots(directMatches.Select(item => item.Icon).ToArray()) is { } directImage)
                        {
                            result[entry.Key] = new Artwork(entry.Name, directImage, owner, resolvedPid, resolvedExecutable);
                            continue;
                        }
                    }
                }

                var matches = snapshots
                    .Where(snapshot => snapshot.Path.Length > 0 || snapshot.Tooltip.Length > 0)
                    .Select(snapshot =>
                    {
                        var meta = ReadMetadata(snapshot.Path);
                        return (Snapshot: snapshot, Score: Match(name, firstLine, snapshot, meta.Product, meta.Description));
                    })
                    .Where(match => match.Score > 0).ToArray();
                if (matches.Length == 0)
                {
                    if (resolvedPid != 0)
                    {
                        result[entry.Key] = new Artwork(entry.Name, null, owner, resolvedPid, resolvedExecutable);
                    }
                    continue;
                }
                var bestScore = matches.Max(match => match.Score);
                var best = matches.Where(match => match.Score == bestScore).Select(match => match.Snapshot).ToArray();
                var liveLocatedBest = best.Where(snapshot => locatedPaths.Contains(snapshot.Path)).ToArray();
                if (liveLocatedBest.Length > 0) best = liveLocatedBest;
                else
                {
                    var liveRunningBest = best.Where(snapshot => runningPaths.Contains(snapshot.Path)).ToArray();
                    if (liveRunningBest.Length > 0) best = liveRunningBest;
                }

                var products = best.Select(snapshot => Product(snapshot.Application))
                    .Where(product => product.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                // OneDrive snapshots contain historical sync/account state, not neutral artwork.
                if (products.Any(product => product.Equals("OneDrive", StringComparison.OrdinalIgnoreCase))) continue;
                if (products.Length == 1)
                {
                    var current = matches.Select(match => match.Snapshot).Where(snapshot =>
                        Product(snapshot.Application).Equals(products[0], StringComparison.OrdinalIgnoreCase)
                        && runningPaths.Contains(snapshot.Path)).ToArray();
                    if (current.Length > 0)
                    {
                        var currentBest = best.Where(snapshot => runningPaths.Contains(snapshot.Path)).ToArray();
                        best = currentBest.Length > 0 ? currentBest : current;
                    }
                }

                foreach (var snapshot in best)
                    if (snapshot.Path.Length > 0) matchedPaths.Add(snapshot.Path);

                if (ResolveImageFromSnapshots(best) is { } image)
                {
                    var pathFallback = resolvedExecutable ?? best.Select(snapshot => snapshot.Path).FirstOrDefault(path => path.Length > 0);
                    result[entry.Key] = new Artwork(entry.Name, image, owner, resolvedPid, pathFallback);
                }
                else if (resolvedPid != 0)
                {
                    result[entry.Key] = new Artwork(entry.Name, null, owner, resolvedPid, resolvedExecutable);
                }
            }

            unmatchedRegistered = located
                .Where(item => !matchedRegistrationKeys.Contains(item.RegistrationKey)
                    && (item.Icon.Path.Length == 0 || !matchedPaths.Contains(item.Icon.Path)))
                .Select(item => item.RegistrationKey)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (IsReadFailure(exception)) { }
        return new LoadResult(result, unmatchedRegistered);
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

    internal static bool VerifyEntryBelongsToProcesses(TrayEntry entry, IReadOnlySet<uint> targetProcessIds)
    {
        if (targetProcessIds.Count == 0) return false;
        if (entry.Registration is { ProcessId: > 0 } registered)
        {
            return targetProcessIds.Contains(registered.ProcessId);
        }
        try
        {
            var snapshots = ReadSnapshots();
            var running = ReadRunningProcesses(snapshots);
            var located = LocateRegisteredIcons(snapshots, running);
            var matches = MatchLocatedForEntry(entry, located);
            var (pid, _) = ResolveUniqueOwnerIdentity(entry, matches, owner: null);
            return pid != 0 && targetProcessIds.Contains(pid);
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            return false;
        }
    }

    private static LocatedIcon[] MatchLocatedForEntry(TrayEntry entry, List<LocatedIcon> located)
    {
        if (located.Count == 0) return [];
        if (entry.Registration is { } reg)
        {
            var exact = located.Where(item =>
                (reg.IconGuid != Guid.Empty && item.Icon.IconGuid == reg.IconGuid)
                || (reg.Owner != 0 && item.Owner == reg.Owner && item.ProcessId == reg.ProcessId
                    && item.Icon.Uid == reg.IconId)).ToArray();
            if (exact.Length > 0) return exact;
        }
        if (ReadBounds(entry) is not { } bounds) return [];
        var byBounds = located.Where(item => MatchBounds(bounds, item.Bounds)).ToArray();
        if (entry.Source == "taskbar") return byBounds;
        // For overflow icons, require every matching live registration at this rectangle to
        // have a known non-zero PID belonging to the same single process (no unknown GUID
        // entries sharing a collapsed chevron rectangle).
        if (byBounds.Length == 0 || byBounds.Any(item => item.ProcessId == 0)) return [];
        var distinctPids = byBounds.Select(item => item.ProcessId).Distinct().Take(2).ToArray();
        return distinctPids.Length == 1 ? byBounds : [];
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
            var locations = LocateRegisteredIcons(snapshots, running);
            var named = tooltip.Length == 0 ? [] : locations.Where(icon => icon.Icon.Tooltip == tooltip).ToArray();
            // Only a live taskbar tile has its own registered rectangle.
            var candidates = named;
            if (candidates.Length == 0 && entry.Source == "taskbar" && ReadBounds(entry) is { } bounds)
                candidates = locations.Where(icon => MatchBounds(bounds, icon.Bounds)).ToArray();
            if (candidates.Length == 0 && entry.Source == "existing-overflow" && tooltip.Length != 0)
            {
                // Exact labels and product matches take priority over localized status suffixes.
                // Dispatch still uses the UIA item; menu placement requires one live registration.
                var firstLine = Normalize(FirstLine(entry.Name));
                candidates = locations.Where(icon => Match(tooltip, firstLine, icon.Icon, null, null) > 0).ToArray();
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
                    Guid.TryParse(key.GetValue("IconGuid") as string, out var guid) ? guid : Guid.Empty));
            }
            catch (Exception exception) when (IsReadFailure(exception)) { }
        }
        return result;
    }

    private static List<LocatedIcon> LocateRegisteredIcons(
        IReadOnlyList<Snapshot> snapshots, Dictionary<uint, string> running)
    {
        var locations = new List<LocatedIcon>();
        var byPath = snapshots.ToLookup(icon => icon.Path, StringComparer.OrdinalIgnoreCase);
        var dpi = SetThreadDpiAwarenessContext(-4); // UI Automation supplies physical screen coordinates.
        try
        {
            void Locate(Snapshot icon, nint owner, uint processId)
            {
                if (ReadRegisteredBounds(owner, icon.Uid.GetValueOrDefault(), icon.IconGuid) is { } bounds)
                    locations.Add(new LocatedIcon(icon, bounds, owner, processId));
            }
            foreach (var path in running.Values.Distinct(StringComparer.OrdinalIgnoreCase))
                foreach (var icon in byPath[path])
                    if (icon.IconGuid != Guid.Empty) Locate(icon, 0, 0);

            void CheckOwner(nint window)
            {
                Native.GetWindowThreadProcessId(window, out var pid);
                if (!running.TryGetValue(pid, out var path)) return;
                foreach (var icon in byPath[path])
                    if (icon.IconGuid == Guid.Empty && icon.Uid.HasValue) Locate(icon, window, pid);
            }
            Native.EnumWindows((window, _) => { CheckOwner(window); return true; }, 0);
            // Some applications register a message-only window as the tray callback owner.
            nint message = 0;
            for (var count = 0; count < 4096; count++)
            {
                message = FindWindowExW(-3, message, null, null);
                if (message == 0) break;
                CheckOwner(message);
            }
        }
        finally { if (dpi != 0) SetThreadDpiAwarenessContext(dpi); }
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

    // Explorer's accessibility and shell rectangles can differ by a physical pixel at mixed DPI.
    internal static bool MatchBounds(Rect bounds, Rect registered) => Math.Abs(registered.Left - bounds.Left) <= 2
        && Math.Abs(registered.Top - bounds.Top) <= 2 && Math.Abs(registered.Right - bounds.Right) <= 2
        && Math.Abs(registered.Bottom - bounds.Bottom) <= 2;

    private static Artwork? ResolveUnnamed(TrayEntry entry, List<LocatedIcon> locations,
        Func<Snapshot, (byte[] Bytes, string Digest)> readPng, out LocatedIcon[] matchingLocations)
    {
        matchingLocations = [];
        if (ReadBounds(entry) is not { } bounds) return null;
        matchingLocations = locations.Where(item => MatchBounds(bounds, item.Bounds)).Distinct().ToArray();
        var matches = matchingLocations.Select(item => item.Icon).Distinct().ToArray();
        if (matches.Length != 1) return null;
        var icon = matches[0];
        string? displayName = null;
        try { displayName = FileVersionInfo.GetVersionInfo(icon.Path).ProductName?.Trim(); }
        catch (Exception ex) when (IsReadFailure(ex) || ex is System.ComponentModel.Win32Exception) { }
        if (string.IsNullOrWhiteSpace(displayName)) displayName = icon.Application;
        if (displayName.Equals("Feishu", StringComparison.OrdinalIgnoreCase)) displayName = "飞书";
        var bytes = readPng(icon).Bytes;
        var image = IsOneDriveAccountName(icon.Application) ? CreateOneDriveArtwork()
            : (bytes.Length > 0 ? Decode(bytes) : null) ?? ExtractApplicationIcon(icon.Path);
        var owner = matchingLocations is [var match] && match.Owner != 0 && match.ProcessId != 0
            && icon.Uid is { } uid && icon.Tooltip.Length == 0
            && icon.Application.Equals("Feishu", StringComparison.OrdinalIgnoreCase)
            ? new TrayActivationOwner(match.Owner, match.ProcessId, uid, icon.Path) : null;
        var resolvedPid = owner?.ProcessId ?? (matchingLocations is [var onlyMatch] ? onlyMatch.ProcessId : 0u);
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
    [DllImport("user32.dll")]
    internal static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);

    private static int Match(string name, string firstLine, Snapshot snapshot, string? productName, string? fileDescription) =>
        TrayArtworkMatchRules.MatchLabel(name, firstLine, snapshot.Tooltip, snapshot.FirstLine,
            snapshot.Application, productName, fileDescription);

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

    private static BitmapSource? ExtractApplicationIcon(string path)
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
        finally { if (info.Icon != 0) DestroyIcon(info.Icon); }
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
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);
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
