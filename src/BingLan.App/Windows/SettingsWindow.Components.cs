using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.Core.Models;
using BingLan.Core.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using TextBox = System.Windows.Controls.TextBox;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private readonly HashSet<WidgetWindowBase> _observedTitleWindows = [];
    private ScrollViewer? _componentListScrollViewer;
    private bool _loadingTitleEditor;
    private bool _committingTitleEditor;
    private (TodoWidgetWindow Window, string OriginalTitle, string Draft)? _todoTitleEdit;

    // The WPF TextBox binding defers source updates during IME composition.
    public string TodoTitleDraft
    {
        get => _todoTitleEdit?.Draft ?? string.Empty;
        set
        {
            if (_loadingTitleEditor || _committingTitleEditor || _isClosed
                || _selectedComponentEntry is not { Kind: DesktopComponentKind.Todo, Window: TodoWidgetWindow todo })
            {
                return;
            }

            var originalTitle = todo.State.Title;
            if (_todoTitleEdit is { } edit && edit.Window == todo)
            {
                originalTitle = edit.OriginalTitle;
            }
            else if (string.Equals(value, originalTitle, StringComparison.Ordinal))
            {
                return;
            }

            _todoTitleEdit = (todo, originalTitle, value);
            if (WidgetTitleRules.CommitTitle(value, string.Empty).Length > 0)
            {
                ApplyTitleEditorForWindow(todo, SelectedComponentTitleEditor, value, normalizeEditor: false);
            }
        }
    }

    private void InitializeComponentsPageEnhancements()
    {
        DesktopComponentList.Loaded += (_, _) =>
        {
            HookComponentListScrollViewer();
            ScheduleComponentListOverflowUpdate();
            if (DesktopComponentList.SelectedItem is DesktopComponentSettingsEntry selected)
            {
                ScrollSelectedComponentIntoView(selected);
            }
        };
        DesktopComponentList.SizeChanged += (_, _) => ScheduleComponentListOverflowUpdate();
    }

    private void SpectrumBarWidth_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingComponentEditor || SpectrumBarWidthValueText is null
            || _selectedComponentEntry?.Kind != DesktopComponentKind.AudioVisualizer)
        {
            return;
        }
        SpectrumBarWidthValueText.Text = $"{SpectrumBarWidthSlider.Value * 100:0}%";
        _componentApplyTimer.Stop();
        ApplySelectedComponent(refreshList: false);
    }

    private void SpectrumStyle_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingComponentEditor || SpectrumBarWidthRow is null
            || _selectedComponentEntry?.Kind != DesktopComponentKind.AudioVisualizer)
        {
            return;
        }
        UpdateSpectrumStyleEditor();
        _componentApplyTimer.Stop();
        ApplySelectedComponent(refreshList: false);
    }

    private void SpectrumBaseline_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingComponentEditor || _selectedComponentEntry?.Kind != DesktopComponentKind.AudioVisualizer)
        {
            return;
        }
        UpdateSpectrumStyleEditor();
        _componentApplyTimer.Stop();
        ApplySelectedComponent(refreshList: false);
    }

    private void SpectrumBaselineThickness_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingComponentEditor || SpectrumBaselineThicknessText is null
            || _selectedComponentEntry?.Kind != DesktopComponentKind.AudioVisualizer)
        {
            return;
        }
        SpectrumBaselineThicknessText.Text = $"{SpectrumBaselineThicknessSlider.Value:0.##} px";
        _componentApplyTimer.Stop();
        ApplySelectedComponent(refreshList: false);
    }

    private void UpdateSpectrumStyleEditor()
    {
        var style = (AudioSpectrumStyle)SpectrumStyleSelector.SelectedIndex;
        var barStyle = style != AudioSpectrumStyle.Curve;
        var baseline = SpectrumBaselineCheckBox.IsChecked == true;
        SpectrumBarWidthRow.Visibility = barStyle ? Visibility.Visible : Visibility.Collapsed;
        SpectrumBaselineRow.Visibility = SpectrumBarWidthRow.Visibility;
        SpectrumBaselineThicknessRow.Visibility = SpectrumBarWidthRow.Visibility;
        SpectrumBaselineThicknessRow.IsEnabled = baseline;
        SpectrumStyleRow.Description = style switch
        {
            AudioSpectrumStyle.Curve => "播放时显示连续曲线，静音时淡出",
            AudioSpectrumStyle.Mirror => baseline
                ? "静音时显示居中短线，播放时音柱上下展开"
                : "静音时留白，播放时音柱上下展开",
            _ => baseline
                ? "静音时显示一条细线，播放时音柱向上伸展"
                : "静音时留白，播放时音柱向上伸展"
        };
    }

    private static bool CanKeepCentered(DesktopComponentKind kind) =>
        kind is DesktopComponentKind.TimeDate or DesktopComponentKind.AudioVisualizer;

    private void ResetSpectrumBarWidth_Click(object sender, RoutedEventArgs e) =>
        SpectrumBarWidthSlider.Value = DesktopExperienceRules.DefaultSpectrumBarWidth;

    private FileBoxWindow? _settingsRevealedFileBox;

    private void UpdateSettingsRevealedFileBox(FileBoxWindow? target)
    {
        if (ReferenceEquals(_settingsRevealedFileBox, target))
        {
            return;
        }
        _settingsRevealedFileBox?.SetSettingsRevealed(false);
        _settingsRevealedFileBox = target;
        _settingsRevealedFileBox?.SetSettingsRevealed(true);
    }

    internal void RefreshWidgetsAfterGroupChange(FileBoxWindow? preferred)
    {
        if (_isClosed)
        {
            return;
        }
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => RefreshWidgetsAfterGroupChange(preferred));
            return;
        }
        RefreshComponentList(
            preferredWindow: preferred ?? _selectedComponentEntry?.Window,
            preferredKind: preferred is null ? _selectedComponentEntry?.Kind : null);
        RefreshUnclaimedDesktopSettings();
        if (IsMultiScreenActive)
        {
            RefreshMultiScreenTopologyBarsOnly();
        }
    }

    private void OnObservedFileBoxActiveTabSwitching(FileBoxWindow box)
    {
        if (!_isClosed && ReferenceEquals(_selectedComponentEntry?.Window, box)
            && !string.Equals(SelectedWidgetTitleEditor.Text, box.State.Title, StringComparison.Ordinal))
        {
            CommitPendingTitleEdits();
        }
    }

    private void OnObservedFileBoxActiveTabChanged(FileBoxWindow box)
    {
        if (_isClosed || _loadingViewMode)
        {
            return;
        }
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnObservedFileBoxActiveTabChanged(box));
            return;
        }

        UpdateComponentEntryNameInList(box, GetWidgetListDisplayName(box));
        if (ReferenceEquals(_selectedComponentEntry?.Window, box))
        {
            LoadFileBoxViewMode(box);
            LoadFileBoxCollect(box);
            UpdateSelectedWidgetHeaderBarState(_selectedComponentEntry);
        }
    }

    private void UnsubscribeObservedWidgetTitles()
    {
        UpdateSettingsRevealedFileBox(null);
        foreach (var window in _observedTitleWindows)
        {
            window.TitleChanged -= OnObservedWidgetTitleChanged;
            if (window is FileBoxWindow box)
            {
                box.ActiveTabSwitching -= OnObservedFileBoxActiveTabSwitching;
                box.ActiveTabChanged -= OnObservedFileBoxActiveTabChanged;
                box.WidgetChanged -= OnObservedFileBoxStateChanged;
                box.EdgeDockStateChanged -= OnObservedFileBoxEdgeDockToggled;
            }
        }
        _observedTitleWindows.Clear();
    }

    private void OnObservedFileBoxStateChanged(WidgetWindowBase window)
    {
        if (_isClosed || _loadingViewMode || window is not FileBoxWindow box)
        {
            return;
        }
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnObservedFileBoxStateChanged(window));
            return;
        }
        if (ReferenceEquals(_selectedComponentEntry?.Window, box))
        {
            LoadFileBoxViewMode(box);
        }
    }

    private void OnObservedFileBoxEdgeDockToggled(FileBoxWindow box, bool _)
    {
        if (_isClosed)
        {
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosed && ReferenceEquals(_selectedComponentEntry?.Window, box))
            {
                LoadFileBoxViewMode(box);
            }
        });
    }

    private void SyncObservedWidgetTitles(IEnumerable<WidgetWindowBase> windows)
    {
        var current = windows
            .Where(window => window is TodoWidgetWindow or NoteWidgetWindow or FileBoxWindow or RollCallWidgetWindow)
            .ToHashSet();

        foreach (var stale in _observedTitleWindows.Where(window => !current.Contains(window)).ToList())
        {
            stale.TitleChanged -= OnObservedWidgetTitleChanged;
            if (stale is FileBoxWindow staleBox)
            {
                staleBox.ActiveTabSwitching -= OnObservedFileBoxActiveTabSwitching;
                staleBox.ActiveTabChanged -= OnObservedFileBoxActiveTabChanged;
                staleBox.WidgetChanged -= OnObservedFileBoxStateChanged;
                staleBox.EdgeDockStateChanged -= OnObservedFileBoxEdgeDockToggled;
            }
            _observedTitleWindows.Remove(stale);
        }

        foreach (var added in current)
        {
            if (_observedTitleWindows.Add(added))
            {
                added.TitleChanged += OnObservedWidgetTitleChanged;
                if (added is FileBoxWindow addedBox)
                {
                    addedBox.ActiveTabSwitching += OnObservedFileBoxActiveTabSwitching;
                    addedBox.ActiveTabChanged += OnObservedFileBoxActiveTabChanged;
                    addedBox.WidgetChanged += OnObservedFileBoxStateChanged;
                    addedBox.EdgeDockStateChanged += OnObservedFileBoxEdgeDockToggled;
                }
            }
        }
    }

    private void OnObservedWidgetTitleChanged(WidgetWindowBase window)
    {
        if (_isClosed || _committingTitleEditor)
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnObservedWidgetTitleChanged(window));
            return;
        }

        var updatedName = GetWidgetName(window);
        UpdateComponentEntryNameInList(window, GetWidgetListDisplayName(window));

        if (ReferenceEquals(_selectedComponentEntry?.Window, window))
        {
            if (window is TodoWidgetWindow)
            {
                SelectedComponentHeadingText.Text = updatedName;
                ResetTodoTitleEditor(updatedName);
                return;
            }

            SelectedWidgetHeadingText.Text = updatedName;
            if (!SelectedWidgetTitleEditor.IsKeyboardFocusWithin)
            {
                _loadingTitleEditor = true;
                try
                {
                    SelectedWidgetTitleEditor.Text = updatedName;
                }
                finally
                {
                    _loadingTitleEditor = false;
                }
            }
        }
    }

    private void UpdateComponentEntryNameInList(WidgetWindowBase window, string updatedName)
    {
        if (DesktopComponentList?.ItemsSource is not List<DesktopComponentSettingsEntry> entries)
        {
            return;
        }

        if (entries.Find(item => ReferenceEquals(item.Window, window)) is { } entry)
        {
            entry.Name = updatedName;
        }
    }

    internal static bool CanRenameEntry(DesktopComponentSettingsEntry? entry) =>
        entry?.Window is TodoWidgetWindow or NoteWidgetWindow or FileBoxWindow or RollCallWidgetWindow;

    private IEnumerable<string> CollectOtherSameKindTitles(WidgetWindowBase target) => target switch
    {
        TodoWidgetWindow => _widgetProvider()
            .OfType<TodoWidgetWindow>()
            .Where(other => !ReferenceEquals(other, target))
            .Select(other => other.State.Title),
        NoteWidgetWindow => _widgetProvider()
            .OfType<NoteWidgetWindow>()
            .Where(other => !ReferenceEquals(other, target))
            .Select(other => other.State.Title),
        RollCallWidgetWindow => _widgetProvider()
            .OfType<RollCallWidgetWindow>()
            .Where(other => !ReferenceEquals(other, target))
            .Select(other => other.State.Title),
        FileBoxWindow fileBox => _widgetProvider()
            .OfType<FileBoxWindow>()
            .SelectMany(other => other.Tabs)
            .Where(tab => tab.Id != fileBox.State.Id)
            .Select(tab => tab.Title),
        _ => []
    };

    private static bool IsWidgetShown(WidgetWindowBase window) => window switch
    {
        FileBoxWindow box => !box.State.IsHidden && box.IsVisible,
        NoteWidgetWindow note => !note.State.IsHidden && note.IsVisible,
        RollCallWidgetWindow rollCall => !rollCall.State.IsHidden && rollCall.IsVisible,
        _ => window.IsVisible
    };

    private void UpdateBuiltInHeaderBarState(
        DesktopComponentKind kind,
        DesktopComponentSettingsEntry entry)
    {
        var component = ActiveDesktopExperience.GetComponent(kind);
        var isTodo = kind == DesktopComponentKind.Todo;
        var canRename = isTodo && entry.Window is TodoWidgetWindow;

        SelectedComponentCaptionText.Text = kind switch
        {
            DesktopComponentKind.Todo when canRename => "待办卡片 · 未锁定时可直接拖动空白区，改名立即同步到桌面卡片。",
            DesktopComponentKind.AudioVisualizer => "随默认扬声器或耳机的声音跳动，低音在中间，高音在两侧。",
            _ => "未锁定时可直接拖动桌面空白区。"
        };

        SelectedComponentCenteredCheckBox.Visibility = CanKeepCentered(kind)
            ? Visibility.Visible
            : Visibility.Collapsed;
        BuiltInComponentTitleRow.Visibility = canRename ? Visibility.Visible : Visibility.Collapsed;
        ResetTodoTitleEditor(canRename ? GetWidgetName(entry.Window!) : string.Empty);

        if (isTodo)
        {
            DeleteComponentButton.Content = "删除此卡片";
            AutomationProperties.SetName(DeleteComponentButton, "删除此卡片");
            DeleteComponentButton.IsEnabled = entry.Window is not null;
        }
        else
        {
            DeleteComponentButton.Content = "从桌面移除";
            AutomationProperties.SetName(DeleteComponentButton, "从桌面移除");
            DeleteComponentButton.IsEnabled = entry.Window is not null && component.IsVisible;
        }
    }

    private void UpdateSelectedWidgetHeaderBarState(DesktopComponentSettingsEntry entry)
    {
        if (entry.Window is not { } window)
        {
            return;
        }

        var name = GetWidgetName(window);
        SelectedWidgetHeadingText.Text = name;
        SelectedWidgetCaptionText.Text = window switch
        {
            FileBoxWindow { IsUnclaimedDesktop: true } => "显示桌面上尚未收纳的项目，按「未归类文件」设置显示。",
            FileBoxWindow => "文件收纳盒 · 未锁定时可直接拖动空白区，删除只删映射不删原文件。",
            NoteWidgetWindow => "普通便签 · 未锁定时可直接拖动标题区，改名立即同步到桌面卡片。",
            RollCallWidgetWindow => "硬件点名 · 跟班在后台逐件点名，卡片显图标、类别名与状态点；明细在卡片上展开，基线在这里存。",
            _ => "未锁定时可直接拖动空白区；修改名称后立即同步到桌面卡片。"
        };
        _loadingTitleEditor = true;
        try
        {
            SelectedWidgetTitleEditor.Text = name;
        }
        finally
        {
            _loadingTitleEditor = false;
        }
        var isUnclaimed = window is FileBoxWindow { IsUnclaimedDesktop: true };
        SelectedWidgetTitleEditor.IsReadOnly = isUnclaimed;
        SelectedWidgetVisibleCheckBox.IsEnabled = !isUnclaimed;
        DeleteWidgetButton.IsEnabled = window.DeleteBlockedReason is null;
        DeleteWidgetButton.ToolTip = window.DeleteBlockedReason;
        ToolTipService.SetShowOnDisabled(DeleteWidgetButton, true);
        SelectedWidgetVisibleCheckBox.IsChecked = IsWidgetShown(window);
        SelectedWidgetLockedCheckBox.IsChecked = window.IsWidgetLocked;
        RefreshAutoHideRow(window);
        RefreshRollCallPanel(window);
    }




    // ------------------------------------------------------------------
    // Hardware roll-call panel: companion state, baseline, detail entry.
    // The panel only talks to the companion through SettingsMaintenance —
    // a command file out, the status file back; nothing here scans.

    private DispatcherTimer? _rollCallConfirmTimer;
    private DateTime _rollCallCommandSentAt;

    private void RefreshRollCallPanel(WidgetWindowBase window)
    {
        if (window is not RollCallWidgetWindow)
        {
            SelectedRollCallPanel.Visibility = Visibility.Collapsed;
            _rollCallConfirmTimer?.Stop();
            return;
        }

        SelectedRollCallPanel.Visibility = Visibility.Visible;
        var info = _maintenance.RollCallStatus();
        var snapshot = info.Snapshot;
        RollCallCompanionText.Text = !info.Deployed
            ? "未部署：安装目录的 companion 文件夹里没有「硬件点名-芯.exe」，点名卡暂无数据。"
            : info.RestartExhausted
                ? "跟班已停摆：连续重拉 3 次都没恢复。重启冰蓝会再试。"
                : info.Running
                    ? snapshot is null
                        ? "运行中 · 等待首轮扫描"
                        : $"运行中 · 最近扫描 {snapshot.ScanTimeText}"
                    : "未在运行 · 看守发现状态过期会自动拉起";
        RollCallBaselineText.Text = snapshot is null
            ? "—"
            : !snapshot.HasBaseline
                ? snapshot.BaselineState == "corrupt"
                    ? "基线文件已损坏，请重新存一次基线。"
                    : "还没有基线：确认本机硬件齐全后，点下面「存为基线」。"
                : $"已存基线 {snapshot.BaselineCount} 件 · 本轮应到 {snapshot.Expected} / 实到 {snapshot.Present}"
                  + (snapshot.Missing.Count > 0
                      ? $" · 缺：{string.Join("、", snapshot.Missing)}"
                      : "")
                  + (snapshot.Replaced.Count > 0
                      ? $" · 被换：{string.Join("、", snapshot.Replaced)}"
                      : "");
        RollCallSaveBaselineButton.IsEnabled = info.Deployed;
        RefreshRollCallCategoryRows((RollCallWidgetWindow)window, snapshot);
    }

    // ------------------------------------------------------------------
    // Face category toggles: which categories the card face shows. The
    // rows mirror the latest snapshot's category list (already in the
    // fixed display order) and write into the card's own state. Display
    // only — monitoring, the overall lamp and the detail layer never
    // consult the hidden list.

    private string? _rollCallCategorySignature;

    private static string RollCallCategorySignature(
        IReadOnlyList<string> categories,
        IReadOnlyCollection<string> hidden) =>
        string.Join("\n", categories) + "|" + string.Join("\n", hidden);

    private void RefreshRollCallCategoryRows(
        RollCallWidgetWindow rollCall,
        RollCallStatusSnapshot? snapshot)
    {
        var categories = snapshot?.Cards.Select(card => card.Category).ToList() ?? [];
        var signature = RollCallCategorySignature(categories, rollCall.State.HiddenCategories);
        if (signature == _rollCallCategorySignature)
        {
            return;
        }
        _rollCallCategorySignature = signature;

        RollCallCategoryHost.Children.Clear();
        if (categories.Count == 0)
        {
            RollCallCategoryHost.Children.Add(new TextBlock
            {
                Text = "还没有点名结果：跟班扫完第一轮，这里会列出本机类别。",
                TextWrapping = TextWrapping.Wrap,
                Style = TryFindResource("CaptionStyle") as Style
            });
            return;
        }

        foreach (var category in categories)
        {
            var label = RollCallStatusService.CategoryLabel(category);
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center
            });
            var toggle = new CheckBox
            {
                IsChecked = !rollCall.State.HiddenCategories.Contains(category),
                VerticalAlignment = VerticalAlignment.Center,
                Tag = category
            };
            if (TryFindResource("ToggleSwitchStyle") is Style toggleStyle)
            {
                toggle.Style = toggleStyle;
            }
            AutomationProperties.SetName(toggle, $"卡面显示{label}");
            toggle.Checked += RollCallCategoryToggle_Changed;
            toggle.Unchecked += RollCallCategoryToggle_Changed;
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);
            RollCallCategoryHost.Children.Add(row);
        }
    }

    private void RollCallCategoryToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox toggle || toggle.Tag is not string category)
        {
            return;
        }
        if (_selectedComponentEntry?.Window is not RollCallWidgetWindow rollCall)
        {
            return;
        }

        var hidden = rollCall.State.HiddenCategories;
        if (toggle.IsChecked == true)
        {
            hidden.Remove(category);
        }
        else if (!hidden.Contains(category))
        {
            hidden.Add(category);
        }
        rollCall.RefreshAfterExternalEdit();

        // The toggle itself already shows the new state; keep the cached
        // signature in step so the next panel refresh doesn't rebuild the
        // rows under the owner's cursor.
        var categories = _maintenance.RollCallStatus().Snapshot?.Cards
            .Select(card => card.Category).ToList() ?? [];
        _rollCallCategorySignature = RollCallCategorySignature(categories, hidden);
    }

    /// <summary>Called by the coordinator when a fresher companion status lands.</summary>
    internal void RefreshRollCallPanelIfVisible()
    {
        if (_isClosed || _selectedComponentEntry?.Window is not RollCallWidgetWindow window)
        {
            return;
        }
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => RefreshRollCallPanelIfVisible());
            return;
        }
        RefreshRollCallPanel(window);
    }

    private void RollCallSaveBaseline_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Window is not RollCallWidgetWindow)
        {
            return;
        }

        _rollCallCommandSentAt = DateTime.Now;
        if (!_maintenance.SaveRollCallBaseline())
        {
            RollCallActionStatusText.Text = "指令没写出去：跟班未部署，或 companion 文件夹不可写。";
            return;
        }

        RollCallActionStatusText.Text = "已发出存基线指令，等跟班下一轮扫描时执行并确认…";
        _rollCallConfirmTimer?.Stop();
        _rollCallConfirmTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        var ticks = 0;
        _rollCallConfirmTimer.Tick += (_, _) =>
        {
            ticks++;
            var snapshot = _maintenance.RollCallStatus().Snapshot;
            if (snapshot?.LastCommand == "save_baseline"
                && DateTime.TryParse(snapshot.LastCommandTime, out var doneAt)
                && doneAt >= _rollCallCommandSentAt.AddSeconds(-2))
            {
                _rollCallConfirmTimer?.Stop();
                RollCallActionStatusText.Text = snapshot.LastCommandResult ?? "基线已存。";
                if (_selectedComponentEntry?.Window is { } window)
                {
                    RefreshRollCallPanel(window);
                }
            }
            else if (ticks >= 75)
            {
                _rollCallConfirmTimer?.Stop();
                RollCallActionStatusText.Text =
                    "还没等到跟班确认；指令留在 companion 文件夹里，跟班恢复运行后会执行。";
            }
        };
        _rollCallConfirmTimer.Start();
    }

    private void RollCallDetail_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Window is { } window)
        {
            _maintenance.ShowRollCallDetail(window);
        }
    }

    private bool _loadingAutoHide;

    private static readonly (int Minutes, string Label)[] AutoHideChoices =
    [
        (0, "不自动隐藏"),
        (30, "30 分钟"),
        (60, "1 小时"),
        (120, "2 小时"),
        (180, "3 小时"),
        (300, "5 小时")
    ];

    private void RefreshAutoHideRow(WidgetWindowBase window)
    {
        var minutes = window switch
        {
            RollCallWidgetWindow rollCall => rollCall.State.AutoHideMinutes,
            _ => -1
        };
        SelectedWidgetAutoHideRow.Visibility = minutes >= 0 ? Visibility.Visible : Visibility.Collapsed;
        if (minutes < 0)
        {
            return;
        }

        _loadingAutoHide = true;
        try
        {
            SelectedWidgetAutoHideComboBox.Items.Clear();
            var selectedIndex = 0;
            for (var i = 0; i < AutoHideChoices.Length; i++)
            {
                SelectedWidgetAutoHideComboBox.Items.Add(new ComboBoxItem
                {
                    Content = AutoHideChoices[i].Label,
                    Tag = AutoHideChoices[i].Minutes
                });
                if (AutoHideChoices[i].Minutes == minutes)
                {
                    selectedIndex = i;
                }
            }
            if (AutoHideChoices.All(choice => choice.Minutes != minutes))
            {
                SelectedWidgetAutoHideComboBox.Items.Add(new ComboBoxItem
                {
                    Content = $"{minutes} 分钟",
                    Tag = minutes
                });
                selectedIndex = SelectedWidgetAutoHideComboBox.Items.Count - 1;
            }
            SelectedWidgetAutoHideComboBox.SelectedIndex = selectedIndex;
        }
        finally
        {
            _loadingAutoHide = false;
        }
    }

    private void SelectedWidgetAutoHideComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingAutoHide || _selectedComponentEntry?.Window is not { } window)
        {
            return;
        }

        if (SelectedWidgetAutoHideComboBox.SelectedItem is not ComboBoxItem { Tag: int minutes })
        {
            return;
        }

        switch (window)
        {
            case RollCallWidgetWindow rollCall:
                rollCall.SetAutoHideMinutes(minutes);
                break;
            default:
                return;
        }

        ComponentSettingsStatusText.Text = minutes > 0
            ? $"“{GetWidgetName(window)}”将在显示 {AutoHideChoices.FirstOrDefault(c => c.Minutes == minutes).Label ?? $"{minutes} 分钟"}后自动隐藏"
            : $"“{GetWidgetName(window)}”已关闭自动隐藏";
    }

    private void CommitPendingTitleEdits()
    {
        if (_loadingTitleEditor || _committingTitleEditor || _selectedComponentEntry?.Window is not { } window)
        {
            return;
        }

        if (window is TodoWidgetWindow todo
            && BuiltInComponentTitleRow.Visibility == Visibility.Visible)
        {
            FinishTodoTitleEdit(todo);
        }
        else if (_selectedComponentEntry.Kind is null
            && SelectedWidgetHeaderBar.Visibility == Visibility.Visible)
        {
            ApplyTitleEditorForWindow(window, SelectedWidgetTitleEditor, SelectedWidgetTitleEditor.Text);
        }
    }

    private void FinishTodoTitleEdit(TodoWidgetWindow todo, bool cancel = false)
    {
        if (_todoTitleEdit is not { } edit || edit.Window != todo)
        {
            return;
        }

        _todoTitleEdit = null;
        if (cancel && string.Equals(todo.State.Title, edit.OriginalTitle, StringComparison.Ordinal))
        {
            ResetTodoTitleEditor(todo.State.Title);
        }
        else if (cancel || WidgetTitleRules.CommitTitle(edit.Draft, string.Empty).Length == 0)
        {
            ApplyTitleEditorForWindow(todo, SelectedComponentTitleEditor, cancel ? edit.OriginalTitle : string.Empty);
        }
        else
        {
            ResetTodoTitleEditor(todo.State.Title);
        }
    }

    private void ResetTodoTitleEditor(string title)
    {
        _todoTitleEdit = null;
        _loadingTitleEditor = true;
        try
        {
            SelectedComponentTitleEditor.SetCurrentValue(TextBox.TextProperty, title);
        }
        finally
        {
            _loadingTitleEditor = false;
        }
    }

    private void ApplyTitleEditorForWindow(
        WidgetWindowBase window,
        TextBox editor,
        string title,
        bool normalizeEditor = true)
    {
        if (_loadingTitleEditor || _committingTitleEditor)
        {
            return;
        }

        var previousName = GetWidgetName(window);
        var otherTitles = window.SameKindOtherTitles?.Invoke() ?? CollectOtherSameKindTitles(window);
        _committingTitleEditor = true;
        try
        {
            var changed = window.ApplyWidgetTitle(title, otherTitles);
            var committed = GetWidgetName(window);
            _loadingTitleEditor = true;
            try
            {
                if (normalizeEditor)
                {
                    editor.SetCurrentValue(TextBox.TextProperty, committed);
                }
                if (window is TodoWidgetWindow)
                {
                    SelectedComponentHeadingText.Text = committed;
                }
                else
                {
                    SelectedWidgetHeadingText.Text = committed;
                }
            }
            finally
            {
                _loadingTitleEditor = false;
            }

            UpdateComponentEntryNameInList(window, GetWidgetListDisplayName(window));
            if (window is FileBoxWindow renamedBox && ReferenceEquals(_selectedComponentEntry?.Window, renamedBox))
            {
                LoadFileBoxViewMode(renamedBox);
            }
            if (changed && !string.Equals(previousName, committed, StringComparison.Ordinal))
            {
                ComponentSettingsStatusText.Text = $"已重命名为“{committed}”";
            }
        }
        finally
        {
            _committingTitleEditor = false;
        }
    }

    private void ComponentTitleEditor_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry is { Kind: DesktopComponentKind.Todo, Window: TodoWidgetWindow todo })
        {
            FinishTodoTitleEdit(todo);
        }
    }

    private void ComponentTitleEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (_selectedComponentEntry is not { Kind: DesktopComponentKind.Todo, Window: TodoWidgetWindow todo })
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            FinishTodoTitleEdit(todo);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            FinishTodoTitleEdit(todo, cancel: true);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void WidgetTitleEditor_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry is { Kind: null, Window: { } window })
        {
            ApplyTitleEditorForWindow(window, SelectedWidgetTitleEditor, SelectedWidgetTitleEditor.Text);
        }
    }

    private void WidgetTitleEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (_selectedComponentEntry is not { Kind: null, Window: { } window })
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            ApplyTitleEditorForWindow(window, SelectedWidgetTitleEditor, SelectedWidgetTitleEditor.Text);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _loadingTitleEditor = true;
            try
            {
                SelectedWidgetTitleEditor.Text = GetWidgetName(window);
            }
            finally
            {
                _loadingTitleEditor = false;
            }
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void SelectedWidgetVisibleCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Window is not { } window)
        {
            return;
        }

        var visible = SelectedWidgetVisibleCheckBox.IsChecked == true;
        if (_maintenance.SetWidgetVisibility is { } setVisibility)
        {
            setVisibility(window, visible);
        }
        else
        {
            switch (window)
            {
                case FileBoxWindow box:
                    box.State.IsHidden = !visible;
                    break;
                case NoteWidgetWindow note:
                    note.State.IsHidden = !visible;
                    break;
                case RollCallWidgetWindow rollCall:
                    rollCall.State.IsHidden = !visible;
                    break;
            }
            if (visible)
            {
                window.Show();
            }
            else
            {
                window.HideFromApp();
            }
        }

        ComponentSettingsStatusText.Text = visible
            ? $"已显示“{GetWidgetName(window)}”"
            : $"已隐藏“{GetWidgetName(window)}”";
        RefreshComponentList(window);
    }

    private void ComponentListItem_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: DesktopComponentSettingsEntry entry } item)
        {
            e.Handled = true;
            return;
        }

        var canRename = CanRenameEntry(entry);
        if (item.ContextMenu is { } menu)
        {
            foreach (var menuItem in menu.Items.OfType<MenuItem>())
            {
                menuItem.IsEnabled = canRename;
            }
        }

        if (!canRename)
        {
            e.Handled = true;
        }
    }

    private void ComponentListRenameMenuItem_Click(object sender, RoutedEventArgs e)
    {
        DesktopComponentSettingsEntry? target = null;
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: FrameworkElement { DataContext: DesktopComponentSettingsEntry clicked } } })
        {
            target = clicked;
        }
        target ??= _selectedComponentEntry;

        if (!CanRenameEntry(target))
        {
            return;
        }

        if (!ReferenceEquals(DesktopComponentList.SelectedItem, target))
        {
            DesktopComponentList.SelectedItem = target;
        }
        FocusSelectedTitleEditor();
    }

    internal bool FocusSelectedTitleEditor()
    {
        TextBox? editor = null;
        if (_selectedComponentEntry is { Kind: DesktopComponentKind.Todo, Window: TodoWidgetWindow }
            && BuiltInComponentTitleRow.Visibility == Visibility.Visible)
        {
            editor = SelectedComponentTitleEditor;
        }
        else if (_selectedComponentEntry is { Kind: null, Window: NoteWidgetWindow or FileBoxWindow or RollCallWidgetWindow }
            && SelectedWidgetHeaderBar.Visibility == Visibility.Visible)
        {
            editor = SelectedWidgetTitleEditor;
        }

        if (editor is null)
        {
            return false;
        }

        editor.Focus();
        editor.SelectAll();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!_isClosed && editor.IsVisible)
            {
                editor.Focus();
                editor.SelectAll();
            }
        });
        return true;
    }

    private void HookComponentListScrollViewer()
    {
        if (_componentListScrollViewer is not null || DesktopComponentList is null)
        {
            return;
        }

        if (FindVisualDescendant<ScrollViewer>(DesktopComponentList) is { } viewer)
        {
            _componentListScrollViewer = viewer;
            viewer.ScrollChanged += (_, _) => UpdateComponentListOverflowIndicator();
        }
    }

    private void ScheduleComponentListOverflowUpdate()
    {
        if (_isClosed)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_isClosed)
            {
                return;
            }
            HookComponentListScrollViewer();
            UpdateComponentListOverflowIndicator();
        });
    }

    private void UpdateComponentListOverflowIndicator()
    {
        if (DesktopComponentList is null
            || ComponentListOverflowBar is null
            || ComponentListOverflowFade is null
            || ComponentListOverflowText is null)
        {
            return;
        }

        HookComponentListScrollViewer();
        var hiddenBelow = _componentListScrollViewer is { } viewer
            ? ComponentListScrollRules.ComputeHiddenBelowCount(
                DesktopComponentList.Items.Count,
                viewer.VerticalOffset,
                viewer.ViewportHeight,
                viewer.ExtentHeight,
                viewer.CanContentScroll)
            : 0;

        if (hiddenBelow > 0)
        {
            ComponentListOverflowText.Text = $"↓ {ComponentListScrollRules.FormatOverflowHint(hiddenBelow)}";
            ComponentListOverflowBar.Visibility = Visibility.Visible;
            ComponentListOverflowFade.Visibility = Visibility.Visible;
        }
        else
        {
            ComponentListOverflowText.Text = string.Empty;
            ComponentListOverflowBar.Visibility = Visibility.Collapsed;
            ComponentListOverflowFade.Visibility = Visibility.Collapsed;
        }
    }

    private void ComponentListOverflowBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        HookComponentListScrollViewer();
        if (_componentListScrollViewer is not { } viewer)
        {
            return;
        }

        var step = viewer.CanContentScroll
            ? Math.Max(1d, Math.Floor(viewer.ViewportHeight * 0.75d))
            : Math.Max(48d, viewer.ViewportHeight * 0.75d);
        viewer.ScrollToVerticalOffset(Math.Min(viewer.ScrollableHeight, viewer.VerticalOffset + step));
        UpdateComponentListOverflowIndicator();
        e.Handled = true;
    }

    private void ScrollSelectedComponentIntoView(DesktopComponentSettingsEntry entry)
    {
        DesktopComponentList.ScrollIntoView(entry);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!_isClosed && ReferenceEquals(DesktopComponentList.SelectedItem, entry))
            {
                DesktopComponentList.ScrollIntoView(entry);
                UpdateComponentListOverflowIndicator();
            }
        });
    }

    private static T? FindVisualDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                return match;
            }
            if (FindVisualDescendant<T>(child) is { } nested)
            {
                return nested;
            }
        }
        return null;
    }
}
