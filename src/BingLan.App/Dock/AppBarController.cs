using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Taskbar;
using BingLan.Core.Dock;

namespace BingLan.App.Dock;

/// <summary>
/// The AppBar protocol shared by the dock and the top bar: registration, shell
/// notifications, retries and recovery after Explorer recreates the taskbar. Where the
/// window sits and what happens when a reservation fails stay with each subclass.
/// </summary>
internal abstract class AppBarController : IDisposable
{
    private const int ExplorerRecoveryAttemptCount = 5;
    private const int MaxTransientReserveFailures = 3;
    private static readonly TimeSpan ExplorerRecoveryDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan TransientReserveRetryDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan ShellCallBudget = TimeSpan.FromMilliseconds(80);
    private readonly AppBarCallGate _shell = new();
    private protected bool ShellCallDelayed { get; private set; }
    private (uint Edge, PixelRect Strip, Task<(nuint Status, DockNativeMethods.AppBarData Data)> Reply)? _delayedPosition;
    private protected readonly Window _window;
    private protected readonly nint _handle;
    private readonly HwndSource _source;
    private readonly uint _callbackMessage;
    // UI tests reach this field and WindowProc by name through the subclasses, where private members are invisible.
    private protected readonly uint _taskbarCreatedMessage;
    private protected readonly AppBarReservationState _reservation = new();
    private protected readonly AppBarPositionGuard _positionGuard = new();
    private protected readonly AppBarWorkAreaCheck _workAreaCheck = new();
    private readonly DispatcherTimer _deferredPosition;
    private protected readonly DispatcherTimer _reserveRetryTimer;
    private protected DockEdge _edge;
    private protected PixelRect _reservedStrip;
    private protected MonitorSnapshot? _monitor;
    private protected bool _reserveWorkArea;
    private protected bool _fullScreenDetected;
    private protected bool _positioning;
    private bool _updatingLayer;
    private bool _refreshNativeTaskbarLayout;
    private protected bool _transientRecovering;
    private protected int _consecutiveReserveFailures;
    private protected bool _disposed;
    private protected bool _shellProbePending;
    private int _recoveryGeneration;

    private protected AppBarController(Window window, DockEdge edge, string callbackName, string missingSourceMessage)
    {
        _window = window;
        _edge = edge;
        _handle = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_handle)
            ?? throw new InvalidOperationException(missingSourceMessage);
        _callbackMessage = DockNativeMethods.RegisterWindowMessageW(
            $"{callbackName}.{Environment.ProcessId}");
        _taskbarCreatedMessage = DockNativeMethods.RegisterWindowMessageW("TaskbarCreated");
        _deferredPosition = new DispatcherTimer(
            AppBarPositionGuard.DeferredDelay,
            DispatcherPriority.Background,
            (_, _) =>
            {
                _deferredPosition!.Stop();
                if (!_disposed)
                {
                    if (_refreshNativeTaskbarLayout)
                    {
                        _refreshNativeTaskbarLayout = false;
                        InvalidateNativeTaskbarLayout();
                    }
                    PositionDeferred();
                }
            },
            window.Dispatcher);
        _deferredPosition.Stop();
        _reserveRetryTimer = new DispatcherTimer(
            TransientReserveRetryDelay,
            DispatcherPriority.Background,
            (_, _) =>
            {
                _reserveRetryTimer!.Stop();
                if (!_disposed && _reserveWorkArea && !IsReserveSuspended)
                {
                    if (!_reservation.IsRegistered)
                    {
                        Dispatch(_reservation.Apply(true));
                    }
                    Position();
                }
            },
            window.Dispatcher);
        _reserveRetryTimer.Stop();
        _source.AddHook(WindowProc);
    }

    internal event Action? EnvironmentChanged;

    internal event Action? ExplorerRestarted;

    internal event Action? ExplorerNotified;

    internal PixelRect Bounds { get; private protected set; }

    internal DockEdge Edge => _edge;

    internal bool IsReserved => _reservation.IsRegistered;

    internal bool IsFullScreenDetected => _fullScreenDetected;

    internal MonitorSnapshot? Monitor => _monitor;

    internal void EnsureLayer() => UpdateWindowLayer();

    public virtual void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _recoveryGeneration++;
        _transientRecovering = false;
        _consecutiveReserveFailures = 0;
        _deferredPosition.Stop();
        _reserveRetryTimer.Stop();
        Dispatch(_reservation.Release());
        // A timed-out NEW also queues a removal even though IsRegistered is false.
        // Give Explorer a bounded chance to finish both before the HWND is destroyed.
        _shell.WaitUntilIdle(TimeSpan.FromSeconds(1));
        _source.RemoveHook(WindowProc);
        _disposed = true;
    }

    /// <summary>Places the window, claiming the reservation first when one is wanted.</summary>
    private protected abstract void Position();

    /// <summary>Whether the window belongs below ordinary windows instead of on top.</summary>
    private protected abstract bool StaysBelowWindows { get; }

    /// <summary>Queue priority for probing the shell after Explorer recreates the taskbar.</summary>
    private protected abstract DispatcherPriority ExplorerRecoveryPriority { get; }

    private protected virtual bool IsReserveSuspended => false;

    private protected virtual bool WantsReservationAfterRestart => _reserveWorkArea;

    private protected virtual void PositionDeferred() => Position();

    private protected virtual void OnRegistered()
    {
    }

    private protected virtual void OnTaskbarCreated()
    {
    }

    private protected virtual void OnShellNotice(int notice)
    {
    }

    private protected virtual void OnDisplayChanged()
    {
    }

    private protected virtual void OnExplorerRecoveryEnded()
    {
    }

    private protected void Dispatch(IReadOnlyList<AppBarMessage> messages, bool waitForRemoval = true)
    {
        foreach (var message in messages)
        {
            _delayedPosition = null;
            _positionGuard.Reset();
            _workAreaCheck.Reset();
            if (message == AppBarMessage.Register)
            {
                var data = CreateData();
                data.CallbackMessage = _callbackMessage;
                if (!SendAppBarMessage(DockNativeMethods.AbmNew, ref data))
                {
                    _reservation.MarkRegisterFailed();
                }
                else
                {
                    OnRegistered();
                }
            }
            else
            {
                ShellCallDelayed = false;
                _shell.Release(RemoveAppBar, waitForRemoval ? ShellCallBudget : TimeSpan.Zero);
            }
        }
    }

    private void RemoveAppBar()
    {
        if (NativeMethods.GetWindowThreadProcessId(_handle, out var owner) != 0 && owner != Environment.ProcessId)
            return;
        var data = CreateData();
        DockNativeMethods.SHAppBarMessage(DockNativeMethods.AbmRemove, ref data);
    }

    // A timed-out call still owns its copy of APPBARDATA. A late registration must
    // be released before another request can reuse this HWND.
    private protected bool SendAppBarMessage(uint message, ref DockNativeMethods.AppBarData data)
    {
        var request = data;
        // SETPOS can finish during the retry delay. Reuse the reply only after a fresh
        // QUERYPOS still requests the very same strip on this registration.
        if (message == DockNativeMethods.AbmSetPos && _delayedPosition is { } previous)
        {
            _delayedPosition = null;
            if (previous.Edge == data.Edge && previous.Strip == ToPixel(data.Rectangle)
                && previous.Reply.IsCompletedSuccessfully && previous.Reply.Result.Status != 0)
            {
                data = previous.Reply.Result.Data;
                ShellCallDelayed = false;
                return true;
            }
        }
        var original = data;
        ShellCallDelayed = !_shell.TryInvoke(DockNativeMethods.WithCallerDpi(() =>
        {
            var status = DockNativeMethods.SHAppBarMessage(message, ref request);
            return (Status: status, Data: request);
        }), ShellCallBudget, out var response, pending =>
        {
            if (message == DockNativeMethods.AbmNew) _shell.Release(RemoveAppBar, TimeSpan.Zero);
            if (message == DockNativeMethods.AbmSetPos)
                _delayedPosition = (original.Edge, ToPixel(original.Rectangle), pending);
        });
        if (ShellCallDelayed) return false;
        data = response.Data;
        return response.Status != 0;
    }

    /// <summary>
    /// Asks Explorer where <paramref name="requested"/> may go. Explorer may silently drop an
    /// AppBar registration (for example across monitor changes or shell hiccups), so a failed
    /// query registers once more before giving up.
    /// </summary>
    private protected bool TryQueryStrip(PixelRect requested, out DockNativeMethods.AppBarData data)
    {
        data = CreateStripData(requested);
        if (SendAppBarMessage(DockNativeMethods.AbmQueryPos, ref data))
        {
            return true;
        }
        if (ShellCallDelayed) return false;

        Dispatch(_reservation.Apply(true, targetChanged: true));
        if (!_reservation.IsRegistered)
        {
            return false;
        }

        data = CreateStripData(requested);
        return SendAppBarMessage(DockNativeMethods.AbmQueryPos, ref data);
    }

    /// <summary>Keeps the reservation for another attempt; false when the retries are used up.</summary>
    private protected bool TryScheduleReserveRetry()
    {
        if (AppBarReservationState.CountReserveFailure(
                _consecutiveReserveFailures, _reserveRetryTimer.IsEnabled, MaxTransientReserveFailures) is not { } failures)
        {
            ShellCallDelayed = false;
            return false;
        }
        _consecutiveReserveFailures = failures;
        _transientRecovering = true;
        if (!_reserveRetryTimer.IsEnabled)
        {
            _reserveRetryTimer.Start();
        }
        return true;
    }

    private protected nint WindowProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (_disposed)
        {
            return 0;
        }

        if (_taskbarCreatedMessage != 0 && (uint)message == _taskbarCreatedMessage)
        {
            ShellCallDelayed = false;
            _delayedPosition = null;
            InvalidateNativeTaskbarLayout();
            _shellProbePending = true;
            _transientRecovering = false;
            _consecutiveReserveFailures = 0;
            OnTaskbarCreated();
            _reserveRetryTimer.Stop();
            _deferredPosition.Stop();
            // A primary DPI change can broadcast TaskbarCreated while Explorer still
            // holds this HWND's old strip. ABM_NEW rejects duplicate registrations.
            // Queue removal before the next registration without blocking the broadcast.
            Dispatch(_reservation.Release(), waitForRemoval: false);
            _reservedStrip = default;
            _positionGuard.Reset();
            _workAreaCheck.Reset();
            var recoveryGeneration = ++_recoveryGeneration;
            _window.Dispatcher.BeginInvoke(
                ExplorerRecoveryPriority,
                () => _ = RecoverAfterExplorerRestartAsync(recoveryGeneration));
            return 0;
        }

        if ((uint)message == _callbackMessage)
        {
            var notice = (int)wParam;
            OnShellNotice(notice);
            if (notice == DockNativeMethods.AbnPosChanged)
            {
                if (IsMonitorSnapshotStale())
                {
                    _window.Dispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        NotifyEnvironmentChanged);
                }
                else if (_positionGuard.TryHandleNow(Environment.TickCount64))
                {
                    DeferShellCallback(Position);
                }
                else if (!_deferredPosition.IsEnabled)
                {
                    _deferredPosition.Start();
                }
            }
            return 0;
        }

        switch (message)
        {
            case DockNativeMethods.WmActivate when _reservation.IsRegistered:
                var activationState = (ushort)(wParam.ToInt64() & 0xFFFF);
                DeferShellCallback(() => NotifyAppBar(
                    DockNativeMethods.AbmActivate,
                    activationState != DockNativeMethods.WaInactive ? 1 : 0));
                break;
            case DockNativeMethods.WmWindowPosChanged
                when AppBarPositionGuard.ShouldNotifyWindowPosChanged(
                    _reservation.IsRegistered,
                    _positioning,
                    _updatingLayer,
                    IsZOrderOnlyWindowPosChanged(lParam)):
                DeferShellCallback(() => NotifyAppBar(DockNativeMethods.AbmWindowPosChanged, 0));
                break;
            // A work-area change can leave Explorer holding a stale strip, for example
            // after moving to a monitor with another scale; Position compares the two
            // once things settle.
            case NativeMethods.WmSettingChange
                when wParam == NativeMethods.SpiSetWorkArea && !_reservation.IsRegistered:
                _window.Dispatcher.BeginInvoke(DispatcherPriority.Background,
                    NotifyEnvironmentChanged);
                break;
            case NativeMethods.WmSettingChange when wParam == NativeMethods.SpiSetWorkArea:
                _refreshNativeTaskbarLayout = true;
                if (!_deferredPosition.IsEnabled)
                {
                    _deferredPosition.Start();
                }
                break;
            case DockNativeMethods.WmDisplayChange:
            case DockNativeMethods.WmDpiChanged:
                _window.Dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    NotifyEnvironmentChanged);
                // After the queued pass, so the dock's settle timer never runs ahead of it.
                OnDisplayChanged();
                break;
        }

        return 0;
    }

    private protected bool IsMonitorSnapshotStale() =>
        _monitor is not null
        && AppBarReservationState.IsSnapshotStale(
            _monitor.DeviceName,
            _monitor.Bounds,
            _monitor.Dpi,
            MonitorCatalog.GetAll().Select(candidate => (candidate.DeviceName, candidate.Bounds, candidate.Dpi)));

    private async Task RecoverAfterExplorerRestartAsync(int recoveryGeneration)
    {
        var shellResponsive = false;
        try
        {
            for (var attempt = 1; attempt <= ExplorerRecoveryAttemptCount; attempt++)
            {
                if (_disposed || recoveryGeneration != _recoveryGeneration)
                {
                    return;
                }

                shellResponsive = await Task.Run(TaskbarAdapter.IsTaskbarResponsive);
                if (_disposed || recoveryGeneration != _recoveryGeneration)
                {
                    return;
                }
                if (shellResponsive)
                {
                    if (!WantsReservationAfterRestart)
                    {
                        break;
                    }
                    Dispatch(_reservation.Apply(true));
                    if (_reservation.IsRegistered)
                    {
                        break;
                    }
                }

                if (attempt < ExplorerRecoveryAttemptCount)
                {
                    await Task.Delay(ExplorerRecoveryDelay);
                }
            }
        }
        finally
        {
            if (recoveryGeneration == _recoveryGeneration)
            {
                _shellProbePending = false;
                OnExplorerRecoveryEnded();
            }
        }

        if (_disposed || recoveryGeneration != _recoveryGeneration || !shellResponsive)
        {
            return;
        }

        InvalidateNativeTaskbarLayout();
        PositionDeferred();
        ExplorerRestarted?.Invoke();
    }

    private void InvalidateNativeTaskbarLayout()
    {
        if (_monitor is not null)
        {
            TaskbarEdgeGuard.InvalidateNativeTaskbarLayout(_monitor.Bounds);
        }
    }

    private protected void NotifyEnvironmentChanged()
    {
        if (_disposed) return;
        InvalidateNativeTaskbarLayout();
        EnvironmentChanged?.Invoke();
    }

    /// <summary>Raises <see cref="EnvironmentChanged"/> without dropping the cached taskbar layout.</summary>
    private protected void RaiseEnvironmentChanged() => EnvironmentChanged?.Invoke();

    private protected void RaiseExplorerNotified() => ExplorerNotified?.Invoke();

    private protected virtual void NotifyAppBar(uint message, nint parameter)
    {
        var data = CreateData();
        data.Parameter = parameter;
        SendAppBarMessage(message, ref data);
        if (!ShellCallDelayed) ExplorerNotified?.Invoke();
    }

    private void DeferShellCallback(Action action)
    {
        var generation = _recoveryGeneration;
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_disposed && generation == _recoveryGeneration && _reservation.IsRegistered)
            {
                action();
            }
        });
    }

    private static bool IsZOrderOnlyWindowPosChanged(nint lParam)
    {
        if (lParam == 0)
        {
            return false;
        }
        return AppBarPositionGuard.IsZOrderOnlyWindowPosFlags(
            Marshal.PtrToStructure<NativeMethods.WindowPos>(lParam).Flags);
    }

    private protected void UpdateWindowLayer()
    {
        var insertAfter = StaysBelowWindows
            ? DockNativeMethods.HwndBottom
            : DockNativeMethods.HwndTopmost;
        var previous = _updatingLayer;
        _updatingLayer = true;
        try
        {
            NativeMethods.SetWindowPos(
                _handle,
                insertAfter,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
        }
        finally
        {
            _updatingLayer = previous;
        }
    }

    private DockNativeMethods.AppBarData CreateData() => new()
    {
        Size = (uint)Marshal.SizeOf<DockNativeMethods.AppBarData>(),
        Window = _handle
    };

    private DockNativeMethods.AppBarData CreateStripData(PixelRect requested)
    {
        var data = CreateData();
        data.Edge = (uint)_edge;
        data.Rectangle = ToNative(requested);
        return data;
    }

    private protected static DockNativeMethods.NativeRect ToNative(PixelRect rectangle) => new()
    {
        Left = rectangle.Left,
        Top = rectangle.Top,
        Right = rectangle.Right,
        Bottom = rectangle.Bottom
    };

    private protected static PixelRect ToPixel(DockNativeMethods.NativeRect rectangle) =>
        new(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom);
}
