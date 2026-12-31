using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Windows.TileCards;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace BingLan.App.Windows;

/// <summary>
/// The time, date and weather widgets at the Dock's trailing end share one aligned timer.
/// </summary>
public partial class IceBlueDockWindow
{
    private DispatcherTimer? _clockTimer;
    private bool _minuteWidgets;
    private TextBlock? _clockTime;
    private TextBlock? _clockDate;
    private CalendarPanel? _calendar;
    private long _lastWidgetMinute;

    private double WidgetCellLength => _effectiveIconSize + 24;

    private FrameworkElement BuildClockWidget()
    {
        var vertical = IsVertical;
        _clockTime = new TextBlock
        {
            FontSize = vertical ? Math.Clamp(_effectiveIconSize * 0.3, 10, 14) : Math.Clamp(_effectiveIconSize * 0.36, 11, 17),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _clockDate = new TextBlock
        {
            FontSize = Math.Clamp(_effectiveIconSize * 0.26, 9, 12),
            Opacity = 0.75,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _clockTime.SetResourceReference(TextBlock.ForegroundProperty, "DockRunningDotBrush");
        _clockDate.SetResourceReference(TextBlock.ForegroundProperty, "DockRunningDotBrush");
        var clock = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        clock.Children.Add(_clockTime);
        clock.Children.Add(_clockDate);
        UpdateClockTexts(DateTime.Now);
        _minuteWidgets = true;
        ArmClockTimer();

        // Across its two cells, or with seconds, the clock keeps its own text size and only shrinks
        // when it does not fit; a single cell without seconds is sized like the command icons.
        var button = !vertical || _state.ShowClockSeconds
            ? InfoButton(new Viewbox { Child = clock, StretchDirection = StretchDirection.DownOnly }, "时间和日期", "日历")
            : BuildDockCommandButton(clock, "时间和日期", "日历");
        button.Click += (_, _) => OpenCalendar(button);
        if (vertical)
        {
            return button;
        }
        button.Width = double.NaN;
        button.Height = double.NaN;
        button.Margin = new Thickness(0);
        // Centred in its own tile.
        button.Padding = new Thickness(0);
        var frame = WidgetFrame(button, DockWidgetRules.ClockCells(vertical: false));
        AutomationProperties.SetName(frame, "时间和日期");
        return frame;
    }

    private void UpdateClockTexts(DateTime now)
    {
        if (_clockTime is null || _clockDate is null)
        {
            return;
        }
        _clockTime.Text = DockWidgetRules.ClockTime(now, CultureInfo.CurrentCulture, _state.ShowClockSeconds);
        _clockDate.Text = DockWidgetRules.ClockDate(now);
    }

    private void ArmClockTimer()
    {
        if (_closing || _sessionLocked || !IsVisible || !_minuteWidgets) return;
        if (_clockTimer is null)
        {
            _clockTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _clockTimer.Tick += OnClockTick;
        }
        var now = DateTime.Now;
        var seconds = _clockTime is not null && _state.ShowClockSeconds;
        _clockTimer.Interval = ClockLayoutRules.NextTickDelay(now, seconds);
        _clockTimer.Start();
    }

    private void OnClockTick(object? sender, EventArgs e)
    {
        _clockTimer?.Stop();
        if (_closing || _sessionLocked || !IsVisible || !_minuteWidgets)
        {
            return;
        }
        var now = DateTime.Now;
        UpdateClockTexts(now);
        _calendar?.Update(now);
        var minute = now.Ticks / TimeSpan.TicksPerMinute;
        if (_lastWidgetMinute != minute)
        {
            _lastWidgetMinute = minute;
            UpdateDateWidget();
            UpdateWeatherWidget(refreshIfDue: true);
        }
        ArmClockTimer();
    }

    /// <summary>Stops the widgets' timers when the row is rebuilt without them or the Dock closes.</summary>
    private void ResetWidgets()
    {
        _clockTimer?.Stop();
        _minuteWidgets = false;
        _lastWidgetMinute = DateTime.Now.Ticks / TimeSpan.TicksPerMinute;
        ResetInfoWidgets();
        _clockTime = null;
        _clockDate = null;
    }

    private NonActivatingPopupMenu? _widgetMenu;
    private string? _widgetMenuKind;
    private long _widgetMenuClosedAt;
    private string? _widgetMenuClosedKind;

    /// <summary>
    /// Opens a widget's panel hanging from the Dock's trailing end. A second click on the same
    /// widget closes it (like the control center); a click on another widget switches panels.
    /// </summary>
    private void ToggleWidgetPanel(Button anchor, string kind, Func<NonActivatingPopupMenu, FrameworkElement> build)
    {
        if (_widgetMenu is { } current)
        {
            var same = _widgetMenuKind == kind;
            current.IsOpen = false;
            _widgetMenu = null;
            _widgetMenuClosedAt = 0;
            if (same)
            {
                return;
            }
        }
        else if (_widgetMenuClosedKind == kind
            && Environment.TickCount64 - _widgetMenuClosedAt < ControlCenterToggleMilliseconds)
        {
            _widgetMenuClosedAt = 0;
            return;
        }
        var menu = CreateMenu(anchor, InwardMenuPlacement(CurrentEdge));
        _widgetMenu = menu;
        _widgetMenuKind = kind;
        menu.Closed += (_, _) =>
        {
            _widgetMenuClosedAt = Environment.TickCount64;
            _widgetMenuClosedKind = kind;
            if (ReferenceEquals(_widgetMenu, menu))
            {
                _widgetMenu = null;
                _widgetMenuKind = null;
            }
        };
        var content = build(menu);
        menu.AddContent(content, content.Height + 24);
        HangFromDockEnd(menu);
        menu.IsOpen = true;
    }

    private void OpenCalendar(Button anchor) => ToggleWidgetPanel(anchor, "calendar", menu =>
    {
        var calendar = new CalendarPanel(menu.TextBrush, (Style)Resources["DockItemButtonStyle"],
            now => DockWidgetRules.ClockTime(now, CultureInfo.CurrentCulture, _clockTime is not null && _state.ShowClockSeconds));
        // The popup sizes itself from the content's height; every month takes the same six rows.
        calendar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        calendar.Height = calendar.DesiredSize.Height;
        _calendar = calendar;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_calendar, calendar)) _calendar = null;
        };
        AutomationProperties.SetName(calendar, "日历");
        return calendar;
    });

    private static readonly SolidColorBrush IceBlue = FrozenBrush(Color.FromRgb(0x1E, 0xA9, 0xFF));

    private static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Brush Muted(Brush ink)
    {
        var muted = ink.Clone();
        muted.Opacity = 0.62;
        muted.Freeze();
        return muted;
    }

    private FrameworkElement WidgetFrame(UIElement child, int cells)
    {
        // A quiet tile under the widget: the divider colour, faded, with a thin edge of it.
        var radius = new CornerRadius(Math.Max(8, _effectiveIconSize * 0.3));
        var tile = new Border { CornerRadius = radius, Opacity = 0.35 };
        tile.SetResourceReference(Border.BackgroundProperty, "DockDividerBrush");
        var edge = new Border { CornerRadius = radius, BorderThickness = new Thickness(1) };
        edge.SetResourceReference(Border.BorderBrushProperty, "DockDividerBrush");
        var content = new Border { Child = child, Padding = new Thickness(6, 4, 8, 4) };
        var frame = new Grid
        {
            Width = cells * WidgetCellLength - 8,
            // Shorter by the running dot's room, so the tile shares the app icons' centre line.
            Height = _effectiveIconSize + 9,
            Margin = new Thickness(4, 0, 4, 7),
            VerticalAlignment = VerticalAlignment.Center
        };
        frame.Children.Add(tile);
        frame.Children.Add(edge);
        frame.Children.Add(content);
        return frame;
    }
}
