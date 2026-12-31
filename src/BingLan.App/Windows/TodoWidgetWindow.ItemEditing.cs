using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class TodoWidgetWindow
{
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
        // Compact 3-4 digit wall-clock entry (e.g., "930" -> 09:30, "1430" -> 14:30).
        if ((trimmed.Length == 3 || trimmed.Length == 4)
            && trimmed.All(char.IsAsciiDigit))
        {
            var split = trimmed.Length - 2;
            var hour = int.Parse(trimmed[..split], System.Globalization.CultureInfo.InvariantCulture);
            var minute = int.Parse(trimmed[split..], System.Globalization.CultureInfo.InvariantCulture);
            if (hour is >= 0 and <= 23 && minute is >= 0 and <= 59)
            {
                time = new TimeOnly(hour, minute);
                return true;
            }
        }
        return false;
    }

    private void DeadlineLabel_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TodoItemState item)
        {
            return;
        }
        e.Handled = true;
        OpenDeadlineEditor(item);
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
            Width = 72, MaxLength = 5, Margin = new Thickness(12, 0, 0, 0),
            Padding = new Thickness(4, 2, 4, 2), BorderThickness = new Thickness(1),
            Background = (System.Windows.Media.Brush)FindResource("SettingsInputBrush"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("SettingsInputBorderBrush"),
            Text = item.DeadlineTime?.ToString("HH:mm") ?? "09:00",
            IsEnabled = useTime.IsChecked == true,
            ToolTip = "24 小时制，如 14:30 或 1430"
        };
        System.Windows.Automation.AutomationProperties.SetName(timeBox, isCountdown ? "目标时间" : "截止时间");

        // Use ToggleButton (not CheckBox) so UI tests targeting the single time CheckBox remain unambiguous.
        var reminderToggle = new System.Windows.Controls.Primitives.ToggleButton
        {
            Content = "到点提醒",
            IsChecked = item.ReminderEnabled,
            IsEnabled = useTime.IsChecked == true,
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 12,
            ToolTip = "到点在屏幕角落显示不抢焦点的轻提醒（全屏、免打扰或专注助手期间不打扰）"
        };
        System.Windows.Automation.AutomationProperties.SetName(reminderToggle, "到点提醒");
        var soundToggle = new System.Windows.Controls.Primitives.ToggleButton
        {
            Content = "提示音",
            IsChecked = item.ReminderSound,
            IsEnabled = useTime.IsChecked == true && item.ReminderEnabled,
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 12,
            ToolTip = "到点同时播放柔和提示音"
        };
        System.Windows.Automation.AutomationProperties.SetName(soundToggle, "到点提示音");

        void SyncReminderControls()
        {
            var timed = useTime.IsChecked == true;
            timeBox.IsEnabled = timed;
            reminderToggle.IsEnabled = timed;
            soundToggle.IsEnabled = timed && reminderToggle.IsChecked == true;
        }

        useTime.Checked += (_, _) => SyncReminderControls();
        useTime.Unchecked += (_, _) => SyncReminderControls();
        reminderToggle.Checked += (_, _) =>
        {
            if (State.DefaultReminderSound)
            {
                soundToggle.IsChecked = true;
            }
            SyncReminderControls();
        };
        reminderToggle.Unchecked += (_, _) => SyncReminderControls();

        var timeRow = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        timeRow.Children.Add(useTime);
        timeRow.Children.Add(timeBox);

        var reminderRow = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            Margin = new Thickness(0, 8, 0, 0)
        };
        reminderRow.Children.Add(reminderToggle);
        reminderRow.Children.Add(soundToggle);

        var error = new System.Windows.Controls.TextBlock
        {
            Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed
        };
        var panel = new System.Windows.Controls.StackPanel { Width = 276 };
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
            Text = isCountdown ? "倒数日目标与提醒" : "待办日期与提醒", FontWeight = FontWeights.SemiBold
        });

        var (timedPresets, datePresets) = TodoReminderRules.BuildQuickPresets(DateTime.Now);
        System.Windows.Controls.WrapPanel BuildPresetRow(IReadOnlyList<TodoDeadlinePreset> presets, Thickness margin)
        {
            var row = new System.Windows.Controls.WrapPanel { Margin = margin };
            foreach (var preset in presets)
            {
                var captured = preset;
                var chip = new System.Windows.Controls.Button
                {
                    Content = captured.Label,
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(0, 0, 5, 4),
                    FontSize = 12,
                    MinWidth = 0
                };
                chip.Click += (_, _) =>
                {
                    // Recompute relative presets at click time so leaving the popup open never yields stale times.
                    var (freshTimed, freshDates) = TodoReminderRules.BuildQuickPresets(DateTime.Now);
                    var livePreset = freshTimed.Concat(freshDates)
                        .FirstOrDefault(candidate => candidate.Key == captured.Key)
                        ?? captured;
                    invalidDateInput = false;
                    error.Visibility = Visibility.Collapsed;
                    datePicker.SelectedDate = livePreset.Date;
                    if (livePreset.Time is { } presetTime)
                    {
                        var wasReminderOn = reminderToggle.IsChecked == true;
                        useTime.IsChecked = true;
                        timeBox.Text = presetTime.ToString("HH:mm");
                        if (livePreset.EnablesReminder)
                        {
                            reminderToggle.IsChecked = true;
                            if (!wasReminderOn && State.DefaultReminderSound)
                            {
                                soundToggle.IsChecked = true;
                            }
                        }
                    }
                    SyncReminderControls();
                };
                row.Children.Add(chip);
            }
            return row;
        }
        panel.Children.Add(BuildPresetRow(timedPresets, new Thickness(0, 8, 0, 0)));
        panel.Children.Add(BuildPresetRow(datePresets, new Thickness(0, 0, 0, 2)));
        panel.Children.Add(datePicker);
        panel.Children.Add(timeRow);
        panel.Children.Add(reminderRow);
        panel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = "不指定时间时按天计算；到点提醒需勾选指定时间，全屏或免打扰时静默。",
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
                ShowError("请输入有效时间，如 14:30 或 1430。");
                return;
            }
            if (time is { } reminderTime && reminderToggle.IsChecked == true
                && TodoReminderRules.IsNewReminderInPast(item, date.Value, reminderTime, DateTime.Now))
            {
                ShowError("提醒时间已过，请选择以后的时间，或关闭“到点提醒”。");
                return;
            }
            CaptureState();
            if (!State.Items.Contains(item)) { popup.IsOpen = false; return; }
            var oldDate = item.Date;
            if (convertToCountdown) TodoService.SetKind(State, item.Id, TodoItemKind.Countdown);
            TodoService.SetDeadline(State, item.Id, date, time);
            TodoService.SetReminder(
                State,
                item.Id,
                enabled: time is not null && reminderToggle.IsChecked == true,
                sound: time is not null && reminderToggle.IsChecked == true && soundToggle.IsChecked == true);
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
}
