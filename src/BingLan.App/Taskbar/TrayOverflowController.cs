using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Tray;
using BingLan.Core.TopBar;

namespace BingLan.App.Taskbar;

/// <summary>Opens the Windows-owned overflow panel on demand without persistent hooks or polling.</summary>
internal sealed class TrayOverflowController : IDisposable
{
    private const uint GaRoot = 2;
    private const int ClaimWindowMs = 2000;
    private const int BootstrapClaimWindowMs = 8000;
    private const string PanelClass = "TopLevelWindowForOverflowXamlIsland";
    private static readonly TimeSpan UiaWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SessionPollInterval = TimeSpan.FromMilliseconds(200);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly int _slowUiaMs;
    private readonly Action<string> _log;
    private DispatcherTimer? _sessionTimer;
    private Task<string>? _uiaCall;
    private Task? _lateBootstrapCleanup;
    private bool _bootstrapping;
    // The button matched while opening; focus is inside the panel when closing it.
    private int[]? _chevronRuntimeId;
    private uint _explorerProcessId;
    private nint _previousForeground;
    private long _claimUntilTick;
    private int _opening;
    private bool _ownsPanel;
    private bool _stopping;
    private bool _disposed;

    /// <param name="slowUiaMs">Test-only delay before each UIA toggle, to exercise late cancellation and hangs.</param>
    internal TrayOverflowController(int slowUiaMs = 0, Action<string>? log = null)
    {
        _slowUiaMs = slowUiaMs;
        _log = log ?? (message => System.Diagnostics.Debug.WriteLine(message));
    }

    internal static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    internal static bool IsVisible
    {
        get
        {
            var window = TaskbarNativeMethods.FindWindowW(PanelClass, null);
            return window != 0 && DockNativeMethods.IsWindowVisible(window);
        }
    }

    internal bool IsStopping => _stopping;
    internal bool IsBootstrapping => _bootstrapping || _lateBootstrapCleanup is { IsCompleted: false };

    /// <summary>True while the panel on screen was opened by this controller.</summary>
    internal bool OwnsPanel => _ownsPanel && IsVisible;

    /// <summary>True while a UIA toggle call has been issued and not yet returned.</summary>
    internal bool IsInvoking => _uiaCall is { IsCompleted: false };

    internal Task<string> OpenAsync(bool invokeButton = true) =>
        OpenAsync(invokeButton, 0, 0, null, CancellationToken.None);

    internal async Task<(bool Closed, bool NoChevron)> BootstrapAsync(
        nint panel, uint explorerProcessId, Action onAttempt, CancellationToken cancellationToken)
    {
        if (_disposed || _stopping || _opening != 0 || IsBootstrapping || IsInvoking) return (false, false);
        var result = await OpenAsync(true, panel, explorerProcessId, onAttempt, cancellationToken);
        if (_lateBootstrapCleanup is { } cleanup) await cleanup.WaitAsync(cancellationToken);
        return (!IsVisible, result == "no-chevron");
    }

    private async Task<string> OpenAsync(bool invokeButton, nint panel, uint explorerProcessId, Action? onAttempt,
        CancellationToken cancellationToken)
    {
        if (_disposed || _stopping) return "disposed";
        if (IsInvoking) return "pending";
        if (IsBootstrapping || Interlocked.CompareExchange(ref _opening, 1, 0) != 0) return "busy";
        _bootstrapping = panel != 0;
        var bootstrap = _bootstrapping;
        if (bootstrap) _lateBootstrapCleanup = null;
        var opened = false;
        var inputSent = false;
        Task<string>? pendingOpen = null;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var token = operation.Token;
        TaskbarFullHideController.Reveal? reveal = null;
        BootstrapFocus? focus = null;
        try
        {
            if (!IsSupported) return "unsupported-build";
            if (IsVisible) return "already-open";
            if (bootstrap && DockNativeMethods.GetForegroundWindow() != panel) return "focus-changed";
            reveal = await Services.ShellSurfaceService.RevealTaskbarAsync();
            if (reveal is { Ready: false }) return "taskbar-unavailable";
            token.ThrowIfCancellationRequested();
            if (IsVisible) return "already-open";
            var tray = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
            if (tray == 0) return "taskbar-missing";
            TrackExplorerInstance(tray);
            if (bootstrap && (_explorerProcessId != explorerProcessId || DockNativeMethods.GetForegroundWindow() != panel))
                return "focus-changed";

            _sessionTimer?.Stop();
            _ownsPanel = false;
            Interlocked.Exchange(ref _claimUntilTick, 0);
            _previousForeground = DockNativeMethods.GetForegroundWindow();
            if (bootstrap) focus = new BootstrapFocus(panel, tray, explorerProcessId,
                () => _dispatcher.BeginInvoke(DispatcherPriority.Send, onAttempt!));
            if (invokeButton)
            {
                var direct = await SetPanelVisibilityAsync(false, token, useFocusedElement: false, focus, revealTaskbar: false);
                if (direct == "pending") pendingOpen = _uiaCall;
                if (direct is not ("missing" or "unavailable"))
                {
                    opened = await ObserveOpenAsync(direct, focus, 800, token);
                    return opened ? "opened" : OpenFailure(direct);
                }
                if (bootstrap && direct == "missing"
                    && await Task.Run(() => HasOverflowChevron(explorerProcessId), token) == false)
                {
                    return "no-chevron";
                }
            }

            token.ThrowIfCancellationRequested();
            if (focus is not null && !focus.CanOpen(useFocusedElement: false)) return "focus-changed";
            // Win+B injected toward an elevated window would be dropped without an error.
            if (ShellSurfaceNativeMethods.IsForegroundElevated()) return "elevated-foreground";
            if (!ShellSurfaceNativeMethods.SendChord(0x5B, 0x42)) return "rejected";
            inputSent = true;
            onAttempt?.Invoke();
            if (!invokeButton) return "injected-failure";
            var focusDeadline = Environment.TickCount64 + 1500;
            while (Environment.TickCount64 < focusDeadline)
            {
                await Task.Delay(100, token);
                if (!IsTaskbarForeground())
                {
                    var foreground = DockNativeMethods.GetForegroundWindow();
                    if (foreground == _previousForeground || foreground == 0) continue;
                    return "focus-changed";
                }
                var invoked = await SetPanelVisibilityAsync(false, token, useFocusedElement: true, focus, revealTaskbar: false);
                if (invoked is "missing" or "unavailable") continue;
                if (invoked == "pending") pendingOpen = _uiaCall;
                opened = await ObserveOpenAsync(invoked, focus, bootstrap ? 800 : ClaimWindowMs, token);
                return opened ? "opened" : OpenFailure(invoked);
            }
            return "button-missing";
        }
        catch (OperationCanceledException) { return "cancelled"; }
        finally
        {
            try
            {
                if (bootstrap && focus is not null)
                {
                    // Keep the reveal through the on-time close. A late provider call
                    // cannot hold the taskbar visible or allow a second open request.
                    operation.Cancel();
                    await FinishBootstrapAsync(focus, inputSent, pendingOpen);
                }
                else
                {
                    var claimPending = IsInvoking || Environment.TickCount64 <= Interlocked.Read(ref _claimUntilTick);
                    if (!opened && !IsVisible && !claimPending)
                    {
                        _ownsPanel = false;
                        _sessionTimer?.Stop();
                        if (inputSent) await RestoreAfterInputAsync();
                        else RestoreForeground();
                    }
                }
            }
            finally
            {
                reveal?.Dispose();
                _bootstrapping = false;
                Volatile.Write(ref _opening, 0);
            }
        }
    }

    private static string OpenFailure(string result) => result switch
    {
        "invoked" => "panel-missing",
        "state-changed" => "already-open",
        _ => result
    };

    private async Task<bool> ObserveOpenAsync(string result, BootstrapFocus? focus, int waitMs,
        CancellationToken cancellationToken)
    {
        if (focus is null && result is ("invoked" or "pending" or "toggle-unconfirmed"))
            StartSessionMonitor();
        if (result != "invoked") return false;
        if (focus is null) _ownsPanel = true;
        var deadline = Environment.TickCount64 + waitMs;
        while (!IsVisible && Environment.TickCount64 < deadline)
        {
            if (focus is not null && !focus.IsCurrentExplorer) return false;
            focus?.ObserveForeground();
            await Task.Delay(25);
        }
        if (!IsVisible || focus is { IsCurrentExplorer: false }) return false;
        _ownsPanel = true;
        if (focus is null)
        {
            Interlocked.Exchange(ref _claimUntilTick, 0);
        }
        else
        {
            // Explorer can show the popup HWND before its accessibility children are ready.
            for (var check = 0; check < 6; check++)
            {
                focus.ObserveForeground();
                await Task.Delay(25, cancellationToken);
            }
            if (IsVisible && focus.IsCurrentExplorer)
            {
                var capture = TrayReader.StartVisibleOverflowBindingCapture(_explorerProcessId, cancellationToken);
                try
                {
                    var captureDeadline = Environment.TickCount64 + 250;
                    while (!capture.IsCompleted && IsVisible && focus.IsCurrentExplorer
                        && !cancellationToken.IsCancellationRequested
                        && Environment.TickCount64 < captureDeadline)
                    {
                        focus.ObserveForeground();
                        await Task.WhenAny(capture, Task.Delay(25, cancellationToken));
                    }
                }
                finally
                {
                    // Discard any late writes once we stop observing or prepare to close the popup.
                    TrayReader.InvalidateOverflowBindingCapture();
                }
            }
        }
        return true;
    }

    private async Task FinishBootstrapAsync(BootstrapFocus focus, bool inputSent, Task<string>? pendingOpen)
    {
        try
        {
            if (focus.IsCurrentExplorer && Volatile.Read(ref _claimUntilTick) != 0 && IsVisible && !IsInvoking)
            {
                _ownsPanel = true;
                if (await CloseOwnedPanelCoreAsync(focus, revealTaskbar: false))
                    Interlocked.Exchange(ref _claimUntilTick, 0);
            }
            else if (_ownsPanel && !IsVisible)
            {
                Interlocked.Exchange(ref _claimUntilTick, 0);
            }
            if (inputSent && Volatile.Read(ref _claimUntilTick) == 0 && !focus.UserSwitchedAway)
                await RestoreAfterInputAsync(focus);
        }
        finally
        {
            var pending = _uiaCall is { IsCompleted: false } ? _uiaCall : pendingOpen;
            if (pending is not null || Volatile.Read(ref _claimUntilTick) != 0)
            {
                _lateBootstrapCleanup = FinishLateBootstrapAsync(pending, focus);
            }
            else
            {
                EndBootstrap(focus);
            }
        }
    }

    private async Task FinishLateBootstrapAsync(Task<string>? pending, BootstrapFocus focus)
    {
        try
        {
            // Observe even while the provider is blocked. After the observation
            // window, wait for its return without polling or holding a reveal.
            var waitUntil = Environment.TickCount64 + BootstrapClaimWindowMs;
            var dismissedWhilePending = false;
            while (pending is { IsCompleted: false } && focus.IsCurrentExplorer && Environment.TickCount64 < waitUntil)
            {
                focus.ObserveForeground();
                if (!dismissedWhilePending && Volatile.Read(ref _claimUntilTick) != 0 && IsVisible)
                {
                    var panel = TaskbarNativeMethods.FindWindowW(PanelClass, null);
                    dismissedWhilePending = ShellSurfaceNativeMethods.DismissForegroundPopupWithEscape(panel);
                    _ownsPanel = true;
                }
                await Task.WhenAny(pending, Task.Delay(25));
            }

            if (pending is not null) await pending;
            if (!focus.IsCurrentExplorer || Volatile.Read(ref _claimUntilTick) == 0) return;
            var deadline = Interlocked.Read(ref _claimUntilTick);
            while (focus.IsCurrentExplorer)
            {
                focus.ObserveForeground();
                if (IsVisible)
                {
                    _ownsPanel = true;
                    await CloseOwnedPanelCoreAsync(focus, revealTaskbar: true);
                    return;
                }
                if (_ownsPanel || Environment.TickCount64 >= deadline) return;
                await Task.Delay(25);
            }
        }
        catch (Exception exception)
        {
            _log($"OVERFLOW late cleanup={exception.GetType().Name}");
        }
        finally
        {
            EndBootstrap(focus);
        }
    }

    private void EndBootstrap(BootstrapFocus focus)
    {
        if (!focus.IsCurrentExplorer || !IsVisible) _ownsPanel = false;
        Interlocked.Exchange(ref _claimUntilTick, 0);
        RestoreForeground(focus);
    }

    private sealed class BootstrapFocus(nint panel, nint tray, uint explorerProcessId, Action onAttempt)
    {
        private int _userSwitchedAway;
        internal bool UserSwitchedAway => Volatile.Read(ref _userSwitchedAway) != 0;
        internal bool IsCurrentExplorer => TrayReader.ReadExplorerProcessId() == explorerProcessId;

        internal void MarkAttempt() => onAttempt();

        internal bool CanOpen(bool useFocusedElement)
        {
            var foreground = ObserveForeground();
            return !UserSwitchedAway && (useFocusedElement ? BelongsTo(foreground, tray) : foreground == panel);
        }

        internal nint ObserveForeground()
        {
            var foreground = DockNativeMethods.GetForegroundWindow();
            var leftPressed = TopBarNativeMethods.IsMouseButtonDown(TopBarNativeMethods.LeftMouseButton);
            var rightPressed = TopBarNativeMethods.IsMouseButtonDown(TopBarNativeMethods.RightMouseButton);
            var clickedOutside = (leftPressed || rightPressed) && DockNativeMethods.GetCursorPos(out var cursor)
                && !BelongsTo(DesktopDoubleClickNativeMethods.WindowFromPoint(cursor), panel);
            if (clickedOutside || (foreground != 0 && foreground != panel && !BelongsTo(foreground, tray)
                && !BelongsTo(foreground, TaskbarNativeMethods.FindWindowW(PanelClass, null))))
                Volatile.Write(ref _userSwitchedAway, 1);
            return foreground;
        }
    }

    private void TrackExplorerInstance(nint tray)
    {
        DockNativeMethods.GetWindowThreadProcessId(tray, out var processId);
        if (processId == _explorerProcessId) return;
        _explorerProcessId = processId;
        Volatile.Write(ref _chevronRuntimeId, null);
    }

    /// <summary>
    /// Runs at most one UIA toggle at a time. Invoke cannot be cancelled once issued,
    /// so cancellation and the expected panel state are re-checked just before it;
    /// the remaining race is the provider call itself. A call that outlives the wait
    /// is reported as "pending" and still blocks the next toggle.
    /// </summary>
    private Task<string> InvokeAsync(bool expectVisible, CancellationToken cancellationToken) =>
        SetPanelVisibilityAsync(expectVisible, cancellationToken, useFocusedElement: false, focus: null, revealTaskbar: expectVisible);

    private async Task<string> SetPanelVisibilityAsync(bool expectVisible, CancellationToken cancellationToken,
        bool useFocusedElement, BootstrapFocus? focus, bool revealTaskbar)
    {
        _dispatcher.VerifyAccess();
        if (IsInvoking) return "pending";
        using var reveal = revealTaskbar ? await Services.ShellSurfaceService.RevealTaskbarAsync() : null;
        if (reveal is { Ready: false }) return "taskbar-unavailable";
        if (IsInvoking) return "pending";
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = request.Token;
        var processId = _explorerProcessId;
        var call = Task.Run(() => InvokeButton(expectVisible, useFocusedElement, processId, focus, token));
        _uiaCall = call;
        if (focus is null)
        {
            if (await Task.WhenAny(call, Task.Delay(UiaWait)) == call) return await call;
        }
        else
        {
            var deadline = Environment.TickCount64 + (long)UiaWait.TotalMilliseconds;
            while (!call.IsCompleted && Environment.TickCount64 < deadline)
            {
                focus.ObserveForeground();
                await Task.WhenAny(call, Task.Delay(25));
            }
            if (call.IsCompleted) return await call;
        }
        // A timed-out search may finish later, but may no longer issue a toggle.
        request.Cancel();
        return "pending";
    }

    private string InvokeButton(bool expectVisible, bool useFocusedElement, uint explorerProcessId,
        BootstrapFocus? focus, CancellationToken cancellationToken)
    {
        var dispatched = false;
        try
        {
            if (_slowUiaMs > 0) Thread.Sleep(_slowUiaMs);
            if (cancellationToken.IsCancellationRequested) return "cancelled";
            var button = FindChevron(explorerProcessId, useFocusedElement, Volatile.Read(ref _chevronRuntimeId), out var match, out _);
            if (button is null || !button.Current.IsEnabled
                || !button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern) || pattern is not InvokePattern invoke)
                return "missing";

            var runtimeId = button.GetRuntimeId();
            if (cancellationToken.IsCancellationRequested || TrayReader.ReadExplorerProcessId() != explorerProcessId)
                return "cancelled";
            if (!expectVisible && focus is not null && !focus.CanOpen(useFocusedElement)) return "focus-changed";
            // This UIA action toggles in both directions. Recheck the native state
            // after discovery, immediately before sending the action.
            if (IsVisible != expectVisible) return "state-changed";
            Volatile.Write(ref _chevronRuntimeId, runtimeId);
            _log($"OVERFLOW invoke expect-visible={expectVisible} match={match}");
            if (!expectVisible)
            {
                focus?.MarkAttempt();
                ClaimOpening(focus);
            }
            dispatched = true;
            invoke.Invoke();
            return "invoked";
        }
        catch (Exception exception) when (IsUiaFailure(exception))
        {
            _log($"OVERFLOW UIA unavailable={exception.GetType().Name}");
            return dispatched ? "toggle-unconfirmed" : "unavailable";
        }
        finally
        {
            if (dispatched && !expectVisible) ClaimOpening(focus);
        }
    }

    private void ClaimOpening(BootstrapFocus? focus) =>
        Interlocked.Exchange(ref _claimUntilTick,
            Environment.TickCount64 + (focus is null ? ClaimWindowMs : BootstrapClaimWindowMs));

    internal static bool? HasOverflowChevron(uint explorerProcessId)
    {
        var button = FindChevron(explorerProcessId, useFocusedElement: false, remembered: null, out _,
            out var hasChevron, probe: true);
        return button is not null ? true : hasChevron;
    }

    internal static System.Windows.Rect? TryReadChevronBounds(uint explorerProcessId)
    {
        if (explorerProcessId == 0) return null;
        var button = FindChevron(explorerProcessId, useFocusedElement: false, remembered: null, out _, out _, probe: false);
        if (button is null) return null;
        try
        {
            var bounds = button.Current.BoundingRectangle;
            return bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0 ? null : bounds;
        }
        catch (Exception exception) when (IsUiaFailure(exception))
        {
            return null;
        }
    }

    private static AutomationElement? FindChevron(
        uint explorerProcessId, bool useFocusedElement, int[]? remembered, out string match, out bool? hasChevron,
        bool probe = false)
    {
        match = "";
        hasChevron = null;
        var tray = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (tray == 0 || DockNativeMethods.GetWindowThreadProcessId(tray, out var processId) == 0
            || processId != explorerProcessId) return null;
        var readCompleteTree = true;
        var sawPinnedIcon = false;
        var sawChevronCandidate = false;
        var condition = new OrCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, ChevronId),
            new PropertyCondition(AutomationElement.AutomationIdProperty, PinnedIconId));
        var focused = useFocusedElement ? AutomationElement.FocusedElement : null;
        foreach (var root in TrayReader.GetAutomationRoots(tray, processId).OrderBy(handle => handle == tray))
        {
            try
            {
                var elements = AutomationElement.FromHandle(root).FindAll(TreeScope.Descendants, condition);
                var candidates = new List<AutomationElement>(elements.Count);
                var buttons = new List<TrayButtonInfo>(elements.Count);
                var focusedIndex = -1;
                var rememberedIndex = -1;
                foreach (AutomationElement element in elements)
                {
                    try
                    {
                        var current = element.Current;
                        if (current.ProcessId != processId) continue;
                        var bounds = useFocusedElement || probe ? current.BoundingRectangle : System.Windows.Rect.Empty;
                        if (focusedIndex < 0 && focused is not null && Automation.Compare(element, focused))
                            focusedIndex = buttons.Count;
                        if (rememberedIndex < 0 && remembered is not null
                            && element.GetRuntimeId().AsSpan().SequenceEqual(remembered))
                            rememberedIndex = buttons.Count;
                        buttons.Add(new TrayButtonInfo(current.AutomationId, current.ClassName, current.Name,
                            bounds.IsEmpty ? double.NaN : bounds.Left, bounds.IsEmpty ? double.NaN : bounds.Right));
                        candidates.Add(element);
                    }
                    catch (Exception exception) when (IsUiaFailure(exception)) { readCompleteTree = false; }
                }
                var index = FindOverflowChevron(buttons, focusedIndex, rememberedIndex, out match);
                if (index >= 0) return candidates[index];
                if (!probe) continue;

                // An unnamed structural match permits Win+B discovery only.
                // The toggle still requires Explorer to focus the same candidate.
                if (FindStructuralChevron(buttons) >= 0) hasChevron = true;
                sawPinnedIcon |= buttons.Any(button => button.AutomationId == PinnedIconId);
                sawChevronCandidate |= buttons.Any(IsChevronCandidate);
            }
            catch (Exception exception) when (IsUiaFailure(exception)) { readCompleteTree = false; }
        }
        if (probe && hasChevron is null && readCompleteTree && sawPinnedIcon && !sawChevronCandidate
            && DockNativeMethods.IsWindowEnabled(tray)) hasChevron = false;
        return null;
    }

    private static bool IsUiaFailure(Exception exception) => exception is ElementNotAvailableException
        or ElementNotEnabledException or InvalidOperationException or COMException or TimeoutException or ArgumentException;

    internal readonly record struct TrayButtonInfo(string AutomationId, string ClassName, string Name, double Left, double Right);

    private const string ChevronId = "SystemTrayIcon";
    private const string ChevronClass = "SystemTray.NormalButton";
    private const string PinnedIconId = "NotifyItemIcon";
    // Verified localized names; other languages use the structural match below.
    private static readonly string[] KnownChevronNames = ["显示隐藏的图标", "Show hidden icons"];

    /// <summary>
    /// Index of the "show hidden icons" button in <paramref name="buttons"/> (tree order),
    /// or -1. A known name matches directly. Otherwise three independent facts must agree,
    /// so an unknown structure fails instead of toggling another icon (the IME mode
    /// button shares the same id and class): Win+B focused it, it is the first such
    /// button in the tree, and it sits before and outside the pinned app icons.
    /// <paramref name="rememberedIndex"/> is the element this controller already toggled
    /// in the current Explorer instance; closing reuses it because focus is in the panel.
    /// </summary>
    internal static int FindOverflowChevron(
        IReadOnlyList<TrayButtonInfo> buttons, int focusedIndex, int rememberedIndex, out string match)
    {
        match = "name";
        for (var index = 0; index < buttons.Count; index++)
        {
            var button = buttons[index];
            if (button.AutomationId == ChevronId && button.ClassName == ChevronClass
                && KnownChevronNames.Contains(button.Name, StringComparer.OrdinalIgnoreCase)) return index;
        }
        match = "remembered";
        if (rememberedIndex >= 0 && rememberedIndex < buttons.Count
            && buttons[rememberedIndex].AutomationId == ChevronId
            && buttons[rememberedIndex].ClassName == ChevronClass) return rememberedIndex;
        match = "focus";
        if (focusedIndex < 0 || focusedIndex >= buttons.Count) return -1;
        return FindStructuralChevron(buttons) == focusedIndex ? focusedIndex : -1;
    }

    private static bool IsChevronCandidate(TrayButtonInfo button) =>
        button.AutomationId == ChevronId && button.ClassName == ChevronClass;

    private static int FindStructuralChevron(IReadOnlyList<TrayButtonInfo> buttons)
    {
        var firstCandidate = -1;
        var firstPinned = -1;
        for (var index = 0; index < buttons.Count; index++)
        {
            if (firstCandidate < 0 && IsChevronCandidate(buttons[index]))
                firstCandidate = index;
            if (firstPinned < 0 && buttons[index].AutomationId == PinnedIconId) firstPinned = index;
        }
        // Without pinned icons the chevron cannot be told apart from the IME mode button.
        if (firstCandidate < 0 || firstPinned < 0 || firstCandidate > firstPinned) return -1;
        var candidate = buttons[firstCandidate];
        var pinned = buttons.Where(button => button.AutomationId == PinnedIconId
            && !double.IsNaN(button.Left) && !double.IsNaN(button.Right)).ToList();
        if (pinned.Count == 0 || double.IsNaN(candidate.Left) || double.IsNaN(candidate.Right)) return -1;
        // Left of all pinned icons, or right of all of them on a right-to-left taskbar.
        var outside = candidate.Right <= pinned.Min(button => button.Left) + 1
            || candidate.Left >= pinned.Max(button => button.Right) - 1;
        return outside ? firstCandidate : -1;
    }

    /// <summary>Close path used by toggle and cycle checks; same gates as exit cleanup.</summary>
    internal Task<bool> CloseOwnedPanelAsync() => CloseOwnedPanelCoreAsync(null, revealTaskbar: true);

    private async Task<bool> CloseOwnedPanelCoreAsync(BootstrapFocus? focus, bool revealTaskbar)
    {
        if (IsVisible && (focus is null || focus.IsCurrentExplorer))
        {
            var result = await SetPanelVisibilityAsync(true, CancellationToken.None, useFocusedElement: false, focus, revealTaskbar);
            if (result is ("invoked" or "pending" or "toggle-unconfirmed"))
                await WaitForCloseAsync(focus, 1000);
            if (focus is not null && focus.IsCurrentExplorer && IsVisible)
            {
                var panel = TaskbarNativeMethods.FindWindowW(PanelClass, null);
                focus.ObserveForeground();
                _ = ShellSurfaceNativeMethods.DismissForegroundPopupWithEscape(panel);
                await WaitForCloseAsync(focus, 500);
            }
            if (IsVisible && (focus is null || focus.IsCurrentExplorer)) return false;
        }

        _ownsPanel = false;
        if (focus is null)
        {
            Interlocked.Exchange(ref _claimUntilTick, 0);
            _sessionTimer?.Stop();
            RestoreForeground();
        }
        return true;
    }

    private static async Task WaitForCloseAsync(BootstrapFocus? focus, int waitMs)
    {
        var deadline = Environment.TickCount64 + waitMs;
        while (IsVisible && (focus is null || focus.IsCurrentExplorer) && Environment.TickCount64 < deadline)
        {
            focus?.ObserveForeground();
            await Task.Delay(25);
        }
    }

    // Active only while a panel session or late-open claim window is live; idle otherwise.
    private void StartSessionMonitor()
    {
        if (_disposed || _stopping) return;
        if (_sessionTimer is null)
        {
            _sessionTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = SessionPollInterval
            };
            _sessionTimer.Tick += (_, _) => MonitorSession();
        }
        _sessionTimer.Start();
    }

    private void MonitorSession()
    {
        if (_disposed || _stopping)
        {
            _sessionTimer?.Stop();
            return;
        }
        if (Volatile.Read(ref _opening) != 0) return;

        var visible = IsVisible;
        var claimActive = IsInvoking || Environment.TickCount64 <= Interlocked.Read(ref _claimUntilTick);
        if (visible)
        {
            if (!_ownsPanel && claimActive)
            {
                _ownsPanel = true;
                Interlocked.Exchange(ref _claimUntilTick, 0);
            }
            return;
        }

        if (_ownsPanel)
        {
            _ownsPanel = false;
            Interlocked.Exchange(ref _claimUntilTick, 0);
            _sessionTimer?.Stop();
            RestoreForeground();
            return;
        }

        if (!claimActive)
        {
            _sessionTimer?.Stop();
            RestoreForeground();
        }
    }

    private static bool IsTaskbarForeground()
    {
        var tray = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
        return BelongsTo(DockNativeMethods.GetForegroundWindow(), tray);
    }

    // Explorer can focus its Composition bridge child instead of the top-level
    // taskbar/overflow HWND. GA_ROOT preserves this ownership boundary.
    private static bool BelongsTo(nint window, nint surface) => surface != 0
        && (window == surface || DockNativeMethods.GetAncestor(window, GaRoot) == surface);

    private void RestoreForeground(BootstrapFocus? focus = null)
    {
        var previous = _previousForeground;
        _previousForeground = 0;
        // A user who has switched to another app, or opened a tray icon's menu,
        // keeps that focus. A destroyed original window is not re-activated.
        if (previous == 0 || !DockNativeMethods.IsWindow(previous)) return;
        var foreground = focus?.ObserveForeground() ?? DockNativeMethods.GetForegroundWindow();
        var panel = TaskbarNativeMethods.FindWindowW(PanelClass, null);
        var shellForeground = IsTaskbarForeground() || BelongsTo(foreground, panel);
        if (focus is not null && (!focus.IsCurrentExplorer
            || !TrayOverflowBootstrapRules.CanRestoreFocus(previous, foreground, shellForeground, focus.UserSwitchedAway)))
            return;
        if (!_disposed && IsInvoking && (foreground == previous || shellForeground))
            _previousForeground = previous;
        if (shellForeground)
        {
            _log($"OVERFLOW restore-focus={DockNativeMethods.SetForegroundWindow(previous)}");
        }
    }

    private async Task RestoreAfterInputAsync(BootstrapFocus? focus = null)
    {
        // SendInput acceptance precedes Explorer focus changes. Keep the original
        // target for up to 500 ms; a user focus change still takes priority.
        for (var check = 0; check < 10 && _previousForeground != 0; check++)
        {
            if (IsTaskbarForeground()) break;
            var foreground = focus?.ObserveForeground() ?? DockNativeMethods.GetForegroundWindow();
            if (foreground != 0 && foreground != _previousForeground)
            {
                _log($"OVERFLOW preserve-focus previous={_previousForeground} current={foreground}");
                LogWindow(foreground);
                break;
            }
            await Task.Delay(50);
        }
        RestoreForeground(focus);
    }

    private void LogWindow(nint window)
    {
        var name = new System.Text.StringBuilder(256);
        DockNativeMethods.GetClassNameW(window, name, name.Capacity);
        DockNativeMethods.GetWindowThreadProcessId(window, out var processId);
        DockNativeMethods.GetWindowRect(window, out var rect);
        _log($"OVERFLOW foreground class={name} pid={processId} rect={rect.Left},{rect.Top},{rect.Right},{rect.Bottom} root={DockNativeMethods.GetAncestor(window, GaRoot)}");
    }

    /// <summary>
    /// Cancels pending work and closes the panel this controller opened. Returns
    /// "closed", or why cleanup is not finished: "open-pending"/"close-pending" when a
    /// UIA call has not returned (it cannot be aborted), "close-unconfirmed" or a UIA result.
    /// </summary>
    internal async Task<string> CloseAsync()
    {
        _stopping = true;
        _lifetime.Cancel();
        for (var check = 0; check < 60 && Volatile.Read(ref _opening) != 0; check++)
            await Task.Delay(50);
        if (Volatile.Read(ref _opening) != 0) return "open-pending";
        if (_lateBootstrapCleanup is { IsCompleted: false } cleanup
            && await Task.WhenAny(cleanup, Task.Delay(UiaWait)) != cleanup) return "open-pending";
        if (_uiaCall is { IsCompleted: false } call && await Task.WhenAny(call, Task.Delay(UiaWait)) != call)
            return "open-pending";

        if (_ownsPanel && IsVisible)
        {
            var result = await InvokeAsync(expectVisible: true, CancellationToken.None);
            if (result == "pending") return "close-pending";
            if (result is not ("invoked" or "state-changed")) return result;
            for (var check = 0; check < 20 && IsVisible; check++) await Task.Delay(50);
            if (IsVisible) return "close-unconfirmed";
        }
        _ownsPanel = false;
        Interlocked.Exchange(ref _claimUntilTick, 0);
        _sessionTimer?.Stop();
        RestoreForeground();
        return "closed";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sessionTimer?.Stop();
        _lifetime.Cancel();
        RestoreForeground();
        // A UIA call that never returned still holds the token; leave it to the GC.
        if (_uiaCall is null or { IsCompleted: true }) _lifetime.Dispose();
    }
}
