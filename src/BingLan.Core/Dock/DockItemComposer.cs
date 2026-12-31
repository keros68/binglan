using System.Security.Cryptography;
using System.Text;
using BingLan.Core.Models;

namespace BingLan.Core.Dock;

public enum DockItemState
{
    Pinned,
    Running,
    Active
}

public sealed record DockItem(
    string Key,
    string DisplayName,
    DockPinnedApp? Pinned,
    WindowGroup? Group)
{
    public DockPinnedApp? TrayApp { get; init; }
    public string? RunningTrayPath { get; init; }
    public bool IsRunningInBackground { get; init; }
    public bool IsInRunningSection { get; init; } = Pinned is null;
    public bool IsPinned => Pinned is not null;
    public bool IsRunning => Group is not null || IsRunningInBackground || TrayApp is not null;
    public DockPinnedApp? LaunchTarget => Pinned ?? TrayApp;

    // Only use a shared process registration for artwork. Window grouping and activation
    // keep their own ID, even when it has no entry in the Windows apps folder.
    public string? FallbackIconAppUserModelId
    {
        get
        {
            if (Group?.Windows is not { Count: > 0 } windows
                || windows[0].ProcessAppUserModelId is not { Length: > 0 } id
                || id.Equals(LaunchTarget?.AppUserModelId ?? windows[0].AppUserModelId, StringComparison.OrdinalIgnoreCase))
                return null;

            for (var i = 1; i < windows.Count; i++)
                if (!id.Equals(windows[i].ProcessAppUserModelId, StringComparison.OrdinalIgnoreCase)) return null;
            return id;
        }
    }

    public string RunningOrderKey
    {
        get
        {
            // Tray-only entries know the executable path and may have no window app ID.
            var trayExecutable = Group?.Key.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase) == true
                ? Group.Windows.Select(window => window.ExecutablePath)
                    .FirstOrDefault(TrayAppRevealRules.PreventsRelaunchWhenRunning)
                : null;
            return trayExecutable is null ? Key : $"exe:{WindowGrouping.NormalizeExecutablePath(trayExecutable)}";
        }
    }
    public int WindowCount => Group?.Windows.Count ?? 0;
    public bool HasMultipleWindows => WindowCount > 1;
    public bool IsActive => Group?.Windows.Any(window => window.IsForeground) ?? false;

    public DockItemState State =>
        IsActive
            ? DockItemState.Active
            : IsRunning
                ? DockItemState.Running
                : DockItemState.Pinned;
}

public readonly record struct RunningAppProcess(string? ExecutablePath, string? AppUserModelId);

public static class DockItemComposer
{
    public static IReadOnlyList<DockItem> Compose(
        IReadOnlyList<DockPinnedApp> pinnedApps,
        IReadOnlyList<WindowGroup> runningGroups,
        IReadOnlyList<DockPinnedApp>? hiddenApps = null,
        IReadOnlySet<DockBackgroundPinMatch>? backgroundMatches = null,
        IReadOnlyCollection<string>? runningTrayExecutables = null,
        IReadOnlyList<string>? previousRunningOrder = null,
        bool showRunningPinsSeparately = false)
    {
        ArgumentNullException.ThrowIfNull(pinnedApps);
        ArgumentNullException.ThrowIfNull(runningGroups);

        var allGroups = runningGroups;
        var items = new List<DockItem>();
        var matchedGroups = new HashSet<WindowGroup>();
        var pinnedGroups = new WindowGroup?[pinnedApps.Count];
        // Reserve every exact identity before offering executable and launcher fallbacks.
        // Pinned apps match against all running groups first so stale hidden entries never
        // drop a pinned app's windows and turn clicks into duplicate launches.
        MatchPins(DockPinRules.MatchesExactIdentity);
        MatchPins(DockPinRules.Matches);
        MatchPins(DockPinRules.MatchesLauncherStub);

        for (var index = 0; index < pinnedApps.Count; index++)
        {
            var pinned = pinnedApps[index];
            if (pinnedGroups[index] is { } group)
            {
                items.Add(new DockItem(group.Key, pinned.DisplayName, pinned, group));
            }
            else
            {
                items.Add(new DockItem(DockPinRules.IdentityKey(pinned), pinned.DisplayName, pinned, null));
            }
        }

        var runningItems = new List<DockItem>();
        foreach (var group in runningGroups)
        {
            if (matchedGroups.Contains(group))
            {
                continue;
            }
            if (hiddenApps is { Count: > 0 }
                && hiddenApps.Any(hidden => DockPinRules.Matches(hidden, group) || DockPinRules.MatchesLauncherStub(hidden, group)))
            {
                continue;
            }
            runningItems.Add(new DockItem(group.Key, group.DisplayName, null, group));
        }

        var trayApps = new Dictionary<string, DockPinnedApp>(StringComparer.OrdinalIgnoreCase);
        if (runningTrayExecutables is { Count: > 0 })
        {
            var visiblePaths = allGroups.SelectMany(group => group.Windows)
                .Where(window => TrayAppRevealRules.PreventsRelaunchWhenRunning(window.ExecutablePath))
                .Select(window => window.ExecutablePath!)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var path in runningTrayExecutables)
            {
                if (TrayAppRevealRules.PreventsRelaunchWhenRunning(path)
                    && DockPinRules.CreateFromExecutable(path) is { ExecutablePath: { } executable } app
                    && !visiblePaths.Any(visible => TrayAppProfile.SameInstallation(visible, executable)))
                {
                    trayApps.TryAdd(executable, app);
                }
            }
        }

        var trayOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (backgroundMatches is { Count: > 0 })
        {
            var verifiedKeys = DockBackgroundPinMatcher.VerifyMatches(items, allGroups, backgroundMatches);
            if (trayApps.Count > 0)
            {
                // A process AUMID takes precedence over a path-only match for the same
                // tray executable, such as when the snapshot also includes its helpers.
                var identifiedPaths = backgroundMatches
                    .Where(match => match.ProcessExecutable is null
                        && verifiedKeys.Contains(match.PinKey))
                    .Select(match => match.IdentityExecutablePath)
                    .OfType<string>()
                    .Where(trayApps.ContainsKey)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (identifiedPaths.Count > 0)
                {
                    var distinctMatches = backgroundMatches
                        .Where(match => match.ProcessExecutable is not { } path || !identifiedPaths.Contains(path))
                        .ToHashSet();
                    if (distinctMatches.Count != backgroundMatches.Count)
                    {
                        backgroundMatches = distinctMatches;
                        verifiedKeys = DockBackgroundPinMatcher.VerifyMatches(items, allGroups, backgroundMatches);
                    }
                }

                foreach (var match in backgroundMatches)
                {
                    if (verifiedKeys.Contains(match.PinKey)
                        && (match.ProcessExecutable ?? match.IdentityExecutablePath) is { } path)
                    {
                        if (trayApps.Remove(path))
                            trayOwners[match.PinKey] = path;
                    }
                }
            }

            for (var index = 0; index < pinnedApps.Count; index++)
            {
                var item = items[index];
                if (item.Group is null && verifiedKeys.Contains(item.Key))
                {
                    items[index] = item with
                    {
                        IsRunningInBackground = true,
                        RunningTrayPath = trayOwners.GetValueOrDefault(item.Key)
                    };
                }
            }
        }

        foreach (var (executable, app) in trayApps)
        {
            if (trayOwners.Values.Any(path => TrayAppProfile.SameInstallation(path, executable))) continue;
            var key = DockPinRules.IdentityKey(app);
            trayOwners[key] = executable;
            var exactOwner = items.FindIndex(item => item.Pinned is { } pin
                && StringComparer.OrdinalIgnoreCase.Equals(DockPinRules.IdentityKey(pin), key));
            if (exactOwner < 0)
                exactOwner = items.FindIndex(item => item.Pinned is { } pin
                    && string.IsNullOrWhiteSpace(pin.AppUserModelId)
                    && TrayAppProfile.SameInstallation(pin.ExecutablePath, executable));
            if (exactOwner >= 0)
            {
                var item = items[exactOwner];
                if (item.Group is null)
                {
                    items[exactOwner] = item with { IsRunningInBackground = true };
                }
            }
            else if (hiddenApps?.Any(hidden => TrayAppProfile.SameInstallation(hidden.ExecutablePath, executable)) != true)
            {
                app.DisplayName = AppDisplayNameRules.Normalize(app.DisplayName, executable) ?? app.DisplayName;
                runningItems.Add(new DockItem(key, app.DisplayName, null, null)
                {
                    TrayApp = app,
                    IsRunningInBackground = true
                });
            }
        }

        if (showRunningPinsSeparately)
        {
            runningItems.InsertRange(0, items.Where(item => item.IsRunning)
                .Select(item => item with { IsInRunningSection = true }));
            items.RemoveAll(item => item.IsRunning);
        }

        items.AddRange(previousRunningOrder is { Count: > 0 }
            ? WindowGrouping.OrderByFirstSeen(runningItems, previousRunningOrder, item => item.RunningOrderKey)
            : runningItems);
        return items;

        void MatchPins(Func<DockPinnedApp, WindowGroup, bool> matches)
        {
            for (var index = 0; index < pinnedApps.Count; index++)
            {
                if (pinnedGroups[index] is not null)
                {
                    continue;
                }

                var pinned = pinnedApps[index];
                var group = runningGroups.FirstOrDefault(candidate =>
                    !matchedGroups.Contains(candidate) && matches(pinned, candidate));
                if (group is not null)
                {
                    matchedGroups.Add(group);
                    pinnedGroups[index] = group;
                }
            }
        }
    }
}

public static class DockPinRules
{
    private const string ComputerParsingName = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    private const string RecycleBinParsingName = "::{645FF040-5081-101B-9F08-00AA002F954E}";

    // Apps whose UI windows belong to a helper exe below the main exe's folder, keyed by
    // the main exe's file name.
    private static readonly Dictionary<string, string> WindowHostExecutableNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["steam.exe"] = "steamwebhelper.exe"
        };

    /// <summary>
    /// The program to start for a window host that cannot open the app on its own
    /// (<c>Steam\bin\cef\cef.win64\steamwebhelper.exe</c> gives <c>Steam\steam.exe</c>),
    /// or null when the path is not such a host.
    /// </summary>
    public static string? ResolveWindowHostLauncher(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)
            || !string.Equals(Path.GetFileName(executablePath), "steamwebhelper.exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var cef = Path.GetDirectoryName(Path.GetDirectoryName(executablePath));
        var bin = Path.GetDirectoryName(cef);
        return string.Equals(Path.GetFileName(cef), "cef", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFileName(bin), "bin", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(bin) is { Length: > 0 } root
                ? Path.Combine(root, "steam.exe")
                : null;
    }

    /// <summary>
    /// The main program whose second launch opens the running app's window. Steam's tray
    /// icon ignores the single click that the tray panel can send.
    /// </summary>
    public static string? ResolveTrayRelaunchExecutable(string? iconExecutablePath) =>
        string.Equals(Path.GetFileName(iconExecutablePath), "steam.exe", StringComparison.OrdinalIgnoreCase)
            ? iconExecutablePath
            : ResolveWindowHostLauncher(iconExecutablePath);

    private static void UseWindowHostLauncher(DockPinnedApp app)
    {
        if (ResolveWindowHostLauncher(app.ExecutablePath) is not { } launcher)
        {
            return;
        }

        app.ExecutablePath = launcher;
        app.WorkingDirectory = null;
        // Keep a name the user chose, but not the helper's own.
        if (app.DisplayName?.Contains("webhelper", StringComparison.OrdinalIgnoreCase) == true)
        {
            app.DisplayName = "Steam";
        }
    }

    public static DockPinnedApp Copy(DockPinnedApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return new DockPinnedApp
        {
            DisplayName = app.DisplayName,
            ExecutablePath = app.ExecutablePath,
            AppUserModelId = app.AppUserModelId,
            TargetPath = app.TargetPath,
            Arguments = app.Arguments,
            WorkingDirectory = app.WorkingDirectory,
            IconFile = app.IconFile,
            ExtensionData = app.ExtensionData is null
                ? null
                : new Dictionary<string, System.Text.Json.JsonElement>(app.ExtensionData)
        };
    }

    public static string IdentityKey(DockPinnedApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!string.IsNullOrWhiteSpace(app.AppUserModelId))
        {
            return $"aumid:{app.AppUserModelId.Trim()}";
        }

        if (!string.IsNullOrWhiteSpace(app.ExecutablePath))
        {
            var normalized = WindowGrouping.NormalizeExecutablePath(app.ExecutablePath);
            if (IsWpsLauncher(normalized))
            {
                var component = WpsLaunchIdentity(app.Arguments);
                return component == "wps.exe" ? $"exe:{normalized}" : $"wps:{normalized}:{component}";
            }
            if (DockQuitRules.IsBrowserWebApp(normalized, null, app.Arguments))
            {
                var host = DockQuitRules.NormalizeBrowserHostExecutable(normalized);
                if (DockQuitRules.TryExtractBrowserWebAppId(null, app.Arguments) is { Length: > 0 } webId)
                {
                    return $"webapp:{host}:{webId}";
                }
                return $"webapp-arg:{host}:{app.Arguments?.Trim()}";
            }
            return $"exe:{normalized}";
        }

        return string.IsNullOrWhiteSpace(app.TargetPath)
            ? string.Empty
            : $"path:{NormalizeTargetPath(app.TargetPath)}";
    }

    /// <summary>
    /// Whether two entries describe the same app even when one carries an app model ID and
    /// the other only its executable path or launcher stub. Two distinct app model IDs never
    /// match, and browser web apps stay isolated from their host browser.
    /// </summary>
    public static bool SameApp(DockPinnedApp first, DockPinnedApp second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        var firstKey = IdentityKey(first);
        var secondKey = IdentityKey(second);
        if (firstKey.Length > 0 && string.Equals(firstKey, secondKey, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var firstHasAumid = !string.IsNullOrWhiteSpace(first.AppUserModelId);
        var secondHasAumid = !string.IsNullOrWhiteSpace(second.AppUserModelId);
        if (firstHasAumid && secondHasAumid)
        {
            return string.Equals(
                first.AppUserModelId!.Trim(),
                second.AppUserModelId!.Trim(),
                StringComparison.OrdinalIgnoreCase);
        }

        if (string.IsNullOrWhiteSpace(first.ExecutablePath)
            || string.IsNullOrWhiteSpace(second.ExecutablePath))
        {
            return false;
        }

        var firstPath = WindowGrouping.NormalizeExecutablePath(first.ExecutablePath);
        var secondPath = WindowGrouping.NormalizeExecutablePath(second.ExecutablePath);
        var firstIsWebApp = DockQuitRules.IsBrowserWebApp(firstPath, first.AppUserModelId, first.Arguments);
        var secondIsWebApp = DockQuitRules.IsBrowserWebApp(secondPath, second.AppUserModelId, second.Arguments);
        if (firstIsWebApp != secondIsWebApp)
        {
            return false;
        }

        if (firstIsWebApp)
        {
            var firstHost = DockQuitRules.NormalizeBrowserHostExecutable(firstPath);
            var secondHost = DockQuitRules.NormalizeBrowserHostExecutable(secondPath);
            if (!string.Equals(firstHost, secondHost, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            var firstWebId = DockQuitRules.TryExtractBrowserWebAppId(first.AppUserModelId, first.Arguments);
            var secondWebId = DockQuitRules.TryExtractBrowserWebAppId(second.AppUserModelId, second.Arguments);
            if (!string.IsNullOrWhiteSpace(firstWebId) || !string.IsNullOrWhiteSpace(secondWebId))
            {
                return !string.IsNullOrWhiteSpace(firstWebId)
                    && string.Equals(firstWebId, secondWebId, StringComparison.OrdinalIgnoreCase);
            }
            return !firstHasAumid
                && !secondHasAumid
                && !string.IsNullOrWhiteSpace(first.Arguments)
                && string.Equals(first.Arguments.Trim(), second.Arguments?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        if (string.Equals(firstPath, secondPath, StringComparison.OrdinalIgnoreCase))
        {
            return !IsWpsLauncher(firstPath) || WpsLaunchIdentity(first.Arguments) == WpsLaunchIdentity(second.Arguments);
        }

        return (!firstHasAumid && MatchesLauncherTarget(first, firstPath, secondPath))
            || (!secondHasAumid && MatchesLauncherTarget(second, secondPath, firstPath));

        static bool MatchesLauncherTarget(DockPinnedApp stubPin, string stubPath, string targetExecutable)
        {
            var squirrelTarget = DockQuitRules.ExtractSquirrelStartExecutable(stubPin);
            return squirrelTarget is null
                ? DockQuitRules.IsSubfolderStubPair(stubPath, targetExecutable)
                    || IsKnownWindowHostPair(stubPath, targetExecutable, stubPin.Arguments)
                : Path.GetDirectoryName(stubPath) is { Length: > 0 } directory
                    && DockQuitRules.MatchesSquirrelTarget(directory, squirrelTarget, targetExecutable);
        }
    }

    /// <summary>Whether the pin opens a folder, file or system place.</summary>
    public static bool IsPathPin(DockPinnedApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return string.IsNullOrWhiteSpace(app.AppUserModelId)
            && string.IsNullOrWhiteSpace(app.ExecutablePath)
            && !string.IsNullOrWhiteSpace(app.TargetPath);
    }

    /// <summary>A pin for a folder or file, named after it, or null for an empty path.</summary>
    public static DockPinnedApp? CreateFromPath(string path, string? displayName = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var normalized = NormalizeTargetPath(path);
        var name = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileName(normalized) : displayName.Trim();
        return new DockPinnedApp
        {
            DisplayName = string.IsNullOrWhiteSpace(name) ? normalized : name,
            TargetPath = normalized
        };
    }

    public static DockPinnedApp? CreateFromSystemPlace(string? path) => NormalizeSystemPlace(path) switch
    {
        QuickPlaceRules.ComputerTarget => CreateFromPath(QuickPlaceRules.ComputerTarget, "此电脑"),
        QuickPlaceRules.RecycleBinTarget => CreateFromPath(QuickPlaceRules.RecycleBinTarget, "回收站"),
        _ => null
    };

    public static bool IsSystemPlace(string? path) => NormalizeSystemPlace(path) is not null;

    public static bool IsRecycleBinPin(DockPinnedApp app) => IsPathPin(app)
        && NormalizeSystemPlace(app.TargetPath) == QuickPlaceRules.RecycleBinTarget
        && string.IsNullOrWhiteSpace(app.Arguments)
        && string.IsNullOrWhiteSpace(app.WorkingDirectory);

    private static string? NormalizeSystemPlace(string? path)
    {
        var target = path?.Trim();
        if (string.Equals(target, ComputerParsingName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(target, QuickPlaceRules.ComputerTarget, StringComparison.OrdinalIgnoreCase))
        {
            return QuickPlaceRules.ComputerTarget;
        }
        if (string.Equals(target, RecycleBinParsingName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(target, QuickPlaceRules.RecycleBinTarget, StringComparison.OrdinalIgnoreCase))
        {
            return QuickPlaceRules.RecycleBinTarget;
        }
        return null;
    }

    // A folder path with or without a trailing separator is the same pin; a drive root
    // keeps its separator.
    private static string NormalizeTargetPath(string path)
    {
        if (NormalizeSystemPlace(path) is { } place)
        {
            return place;
        }
        var full = WindowGrouping.NormalizeExecutablePath(path);
        var root = Path.GetPathRoot(full);
        return full.Length > (root?.Length ?? 0)
            ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : full;
    }

    public static bool Matches(DockPinnedApp pinned, WindowGroup group)
    {
        ArgumentNullException.ThrowIfNull(pinned);
        ArgumentNullException.ThrowIfNull(group);

        if (MatchesExactIdentity(pinned, group))
        {
            return true;
        }

        // A pinned app model ID only matches the same ID; otherwise a pinned web app
        // would absorb every window of the browser that hosts it.
        if (!string.IsNullOrWhiteSpace(pinned.AppUserModelId)
            || string.IsNullOrWhiteSpace(pinned.ExecutablePath))
        {
            return false;
        }

        var pinnedPath = WindowGrouping.NormalizeExecutablePath(pinned.ExecutablePath);
        if (IsWpsLauncher(pinnedPath) && WpsWindowHost(pinned.Arguments) != "wps.exe")
        {
            // A shared launcher window does not identify a specific component.
            return false;
        }
        var isWebAppShortcut = DockQuitRules.IsBrowserWebApp(pinnedPath, null, pinned.Arguments);
        var pinnedHost = isWebAppShortcut
            ? DockQuitRules.NormalizeBrowserHostExecutable(pinnedPath)
            : pinnedPath;
        var pinnedWebId = isWebAppShortcut
            ? DockQuitRules.TryExtractBrowserWebAppId(null, pinned.Arguments)
            : null;
        return group.Windows.Any(window =>
        {
            if (string.IsNullOrWhiteSpace(window.ExecutablePath))
            {
                return false;
            }

            var windowPath = WindowGrouping.NormalizeExecutablePath(window.ExecutablePath);
            var windowHost = isWebAppShortcut
                ? DockQuitRules.NormalizeBrowserHostExecutable(windowPath)
                : windowPath;
            if (!string.Equals(windowHost, pinnedHost, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (DockQuitRules.IsBrowserWebApp(windowPath, window.AppUserModelId, null) != isWebAppShortcut)
            {
                return false;
            }

            return !isWebAppShortcut
                || (!string.IsNullOrWhiteSpace(pinnedWebId)
                    && string.Equals(
                        pinnedWebId,
                        DockQuitRules.TryExtractBrowserWebAppId(window.AppUserModelId, null),
                        StringComparison.OrdinalIgnoreCase));
        });
    }

    internal static bool MatchesExactIdentity(DockPinnedApp pinned, WindowGroup group) =>
        string.Equals(group.Key, IdentityKey(pinned), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a pin of a launcher stub stands for the running group: the pin has no
    /// app model ID, and a window comes from a related exe in a version or internal
    /// subfolder of the same installation.
    /// </summary>
    public static bool MatchesLauncherStub(DockPinnedApp pinned, WindowGroup group)
    {
        ArgumentNullException.ThrowIfNull(pinned);
        ArgumentNullException.ThrowIfNull(group);

        if (!string.IsNullOrWhiteSpace(pinned.AppUserModelId)
            || string.IsNullOrWhiteSpace(pinned.ExecutablePath))
        {
            return false;
        }

        var pinnedPath = WindowGrouping.NormalizeExecutablePath(pinned.ExecutablePath);
        var squirrelTarget = DockQuitRules.ExtractSquirrelStartExecutable(pinned);
        return group.Windows.Any(window => !string.IsNullOrWhiteSpace(window.ExecutablePath)
            && !DockQuitRules.IsBrowserWebApp(window.ExecutablePath, window.AppUserModelId, null)
            && MatchesLaunchTarget(WindowGrouping.NormalizeExecutablePath(window.ExecutablePath)));

        bool MatchesLaunchTarget(string executable) => squirrelTarget is null
            ? DockQuitRules.IsSubfolderStubPair(pinnedPath, executable)
                || TrayAppProfile.SameInstallation(pinnedPath, executable)
                || IsKnownWindowHostPair(pinnedPath, executable, pinned.Arguments)
            : Path.GetDirectoryName(pinnedPath) is { Length: > 0 } directory
                && DockQuitRules.MatchesSquirrelTarget(directory, squirrelTarget, executable);
    }

    internal static bool IsWpsLauncher(string path) =>
        string.Equals(Path.GetFileName(path), "ksolaunch.exe", StringComparison.OrdinalIgnoreCase);

    // Keep unrecognized shortcuts distinct without putting document paths in the item key.
    private static string WpsLaunchIdentity(string? arguments) =>
        WpsWindowHost(arguments) ?? "args:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(arguments?.Trim() ?? "")));

    private static string? WpsWindowHost(string? arguments)
    {
        string? expected = null;
        foreach (var token in LauncherIdentityRules.TokenizeArguments(arguments))
        {
            var arg = token.Trim('"');
            if (arg.Equals("/w", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("/fromksolaunch", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("/from=", StringComparison.OrdinalIgnoreCase)) continue;
            var component = arg.ToLowerInvariant() switch
            {
                "/prometheus" or "/wps" => "wps.exe",
                "/et" => "et.exe",
                "/wpp" => "wpp.exe",
                "/wpspdf" => "wpspdf.exe",
                _ => null
            };
            if (component is null || (expected is not null && expected != component)) return null;
            expected = component;
        }
        return expected ?? "wps.exe";
    }

    internal static bool IsKnownWindowHostPair(string pinnedPath, string windowPath, string? arguments)
    {
        if (IsWpsLauncher(pinnedPath))
        {
            // WPS shares one launcher across components. Only match the requested program
            // in this installation's office6 folder, never cloud or update helpers.
            var folder = Path.GetDirectoryName(windowPath);
            return string.Equals(Path.GetFileName(folder), "office6", StringComparison.OrdinalIgnoreCase)
                && Path.GetDirectoryName(pinnedPath) is { Length: > 0 } launcherFolder
                && DockQuitRules.ResolveDedicatedAppRoot(windowPath) is { } root
                && (string.Equals(root, launcherFolder, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(folder, launcherFolder, StringComparison.OrdinalIgnoreCase))
                && WpsWindowHost(arguments) is { } expected
                && (string.Equals(Path.GetFileName(windowPath), expected, StringComparison.OrdinalIgnoreCase)
                    || (expected == "wps.exe"
                        && string.Equals(Path.GetFileName(windowPath), "wpsoffice.exe", StringComparison.OrdinalIgnoreCase)));
        }

        if (!WindowHostExecutableNames.TryGetValue(Path.GetFileName(pinnedPath), out var hostName)
            || !string.Equals(Path.GetFileName(windowPath), hostName, StringComparison.OrdinalIgnoreCase)
            || Path.GetDirectoryName(pinnedPath) is not { Length: > 0 } directory)
        {
            return false;
        }

        var prefix = Path.EndsInDirectorySeparator(directory)
            ? directory
            : directory + Path.DirectorySeparatorChar;
        return windowPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether a process with this exe path stands for the pin: the same exe, or an exe
    /// that <see cref="DockQuitRules.IsSubfolderStubPair"/> accepts for the pin's exe.
    /// </summary>
    public static bool MatchesExecutablePath(DockPinnedApp pinned, string executablePath)
    {
        ArgumentNullException.ThrowIfNull(pinned);
        if (string.IsNullOrWhiteSpace(executablePath)
            || !string.IsNullOrWhiteSpace(pinned.AppUserModelId)
            || string.IsNullOrWhiteSpace(pinned.ExecutablePath))
        {
            return false;
        }

        var pinnedPath = WindowGrouping.NormalizeExecutablePath(pinned.ExecutablePath);
        var path = WindowGrouping.NormalizeExecutablePath(executablePath);
        if (string.Equals(pinnedPath, path, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return DockQuitRules.IsSubfolderStubPair(pinnedPath, path);
    }

    public static DockPinnedApp? CreateFromGroup(WindowGroup group, string displayName)
    {
        ArgumentNullException.ThrowIfNull(group);

        var appUserModelId = group.Key.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase)
            ? group.Key["aumid:".Length..]
            : null;
        var executablePath = group.Windows
            .Select(window => window.ExecutablePath)
            .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        if (appUserModelId is null && executablePath is null)
        {
            return null;
        }

        var pin = new DockPinnedApp
        {
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? group.DisplayName : displayName.Trim(),
            AppUserModelId = appUserModelId,
            ExecutablePath = executablePath
        };
        UseWindowHostLauncher(pin);
        return pin;
    }

    public static DockPinnedApp? CreateFromExecutable(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        var normalized = WindowGrouping.NormalizeExecutablePath(executablePath);
        var name = Path.GetFileNameWithoutExtension(normalized);
        var pin = new DockPinnedApp
        {
            DisplayName = string.IsNullOrWhiteSpace(name) ? normalized : name,
            ExecutablePath = normalized
        };
        UseWindowHostLauncher(pin);
        return pin;
    }

    public static bool Pin(DockState state, DockPinnedApp app, int? index = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(app);

        var key = IdentityKey(app);
        if (key.Length == 0 || IndexOf(state, key) >= 0)
        {
            return false;
        }

        var position = Math.Clamp(index ?? state.PinnedApps.Count, 0, state.PinnedApps.Count);
        state.PinnedApps.Insert(position, app);
        // Pinning an app asks to see it, so it no longer stays hidden even if the stale
        // hidden entry was saved under a different identity (e.g. AUMID vs exe or stub).
        state.HiddenApps.RemoveAll(hidden => SameApp(hidden, app));
        return true;
    }

    public static bool Hide(DockState state, DockPinnedApp app)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(app);

        var key = IdentityKey(app);
        if (key.Length == 0
            || state.PinnedApps.Any(pinned => SameApp(pinned, app))
            || state.HiddenApps.Any(hidden => SameApp(hidden, app)))
        {
            return false;
        }

        state.HiddenApps.Add(app);
        return true;
    }

    public static bool Unhide(DockState state, string identityKey)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.HiddenApps.RemoveAll(hidden => string.Equals(
            IdentityKey(hidden), identityKey, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    public static bool Unpin(DockState state, string identityKey)
    {
        ArgumentNullException.ThrowIfNull(state);
        var index = IndexOf(state, identityKey);
        if (index < 0)
        {
            return false;
        }

        state.PinnedApps.RemoveAt(index);
        return true;
    }

    public static bool Move(DockState state, string identityKey, int targetIndex)
    {
        ArgumentNullException.ThrowIfNull(state);
        var index = IndexOf(state, identityKey);
        if (index < 0)
        {
            return false;
        }

        var target = Math.Clamp(targetIndex, 0, state.PinnedApps.Count - 1);
        if (target == index)
        {
            return false;
        }

        var app = state.PinnedApps[index];
        state.PinnedApps.RemoveAt(index);
        state.PinnedApps.Insert(target, app);
        return true;
    }

    public static int IndexOf(DockState state, string identityKey)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrWhiteSpace(identityKey))
        {
            return -1;
        }

        return state.PinnedApps.FindIndex(app => string.Equals(
            IdentityKey(app),
            identityKey,
            StringComparison.OrdinalIgnoreCase));
    }

    public static void Normalize(DockState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.Edge = DockEdgeRules.Normalize(state.Edge);
        if (!Enum.IsDefined(state.VisibilityMode))
        {
            state.VisibilityMode = DockVisibilityMode.ReserveWorkArea;
        }

        if (!Enum.IsDefined(state.RevealMode))
        {
            state.RevealMode = DockRevealMode.EdgeAndHandle;
        }

        state.IconSize = double.IsFinite(state.IconSize)
            ? Math.Clamp(state.IconSize, DockState.MinimumIconSize, DockState.MaximumIconSize)
            : DockState.DefaultIconSize;

        state.InnerPaddingDip = double.IsFinite(state.InnerPaddingDip)
            ? Math.Clamp(state.InnerPaddingDip, 0, DockState.MaximumInnerPaddingDip)
            : DockLayoutMetrics.DefaultInnerPaddingDip;

        state.BottomGapDip = double.IsFinite(state.BottomGapDip)
            ? Math.Clamp(state.BottomGapDip, DockState.MinimumBottomGapDip, DockState.MaximumBottomGapDip)
            : DockState.DefaultBottomGapDip;

        state.HoverMagnificationScale = DockMagnificationRules.ClampScale(state.HoverMagnificationScale);
        DockControlCenterRules.Normalize(state);
        DockWidgetRules.SetClockDisplayMode(state, DockWidgetRules.ClockDisplayMode(state));

        if ((state.HiddenHandleLeftDip is { } handleLeft && !double.IsFinite(handleLeft))
            || (state.HiddenHandleTopDip is { } handleTop && !double.IsFinite(handleTop))
            || (state.HiddenHandleLeftDip is null) != (state.HiddenHandleTopDip is null))
        {
            state.HiddenHandleLeftDip = null;
            state.HiddenHandleTopDip = null;
        }

        state.SurfaceColor = WidgetAppearanceRules.CoerceColorOrDefault(state.SurfaceColor, DockState.DefaultSurfaceColor);
        state.SurfaceOpacity = double.IsFinite(state.SurfaceOpacity)
            ? Math.Clamp(state.SurfaceOpacity, DesktopStyleRules.MinimumGlassDensity, DesktopStyleRules.MaximumGlassDensity)
            : DockState.DefaultSurfaceOpacity;

        state.MonitorDeviceName = string.IsNullOrWhiteSpace(state.MonitorDeviceName)
            ? null
            : state.MonitorDeviceName.Trim();

        state.PinnedApps = NormalizeApps(state.PinnedApps, canonicalizeDisplayName: true);
        state.HiddenApps = NormalizeApps(state.HiddenApps, canonicalizeDisplayName: false);
    }

    /// <summary>
    /// Returns the canonical app name when the saved name matches the executable's own file name;
    /// any other saved name is returned unchanged.
    /// </summary>
    public static string CanonicalizeDisplayName(string displayName, string? executablePath)
    {
        ArgumentNullException.ThrowIfNull(displayName);
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return displayName;
        }

        var name = displayName.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        var stem = Path.GetFileNameWithoutExtension(executablePath.Trim().Trim('"'));
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(stem))
        {
            return displayName;
        }

        return string.Equals(name, stem, StringComparison.OrdinalIgnoreCase)
            ? AppDisplayNameRules.TryResolveCanonicalName(executablePath) ?? displayName
            : displayName;
    }

    private static List<DockPinnedApp> NormalizeApps(List<DockPinnedApp>? apps, bool canonicalizeDisplayName)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<DockPinnedApp>();
        foreach (var app in apps ?? [])
        {
            if (app is null)
            {
                continue;
            }

            app.AppUserModelId = string.IsNullOrWhiteSpace(app.AppUserModelId)
                ? null
                : app.AppUserModelId.Trim();
            app.ExecutablePath = string.IsNullOrWhiteSpace(app.ExecutablePath)
                ? null
                : WindowGrouping.NormalizeExecutablePath(app.ExecutablePath);
            UseWindowHostLauncher(app);
            app.TargetPath = string.IsNullOrWhiteSpace(app.TargetPath)
                ? null
                : NormalizeTargetPath(app.TargetPath);
            if (IsPathPin(app))
            {
                app.Arguments = null;
                app.WorkingDirectory = null;
                app.IconFile = null;
            }
            app.Arguments = string.IsNullOrWhiteSpace(app.Arguments) ? null : app.Arguments.Trim();
            app.WorkingDirectory = string.IsNullOrWhiteSpace(app.WorkingDirectory)
                ? null
                : app.WorkingDirectory.Trim();
            var key = IdentityKey(app);
            if (key.Length == 0 || !seen.Add(key))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(app.DisplayName))
            {
                app.DisplayName = app.ExecutablePath is not null
                    ? Path.GetFileNameWithoutExtension(app.ExecutablePath)
                    : app.AppUserModelId ?? Path.GetFileName(app.TargetPath!);
                if (string.IsNullOrWhiteSpace(app.DisplayName))
                {
                    app.DisplayName = app.TargetPath ?? string.Empty;
                }
            }
            app.DisplayName = app.DisplayName.Trim();
            if (canonicalizeDisplayName)
            {
                app.DisplayName = CanonicalizeDisplayName(app.DisplayName, app.ExecutablePath);
            }
            normalized.Add(app);
        }

        return normalized;
    }
}
