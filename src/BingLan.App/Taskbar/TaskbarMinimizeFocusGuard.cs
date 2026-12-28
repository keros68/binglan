using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Taskbar;

namespace BingLan.App.Taskbar;

/// <summary>
/// Recovers from Windows 11's passive foreground fallback to <c>Shell_TrayWnd</c> right
/// after minimizing the last visible normal window, which otherwise expands and strands an
/// auto-hidden taskbar over an empty desktop while suppressing the dock. Only acts within
/// a narrow post-minimize window when the pointer is away from the taskbar, no modifier or
/// mouse button is held, no system panel is open, and no app is flashing for attention.
/// </summary>
internal sealed class TaskbarMinimizeFocusGuard : IDisposable
{
    private const int ObjidWindow = 0;
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(60);

    private readonly Dispatcher _dispatcher;
    private readonly Func<bool> _hasAttentionFlash;
    private readonly Func<bool> _isFullHideActive;
    private readonly BackgroundWinEventPump _pump;
    private readonly List<BackgroundWinEventPump.WinEventSubscription> _subscriptions = [];
    private readonly DispatcherTimer _settleTimer;
    private nint _minimizingWindow;
    private long _lastMinimizeTick;
    private uint? _inputTickAtMinimize;
    private (int X, int Y) _cursorAtMinimize;
    private bool _hadModifierAtMinimize;
    private nint _trackedAppWindow;
    private bool _lastForegroundWasTaskbarNavigation;
    private nint _vanishedWindow;
    private long _lastVanishTick;
    private uint? _inputTickAtVanish;
    private (int X, int Y) _cursorAtVanish;
    private bool _hadTriggerKeyAtVanish;
    private int _desktopFocusPending;
    private int _disposed;
    private volatile bool _suspended;

    internal void SetSuspended(bool suspended)
    {
        _suspended = suspended;
        if (suspended)
        {
            CancelPendingMinimize("suspended");
            CancelPendingVanish("suspended");
            _trackedAppWindow = 0;
        }
    }

    internal TaskbarMinimizeFocusGuard(
        Dispatcher dispatcher,
        Func<bool> hasAttentionFlash,
        Func<bool>? isFullHideActive = null,
        BackgroundWinEventPump? pump = null)
    {
        _dispatcher = dispatcher;
        _hasAttentionFlash = hasAttentionFlash;
        _isFullHideActive = isFullHideActive ?? (() => false);
        _pump = pump ?? BackgroundWinEventPump.Shared;
        _settleTimer = new DispatcherTimer(
            SettleDelay,
            DispatcherPriority.Input,
            (_, _) =>
            {
                _settleTimer!.Stop();
                if (Volatile.Read(ref _disposed) == 0)
                {
                    TryRecoverPassiveTaskbarFocus();
                }
            },
            dispatcher);
        _settleTimer.Stop();
    }

    internal void Start()
    {
        if (Volatile.Read(ref _disposed) != 0 || _subscriptions.Count > 0)
        {
            return;
        }

        // Minimizing our own windows (settings) hands focus to the taskbar too,
        // so this hook keeps events from the current process.
        Subscribe(
            DockNativeMethods.EventSystemMinimizeStart,
            DockNativeMethods.EventSystemMinimizeEnd,
            DockNativeMethods.WineventOutOfContext);
        Subscribe(
            DockNativeMethods.EventSystemForeground,
            DockNativeMethods.EventSystemForeground,
            BackgroundWinEventPump.DefaultFlags);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _settleTimer.Stop();
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }
        _subscriptions.Clear();
    }

    private void Subscribe(uint eventMin, uint eventMax, uint flags)
    {
        var subscription = _pump.Subscribe(
            eventMin,
            eventMax,
            static e => e.ChildId == 0 && e.ObjectId == ObjidWindow && e.Window != 0,
            OnBackgroundEvent,
            flags: flags);
        if (subscription.IsActive)
        {
            _subscriptions.Add(subscription);
        }
        else
        {
            subscription.Dispose();
        }
    }

    private void OnBackgroundEvent(WinEventMessage message)
    {
        if (Volatile.Read(ref _disposed) != 0 || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        var receivedAt = Environment.TickCount64;
        uint? inputTick = null;
        (int X, int Y)? cursorAtEvent = null;
        var triggerKeyAtEvent = false;
        if (message.EventType is DockNativeMethods.EventSystemMinimizeStart or DockNativeMethods.EventSystemForeground)
        {
            inputTick = ShellSurfaceNativeMethods.GetLastInputTick();
            if (DockNativeMethods.GetCursorPos(out var pt))
            {
                cursorAtEvent = (pt.X, pt.Y);
            }
            triggerKeyAtEvent = message.EventType == DockNativeMethods.EventSystemMinimizeStart
                ? ShellSurfaceNativeMethods.HasHeldModifier()
                : ShellSurfaceNativeMethods.HasHeldWindowCloseKey();
        }
        _dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (message.EventType == DockNativeMethods.EventSystemMinimizeStart)
            {
                OnMinimizeStarted(message.Window, receivedAt, inputTick, cursorAtEvent ?? default, triggerKeyAtEvent);
                return;
            }

            if (message.EventType == DockNativeMethods.EventSystemMinimizeEnd)
            {
                // The window is about to be restored.
                CancelPendingMinimize("restore-event");
                return;
            }

            if (message.EventType == DockNativeMethods.EventSystemForeground)
            {
                OnForegroundChanged(message.Window, receivedAt, inputTick, cursorAtEvent, triggerKeyAtEvent);
            }
        });
    }

    private void OnForegroundChanged(
        nint window,
        long receivedAt,
        uint? inputTickAtEvent,
        (int X, int Y)? cursorAtEvent,
        bool triggerKeyAtEvent)
    {
        var foregroundClass = ClassNameOf(window);
        var isTaskbar = TaskbarCornerReveal.IsTaskbarClass(foregroundClass);
        var isTaskbarNavSurface = isTaskbar
            || foregroundClass is "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland";

        if (isTaskbar)
        {
            if (_minimizingWindow != 0)
            {
                if (!_settleTimer.IsEnabled)
                {
                    _settleTimer.Start();
                }
            }
            else if (!_suspended
                && _trackedAppWindow != 0
                && !_lastForegroundWasTaskbarNavigation
                && !IsPointerInAnyTaskbar()
                && IsWindowGoneOrHidden(_trackedAppWindow))
            {
                _vanishedWindow = _trackedAppWindow;
                _lastVanishTick = receivedAt;
                _inputTickAtVanish = inputTickAtEvent ?? ShellSurfaceNativeMethods.GetLastInputTick();
                _cursorAtVanish = cursorAtEvent
                    ?? (DockNativeMethods.GetCursorPos(out var vanishCursor) ? (vanishCursor.X, vanishCursor.Y) : default);
                _hadTriggerKeyAtVanish = triggerKeyAtEvent || ShellSurfaceNativeMethods.HasHeldWindowCloseKey();
                _trackedAppWindow = 0;
                if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
                {
                    RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", "action=observe-vanish");
                }
                if (!_settleTimer.IsEnabled)
                {
                    _settleTimer.Start();
                }
            }

            _lastForegroundWasTaskbarNavigation = true;
            return;
        }

        if (_minimizingWindow != 0 && window != _minimizingWindow)
        {
            CancelPendingMinimize(ShellSurfaceWindows.IsShellSurface(foregroundClass)
                ? "shell-foreground" : "foreground-changed");
        }

        if (_vanishedWindow != 0 && window != _vanishedWindow)
        {
            CancelPendingVanish(ShellSurfaceWindows.IsShellSurface(foregroundClass)
                ? "shell-foreground" : "foreground-changed");
        }

        if (isTaskbarNavSurface)
        {
            _trackedAppWindow = 0;
            _lastForegroundWasTaskbarNavigation = true;
            return;
        }

        if (ShellSurfaceWindows.IsShellSurface(foregroundClass))
        {
            _trackedAppWindow = 0;
            _lastForegroundWasTaskbarNavigation = false;
            return;
        }

        // Classify while the window is alive so a later close/destroy never relies on
        // querying a dead or recycled HWND.
        var shellWindow = DockNativeMethods.GetShellWindow();
        var normalApp = WindowCatalog.ShouldInclude(window, shellWindow);
        var externalTraySurface = !normalApp
            && !_lastForegroundWasTaskbarNavigation
            && !IsPointerInAnyTaskbar()
            && IsExternalNonExplorerWindow(window, foregroundClass);
        if (normalApp || externalTraySurface)
        {
            _trackedAppWindow = window;
            _lastForegroundWasTaskbarNavigation = false;
        }
        else
        {
            _trackedAppWindow = 0;
        }
    }

    private void OnMinimizeStarted(
        nint window,
        long receivedAt,
        uint? inputTick,
        (int X, int Y) cursorAtEvent,
        bool modifierAtEvent)
    {
        if (_suspended || Environment.TickCount64 - receivedAt > TaskbarPassiveFocusRules.MinimizeGraceWindowMs)
        {
            if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
            {
                RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", $"action=ignored suspended={_suspended} "
                    + $"eventAgeMs={Environment.TickCount64 - receivedAt}");
            }
            return;
        }

        var className = ClassNameOf(window);
        var isShellOrTaskbar = ShellSurfaceWindows.IsShellSurface(className)
            || TaskbarCornerReveal.IsTaskbarClass(className);
        var pointerInTaskbar = IsPointerInAnyTaskbar();
        var eligible = TaskbarPassiveFocusRules.ShouldRecordMinimize(isShellOrTaskbar, pointerInTaskbar)
            && WindowCatalog.ShouldInclude(window, DockNativeMethods.GetShellWindow());
        if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
        {
            RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", $"action=observe accepted={eligible} "
                + $"shell={isShellOrTaskbar} pointerInTaskbar={pointerInTaskbar} fullHide={_isFullHideActive()}");
        }
        if (!eligible)
        {
            return;
        }

        CancelPendingVanish();
        _minimizingWindow = window;
        _lastMinimizeTick = receivedAt;
        _inputTickAtMinimize = inputTick;
        _cursorAtMinimize = cursorAtEvent;
        _hadModifierAtMinimize = modifierAtEvent;
        _settleTimer.Stop();
        _settleTimer.Start();
    }

    private void CancelPendingMinimize(string? reason = null)
    {
        if (_minimizingWindow != 0 && reason is not null && RuntimeDiagnostics.IsDetailedRecordingEnabled)
        {
            RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", $"action=cancel reason={reason} elapsedMs={Environment.TickCount64 - _lastMinimizeTick}");
        }
        _minimizingWindow = 0;
        if (_vanishedWindow == 0)
        {
            _settleTimer.Stop();
        }
    }

    private void CancelPendingVanish(string? reason = null)
    {
        if (_vanishedWindow != 0 && reason is not null && RuntimeDiagnostics.IsDetailedRecordingEnabled)
        {
            RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", $"action=cancel-vanish reason={reason} elapsedMs={Environment.TickCount64 - _lastVanishTick}");
        }
        _vanishedWindow = 0;
        if (_minimizingWindow == 0)
        {
            _settleTimer.Stop();
        }
    }

    private void TryRecoverPassiveTaskbarFocus()
    {
        if (_suspended) return;
        var isMinimize = _minimizingWindow != 0;
        var targetWindow = isMinimize ? _minimizingWindow : _vanishedWindow;
        if (targetWindow == 0)
        {
            return;
        }

        var originTick = isMinimize ? _lastMinimizeTick : _lastVanishTick;
        var elapsedMs = Environment.TickCount64 - originTick;
        if (elapsedMs > TaskbarPassiveFocusRules.MinimizeGraceWindowMs)
        {
            if (isMinimize) CancelPendingMinimize("expired");
            else CancelPendingVanish("expired");
            return;
        }

        var foreground = DockNativeMethods.GetForegroundWindow();
        if (foreground == 0 || !TaskbarCornerReveal.IsTaskbarClass(ClassNameOf(foreground)))
        {
            if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
            {
                RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", $"action=check taskbarForeground=False elapsedMs={elapsedMs}");
            }
            return;
        }

        var autoHideOn = _isFullHideActive() || TaskbarAdapter.IsWindowsAutoHideOn();
        if (!autoHideOn)
        {
            if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
            {
                RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", "action=check taskbarForeground=True autoHide=False");
            }
            return;
        }

        var pointerNearBar = IsPointerNearTaskbar(foreground);
        var modifierHeld = isMinimize
            ? ShellSurfaceNativeMethods.HasHeldModifier()
            : ShellSurfaceNativeMethods.HasHeldWindowCloseKey();
        var mouseDown = ShellSurfaceNativeMethods.IsAnyMouseButtonPressed();
        var systemPopup = ShellSurfaceNativeMethods.IsStartMenuForeground()
            || ShellSurfaceNativeMethods.IsQuickSettingsVisible()
            || HasActiveTaskbarMenuOnExplorer(foreground);
        var targetGoneOrIconic = isMinimize
            ? NativeMethods.IsIconic(targetWindow)
            : IsWindowGoneOrHidden(targetWindow);

        // Wait out slow DWM minimize animations or a still-held shortcut key (Win+M, Win+Down, Alt+F4)
        // within the bounded grace window instead of permanently aborting on 1px mouse drift.
        if ((!targetGoneOrIconic && isMinimize && !pointerNearBar && !systemPopup)
            || TaskbarPassiveFocusRules.ShouldDeferWhileInputHeld(
                isTaskbarForeground: true,
                autoHideEnabled: autoHideOn,
                elapsedMs,
                targetGoneOrIconic,
                pointerNearBar,
                modifierHeld,
                mouseDown,
                systemPopup))
        {
            _settleTimer.Start();
            return;
        }

        var shellWindow = DockNativeMethods.GetShellWindow();
        var hasVisibleApp = targetGoneOrIconic && HasVisibleApplicationWindow(shellWindow);
        var attention = _hasAttentionFlash();
        var originCursor = isMinimize ? _cursorAtMinimize : _cursorAtVanish;
        var originInputTick = isMinimize ? _inputTickAtMinimize : _inputTickAtVanish;
        var hadTriggerKeyAtStart = isMinimize ? _hadModifierAtMinimize : _hadTriggerKeyAtVanish;
        var hasStationaryNewInput = HasStationaryNewInputSince(originInputTick, originCursor, hadTriggerKeyAtStart);

        bool restore;
        if (isMinimize)
        {
            var input = new TaskbarPassiveFocusInput(
                IsTaskbarForeground: true,
                AutoHideEnabled: autoHideOn,
                ElapsedSinceMinimizeMs: elapsedMs,
                MinimizedWindowStillIconic: targetGoneOrIconic,
                HasNewUserInput: hasStationaryNewInput,
                HasVisibleApplicationWindow: hasVisibleApp,
                PointerInTaskbarOrEdge: pointerNearBar,
                AnyModifierHeld: modifierHeld,
                AnyMouseButtonDown: mouseDown,
                HasAttentionFlash: attention,
                SystemPopupOpen: systemPopup);
            restore = TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(input);
        }
        else
        {
            var vanishInput = new TaskbarPassiveVanishInput(
                IsTaskbarForeground: true,
                AutoHideEnabled: autoHideOn,
                ElapsedSinceVanishMs: elapsedMs,
                TrackedWindowGoneOrHidden: targetGoneOrIconic,
                CameFromTaskbarNavigation: false,
                HasVisibleApplicationWindow: hasVisibleApp,
                PointerInTaskbarOrEdge: pointerNearBar,
                AnyModifierHeld: modifierHeld,
                AnyMouseButtonDown: mouseDown,
                HasAttentionFlash: attention,
                SystemPopupOpen: systemPopup,
                HasNewUserInput: hasStationaryNewInput);
            restore = TaskbarPassiveFocusRules.ShouldRestoreAfterWindowVanished(vanishInput);
        }

        if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
        {
            var visibleApp = targetGoneOrIconic ? hasVisibleApp.ToString() : "unchecked";
            RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", $"action=check mode={(isMinimize ? "minimize" : "vanish")} taskbarForeground=True autoHide=True "
                + $"restore={restore} elapsedMs={elapsedMs} targetGone={targetGoneOrIconic} visibleApp={visibleApp} "
                + $"pointerNearBar={pointerNearBar} modifier={modifierHeld} "
                + $"mouseDown={mouseDown} attention={attention} systemPopup={systemPopup} stationaryNewInput={hasStationaryNewInput}");
        }
        if (!restore)
        {
            if (pointerNearBar || systemPopup || hasVisibleApp || hasStationaryNewInput)
            {
                var cancelReason = hasStationaryNewInput ? "stationary-new-input" : "active-surface";
                if (isMinimize) CancelPendingMinimize(cancelReason);
                else CancelPendingVanish(cancelReason);
            }
            return;
        }

        var deadline = originTick + TaskbarPassiveFocusRules.MinimizeGraceWindowMs;
        CancelPendingMinimize();
        CancelPendingVanish();
        _trackedAppWindow = 0;
        TryReturnFocusToDesktop(
            foreground,
            shellWindow,
            targetWindow,
            isMinimize,
            deadline,
            originInputTick,
            originCursor,
            hadTriggerKeyAtStart);
    }

    private static bool IsWindowGoneOrHidden(nint window) =>
        window == 0
        || !DockNativeMethods.IsWindow(window)
        || !NativeMethods.IsWindowVisible(window)
        || NativeMethods.IsIconic(window)
        || NativeMethods.IsWindowCloaked(window);

    private static bool IsExternalNonExplorerWindow(nint window, string className)
    {
        if (window == 0 || NativeMethods.GetWindowThreadProcessId(window, out var pid) == 0 || pid == 0)
        {
            return false;
        }
        if (pid == (uint)Environment.ProcessId)
        {
            return false;
        }

        var processName = ShellSurfaceNativeMethods.ProcessNameOf(window);
        if (string.IsNullOrEmpty(processName)
            || ShellSurfaceWindows.IsExplorer(processName)
            || processName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("LockApp", StringComparison.OrdinalIgnoreCase)
            || ShellSurfaceWindows.ClassifySystemMenu(className, processName) != SystemSurfaceKind.None)
        {
            return false;
        }

        return true;
    }

    private static bool HasActiveTaskbarMenuOnExplorer(nint taskbarWindow)
    {
        if (taskbarWindow == 0 || NativeMethods.GetWindowThreadProcessId(taskbarWindow, out var explorerPid) == 0 || explorerPid == 0)
        {
            return false;
        }
        return TaskbarFullHideWindows.HasActiveTaskbarMenu([taskbarWindow], explorerPid, DockNativeMethods.GetForegroundWindow(), sessionOrRevealing: false);
    }

    private static bool HasVisibleApplicationWindow(nint shellWindow)
    {
        var found = false;
        NativeMethods.EnumWindows((window, _) =>
        {
            found = !NativeMethods.IsIconic(window)
                && WindowCatalog.ShouldInclude(window, shellWindow)
                && !ShellSurfaceWindows.IsShellSurface(ClassNameOf(window));
            return !found;
        }, 0);
        return found;
    }

    private void TryReturnFocusToDesktop(
        nint taskbarWindow,
        nint shellWindow,
        nint targetWindow,
        bool requireIconic,
        long deadline,
        uint? originInputTick,
        (int X, int Y) originCursor,
        bool hadTriggerKeyAtStart)
    {
        if (shellWindow == 0)
        {
            shellWindow = NativeMethods.FindWindowW("Progman", null);
        }
        if (shellWindow != 0 && shellWindow != taskbarWindow
            && !ShellSurfaceNativeMethods.IsWindowElevated(taskbarWindow)
            && StillWaitingForDesktop(taskbarWindow, targetWindow, requireIconic, deadline, originInputTick, originCursor, hadTriggerKeyAtStart))
        {
            var focused = DockNativeMethods.SetForegroundWindow(shellWindow);
            if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
            {
                RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", $"action=desktop-focus returned={focused}");
            }
            if (!focused && Interlocked.CompareExchange(ref _desktopFocusPending, 1, 0) == 0)
            {
                _ = Task.Run(() => TryFocusDesktopViewAsync(
                    taskbarWindow,
                    shellWindow,
                    targetWindow,
                    requireIconic,
                    deadline,
                    originInputTick,
                    originCursor,
                    hadTriggerKeyAtStart));
            }
        }
    }

    private async Task TryFocusDesktopViewAsync(
        nint taskbarWindow,
        nint shellWindow,
        nint targetWindow,
        bool requireIconic,
        long deadline,
        uint? originInputTick,
        (int X, int Y) originCursor,
        bool hadTriggerKeyAtStart)
    {
        try
        {
            if (!StillWaitingForDesktop(taskbarWindow, targetWindow, requireIconic, deadline, originInputTick, originCursor, hadTriggerKeyAtStart))
            {
                return;
            }

            var desktop = DesktopSurfaceWatcher.FindDesktopSurfaceWindow(out var explorerProcessId);
            NativeMethods.GetWindowThreadProcessId(taskbarWindow, out var taskbarProcessId);
            if (desktop == 0 || explorerProcessId == 0 || explorerProcessId != taskbarProcessId)
            {
                return;
            }

            var view = NativeMethods.FindWindowExW(desktop, 0, "SHELLDLL_DefView", null);
            var icons = view == 0 ? 0 : NativeMethods.FindWindowExW(view, 0, "SysListView32", null);
            var focusWindow = icons != 0 && NativeMethods.IsWindowVisible(icons) ? icons : view;
            if (focusWindow == 0 || !NativeMethods.IsWindowVisible(focusWindow))
            {
                return;
            }

            // Explorer's desktop view remains visible when the native icon list is hidden.
            // A stalled provider keeps this one attempt pending without blocking the UI.
            var element = AutomationElement.FromHandle(focusWindow);
            if (StillWaitingForDesktop(taskbarWindow, targetWindow, requireIconic, deadline, originInputTick, originCursor, hadTriggerKeyAtStart)
                && !HasVisibleApplicationWindow(shellWindow)
                && !await _dispatcher.InvokeAsync(_hasAttentionFlash, DispatcherPriority.Input)
                && StillWaitingForDesktop(taskbarWindow, targetWindow, requireIconic, deadline, originInputTick, originCursor, hadTriggerKeyAtStart))
            {
                element.SetFocus();
                if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
                {
                    RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", "action=desktop-view-focus-request");
                }
            }
        }
        catch (Exception exception) when (exception is ElementNotAvailableException or InvalidOperationException
            or ArgumentException or COMException or OperationCanceledException)
        {
            if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
            {
                RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", $"action=desktop-view-focus-failed error={exception.GetType().Name}");
            }
        }
        finally
        {
            Volatile.Write(ref _desktopFocusPending, 0);
        }
    }

    private bool StillWaitingForDesktop(
        nint taskbarWindow,
        nint targetWindow,
        bool requireIconic,
        long deadline,
        uint? originInputTick,
        (int X, int Y) originCursor,
        bool hadTriggerKeyAtStart) =>
        Volatile.Read(ref _disposed) == 0
        && !_suspended
        && Environment.TickCount64 <= deadline
        && DockNativeMethods.GetForegroundWindow() == taskbarWindow
        && (requireIconic ? NativeMethods.IsIconic(targetWindow) : IsWindowGoneOrHidden(targetWindow))
        && !IsPointerNearTaskbar(taskbarWindow)
        && !(requireIconic ? ShellSurfaceNativeMethods.HasHeldModifier() : ShellSurfaceNativeMethods.HasHeldWindowCloseKey())
        && !ShellSurfaceNativeMethods.IsAnyMouseButtonPressed()
        && !HasStationaryNewInputSince(originInputTick, originCursor, hadTriggerKeyAtStart)
        && !ShellSurfaceNativeMethods.IsStartMenuForeground()
        && !ShellSurfaceNativeMethods.IsQuickSettingsVisible()
        && !HasActiveTaskbarMenuOnExplorer(taskbarWindow);

    private static bool HasStationaryNewInputSince(
        uint? originInputTick,
        (int X, int Y) originCursor,
        bool hadTriggerKeyAtStart) =>
        DockNativeMethods.GetCursorPos(out var nowCursor)
        && TaskbarPassiveFocusRules.HasStationaryPostMinimizeInput(
            hadTriggerKeyAtStart,
            originInputTick,
            ShellSurfaceNativeMethods.GetLastInputTick(),
            originCursor.X,
            originCursor.Y,
            nowCursor.X,
            nowCursor.Y);

    private static bool IsPointerNearTaskbar(nint taskbarWindow)
    {
        DockNativeMethods.GetCursorPos(out var cursor);
        PixelRect taskbarBounds = default;
        if (DockNativeMethods.GetWindowRect(taskbarWindow, out var bounds))
        {
            taskbarBounds = new PixelRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        }

        var monitorBounds = ResolveMonitorBounds(taskbarWindow);
        var edge = TaskbarEdgeGuard.InferNativeTaskbarEdge(monitorBounds, taskbarBounds) ?? DockEdge.Bottom;
        return TaskbarPassiveFocusRules.IsPointerNearTaskbarOrEdge(cursor.X, cursor.Y, taskbarBounds, monitorBounds, edge);
    }

    private static bool IsPointerInAnyTaskbar()
    {
        DockNativeMethods.GetCursorPos(out var cursor);
        foreach (var taskbar in TaskbarAdapter.FindTaskbars())
        {
            if (NativeMethods.IsWindowVisible(taskbar)
                && DockNativeMethods.GetWindowRect(taskbar, out var rect)
                && rect.ContainsPoint(cursor.X, cursor.Y))
            {
                return true;
            }
        }
        return false;
    }

    private static PixelRect ResolveMonitorBounds(nint window)
    {
        var handle = DockNativeMethods.MonitorFromWindow(window, DockNativeMethods.MonitorDefaultToNearest);
        foreach (var monitor in MonitorCatalog.GetAll())
        {
            if (monitor.MonitorHandle == handle)
            {
                return monitor.Bounds;
            }
        }
        return default;
    }

    private static string ClassNameOf(nint window)
    {
        var buffer = new StringBuilder(64);
        return DockNativeMethods.GetClassNameW(window, buffer, buffer.Capacity) > 0
            ? buffer.ToString()
            : string.Empty;
    }
}
