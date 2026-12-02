using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Services;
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
            .Where(window => window is TodoWidgetWindow or NoteWidgetWindow or FileBoxWindow or MusicWidgetWindow)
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
        entry?.Window is TodoWidgetWindow or NoteWidgetWindow or FileBoxWindow or MusicWidgetWindow;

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
        MusicWidgetWindow => _widgetProvider()
            .OfType<MusicWidgetWindow>()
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
        MusicWidgetWindow music => !music.State.IsHidden && music.IsVisible,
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
            MusicWidgetWindow => "音乐 · 冰蓝内建播放器（进程内播放，不另开播放器）；本地播放列表只记文件路径、歌词读同目录同名 .lrc；在线搜索点播经本机 go-music-dl 跟班取流，歌词由跟班返回。",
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
        else if (_selectedComponentEntry is { Kind: null, Window: NoteWidgetWindow or FileBoxWindow }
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

    // ------------------------------------------------------------------
    // Music player preferences: the default music folder (starting point
    // for the card's add dialogs) and the synced-lyrics toggle. Playlist,
    // volume and play mode live on the card itself.
    private bool _loadingMusicPanel;

    private void RefreshMusicPanel(WidgetWindowBase window)
    {
        if (window is not MusicWidgetWindow music)
        {
            SelectedMusicPanel.Visibility = Visibility.Collapsed;
            return;
        }

        SelectedMusicPanel.Visibility = Visibility.Visible;
        _loadingMusicPanel = true;
        try
        {
            MusicDefaultFolderTextBox.Text = music.State.DefaultMusicFolder;
            MusicLyricsToggle.IsChecked = music.State.LyricsEnabled;
            var snapshot = MusicPlayerService.Instance.Snapshot;
            MusicNowPlayingText.Text = music.State.Playlist.Count == 0
                ? "播放列表是空的，在卡片上添加文件或文件夹。"
                : snapshot.HasTrack
                    ? $"共 {music.State.Playlist.Count} 首 · 当前：{snapshot.Title}"
                        + (string.IsNullOrWhiteSpace(snapshot.Artist) ? string.Empty : $" · {snapshot.Artist}")
                        + (snapshot.IsPlaying ? " · 播放中" : " · 已暂停")
                    : $"共 {music.State.Playlist.Count} 首 · 尚未播放";
            RefreshMusicOnlinePanel(music);
            RefreshMusicAccountPanel();
        }
        finally
        {
            _loadingMusicPanel = false;
        }
    }

    // ------------------------------------------------------------------
    // Online music (go-music-dl companion): engine status, master
    // switch, per-source toggles + order, default quality. All values
    // live on the AppState-level MusicOnlineSettings (Schema 77); the
    // panel only talks to the companion through SettingsMaintenance, and
    // every edit is normalized then persisted through the card's
    // RefreshAfterExternalEdit (whole-state save, the existing path).

    private string? _musicOnlineSourcesSignature;

    private static readonly (string Value, string Label)[] MusicQualityChoices =
    [
        (string.Empty, "不指定（以实际返回为准）"),
        ("128", "128 kbps"),
        ("192", "192 kbps"),
        ("320", "320 kbps")
    ];

    private MusicOnlineSettings? MusicOnlineSettingsOrNull() =>
        _maintenance.MusicOnline()?.Settings;

    private void RefreshMusicOnlinePanel(MusicWidgetWindow music)
    {
        var settings = MusicOnlineSettingsOrNull();
        if (settings is null)
        {
            MusicOnlineStatusText.Text = "在线引擎未接入（协调器未提供在线服务），仅本地播放。";
            MusicOnlineEnabledToggle.IsEnabled = false;
            MusicOnlineSourcesHost.Children.Clear();
            _musicOnlineSourcesSignature = null;
            MusicOnlineQualityComboBox.IsEnabled = false;
            return;
        }

        var info = _maintenance.MusicCompanionStatus();
        MusicOnlineStatusText.Text =
            !settings.OnlineEnabled
                ? $"在线音乐已关闭 · 跟班端口 {info.Port}"
                : !info.Deployed
                    ? "在线引擎未运行：跟班程序未部署（安装目录 companion-music 里没有 music-dl.exe），仅本地播放"
                    : info.RestartExhausted
                        ? $"在线引擎未运行：连续重启失败已停手，重启冰蓝会再试 · 端口 {info.Port}"
                          + (string.IsNullOrWhiteSpace(info.LastError) ? string.Empty : $" · {info.LastError}")
                        : info.Healthy
                            ? $"在线引擎运行中 · 端口 {info.Port}"
                            : info.Running
                                ? $"在线引擎启动中… · 端口 {info.Port}"
                                : $"在线引擎未运行：看守会尝试拉起 · 端口 {info.Port}"
                                  + (string.IsNullOrWhiteSpace(info.LastError) ? string.Empty : $" · {info.LastError}");
        MusicOnlineEnabledToggle.IsEnabled = true;
        MusicOnlineEnabledToggle.IsChecked = settings.OnlineEnabled;
        MusicOnlineQualityComboBox.IsEnabled = true;
        if (MusicOnlineQualityComboBox.Items.Count == 0)
        {
            foreach (var choice in MusicQualityChoices)
            {
                MusicOnlineQualityComboBox.Items.Add(choice.Label);
            }
        }
        var qualityIndex = Array.FindIndex(
            MusicQualityChoices, choice => choice.Value == settings.DefaultQuality);
        MusicOnlineQualityComboBox.SelectedIndex = qualityIndex >= 0 ? qualityIndex : 0;

        var signature = MusicOnlineSourcesSignature(settings);
        if (signature != _musicOnlineSourcesSignature)
        {
            _musicOnlineSourcesSignature = signature;
            FillMusicOnlineSourcesHost(settings);
        }
    }

    // ------------------------------------------------------------------
    // Platform accounts (P2 + P3 补项一): the companion's local admin
    // account gates its config routes (cookies / QR login), but it is
    // an INTERNAL credential — BingLan generates it, seals it with
    // DPAPI (MusicAdminCredentialStore) and drives setup/login itself
    // behind the single「打开账号登录」button. The password exists
    // only in that sealed file and in the setup/login form posts:
    // never in the UI, logs or AppState. The section is re-probed live
    // every time the panel opens — three shapes (uninitialized /
    // logged out / logged in) plus unreachable — and no login state is
    // ever persisted on this side; what the service keeps is the
    // DPAPI-sealed session cookie.

    /// <summary>
    /// The always-visible QR-login rows: only the four sources whose
    /// QR flow genuinely completes upstream (2026-12-02 晚主人令归位：
    /// soda 出列). Soda's QR flow is NOT wired up upstream (the
    /// companion never follows the confirm redirect_url, so the poll
    /// never lands a cookie — invest-soda-qr.md; upstream's own README
    /// hides the entry as unusable), and soda's live login is the
    /// cookie fed through plan B — so its row lives in the fold as a
    /// paste-a-cookie row (MusicPasteCookieSources), not here.
    /// </summary>
    private static readonly string[] MusicQrSources = ["netease", "qq", "kugou", "bilibili"];

    /// <summary>
    /// Folded-away QR sources (「更多登录方式」): qq_wx is WeChat scan
    /// for QQ Music — its cookie lands on qq, so its row's login
    /// state is read from qq (MusicQrLoginRules.CookieSourceFor).
    /// </summary>
    private static readonly string[] MusicMoreQrSources = ["qq_wx"];

    /// <summary>
    /// The sources with no usable QR login — these get a paste-a-cookie
    /// row in the fold instead. The other eight have no QR login
    /// upstream at all (live app.js: startQRLogin rejects anything
    /// outside its six-source list); soda heads the list since
    /// 2026-12-02 晚归位 (its QR entry exists upstream but never
    /// completes, see MusicQrSources). RED LINE: soda's stored cookie
    /// (plan-B fed, in the companion's soda key) must survive every
    /// save from this fold — SaveCookieAsync reads the live cookie map
    /// and merges via MusicQrLoginRules.BuildCookiePayload, which
    /// copies every current key verbatim and overwrites only the
    /// target source, so saving/clearing another platform carries
    /// soda's value through untouched; clearing soda itself is the
    /// only path that empties the soda key, and it is user-explicit.
    /// </summary>
    private static readonly string[] MusicPasteCookieSources =
        ["soda", "kuwo", "migu", "qianqian", "joox", "fivesing", "jamendo", "apple"];

    private int _musicAccountProbeGeneration;

    private void RefreshMusicAccountPanel()
    {
        // Opening the page only PROBES — it never runs the auth chain.
        // Setup is an irreversible account creation (and the orphan
        // branch restarts the companion), so the chain runs only from
        // the one explicit「打开账号登录」click below.
        var service = _maintenance.MusicOnline();
        if (service is null)
        {
            MusicAccountStatusText.Text = "在线引擎未接入，账号区不可用。";
            MusicAccountActionPanel.Visibility = Visibility.Collapsed;
            MusicSourcesPanel.Visibility = Visibility.Collapsed;
            return;
        }
        var generation = ++_musicAccountProbeGeneration;
        MusicAccountStatusText.Text = "正在查询引擎账号状态…";
        _ = ProbeMusicAccountAsync(service, generation);
    }

    private async Task ProbeMusicAccountAsync(MusicOnlineService service, int generation)
    {
        MusicSetupState state;
        try
        {
            state = await service.ProbeSetupStateAsync();
        }
        catch (Exception)
        {
            state = MusicSetupState.Unreachable;
        }
        if (generation != _musicAccountProbeGeneration || _isClosed
            || SelectedMusicPanel.Visibility != Visibility.Visible)
        {
            return;
        }
        MusicAccountActionPanel.Visibility = Visibility.Collapsed;
        MusicSourcesPanel.Visibility = Visibility.Collapsed;
        switch (state)
        {
            case MusicSetupState.SetupRequired:
                MusicAccountStatusText.Text = "平台账号还没准备好：点「打开账号登录」，其余自动完成。";
                MusicAccountActionPanel.Visibility = Visibility.Visible;
                break;
            case MusicSetupState.NotLoggedIn:
                MusicAccountStatusText.Text = "平台账号还没登录：点「打开账号登录」，其余自动完成。";
                MusicAccountActionPanel.Visibility = Visibility.Visible;
                break;
            case MusicSetupState.LoggedIn:
                MusicAccountStatusText.Text = "已就绪。各平台登录态（实时查）：";
                MusicSourcesPanel.Visibility = Visibility.Visible;
                IReadOnlyList<string> logged;
                try
                {
                    logged = await service.GetLoggedSourcesAsync();
                }
                catch (Exception)
                {
                    logged = [];
                }
                if (generation != _musicAccountProbeGeneration || _isClosed
                    || SelectedMusicPanel.Visibility != Visibility.Visible)
                {
                    return;
                }
                FillMusicSourceRows(logged);
                break;
            default:
                MusicAccountStatusText.Text = "在线引擎未运行，账号区不可用（引擎起来后重开本页）。";
                break;
        }
    }

    private void FillMusicSourceRows(IReadOnlyList<string> loggedSources)
    {
        MusicSourcesHost.Children.Clear();
        foreach (var source in MusicQrSources)
        {
            MusicSourcesHost.Children.Add(BuildMusicQrRow(source, loggedSources));
        }
        MusicMoreLoginHost.Children.Clear();
        foreach (var source in MusicMoreQrSources)
        {
            MusicMoreLoginHost.Children.Add(BuildMusicQrRow(source, loggedSources));
        }
        foreach (var source in MusicPasteCookieSources)
        {
            MusicMoreLoginHost.Children.Add(BuildMusicPasteCookieRow(source, loggedSources));
        }
    }

    /// <summary>
    /// One QR-login row. The login state is read from the source's
    /// COOKIE source (qq_wx → qq), while the button still opens the
    /// popup for the QR source itself.
    /// </summary>
    private Grid BuildMusicQrRow(string source, IReadOnlyList<string> loggedSources)
    {
        var statusSource = MusicQrLoginRules.CookieSourceFor(source);
        var isLogged = loggedSources.Contains(statusSource, StringComparer.OrdinalIgnoreCase);
        var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = $"{MusicOnlineRules.SourceLabel(source)}（{source}）",
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var stateText = new TextBlock
        {
            Text = isLogged ? "已登录" : "未登录",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(stateText, 1);
        row.Children.Add(stateText);
        var qrButton = new Button
        {
            Content = isLogged ? "重新扫码" : "扫码登录",
            Padding = new Thickness(10, 3, 10, 3),
            Tag = source
        };
        AutomationProperties.SetName(qrButton, $"{MusicOnlineRules.SourceLabel(source)}扫码登录");
        qrButton.Click += MusicQrLoginButton_Click;
        Grid.SetColumn(qrButton, 2);
        row.Children.Add(qrButton);
        return row;
    }

    /// <summary>
    /// One paste-a-cookie row for a source with no QR login. A stored
    /// cookie turns the button into「更新 Cookie」and adds a「清除」
    /// button (clear = saving an empty value through the same
    /// full-form channel, the only clear app.js knows).
    /// </summary>
    private Grid BuildMusicPasteCookieRow(string source, IReadOnlyList<string> loggedSources)
    {
        var isLogged = loggedSources.Contains(source, StringComparer.OrdinalIgnoreCase);
        var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = $"{MusicOnlineRules.SourceLabel(source)}（{source}）",
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var stateText = new TextBlock
        {
            Text = isLogged ? "已登录" : "未登录",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(stateText, 1);
        row.Children.Add(stateText);
        var pasteButton = new Button
        {
            Content = isLogged ? "更新 Cookie" : "粘贴 Cookie",
            Padding = new Thickness(10, 3, 10, 3),
            Tag = source
        };
        AutomationProperties.SetName(pasteButton, $"{MusicOnlineRules.SourceLabel(source)}粘贴Cookie");
        pasteButton.Click += MusicPasteCookieButton_Click;
        Grid.SetColumn(pasteButton, 2);
        row.Children.Add(pasteButton);
        if (isLogged)
        {
            var clearButton = new Button
            {
                Content = "清除",
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(6, 0, 0, 0),
                Tag = source
            };
            AutomationProperties.SetName(clearButton, $"{MusicOnlineRules.SourceLabel(source)}清除Cookie");
            clearButton.Click += MusicClearCookieButton_Click;
            Grid.SetColumn(clearButton, 3);
            row.Children.Add(clearButton);
        }
        return row;
    }

    private void MusicPasteCookieButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string source })
        {
            return;
        }
        var service = _maintenance.MusicOnline();
        if (service is null)
        {
            return;
        }
        var window = new MusicCookiePasteWindow(service, source, (message, _) =>
        {
            SetMusicAccountMessage(message);
            RefreshMusicAccountPanel();
        })
        {
            Owner = this
        };
        window.ShowDialog();
    }

    private async void MusicClearCookieButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string source } clearButton)
        {
            return;
        }
        var service = _maintenance.MusicOnline();
        if (service is null)
        {
            return;
        }
        clearButton.IsEnabled = false;
        bool cleared;
        try
        {
            cleared = await service.SaveCookieAsync(source, string.Empty);
        }
        catch (Exception)
        {
            cleared = false;
        }
        if (_isClosed)
        {
            return;
        }
        var label = MusicOnlineRules.SourceLabel(source);
        SetMusicAccountMessage(cleared
            ? $"{label} 的 Cookie 已清除。"
            : $"{label} 的 Cookie 清除失败，请重试。");
        RefreshMusicAccountPanel();
    }

    private void SetMusicAccountMessage(string? text)
    {
        MusicAccountMessageText.Text = text ?? string.Empty;
        MusicAccountMessageText.Visibility =
            string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// The one click that runs the whole internal-admin auth chain
    /// (see MusicOnlineService.EnsureAdminSessionAsync): setup is an
    /// irreversible account creation and the adopted-orphan branch
    /// restarts the companion, so this chain must never run merely
    /// because the settings page was opened — only this explicit
    /// click authorizes it. User-facing wording never mentions an
    /// admin account, a password or a token.
    /// </summary>
    private async void MusicOpenLoginButton_Click(object sender, RoutedEventArgs e)
    {
        var service = _maintenance.MusicOnline();
        if (service is null)
        {
            return;
        }
        // Invalidate any in-flight probe write-back; this click owns
        // the account section until the chain settles.
        var generation = ++_musicAccountProbeGeneration;
        MusicOpenLoginButton.IsEnabled = false;
        MusicAccountStatusText.Text = "正在准备账号…";
        SetMusicAccountMessage(null);
        try
        {
            var result = await service.EnsureAdminSessionAsync();
            if (generation != _musicAccountProbeGeneration || _isClosed
                || SelectedMusicPanel.Visibility != Visibility.Visible)
            {
                return;
            }
            if (result.Outcome == MusicAuthFlowOutcome.LoggedIn)
            {
                SetMusicAccountMessage("账号已就绪，选平台扫码即可。");
                RefreshMusicAccountPanel();
                return;
            }
            SetMusicAccountMessage(result.Outcome switch
            {
                MusicAuthFlowOutcome.FailedExternalInitialized => "账号准备失败，喊 muse 处理。",
                MusicAuthFlowOutcome.FailedCredentialStore => "账号准备失败，喊 muse 处理。",
                MusicAuthFlowOutcome.FailedTokenUnavailable => "引擎重启后仍没准备好，请重启冰蓝再试；还不行喊 muse 处理。",
                MusicAuthFlowOutcome.FailedSetupRejected => "初始化被引擎拒绝，喊 muse 处理。",
                MusicAuthFlowOutcome.FailedLoginRejected => "自动登录没成功，喊 muse 处理。",
                _ => "在线引擎未运行，账号区不可用（引擎起来后重开本页）。"
            });
        }
        finally
        {
            if (!_isClosed)
            {
                MusicOpenLoginButton.IsEnabled = true;
            }
        }
    }

    private void MusicQrLoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string source })
        {
            return;
        }
        var service = _maintenance.MusicOnline();
        if (service is null)
        {
            return;
        }
        var window = new MusicQrLoginWindow(service, source, (message, _) =>
        {
            SetMusicAccountMessage(message);
            RefreshMusicAccountPanel();
        })
        {
            Owner = this
        };
        window.ShowDialog();
    }

    private static string MusicOnlineSourcesSignature(MusicOnlineSettings settings) =>
        string.Join("\n", settings.SourceOrder)
        + "|" + string.Join("\n", settings.DisabledSources)
        + "|" + settings.OnlineEnabled;

    private void FillMusicOnlineSourcesHost(MusicOnlineSettings settings)
    {
        MusicOnlineSourcesHost.Children.Clear();
        var disabled = new HashSet<string>(settings.DisabledSources, StringComparer.OrdinalIgnoreCase);
        var visible = settings.SourceOrder
            .Where(source => !MusicOnlineRules.IsLocalSource(source))
            .ToList();
        for (var i = 0; i < visible.Count; i++)
        {
            var source = visible[i];
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = $"{MusicOnlineRules.SourceLabel(source)}（{source}）",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var upButton = new Button
            {
                Content = "↑",
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(0, 0, 4, 0),
                Tag = source,
                IsEnabled = settings.OnlineEnabled && i > 0
            };
            AutomationProperties.SetName(upButton, $"上移{MusicOnlineRules.SourceLabel(source)}");
            upButton.Click += MusicOnlineSourceUp_Click;
            Grid.SetColumn(upButton, 1);
            row.Children.Add(upButton);
            var downButton = new Button
            {
                Content = "↓",
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(0, 0, 8, 0),
                Tag = source,
                IsEnabled = settings.OnlineEnabled && i < visible.Count - 1
            };
            AutomationProperties.SetName(downButton, $"下移{MusicOnlineRules.SourceLabel(source)}");
            downButton.Click += MusicOnlineSourceDown_Click;
            Grid.SetColumn(downButton, 2);
            row.Children.Add(downButton);
            var toggle = new CheckBox
            {
                IsChecked = !disabled.Contains(source),
                VerticalAlignment = VerticalAlignment.Center,
                Tag = source,
                IsEnabled = settings.OnlineEnabled
            };
            if (TryFindResource("ToggleSwitchStyle") is Style toggleStyle)
            {
                toggle.Style = toggleStyle;
            }
            AutomationProperties.SetName(toggle, $"搜索{MusicOnlineRules.SourceLabel(source)}");
            toggle.Checked += MusicOnlineSourceToggle_Changed;
            toggle.Unchecked += MusicOnlineSourceToggle_Changed;
            Grid.SetColumn(toggle, 3);
            row.Children.Add(toggle);
            MusicOnlineSourcesHost.Children.Add(row);
        }
    }

    /// <summary>
    /// Normalizes the online settings and persists them via the card's
    /// save path. <paramref name="keepSourceRows"/> leaves the source
    /// rows in place (the toggle the owner just clicked already shows
    /// the new state — same trick as the audio panel).
    /// </summary>
    private void ApplyMusicOnlineSettings(
        MusicWidgetWindow music, MusicOnlineSettings settings, bool keepSourceRows = false)
    {
        MusicOnlineRules.Normalize(settings);
        _musicOnlineSourcesSignature = keepSourceRows
            ? MusicOnlineSourcesSignature(settings)
            : null;
        music.RefreshAfterExternalEdit();
        RefreshMusicOnlinePanel(music);
    }

    private void MusicOnlineEnabledToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingMusicPanel || _selectedComponentEntry?.Window is not MusicWidgetWindow music)
        {
            return;
        }
        var settings = MusicOnlineSettingsOrNull();
        if (settings is null)
        {
            return;
        }
        settings.OnlineEnabled = MusicOnlineEnabledToggle.IsChecked == true;
        ApplyMusicOnlineSettings(music, settings);
    }

    private void MusicOnlineSourceToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox toggle || toggle.Tag is not string source)
        {
            return;
        }
        if (_selectedComponentEntry?.Window is not MusicWidgetWindow music)
        {
            return;
        }
        var settings = MusicOnlineSettingsOrNull();
        if (settings is null)
        {
            return;
        }
        if (toggle.IsChecked == true)
        {
            settings.DisabledSources.RemoveAll(
                item => string.Equals(item, source, StringComparison.OrdinalIgnoreCase));
        }
        else if (!settings.DisabledSources.Contains(source, StringComparer.OrdinalIgnoreCase))
        {
            settings.DisabledSources.Add(source);
        }
        ApplyMusicOnlineSettings(music, settings, keepSourceRows: true);
    }

    private void MusicOnlineSourceUp_Click(object sender, RoutedEventArgs e) =>
        MoveMusicOnlineSource(sender, -1);

    private void MusicOnlineSourceDown_Click(object sender, RoutedEventArgs e) =>
        MoveMusicOnlineSource(sender, +1);

    private void MoveMusicOnlineSource(object sender, int delta)
    {
        if (sender is not Button button || button.Tag is not string source)
        {
            return;
        }
        if (_selectedComponentEntry?.Window is not MusicWidgetWindow music)
        {
            return;
        }
        var settings = MusicOnlineSettingsOrNull();
        if (settings is null)
        {
            return;
        }
        // Move within the visible (non-local) sequence, then write the
        // visible order back over the full order's non-local slots so the
        // local source keeps its tail position.
        var visible = settings.SourceOrder
            .Where(item => !MusicOnlineRules.IsLocalSource(item))
            .ToList();
        var index = visible.FindIndex(
            item => string.Equals(item, source, StringComparison.OrdinalIgnoreCase));
        var target = index + delta;
        if (index < 0 || target < 0 || target >= visible.Count)
        {
            return;
        }
        (visible[index], visible[target]) = (visible[target], visible[index]);
        var cursor = 0;
        for (var i = 0; i < settings.SourceOrder.Count; i++)
        {
            if (!MusicOnlineRules.IsLocalSource(settings.SourceOrder[i]))
            {
                settings.SourceOrder[i] = visible[cursor++];
            }
        }
        ApplyMusicOnlineSettings(music, settings);
    }

    private void MusicOnlineQualityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingMusicPanel || _selectedComponentEntry?.Window is not MusicWidgetWindow music)
        {
            return;
        }
        var settings = MusicOnlineSettingsOrNull();
        if (settings is null)
        {
            return;
        }
        var index = MusicOnlineQualityComboBox.SelectedIndex;
        if (index < 0 || index >= MusicQualityChoices.Length)
        {
            return;
        }
        var value = MusicQualityChoices[index].Value;
        if (!string.Equals(settings.DefaultQuality, value, StringComparison.Ordinal))
        {
            settings.DefaultQuality = value;
            ApplyMusicOnlineSettings(music, settings);
        }
    }

    private void MusicDefaultFolderTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loadingMusicPanel || _selectedComponentEntry?.Window is not MusicWidgetWindow music)
        {
            return;
        }
        var folder = MusicDefaultFolderTextBox.Text.Trim();
        if (!string.Equals(folder, music.State.DefaultMusicFolder, StringComparison.Ordinal))
        {
            music.State.DefaultMusicFolder = folder;
            music.RefreshAfterExternalEdit();
        }
    }

    private void MusicLyricsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingMusicPanel || _selectedComponentEntry?.Window is not MusicWidgetWindow music)
        {
            return;
        }
        music.State.LyricsEnabled = MusicLyricsToggle.IsChecked == true;
        music.RefreshAfterExternalEdit();
    }
}
