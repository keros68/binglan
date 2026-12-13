using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Windows.TileCards;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace BingLan.App.Windows;

/// <summary>
/// The music and the tray and time widgets at the Dock's trailing end. Music follows the
/// shared SMTC service's events. The time, date and weather widgets share one aligned timer.
/// </summary>
public partial class IceBlueDockWindow
{
    private static readonly FontFamily WidgetIconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private bool _musicShown;
    private DateTimeOffset? _musicEndedAt;
    private DispatcherTimer? _musicLingerTimer;
    private TextBlock? _musicLine;
    private TextBlock? _musicPlayGlyph;
    private FrameworkElement? _musicWidget;

    private DispatcherTimer? _clockTimer;
    private bool _minuteWidgets;
    private TextBlock? _clockTime;
    private TextBlock? _clockDate;
    private TimeTileView? _calendarTile;
    private long _lastWidgetMinute;

    private double WidgetCellLength => _effectiveIconSize + 24;

    /// <summary>Re-reads what plays and updates the music widget in place, or shows or hides it.</summary>
    internal void RefreshMusicWidget()
    {
        if (_closing)
        {
            return;
        }
        var enabled = _state.ShowMusicWidget && ControlCenterServices is not null;
        var snapshot = enabled ? ControlCenterServices!.Environment.ReadMediaSnapshot() : SmtcMediaSnapshot.Empty;
        var hasSession = snapshot.HasSession && snapshot.Status is not SmtcPlaybackStatus.Closed;
        var now = DateTimeOffset.UtcNow;
        if (hasSession)
        {
            _musicEndedAt = null;
        }
        else if (_musicShown && _musicEndedAt is null)
        {
            _musicEndedAt = now;
        }
        var shown = DockWidgetRules.ShowMusic(enabled, hasSession, _musicEndedAt, now);
        if (shown && !hasSession)
        {
            ArmMusicLinger();
        }
        if (shown != _musicShown)
        {
            _musicShown = shown;
            // The Dock's length changes with the widget; rebuild the row and its reserved area.
            _lastSignature = string.Empty;
            ApplyItems(_items);
            return;
        }
        UpdateMusicTexts(snapshot, hasSession);
    }

    private void ArmMusicLinger()
    {
        _musicLingerTimer ??= new DispatcherTimer(DockWidgetRules.MusicLinger, DispatcherPriority.Background, (_, _) =>
        {
            _musicLingerTimer?.Stop();
            RefreshMusicWidget();
        }, Dispatcher);
        if (!_musicLingerTimer.IsEnabled)
        {
            _musicLingerTimer.Start();
        }
    }

    private void UpdateMusicTexts(SmtcMediaSnapshot snapshot, bool hasSession)
    {
        if (_musicLine is null || _musicPlayGlyph is null || _musicWidget is null)
        {
            return;
        }
        var line = hasSession ? DockWidgetRules.MusicLine(snapshot.Title, snapshot.Artist) : "已停止播放";
        _musicLine.Text = line;
        _musicPlayGlyph.Text = snapshot.Status == SmtcPlaybackStatus.Playing ? "" : "";
        _musicWidget.ToolTip = line;
        AutomationProperties.SetName(_musicWidget, $"正在播放：{line}");
    }

    private FrameworkElement BuildMusicWidget()
    {
        var vertical = IsVertical;
        var playGlyph = WidgetGlyph("", _effectiveIconSize * 0.34);
        _musicPlayGlyph = playGlyph;
        FrameworkElement widget;
        if (vertical)
        {
            var button = BuildDockCommandButton(WidgetGlyph("", 16), "正在播放", "正在播放");
            button.Click += (_, _) => SendMedia(SmtcCommand.TogglePlayPause);
            _musicLine = new TextBlock();
            widget = button;
        }
        else
        {
            var line = new TextBlock
            {
                FontSize = Math.Clamp(_effectiveIconSize * 0.3, 10, 14),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            line.SetResourceReference(TextBlock.ForegroundProperty, "DockRunningDotBrush");
            _musicLine = line;
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            controls.Children.Add(WidgetIconButton("", "上一首", () => SendMedia(SmtcCommand.Previous)));
            controls.Children.Add(WidgetIconButton(playGlyph, "播放或暂停", () => SendMedia(SmtcCommand.TogglePlayPause)));
            controls.Children.Add(WidgetIconButton("", "下一首", () => SendMedia(SmtcCommand.Next)));
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
            text.Children.Add(line);
            text.Children.Add(controls);

            var cover = new Border
            {
                Width = _effectiveIconSize,
                Height = _effectiveIconSize,
                CornerRadius = new CornerRadius(_effectiveIconSize * 0.24),
                Background = new LinearGradientBrush(Color.FromRgb(0x5A, 0xA9, 0xE6), Color.FromRgb(0x1E, 0x6F, 0xD6), 45),
                Child = new TextBlock
                {
                    Text = "",
                    FontFamily = WidgetIconFont,
                    FontSize = _effectiveIconSize * 0.42,
                    Foreground = System.Windows.Media.Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            var row = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(cover, System.Windows.Controls.Dock.Left);
            row.Children.Add(cover);
            row.Children.Add(text);
            widget = WidgetFrame(row, DockWidgetRules.MusicCells(vertical: false));
        }
        _musicWidget = widget;
        AutomationProperties.SetName(widget, "正在播放");
        if (ControlCenterServices is { } services)
        {
            var snapshot = services.Environment.ReadMediaSnapshot();
            UpdateMusicTexts(snapshot, snapshot.HasSession && snapshot.Status is not SmtcPlaybackStatus.Closed);
        }
        return widget;
    }

    private void SendMedia(SmtcCommand command)
    {
        if (ControlCenterServices?.Environment.SendMediaCommand(command) != true)
        {
            CommandFailed?.Invoke("播放器没有响应，请在播放器里操作。");
        }
    }

    private FrameworkElement BuildTrayClockWidget()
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

        // A clock with seconds can use the entire cell instead of the square command icon.
        Button ClockButton(string name, string tooltip) => _state.ShowClockSeconds
            ? InfoButton(new Viewbox { Child = clock, StretchDirection = StretchDirection.DownOnly }, name, tooltip)
            : BuildDockCommandButton(clock, name, tooltip);

        if (DockWidgetRules.ClockDisplayMode(_state) == DockClockDisplayMode.TimeAndDate)
        {
            var calendar = ClockButton("时间和日期", "日历");
            calendar.Click += (_, _) => OpenCalendar(calendar);
            if (vertical)
            {
                return calendar;
            }
            calendar.Width = double.NaN;
            calendar.Height = double.NaN;
            calendar.Margin = new Thickness(0);
            var clockFrame = WidgetFrame(calendar, DockWidgetRules.TrayClockCells(vertical: false));
            AutomationProperties.SetName(clockFrame, "时间和日期");
            return clockFrame;
        }

        if (vertical)
        {
            // One cell: the time opens the tray, the calendar stays a step away in its tooltip.
            var button = ClockButton("托盘图标和时间", "托盘图标");
            button.Click += (_, _) => OpenTrayFromWidget(button);
            return button;
        }

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var trayButton = WidgetIconButton("", "打开托盘图标", () => { });
        trayButton.Click += (_, _) => OpenTrayFromWidget(trayButton);
        trayButton.VerticalAlignment = VerticalAlignment.Stretch;
        trayButton.Width = _effectiveIconSize * 0.62;
        var timeButton = new Button
        {
            Content = _state.ShowClockSeconds
                ? new Viewbox { Child = clock, StretchDirection = StretchDirection.DownOnly }
                : clock,
            Style = (Style)Resources["DockItemButtonStyle"],
            Focusable = true,
            ToolTip = "日历"
        };
        AutomationProperties.SetName(timeButton, "打开日历");
        timeButton.Click += (_, _) => OpenCalendar(timeButton);
        Grid.SetColumn(timeButton, 1);
        row.Children.Add(trayButton);
        row.Children.Add(timeButton);
        var frame = WidgetFrame(row, DockWidgetRules.TrayClockCells(vertical: false));
        AutomationProperties.SetName(frame, "托盘图标和时间");
        return frame;
    }

    private void OpenTrayFromWidget(Button anchor)
    {
        if (ControlCenterServices is { } services)
        {
            OpenTraySurface(anchor, services);
        }
    }

    private void UpdateClockTexts(DateTime now)
    {
        if (_clockTime is null || _clockDate is null)
        {
            return;
        }
        _clockTime.Text = DockWidgetRules.ClockTime(now, CultureInfo.CurrentCulture, _state.ShowClockSeconds);
        _clockDate.Text = DockWidgetRules.ClockDate(now);
        _calendarTile?.Update(now);
    }

    private void ArmClockTimer()
    {
        if (_clockTimer is null)
        {
            _clockTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _clockTimer.Tick += OnClockTick;
        }
        var now = DateTime.Now;
        var seconds = IsVisible && _clockTime is not null && _state.ShowClockSeconds;
        _clockTimer.Interval = ClockLayoutRules.NextTickDelay(now, seconds);
        _clockTimer.Start();
    }

    private void OnClockTick(object? sender, EventArgs e)
    {
        _clockTimer?.Stop();
        if (_closing || !_minuteWidgets)
        {
            return;
        }
        var now = DateTime.Now;
        UpdateClockTexts(now);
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
        _musicLine = null;
        _musicPlayGlyph = null;
        _musicWidget = null;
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
        var month = new TimeTileView
        {
            Width = CardTileRules.Size(CardTile.Large, 1).Width,
            Height = CardTileRules.Size(CardTile.Large, 1).Height
        };
        // The time card's month tile: today highlighted, lunar dates, the same look as the card.
        month.Configure(CardTile.Large, 2, menu.TextBrush, Muted(menu.TextBrush), IceBlue, null, 0, null,
            true, true, true, _clockTime is not null && _state.ShowClockSeconds);
        _calendarTile = month;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_calendarTile, month)) _calendarTile = null;
        };
        AutomationProperties.SetName(month, "日历");
        return month;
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
            Height = _effectiveIconSize + 16,
            Margin = new Thickness(4, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        frame.Children.Add(tile);
        frame.Children.Add(edge);
        frame.Children.Add(content);
        return frame;
    }

    private Button WidgetIconButton(string glyph, string name, Action action) =>
        WidgetIconButton(WidgetGlyph(glyph, Math.Clamp(_effectiveIconSize * 0.3, 10, 15)), name, action);

    private Button WidgetIconButton(TextBlock glyph, string name, Action action)
    {
        var button = new Button
        {
            Content = glyph,
            Width = Math.Clamp(_effectiveIconSize * 0.55, 18, 28),
            Height = Math.Clamp(_effectiveIconSize * 0.5, 16, 24),
            Style = (Style)Resources["DockItemButtonStyle"],
            Focusable = true,
            ToolTip = name
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    private static TextBlock WidgetGlyph(string glyph, double size)
    {
        var text = new TextBlock
        {
            Text = glyph,
            FontFamily = WidgetIconFont,
            FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "DockRunningDotBrush");
        return text;
    }
}
