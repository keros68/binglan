using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class TodoWidgetWindow : WidgetWindowBase
{
    // 周历窗口周数来自用户设置（1~5，默认 4），随 State 变化即时生效。
    private int WeeklyRowCount => Math.Clamp(State.WeeklyWeekCount, 1, 5);

    // 周数 ≥2 时窗口从上周一始（本周在第二行，历史行为）；1 周窗口必须
    // 含本周，否则整周看不到今天。
    private int WeekWindowBackShift => WeeklyRowCount >= 2 ? 1 : 0;

    private DateTime WeekWindowStart => WeeklyCalendarRules.WeekStartOf(DateTime.Today, State.WeekStartsOnSunday)
        .AddDays(7 * (_weekOffset - WeekWindowBackShift));

    // Minimum card sizes: the weekly grid needs wider columns and taller rows than
    // the today list, which stays comfortable at the card's original minimums.
    private const double ListMinimumWidth = 226;
    private const double WeeklyMinimumWidth = 520;
    private const double ListMinimumHeight = 166;
    // 4 周时与历史值 460 一致；随周数线性伸缩。
    private double WeeklyMinimumHeight => 220 + 60 * WeeklyRowCount;

    // Paging far enough to overflow DateTime.AddDays would throw; a century of weeks
    // is far beyond any real back-tracking session.
    private const int WeeklyOffsetLimit = 5200;

    private readonly ObservableCollection<TodoItemState> _items;
    private readonly ObservableCollection<TodoItemState> _todayItems = [];
    private readonly Dictionary<DateTime, WeekCellView> _cellsByDate = [];
    private string? _textBeforeEdit;
    private int _weekOffset;
    private DayEditWindow? _dayEditor;
    private WeekCellView? _selectedCellView;
    private DateTime? _lastSelectedWeekDate;
    private WeekCellView? _peekCell;
    private TodoItemState? _editingItem;
    private TodoItemState? _pendingFocusItem;
    private string? _editingOriginalText;
    private System.Windows.Controls.TextBox? _editingTextBox;
    private TodoItemState? _lastMovedItem;
    private DateTime _lastMovedFrom;
    private int _lastMovedOrder;
    private DispatcherTimer? _moveToastTimer;
    private (double Left, double Top)? _preWeeklyAnchor;
    private DispatcherTimer? _peekDwellTimer;
    private DispatcherTimer? _todayRefreshTimer;
    internal System.Windows.Controls.Primitives.Popup? DeadlinePopup { get; private set; }
    private DateTime _todayScopeDate = DateTime.Today;
    private System.Windows.Point _peekDwellAnchor;
    private System.Windows.Point _peekArmPoint;
    private WeekCellView? _peekDragCell;
    private TodoItemState? _peekDragItem;
    private System.Windows.Controls.ContentPresenter? _peekDragContainer;
    private System.Windows.Controls.Border? _peekDragRow;
    private System.Windows.Point _peekPressPoint;
    private int _peekFromIndex;
    private int _peekTargetIndex;
    private PeekDragPhase _peekDragPhase = PeekDragPhase.Idle;
    private double[]? _peekSlotTops;
    private double[]? _peekSlotHeights;
    private readonly HashSet<Guid> _completedItemIds = [];
    private readonly CardFoldAnimator _foldAnimator;
    private System.Windows.Controls.ItemsControl? _peekDragList;
    private System.Windows.DependencyObject? _peekDwellSource;
    private System.Windows.Point _peekContainerClickPoint;
    private bool _peekEverDragged;

    private enum PeekDragPhase
    {
        Idle,
        HoverArmed,
        Dragging
    }

    public TodoWidgetWindow(TodoWidgetState state)
    {
        State = state;
        // Nothing is being edited at load, so blank leftovers from earlier sessions go.
        var blanksRemoved = TodoService.RemoveBlank(state).Count > 0;
        var legacyDatesChanged = TodoService.MigrateUndatedItems(state, DateTime.Today) > 0;
        var restoredOrderChanged = TodoService.NormalizeTodayCompletionOrder(state, DateTime.Today);
        _items = new ObservableCollection<TodoItemState>(state.Items.OrderBy(x => x.Order));
        _items.CollectionChanged += (_, _) => SyncTodayItems();
        SyncCompletedSnapshot();
        InitializeComponent();
        _foldAnimator = new CardFoldAnimator(this, BodySurface);
        DataContext = state;
        ApplyAppearance(state.Appearance);
        SetContentFontScale(state.FontScale);
        SetContentFontFamily(state.FontFamily);
        SyncTodayItems();
        _todayItems.CollectionChanged += (_, _) =>
        {
            System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(TodoList)?.ResetChildrenCache();
            UpdateEmptyState(animateReveal: IsLoaded);
        };
        TodoList.ItemContainerGenerator.StatusChanged += (_, _) => ApplyCompletedVisibilityOnContainers();
        ApplyPlacement(state.Placement, state.IsLocked);
        WidgetCornerRadius = state.CornerRadius;
        ApplyViewMode();
        if (state.IsCollapsed)
        {
            SetCollapsed(true);
        }
        ScheduleTodayRefresh();
        if (blanksRemoved || legacyDatesChanged || restoredOrderChanged)
        {
            Loaded += (_, _) => NotifyStateChanged();
        }
    }

    public TodoWidgetState State { get; }

    internal bool IsFoldAnimating => _foldAnimator.IsAnimating;

    internal override bool IsBodyCacheInUse => IsFoldAnimating;

    protected override System.Windows.Controls.TextBox? TitleEditorBox => TitleEditor;

    public override bool ApplyWidgetTitle(string? title, IEnumerable<string>? otherSameKindTitles = null)
    {
        var committed = WidgetTitleRules.CommitUniqueTitle(
            title,
            EditableWidgetTitleKind.Todo,
            otherSameKindTitles ?? SameKindOtherTitles?.Invoke());
        var changed = !string.Equals(State.Title, committed, StringComparison.Ordinal);
        State.Title = committed;
        if (!string.Equals(TitleEditor.Text, committed, StringComparison.Ordinal))
        {
            TitleEditor.Text = committed;
        }
        if (changed)
        {
            NotifyStateChanged();
            NotifyTitleChanged();
        }
        return changed;
    }

    protected override void CommitTitleEdit()
    {
        var previous = State.Title;
        State.Title = WidgetTitleRules.CommitUniqueTitle(
            TitleEditor.Text,
            EditableWidgetTitleKind.Todo,
            SameKindOtherTitles?.Invoke());
        TitleEditor.Text = State.Title;
        NotifyStateChanged();
        if (!string.Equals(previous, State.Title, StringComparison.Ordinal))
        {
            NotifyTitleChanged();
        }
    }

    protected override void OnLockChanged(bool locked)
    {
        State.IsLocked = locked;
    }

    public void CaptureState(bool commitDayEditor = true)
    {
        CopyPlacementTo(State.Placement);
        if (State.IsCollapsed)
        {
            State.Placement.Height = CollapsedHeight;
        }
        State.CornerRadius = WidgetCornerRadius;
        State.Items = _items.OrderBy(x => x.Order).ToList();
        if (commitDayEditor)
        {
            _dayEditor?.CommitPendingChanges();
        }
    }

    // Walks up from a chip control to the row that carries the entry.
    private static TodoItemState? OwningItem(FrameworkElement element)
    {
        var current = (System.Windows.DependencyObject?)element;
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: TodoItemState item })
            {
                return item;
            }
            current = current is System.Windows.Media.Visual
                ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                : System.Windows.LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private void ToggleCompletedVisibility_Click(object sender, RoutedEventArgs e)
    {
        State.HideCompleted = !State.HideCompleted;
        if (State.WeeklyView)
        {
            // The weekly rows read HideCompleted through style triggers, which only
            // re-evaluate when the row containers are rebuilt.
            RenderWeekView();
        }
        else
        {
            ApplyCompletedVisibility();
        }
        RefreshSummary();
        NotifyStateChanged();
    }

    private (double Left, double Top)? _weeklyAppliedPosition;
    private (int Left, int Top)? _preWeeklyAnchorPx;
    private (int Left, int Top)? _weeklyAppliedPositionPx;

    protected override void OnDragEnded()
    {
        var movedInPixels = _weeklyAppliedPositionPx is { } appliedPx
            && WindowHandle is var handle && handle != 0
            && BingLan.App.Interop.DockNativeMethods.GetWindowRect(handle, out var currentPx)
            && (Math.Abs(currentPx.Left - appliedPx.Left) > 1 || Math.Abs(currentPx.Top - appliedPx.Top) > 1);
        var movedInDip = _weeklyAppliedPosition is { } applied
            && (Math.Abs(Left - applied.Left) > 0.5d || Math.Abs(Top - applied.Top) > 0.5d);
        if (movedInPixels || movedInDip)
        {
            _preWeeklyAnchor = null;
            _weeklyAppliedPosition = null;
            _preWeeklyAnchorPx = null;
            _weeklyAppliedPositionPx = null;
        }
        base.OnDragEnded();
    }

    private void ToggleViewMode_Click(object sender, RoutedEventArgs e)
    {
        _foldAnimator.Snap();
        TodoMotionOverlay.Children.Clear();
        var currentWidth = ActualWidth > 0 ? ActualWidth : Width;
        var currentHeight = ActualHeight > 0 ? ActualHeight : Height;
        var currentRect = new CardRect(Left, Top, currentWidth, currentHeight);
        var wasWeekly = State.WeeklyView;
        var handle = WindowHandle;
        BingLan.App.Interop.DockNativeMethods.NativeRect currentNative = default;
        var hasNativeRect = handle != 0
            && BingLan.App.Interop.DockNativeMethods.GetWindowRect(handle, out currentNative);

        // 列表和周历各记一份尺寸：周历会把卡片撑大，切回列表时回到列表离开时的大小
        // （从没记过就用新卡片的默认大小），再切到周历时回到周历上次的大小。
        if (wasWeekly)
        {
            (State.WeeklyWidth, State.WeeklyHeight) = (currentWidth, currentHeight);
        }
        else
        {
            (State.ListWidth, State.ListHeight) = (currentWidth, currentHeight);
            _preWeeklyAnchor = (Left, Top);
            _preWeeklyAnchorPx = hasNativeRect ? (currentNative.Left, currentNative.Top) : null;
        }
        State.WeeklyView = !wasWeekly;
        var defaults = new WindowPlacement();
        var (width, height) = State.WeeklyView
            ? (Math.Max(State.WeeklyWidth > 0 ? State.WeeklyWidth : currentWidth, WeeklyMinimumWidth),
               Math.Max(State.WeeklyHeight > 0 ? State.WeeklyHeight : currentHeight, WeeklyMinimumHeight))
            : State.ListWidth > 0 ? (State.ListWidth, State.ListHeight) : (defaults.Width, defaults.Height);
        var savedAnchor = wasWeekly ? _preWeeklyAnchor : null;
        var savedAnchorPx = wasWeekly ? _preWeeklyAnchorPx : null;
        if (wasWeekly)
        {
            _preWeeklyAnchor = null;
            _weeklyAppliedPosition = null;
            _preWeeklyAnchorPx = null;
            _weeklyAppliedPositionPx = null;
        }
        if (width > 0 && height > 0)
        {
            MinWidth = State.WeeklyView ? WeeklyMinimumWidth : ListMinimumWidth;
            MinHeight = State.WeeklyView ? WeeklyMinimumHeight : ListMinimumHeight;
            if (hasNativeRect && TryResolveTargetMonitor(currentNative) is { } monitor)
            {
                var scale = monitor.Dpi > 0
                    ? monitor.Dpi / 96d
                    : Math.Max(1d, System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX);
                var targetPx = ComputeToggledMonitorPixelBounds(
                    new BingLan.Core.Dock.PixelRect(currentNative.Left, currentNative.Top, currentNative.Right, currentNative.Bottom),
                    width,
                    height,
                    monitor.WorkingArea,
                    scale,
                    savedAnchorPx);
                ApplyPhysicalBoundsTwoPass(handle, targetPx);
                if (State.WeeklyView)
                {
                    _weeklyAppliedPosition = (Left, Top);
                    _weeklyAppliedPositionPx = BingLan.App.Interop.DockNativeMethods.GetWindowRect(handle, out var appliedNative)
                        ? (appliedNative.Left, appliedNative.Top)
                        : (targetPx.Left, targetPx.Top);
                }
            }
            else
            {
                var (nextLeft, nextTop) = TodoViewPlacementRules.ComputeToggledPosition(
                    currentRect,
                    width,
                    height,
                    CurrentWorkAreaDip(),
                    savedAnchor);
                Left = nextLeft;
                Top = nextTop;
                Width = width;
                Height = height;
                if (State.WeeklyView)
                {
                    _weeklyAppliedPosition = (Left, Top);
                }
            }
        }
        ApplyViewMode();
        NotifyStateChanged();
    }

    internal static BingLan.Core.Dock.PixelRect ComputeToggledMonitorPixelBounds(
        BingLan.Core.Dock.PixelRect currentPx,
        double targetWidthDip,
        double targetHeightDip,
        BingLan.Core.Dock.PixelRect workAreaPx,
        double scale,
        (int Left, int Top)? savedAnchorPx)
    {
        var effectiveScale = scale > 0d ? scale : 1d;
        var localCurrent = new CardRect(
            (currentPx.Left - workAreaPx.Left) / effectiveScale,
            (currentPx.Top - workAreaPx.Top) / effectiveScale,
            currentPx.Width / effectiveScale,
            currentPx.Height / effectiveScale);
        var localWorkArea = new CardRect(
            0d,
            0d,
            workAreaPx.Width / effectiveScale,
            workAreaPx.Height / effectiveScale);
        (double Left, double Top)? localAnchor = savedAnchorPx is { } anchor
            ? ((anchor.Left - workAreaPx.Left) / effectiveScale, (anchor.Top - workAreaPx.Top) / effectiveScale)
            : null;
        var (nextLocalLeft, nextLocalTop) = TodoViewPlacementRules.ComputeToggledPosition(
            localCurrent,
            targetWidthDip,
            targetHeightDip,
            localWorkArea,
            localAnchor);
        var leftPx = workAreaPx.Left + (int)Math.Round(nextLocalLeft * effectiveScale);
        var topPx = workAreaPx.Top + (int)Math.Round(nextLocalTop * effectiveScale);
        var widthPx = Math.Max(1, (int)Math.Round(targetWidthDip * effectiveScale));
        var heightPx = Math.Max(1, (int)Math.Round(targetHeightDip * effectiveScale));
        return new BingLan.Core.Dock.PixelRect(leftPx, topPx, leftPx + widthPx, topPx + heightPx);
    }

    private static BingLan.App.Dock.MonitorSnapshot? TryResolveTargetMonitor(
        BingLan.App.Interop.DockNativeMethods.NativeRect native)
    {
        var monitors = BingLan.App.Dock.MonitorCatalog.GetAll();
        if (monitors.Count == 0)
        {
            return null;
        }
        var centerX = (native.Left + native.Right) / 2;
        var centerY = (native.Top + native.Bottom) / 2;
        return monitors.FirstOrDefault(candidate =>
                candidate.Bounds.ContainsPoint(centerX, centerY))
            ?? monitors.FirstOrDefault(candidate => candidate.IsPrimary)
            ?? monitors[0];
    }

    private static void ApplyPhysicalBoundsTwoPass(nint handle, BingLan.Core.Dock.PixelRect target)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (BingLan.App.Interop.DockNativeMethods.GetWindowRect(handle, out var native)
                && new BingLan.Core.Dock.PixelRect(native.Left, native.Top, native.Right, native.Bottom) == target)
            {
                break;
            }
            BingLan.App.Interop.NativeMethods.SetWindowPos(
                handle,
                0,
                target.Left,
                target.Top,
                target.Width,
                target.Height,
                BingLan.App.Interop.NativeMethods.SwpNoZOrder | BingLan.App.Interop.NativeMethods.SwpNoActivate);
        }
    }

    private CardRect CurrentWorkAreaDip()
    {
        var fallback = SystemParameters.WorkArea;
        return new CardRect(fallback.Left, fallback.Top, fallback.Width, fallback.Height);
    }

    // 与分组盒一致：收起成一条标题栏，展开时回到记住的高度。
    private const double CollapsedHeight = 48d;

    private void CollapseButton_Click(object sender, RoutedEventArgs e)
    {
        SetCollapsed(!State.IsCollapsed, animate: true);
        UnfoldedAt = State.IsCollapsed ? null : System.Diagnostics.Stopwatch.GetTimestamp();
        NotifyStateChanged();
    }

    /// <summary>
    /// When the user last unfolded the card, or null. Only then does it hide the cards it opens over:
    /// a to-do card that simply stays open may share its place with another card on purpose.
    /// </summary>
    internal long? UnfoldedAt { get; private set; }

    private UIElement[] FoldBodyElements() =>
        TodoLayout.Children.OfType<FrameworkElement>()
            .Where(element => System.Windows.Controls.Grid.GetRow(element) > 0)
            .Append<UIElement>(TitleDivider)
            .ToArray();

    /// <summary>
    /// Folds the card up to its title bar, or unfolds it to the height it had. A folded
    /// card keeps its width and can still be dragged; only its height is fixed, and the
    /// view toggle and "+" wait until the card unfolds.
    /// </summary>
    internal void SetCollapsed(bool collapsed, bool animate = false)
    {
        if (collapsed && !State.IsCollapsed)
        {
            State.ExpandedHeight = Height;
        }
        State.IsCollapsed = collapsed;
        CollapseButton.Content = collapsed ? "\uE70D" : "\uE70E";
        CollapseButton.ToolTip = collapsed ? "展开待办卡片" : "收起成标题条";
        CollapsedSummaryText.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        RefreshCollapsedSummary();

        var bodyElements = FoldBodyElements();
        if (collapsed)
        {
            // 当日浮层挂在被隐藏的正文里，先断开再收起。
            CloseDayPeek();
            TodoMotionOverlay.Children.Clear();
            // 标题条上只留标题、收起按钮和设置入口：切换视图和新增都要在展开的正文上才有意义。
            ViewModeButton.Visibility = Visibility.Collapsed;
            AddTodoButton.Visibility = Visibility.Collapsed;

            void CommitCollapsedLayout()
            {
                foreach (var element in bodyElements)
                {
                    element.Visibility = Visibility.Collapsed;
                }
                MinHeight = CollapsedHeight;
                MaxHeight = CollapsedHeight;
                Height = CollapsedHeight;
            }

            if (animate && IsLoaded && CardMotionAnimator.IsAnimationEnabled)
            {
                _foldAnimator.BeginCollapse(CollapsedHeight, bodyElements, CommitCollapsedLayout);
            }
            else
            {
                _foldAnimator.Snap();
                CommitCollapsedLayout();
            }
        }
        else
        {
            foreach (var element in bodyElements)
            {
                element.Visibility = Visibility.Visible;
            }
            ViewModeButton.Visibility = Visibility.Visible;
            AddTodoButton.Visibility = Visibility.Visible;
            MaxHeight = double.PositiveInfinity;
            // 先回到收起前的高度，再由 ApplyViewMode 抬到当前视图的最小值。
            Height = Math.Max(ListMinimumHeight, State.ExpandedHeight > 0 ? State.ExpandedHeight : Height);
            ApplyViewMode();
            foreach (var item in _items.Where(x => x.DeadlineDate is not null)) item.RefreshCountdownLabel();

            if (animate && IsLoaded && CardMotionAnimator.IsAnimationEnabled)
            {
                _foldAnimator.BeginExpand(CollapsedHeight, Height, bodyElements);
            }
            else
            {
                _foldAnimator.Snap();
            }
        }
    }

    // Base sizes of the card's reading text at 100%. The 字号缩放 setting scales them
    // together, so the list stays larger than the weekly cells by the same ratio.
    // Buttons and glyphs keep their sizes: they sit in fixed boxes. The cell text's
    // fixed line box scales with it, or wrapped lines would overlap.
    private static readonly (string Key, double Size)[] ScaledFontSizes =
    [
        ("TodoFont.CardTitle", 19),
        ("TodoFont.CardMeta", 12),
        ("TodoFont.EmptyTitle", 15),
        ("TodoFont.ListItem", 14),
        ("TodoFont.CellItem", 12),
        ("TodoFont.CellLineHeight", 16),
        ("TodoFont.CellTwoLines", 32),
        ("TodoFont.Weekday", 11.5),
        ("TodoFont.DayNumber", 13.5),
        ("TodoFont.Lunar", 9.5),
        ("TodoFont.Overflow", 10.5),
        ("TodoFont.WeekRange", 12.5),
        ("TodoFont.PeekTitle", 13),
        ("TodoFont.PeekItem", 12),
        ("TodoFont.Status", 11.5)
    ];

    /// <summary>The todo component's 字号缩放 value, also handed to the day editor.</summary>
    public double ContentFontScale { get; private set; } = 1d;

    /// <summary>The todo component's 字体 choice (or the interface font), also handed to the day editor.</summary>
    public System.Windows.Media.FontFamily ContentFontFamily =>
        (System.Windows.Media.FontFamily)Resources["TodoContentFont"];

    /// <summary>
    /// Applies the 字体 setting to the card's reading text; null restores the interface
    /// font. The app-wide TextBox style pins its font, so the card's editors read this
    /// resource explicitly instead of inheriting it. The title keeps its own title font.
    /// </summary>
    public void SetContentFontFamily(string? fontName)
    {
        var resolved = fontName is { } name && !string.IsNullOrWhiteSpace(name)
            ? InstalledFontCatalog.Resolve(name)
            : null;
        State.FontFamily = resolved;
        Resources["TodoContentFont"] = resolved is not null
            ? InstalledFontCatalog.Create(resolved)
            : (System.Windows.Media.FontFamily)FindResource("UiFont");
    }

    public void SetContentFontScale(double scale)
    {
        ContentFontScale = DesktopExperienceRules.CoerceFontScale(scale);
        State.FontScale = ContentFontScale;
        foreach (var (key, size) in ScaledFontSizes)
        {
            Resources[key] = size * ContentFontScale;
        }
    }

    /// <summary>设置窗口用：调整周历窗口的周数（1~5），立即重排并通知保存。</summary>
    public void SetWeeklyWeekCount(int weeks)
    {
        var clamped = Math.Clamp(weeks, 1, 5);
        if (State.WeeklyWeekCount == clamped)
        {
            return;
        }
        State.WeeklyWeekCount = clamped;
        ApplyViewMode();
        if (State.WeeklyView && !State.IsCollapsed)
        {
            // 修改立即生效：缩小周数后卡片高度也要收回来（最多保留 120 DIP
            // 余量），放大时 ApplyViewMode 已负责抬到最小高度。
            Height = Math.Max(WeeklyMinimumHeight, Math.Min(Height, WeeklyMinimumHeight + 120));
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, EnsureFullyOnScreen);
        }
        NotifyStateChanged();
    }

    /// <summary>设置窗口与周历工具栏共用：调整每周起始日（周一/周日），立即重排并通知保存。</summary>
    public void SetWeekStartsOnSunday(bool weekStartsOnSunday)
    {
        if (State.WeekStartsOnSunday == weekStartsOnSunday)
        {
            return;
        }
        State.WeekStartsOnSunday = weekStartsOnSunday;
        if (State.WeeklyView)
        {
            RenderWeekView();
        }
        NotifyStateChanged();
    }

    /// <summary>设置窗口用：切换是否将前几天未完成的待办自动保留到今日列表。</summary>
    public void SetCarryOverIncomplete(bool carryOverIncomplete)
    {
        if (State.CarryOverIncomplete == carryOverIncomplete)
        {
            return;
        }
        State.CarryOverIncomplete = carryOverIncomplete;
        NormalizeTodayList();
        SyncTodayItems();
        RefreshSummary();
        NotifyStateChanged();
    }

    /// <summary>设置窗口用：切换为待办新开提醒时是否默认附带提示音。</summary>
    public void SetDefaultReminderSound(bool enabled)
    {
        if (State.DefaultReminderSound == enabled)
        {
            return;
        }
        State.DefaultReminderSound = enabled;
        NotifyStateChanged();
    }

    /// <summary>
    /// Refreshes list ordering, completion tracking, weekly cells, and countdown labels after
    /// an external action (such as completing or snoozing from the reminder toast).
    /// </summary>
    internal void RefreshFromExternalTodoMutation()
    {
        _completedItemIds.Clear();
        foreach (var item in State.Items)
        {
            if (item.IsCompleted)
            {
                _completedItemIds.Add(item.Id);
            }
            if (item.DeadlineDate is not null)
            {
                item.RefreshCountdownLabel();
            }
        }
        NormalizeTodayList();
        SyncTodayItems();
        if (State.WeeklyView)
        {
            RenderWeekView();
        }
        RefreshSummary();
    }

    private void WeekCountButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu
        {
            PlacementTarget = WeekCountButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
        };
        for (var weeks = 1; weeks <= 5; weeks++)
        {
            var count = weeks;
            var item = new System.Windows.Controls.MenuItem
            {
                Header = $"{count} 周",
                IsCheckable = true,
                IsChecked = count == WeeklyRowCount
            };
            item.Click += (_, _) => SetWeeklyWeekCount(count);
            menu.Items.Add(item);
        }
        WeekCountButton.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void WeekStartButton_Click(object sender, RoutedEventArgs e) =>
        SetWeekStartsOnSunday(!State.WeekStartsOnSunday);

    private void WeekPrev_Click(object sender, RoutedEventArgs e)
    {
        _weekOffset = Math.Max(_weekOffset - 1, -WeeklyOffsetLimit);
        RenderWeekView();
    }

    private void WeekNext_Click(object sender, RoutedEventArgs e)
    {
        _weekOffset = Math.Min(_weekOffset + 1, WeeklyOffsetLimit);
        RenderWeekView();
    }

    private void WeekToday_Click(object sender, RoutedEventArgs e)
    {
        _weekOffset = 0;
        RenderWeekView();
    }

    private void WeekCellSurface_Click(object sender, MouseButtonEventArgs e)
    {
        // Handled up front: both dispatch paths (header bubble, body scroller
        // re-dispatch) want the event consumed on every branch, including the
        // early returns.
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: WeekCellView cell } surface)
        {
            return;
        }

        if (e.ClickCount >= 2)
        {
            OpenDayEditor(cell);
            e.Handled = true;
            return;
        }

        SelectCell(cell);
        e.Handled = true;
    }

    // The body ScrollViewer marks left-button-down handled (it takes keyboard
    // focus on click, which also painted a focus rectangle inside the cell),
    // so the cell surface handler on the root Border never sees body clicks.
    // Re-dispatch from the ScrollViewer itself, seeing handled events. Row
    // checkbox/delete clicks are excluded defensively: whether they reach
    // this handler depends on WPF's re-raise guard for already-handled
    // MouseLeftButtonDown, and the exclusion keeps cell selection correct
    // under either reading of that mechanism. The weak table maps each cell
    // Border to the scroller it was hooked on; if a template pass ever
    // rebuilt the scroller under a living Border, the hook is refreshed.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DependencyObject, object?> CellScrollHooked = [];

    private void WeekCellSurface_Preview(object sender, MouseButtonEventArgs e)
    {
        if (sender is not System.Windows.Controls.Border border) return;
        if (FindVisualChild<System.Windows.Controls.ScrollViewer>(border) is not { } scroller)
        {
            return;
        }
        if (CellScrollHooked.TryGetValue(border, out var hooked) && ReferenceEquals(hooked, scroller))
        {
            return;
        }
        CellScrollHooked.Remove(border);
        CellScrollHooked.Add(border, scroller);
        scroller.AddHandler(MouseLeftButtonDownEvent,
            new MouseButtonEventHandler((_, e2) =>
            {
                if (e2.OriginalSource is DependencyObject source
                    && HitsInteractiveChild(source, scroller))
                {
                    return;
                }
                WeekCellSurface_Click(border, e2);
            }), handledEventsToo: true);
    }

    // Safe for ContentElement hits (Run/Hyperlink are not Visuals, so
    // VisualTreeHelper would throw on them). A text box being edited counts as
    // interactive: pressing and dragging in it selects text instead of moving the row.
    private static bool HitsInteractiveChild(DependencyObject source, DependencyObject container)
    {
        var current = source;
        while (current is not null && !ReferenceEquals(current, container))
        {
            if (current is System.Windows.Controls.CheckBox
                or System.Windows.Controls.Primitives.ButtonBase
                or System.Windows.Controls.TextBox { IsKeyboardFocusWithin: true })
            {
                return true;
            }
            current = current is System.Windows.Media.Visual
                ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                : System.Windows.LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    // ------------------------------------------------------------------
    // Dwell-lift drag reordering inside the day peek popup.
    // State machine: Idle → HoverArmed(cursor dwells over a row for 300 ms
    // with no button down; row lifts) → Dragging(left button pressed on the
    // armed row; follows the cursor, other rows shift live) → settle on
    // release. Moving the cursor past the drag threshold, leaving the
    // overlay, pressing a checkbox/× or a different row, and Esc all drop
    // the lift; nothing is reordered unless a drag actually moved the row.
    // Row identity is resolved through the item container generator: a hit
    // can land on a TextBoxView/TextBlock whose DataContext is the same todo
    // item, so no hit element may be assumed to be the row visual. Lift
    // visuals (background/border) live on the template-root Border; z-order
    // and drag transforms live on the generated ContentPresenter container.
    // The collection is only moved once, on release. All cancel paths funnel
    // through CancelPeekDrag().
    // ------------------------------------------------------------------
    private System.Windows.Controls.ItemsControl? ActiveDragList
    {
        get
        {
            if (State.WeeklyView)
            {
                return WeekPeekOverlay.Visibility == Visibility.Visible
                    && _peekCell is not null
                    && _editingItem is null
                    ? WeekPeekList
                    : null;
            }

            return ListHost.Visibility == Visibility.Visible && !IsTitleEditing
                ? TodoList
                : null;
        }
    }

    protected override void OnPreviewMouseRightButtonDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase == PeekDragPhase.HoverArmed)
        {
            CancelPeekDrag();
        }
        base.OnPreviewMouseRightButtonDown(e);
    }

    protected override void OnPreviewMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        // Any press is a new intent: a pending dwell countdown must not fire
        // behind it (clicks on nav buttons, ✕, the input box, …).
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        // A press anywhere on the card outside the day peek closes it, and the
        // press still reaches its target (another cell, a header button, …).
        // The toast stays usable for undo; context-menu presses come from their
        // own popup window and never count as outside.
        if (WeekPeekOverlay.Visibility == Visibility.Visible
            && _peekDragPhase != PeekDragPhase.Dragging
            && e.OriginalSource is System.Windows.Media.Visual pressed
            && ReferenceEquals(PresentationSource.FromVisual(pressed)?.RootVisual, this)
            && !WeekPeekPanel.IsAncestorOf(pressed)
            && !MoveToast.IsAncestorOf(pressed))
        {
            CloseDayPeek();
        }
        if (_peekDragPhase != PeekDragPhase.HoverArmed)
        {
            // Idle presses no longer arm anything — only a dwell does.
            return;
        }
        var dragList = _peekDragList;
        if (dragList is null || !ReferenceEquals(dragList, ActiveDragList))
        {
            CancelPeekDrag();
            return;
        }
        if (ReferenceEquals(dragList, WeekPeekList) && (_peekCell is null || _editingItem is not null))
        {
            CancelPeekDrag();
            return;
        }
        // Checkbox / × handle their own clicks: drop the lift, let them work.
        if (_peekDragContainer is not null
            && e.OriginalSource is System.Windows.DependencyObject originalSource
            && HitsInteractiveChild(originalSource, _peekDragContainer))
        {
            CancelPeekDrag();
            return;
        }
        // If the press is no longer over the armed row (the list scrolled or
        // re-laid out under a stationary cursor), drop the lift; a fresh dwell
        // can re-arm on the row now under the cursor.
        if (e.OriginalSource is not System.Windows.DependencyObject pressSource
            || FindRowContainer(pressSource, dragList) is not { } container
            || !ReferenceEquals(container, _peekDragContainer))
        {
            CancelPeekDrag();
            return;
        }
        // The armed item may have left the collection between the dwell tick
        // and this press (toast undo, external refresh): re-validate identity
        // before dragging.
        var validItem = _peekDragItem is TodoItemState armedItem
            && (ReferenceEquals(dragList, WeekPeekList)
                ? _peekCell is not null && _peekCell.Items.Contains(armedItem)
                : _items.Contains(armedItem) && TodoService.BelongsToTodayList(armedItem, DateTime.Today, State.CarryOverIncomplete));
        if (!validItem)
        {
            CancelPeekDrag();
            return;
        }
        // Begin the drag. Capture before the row's TextBox sees the press (it
        // would steal the capture for text selection) and mark the press
        // handled so no child starts a selection or takes focus.
        if (!_peekDragContainer!.CaptureMouse())
        {
            CancelPeekDrag();
            return;
        }
        _peekDragContainer.LostMouseCapture -= PeekDragContainer_LostMouseCapture;
        _peekDragContainer.LostMouseCapture += PeekDragContainer_LostMouseCapture;
        _peekPressPoint = e.GetPosition(dragList);
        _peekContainerClickPoint = e.GetPosition(_peekDragContainer);
        _peekEverDragged = false;
        _peekDragPhase = PeekDragPhase.Dragging;
        e.Handled = true;
    }

    protected override void OnPreviewMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        if (_peekDragPhase == PeekDragPhase.HoverArmed)
        {
            if (_peekDragList is null || !ReferenceEquals(_peekDragList, ActiveDragList))
            {
                CancelPeekDrag();
                return;
            }
            var pos = e.GetPosition(_peekDragList);
            if (Math.Abs(pos.X - _peekArmPoint.X) > SystemParameters.MinimumHorizontalDragDistance
                || Math.Abs(pos.Y - _peekArmPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                // The cursor moved on — the lift was a dwell artifact, drop it;
                // the same event seeds a fresh dwell so stopping right after
                // the move still re-arms per the dwell semantics.
                CancelPeekDrag();
                UpdatePeekDwell(e);
            }
        }
        else if (_peekDragPhase == PeekDragPhase.Dragging)
        {
            if (_peekDragList is null)
            {
                CancelPeekDrag();
                return;
            }
            DoPeekDragMove(e.GetPosition(_peekDragList));
            e.Handled = true;
        }
        else
        {
            UpdatePeekDwell(e);
        }
    }

    protected override void OnPreviewMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_peekDragPhase == PeekDragPhase.Dragging)
        {
            SettlePeekDrag();
        }
    }

    // The row lifts when the cursor dwells over it with no button down: every
    // move beyond the drag threshold restarts the countdown, and the tick
    // re-validates what is actually under the cursor before arming.
    private void UpdatePeekDwell(System.Windows.Input.MouseEventArgs e)
    {
        if (ActiveDragList is not { } dragList
            || Mouse.LeftButton == MouseButtonState.Pressed)
        {
            _peekDwellTimer?.Stop();
        _peekDwellSource = null;
            return;
        }
        if (e.OriginalSource is not System.Windows.DependencyObject source
            || FindRowContainer(source, dragList) is not { } container
            || container.Visibility != Visibility.Visible
            || HitsInteractiveChild(source, container))
        {
            _peekDwellTimer?.Stop();
        _peekDwellSource = null;
            return;
        }
        _peekDwellSource = source;
        var pos = e.GetPosition(dragList);
        if (_peekDwellTimer is { IsEnabled: true }
            && Math.Abs(pos.X - _peekDwellAnchor.X) <= SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(pos.Y - _peekDwellAnchor.Y) <= SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }
        _peekDwellAnchor = pos;
        _peekDwellTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _peekDwellTimer.Tick -= PeekDwellTimer_Tick;
        _peekDwellTimer.Tick += PeekDwellTimer_Tick;
        _peekDwellTimer.Stop();
        _peekDwellTimer.Start();
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        // Any keystroke kills a pending dwell countdown; if a row is hover-armed
        // while the user starts typing, drop the lift without swallowing the key.
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (e.Key != Key.Escape)
        {
            if (_peekDragPhase == PeekDragPhase.HoverArmed)
            {
                CancelPeekDrag();
            }
            return;
        }
        // Esc cancels an active drag first; otherwise closes DayPeek. A row that is
        // only hover-lifted drops the lift and lets Esc reach the text box being edited.
        if (_peekDragPhase == PeekDragPhase.Dragging)
        {
            CancelPeekDrag();
            e.Handled = true;
            return;
        }
        if (_peekDragPhase == PeekDragPhase.HoverArmed)
        {
            CancelPeekDrag();
            if (Keyboard.FocusedElement is System.Windows.Controls.TextBox)
            {
                return;
            }
            e.Handled = true;
            return;
        }
        if (_editingItem is null && WeekPeekOverlay.Visibility == Visibility.Visible)
        {
            CloseDayPeek();
            e.Handled = true;
        }
    }

    protected override void OnDeactivated(EventArgs e)
    {
        // Losing activation kills the pending dwell; an active lift would
        // otherwise persist invisibly. A drag in progress is left to the
        // LostMouseCapture settle path.
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase == PeekDragPhase.HoverArmed)
        {
            CancelPeekDrag();
        }
        // Clicking outside the card is also "somewhere else": close the day peek.
        if (WeekPeekOverlay.Visibility == Visibility.Visible && _peekDragPhase != PeekDragPhase.Dragging)
        {
            CloseDayPeek();
        }
        // No caret survives deactivation, so a new row that never got one goes too.
        _pendingFocusItem = null;
        SchedulePruneBlankItems();
        base.OnDeactivated(e);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel)
        {
            _dayEditor?.Close();
        }
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (DateTime.Today != _todayScopeDate)
        {
            TodayRefreshTimer_Tick(this, EventArgs.Empty);
        }
        foreach (var item in _items.Where(x => x.DeadlineDate is not null)) item.RefreshCountdownLabel();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DeadlinePopup is { } deadlinePopup) deadlinePopup.IsOpen = false;
        DeadlinePopup = null;
        _peekDwellTimer?.Stop();
        _todayRefreshTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase != PeekDragPhase.Idle)
        {
            CancelPeekDrag();
        }
        base.OnClosed(e);
    }

    private void ShowMoveToast(string message, TodoItemState item, DateTime from, int previousOrder)
    {
        _lastMovedItem = item;
        _lastMovedFrom = from;
        _lastMovedOrder = previousOrder;
        MoveToastUndoButton.Visibility = Visibility.Visible;
        MoveToastText.Text = message;
        MoveToast.Visibility = Visibility.Visible;
        _moveToastTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _moveToastTimer.Tick -= HideMoveToast;
        _moveToastTimer.Tick += HideMoveToast;
        _moveToastTimer.Stop();
        _moveToastTimer.Start();
    }

    protected override void PopulateContextMenu(System.Windows.Controls.ContextMenu menu)
    {
        var thisWeek = new System.Windows.Controls.MenuItem { Header = "复制本周周报" };
        thisWeek.Click += (_, _) => CopyWeeklyReport(weeksBack: 0);
        var lastWeek = new System.Windows.Controls.MenuItem { Header = "复制上周周报" };
        lastWeek.Click += (_, _) => CopyWeeklyReport(weeksBack: 1);
        var exportRange = new System.Windows.Controls.MenuItem { Header = "按时间段导出…" };
        exportRange.Click += (_, _) => OpenExportDialog();
        menu.Items.Add(new System.Windows.Controls.Separator());
        menu.Items.Add(thisWeek);
        menu.Items.Add(lastWeek);
        menu.Items.Add(exportRange);
    }

    private void OpenExportDialog()
    {
        CaptureState();
        var dialog = new TodoExportDialog(State) { Owner = this };
        dialog.ShowDialog();
    }

    private void CopyWeeklyReport(int weeksBack)
    {
        CaptureState();
        var weekStart = WeeklyCalendarRules.WeekStartOf(DateTime.Today, State.WeekStartsOnSunday).AddDays(-7 * weeksBack);
        var report = TodoReportRules.BuildWeeklyReport(State, weekStart);
        string message;
        try
        {
            System.Windows.Clipboard.SetText(report);
            message = weeksBack == 0 ? "已复制本周周报" : "已复制上周周报";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            message = "剪贴板正被占用，请稍后重试";
        }

        MoveToastUndoButton.Visibility = Visibility.Collapsed;
        MoveToastText.Text = message;
        MoveToast.Visibility = Visibility.Visible;
        _moveToastTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _moveToastTimer.Tick -= HideMoveToast;
        _moveToastTimer.Tick += HideMoveToast;
        _moveToastTimer.Stop();
        _moveToastTimer.Start();
    }

    private void HideMoveToast(object? sender, EventArgs e)
    {
        _moveToastTimer?.Stop();
        MoveToast.Visibility = Visibility.Collapsed;
    }

    private void ToastUndo_Click(object sender, RoutedEventArgs e)
    {
        if (_lastMovedItem is { } item)
        {
            var from = _lastMovedFrom;
            var order = _lastMovedOrder;
            _lastMovedItem = null;
            HideMoveToast(this, EventArgs.Empty);
            MoveItemToDate(item, from, isUndo: true, restoreOrder: order);
        }
    }

    private static string WeekdayName(DateTime date) =>
        date.DayOfWeek switch
        {
            DayOfWeek.Monday => "周一",
            DayOfWeek.Tuesday => "周二",
            DayOfWeek.Wednesday => "周三",
            DayOfWeek.Thursday => "周四",
            DayOfWeek.Friday => "周五",
            DayOfWeek.Saturday => "周六",
            _ => "周日"
        };

    private void SelectCell(WeekCellView cell)
    {
        if (_selectedCellView == cell)
        {
            return;
        }
        if (_selectedCellView is not null)
        {
            _selectedCellView.IsSelected = false;
        }
        _selectedCellView = cell;
        _lastSelectedWeekDate = cell.Date;
        cell.IsSelected = true;
    }

    private void OpenDayEditor(WeekCellView cell)
    {
        // One day editor at a time; opening another day commits the previous one first.
        _dayEditor?.Close();

        var lines = State.Items
            .Where(x => x.Date == cell.Date)
            .OrderBy(x => x.Order)
            .Select(x => x.Text)
            .Where(text => text.Length > 0)
            .ToList();
        _dayEditor = new DayEditWindow(cell.Date, lines, ContentFontScale, ContentFontFamily) { Owner = this };
        _dayEditor.Committed += (date, committedLines) => CommitDayEditor(date, committedLines);
        _dayEditor.Closed += (_, _) => _dayEditor = null;
        _dayEditor.ShowDialog();
    }

    private void CommitDayEditor(DateTime date, IReadOnlyList<string> lines)
    {
        CaptureState(commitDayEditor: false);
        TodoService.SyncDayItems(State, date, lines);
        if (date == DateTime.Today)
        {
            TodoService.NormalizeTodayCompletionOrder(State, DateTime.Today);
        }
        ReloadItems();
        if (_cellsByDate.TryGetValue(date, out var cell))
        {
            ResortCell(cell);
        }
        RefreshSummary();
        NotifyStateChanged();
    }

    private void AddWeeklyItem(WeekCellView cell, string text)
    {
        var item = AddDatedItem(cell.Date, text);
        if (IsLoaded && WeekPeekOverlay.Visibility == Visibility.Visible)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (WeekPeekOverlay.Visibility == Visibility.Visible
                    && WeekPeekList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement presenter)
                {
                    CardMotionAnimator.AnimateItemEnter(presenter);
                }
            }, DispatcherPriority.Loaded);
        }
    }

    internal TodoItemState AddDatedItem(DateTime date, string text, string? linkedPath = null)
    {
        CaptureState();
        var item = TodoService.Add(State, text, date, linkedPath);
        _items.Add(item);
        if (_cellsByDate.TryGetValue(date, out var cell)) cell.Items.Add(item);
        if (date == DateTime.Today)
        {
            NormalizeTodayList();
        }
        RefreshSummary();
        NotifyStateChanged();
        return item;
    }

    private void ApplyViewMode()
    {
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase != PeekDragPhase.Idle)
        {
            CancelPeekDrag();
        }
        SchedulePruneBlankItems();
        ListHost.Visibility = State.WeeklyView ? Visibility.Collapsed : Visibility.Visible;
        WeekHost.Visibility = State.WeeklyView ? Visibility.Visible : Visibility.Collapsed;
        TodoBodyFooterPanel.FillBody = State.WeeklyView;
        // 按钮标出当前所处视图，点击才切换到另一个；文案跟状态走，不显示切换目标。
        ViewModeButton.Content = State.WeeklyView ? "周历" : "列表";
        ViewModeButton.ToolTip = State.WeeklyView ? "切换到今日列表" : "切换到周历";
        ClearCompletedButton.Visibility = State.WeeklyView ? Visibility.Collapsed : Visibility.Visible;
        // Seven day cells only stay readable when each column has room for text and
        // the five rows have real height; the today list stays comfortable at the
        // card's original minimum size. 折叠成标题条时尺寸先保持不动，展开再按当前视图重算。
        if (!State.IsCollapsed)
        {
            MinWidth = State.WeeklyView ? WeeklyMinimumWidth : ListMinimumWidth;
            MinHeight = State.WeeklyView ? WeeklyMinimumHeight : ListMinimumHeight;
            if (State.WeeklyView)
            {
                // Min sizes alone only clamp later layout passes; widen and raise an
                // already smaller card right away so the grid is usable from frame one.
                Width = Math.Max(Width, WeeklyMinimumWidth);
                Height = Math.Max(Height, WeeklyMinimumHeight);
            }
        }
        if (Resources["TodoItemContextMenu"] is System.Windows.Controls.ContextMenu sharedMenu && !sharedMenu.IsOpen)
        {
            sharedMenu.PlacementTarget = null;
        }
        if (State.WeeklyView)
        {
            TodoList.ItemsSource = null;
            RenderWeekView();
        }
        else
        {
            if (_selectedCellView is not null)
            {
                _lastSelectedWeekDate = _selectedCellView.Date;
            }
            CloseDayPeek();
            WeekRows.ItemsSource = null;
            WeekRows.DataContext = null;
            _cellsByDate.Clear();
            _selectedCellView = null;
            if (!ReferenceEquals(TodoList.ItemsSource, _todayItems))
            {
                TodoList.ItemsSource = _todayItems;
            }
            if (NormalizeTodayList())
            {
                NotifyStateChanged();
            }
            RefreshSummary();
        }
        UpdateEmptyState(animateReveal: false);
        // 变大发生在布局之后，等原生矩形反映新尺寸再把卡片整体收回屏幕内，
        // 靠近屏幕边缘的卡片不会因切到周历而溢出。
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, EnsureFullyOnScreen);
    }

    private void RenderWeekView()
    {
        // One row per seven-day week (Monday- or Sunday-first), sliding one week per page.
        // A new month shows its month on its first day instead of breaking the row.
        var headers = WeeklyCalendarRules.WeekdayHeaders(State.WeekStartsOnSunday);
        TextBlock[] headerControls =
        [
            WeekdayHeader0, WeekdayHeader1, WeekdayHeader2, WeekdayHeader3,
            WeekdayHeader4, WeekdayHeader5, WeekdayHeader6
        ];
        for (var column = 0; column < headerControls.Length; column++)
        {
            headerControls[column].Text = headers[column];
            headerControls[column].FontWeight = WeeklyCalendarRules.IsWeekendColumn(column, State.WeekStartsOnSunday)
                ? FontWeights.Normal
                : FontWeights.Bold;
        }
        WeekCountButton.Content = $"{WeeklyRowCount}周 ▾";
        WeekStartButton.Content = State.WeekStartsOnSunday ? "周日始" : "周一始";

        var firstDayOfWindow = WeekWindowStart;
        var lastDay = firstDayOfWindow.AddDays(7 * WeeklyRowCount - 1);
        WeekRange.Text = $"{firstDayOfWindow:M月d日} – {lastDay:M月d日}";
        WeekTodayButton.Visibility = _weekOffset == 0 ? Visibility.Collapsed : Visibility.Visible;

        var previousSelectedDate = _selectedCellView?.Date ?? _lastSelectedWeekDate;
        var previousPeekDate = _peekCell?.Date;

        _cellsByDate.Clear();
        _selectedCellView = null;
        var rows = new List<WeekRowView>();
        var current = new List<WeekCellView>(7);
        for (var index = 0; index < 7 * WeeklyRowCount; index++)
        {
            var date = firstDayOfWindow.AddDays(index);
            var cell = new WeekCellView
            {
                Date = date,
                DayNumber = date.Day == 1 ? $"{date.Month}月1日" : date.Day.ToString(),
                LunarText = LunarDayText.For(date),
                IsToday = date == DateTime.Today,
                IsWeekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
                HideCompleted = State.HideCompleted
            };
            foreach (var entry in State.Items.Where(x => x.Date == date).OrderBy(x => x.Order))
            {
                cell.Items.Add(entry);
            }
            _cellsByDate[date] = cell;
            current.Add(cell);
            if (current.Count == 7)
            {
                rows.Add(new WeekRowView { Days = current });
                current = new List<WeekCellView>(7);
            }
        }

        WeekRows.DataContext = rows;
        WeekRows.ItemsSource = rows;

        if (previousSelectedDate is { } selDate && _cellsByDate.TryGetValue(selDate, out var restoredSelected))
        {
            SelectCell(restoredSelected);
        }
        if (WeekPeekOverlay.Visibility == Visibility.Visible)
        {
            if (previousPeekDate is { } peekDate && _cellsByDate.TryGetValue(peekDate, out var restoredPeek))
            {
                if (_editingItem is not null)
                {
                    EndPeekTextEdit(_editingTextBox, revert: false);
                }
                _peekCell = restoredPeek;
                WeekPeekList.ItemsSource = restoredPeek.Items;
                Dispatcher.BeginInvoke(() =>
                {
                    if (_peekCell == restoredPeek && WeekPeekOverlay.Visibility == Visibility.Visible)
                    {
                        OpenDayPeek(restoredPeek, FindCellElement(restoredPeek));
                    }
                }, DispatcherPriority.Loaded);
            }
            else
            {
                CloseDayPeek();
            }
        }

        RefreshSummary();
    }

    private void ResortCell(WeekCellView cell)
    {
        var ordered = State.Items
            .Where(x => x.Date == cell.Date)
            .OrderBy(x => x.Order)
            .ToList();
        cell.Items.Clear();
        foreach (var entry in ordered)
        {
            cell.Items.Add(entry);
        }
        RefreshSummary();
    }

    private void SyncCompletedSnapshot()
    {
        _completedItemIds.Clear();
        foreach (var entry in State.Items)
        {
            if (entry.IsCompleted)
            {
                _completedItemIds.Add(entry.Id);
            }
        }
    }

    private bool NormalizeTodayList()
    {
        CaptureState(commitDayEditor: false);
        var orderChanged = TodoService.NormalizeTodayCompletionOrder(State, DateTime.Today);
        if (orderChanged)
        {
            SyncObservableOrder(_items, State.Items.OrderBy(x => x.Order).ToList());
            if (_cellsByDate.TryGetValue(DateTime.Today, out var todayCell))
            {
                SyncObservableOrder(
                    todayCell.Items,
                    State.Items.Where(x => x.Date == DateTime.Today).OrderBy(x => x.Order).ToList());
                todayCell.RefreshPreview();
            }
        }
        ApplyCompletedVisibility();
        return orderChanged;
    }

    private void ScheduleTodayRefresh()
    {
        _todayRefreshTimer ??= new DispatcherTimer();
        _todayRefreshTimer.Tick -= TodayRefreshTimer_Tick;
        _todayRefreshTimer.Tick += TodayRefreshTimer_Tick;
        var now = DateTime.Now;
        _todayRefreshTimer.Interval = TimeSpan.FromMinutes(1) - TimeSpan.FromTicks(now.Ticks % TimeSpan.TicksPerMinute);
        _todayRefreshTimer.Start();
    }

    private void TodayRefreshTimer_Tick(object? sender, EventArgs e)
    {
        _todayRefreshTimer?.Stop();
        if (_dayEditor is not null)
        {
            ScheduleTodayRefresh();
            return;
        }
        var today = DateTime.Today;
        if (today != _todayScopeDate)
        {
            _todayScopeDate = today;
            SchedulePruneBlankItems();
            var changed = NormalizeTodayList();
            if (State.WeeklyView)
            {
                RenderWeekView();
            }
            ApplyCompletedVisibility();
            RefreshSummary();
            if (changed)
            {
                NotifyStateChanged();
            }
        }
        if (IsVisible && !State.IsCollapsed)
        {
            foreach (var item in _items.Where(x => x.DeadlineDate is not null)) item.RefreshCountdownLabel();
        }
        // An entry whose deadline just entered the due-soon window rises in the list.
        if (NormalizeTodayList())
        {
            NotifyStateChanged();
        }
        ScheduleTodayRefresh();
    }

    private static void SyncObservableOrder(
        ObservableCollection<TodoItemState> collection,
        IReadOnlyList<TodoItemState> desiredOrder)
    {
        // A task added from the list can enter an already-rendered calendar cell.
        // Synchronize membership first; Move then preserves the existing row
        // containers and automation peers for tasks that were already present.
        var desiredItems = desiredOrder.ToHashSet();
        for (var index = collection.Count - 1; index >= 0; index--)
        {
            if (!desiredItems.Contains(collection[index]))
            {
                collection.RemoveAt(index);
            }
        }
        for (var targetIndex = 0; targetIndex < desiredOrder.Count; targetIndex++)
        {
            var currentIndex = collection.IndexOf(desiredOrder[targetIndex]);
            if (currentIndex < 0)
            {
                collection.Insert(targetIndex, desiredOrder[targetIndex]);
            }
            else if (currentIndex != targetIndex)
            {
                collection.Move(currentIndex, targetIndex);
            }
        }
    }

    private void ReloadItems()
    {
        SyncCompletedSnapshot();
        SyncObservableOrder(_items, State.Items.OrderBy(x => x.Order).ToList());
        SyncTodayItems();
        RefreshSummary();
    }

    // TodoList binds only to the today slice (_todayItems) so historical dates do not
    // build visual subtrees; completed today rows collapse in place so existing row
    // containers and automation peers remain intact when toggling visibility.
    private void ApplyCompletedVisibility() => SyncTodayItems();

    private void SyncTodayItems()
    {
        var today = DateTime.Today;
        var desired = _items
            .Where(item => TodoService.BelongsToTodayList(item, today, State.CarryOverIncomplete))
            .ToList();
        SyncObservableOrder(_todayItems, desired);
        ApplyCompletedVisibilityOnContainers();
    }

    private void ApplyCompletedVisibilityOnContainers()
    {
        if (TodoList is null)
        {
            return;
        }
        foreach (var item in _todayItems)
        {
            if (TodoList.ItemContainerGenerator.ContainerFromItem(item) is UIElement row)
            {
                row.Visibility = !State.HideCompleted || !item.IsCompleted
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }
    }

    private void UpdateEmptyState(bool animateReveal)
    {
        var showEmpty = !State.WeeklyView && _todayItems.Count == 0;
        var becameEmpty = showEmpty && TodoEmptyState.Visibility != Visibility.Visible;
        TodoEmptyState.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
        TodoFooterBorder.Visibility = showEmpty ? Visibility.Collapsed : Visibility.Visible;
        TodoBodyFooterPanel.FillBody = State.WeeklyView || showEmpty;
        if (becameEmpty && animateReveal && IsLoaded)
        {
            CardMotionAnimator.AnimateEmptyStateReveal(TodoEmptyState);
        }
        else if (showEmpty)
        {
            TodoEmptyState.BeginAnimation(UIElement.OpacityProperty, null);
            TodoEmptyState.Opacity = 1d;
        }
    }

    internal void RefreshCollapsedSummary()
    {
        DateTime? weekStart = null;
        DateTime? weekEnd = null;
        if (State.WeeklyView)
        {
            var firstMonday = WeekWindowStart;
            weekStart = firstMonday;
            weekEnd = firstMonday.AddDays(7 * WeeklyRowCount - 1);
        }

        CollapsedSummaryText.Text = CardFoldSummaryRules.FormatTodoSummary(
            _items,
            State.WeeklyView,
            DateTime.Today,
            weekStart,
            weekEnd,
            State.CarryOverIncomplete);
    }

    // A blank row only exists while it is being typed into (blanks are pruned once
    // the caret leaves), and it is not a task, so it is left out of the count.
    private void RefreshSummary()
    {
        CompletedVisibilityButton.Content = State.HideCompleted ? "显示已完成" : "隐藏已完成";
        RefreshCollapsedSummary();

        if (State.WeeklyView)
        {
            var firstMonday = WeekWindowStart;
            var lastDay = firstMonday.AddDays(7 * WeeklyRowCount - 1);
            var written = _items
                .Where(x => !string.IsNullOrWhiteSpace(x.Text)
                    && x.Date is { } date && date >= firstMonday && date <= lastDay)
                .ToList();
            SummaryText.Text = written.Count == 0 ? "这段时间还没有记录" : CompletionSummary(written);
            return;
        }

        var today = DateTime.Today;
        var listed = _items
            .Where(x => !string.IsNullOrWhiteSpace(x.Text)
                && TodoService.BelongsToTodayList(x, today, State.CarryOverIncomplete))
            .ToList();
        SummaryText.Text = listed.Count == 0 ? "写下第一条待办" : CompletionSummary(listed);
        ClearCompletedButton.IsEnabled = _items.Any(x => x.IsCompleted && TodoService.BelongsToTodayList(x, today, State.CarryOverIncomplete));
    }

    // Events and countdowns cannot be completed, so the done/total count covers to-dos only.
    internal static string CompletionSummary(IReadOnlyCollection<TodoItemState> entries)
    {
        var todos = entries.Where(x => x.Kind == TodoItemKind.Todo).ToList();
        if (todos.Count > 0)
        {
            return $"{todos.Count(x => x.IsCompleted)}/{todos.Count} 已完成";
        }
        var events = entries.Count(x => x.Kind == TodoItemKind.Event);
        var countdowns = entries.Count(x => x.Kind == TodoItemKind.Countdown);
        var markers = new[] { (events, "行程"), (countdowns, "倒数日") };
        return string.Join("、", markers.Where(x => x.Item1 > 0).Select(x => $"{x.Item1} 项{x.Item2}"));
    }

    private FrameworkElement? FindCellElement(WeekCellView cell) =>
        FindVisualDescendantWhere<System.Windows.Controls.Border>(
            WeekRows, border => ReferenceEquals(border.DataContext, cell));

    private static T? FindVisualDescendantWhere<T>(DependencyObject parent, Func<T, bool> predicate) where T : DependencyObject
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match && predicate(match))
            {
                return match;
            }
            if (FindVisualDescendantWhere(child, predicate) is { } descendant)
            {
                return descendant;
            }
        }
        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T result)
            {
                return result;
            }
            var descendant = FindVisualChild<T>(child);
            if (descendant is not null)
            {
                return descendant;
            }
        }
        return null;
    }
}
