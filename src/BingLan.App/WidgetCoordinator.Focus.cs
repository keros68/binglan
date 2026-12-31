using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Models;
using Microsoft.Win32;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private DispatcherTimer? _focusTimer;
    private FocusAlertTone? _focusAlertTone;
    private bool _focusSystemEventsHooked;
    private bool _focusAlertActive;
    private bool _focusStartPrompt;
    private DateTimeOffset _focusAlertStartedAt = DateTimeOffset.MinValue;
    private FocusWidgetWindow? _focusAlertLiftedWindow;
    private DateTimeOffset _focusAlertLiftUntil = DateTimeOffset.MinValue;
    // The control center's 免打扰 tile: holds back alert lifts and chimes for this session.
    private bool _alertsMuted;

    /// <summary>
    /// Creates, updates, or destroys the standalone primary focus card so disabling it leaves
    /// zero window, timer, XAML, or effect overhead.
    /// </summary>
    private void ApplyFocusAssistantCard()
    {
        var component = _state.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant);
        var window = _windows.OfType<FocusWidgetWindow>().FirstOrDefault(win => !IsSecondaryWindow(win));

        if (!component.IsVisible)
        {
            if (window is not null)
            {
                ReleaseFocusAlertLift(window);
                CaptureFocusWindow(window);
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
            SyncFocusRuntime(advanceClocks: false);
            return;
        }

        if (!CanPresentRootWidgets)
        {
            if (window is not null)
            {
                ReleaseFocusAlertLift(window);
                window.HideFromApp();
            }
            SyncFocusRuntime(advanceClocks: false);
            return;
        }

        if (window is null)
        {
            SanitizeRootPlacement(component.Placement);
            window = CreateFocusWidgetWindow();
        }
        window.ApplyComponent(component);
        window.ApplyPlacement(component.Placement, component.IsLocked);
        ShowRootWindow(window);
        SyncFocusRuntime(advanceClocks: true);
    }

    private FocusWidgetWindow CreateFocusWidgetWindow()
    {
        var window = new FocusWidgetWindow(_state.FocusAssistant, OnFocusStateMutated)
        {
            ShowInTaskbar = false
        };
        Wire(window);
        _windows.Add(window);
        return window;
    }

    private void WireFocusWindow(FocusWidgetWindow focusWindow)
    {
        focusWindow.FocusAlertAcknowledged += OnFocusAlertAcknowledged;
        focusWindow.FocusEditingChanged += () => SyncFocusRuntime(advanceClocks: false);
        focusWindow.FocusOcclusionChanged += occluded => OnFocusWindowOcclusionChanged(focusWindow, occluded);
        focusWindow.FocusVisibilityOrLifecycleChanged += () => OnFocusWindowLifecycleChanged(focusWindow);
    }

    // The reminder schedule keeps running while a focus card exists, even hidden (game mode,
    // full screen, tray): a reminder that comes due then is still fired and logged.
    private bool HasActiveFocusCard() =>
        _windows.OfType<FocusWidgetWindow>().Any(win => !win.IsClosingOrClosed);

    private bool HasVisibleFocusCard() =>
        _windows.OfType<FocusWidgetWindow>().Any(win => !win.IsClosingOrClosed && win.IsVisible);

    private void OnFocusWindowLifecycleChanged(FocusWidgetWindow window)
    {
        if (!window.IsVisible || window.IsClosingOrClosed)
        {
            ReleaseFocusAlertLift(window);
        }

        if (!HasActiveFocusCard())
        {
            StopFocusRuntime(disposing: false);
            return;
        }

        if (!HasVisibleFocusCard())
        {
            EndFocusAlert();
        }

        SyncFocusRuntime(advanceClocks: window.IsVisible && !window.IsClosingOrClosed);
    }

    private void OnFocusWindowOcclusionChanged(FocusWidgetWindow window, bool occluded)
    {
        if (occluded)
        {
            ReleaseFocusAlertLift(window);
        }
    }

    private void RefreshActivityClock()
    {
        if (_state.TopBar.IsEnabled && TopBarRules.EffectiveClockStyle(_state.TopBar) == TopBarClockStyle.Activity)
            _topBar.RefreshClock();
    }

    private void SyncFocusRuntime(bool advanceClocks)
    {
        RefreshActivityClock();
        if (_isExiting || _exitRequested || _sessionEndedHandled || !HasActiveFocusCard())
        {
            StopFocusRuntime(disposing: false);
            return;
        }

        EnsureFocusSystemEventsHooked();
        var now = DateTimeOffset.Now;
        if (advanceClocks && AdvanceFocusClocks(now))
        {
            ScheduleSave();
        }

        RenderAllFocusWindows(now);
        ScheduleFocusTimer(now);
    }

    private void EnsureFocusSystemEventsHooked()
    {
        if (_focusSystemEventsHooked)
        {
            return;
        }

        _focusSystemEventsHooked = true;
        SystemEvents.TimeChanged += OnFocusSystemTimeChanged;
        SystemEvents.PowerModeChanged += OnFocusPowerModeChanged;
    }

    private void OnFocusSystemTimeChanged(object? sender, EventArgs e) => DispatchFocusClockCatchUp();

    private void OnFocusPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            DispatchFocusClockCatchUp();
        }
    }

    private void DispatchFocusClockCatchUp()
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

        _ = dispatcher.BeginInvoke(DispatcherPriority.Background, () => SyncFocusRuntime(advanceClocks: true));
    }

    private void OnFocusTimerTick(object? sender, EventArgs e)
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled || !HasActiveFocusCard())
        {
            StopFocusRuntime(disposing: false);
            return;
        }

        if (!IsDisplaySuspended)
        {
            foreach (var window in _windows.OfType<FocusWidgetWindow>().ToArray())
            {
                if (!window.IsClosingOrClosed && window.IsVisible) window.CommitEditorsIfFocusLeft();
            }
        }

        var now = DateTimeOffset.Now;
        if (AdvanceFocusClocks(now))
        {
            ScheduleSave();
        }

        RenderAllFocusWindows(now);
        ScheduleFocusTimer(now);
    }

    private void ScheduleFocusTimer(DateTimeOffset now)
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled || !HasActiveFocusCard())
        {
            _focusTimer?.Stop();
            return;
        }

        var visible = !IsDisplaySuspended && HasVisibleFocusCard();
        var anyEditing = visible && _windows.OfType<FocusWidgetWindow>()
            .Any(win => !win.IsClosingOrClosed && win.IsVisible && win.IsInlineEditing);
        // An unacknowledged alert keeps its "时间到" text, but needs the 1 s tick only while
        // the card is still breathing.
        var nextInterval = FocusAssistantRules.ResolveTimerInterval(
            _state.FocusAssistant,
            now,
            _focusAlertActive && now - _focusAlertStartedAt < FocusAssistantRules.AlertBreathDuration,
            _focusAlertLiftedWindow is not null,
            anyEditing,
            visible);

        if (nextInterval is not { } interval)
        {
            _focusTimer?.Stop();
            return;
        }

        if (_focusTimer is null)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            _focusTimer = new DispatcherTimer(interval, DispatcherPriority.Background, OnFocusTimerTick, dispatcher);
        }
        else if (_focusTimer.Interval != interval)
        {
            _focusTimer.Interval = interval;
        }

        if (!_focusTimer.IsEnabled)
        {
            _focusTimer.Start();
        }
    }

    private bool AdvanceFocusClocks(DateTimeOffset now)
    {
        var focus = _state.FocusAssistant;
        var changed = FocusAssistantRules.EnsureDay(focus, now);
        changed |= FocusAssistantRules.EnsureSchedules(focus, now);

        var alerted = false;
        var startPrompt = false;

        if (focus.CountdownRunning && FocusAssistantRules.CountdownRemaining(focus, now) <= 0)
        {
            FocusAssistantRules.CompleteCountdown(focus, now);
            alerted = true;
        }

        if (focus.PhaseRunning && FocusAssistantRules.PhaseRemaining(focus, now) <= 0)
        {
            FocusAssistantRules.AdvancePhase(focus, now);
            alerted = true;
        }

        var cardVisible = HasVisibleFocusCard();
        foreach (var item in focus.Reminders)
        {
            startPrompt |= FocusAssistantRules.TakeStartPrompt(focus, item, now, cardVisible);
            var due = item.NextAt;
            if (!FocusAssistantRules.IsReminderDue(focus, item, now))
            {
                changed |= due != item.NextAt;
                continue;
            }
            FocusAssistantRules.FireReminder(focus, item, now);
            alerted = true;
        }

        if (alerted || startPrompt)
        {
            _focusStartPrompt = !alerted;
            StartFocusAlert(now);
            changed = true;
        }
        else if (_focusAlertLiftedWindow is not null && now >= _focusAlertLiftUntil)
        {
            ReleaseActiveFocusAlertLifts();
        }

        return changed;
    }

    private void StartFocusAlert(DateTimeOffset now)
    {
        // A hidden card has nothing to breathe or lift; the firing is already in the state.
        if (!HasVisibleFocusCard())
        {
            return;
        }

        _focusAlertActive = true;
        _focusAlertStartedAt = now;

        var wantsTopMost = !IsDisplaySuspended && _state.FocusAssistant.AlertTopMost;
        var wantsSound = _state.FocusAssistant.AlertSound;
        if (!wantsTopMost && !wantsSound)
        {
            return;
        }

        var quiet = IsGameModeActive || _alertsMuted;
        var fullScreenInFront = _fullScreenWatcher.IsFullScreenInFront;
        var trueFullScreenInFront = _fullScreenWatcher.IsTrueFullScreenInFront || IsTrueFullScreenInFront();
        var notificationState = UserNotificationStateInterop.Query();

        if (wantsTopMost)
        {
            TryLiftPrimaryOrOwningFocusWindow(now, fullScreenInFront, trueFullScreenInFront, notificationState, quiet);
        }

        if (wantsSound && FocusAssistantRules.ShouldAllowAlertSound(
                wantsSound,
                fullScreenInFront,
                trueFullScreenInFront,
                quiet,
                notificationState))
        {
            _focusAlertTone ??= new FocusAlertTone();
            _focusAlertTone.Play();
        }
    }

    private void TryLiftPrimaryOrOwningFocusWindow(
        DateTimeOffset now,
        bool fullScreenInFront,
        bool trueFullScreenInFront,
        UserNotificationState notificationState,
        bool quiet)
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            return;
        }

        // Lift at most one visible, non-occluded focus card (preferring the primary root card).
        var target = _windows.OfType<FocusWidgetWindow>()
            .Where(win => !win.IsClosingOrClosed && win.IsVisible && !win.IsOccludedByExpandedBox)
            .OrderBy(win => IsSecondaryWindow(win) ? 1 : 0)
            .FirstOrDefault();
        if (target is null)
        {
            return;
        }

        var allowed = FocusAssistantRules.ShouldAllowAlertTopMost(
            _state.FocusAssistant.AlertTopMost,
            target.IsVisible,
            fullScreenInFront,
            trueFullScreenInFront,
            quiet,
            notificationState);
        if (!allowed)
        {
            ReleaseActiveFocusAlertLifts();
            return;
        }

        if (_focusAlertLiftedWindow is not null && !ReferenceEquals(_focusAlertLiftedWindow, target))
        {
            ReleaseActiveFocusAlertLifts();
        }

        _focusAlertLiftedWindow = target;
        _focusAlertLiftUntil = now + FocusAssistantRules.AlertLiftDuration;
        target.RaiseAboveDesktop(DockNativeMethods.HwndTopmost, topmost: true);
    }

    private void OnFocusAlertAcknowledged()
    {
        if (!_focusAlertActive && _focusAlertLiftedWindow is null)
        {
            return;
        }

        _focusAlertActive = false;
        ReleaseActiveFocusAlertLifts();
        _focusAlertTone?.StopAndRelease();

        var now = DateTimeOffset.Now;
        RenderAllFocusWindows(now);
        ScheduleFocusTimer(now);
    }

    private void ReleaseFocusAlertLift(FocusWidgetWindow? specificWindow = null)
    {
        var lifted = _focusAlertLiftedWindow;
        if (lifted is null)
        {
            return;
        }
        if (specificWindow is not null && !ReferenceEquals(lifted, specificWindow))
        {
            return;
        }

        _focusAlertLiftedWindow = null;
        _focusAlertLiftUntil = DateTimeOffset.MinValue;

        if (lifted.IsClosingOrClosed)
        {
            return;
        }

        if (lifted.IsVisible && _desktopSurfaceWatcher.IsDesktopShown)
        {
            PlaceCardAboveShellDesktop(lifted);
            return;
        }

        // Explicitly clear WS_EX_TOPMOST even if the window is already hidden so it cannot stay
        // topmost on the next Show().
        var handle = lifted.WindowHandle;
        if (handle != 0 && NativeMethods.IsTopmostWindow(handle))
        {
            NativeMethods.SetWindowPos(
                handle,
                DockNativeMethods.HwndNoTopmost,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
        }
        lifted.ReturnBelowOrdinaryWindows();
    }

    /// <summary>
    /// Drops any active temporary alert elevation immediately when full-screen or game mode engages.
    /// </summary>
    private void ReleaseActiveFocusAlertLifts() => ReleaseFocusAlertLift(specificWindow: null);

    private void RenderAllFocusWindows(DateTimeOffset now)
    {
        // Keep due times and configured sounds independent of display refresh.
        if (IsDisplaySuspended) return;
        foreach (var window in _windows.OfType<FocusWidgetWindow>().ToArray())
        {
            if (window.IsClosingOrClosed)
            {
                continue;
            }
            window.RenderSharedState(_focusAlertActive, _focusAlertStartedAt, now, _focusStartPrompt);
        }
    }

    private void StopFocusRuntime(bool disposing)
    {
        if (_focusTimer is not null)
        {
            _focusTimer.Stop();
            if (disposing)
            {
                _focusTimer.Tick -= OnFocusTimerTick;
                _focusTimer = null;
            }
        }

        if (_focusSystemEventsHooked)
        {
            _focusSystemEventsHooked = false;
            SystemEvents.TimeChanged -= OnFocusSystemTimeChanged;
            SystemEvents.PowerModeChanged -= OnFocusPowerModeChanged;
        }

        if (disposing)
        {
            ReleaseActiveFocusAlertLifts();
            _focusAlertActive = false;
            _focusAlertTone?.Dispose();
            _focusAlertTone = null;
        }
        else
        {
            EndFocusAlert();
        }
    }

    /// <summary>Hiding the card ends its alert; showing it again later must not bring back a stale one.</summary>
    private void EndFocusAlert()
    {
        ReleaseActiveFocusAlertLifts();
        _focusAlertActive = false;
        _focusAlertTone?.StopAndRelease();
    }

    private void CaptureFocusWindow(FocusWidgetWindow window)
    {
        var component = _state.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant);
        window.CopyPlacementTo(component.Placement);
        component.IsLocked = window.IsWidgetLocked;
    }

    private void SaveFocusAssistantFromSettings()
    {
        CaptureAll();
        if (!_state.FocusAssistant.AlertTopMost)
        {
            ReleaseActiveFocusAlertLifts();
        }
        if (!_state.FocusAssistant.AlertSound)
        {
            _focusAlertTone?.StopAndRelease();
        }
        SyncFocusRuntime(advanceClocks: true);
        ScheduleSave();
    }

    private void SetAlertsMuted(bool muted)
    {
        _alertsMuted = muted;
        RefreshActivityClock();
        if (muted)
        {
            ReleaseActiveFocusAlertLifts();
            DismissTodoReminderToast(acknowledge: false, requeueAsSuppressed: true);
            _focusAlertTone?.StopAndRelease();
        }
        else
        {
            ReleaseSuppressedTodoReminders();
        }
    }

    private void OnFocusStateMutated(FocusWidgetWindow source)
    {
        RefreshActivityClock();
        // The card's menu can turn the alert switches off while an alert is still showing.
        if (!_state.FocusAssistant.AlertTopMost)
        {
            ReleaseActiveFocusAlertLifts();
        }
        if (!_state.FocusAssistant.AlertSound)
        {
            _focusAlertTone?.StopAndRelease();
        }
        ScheduleSave();
        var now = DateTimeOffset.Now;
        RenderAllFocusWindows(now);
        ScheduleFocusTimer(now);
    }
}
