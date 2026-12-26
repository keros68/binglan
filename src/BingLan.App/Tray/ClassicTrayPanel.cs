using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using BingLan.App.Dock;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.Core.Dock;
using BingLan.Core.TopBar;
using static BingLan.App.Tray.ClassicTrayOverflow;

namespace BingLan.App.Tray;

/// <summary>Read the existing notification toolbars without expanding or enabling the taskbar.</summary>
internal static class ClassicTrayPanel
{
    private readonly record struct Button(TrayIdentity Identity, string Name, Rect Bounds);
    private static readonly TraySnapshotCache Reader = new(TrayReader.ReadExplorerProcessId, Read);

    internal static async Task<TraySnapshot?> ReadAsync()
    {
        var snapshot = await Reader.ReadAsync(refresh: true).ConfigureAwait(false);
        if (snapshot is not { Entries.Length: 0 } || !TrayOverflowController.IsSupported) return snapshot;
        // Windows 11 can retain empty legacy toolbars while its live buttons use XAML.
        // Complete the first read before joining the shared modern snapshot worker.
        return SelectSnapshot(snapshot, await TrayReader.ReadSnapshotAsync().ConfigureAwait(false));
    }

    internal static TraySnapshot? SelectSnapshot(TraySnapshot classic, TraySnapshot? modern)
    {
        if (classic.Entries.Length > 0) return classic;
        return modern is { ExplorerProcessId: > 0, IsClassic: false }
            && modern.ExplorerProcessId == classic.ExplorerProcessId
            && modern.Entries.All(entry => entry.Identity.ExplorerProcessId == modern.ExplorerProcessId
                && !entry.Identity.IsClassic) ? modern : null;
    }

    internal static bool NeedsArtwork(TrayPanelEntry entry) =>
        entry.Identity.IsClassic && entry.Thumbnail is null && entry.Name.Trim() != "冰蓝桌面"
        && !TrayArtworkMatchRules.IsKnownSystemGlyphLabel(entry.Name);

    internal static TrayPanelEntry[] WithArtwork(TrayPanelEntry[] entries, ClassicTrayArtworkIndex index,
        Func<string, BitmapSource?> getImage)
    {
        var result = entries;
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (!NeedsArtwork(entry) || index.Find(entry.Name) is not { } source
                || getImage(source) is not { } image) continue;
            if (ReferenceEquals(result, entries)) result = entries.ToArray();
            result[i] = entry with { Thumbnail = image };
        }
        return result;
    }

    internal static TrayPanelEntry[] WithApplicationArtwork(TrayPanelEntry[] entries,
        IReadOnlyList<RunningAppProcess> processes, CancellationToken token)
    {
        var index = new ClassicTrayArtworkIndex();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + Path.DirectorySeparatorChar;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in processes)
        {
            token.ThrowIfCancellationRequested();
            if (process.ExecutablePath is not { } path || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(windows, StringComparison.OrdinalIgnoreCase) || DockAppResolver.IsPackagedPath(path)
                || !TrayLocalAliases.IsLocalFilePath(path) || !paths.Add(path)) continue;
            index.Add(Path.GetFileNameWithoutExtension(path), path);
            index.Add(AppDisplayNameRules.TryResolveCanonicalName(path), path);
        }

        if (entries.Any(entry => NeedsArtwork(entry) && index.Find(entry.Name) is null))
        {
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                foreach (var name in TrayLocalAliases.ClassicNames(path)) index.Add(name, path);
            }
        }
        return WithArtwork(entries, index, path =>
        {
            token.ThrowIfCancellationRequested();
            return LauncherIconCache.GetOrLoadSync("classic-tray\0" + path,
                () => TrayIconArtwork.ExtractApplicationIcon(path)) as BitmapSource;
        });
    }

    private static TraySnapshot? Read()
    {
        if (!TryGetToolbars(out var bars)) return null;
        var pid = bars.ExplorerPid;
        if (pid == 0 || TaskbarFullHideWindows.ReadExplorerStart(pid) is not { } started) return null;
        var entries = new List<TrayPanelEntry>();
        void Append(nint toolbar, string source)
        {
            if (toolbar == 0) return;
            try
            {
                foreach (var button in ReadButtons(toolbar, pid, started))
                {
                    if (entries.Count == TrayReader.MaximumSnapshotEntries) break;
                    entries.Add(new TrayPanelEntry(button.Identity, button.Name, source, null));
                }
            }
            catch (Exception error) when (IsProviderFailure(error))
            {
                RuntimeDiagnostics.RecordDetail("Tray", $"classic=true area={source} error={error.GetType().Name}");
            }
        }

        Append(bars.Pinned, "taskbar");
        var pinned = entries.Count;
        Append(bars.Overflow, "existing-overflow");
        if (!TryGetToolbars(out var current) || current != bars
            || TaskbarFullHideWindows.ReadExplorerStart(pid) != started) return null;
        RuntimeDiagnostics.RecordDetail("Tray",
            $"classic=true surface=panel pinned={pinned} overflow={entries.Count - pinned} overflowToolbar={bars.Overflow != 0}");
        return new TraySnapshot(pid, entries.ToArray(), HasReadableOverflow: entries.Count > pinned, IsClassic: true);
    }

    // A Win32 toolbar can expose either buttons or menu items. Its runtime IDs can
    // follow positions as icons move, so include the command and Explorer lifetime.
    private static IEnumerable<Button> ReadButtons(nint toolbar, uint pid, long started)
    {
        if (toolbar == 0 || TaskbarFullHideWindows.PidOf(toolbar) != pid
            || Native.ClassName(toolbar) != "ToolbarWindow32") yield break;
        var root = AutomationElement.FromHandle(toolbar);
        var request = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
        request.Add(AutomationElement.ProcessIdProperty);
        request.Add(AutomationElement.ControlTypeProperty);
        request.Add(AutomationElement.IsEnabledProperty);
        request.Add(AutomationElement.AutomationIdProperty);
        request.Add(AutomationElement.NameProperty);
        request.Add(AutomationElement.BoundingRectangleProperty);
        AutomationElementCollection children;
        using (request.Activate()) children = root.FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition);
        for (var i = 0; i < Math.Min(children.Count, TrayReader.MaximumSnapshotEntries); i++)
        {
            var item = children[i].Cached;
            if (item.ProcessId != pid || !item.IsEnabled || !IsIconControl(item.ControlType)) continue;
            var name = item.Name;
            var command = item.AutomationId;
            if (string.IsNullOrWhiteSpace(name) || name.Length > 4096
                || string.IsNullOrEmpty(command) || command.Length > 256
                || TrayAccessibleFilterRules.IsOverflowChevronName(name)) continue;
            yield return new Button(new TrayIdentity(pid, $"classic:{started}:{toolbar:X}:{i}:{command}"),
                name, item.BoundingRectangle);
        }
    }

    internal static TrayRegisteredIcon? SelectMenuRegistration(Rect slot, IReadOnlyList<TrayRegisteredIcon> registrations)
    {
        TrayIconBounds[] button = [TrayAccessibleIcons.ToIconBounds(slot)];
        var matches = registrations.Where(icon =>
            TrayAccessibleFilterRules.FindClassicButton(TrayAccessibleIcons.ToIconBounds(icon.Bounds), button) == 0)
            .DistinctBy(icon => icon.Key).Take(2).ToArray();
        return matches is [{ Owner: not 0, ProcessId: not 0 } match] ? match : null;
    }

    internal static Task<string> InvokeAsync(TrayPanelEntry displayed, bool contextMenu, TrayMenuAnchor? anchor,
        CancellationToken token)
    {
        var stale = Task.FromResult("element-unavailable");
        var pid = displayed.Identity.ExplorerProcessId;
        if (token.IsCancellationRequested || displayed.Source is not ("taskbar" or "existing-overflow")
            || !TryGetToolbars(out var bars) || bars.ExplorerPid != pid
            || TaskbarFullHideWindows.ReadExplorerStart(pid) is not { } started) return stale;
        var toolbar = displayed.Source == "taskbar" ? bars.Pinned : bars.Overflow;
        if (toolbar == 0) return stale;
        var dpi = TrayIconArtwork.SetThreadDpiAwarenessContext(-4);
        try
        {
            // A closed overflow can report the chevron for every registration. Match only
            // direct slots, and only for menu observation. Dispatch always uses the live button.
            var registered = contextMenu && anchor.HasValue && (toolbar == bars.Pinned || Native.IsWindowVisible(toolbar))
                ? ReadMenuRegistrations(token) : [];
            token.ThrowIfCancellationRequested();
            foreach (var button in ReadButtons(toolbar, pid, started))
            {
                if (button.Identity != displayed.Identity) continue;
                if (button.Name != displayed.Name) return stale;
                string Dispatch()
                {
                    // Taking the pre-menu window snapshot can outlive a toolbar reorder.
                    if (token.IsCancellationRequested || (contextMenu && !ReadButtons(toolbar, pid, started).Contains(button))
                        || !TryGetToolbars(out var current) || current != bars
                        || TaskbarFullHideWindows.ReadExplorerStart(pid) != started) return "element-unavailable";
                    return TrayAccessibleIcons.InvokeClassicButton(toolbar, pid, button.Name, button.Bounds, contextMenu, token);
                }
                if (!contextMenu) return Task.FromResult(Dispatch());
                TrayContextMenuOwner? owner = null;
                if (SelectMenuRegistration(button.Bounds, registered) is { } match
                    && TaskbarFullHideWindows.PidOf(match.Owner) == match.ProcessId
                    && TrayIconArtwork.ReadRegisteredBounds(match.Owner, match.IconId, match.IconGuid) is { } live
                    && TrayIconArtwork.MatchBounds(match.Bounds, live))
                    owner = new TrayContextMenuOwner(match.Owner, match.ProcessId);
                RuntimeDiagnostics.RecordDetail("Tray", $"classic=true area={displayed.Source} menuOwner={owner is not null}");
                ShellLauncher.AllowLaunchedForeground();
                return InvokeMenuAsync(owner, anchor, Dispatch, token);
            }
            return stale;
        }
        catch (ElementNotAvailableException) { return stale; }
        catch (Exception error) when (IsProviderFailure(error)) { return Task.FromResult("invoke-unavailable"); }
        finally { if (dpi != 0) TrayIconArtwork.SetThreadDpiAwarenessContext(dpi); }
    }

    // The menu task captures errors from its final button check. Await it outside the
    // synchronous DPI scope so the original thread always restores its own context.
    internal static async Task<string> InvokeMenuAsync(TrayContextMenuOwner? owner, TrayMenuAnchor? anchor,
        Func<string> dispatch, CancellationToken token)
    {
        try { return await TrayContextMenuPlacement.InvokeAsync(owner, anchor, dispatch, token).ConfigureAwait(false); }
        catch (ElementNotAvailableException) { return "element-unavailable"; }
        catch (Exception error) when (IsProviderFailure(error)) { return "invoke-unavailable"; }
    }

    private static bool IsProviderFailure(Exception error) => error is ElementNotAvailableException
        or NotSupportedException or System.ComponentModel.Win32Exception
        || TrayAccessibleIcons.IsRecoverableAccessibilityFailure(error);
}
