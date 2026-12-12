using System.Windows.Interop;
using System.Windows.Threading;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private const int WmDeviceChange = 0x0219;
    private const long DbtDevNodesChanged = 0x0007;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private static readonly TimeSpan PeripheralDeviceChangeDebounce = TimeSpan.FromMilliseconds(800);

    private DispatcherTimer? _peripheralRefreshTimer;
    private DispatcherTimer? _peripheralDeviceDebounceTimer;
    private HwndSource? _peripheralDeviceWatcherSource;

    /// <summary>
    /// Synchronizes the standalone root peripheral battery card window and activates or parks the
    /// shared peripheral battery source and hotplug watcher accordingly.
    /// </summary>
    private void ApplyPeripheralBatteryCard()
    {
        var component = _state.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery);
        var window = _windows.OfType<PeripheralBatteryWidgetWindow>()
            .FirstOrDefault(win => !IsSecondaryWindow(win));

        if (!component.IsVisible)
        {
            if (window is not null)
            {
                window.CopyPlacementTo(component.Placement);
                component.IsLocked = window.IsWidgetLocked;
                _windows.Remove(window);
                _windowsHiddenFromTray.Remove(window);
                if (!window.IsClosingOrClosed)
                {
                    window.CanClose = true;
                    using (window.SuppressPlacementCapture())
                    {
                        window.Close();
                    }
                }
            }
            _topBarEnvironment.UpdatePeripheralBatterySource();
            return;
        }

        if (!CanPresentRootWidgets
            || IsInformationCardSuppressed(null, DesktopComponentKind.PeripheralBattery))
        {
            if (window is not null)
            {
                _windowsHiddenFromTray.Remove(window);
                window.HideFromApp();
            }
            _topBarEnvironment.UpdatePeripheralBatterySource();
            return;
        }

        if (window is null)
        {
            SanitizeRootPlacement(component.Placement);
            window = CreatePeripheralBatteryWindow();
        }

        window.ApplyComponent(component);
        window.ApplyPlacement(component.Placement, component.IsLocked);
        ShowRootWindow(window);

        _topBarEnvironment.UpdatePeripheralBatterySource();
        _topBarEnvironment.RefreshPeripheralBatteryIfDue();
        window.RefreshPeripheralBatteryCard();
    }

    private PeripheralBatteryWidgetWindow CreatePeripheralBatteryWindow()
    {
        var window = new PeripheralBatteryWidgetWindow(
            _topBarEnvironment.ReadPeripheralBattery,
            _topBarEnvironment.RefreshPeripheralBatteryIfDue,
            _topBarEnvironment.TryForceRefreshPeripheralBattery)
        {
            ShowInTaskbar = false
        };
        Wire(window);
        _windows.Add(window);
        return window;
    }

    private PeripheralBatteryWidgetWindow CreateSecondaryPeripheralBatteryWindow() =>
        CreatePeripheralBatteryWindow();

    private void OnSecondaryPeripheralBatteryChanged()
    {
        _topBarEnvironment.UpdatePeripheralBatterySource();
        if (HasActivePeripheralBatteryCard())
        {
            _topBarEnvironment.RefreshPeripheralBatteryIfDue();
        }
    }

    /// <summary>True while at least one visible standalone peripheral battery desktop card is live.</summary>
    private bool HasActivePeripheralBatteryCard() =>
        _windows.OfType<PeripheralBatteryWidgetWindow>()
            .Any(window => !window.IsClosingOrClosed && window.IsVisible);

    /// <summary>Repaints only visible standalone peripheral battery cards after a shared refresh.</summary>
    private void RefreshPeripheralBatteryCards()
    {
        foreach (var window in _windows.OfType<PeripheralBatteryWidgetWindow>())
        {
            if (window.IsClosingOrClosed || !window.IsVisible)
            {
                continue;
            }
            window.RefreshPeripheralBatteryCard();
        }
    }

    /// <summary>
    /// Starts the single shared 60s refresh timer and <c>WM_DEVICECHANGE</c> (800ms debounce)
    /// watcher. Only active while either the TopBar peripheral module or a standalone card is on.
    /// </summary>
    private void StartPeripheralBatteryMonitoring()
    {
        if (_isExiting || _sessionEndedHandled)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        if (_peripheralRefreshTimer is null)
        {
            _peripheralRefreshTimer = new DispatcherTimer(
                PeripheralBatteryService.SuccessRefreshInterval,
                DispatcherPriority.Background,
                OnPeripheralRefreshTimerTick,
                dispatcher);
        }
        if (!_peripheralRefreshTimer.IsEnabled)
        {
            _peripheralRefreshTimer.Start();
        }

        if (_peripheralDeviceDebounceTimer is null)
        {
            _peripheralDeviceDebounceTimer = new DispatcherTimer(
                PeripheralDeviceChangeDebounce,
                DispatcherPriority.Background,
                OnPeripheralDeviceChangeSettled,
                dispatcher)
            {
                IsEnabled = false
            };
        }

        if (_peripheralDeviceWatcherSource is null)
        {
            // Top-level (not HWND_MESSAGE) invisible tool window so Windows broadcasts
            // WM_DEVICECHANGE / DBT_DEVNODES_CHANGED to it regardless of which consumer is open.
            var parameters = new HwndSourceParameters("BingLanPeripheralDeviceWatcher")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ExtendedWindowStyle = WsExToolWindow | WsExNoActivate
            };
            var source = new HwndSource(parameters);
            source.AddHook(PeripheralDeviceChangeHook);
            _peripheralDeviceWatcherSource = source;
        }
    }

    /// <summary>
    /// Stops and disposes the shared peripheral refresh timer and <c>WM_DEVICECHANGE</c> watcher
    /// when both TopBar peripheral battery and all desktop cards are inactive or on exit.
    /// </summary>
    private void StopPeripheralBatteryMonitoring()
    {
        if (_peripheralRefreshTimer is not null)
        {
            _peripheralRefreshTimer.Stop();
            _peripheralRefreshTimer.Tick -= OnPeripheralRefreshTimerTick;
            _peripheralRefreshTimer = null;
        }

        if (_peripheralDeviceDebounceTimer is not null)
        {
            _peripheralDeviceDebounceTimer.Stop();
            _peripheralDeviceDebounceTimer.Tick -= OnPeripheralDeviceChangeSettled;
            _peripheralDeviceDebounceTimer = null;
        }

        if (_peripheralDeviceWatcherSource is not null)
        {
            _peripheralDeviceWatcherSource.RemoveHook(PeripheralDeviceChangeHook);
            _peripheralDeviceWatcherSource.Dispose();
            _peripheralDeviceWatcherSource = null;
        }
    }

    private void OnPeripheralRefreshTimerTick(object? sender, EventArgs e)
    {
        if (_isExiting || _sessionEndedHandled || IsManualGameMode)
        {
            return;
        }
        _topBarEnvironment.RefreshPeripheralBatteryIfDue();
    }

    private nint PeripheralDeviceChangeHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmDeviceChange
            && wParam.ToInt64() == DbtDevNodesChanged
            && _peripheralDeviceDebounceTimer is { } timer)
        {
            timer.Stop();
            timer.Start();
        }
        return nint.Zero;
    }

    private void OnPeripheralDeviceChangeSettled(object? sender, EventArgs e)
    {
        _peripheralDeviceDebounceTimer?.Stop();
        if (_isExiting || _sessionEndedHandled || IsManualGameMode)
        {
            return;
        }
        _topBarEnvironment.TryForceRefreshPeripheralBattery();
    }
}
