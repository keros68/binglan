using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using BingLan.App.Services;
using BingLan.Core.Models;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using SystemColors = System.Windows.SystemColors;

namespace BingLan.App.Windows;

/// <summary>
/// Standalone optional desktop card providing Countdown, Pomodoro, and Repeating Reminders.
/// Zero resources are allocated while the card is disabled; when visible, a single adaptive timer
/// ticks only while countdown/pomodoro/reminders/alerts are active and stops on hide or close.
/// </summary>
public partial class FocusWidgetWindow : WidgetWindowBase
{
    private const int BreathingFrameRate = 20;
    private const double StaticAlertGlowOpacity = 0.85d;
    private const int MaxCachedInkPalettes = 24;

    private sealed record FocusButtonInkPalette(
        Brush TabActiveBackground,
        Brush TabActiveBorder,
        Brush PrimaryBackground,
        Brush PrimaryBorder,
        Brush SecondaryBackground,
        Brush SecondaryBorder);

    private static readonly Dictionary<Color, FocusButtonInkPalette> InkPaletteCache = [];

    private static readonly DropShadowEffect PrimaryButtonShadow = CreateFrozenShadow(7d, 1.5d, 0.22d);
    private static readonly DropShadowEffect SecondaryButtonShadow = CreateFrozenShadow(5d, 1d, 0.14d);
    private static readonly SineEase BreathingEase = CreateFrozenEase();

    private readonly FocusAssistantState _focus;
    private readonly Action<FocusWidgetWindow>? _onStateMutated;
    private readonly Button[] _modeTabs;
    private readonly Button[] _actionButtons;
    private readonly FrameworkElement[] _breathingElements;

    private DesktopComponentState? _component;
    private Brush _primaryTextBrush = Brushes.White;
    private Brush _secondaryTextBrush = Brushes.Gray;
    private Color _primaryInkColor = Colors.White;

    private bool _alertActive;
    private DateTimeOffset _alertStartedAt = DateTimeOffset.MinValue;
    private bool _isBreathing;

    private bool _editingTask;
    private bool _editingLength;
    private bool _taskEditHadFocus;
    private bool _lengthEditHadFocus;

    private double _fontScale = 1d;
    private double _ringStroke = 5d;
    private string _dialText = string.Empty;
    private double _ringPercent = double.NaN;
    private bool? _hintAlerting;
    // One line under the pomodoro dial explaining a click that changed nothing, e.g. a skipped
    // focus that is deliberately left out of the day's count. It clears on the next real action.
    private string _pomodoroHint = string.Empty;
    private PomodoroPhase? _pomodoroHintPhase;

    private double _layoutWidth;
    private double _layoutHeight;
    private double _layoutFontScale;
    private bool _layoutRepeatShown;
    private bool _applyingLayout;
    private bool _compact;
    private double _buttonGap = 8d;

    /// <summary>When 恢复 was pressed; the next click on the same button must not become a check-in.</summary>
    private DateTimeOffset _reminderResumedAt = DateTimeOffset.MinValue;

    private (bool RepeatShown, bool TertiaryShown, bool Compact, double Gap)? _appliedButtonPlacement;
    private (FocusCardMode Mode, Color Ink)? _appliedButtonLook;
    private Color? _appliedGlowColor;
    private FocusCardMode? _appliedEditableMode;

    /// <summary>Raised when the user clicks or interacts with the card to silence an active alert.</summary>
    internal event Action? FocusAlertAcknowledged;

    /// <summary>Raised when inline task/length editing starts or finishes so the shared timer updates.</summary>
    internal event Action? FocusEditingChanged;

    /// <summary>Raised when card occlusion changes so any temporary alert elevation drops immediately.</summary>
    internal event Action<bool>? FocusOcclusionChanged;

    /// <summary>Raised when the card loads, shows, hides, or closes so the shared runtime syncs.</summary>
    internal event Action? FocusVisibilityOrLifecycleChanged;

    internal bool IsInlineEditing => _editingTask || _editingLength;

    public DesktopComponentKind ComponentKind => DesktopComponentKind.FocusAssistant;

    protected override bool AcceptsLegacyFileDrops => false;

    public FocusWidgetWindow(
        FocusAssistantState focus,
        Action<FocusWidgetWindow>? onStateMutated = null)
    {
        ArgumentNullException.ThrowIfNull(focus);
        _focus = focus;
        _onStateMutated = onStateMutated;

        InitializeComponent();

        _modeTabs = [FocusCountdownTab, FocusPomodoroTab, FocusReminderTab];
        _actionButtons = [FocusPrimaryButton, FocusSecondaryButton, FocusTertiaryButton, FocusRepeatButton];
        _breathingElements = [FocusAlertGlow, FocusDialArc, FocusDialTime, FocusHintText];

        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler(OnCardPointerDown), true);
        Deactivated += OnCardDeactivated;

        FocusAssistantCard.SizeChanged += (_, _) =>
        {
            ApplyFocusLayout();
            UpdateFocusView();
        };

        IsVisibleChanged += OnWindowVisibleChanged;
        Loaded += OnWindowLoaded;
        Closed += OnWindowClosed;

        ApplyStyle(CurrentStyle);
    }

    /// <summary>Applies component visual settings, font, density, and size floor.</summary>
    internal void ApplyComponent(DesktopComponentState component)
    {
        ArgumentNullException.ThrowIfNull(component);
        _component = component;

        if (component.FontFamily is { } fontName)
        {
            FontFamily = InstalledFontCatalog.Create(InstalledFontCatalog.Resolve(fontName));
        }
        else
        {
            ClearValue(FontFamilyProperty);
        }

        Title = DesktopExperienceRules.GetComponentName(DesktopComponentKind.FocusAssistant);
        MinWidth = 240d;
        MinHeight = DesktopExperienceRules.CalculateFocusAssistantMinHeight(component.FontScale, component.Density);

        var rendered = DesktopStyleRules.ResolveRenderedCard(component, CurrentStyle);
        BodySurface.Background = AccessibilityThemeManager.IsHighContrastEnabled
            ? SystemColors.WindowBrush
            : CreateFrozenBrush(rendered.BackgroundColor, rendered.BackgroundOpacity);
        ApplyRenderedSurfaceOverrides(rendered);
        ApplyEffectiveCardShadow(rendered.EffectiveShadow);
        WidgetCornerRadius = component.CornerRadius;

        var (surfaceBorderBrush, surfaceBorderThickness) = ResolveSurfaceBorder(
            rendered.BackgroundColor,
            rendered.BackgroundOpacity);
        Surface.BorderBrush = surfaceBorderBrush;
        Surface.BorderThickness = surfaceBorderThickness;

        ApplyInkBrushes(component, rendered.BackgroundOpacity);

        FocusAssistantCard.Padding = GetCardPadding(component.Density);
        _fontScale = component.FontScale;

        // Force hint brush refresh on theme change.
        _hintAlerting = null;
        UpdateFocusView();
        RefreshMinimumSizeFloor();
    }

    protected override void OnAppearanceRefreshed()
    {
        base.OnAppearanceRefreshed();
        if (_component is { } component)
        {
            ApplyComponent(component);
        }
        else
        {
            UpdateAlertVisual(DateTimeOffset.Now);
        }
    }

    internal override void OnOcclusionChanged(bool occluded)
    {
        base.OnOcclusionChanged(occluded);
        if (occluded)
        {
            StopBreathing(clearStaticGlow: false);
            FocusOcclusionChanged?.Invoke(true);
        }
        else if (IsVisible && !IsClosingOrClosed)
        {
            UpdateAlertVisual(DateTimeOffset.Now);
            FocusOcclusionChanged?.Invoke(false);
        }
    }

    /// <summary>
    /// Repaints the card from the coordinator's single shared focus state and alert status.
    /// </summary>
    internal void RenderSharedState(bool alertActive, DateTimeOffset alertStartedAt, DateTimeOffset now)
    {
        if (IsClosingOrClosed)
        {
            return;
        }

        _alertActive = alertActive;
        _alertStartedAt = alertStartedAt;
        UpdateFocusView(now);
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (IsVisible)
        {
            UpdateFocusView();
        }
        FocusVisibilityOrLifecycleChanged?.Invoke();
    }

    private void OnWindowVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true)
        {
            StopBreathing(clearStaticGlow: true);
        }
        else if (IsLoaded && !IsClosingOrClosed)
        {
            UpdateFocusView();
        }

        FocusVisibilityOrLifecycleChanged?.Invoke();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        StopBreathing(clearStaticGlow: true);
        FocusVisibilityOrLifecycleChanged?.Invoke();
    }

    private void AcknowledgeAlert()
    {
        if (FocusAlertAcknowledged is { } handler)
        {
            handler();
            return;
        }

        if (!_alertActive)
        {
            return;
        }
        _alertActive = false;
        UpdateAlertVisual(DateTimeOffset.Now);
    }

    private void UpdateFocusView() => UpdateFocusView(DateTimeOffset.Now);

    private void UpdateFocusView(DateTimeOffset now)
    {
        UpdateAlertVisual(now);

        var mode = _focus.Mode;
        FocusAssistantTitleText.Text = "计时";
        FocusCountdownTab.Opacity = mode == FocusCardMode.Countdown ? 1d : 0.55d;
        FocusPomodoroTab.Opacity = mode == FocusCardMode.Pomodoro ? 1d : 0.55d;
        FocusReminderTab.Opacity = mode == FocusCardMode.Reminder ? 1d : 0.55d;
        FocusReminderPager.Visibility = Visibility.Collapsed;

        FocusRepeatButton.Visibility = CanRepeat(_focus, now) ? Visibility.Visible : Visibility.Collapsed;

        // A plain countdown has no third action, so the slot leaves the row entirely. On a reminder
        // it stays even while paused: pressing it again is how the user reaches the three-press
        // "close this reminder?" question, so hiding it would make that path unreachable.
        FocusTertiaryButton.Visibility = mode == FocusCardMode.Countdown
            && FocusRepeatButton.Visibility != Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;

        ApplyFocusLayout();
        ApplyFocusButtonPlacement();
        UpdateEditableAffordances(mode);

        switch (mode)
        {
            case FocusCardMode.Countdown:
                UpdateCountdownView(now);
                break;
            case FocusCardMode.Pomodoro:
                UpdatePomodoroView(now);
                break;
            default:
                UpdateReminderView(now);
                break;
        }

        ApplyButtonLook();
    }

    private void UpdateAlertVisual(DateTimeOffset now)
    {
        var alerting = _alertActive;
        var withinWindow = alerting && (now - _alertStartedAt < FocusAssistantRules.AlertBreathDuration);
        var glowOn = withinWindow && _focus.AlertGlow;
        var shouldAnimate = glowOn
            && CardMotionAnimator.IsAnimationEnabled
            && IsVisible
            && !IsClosingOrClosed
            && !IsOccludedByExpandedBox;

        // A parked reminder asks to be started rather than reporting a due time, so the hint line
        // says what the click is for.
        var startPrompt = alerting
            && _focus.Mode == FocusCardMode.Reminder
            && FocusAssistantRules.ActiveReminder(_focus) is { AwaitingStart: true, Paused: false };
        // One line, two sources: the alert outranks the pomodoro's "this press booked nothing" note,
        // which is only shown while nothing is alerting. Deciding both here keeps the hint from
        // sticking around after an alert has already cleared it.
        if (_pomodoroHintPhase is { } hinted && hinted != _focus.Phase)
        {
            _pomodoroHint = string.Empty;
            _pomodoroHintPhase = null;
        }
        var note = _focus.Mode == FocusCardMode.Pomodoro ? _pomodoroHint : string.Empty;
        SetText(FocusHintText, alerting ? (startPrompt ? "该开始了" : "时间到") : note);
        if (_hintAlerting != alerting)
        {
            _hintAlerting = alerting;
            FocusHintText.FontWeight = alerting ? FontWeights.SemiBold : FontWeights.Normal;
            FocusHintText.Foreground = alerting ? _primaryTextBrush : _secondaryTextBrush;
            FocusDialArc.StrokeThickness = _ringStroke + (alerting ? 2d : 0d);
            _ringPercent = double.NaN;
        }

        if (shouldAnimate)
        {
            StartBreathing();
        }
        else
        {
            StopBreathing(clearStaticGlow: !glowOn);
        }
    }

    private void StartBreathing()
    {
        if (_isBreathing)
        {
            return;
        }
        _isBreathing = true;

        var duration = new Duration(TimeSpan.FromMilliseconds(1100d));
        var rim = new DoubleAnimation(0d, 1d, duration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = BreathingEase
        };
        Timeline.SetDesiredFrameRate(rim, BreathingFrameRate);
        FocusAlertGlow.BeginAnimation(OpacityProperty, rim);

        var fade = new DoubleAnimation(0.62d, 1d, duration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = BreathingEase
        };
        Timeline.SetDesiredFrameRate(fade, BreathingFrameRate);
        FocusDialArc.BeginAnimation(OpacityProperty, fade);
        FocusDialTime.BeginAnimation(OpacityProperty, fade);
        FocusHintText.BeginAnimation(OpacityProperty, fade);

        var grow = new DoubleAnimation(1d, 1.05d, duration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = BreathingEase
        };
        Timeline.SetDesiredFrameRate(grow, BreathingFrameRate);
        FocusDialScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        FocusDialScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    private void StopBreathing(bool clearStaticGlow)
    {
        if (_isBreathing)
        {
            _isBreathing = false;
            foreach (var element in _breathingElements)
            {
                element.BeginAnimation(OpacityProperty, null);
            }
            FocusDialScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            FocusDialScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            FocusDialScale.ScaleX = 1d;
            FocusDialScale.ScaleY = 1d;
            FocusDialArc.Opacity = 1d;
            FocusDialTime.Opacity = 1d;
            FocusHintText.Opacity = 1d;
        }

        // In reduced-motion mode, keep a calm static rim while alerting; otherwise clear to 0.
        var targetGlowOpacity = clearStaticGlow ? 0d : StaticAlertGlowOpacity;
        if (Math.Abs(FocusAlertGlow.Opacity - targetGlowOpacity) > 0.001d)
        {
            FocusAlertGlow.Opacity = targetGlowOpacity;
        }
    }

    private static bool CanRepeat(FocusAssistantState focus, DateTimeOffset now) => focus.Mode switch
    {
        // A plain countdown has no loop: when it ends, 重置 is the way to go again, so the extra
        // 再次 button would only repeat it.
        FocusCardMode.Countdown => false,
        FocusCardMode.Pomodoro => focus.Phase != PomodoroPhase.Focus
            || (!focus.PhaseRunning
                && FocusAssistantRules.PhaseRemaining(focus, now)
                < FocusAssistantRules.PhaseSeconds(focus, PomodoroPhase.Focus)),
        FocusCardMode.Reminder => FocusAssistantRules.ActiveReminder(focus) is { } reminder
            && !reminder.Paused
            && FocusAssistantRules.IsReminderExhausted(reminder),
        _ => false
    };

    private void UpdateEditableAffordances(FocusCardMode mode)
    {
        if (_appliedEditableMode == mode)
        {
            return;
        }
        _appliedEditableMode = mode;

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

    private void SetFocusRing(double percent)
    {
        var rounded = Math.Round(percent * 2d) / 2d;
        if (rounded == _ringPercent)
        {
            return;
        }
        _ringPercent = rounded;
        FocusDialArc.Data = rounded > 0.2d
            ? RingArcGeometry(FocusDial.Width, FocusDialArc.StrokeThickness, rounded)
            : null;
    }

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

    private static void SetText(TextBlock block, string value)
    {
        if (!string.Equals(block.Text, value, StringComparison.Ordinal))
        {
            block.Text = value;
        }
    }

    private static void SetContent(ContentControl control, string value)
    {
        if (control.Content is not string current || !string.Equals(current, value, StringComparison.Ordinal))
        {
            control.Content = value;
        }
    }

    /// <summary>
    /// The "<c>未打卡 21:05 · </c>" lead that a firing still waiting for its check-in puts in front of
    /// the status line. Same text in both the used-up and the running branch, so it lives here.
    /// </summary>
    private static string PendingTag(FocusReminder? item) =>
        item?.PendingAt is { } pendingAt ? $"未打卡 {pendingAt:HH:mm} · " : string.Empty;

    private void ApplyDialFont(double ring)
    {
        var width = ring > 0d ? ring : 96d;
        var dialFont = Math.Clamp(width * 0.26d, 14d, 52d);
        var length = Math.Max(1, _dialText.Length);
        if (length > 5)
        {
            dialFont = Math.Max(12d, dialFont * 5d / length);
        }
        FocusDialTime.FontSize = dialFont;
        FocusDialTimeEditor.FontSize = dialFont;
    }

    private void UpdateCountdownView(DateTimeOffset now)
    {
        var remaining = FocusAssistantRules.CountdownRemaining(_focus, now);
        var total = Math.Max(1, _focus.CountdownSeconds);
        SetDialText(FocusAssistantRules.FormatClock(remaining));
        SetFocusRing(100d * FocusAssistantRules.Progress(remaining, total));

        SetContent(FocusPrimaryText, string.IsNullOrWhiteSpace(_focus.CountdownTaskName)
            ? "未命名倒计时"
            : _focus.CountdownTaskName.Trim());
        SetText(FocusSecondaryText, _focus.CountdownRunning
            ? "进行中 · 点击暂停"
            : remaining <= 0
                ? "已结束"
                : remaining >= _focus.CountdownSeconds ? "未开始" : "已暂停");
        var primary = _focus.CountdownRunning ? "暂停" : "开始";
        SetActionButtons(primary, "重置", secondaryName: "重置");
    }

    /// <summary>
    /// Writes the three action slots once: the visible Content and the UIA Name a screen reader
    /// hears. Keeping them in one place stops a tab from announcing another tab's button.
    /// </summary>
    private void SetActionButtons(string primary, string secondary, string? tertiary = null, string? secondaryName = null)
    {
        SetContent(FocusPrimaryButton, primary);
        SetContent(FocusSecondaryButton, secondary);
        AutomationProperties.SetName(FocusPrimaryButton, primary);
        AutomationProperties.SetName(FocusSecondaryButton, secondaryName ?? secondary);
        if (tertiary is null)
        {
            return;
        }
        SetContent(FocusTertiaryButton, tertiary);
        AutomationProperties.SetName(FocusTertiaryButton, tertiary);
    }

    private void UpdatePomodoroView(DateTimeOffset now)
    {
        var remaining = FocusAssistantRules.PhaseRemaining(_focus, now);
        var total = Math.Max(1, FocusAssistantRules.PhaseSeconds(_focus, _focus.Phase));
        SetDialText(FocusAssistantRules.FormatClock(remaining));
        SetFocusRing(100d * FocusAssistantRules.Progress(remaining, total));

        var name = string.IsNullOrWhiteSpace(_focus.TaskName) ? "未命名专注" : _focus.TaskName.Trim();
        SetContent(FocusPrimaryText, $"{FocusAssistantRules.PhaseName(_focus.Phase)} · {name}");
        // Only a focus phase that ran to its end counts, so the line reports finished rounds instead
        // of "which round is this": 跳过 and 重置 leave the numbers alone on purpose, and a label
        // that never moves has to say why.
        var done = Math.Min(_focus.CompletedInCycle, _focus.LongBreakEvery);
        var rounds = $"已完成 {done}/{_focus.LongBreakEvery} 轮";
        SetText(FocusSecondaryText, _compact
            ? rounds
            : rounds + $" · 今日 {_focus.TodayPomodoros} 个 · {_focus.TodayFocusMinutes} 分钟");
        var primary = _focus.PhaseRunning ? "暂停" : "开始";
        SetActionButtons(primary, "重置本轮", "跳过");
    }

    private void UpdateReminderView(DateTimeOffset now)
    {
        var item = FocusAssistantRules.ActiveReminder(_focus);
        var intervalSeconds = Math.Max(1, (item?.IntervalMinutes ?? 45) * 60);
        var exhausted = item is not null && FocusAssistantRules.IsReminderExhausted(item);
        // A reminder cycle longer than a day carries its counts across midnights, so the card has to
        // say which day of the cycle it is on and stop promising "明天继续" at the end of it. Whether
        // there is such a cycle is the shown reminder's own call, not the list's.
        var cycleDays = item is null
            ? FocusAssistantRules.MinReminderCycleDays
            : FocusAssistantRules.ReminderCycleLength(item);
        var crossDay = cycleDays > FocusAssistantRules.MinReminderCycleDays;
        // Parked after a night in the quiet window (or on a fresh day): nothing runs until the card
        // is clicked, so the dial says so instead of showing a countdown nobody started.
        var awaiting = item?.AwaitingStart == true && !exhausted;
        var pending = PendingTag(item);
        var remaining = item?.NextAt is { } due && !item.Paused
            ? Math.Max(0, (int)Math.Ceiling((due - now).TotalSeconds))
            : 0;
        SetDialText(item is null || item.Paused
            ? "暂停"
            : exhausted
                ? "完成"
                : awaiting
                    ? "待开始"
                    : item.NextAt is null
                        ? "--:--"
                        : FocusAssistantRules.FormatClock(remaining));
        SetFocusRing(item is null || item.Paused || item.NextAt is null
            ? 0d
            : 100d * FocusAssistantRules.Progress(remaining, intervalSeconds));

        SetContent(FocusPrimaryText, item?.Name ?? "提醒");
        var many = _focus.Reminders.Count > 1;
        FocusReminderPager.Visibility = many ? Visibility.Visible : Visibility.Collapsed;
        SetText(FocusReminderIndexText, many
            ? $"{Math.Clamp(_focus.ActiveReminderIndex, 0, _focus.Reminders.Count - 1) + 1}/{_focus.Reminders.Count}"
            : string.Empty);
        string secondary;
        if (item is null)
        {
            secondary = "在设置里添加提醒";
        }
        else if (item.Paused)
        {
            secondary = $"已暂停 · 每 {item.IntervalMinutes} 分钟";
        }
        else if (exhausted)
        {
            // The last firing of the day still hangs in the air while the loop is used up, so the
            // pending stamp has to be shown here too; otherwise "明天继续" would hide a reminder
            // that is still waiting for its check-in.
            secondary = _compact
                ? pending + (crossDay ? "本周期结束再继续" : "明天继续")
                : pending + (crossDay
                    ? $"本周期已提醒 {item.RepeatTimes} 次 · 打卡 {item.TodayCount} 次 · 周期结束再继续"
                    : $"今日已提醒 {item.RepeatTimes} 次 · 打卡 {item.TodayCount} 次 · 明天继续");
        }
        else if (awaiting)
        {
            secondary = _compact
                ? $"待开始 · 每 {item.IntervalMinutes} 分钟"
                : $"点开始后每 {item.IntervalMinutes} 分钟提醒";
        }
        else
        {
            var next = item.NextAt is { } nextAt
                ? $"下次 {nextAt:HH:mm}"
                : $"每 {item.IntervalMinutes} 分钟";
            // A firing still waiting for its check-in stays on screen, so a reminder that went off
            // while the card was covered does not read as a silent blip. The check-in total rides
            // along as well: otherwise an early check-in moves the clock but leaves the line
            // looking untouched.
            var counts = item.RepeatTimes > 0
                ? $"提醒 {item.FiredToday}/{item.RepeatTimes} · 打卡 {item.TodayCount}"
                : $"打卡 {item.TodayCount} 次";
            // Inside a multi-day cycle the same counters keep running across midnight, so the line
            // leads with the day the cycle is on instead of pretending this is today's tally.
            var cycleTag = crossDay ? $"第 {item.CycleDayIndex}/{cycleDays} 天 · " : string.Empty;
            secondary = _compact ? pending + next : pending + cycleTag + next + " · " + counts;
        }
        SetText(FocusSecondaryText, secondary);
        // A paused loop is brought back by the main button, so it says what the click will do.
        var paused = item?.Paused == true;
        var primaryLabel = paused ? "恢复" : awaiting ? "开始" : "打卡";
        SetActionButtons(primaryLabel, "撤销", "暂停", secondaryName: "撤销打卡");
    }

    private void ApplyInkBrushes(DesktopComponentState component, double renderedBackgroundOpacity)
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            _primaryTextBrush = SystemColors.WindowTextBrush;
            _secondaryTextBrush = SystemColors.WindowTextBrush;
            _primaryInkColor = SystemColors.WindowTextColor;
        }
        else
        {
            var primary = CreateFrozenBrush(component.Appearance.TextColor, 1d);
            var secondary = CreateFrozenBrush(
                component.Appearance.TextColor,
                ColorContrastRules.ResolveSecondaryTextAlpha(renderedBackgroundOpacity));
            _primaryTextBrush = primary;
            _secondaryTextBrush = secondary;
            _primaryInkColor = primary.Color;
        }

        FocusAssistantTitleText.Foreground = _primaryTextBrush;
        SettingsButton.Foreground = _primaryTextBrush;
        FocusDialTrack.Stroke = _secondaryTextBrush;
        FocusDialArc.Stroke = _primaryTextBrush;
        FocusDialTime.Foreground = _primaryTextBrush;
        FocusDialTimeEditor.Foreground = _primaryTextBrush;
        FocusDialTimeEditor.BorderBrush = _primaryTextBrush;
        FocusPrimaryText.Foreground = _primaryTextBrush;
        FocusTaskInlineEditor.Foreground = _primaryTextBrush;
        FocusTaskInlineEditor.BorderBrush = _primaryTextBrush;
        FocusTaskEditHint.Foreground = _secondaryTextBrush;
        FocusReminderPrev.Foreground = _secondaryTextBrush;
        FocusReminderIndexText.Foreground = _secondaryTextBrush;
        FocusReminderNext.Foreground = _secondaryTextBrush;
        FocusSecondaryText.Foreground = _secondaryTextBrush;
        FocusHintText.Foreground = _alertActive ? _primaryTextBrush : _secondaryTextBrush;

        foreach (var tab in _modeTabs)
        {
            tab.Foreground = _primaryTextBrush;
        }
        foreach (var button in _actionButtons)
        {
            button.Foreground = _primaryTextBrush;
        }
    }

    private void ApplyButtonLook()
    {
        if (_primaryInkColor.A == 0)
        {
            return;
        }

        ApplyAlertGlowColor(FocusAlertPalette.Resolve(_focus.AlertGlowColor));

        var look = (_focus.Mode, _primaryInkColor);
        if (_appliedButtonLook == look)
        {
            return;
        }
        _appliedButtonLook = look;

        var palette = GetOrCreateInkPalette(_primaryInkColor);

        void StyleTab(Button tab, bool active, Thickness margin)
        {
            tab.Background = active ? palette.TabActiveBackground : Brushes.Transparent;
            tab.BorderBrush = active ? palette.TabActiveBorder : Brushes.Transparent;
            tab.BorderThickness = active ? new Thickness(1d) : new Thickness(0d);
            tab.Padding = active ? new Thickness(8d, 0d, 8d, 0d) : new Thickness(5d, 0d, 5d, 0d);
            tab.Margin = margin;
        }

        StyleTab(FocusCountdownTab, _focus.Mode == FocusCardMode.Countdown, new Thickness(0d));
        StyleTab(FocusPomodoroTab, _focus.Mode == FocusCardMode.Pomodoro, new Thickness(2d, 0d, 0d, 0d));
        StyleTab(FocusReminderTab, _focus.Mode == FocusCardMode.Reminder, new Thickness(2d, 0d, 0d, 0d));

        FocusPrimaryButton.Background = palette.PrimaryBackground;
        FocusPrimaryButton.BorderBrush = palette.PrimaryBorder;
        FocusPrimaryButton.BorderThickness = new Thickness(1d);
        FocusPrimaryButton.Effect = PrimaryButtonShadow;
        FocusPrimaryButton.FontWeight = FontWeights.SemiBold;

        for (var i = 1; i < _actionButtons.Length; i++)
        {
            var button = _actionButtons[i];
            button.Background = palette.SecondaryBackground;
            button.BorderBrush = palette.SecondaryBorder;
            button.BorderThickness = new Thickness(1d);
            button.Effect = SecondaryButtonShadow;
        }
    }

    private void ApplyAlertGlowColor(Color color)
    {
        if (_appliedGlowColor == color)
        {
            return;
        }
        _appliedGlowColor = color;
        var brushes = FocusAlertPalette.GetGlowBrushes(color);
        FocusAlertGlow.Background = brushes.Background;
        FocusAlertGlow.BorderBrush = brushes.Border;
    }

    private static FocusButtonInkPalette GetOrCreateInkPalette(Color color)
    {
        if (InkPaletteCache.TryGetValue(color, out var cached))
        {
            return cached;
        }
        if (InkPaletteCache.Count >= MaxCachedInkPalettes)
        {
            InkPaletteCache.Clear();
        }

        var palette = new FocusButtonInkPalette(
            TabActiveBackground: CreateFrozenGradient(color, 0.18d),
            TabActiveBorder: CreateFrozenAlphaBrush(color, 0.28d),
            PrimaryBackground: CreateFrozenGradient(color, 0.26d),
            PrimaryBorder: CreateFrozenAlphaBrush(color, 0.42d),
            SecondaryBackground: CreateFrozenGradient(color, 0.14d),
            SecondaryBorder: CreateFrozenAlphaBrush(color, 0.24d));
        InkPaletteCache[color] = palette;
        return palette;
    }

    private void ApplyFocusButtonPlacement()
    {
        var repeatShown = FocusRepeatButton.Visibility == Visibility.Visible;
        // The third slot disappears on a plain countdown and on a paused reminder, so its column
        // has to go with it — otherwise the two remaining buttons sit beside an empty gap.
        var tertiaryShown = FocusTertiaryButton.Visibility == Visibility.Visible;
        var key = (repeatShown, tertiaryShown, _compact, _buttonGap);
        if (_appliedButtonPlacement == key)
        {
            return;
        }
        _appliedButtonPlacement = key;

        var gap = _buttonGap;
        for (var i = 0; i < _actionButtons.Length; i++)
        {
            Grid.SetColumn(_actionButtons[i], i);
            Grid.SetRow(_actionButtons[i], 0);
            Grid.SetColumnSpan(_actionButtons[i], 1);
            _actionButtons[i].Margin = new Thickness(0d);
        }

        FocusButtonCol2.Width = tertiaryShown ? new GridLength(1d, GridUnitType.Star) : new GridLength(0d);

        if (!repeatShown)
        {
            FocusButtonCol3.Width = new GridLength(0d);
            FocusButtonRow1.Height = new GridLength(0d);
            FocusSecondaryButton.Margin = new Thickness(gap, 0d, 0d, 0d);
            FocusTertiaryButton.Margin = new Thickness(gap, 0d, 0d, 0d);
            return;
        }

        FocusButtonCol3.Width = new GridLength(1d, GridUnitType.Star);
        if (_compact)
        {
            FocusButtonRow1.Height = GridLength.Auto;
            foreach (var button in _actionButtons)
            {
                Grid.SetColumnSpan(button, 2);
            }
            Grid.SetColumn(FocusSecondaryButton, 2);
            Grid.SetColumn(FocusTertiaryButton, 0);
            Grid.SetRow(FocusTertiaryButton, 1);
            Grid.SetColumn(FocusRepeatButton, 2);
            Grid.SetRow(FocusRepeatButton, 1);
            FocusSecondaryButton.Margin = new Thickness(gap, 0d, 0d, 0d);
            FocusTertiaryButton.Margin = new Thickness(0d, gap, 0d, 0d);
            FocusRepeatButton.Margin = new Thickness(gap, gap, 0d, 0d);
            return;
        }

        FocusButtonRow1.Height = new GridLength(0d);
        FocusSecondaryButton.Margin = new Thickness(gap, 0d, 0d, 0d);
        FocusTertiaryButton.Margin = new Thickness(gap, 0d, 0d, 0d);
        FocusRepeatButton.Margin = new Thickness(gap, 0d, 0d, 0d);
    }

    private void ApplyFocusLayout()
    {
        if (_applyingLayout)
        {
            return;
        }
        var card = FocusAssistantCard;
        var width = card.ActualWidth - card.Padding.Left - card.Padding.Right;
        var height = card.ActualHeight - card.Padding.Top - card.Padding.Bottom;
        if (width <= 1d || height <= 1d)
        {
            return;
        }

        var fontScale = Math.Clamp(_fontScale, 0.85d, 1.3d);
        var repeatShown = FocusRepeatButton.Visibility == Visibility.Visible;
        if (Math.Abs(width - _layoutWidth) < 0.5d
            && Math.Abs(height - _layoutHeight) < 0.5d
            && Math.Abs(fontScale - _layoutFontScale) < 0.01d
            && repeatShown == _layoutRepeatShown)
        {
            return;
        }

        _applyingLayout = true;
        try
        {
            var scale = Math.Clamp(Math.Min(width / 304d, height / 178d), 0.78d, 2.3d) * fontScale;
            var typeScale = Math.Clamp(Math.Min(width / 294d, height / 172d), 0.84d, 2.4d) * fontScale;
            _compact = width < 300d;

            var caption = Math.Clamp(13.5d * typeScale, 11.5d, 24d);
            var body = Math.Clamp(16.5d * typeScale, 13.5d, 30d);
            var subhead = Math.Clamp(18.5d * typeScale, 15d, 35d);
            var tabHeight = Math.Clamp(24d * typeScale, 20d, 38d);
            var buttonHeight = Math.Clamp(31d * typeScale, 26d, 50d);
            var fourButtons = repeatShown && !_compact;
            var buttonPadding = fourButtons
                ? Math.Clamp(5d * scale, 3d, 12d)
                : Math.Clamp(12d * scale, 6d, 26d);
            var buttonGap = Math.Clamp(8d * scale, 4d, 16d);

            FocusAssistantTitleText.FontSize = subhead;

            var tabSide = Math.Clamp(6d * scale, 4d, 12d);
            foreach (var tab in _modeTabs)
            {
                tab.FontSize = caption;
                tab.Height = tabHeight;
                tab.Padding = new Thickness(tabSide, 0d, tabSide, 0d);
            }

            foreach (var button in _actionButtons)
            {
                button.FontSize = caption;
                button.Height = buttonHeight;
                button.Padding = new Thickness(buttonPadding, 0d, buttonPadding, 0d);
                button.MinWidth = fourButtons ? 0d : Math.Clamp(58d * scale, 44d, 120d);
            }
            _buttonGap = buttonGap;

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

            var buttonRows = repeatShown && _compact ? 2 : 1;
            var buttonBlock = (buttonHeight * buttonRows) + (buttonGap * (buttonRows - 1));
            var ring = Math.Clamp(
                Math.Min(width * (_compact ? 0.38d : 0.44d), height - tabHeight - buttonBlock - (18d * scale)),
                48d,
                340d);
            _ringStroke = Math.Clamp(5d * scale, 4d, 10d);
            FocusDial.Width = ring;
            FocusDial.Height = ring;
            FocusDialTrack.Width = ring;
            FocusDialTrack.Height = ring;
            FocusDialTrack.StrokeThickness = _ringStroke;
            FocusDialArc.StrokeThickness = _ringStroke + (_alertActive ? 2d : 0d);
            _ringPercent = double.NaN;

            ApplyDialFont(ring);
            FocusDialTimeEditor.Width = Math.Max(60d, ring * 0.8d);

            _layoutWidth = width;
            _layoutHeight = height;
            _layoutFontScale = fontScale;
            _layoutRepeatShown = repeatShown;
        }
        finally
        {
            _applyingLayout = false;
        }
    }

    // ---- Card actions ----

    private void FocusMode_Click(object sender, RoutedEventArgs e)
    {
        AcknowledgeAlert();
        _pomodoroHint = string.Empty;
        _pomodoroHintPhase = null;
        EndTaskEdit(commit: true);
        EndLengthEdit(commit: false);
        _focus.Mode = ReferenceEquals(sender, FocusPomodoroTab)
            ? FocusCardMode.Pomodoro
            : ReferenceEquals(sender, FocusReminderTab)
                ? FocusCardMode.Reminder
                : FocusCardMode.Countdown;
        CommitFocusChange();
    }

    private void FocusPrimary_Click(object sender, RoutedEventArgs e)
    {
        AcknowledgeAlert();
        _pomodoroHint = string.Empty;
        var now = DateTimeOffset.Now;
        switch (_focus.Mode)
        {
            case FocusCardMode.Countdown:
                if (_focus.CountdownRunning)
                {
                    FocusAssistantRules.PauseCountdown(_focus, now);
                }
                else
                {
                    if (_focus.CountdownRemainingSeconds <= 0)
                    {
                        _focus.CountdownRemainingSeconds = Math.Max(1, _focus.CountdownSeconds);
                    }
                    FocusAssistantRules.StartCountdown(_focus, now);
                }
                break;
            case FocusCardMode.Pomodoro:
                if (_focus.PhaseRunning)
                {
                    FocusAssistantRules.PausePhase(_focus, now);
                }
                else
                {
                    FocusAssistantRules.StartPhase(_focus, now);
                }
                break;
            default:
                if (FocusAssistantRules.ActiveReminder(_focus) is { } current)
                {
                    if (current.Paused)
                    {
                        // A paused loop comes back through this same button.
                        _reminderResumedAt = now;
                        FocusAssistantRules.ToggleReminder(_focus, current, now, paused: false);
                    }
                    else if (current.AwaitingStart && !FocusAssistantRules.IsReminderExhausted(current))
                    {
                        FocusAssistantRules.StartReminder(_focus, current, now);
                    }
                    else
                    {
                        // 恢复 turns the same button into 打卡, so a held-down or double click would
                        // otherwise log a check-in the user never asked for.
                        if (now - _reminderResumedAt < TimeSpan.FromMilliseconds(450)) break;
                        FocusAssistantRules.CheckIn(_focus, current, now);
                    }
                }
                break;
        }
        CommitFocusChange();
    }

    private void FocusSecondary_Click(object sender, RoutedEventArgs e)
    {
        AcknowledgeAlert();
        _pomodoroHint = string.Empty;
        var now = DateTimeOffset.Now;
        switch (_focus.Mode)
        {
            case FocusCardMode.Countdown:
                FocusAssistantRules.ResetCountdown(_focus);
                break;
            case FocusCardMode.Pomodoro:
                FocusAssistantRules.ResetPhase(_focus);
                break;
            default:
                if (FocusAssistantRules.ActiveReminder(_focus) is { } current)
                {
                    if (FocusAssistantRules.UndoCheckIn(_focus, current, now))
                    {
                        // Three undos in a row reads as "this reminder is wrong", not as one more
                        // correction, so the card offers to start it over instead of silently
                        // peeling another row off.
                        var restart = FocusRestartPromptWindow.Ask(
                            this,
                            current.Name,
                            "从头开始提醒？",
                            $"「{current.Name}」已经连续按了 {FocusAssistantRules.UndoStreakBeforeRestartPrompt} 次撤销，看起来这一轮不太对。",
                            "从头开始：清零今天的次数，从现在起重新计时",
                            "只撤销这次：打卡数减一，其他都不动",
                            "从头开始",
                            "只撤销这次");
                        if (restart)
                        {
                            FocusAssistantRules.RestartFromScratch(_focus, current, now);
                        }
                        else
                        {
                            current.UndoStreak = 0;
                        }
                    }
                }
                break;
        }
        CommitFocusChange();
    }

    private void FocusTertiary_Click(object sender, RoutedEventArgs e)
    {
        AcknowledgeAlert();
        _pomodoroHint = string.Empty;
        var now = DateTimeOffset.Now;
        switch (_focus.Mode)
        {
            case FocusCardMode.Countdown:
                // A plain countdown has no third action; the slot is hidden in UpdateFocusView.
                break;
            case FocusCardMode.Pomodoro:
                var skippedFocus = _focus.Phase == PomodoroPhase.Focus;
                FocusAssistantRules.SkipPhase(_focus);
                // A skipped focus books nothing, so the counters stay put by design; say it out
                // loud instead of leaving the user staring at numbers that never move.
                _pomodoroHint = skippedFocus ? "已跳过这一次，不计入轮次" : string.Empty;
                _pomodoroHintPhase = skippedFocus ? _focus.Phase : null;
                break;
            default:
                if (FocusAssistantRules.ActiveReminder(_focus) is not { } current) break;
                // The button only ever pauses: 恢复 on the main button is the way back, so pressing
                // 暂停 again is a repeat that the card counts instead of a hidden toggle.
                if (FocusAssistantRules.ToggleReminder(_focus, current, now, paused: true))
                {
                    // Three presses in a row without resuming is read as "stop this reminder", so
                    // the card asks before parking it for the rest of the day.
                    var close = FocusRestartPromptWindow.Ask(
                        this,
                        current.Name,
                        "关闭这次提醒？",
                        $"「{current.Name}」已经连续按了 {FocusAssistantRules.PauseStreakBeforeClosePrompt} 次暂停，要把它关掉吗？",
                        "关闭提醒：今天不再响，点「开始」才重新计时",
                        "不关闭：只是暂停，点「恢复」继续",
                        "关闭提醒",
                        "不关闭");
                    if (close)
                    {
                        FocusAssistantRules.CloseForToday(_focus, current, now);
                    }
                    else
                    {
                        // Staying paused is the ordinary outcome; the press run starts over so the
                        // question does not come back on the very next click.
                        current.PauseStreak = 0;
                    }
                }
                break;
        }
        CommitFocusChange();
    }

    private void FocusRepeat_Click(object sender, RoutedEventArgs e)
    {
        AcknowledgeAlert();
        _pomodoroHint = string.Empty;
        var now = DateTimeOffset.Now;
        if (_focus.Mode == FocusCardMode.Pomodoro)
        {
            FocusAssistantRules.StartFreshFocus(_focus, now);
        }
        else if (FocusAssistantRules.ActiveReminder(_focus) is { } reminder)
        {
            FocusAssistantRules.RestartReminder(_focus, reminder, now);
        }
        else
        {
            return;
        }
        CommitFocusChange();
    }

    private void FocusReminderPrev_Click(object sender, RoutedEventArgs e) => StepReminder(-1);

    private void FocusReminderNext_Click(object sender, RoutedEventArgs e) => StepReminder(1);

    private void StepReminder(int delta)
    {
        if (_focus.Mode != FocusCardMode.Reminder)
        {
            return;
        }
        var count = _focus.Reminders.Count;
        if (count <= 1)
        {
            return;
        }
        AcknowledgeAlert();
        EndTaskEdit(commit: true);
        EndLengthEdit(commit: false);
        _focus.ActiveReminderIndex = ((_focus.ActiveReminderIndex + delta) % count + count) % count;
        CommitFocusChange();
    }

    private void CommitFocusChange()
    {
        UpdateFocusView();
        _onStateMutated?.Invoke(this);
    }

    // ---- Inline editing ----

    private void OnCardPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (_alertActive)
        {
            AcknowledgeAlert();
        }
        if (!_editingTask && !_editingLength)
        {
            return;
        }
        var source = e.OriginalSource as DependencyObject;
        if (_editingTask && IsWithin(source, FocusTaskInlineEditor))
        {
            return;
        }
        if (_editingLength && IsWithin(source, FocusDialTimeEditor))
        {
            return;
        }
        CommitEditors();
    }

    private void OnCardDeactivated(object? sender, EventArgs e) => CommitEditors();

    private void CommitEditors()
    {
        EndTaskEdit(commit: true);
        EndLengthEdit(commit: true);
    }

    internal void CommitEditorsIfFocusLeft()
    {
        if (_editingTask)
        {
            if (FocusTaskInlineEditor.IsKeyboardFocusWithin)
            {
                _taskEditHadFocus = true;
            }
            else if (_taskEditHadFocus)
            {
                EndTaskEdit(commit: true);
            }
        }
        if (_editingLength)
        {
            if (FocusDialTimeEditor.IsKeyboardFocusWithin)
            {
                _lengthEditHadFocus = true;
            }
            else if (_lengthEditHadFocus)
            {
                EndLengthEdit(commit: true);
            }
        }
    }

    private static bool IsWithin(DependencyObject? node, DependencyObject container)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, container))
            {
                return true;
            }
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    private void FocusPrimaryText_Click(object sender, RoutedEventArgs e)
    {
        if (_focus.Mode == FocusCardMode.Reminder)
        {
            return;
        }
        BeginTaskEdit();
        e.Handled = true;
    }

    private void BeginTaskEdit()
    {
        _editingTask = true;
        _taskEditHadFocus = false;
        FocusTaskInlineEditor.Text = _focus.Mode == FocusCardMode.Countdown
            ? _focus.CountdownTaskName
            : _focus.TaskName;
        FocusPrimaryText.Visibility = Visibility.Collapsed;
        FocusTaskInlineEditor.Visibility = Visibility.Visible;
        FocusTaskEditHint.Visibility = FocusTaskInlineEditor.Text.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        FocusTaskInlineEditor.Focus();
        FocusTaskInlineEditor.SelectAll();
        FocusEditingChanged?.Invoke();
    }

    private void FocusTaskInlineEditor_TextChanged(object sender, TextChangedEventArgs e) =>
        FocusTaskEditHint.Visibility = FocusTaskInlineEditor.Text.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void EndTaskEdit(bool commit)
    {
        if (!_editingTask)
        {
            return;
        }
        _editingTask = false;
        if (commit)
        {
            var name = FocusTaskInlineEditor.Text.Trim();
            if (_focus.Mode == FocusCardMode.Countdown)
            {
                _focus.CountdownTaskName = name;
            }
            else
            {
                _focus.TaskName = name;
            }
            _onStateMutated?.Invoke(this);
        }
        FocusTaskInlineEditor.Visibility = Visibility.Collapsed;
        FocusTaskEditHint.Visibility = Visibility.Collapsed;
        FocusPrimaryText.Visibility = Visibility.Visible;
        UpdateFocusView();
        FocusEditingChanged?.Invoke();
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

    private void FocusDialTime_Click(object sender, RoutedEventArgs e)
    {
        if (_focus.Mode != FocusCardMode.Countdown)
        {
            return;
        }
        BeginLengthEdit();
        e.Handled = true;
    }

    private void BeginLengthEdit()
    {
        _editingLength = true;
        _lengthEditHadFocus = false;
        FocusDialTimeEditor.Text = FocusAssistantRules.FormatCountdownLength(_focus.CountdownSeconds);
        FocusDialTime.Visibility = Visibility.Collapsed;
        FocusDialTimeEditor.Visibility = Visibility.Visible;
        FocusDialTimeEditor.Focus();
        FocusDialTimeEditor.SelectAll();
        FocusEditingChanged?.Invoke();
    }

    private void EndLengthEdit(bool commit)
    {
        if (!_editingLength)
        {
            return;
        }
        _editingLength = false;
        if (commit && FocusAssistantRules.TryParseCountdownLength(FocusDialTimeEditor.Text, out var seconds))
        {
            _focus.CountdownSeconds = seconds;
            _focus.CountdownRemainingSeconds = seconds;
            _focus.CountdownRunning = false;
            _focus.CountdownEndsAt = null;
            _onStateMutated?.Invoke(this);
        }
        FocusDialTimeEditor.Visibility = Visibility.Collapsed;
        FocusDialTime.Visibility = Visibility.Visible;
        UpdateFocusView();
        FocusEditingChanged?.Invoke();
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

    // ---- Frozen graphics helpers ----

    private static Thickness GetCardPadding(DesktopInformationDensity density) => density switch
    {
        DesktopInformationDensity.Comfortable => new Thickness(14d, 11d, 14d, 11d),
        DesktopInformationDensity.Compact => new Thickness(9d, 6d, 9d, 6d),
        _ => new Thickness(12d, 9d, 12d, 9d)
    };

    private static SolidColorBrush CreateFrozenBrush(string colorValue, double opacity)
    {
        var color = (Color)ColorConverter.ConvertFromString(colorValue)!;
        color.A = (byte)Math.Round(Math.Clamp(opacity, 0d, 1d) * byte.MaxValue);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush CreateFrozenAlphaBrush(Color color, double alpha)
    {
        var brush = new SolidColorBrush(FocusAlertPalette.WithAlpha(color, alpha));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateFrozenGradient(Color color, double topAlpha)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5d, 0d),
            EndPoint = new Point(0.5d, 1d)
        };
        brush.GradientStops.Add(new GradientStop(FocusAlertPalette.WithAlpha(color, topAlpha), 0d));
        brush.GradientStops.Add(new GradientStop(FocusAlertPalette.WithAlpha(color, topAlpha * 0.35d), 0.55d));
        brush.GradientStops.Add(new GradientStop(FocusAlertPalette.WithAlpha(color, 0.02d), 1d));
        brush.Freeze();
        return brush;
    }

    private static DropShadowEffect CreateFrozenShadow(double blur, double depth, double opacity)
    {
        var shadow = new DropShadowEffect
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

    private static SineEase CreateFrozenEase()
    {
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        ease.Freeze();
        return ease;
    }

    private static Geometry RingArcGeometry(double size, double thickness, double percent)
    {
        var radius = Math.Max(1d, (size - thickness) / 2d);
        var center = size / 2d;
        var sweep = 360d * Math.Clamp(percent, 0d, 100d) / 100d;
        var circle = 2d * Math.PI * radius;
        var minGapDegrees = circle <= 0d ? 0d : Math.Min(45d, (thickness * 3d) / circle * 360d);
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
}
