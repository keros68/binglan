using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows.TileCards;

/// <summary>
/// The time card's tile layouts, drawn at base tile size; the window scales the whole view by the
/// screen's card scale. The standard tile's first four styles are the clock card's own layouts and
/// are drawn by the window; the widget-style layouts are in <c>TimeTileView.Widgets.cs</c>.
/// </summary>
internal sealed partial class TimeTileView : Grid
{
    private static readonly string[] WeekdayNames = ["星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六"];
    private const string ShortWeekdays = "日一二三四五六";

    private CardTile _tile = CardTile.Small;
    private int _style;
    private Brush _primary = Brushes.White;
    private Brush _secondary = Brushes.White;
    private Brush _accent = Brushes.DeepSkyBlue;
    private Effect? _shadow;
    private double _ghostOpacity;
    private string? _userFont;
    private bool _use24HourClock = true;
    private bool _showDate = true;
    private bool _showLunar;
    private bool _showSeconds;
    private TextBlock? _secondDigits;
    private string _timePrefix = "";
    private RotateTransform? _secondHand;
    private DateTime _shown = DateTime.MinValue;

    public bool ShowsSeconds => _secondDigits is not null || _secondHand is not null;

    public void Configure(
        CardTile tile,
        int style,
        Brush primary,
        Brush secondary,
        Brush accent,
        Effect? textShadow,
        double ghostOpacity,
        string? userFont,
        bool use24HourClock,
        bool showDate,
        bool showLunar,
        bool showSeconds = false)
    {
        _tile = tile;
        _style = style;
        _primary = primary;
        _secondary = secondary;
        _accent = accent;
        _shadow = textShadow;
        _ghostOpacity = ghostOpacity;
        _userFont = string.IsNullOrWhiteSpace(userFont) ? null : userFont;
        _use24HourClock = use24HourClock;
        _showDate = showDate;
        _showLunar = showLunar;
        _showSeconds = showSeconds;
        var (width, height) = CardTileRules.Size(tile, 1d);
        Width = width;
        Height = height;
        Render(DateTime.Now);
    }

    /// <summary>To-do days for the calendar layouts; null shows no dots.</summary>
    public Func<DateTime, DateTime, TodoCalendarMarks>? TodoMarks { get; set; }

    /// <summary>Redraws now, for example after a to-do changed.</summary>
    public void Redraw() => Render(DateTime.Now);

    /// <summary>Keep the calendar, to-do marks and dial face intact between minute changes.</summary>
    public void Update(DateTime now)
    {
        if (now.Ticks / TimeSpan.TicksPerMinute != _shown.Ticks / TimeSpan.TicksPerMinute)
        {
            Render(now);
        }
        else if (ShowsSeconds && now.Second != _shown.Second)
        {
            _shown = now;
            if (_secondDigits is not null) _secondDigits.Text = $"{_timePrefix}{now.Second:D2}";
            if (_secondHand is not null) _secondHand.Angle = now.Second * 6d;
        }
    }

    private void Render(DateTime now)
    {
        _shown = now;
        _secondDigits = null;
        _secondHand = null;
        Children.Clear();
        RowDefinitions.Clear();
        ColumnDefinitions.Clear();
        var hour = _use24HourClock ? now.Hour : now.Hour % 12 is var h && h == 0 ? 12 : h;
        var period = _use24HourClock ? null : now.Hour < 12 ? "上午" : "下午";
        var hh = hour.ToString("D2");
        var mm = now.Minute.ToString("D2");
        var date = _showDate ? $"{now.Month}月{now.Day}日" : "";
        var weekday = WeekdayNames[(int)now.DayOfWeek];
        var lunar = _showLunar ? LunarDayText.ShortMonthDay(now) : "";

        Children.Add((_tile, _style) switch
        {
            (CardTile.Small, 1) => SmallStacked(hh, mm, period),
            (CardTile.Small, 2) => DialTile(now, 136d, numbers: true),
            (CardTile.Small, 3) => SmallCalendarPage(now, weekday, lunar),
            (CardTile.Small, 4) => SmallDigital(now, hh, mm, period),
            (CardTile.Small, 5) => LayeredSmall(now, hh, mm, period),
            (CardTile.Small, _) => SmallCentered(hh, mm, date, now, period),
            (CardTile.Standard, 5) => StandardDial(now, hh, mm, date, weekday, lunar, period),
            (CardTile.Standard, 6) => StandardProgress(now, hh, mm, date, weekday, lunar, period),
            (CardTile.Standard, 7) => LayeredStandard(now, hh, mm, lunar, period),
            (CardTile.Standard, 8) => IceLineStandard(now, hh, mm, date, weekday, lunar, period),
            (CardTile.Standard, _) => StandardWeek(now, hh, mm, weekday, lunar, period),
            (_, 1) => LargePoster(hh, mm, date, weekday, lunar, period),
            (_, 2) => LargeMonth(now, hh, mm, weekday, lunar, period),
            (_, 3) => LargeDial(now, date, weekday, lunar),
            (_, 4) => LayeredLarge(now, hh, mm, lunar, period),
            _ => LargeWeek(now, hh, mm, date, weekday, lunar, period)
        });
    }

    // 1×1: time with the date under it.
    private UIElement SmallCentered(string hh, string mm, string date, DateTime now, string? period)
    {
        var panel = Stack(HorizontalAlignment.Center, VerticalAlignment.Center);
        if (_showSeconds) panel.Margin = new Thickness(10, 0, 10, 0);
        panel.Children.Add(ClockDigits($"{hh}:{mm}", 46d, "Jost 细", TextAlignment.Center));
        panel.Children.Add(Text(Join(period, _showDate ? $"{date} 周{ShortWeekdays[(int)now.DayOfWeek]}" : ""), 13d, secondary: true, TextAlignment.Center, new Thickness(0, 6, 0, 0)));
        return panel;
    }

    // 1×1: hour over minute, the hour heavier.
    private UIElement SmallStacked(string hh, string mm, string? period)
    {
        var panel = Stack(HorizontalAlignment.Left, VerticalAlignment.Center);
        panel.Margin = new Thickness(22, 0, 0, 0);
        var scale = _showSeconds ? 2d / 3d : 1d;
        var hours = Digits(hh, 62d * scale, "Jost 中粗", TextAlignment.Left);
        hours.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        hours.LineHeight = 60d * scale;
        var minutes = Digits(mm, 62d * scale, "Jost 极细", TextAlignment.Left);
        minutes.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        minutes.LineHeight = 60d * scale;
        if (_showSeconds) AppendSeconds(minutes, "\n");
        panel.Children.Add(hours);
        panel.Children.Add(minutes);
        if (period is not null)
        {
            panel.Children.Add(Text(period, 12d, secondary: true, TextAlignment.Left, new Thickness(2, 4, 0, 0)));
        }
        return panel;
    }

    // 2×2: weekday and lunar on top, a large time, then this week's dates.
    private UIElement LargeWeek(DateTime now, string hh, string mm, string date, string weekday, string lunar, string? period)
    {
        var root = new DockPanel { Margin = new Thickness(18, 16, 18, 16), LastChildFill = false };
        var head = new DockPanel();
        var left = Text(weekday, 13d, secondary: false, TextAlignment.Left, default);
        left.FontWeight = FontWeights.SemiBold;
        head.Children.Add(left);
        if (lunar.Length > 0)
        {
            var right = Text(lunar, 12d, secondary: true, TextAlignment.Right, default);
            right.HorizontalAlignment = HorizontalAlignment.Right;
            head.Children.Add(right);
        }
        DockPanel.SetDock(head, System.Windows.Controls.Dock.Top);
        root.Children.Add(head);

        var time = ClockDigits($"{hh}:{mm}", 92d, "Jost 细", TextAlignment.Left);
        time.Margin = new Thickness(-3, 18, 0, 0);
        DockPanel.SetDock(time, System.Windows.Controls.Dock.Top);
        root.Children.Add(time);
        var dateLine = Text(Join(period, date), 14d, secondary: true, TextAlignment.Left, new Thickness(0, 2, 0, 0));
        DockPanel.SetDock(dateLine, System.Windows.Controls.Dock.Top);
        root.Children.Add(dateLine);

        var week = new System.Windows.Controls.Primitives.UniformGrid { Columns = 7, Rows = 1 };
        var sunday = now.Date.AddDays(-(int)now.DayOfWeek);
        for (var i = 0; i < 7; i++)
        {
            var day = sunday.AddDays(i);
            var cell = new StackPanel();
            cell.Children.Add(Text(ShortWeekdays[i].ToString(), 11d, secondary: true, TextAlignment.Center, default));
            var number = Text(day.Day.ToString(), 14d, secondary: false, TextAlignment.Center, default);
            var today = day == now.Date;
            var badge = new Border
            {
                Margin = new Thickness(2, 4, 2, 0),
                Padding = new Thickness(0, 3, 0, 3),
                CornerRadius = new CornerRadius(10),
                Child = number
            };
            if (today)
            {
                number.FontWeight = FontWeights.Bold;
                badge.Background = _primary.CloneCurrentValue();
                badge.Background.Opacity = 0.2d;
            }
            cell.Children.Add(badge);
            week.Children.Add(cell);
        }
        DockPanel.SetDock(week, System.Windows.Controls.Dock.Bottom);
        root.Children.Add(week);
        return root;
    }

    // 2×2: a poster of the time, centred, with the weekday above and the date below.
    private UIElement LargePoster(string hh, string mm, string date, string weekday, string lunar, string? period)
    {
        var panel = Stack(HorizontalAlignment.Center, VerticalAlignment.Center);
        var day = Text(weekday, 15d, secondary: true, TextAlignment.Center, default);
        day.Text = string.Join(" ", weekday.ToCharArray());
        panel.Children.Add(day);
        var scale = _showSeconds ? 2d / 3d : 1d;
        var time = Digits($"{hh}\n{mm}", 112d * scale, "Jost 极细", TextAlignment.Center);
        time.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        time.LineHeight = 104d * scale;
        if (_showSeconds) AppendSeconds(time, "\n");
        time.Margin = new Thickness(0, 8, 0, 8);
        panel.Children.Add(time);
        panel.Children.Add(Text(Join(period, lunar.Length > 0 ? $"{date} · {lunar}" : date), 14d, secondary: true, TextAlignment.Center, default));
        return panel;
    }

    private static string Join(string? period, string text) =>
        period is null ? text : text.Length == 0 ? period : $"{period} · {text}";

    private static StackPanel Stack(HorizontalAlignment horizontal, VerticalAlignment vertical) =>
        new() { HorizontalAlignment = horizontal, VerticalAlignment = vertical };

    private FrameworkElement ClockDigits(string text, double size, string defaultFont, TextAlignment alignment)
    {
        var digits = Digits(text, size, defaultFont, alignment);
        if (!_showSeconds) return digits;
        AppendSeconds(digits, ":");
        return new Viewbox
        {
            Child = digits,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = alignment switch
            {
                TextAlignment.Right => HorizontalAlignment.Right,
                TextAlignment.Center => HorizontalAlignment.Center,
                _ => HorizontalAlignment.Left
            }
        };
    }

    private void AppendSeconds(TextBlock digits, string separator)
    {
        _secondDigits = digits;
        _timePrefix = digits.Text + separator;
        digits.Text = $"{_timePrefix}{_shown.Second:D2}";
    }

    private TextBlock Digits(string text, double size, string defaultFont, TextAlignment alignment)
    {
        var font = _userFont ?? defaultFont;
        var resolved = InstalledFontCatalog.Resolve(font);
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            FontFamily = InstalledFontCatalog.Create(resolved),
            FontWeight = InstalledFontCatalog.WeightOf(resolved, FontWeights.Light),
            Foreground = _primary,
            Effect = _shadow,
            TextAlignment = alignment,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular }
        };
    }

    private TextBlock Text(string text, double size, bool secondary, TextAlignment alignment, Thickness margin) =>
        new()
        {
            Text = text,
            FontSize = size,
            Foreground = secondary ? _secondary : _primary,
            Effect = _shadow,
            TextAlignment = alignment,
            Margin = margin,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
}
