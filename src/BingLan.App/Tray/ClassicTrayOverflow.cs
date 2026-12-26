using System.Runtime.InteropServices;
using System.Windows.Automation;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.Core.Dock;
using BingLan.Core.TopBar;
using static BingLan.App.Tray.TrayAccessibleIcons;

namespace BingLan.App.Tray;

/// <summary>Explorer's classic notification toolbar and native overflow picker.</summary>
internal static class ClassicTrayOverflow
{
    private static TaskCompletionSource<ClassicTraySession?>? _toggle;
    private static ClassicTraySession? _owned;

    internal static bool IsSupported => TryGetToolbars(out _);

    internal readonly record struct Toolbars(uint ExplorerPid, nint Pinned, nint Overflow);

    internal static bool TryGetToolbars(out Toolbars bars)
    {
        bars = default;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10)) return false;
        // Full-hide can make a valid toolbar invisible. Explorer can recreate either
        // toolbar without restarting, so resolve both from their parents on demand.
        var tray = Native.FindWindowW("Shell_TrayWnd", null);
        var pid = TaskbarFullHideWindows.PidOf(tray);
        nint Child(nint parent, string name) => pid != 0 && BelongsToExplorer(parent, pid)
            ? NativeMethods.FindWindowExW(parent, 0, name, null) : 0;
        var notify = Child(tray, "TrayNotifyWnd");
        var pinned = Child(Child(notify, "SysPager"), "ToolbarWindow32");
        var overflow = Child(Native.FindWindowW("NotifyIconOverflowWindow", null), "ToolbarWindow32");
        var pinnedPid = TaskbarFullHideWindows.PidOf(pinned);
        var overflowPid = TaskbarFullHideWindows.PidOf(overflow);
        if (!TrayButtonRules.UseClassicTray(Environment.OSVersion.Version.Build,
                TaskbarFullHideWindows.PidOf(DockNativeMethods.GetShellWindow()), pid, pinnedPid, overflowPid,
                TaskbarFullHideWindows.PidOf(Native.FindWindowW("TopLevelWindowForOverflowXamlIsland", null)))) return false;
        bars = new Toolbars(pid, pinnedPid == pid ? pinned : 0, overflowPid == pid ? overflow : 0);
        return true;
    }

    // Discover registrations independently of the surface rendering the icons.
    internal static TrayPanelEntry[] ReadAppButtons(TrayAppRequest request, CancellationToken token, Action progress)
    {
        var explorer = TrayReader.ReadExplorerProcessId();
        if (explorer == 0 || !IsSupported || !CanOpen(token)) return [];
        var pids = TrayAppRevealRules.ClassicRegistrationOwners(request.Hierarchy);
        var dpi = TrayIconArtwork.SetThreadDpiAwarenessContext(-4);
        try
        {
            var icons = ReadRegistrations(pids, request.ClassicIconIds, token, request.ClassicTargetPid, progress);
            return ToButtons(icons, request, explorer);
        }
        finally { if (dpi != 0) TrayIconArtwork.SetThreadDpiAwarenessContext(dpi); }
    }

    private static TrayPanelEntry[] ToButtons(IEnumerable<TrayRegisteredIcon> icons, TrayAppRequest request, uint explorer) =>
        icons.Select(icon => new TrayPanelEntry(
            new TrayIdentity(explorer, icon.Key), request.Profile.DisplayName, "classic", null,
            OwnerProcessId: icon.ProcessId, ExecutablePath: request.ExecutablePath)).ToArray();

    internal static async Task<string> InvokeTargetAsync(TrayAppRequest request, TrayPanelEntry entry,
        IReadOnlySet<uint> processIds, CancellationToken cancellationToken, bool userSelected, long deadline, bool silent)
    {
        var issued = false;
        try
        {
            var result = await TrayReader.RunActionAsync((token, progress) => Task.FromResult(
                InvokeTarget(request, entry, processIds, token, userSelected, silent, progress, () =>
                {
                    // A slow accessibility provider may finish after the registration deadline.
                    progress();
                    Volatile.Write(ref issued, true);
                })), cancellationToken, TimeSpan.FromSeconds(2), deadline);
            return result == "element-unavailable" && Volatile.Read(ref issued) ? "invoke-pending" : result;
        }
        catch (Exception error) when (error is OperationCanceledException or TimeoutException
            && !cancellationToken.IsCancellationRequested && Volatile.Read(ref issued))
        {
            // UIA may have delivered the click before the provider timed out.
            return "invoke-pending";
        }
    }

    private static string InvokeTarget(TrayAppRequest request, TrayPanelEntry entry,
        IReadOnlySet<uint> processIds, CancellationToken token, bool userSelected, bool silent, Action progress, Action markIssued)
    {
        if (!IsSupported || !CanOpen(token)) return "unavailable";
        var dpi = TrayIconArtwork.SetThreadDpiAwarenessContext(-4);
        try
        {
            var pid = TrayReader.ReadExplorerProcessId();
            if (pid == 0 || TaskbarFullHideWindows.ReadExplorerStart(pid) is not { } started) return "unavailable";
            if (pid != entry.Identity.ExplorerProcessId || !request.HasSameInstances(entry.OwnerProcessId))
                return "owner-changed";
            var owners = TrayAppRevealRules.ClassicRegistrationOwners(request.Hierarchy, processIds);
            var icons = ReadRegistrations(owners, request.ClassicIconIds, token,
                userSelected ? 0 : request.ClassicTargetPid, progress);
            if (icons.Count == 0) return "unresolved-owner";
            var icon = icons.FirstOrDefault(candidate => candidate.Key == entry.Identity.RuntimeId);
            if (icon is null || !request.VerifyButtons(entry, ToButtons(icons, request, pid), processIds, userSelected))
                return "owner-changed";

            var buttons = new List<(nint Toolbar, AutomationElement Element)>();
            var tray = Native.FindWindowW("Shell_TrayWnd", null);
            if (BelongsToExplorer(tray, pid))
                ReadButtons(NativeMethods.FindWindowExW(tray, 0, "TrayNotifyWnd", null), pid, buttons, token);
            var overflow = Native.FindWindowW("NotifyIconOverflowWindow", null);
            if (BelongsToExplorer(overflow, pid) && Native.IsWindowVisible(overflow))
                ReadButtons(overflow, pid, buttons, token);

            var slots = buttons.Select(button => ToIconBounds(button.Element.Current.BoundingRectangle)).ToArray();
            var index = TrayAccessibleFilterRules.FindClassicButton(ToIconBounds(icon.Bounds), slots);
            nint toolbar;
            AutomationElement button;
            TrayIconBounds expectedSlot;
            TrayEntry? pinned = null;
            if (index >= 0)
            {
                (toolbar, button) = buttons[index];
                expectedSlot = slots[index];
            }
            else
            {
                // Windows 11 can expose an empty legacy toolbar before the XAML overflow exists.
                // Look for the registered icon on the taskbar before toggling the overflow.
                if (!TrayOverflowController.IsSupported || !CanOpen(token)) return "no-visible-button";
                var read = TrayReader.Read();
                if (read.ExplorerProcessId != pid) return "owner-changed";
                pinned = FindPinnedEntry(icon, slots, read, out expectedSlot);
                RuntimeDiagnostics.RecordDetail("Dock.Wake",
                    $"path=PinnedFallback classicButtons={slots.Length} matched={pinned is not null} msaa={pinned?.Registration is not null}");
                if (pinned is null) return "no-visible-button";
                if (pinned.Registration is { } registration)
                {
                    if (Dock.WindowCommandService.FindShownWindow(processIds) != 0) return "already-visible";
                    return Invoke(registration, pid, contextMenu: false, token, () =>
                    {
                        if (!SameOwner() || !SameRegistration()) return false;
                        markIssued();
                        return true;
                    });
                }
                if (pinned.Element is not { } element) return "no-visible-button";
                toolbar = 0;
                button = element;
            }

            bool SameOwner() => TaskbarFullHideWindows.ReadExplorerStart(pid) == started && request.HasSameInstances(icon.ProcessId);
            bool SameRegistration() => TaskbarFullHideWindows.PidOf(icon.Owner) == icon.ProcessId
                && TrayIconArtwork.ReadRegisteredBounds(icon.Owner, icon.IconId, Guid.Empty) is { } bounds
                && TrayIconArtwork.MatchBounds(bounds, icon.Bounds)
                && TrayReader.ReadExplorerProcessId() == pid && CanOpen(token);

            var invoke = pinned is not null && button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)
                ? pattern as InvokePattern : null;

            // The account or Explorer can change during a long registration scan.
            if (!SameOwner()) return "owner-changed";
            var current = button.Current;
            var name = current.Name;
            var slot = current.BoundingRectangle;
            if (pinned is not null && (invoke is null || current.AutomationId != "NotifyItemIcon"
                || current.ClassName is not ("SystemTray.NotifyIconView" or "SystemTray.NormalButton")
                || string.Join(".", button.GetRuntimeId()) != pinned.Key)) return "element-unavailable";
            // InvokePattern targets the verified XAML button directly, even when
            // full-hide has moved it off screen. Classic slots still need visibility.
            if (current.ProcessId != pid || !TrayButtonRules.CanInvokeTrayButton(current.IsEnabled, current.IsOffscreen, silent && pinned is not null)
                || (pinned is null && !IsIconControl(current.ControlType)) || TrayAccessibleFilterRules.IsOverflowChevronName(name)
                || !TrayAccessibleFilterRules.MatchesSameSlot(ToIconBounds(slot), expectedSlot)
                || !SameRegistration()) return "element-unavailable";
            if (Dock.WindowCommandService.FindShownWindow(processIds) != 0) return "already-visible";
            if (invoke is not null)
            {
                markIssued();
                invoke.Invoke();
                return "invoked";
            }
            // Both classic surfaces use the same checked toolbar action. UIA's Win32
            // proxy can fall back to a physical mouse click on the original tray.
            if (string.IsNullOrWhiteSpace(name)) return "element-unavailable";
            return InvokeClassicButton(toolbar, pid, name, slot,
                contextMenu: false, token, markIssued);
        }
        catch (Exception exception) when (IsRecoverableAccessibilityFailure(exception)
            || exception is ElementNotAvailableException or ElementNotEnabledException or NotSupportedException
                or System.ComponentModel.Win32Exception)
        {
            return "element-unavailable";
        }
        finally { if (dpi != 0) TrayIconArtwork.SetThreadDpiAwarenessContext(dpi); }
    }

    internal static TrayEntry? FindPinnedEntry(TrayRegisteredIcon icon, TrayIconBounds[] slots, TrayRead read,
        out TrayIconBounds expectedSlot)
    {
        expectedSlot = default;
        if (TrayReader.SelectSnapshotEntries(read) is not { } entries) return null;
        var pinned = entries.Where(item => item.Source == "taskbar").ToArray();
        var bounds = pinned.Select(item => ToIconBounds(TrayIconArtwork.ReadBounds(item) ?? System.Windows.Rect.Empty)).ToArray();
        var index = TrayAccessibleFilterRules.FindPinnedFallback(ToIconBounds(icon.Bounds), slots, bounds);
        if (index < 0) return null;
        var match = pinned[index];
        if (TrayAccessibleFilterRules.IsOverflowChevronName(match.Name)
            || match.Registration is { } registration && registration.Key != icon.Key) return null;
        expectedSlot = bounds[index];
        return match;
    }

    internal static IReadOnlyList<TrayRegisteredIcon> ReadMenuRegistrations(CancellationToken token)
    {
        if (TrayIconArtwork.ReadRegisteredIcons() is { Length: > 0 } registered) return registered;
        // Older shells may have no NotifyIconSettings snapshots. Bound the on-click
        // lookup of the two common IDs and discard incomplete lists on timeout.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(200);
        return ReadRegistrations(null, [0, 1], limit.Token, 0, static () => { });
    }

    private static List<TrayRegisteredIcon> ReadRegistrations(IReadOnlySet<uint>? processIds, uint[] iconIds,
        CancellationToken token, uint targetPid, Action progress)
    {
        if (processIds is { Count: 0 } || iconIds.Length < 2) return [];
        var found = new List<TrayRegisteredIcon>();
        var windows = new List<(nint Window, uint Owner)>();
        bool CheckOwner(nint window)
        {
            if (token.IsCancellationRequested) return false;
            if (Native.GetWindowThreadProcessId(window, out var owner) != 0
                && (processIds is null || processIds.Contains(owner)))
                windows.Add((window, owner));
            return true;
        }
        if (!Native.EnumWindows((window, _) => CheckOwner(window), 0) || !Native.VisitMessageWindows(CheckOwner)) return [];

        bool Probe(nint window, uint owner, ReadOnlySpan<uint> ids)
        {
            foreach (var id in ids)
            {
                if (token.IsCancellationRequested) return false;
                var bounds = TrayIconArtwork.ReadRegisteredBounds(window, id, Guid.Empty);
                progress();
                if (bounds is { } rect) found.Add(new TrayRegisteredIcon(window, owner, id, Guid.Empty, rect));
            }
            return true;
        }

        // Account icons can use different window classes in the same process.
        // Discovery and verification must both check every window of the target.
        foreach (var (window, owner) in windows)
            if (!Probe(window, owner, iconIds.AsSpan(0, 2))) return [];
        if (iconIds.Length > 2)
        {
            // SelectTrayButton gives an exact owner priority over every other PID. Check
            // all of its remaining IDs before a different process can exhaust the deadline.
            var exact = targetPid != 0 && found.Count(icon => icon.ProcessId == targetPid) == 1;
            foreach (var (window, owner) in windows)
            {
                if (exact && owner != targetPid) continue;
                if (!Probe(window, owner, iconIds.AsSpan(2))) return [];
            }
        }
        return token.IsCancellationRequested ? [] : found;
    }

    internal static bool IsIconControl(ControlType type) => type == ControlType.Button || type == ControlType.MenuItem;

    private static void ReadButtons(nint root, uint pid,
        List<(nint Toolbar, AutomationElement Element)> buttons, CancellationToken token)
    {
        if (!BelongsToExplorer(root, pid)) return;
        var toolbars = new List<nint>();
        Native.EnumChildWindows(root, (child, _) =>
        {
            if (Native.ClassName(child) == "ToolbarWindow32" && BelongsToExplorer(child, pid)
                && Native.IsWindowVisible(child)) toolbars.Add(child);
            return !token.IsCancellationRequested;
        }, 0);
        foreach (var toolbar in toolbars)
        {
            token.ThrowIfCancellationRequested();
            var items = AutomationElement.FromHandle(toolbar).FindAll(TreeScope.Children, Condition.TrueCondition);
            foreach (AutomationElement item in items)
            {
                var current = item.Current;
                if (IsIconControl(current.ControlType) && current.ProcessId == pid && current.IsEnabled && !current.IsOffscreen
                    && !TrayAccessibleFilterRules.IsOverflowChevronName(current.Name)) buttons.Add((toolbar, item));
            }
        }
    }

    internal static bool IsVisible => VisiblePanel(TrayReader.ReadExplorerProcessId()) != 0 && IsSupported;
    internal static ClassicTraySession? OwnedPanel
    {
        get
        {
            var session = Volatile.Read(ref _owned);
            if (session is not { Active: true }) return null;
            var pid = TrayReader.ReadExplorerProcessId();
            return session.IsVisible(pid, VisiblePanel(pid)) ? session : null;
        }
    }

    private static void EndSession(ClassicTraySession session)
    {
        session.ObserveHidden();
        Interlocked.CompareExchange(ref _owned, null, session);
    }

    internal static async Task<TaskbarFullHideController.Reveal?> PrepareTaskbarAsync(CancellationToken token)
    {
        var reveal = await ShellSurfaceService.RevealTaskbarAsync();
        if (reveal is not { Ready: false } || !CanOpen(token) || !IsSupported) return reveal;
        // A second display can still be restoring input after the first wait. Only retry
        // preparation, never repeat a toggle whose outcome is unknown.
        reveal.Dispose();
        RuntimeDiagnostics.RecordDetail("Tray", "action=prepare-classic-taskbar retry=true");
        return await ShellSurfaceService.RevealTaskbarAsync();
    }

    internal static Task<bool> TryOpenAsync(CancellationToken cancellationToken) =>
        SetVisibleAsync(true, cancellationToken);

    // An explicit top-bar click can also close an overflow opened by the user.
    internal static Task<bool> TryCloseAsync(CancellationToken cancellationToken, ClassicTraySession? expected = null) =>
        SetVisibleAsync(false, cancellationToken, expected ?? OwnedPanel);

    internal static async Task<bool> CloseOwnedAsync()
    {
        // An open may already be inside Invoke. Only follow the session produced by
        // that operation, even if the user opens another panel before we resume.
        var pending = Volatile.Read(ref _toggle);
        ClassicTraySession? session;
        try
        {
            session = pending is null ? OwnedPanel : await pending.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (TimeoutException) { return false; }
        if (session is null || !ReferenceEquals(session, OwnedPanel)) return true;
        return session.CanAutoClose && await SetVisibleAsync(false, CancellationToken.None, session, automatic: true);
    }

    private static async Task<bool> SetVisibleAsync(bool visible, CancellationToken cancellationToken,
        ClassicTraySession? expected = null, bool automatic = false)
    {
        if (cancellationToken.IsCancellationRequested) return false;
        var requestedExplorer = TrayReader.ReadExplorerProcessId();
        var requestedPanel = VisiblePanel(requestedExplorer);
        if (!visible && requestedPanel == 0) return true;
        if (expected is not null && !expected.IsVisible(requestedExplorer, requestedPanel)) return true;
        if (!IsSupported) return !visible;
        if (!CanOpen(cancellationToken)) return false;
        var previousForeground = TaskbarFullHideWindows.ReadForeground();
        // The same Explorer chevron is needed to close the panel after the taskbar hides.
        using var reveal = await PrepareTaskbarAsync(cancellationToken);
        var toggle = new TaskCompletionSource<ClassicTraySession?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (reveal is { Ready: false } || cancellationToken.IsCancellationRequested
            || Interlocked.CompareExchange(ref _toggle, toggle, null) is not null) return false;

        ClassicTraySession? opened = null;
        BackgroundWinEventPump.WinEventSubscription? hidden = null;
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(2));
        var token = lifetime.Token;
        var work = Task.Run(async () =>
        {
            try
            {
                if (!CanOpen(token) || !IsSupported) return false;
                var tray = Native.FindWindowW("Shell_TrayWnd", null);
                var explorerPid = TrayReader.ReadExplorerProcessId();
                if (tray == 0 || explorerPid == 0 || explorerPid != requestedExplorer
                    || TaskbarFullHideWindows.ReadExplorerStart(explorerPid) is not { } started)
                    return false;
                var explorer = new TrayExplorerInstance(explorerPid, started);
                if ((VisiblePanel(explorerPid) != 0) == visible) return true;

                var notify = NativeMethods.FindWindowExW(tray, 0, "TrayNotifyWnd", null);
                if (!BelongsToExplorer(notify, explorerPid)) return false;
                // The native notification area has one direct Button child for hidden icons.
                // An unfamiliar or ambiguous structure keeps the existing user-facing hint.
                var chevron = NativeMethods.FindWindowExW(notify, 0, "Button", null);
                if (!BelongsToExplorer(chevron, explorerPid)
                    || NativeMethods.FindWindowExW(notify, chevron, "Button", null) != 0) return false;
                var button = AutomationElement.FromHandle(chevron);
                var current = button.Current;
                if (current.NativeWindowHandle != chevron || current.ProcessId != explorerPid
                    || current.ClassName != "Button" || current.ControlType != ControlType.Button
                    || !TrayButtonRules.CanInvokeTrayButton(current.IsEnabled, current.IsOffscreen,
                        reveal is { Ready: true })
                    || !button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)
                    || pattern is not InvokePattern invoke) return false;

                if (visible)
                {
                    // Start observing before the toggle. Explorer can hide and reuse the same
                    // HWND while the UIA provider is still returning from Invoke.
                    var session = new ClassicTraySession(explorer, previousForeground);
                    hidden = BackgroundWinEventPump.Shared.Subscribe(
                        DockNativeMethods.EventObjectHide, DockNativeMethods.EventObjectHide,
                        e => e.ObjectId == 0 && e.ChildId == 0 && Native.ClassName(e.Window) == "NotifyIconOverflowWindow",
                        _ => EndSession(session), processId: explorerPid);
                    if (hidden.IsActive) opened = session;
                }
                if (!CanOpen(token) || !BelongsToExplorer(chevron, explorerPid)
                    || TrayReader.ReadExplorerProcessId() != explorerPid || !IsSupported
                    || TaskbarFullHideWindows.ReadExplorerStart(explorerPid) != started) return false;
                // The chevron toggles. Explorer can dismiss the picker while UIA resolves it.
                var panel = VisiblePanel(explorerPid);
                if ((panel != 0) == visible) return true;
                if (!visible)
                {
                    var foreground = TaskbarFullHideWindows.ReadForeground();
                    var className = Native.ClassName(foreground);
                    if (automatic && foreground != previousForeground
                        && (foreground == panel || ShellSurfaceWindows.IsTaskbar(className))) return false;
                    if (ClassicTraySession.IsMenu(className)
                        || TaskbarFullHideWindows.HasActiveTrayContextMenu([tray], explorerPid, foreground, panel)) return false;
                    if (panel != requestedPanel) return true;
                }
                if (visible) _ = DockNativeMethods.AllowSetForegroundWindow(explorerPid);
                RuntimeDiagnostics.RecordDetail("Tray", visible ? "action=open-classic-overflow" : "action=close-classic-overflow");
                if (token.IsCancellationRequested || VisiblePanel(explorerPid) != panel) return false;
                if (expected is not null && (!ReferenceEquals(expected, Volatile.Read(ref _owned))
                    || !expected.Matches(explorer, panel))) return true;
                if (automatic && expected is not { CanAutoClose: true }) return false;
                expected?.MarkCloseIssued();
                invoke.Invoke();
                for (var attempt = 0; attempt < 10; attempt++)
                {
                    // An in-flight Invoke can finish after the caller stops waiting.
                    // Still account for a visible panel before honoring cancellation.
                    var currentPanel = VisiblePanel(explorerPid);
                    if (!visible && currentPanel == 0) return true;
                    if (visible && currentPanel != 0)
                    {
                        opened?.TryClaim(currentPanel);
                        return true;
                    }
                    await Task.Delay(40).ConfigureAwait(false);
                }
                return false;
            }
            catch (Exception exception) when (exception is OperationCanceledException
                or ElementNotAvailableException or ElementNotEnabledException or InvalidOperationException
                or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception or COMException)
            {
                return false;
            }
        });
        // Bound the caller's wait. Finish the handoff on the original UI context even if
        // Explorer was slow, before releasing the gate for another toggle.
        try { return await FinishAsync().WaitAsync(token); }
        catch (OperationCanceledException) { return false; }

        async Task<bool> FinishAsync()
        {
            try
            {
                var success = await work;
                if (success && !visible && expected is not null) EndSession(expected);
                if (success && opened is { Active: true } && hidden is not null)
                {
                    Volatile.Write(ref _owned, opened);
                    _ = WatchPanelAsync(opened, hidden, reveal is not null);
                    hidden = null;
                }
                return success;
            }
            finally
            {
                Volatile.Write(ref _toggle, null);
                toggle.TrySetResult(opened ?? expected);
                if (hidden is not null) _ = Task.Run(hidden.Dispose);
                lifetime.Dispose();
            }
        }
    }

    private static async Task WatchPanelAsync(ClassicTraySession session,
        BackgroundWinEventPump.WinEventSubscription hidden, bool fullHide)
    {
        try
        {
            var explorer = session.Explorer;
            var pid = explorer.ProcessId;
            var panel = session.Window;
            var tray = Native.FindWindowW("Shell_TrayWnd", null);
            if (!BelongsToExplorer(tray, pid) || !session.IsVisible(pid, VisiblePanel(pid))) return;
            using var hold = fullHide ? await ShellSurfaceService.RevealTaskbarAsync() : null;
            var deadline = Environment.TickCount64 + 10000;
            var holdingTaskbar = hold is not null;
            TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.LeftMouseButton);
            TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.RightMouseButton);
            while (ReferenceEquals(session, Volatile.Read(ref _owned)) && hidden.IsActive)
            {
                await Task.Delay(Environment.TickCount64 < deadline ? 120 : 500);
                if (!ReferenceEquals(session, Volatile.Read(ref _owned)) || !session.IsVisible(pid, VisiblePanel(pid))
                    || !BelongsToExplorer(tray, pid)) return;
                var foreground = TaskbarFullHideWindows.ReadForeground();
                var fullScreen = FullScreenWatcher.IsTrueFullScreenContext(foreground);
                if (holdingTaskbar && (fullScreen || Environment.TickCount64 >= deadline))
                {
                    hold?.Dispose();
                    holdingTaskbar = false;
                }
                if (!session.CanAutoClose || fullScreen || Volatile.Read(ref _toggle) is not null
                    || ShellSurfaceNativeMethods.HasHeldModifier()) continue;
                var clicked = TopBarNativeMethods.IsMouseButtonDown(TopBarNativeMethods.LeftMouseButton)
                    | TopBarNativeMethods.IsMouseButtonDown(TopBarNativeMethods.RightMouseButton);
                var outside = false;
                var inside = false;
                if (clicked && DockNativeMethods.GetCursorPos(out var cursor))
                {
                    var root = DockNativeMethods.GetAncestor(DesktopDoubleClickNativeMethods.WindowFromPoint(cursor),
                        DockNativeMethods.GaRoot);
                    outside = root != 0 && root != panel && root != tray;
                    inside = root == panel || root == tray;
                }
                if (!session.TryBeginDismiss(foreground, Native.ClassName(foreground),
                        TaskbarFullHideWindows.HasActiveTrayContextMenu([tray], pid, foreground, panel), outside, inside)) continue;
                var closed = await SetVisibleAsync(false, CancellationToken.None, session, automatic: true);
                RuntimeDiagnostics.RecordDetail("Tray", $"action=dismiss-classic-overflow closed={closed}");
                if (closed) return;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            RuntimeDiagnostics.RecordDetail("Tray", $"action=watch-classic-overflow error={exception.GetType().Name}");
        }
        finally
        {
            EndSession(session);
            // Unsubscribing can wait for the WinEvent thread.
            await Task.Run(hidden.Dispose);
        }
    }

    internal static bool CanOpen(CancellationToken token) =>
        !token.IsCancellationRequested
        && !ShellSurfaceNativeMethods.HasHeldModifier()
        && !FullScreenWatcher.IsTrueFullScreenContext(DockNativeMethods.GetForegroundWindow());

    private static bool BelongsToExplorer(nint window, uint explorerPid) =>
        window != 0 && TaskbarFullHideWindows.PidOf(window) == explorerPid;

    private static nint VisiblePanel(uint explorerPid)
    {
        var overflow = Native.FindWindowW("NotifyIconOverflowWindow", null);
        return explorerPid != 0 && BelongsToExplorer(overflow, explorerPid) && Native.IsWindowVisible(overflow) ? overflow : 0;
    }
}
