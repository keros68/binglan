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
    private FocusAlertTone? _todoAlertTone;
    private bool _todoReminderSystemEventsHooked;

    // Triggers currently displayed in the open toast; cleared when the toast closes or items change.
    private readonly Dictionary<Guid, DateTime> _activeToastTriggers = [];

    // Triggers suppressed while fullscreen, Game Mode, lock screen, or Focus Assist is active;
    // released automatically when the suppressing condition clears so reminders are not lost.
    private readonly Dictionary<Guid, DateTime> _suppressedTodoTriggers = [];

    // Last user input when the open toast appeared, and when an unattended toast timed out.
    private uint? _todoToastShownInput;
    private uint? _todoAwayInput;

    private bool IsTodoReminderUserAway()
    {
        if (_todoAwayInput is null)
        {
            return false;
        }
        if (TodoReminderRules.WasUnattended(_todoAwayInput, ShellSurfaceNativeMethods.GetLastInputTick()))
        {
            return true;
        }
        _todoAwayInput = null;
        return false;
    }

    /// <summary>Starts reminders for this run; anything that came due while BingLan was closed is skipped.</summary>
    private void StartTodoReminderRuntime()
    {
        if (TodoReminderRules.SkipMissed(_state.TodoWidgets, DateTime.Now))
        {
            ScheduleSave();
        }
        SyncTodoReminderRuntime(evaluateNow: true);
    }

    private void SyncTodoReminderRuntime(bool evaluateNow)
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            StopTodoReminderRuntime(disposing: false);
            return;
        }

        PruneStaleTodoTriggerMaps();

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
            ReconcileActiveToast();
        }
        ScheduleTodoReminderTimer(now);
    }

    private void ReleaseSuppressedTodoReminders()
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled || _suppressedTodoTriggers.Count == 0)
        {
            return;
        }
        _suppressedTodoTriggers.Clear();
        SyncTodoReminderRuntime(evaluateNow: true);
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

    private void OnTodoReminderSystemTimeChanged(object? sender, EventArgs e)
    {
        TimeZoneInfo.ClearCachedData();
        DispatchTodoReminderCatchUp();
    }

    private void OnTodoReminderPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            TimeZoneInfo.ClearCachedData();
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
        if (_suppressedTodoTriggers.Count > 0 && !IsTodoAlertSuppressedNow())
        {
            // Focus Assist / QUNS cleared without an OS callback; release suppressed reminders for delivery.
            _suppressedTodoTriggers.Clear();
        }
        EvaluateDueTodoReminders(now);
        ScheduleTodoReminderTimer(now);
    }

    private bool IsTodoAlertSuppressedNow() =>
        TodoReminderRules.ShouldSuppressAlert(
            _fullScreenWatcher.IsFullScreenInFront,
            _fullScreenWatcher.IsTrueFullScreenInFront || IsTrueFullScreenInFront(),
            IsGameModeActive || _alertsMuted || IsDisplaySuspended || _displayDisconnected || IsTodoReminderUserAway(),
            UserNotificationStateInterop.Query());

    private bool ShouldScheduleSuppressedRecheck() =>
        _suppressedTodoTriggers.Count > 0
        && !IsDisplaySuspended
        && !_displayDisconnected
        && !IsGameModeActive
        && !_alertsMuted
        && !_fullScreenWatcher.IsFullScreenInFront
        && !_fullScreenWatcher.IsTrueFullScreenInFront;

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
            IsTodoTriggerDeferred,
            hasSuppressed: ShouldScheduleSuppressedRecheck());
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
        (_activeToastTriggers.TryGetValue(itemId, out var active) && active == trigger)
        || (_suppressedTodoTriggers.TryGetValue(itemId, out var suppressed) && suppressed == trigger);

    private void PruneStaleTodoTriggerMaps()
    {
        if (_activeToastTriggers.Count == 0 && _suppressedTodoTriggers.Count == 0)
        {
            return;
        }

        var liveById = new Dictionary<Guid, DateTime>();
        foreach (var widget in _state.TodoWidgets)
        {
            foreach (var item in widget.Items)
            {
                if (TodoReminderRules.GetTargetTriggerTime(item) is { } trigger)
                {
                    liveById[item.Id] = trigger;
                }
            }
        }

        PruneMap(_activeToastTriggers, liveById);
        PruneMap(_suppressedTodoTriggers, liveById);
    }

    private static void PruneMap(Dictionary<Guid, DateTime> map, Dictionary<Guid, DateTime> liveById)
    {
        foreach (var entry in map.ToArray())
        {
            if (!liveById.TryGetValue(entry.Key, out var liveTrigger) || liveTrigger != entry.Value)
            {
                map.Remove(entry.Key);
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

        var quiet = IsGameModeActive || _alertsMuted || IsDisplaySuspended || _displayDisconnected
            || IsTodoReminderUserAway();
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
                _suppressedTodoTriggers[entry.Item.Id] = entry.TriggerTime;
            }
            DismissTodoReminderToast(acknowledge: false, requeueAsSuppressed: true);
            return;
        }

        // Merge with any currently displayed still-relevant reminders so late arrivals
        // never drop or overwrite an in-flight toast.
        var merged = new List<DueTodoReminder>();
        var seen = new HashSet<Guid>();
        if (_todoReminderToast is { } openToast)
        {
            foreach (var existing in openToast.Reminders)
            {
                if (IsEntryStillLive(existing) && seen.Add(existing.Item.Id))
                {
                    merged.Add(existing);
                }
            }
        }
        foreach (var entry in due)
        {
            if (seen.Add(entry.Item.Id))
            {
                merged.Add(entry);
            }
        }
        merged.Sort((left, right) => left.TriggerTime.CompareTo(right.TriggerTime));

        _activeToastTriggers.Clear();
        foreach (var entry in merged)
        {
            _activeToastTriggers[entry.Item.Id] = entry.TriggerTime;
            _suppressedTodoTriggers.Remove(entry.Item.Id);
        }

        var wantsSound = due.Any(entry => entry.Item.ReminderSound);
        if (TodoReminderRules.ShouldAllowSound(
                wantsSound,
                fullScreenInFront,
                trueFullScreenInFront,
                quiet,
                notificationState))
        {
            _todoAlertTone ??= new FocusAlertTone();
            _todoAlertTone.Play();
        }

        ShowTodoReminderToast(merged);
    }

    private bool IsEntryStillLive(DueTodoReminder entry) =>
        _state.TodoWidgets.Contains(entry.Widget)
        && entry.Widget.Items.Contains(entry.Item)
        && TodoReminderRules.GetTargetTriggerTime(entry.Item) is { } live
        && live == entry.TriggerTime;

    private void ShowTodoReminderToast(IReadOnlyList<DueTodoReminder> batch)
    {
        var targetMonitor = ResolveReminderTargetMonitor(batch[0].Widget);
        _todoToastShownInput = ShellSurfaceNativeMethods.GetLastInputTick();
        if (_todoReminderToast is { } existing)
        {
            existing.ShowReminders(batch, _state.Style, targetMonitor);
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
                _activeToastTriggers.Clear();
            }
        };
        _todoReminderToast = toast;
        toast.ShowReminders(batch, _state.Style, targetMonitor);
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
        _activeToastTriggers.Remove(entry.Item.Id);
        _suppressedTodoTriggers.Remove(entry.Item.Id);

        // Acknowledge BEFORE completing so unchecking later does not re-fire this expired trigger.
        var changed = TodoReminderRules.Acknowledge(entry.Item, entry.TriggerTime);
        changed |= TodoService.SetCompleted(entry.Widget, entry.Item.Id, true);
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
            _activeToastTriggers.Remove(entry.Item.Id);
            _suppressedTodoTriggers.Remove(entry.Item.Id);
            if (TodoReminderRules.Snooze(entry.Item, now, expectedTrigger: entry.TriggerTime) is not null)
            {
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
        if (timedOut && ShellSurfaceNativeMethods.GetLastInputTick() is { } input
            && TodoReminderRules.WasUnattended(_todoToastShownInput, input))
        {
            // Nobody touched the computer while the toast was up: keep it for their return.
            _todoAwayInput = input;
            foreach (var entry in entries.Where(IsEntryStillLive))
            {
                _suppressedTodoTriggers[entry.Item.Id] = entry.TriggerTime;
            }
            SyncTodoReminderRuntime(evaluateNow: false);
            return;
        }
        var changed = false;
        foreach (var entry in entries)
        {
            _activeToastTriggers.Remove(entry.Item.Id);
            _suppressedTodoTriggers.Remove(entry.Item.Id);
            changed |= TodoReminderRules.Acknowledge(entry.Item, entry.TriggerTime);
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

    private void ReconcileActiveToast()
    {
        if (_todoReminderToast is not { } toast)
        {
            return;
        }
        var remaining = toast.Reminders.Where(IsEntryStillLive).ToList();
        if (remaining.Count == 0)
        {
            DismissTodoReminderToast(acknowledge: false, requeueAsSuppressed: false);
        }
        else if (remaining.Count != toast.Reminders.Count)
        {
            _activeToastTriggers.Clear();
            foreach (var entry in remaining)
            {
                _activeToastTriggers[entry.Item.Id] = entry.TriggerTime;
            }
            ShowTodoReminderToast(remaining);
        }
    }

    private void DismissTodoReminderToast(bool acknowledge, bool requeueAsSuppressed = false)
    {
        if (_todoReminderToast is not { } toast)
        {
            return;
        }
        var snapshot = toast.Reminders;
        _todoReminderToast = null;
        _activeToastTriggers.Clear();
        toast.DismissSilently();
        StopTodoChimeIfIdle();
        if (acknowledge && snapshot.Count > 0)
        {
            var changed = false;
            foreach (var entry in snapshot)
            {
                changed |= TodoReminderRules.Acknowledge(entry.Item, entry.TriggerTime);
                _suppressedTodoTriggers.Remove(entry.Item.Id);
            }
            if (changed)
            {
                ScheduleSave();
            }
        }
        else if (requeueAsSuppressed && snapshot.Count > 0)
        {
            foreach (var entry in snapshot)
            {
                if (IsEntryStillLive(entry))
                {
                    _suppressedTodoTriggers[entry.Item.Id] = entry.TriggerTime;
                }
            }
        }
    }

    private void StopTodoChimeIfIdle() => _todoAlertTone?.StopAndRelease();

    private void StopTodoReminderRuntime(bool disposing)
    {
        _todoReminderTimer?.Stop();
        DismissTodoReminderToast(acknowledge: false, requeueAsSuppressed: false);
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
            _todoAlertTone?.Dispose();
            _todoAlertTone = null;
            _activeToastTriggers.Clear();
            _suppressedTodoTriggers.Clear();
        }
    }
}
