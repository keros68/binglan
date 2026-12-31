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
    private static readonly TimeSpan HoverLeaveGrace = TimeSpan.FromSeconds(5);

    private readonly DispatcherTimer _autoCloseTimer = new();
    private IReadOnlyList<DueTodoReminder> _reminders = [];
    private bool _actionHandled;

    public TodoReminderToastWindow()
    {
        InitializeComponent();
        _autoCloseTimer.Interval = TodoReminderRules.AlertDisplayDuration;
        _autoCloseTimer.Tick += OnAutoCloseTick;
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
        if (reminders.Count == 0)
        {
            return;
        }

        _reminders = reminders.ToArray();
        _actionHandled = false;
        ApplyTheme(style);
        BindContent(_reminders);

        if (!IsVisible)
        {
            Show();
        }
        UpdateLayout();
        PositionInCorner(targetMonitor);
        EnsureTopMostNoActivate();
        RestartAutoCloseTimer(TodoReminderRules.AlertDisplayDuration);
    }

    internal void DismissSilently()
    {
        _actionHandled = true;
        _autoCloseTimer.Stop();
        if (IsLoaded)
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
    }

    private void OnToastLoaded(object sender, RoutedEventArgs e)
    {
        EnsureTopMostNoActivate();
    }

    private void OnToastClosed(object? sender, EventArgs e)
    {
        _autoCloseTimer.Stop();
        _autoCloseTimer.Tick -= OnAutoCloseTick;
    }

    private void BindContent(IReadOnlyList<DueTodoReminder> reminders)
    {
        if (reminders.Count == 1)
        {
            var entry = reminders[0];
            var isCountdown = entry.Item.Kind == TodoItemKind.Countdown;
            HeaderText.Text = isCountdown ? "倒数日到期提醒" : "待办到期提醒";
            PrimaryText.Text = string.IsNullOrWhiteSpace(entry.Item.Text)
                ? (isCountdown ? "倒数日已到期" : "待办事项已到期")
                : entry.Item.Text.Trim();
            var prefix = isCountdown ? "目标时间" : "截止时间";
            SecondaryText.Text = $"{prefix}：{entry.TriggerTime:M月d日 HH:mm}";
            CompleteButton.Visibility = isCountdown ? Visibility.Collapsed : Visibility.Visible;
            AcknowledgeButton.Content = "知道了";
        }
        else
        {
            HeaderText.Text = $"{reminders.Count} 条待办已到期";
            var lines = reminders
                .Take(3)
                .Select(entry =>
                {
                    var title = string.IsNullOrWhiteSpace(entry.Item.Text) ? "未命名待办" : entry.Item.Text.Trim();
                    return $"· {title}（{entry.TriggerTime:HH:mm}）";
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
    }

    private void ApplyTheme(DesktopStyleState style)
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            ToastSurface.Background = SystemColors.WindowBrush;
            ToastSurface.BorderBrush = SystemColors.HighlightBrush;
            HeaderText.Foreground = SystemColors.WindowTextBrush;
            PrimaryText.Foreground = SystemColors.WindowTextBrush;
            SecondaryText.Foreground = SystemColors.WindowTextBrush;
            BellGlyph.Foreground = SystemColors.HighlightBrush;
            CloseButton.Foreground = SystemColors.WindowTextBrush;
            return;
        }

        var dark = style.Glass == GlassMode.Dark;
        var accent = new SolidColorBrush(dark ? Color.FromRgb(0x63, 0xB3, 0xFF) : Color.FromRgb(0x2F, 0x73, 0xB8));
        var surfaceBg = new SolidColorBrush(dark ? Color.FromArgb(0xF2, 0x1A, 0x24, 0x33) : Color.FromArgb(0xF5, 0xF5, 0xFA, 0xFF));
        var border = new SolidColorBrush(dark ? Color.FromArgb(0x70, 0x7A, 0xB8, 0xFF) : Color.FromArgb(0x80, 0x4E, 0x8F, 0xCE));
        var primaryInk = new SolidColorBrush(dark ? Color.FromRgb(0xF2, 0xF7, 0xFF) : Color.FromRgb(0x16, 0x2A, 0x42));
        var mutedInk = new SolidColorBrush(dark ? Color.FromRgb(0xB4, 0xC8, 0xDF) : Color.FromRgb(0x46, 0x62, 0x80));
        var secondaryBtnBg = new SolidColorBrush(dark ? Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x20, 0x2F, 0x73, 0xB8));
        var secondaryBtnBorder = new SolidColorBrush(dark ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x45, 0x2F, 0x73, 0xB8));

        ToastSurface.Background = surfaceBg;
        ToastSurface.BorderBrush = border;
        BellGlyph.Foreground = accent;
        HeaderText.Foreground = accent;
        PrimaryText.Foreground = primaryInk;
        SecondaryText.Foreground = mutedInk;
        CloseButton.Foreground = mutedInk;

        CompleteButton.Background = accent;
        CompleteButton.Foreground = System.Windows.Media.Brushes.White;
        CompleteButton.BorderBrush = accent;

        SnoozeButton.Background = secondaryBtnBg;
        SnoozeButton.Foreground = primaryInk;
        SnoozeButton.BorderBrush = secondaryBtnBorder;

        AcknowledgeButton.Background = secondaryBtnBg;
        AcknowledgeButton.Foreground = primaryInk;
        AcknowledgeButton.BorderBrush = secondaryBtnBorder;
    }

    private void PositionInCorner(MonitorSnapshot? targetMonitor)
    {
        double workLeft;
        double workTop;
        double workRight;
        double workBottom;

        if (targetMonitor is { } monitor)
        {
            var area = MonitorCatalog.GetLiveWorkingArea(monitor);
            var scale = Math.Max(0.5d, monitor.Dpi / 96d);
            workLeft = area.Left / scale;
            workTop = area.Top / scale;
            workRight = (area.Left + area.Width) / scale;
            workBottom = (area.Top + area.Height) / scale;
        }
        else
        {
            var area = SystemParameters.WorkArea;
            workLeft = area.Left;
            workTop = area.Top;
            workRight = area.Right;
            workBottom = area.Bottom;
        }

        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : 140d;
        Left = Math.Max(workLeft + CornerMarginDip, workRight - width - CornerMarginDip);
        Top = Math.Max(workTop + CornerMarginDip, workBottom - height - CornerMarginDip);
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
        var snapshot = _reminders;
        Close();
        Dismissed?.Invoke(snapshot, false);
    }
}
