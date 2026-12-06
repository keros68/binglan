using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Microsoft.Win32;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Grid = System.Windows.Controls.Grid;

namespace BingLan.App.Windows;

public partial class InformationWidgetWindow : WidgetWindowBase
{
    // The status glyph font Windows itself uses for battery/peripheral icons.
    private static readonly FontFamily StatusGlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    /// <summary>One battery ring plus its 3 DIP side gaps, margins included.</summary>
    private const double PeripheralBatteryItemWidth = 50d;

    /// <summary>Width the page arrows take on each side while the devices need pages.</summary>
    private const double PeripheralBatteryArrowWidth = 16d;

    /// <summary>WM_DEVICECHANGE, broadcast to top-level windows when the device tree changes.</summary>
    private const int PeripheralDeviceChangeMessage = 0x0219;

    /// <summary>DBT_DEVNODES_CHANGED: a device node arrived or left.</summary>
    private const long PeripheralDeviceNodesChanged = 0x0007;

    private static readonly TimeSpan PeripheralDeviceRefreshDelay = TimeSpan.FromMilliseconds(800);

    private readonly IPerformanceSamplingService _sampler;
    private readonly WeatherService _weather;
    private readonly bool _usesLegacyAppearance;
    private readonly DesktopComponentKind? _componentKind;
    private readonly bool _subscribesSampler;
    private readonly Func<PeripheralBatterySnapshot>? _peripheralBattery;
    private readonly Action? _requestPeripheralBatteryRefresh;
    private readonly Func<bool>? _forcePeripheralBatteryRefresh;
    private readonly DispatcherTimer _peripheralDeviceTimer;
    private readonly FocusAssistantState? _focus;
    private readonly Action? _requestSave;
    private readonly DispatcherTimer _focusTimer;
    /// <summary>
    /// Set when a timer reaches zero and cleared when the user acknowledges it, so the card keeps
    /// pulsing while nobody is looking instead of shouting for eight seconds and giving up.
    /// </summary>
    private bool _focusAlert;

    /// <summary>When the current alert started; the pulsing stops after a few minutes, the text stays.</summary>
    private DateTimeOffset _focusAlertStartedAt = DateTimeOffset.MinValue;

    /// <summary>Whether the pulse animations are currently running, so they start and stop once.</summary>
    private bool _focusBreathing;

    /// <summary>True while this window was lifted above every other window by the alert.</summary>
    private bool _focusAlertLifted;

    /// <summary>When the alert's lift expires on its own, in case nobody touches the card.</summary>
    private DateTimeOffset _focusAlertLiftUntil = DateTimeOffset.MinValue;

    /// <summary>
    /// Asks the host to raise this card above all ordinary windows (true) or put it back into the
    /// desktop band (false). The alert needs it because a maximized window would otherwise hide the
    /// card, which makes any in-card reminder pointless.
    /// </summary>
    internal event Action<bool>? FocusAlertLiftRequested;

    /// <summary>Colour the alert glow was last painted with, so it is rebuilt only on a look change.</summary>
    private Color? _focusGlowColor;
    private HwndSource? _peripheralDeviceSource;
    private DesktopExperienceState _experience;
    private readonly DispatcherTimer _ambientTimer;
    private DateTimeOffset? _lastWeatherSuccess;
    private long _lastClockMinuteKey = long.MinValue;
    private bool _weatherInFlight;
    private bool _systemEventsHooked;
    private AudioSpectrumView? _spectrumView;
    private HwndSource? _spectrumWheelSource;
    private PeripheralBatterySnapshot? _peripheralBatterySnapshot;
    private double _peripheralBatteryRowFontSize = 13d;
    private readonly List<FrameworkElement> _peripheralBatteryItems = [];
    private double _peripheralBatteryItemExtent = PeripheralBatteryItemWidth;
    private int _peripheralBatteryPage;
    private DesktopInformationDensity _peripheralBatteryDensity = DesktopInformationDensity.Standard;
    private double _peripheralBatteryFitScale = 1d;
    private bool _applyingPeripheralFit;

    public InformationWidgetWindow(
        InformationWidgetState state,
        IPerformanceSamplingService sampler,
        WeatherService weather,
        DesktopExperienceState? experience = null,
        DesktopComponentKind? componentKind = null,
        Func<PeripheralBatterySnapshot>? peripheralBattery = null,
        Action? requestPeripheralBatteryRefresh = null,
        Func<bool>? forcePeripheralBatteryRefresh = null,
        FocusAssistantState? focusAssistant = null,
        Action? requestSave = null)
    {
        State = state;
        _sampler = sampler;
        _weather = weather;
        _usesLegacyAppearance = experience is null;
        _componentKind = componentKind;
        _peripheralBattery = peripheralBattery;
        _requestPeripheralBatteryRefresh = requestPeripheralBatteryRefresh;
        _forcePeripheralBatteryRefresh = forcePeripheralBatteryRefresh;
        _focus = focusAssistant;
        _requestSave = requestSave;
        _peripheralDeviceTimer = new DispatcherTimer(
            PeripheralDeviceRefreshDelay, DispatcherPriority.Background, OnPeripheralDeviceSettled, Dispatcher)
        {
            IsEnabled = false
        };
        // One tick a second, and only while this window actually shows the focus card.
        _focusTimer = new DispatcherTimer(
            TimeSpan.FromSeconds(1d), DispatcherPriority.Background, OnFocusTick, Dispatcher)
        {
            IsEnabled = false
        };
        _subscribesSampler = componentKind is null or DesktopComponentKind.Performance;
        _experience = experience ?? CreateExperienceFromLegacyAppearance(state);
        InitializeComponent();
        DataContext = state;
        ApplyAppearance(state.Appearance);
        ApplyPlacement(state.Placement, state.IsLocked);
        WidgetCornerRadius = state.CornerRadius;
        ApplyDesktopExperience(_experience);

        // The card's inline editors commit as soon as the pointer lands anywhere else, so users
        // never have to press Enter: a click on the card background, on another app or on the
        // desktop all count as "done typing".
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler(OnCardPointerDown), true);
        Deactivated += OnCardDeactivated;

        // Dragging the card bigger re-measures the ring and the type, and redraws the arc at the
        // new radius so the ring does not keep its old geometry.
        FocusAssistantCard.SizeChanged += (_, _) =>
        {
            ApplyFocusLayout();
            UpdateFocusView();
        };

        if (_subscribesSampler)
        {
            _sampler.Sampled += OnSampled;
        }
        _ambientTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _ambientTimer.Tick += OnAmbientTick;
        Closed += (_, _) =>
        {
            if (_subscribesSampler)
            {
                _sampler.Sampled -= OnSampled;
            }
            _ambientTimer.Stop();
            _focusTimer.Stop();
            _peripheralDeviceTimer.Stop();
            if (_peripheralDeviceSource is not null)
            {
                _peripheralDeviceSource.RemoveHook(PeripheralDeviceChangeHook);
                _peripheralDeviceSource = null;
            }
            if (_systemEventsHooked)
            {
                _systemEventsHooked = false;
                SystemEvents.TimeChanged -= OnSystemTimeChanged;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            }
            if (_spectrumWheelSource is not null)
            {
                _spectrumWheelSource.RemoveHook(SpectrumWheelForwardHook);
                _spectrumWheelSource = null;
            }
        };

        if (_componentKind == DesktopComponentKind.AudioVisualizer)
        {
            return;
        }

        UpdateClock(force: true);
        UpdatePerformance(new PerformanceSnapshot(0d, 0d, 0d, 0d, DateTimeOffset.Now));
        UpdatePeripheralBatteryView(ReadPeripheralBatterySnapshot());
        var cachedWeather = State.HasWeatherLocation
            ? _weather.GetLastSnapshot(
                State.WeatherCity,
                State.WeatherLatitude!.Value,
                State.WeatherLongitude!.Value)
            : null;
        if (cachedWeather is not null)
        {
            UpdateWeatherView(cachedWeather);
        }
        else
        {
            UpdateWeatherView(new WeatherSnapshot(
                State.HasWeatherLocation ? WeatherStatus.Failed : WeatherStatus.NoCity,
                State.WeatherCity.Trim(), null, null, null, null, "", false, null,
                State.HasWeatherLocation ? "等待首次更新" : null));
        }

        Loaded += (_, _) =>
        {
            // 采样服务由宿主共享拥有；需要性能数据的卡片在尚未启动时启动，纯时间/问候/天气卡片使用分钟对齐低频刷新。
            if (_componentKind is null or DesktopComponentKind.Performance && !_sampler.IsRunning)
            {
                _sampler.Start();
            }
            if (!_systemEventsHooked)
            {
                _systemEventsHooked = true;
                SystemEvents.TimeChanged += OnSystemTimeChanged;
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
            }
            if (_componentKind == DesktopComponentKind.Weather
                || (_componentKind is null && !_sampler.IsRunning))
            {
                MaybeRefreshWeather(false);
            }
            if (ShowsPeripheralBattery)
            {
                _requestPeripheralBatteryRefresh?.Invoke();
                UpdatePeripheralBatteryView(ReadPeripheralBatterySnapshot());
                StartPeripheralWatching();
            }
            if (ShowsFocusAssistantCard)
            {
                StartFocusClock();
            }
            ArmAmbientTimer();
        };
    }

    /// <summary>Starts the device-node watcher that jumps the minute cadence on a real change.</summary>
    private void StartPeripheralWatching()
    {
        _peripheralDeviceSource ??= HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _peripheralDeviceSource?.AddHook(PeripheralDeviceChangeHook);
    }

    /// <summary>
    /// WM_DEVICECHANGE / DBT_DEVNODES_CHANGED is broadcast to every top-level window, so a device
    /// arriving or leaving wakes this card without any polling of its own. The node burst that
    /// follows a Bluetooth connect is several messages long, so settle before reading.
    /// </summary>
    private IntPtr PeripheralDeviceChangeHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == PeripheralDeviceChangeMessage && wParam.ToInt64() == PeripheralDeviceNodesChanged)
        {
            _peripheralDeviceTimer.Stop();
            _peripheralDeviceTimer.Start();
        }
        return IntPtr.Zero;
    }

    // ---- 专注计时卡片 ----

    /// <summary>Whether this window paints the focus card, mirroring <see cref="ShowsPeripheralBatteryCard"/>.</summary>
    internal bool ShowsFocusAssistantCard => FocusAssistantCard?.Visibility == Visibility.Visible;

    private void OnFocusTick(object? sender, EventArgs e)
    {
        if (!IsLoaded || !ShowsFocusAssistantCard)
        {
            _focusTimer.Stop();
            return;
        }
        if (AdvanceFocusClocks(DateTimeOffset.Now))
        {
            _requestSave?.Invoke();
        }
        CommitFocusEditorsIfFocusLeft();
        UpdateFocusView();
    }

    /// <summary>
    /// Moves any finished timer on and reports whether a reminder fired. Called once a second and
    /// again whenever the card is shown, so a countdown that elapsed while the card was hidden
    /// still lands in the right state the moment it comes back.
    /// </summary>
    private bool AdvanceFocusClocks(DateTimeOffset now)
    {
        if (_focus is not { } focus) return false;
        FocusAssistantRules.Normalize(focus);
        FocusAssistantRules.EnsureDay(focus, now);

        var changed = false;
        var reminder = false;

        // A fresh day (or a freshly added reminder) has no schedule yet; lay the next due
        // instant down so the dial has something to count to.
        FocusAssistantRules.EnsureSchedules(focus, now);

        if (focus.CountdownRunning && FocusAssistantRules.CountdownRemaining(focus, now) <= 0)
        {
            FocusAssistantRules.CompleteCountdown(focus, now);
            reminder = true;
        }

        if (focus.PhaseRunning && FocusAssistantRules.PhaseRemaining(focus, now) <= 0)
        {
            FocusAssistantRules.AdvancePhase(focus, now);
            reminder = true;
        }

        foreach (var item in focus.Reminders)
        {
            if (!FocusAssistantRules.IsReminderDue(focus, item, now)) continue;
            // Counts the firing against the day's loop; once the count is used up the reminder
            // stays quiet until midnight instead of rescheduling itself.
            FocusAssistantRules.FireReminder(focus, item, now);
            reminder = true;
        }

        if (reminder)
        {
            StartFocusAlert(focus, now);
            changed = true;
        }
        else if (_focusAlertLifted && now >= _focusAlertLiftUntil)
        {
            ReleaseFocusAlertLift();
        }
        return changed;
    }

    /// <summary>
    /// Turns the card's "time is up" state on: an endless breath until the user acknowledges it, a
    /// short chime when the setting is on. Never a system toast and never a focus steal.
    /// </summary>
    private void StartFocusAlert(FocusAssistantState focus, DateTimeOffset now)
    {
        _focusAlert = true;
        _focusAlertStartedAt = now;
        if (focus.AlertTopMost)
        {
            // Eight seconds is long enough to notice and short enough not to sit on top of
            // whatever the user is doing; the first touch of the card ends it early.
            _focusAlertLifted = true;
            _focusAlertLiftUntil = now + TimeSpan.FromSeconds(8d);
            FocusAlertLiftRequested?.Invoke(true);
        }
        if (focus.AlertSound)
        {
            // Five beeps at full scale, so the alert is audible over a game or a fan.
            FocusAlertTone.Play();
        }
    }

    /// <summary>Drops the alert's temporary z-order lift, if it is still up.</summary>
    private void ReleaseFocusAlertLift()
    {
        if (!_focusAlertLifted) return;
        _focusAlertLifted = false;
        _focusAlertLiftUntil = DateTimeOffset.MinValue;
        FocusAlertLiftRequested?.Invoke(false);
    }

    /// <summary>Called from any card action: the user has seen it, stop breathing.</summary>
    private void AcknowledgeFocusAlert()
    {
        if (!_focusAlert) return;
        _focusAlert = false;
        ReleaseFocusAlertLift();
        UpdateFocusAlert(DateTimeOffset.Now);
    }

    /// <summary>
    /// One render pass for the card: heading, tabs, ring, buttons and the mode-specific block.
    /// The once-a-second tick, a click and a resize all end up here, so there is exactly one place
    /// that decides what the card looks like.
    /// </summary>
    private void UpdateFocusView()
    {
        if (_focus is not { } focus) return;
        var now = DateTimeOffset.Now;

        UpdateFocusAlert(now);

        var mode = focus.Mode;
        // The heading names the card itself; which timer is showing is the tabs' job.
        FocusAssistantTitleText.Text = "计时";
        FocusCountdownTab.Opacity = mode == FocusCardMode.Countdown ? 1d : 0.55d;
        FocusPomodoroTab.Opacity = mode == FocusCardMode.Pomodoro ? 1d : 0.55d;
        FocusReminderTab.Opacity = mode == FocusCardMode.Reminder ? 1d : 0.55d;
        // Only the reminder tab pages through entries; every other mode must clear it, or the
        // arrows keep stealing room from the task line.
        FocusReminderPager.Visibility = Visibility.Collapsed;

        // "再次" only makes sense once there is something to run again. Decided before the layout
        // pass so the ring already knows a second button row may be needed.
        FocusRepeatButton.Visibility = CanRepeat(focus, now) ? Visibility.Visible : Visibility.Collapsed;

        // Everything inside the card is measured from its own box, so dragging the card bigger
        // grows the ring, the type and the buttons with it instead of leaving a hole.
        ApplyFocusLayout();
        // Placement runs after the layout: it reuses the gap that pass just computed.
        ApplyFocusButtonPlacement();

        UpdateFocusEditableAffordances(mode);

        switch (mode)
        {
            case FocusCardMode.Countdown:
                UpdateCountdownView(focus, now);
                break;
            case FocusCardMode.Pomodoro:
                UpdatePomodoroView(focus, now);
                break;
            default:
                UpdateReminderView(focus, now);
                break;
        }

        ApplyFocusButtonLook();
    }

    /// <summary>
    /// The "时间到" state: accent hint line, a thicker ring, and — for the first few minutes — a
    /// slow breath on the card's glow, the ring and the digits. The breath stops before it becomes
    /// wallpaper; the hint line stays until the user touches the card.
    /// </summary>
    private void UpdateFocusAlert(DateTimeOffset now)
    {
        var alerting = _focusAlert;
        var breathing = alerting
            && (_focus?.AlertGlow ?? true)
            && now - _focusAlertStartedAt < TimeSpan.FromMinutes(5d);

        SetText(FocusHintText, alerting ? "时间到" : string.Empty);
        if (_focusHintAlerting != alerting)
        {
            _focusHintAlerting = alerting;
            FocusHintText.FontWeight = alerting ? FontWeights.SemiBold : FontWeights.Normal;
            FocusHintText.Foreground = alerting
                ? GetComponentTextBrush(_experience.GetComponent(DesktopComponentKind.FocusAssistant))
                : WidgetSecondaryTextBrush;
            // The ring thickens while a timer is live; it is the card's only "shout". The arc's
            // radius is measured from the stroke, so the geometry has to be rebuilt once.
            FocusDialArc.StrokeThickness = _focusRingStroke + (alerting ? 2d : 0d);
            _focusRingPercent = double.NaN;
        }

        SetFocusBreathing(breathing);
    }

    /// <summary>
    /// One shared pulse for the three things that should read as a single heartbeat: the card's
    /// inner glow, the ring and the dial digits. Starting the same storyboard again is a no-op.
    /// </summary>
    private void SetFocusBreathing(bool breathing)
    {
        if (_focusBreathing == breathing) return;
        _focusBreathing = breathing;

        if (breathing)
        {
            var easing = new SineEase { EasingMode = EasingMode.EaseInOut };
            // The rim does the shouting: fully off to fully on.
            var rim = new DoubleAnimation(0d, 1d, TimeSpan.FromMilliseconds(1100d))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = easing
            };
            FocusAlertGlow.BeginAnimation(OpacityProperty, rim);

            // Text only dips; it stays readable, because the user still reads the time when they
            // come back to the card.
            var fade = new DoubleAnimation(0.62d, 1d, TimeSpan.FromMilliseconds(1100d))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            FocusDialArc.BeginAnimation(OpacityProperty, fade);
            FocusDialTime.BeginAnimation(OpacityProperty, fade);
            FocusHintText.BeginAnimation(OpacityProperty, fade);

            var grow = new DoubleAnimation(1d, 1.05d, TimeSpan.FromMilliseconds(1100d))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            FocusDialScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            FocusDialScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            return;
        }

        foreach (var element in new FrameworkElement[] { FocusAlertGlow, FocusDialArc, FocusDialTime, FocusHintText })
        {
            element.BeginAnimation(OpacityProperty, null);
        }
        FocusDialScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        FocusDialScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        FocusDialScale.ScaleX = 1d;
        FocusDialScale.ScaleY = 1d;
        // Glow returns to invisible, the rest to fully painted.
        FocusAlertGlow.Opacity = 0d;
        FocusDialArc.Opacity = 1d;
        FocusDialTime.Opacity = 1d;
        FocusHintText.Opacity = 1d;
    }

    /// <summary>True when the current mode has something to start over from zero.</summary>
    private static bool CanRepeat(FocusAssistantState focus, DateTimeOffset now) => focus.Mode switch
    {
        FocusCardMode.Countdown => !focus.CountdownRunning
            && FocusAssistantRules.CountdownRemaining(focus, now) <= 0,
        FocusCardMode.Pomodoro => focus.Phase != PomodoroPhase.Focus
            || (!focus.PhaseRunning
                && FocusAssistantRules.PhaseRemaining(focus, now)
                < FocusAssistantRules.PhaseSeconds(focus, PomodoroPhase.Focus)),
        // A reminder whose day's loop ran out can be started over, like a finished timer.
        FocusCardMode.Reminder => FocusAssistantRules.ActiveReminder(focus) is { } reminder
            && !reminder.Paused
            && FocusAssistantRules.IsReminderExhausted(reminder),
        _ => false
    };

    /// <summary>
    /// Only the countdown can be re-timed from the ring, and only the two timers carry a task name
    /// the user can click; the reminder tab leaves both as plain read-only text.
    /// </summary>
    private void UpdateFocusEditableAffordances(FocusCardMode mode)
    {
        var lengthEditable = mode == FocusCardMode.Countdown;
        FocusDialTime.Cursor = lengthEditable ? Cursors.Hand : Cursors.Arrow;
        FocusDialTime.ToolTip = lengthEditable ? "点击修改倒计时时长" : null;
        FocusDialTime.Focusable = lengthEditable;
        FocusDialTime.IsHitTestVisible = lengthEditable;
        AutomationProperties.SetName(FocusDialTime, lengthEditable ? "倒计时时间，点击修改时长" : "剩余时间");

        var taskEditable = mode != FocusCardMode.Reminder;
        FocusPrimaryText.Cursor = taskEditable ? Cursors.Hand : Cursors.Arrow;
        FocusPrimaryText.ToolTip = taskEditable
            ? (mode == FocusCardMode.Countdown ? "点击给这次倒计时起个名字" : "点击修改任务名")
            : null;
        FocusPrimaryText.Focusable = taskEditable;
        FocusPrimaryText.IsHitTestVisible = taskEditable;
        AutomationProperties.SetName(FocusPrimaryText, taskEditable
            ? (mode == FocusCardMode.Countdown ? "本次倒计时名称，点击修改" : "本次专注任务，点击修改")
            : "当前状态");
    }

    /// <summary>
    /// Draws the ring. Geometry is only rebuilt when the ring actually moved by a visible amount:
    /// a countdown advances ~0.07% a second, and a fresh PathGeometry every tick for a sub-pixel
    /// change is pure allocation.
    /// </summary>
    private void SetFocusRing(double percent)
    {
        var rounded = Math.Round(percent * 2d) / 2d;
        if (rounded == _focusRingPercent) return;
        _focusRingPercent = rounded;
        FocusDialArc.Data = rounded > 0.2d
            ? RingArcGeometry(FocusDial.Width, _focusRingStroke, rounded)
            : null;
    }

    /// <summary>The big time inside the ring; kept here so the font can follow its length.</summary>
    private void SetDialText(string text)
    {
        var value = text ?? string.Empty;
        if (!string.Equals(_dialText, value, StringComparison.Ordinal))
        {
            _dialText = value;
            FocusDialTime.Content = value;
            ApplyDialFont(FocusDial.Width);
        }
    }

    /// <summary>Assigns only when different, so the once-a-second pass does not invalidate layout.</summary>
    private static void SetText(TextBlock block, string value)
    {
        if (!string.Equals(block.Text, value, StringComparison.Ordinal)) block.Text = value;
    }

    private static void SetContent(ContentControl control, string value)
    {
        if (control.Content is not string current || !string.Equals(current, value, StringComparison.Ordinal))
        {
            control.Content = value;
        }
    }

    /// <summary>
    /// A long clock ("10:00:00", eight characters) would otherwise spill over the ring: shrink the
    /// type once the text needs more room than five monospaced characters take.
    /// </summary>
    private void ApplyDialFont(double ring)
    {
        var width = ring > 0 ? ring : 96d;
        var dialFont = Math.Clamp(width * 0.26d, 14d, 52d);
        var length = Math.Max(1, _dialText.Length);
        if (length > 5)
        {
            dialFont = Math.Max(12d, dialFont * 5d / length);
        }
        FocusDialTime.FontSize = dialFont;
        FocusDialTimeEditor.FontSize = dialFont;
    }

    private void UpdateCountdownView(FocusAssistantState focus, DateTimeOffset now)
    {
        var remaining = FocusAssistantRules.CountdownRemaining(focus, now);
        var total = Math.Max(1, focus.CountdownSeconds);
        SetDialText(FocusAssistantRules.FormatClock(remaining));
        SetFocusRing(100d * FocusAssistantRules.Progress(remaining, total));

        SetContent(FocusPrimaryText, string.IsNullOrWhiteSpace(focus.CountdownTaskName)
            ? "未命名倒计时"
            : focus.CountdownTaskName.Trim());
        SetText(FocusSecondaryText, focus.CountdownRunning
            ? "进行中 · 点击暂停"
            : remaining <= 0
                ? "已结束"
                : remaining >= focus.CountdownSeconds ? "未开始" : "已暂停");
        SetContent(FocusPrimaryButton, focus.CountdownRunning ? "暂停" : "开始");
        SetContent(FocusSecondaryButton, "重置");
        SetContent(FocusTertiaryButton, focus.CountdownLoop ? "循环开" : "循环关");
    }

    private void UpdatePomodoroView(FocusAssistantState focus, DateTimeOffset now)
    {
        var remaining = FocusAssistantRules.PhaseRemaining(focus, now);
        var total = Math.Max(1, FocusAssistantRules.PhaseSeconds(focus, focus.Phase));
        SetDialText(FocusAssistantRules.FormatClock(remaining));
        SetFocusRing(100d * FocusAssistantRules.Progress(remaining, total));

        var name = string.IsNullOrWhiteSpace(focus.TaskName) ? "未命名专注" : focus.TaskName.Trim();
        SetContent(FocusPrimaryText, $"{FocusAssistantRules.PhaseName(focus.Phase)} · {name}");
        var round = Math.Min(focus.CompletedInCycle + 1, focus.LongBreakEvery);
        var rounds = $"第 {round}/{focus.LongBreakEvery} 轮";
        // A narrow card keeps only the round; the daily tally needs the full width.
        SetText(FocusSecondaryText, _focusCompact
            ? rounds
            : rounds + $" · 今日 {focus.TodayPomodoros} 个 · {focus.TodayFocusMinutes} 分钟");
        SetContent(FocusPrimaryButton, focus.PhaseRunning ? "暂停" : "开始");
        SetContent(FocusSecondaryButton, "重置本轮");
        SetContent(FocusTertiaryButton, "跳过");
    }

    private void UpdateReminderView(FocusAssistantState focus, DateTimeOffset now)
    {
        var item = FocusAssistantRules.ActiveReminder(focus);
        var intervalSeconds = Math.Max(1, (item?.IntervalMinutes ?? 45) * 60);
        var exhausted = item is not null && FocusAssistantRules.IsReminderExhausted(item);
        var remaining = item?.NextAt is { } due && !item.Paused
            ? Math.Max(0, (int)Math.Ceiling((due - now).TotalSeconds))
            : 0;
        SetDialText(item is null || item.Paused
            ? "暂停"
            : exhausted
                ? "完成"
                : item.NextAt is null
                    ? "--:--"
                    : FocusAssistantRules.FormatClock(remaining));
        SetFocusRing(item is null || item.Paused || item.NextAt is null
            ? 0d
            : 100d * FocusAssistantRules.Progress(remaining, intervalSeconds));

        SetContent(FocusPrimaryText, item?.Name ?? "提醒");
        var many = focus.Reminders.Count > 1;
        FocusReminderPager.Visibility = many ? Visibility.Visible : Visibility.Collapsed;
        SetText(FocusReminderIndexText, many
            ? $"{Math.Clamp(focus.ActiveReminderIndex, 0, focus.Reminders.Count - 1) + 1}/{focus.Reminders.Count}"
            : string.Empty);
        SetText(FocusSecondaryText, item is null
            ? "在设置里添加提醒"
            : item.Paused
                ? $"已暂停 · 每 {item.IntervalMinutes} 分钟"
                : exhausted
                    ? $"今日已提醒 {item.RepeatTimes} 次 · 明天继续"
                    : item.NextAt is { } nextAt
                        ? item.RepeatTimes > 0
                            ? $"下次 {nextAt:HH:mm} · 今日 {item.FiredToday}/{item.RepeatTimes} 次"
                            : $"下次 {nextAt:HH:mm} · 今日 {item.TodayCount} 次"
                        : $"每 {item.IntervalMinutes} 分钟");
        SetContent(FocusPrimaryButton, "打卡");
        SetContent(FocusSecondaryButton, "撤销");
        SetContent(FocusTertiaryButton, item?.Paused == true ? "恢复" : "暂停");
    }

    private void FocusRepeat_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus) return;
        AcknowledgeFocusAlert();
        var now = DateTimeOffset.Now;
        if (focus.Mode == FocusCardMode.Countdown)
        {
            FocusAssistantRules.RepeatCountdown(focus, now);
        }
        else if (focus.Mode == FocusCardMode.Pomodoro)
        {
            FocusAssistantRules.StartFreshFocus(focus, now);
        }
        else if (FocusAssistantRules.ActiveReminder(focus) is { } reminder)
        {
            FocusAssistantRules.RestartReminder(focus, reminder, now);
        }
        else
        {
            return;
        }
        CommitFocusChange();
    }

    private void CommitFocusChange()
    {
        UpdateFocusView();
        _requestSave?.Invoke();
    }

    /// <summary>
    /// Gives the action buttons a lit-from-above glass body instead of a flat outline: a faint
    /// vertical gradient drawn from the card's own text colour (so it works on light and dark
    /// glass), a slightly stronger top edge and a soft shadow underneath.
    /// </summary>
    private void ApplyFocusButtonLook()
    {
        if (_focus is null) return;
        if (GetComponentTextBrush(_experience.GetComponent(DesktopComponentKind.FocusAssistant)) is not SolidColorBrush ink
            || ink.Color.A == 0)
        {
            return;
        }

        var color = ink.Color;
        // The alert glow has a colour of its own so that "finished" never looks like any other
        // state on the card; the user picks which one in settings.
        ApplyFocusAlertGlow(FocusAlertPalette.Resolve(_focus.AlertGlowColor));

        // Same tab, same ink: the brushes on the card are already right.
        var look = (_focus.Mode, color);
        if (_focusLook == look) return;
        _focusLook = look;

        // The current tab reads as a small inset chip, the other two stay flat text.
        void StyleTab(Button tab, bool active, Thickness margin)
        {
            tab.Background = active ? FocusButtonGradient(color, 0.18d) : Brushes.Transparent;
            tab.BorderBrush = active ? AlphaBrush(color, 0.28d) : Brushes.Transparent;
            tab.BorderThickness = active ? new Thickness(1) : new Thickness(0);
            tab.Padding = active ? new Thickness(8, 0, 8, 0) : new Thickness(5, 0, 5, 0);
            tab.Margin = margin;
        }

        StyleTab(FocusCountdownTab, _focus.Mode == FocusCardMode.Countdown, new Thickness(0));
        StyleTab(FocusPomodoroTab, _focus.Mode == FocusCardMode.Pomodoro, new Thickness(2, 0, 0, 0));
        StyleTab(FocusReminderTab, _focus.Mode == FocusCardMode.Reminder, new Thickness(2, 0, 0, 0));

        FocusPrimaryButton.Background = FocusButtonGradient(color, 0.26d);
        FocusPrimaryButton.BorderBrush = AlphaBrush(color, 0.42d);
        FocusPrimaryButton.BorderThickness = new Thickness(1);
        FocusPrimaryButton.Effect = FocusPrimaryShadow;
        FocusPrimaryButton.FontWeight = FontWeights.SemiBold;

        foreach (var button in new[] { FocusSecondaryButton, FocusTertiaryButton, FocusRepeatButton })
        {
            button.Background = FocusButtonGradient(color, 0.14d);
            button.BorderBrush = AlphaBrush(color, 0.24d);
            button.BorderThickness = new Thickness(1);
            button.Effect = FocusSecondaryShadow;
        }
    }

    /// <summary>
    /// Paints the inner glow: a warm orange rim that belongs to no other state on the card, so the
    /// alert is unmistakable without a colour the glass cannot carry. Rebuilt only on change.
    /// </summary>
    private void ApplyFocusAlertGlow(Color color)
    {
        if (_focusGlowColor == color) return;
        _focusGlowColor = color;

        // Brightest at the very edge and fading toward the middle: a rim of light, not a wash.
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5d, 0.5d),
            Center = new Point(0.5d, 0.5d),
            RadiusX = 0.78d,
            RadiusY = 0.78d
        };
        brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0d), 0d));
        brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0.12d), 0.6d));
        brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0.5d), 1d));
        brush.Freeze();
        FocusAlertGlow.Background = brush;
        // A crisp rim beside the soft wash: the line is what reads from across the room.
        FocusAlertGlow.BorderBrush = AlphaBrush(color, 0.55d);
    }

    private static Brush FocusButtonGradient(Color color, double topAlpha)    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5d, 0d),
            EndPoint = new Point(0.5d, 1d)
        };
        brush.GradientStops.Add(new GradientStop(WithAlpha(color, topAlpha), 0d));
        brush.GradientStops.Add(new GradientStop(WithAlpha(color, topAlpha * 0.35d), 0.55d));
        brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0.02d), 1d));
        brush.Freeze();
        return brush;
    }

    private static Brush AlphaBrush(Color color, double alpha) => new SolidColorBrush(WithAlpha(color, alpha));

    private static Color WithAlpha(Color color, double alpha) =>
        Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0d, 1d) * 255d), color.R, color.G, color.B);

    private void FocusMode_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus) return;
        AcknowledgeFocusAlert();
        // Any half-typed text belongs to the tab being left, so settle it first.
        EndTaskEdit(commit: true);
        EndLengthEdit(commit: false);
        focus.Mode = ReferenceEquals(sender, FocusPomodoroTab)
            ? FocusCardMode.Pomodoro
            : ReferenceEquals(sender, FocusReminderTab)
                ? FocusCardMode.Reminder
                : FocusCardMode.Countdown;
        CommitFocusChange();
    }

    private void FocusPrimary_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus) return;
        AcknowledgeFocusAlert();
        var now = DateTimeOffset.Now;
        switch (focus.Mode)
        {
            case FocusCardMode.Countdown:
                if (focus.CountdownRunning)
                {
                    FocusAssistantRules.PauseCountdown(focus, now);
                }
                else
                {
                    if (focus.CountdownRemainingSeconds <= 0)
                    {
                        focus.CountdownRemainingSeconds = Math.Max(1, focus.CountdownSeconds);
                    }
                    FocusAssistantRules.StartCountdown(focus, now);
                }
                break;
            case FocusCardMode.Pomodoro:
                if (focus.PhaseRunning)
                {
                    FocusAssistantRules.PausePhase(focus, now);
                }
                else
                {
                    FocusAssistantRules.StartPhase(focus, now);
                }
                break;
            default:
                if (FocusAssistantRules.ActiveReminder(focus) is { } current) FocusAssistantRules.CheckIn(focus, current, now);
                break;
        }
        CommitFocusChange();
    }

    private void FocusSecondary_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus) return;
        AcknowledgeFocusAlert();
        var now = DateTimeOffset.Now;
        switch (focus.Mode)
        {
            case FocusCardMode.Countdown:
                FocusAssistantRules.ResetCountdown(focus);
                break;
            case FocusCardMode.Pomodoro:
                FocusAssistantRules.ResetPhase(focus);
                break;
            default:
                if (FocusAssistantRules.ActiveReminder(focus) is { } current) FocusAssistantRules.UndoCheckIn(focus, current, now);
                break;
        }
        CommitFocusChange();
    }

    private void FocusTertiary_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus) return;
        AcknowledgeFocusAlert();
        var now = DateTimeOffset.Now;
        switch (focus.Mode)
        {
            case FocusCardMode.Countdown:
                focus.CountdownLoop = !focus.CountdownLoop;
                break;
            case FocusCardMode.Pomodoro:
                FocusAssistantRules.SkipPhase(focus);
                break;
            default:
                if (FocusAssistantRules.ActiveReminder(focus) is { } current) FocusAssistantRules.ToggleReminder(focus, current, now, !current.Paused);
                break;
        }
        CommitFocusChange();
    }

    /// <summary>Flips between the repeating reminders; the card always shows one at a time.</summary>
    private void FocusReminderStep(int delta)
    {
        if (_focus is not { } focus || focus.Mode != FocusCardMode.Reminder) return;
        var count = focus.Reminders.Count;
        if (count <= 1) return;
        EndTaskEdit(commit: true);
        EndLengthEdit(commit: false);
        focus.ActiveReminderIndex = ((focus.ActiveReminderIndex + delta) % count + count) % count;
        CommitFocusChange();
    }

    private void FocusReminderPrev_Click(object sender, RoutedEventArgs e) => FocusReminderStep(-1);

    private void FocusReminderNext_Click(object sender, RoutedEventArgs e) => FocusReminderStep(1);

    // ---- 卡片上的就地编辑 ----
    private bool _focusEditingTask;
    private bool _focusEditingLength;

    // Set once the editor has actually held the keyboard, so a failed Focus() never counts as
    // "the user left the box" and closes it right away.
    private bool _focusTaskEditHadFocus;
    private bool _focusLengthEditHadFocus;

    /// <summary>Any click that lands outside the open editor means "done typing, save it".</summary>
    private void OnCardPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (!_focusEditingTask && !_focusEditingLength) return;
        var source = e.OriginalSource as DependencyObject;
        if (_focusEditingTask && IsWithin(source, FocusTaskInlineEditor)) return;
        if (_focusEditingLength && IsWithin(source, FocusDialTimeEditor)) return;
        CommitFocusEditors();
    }

    private void OnCardDeactivated(object? sender, EventArgs e) => CommitFocusEditors();

    private void CommitFocusEditors()
    {
        EndTaskEdit(commit: true);
        EndLengthEdit(commit: true);
    }

    /// <summary>
    /// Safety net for clicks the window never sees (another app or the desktop took the focus
    /// away). Runs once a second with the card's clock.
    /// </summary>
    private void CommitFocusEditorsIfFocusLeft()
    {
        if (_focusEditingTask)
        {
            if (FocusTaskInlineEditor.IsKeyboardFocusWithin)
            {
                _focusTaskEditHadFocus = true;
            }
            else if (_focusTaskEditHadFocus)
            {
                EndTaskEdit(commit: true);
            }
        }
        if (_focusEditingLength)
        {
            if (FocusDialTimeEditor.IsKeyboardFocusWithin)
            {
                _focusLengthEditHadFocus = true;
            }
            else if (_focusLengthEditHadFocus)
            {
                EndLengthEdit(commit: true);
            }
        }
    }

    private static bool IsWithin(DependencyObject? node, DependencyObject container)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, container)) return true;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    /// <summary>
    /// Clicking the text line turns it into a box: the countdown names this round, the pomodoro
    /// names the current focus task. Both are saved on blur or Enter.
    /// </summary>
    private void FocusPrimaryText_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus || focus.Mode == FocusCardMode.Reminder) return;
        BeginTaskEdit(focus);
        e.Handled = true;
    }

    private void BeginTaskEdit(FocusAssistantState focus)
    {
        _focusEditingTask = true;
        _focusTaskEditHadFocus = false;
        FocusTaskInlineEditor.Text = focus.Mode == FocusCardMode.Countdown
            ? focus.CountdownTaskName
            : focus.TaskName;
        FocusPrimaryText.Visibility = Visibility.Collapsed;
        FocusTaskInlineEditor.Visibility = Visibility.Visible;
        FocusTaskEditHint.Visibility = FocusTaskInlineEditor.Text.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        FocusTaskInlineEditor.Focus();
        FocusTaskInlineEditor.SelectAll();
    }

    private void FocusTaskInlineEditor_TextChanged(object sender, TextChangedEventArgs e) =>
        FocusTaskEditHint.Visibility = FocusTaskInlineEditor.Text.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void EndTaskEdit(bool commit)
    {
        if (!_focusEditingTask) return;
        _focusEditingTask = false;
        if (commit && _focus is { } focus)
        {
            var name = FocusTaskInlineEditor.Text.Trim();
            if (focus.Mode == FocusCardMode.Countdown)
            {
                focus.CountdownTaskName = name;
            }
            else
            {
                focus.TaskName = name;
            }
            _requestSave?.Invoke();
        }
        FocusTaskInlineEditor.Visibility = Visibility.Collapsed;
        FocusTaskEditHint.Visibility = Visibility.Collapsed;
        FocusPrimaryText.Visibility = Visibility.Visible;
        UpdateFocusView();
    }

    private void FocusTaskInlineEditor_LostFocus(object sender, RoutedEventArgs e) => EndTaskEdit(commit: true);

    private void FocusTaskInlineEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            EndTaskEdit(commit: true);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndTaskEdit(commit: false);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    /// <summary>Clicking the ring's time lets the countdown length be typed right there.</summary>
    private void FocusDialTime_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus || focus.Mode != FocusCardMode.Countdown) return;
        BeginLengthEdit(focus);
        e.Handled = true;
    }

    private void BeginLengthEdit(FocusAssistantState focus)
    {
        _focusEditingLength = true;
        _focusLengthEditHadFocus = false;
        FocusDialTimeEditor.Text = FormatLength(focus.CountdownSeconds);
        FocusDialTime.Visibility = Visibility.Collapsed;
        FocusDialTimeEditor.Visibility = Visibility.Visible;
        FocusDialTimeEditor.Focus();
        FocusDialTimeEditor.SelectAll();
    }

    private void EndLengthEdit(bool commit)
    {
        if (!_focusEditingLength) return;
        _focusEditingLength = false;
        if (commit && _focus is { } focus && TryParseLength(FocusDialTimeEditor.Text, out var seconds))
        {
            focus.CountdownSeconds = seconds;
            focus.CountdownRemainingSeconds = seconds;
            focus.CountdownRunning = false;
            focus.CountdownEndsAt = null;
            _requestSave?.Invoke();
        }
        FocusDialTimeEditor.Visibility = Visibility.Collapsed;
        FocusDialTime.Visibility = Visibility.Visible;
        UpdateFocusView();
    }

    private void FocusDialTimeEditor_LostFocus(object sender, RoutedEventArgs e) => EndLengthEdit(commit: true);

    private void FocusDialTimeEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            EndLengthEdit(commit: true);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndLengthEdit(commit: false);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    /// <summary>"25" means minutes, "1.5" also works, and "25:00" / "1:02:05" are accepted too.</summary>
    private static bool TryParseLength(string? text, out int seconds)
    {
        seconds = 0;
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return false;

        if (text.Contains(':'))
        {
            var parts = text.Split(':', StringSplitOptions.RemoveEmptyEntries);
            double total = 0;
            foreach (var part in parts)
            {
                if (!double.TryParse(part, out var value) || value < 0) return false;
                total = total * 60 + value;
            }
            seconds = (int)Math.Round(total);
        }
        else if (double.TryParse(text, out var minutes) && minutes > 0)
        {
            seconds = (int)Math.Round(minutes * 60);
        }
        else
        {
            return false;
        }

        seconds = Math.Clamp(seconds, 5, FocusAssistantRules.MaxCountdownSeconds);
        return true;
    }

    private static string FormatLength(int seconds) =>
        seconds % 60 == 0
            ? (seconds / 60).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : (seconds / 60d).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    private double _focusFontScale = 1d;

    /// <summary>Ring thickness for the current card size; the alert state thickens it further.</summary>
    private double _focusRingStroke = 5d;
    // Text currently shown inside the ring; the dial font is sized from its length.
    private string _dialText = string.Empty;

    /// <summary>Ring percentage the arc geometry was last built for (rounded to half a percent).</summary>
    private double _focusRingPercent = double.NaN;

    /// <summary>Whether the hint line was last painted in its "time is up" look.</summary>
    private bool? _focusHintAlerting;

    // Last box the layout was computed for, so the once-a-second refresh does not restyle the
    // card when nothing about its size has changed.
    private double _focusLayoutWidth;
    private double _focusLayoutHeight;
    private double _focusLayoutFontScale;

    /// <summary>Whether the fourth button was on the card when the layout was computed.</summary>
    private bool _focusLayoutRepeat;
    private bool _applyingFocusLayout;

    /// <summary>Narrow cards drop the extra statistics from the second line instead of ellipsising.</summary>
    private bool _focusCompact;

    /// <summary>Gap between the action buttons, refreshed by <see cref="ApplyFocusLayout"/>.</summary>
    private double _focusButtonGap = 8d;

    /// <summary>
    /// What the last button pass painted. The card re-renders once a second, and rebuilding a
    /// dozen frozen brushes plus four shadows every tick is pure garbage for no visual change.
    /// </summary>
    private (FocusCardMode Mode, Color Ink)? _focusLook;

    // Shared, frozen shadows: a DropShadowEffect cannot be mutated once frozen, and every button
    // wearing the same one avoids a new effect object (and its render target) per render pass.
    private static readonly System.Windows.Media.Effects.DropShadowEffect FocusPrimaryShadow =
        CreateFocusShadow(7d, 1.5d, 0.22d);
    private static readonly System.Windows.Media.Effects.DropShadowEffect FocusSecondaryShadow =
        CreateFocusShadow(5d, 1d, 0.14d);

    private static System.Windows.Media.Effects.DropShadowEffect CreateFocusShadow(
        double blur, double depth, double opacity)
    {
        var shadow = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = blur,
            ShadowDepth = depth,
            Direction = 270d,
            Opacity = opacity
        };
        shadow.Freeze();
        return shadow;
    }

    /// <summary>
    /// Places the action buttons for the current state: one row of four when "再来一次" is on the
    /// card, three columns when it is not, and a 2 x 2 block on a narrow card so a four-character
    /// label never has to be clipped.
    /// </summary>
    private void ApplyFocusButtonPlacement()
    {
        var gap = _focusButtonGap;
        var buttons = new[] { FocusPrimaryButton, FocusSecondaryButton, FocusTertiaryButton, FocusRepeatButton };
        for (var i = 0; i < buttons.Length; i++)
        {
            Grid.SetColumn(buttons[i], i);
            Grid.SetRow(buttons[i], 0);
            Grid.SetColumnSpan(buttons[i], 1);
            buttons[i].Margin = new Thickness(0);
        }

        if (FocusRepeatButton.Visibility != Visibility.Visible)
        {
            FocusButtonCol3.Width = new GridLength(0);
            FocusButtonRow1.Height = new GridLength(0);
            FocusSecondaryButton.Margin = new Thickness(gap, 0, 0, 0);
            FocusTertiaryButton.Margin = new Thickness(gap, 0, 0, 0);
            return;
        }

        FocusButtonCol3.Width = new GridLength(1, GridUnitType.Star);
        if (_focusCompact)
        {
            // 2 x 2: every button takes half the width, so each pair spans two of the four columns.
            FocusButtonRow1.Height = GridLength.Auto;
            foreach (var button in buttons) Grid.SetColumnSpan(button, 2);
            Grid.SetColumn(FocusSecondaryButton, 2);
            Grid.SetColumn(FocusTertiaryButton, 0);
            Grid.SetRow(FocusTertiaryButton, 1);
            Grid.SetColumn(FocusRepeatButton, 2);
            Grid.SetRow(FocusRepeatButton, 1);
            FocusSecondaryButton.Margin = new Thickness(gap, 0, 0, 0);
            FocusTertiaryButton.Margin = new Thickness(0, gap, 0, 0);
            FocusRepeatButton.Margin = new Thickness(gap, gap, 0, 0);
            return;
        }

        FocusButtonRow1.Height = new GridLength(0);
        FocusSecondaryButton.Margin = new Thickness(gap, 0, 0, 0);
        FocusTertiaryButton.Margin = new Thickness(gap, 0, 0, 0);
        FocusRepeatButton.Margin = new Thickness(gap, 0, 0, 0);
    }

    /// <summary>
    /// Sizes every piece of the card from the card's own box. The numbers are the design at the
    /// default card size (roughly 304 x 178 of inner space) and the scale follows the box, so a
    /// card dragged larger grows its ring, its type and its buttons together instead of leaving a
    /// small block floating in empty space.
    /// </summary>
    private void ApplyFocusLayout()
    {
        if (_applyingFocusLayout) return;
        var card = FocusAssistantCard;
        var width = card.ActualWidth - card.Padding.Left - card.Padding.Right;
        var height = card.ActualHeight - card.Padding.Top - card.Padding.Bottom;
        if (width <= 1d || height <= 1d) return;

        var fontScale = Math.Clamp(_focusFontScale, 0.85d, 1.3d);
        var repeatShown = FocusRepeatButton.Visibility == Visibility.Visible;
        if (Math.Abs(width - _focusLayoutWidth) < 0.5d
            && Math.Abs(height - _focusLayoutHeight) < 0.5d
            && Math.Abs(fontScale - _focusLayoutFontScale) < 0.01d
            && repeatShown == _focusLayoutRepeat)
        {
            return;
        }

        _applyingFocusLayout = true;
        try
        {
            var scale = Math.Clamp(Math.Min(width / 304d, height / 178d), 0.78d, 2.3d) * fontScale;
            // Type gets its own, slightly larger curve than the ring: on the default card the
            // labels were reading smaller than the dial deserved.
            var typeScale = Math.Clamp(Math.Min(width / 294d, height / 172d), 0.84d, 2.4d) * fontScale;
            _focusCompact = width < 300d;

            var caption = Math.Clamp(13.5d * typeScale, 11.5d, 24d);
            var body = Math.Clamp(16.5d * typeScale, 13.5d, 30d);
            var subhead = Math.Clamp(18.5d * typeScale, 15d, 35d);
            var tabHeight = Math.Clamp(24d * typeScale, 20d, 38d);
            var buttonHeight = Math.Clamp(31d * typeScale, 26d, 50d);
            // Four labels in a row leave less room each: tighten the side padding and drop the
            // minimum width so "再来一次" sits inside its column instead of being clipped.
            var fourButtons = FocusRepeatButton.Visibility == Visibility.Visible && !_focusCompact;
            var buttonPadding = fourButtons
                ? Math.Clamp(5d * scale, 3d, 12d)
                : Math.Clamp(12d * scale, 6d, 26d);
            var buttonGap = Math.Clamp(8d * scale, 4d, 16d);

            FocusAssistantTitleText.FontSize = subhead;

            foreach (var tab in new[] { FocusCountdownTab, FocusPomodoroTab, FocusReminderTab })
            {
                tab.FontSize = caption;
                tab.Height = tabHeight;
                var side = Math.Clamp(6d * scale, 4d, 12d);
                tab.Padding = new Thickness(side, 0, side, 0);
            }

            foreach (var button in new[] { FocusPrimaryButton, FocusSecondaryButton, FocusTertiaryButton, FocusRepeatButton })
            {
                button.FontSize = caption;
                button.Height = buttonHeight;
                button.Padding = new Thickness(buttonPadding, 0, buttonPadding, 0);
                button.MinWidth = fourButtons ? 0d : Math.Clamp(58d * scale, 44d, 120d);
            }
            _focusButtonGap = buttonGap;

            FocusPrimaryText.FontSize = body;
            FocusTaskInlineEditor.FontSize = body;
            FocusTaskEditHint.FontSize = body;
            FocusSecondaryText.FontSize = caption;
            FocusHintText.FontSize = caption;
            FocusReminderPrev.FontSize = body;
            FocusReminderNext.FontSize = body;
            FocusReminderPrev.Height = tabHeight;
            FocusReminderNext.Height = tabHeight;
            FocusReminderIndexText.FontSize = caption;

            // The dial may take the slack of a taller card, but never the room the buttons need.
            var buttonRows = FocusRepeatButton.Visibility == Visibility.Visible && _focusCompact ? 2 : 1;
            var buttonBlock = buttonHeight * buttonRows + buttonGap * (buttonRows - 1);
            var ring = Math.Clamp(
                Math.Min(width * (_focusCompact ? 0.38d : 0.44d), height - tabHeight - buttonBlock - 18d * scale),
                48d,
                340d);
            _focusRingStroke = Math.Clamp(5d * scale, 4d, 10d);
            FocusDial.Width = ring;
            FocusDial.Height = ring;
            FocusDialTrack.Width = ring;
            FocusDialTrack.Height = ring;
            FocusDialTrack.StrokeThickness = _focusRingStroke;
            // A new radius or thickness makes the cached arc geometry wrong.
            _focusRingPercent = double.NaN;

            ApplyDialFont(ring);
            FocusDialTimeEditor.Width = Math.Max(60d, ring * 0.8d);

            _focusLayoutWidth = width;
            _focusLayoutHeight = height;
            _focusLayoutFontScale = fontScale;
            _focusLayoutRepeat = repeatShown;
        }
        finally
        {
            _applyingFocusLayout = false;
        }
    }

    /// <summary>Starts the card's clock as soon as it is on screen.</summary>
    private void StartFocusClock()
    {
        if (_focus is null) return;
        AdvanceFocusClocks(DateTimeOffset.Now);
        UpdateFocusView();
        _focusTimer.Start();
    }

    private void OnPeripheralDeviceSettled(object? sender, EventArgs e)
    {
        _peripheralDeviceTimer.Stop();
        if (!IsLoaded || !ShowsPeripheralBattery)
        {
            return;
        }
        _forcePeripheralBatteryRefresh?.Invoke();
    }

    public InformationWidgetState State { get; }
    public DesktopComponentKind? ComponentKind => _componentKind;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (_componentKind == DesktopComponentKind.AudioVisualizer && _spectrumWheelSource is null)
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle != 0)
            {
                _spectrumWheelSource = HwndSource.FromHwnd(handle);
                _spectrumWheelSource?.AddHook(SpectrumWheelForwardHook);
            }
        }
    }

    protected override void ApplyEffectiveCardShadow(CardShadow shadow)
    {
        if (_componentKind == DesktopComponentKind.AudioVisualizer)
        {
            base.ApplyEffectiveCardShadow(CardShadow.None);
            return;
        }

        if (_componentKind is DesktopComponentKind.TimeDate or DesktopComponentKind.Greeting
            && (_experience?.GetComponent(_componentKind.Value).Appearance.BackgroundOpacity
                ?? WidgetAppearance.BackgroundOpacity) <= WidgetAppearanceRules.MinimumBackgroundOpacity + 0.005d)
        {
            base.ApplyEffectiveCardShadow(CardShadow.None);
            return;
        }

        base.ApplyEffectiveCardShadow(shadow);
    }

    protected override void OnAppearanceRefreshed()
    {
        if (_experience is not null && Surface is not null)
        {
            ApplyDesktopExperience(_experience);
        }
    }

    private static DesktopExperienceState CreateExperienceFromLegacyAppearance(
        InformationWidgetState state)
    {
        var experience = DesktopExperienceRules.CreateDefault();
        foreach (var kind in new[]
                 {
                     DesktopComponentKind.TimeDate,
                     DesktopComponentKind.Greeting,
                     DesktopComponentKind.Weather,
                     DesktopComponentKind.Performance
                 })
        {
            var component = experience.GetComponent(kind);
            component.Appearance.BackgroundColor = state.Appearance.BackgroundColor;
            component.Appearance.BackgroundOpacity = state.Appearance.BackgroundOpacity;
            component.Appearance.TextColor = state.Appearance.TextColor;
            component.CornerRadius = state.CornerRadius;
        }
        return experience;
    }

    public void ReapplyDesktopExperience() => ApplyDesktopExperience(_experience);

    public void ApplyDesktopExperience(DesktopExperienceState experience)
    {
        DesktopExperienceRules.Normalize(experience);
        _experience = experience;

        KeepHorizontallyCentered = _componentKind is { } centredKind
            && experience.GetComponent(centredKind).KeepHorizontallyCentered;

        if (_componentKind == DesktopComponentKind.AudioVisualizer)
        {
            ApplyAudioSpectrum(experience.GetComponent(DesktopComponentKind.AudioVisualizer));
            return;
        }

        var timeDate = experience.GetComponent(DesktopComponentKind.TimeDate);
        var greeting = experience.GetComponent(DesktopComponentKind.Greeting);
        var performance = experience.GetComponent(DesktopComponentKind.Performance);
        var weather = experience.GetComponent(DesktopComponentKind.Weather);
        var peripheral = experience.GetComponent(DesktopComponentKind.PeripheralBattery);
        var lowChrome = experience.ActivePreset != DesktopLayoutPreset.GlacierWorkbench;
        var isolatedComponent = _componentKind is { } isolatedKind
            ? experience.GetComponent(isolatedKind)
            : null;

        var showTimeDate = timeDate.IsVisible &&
            (_componentKind is null or DesktopComponentKind.TimeDate);
        var showGreeting = greeting.IsVisible &&
            (_componentKind is null or DesktopComponentKind.Greeting);
        var showPerformance = performance.IsVisible &&
            (_componentKind is null or DesktopComponentKind.Performance);
        var showWeather = weather.IsVisible &&
            (_componentKind is null or DesktopComponentKind.Weather);
        var showPeripheralBattery = peripheral.IsVisible &&
            (_componentKind is null or DesktopComponentKind.PeripheralBattery);
        var focusComponent = experience.GetComponent(DesktopComponentKind.FocusAssistant);
        var showFocusAssistant = _focus is not null
            && focusComponent.IsVisible
            && (_componentKind is null or DesktopComponentKind.FocusAssistant);

        ClockPanel.Visibility = showTimeDate || showGreeting
            ? Visibility.Visible
            : Visibility.Collapsed;
        TimeText.Visibility = showTimeDate ? Visibility.Visible : Visibility.Collapsed;
        DateText.Visibility = showTimeDate ? Visibility.Visible : Visibility.Collapsed;
        GreetingText.Visibility = showGreeting ? Visibility.Visible : Visibility.Collapsed;
        PerformanceCard.Visibility = showPerformance
            ? Visibility.Visible
            : Visibility.Collapsed;
        WeatherCard.Visibility = showWeather ? Visibility.Visible : Visibility.Collapsed;
        // The weather row is the one that soaks up leftover height; without weather the
        // peripheral battery card must sit directly under the performance card instead.
        WeatherRow.Height = showWeather
            ? new GridLength(1d, GridUnitType.Star)
            : new GridLength(0d);
        PeripheralBatteryCard.Visibility = showPeripheralBattery
            ? Visibility.Visible
            : Visibility.Collapsed;
        FocusAssistantCard.Visibility = showFocusAssistant
            ? Visibility.Visible
            : Visibility.Collapsed;
        // The card grows with the window: give it the leftover height instead of leaving the box
        // pinned to its content size.
        FocusAssistantRow.Height = showFocusAssistant
            ? new GridLength(1d, GridUnitType.Star)
            : new GridLength(0d);
        if (showFocusAssistant)
        {
            _focusTimer.Start();
        }
        else
        {
            _focusTimer.Stop();
        }

        RenderedCardLook? isolatedRender = null;
        if (isolatedComponent is not null)
        {
            // A chosen font replaces the interface font for all of this card's text.
            if (isolatedComponent.FontFamily is { } fontName)
            {
                FontFamily = InstalledFontCatalog.Create(InstalledFontCatalog.Resolve(fontName));
            }
            else
            {
                ClearValue(FontFamilyProperty);
            }
            MinWidth = 180d;
            MinHeight = isolatedComponent.Kind switch
            {
                DesktopComponentKind.Weather =>
                    DesktopExperienceRules.CalculateWeatherMinHeight(weather.FontScale, weather.Density),
                DesktopComponentKind.PeripheralBattery => DesktopExperienceRules.CalculatePeripheralBatteryMinHeight(
                    isolatedComponent.FontScale,
                    isolatedComponent.Density,
                    isolatedComponent.ShowPeripheralBatteryHeader),
                DesktopComponentKind.FocusAssistant => DesktopExperienceRules.CalculateFocusAssistantMinHeight(
                    isolatedComponent.FontScale,
                    isolatedComponent.Density),
                _ => 72d
            };
            Title = DesktopExperienceRules.GetComponentName(isolatedComponent.Kind);
            isolatedRender = DesktopStyleRules.ResolveRenderedCard(isolatedComponent, CurrentStyle);
            BodySurface.Background = AccessibilityThemeManager.IsHighContrastEnabled
                ? SystemColors.WindowBrush
                : CreateBrush(isolatedRender.BackgroundColor, isolatedRender.BackgroundOpacity);
            ApplyRenderedSurfaceOverrides(isolatedRender);
            ApplyEffectiveCardShadow(isolatedRender.EffectiveShadow);
            WidgetCornerRadius = isolatedComponent.CornerRadius;
        }
        else
        {
            MinWidth = 250d;
            MinHeight = DesktopExperienceRules.CalculateCombinedInformationMinHeight(
                experience,
                State.ClockLayout,
                State.ShowDate);
        }

        var (surfaceBorderBrush, surfaceBorderThickness) = isolatedRender is not null
            ? ResolveSurfaceBorder(isolatedRender.BackgroundColor, isolatedRender.BackgroundOpacity)
            : (WidgetBorderBrush, WidgetBorderThickness);
        Surface.BorderBrush = surfaceBorderBrush;
        Surface.BorderThickness = surfaceBorderThickness;

        ApplyClockLayout(timeDate, greeting, showTimeDate, showGreeting, lowChrome);
        SettingsButton.Foreground = GetComponentTextBrush(isolatedComponent ?? timeDate);

        var isIsolatedPerformance = _componentKind == DesktopComponentKind.Performance;
        var performanceRender = isIsolatedPerformance
            ? null
            : DesktopStyleRules.ResolveRenderedCard(
                _usesLegacyAppearance ? WidgetAppearance : performance.Appearance,
                CurrentStyle);
        var performanceBackingOpacity = isIsolatedPerformance
            ? isolatedRender!.BackgroundOpacity
            : performanceRender!.BackgroundOpacity;
        ApplyTextBrush(
            PerformanceCard,
            GetComponentTextBrush(performance),
            GetComponentSecondaryTextBrush(performance, performanceBackingOpacity));
        PerformanceCard.Background = isIsolatedPerformance
            ? System.Windows.Media.Brushes.Transparent
            : AccessibilityThemeManager.IsHighContrastEnabled
                ? SystemColors.ControlBrush
                : CreateBrush(performanceRender!.BackgroundColor, performanceRender.BackgroundOpacity);
        var (performanceBorderBrush, performanceBorderThickness) = isIsolatedPerformance
            ? (System.Windows.Media.Brushes.Transparent, new Thickness(0))
            : ResolveSurfaceBorder(performanceRender!.BackgroundColor, performanceRender.BackgroundOpacity);
        PerformanceCard.BorderBrush = performanceBorderBrush;
        PerformanceCard.BorderThickness = performanceBorderThickness;
        PerformanceCard.Effect = isIsolatedPerformance
            || AccessibilityThemeManager.IsHighContrastEnabled
            || BodySurface.Effect is not null
            ? null
            : CreateCardShadowEffect(performanceRender!.EffectiveShadow);
        PerformanceCard.CornerRadius = new CornerRadius(performance.CornerRadius);
        PerformanceCard.Padding = GetCardPadding(performance.Density, false);
        CpuValueText.FontSize = 19d * performance.FontScale;
        RamValueText.FontSize = 19d * performance.FontScale;
        UploadValueText.FontSize = 12d * performance.FontScale;
        DownloadValueText.FontSize = 12d * performance.FontScale;
        CpuLabelText.FontSize = 11d * performance.FontScale;
        RamLabelText.FontSize = 11d * performance.FontScale;
        NetworkLabelText.FontSize = 11d * performance.FontScale;
        UploadLabelText.FontSize = 12d * performance.FontScale;
        DownloadLabelText.FontSize = 12d * performance.FontScale;

        WeatherTopLine.Visibility = weather.ShowWeatherTopLine ? Visibility.Visible : Visibility.Collapsed;
        var isIsolatedWeather = _componentKind == DesktopComponentKind.Weather;
        var weatherRender = isIsolatedWeather
            ? null
            : DesktopStyleRules.ResolveRenderedCard(
                _usesLegacyAppearance ? WidgetAppearance : weather.Appearance,
                CurrentStyle);
        var weatherBackingOpacity = isIsolatedWeather
            ? isolatedRender!.BackgroundOpacity
            : weatherRender!.BackgroundOpacity;
        ApplyTextBrush(
            WeatherCard,
            GetComponentTextBrush(weather),
            GetComponentSecondaryTextBrush(weather, weatherBackingOpacity));
        WeatherCard.Background = isIsolatedWeather
            ? System.Windows.Media.Brushes.Transparent
            : AccessibilityThemeManager.IsHighContrastEnabled
                ? SystemColors.ControlBrush
                : CreateBrush(weatherRender!.BackgroundColor, weatherRender.BackgroundOpacity);
        var (weatherBorderBrush, weatherBorderThickness) = isIsolatedWeather
            ? (System.Windows.Media.Brushes.Transparent, new Thickness(0))
            : ResolveSurfaceBorder(weatherRender!.BackgroundColor, weatherRender.BackgroundOpacity);
        WeatherCard.BorderBrush = weatherBorderBrush;
        WeatherCard.BorderThickness = weatherBorderThickness;
        WeatherCard.Effect = isIsolatedWeather
            || AccessibilityThemeManager.IsHighContrastEnabled
            || BodySurface.Effect is not null
            ? null
            : CreateCardShadowEffect(weatherRender!.EffectiveShadow);
        WeatherCard.CornerRadius = new CornerRadius(weather.CornerRadius);
        WeatherCard.Padding = GetCardPadding(weather.Density, true);
        WeatherCityText.FontSize = 15d * weather.FontScale;
        WeatherTempText.FontSize = 46d * weather.FontScale;
        WeatherIconPath.Width = 24d * weather.FontScale;
        WeatherIconPath.Height = 24d * weather.FontScale;
        WeatherConditionText.FontSize = 19d * weather.FontScale;
        var weatherMetaSize = 12d * weather.FontScale;
        WeatherHighText.FontSize = weatherMetaSize;
        WeatherLowText.FontSize = weatherMetaSize;
        WeatherHumidityText.FontSize = weatherMetaSize;
        WeatherUpdatedText.FontSize = weatherMetaSize;
        WeatherStatusText.FontSize = 11d * weather.FontScale;

        var isIsolatedPeripheral = _componentKind == DesktopComponentKind.PeripheralBattery;
        var peripheralRender = isIsolatedPeripheral
            ? null
            : DesktopStyleRules.ResolveRenderedCard(
                _usesLegacyAppearance ? WidgetAppearance : peripheral.Appearance,
                CurrentStyle);
        var peripheralBackingOpacity = isIsolatedPeripheral
            ? isolatedRender!.BackgroundOpacity
            : peripheralRender!.BackgroundOpacity;
        ApplyTextBrush(
            PeripheralBatteryCard,
            GetComponentTextBrush(peripheral),
            GetComponentSecondaryTextBrush(peripheral, peripheralBackingOpacity));
        PeripheralBatteryCard.Background = isIsolatedPeripheral
            ? System.Windows.Media.Brushes.Transparent
            : AccessibilityThemeManager.IsHighContrastEnabled
                ? SystemColors.ControlBrush
                : CreateBrush(peripheralRender!.BackgroundColor, peripheralRender.BackgroundOpacity);
        var (peripheralBorderBrush, peripheralBorderThickness) = isIsolatedPeripheral
            ? (System.Windows.Media.Brushes.Transparent, new Thickness(0))
            : ResolveSurfaceBorder(peripheralRender!.BackgroundColor, peripheralRender.BackgroundOpacity);
        PeripheralBatteryCard.BorderBrush = peripheralBorderBrush;
        PeripheralBatteryCard.BorderThickness = peripheralBorderThickness;
        PeripheralBatteryCard.Effect = isIsolatedPeripheral
            || AccessibilityThemeManager.IsHighContrastEnabled
            || BodySurface.Effect is not null
            ? null
            : CreateCardShadowEffect(peripheralRender!.EffectiveShadow);
        PeripheralBatteryCard.CornerRadius = new CornerRadius(peripheral.CornerRadius);
        PeripheralBatteryCard.Padding = GetPeripheralBatteryPadding(peripheral.Density);
        PeripheralBatteryTitleText.FontSize = 13.5d * peripheral.FontScale;
        PeripheralBatteryUpdatedText.FontSize = 11d * peripheral.FontScale;
        PeripheralBatteryStatusText.FontSize = 10.5d * peripheral.FontScale;
        _peripheralBatteryRowFontSize = 13d * peripheral.FontScale;
        _peripheralBatteryDensity = peripheral.Density;
        // The header can be switched off, which leaves just the rings and their labels;
        // without it the content centers itself instead of hugging the top edge.
        PeripheralBatteryHeaderRow.Visibility = peripheral.ShowPeripheralBatteryHeader
            ? Visibility.Visible
            : Visibility.Collapsed;
        PeripheralBatteryContent.VerticalAlignment = peripheral.ShowPeripheralBatteryHeader
            ? VerticalAlignment.Top
            : VerticalAlignment.Center;
        // Alone in its window the card takes the whole surface so the rings can grow into it;
        // beside other sections it stays a content-hugging strip under the weather row.
        var peripheralStandalone = _componentKind == DesktopComponentKind.PeripheralBattery;
        PeripheralRow.Height = peripheralStandalone ? new GridLength(1d, GridUnitType.Star) : GridLength.Auto;
        PeripheralBatteryCard.VerticalAlignment = peripheralStandalone
            ? VerticalAlignment.Stretch
            : VerticalAlignment.Top;
        ApplyPeripheralBatteryFit();
        UpdatePeripheralBatteryRows();

        var isIsolatedFocus = _componentKind == DesktopComponentKind.FocusAssistant;
        var focusRender = isIsolatedFocus
            ? null
            : DesktopStyleRules.ResolveRenderedCard(
                _usesLegacyAppearance ? WidgetAppearance : focusComponent.Appearance,
                CurrentStyle);
        var focusBackingOpacity = isIsolatedFocus
            ? isolatedRender!.BackgroundOpacity
            : focusRender!.BackgroundOpacity;
        ApplyTextBrush(
            FocusAssistantCard,
            GetComponentTextBrush(focusComponent),
            GetComponentSecondaryTextBrush(focusComponent, focusBackingOpacity));
        FocusAssistantCard.Background = isIsolatedFocus
            ? System.Windows.Media.Brushes.Transparent
            : AccessibilityThemeManager.IsHighContrastEnabled
                ? SystemColors.ControlBrush
                : CreateBrush(focusRender!.BackgroundColor, focusRender.BackgroundOpacity);
        var (focusBorderBrush, focusBorderThickness) = isIsolatedFocus
            ? (System.Windows.Media.Brushes.Transparent, new Thickness(0))
            : ResolveSurfaceBorder(focusRender!.BackgroundColor, focusRender.BackgroundOpacity);
        FocusAssistantCard.BorderBrush = focusBorderBrush;
        FocusAssistantCard.BorderThickness = focusBorderThickness;
        FocusAssistantCard.Effect = isIsolatedFocus
            || AccessibilityThemeManager.IsHighContrastEnabled
            || BodySurface.Effect is not null
            ? null
            : CreateCardShadowEffect(focusRender!.EffectiveShadow);
        FocusAssistantCard.CornerRadius = new CornerRadius(focusComponent.CornerRadius);
        FocusAssistantCard.Padding = GetCardPadding(focusComponent.Density, false);
        FocusAssistantTitleText.FontSize = 15d * focusComponent.FontScale;
        _focusFontScale = focusComponent.FontScale;
        UpdateFocusView();

        UpdateClock();
        RefreshMinimumSizeFloor();
    }

    private void ApplyAudioSpectrum(DesktopComponentState component)
    {
        ClockPanel.Visibility = Visibility.Collapsed;
        PerformanceCard.Visibility = Visibility.Collapsed;
        WeatherCard.Visibility = Visibility.Collapsed;
        PeripheralBatteryCard.Visibility = Visibility.Collapsed;
        SpectrumHost.Visibility = component.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        _spectrumView ??= new AudioSpectrumView();
        SpectrumHost.Content = _spectrumView;
        _spectrumView.SpectrumBrush = GetComponentTextBrush(component);
        _spectrumView.BarWidth = component.SpectrumBarWidth;
        _spectrumView.SpectrumStyle = component.SpectrumStyle;
        _spectrumView.ShowBaseline = component.ShowSpectrumBaseline;
        _spectrumView.BaselineThickness = component.SpectrumBaselineThickness;
        Title = DesktopExperienceRules.GetComponentName(component.Kind);
        MinWidth = 180d;
        MinHeight = 72d;
        ApplySpectrumHitSurface();
        Surface.BorderBrush = Brushes.Transparent;
        Surface.BorderThickness = new Thickness(0);
        WidgetCornerRadius = 0d;
        ApplyEffectiveCardShadow(CardShadow.None);
        SettingsButton.Foreground = _spectrumView.SpectrumBrush;
        RefreshMinimumSizeFloor();
    }

    private void ApplySpectrumHitSurface()
    {
        // A zero-alpha layered window cannot receive pointer input during silence.
        // The unlocked surface keeps the smallest nonzero alpha for dragging; locked gaps pass through.
        BodySurface.Background = IsWidgetLocked
            ? Brushes.Transparent
            : new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    }

    public void SetAudioSpectrumSuspended(bool suspended) => _spectrumView?.SetSuspended(suspended);

    private const int WmMouseWheel = 0x020A;

    private nint SpectrumWheelForwardHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmMouseWheel
            && _componentKind == DesktopComponentKind.AudioVisualizer
            && !IsWidgetLocked
            && !IsDraggingOrResizing
            && TryForwardSpectrumWheelBelow(hwnd, wParam, lParam))
        {
            handled = true;
        }
        return 0;
    }

    /// <summary>
    /// In unlocked audio-spectrum mode, the window keeps a 1/255 alpha drag hit surface across
    /// its full rect, which intercepts mouse-wheel input aimed at overlapping desktop cards
    /// underneath. Forward wheel scrolling directly to the first visible card below in Win32
    /// z-order so neighbouring cards remain scrollable without losing drag/resize on the spectrum.
    /// </summary>
    private bool TryForwardSpectrumWheelBelow(nint self, nint wParam, nint lParam)
    {
        var packed = lParam.ToInt64();
        var x = unchecked((short)(packed & 0xFFFF));
        var y = unchecked((short)((packed >> 16) & 0xFFFF));
        var delta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
        if (delta == 0)
        {
            return false;
        }

        var below = FindTopCardBelow(self, x, y, out var targetHandle);
        if (below is not null && TryScrollCardAtScreenPoint(below, x, y, delta))
        {
            return true;
        }

        return targetHandle != 0
            && DockNativeMethods.PostMessageW(targetHandle, (uint)WmMouseWheel, wParam, lParam);
    }

    private WidgetWindowBase? FindTopCardBelow(nint self, int screenX, int screenY, out nint targetHandle)
    {
        targetHandle = 0;
        var app = System.Windows.Application.Current;
        if (app is null)
        {
            return null;
        }

        var cardsByHandle = new Dictionary<nint, WidgetWindowBase>();
        foreach (Window window in app.Windows)
        {
            if (window is not WidgetWindowBase card
                || ReferenceEquals(card, this)
                || !card.IsVisible
                || card.IsOccludedByExpandedBox)
            {
                continue;
            }

            var handle = card.WindowHandle;
            if (handle != 0)
            {
                cardsByHandle[handle] = card;
            }
        }

        if (cardsByHandle.Count == 0)
        {
            return null;
        }

        for (var candidate = NativeMethods.GetWindow(self, NativeMethods.GwHwndNext);
             candidate != 0;
             candidate = NativeMethods.GetWindow(candidate, NativeMethods.GwHwndNext))
        {
            if (!cardsByHandle.TryGetValue(candidate, out var card))
            {
                continue;
            }

            if (!DockNativeMethods.IsWindowVisible(candidate)
                || NativeMethods.IsWindowCloaked(candidate)
                || !DockNativeMethods.GetWindowRect(candidate, out var rect)
                || screenX < rect.Left || screenX >= rect.Right
                || screenY < rect.Top || screenY >= rect.Bottom
                || !card.IsScreenPointInsideHitArea(screenX, screenY))
            {
                continue;
            }

            targetHandle = candidate;
            return card;
        }

        return null;
    }

    private static bool TryScrollCardAtScreenPoint(WidgetWindowBase card, int screenX, int screenY, int wheelDelta)
    {
        Point localPoint;
        try
        {
            localPoint = card.PointFromScreen(new Point(screenX, screenY));
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        var hit = VisualTreeHelper.HitTest(card, localPoint)?.VisualHit;
        if (hit is null)
        {
            return false;
        }

        // Dispatch through WPF's PreviewMouseWheel / MouseWheel routing on the hit element first
        // so card-specific handlers (e.g. TodoWidgetWindow drag guards and week-peek handlers)
        // keep full control before falling back to direct ScrollViewer offset adjustment.
        IInputElement? inputTarget = null;
        for (DependencyObject? node = hit; node is not null; node = GetParentObject(node))
        {
            if (node is IInputElement element)
            {
                inputTarget = element;
                break;
            }
        }

        if (inputTarget is not null)
        {
            var previewArgs = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, wheelDelta)
            {
                RoutedEvent = Mouse.PreviewMouseWheelEvent,
                Source = inputTarget
            };
            inputTarget.RaiseEvent(previewArgs);
            if (previewArgs.Handled)
            {
                return true;
            }

            var bubbleArgs = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, wheelDelta)
            {
                RoutedEvent = Mouse.MouseWheelEvent,
                Source = inputTarget
            };
            inputTarget.RaiseEvent(bubbleArgs);
            if (bubbleArgs.Handled)
            {
                return true;
            }
        }

        for (DependencyObject? current = hit; current is not null; current = GetParentObject(current))
        {
            if (current is not ScrollViewer scrollViewer || scrollViewer.ScrollableHeight <= 0d)
            {
                continue;
            }

            var scrollLines = Math.Max(1, SystemParameters.WheelScrollLines);
            var step = scrollViewer.CanContentScroll
                ? (wheelDelta / 120d) * scrollLines
                : (wheelDelta / 120d) * scrollLines * 16d;
            var targetOffset = Math.Clamp(scrollViewer.VerticalOffset - step, 0d, scrollViewer.ScrollableHeight);
            if (Math.Abs(targetOffset - scrollViewer.VerticalOffset) > 0.01d)
            {
                scrollViewer.ScrollToVerticalOffset(targetOffset);
            }
            return true;
        }

        return false;
    }

    private static DependencyObject? GetParentObject(DependencyObject child)
    {
        if (child is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            return VisualTreeHelper.GetParent(child);
        }
        return LogicalTreeHelper.GetParent(child);
    }

    private void ApplyClockLayout(
        DesktopComponentState timeDate,
        DesktopComponentState greeting,
        bool showTimeDate,
        bool showGreeting,
        bool lowChrome)
    {
        var isIsolatedTimeDate = _componentKind == DesktopComponentKind.TimeDate;
        var bigClock = _experience.ActivePreset == DesktopLayoutPreset.CenterClock
            && isIsolatedTimeDate;
        var preset = ClockLayoutRules.CoercePreset(State.ClockLayout);
        var effectiveBackgroundOpacity = isIsolatedTimeDate
            ? DesktopStyleRules.ResolveRenderedCard(timeDate, CurrentStyle).BackgroundOpacity
            : (_usesLegacyAppearance
                ? DesktopStyleRules.ResolveRenderedCard(WidgetAppearance, CurrentStyle).BackgroundOpacity
                : WidgetAppearanceRules.MinimumBackgroundOpacity);
        var spec = ClockLayoutRules.ResolveTypography(
            preset,
            timeDate.FontFamily,
            timeDate.FontScale,
            timeDate.Appearance.TextColor,
            bigClock,
            lowChrome,
            effectiveBackgroundOpacity,
            State.ClockAlignment);
        var hasCustomFont = !string.IsNullOrWhiteSpace(timeDate.FontFamily);

        ApplyClockElementFont(TimeText, spec.EffectiveTimeFontFamily, hasCustomFont, spec.TimeFontWeightOpenType, allowUiFallback: false);
        ApplyClockElementFont(DateText, spec.EffectiveDateFontFamily, hasCustomFont, spec.DateFontWeightOpenType, allowUiFallback: !hasCustomFont);
        ApplyClockElementFont(TimePeriodText, spec.EffectiveDateFontFamily, hasCustomFont, spec.DateFontWeightOpenType, allowUiFallback: !hasCustomFont);

        TimeText.FontSize = spec.TimeFontSize;
        DateText.FontSize = spec.DateFontSize;
        TimePeriodText.FontSize = spec.PeriodFontSize;
        if (spec.TimeLineHeight is { } timeLineHeight)
        {
            TimeText.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            TimeText.LineHeight = timeLineHeight;
        }
        else
        {
            TimeText.LineStackingStrategy = LineStackingStrategy.MaxHeight;
            TimeText.LineHeight = double.NaN;
        }

        var hasVisibleCardBacking = isIsolatedTimeDate
            && timeDate.Appearance.BackgroundOpacity >= 0.05d;
        var textShadow = hasVisibleCardBacking || AccessibilityThemeManager.IsHighContrastEnabled
            ? null
            : (System.Windows.Media.Effects.Effect)FindResource("NakedTextContrastShadow");
        TimeText.Effect = textShadow;
        DateText.Effect = textShadow;
        TimePeriodText.Effect = textShadow;

        var textAlignment = spec.CenterHorizontally ? TextAlignment.Center : TextAlignment.Left;
        var horizontalAlignment = spec.CenterHorizontally
            ? System.Windows.HorizontalAlignment.Center
            : System.Windows.HorizontalAlignment.Left;
        switch (spec.Arrangement)
        {
            case ClockDateArrangement.MinimalCentered:
                ClockLayoutGrid.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                SetClockGridCell(TimeText, row: 0, rowSpan: 1, column: 0, columnSpan: 2);
                TimeText.TextAlignment = textAlignment;
                TimeText.VerticalAlignment = System.Windows.VerticalAlignment.Top;

                SetClockGridCell(DateMetaPanel, row: 1, rowSpan: 1, column: 0, columnSpan: 2);
                System.Windows.Controls.DockPanel.SetDock(TimePeriodText, System.Windows.Controls.Dock.Left);
                DateMetaPanel.HorizontalAlignment = horizontalAlignment;
                DateMetaPanel.VerticalAlignment = System.Windows.VerticalAlignment.Top;
                DateMetaPanel.Margin = new Thickness(0d, 4d, 0d, 0d);
                DateText.TextAlignment = textAlignment;
                TimePeriodText.TextAlignment = textAlignment;
                break;

            case ClockDateArrangement.DateAboveTime:
                ClockLayoutGrid.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                SetClockGridCell(DateMetaPanel, row: 0, rowSpan: 1, column: 0, columnSpan: 2);
                System.Windows.Controls.DockPanel.SetDock(TimePeriodText, System.Windows.Controls.Dock.Left);
                DateMetaPanel.HorizontalAlignment = horizontalAlignment;
                DateMetaPanel.VerticalAlignment = System.Windows.VerticalAlignment.Top;
                DateMetaPanel.Margin = new Thickness(0d, 0d, 0d, 2d);

                SetClockGridCell(TimeText, row: 1, rowSpan: 1, column: 0, columnSpan: 2);
                TimeText.TextAlignment = textAlignment;
                TimeText.VerticalAlignment = System.Windows.VerticalAlignment.Top;
                DateText.TextAlignment = textAlignment;
                TimePeriodText.TextAlignment = textAlignment;
                break;

            case ClockDateArrangement.VerticalSideBySide:
                ClockLayoutGrid.HorizontalAlignment = horizontalAlignment;
                SetClockGridCell(TimeText, row: 0, rowSpan: 2, column: 0, columnSpan: 1);
                TimeText.TextAlignment = TextAlignment.Center;
                TimeText.VerticalAlignment = System.Windows.VerticalAlignment.Center;

                SetClockGridCell(DateMetaPanel, row: 0, rowSpan: 2, column: 1, columnSpan: 1);
                System.Windows.Controls.DockPanel.SetDock(TimePeriodText, System.Windows.Controls.Dock.Top);
                DateMetaPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                DateMetaPanel.VerticalAlignment = System.Windows.VerticalAlignment.Center;
                DateMetaPanel.Margin = new Thickness(14d, 0d, 0d, 0d);
                DateText.TextAlignment = TextAlignment.Left;
                TimePeriodText.TextAlignment = TextAlignment.Left;
                break;

            default:
                ClockLayoutGrid.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                SetClockGridCell(TimeText, row: 0, rowSpan: 1, column: 0, columnSpan: 2);
                TimeText.TextAlignment = textAlignment;
                TimeText.VerticalAlignment = System.Windows.VerticalAlignment.Top;

                SetClockGridCell(DateMetaPanel, row: 1, rowSpan: 1, column: 0, columnSpan: 2);
                System.Windows.Controls.DockPanel.SetDock(TimePeriodText, System.Windows.Controls.Dock.Top);
                DateMetaPanel.HorizontalAlignment = horizontalAlignment;
                DateMetaPanel.VerticalAlignment = System.Windows.VerticalAlignment.Top;
                DateMetaPanel.Margin = new Thickness(0d);
                DateText.TextAlignment = textAlignment;
                TimePeriodText.TextAlignment = textAlignment;
                break;
        }

        var isolatedGreeting = _componentKind == DesktopComponentKind.Greeting;
        GreetingText.FontSize = (isolatedGreeting ? 34d : 15d) * greeting.FontScale;
        var defaultGreetingWeight = isolatedGreeting ? FontWeights.Light : FontWeights.Normal;
        GreetingText.FontWeight = greeting.FontFamily is { } greetingFontName
            ? InstalledFontCatalog.WeightOf(InstalledFontCatalog.Resolve(greetingFontName), defaultGreetingWeight)
            : defaultGreetingWeight;
        GreetingText.TextAlignment = isolatedGreeting ? TextAlignment.Center : TextAlignment.Left;
        GreetingText.HorizontalAlignment = isolatedGreeting
            ? System.Windows.HorizontalAlignment.Stretch
            : System.Windows.HorizontalAlignment.Left;

        if (isolatedGreeting)
        {
            Grid.SetRowSpan(ClockPanel, 3);
            ClockPanel.VerticalAlignment = System.Windows.VerticalAlignment.Center;
            ClockPanel.Margin = new Thickness(17d, 8d, 17d, 0d);
        }
        else if (isIsolatedTimeDate && (preset != ClockLayoutPreset.Classic || hasVisibleCardBacking))
        {
            Grid.SetRowSpan(ClockPanel, 3);
            ClockPanel.VerticalAlignment = System.Windows.VerticalAlignment.Center;
            ClockPanel.Margin = new Thickness(18d, 10d, 18d, 10d);
        }
        else
        {
            Grid.SetRowSpan(ClockPanel, isIsolatedTimeDate ? 3 : 1);
            ClockPanel.VerticalAlignment = System.Windows.VerticalAlignment.Top;
            ClockPanel.Margin = new Thickness(17d, 8d, 17d, 0d);
        }

        var primaryBrush = GetComponentTextBrush(timeDate);
        var secondaryBrush = GetComponentSecondaryTextBrush(timeDate, effectiveBackgroundOpacity);
        var dateBrush = spec.DateUsesPrimaryInk ? primaryBrush : secondaryBrush;
        TimeText.Foreground = primaryBrush;
        DateText.Foreground = dateBrush;
        TimePeriodText.Foreground = dateBrush;
        GreetingText.Foreground = GetComponentTextBrush(greeting);

        ClockDivider.Visibility = timeDate.ShowDivider && showTimeDate ? Visibility.Visible : Visibility.Collapsed;
        ClockDivider.Height = timeDate.DividerThickness;
        ClockDivider.RadiusY = timeDate.DividerThickness / 2d;
        ClockDivider.RadiusX = timeDate.DividerThickness / 2d;
        if (primaryBrush is SolidColorBrush { Color: var ink })
        {
            var faded = Color.FromArgb(0, ink.R, ink.G, ink.B);
            ClockDivider.Fill = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(faded, 0d),
                    new(Color.FromArgb(200, ink.R, ink.G, ink.B), 0.5d),
                    new(faded, 1d)
                },
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 0));
        }
    }

    private static void ApplyClockElementFont(
        System.Windows.Controls.TextBlock element,
        string? familyName,
        bool hasUserCustomFont,
        int defaultWeightOpenType,
        bool allowUiFallback)
    {
        var fallbackWeight = FontWeight.FromOpenTypeWeight(defaultWeightOpenType);
        if (string.IsNullOrWhiteSpace(familyName))
        {
            element.ClearValue(System.Windows.Controls.TextBlock.FontFamilyProperty);
            element.FontWeight = fallbackWeight;
            return;
        }

        var resolved = InstalledFontCatalog.Resolve(familyName);
        element.FontFamily = allowUiFallback
            ? InstalledFontCatalog.CreateWithUiFallback(resolved)
            : InstalledFontCatalog.Create(resolved);
        element.FontWeight = hasUserCustomFont
            ? InstalledFontCatalog.WeightOf(resolved, fallbackWeight)
            : fallbackWeight;
    }

    private static void SetClockGridCell(UIElement element, int row, int rowSpan, int column, int columnSpan)
    {
        Grid.SetRow(element, row);
        Grid.SetRowSpan(element, rowSpan);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, columnSpan);
    }

    private Brush GetComponentTextBrush(DesktopComponentState component) =>
        AccessibilityThemeManager.IsHighContrastEnabled
            ? SystemColors.WindowTextBrush
            : _usesLegacyAppearance
                ? WidgetTextBrush
                : CreateBrush(component.Appearance.TextColor, 1d);

    private Brush GetComponentSecondaryTextBrush(
        DesktopComponentState component,
        double renderedBackgroundOpacity) =>
        AccessibilityThemeManager.IsHighContrastEnabled
            ? SystemColors.WindowTextBrush
            : _usesLegacyAppearance
                ? WidgetSecondaryTextBrush
                : CreateBrush(
                    component.Appearance.TextColor,
                    ColorContrastRules.ResolveSecondaryTextAlpha(renderedBackgroundOpacity));

    private static SolidColorBrush CreateComponentBackgroundBrush(
        DesktopComponentState component) =>
        CreateBrush(
            component.Appearance.BackgroundColor,
            component.Appearance.BackgroundOpacity);

    private static SolidColorBrush CreateBrush(string colorValue, double opacity)
    {
        var color = (Color)ColorConverter.ConvertFromString(colorValue)!;
        color.A = (byte)Math.Round(Math.Clamp(opacity, 0d, 1d) * byte.MaxValue);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Thickness GetCardPadding(
        DesktopInformationDensity density,
        bool weather) => density switch
        {
            DesktopInformationDensity.Comfortable => weather
                ? new Thickness(14, 10, 14, 10)
                : new Thickness(14, 11, 14, 11),
            DesktopInformationDensity.Compact => weather
                ? new Thickness(9, 5, 9, 5)
                : new Thickness(10, 6, 10, 6),
            _ => weather
                ? new Thickness(12, 7, 12, 7)
                : new Thickness(12, 9, 12, 9)
        };

    /// <summary>
    /// The battery card keeps its own tighter padding: a ring row reads as a strip, so it needs
    /// less breathing room than a text card and stays compact on the desktop.
    /// </summary>
    private static Thickness GetPeripheralBatteryPadding(DesktopInformationDensity density) => density switch
    {
        DesktopInformationDensity.Comfortable => new Thickness(4, 6, 4, 6),
        DesktopInformationDensity.Compact => new Thickness(4, 4, 4, 4),
        _ => new Thickness(4, 6, 4, 6)
    };

    private static void ApplyTextBrush(DependencyObject root, Brush primaryBrush, Brush secondaryBrush)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            switch (child)
            {
                case System.Windows.Controls.TextBlock { Tag: "Accent" }:
                    break;
                case System.Windows.Controls.TextBlock { Tag: "Secondary" } secondaryBlock:
                    secondaryBlock.Foreground = secondaryBrush;
                    break;
                case System.Windows.Controls.TextBlock textBlock:
                    textBlock.Foreground = primaryBrush;
                    break;
                case System.Windows.Controls.Control control:
                    control.Foreground = primaryBrush;
                    break;
                case System.Windows.Shapes.Path path:
                    path.Stroke = primaryBrush;
                    break;
            }
            ApplyTextBrush(child, primaryBrush, secondaryBrush);
        }
    }

    protected override void OnLockChanged(bool locked)
    {
        State.IsLocked = locked;
        if (_componentKind == DesktopComponentKind.AudioVisualizer && BodySurface is not null)
        {
            ApplySpectrumHitSurface();
        }
    }

    public void CaptureState()
    {
        if (_componentKind is { } kind)
        {
            var component = _experience.GetComponent(kind);
            CopyPlacementTo(component.Placement);
            component.CornerRadius = WidgetCornerRadius;
        }
        else
        {
            CopyPlacementTo(State.Placement);
            State.CornerRadius = WidgetCornerRadius;
        }
    }

    private void OnSampled(PerformanceSnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded)
            {
                return;
            }
            // A single-component card only refreshes what it shows; isolated TimeDate/Greeting/Weather
            // cards do not subscribe to 1 Hz sampling and refresh on minute-aligned ticks instead.
            if (_componentKind is null)
            {
                UpdateClock(force: false);
            }
            if (_componentKind is null or DesktopComponentKind.Performance)
            {
                UpdatePerformance(snapshot);
            }
            if (_componentKind is null)
            {
                MaybeRefreshWeather(false);
            }
        });
    }

    private void OnAmbientTick(object? sender, EventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }
        if (_componentKind is DesktopComponentKind.TimeDate or DesktopComponentKind.Greeting
            || (_componentKind is null && !_sampler.IsRunning))
        {
            UpdateClock(force: false);
        }
        if (_componentKind == DesktopComponentKind.Weather
            || (_componentKind is null && !_sampler.IsRunning))
        {
            MaybeRefreshWeather(false);
        }
        if (ShowsPeripheralBattery)
        {
            _requestPeripheralBatteryRefresh?.Invoke();
            UpdatePeripheralBatteryView(ReadPeripheralBatterySnapshot());
        }
        ArmAmbientTimer();
    }

    private void ArmAmbientTimer()
    {
        var now = DateTime.Now;
        var nowOffset = DateTimeOffset.Now;
        var delayMs = Math.Clamp(60_000d - ((now.Second * 1000) + now.Millisecond) + 50d, 250d, 60_050d);
        if ((_componentKind is null or DesktopComponentKind.Weather)
            && State.HasWeatherLocation
            && !_weatherInFlight
            && _weather.NextRetryAt is { } retryAt
            && retryAt > nowOffset)
        {
            var retryMs = Math.Clamp((retryAt - nowOffset).TotalMilliseconds + 100d, 1000d, 60_050d);
            delayMs = Math.Min(delayMs, retryMs);
        }
        _ambientTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _ambientTimer.Start();
    }

    private void OnSystemTimeChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            if (_componentKind is null or DesktopComponentKind.TimeDate or DesktopComponentKind.Greeting)
            {
                UpdateClock();
            }
            ArmAmbientTimer();
        });

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            if (_componentKind is null or DesktopComponentKind.TimeDate or DesktopComponentKind.Greeting)
            {
                UpdateClock();
            }
            if (_componentKind is null or DesktopComponentKind.Weather)
            {
                MaybeRefreshWeather(false);
            }
            ArmAmbientTimer();
        });
    }

    private void UpdateClock(bool force = true)
    {
        var now = DateTime.Now;
        var minuteKey = now.Ticks / TimeSpan.TicksPerMinute;
        if (!force && minuteKey == _lastClockMinuteKey)
        {
            return;
        }
        _lastClockMinuteKey = minuteKey;
        var showTimeDate = (_experience?.GetComponent(DesktopComponentKind.TimeDate).IsVisible ?? true)
            && (_componentKind is null or DesktopComponentKind.TimeDate);
        var parts = ClockLayoutRules.FormatClockParts(
            now,
            State.ClockLayout,
            State.Use24HourClock,
            State.ShowDate,
            State.ShowLunarDate);

        TimeText.Text = parts.TimeText;
        TimeText.Visibility = showTimeDate ? Visibility.Visible : Visibility.Collapsed;

        var showPeriod = showTimeDate && !string.IsNullOrEmpty(parts.PeriodText);
        TimePeriodText.Text = parts.PeriodText ?? string.Empty;
        TimePeriodText.Visibility = showPeriod ? Visibility.Visible : Visibility.Collapsed;

        var showDateText = showTimeDate && State.ShowDate && !string.IsNullOrEmpty(parts.DateText);
        DateText.Text = parts.DateText;
        DateText.Visibility = showDateText ? Visibility.Visible : Visibility.Collapsed;

        TimePeriodText.Margin = showPeriod && showDateText
            ? System.Windows.Controls.DockPanel.GetDock(TimePeriodText) == System.Windows.Controls.Dock.Left
                ? new Thickness(0d, 0d, 8d, 0d)
                : new Thickness(0d, 0d, 0d, 4d)
            : new Thickness(0d);
        DateMetaPanel.Visibility = showPeriod || showDateText
            ? Visibility.Visible
            : Visibility.Collapsed;

        GreetingText.Text = GreetingService.BuildGreeting(now, State.GreetingName, State.ShowTimeOfDayGreeting);
    }

    // 数值直接更新，不使用任何动画，天然遵守系统“减少动画”偏好；
    // CPU、RAM、上传、下载常驻可见，不以悬停为可见条件。
    private void UpdatePerformance(PerformanceSnapshot snapshot)
    {
        CpuValueText.Text = PerformanceSamplingRules.FormatPercent(snapshot.CpuPercent);
        RamValueText.Text = PerformanceSamplingRules.FormatPercent(snapshot.MemoryPercent);
        CpuBarScale.ScaleX = PerformanceSamplingRules.ClampPercent(snapshot.CpuPercent) / 100d;
        RamBarScale.ScaleX = PerformanceSamplingRules.ClampPercent(snapshot.MemoryPercent) / 100d;
        UploadValueText.Text = PerformanceSamplingRules.FormatRate(snapshot.UploadBytesPerSecond);
        DownloadValueText.Text = PerformanceSamplingRules.FormatRate(snapshot.DownloadBytesPerSecond);
    }

    /// <summary>Whether this window currently paints the peripheral battery card.</summary>
    private bool ShowsPeripheralBattery =>
        _peripheralBattery is not null
        && (_componentKind is null or DesktopComponentKind.PeripheralBattery)
        && (_experience?.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible ?? true);

    /// <summary>For the host: only these windows need a repaint when the reading changes.</summary>
    internal bool ShowsPeripheralBatteryCard =>
        ShowsPeripheralBattery && PeripheralBatteryCard?.Visibility == Visibility.Visible;

    private PeripheralBatterySnapshot ReadPeripheralBatterySnapshot() =>
        _peripheralBattery?.Invoke() ?? PeripheralBatterySnapshot.NotConfigured;

    private void UpdatePeripheralBatteryView(PeripheralBatterySnapshot snapshot)
    {
        _peripheralBatterySnapshot = snapshot;
        PeripheralBatteryUpdatedText.Text = snapshot.UpdatedAt is { } updatedAt
            ? updatedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture)
            : string.Empty;
        var status = PeripheralBatteryStatusTextFor(snapshot);
        PeripheralBatteryStatusText.Text = status;
        PeripheralBatteryStatusText.Visibility = status.Length == 0
            ? Visibility.Collapsed
            : Visibility.Visible;
        UpdatePeripheralBatteryRows();
    }

    /// <summary>Repaints the card from the latest cached reading; the host calls this after a refresh.</summary>
    public void RefreshPeripheralBatteryCard() => UpdatePeripheralBatteryView(ReadPeripheralBatterySnapshot());

    private static string PeripheralBatteryStatusTextFor(PeripheralBatterySnapshot snapshot)
    {
        if (snapshot.Devices.Count > 0)
        {
            return snapshot.Status == PeripheralBatteryStatus.Stale && !string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                ? snapshot.ErrorMessage
                : string.Empty;
        }

        return snapshot.Status switch
        {
            PeripheralBatteryStatus.SourceUnavailable or PeripheralBatteryStatus.NotConfigured =>
                string.IsNullOrWhiteSpace(snapshot.ErrorMessage) ? "暂不可用" : snapshot.ErrorMessage,
            PeripheralBatteryStatus.Stale => "显示上次数据",
            _ => "未检测到已连接的外设"
        };
    }

    private void UpdatePeripheralBatteryRows()
    {
        if (PeripheralBatteryList is null)
        {
            return;
        }

        PeripheralBatteryList.Children.Clear();
        _peripheralBatteryItems.Clear();
        _peripheralBatteryPage = Math.Max(_peripheralBatteryPage, 0);

        var snapshot = _peripheralBatterySnapshot;
        if (snapshot is null)
        {
            LayoutPeripheralBatteryPage();
            return;
        }

        var component = _experience?.GetComponent(DesktopComponentKind.PeripheralBattery);
        var primaryBrush = component is null ? WidgetTextBrush : GetComponentTextBrush(component);
        var secondaryBrush = component is null
            ? WidgetSecondaryTextBrush
            : GetComponentSecondaryTextBrush(component, WidgetAppearance.BackgroundOpacity);
        var scale = _componentKind == DesktopComponentKind.PeripheralBattery
            ? _peripheralBatteryFitScale
            : Math.Clamp(_peripheralBatteryRowFontSize / 13d, 0.85d, 1.6d);
        _peripheralBatteryItemExtent = PeripheralBatteryItemWidth * scale;

        foreach (var device in snapshot.Devices)
        {
            _peripheralBatteryItems.Add(
                BuildPeripheralBatteryItem(device, scale, primaryBrush, secondaryBrush));
        }

        LayoutPeripheralBatteryPage();
        SnapPeripheralBatteryWidth();
    }

    /// <summary>
    /// Shows as many whole items as the card is wide. A partly visible ring would read like a
    /// rendering glitch, so instead of clipping the row the cards page by whole items.
    /// </summary>
    private void LayoutPeripheralBatteryPage()
    {
        if (PeripheralBatteryList is null || PeripheralBatteryPager is null) return;

        var count = _peripheralBatteryItems.Count;
        var available = PeripheralBatteryPager.ActualWidth;
        var extent = _peripheralBatteryItemExtent <= 0d ? PeripheralBatteryItemWidth : _peripheralBatteryItemExtent;

        var perPage = available <= 0d ? count : Math.Max(1, (int)Math.Floor(available / extent));
        var overflow = count > perPage;
        if (overflow && available > 0d)
        {
            perPage = Math.Max(1, (int)Math.Floor(Math.Max(available - (PeripheralBatteryArrowWidth * 2d), extent) / extent));
        }

        var pages = Math.Max(1, (int)Math.Ceiling(count / (double)perPage));
        _peripheralBatteryPage = Math.Clamp(_peripheralBatteryPage, 0, pages - 1);

        PeripheralBatteryList.Children.Clear();
        for (var index = _peripheralBatteryPage * perPage; index < Math.Min(count, (_peripheralBatteryPage + 1) * perPage); index++)
        {
            PeripheralBatteryList.Children.Add(_peripheralBatteryItems[index]);
        }

        var paged = count > perPage;
        PeripheralBatteryPrevButton.Visibility = paged && _peripheralBatteryPage > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        PeripheralBatteryNextButton.Visibility = paged && _peripheralBatteryPage < pages - 1
            ? Visibility.Visible
            : Visibility.Collapsed;
        PeripheralBatteryList.HorizontalAlignment = HorizontalAlignment.Center;
    }

    /// <summary>One peripheral: a battery ring with the percentage inside, kind icon and name below.</summary>
    private static FrameworkElement BuildPeripheralBatteryItem(
        PeripheralDevice device,
        double scale,
        Brush primaryBrush,
        Brush secondaryBrush)
    {
        const double RingThickness = 4.5d;

        var size = DesktopExperienceRules.PeripheralBatteryRingSize * scale;
        var thickness = RingThickness * scale;
        var percent = device.Percent;

        var ring = new Grid
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = Brushes.Transparent
        };

        ring.Children.Add(new Ellipse
        {
            Width = size,
            Height = size,
            Stroke = secondaryBrush,
            StrokeThickness = thickness,
            Opacity = 0.35
        });

        if (percent >= 0)
        {
            if (percent >= 100)
            {
                ring.Children.Add(new Ellipse
                {
                    Width = size,
                    Height = size,
                    Stroke = primaryBrush,
                    StrokeThickness = thickness
                });
            }
            else if (percent > 0)
            {
                ring.Children.Add(new Path
                {
                    Data = RingArcGeometry(size, thickness, percent),
                    Stroke = primaryBrush,
                    StrokeThickness = thickness,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                });
            }
        }

        var percentText = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            FontSize = 11d * scale,
            FontWeight = FontWeights.SemiBold,
            Foreground = primaryBrush,
            Text = percent < 0 ? "--" : percent.ToString(CultureInfo.InvariantCulture)
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(
            percentText, FontNumeralAlignment.Tabular);
        ring.Children.Add(percentText);

        var label = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0d, 2.5d * scale, 0d, 0d)
        };
        label.Children.Add(new TextBlock
        {
            Text = PeripheralBatteryKindGlyph(device.Kind),
            FontFamily = StatusGlyphFont,
            FontSize = 9.5d * scale,
            Foreground = secondaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        label.Children.Add(new TextBlock
        {
            Text = ShortPeripheralName(device.Name),
            FontSize = 9.5d * scale,
            Margin = new Thickness(3d * scale, 0d, 0d, 0d),
            Foreground = secondaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        var item = new StackPanel
        {
            // Scale the whole slot, not just the 3 DIP side gaps: otherwise the ring outgrows its
            // own column once the card is enlarged and gets clipped left and right.
            Width = (PeripheralBatteryItemWidth - 6d) * scale,
            Margin = new Thickness(3d * scale, 0d, 3d * scale, 0d),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        item.Children.Add(ring);
        item.Children.Add(label);

        var kindText = PeripheralBatteryKindText(device.Kind);
        item.ToolTip = percent < 0
            ? $"{device.Name}（{kindText}）电量未知"
            : device.Charging
                ? $"{device.Name}（{kindText}）{percent}% 充电中"
                : $"{device.Name}（{kindText}）{percent}%";
        AutomationProperties.SetName(item, item.ToolTip as string);
        return item;
    }

    /// <summary>Starts at twelve o'clock and sweeps clockwise, leaving a gap at the top.</summary>
    private static Geometry RingArcGeometry(double size, double thickness, double percent)
    {
        var radius = (size - thickness) / 2d;
        var center = size / 2d;
        // Stop short of a full turn by at least three stroke widths of arc: two round caps that
        // meet read as a plain closed circle, and the gap is what tells the ring's ends apart at
        // any card size. The gap is expressed as an angle so it stays proportional to the radius.
        var sweep = 360d * Math.Clamp(percent, 0d, 100d) / 100d;
        var circle = 2d * Math.PI * radius;
        var minGapDegrees = circle <= 0d ? 0d : Math.Min(45d, thickness * 3d / circle * 360d);
        sweep = Math.Min(sweep, 360d - minGapDegrees);
        var start = PointOnCircle(center, radius, -90d);
        var end = PointOnCircle(center, radius, -90d + sweep);

        var figure = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(radius, radius),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = sweep > 180d
        });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        return geometry;
    }

    private static Point PointOnCircle(double center, double radius, double degrees)
    {
        var radians = degrees * Math.PI / 180d;
        return new Point(center + (radius * Math.Cos(radians)), center + (radius * Math.Sin(radians)));
    }

    /// <summary>Cards are narrow, so a long name keeps three characters and points at the tooltip.</summary>
    private static string ShortPeripheralName(string name) =>
        name.Length <= 3 ? name : string.Concat(name.AsSpan(0, 3), "…");

    private void PeripheralBatteryPager_SizeChanged(object sender, SizeChangedEventArgs e) =>
        LayoutPeripheralBatteryPage();

    /// <summary>
    /// In its own window the battery card owns the whole surface, so the rings are sized from the
    /// frame instead of a fixed diameter: a bigger card draws bigger rings and labels (no blank
    /// margins), a smaller one keeps them whole. Inside the combined card the row keeps the plain
    /// font-scale sizing, since its neighbours decide how much height is left.
    /// </summary>
    private void PeripheralBatteryCard_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ApplyPeripheralBatteryFit();

    private void ApplyPeripheralBatteryFit()
    {
        if (_applyingPeripheralFit || _componentKind != DesktopComponentKind.PeripheralBattery)
        {
            return;
        }

        _applyingPeripheralFit = true;
        try
        {
            var fit = MeasurePeripheralBatteryFitScale();
            if (Math.Abs(fit - _peripheralBatteryFitScale) < 0.02d)
            {
                return;
            }

            _peripheralBatteryFitScale = fit;
            UpdatePeripheralBatteryRows();
        }
        finally
        {
            _applyingPeripheralFit = false;
        }
    }

    private double MeasurePeripheralBatteryFitScale()
    {
        var hostWidth = BodySurface?.ActualWidth ?? 0d;
        var hostHeight = BodySurface?.ActualHeight ?? 0d;
        if (hostWidth <= 1d || hostHeight <= 1d)
        {
            return _peripheralBatteryFitScale;
        }

        var padding = GetPeripheralBatteryPadding(_peripheralBatteryDensity);
        var headerHeight = PeripheralBatteryHeaderRow?.Visibility == Visibility.Visible
            ? PeripheralBatteryHeaderRow.ActualHeight
            : 0d;
        // Outer margin (2+2), the gap above the ring row and the header row all eat into the space
        // the rings may use; whatever is left decides their diameter. Width is handled separately
        // (the frame is snapped to the content), so it never shrinks the rings here.
        var availableHeight = hostHeight - 4d - padding.Top - padding.Bottom - headerHeight - 2d;
        if (availableHeight <= 1d)
        {
            return _peripheralBatteryFitScale;
        }

        var unitHeight = DesktopExperienceRules.PeripheralBatteryRingSize + 15d;
        return Math.Clamp(availableHeight / unitHeight, 0.85d, 3.4d);
    }

    /// <summary>
    /// With a single device the rings already fill the height, so any leftover width is pure blank
    /// space on the left and right. Snapping the frame to the measured row removes it; with several
    /// devices the user's width still decides how many share a page.
    /// </summary>
    private void SnapPeripheralBatteryWidth()
    {
        if (_componentKind != DesktopComponentKind.PeripheralBattery)
        {
            return;
        }

        if ((_peripheralBatterySnapshot?.Devices.Count ?? 0) != 1)
        {
            return;
        }

        var padding = GetPeripheralBatteryPadding(_peripheralBatteryDensity);
        var target = Math.Ceiling(
            _peripheralBatteryItemExtent + 4d + padding.Left + padding.Right + 1d);
        if (Math.Abs(MinWidth - target) > 0.5d)
        {
            MinWidth = target;
        }
        if (Math.Abs(Width - target) > 3d)
        {
            Width = target;
        }
    }

    private void PeripheralBatteryPrev_Click(object sender, RoutedEventArgs e)
    {
        _peripheralBatteryPage = Math.Max(_peripheralBatteryPage - 1, 0);
        LayoutPeripheralBatteryPage();
    }

    private void PeripheralBatteryNext_Click(object sender, RoutedEventArgs e)
    {
        _peripheralBatteryPage++;
        LayoutPeripheralBatteryPage();
    }

    private static string PeripheralBatteryKindGlyph(PeripheralDeviceKind kind) => kind switch
    {
        PeripheralDeviceKind.Mouse => "\uE962",
        PeripheralDeviceKind.Headset => "\uE95B",
        PeripheralDeviceKind.Keyboard => "\uE765",
        PeripheralDeviceKind.Gamepad => "\uE7FC",
        PeripheralDeviceKind.Phone => "\uE694",
        _ => "\uE996"
    };

    private static string PeripheralBatteryKindText(PeripheralDeviceKind kind) => kind switch
    {
        PeripheralDeviceKind.Mouse => "鼠标",
        PeripheralDeviceKind.Headset => "耳机",
        PeripheralDeviceKind.Keyboard => "键盘",
        PeripheralDeviceKind.Gamepad => "手柄",
        PeripheralDeviceKind.Phone => "手机",
        _ => "外设"
    };

    private void PeripheralBatteryRefresh_Click(object sender, RoutedEventArgs e)
    {
        _requestPeripheralBatteryRefresh?.Invoke();
        UpdatePeripheralBatteryView(ReadPeripheralBatterySnapshot());
    }

    public void RefreshConfiguredValues(bool refreshWeather)
    {
        UpdateClock();
        if (!refreshWeather ||
            (_componentKind is not null and not DesktopComponentKind.Weather))
        {
            return;
        }

        _lastWeatherSuccess = null;
        UpdateWeatherView(new WeatherSnapshot(
            State.HasWeatherLocation ? WeatherStatus.Failed : WeatherStatus.NoCity,
            State.WeatherCity.Trim(), null, null, null, null, "", false, null,
            State.HasWeatherLocation ? "等待首次更新" : null));
        MaybeRefreshWeather(true);
    }

    /// <summary>
    /// Ensures a secondary-monitor weather card triggers its initial automatic refresh even when
    /// the shared performance sampler is already running on another monitor; reuses cached
    /// <see cref="WeatherService"/> data within <see cref="WeatherService.SuccessRefreshInterval"/>.
    /// </summary>
    internal void RefreshWeatherIfNeeded()
    {
        if (_componentKind is null or DesktopComponentKind.Weather)
        {
            MaybeRefreshWeather(false);
        }
    }

    private void WeatherRefresh_Click(object sender, RoutedEventArgs e) => MaybeRefreshWeather(true);

    private void MaybeRefreshWeather(bool manual)
    {
        if (!State.HasWeatherLocation)
        {
            UpdateWeatherView(new WeatherSnapshot(
                WeatherStatus.NoCity, "", null, null, null, null, "", false, null, null));
            return;
        }
        if (_weatherInFlight)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        if (!_weather.ShouldAttemptRefresh(
                now,
                State.WeatherCity,
                State.WeatherLatitude!.Value,
                State.WeatherLongitude!.Value))
        {
            SetWeatherStatusText(_weather.NextRetryAt is { } retryAt
                ? $"上次刷新失败，{retryAt.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture)} 后重试"
                : "上次刷新失败，稍后重试");
            return;
        }
        // 只有成功后才等满刷新间隔；失败后的重试时机由服务的退避决定。
        if (!manual)
        {
            if (!_weather.IsAutomaticRefreshDue(
                    now,
                    State.WeatherCity,
                    State.WeatherLatitude!.Value,
                    State.WeatherLongitude!.Value)
                && _weather.GetLastSnapshot(
                    State.WeatherCity,
                    State.WeatherLatitude!.Value,
                    State.WeatherLongitude!.Value) is { } sharedSnapshot)
            {
                if (sharedSnapshot.Status == WeatherStatus.Fresh)
                {
                    _lastWeatherSuccess = sharedSnapshot.UpdatedAt ?? now;
                }
                UpdateWeatherView(sharedSnapshot);
                return;
            }
            if (_lastWeatherSuccess is { } last &&
                now - last < WeatherService.SuccessRefreshInterval)
            {
                return;
            }
        }

        _weatherInFlight = true;
        SetWeatherStatusText("更新中…");
        _ = RefreshWeatherAsync(manual);
    }

    // 网络请求在线程池上完成，UI 线程只负责展示结果。
    private async Task RefreshWeatherAsync(bool manual)
    {
        var requestedCity = State.WeatherCity;
        var requestedLatitude = State.WeatherLatitude!.Value;
        var requestedLongitude = State.WeatherLongitude!.Value;
        WeatherSnapshot snapshot;
        try
        {
            snapshot = await _weather.RefreshAsync(
                    requestedCity,
                    requestedLatitude,
                    requestedLongitude,
                    forceRefresh: manual,
                    currentTime: DateTimeOffset.Now)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            snapshot = new WeatherSnapshot(
                WeatherStatus.Failed, requestedCity.Trim(),
                null, null, null, null, "", false, null,
                $"刷新异常：{exception.GetType().Name}");
        }

        _ = Dispatcher.InvokeAsync(() =>
        {
            _weatherInFlight = false;
            if (!IsLoaded)
            {
                return;
            }

            var locationIsCurrent =
                string.Equals(State.WeatherCity, requestedCity, StringComparison.Ordinal) &&
                State.WeatherLatitude == requestedLatitude &&
                State.WeatherLongitude == requestedLongitude;
            if (locationIsCurrent)
            {
                if (snapshot.Status == WeatherStatus.Fresh)
                {
                    _lastWeatherSuccess = DateTimeOffset.Now;
                }
                UpdateWeatherView(snapshot);
            }
            else
            {
                MaybeRefreshWeather(true);
            }
        });
    }

    private void UpdateWeatherView(WeatherSnapshot snapshot)
    {
        if (snapshot.Status == WeatherStatus.NoCity)
        {
            WeatherCityText.Text = "未设置城市";
            WeatherTempText.Text = "--";
            WeatherIconPath.Data = Geometry.Parse(WeatherIconRules.GetPathData(WeatherIconKind.Unset));
            WeatherConditionText.Text = "";
            WeatherHighText.Text = "";
            WeatherLowText.Text = "";
            WeatherHumidityText.Text = "";
            WeatherDetailsPanel.Visibility = Visibility.Collapsed;
            WeatherUpdatedText.Text = "";
            SetWeatherStatusText("");
            return;
        }

        WeatherDetailsPanel.Visibility = Visibility.Visible;

        // "黑河 · 黑龙江 · 中国" reads as just "黑河"; the full place is in the tooltip.
        WeatherCityText.Text = WeatherSnapshot.CompactLocation(snapshot.City);
        WeatherCityText.ToolTip = snapshot.City;
        WeatherTempText.Text = snapshot.TemperatureCelsius is { } temperature
            ? $"{temperature:0.#}°"
            : "--";
        WeatherIconPath.Data = Geometry.Parse(WeatherIconRules.GetPathData(snapshot.Condition));
        WeatherConditionText.Text = snapshot.Condition;
        var high = snapshot.DailyHighCelsius is { } h ? $"{h:0.#}°" : "--";
        var low = snapshot.DailyLowCelsius is { } l ? $"{l:0.#}°" : "--";
        var humidity = snapshot.HumidityPercent is { } value ? $"{value}%" : "--";
        WeatherHighText.Text = $"最高 {high}";
        WeatherLowText.Text = $"最低 {low}";
        WeatherHumidityText.Text = $"湿度 {humidity}";
        WeatherUpdatedText.Text = snapshot.UpdatedAt is { } updatedAt
            ? $"更新于 {updatedAt.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture)}"
            : "";
        SetWeatherStatusText(snapshot.Status switch
        {
            WeatherStatus.Fresh => "",
            WeatherStatus.CachedFallback => $"刷新失败（{snapshot.ErrorMessage}），显示缓存数据",
            WeatherStatus.Failed => $"刷新失败：{snapshot.ErrorMessage}",
            _ => ""
        });
    }

    private void SetWeatherStatusText(string text)
    {
        WeatherStatusText.Text = text;
        WeatherStatusText.Visibility = string.IsNullOrEmpty(text)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }
}






