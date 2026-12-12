using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Services;

namespace BingLan.App.Dock;

internal sealed class WindowEventWatcher : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly BackgroundWinEventPump _pump;
    private readonly DispatcherTimer _debounceTimer;
    private readonly DispatcherTimer _reconcileTimer;
    private readonly List<BackgroundWinEventPump.WinEventSubscription> _subscriptions = [];
    private BackgroundWinEventPump.WinEventSubscription? _locationChanges;
    private int _disposed;
    private int _refreshQueued;
    private int _foregroundQueued;
    private bool _paused;

    internal WindowEventWatcher(Dispatcher dispatcher, BackgroundWinEventPump? pump = null)
    {
        _dispatcher = dispatcher;
        _pump = pump ?? BackgroundWinEventPump.Shared;
        _debounceTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(90),
            DispatcherPriority.Background,
            (_, _) => Flush(),
            dispatcher);
        _debounceTimer.Stop();
        _reconcileTimer = new DispatcherTimer(
            TimeSpan.FromSeconds(5),
            DispatcherPriority.Background,
            (_, _) => SnapshotInvalidated?.Invoke(),
            dispatcher);
        _reconcileTimer.Stop();
    }

    internal event Action? SnapshotInvalidated;

    /// <summary>Raised when a real window WinEvent arrives (not on the periodic reconcile timer).</summary>
    internal event Action? ActivityObserved;

    /// <summary>Raised on the next input turn after the foreground window changes, without the snapshot debounce.</summary>
    internal event Action? ForegroundChanged;

    /// <summary>Raised when a top-level window starts minimizing, carrying its handle.</summary>
    internal event Action<nint>? WindowMinimized;

    internal int Start()
    {
        Hook(DockNativeMethods.EventSystemForeground, DockNativeMethods.EventSystemForeground, isObjectRange: false);
        Hook(DockNativeMethods.EventSystemMinimizeStart, DockNativeMethods.EventSystemMinimizeEnd, isObjectRange: false);
        Hook(DockNativeMethods.EventSystemDesktopSwitch, DockNativeMethods.EventSystemDesktopSwitch, isObjectRange: false);
        Hook(DockNativeMethods.EventObjectCreate, DockNativeMethods.EventObjectHide, isObjectRange: true);
        Hook(DockNativeMethods.EventObjectNameChange, DockNativeMethods.EventObjectNameChange, isObjectRange: true);
        Hook(DockNativeMethods.EventObjectCloaked, DockNativeMethods.EventObjectUncloaked, isObjectRange: true);
        _reconcileTimer.Start();
        return _subscriptions.Count;
    }

    internal void WatchWindowMoves(bool enabled)
    {
        if (!enabled)
        {
            _locationChanges?.Dispose();
            _locationChanges = null;
        }
        else if (_disposed == 0)
        {
            _locationChanges ??= _pump.Subscribe(
                DockNativeMethods.EventObjectLocationChange, DockNativeMethods.EventObjectLocationChange,
                static message => BackgroundWinEventPump.IsTopLevelWindowEvent(message),
                OnBackgroundWindowEvent);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        _debounceTimer.Stop();
        _reconcileTimer.Stop();
        WatchWindowMoves(false);
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }
        _subscriptions.Clear();
    }

    private void Hook(uint eventMin, uint eventMax, bool isObjectRange)
    {
        var subscription = _pump.Subscribe(
            eventMin,
            eventMax,
            isObjectRange
                ? static message => BackgroundWinEventPump.IsTopLevelWindowEvent(message)
                : static message => message.ChildId == 0,
            OnBackgroundWindowEvent);
        if (subscription.IsActive)
        {
            _subscriptions.Add(subscription);
        }
        else
        {
            subscription.Dispose();
        }
    }

    private void OnBackgroundWindowEvent(WinEventMessage message)
    {
        if (Volatile.Read(ref _disposed) != 0 || _dispatcher.HasShutdownStarted)
        {
            return;
        }
        UiDiagnostics.Hit(UiActivity.WindowEvent);

        if (message.EventType == DockNativeMethods.EventSystemMinimizeStart && message.Window != 0)
        {
            var minimizedWindow = message.Window;
            _dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (Volatile.Read(ref _disposed) == 0) WindowMinimized?.Invoke(minimizedWindow);
            });
        }

        if (message.EventType == DockNativeMethods.EventSystemForeground
            && Interlocked.CompareExchange(ref _foregroundQueued, 1, 0) == 0)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                Interlocked.Exchange(ref _foregroundQueued, 0);
                if (Volatile.Read(ref _disposed) == 0) ForegroundChanged?.Invoke();
            });
        }

        if (Interlocked.CompareExchange(ref _refreshQueued, 1, 0) != 0)
        {
            return;
        }
        _dispatcher.BeginInvoke(DispatcherPriority.Background, QueueRefresh);
    }

    internal void SetPaused(bool paused)
    {
        if (Volatile.Read(ref _disposed) != 0 || _paused == paused)
        {
            return;
        }
        _paused = paused;
        if (paused)
        {
            _debounceTimer.Stop();
            _reconcileTimer.Stop();
        }
        else if (_subscriptions.Count > 0)
        {
            _reconcileTimer.Start();
            SnapshotInvalidated?.Invoke();
        }
    }

    private void QueueRefresh()
    {
        Interlocked.Exchange(ref _refreshQueued, 0);
        if (Volatile.Read(ref _disposed) != 0 || _paused)
        {
            return;
        }
        ActivityObserved?.Invoke();
        _debounceTimer.Stop();
        _debounceTimer.Start();
    }

    private void Flush()
    {
        _debounceTimer.Stop();
        SnapshotInvalidated?.Invoke();
    }
}
