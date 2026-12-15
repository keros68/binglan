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
    private static int _opening;

    internal static bool IsSupported
    {
        get
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10)) return false;
            // Probe on demand. Full-hide can make a valid toolbar invisible, and Explorer
            // can recreate the entire hierarchy without restarting BingLan.
            var tray = Native.FindWindowW("Shell_TrayWnd", null);
            var pid = TaskbarFullHideWindows.PidOf(tray);
            nint Child(nint parent, string name) => pid != 0 && BelongsToExplorer(parent, pid)
                ? NativeMethods.FindWindowExW(parent, 0, name, null) : 0;
            var notify = Child(tray, "TrayNotifyWnd");
            var pinned = Child(Child(notify, "SysPager"), "ToolbarWindow32");
            var overflow = Child(Native.FindWindowW("NotifyIconOverflowWindow", null), "ToolbarWindow32");
            return TrayButtonRules.UseClassicTray(Environment.OSVersion.Version.Build,
                TaskbarFullHideWindows.PidOf(DockNativeMethods.GetShellWindow()), pid,
                TaskbarFullHideWindows.PidOf(pinned), TaskbarFullHideWindows.PidOf(overflow),
                TaskbarFullHideWindows.PidOf(Native.FindWindowW("TopLevelWindowForOverflowXamlIsland", null)));
        }
    }

    // The classic shell has no NotifyItemIcon XAML elements. Verify the app's registration
    // with the shell, then use the matching Explorer toolbar button's own default action.
    internal static TrayPanelEntry[] ReadAppButtons(TrayAppRequest request, CancellationToken token)
    {
        var explorer = TrayReader.ReadExplorerProcessId();
        if (explorer == 0 || !CanOpen(token)) return [];
        var pids = request.Hierarchy.Where(entry => entry.IsIdentityVerified).Select(entry => entry.ProcessId).ToHashSet();
        var dpi = TrayIconArtwork.SetThreadDpiAwarenessContext(-4);
        try
        {
            return ToButtons(ReadRegistrations(pids, token), request, explorer);
        }
        finally { if (dpi != 0) TrayIconArtwork.SetThreadDpiAwarenessContext(dpi); }
    }

    private static TrayPanelEntry[] ToButtons(IEnumerable<TrayRegisteredIcon> icons, TrayAppRequest request, uint explorer) =>
        icons.Select(icon => new TrayPanelEntry(
            new TrayIdentity(explorer, icon.Key), request.Profile.DisplayName, "classic", null,
            OwnerProcessId: icon.ProcessId, ExecutablePath: request.ExecutablePath)).ToArray();

    internal static Task<string> InvokeTargetAsync(TrayAppRequest request, TrayPanelEntry entry,
        IReadOnlySet<uint> processIds, CancellationToken cancellationToken, bool userSelected) =>
        TrayReader.RunActionAsync(token => Task.FromResult(InvokeTarget(request, entry, processIds, token, userSelected)),
            cancellationToken, TimeSpan.FromSeconds(2));

    private static string InvokeTarget(TrayAppRequest request, TrayPanelEntry entry,
        IReadOnlySet<uint> processIds, CancellationToken token, bool userSelected)
    {
        if (!IsSupported || !CanOpen(token)) return "unavailable";
        var dpi = TrayIconArtwork.SetThreadDpiAwarenessContext(-4);
        try
        {
            var pid = TrayReader.ReadExplorerProcessId();
            if (pid == 0 || TaskbarFullHideWindows.ReadExplorerStart(pid) is null) return "unavailable";
            if (pid != entry.Identity.ExplorerProcessId || !request.HasSameInstances(entry.OwnerProcessId))
                return "owner-changed";
            var icons = ReadRegistrations(processIds, token);
            if (icons.Count == 0) return "unresolved-owner";
            var icon = icons.FirstOrDefault(candidate => candidate.Key == entry.Identity.RuntimeId);
            if (icon is null || !request.VerifyButtons(entry, ToButtons(icons, request, pid), processIds, userSelected))
                return "owner-changed";

            var buttons = new List<AutomationElement>();
            var tray = Native.FindWindowW("Shell_TrayWnd", null);
            if (BelongsToExplorer(tray, pid))
                ReadButtons(NativeMethods.FindWindowExW(tray, 0, "TrayNotifyWnd", null), pid, buttons, token);
            var overflow = Native.FindWindowW("NotifyIconOverflowWindow", null);
            if (BelongsToExplorer(overflow, pid) && Native.IsWindowVisible(overflow))
                ReadButtons(overflow, pid, buttons, token);

            var slots = buttons.Select(button => ToIconBounds(button.Current.BoundingRectangle)).ToArray();
            var index = TrayAccessibleFilterRules.FindClassicButton(ToIconBounds(icon.Bounds), slots);
            if (index < 0) return "no-visible-button";
            var button = buttons[index];
            if (!button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)
                || pattern is not InvokePattern invoke) return "invoke-unavailable";

            var current = button.Current;
            if (current.ProcessId != pid || !current.IsEnabled || current.IsOffscreen
                || TrayAccessibleFilterRules.IsOverflowChevronName(current.Name)
                || TaskbarFullHideWindows.PidOf(icon.Owner) != icon.ProcessId
                || TrayIconArtwork.ReadRegisteredBounds(icon.Owner, icon.IconId, Guid.Empty) is not { } bounds
                || !TrayIconArtwork.MatchBounds(bounds, icon.Bounds)
                || !TrayAccessibleFilterRules.MatchesSameSlot(ToIconBounds(current.BoundingRectangle), slots[index])
                || TrayReader.ReadExplorerProcessId() != pid || !CanOpen(token)) return "element-unavailable";
            if (Dock.WindowCommandService.FindShownWindow(processIds) != 0) return "already-visible";
            token.ThrowIfCancellationRequested();
            invoke.Invoke();
            return "invoked";
        }
        catch (Exception exception) when (IsRecoverableAccessibilityFailure(exception)
            || exception is ElementNotAvailableException or ElementNotEnabledException or NotSupportedException
                or System.ComponentModel.Win32Exception)
        {
            return "element-unavailable";
        }
        finally { if (dpi != 0) TrayIconArtwork.SetThreadDpiAwarenessContext(dpi); }
    }

    private static List<TrayRegisteredIcon> ReadRegistrations(IReadOnlySet<uint> processIds, CancellationToken token)
    {
        var found = new List<TrayRegisteredIcon>();
        var checkedWindows = 0;
        var complete = Native.EnumWindows((window, _) =>
        {
            if (token.IsCancellationRequested) return false;
            if (Native.GetWindowThreadProcessId(window, out var owner) == 0 || !processIds.Contains(owner)) return true;
            // Bound shell queries to 64 target windows and IDs 0 (Qt/Weixin) and 1.
            // Other IDs and GUID-only registrations require the native picker.
            if (++checkedWindows > 64) return false;
            for (uint id = 0; id <= 1; id++)
            {
                if (TrayIconArtwork.ReadRegisteredBounds(window, id, Guid.Empty) is not { } bounds) continue;
                found.Add(new TrayRegisteredIcon(window, owner, id, Guid.Empty, bounds));
            }
            return true;
        }, 0);
        return complete && !token.IsCancellationRequested ? found : [];
    }

    private static void ReadButtons(nint root, uint pid, List<AutomationElement> buttons, CancellationToken token)
    {
        if (!BelongsToExplorer(root, pid)) return;
        var toolbars = new List<nint>();
        Native.EnumChildWindows(root, (child, _) =>
        {
            if (Native.ClassName(child) == "ToolbarWindow32" && BelongsToExplorer(child, pid)
                && Native.IsWindowVisible(child)) toolbars.Add(child);
            return !token.IsCancellationRequested;
        }, 0);
        var condition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
        foreach (var toolbar in toolbars)
        {
            token.ThrowIfCancellationRequested();
            var items = AutomationElement.FromHandle(toolbar).FindAll(TreeScope.Children, condition);
            foreach (AutomationElement item in items)
            {
                var current = item.Current;
                if (current.ProcessId == pid && current.IsEnabled && !current.IsOffscreen
                    && !TrayAccessibleFilterRules.IsOverflowChevronName(current.Name)) buttons.Add(item);
            }
        }
    }

    internal static bool IsVisible => IsOpen(TrayReader.ReadExplorerProcessId()) && IsSupported;

    internal static Task<bool> TryOpenAsync(CancellationToken cancellationToken) =>
        SetVisibleAsync(true, cancellationToken);

    internal static Task<bool> TryCloseAsync(CancellationToken cancellationToken) =>
        SetVisibleAsync(false, cancellationToken);

    private static async Task<bool> SetVisibleAsync(bool visible, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return false;
        var requestedExplorer = TrayReader.ReadExplorerProcessId();
        if (!visible && !IsOpen(requestedExplorer)) return true;
        if (!IsSupported) return !visible;
        if (!CanOpen(cancellationToken)) return false;
        using var reveal = visible ? await ShellSurfaceService.RevealTaskbarAsync() : null;
        if (reveal is { Ready: false } || cancellationToken.IsCancellationRequested
            || Interlocked.CompareExchange(ref _opening, 1, 0) != 0) return false;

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
                    || TaskbarFullHideWindows.ReadExplorerStart(explorerPid) is null)
                    return false;
                if (IsOpen(explorerPid) == visible) return true;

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
                    || !current.IsEnabled || current.IsOffscreen
                    || !button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)
                    || pattern is not InvokePattern invoke) return false;

                if (!CanOpen(token) || !BelongsToExplorer(chevron, explorerPid)
                    || TrayReader.ReadExplorerProcessId() != explorerPid) return false;
                // The chevron toggles. Explorer can dismiss the picker while UIA resolves it.
                if (IsOpen(explorerPid) == visible) return true;
                if (visible) _ = DockNativeMethods.AllowSetForegroundWindow(explorerPid);
                RuntimeDiagnostics.RecordDetail("Tray", visible ? "action=open-classic-overflow" : "action=close-classic-overflow");
                invoke.Invoke();
                for (var attempt = 0; attempt < 10; attempt++)
                {
                    if (token.IsCancellationRequested) return false;
                    if (IsOpen(explorerPid) == visible) return true;
                    await Task.Delay(40, token).ConfigureAwait(false);
                }
                return false;
            }
            catch (Exception exception) when (exception is OperationCanceledException
                or ElementNotAvailableException or ElementNotEnabledException or InvalidOperationException
                or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception or COMException)
            {
                return false;
            }
            finally
            {
                Volatile.Write(ref _opening, 0);
            }
        });
        // A stalled accessibility provider retains the gate until it returns. Cancellation
        // is checked after discovery so it cannot dispatch a late toggle after the caller leaves.
        try { return await work.WaitAsync(token); }
        catch (OperationCanceledException) { return false; }
        finally
        {
            if (work.IsCompleted) lifetime.Dispose();
            else _ = work.ContinueWith(_ => lifetime.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    internal static bool CanOpen(CancellationToken token) =>
        !token.IsCancellationRequested
        && !ShellSurfaceNativeMethods.HasHeldModifier()
        && !FullScreenWatcher.IsTrueFullScreenContext(DockNativeMethods.GetForegroundWindow());

    private static bool BelongsToExplorer(nint window, uint explorerPid) =>
        window != 0 && TaskbarFullHideWindows.PidOf(window) == explorerPid;

    private static bool IsOpen(uint explorerPid)
    {
        var overflow = Native.FindWindowW("NotifyIconOverflowWindow", null);
        return explorerPid != 0 && BelongsToExplorer(overflow, explorerPid) && Native.IsWindowVisible(overflow);
    }
}
