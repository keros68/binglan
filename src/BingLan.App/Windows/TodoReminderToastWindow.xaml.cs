using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Color = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using SystemColors = System.Windows.SystemColors;

namespace BingLan.App.Windows;

/// <summary>
/// Timed, non-activating corner toast shown when an opted-in to-do or countdown reminder fires.
/// Uses <c>WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW</c> so typing or focus in other applications is
/// never interrupted, and sits inside the owning monitor's work area corner.
/// </summary>
public partial class TodoReminderToastWindow : Window
{
    private const double CornerMarginDip = 14d;
    private const int WmMouseActivate = 0x0021;
    private static readonly nint MaNoActivate = 3;
    private static readonly TimeSpan HoverLeaveGrace = TimeSpan.FromSeconds(5);

    private readonly DispatcherTimer _autoCloseTimer = new();
    private readonly DispatcherTimer _hardLifetimeTimer = new();
    private IReadOnlyList<DueTodoReminder> _reminders = [];
    private MonitorSnapshot? _pendingTargetMonitor;
    private HwndSource? _hwndSource;
    private bool _actionHandled;
    private bool _isClosed;

    public TodoReminderToastWindow()
    {
        InitializeComponent();
        _autoCloseTimer.Interval = TodoReminderRules.AlertDisplayDuration;
        _autoCloseTimer.Tick += OnAutoCloseTick;
        _hardLifetimeTimer.Interval = TodoReminderRules.MaxHoverDisplayDuration;
        _hardLifetimeTimer.Tick += OnAutoCloseTick;
        Loaded += OnToastLoaded;
        Closed += OnToastClosed;
    }

    internal IReadOnlyList<DueTodoReminder> Reminders => _reminders;

    internal event Action<DueTodoReminder>? CompleteRequested;
    internal event Action<IReadOnlyList<DueTodoReminder>>? SnoozeRequested;
    internal event Action<IReadOnlyList<DueTodoReminder>, bool>? Dismissed;

    internal void ShowReminders(
        IReadOnlyList<DueTodoReminder> reminders,
        DesktopStyleState style,
        MonitorSnapshot? targetMonitor)
    {
        if (reminders.Count == 0 || _isClosed)
        {
            return;
        }

        var wasVisible = IsVisible;
        _reminders = reminders.ToArray();
        _pendingTargetMonitor = targetMonitor;
        _actionHandled = false;
        ApplyTheme(style);
        BindContent(_reminders);

        if (!wasVisible)
        {
            Show();
        }
        UpdateLayout();
        PositionInCorner(targetMonitor);
        if (!wasVisible || !IsMouseOver)
        {
            RestartAutoCloseTimer(TodoReminderRules.AlertDisplayDuration);
        }
        RestartHardLifetimeTimer();
        // The toast never takes focus, so screen readers need an explicit announcement.
        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(HeaderText)?
            .RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    internal void DismissSilently()
    {
        _actionHandled = true;
        _autoCloseTimer.Stop();
        _hardLifetimeTimer.Stop();
        if (!_isClosed)
        {
            Close();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0)
        {
            return;
        }

        var exStyle = (long)NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle);
        exStyle |= NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow;
        NativeMethods.SetWindowLongPtr(handle, NativeMethods.GwlExStyle, new nint(exStyle));
        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProc);
        PositionInCorner(_pendingTargetMonitor);
    }

    private static nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmMouseActivate)
        {
            handled = true;
            return MaNoActivate;
        }
        return 0;
    }

    private void OnToastLoaded(object sender, RoutedEventArgs e)
    {
        PositionInCorner(_pendingTargetMonitor);
    }

    private void OnToastClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        _autoCloseTimer.Stop();
        _autoCloseTimer.Tick -= OnAutoCloseTick;
        _hardLifetimeTimer.Stop();
        _hardLifetimeTimer.Tick -= OnAutoCloseTick;
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }

    private void BindContent(IReadOnlyList<DueTodoReminder> reminders)
    {
        var today = DateTime.Today;
        if (reminders.Count == 1)
        {
            var entry = reminders[0];
            var isCountdown = entry.Item.Kind == TodoItemKind.Countdown;
            HeaderText.Text = isCountdown ? "倒数日到期提醒" : "待办到期提醒";
            PrimaryText.Text = string.IsNullOrWhiteSpace(entry.Item.Text)
                ? (isCountdown ? "倒数日已到期" : "待办事项已到期")
                : entry.Item.Text.Trim();
            var prefix = isCountdown ? "目标时间" : "截止时间";
            var originalDeadline = TodoReminderRules.GetOriginalDeadline(entry.Item) ?? entry.TriggerTime;
            var snoozeTag = entry.TriggerTime > originalDeadline ? "（延后提醒）" : string.Empty;
            SecondaryText.Text = $"{prefix}：{originalDeadline:M月d日 HH:mm}{snoozeTag}";
            CompleteButton.Visibility = isCountdown ? Visibility.Collapsed : Visibility.Visible;
            AcknowledgeButton.Content = "知道了";
        }
        else
        {
            var allTodos = reminders.All(entry => entry.Item.Kind == TodoItemKind.Todo);
            var allCountdowns = reminders.All(entry => entry.Item.Kind == TodoItemKind.Countdown);
            HeaderText.Text = allTodos
                ? $"{reminders.Count} 条待办已到期"
                : allCountdowns
                    ? $"{reminders.Count} 条倒数日已到期"
                    : $"{reminders.Count} 条提醒已到期";
            var lines = reminders
                .Take(3)
                .Select(entry =>
                {
                    var title = TodoReminderRules.ToastTitle(entry.Item.Text);
                    var deadline = TodoReminderRules.GetOriginalDeadline(entry.Item) ?? entry.TriggerTime;
                    var stamp = deadline.Date == today
                        ? deadline.ToString("HH:mm")
                        : deadline.ToString("M月d日 HH:mm");
                    return $"· {title}（{stamp}）";
                })
                .ToList();
            if (reminders.Count > 3)
            {
                lines.Add($"以及另外 {reminders.Count - 3} 条…");
            }
            PrimaryText.Text = lines[0];
            SecondaryText.Text = string.Join(Environment.NewLine, lines.Skip(1));
            CompleteButton.Visibility = Visibility.Collapsed;
            AcknowledgeButton.Content = "全部知道了";
        }
        System.Windows.Automation.AutomationProperties.SetName(HeaderText, $"{HeaderText.Text}：{PrimaryText.Text}");
    }

    private void ApplyTheme(DesktopStyleState style)
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            ToastSurface.Background = SystemColors.WindowBrush;
            ToastSurface.BorderBrush = SystemColors.HighlightBrush;
            ToastSurface.Resources["CardInteractiveHoverBrush"] = SystemColors.HighlightBrush;
            ToastSurface.Resources["CardInteractivePressedBrush"] = SystemColors.HighlightBrush;
            HeaderText.Foreground = SystemColors.WindowTextBrush;
            PrimaryText.Foreground = SystemColors.WindowTextBrush;
            SecondaryText.Foreground = SystemColors.WindowTextBrush;
            BellGlyph.Foreground = SystemColors.HighlightBrush;
            CloseButton.Foreground = SystemColors.WindowTextBrush;

            CompleteButton.Background = SystemColors.HighlightBrush;
            CompleteButton.Foreground = SystemColors.HighlightTextBrush;
            CompleteButton.BorderBrush = SystemColors.HighlightBrush;
            CompleteButton.Resources["CardInteractiveHoverBrush"] = SystemColors.HighlightBrush;
            CompleteButton.Resources["CardInteractivePressedBrush"] = SystemColors.HighlightBrush;

            SnoozeButton.Background = SystemColors.ControlBrush;
            SnoozeButton.Foreground = SystemColors.ControlTextBrush;
            SnoozeButton.BorderBrush = SystemColors.WindowTextBrush;

            AcknowledgeButton.Background = SystemColors.ControlBrush;
            AcknowledgeButton.Foreground = SystemColors.ControlTextBrush;
            AcknowledgeButton.BorderBrush = SystemColors.WindowTextBrush;
            return;
        }

        var dark = style.Glass == GlassMode.Dark;
        var accent = new SolidColorBrush(dark ? Color.FromRgb(0x63, 0xB3, 0xFF) : Color.FromRgb(0x2F, 0x73, 0xB8));
        var primaryBtnBg = new SolidColorBrush(dark ? Color.FromRgb(0x1F, 0x6C, 0xC2) : Color.FromRgb(0x25, 0x65, 0xA8));
        var primaryBtnHover = new SolidColorBrush(dark ? Color.FromRgb(0x19, 0x5A, 0xA4) : Color.FromRgb(0x1D, 0x54, 0x8F));
        var primaryBtnPressed = new SolidColorBrush(dark ? Color.FromRgb(0x14, 0x4A, 0x88) : Color.FromRgb(0x16, 0x44, 0x75));
        var surfaceBg = new SolidColorBrush(dark ? Color.FromArgb(0xF2, 0x1A, 0x24, 0x33) : Color.FromArgb(0xF5, 0xF5, 0xFA, 0xFF));
        var border = new SolidColorBrush(dark ? Color.FromArgb(0x70, 0x7A, 0xB8, 0xFF) : Color.FromArgb(0x80, 0x4E, 0x8F, 0xCE));
        var primaryInk = new SolidColorBrush(dark ? Color.FromRgb(0xF2, 0xF7, 0xFF) : Color.FromRgb(0x16, 0x2A, 0x42));
        var mutedInk = new SolidColorBrush(dark ? Color.FromRgb(0xC2, 0xD4, 0xE8) : Color.FromRgb(0x3A, 0x56, 0x73));
        var secondaryBtnBg = new SolidColorBrush(dark ? Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x20, 0x2F, 0x73, 0xB8));
        var secondaryBtnHover = new SolidColorBrush(dark ? Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x34, 0x2F, 0x73, 0xB8));
        var secondaryBtnPressed = new SolidColorBrush(dark ? Color.FromArgb(0x68, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x48, 0x2F, 0x73, 0xB8));
        var secondaryBtnBorder = new SolidColorBrush(dark ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x45, 0x2F, 0x73, 0xB8));

        ToastSurface.Background = surfaceBg;
        ToastSurface.BorderBrush = border;
        ToastSurface.Resources["CardInteractiveHoverBrush"] = secondaryBtnHover;
        ToastSurface.Resources["CardInteractivePressedBrush"] = secondaryBtnPressed;
        BellGlyph.Foreground = accent;
        HeaderText.Foreground = accent;
        PrimaryText.Foreground = primaryInk;
        SecondaryText.Foreground = mutedInk;
        CloseButton.Foreground = mutedInk;

        CompleteButton.Background = primaryBtnBg;
        CompleteButton.Foreground = System.Windows.Media.Brushes.White;
        CompleteButton.BorderBrush = primaryBtnBg;
        CompleteButton.Resources["CardInteractiveHoverBrush"] = primaryBtnHover;
        CompleteButton.Resources["CardInteractivePressedBrush"] = primaryBtnPressed;

        SnoozeButton.Background = secondaryBtnBg;
        SnoozeButton.Foreground = primaryInk;
        SnoozeButton.BorderBrush = secondaryBtnBorder;

        AcknowledgeButton.Background = secondaryBtnBg;
        AcknowledgeButton.Foreground = primaryInk;
        AcknowledgeButton.BorderBrush = secondaryBtnBorder;
    }

    private void PositionInCorner(MonitorSnapshot? targetMonitor)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != 0 && targetMonitor is { } monitor)
        {
            // Position directly in physical pixels so mixed-DPI secondary monitors never suffer
            // WPF's cross-monitor DIP-to-pixel drift.
            var area = MonitorCatalog.GetLiveWorkingArea(monitor);
            var scale = Math.Max(0.5d, monitor.Dpi / 96d);
            var widthPx = (int)Math.Ceiling((ActualWidth > 0 ? ActualWidth : Width) * scale);
            var heightPx = (int)Math.Ceiling((ActualHeight > 0 ? ActualHeight : 140d) * scale);
            var marginPx = (int)Math.Round(CornerMarginDip * scale);
            var leftPx = Math.Max(area.Left + marginPx, area.Left + area.Width - widthPx - marginPx);
            var topPx = Math.Max(area.Top + marginPx, area.Top + area.Height - heightPx - marginPx);
            NativeMethods.SetWindowPos(
                handle,
                DockNativeMethods.HwndTopmost,
                leftPx,
                topPx,
                0,
                0,
                NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
            return;
        }

        var workArea = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : 140d;
        Left = Math.Max(workArea.Left + CornerMarginDip, workArea.Right - width - CornerMarginDip);
        Top = Math.Max(workArea.Top + CornerMarginDip, workArea.Bottom - height - CornerMarginDip);
        EnsureTopMostNoActivate();
    }

    private void EnsureTopMostNoActivate()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0)
        {
            return;
        }
        const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
        NativeMethods.SetWindowPos(handle, DockNativeMethods.HwndTopmost, 0, 0, 0, 0, flags);
    }

    private void RestartAutoCloseTimer(TimeSpan interval)
    {
        _autoCloseTimer.Stop();
        _autoCloseTimer.Interval = interval;
        _autoCloseTimer.Start();
    }

    private void RestartHardLifetimeTimer()
    {
        _hardLifetimeTimer.Stop();
        _hardLifetimeTimer.Interval = TodoReminderRules.MaxHoverDisplayDuration;
        _hardLifetimeTimer.Start();
    }

    private void Toast_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
        _autoCloseTimer.Stop();

    private void Toast_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_actionHandled && IsLoaded)
        {
            RestartAutoCloseTimer(HoverLeaveGrace);
        }
    }

    private void OnAutoCloseTick(object? sender, EventArgs e)
    {
        _autoCloseTimer.Stop();
        _hardLifetimeTimer.Stop();
        if (_actionHandled)
        {
            return;
        }
        _actionHandled = true;
        var snapshot = _reminders;
        Close();
        Dismissed?.Invoke(snapshot, true);
    }

    private void Complete_Click(object sender, RoutedEventArgs e)
    {
        if (_actionHandled || _reminders.Count != 1)
        {
            return;
        }
        _actionHandled = true;
        _autoCloseTimer.Stop();
        _hardLifetimeTimer.Stop();
        var target = _reminders[0];
        Close();
        CompleteRequested?.Invoke(target);
    }

    private void Snooze_Click(object sender, RoutedEventArgs e)
    {
        if (_actionHandled || _reminders.Count == 0)
        {
            return;
        }
        _actionHandled = true;
        _autoCloseTimer.Stop();
        _hardLifetimeTimer.Stop();
        var snapshot = _reminders;
        Close();
        SnoozeRequested?.Invoke(snapshot);
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e)
    {
        if (_actionHandled)
        {
            return;
        }
        _actionHandled = true;
        _autoCloseTimer.Stop();
        _hardLifetimeTimer.Stop();
        var snapshot = _reminders;
        Close();
        Dismissed?.Invoke(snapshot, false);
    }
}
