using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// Hardware roll-call card: one icon, one short category label and one
/// status dot per hardware category, fed by the companion process's
/// status file. Device names appear only in the expandable detail layer,
/// where a missing or swapped part has to be called by name. Categories
/// the owner hid in settings leave the face only — they still feed the
/// overall lamp and the detail layer.
/// </summary>
public partial class RollCallWidgetWindow : WidgetWindowBase
{
    private double _detailExpandedHeight;

    private static readonly Brush GreenBrush = Freeze(Color.FromRgb(0x2F, 0xB3, 0x5C));
    private static readonly Brush RedBrush = Freeze(Color.FromRgb(0xE5, 0x48, 0x4D));
    private static readonly Brush OrangeBrush = Freeze(Color.FromRgb(0xED, 0x7D, 0x31));
    private static readonly Brush YellowBrush = Freeze(Color.FromRgb(0xE8, 0xA1, 0x3A));
    private static readonly Brush GrayBrush = Freeze(Color.FromRgb(0x9A, 0xA0, 0xA6));

    // One face cell (icon + label) plus its margin, on both axes.
    private const double CellPitch = 56d;

    private readonly DispatcherTimer _changeTimer;
    private bool _isSyncingTitle;
    private bool _detailExpanded;
    private RollCallStatusSnapshot? _snapshot;
    private bool _companionDeployed = true;
    private bool _companionRunning;

    public RollCallWidgetWindow(RollCallWidgetState state)
    {
        State = state;
        InitializeComponent();
        DataContext = state;
        ApplyAppearance(state.Appearance);
        ApplyPlacement(state.Placement, state.IsLocked);
        WidgetCornerRadius = state.CornerRadius;

        TitleEditor.Text = state.Title;
        RebuildFace();

        _changeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(400)
        };
        _changeTimer.Tick += (_, _) =>
        {
            _changeTimer.Stop();
            var previousTitle = State.Title;
            RollCallService.CommitTitle(State, TitleEditor.Text, SameKindOtherTitles?.Invoke());
            SyncTitleEditor();
            NotifyStateChanged();
            if (!string.Equals(previousTitle, State.Title, StringComparison.Ordinal))
            {
                NotifyTitleChanged();
            }
        };

        // The base class drops a card behind the other windows when it
        // loses activation; an open detail layer must not sink with it.
        // While the layer is open the card holds the front of its Z-order
        // band, and collapsing restores the standing behaviour (the
        // collapse branch of SetDetailExpanded sends it back).
        Deactivated += (_, _) =>
        {
            if (_detailExpanded)
            {
                BringDetailToFront();
            }
        };
    }

    public RollCallWidgetState State { get; }

    /// <summary>Whether the detail layer is currently open. The coordinator
    /// reads this when it re-stacks the cards for "show desktop": the card
    /// with the open detail layer must end that pass at the front, or the
    /// pass would bury the very text the owner opened it to read.</summary>
    public bool IsDetailExpanded => _detailExpanded;

    protected override TextBox? TitleEditorBox => TitleEditor;

    public override bool ApplyWidgetTitle(string? title, IEnumerable<string>? otherSameKindTitles = null)
    {
        var committed = WidgetTitleRules.CommitUniqueTitle(
            title,
            EditableWidgetTitleKind.RollCall,
            otherSameKindTitles ?? SameKindOtherTitles?.Invoke());
        var changed = !string.Equals(State.Title, committed, StringComparison.Ordinal);
        State.Title = committed;
        SyncTitleEditor();
        if (changed)
        {
            NotifyStateChanged();
            NotifyTitleChanged();
        }
        return changed;
    }

    protected override void CommitTitleEdit()
    {
        var previousTitle = State.Title;
        _changeTimer.Stop();
        RollCallService.CommitTitle(State, TitleEditor.Text, SameKindOtherTitles?.Invoke());
        SyncTitleEditor();
        NotifyStateChanged();
        if (!string.Equals(previousTitle, State.Title, StringComparison.Ordinal))
        {
            NotifyTitleChanged();
        }
    }

    protected override void OnLockChanged(bool locked) => State.IsLocked = locked;

    protected override void OnClosed(EventArgs e)
    {
        _changeTimer.Stop();
        base.OnClosed(e);
    }

    /// <summary>Sets the timed auto-hide delay (minutes, 0 disables) and persists it.</summary>
    public void SetAutoHideMinutes(int minutes)
    {
        if (State.AutoHideMinutes == minutes)
        {
            return;
        }
        State.AutoHideMinutes = minutes;
        NotifyStateChanged();
    }

    public void CaptureState()
    {
        CopyPlacementTo(State.Placement);
        if (_detailExpanded)
        {
            // The saved placement describes the collapsed card; the detail
            // layer is a temporary peek, not the card's standing size.
            State.Placement.Height = Math.Max(MinHeight, State.Placement.Height - _detailExpandedHeight);
        }
        State.CornerRadius = WidgetCornerRadius;
    }

    // ------------------------------------------------------------------
    // Status feed (pushed by the coordinator from the companion host)

    public void UpdateStatus(
        RollCallStatusSnapshot? snapshot,
        bool companionDeployed,
        bool companionRunning)
    {
        _snapshot = snapshot;
        _companionDeployed = companionDeployed;
        _companionRunning = companionRunning;
        RebuildFace();
        FitHeightToContent();
        if (_detailExpanded)
        {
            RebuildDetail();
            ApplyDetailHeight();
            BringDetailToFront();
        }
    }

    /// <summary>
    /// The visible category count varies per machine (and with the owner's
    /// face toggles), so the standing height has to fit the rows actually
    /// shown: grow (never shrink) the collapsed card until no row is
    /// clipped. A deliberate user resize taller than needed is left alone;
    /// the settings-toggle path re-fits exactly via RefreshAfterExternalEdit.
    /// </summary>
    private void FitHeightToContent()
    {
        if (_detailExpanded || _snapshot is null)
        {
            return;
        }
        var needed = NeededFaceHeight();
        if (needed > 0 && Height < needed)
        {
            Height = needed;
        }
    }

    /// <summary>Collapsed height that fits every visible category row, or 0
    /// when there is nothing to lay out yet.</summary>
    private double NeededFaceHeight()
    {
        if (_snapshot is null)
        {
            return 0;
        }
        var visible = RollCallStatusService.VisibleCards(_snapshot, State.HiddenCategories);
        if (visible.Count == 0)
        {
            return 0;
        }
        var innerWidth = Math.Max(48d, Width - 24d);
        var perRow = Math.Max(1, (int)Math.Floor(innerWidth / CellPitch));
        var rows = (int)Math.Ceiling(visible.Count / (double)perRow);
        return 48d + 8d + rows * CellPitch + 10d;
    }

    /// <summary>
    /// The settings page edits State.HiddenCategories in place; this
    /// rebuilds the face from it, re-fits the standing height exactly
    /// (hiding categories shrinks the card — no empty holes), and persists
    /// through the coordinator. An open detail layer is folded first: it
    /// is a temporary peek, and its height math assumes the standing face.
    /// </summary>
    public void RefreshAfterExternalEdit()
    {
        if (_detailExpanded)
        {
            SetDetailExpanded(false);
        }
        RebuildFace();
        var needed = NeededFaceHeight();
        if (needed > 0)
        {
            Height = Math.Max(MinHeight, needed);
        }
        NotifyStateChanged();
    }

    private void RebuildFace()
    {
        var light = RollCallStatusService.OverallLight(_snapshot);
        TotalLamp.Fill = LampBrush(light);
        TotalLampToolTip.Content = _snapshot switch
        {
            null when !_companionDeployed => "跟班芯子未部署",
            null => "还没有点名结果",
            { } snap => $"点名总状态：{snap.Overall}（{snap.ScanTimeText}）"
        };
        if (light == RollCallLight.Red)
        {
            TitleAccentTag.Background = RedBrush;
        }
        else
        {
            TitleAccentTag.ClearValue(Border.BackgroundProperty);
            TitleAccentTag.SetBinding(Border.BackgroundProperty, new Binding(nameof(WidgetHeaderBrush))
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(WidgetWindowBase), 1)
            });
        }

        CategoryHost.Children.Clear();
        if (_snapshot is null)
        {
            return;
        }
        foreach (var card in RollCallStatusService.VisibleCards(_snapshot, State.HiddenCategories))
        {
            CategoryHost.Children.Add(BuildCell(card));
        }
    }

    private Grid BuildCell(RollCallCardEntry card)
    {
        var cell = new Grid
        {
            Width = 54,
            Height = 54,
            Margin = new Thickness(1),
            ToolTip = card.Expected is { } expected
                ? $"{card.Category}：{card.Status}（应到 {expected}、实到 {card.Present}）"
                : $"{card.Category}：{card.Status}（实到 {card.Present}）"
        };
        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var icon = new System.Windows.Shapes.Path
        {
            Data = IconGeometry(card.Category),
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 24,
            Height = 24,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        icon.SetBinding(System.Windows.Shapes.Path.StrokeProperty, WidgetTextBinding());
        stack.Children.Add(icon);

        // The label names the category under its icon; a missing category's
        // label takes the alarm color (red for 缺, orange for 被换) so the
        // red dot reads against a name, not just a glyph.
        var label = new TextBlock
        {
            Text = RollCallStatusService.CategoryLabel(card.Category),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0),
            MaxWidth = 54,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        label.SetResourceReference(TextBlock.FontSizeProperty, "CardFont.Caption");
        var labelBrush = LabelBrush(card);
        if (labelBrush is not null)
        {
            label.Foreground = labelBrush;
        }
        else
        {
            label.SetBinding(TextBlock.ForegroundProperty, WidgetTextBinding());
        }
        stack.Children.Add(label);
        cell.Children.Add(stack);

        var dot = new Ellipse
        {
            Width = 10,
            Height = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 3, 5, 0),
            Fill = LampBrush(RollCallStatusService.CardLight(card)),
            Stroke = Brushes.White,
            StrokeThickness = 1
        };
        cell.Children.Add(dot);
        return cell;
    }

    /// <summary>Label color by category status: alarm states are colored,
    /// everything else keeps the card's normal text brush (null).</summary>
    private static Brush? LabelBrush(RollCallCardEntry card) => card.Status switch
    {
        "缺" => RedBrush,
        "被换" => OrangeBrush,
        "未问到" => YellowBrush,
        _ => null
    };

    private static readonly Dictionary<string, Geometry> IconGeometryCache = [];

    /// <summary>
    /// The drawn icon for one category: Lucide outline artwork (see
    /// RollCallIconArt) parsed once per category and frozen. A parse
    /// failure can never take the card down — it lands on the fallback
    /// artwork, and if even that fails, on an empty geometry.
    /// </summary>
    private static Geometry IconGeometry(string category)
    {
        lock (IconGeometryCache)
        {
            if (IconGeometryCache.TryGetValue(category, out var cached))
            {
                return cached;
            }
            Geometry geometry;
            try
            {
                geometry = Geometry.Parse(RollCallIconArt.GeometryFor(category));
            }
            catch (FormatException)
            {
                try
                {
                    geometry = Geometry.Parse(RollCallIconArt.FallbackGeometry);
                }
                catch (FormatException)
                {
                    geometry = Geometry.Empty;
                }
            }
            if (geometry.CanFreeze)
            {
                geometry.Freeze();
            }
            IconGeometryCache[category] = geometry;
            return geometry;
        }
    }

    private static Brush LampBrush(RollCallLight light) => light switch
    {
        RollCallLight.Green => GreenBrush,
        RollCallLight.Red => RedBrush,
        RollCallLight.Yellow => YellowBrush,
        _ => GrayBrush
    };

    private static Brush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private Binding WidgetTextBinding() => new()
    {
        Path = new PropertyPath(nameof(WidgetTextBrush)),
        RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(WidgetWindowBase), 1)
    };

    // ------------------------------------------------------------------
    // Detail layer: the only place names are written out.

    public void SetDetailExpanded(bool expanded)
    {
        if (_detailExpanded == expanded)
        {
            if (expanded)
            {
                RebuildDetail();
                ApplyDetailHeight();
            }
            return;
        }
        _detailExpanded = expanded;
        DetailToggle.Content = expanded ? "\uE70E" : "\uE70D";
        if (expanded)
        {
            // Suspend the desktop-layer pin before raising: with the pin
            // active it would rewrite the raise to HWND_BOTTOM in the
            // window proc before it ever took effect.
            IsDesktopLayerPinSuspended = true;
            DetailPanel.Visibility = Visibility.Visible;
            RebuildDetail();
            ApplyDetailHeight();
            BringDetailToFront();
        }
        else
        {
            Height = Math.Max(MinHeight, Height - _detailExpandedHeight);
            _detailExpandedHeight = 0;
            DetailScroller.ClearValue(ScrollViewer.HeightProperty);
            DetailPanel.Visibility = Visibility.Collapsed;
            // Leave the topmost band while the pin is still suspended (it
            // would rewrite the demote the same way), then restore the pin.
            LeaveDetailFront();
            IsDesktopLayerPinSuspended = false;
            // Back to the standing card's normal place in the stack. While
            // the shell has the desktop raised this is a no-op (the base
            // keeps the raised state); otherwise the card sinks back below
            // ordinary windows like every other card.
            SendToBack();
        }
    }

    /// <summary>
    /// While the detail layer is open it must sit above the neighbouring
    /// cards — expanded downward it would otherwise slide under the notice
    /// and note cards and its text could not be read. Band-local raises kept
    /// losing to the desktop stacking machinery (surface-slot anchors on
    /// re-render lifts, coordinator re-stacks), so the open layer promotes
    /// the window into the topmost band for exactly as long as it is open
    /// and drops back out on collapse — a scoped pin, not a standing one.
    /// The coordinator calls this again after its stacking passes, whose
    /// ordinary-band lifts would otherwise demote the window mid-pass.
    /// </summary>
    internal void BringDetailToFront()
    {
        if (WindowHandle is var handle && handle != 0)
        {
            NativeMethods.SetWindowPos(
                handle,
                DockNativeMethods.HwndTopmost,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
        }
    }

    /// <summary>Undoes <see cref="BringDetailToFront"/> when the layer closes.</summary>
    private void LeaveDetailFront()
    {
        if (WindowHandle is var handle && handle != 0)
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
    }

    /// <summary>
    /// Snaps the open detail layer to whole lines: the viewport takes the
    /// largest whole-line prefix that fits the cap (or the whole content
    /// when it is shorter), and the card grows by exactly that plus the
    /// panel chrome. Called after every rebuild while open, so a fresh
    /// scan that changes the line count re-fits instead of clipping.
    /// A no-op until the window is laid out, when there is no width yet
    /// to measure wrapped lines against.
    /// </summary>
    private void ApplyDetailHeight()
    {
        if (!_detailExpanded || !IsLoaded)
        {
            return;
        }
        DetailScroller.UpdateLayout();
        var heights = new List<double>(DetailHost.Children.Count);
        foreach (var child in DetailHost.Children)
        {
            if (child is FrameworkElement element)
            {
                heights.Add(element.DesiredSize.Height + element.Margin.Top + element.Margin.Bottom);
            }
        }
        var viewport = RollCallDetailLayout.SnapViewportHeight(
            heights, DetailViewportCap());
        var delta = RollCallDetailLayout.ExpandedDelta(viewport);
        Height = Math.Max(MinHeight, Height + (delta - _detailExpandedHeight));
        DetailScroller.Height = viewport;
        _detailExpandedHeight = delta;
    }

    /// <summary>
    /// The most the open detail viewport may grow on this screen: the
    /// whole list shows at once, so the cap is the space the expanded
    /// card can actually occupy — the standing face plus viewport plus
    /// panel chrome must fit the work area's height and stay above its
    /// bottom edge from where the card sits. Only content taller than
    /// the screen itself falls back to scrolling. WorkArea is the
    /// primary display's; on a secondary display the cap is approximate
    /// in the safe direction (the snap still never lands mid-line).
    /// </summary>
    private double DetailViewportCap()
    {
        var workArea = SystemParameters.WorkArea;
        var standing = Height - _detailExpandedHeight;
        var byHeight = workArea.Height - standing - RollCallDetailLayout.PanelChrome;
        var byBottom = workArea.Bottom - Top - standing - RollCallDetailLayout.PanelChrome;
        return Math.Max(0, Math.Min(byHeight, byBottom));
    }

    private void DetailToggle_Click(object sender, RoutedEventArgs e) =>
        SetDetailExpanded(!_detailExpanded);

    private void RebuildDetail()
    {
        DetailHost.Children.Clear();
        if (_snapshot is null)
        {
            DetailHost.Children.Add(DetailLine(
                _companionDeployed
                    ? "等待跟班首次扫描…"
                    : "跟班芯子未部署：安装目录的 companion 文件夹里没有「硬件点名-芯.exe」。",
                GrayBrush));
            return;
        }

        var snap = _snapshot;
        foreach (var name in snap.Missing)
        {
            DetailHost.Children.Add(DetailLine($"缺件：{name}", RedBrush));
        }
        foreach (var name in snap.Replaced)
        {
            DetailHost.Children.Add(DetailLine($"被换：{name}", RedBrush));
        }
        foreach (var problem in snap.PairProblems)
        {
            DetailHost.Children.Add(DetailLine(problem, RedBrush));
        }
        foreach (var notice in snap.PairNotices)
        {
            DetailHost.Children.Add(DetailLine(notice, YellowBrush));
        }
        if (snap.ScanFailure is { } failure)
        {
            DetailHost.Children.Add(DetailLine($"本轮扫描失败：{failure}", YellowBrush));
        }

        foreach (var row in RollCallStatusService.BuildDetailRows(snap))
        {
            if (row.Status is not ("在" or "新增"))
            {
                continue; // Missing / swapped rows already headline above.
            }
            DetailHost.Children.Add(ItemLine(row));
        }
        foreach (var paired in snap.Paired)
        {
            var name = string.IsNullOrWhiteSpace(paired.PairedName)
                ? $"{paired.ReceiverPid} 接收器的配对设备"
                : paired.PairedName;
            var text = paired.PairedAnswering
                ? paired.BatteryPercent is { } pct
                    ? $"配对：{name} · 电量 {pct}%"
                    : $"配对：{name}"
                : $"配对：{name} · 没问到（睡了/不在场/没电）";
            DetailHost.Children.Add(DetailLine(
                text,
                paired.PairedAnswering ? GreenBrush : YellowBrush));
        }
        if (snap.GpuDirectName is { } direct)
        {
            var verdict = snap.GpuConsistent switch
            {
                true => "一致",
                false => "不一致",
                _ => "无法自动判定"
            };
            DetailHost.Children.Add(DetailLine(
                $"显卡真身核对：账面「{snap.GpuLedgerName}」 vs 直读「{direct}」 · {verdict}",
                snap.GpuConsistent == false ? RedBrush : GreenBrush));
        }

        var footer = snap.HasBaseline
            ? $"扫描 {snap.ScanTimeText} · 应到 {snap.Expected} / 实到 {snap.Present} · 另有 {snap.HiddenCount} 个板载/集线器节点按规则不显示"
            : $"扫描 {snap.ScanTimeText} · 还没有基线（在设置里「存为基线」）· 本轮实扫 {snap.Scanned} 件";
        DetailHost.Children.Add(DetailLine(footer, GrayBrush));
    }

    private Grid DetailLine(string text, Brush lamp)
    {
        var grid = new Grid { Margin = new Thickness(2, 2, 2, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 5, 6, 0),
            Fill = lamp
        });
        var line = new TextBlock
        {
            Text = text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        line.SetBinding(TextBlock.ForegroundProperty, WidgetTextBinding());
        Grid.SetColumn(line, 1);
        grid.Children.Add(line);
        return grid;
    }

    /// <summary>
    /// One present item, one short line: status dot + category + the
    /// companion's display name ("内存 · 威刚 8GB DDR4 3600（A2槽）"). The
    /// serials and parameter strings stay in the status file's detail
    /// layer for settings/diagnostics — on the card they were pure noise
    /// and squeezed the name itself into an ellipsis. An item that is
    /// present but not on the baseline （新增） gets a neutral gray dot
    /// and a （新增） suffix: visible, but never alarm-colored.
    /// </summary>
    private Grid ItemLine(RollCallDetailRow row)
    {
        var isExtra = row.Status == "新增";
        var grid = new Grid { Margin = new Thickness(2, 1, 2, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var dot = new Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            Fill = isExtra ? GrayBrush : GreenBrush
        };
        grid.Children.Add(dot);
        var label = string.IsNullOrWhiteSpace(row.Category) ? row.Name : $"{row.Category} · {row.Name}";
        if (isExtra)
        {
            label += "（新增）";
        }
        var name = new TextBlock
        {
            Text = label,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        name.SetBinding(TextBlock.ForegroundProperty, WidgetTextBinding());
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        return grid;
    }

    // ------------------------------------------------------------------

    private void HideButton_Click(object sender, RoutedEventArgs e) => RequestHide();

    private void TitleEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded && !_isSyncingTitle)
        {
            _changeTimer.Stop();
            _changeTimer.Start();
        }
    }

    private void SyncTitleEditor()
    {
        if (string.Equals(TitleEditor.Text, State.Title, StringComparison.Ordinal))
        {
            return;
        }
        _isSyncingTitle = true;
        try
        {
            TitleEditor.Text = State.Title;
        }
        finally
        {
            _isSyncingTitle = false;
        }
    }
}
