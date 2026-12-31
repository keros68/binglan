using System.Windows.Interop;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Microsoft.Win32;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private DispatcherTimer? _todoReminderTimer;
    private TodoReminderToastWindow? _todoReminderToast;
    private bool _todoReminderSystemEventsHooked;
    private readonly Dictionary<Guid, DateTime> _deferredTodoTriggers = [];

    private void SyncTodoReminderRuntime(bool evaluateNow)
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            StopTodoReminderRuntime(disposing: false);
            return;
        }

        PruneStaleDeferredTodoTriggers();

        var hasAnyArmed = _state.TodoWidgets.Any(widget =>
            widget.Items.Any(item => TodoReminderRules.GetTargetTriggerTime(item) is not null));
        if (!hasAnyArmed)
        {
            StopTodoReminderRuntime(disposing: false);
            return;
        }

        EnsureTodoReminderSystemEventsHooked();
        var now = DateTime.Now;
        if (evaluateNow)
        {
            EvaluateDueTodoReminders(now);
        }
        else
        {
            CloseToastIfNoLongerRelevant();
        }
        ScheduleTodoReminderTimer(now);
    }

    private void EnsureTodoReminderSystemEventsHooked()
    {
        if (_todoReminderSystemEventsHooked)
        {
            return;
        }
        _todoReminderSystemEventsHooked = true;
        SystemEvents.TimeChanged += OnTodoReminderSystemTimeChanged;
        SystemEvents.PowerModeChanged += OnTodoReminderPowerModeChanged;
    }

    private void OnTodoReminderSystemTimeChanged(object? sender, EventArgs e) => DispatchTodoReminderCatchUp();

    private void OnTodoReminderPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            DispatchTodoReminderCatchUp();
        }
    }

    private void DispatchTodoReminderCatchUp()
    {
        if (_isExiting || _sessionEndedHandled)
        {
            return;
        }
        var dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        if (dispatcher.HasShutdownStarted)
        {
            return;
        }
        _ = dispatcher.BeginInvoke(DispatcherPriority.Background, () => SyncTodoReminderRuntime(evaluateNow: true));
    }

    private void OnTodoReminderTimerTick(object? sender, EventArgs e)
    {
        _todoReminderTimer?.Stop();
        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            StopTodoReminderRuntime(disposing: false);
            return;
        }

        var now = DateTime.Now;
        EvaluateDueTodoReminders(now);
        ScheduleTodoReminderTimer(now);
    }

    private void ScheduleTodoReminderTimer(DateTime now)
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            _todoReminderTimer?.Stop();
            return;
        }

        var delay = TodoReminderRules.ComputeNextTimerDelay(
            _state.TodoWidgets,
            now,
            IsTodoTriggerDeferred);
        if (delay is null)
        {
            _todoReminderTimer?.Stop();
            return;
        }

        if (_todoReminderTimer is null)
        {
            _todoReminderTimer = new DispatcherTimer(DispatcherPriority.Background);
            _todoReminderTimer.Tick += OnTodoReminderTimerTick;
        }
        _todoReminderTimer.Stop();
        _todoReminderTimer.Interval = delay.Value;
        _todoReminderTimer.Start();
    }

    private bool IsTodoTriggerDeferred(Guid itemId, DateTime trigger) =>
        _deferredTodoTriggers.TryGetValue(itemId, out var deferred) && deferred == trigger;

    private void PruneStaleDeferredTodoTriggers()
    {
        if (_deferredTodoTriggers.Count == 0)
        {
            return;
        }

        var activeById = new Dictionary<Guid, DateTime>();
        foreach (var widget in _state.TodoWidgets)
        {
            foreach (var item in widget.Items)
            {
                if (TodoReminderRules.GetTargetTriggerTime(item) is { } trigger)
                {
                    activeById[item.Id] = trigger;
                }
            }
        }

        foreach (var entry in _deferredTodoTriggers.ToArray())
        {
            if (!activeById.TryGetValue(entry.Key, out var liveTrigger) || liveTrigger != entry.Value)
            {
                _deferredTodoTriggers.Remove(entry.Key);
            }
        }
    }

    private void EvaluateDueTodoReminders(DateTime now)
    {
        var due = TodoReminderRules.CollectDueReminders(_state.TodoWidgets, now)
            .Where(entry => !IsTodoTriggerDeferred(entry.Item.Id, entry.TriggerTime))
            .ToList();
        if (due.Count == 0)
        {
            return;
        }

        var quiet = IsGameModeActive || _alertsMuted;
        var fullScreenInFront = _fullScreenWatcher.IsFullScreenInFront;
        var trueFullScreenInFront = _fullScreenWatcher.IsTrueFullScreenInFront || IsTrueFullScreenInFront();
        var notificationState = UserNotificationStateInterop.Query();

        if (TodoReminderRules.ShouldSuppressAlert(
                fullScreenInFront,
                trueFullScreenInFront,
                quiet,
                notificationState))
        {
            foreach (var entry in due)
            {
                _deferredTodoTriggers[entry.Item.Id] = entry.TriggerTime;
            }
            DismissTodoReminderToast(acknowledge: false);
            return;
        }

        // Prevent re-firing the same batch while the toast is already visible on screen.
        foreach (var entry in due)
        {
            _deferredTodoTriggers[entry.Item.Id] = entry.TriggerTime;
        }

        var wantsSound = due.Any(entry => entry.Item.ReminderSound);
        if (TodoReminderRules.ShouldAllowSound(
                wantsSound,
                fullScreenInFront,
                trueFullScreenInFront,
                quiet,
                notificationState))
        {
            _focusAlertTone ??= new FocusAlertTone();
            _focusAlertTone.Play();
        }

        ShowTodoReminderToast(due);
    }

    private void ShowTodoReminderToast(IReadOnlyList<DueTodoReminder> due)
    {
        var targetMonitor = ResolveReminderTargetMonitor(due[0].Widget);
        if (_todoReminderToast is { IsLoaded: true } existing)
        {
            existing.ShowReminders(due, _state.Style, targetMonitor);
            return;
        }

        var toast = new TodoReminderToastWindow();
        toast.CompleteRequested += OnTodoReminderCompleteRequested;
        toast.SnoozeRequested += OnTodoReminderSnoozeRequested;
        toast.Dismissed += OnTodoReminderDismissed;
        toast.Closed += (_, _) =>
        {
            if (ReferenceEquals(_todoReminderToast, toast))
            {
                _todoReminderToast = null;
            }
        };
        _todoReminderToast = toast;
        toast.ShowReminders(due, _state.Style, targetMonitor);
    }

    private MonitorSnapshot? ResolveReminderTargetMonitor(TodoWidgetState widget)
    {
        var monitors = MonitorCatalog.GetAll();
        if (monitors.Count == 0)
        {
            return null;
        }

        var owningWindow = _windows.OfType<TodoWidgetWindow>()
            .FirstOrDefault(window => !window.IsClosingOrClosed && window.State.Id == widget.Id && window.IsVisible);
        if (owningWindow is not null)
        {
            var handle = new WindowInteropHelper(owningWindow).Handle;
            if (handle != 0)
            {
                var monitorHandle = DockNativeMethods.MonitorFromWindow(handle, DockNativeMethods.MonitorDefaultToNearest);
                var matched = monitors.FirstOrDefault(screen => screen.MonitorHandle == monitorHandle);
                if (matched is not null)
                {
                    return matched;
                }
            }
        }

        return monitors.FirstOrDefault(screen => screen.IsPrimary) ?? monitors[0];
    }

    private void OnTodoReminderCompleteRequested(DueTodoReminder entry)
    {
        StopTodoChimeIfIdle();
        var now = DateTime.Now;
        var changed = TodoService.SetCompleted(entry.Widget, entry.Item.Id, true);
        changed |= TodoReminderRules.Acknowledge(entry.Item, now);
        _deferredTodoTriggers.Remove(entry.Item.Id);
        if (changed)
        {
            RefreshTodoWidgetAfterReminderAction(entry.Widget);
            ScheduleSave();
        }
        SyncTodoReminderRuntime(evaluateNow: false);
    }

    private void OnTodoReminderSnoozeRequested(IReadOnlyList<DueTodoReminder> entries)
    {
        StopTodoChimeIfIdle();
        var now = DateTime.Now;
        var touchedWidgets = new HashSet<TodoWidgetState>();
        foreach (var entry in entries)
        {
            if (TodoReminderRules.Snooze(entry.Item, now) is not null)
            {
                _deferredTodoTriggers.Remove(entry.Item.Id);
                touchedWidgets.Add(entry.Widget);
            }
        }
        foreach (var widget in touchedWidgets)
        {
            RefreshTodoWidgetAfterReminderAction(widget);
        }
        if (touchedWidgets.Count > 0)
        {
            ScheduleSave();
        }
        SyncTodoReminderRuntime(evaluateNow: false);
    }

    private void OnTodoReminderDismissed(IReadOnlyList<DueTodoReminder> entries, bool timedOut)
    {
        StopTodoChimeIfIdle();
        var now = DateTime.Now;
        var changed = false;
        foreach (var entry in entries)
        {
            changed |= TodoReminderRules.Acknowledge(entry.Item, now);
            _deferredTodoTriggers.Remove(entry.Item.Id);
        }
        if (changed)
        {
            ScheduleSave();
        }
        SyncTodoReminderRuntime(evaluateNow: false);
    }

    private void RefreshTodoWidgetAfterReminderAction(TodoWidgetState widget)
    {
        foreach (var window in _windows.OfType<TodoWidgetWindow>()
                     .Where(win => !win.IsClosingOrClosed && win.State.Id == widget.Id))
        {
            window.RefreshFromExternalTodoMutation();
        }
        _topBar.RefreshTodoSummary();
        foreach (var information in _windows.OfType<InformationWidgetWindow>())
        {
            information.RefreshTodoMarks();
        }
    }

    private void CloseToastIfNoLongerRelevant()
    {
        if (_todoReminderToast is not { IsLoaded: true } toast)
        {
            return;
        }
        var stillRelevant = toast.Reminders.Any(entry =>
            entry.Widget.Items.Contains(entry.Item)
            && TodoReminderRules.HasArmedReminder(entry.Item));
        if (!stillRelevant)
        {
            DismissTodoReminderToast(acknowledge: false);
        }
    }

    private void DismissTodoReminderToast(bool acknowledge)
    {
        if (_todoReminderToast is not { } toast)
        {
            return;
        }
        var snapshot = toast.Reminders;
        _todoReminderToast = null;
        toast.DismissSilently();
        StopTodoChimeIfIdle();
        if (acknowledge && snapshot.Count > 0)
        {
            var now = DateTime.Now;
            var changed = false;
            foreach (var entry in snapshot)
            {
                changed |= TodoReminderRules.Acknowledge(entry.Item, now);
                _deferredTodoTriggers.Remove(entry.Item.Id);
            }
            if (changed)
            {
                ScheduleSave();
            }
        }
    }

    private void StopTodoChimeIfIdle()
    {
        if (!_focusAlertActive)
        {
            _focusAlertTone?.StopAndRelease();
        }
    }

    private void StopTodoReminderRuntime(bool disposing)
    {
        _todoReminderTimer?.Stop();
        DismissTodoReminderToast(acknowledge: false);
        if (_todoReminderSystemEventsHooked)
        {
            _todoReminderSystemEventsHooked = false;
            SystemEvents.TimeChanged -= OnTodoReminderSystemTimeChanged;
            SystemEvents.PowerModeChanged -= OnTodoReminderPowerModeChanged;
        }
        if (disposing)
        {
            if (_todoReminderTimer is not null)
            {
                _todoReminderTimer.Tick -= OnTodoReminderTimerTick;
                _todoReminderTimer = null;
            }
            _deferredTodoTriggers.Clear();
        }
    }
}
