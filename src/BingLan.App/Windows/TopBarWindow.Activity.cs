using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.App.Windows;

public partial class TopBarWindow
{
    private sealed class ActivitySlot(Button button, TextBlock text)
    {
        internal readonly Button Button = button;
        internal readonly TextBlock Text = text;
        internal TopBarActivity Current;
        internal TopBarActivity Feedback;
        internal long FeedbackUntil;
        internal long TodoMinute = -1;
        internal int TodoCount;
        internal DateTime LastDate;
        internal bool IsBreak;
    }

    private ActivitySlot? _activity;

    private void AddActivityButton(StackPanel panel)
    {
        var text = CreateValueText();
        text.TextAlignment = TextAlignment.Center;
        var badge = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(7, 1, 7, 1),
            Child = text
        };
        badge.SetResourceReference(Border.BackgroundProperty, "TopBarBadgeBackgroundBrush");
        var button = new Button
        {
            Style = (Style)Resources["BarModuleButton"],
            Content = badge,
            Padding = new Thickness(2, 0, 2, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Focusable = true,
            // Reserve room for the longest countdown without moving the clock or other modules.
            Width = Math.Ceiling(Math.Max(110, MeasureTextWidth(UiText.Format("ActivityCountdown", "88:88:88")) + 22))
        };
        _activity = new ActivitySlot(button, text);
        button.Click += OnActivityClick;
        panel.Children.Add(button);
    }

    private void OnActivityClick(object sender, RoutedEventArgs e)
    {
        if (_activity is not { } slot) return;
        switch (slot.Current.Kind)
        {
            case TopBarActivityKind.Countdown:
            case TopBarActivityKind.Phase:
                CloseAllOpenFlyouts();
                _environment.OpenComponentSettings(DesktopComponentKind.FocusAssistant);
                break;
            case TopBarActivityKind.Todos:
                ToggleTodoFlyout(slot.Button);
                break;
            case TopBarActivityKind.Volume:
            case TopBarActivityKind.Muted:
                ToggleVolumeFlyout(slot.Button);
                break;
            case TopBarActivityKind.Brightness:
                ToggleBatteryFlyout(slot.Button);
                break;
            default:
                ToggleClockFlyout(slot.Button);
                break;
        }
    }

    internal void ShowActivityFeedback(TopBarActivity value)
    {
        if (_activity is not { } slot || !IsVisible || _closing || _sessionLocked ||
            _trueFullScreenForeground || _environment.QuietMode) return;
        slot.Feedback = value;
        slot.FeedbackUntil = Environment.TickCount64 + 1800;
        RenderActivity(slot, DateTime.Now);
    }

    private void RenderActivity(ActivitySlot slot, DateTime now)
    {
        var minute = now.Ticks / TimeSpan.TicksPerMinute;
        if (minute != slot.TodoMinute)
        {
            slot.TodoMinute = minute;
            slot.TodoCount = _environment.CountIncompleteTodos();
        }
        var quiet = _sessionLocked || _trueFullScreenForeground || _environment.QuietMode;
        if (quiet) slot.FeedbackUntil = 0;
        var focus = _environment.ActiveTimer;
        var next = TopBarActivity.Resolve(focus, now, slot.TodoCount, slot.Feedback,
            slot.FeedbackUntil - Environment.TickCount64, quiet);
        var isBreak = next.Kind == TopBarActivityKind.Phase && focus?.Phase != PomodoroPhase.Focus;
        if (slot.Current == next && slot.LastDate == now.Date && slot.IsBreak == isBreak) return;

        var rearm = next.NeedsSeconds != slot.Current.NeedsSeconds;
        slot.LastDate = now.Date;
        slot.IsBreak = isBreak;
        slot.Current = next;
        slot.Text.Text = next.Kind switch
        {
            TopBarActivityKind.Volume => UiText.Format("ActivityVolume", next.Value),
            TopBarActivityKind.Muted => UiText.Get("ActivityMuted"),
            TopBarActivityKind.Brightness => UiText.Format("ActivityBrightness", next.Value),
            TopBarActivityKind.Countdown => UiText.Format("ActivityCountdown", FocusAssistantRules.FormatClock(next.Value)),
            TopBarActivityKind.Phase => UiText.Format(isBreak ? "ActivityBreak" : "ActivityPhase",
                FocusAssistantRules.FormatClock(next.Value)),
            TopBarActivityKind.Todos => UiText.Format("ActivityTodos", next.Value),
            _ => now.ToString(UiText.Get("ActivityDate"), UiText.Culture)
        };
        AutomationProperties.SetName(slot.Button, slot.Text.Text);
        if (rearm) ArmClockTimer();
    }
}
