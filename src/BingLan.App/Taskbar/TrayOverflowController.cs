using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Tray;
using BingLan.Core.Dock;
using BingLan.Core.TopBar;

namespace BingLan.App.Taskbar;

internal readonly record struct TrayOverflowAnchor(
    PixelRect AnchorRect,
    PixelRect WorkArea,
    int GapPixels,
    int MarginPixels,
    bool PreferAbove,
    bool AlignRight);

/// <summary>Opens the Windows-owned overflow panel on demand without persistent hooks or polling.</summary>
internal sealed class TrayOverflowController : IDisposable
{
    private const uint GaRoot = 2;
    private const uint EventObjectLocationChange = 0x800B;
    private const int ClaimWindowMs = 2000;
    private const int BootstrapClaimWindowMs = 8000;
    private const int CrossMonitorReclampDelayMs = 120;
    private const string PanelClass = "TopLevelWindowForOverflowXamlIsland";
    private static readonly TimeSpan UiaWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SessionPollInterval = TimeSpan.FromMilliseconds(200);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly int _slowUiaMs;
    private readonly Action<string> _log;
    private DispatcherTimer? _sessionTimer;
    private CancellationTokenSource? _reclampCts;
    private TaskbarFullHideController.Reveal? _lateAnchoredLease;
    private PendingAnchoredIntent? _pendingAnchoredIntent;
    private Task<string>? _uiaCall;
    private uint _uiaCallExplorerPid;
    private Task? _lateBootstrapCleanup;
    private uint _bootstrapExplorerPid;
    private bool _bootstrapping;
    // The button matched while opening; focus is inside the panel when closing it.
    private int[]? _chevronRuntimeId;
    private uint _explorerProcessId;
    private long? _explorerStartTicks;
    private nint _previousForeground;
    private nint _anchoredPanelHandle;
    private long _claimUntilTick;
    private uint _claimExplorerPid;
    private int _opening;
    private bool _ownsPanel;
    private bool _ownsAnchoredPanel;
    private bool _stopping;
    private bool _disposed;

    private sealed record PendingAnchoredIntent(TrayOverflowAnchor Anchor, uint ExplorerPid, long ExplorerStartTicks);

    private sealed class UiaCallState
    {
        internal const int Searching = 0;
        internal const int Committed = 1;
        internal const int Abandoned = 2;
        internal int Phase = Searching;
    }

    /// <param name="slowUiaMs">Test-only delay before each UIA toggle, to exercise late cancellation and hangs.</param>
    internal TrayOverflowController(int slowUiaMs = 0, Action<string>? log = null)
    {
        _slowUiaMs = slowUiaMs;
        _log = log ?? (message => System.Diagnostics.Debug.WriteLine(message));
    }

    internal static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, TrayOverflowPlacementRules.MinimumSupportedBuild);

    internal static bool IsVisible => FindVisiblePanelWindow() != 0;

    internal static nint FindVisiblePanelWindow(uint expectedExplorerPid = 0)
    {
        var explorerPid = expectedExplorerPid != 0 ? expectedExplorerPid : TrayReader.ReadExplorerProcessId();
        for (nint window = NativeMethods.FindWindowExW(0, 0, PanelClass, null), count = 0;
             window != 0 && count < 8;
             window = NativeMethods.FindWindowExW(0, window, PanelClass, null), count++)
        {
            if (!NativeMethods.IsWindowVisible(window) || NativeMethods.IsWindowCloaked(window))
                continue;
            if (explorerPid != 0 && TaskbarFullHideWindows.PidOf(window) != explorerPid)
                continue;
            if (DockNativeMethods.GetWindowRect(window, out var rect) && rect.Right > rect.Left && rect.Bottom > rect.Top)
                return window;
        }
        return 0;
    }

    internal bool IsStopping => _stopping;
    internal bool IsOpening => Volatile.Read(ref _opening) != 0;
    internal bool IsBootstrapping
    {
        get
        {
            if (_bootstrapping) return true;
            if (_lateBootstrapCleanup is not { IsCompleted: false }) return false;
            var currentPid = TrayReader.ReadExplorerProcessId();
            return _bootstrapExplorerPid == 0 || currentPid == 0 || _bootstrapExplorerPid == currentPid;
        }
    }

    /// <summary>True while the panel on screen was opened by this controller.</summary>
    internal bool OwnsPanel => _ownsPanel && IsVisible
        && (_explorerProcessId == 0 || TrayReader.ReadExplorerProcessId() == _explorerProcessId);

    /// <summary>True while a committed UIA toggle call for the current Explorer has not yet returned.</summary>
    internal bool IsInvoking
    {
        get
        {
            if (_uiaCall is not { IsCompleted: false }) return false;
            var currentPid = TrayReader.ReadExplorerProcessId();
            return _uiaCallExplorerPid == 0 || currentPid == 0 || _uiaCallExplorerPid == currentPid;
        }
    }

    private bool ClaimMatchesCurrentExplorer()
    {
        var claimPid = Volatile.Read(ref _claimExplorerPid);
        var currentPid = TrayReader.ReadExplorerProcessId();
        return claimPid != 0 && currentPid != 0 && claimPid == currentPid;
    }

    internal bool HasPendingClaim =>
        IsInvoking || (Environment.TickCount64 <= Interlocked.Read(ref _claimUntilTick) && ClaimMatchesCurrentExplorer());

    internal Task<string> OpenAsync(bool invokeButton = true) =>
        OpenAsync(invokeButton, 0, 0, null, CancellationToken.None, anchor: null);

    internal Task<string> OpenAnchoredAsync(TrayOverflowAnchor anchor, CancellationToken cancellationToken = default) =>
        OpenAsync(invokeButton: true, panel: 0, explorerProcessId: 0, onAttempt: null, cancellationToken, anchor: anchor);

    internal async Task<(bool Closed, string Result)> BootstrapAsync(
        nint panel, uint explorerProcessId, Action onAttempt, CancellationToken cancellationToken)
    {
        if (_disposed || _stopping || _opening != 0 || IsBootstrapping || IsInvoking || HasPendingClaim)
            return (false, "busy");
        var result = await OpenAsync(true, panel, explorerProcessId, onAttempt, cancellationToken, anchor: null);
        if (_lateBootstrapCleanup is { } cleanup) await cleanup.WaitAsync(cancellationToken);
        return (!IsVisible, result);
    }

    private async Task<string> OpenAsync(bool invokeButton, nint panel, uint explorerProcessId, Action? onAttempt,
        CancellationToken cancellationToken, TrayOverflowAnchor? anchor)
    {
        if (_disposed || _stopping) return "disposed";
        if (HasPendingClaim) return "pending";
        if (IsBootstrapping || Interlocked.CompareExchange(ref _opening, 1, 0) != 0) return "busy";
        _bootstrapping = panel != 0;
        var bootstrap = _bootstrapping;
        var anchored = anchor is not null && !bootstrap;
        if (bootstrap)
        {
            _bootstrapExplorerPid = explorerProcessId;
            _lateBootstrapCleanup = null;
        }
        CancelPendingReclamp();
        using var silentBootstrapScope = bootstrap ? ShellSurfaceService.BeginSilentTrayBootstrapScope() : null;
        var opened = false;
        var inputSent = false;
        Task<string>? pendingOpen = null;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var token = operation.Token;
        TaskbarFullHideController.Reveal? reveal = null;
        Task<BackgroundWinEventPump.WinEventSubscription>? relocateHookTask = null;
        var relocateHookDisposed = 0;
        BootstrapFocus? focus = null;
        var movedByHook = 0;
        var hookMoveLock = new object();
        PixelRect movedOuter = default;
        PixelRect movedExpectedVisible = default;
        long? explorerStartTicks = null;
        ReleaseLateAnchoredLease();
        _pendingAnchoredIntent = null;

        void DetachRelocateHookAsync()
        {
            Volatile.Write(ref relocateHookDisposed, 1);
            var pendingHook = relocateHookTask;
            relocateHookTask = null;
            if (pendingHook is null) return;
            _ = pendingHook.ContinueWith(
                static task =>
                {
                    if (task.IsCompletedSuccessfully) task.Result.Dispose();
                },
                CancellationToken.None,
                TaskContinuationOptions.RunContinuationsAsynchronously,
                TaskScheduler.Default);
        }

        try
        {
            if (!IsSupported) return "unsupported-build";
            if (IsVisible) return "already-open";
            if (bootstrap && DockNativeMethods.GetForegroundWindow() != panel) return "focus-changed";
            // A bootstrap only needs taskbar input, never a visible taskbar: prepare the
            // overflow without revealing a fully hidden taskbar so syncing hidden icons
            // from the tray panel avoids flashing the native taskbar strip on screen.
            reveal = anchored || bootstrap
                ? await ShellSurfaceService.PrepareNativeTrayOverflowAsync()
                : await ShellSurfaceService.RevealTaskbarAsync();
            if (reveal is { Ready: false }) return "taskbar-unavailable";
            token.ThrowIfCancellationRequested();
            if (IsVisible) return "already-open";
            var tray = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
            if (tray == 0) return "taskbar-missing";
            TrackExplorerInstance(tray);
            if (bootstrap && (_explorerProcessId != explorerProcessId || DockNativeMethods.GetForegroundWindow() != panel))
                return "focus-changed";
            if (anchored)
            {
                explorerStartTicks = _explorerStartTicks;
                if (_explorerProcessId == 0 || explorerStartTicks is null) return "taskbar-missing";
            }

            _sessionTimer?.Stop();
            _ownsPanel = false;
            _ownsAnchoredPanel = anchored;
            _anchoredPanelHandle = 0;
            Interlocked.Exchange(ref _claimUntilTick, 0);
            _previousForeground = DockNativeMethods.GetForegroundWindow();
            if (bootstrap) focus = new BootstrapFocus(panel, tray, explorerProcessId,
                () => _dispatcher.BeginInvoke(DispatcherPriority.Send, onAttempt!));

            if (anchored)
            {
                var expectedPid = _explorerProcessId;
                var targetAnchor = anchor!.Value;
                _pendingAnchoredIntent = new PendingAnchoredIntent(targetAnchor, expectedPid, explorerStartTicks!.Value);
                _ = DockNativeMethods.AllowSetForegroundWindow(expectedPid);
                relocateHookTask = Task.Run(() => BackgroundWinEventPump.Shared.Subscribe(
                    TaskbarNativeMethods.EventObjectShow,
                    TaskbarNativeMethods.EventObjectUncloaked,
                    e => Volatile.Read(ref relocateHookDisposed) == 0
                        && e.Window != 0
                        && e.ObjectId == DockNativeMethods.ObjidWindow
                        && e.ChildId == 0
                        && (e.EventType == TaskbarNativeMethods.EventObjectShow
                            || e.EventType == TaskbarNativeMethods.EventObjectUncloaked
                            || e.EventType == EventObjectLocationChange),
                    e =>
                    {
                        if (Volatile.Read(ref relocateHookDisposed) != 0 || Volatile.Read(ref movedByHook) != 0) return;
                        if (ShellSurfaceNativeMethods.ClassNameOf(e.Window) != PanelClass) return;
                        if (TaskbarFullHideWindows.PidOf(e.Window) != expectedPid) return;
                        if (!NativeMethods.IsWindowVisible(e.Window) || NativeMethods.IsWindowCloaked(e.Window)) return;
                        if (!TryReadValidOuterRect(e.Window, out _)) return;
                        if (Interlocked.CompareExchange(ref movedByHook, 1, 0) != 0) return;
                        if (TryRelocateWindow(e.Window, targetAnchor, out var outerRect, out var expectedVis))
                        {
                            lock (hookMoveLock)
                            {
                                movedOuter = outerRect;
                                movedExpectedVisible = expectedVis;
                            }
                            _log($"OVERFLOW relocated-on-event event=0x{e.EventType:X} hwnd=0x{e.Window:X}");
                        }
                        else
                        {
                            Volatile.Write(ref movedByHook, 0);
                        }
                    },
                    processId: expectedPid));
                await Task.WhenAny(relocateHookTask, Task.Delay(120, token));
            }

            if (invokeButton)
            {
                var direct = await SetPanelVisibilityAsync(
                    false, token, useFocusedElement: false, focus, revealTaskbar: false, probeIfMissing: bootstrap || anchored);
                if (direct == "pending") pendingOpen = _uiaCall;
                if (direct is "no-chevron" or "search-timeout") return direct;
                if (direct is not ("missing" or "unavailable"))
                {
                    opened = await ObserveOpenAsync(direct, focus, 800, token);
                    if (opened && anchored)
                    {
                        DetachRelocateHookAsync();
                        var anchoredOutcome = await CompleteAnchoredOpenAsync(
                            Volatile.Read(ref movedByHook) != 0,
                            hookMoveLock,
                            movedOuter,
                            movedExpectedVisible,
                            anchor!.Value,
                            explorerStartTicks!.Value,
                            token);
                        if (anchoredOutcome == "relocate-failed")
                        {
                            opened = false;
                            return "relocate-failed";
                        }
                        return "opened";
                    }
                    if (!opened && anchored && HasPendingClaim)
                    {
                        return "pending";
                    }
                    return opened ? "opened" : OpenFailure(direct);
                }
            }

            token.ThrowIfCancellationRequested();
            if (focus is not null && (!focus.IsCurrentExplorer || !focus.CanOpen(useFocusedElement: false)))
                return "focus-changed";
            if (bootstrap && TaskbarEdgeGuard.FullHideOwnsTaskbars)
                return "button-missing";
            if (anchored && TrayReader.ReadExplorerProcessId() != _explorerProcessId)
                return "taskbar-missing";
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
                if (invoked == "search-timeout") return "search-timeout";
                if (invoked is "missing" or "unavailable") continue;
                if (invoked == "pending") pendingOpen = _uiaCall;
                opened = await ObserveOpenAsync(invoked, focus, bootstrap ? 800 : ClaimWindowMs, token);
                if (opened && anchored)
                {
                    DetachRelocateHookAsync();
                    var anchoredOutcome = await CompleteAnchoredOpenAsync(
                        Volatile.Read(ref movedByHook) != 0,
                        hookMoveLock,
                        movedOuter,
                        movedExpectedVisible,
                        anchor!.Value,
                        explorerStartTicks!.Value,
                        token);
                    if (anchoredOutcome == "relocate-failed")
                    {
                        opened = false;
                        return "relocate-failed";
                    }
                    return "opened";
                }
                if (!opened && anchored && HasPendingClaim)
                {
                    return "pending";
                }
                return opened ? "opened" : OpenFailure(invoked);
            }
            return "button-missing";
        }
        catch (OperationCanceledException) { return "cancelled"; }
        finally
        {
            DetachRelocateHookAsync();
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
                    var claimPending = HasPendingClaim;
                    if (opened)
                    {
                        _pendingAnchoredIntent = null;
                    }
                    else if (anchored && claimPending && !_disposed && !_stopping)
                    {
                        // Keep the hidden-taskbar lease alive across a slow committed Invoke so a late
                        // appearing overflow popup is claimed and relocated without flashing the bar.
                        _lateAnchoredLease = reveal;
                        reveal = null;
                        StartSessionMonitor();
                    }
                    else if (!IsVisible && !claimPending)
                    {
                        _ownsPanel = false;
                        _ownsAnchoredPanel = false;
                        _anchoredPanelHandle = 0;
                        _pendingAnchoredIntent = null;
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

    private async Task<string> CompleteAnchoredOpenAsync(
        bool movedByHook,
        object hookMoveLock,
        PixelRect hookOuter,
        PixelRect hookExpectedVisible,
        TrayOverflowAnchor anchor,
        long explorerStartTicks,
        CancellationToken cancellationToken)
    {
        var visiblePanel = FindVisiblePanelWindow(_explorerProcessId);
        if (visiblePanel == 0 || TaskbarFullHideWindows.ReadExplorerStart(_explorerProcessId) != explorerStartTicks)
        {
            return "relocate-failed";
        }

        PixelRect placedOuter;
        PixelRect expectedVisible;
        var movePosted = movedByHook;
        if (!movedByHook)
        {
            movePosted = TryRelocateWindow(visiblePanel, anchor, out placedOuter, out expectedVisible);
            if (movePosted)
            {
                _log($"OVERFLOW relocated-post-appear hwnd=0x{visiblePanel:X}");
            }
        }
        else
        {
            lock (hookMoveLock)
            {
                placedOuter = hookOuter;
                expectedVisible = hookExpectedVisible;
            }
        }

        var positioned = false;
        if (movePosted)
        {
            positioned = await WaitForTargetPlacementAsync(
                visiblePanel, _explorerProcessId, expectedVisible, anchor.WorkArea, timeoutMs: 100, cancellationToken);
            if (!positioned && FindVisiblePanelWindow(_explorerProcessId) == visiblePanel)
            {
                if (TryRelocateWindow(visiblePanel, anchor, out placedOuter, out expectedVisible))
                {
                    _log($"OVERFLOW relocated-verify-retry hwnd=0x{visiblePanel:X}");
                    positioned = await WaitForTargetPlacementAsync(
                        visiblePanel, _explorerProcessId, expectedVisible, anchor.WorkArea, timeoutMs: 60, cancellationToken);
                }
            }
        }

        if (!positioned)
        {
            // Close the un-relocated native popup cleanly before signaling fallback.
            // If it refuses to close and stays visible on screen, keep it owned instead of opening a second panel.
            _ownsAnchoredPanel = true;
            _anchoredPanelHandle = visiblePanel;
            var closed = await CloseOwnedPanelCoreAsync(null, revealTaskbar: false);
            return !closed && IsVisible ? "still-open" : "relocate-failed";
        }

        _ownsAnchoredPanel = true;
        _anchoredPanelHandle = visiblePanel;
        _pendingAnchoredIntent = null;
        if (TrayOverflowPlacementRules.IsValidOverflowBounds(placedOuter))
        {
            ScheduleCrossMonitorReclamp(visiblePanel, _explorerProcessId, explorerStartTicks, anchor, placedOuter, expectedVisible);
        }
        return "opened";
    }

    private static async Task<bool> WaitForTargetPlacementAsync(
        nint panel,
        uint explorerPid,
        PixelRect expectedVisible,
        PixelRect workArea,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            if (FindVisiblePanelWindow(explorerPid) != panel) return false;
            if (TryReadVisibleRect(panel, out _, out var actualVisible)
                && TrayOverflowPlacementRules.IsNearTarget(actualVisible, expectedVisible, workArea))
            {
                return true;
            }
            if (Environment.TickCount64 >= deadline) return false;
            await Task.Delay(20, cancellationToken);
        }
    }

    private void ScheduleCrossMonitorReclamp(
        nint panel,
        uint explorerPid,
        long explorerStartTicks,
        TrayOverflowAnchor anchor,
        PixelRect previousOuter,
        PixelRect expectedVisible)
    {
        CancelPendingReclamp();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _reclampCts = cts;
        _ = ReclampAfterDpiChangeAsync(panel, explorerPid, explorerStartTicks, anchor, previousOuter, expectedVisible, cts);
    }

    private async Task ReclampAfterDpiChangeAsync(
        nint panel,
        uint explorerPid,
        long explorerStartTicks,
        TrayOverflowAnchor anchor,
        PixelRect previousOuter,
        PixelRect expectedVisible,
        CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(CrossMonitorReclampDelayMs, cts.Token);
            if (_disposed || _stopping || !_ownsPanel || !_ownsAnchoredPanel || _anchoredPanelHandle != panel)
                return;
            if (FindVisiblePanelWindow(explorerPid) != panel
                || TaskbarFullHideWindows.ReadExplorerStart(explorerPid) != explorerStartTicks)
                return;
            if (!TryReadVisibleRect(panel, out var currentOuter, out var currentVisible))
                return;
            if (!TrayOverflowPlacementRules.ShouldReclampAfterUpdate(
                    previousOuter, currentOuter, expectedVisible, currentVisible, anchor.WorkArea))
                return;
            if (TryRelocateWindow(panel, anchor, out _, out var reclampExpected))
            {
                var settled = await WaitForTargetPlacementAsync(
                    panel, explorerPid, reclampExpected, anchor.WorkArea, timeoutMs: 80, cts.Token);
                _log($"OVERFLOW reclamped-after-update hwnd=0x{panel:X} settled={settled} prev={previousOuter.Width}x{previousOuter.Height} cur={currentOuter.Width}x{currentOuter.Height}");
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled by close, reopen, or shutdown.
        }
        finally
        {
            if (ReferenceEquals(_reclampCts, cts))
            {
                _reclampCts = null;
            }
            cts.Dispose();
        }
    }

    private void CancelPendingReclamp()
    {
        var cts = _reclampCts;
        _reclampCts = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void ReleaseLateAnchoredLease()
    {
        var lease = _lateAnchoredLease;
        _lateAnchoredLease = null;
        lease?.Dispose();
    }

    private static bool TryReadValidOuterRect(nint window, out PixelRect outer)
    {
        outer = default;
        if (!DockNativeMethods.GetWindowRect(window, out var rect)) return false;
        outer = new PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
        return TrayOverflowPlacementRules.IsValidOverflowBounds(outer);
    }

    private static bool TryReadVisibleRect(nint window, out PixelRect outer, out PixelRect visible)
    {
        visible = default;
        if (!TryReadValidOuterRect(window, out outer)) return false;
        visible = outer;
        if (DockNativeMethods.DwmGetWindowAttribute(
                window,
                DockNativeMethods.DwmwaExtendedFrameBounds,
                out DockNativeMethods.NativeRect efRect,
                Marshal.SizeOf<DockNativeMethods.NativeRect>()) == 0)
        {
            var ef = new PixelRect(efRect.Left, efRect.Top, efRect.Right, efRect.Bottom);
            if (TrayOverflowPlacementRules.IsReasonableExtendedFrame(outer, ef))
            {
                visible = ef;
            }
        }
        return true;
    }

    private static bool TryRelocateWindow(
        nint window,
        TrayOverflowAnchor anchor,
        out PixelRect outer,
        out PixelRect expectedVisible)
    {
        expectedVisible = default;
        if (!TryReadValidOuterRect(window, out outer)) return false;
        PixelRect? extendedFrame = null;
        if (DockNativeMethods.DwmGetWindowAttribute(
                window,
                DockNativeMethods.DwmwaExtendedFrameBounds,
                out DockNativeMethods.NativeRect efRect,
                Marshal.SizeOf<DockNativeMethods.NativeRect>()) == 0)
        {
            var ef = new PixelRect(efRect.Left, efRect.Top, efRect.Right, efRect.Bottom);
            if (ef.HasArea)
            {
                extendedFrame = ef;
            }
        }

        var placement = TrayOverflowPlacementRules.Compute(
            anchor.AnchorRect,
            outer,
            extendedFrame,
            anchor.WorkArea,
            anchor.GapPixels,
            anchor.MarginPixels,
            anchor.PreferAbove,
            anchor.AlignRight);
        expectedVisible = placement.ExpectedVisible;
        return NativeMethods.SetWindowPos(
            window,
            0,
            placement.OuterX,
            placement.OuterY,
            0,
            0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpAsyncWindowPos);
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
                    using var lateSilentScope = ShellSurfaceService.BeginSilentTrayBootstrapScope();
                    await CloseOwnedPanelCoreAsync(focus, revealTaskbar: false, acquireSilentLease: true);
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
        if (!focus.IsCurrentExplorer) return;
        if (!IsVisible) _ownsPanel = false;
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
        NativeMethods.GetWindowThreadProcessId(tray, out var processId);
        var startTicks = processId != 0 ? TaskbarFullHideWindows.ReadExplorerStart(processId) : null;
        if (processId == _explorerProcessId && startTicks == _explorerStartTicks) return;
        _explorerProcessId = processId;
        _explorerStartTicks = startTicks;
        Volatile.Write(ref _chevronRuntimeId, null);
        _ownsPanel = false;
        _ownsAnchoredPanel = false;
        _anchoredPanelHandle = 0;
        _pendingAnchoredIntent = null;
        _previousForeground = 0;
        ReleaseLateAnchoredLease();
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
        bool useFocusedElement, BootstrapFocus? focus, bool revealTaskbar, bool probeIfMissing = false)
    {
        _dispatcher.VerifyAccess();
        if (IsInvoking) return "pending";
        using var reveal = revealTaskbar ? await Services.ShellSurfaceService.RevealTaskbarAsync() : null;
        if (reveal is { Ready: false }) return "taskbar-unavailable";
        if (IsInvoking) return "pending";
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = request.Token;
        var processId = _explorerProcessId;
        var callState = new UiaCallState();
        var call = Task.Run(() => InvokeButton(expectVisible, useFocusedElement, processId, focus, probeIfMissing, callState, token));
        _uiaCall = call;
        _uiaCallExplorerPid = processId;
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
        // A timed-out search may finish later, but if it has not committed Invoke yet,
        // atomically forbid it from invoking and immediately free the controller for fallback.
        request.Cancel();
        if (Interlocked.CompareExchange(ref callState.Phase, UiaCallState.Abandoned, UiaCallState.Searching) == UiaCallState.Searching)
        {
            if (ReferenceEquals(_uiaCall, call))
            {
                _uiaCall = null;
                _uiaCallExplorerPid = 0;
            }
            return "search-timeout";
        }
        return "pending";
    }

    private string InvokeButton(bool expectVisible, bool useFocusedElement, uint explorerProcessId,
        BootstrapFocus? focus, bool probeIfMissing, UiaCallState callState, CancellationToken cancellationToken)
    {
        var dispatched = false;
        try
        {
            if (_slowUiaMs > 0) Thread.Sleep(_slowUiaMs);
            if (cancellationToken.IsCancellationRequested || Volatile.Read(ref callState.Phase) != UiaCallState.Searching)
                return "cancelled";
            var button = FindChevron(explorerProcessId, useFocusedElement, Volatile.Read(ref _chevronRuntimeId),
                out var match, out var hasChevron, probe: probeIfMissing);
            if (button is null)
                return probeIfMissing && hasChevron == false ? "no-chevron" : "missing";
            if (!button.Current.IsEnabled
                || !button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern) || pattern is not InvokePattern invoke)
                return "missing";

            var runtimeId = button.GetRuntimeId();
            if (cancellationToken.IsCancellationRequested || TrayReader.ReadExplorerProcessId() != explorerProcessId)
                return "cancelled";
            if (!expectVisible && focus is not null && !focus.CanOpen(useFocusedElement)) return "focus-changed";
            // This UIA action toggles in both directions. Recheck the native state
            // after discovery, immediately before sending the action.
            if (IsVisible != expectVisible) return "state-changed";
            if (Interlocked.CompareExchange(ref callState.Phase, UiaCallState.Committed, UiaCallState.Searching) != UiaCallState.Searching)
                return "cancelled";
            Volatile.Write(ref _chevronRuntimeId, runtimeId);
            _log($"OVERFLOW invoke expect-visible={expectVisible} match={match}");
            if (!expectVisible)
            {
                focus?.MarkAttempt();
                ClaimOpening(focus, explorerProcessId);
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
            if (dispatched && !expectVisible) ClaimOpening(focus, explorerProcessId);
        }
    }

    private void ClaimOpening(BootstrapFocus? focus, uint explorerProcessId)
    {
        if (explorerProcessId == 0 || TrayReader.ReadExplorerProcessId() != explorerProcessId) return;
        Volatile.Write(ref _claimExplorerPid, explorerProcessId);
        Interlocked.Exchange(ref _claimUntilTick,
            Environment.TickCount64 + (focus is null ? ClaimWindowMs : BootstrapClaimWindowMs));
    }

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
        if (tray == 0 || NativeMethods.GetWindowThreadProcessId(tray, out var processId) == 0
            || processId != explorerProcessId) return null;
        var readCompleteTree = true;
        var sawPinnedIcon = false;
        var sawChevronCandidate = false;
        var condition = new OrCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, ChevronId),
            new PropertyCondition(AutomationElement.AutomationIdProperty, PinnedIconId));
        var focused = useFocusedElement ? AutomationElement.FocusedElement : null;
        var roots = 0;
        var pinnedIcons = 0;
        var seen = new List<string>();
        foreach (var root in TrayReader.GetAutomationRoots(tray, processId).OrderBy(handle => handle == tray))
        {
            roots++;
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
                // Only an unrecognized name costs these extra provider reads.
                for (var i = 0; i < buttons.Count; i++)
                    if (buttons[i].AutomationId == ChevronId) buttons[i] = buttons[i] with { Glyph = ReadGlyph(candidates[i]) };
                index = FindGlyphChevron(buttons);
                if (index >= 0)
                {
                    match = "glyph";
                    return candidates[index];
                }
                if (!probe) continue;
                pinnedIcons += buttons.Count(button => button.AutomationId == PinnedIconId);
                seen.AddRange(buttons.Where(button => button.AutomationId == ChevronId)
                    .Select(button => $"{button.ClassName}:{(button.Glyph == 0 ? "-" : $"{(int)button.Glyph:X4}")}"));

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
        if (probe && hasChevron is null)
        {
            // Control classes and glyph codes only. Names can carry app or network details.
            RuntimeDiagnostics.Record("Tray", $"chevron unknown roots={roots} pinned={pinnedIcons} complete={readCompleteTree} "
                + $"buttons=[{string.Join(",", seen.Take(12))}]");
        }
        return null;
    }

    private static char ReadGlyph(AutomationElement button)
    {
        try
        {
            var walker = TreeWalker.RawViewWalker;
            var child = walker.GetFirstChild(button);
            for (var count = 0; child is not null && count < 8; count++)
            {
                if (child.Current.Name is [var glyph] && glyph is >= '\uE000' and <= '\uF8FF') return glyph;
                child = walker.GetNextSibling(child);
            }
        }
        catch (Exception exception) when (IsUiaFailure(exception)) { }
        return '\0';
    }

    private static bool IsUiaFailure(Exception exception) => exception is ElementNotAvailableException
        or ElementNotEnabledException or InvalidOperationException or COMException or TimeoutException or ArgumentException;

    internal readonly record struct TrayButtonInfo(string AutomationId, string ClassName, string Name, double Left, double Right,
        char Glyph = '\0');

    private const string ChevronId = "SystemTrayIcon";
    private const string ChevronClass = "SystemTray.NormalButton";
    private const string PinnedIconId = "NotifyItemIcon";
    // Verified localized names; other languages use the structural match below.
    private static readonly string[] KnownChevronNames = ["显示隐藏的图标", "Show hidden icons"];
    // Segoe Fluent Icons up and down chevrons. Windows 11 26300 draws U+E971; the IME button draws U+E982.
    private const string ChevronGlyphs = "\uE971\uE972\uE70D\uE70E\uE96D\uE96E";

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

    /// <summary>
    /// The only tray button that draws a chevron, or -1. Works in any language and without
    /// pinned icons, where the name and the position cannot identify the button.
    /// </summary>
    internal static int FindGlyphChevron(IReadOnlyList<TrayButtonInfo> buttons)
    {
        var match = -1;
        for (var index = 0; index < buttons.Count; index++)
        {
            if (buttons[index].AutomationId != ChevronId || buttons[index].Glyph == 0
                || !ChevronGlyphs.Contains(buttons[index].Glyph)) continue;
            if (match >= 0) return -1;
            match = index;
        }
        return match;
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
    internal Task<bool> CloseOwnedPanelAsync() =>
        CloseOwnedPanelCoreAsync(null, revealTaskbar: !_ownsAnchoredPanel);

    /// <summary>Closes a currently visible native overflow panel (owned or externally opened) without flashing a hidden taskbar.</summary>
    internal async Task<bool> CloseVisiblePanelAsync()
    {
        if (!IsVisible) return true;
        var tray = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (tray != 0) TrackExplorerInstance(tray);
        return await CloseOwnedPanelCoreAsync(null, revealTaskbar: false);
    }

    private async Task<bool> CloseOwnedPanelCoreAsync(BootstrapFocus? focus, bool revealTaskbar, bool acquireSilentLease = false)
    {
        if (focus is null) CancelPendingReclamp();
        if (IsVisible && (focus is null || focus.IsCurrentExplorer))
        {
            var silentClose = !revealTaskbar && (focus is null || acquireSilentLease);
            using var silentLease = silentClose ? await ShellSurfaceService.PrepareNativeTrayOverflowAsync() : null;
            if (!silentClose || silentLease is not { Ready: false })
            {
                var result = await SetPanelVisibilityAsync(true, CancellationToken.None, useFocusedElement: false, focus, revealTaskbar);
                if (result is ("invoked" or "pending" or "toggle-unconfirmed"))
                    await WaitForCloseAsync(focus, silentClose ? 600 : 1000);
            }
            if ((focus is not null ? focus.IsCurrentExplorer : silentClose) && IsVisible)
            {
                var panel = FindVisiblePanelWindow(_explorerProcessId);
                focus?.ObserveForeground();
                if (panel != 0) _ = ShellSurfaceNativeMethods.DismissForegroundPopupWithEscape(panel);
                await WaitForCloseAsync(focus, 500);
            }
            if (IsVisible && (focus is null || focus.IsCurrentExplorer)) return false;
        }

        if (focus is not null && !focus.IsCurrentExplorer) return true;

        _ownsPanel = false;
        _ownsAnchoredPanel = false;
        _anchoredPanelHandle = 0;
        _pendingAnchoredIntent = null;
        ReleaseLateAnchoredLease();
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
        var claimActive = HasPendingClaim;
        if (visible)
        {
            if (!_ownsPanel)
            {
                if (claimActive)
                {
                    Interlocked.Exchange(ref _claimUntilTick, 0);
                    if (_pendingAnchoredIntent is { } intent)
                    {
                        _pendingAnchoredIntent = null;
                        var latePanel = FindVisiblePanelWindow(intent.ExplorerPid);
                        if (latePanel != 0
                            && TaskbarFullHideWindows.ReadExplorerStart(intent.ExplorerPid) == intent.ExplorerStartTicks)
                        {
                            _ownsPanel = true;
                            _ownsAnchoredPanel = true;
                            _anchoredPanelHandle = latePanel;
                            var takenLease = _lateAnchoredLease;
                            _lateAnchoredLease = null;
                            _ = CompleteLateAnchoredClaimAsync(latePanel, intent, takenLease);
                        }
                        else
                        {
                            _ownsAnchoredPanel = false;
                            _anchoredPanelHandle = 0;
                            ReleaseLateAnchoredLease();
                            _sessionTimer?.Stop();
                        }
                    }
                    else if (_explorerProcessId != 0 && TrayReader.ReadExplorerProcessId() == _explorerProcessId)
                    {
                        _ownsPanel = true;
                    }
                }
                else
                {
                    _ownsAnchoredPanel = false;
                    _anchoredPanelHandle = 0;
                    _pendingAnchoredIntent = null;
                    ReleaseLateAnchoredLease();
                    _sessionTimer?.Stop();
                }
            }
            return;
        }

        if (_ownsPanel)
        {
            _ownsPanel = false;
            _ownsAnchoredPanel = false;
            _anchoredPanelHandle = 0;
            _pendingAnchoredIntent = null;
            CancelPendingReclamp();
            ReleaseLateAnchoredLease();
            Interlocked.Exchange(ref _claimUntilTick, 0);
            _sessionTimer?.Stop();
            RestoreForeground();
            return;
        }

        if (!claimActive)
        {
            _ownsAnchoredPanel = false;
            _anchoredPanelHandle = 0;
            _pendingAnchoredIntent = null;
            ReleaseLateAnchoredLease();
            _sessionTimer?.Stop();
            RestoreForeground();
        }
    }

    private async Task CompleteLateAnchoredClaimAsync(
        nint latePanel,
        PendingAnchoredIntent intent,
        TaskbarFullHideController.Reveal? lease)
    {
        try
        {
            var positioned = false;
            PixelRect placedOuter = default;
            PixelRect expectedVisible = default;
            if (TryRelocateWindow(latePanel, intent.Anchor, out placedOuter, out expectedVisible))
            {
                _log($"OVERFLOW relocated-late-open hwnd=0x{latePanel:X}");
                positioned = await WaitForTargetPlacementAsync(
                    latePanel, intent.ExplorerPid, expectedVisible, intent.Anchor.WorkArea, timeoutMs: 100, _lifetime.Token);
                if (!positioned && FindVisiblePanelWindow(intent.ExplorerPid) == latePanel)
                {
                    if (TryRelocateWindow(latePanel, intent.Anchor, out placedOuter, out expectedVisible))
                    {
                        positioned = await WaitForTargetPlacementAsync(
                            latePanel, intent.ExplorerPid, expectedVisible, intent.Anchor.WorkArea, timeoutMs: 60, _lifetime.Token);
                    }
                }
            }

            if (positioned && !_disposed && !_stopping && _ownsPanel && _anchoredPanelHandle == latePanel)
            {
                ScheduleCrossMonitorReclamp(latePanel, intent.ExplorerPid, intent.ExplorerStartTicks,
                    intent.Anchor, placedOuter, expectedVisible);
            }
            else if (!positioned && !_disposed && FindVisiblePanelWindow(intent.ExplorerPid) == latePanel)
            {
                _ = await CloseOwnedPanelCoreAsync(null, revealTaskbar: false);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown or newer open cancelled late verification.
        }
        finally
        {
            lease?.Dispose();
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
        if (focus is not null && !focus.IsCurrentExplorer) return;
        var previous = _previousForeground;
        _previousForeground = 0;
        if (_explorerProcessId != 0
            && (TrayReader.ReadExplorerProcessId() != _explorerProcessId
                || (_explorerStartTicks is { } start
                    && TaskbarFullHideWindows.ReadExplorerStart(_explorerProcessId) != start)))
        {
            return;
        }
        // A user who has switched to another app, or opened a tray icon's menu,
        // keeps that focus. A destroyed original window is not re-activated.
        if (previous == 0 || !DockNativeMethods.IsWindow(previous)) return;
        var foreground = focus?.ObserveForeground() ?? DockNativeMethods.GetForegroundWindow();
        var tray = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
        var panel = TaskbarNativeMethods.FindWindowW(PanelClass, null);
        var shellForeground = (BelongsTo(foreground, tray) || BelongsTo(foreground, panel))
            && (_explorerProcessId == 0 || TaskbarFullHideWindows.PidOf(foreground) == _explorerProcessId);
        if (focus is not null && (!focus.IsCurrentExplorer
            || !TrayOverflowBootstrapRules.CanRestoreFocus(previous, foreground, shellForeground, focus.UserSwitchedAway)))
            return;
        if (!_disposed && IsInvoking && (foreground == previous || shellForeground))
            _previousForeground = previous;
        if (shellForeground)
        {
            var target = ShellSurfaceNativeMethods.ClassNameOf(previous) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or PanelClass
                ? DockNativeMethods.GetShellWindow()
                : previous;
            if (target != 0)
            {
                _log($"OVERFLOW restore-focus={DockNativeMethods.SetForegroundWindow(target)}");
            }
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
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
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

        var shouldCloseVisible = (_ownsPanel || _ownsAnchoredPanel || _pendingAnchoredIntent is not null) && IsVisible;
        if (shouldCloseVisible)
        {
            CancelPendingReclamp();
            if ((_ownsAnchoredPanel || _pendingAnchoredIntent is not null)
                && await CloseOwnedPanelCoreAsync(null, revealTaskbar: false))
            {
                return "closed";
            }
            var result = await InvokeAsync(expectVisible: true, CancellationToken.None);
            if (result == "pending") return "close-pending";
            if (result is not ("invoked" or "state-changed")) return result;
            for (var check = 0; check < 20 && IsVisible; check++) await Task.Delay(50);
            if (IsVisible) return "close-unconfirmed";
        }
        _ownsPanel = false;
        _ownsAnchoredPanel = false;
        _anchoredPanelHandle = 0;
        _pendingAnchoredIntent = null;
        CancelPendingReclamp();
        ReleaseLateAnchoredLease();
        Interlocked.Exchange(ref _claimUntilTick, 0);
        _sessionTimer?.Stop();
        RestoreForeground();
        return "closed";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelPendingReclamp();
        ReleaseLateAnchoredLease();
        _pendingAnchoredIntent = null;
        _sessionTimer?.Stop();
        _lifetime.Cancel();
        RestoreForeground();
        // A UIA call that never returned still holds the token; leave it to the GC.
        if (_uiaCall is null or { IsCompleted: true }) _lifetime.Dispose();
    }
}
