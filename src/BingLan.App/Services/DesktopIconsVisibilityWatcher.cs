using System.Text;
using System.Windows.Threading;
using BingLan.App.Interop;

namespace BingLan.App.Services;

/// <summary>
/// Event-driven watcher for external Windows desktop icon visibility toggles (such as
/// Desktop context menu -&gt; View -&gt; Show desktop icons). Uses Explorer-scoped WinEvent hooks
/// via <see cref="BackgroundWinEventPump"/> filtered to <c>SHELLDLL_DefView</c> /
/// <c>SysListView32</c> show/hide events plus popup-menu completion, coalesced over ~300 ms
/// with zero polling. Call <see cref="Rebind"/> after Explorer restarts, shell recovery,
/// session unlock, or display configuration changes.
/// </summary>
internal sealed class DesktopIconsVisibilityWatcher : IDisposable
{
    private const uint EventSystemMenuPopupEnd = 0x0007;
    private static readonly TimeSpan CoalesceDelay = TimeSpan.FromMilliseconds(300);
    private const long MaxCoalesceBurstMs = 900;
    private static readonly TimeSpan RebindRetryInterval = TimeSpan.FromMilliseconds(500);
    private const int MaxRebindRetryAttempts = 6;

    internal readonly record struct DesktopTarget(
        uint ProcessId,
        uint ThreadId,
        nint DefViewHandle,
        nint ListViewHandle);

    private readonly BackgroundWinEventPump _pump;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _coalesceTimer;
    private readonly DispatcherTimer _rebindRetryTimer;
    private readonly object _hookLock = new();

    private BackgroundWinEventPump.WinEventSubscription? _objectHook;
    private BackgroundWinEventPump.WinEventSubscription? _menuEndHook;
    private uint _boundProcessId;
    private uint _desktopThreadId;
    private nint _defViewHandle;
    private nint _listViewHandle;
    private long _burstStartedTick;
    private int _rebindRetriesRemaining;
    private int _dispatchQueued;
    private int _started;
    private int _disposed;

    internal DesktopIconsVisibilityWatcher(
        BackgroundWinEventPump? pump = null,
        Dispatcher? dispatcher = null)
    {
        _pump = pump ?? BackgroundWinEventPump.Shared;
        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
        _coalesceTimer = new DispatcherTimer(
            CoalesceDelay,
            DispatcherPriority.Background,
            OnCoalesceTick,
            _dispatcher);
        _coalesceTimer.Stop();
        _rebindRetryTimer = new DispatcherTimer(
            RebindRetryInterval,
            DispatcherPriority.Background,
            OnRebindRetryTick,
            _dispatcher);
        _rebindRetryTimer.Stop();
    }

    /// <summary>
    /// Raised on the WPF dispatcher after desktop-icon-related Explorer WinEvents settle
    /// (~300 ms coalescing). Consumers should query the authoritative <c>FWF_NOICONS</c>
    /// flag asynchronously via <see cref="CleanDesktopAdapter.ReadIconsVisibilityNowAsync"/>.
    /// </summary>
    internal event Action? VisibilityMaybeChanged;

    internal bool IsStarted => Volatile.Read(ref _started) != 0 && Volatile.Read(ref _disposed) == 0;

    internal bool IsHookActive
    {
        get
        {
            lock (_hookLock)
            {
                return _objectHook is { IsActive: true } || _menuEndHook is { IsActive: true };
            }
        }
    }

    internal uint BoundProcessId => Volatile.Read(ref _boundProcessId);

    internal uint BoundThreadId => Volatile.Read(ref _desktopThreadId);

    internal void Start()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }
        if (!_dispatcher.CheckAccess())
        {
            if (!_dispatcher.HasShutdownStarted)
            {
                _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, Start);
            }
            return;
        }
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        RebindCore(scheduleCheck: false);
    }

    internal void Stop()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }
        if (!_dispatcher.CheckAccess())
        {
            if (!_dispatcher.HasShutdownStarted)
            {
                _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, Stop);
            }
            return;
        }

        Volatile.Write(ref _started, 0);
        StopTimersOnDispatcher();
        DisposeHooks();
    }

    /// <summary>
    /// Re-discovers Explorer's desktop view (<c>SHELLDLL_DefView</c> / <c>SysListView32</c>),
    /// reattaches WinEvent hooks when Explorer restarted or hooks became inactive, and
    /// schedules a coalesced <see cref="VisibilityMaybeChanged"/> notification. Safe to call
    /// from any thread (including <c>SystemEvents</c> callbacks); no-op while stopped.
    /// </summary>
    internal void Rebind()
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _started) == 0)
        {
            return;
        }
        if (!_dispatcher.CheckAccess())
        {
            if (!_dispatcher.HasShutdownStarted)
            {
                _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, Rebind);
            }
            return;
        }

        RebindCore(scheduleCheck: true);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Volatile.Write(ref _started, 0);
        if (_dispatcher.CheckAccess())
        {
            StopTimersOnDispatcher();
        }
        else if (!_dispatcher.HasShutdownStarted)
        {
            _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, StopTimersOnDispatcher);
        }
        DisposeHooks();
    }

    internal static bool TryFindDesktopTarget(out DesktopTarget target)
    {
        var progman = NativeMethods.FindWindowW("Progman", null);
        if (progman != 0)
        {
            var defView = NativeMethods.FindWindowExW(progman, 0, "SHELLDLL_DefView", null);
            if (defView != 0 && TryBuildTarget(defView, out target))
            {
                return true;
            }
        }

        nint worker = 0;
        while ((worker = NativeMethods.FindWindowExW(0, worker, "WorkerW", null)) != 0)
        {
            var defView = NativeMethods.FindWindowExW(worker, 0, "SHELLDLL_DefView", null);
            if (defView != 0 && TryBuildTarget(defView, out target))
            {
                return true;
            }
        }

        target = default;
        return false;
    }

    private static bool TryBuildTarget(nint defView, out DesktopTarget target)
    {
        var listView = NativeMethods.FindWindowExW(defView, 0, "SysListView32", null);
        var anchor = listView != 0 ? listView : defView;
        var threadId = NativeMethods.GetWindowThreadProcessId(anchor, out var processId);
        if (processId == 0 || threadId == 0)
        {
            target = default;
            return false;
        }

        target = new DesktopTarget(processId, threadId, defView, listView);
        return true;
    }

    private void RebindCore(bool scheduleCheck)
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _started) == 0)
        {
            return;
        }

        if (!TryFindDesktopTarget(out var target))
        {
            DisposeHooks();
            ArmRebindRetry();
            if (scheduleCheck)
            {
                ScheduleCoalescedNotification();
            }
            return;
        }

        _rebindRetryTimer.Stop();
        _rebindRetriesRemaining = 0;

        Volatile.Write(ref _desktopThreadId, target.ThreadId);
        Volatile.Write(ref _defViewHandle, target.DefViewHandle);
        Volatile.Write(ref _listViewHandle, target.ListViewHandle);

        var needsHooks = false;
        lock (_hookLock)
        {
            needsHooks = target.ProcessId != Volatile.Read(ref _boundProcessId)
                || _objectHook is not { IsActive: true };
        }

        if (needsHooks)
        {
            InstallHooks(target);
        }

        if (scheduleCheck)
        {
            ScheduleCoalescedNotification();
        }
    }

    private void InstallHooks(DesktopTarget target)
    {
        DisposeHooks();

        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _started) == 0)
        {
            return;
        }

        Volatile.Write(ref _boundProcessId, target.ProcessId);
        Volatile.Write(ref _desktopThreadId, target.ThreadId);
        Volatile.Write(ref _defViewHandle, target.DefViewHandle);
        Volatile.Write(ref _listViewHandle, target.ListViewHandle);

        var objectHook = _pump.Subscribe(
            DockNativeMethods.EventObjectShow,
            DockNativeMethods.EventObjectHide,
            ShouldForwardObjectEvent,
            OnBackgroundWinEvent,
            processId: target.ProcessId,
            flags: DockNativeMethods.WineventOutOfContext);

        var menuEndHook = _pump.Subscribe(
            EventSystemMenuPopupEnd,
            EventSystemMenuPopupEnd,
            ShouldForwardMenuEndEvent,
            OnBackgroundWinEvent,
            processId: target.ProcessId,
            flags: DockNativeMethods.WineventOutOfContext);

        lock (_hookLock)
        {
            if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _started) == 0)
            {
                objectHook.Dispose();
                menuEndHook.Dispose();
                ClearTargetHandles();
                return;
            }

            if (objectHook.IsActive)
            {
                _objectHook = objectHook;
            }
            else
            {
                objectHook.Dispose();
            }

            if (menuEndHook.IsActive)
            {
                _menuEndHook = menuEndHook;
            }
            else
            {
                menuEndHook.Dispose();
            }

            if (_objectHook is null && _menuEndHook is null)
            {
                ClearTargetHandles();
            }
        }
    }

    private void DisposeHooks()
    {
        BackgroundWinEventPump.WinEventSubscription? objectHook;
        BackgroundWinEventPump.WinEventSubscription? menuEndHook;
        lock (_hookLock)
        {
            objectHook = _objectHook;
            menuEndHook = _menuEndHook;
            _objectHook = null;
            _menuEndHook = null;
            ClearTargetHandles();
        }

        objectHook?.Dispose();
        menuEndHook?.Dispose();
    }

    private void ClearTargetHandles()
    {
        Volatile.Write(ref _boundProcessId, 0);
        Volatile.Write(ref _desktopThreadId, 0);
        Volatile.Write(ref _defViewHandle, 0);
        Volatile.Write(ref _listViewHandle, 0);
    }

    private bool ShouldForwardObjectEvent(WinEventMessage message)
    {
        if (message.Window == 0
            || message.ObjectId != DockNativeMethods.ObjidWindow
            || message.ChildId != 0)
        {
            return false;
        }

        var listView = Volatile.Read(ref _listViewHandle);
        var defView = Volatile.Read(ref _defViewHandle);
        if (message.Window == listView || message.Window == defView)
        {
            return true;
        }

        var desktopThread = Volatile.Read(ref _desktopThreadId);
        if (desktopThread != 0 && message.EventThread != desktopThread)
        {
            return false;
        }

        return IsDesktopIconsWindow(message.Window);
    }

    private static bool ShouldForwardMenuEndEvent(WinEventMessage message) =>
        message.ChildId == 0;

    private static bool IsDesktopIconsWindow(nint window)
    {
        var buffer = new StringBuilder(64);
        if (DockNativeMethods.GetClassNameW(window, buffer, buffer.Capacity) <= 0)
        {
            return false;
        }

        return DesktopSurfaceWatcher.IsDesktopViewWindow(window, buffer.ToString());
    }

    private void OnBackgroundWinEvent(WinEventMessage message)
    {
        if (Volatile.Read(ref _disposed) != 0
            || Volatile.Read(ref _started) == 0
            || _dispatcher.HasShutdownStarted
            || Interlocked.CompareExchange(ref _dispatchQueued, 1, 0) != 0)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, HandleCoalescedWinEvent);
    }

    private void HandleCoalescedWinEvent()
    {
        Interlocked.Exchange(ref _dispatchQueued, 0);
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _started) == 0)
        {
            return;
        }

        ScheduleCoalescedNotification();
    }

    private void ScheduleCoalescedNotification()
    {
        var now = Environment.TickCount64;
        if (!_coalesceTimer.IsEnabled)
        {
            _burstStartedTick = now;
            _coalesceTimer.Start();
            return;
        }

        if (now - _burstStartedTick < MaxCoalesceBurstMs)
        {
            _coalesceTimer.Stop();
            _coalesceTimer.Start();
        }
    }

    private void OnCoalesceTick(object? sender, EventArgs e)
    {
        _coalesceTimer.Stop();
        _burstStartedTick = 0;
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _started) == 0)
        {
            return;
        }

        VisibilityMaybeChanged?.Invoke();
    }

    private void ArmRebindRetry()
    {
        _rebindRetriesRemaining = MaxRebindRetryAttempts;
        _rebindRetryTimer.Stop();
        _rebindRetryTimer.Start();
    }

    private void OnRebindRetryTick(object? sender, EventArgs e)
    {
        _rebindRetryTimer.Stop();
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _started) == 0)
        {
            return;
        }

        if (TryFindDesktopTarget(out var target))
        {
            _rebindRetriesRemaining = 0;
            InstallHooks(target);
            ScheduleCoalescedNotification();
            return;
        }

        if (--_rebindRetriesRemaining > 0)
        {
            _rebindRetryTimer.Start();
        }
    }

    private void StopTimersOnDispatcher()
    {
        _coalesceTimer.Stop();
        _rebindRetryTimer.Stop();
        _burstStartedTick = 0;
        _rebindRetriesRemaining = 0;
        Interlocked.Exchange(ref _dispatchQueued, 0);
    }
}
