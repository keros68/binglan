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

    internal void QuickAddAndFocus()
    {
        if (State.IsCollapsed)
        {
            SetCollapsed(false, animate: false);
            NotifyStateChanged();
        }
        RaiseAboveDesktop(BingLan.App.Interop.DockNativeMethods.HwndTopmost, topmost: true);
        if (WindowHandle is var handle && handle != 0)
        {
            BingLan.App.Interop.DockNativeMethods.SetForegroundWindow(handle);
        }
        Activate();
        Add_Click(this, new RoutedEventArgs());
        Deactivated += OnQuickAddDeactivated;

        void OnQuickAddDeactivated(object? sender, EventArgs args)
        {
            Deactivated -= OnQuickAddDeactivated;
            ReturnBelowOrdinaryWindows();
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (State.WeeklyView)
        {
            var targetCell = _selectedCellView;
            if (targetCell is null && !_cellsByDate.TryGetValue(DateTime.Today, out targetCell))
            {
                _weekOffset = 0;
                RenderWeekView();
                _cellsByDate.TryGetValue(DateTime.Today, out targetCell);
            }
            if (targetCell is not null)
            {
                SelectCell(targetCell);
                OpenDayPeek(targetCell, FindCellElement(targetCell));
                Dispatcher.BeginInvoke(() => WeekPeekInput.Focus(), DispatcherPriority.Input);
            }
            return;
        }

        CaptureState();
        var item = TodoService.Add(State, string.Empty, DateTime.Today);
        _items.Add(item);
        _pendingFocusItem = item;
        NormalizeTodayList();
        RefreshSummary();
        NotifyStateChanged();

        Dispatcher.BeginInvoke(() =>
        {
            if (TodoList.ItemContainerGenerator.ContainerFromItem(item) is not ContentPresenter presenter)
            {
                return;
            }
            CardMotionAnimator.AnimateItemEnter(presenter);
            var editor = FindVisualChild<System.Windows.Controls.TextBox>(presenter);
            editor?.Focus();
        }, DispatcherPriority.Input);
    }

    private void Completion_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }
        if (sender is FrameworkElement { DataContext: TodoItemState item })
        {
            TodoService.StampCompletion(item);
            var wasCompleted = _completedItemIds.Contains(item.Id);
            if (wasCompleted != item.IsCompleted)
            {
                if (item.IsCompleted)
                {
                    _completedItemIds.Add(item.Id);
                }
                else
                {
                    _completedItemIds.Remove(item.Id);
                }

                _peekDwellTimer?.Stop();
                _peekDwellSource = null;
                if (_peekDragPhase != PeekDragPhase.Idle)
                {
                    CancelPeekDrag();
                }

                CaptureState();
                var orderChanged = TodoService.SinkCompleted(State, item.Id, DateTime.Today);
                orderChanged |= TodoService.NormalizeTodayCompletionOrder(State, DateTime.Today);
                if (orderChanged)
                {
                    SyncObservableOrder(_items, State.Items.OrderBy(x => x.Order).ToList());
                    // The list and calendar day contain the same item instances.
                    if (item.Date is { } movedDate
                        && _cellsByDate.TryGetValue(movedDate, out var movedCell))
                    {
                        SyncObservableOrder(
                            movedCell.Items,
                            State.Items.Where(x => x.Date == movedDate).OrderBy(x => x.Order).ToList());
                        movedCell.RefreshPreview();
                    }
                }
            }
            if (item.Date is { } itemDate && _cellsByDate.TryGetValue(itemDate, out var itemCell))
            {
                itemCell.RefreshPreview();
            }
        }
        ApplyCompletedVisibility();
        RefreshSummary();
        CaptureState();
        NotifyStateChanged();
    }

    private void TodoText_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _textBeforeEdit = (sender as System.Windows.Controls.TextBox)?.Text;
        // The new row has its caret now, so the caret alone decides from here.
        if ((sender as FrameworkElement)?.DataContext is TodoItemState item
            && ReferenceEquals(item, _pendingFocusItem))
        {
            _pendingFocusItem = null;
        }
    }

    // Keyboard focus also leaves when the card deactivates, so a blank row without a
    // caret is pruned even if the user clicks into another app.
    private void TodoText_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        RefreshSummary();
        CaptureState();
        NotifyStateChanged();
        SchedulePruneBlankItems();
    }

    // Schedule debounced persistence while typing so edits are not lost if the session
    // ends or crashes before focus leaves the row.
    private void TodoText_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || sender is not System.Windows.Controls.TextBox { IsKeyboardFocusWithin: true })
        {
            return;
        }
        RefreshSummary();
        NotifyStateChanged();
    }

    private void TodoText_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && sender is System.Windows.Controls.TextBox box && _textBeforeEdit is not null)
        {
            box.Text = _textBeforeEdit;
        }

        if (e.Key is Key.Enter or Key.Escape)
        {
            // Clearing keyboard focus does not raise LostFocus, so save here.
            CaptureState();
            NotifyStateChanged();
            Keyboard.ClearFocus();
            SchedulePruneBlankItems();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Deferred so the row losing focus is not torn down mid focus change; the
    /// caret owner is re-read when the prune runs.
    /// </summary>
    private void SchedulePruneBlankItems() =>
        Dispatcher.BeginInvoke(() => PruneBlankItems(), DispatcherPriority.Input);

    private void PruneBlankItems()
    {
        var typing = Keyboard.FocusedElement is System.Windows.Controls.TextBox { DataContext: TodoItemState focused }
            ? focused
            : null;
        CaptureState();
        // A row just created by + has not received its caret yet, but is about to.
        var removed = TodoService.RemoveBlank(
            State, x => ReferenceEquals(x, typing) || ReferenceEquals(x, _pendingFocusItem));
        if (removed.Count == 0)
        {
            return;
        }

        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase != PeekDragPhase.Idle)
        {
            CancelPeekDrag();
        }
        foreach (var item in removed)
        {
            if (ReferenceEquals(_editingItem, item))
            {
                _editingItem = null;
                _editingOriginalText = null;
                _editingTextBox = null;
            }
            if (ReferenceEquals(_lastMovedItem, item))
            {
                _lastMovedItem = null;
                HideMoveToast(this, EventArgs.Empty);
            }
            _items.Remove(item);
            if (item.Date is { } date && _cellsByDate.TryGetValue(date, out var cell))
            {
                cell.Items.Remove(item);
                cell.RefreshPreview();
            }
            _completedItemIds.Remove(item.Id);
        }
        RefreshSummary();
        CaptureState();
        NotifyStateChanged();
    }

    private void ClearCompleted_Click(object sender, RoutedEventArgs e)
    {
        CaptureState();
        // Only today's completed entries are cleaned; dated history in the weekly
        // view stays until it is deleted one by one.
        var today = DateTime.Today;
        if (!State.WeeklyView && !State.HideCompleted)
        {
            foreach (var item in _todayItems.Where(x => x.IsCompleted && TodoService.BelongsToTodayList(x, today, State.CarryOverIncomplete)))
            {
                if (TodoList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement rowVisual)
                {
                    CardMotionAnimator.AnimateItemExit(rowVisual, TodoMotionOverlay);
                }
            }
        }
        if (TodoService.RemoveCompleted(
                State, x => TodoService.BelongsToTodayList(x, today, State.CarryOverIncomplete)) == 0)
        {
            return;
        }

        _items.Clear();
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase != PeekDragPhase.Idle)
        {
            CancelPeekDrag();
        }
        SyncCompletedSnapshot();
        foreach (var item in State.Items)
        {
            _items.Add(item);
        }
        RefreshSummary();
        NotifyStateChanged();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => Move(sender, -1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => Move(sender, 1);

    private void Move(object sender, int offset)
    {
        if ((sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        CaptureState();
        bool moved;
        DateTime? movedDate = null;
        if (State.WeeklyView && item.Date is { } date)
        {
            moved = TodoService.MoveWithinDate(State, item.Id, offset);
            movedDate = date;
        }
        else
        {
            moved = TodoService.MoveWithinScope(
                State, item.Id, offset, x => TodoService.BelongsToTodayList(x, DateTime.Today, State.CarryOverIncomplete));
        }
        if (!moved)
        {
            return;
        }

        ReloadItems();
        if (movedDate is { } cellDate && _cellsByDate.TryGetValue(cellDate, out var movedCell))
        {
            ResortCell(movedCell);
        }
        NotifyStateChanged();
    }

    private void SetKindToEvent_Click(object sender, RoutedEventArgs e) =>
        SetItemKind(sender, TodoItemKind.Event);

    private void SetKindToTodo_Click(object sender, RoutedEventArgs e) =>
        SetItemKind(sender, TodoItemKind.Todo);

    private void SetKindToCountdown_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        OpenDeadlineEditor(item, convertToCountdown: true);
    }

    private void SetItemKind(object sender, TodoItemKind kind)
    {
        if ((sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        CaptureState();
        if (TodoService.SetKind(State, item.Id, kind))
        {
            RefreshAfterKindOrTimeChange(item);
        }
    }

    private void TogglePersistent_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        CaptureState();
        if (TodoService.SetPersistent(State, item.Id, !item.IsPersistent))
        {
            SyncTodayItems();
            RefreshSummary();
            NotifyStateChanged();
        }
    }

    /// <summary>
    /// Opens a small HH:mm box at the pointer: Enter applies, an empty box clears the
    /// time, Esc or clicking away cancels, and an invalid time keeps the box open.
    /// </summary>
    private void SetTime_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        var box = new System.Windows.Controls.TextBox
        {
            Width = 72,
            MaxLength = 5,
            Padding = new Thickness(4, 2, 4, 2),
            Text = item.Time?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            ToolTip = "输入时间，如 14:30；留空清除"
        };
        System.Windows.Automation.AutomationProperties.SetName(box, "行程时间");
        var accent = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromRgb(0x3E, 0x77, 0xB5));
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            Child = new Border
            {
                Padding = new Thickness(6),
                CornerRadius = new CornerRadius(6),
                Background = System.Windows.Media.Brushes.White,
                BorderBrush = accent,
                BorderThickness = new Thickness(1),
                Child = box
            },
            Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            StaysOpen = false,
            AllowsTransparency = true,
            PlacementTarget = this
        };
        box.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                popup.IsOpen = false;
            }
            else if (args.Key == Key.Enter)
            {
                args.Handled = true;
                if (!TryParseEventTime(box.Text, out var time))
                {
                    box.BorderBrush = System.Windows.Media.Brushes.IndianRed;
                    box.SelectAll();
                    return;
                }
                popup.IsOpen = false;
                CaptureState();
                if (TodoService.SetTime(State, item.Id, time))
                {
                    RefreshAfterKindOrTimeChange(item);
                }
            }
        };
        popup.Opened += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Input);
        // Open after the context menu has closed and released capture; opening during the
        // menu click lets the closing menu dismiss a StaysOpen=false popup at once.
        Dispatcher.BeginInvoke(() => popup.IsOpen = true, DispatcherPriority.Input);
    }

    internal static bool TryParseEventTime(string text, out TimeOnly? time)
    {
        time = null;
        var trimmed = text.Trim().Replace('：', ':');
        if (trimmed.Length == 0)
        {
            return true;
        }
        if (TimeOnly.TryParseExact(trimmed, ["H:mm", "HH:mm"],
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed))
        {
            time = parsed;
            return true;
        }
        return false;
    }

    private void SetTargetDate_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        OpenDeadlineEditor(item);
    }

    internal void OpenDeadlineEditor(TodoItemState item, bool convertToCountdown = false)
    {
        if (DeadlinePopup is { } previous) previous.IsOpen = false;
        var isCountdown = convertToCountdown || item.Kind == TodoItemKind.Countdown;
        var datePicker = new DatePicker
        {
            Language = System.Windows.Markup.XmlLanguage.GetLanguage("zh-CN"),
            SelectedDate = item.DeadlineDate ?? item.Date ?? DateTime.Today,
            SelectedDateFormat = DatePickerFormat.Short,
            Margin = new Thickness(0, 6, 0, 8)
        };
        System.Windows.Automation.AutomationProperties.SetName(datePicker, isCountdown ? "目标日期" : "截止日期");
        var invalidDateInput = false;
        datePicker.DateValidationError += (_, args) =>
        {
            args.ThrowException = false;
            invalidDateInput = true;
        };
        datePicker.GotKeyboardFocus += (_, _) => invalidDateInput = false;
        datePicker.SelectedDateChanged += (_, _) => invalidDateInput = false;
        datePicker.CalendarOpened += (_, _) => invalidDateInput = false;
        datePicker.PreviewTextInput += (_, _) => invalidDateInput = false;
        datePicker.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is Key.Back or Key.Delete) invalidDateInput = false;
        };
        var useTime = new System.Windows.Controls.CheckBox
        {
            Content = "指定时间", IsChecked = item.DeadlineTime is not null,
            VerticalAlignment = VerticalAlignment.Center
        };
        var timeBox = new System.Windows.Controls.TextBox
        {
            Width = 68, MaxLength = 5, Margin = new Thickness(12, 0, 0, 0),
            Padding = new Thickness(4, 2, 4, 2), BorderThickness = new Thickness(1),
            Background = (System.Windows.Media.Brush)FindResource("SettingsInputBrush"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("SettingsInputBorderBrush"),
            Text = item.DeadlineTime?.ToString("HH:mm") ?? "09:00",
            IsEnabled = useTime.IsChecked == true,
            ToolTip = "24 小时制，如 14:30"
        };
        System.Windows.Automation.AutomationProperties.SetName(timeBox, isCountdown ? "目标时间" : "截止时间");
        useTime.Checked += (_, _) => timeBox.IsEnabled = true;
        useTime.Unchecked += (_, _) => timeBox.IsEnabled = false;
        var timeRow = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        timeRow.Children.Add(useTime);
        timeRow.Children.Add(timeBox);
        var error = new System.Windows.Controls.TextBlock
        {
            Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed
        };
        var panel = new System.Windows.Controls.StackPanel { Width = 240 };
        panel.Resources["PrimaryTextBrush"] = FindResource("IceInkBrush");
        panel.Resources["SecondaryTextBrush"] = FindResource("IceMutedInkBrush");
        panel.Resources["WidgetCaretBrush"] = FindResource("IceInkBrush");
        panel.Resources["WidgetDefaultButtonBrush"] = FindResource("SettingsButtonBrush");
        panel.Resources["WidgetDefaultButtonBorderBrush"] = FindResource("SettingsButtonBorderBrush");
        panel.Resources["WidgetButtonHoverBrush"] = FindResource("SettingsControlHoverBrush");
        panel.Resources["WidgetButtonPressedBrush"] = FindResource("SettingsPreviewBrush");
        panel.Resources["CardInteractiveHoverBrush"] = FindResource("SettingsControlHoverBrush");
        panel.Resources["CardInteractivePressedBrush"] = FindResource("SettingsPreviewBrush");
        timeBox.TextChanged += (_, _) => error.Visibility = Visibility.Collapsed;
        panel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = isCountdown ? "倒数日目标" : "待办截止时间", FontWeight = FontWeights.SemiBold
        });
        panel.Children.Add(datePicker);
        panel.Children.Add(timeRow);
        panel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = "不指定时间时按天计算；时间使用本机时区。",
            FontSize = 11, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(error);
        var actions = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0)
        };
        panel.Children.Add(actions);
        var accent = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromRgb(0x3E, 0x77, 0xB5));
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            Child = new Border
            {
                Padding = new Thickness(12),
                CornerRadius = new CornerRadius(8),
                Background = (System.Windows.Media.Brush)FindResource("IcePageBrush"),
                BorderBrush = accent,
                BorderThickness = new Thickness(1),
                Child = panel
            },
            Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            StaysOpen = false,
            AllowsTransparency = true,
            PlacementTarget = this
        };
        System.Windows.Documents.TextElement.SetForeground(panel,
            (System.Windows.Media.Brush)FindResource("IceInkBrush"));
        DeadlinePopup = popup;
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(DeadlinePopup, popup)) DeadlinePopup = null;
        };
        void ShowError(string text)
        {
            error.Text = text;
            error.Visibility = Visibility.Visible;
        }
        void Apply()
        {
            if (invalidDateInput)
            {
                ShowError("请选择有效日期，如 2026-12-31。");
                return;
            }
            var input = FindVisualChild<System.Windows.Controls.Primitives.DatePickerTextBox>(datePicker)?.Text ?? datePicker.Text;
            if (!TryParseTargetDate(input, out var date))
            {
                // Let the native picker parse its own culture-specific display format.
                datePicker.SetCurrentValue(DatePicker.TextProperty, input);
                date = invalidDateInput ? null : datePicker.SelectedDate;
            }
            if (date is null)
            {
                ShowError("请选择有效日期，如 2026-12-31。");
                return;
            }
            TimeOnly? time = null;
            if (useTime.IsChecked == true && (!TryParseEventTime(timeBox.Text, out time) || time is null))
            {
                ShowError("请输入有效时间，如 14:30。");
                return;
            }
            CaptureState();
            if (!State.Items.Contains(item)) { popup.IsOpen = false; return; }
            var oldDate = item.Date;
            if (convertToCountdown) TodoService.SetKind(State, item.Id, TodoItemKind.Countdown);
            TodoService.SetDeadline(State, item.Id, date, time);
            popup.IsOpen = false;
            RefreshAfterDeadlineChange(item, oldDate);
        }
        void AddAction(string text, Action click)
        {
            var button = new System.Windows.Controls.Button
            {
                Content = text, MinWidth = 52, Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 3, 6, 3)
            };
            button.Click += (_, _) => click();
            actions.Children.Add(button);
        }
        if (!isCountdown)
        {
            AddAction("清除", () =>
            {
                CaptureState();
                TodoService.SetDeadline(State, item.Id, null);
                popup.IsOpen = false;
                RefreshAfterDeadlineChange(item, item.Date);
            });
        }
        AddAction("取消", () => popup.IsOpen = false);
        AddAction("确定", Apply);
        panel.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape && !datePicker.IsDropDownOpen)
            {
                args.Handled = true;
                popup.IsOpen = false;
            }
            else if (args.Key == Key.Enter && !datePicker.IsDropDownOpen && Keyboard.FocusedElement is not System.Windows.Controls.Button)
            {
                args.Handled = true;
                Apply();
            }
        };
        popup.Opened += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            datePicker.Focus();
        }, DispatcherPriority.Input);
        // Open after the context menu has closed and released capture; opening during the
        // menu click lets the closing menu dismiss a StaysOpen=false popup at once.
        Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(DeadlinePopup, popup) && IsLoaded) popup.IsOpen = true;
        }, DispatcherPriority.Input);
    }

    private void RefreshAfterDeadlineChange(TodoItemState item, DateTime? previousDate)
    {
        TodoService.NormalizeTodayCompletionOrder(State, DateTime.Today);
        RefreshAfterKindOrTimeChange(item);
        // The target day moved: the day it left must also drop the entry.
        if (previousDate is { } old && old != item.Date && _cellsByDate.TryGetValue(old, out var oldCell))
        {
            ResortCell(oldCell);
        }
    }

    /// <summary>
    /// Parses a countdown target day. Accepts a year ("2026-12-31", "2026/12/31",
    /// "2026.12.31", "2026年12月31日") and bare month-days ("12-31", "12/31", "12.31",
    /// "12月31日"), which mean this year, rolling to the next year once the day has
    /// passed. An empty input clears the target day.
    /// </summary>
    internal static bool TryParseTargetDate(string text, out DateTime? date, DateTime? today = null)
    {
        date = null;
        var now = (today ?? DateTime.Today).Date;
        var trimmed = text.Trim()
            .Replace('－', '-')
            .Replace('／', '/')
            .Replace('．', '.')
            .Replace('。', '.');
        if (trimmed.Length == 0)
        {
            return true;
        }
        if (DateTime.TryParseExact(trimmed, ["yyyy-M-d", "yyyy/M/d", "yyyy.M.d", "yyyy年M月d日"],
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed))
        {
            // "24-12-31" is a typo for 2024, not the year 24.
            if (parsed.Year < 1990)
            {
                return false;
            }
            date = parsed.Date;
            return true;
        }
        // A fixed leap year makes bare February 29 independent of the machine's current year.
        if (DateTime.TryParseExact("2000-" + trimmed, ["yyyy-M-d", "yyyy-M/d", "yyyy-M.d", "yyyy-M月d日"],
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out parsed))
        {
            for (var year = now.Year; year <= Math.Min(9999, now.Year + 8); year++)
            {
                if (parsed.Day > DateTime.DaysInMonth(year, parsed.Month)) continue;
                var candidate = new DateTime(year, parsed.Month, parsed.Day);
                if (candidate < now) continue;
                date = candidate;
                return true;
            }
        }
        return false;
    }

    private void RefreshAfterKindOrTimeChange(TodoItemState item)
    {
        ReloadItems();
        ApplyCompletedVisibility();
        if (item.Date is { } date && _cellsByDate.TryGetValue(date, out var cell))
        {
            ResortCell(cell);
        }
        NotifyStateChanged();
    }

    private void DeleteTodo_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        if (!State.WeeklyView
            && TodoList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement listContainer)
        {
            CardMotionAnimator.AnimateItemExit(listContainer, TodoMotionOverlay);
        }
        else if (State.WeeklyView
            && WeekPeekOverlay.Visibility == Visibility.Visible
            && WeekPeekList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement peekContainer)
        {
            CardMotionAnimator.AnimateItemExit(peekContainer, TodoMotionOverlay);
        }
        if (ReferenceEquals(_editingItem, item))
        {
            _editingItem = null;
            _editingOriginalText = null;
            _editingTextBox = null;
        }
        if (ReferenceEquals(_lastMovedItem, item))
        {
            _lastMovedItem = null;
            HideMoveToast(this, EventArgs.Empty);
        }
        _items.Remove(item);
        if (item.Date is { } date && _cellsByDate.TryGetValue(date, out var cell))
        {
            cell.Items.Remove(item);
        }
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase != PeekDragPhase.Idle)
        {
            CancelPeekDrag();
        }
        _completedItemIds.Remove(item.Id);
        TodoService.Remove(State, item.Id);
        CaptureState();
        RefreshSummary();
        NotifyStateChanged();
    }

    // ------------------------------------------------------------------
    // Linked documents: files or folders an entry keeps one click away.

    // Handled on the row so the text box below never pastes a dropped path into the
    // entry's text.
    private void TodoRow_PreviewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            && (sender as FrameworkElement)?.DataContext is TodoItemState)
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            e.Handled = true;
            return;
        }
        e.Effects = System.Windows.DragDropEffects.None;
    }

    private void TodoRow_PreviewDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            || (sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        e.Handled = true;
        LinkDroppedPaths(item, e.Data);
    }

    /// <summary>Links the files of one drop to an entry; the seam the drop handler uses.</summary>
    internal void LinkDroppedPaths(TodoItemState item, System.Windows.IDataObject data)
    {
        if (data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths
            && TodoService.AddLinkedPaths(item, paths) > 0)
        {
            NotifyStateChanged();
        }
    }

    private void LinkFiles_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "关联文件",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true && TodoService.AddLinkedPaths(item, dialog.FileNames) > 0)
        {
            NotifyStateChanged();
        }
    }

    private void LinkFolders_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "关联文件夹",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true && TodoService.AddLinkedPaths(item, dialog.FolderNames) > 0)
        {
            NotifyStateChanged();
        }
    }

    private void LinkedPath_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is string path)
        {
            _ = OpenLinkedPathAsync(path);
        }
    }

    // A missing target fails quietly: the entry keeps the link, so the user can drop
    // the moved file again instead of losing anything.
    private static async System.Threading.Tasks.Task OpenLinkedPathAsync(string path) =>
        await Services.ShellLauncher.StartAsync(new System.Diagnostics.ProcessStartInfo(path)
        {
            UseShellExecute = true
        });

    private void RemoveLinkedPath_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not string path)
        {
            return;
        }
        if (OwningItem(element) is { } item && TodoService.RemoveLinkedPath(item, path))
        {
            NotifyStateChanged();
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
                centerX >= candidate.Bounds.Left && centerX < candidate.Bounds.Right
                && centerY >= candidate.Bounds.Top && centerY < candidate.Bounds.Bottom)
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
        NotifyStateChanged();
    }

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

    private System.Windows.Controls.ContentPresenter? FindPeekRowContainer(DependencyObject source) =>
        FindRowContainer(source, WeekPeekList);

    private static System.Windows.Controls.ContentPresenter? FindRowContainer(
        DependencyObject? source,
        System.Windows.Controls.ItemsControl list)
    {
        var current = source;
        while (current is not null)
        {
            if (current is System.Windows.Controls.ContentPresenter element
                && list.ItemContainerGenerator.IndexFromContainer(element) >= 0)
            {
                return element;
            }
            if (ReferenceEquals(current, list))
            {
                return null;
            }
            current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                : System.Windows.LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static System.Windows.Controls.Border? PeekRowVisual(System.Windows.DependencyObject container)
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(container);
        for (var index = 0; index < count; index++)
        {
            if (System.Windows.Media.VisualTreeHelper.GetChild(container, index) is System.Windows.Controls.Border border)
            {
                return border;
            }
        }
        return null;
    }

    private void PeekDwellTimer_Tick(object? sender, EventArgs e)
    {
        _peekDwellTimer?.Stop();
        if (_peekDragPhase != PeekDragPhase.Idle
            || ActiveDragList is not { } dragList
            || Mouse.LeftButton == MouseButtonState.Pressed)
        {
            return;
        }
        // Re-validate at fire time: the cursor may have left the window or the
        // row may have moved under it since the countdown started.
        var hovered = _peekDwellSource ?? (Mouse.DirectlyOver as System.Windows.DependencyObject)
            ?? _peekDwellSource;
        if (hovered is null
            || FindRowContainer(hovered, dragList) is not { } container
            || container.Visibility != Visibility.Visible
            || HitsInteractiveChild(hovered, container)
            || container.DataContext is not TodoItemState item)
        {
            return;
        }
        if (ReferenceEquals(dragList, WeekPeekList))
        {
            if (_peekCell is null || !_peekCell.Items.Contains(item))
            {
                return;
            }
            _peekDragCell = _peekCell;
        }
        else
        {
            if (!_items.Contains(item) || !TodoService.BelongsToTodayList(item, DateTime.Today, State.CarryOverIncomplete))
            {
                return;
            }
            _peekDragCell = null;
        }
        _peekDragList = dragList;
        _peekDragItem = item;
        _peekDragContainer = container;
        _peekDragRow = PeekRowVisual(container);
        _peekArmPoint = _peekDwellAnchor;
        _peekPressPoint = _peekArmPoint;
        ArmPeekDrag();
    }

    private void ArmPeekDrag()
    {
        if (_peekDragContainer is null || _peekDragList is null || _peekDragItem is null)
        {
            return;
        }
        _peekDragPhase = PeekDragPhase.HoverArmed;
        // Target matching must read untransformed slot geometry: the dragged
        // row follows the cursor 1:1, so any hit test over live (transformed)
        // positions would keep hitting the dragged row's own band. Snapshot
        // the pristine layout before the first shift is applied.
        var count = _peekDragList.Items.Count;
        _peekSlotTops = new double[count];
        _peekSlotHeights = new double[count];
        for (var index = 0; index < count; index++)
        {
            if (_peekDragList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container
                && container.Visibility == Visibility.Visible)
            {
                _peekSlotTops[index] = container.TranslatePoint(new System.Windows.Point(0, 0), _peekDragList).Y;
                _peekSlotHeights[index] = container.ActualHeight;
            }
        }
        // Z-order and drag transforms live on the generated container (a direct
        // child of the list panel); the lift visuals live on the template Border.
        System.Windows.Controls.Panel.SetZIndex(_peekDragContainer, 100);
        _peekDragContainer.RenderTransform = new System.Windows.Media.TranslateTransform(
            0, ReferenceEquals(_peekDragList, TodoList) ? -1.5 : 0);
        if (_peekDragRow is not null)
        {
            if (ReferenceEquals(_peekDragList, WeekPeekList))
            {
                _peekDragRow.Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
            }
            else
            {
                _peekDragRow.Padding = new System.Windows.Thickness(6.5);
            }
            _peekDragRow.BorderBrush = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromArgb(0xFF, 0x7F, 0xA8, 0xD9));
            _peekDragRow.BorderThickness = new System.Windows.Thickness(1.5);
            _peekDragRow.Cursor = System.Windows.Input.Cursors.SizeAll;
            _peekDragRow.ForceCursor = true;
        }
        _peekFromIndex = _peekDragCell is not null
            ? _peekDragCell.Items.IndexOf(_peekDragItem)
            : _todayItems.IndexOf(_peekDragItem);
        _peekTargetIndex = _peekFromIndex;
        ApplyPeekShifts();
    }

    private void PeekDragContainer_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_peekDragPhase == PeekDragPhase.Dragging)
        {
            SettlePeekDrag();
        }
    }

    private void DoPeekDragMove(System.Windows.Point posInList)
    {
        var deltaY = posInList.Y - _peekPressPoint.Y;
        if (Math.Abs(deltaY) > SystemParameters.MinimumVerticalDragDistance)
        {
            _peekEverDragged = true;
        }
        if (_peekDragContainer?.RenderTransform is System.Windows.Media.TranslateTransform translate)
        {
            translate.Y = deltaY;
        }
        var target = PeekTargetIndexForDragOffset();
        if (target >= 0 && target != _peekTargetIndex)
        {
            _peekTargetIndex = target;
            ApplyPeekShifts();
        }
    }

    // Nearest-slot-center match against the pristine snapshot, with the
    // dragged row's own slot as the baseline candidate: the swap fires only
    // when the dragged row's visual center crosses the midpoint towards a
    // neighbour. Staying at the origin therefore never reorders (zero
    // side-effect on release), the decision is monotonic in the follow
    // offset (no transform feedback), and jumping over several rows in one
    // move lands on the nearest crossed slot.
    private int PeekTargetIndexForDragOffset()
    {
        if (_peekSlotTops is null || _peekSlotHeights is null
            || _peekFromIndex < 0
            || _peekFromIndex >= _peekSlotTops.Length
            || _peekDragContainer?.RenderTransform is not System.Windows.Media.TranslateTransform translate)
        {
            return -1;
        }
        var draggedCenter = _peekSlotTops[_peekFromIndex] + translate.Y + (_peekSlotHeights[_peekFromIndex] / 2);
        var best = _peekFromIndex;
        var bestDistance = Math.Abs(draggedCenter - (_peekSlotTops[_peekFromIndex] + (_peekSlotHeights[_peekFromIndex] / 2)));
        for (var index = 0; index < _peekSlotTops.Length; index++)
        {
            if (index == _peekFromIndex || _peekSlotHeights[index] <= 0)
            {
                continue;
            }
            var distance = Math.Abs(draggedCenter - (_peekSlotTops[index] + (_peekSlotHeights[index] / 2)));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = index;
            }
        }
        return best;
    }

    private void ApplyPeekShifts()
    {
        if (_peekDragContainer is null || _peekDragList is null)
        {
            return;
        }
        // Index-range shift, recomputed from scratch each call (idempotent):
        // rows between the origin and the current target move over by one row
        // height. Never read container positions here — TranslatePoint would
        // include the transforms applied by the previous call and oscillate.
        // Note: In TodoList, the ContentPresenter container wraps the child Border's
        // Margin="2,2,6,3", so _peekSlotHeights[_peekFromIndex] / ActualHeight already
        // includes the 5px vertical row spacing.
        var baseHeight = _peekSlotHeights is not null
            && _peekFromIndex >= 0
            && _peekFromIndex < _peekSlotHeights.Length
            && _peekSlotHeights[_peekFromIndex] > 0
            ? _peekSlotHeights[_peekFromIndex]
            : _peekDragContainer.ActualHeight;
        var rowHeight = ReferenceEquals(_peekDragList, WeekPeekList)
            ? _peekDragContainer.ActualHeight + 4
            : baseHeight;
        for (var index = 0; index < _peekDragList.Items.Count; index++)
        {
            if (_peekDragList.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container
                || container.Visibility != Visibility.Visible
                || container.ActualHeight <= 0)
            {
                continue;
            }
            double shift;
            if (index == _peekFromIndex)
            {
                // The dragged row's transform carries the cursor-follow offset —
                // never touch it here.
                continue;
            }
            else if (_peekFromIndex < _peekTargetIndex)
            {
                shift = index > _peekFromIndex && index <= _peekTargetIndex ? -rowHeight : 0;
            }
            else
            {
                shift = index >= _peekTargetIndex && index < _peekFromIndex ? rowHeight : 0;
            }
            if (container.RenderTransform is System.Windows.Media.TranslateTransform existing)
            {
                existing.Y = shift;
            }
            else
            {
                container.RenderTransform = new System.Windows.Media.TranslateTransform { Y = shift };
            }
        }
    }

    private void SettlePeekDrag()
    {
        // Idle before releasing: releasing raises LostMouseCapture, whose
        // handler must not re-enter settle.
        _peekDragPhase = PeekDragPhase.Idle;
        var dragList = _peekDragList;
        var dragCell = _peekDragCell;
        var dragItem = _peekDragItem;
        var dragContainer = _peekDragContainer;
        var fromIndex = _peekFromIndex;
        var targetIndex = _peekTargetIndex;
        var everDragged = _peekEverDragged;
        var clickPointInContainer = _peekContainerClickPoint;

        ResetPeekDragVisual();
        if (dragContainer is not null)
        {
            dragContainer.LostMouseCapture -= PeekDragContainer_LostMouseCapture;
            dragContainer.ReleaseMouseCapture();
        }
        ClearPeekDragFields();

        if (dragList is null || dragItem is null)
        {
            return;
        }

        if (ReferenceEquals(dragList, WeekPeekList) && dragCell is not null)
        {
            var finalIndex = Math.Clamp(targetIndex, 0, Math.Max(0, dragCell.Items.Count - 1));
            var current = dragCell.Items.IndexOf(dragItem);
            if (finalIndex != fromIndex && current >= 0 && current != finalIndex)
            {
                dragCell.Items.Move(current, finalIndex);
                var nonCellItems = State.Items
                    .Where(x => x.Date != dragCell.Date)
                    .OrderBy(x => x.Order)
                    .ToList();
                nonCellItems.AddRange(dragCell.Items);
                for (var i = 0; i < nonCellItems.Count; i++)
                {
                    nonCellItems[i].Order = i;
                }
                State.Items = nonCellItems;
                if (TodoService.PlaceEventsFirst(State, dragCell.Date))
                {
                    ResortCell(dragCell);
                }
                ReloadItems();
                ApplyCompletedVisibility();
                CaptureState();
                NotifyStateChanged();
            }
            return;
        }

        if (ReferenceEquals(dragList, TodoList))
        {
            var clampedTarget = Math.Clamp(targetIndex, 0, Math.Max(0, _todayItems.Count - 1));
            var targetAnchor = clampedTarget < _todayItems.Count ? _todayItems[clampedTarget] : null;
            var finalIndex = targetAnchor is not null ? _items.IndexOf(targetAnchor) : -1;
            var current = _items.IndexOf(dragItem);
            if (clampedTarget != fromIndex && current >= 0 && finalIndex >= 0 && current != finalIndex)
            {
                CaptureState();
                _items.Move(current, finalIndex);
                for (var i = 0; i < _items.Count; i++)
                {
                    _items[i].Order = i;
                }
                State.Items = _items.ToList();
                if (dragItem.Date is { } itemDate)
                {
                    if (TodoService.PlaceEventsFirst(State, itemDate))
                    {
                        ReloadItems();
                    }
                    if (_cellsByDate.TryGetValue(itemDate, out var cell))
                    {
                        ResortCell(cell);
                    }
                }
                ApplyCompletedVisibility();
                CaptureState();
                NotifyStateChanged();
            }
            else if (!everDragged && dragContainer is not null)
            {
                if (FindVisualChild<System.Windows.Controls.TextBox>(dragContainer) is { } editor)
                {
                    editor.Focus();
                    var pointInEditor = dragContainer.TranslatePoint(clickPointInContainer, editor);
                    var caretIndex = editor.GetCharacterIndexFromPoint(pointInEditor, snapToText: true);
                    if (caretIndex >= 0)
                    {
                        editor.CaretIndex = caretIndex;
                    }
                }
            }
        }
    }

    private void CancelPeekDrag()
    {
        // Idle before releasing so the LostMouseCapture handler stays quiet.
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        _peekDragPhase = PeekDragPhase.Idle;
        ResetPeekDragVisual();
        if (_peekDragContainer is not null)
        {
            _peekDragContainer.LostMouseCapture -= PeekDragContainer_LostMouseCapture;
            _peekDragContainer.ReleaseMouseCapture();
        }
        ClearPeekDragFields();
    }

    private void ClearPeekDragFields()
    {
        _peekDragPhase = PeekDragPhase.Idle;
        _peekDragList = null;
        _peekDragCell = null;
        _peekDragItem = null;
        _peekDragContainer = null;
        _peekDragRow = null;
        _peekSlotTops = null;
        _peekSlotHeights = null;
        _peekEverDragged = false;
    }

    private void ResetPeekDragVisual()
    {
        foreach (var list in new[] { WeekPeekList, TodoList })
        {
            if (list is null)
            {
                continue;
            }
            for (var index = 0; index < list.Items.Count; index++)
            {
                if (list.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container)
                {
                    container.RenderTransform = System.Windows.Media.Transform.Identity;
                    System.Windows.Controls.Panel.SetZIndex(container, 0);
                }
            }
        }
        if (_peekDragRow is not null)
        {
            if (ReferenceEquals(_peekDragList, WeekPeekList))
            {
                _peekDragRow.Background = System.Windows.Media.Brushes.Transparent;
                _peekDragRow.BorderBrush = System.Windows.Media.Brushes.Transparent;
                _peekDragRow.BorderThickness = new System.Windows.Thickness(0);
                _peekDragRow.Cursor = null;
            }
            else
            {
                _peekDragRow.ClearValue(System.Windows.Controls.Border.BackgroundProperty);
                _peekDragRow.ClearValue(System.Windows.Controls.Border.BorderBrushProperty);
                _peekDragRow.ClearValue(System.Windows.Controls.Border.BorderThicknessProperty);
                _peekDragRow.ClearValue(System.Windows.Controls.Border.PaddingProperty);
                _peekDragRow.ClearValue(FrameworkElement.CursorProperty);
            }
            _peekDragRow.ClearValue(FrameworkElement.ForceCursorProperty);
        }
    }

    // The cell lists every entry of the day in a small scroll area; the "+N" chip counts
    // the entries that are not fully in view, so it matches what the cell really shows
    // at the card's size and font scale.
    private void WeekCellScroll_Changed(object sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer { DataContext: WeekCellView cell, Content: ItemsControl list } viewer)
        {
            return;
        }

        // Row chrome around the text: padding 2+2, border 1+1, bottom margin 2.
        const double RowChrome = 8;
        cell.IsCompact = viewer.ViewportHeight < (double)FindResource("TodoFont.CellTwoLines") + RowChrome;

        var hidden = 0;
        foreach (var item in list.Items)
        {
            if (list.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement row
                || row.ActualHeight <= 0)
            {
                continue;
            }
            var top = row.TranslatePoint(new System.Windows.Point(0, 0), viewer).Y;
            if (top < -0.5 || top + row.ActualHeight > viewer.ViewportHeight + 0.5)
            {
                hidden++;
            }
        }
        cell.SetHiddenCount(hidden);
    }

    private void WeekOverflow_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is WeekCellView cell)
        {
            OpenDayPeek(cell, sender as FrameworkElement);
            e.Handled = true;
        }
    }

    private void OpenDayPeek(WeekCellView cell, FrameworkElement? cellElement)
    {
        // Re-opening (day navigation included) regenerates the row containers:
        // any armed lift, pending dwell, or inline edit is stale by definition.
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase != PeekDragPhase.Idle)
        {
            CancelPeekDrag();
        }
        if (_editingItem is not null)
        {
            EndPeekTextEdit(_editingTextBox, revert: false);
        }
        _peekCell = cell;
        WeekPeekTitle.Text = cell.Date.ToString("M月d日") + " · " +
            WeekdayName(cell.Date);
        WeekPeekList.ItemsSource = cell.Items;
        WeekPeekInput.Clear();
        MoveToast.Visibility = Visibility.Collapsed;
        WeekPeekOverlay.Visibility = Visibility.Visible;
        WeekPeekPanel.UpdateLayout();
        UpdateDayPeekBounds(cellElement);
    }

    private void DayPeek_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateDayPeekBounds();

    private void UpdateDayPeekBounds(FrameworkElement? cellElement = null)
    {
        if (_peekCell is null || WeekPeekOverlay.Visibility != Visibility.Visible
            || WeekHost.ActualWidth <= 0 || WeekHost.ActualHeight <= 0)
        {
            return;
        }
        // Bound the whole panel so its header and input retain space while the list scrolls.
        WeekPeekPanel.MaxHeight = WeekHost.ActualHeight;
        cellElement ??= FindCellElement(_peekCell);
        if (cellElement is not null && WeekHost.IsAncestorOf(cellElement))
        {
            var panelWidth = WeekPeekPanel.ActualWidth > 0 ? WeekPeekPanel.ActualWidth : WeekPeekPanel.Width;
            var panelHeight = WeekPeekPanel.ActualHeight > 0 ? WeekPeekPanel.ActualHeight : 140;
            var rect = cellElement.TransformToAncestor(WeekHost)
                .TransformBounds(new Rect(0, 0, cellElement.ActualWidth, cellElement.ActualHeight));
            var left = rect.Right + 6;
            if (left + panelWidth > WeekHost.ActualWidth)
            {
                left = rect.Left - panelWidth - 6;
            }
            left = Math.Clamp(left, 0, Math.Max(0, WeekHost.ActualWidth - panelWidth));
            var top = Math.Clamp(rect.Top, 0, Math.Max(0, WeekHost.ActualHeight - panelHeight));
            Canvas.SetLeft(WeekPeekPanel, left);
            Canvas.SetTop(WeekPeekPanel, top);
        }
    }

    private void CloseDayPeek()
    {
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase != PeekDragPhase.Idle)
        {
            CancelPeekDrag();
        }
        if (_editingItem is not null)
        {
            EndPeekTextEdit(_editingTextBox, revert: false);
        }
        WeekPeekOverlay.Visibility = Visibility.Collapsed;
        WeekPeekList.ItemsSource = null;
        _peekCell = null;
    }

    private void WeekPeekOverlay_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        // With mouse capture active (Dragging) WPF suppresses leave events for
        // other elements, so this only fires while merely hovering — drop the
        // dwell lift when the cursor exits the popup.
        if (_peekDragPhase == PeekDragPhase.HoverArmed)
        {
            CancelPeekDrag();
        }
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
    }

    private void WeekPeekOverlay_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        // Scrolling moves the rows under a stationary cursor: the dwell anchor
        // and the lift's slot snapshot both go stale. Drop the lift and let
        // the scroll proceed. During a drag the snapshot must not go stale at
        // all, so scrolling is suppressed until release.
        if (_peekDragPhase == PeekDragPhase.HoverArmed)
        {
            CancelPeekDrag();
        }
        else if (_peekDragPhase == PeekDragPhase.Dragging)
        {
            e.Handled = true;
        }
        else
        {
            // Idle with a pending dwell: scrolling moved the rows under a
            // stationary cursor, so the running countdown no longer applies
            // to the row now under it — kill it; the next mouse move re-seeds
            // a fresh dwell for that row.
            _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        }
    }

    private void WeekPeekPrevDay_Click(object sender, RoutedEventArgs e) => NavigatePeekDay(-1);

    private void WeekPeekNextDay_Click(object sender, RoutedEventArgs e) => NavigatePeekDay(1);

    private void NavigatePeekDay(int offset)
    {
        if (_peekCell is null)
        {
            return;
        }
        var target = _peekCell.Date.AddDays(offset);
        if (_cellsByDate.TryGetValue(target, out var adjacent))
        {
            SelectCell(adjacent);
            OpenDayPeek(adjacent, FindCellElement(adjacent));
        }
    }

    private void WeekPeekPanel_Click(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void WeekPeekClose_Click(object sender, RoutedEventArgs e) => CloseDayPeek();

    private void WeekPeekInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Enter && _peekCell is not null)
        {
            var text = WeekPeekInput.Text.Trim();
            if (text.Length > 0)
            {
                AddWeeklyItem(_peekCell, text);
            }
            WeekPeekInput.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseDayPeek();
            e.Handled = true;
        }
    }

    private void MoveItemToDate(TodoItemState item, DateTime target, bool isUndo = false, int? restoreOrder = null)
    {
        if (item.Date is not { } from)
        {
            return;
        }
        var previousDayIndex = Math.Max(0, State.Items
            .Where(x => x.Date == from)
            .OrderBy(x => x.Order)
            .ToList()
            .IndexOf(item));
        if (!TodoService.MoveToDate(State, item.Id, target, isUndo ? restoreOrder : null))
        {
            return;
        }
        if (_cellsByDate.TryGetValue(from, out var oldCell))
        {
            oldCell.Items.Remove(item);
            ResortCell(oldCell);
        }
        if (_cellsByDate.TryGetValue(target, out var newCell))
        {
            newCell.Items.Add(item);
            ResortCell(newCell);
        }
        ReloadItems();
        CaptureState();
        NotifyStateChanged();
        if (!isUndo)
        {
            ShowMoveToast($"已移到 {target:M月d日}（{WeekdayName(target)}）", item, from, previousDayIndex);
        }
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

    private void PeekText_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Double-click on a peek row's text unlocks in-place editing for that entry.
        if (e.ClickCount == 2
            && sender is System.Windows.Controls.TextBox { IsReadOnly: true, DataContext: TodoItemState item } editor)
        {
            if (_editingItem is not null && !ReferenceEquals(_editingItem, item))
            {
                EndPeekTextEdit(_editingTextBox, revert: false);
            }
            _editingItem = item;
            _editingOriginalText = item.Text;
            _editingTextBox = editor;
            editor.IsReadOnly = false;
            editor.Focusable = true;
            editor.Cursor = System.Windows.Input.Cursors.IBeam;
            editor.Focus();
            editor.SelectAll();
            e.Handled = true;
        }
    }

    private void PeekText_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            EndPeekTextEdit(sender, revert: true);
            Keyboard.ClearFocus();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            EndPeekTextEdit(sender, revert: false);
            Keyboard.ClearFocus();
        }
    }

    private void PeekText_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_editingTextBox is not null && !ReferenceEquals(sender, _editingTextBox))
        {
            return;
        }
        EndPeekTextEdit(sender, revert: false);
    }

    private void PeekText_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded
            || sender is not System.Windows.Controls.TextBox { IsReadOnly: false, IsKeyboardFocusWithin: true })
        {
            return;
        }
        RefreshSummary();
        NotifyStateChanged();
    }

    private void EndPeekTextEdit(object? sender, bool revert = false)
    {
        if (sender is System.Windows.Controls.TextBox senderBox
            && _editingTextBox is not null
            && !ReferenceEquals(senderBox, _editingTextBox))
        {
            senderBox.IsReadOnly = true;
            senderBox.Focusable = false;
            senderBox.Cursor = System.Windows.Input.Cursors.Arrow;
            return;
        }

        var targetEditor = sender as System.Windows.Controls.TextBox ?? _editingTextBox;
        var item = _editingItem;
        var originalText = _editingOriginalText;
        _editingItem = null;
        _editingOriginalText = null;
        _editingTextBox = null;

        if (revert && item is not null && originalText is not null)
        {
            item.Text = originalText;
            if (targetEditor is not null)
            {
                targetEditor.Text = originalText;
            }
        }

        if (targetEditor is not null)
        {
            targetEditor.IsReadOnly = true;
            targetEditor.Focusable = false;
            targetEditor.Cursor = System.Windows.Input.Cursors.Arrow;
        }

        if (!revert && item is not null && item.Text != originalText)
        {
            RefreshSummary();
            CaptureState();
            NotifyStateChanged();
        }
        SchedulePruneBlankItems();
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

    private void TodoText_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox { ContextMenu: { } menu } editor)
        {
            ConfigureTodoItemContextMenu(menu, editor);
        }
    }

    private void PeekRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // A right-click menu is a different intent: kill any pending dwell
        // countdown and drop an active lift.
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase == PeekDragPhase.HoverArmed)
        {
            CancelPeekDrag();
        }
        if (sender is FrameworkElement row
            && row.ContextMenu is { } menu
            && e.Source is not System.Windows.Controls.TextBox)
        {
            ConfigureTodoItemContextMenu(menu, row);
        }
    }

    private void TodoItemContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.ContextMenu menu)
        {
            ConfigureTodoItemContextMenu(menu, menu.PlacementTarget as FrameworkElement);
        }
    }

    private void TodoItemContextMenu_Closed(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.ContextMenu menu)
        {
            return;
        }

        // Defer cleanup past any click event raised immediately after IsOpen = false so
        // menu handlers still observe the active target, while clearing references once idle.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (menu.IsOpen)
            {
                return;
            }
            foreach (var element in menu.Items)
            {
                if (element is System.Windows.Controls.MenuItem { Tag: "MoveToDate" } moveTo)
                {
                    moveTo.Items.Clear();
                }
                else if (element is System.Windows.Controls.MenuItem { Tag: "TodoTextEditing" } editing)
                {
                    foreach (var subItem in editing.Items.OfType<System.Windows.Controls.MenuItem>())
                    {
                        subItem.CommandTarget = null;
                    }
                }
            }
        });
    }

    private void ConfigureTodoItemContextMenu(System.Windows.Controls.ContextMenu menu, FrameworkElement? target)
    {
        var item = target?.DataContext as TodoItemState ?? menu.DataContext as TodoItemState;
        var editor = target as System.Windows.Controls.TextBox;
        var isListTarget = target is not null && IsDescendantOf(target, TodoList);
        var showMoveTo = !isListTarget && item?.Date is not null;

        foreach (var entry in menu.Items)
        {
            switch (entry)
            {
                case System.Windows.Controls.MenuItem { Tag: "MoveToDate" } moveTo:
                    moveTo.Items.Clear();
                    if (showMoveTo && item?.Date is { } ownDate)
                    {
                        foreach (var (offset, label) in new[] { (1, "明天"), (2, "后天"), (3, "大后天") })
                        {
                            var destination = ownDate.AddDays(offset);
                            var subItem = new System.Windows.Controls.MenuItem
                            {
                                Header = $"{label}（{destination:M月d日} {WeekdayName(destination)}）"
                            };
                            var captured = item;
                            subItem.Click += (_, _) => MoveItemToDate(captured, destination);
                            moveTo.Items.Add(subItem);
                        }
                        moveTo.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        moveTo.Visibility = Visibility.Collapsed;
                    }
                    break;
                case Separator { Tag: "MoveToDateSeparator" } moveSeparator:
                    moveSeparator.Visibility = showMoveTo ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case FrameworkElement { Tag: "ListOnly" } listOnly:
                    listOnly.Visibility = isListTarget ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case Separator { Tag: "TodoTextEditingSeparator" } editSeparator:
                    editSeparator.Visibility = editor is not null ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case System.Windows.Controls.MenuItem { Tag: "TodoTextEditing" } editing:
                    editing.Visibility = editor is not null ? Visibility.Visible : Visibility.Collapsed;
                    foreach (var subItem in editing.Items.OfType<System.Windows.Controls.MenuItem>())
                    {
                        subItem.CommandTarget = editor;
                    }
                    break;
            }
        }
    }

    private static bool IsDescendantOf(DependencyObject? element, DependencyObject ancestor)
    {
        var current = element;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
            current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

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
        CaptureState();
        var item = TodoService.Add(State, text, cell.Date);
        _items.Add(item);
        cell.Items.Add(item);
        if (cell.Date == DateTime.Today)
        {
            NormalizeTodayList();
        }
        RefreshSummary();
        NotifyStateChanged();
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
