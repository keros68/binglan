using System.Windows.Threading;
using BingLan.App.Services;
using BingLan.App.Windows;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private DesktopPowerMonitor? _powerMonitor;
    private bool IsDisplaySuspended => _sessionLocked || _powerMonitor?.DisplayOff == true;

    private void InitializePowerMonitoring()
    {
        _powerMonitor = new DesktopPowerMonitor(_hotkeys.Handle);
        _powerMonitor.Changed += () => Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            if (_isExiting || _exitRequested) return;
            ApplyMotionPreference();
            ApplyDisplayDemand();
        });
    }

    private void ApplyDisplayDemand()
    {
        var suspended = IsDisplaySuspended;
        UiDiagnostics.SetDisplaySuspended(suspended);
        _fullScreenWatcher.SetPaused(suspended);
        _dock.SetSessionLocked(suspended);
        _topBar.SetSessionLocked(suspended);
        if (HasActiveFocusCard())
        {
            if (suspended)
            {
                ReleaseActiveFocusAlertLifts();
                foreach (var window in _windows.OfType<FocusWidgetWindow>())
                {
                    if (!window.IsClosingOrClosed) window.SuspendAlertVisual();
                }
                ScheduleFocusTimer(DateTimeOffset.Now);
            }
            else SyncFocusRuntime(advanceClocks: true);
        }
        UpdateSamplingMode();
        if (suspended)
        {
            DismissTodoReminderToast(acknowledge: false, requeueAsSuppressed: true);
        }
        else
        {
            ReleaseSuppressedTodoReminders();
        }
    }
}
