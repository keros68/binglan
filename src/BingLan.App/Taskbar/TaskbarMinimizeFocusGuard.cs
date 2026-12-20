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
    private int _desktopFocusPending;
    private int _disposed;
    private volatile bool _suspended;

    internal void SetSuspended(bool suspended)
    {
        _suspended = suspended;
        if (suspended) CancelPendingMinimize("suspended");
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
        var inputTick = message.EventType == DockNativeMethods.EventSystemMinimizeStart
            ? ShellSurfaceNativeMethods.GetLastInputTick()
            : null;
        _dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (message.EventType == DockNativeMethods.EventSystemMinimizeStart)
            {
                OnMinimizeStarted(message.Window, receivedAt, inputTick);
                return;
            }

            if (message.EventType == DockNativeMethods.EventSystemMinimizeEnd)
            {
                // The window is about to be restored.
                CancelPendingMinimize("restore-event");
                return;
            }

            if (_minimizingWindow != 0 && message.EventType == DockNativeMethods.EventSystemForeground)
            {
                var foregroundClass = ClassNameOf(message.Window);
                if (TaskbarCornerReveal.IsTaskbarClass(foregroundClass))
                {
                    if (!_settleTimer.IsEnabled)
                    {
                        _settleTimer.Start();
                    }
                }
                else if (message.Window != _minimizingWindow)
                {
                    CancelPendingMinimize(ShellSurfaceWindows.IsShellSurface(foregroundClass)
                        ? "shell-foreground" : "foreground-changed");
                }
            }
        });
    }

    private void OnMinimizeStarted(nint window, long receivedAt, uint? inputTick)
    {
        if (_suspended || !inputTick.HasValue || Environment.TickCount64 - receivedAt > TaskbarPassiveFocusRules.MinimizeGraceWindowMs)
        {
            if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
            {
                RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", $"action=ignored suspended={_suspended} "
                    + $"inputKnown={inputTick.HasValue} eventAgeMs={Environment.TickCount64 - receivedAt}");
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

        _minimizingWindow = window;
        _lastMinimizeTick = receivedAt;
        _inputTickAtMinimize = inputTick;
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
        _settleTimer.Stop();
    }

    private void TryRecoverPassiveTaskbarFocus()
    {
        if (_suspended) return;
        if (_minimizingWindow == 0)
        {
            return;
        }

        var elapsedMs = Environment.TickCount64 - _lastMinimizeTick;
        if (elapsedMs > TaskbarPassiveFocusRules.MinimizeGraceWindowMs)
        {
            CancelPendingMinimize("expired");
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

        var shellWindow = DockNativeMethods.GetShellWindow();
        var inputTick = _inputTickAtMinimize;
        var hasNewInput = !inputTick.HasValue || inputTick != ShellSurfaceNativeMethods.GetLastInputTick();
        var isIconic = NativeMethods.IsIconic(_minimizingWindow);
        if (!isIconic && !hasNewInput)
        {
            _settleTimer.Start();
        }
        var input = new TaskbarPassiveFocusInput(
            IsTaskbarForeground: true,
            AutoHideEnabled: autoHideOn,
            ElapsedSinceMinimizeMs: elapsedMs,
            MinimizedWindowStillIconic: isIconic,
            HasNewUserInput: hasNewInput,
            HasVisibleApplicationWindow: isIconic && !hasNewInput && HasVisibleApplicationWindow(shellWindow),
            PointerInTaskbarOrEdge: IsPointerNearTaskbar(foreground),
            AnyModifierHeld: ShellSurfaceNativeMethods.HasHeldModifier(),
            AnyMouseButtonDown: ShellSurfaceNativeMethods.IsAnyMouseButtonPressed(),
            HasAttentionFlash: _hasAttentionFlash(),
            SystemPopupOpen: ShellSurfaceNativeMethods.IsStartMenuForeground()
                || ShellSurfaceNativeMethods.IsQuickSettingsVisible());
        var restore = TaskbarPassiveFocusRules.ShouldRestoreDesktopFocus(input);
        if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
        {
            var visibleApp = isIconic && !hasNewInput ? input.HasVisibleApplicationWindow.ToString() : "unchecked";
            RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", $"action=check taskbarForeground=True autoHide=True "
                + $"restore={restore} elapsedMs={elapsedMs} iconic={isIconic} newInput={hasNewInput} visibleApp={visibleApp} "
                + $"pointerNearBar={input.PointerInTaskbarOrEdge} modifier={input.AnyModifierHeld} "
                + $"mouseDown={input.AnyMouseButtonDown} attention={input.HasAttentionFlash} systemPopup={input.SystemPopupOpen}");
        }
        if (!restore || inputTick is not { } recordedInput)
        {
            if (hasNewInput)
            {
                CancelPendingMinimize("new-input");
            }
            return;
        }

        var minimizedWindow = _minimizingWindow;
        var deadline = _lastMinimizeTick + TaskbarPassiveFocusRules.MinimizeGraceWindowMs;
        CancelPendingMinimize();
        TryReturnFocusToDesktop(foreground, shellWindow, minimizedWindow, recordedInput, deadline);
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

    private void TryReturnFocusToDesktop(nint taskbarWindow, nint shellWindow, nint minimizedWindow, uint inputTick, long deadline)
    {
        if (shellWindow == 0)
        {
            shellWindow = NativeMethods.FindWindowW("Progman", null);
        }
        if (shellWindow != 0 && shellWindow != taskbarWindow
            && !ShellSurfaceNativeMethods.IsWindowElevated(taskbarWindow)
            && DockNativeMethods.GetForegroundWindow() == taskbarWindow
            && inputTick == ShellSurfaceNativeMethods.GetLastInputTick())
        {
            var focused = DockNativeMethods.SetForegroundWindow(shellWindow);
            if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
            {
                RuntimeDiagnostics.RecordDetail("Taskbar.Minimize", $"action=desktop-focus returned={focused}");
            }
            if (!focused && Interlocked.CompareExchange(ref _desktopFocusPending, 1, 0) == 0)
            {
                _ = Task.Run(() => TryFocusDesktopViewAsync(taskbarWindow, shellWindow, minimizedWindow, inputTick, deadline));
            }
        }
    }

    private async Task TryFocusDesktopViewAsync(nint taskbarWindow, nint shellWindow, nint minimizedWindow, uint inputTick, long deadline)
    {
        try
        {
            if (!StillWaitingForDesktop(taskbarWindow, minimizedWindow, inputTick, deadline))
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
            if (StillWaitingForDesktop(taskbarWindow, minimizedWindow, inputTick, deadline)
                && !HasVisibleApplicationWindow(shellWindow)
                && !await _dispatcher.InvokeAsync(_hasAttentionFlash, DispatcherPriority.Input)
                && StillWaitingForDesktop(taskbarWindow, minimizedWindow, inputTick, deadline))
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

    private bool StillWaitingForDesktop(nint taskbarWindow, nint minimizedWindow, uint inputTick, long deadline) =>
        Volatile.Read(ref _disposed) == 0
        && !_suspended
        && Environment.TickCount64 <= deadline
        && DockNativeMethods.GetForegroundWindow() == taskbarWindow
        && NativeMethods.IsIconic(minimizedWindow)
        && inputTick == ShellSurfaceNativeMethods.GetLastInputTick()
        && !IsPointerNearTaskbar(taskbarWindow)
        && !ShellSurfaceNativeMethods.HasHeldModifier()
        && !ShellSurfaceNativeMethods.IsAnyMouseButtonPressed()
        && !ShellSurfaceNativeMethods.IsStartMenuForeground()
        && !ShellSurfaceNativeMethods.IsQuickSettingsVisible();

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
