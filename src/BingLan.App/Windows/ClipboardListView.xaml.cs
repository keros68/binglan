using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// The one clipboard-history list both faces render: the standalone
/// panel and the desktop card both host this control and only add
/// their own shell around it (the panel: follow-the-cursor placement,
/// pin mode, window dragging; the card: widget chrome, compact /
/// expanded sizes). Search, the kind chips, the group filter, the
/// entry cards, the context menu, the keyboard flow, drag-out and
/// the preview overlay exist exactly once, here — the two faces can
/// never drift apart again (the thumbnail-binding fork that left the
/// card showing blank image rows came from two implementations).
///
/// Compact mode is the card's standing face: chrome hidden, the list
/// capped at the newest few entries, no filters. Everything else —
/// picking, menus, preview, drag-out — works identically; expanding
/// the card flips the same control to the full mode the panel uses.
///
/// Picking an entry writes it back, raises
/// <see cref="PasteCompleted"/> so the panel can hide itself (the
/// card simply stays), and only then sends the paste into the
/// window the owner was using (the service remembers the last
/// external foreground window). Esc raises <see cref="EscapeRequested"/>
/// when no preview is open; with a preview open, Esc closes the
/// preview instead and focus returns to the list.
/// </summary>
public partial class ClipboardListView : UserControl, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private bool _keyboardHighlightActive;

    /// <summary>
    /// Whether the selected row may wear the lit (blue) face. The
    /// highlight follows the pointer by default — the row under the
    /// mouse lights via the template's hover trigger and nothing is
    /// lit at rest, so the first row no longer sits there glowing.
    /// Keyboard navigation turns this on so the row being navigated
    /// to is visible; any mouse activity (move, press, leaving the
    /// list) turns it back off. Selection itself — what Enter, the
    /// digit keys and the click actions act on — is untouched; only
    /// the paint rule changed.
    /// </summary>
    public bool KeyboardHighlightActive
    {
        get => _keyboardHighlightActive;
        private set
        {
            if (_keyboardHighlightActive == value)
            {
                return;
            }
            _keyboardHighlightActive = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(KeyboardHighlightActive)));
        }
    }


    private static readonly SolidColorBrush ChipSelectedBrush = new(Color.FromArgb(0x73, 0x4C, 0x9A, 0xFF));
    private static readonly SolidColorBrush ChipIdleBrush = new(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));

    private ClipboardHistoryService? _service;
    private bool _subscribed;
    private bool _compact;
    /// <summary>
    /// The one and only filter value: all seven chips — the five
    /// categories plus 收藏 and 置顶 — are a single-select group
    /// over this field, so exactly one chip is ever lit and picking
    /// any chip unpicks the rest. (The stacked range switches this
    /// replaced were rejected by the owner: no combinations.)
    /// </summary>
    private ClipboardKindFilter _kindFilter = ClipboardKindFilter.All;

    private string? _groupFilter;
    private bool _buildingGroupOptions;

    /// <summary>Resolved entry images, so list rebuilds (search keystrokes) do not re-decode the same files.</summary>
    private readonly Dictionary<Guid, BitmapSource?> _entryImages = [];

    private ClipboardHistoryEntry? _previewEntry;

    // Drag-out gesture state: where the current press started and on
    // which row, plus the flag that eats the click-paste the same
    // press would otherwise fire on release.
    private Point _pressPoint;
    private ClipboardRow? _pressRow;
    private bool _dragConsumed;
    private bool _clickConsumed;

    public ClipboardListView()
    {
        InitializeComponent();
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) => Unsubscribe();
    }

    /// <summary>Extra tool buttons the host shell adds at the toolbar's right end (the panel's pin-mode and close buttons).</summary>
    public static readonly DependencyProperty HeaderToolsProperty = DependencyProperty.Register(
        nameof(HeaderTools),
        typeof(UIElement),
        typeof(ClipboardListView),
        new PropertyMetadata(null, (d, e) =>
            ((ClipboardListView)d).HeaderToolsPresenter.Content = e.NewValue));

    public UIElement? HeaderTools
    {
        get => (UIElement?)GetValue(HeaderToolsProperty);
        set => SetValue(HeaderToolsProperty, value);
    }

    /// <summary>
    /// Raised after a pick (or a menu paste) wrote an entry back to
    /// the clipboard but BEFORE the paste keystroke is sent, so the
    /// host shell can close first and the keys land in the window
    /// underneath. The panel hides on this (subject to pin mode and
    /// the 粘贴后关闭浮窗 setting); the card ignores it and stays.
    /// </summary>
    internal event Action? PasteCompleted;

    /// <summary>
    /// Compact mode only: raised with the height delta the host
    /// window should apply to itself so the compact rows fit exactly
    /// — no half row, no scrollable overflow (the compact face's
    /// height follows the owner's 显示数量 setting instead of the
    /// saved placement's fixed height, which is what left the card
    /// showing the old count with a scrollbar after the setting
    /// changed). The host applies it only while unexpanded.
    /// </summary>
    internal event Action<double>? CompactHeightDeltaChanged;

    private int _compactFitAttempts;

    /// <summary>Raised when Esc is pressed with no preview open; the panel hides, the card ignores it.</summary>
    internal event Action? EscapeRequested;

    internal void Bind(ClipboardHistoryService service)
    {
        _service = service;
        Subscribe();
        RefreshFilterChips();
        RefreshGroupFilterOptions();
        Refresh();
    }

    private void Subscribe()
    {
        if (_service is null || _subscribed)
        {
            return;
        }
        _service.HistoryChanged += OnHistoryChanged;
        _service.GroupsChanged += OnGroupsChanged;
        _subscribed = true;
    }

    private void Unsubscribe()
    {
        if (_service is null || !_subscribed)
        {
            return;
        }
        _service.HistoryChanged -= OnHistoryChanged;
        _service.GroupsChanged -= OnGroupsChanged;
        _subscribed = false;
    }

    /// <summary>
    /// Compact mode (the desktop card's standing face): the toolbar,
    /// filter row and footer hide, filters reset, and the list caps
    /// at the newest few entries. Rows, menus, preview and drag-out
    /// are the same implementation either way.
    /// </summary>
    internal bool Compact
    {
        get => _compact;
        set
        {
            if (_compact == value)
            {
                return;
            }
            _compact = value;
            var visibility = value ? Visibility.Collapsed : Visibility.Visible;
            ToolbarGrid.Visibility = visibility;
            FilterGrid.Visibility = visibility;
            ToggleGrid.Visibility = visibility;
            FooterGrid.Visibility = visibility;
            // The compact face never shows a scrollbar: its height
            // is fitted to exactly the rows it shows (see
            // TryCompactFit), and the wheel handler still scrolls
            // the rare over-tall fit a Hidden bar permits. With at
            // most ten rows the compact list also drops
            // virtualization, so every row is realized and the fit
            // can be measured exactly.
            ScrollViewer.SetVerticalScrollBarVisibility(HistoryList,
                value ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto);
            VirtualizingStackPanel.SetIsVirtualizing(HistoryList, !value);
            if (value)
            {
                ClosePreview();
                _kindFilter = ClipboardKindFilter.All;
                _groupFilter = null;
                RefreshFilterChips();
                RefreshGroupFilterOptions();
                if (SearchBox.Text.Length > 0)
                {
                    SearchBox.Text = string.Empty; // TextChanged refreshes
                    return;
                }
            }
            Refresh();
        }
    }

    /// <summary>A fresh face for a fresh summon: filters cleared, list refreshed, first row preselected.</summary>
    internal void ResetView()
    {
        _kindFilter = ClipboardKindFilter.All;
        _groupFilter = null;
        RefreshFilterChips();
        RefreshGroupFilterOptions();
        if (SearchBox.Text.Length > 0)
        {
            SearchBox.Text = string.Empty; // TextChanged refreshes
        }
        else
        {
            Refresh();
        }
        SelectFirst();
    }

    internal void RefreshView() => Refresh();

    internal void FocusSearch() => SearchBox.Focus();

    internal void SelectFirst()
    {
        if (HistoryList.Items.Count > 0)
        {
            HistoryList.SelectedIndex = 0;
        }
    }

    internal ClipboardHistoryEntry? SelectedEntry =>
        (HistoryList.SelectedItem as ClipboardRow)?.Entry;

    // ------------------------------------------------------------------
    // Refresh

    private void OnHistoryChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(Refresh);
            return;
        }
        Refresh();
    }

    private void OnGroupsChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() =>
            {
                RefreshGroupFilterOptions();
                Refresh();
            });
            return;
        }
        RefreshGroupFilterOptions();
        Refresh();
    }

    private void Refresh()
    {
        if (_service is null)
        {
            return;
        }
        var selectedId = (HistoryList.SelectedItem as ClipboardRow)?.Entry.Id;
        var entries = ClipboardHistoryRules.Filter(
            _service.Entries, SearchBox.Text, _kindFilter, _groupFilter);
        IEnumerable<ClipboardHistoryEntry> shown = _compact
            ? entries.Take(_service.CompactDisplayCount)
            : entries;
        // Card inner width for the image bands' aspect heights: the
        // list's own width minus the card padding and border; before
        // first layout fall back to the panel's default inner width.
        var displayWidth = HistoryList.ActualWidth > 0 ? HistoryList.ActualWidth - 18 : 344d;
        HistoryList.ItemsSource = shown
            .Select(entry => new ClipboardRow(
                entry, ResolveEntryImage(entry), displayWidth, _service.ImageMaxHeightPx))
            .ToList();
        ScheduleCompactFit();
        var total = _service.Entries.Count;
        if (entries.Count == 0)
        {
            // Two empty states: a truly empty history, and a history
            // the current filter narrows to nothing — the wording
            // must not claim the first when the second is true.
            EmptyText.Text = total == 0
                ? "暂无剪贴板历史。复制点文字、图片或文件，就会留在这里。"
                : "没有符合筛选的条目。点「全部」看全部，或换个分类、清掉搜索词试试。";
            EmptyText.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyText.Visibility = Visibility.Collapsed;
        }
        var filtered = ClipboardHistoryRules.IsFilterActive(
            SearchBox.Text, _kindFilter, _groupFilter);
        CountText.Text = filtered
            ? $"筛选 {entries.Count} / 共 {total} 项"
            : $"共 {total} 项";
        if (selectedId is { } id)
        {
            for (var i = 0; i < HistoryList.Items.Count; i++)
            {
                if (HistoryList.Items[i] is ClipboardRow row && row.Entry.Id == id)
                {
                    HistoryList.SelectedIndex = i;
                    break;
                }
            }
        }
    }

    // ------------------------------------------------------------------
    // Compact height fitting

    /// <summary>
    /// Schedules a compact-height measurement once layout settles:
    /// the sum of the realized rows' heights is the height the list
    /// wants, and the difference to its current height is handed to
    /// the host window (the desktop card) to apply to itself. This
    /// is what makes the 显示数量 setting land the moment it is
    /// saved — the item count and the window height move together,
    /// instead of the count changing inside a window still sized
    /// for the old count.
    /// </summary>
    private void ScheduleCompactFit()
    {
        if (!_compact)
        {
            return;
        }
        _compactFitAttempts = 0;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(TryCompactFit));
    }

    private void TryCompactFit()
    {
        if (!_compact || HistoryList.Items.Count == 0)
        {
            return;
        }
        var extent = 0d;
        for (var i = 0; i < HistoryList.Items.Count; i++)
        {
            if (HistoryList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container)
            {
                // A container has not been realized yet (the first
                // layout pass is still pending): retry a few times,
                // then leave the height as it is rather than guess.
                if (++_compactFitAttempts <= 5)
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(TryCompactFit));
                }
                return;
            }
            extent += container.ActualHeight + container.Margin.Top + container.Margin.Bottom;
        }
        var delta = extent - HistoryList.ActualHeight;
        if (Math.Abs(delta) > 0.5)
        {
            CompactHeightDeltaChanged?.Invoke(delta);
        }
    }

    /// <summary>
    /// The image a row shows, through the service's fallback chain
    /// (original file, then thumbnail), cached per entry — entries
    /// never change once captured, so the cache can live as long as
    /// the view; it is trimmed when it grows past a sane size.
    /// </summary>
    private BitmapSource? ResolveEntryImage(ClipboardHistoryEntry entry)
    {
        if (_service is null || entry.Kind != ClipboardHistoryEntryKind.Image)
        {
            return null;
        }
        if (_entryImages.TryGetValue(entry.Id, out var cached))
        {
            return cached;
        }
        if (_entryImages.Count > 64)
        {
            _entryImages.Clear();
        }
        var image = _service.LoadEntryImage(entry);
        _entryImages[entry.Id] = image;
        return image;
    }

    // ------------------------------------------------------------------
    // Filters

    private void SetKindFilter(ClipboardKindFilter filter)
    {
        if (_kindFilter == filter)
        {
            return;
        }
        _kindFilter = filter;
        RefreshFilterChips();
        Refresh();
        SelectFirst();
    }

    private void RefreshFilterChips()
    {
        // One single-select group over all seven chips: exactly one
        // is lit, always — 全部 included, and 收藏 / 置顶 are plain
        // members, so the face can never show two lit chips (the
        // old "全部＋收藏一起亮" came from the stacked switches).
        foreach (var (button, filter) in new[]
        {
            (FilterAllButton, ClipboardKindFilter.All),
            (FilterTextButton, ClipboardKindFilter.Text),
            (FilterImageButton, ClipboardKindFilter.Image),
            (FilterFilesButton, ClipboardKindFilter.Files),
            (FilterLinksButton, ClipboardKindFilter.Links),
            (FilterFavoriteButton, ClipboardKindFilter.Favorite),
            (FilterPinnedButton, ClipboardKindFilter.Pinned)
        })
        {
            var selected = _kindFilter == filter;
            button.Background = selected ? ChipSelectedBrush : ChipIdleBrush;
            button.Opacity = selected ? 1d : 0.75d;
        }
    }

    private void FilterAllButton_Click(object sender, RoutedEventArgs e) =>
        SetKindFilter(ClipboardKindFilter.All);

    private void FilterFavoriteButton_Click(object sender, RoutedEventArgs e) =>
        SetKindFilter(ClipboardKindFilter.Favorite);

    private void FilterPinnedButton_Click(object sender, RoutedEventArgs e) =>
        SetKindFilter(ClipboardKindFilter.Pinned);

    private void FilterTextButton_Click(object sender, RoutedEventArgs e) =>
        SetKindFilter(ClipboardKindFilter.Text);

    private void FilterImageButton_Click(object sender, RoutedEventArgs e) =>
        SetKindFilter(ClipboardKindFilter.Image);

    private void FilterFilesButton_Click(object sender, RoutedEventArgs e) =>
        SetKindFilter(ClipboardKindFilter.Files);

    private void FilterLinksButton_Click(object sender, RoutedEventArgs e) =>
        SetKindFilter(ClipboardKindFilter.Links);

    private sealed class GroupFilterOption
    {
        public required string Label { get; init; }

        /// <summary>null = every group, "" = ungrouped only, otherwise the group name.</summary>
        public required string? Value { get; init; }

        /// <summary>
        /// The 管理分组… footer entry: an action, not a filter —
        /// selecting it opens the group manager and the box snaps
        /// back to the filter that was in force.
        /// </summary>
        public bool IsManageAction { get; init; }
    }

    private void RefreshGroupFilterOptions()
    {
        if (_service is null)
        {
            return;
        }
        var options = new List<GroupFilterOption>
        {
            new() { Label = "全部分组", Value = null },
            new() { Label = "无分组", Value = "" }
        };
        options.AddRange(_service.Groups.Select(group =>
            new GroupFilterOption { Label = group, Value = group }));
        options.Add(new GroupFilterOption
        {
            Label = "管理分组…",
            Value = null,
            IsManageAction = true
        });
        _buildingGroupOptions = true;
        try
        {
            GroupFilterBox.ItemsSource = options;
            var index = options.FindIndex(option =>
                string.Equals(option.Value, _groupFilter, StringComparison.OrdinalIgnoreCase));
            GroupFilterBox.SelectedIndex = index >= 0 ? index : 0;
            if (index < 0)
            {
                _groupFilter = null;
            }
        }
        finally
        {
            _buildingGroupOptions = false;
        }
    }

    private void GroupFilterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_buildingGroupOptions)
        {
            return;
        }
        if (GroupFilterBox.SelectedItem is GroupFilterOption { IsManageAction: true })
        {
            // Not a filter: restore the selection that was in force
            // (the rebuild keeps _groupFilter untouched), then open
            // the manager — the same window the "…" menu opens,
            // where every group row carries its 删除 button.
            RefreshGroupFilterOptions();
            ManageGroups();
            return;
        }
        _groupFilter = (GroupFilterBox.SelectedItem as GroupFilterOption)?.Value;
        Refresh();
    }

    // ------------------------------------------------------------------
    // Toolbar

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        Refresh();
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null)
        {
            return;
        }
        var menu = new ContextMenu();
        var clearItem = new MenuItem { Header = "清空历史" };
        clearItem.Click += (_, _) => ClearWithConfirmation();
        menu.Items.Add(clearItem);
        var groupsItem = new MenuItem { Header = "管理分组…" };
        groupsItem.Click += (_, _) => ManageGroups();
        menu.Items.Add(groupsItem);
        menu.PlacementTarget = MoreButton;
        OpenMenuWithSuspension(menu);
    }

    private void ManageGroups()
    {
        if (_service is null)
        {
            return;
        }
        using var suspension = SuspendPanelAutoHide();
        new ClipboardGroupsWindow(_service)
        {
            Owner = Window.GetWindow(this)
        }.ShowDialog();
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e) => ClearWithConfirmation();

    /// <summary>
    /// Every clear entry point in this view (footer button, "…"
    /// menu) asks the shared 清空 question first: ordinary entries
    /// go, favourites and pins survive unless ticked in.
    /// </summary>
    private void ClearWithConfirmation()
    {
        if (_service is null)
        {
            return;
        }
        using var suspension = SuspendPanelAutoHide();
        ClipboardClearWindow.Run(Window.GetWindow(this), _service);
    }

    // ------------------------------------------------------------------
    // Panel child-interaction suspension (WIN-04)

    /// <summary>
    /// While one of this view's own child interactions is open — a
    /// context menu, the note editor, a group dialog, a
    /// confirmation, the image save dialog — the panel host must not
    /// read the activation that interaction takes as the owner
    /// walking away and hide itself. When the host is the desktop
    /// card there is no auto-hide to suspend and this is a no-op.
    /// </summary>
    private IDisposable SuspendPanelAutoHide()
    {
        if (Window.GetWindow(this) is ClipboardHistoryWindow panel)
        {
            panel.BeginChildInteraction();
            return new DisposableAction(panel.EndChildInteraction);
        }
        return DisposableAction.None;
    }

    private void OpenMenuWithSuspension(ContextMenu menu)
    {
        var suspension = SuspendPanelAutoHide();
        menu.Closed += (_, _) => suspension.Dispose();
        menu.IsOpen = true;
    }

    private sealed class DisposableAction(Action action) : IDisposable
    {
        internal static readonly DisposableAction None = new(() => { });
        private Action? _action = action;

        public void Dispose()
        {
            var action = _action;
            _action = null;
            action?.Invoke();
        }
    }

    // ------------------------------------------------------------------
    // Picking, menus, drag-out

    private void PasteRow(ClipboardRow? row)
    {
        if (row is null || _service is null)
        {
            return;
        }
        // Write back → let the host close its shell → send the
        // paste keys: the panel is never in the way of the paste,
        // and no longer needs the foreground to deliver it.
        _service.Repaste(row.Entry);
        PasteCompleted?.Invoke();
        _service.PasteToLastExternalWindow();
    }

    /// <summary>
    /// Copy activation (the two 复制 click modes): the entry goes
    /// back on the clipboard and nothing else happens — no paste
    /// keystroke, and the host stays open, because the owner still
    /// has to go and paste it themselves. The write is claimed by
    /// the service, so the listener never re-captures it.
    /// </summary>
    private void CopyRow(ClipboardRow? row)
    {
        if (row is null || _service is null)
        {
            return;
        }
        _service.Repaste(row.Entry);
    }

    /// <summary>
    /// Mouse activation, split by the owner's 点击条目时 setting
    /// (ClipboardClickAction): the single-click modes fire on the
    /// press's release (the long-standing sensitive path), the
    /// double-click modes fire on the second press itself
    /// (ClickCount 2) and swallow its release, and 不自动粘贴 lets
    /// clicks do nothing but select. The keyboard flow (Enter and
    /// the digit keys) is deliberately not governed by this setting
    /// and always pastes.
    /// </summary>
    private void ActivateRow(ClipboardRow row, bool doubleClick)
    {
        if (_service is null)
        {
            return;
        }
        switch (_service.ClickAction)
        {
            case ClipboardClickAction.SingleClickPaste when !doubleClick:
                PasteRow(row);
                break;
            case ClipboardClickAction.DoubleClickPaste when doubleClick:
                PasteRow(row);
                break;
            case ClipboardClickAction.SingleClickCopy when !doubleClick:
                CopyRow(row);
                break;
            case ClipboardClickAction.DoubleClickCopy when doubleClick:
                CopyRow(row);
                break;
        }
    }

    private void HistoryList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Mouse activity hands the highlight back to the pointer.
        KeyboardHighlightActive = false;
        // A fresh press starts a fresh gesture: forget any drag the
        // previous press performed (its MouseUp may never have reached
        // this view when the drop landed in another app).
        _dragConsumed = false;
        _clickConsumed = false;
        _pressPoint = e.GetPosition(HistoryList);
        _pressRow = FindRowItem(e.OriginalSource as DependencyObject)?.Content as ClipboardRow;
        if (e.ClickCount == 2 && _pressRow is { } row)
        {
            // The double-click modes act on the second press itself.
            // The press must not also arm a drag, and its release is
            // swallowed by _clickConsumed so nothing fires twice.
            // (In the single-click modes the first click has already
            // acted, so ActivateRow simply has nothing to do here.)
            _pressRow = null;
            _clickConsumed = true;
            ActivateRow(row, doubleClick: true);
        }
    }

    private void HistoryList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        // The pointer is moving: it owns the highlight again (the
        // hover trigger lights the row under it, and the keyboard-
        // lit selection stands down).
        KeyboardHighlightActive = false;
        if (_service is null || e.LeftButton != MouseButtonState.Pressed || _pressRow is null)
        {
            return;
        }
        var current = e.GetPosition(HistoryList);
        if (Math.Abs(current.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return; // still a click in progress, not a drag
        }
        var row = _pressRow;
        _pressRow = null;
        _dragConsumed = true;
        try
        {
            // Text-family entries ride the hand-written COM data
            // object (NativeTextDataObject, modeled on EcoPaste's):
            // the WPF and WinForms framework shells were both refused
            // by strict modern drop targets while lenient ones took
            // the same payload. File and image entries keep the
            // WinForms shell — no target ever refused them. Either
            // way the drag starts through NativeDragDrop, because
            // WPF's own DoDragDrop cannot carry a foreign shell.
            if (row.Entry.Kind is ClipboardHistoryEntryKind.Text
                or ClipboardHistoryEntryKind.Html
                or ClipboardHistoryEntryKind.Rtf)
            {
                NativeDragDrop.DoDragDrop(ClipboardDragData.BuildTextDataObject(row.Entry));
            }
            else
            {
                NativeDragDrop.DoDragDrop(ClipboardDragData.Build(_service, row.Entry));
            }
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // The OLE drag can fault from the target's side (a
            // window dying mid-drag, a marshal failure): the gesture
            // is simply over, like the launcher's drag-out treats
            // it — it must not escape into the dispatcher.
        }
    }

    private void HistoryList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragConsumed)
        {
            // This press already did its work as a drag-out; the
            // release must not also paste the entry.
            _dragConsumed = false;
            _pressRow = null;
            return;
        }
        if (_clickConsumed)
        {
            // The second press of a double click already activated
            // the entry on the way down; the release stays inert.
            _clickConsumed = false;
            _pressRow = null;
            return;
        }
        if (FindRowItem(e.OriginalSource as DependencyObject)?.Content is ClipboardRow row)
        {
            // Single-click modes act here, on the release — the path
            // single-click paste has always taken, so its feel is
            // unchanged. In the double-click and select-only modes
            // ActivateRow leaves the release to mere selection.
            ActivateRow(row, doubleClick: false);
        }
    }

    /// <summary>
    /// Wheel feel: the system default scrolls three lines per notch,
    /// which flings several tall entry cards past in one flick. One
    /// notch here moves ≈48 px (about one compact entry), and
    /// fractional deltas from precision touchpads scale with the
    /// delta, so small swipes stay proportional. The list scrolls
    /// by pixels (CanContentScroll off in the XAML); virtualization
    /// is untouched.
    /// </summary>
    private void HistoryList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var scroller = FindVisualChild<ScrollViewer>(HistoryList);
        if (scroller is null)
        {
            return;
        }
        var step = e.Delta / 120d * 48d;
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset - step);
        e.Handled = true;
    }

    private void HistoryList_MouseLeave(object sender, MouseEventArgs e)
    {
        // The pointer left the list entirely: nothing stays lit.
        KeyboardHighlightActive = false;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }
            if (FindVisualChild<T>(child) is { } nested)
            {
                return nested;
            }
        }
        return null;
    }

    private void HistoryList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_service is null)
        {
            return;
        }
        var item = FindRowItem(e.OriginalSource as DependencyObject);
        if (item?.Content is not ClipboardRow row)
        {
            return;
        }
        HistoryList.SelectedIndex = HistoryList.ItemContainerGenerator.IndexFromContainer(item);
        var menu = ClipboardEntryMenu.Build(_service, row.Entry, new ClipboardEntryMenuActions
        {
            AfterPaste = () => PasteCompleted?.Invoke(),
            PreviewRequested = OpenPreview,
            NoteEditRequested = EditNote,
            NewGroupRequested = CreateGroupFor,
            DeleteRequested = entry => DeleteEntryGuarded(entry),
            SaveImageRequested = SaveImageAs
        });
        menu.PlacementTarget = item;
        OpenMenuWithSuspension(menu);
        e.Handled = true;
    }

    private static ListBoxItem? FindRowItem(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ListBoxItem item)
            {
                return item;
            }
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private void EditNote(ClipboardHistoryEntry entry)
    {
        if (_service is null)
        {
            return;
        }
        using var suspension = SuspendPanelAutoHide();
        if (ClipboardNoteWindow.Edit(Window.GetWindow(this), entry.Note, out var note))
        {
            _service.SetNote(entry, note);
        }
    }

    private void CreateGroupFor(ClipboardHistoryEntry entry)
    {
        if (_service is null)
        {
            return;
        }
        using var suspension = SuspendPanelAutoHide();
        var name = ClipboardTextInputWindow.Prompt(
            Window.GetWindow(this),
            "新建分组",
            string.Empty,
            value => value.Length == 0 ? "分组名不能为空。" : null);
        if (name is null)
        {
            return;
        }
        // When the name already exists CreateGroup declines — either
        // way the group exists afterwards and the entry can move in.
        _service.CreateGroup(name);
        _service.SetGroup(entry, name);
    }

    /// <summary>
    /// The one deletion flow both the entry menu and the Delete key
    /// run (ACT-08): the graded protection refuses protected entries
    /// outright (the menu already shows them disabled; the key lands
    /// here), an allowed deletion asks first while the owner's
    /// 删除确认 switch is on, and only then does the entry go.
    /// Returns whether the entry was actually deleted.
    /// </summary>
    private bool DeleteEntryGuarded(ClipboardHistoryEntry entry)
    {
        if (_service is null || !_service.CanDelete(entry))
        {
            return false;
        }
        if (_service.ConfirmDelete)
        {
            using var suspension = SuspendPanelAutoHide();
            var preview = entry.Preview.Length > 80 ? entry.Preview[..80] + "…" : entry.Preview;
            if (!ClipboardConfirmWindow.Confirm(
                    Window.GetWindow(this),
                    "删除条目",
                    $"删除这条历史？\n\n{preview}",
                    "删除"))
            {
                return false;
            }
        }
        _service.Remove(entry);
        return true;
    }

    /// <summary>
    /// 图片另存为： the save dialog is a native window, so the
    /// panel's auto-hide is suspended across it; the service writes
    /// the stored original (or encodes the best image it holds).
    /// </summary>
    private void SaveImageAs(ClipboardHistoryEntry entry)
    {
        if (_service is null)
        {
            return;
        }
        using var suspension = SuspendPanelAutoHide();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "图片另存为",
            Filter = "PNG 图片 (*.png)|*.png",
            DefaultExt = ".png",
            AddExtension = true,
            FileName = $"图片_{entry.CapturedAtUtc.ToLocalTime():yyyyMMdd_HHmmss}.png"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            _service.SaveImageCopyTo(entry, dialog.FileName);
        }
    }

    // ------------------------------------------------------------------
    // Preview overlay

    internal bool IsPreviewOpen => PreviewOverlay.Visibility == Visibility.Visible;

    internal void OpenPreview(ClipboardHistoryEntry entry)
    {
        if (_service is null)
        {
            return;
        }
        _previewEntry = entry;
        var title = $"{ClipboardEntryPresentation.KindLabel(entry)} · {ClipboardEntryPresentation.TimeLabel(entry)}";
        if (!string.IsNullOrWhiteSpace(entry.GroupName))
        {
            title += $" · {entry.GroupName}";
        }
        if (entry.IsFavorite)
        {
            title += " · ★";
        }
        if (entry.IsPinned)
        {
            title += " · 置顶";
        }
        PreviewTitle.Text = title;
        if (string.IsNullOrWhiteSpace(entry.Note))
        {
            PreviewNote.Visibility = Visibility.Collapsed;
        }
        else
        {
            PreviewNote.Text = "备注：" + entry.Note;
            PreviewNote.Visibility = Visibility.Visible;
        }
        PreviewContent.Content = BuildPreviewContent(entry);
        PreviewOverlay.Visibility = Visibility.Visible;
        PreviewCloseButton.Focus();
    }

    private object BuildPreviewContent(ClipboardHistoryEntry entry)
    {
        switch (entry.Kind)
        {
            case ClipboardHistoryEntryKind.Image:
            {
                var image = _service!.LoadBestImage(entry) ?? ResolveEntryImage(entry);
                if (image is null)
                {
                    return new TextBlock
                    {
                        Text = "图片",
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Opacity = 0.55
                    };
                }
                return new Image
                {
                    Source = image,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            case ClipboardHistoryEntryKind.Files:
                return ReadOnlyText(string.Join(Environment.NewLine, entry.FilePaths));
            default:
                // Text family: the full plain-text form — for HTML and
                // RTF entries that is the rendering the owner reads,
                // not the markup payload.
                return ReadOnlyText(entry.Text ?? entry.Preview);
        }
    }

    private TextBox ReadOnlyText(string text) => new()
    {
        Text = text,
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Background = (Brush)FindResource("ClipPanelControlBrush"),
        Foreground = Brushes.White,
        CaretBrush = Brushes.White,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(8),
        FontSize = 13
    };

    internal void ClosePreview()
    {
        if (!IsPreviewOpen)
        {
            return;
        }
        PreviewOverlay.Visibility = Visibility.Collapsed;
        PreviewContent.Content = null;
        _previewEntry = null;
        if (_compact)
        {
            HistoryList.Focus();
        }
        else
        {
            SearchBox.Focus();
        }
    }

    private void PreviewCloseButton_Click(object sender, RoutedEventArgs e) => ClosePreview();

    // ------------------------------------------------------------------
    // Keyboard flow

    private void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (IsPreviewOpen)
        {
            if (e.Key == Key.Escape)
            {
                ClosePreview();
                e.Handled = true;
            }
            return;
        }
        switch (e.Key)
        {
            case Key.Escape:
                EscapeRequested?.Invoke();
                e.Handled = true;
                break;
            case Key.Return when Keyboard.FocusedElement is not Button:
                PasteRow(HistoryList.SelectedItem as ClipboardRow ?? FirstRow());
                e.Handled = true;
                break;
            case Key.Down when SearchBox.IsKeyboardFocused:
                MoveSelection(1);
                e.Handled = true;
                break;
            case Key.Up when SearchBox.IsKeyboardFocused:
                MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.Down when HistoryList.IsKeyboardFocusWithin:
            case Key.Up when HistoryList.IsKeyboardFocusWithin:
            case Key.PageDown when HistoryList.IsKeyboardFocusWithin:
            case Key.PageUp when HistoryList.IsKeyboardFocusWithin:
                // The list navigates itself; just light the row it
                // lands on. The key is deliberately not handled.
                KeyboardHighlightActive = true;
                break;
            case Key.Delete when HistoryList.IsKeyboardFocusWithin:
                DeleteSelected();
                e.Handled = true;
                break;
            case Key.Space when Keyboard.FocusedElement is not Button
                && (HistoryList.IsKeyboardFocusWithin
                    || (SearchBox.IsKeyboardFocused && SearchBox.Text.Length == 0)):
                // Space previews the selected entry. In a non-empty
                // search box Space is just typing, so the preview only
                // claims it while the box is empty or the list itself
                // holds focus.
                if (HistoryList.SelectedItem is ClipboardRow row)
                {
                    OpenPreview(row.Entry);
                    e.Handled = true;
                }
                break;
            default:
                // Digits are quick-pick keys only while the search box
                // is empty; with a query typed they are just input.
                if (Keyboard.Modifiers == ModifierKeys.None
                    && SearchBox.Text.Length == 0
                    && TryDigitIndex(e.Key, out var index)
                    && index < HistoryList.Items.Count)
                {
                    PasteRow((ClipboardRow)HistoryList.Items[index]);
                    e.Handled = true;
                }
                break;
        }
    }

    private ClipboardRow? FirstRow() =>
        HistoryList.Items.Count > 0 ? (ClipboardRow)HistoryList.Items[0] : null;

    private void MoveSelection(int delta)
    {
        var count = HistoryList.Items.Count;
        if (count == 0)
        {
            return;
        }
        var next = HistoryList.SelectedIndex < 0
            ? (delta > 0 ? 0 : count - 1)
            : Math.Clamp(HistoryList.SelectedIndex + delta, 0, count - 1);
        KeyboardHighlightActive = true;
        HistoryList.SelectedIndex = next;
        if (HistoryList.SelectedItem is not null)
        {
            HistoryList.ScrollIntoView(HistoryList.SelectedItem);
        }
    }

    private void DeleteSelected()
    {
        if (_service is null || HistoryList.SelectedItem is not ClipboardRow row)
        {
            return;
        }
        var index = HistoryList.SelectedIndex;
        if (!DeleteEntryGuarded(row.Entry))
        {
            // Protected, or the owner declined the confirmation: the
            // selection stays where it was.
            return;
        }
        // HistoryChanged has already refreshed the list in place.
        if (HistoryList.Items.Count > 0)
        {
            KeyboardHighlightActive = true;
            HistoryList.SelectedIndex = Math.Min(index, HistoryList.Items.Count - 1);
            if (HistoryList.SelectedItem is not null)
            {
                HistoryList.ScrollIntoView(HistoryList.SelectedItem);
            }
        }
    }

    private static bool TryDigitIndex(Key key, out int index)
    {
        if (key >= Key.D1 && key <= Key.D9)
        {
            index = key - Key.D1;
            return true;
        }
        if (key >= Key.NumPad1 && key <= Key.NumPad9)
        {
            index = key - Key.NumPad1;
            return true;
        }
        index = -1;
        return false;
    }
}

/// <summary>
/// One entry card's bindings, built identically for both faces by
/// the shared list view: the EcoPaste header (source icon, kind
/// label, pin marker, favourite star, group chip, time) over the
/// content — two lines of text for the text family and files, a
/// whole-picture band for images — with the owner's note as a quiet
/// line underneath.
/// </summary>
internal sealed class ClipboardRow
{
    public ClipboardRow(
        ClipboardHistoryEntry entry,
        BitmapSource? entryImage,
        double displayWidth,
        double imageMaxHeightPx)
    {
        Entry = entry;
        TypeLabel = ClipboardEntryPresentation.KindLabel(entry);
        TimeLabel = ClipboardEntryPresentation.TimeLabel(entry);
        BodyText = ClipboardEntryPresentation.BodyText(entry);
        IsPinned = entry.IsPinned;
        IsFavorite = entry.IsFavorite;
        GroupLabel = entry.GroupName ?? string.Empty;
        NoteLabel = string.IsNullOrWhiteSpace(entry.Note)
            ? string.Empty
            : "备注：" + entry.Note.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        SourceIconImage = ClipboardEntryPresentation.LoadBitmap(entry.SourceIconBase64);
        EntryImage = entryImage;
        ImageBandHeight = ClipboardEntryPresentation.ImageBandHeight(displayWidth, entryImage, imageMaxHeightPx);
        ImagePlaceholderVisibility = entryImage is null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public ClipboardHistoryEntry Entry { get; }
    public string TypeLabel { get; }
    public string TimeLabel { get; }
    public string BodyText { get; }
    public bool IsPinned { get; }
    public bool IsFavorite { get; }
    public string GroupLabel { get; }
    public bool HasGroup => !string.IsNullOrWhiteSpace(Entry.GroupName);
    public string NoteLabel { get; }
    public bool HasNote => !string.IsNullOrWhiteSpace(Entry.Note);
    public BitmapImage? SourceIconImage { get; }
    public bool HasSourceIcon => SourceIconImage is not null;
    public BitmapSource? EntryImage { get; }
    public double ImageBandHeight { get; }
    public Visibility ImagePlaceholderVisibility { get; }
    public Visibility TextBodyVisibility =>
        Entry.Kind == ClipboardHistoryEntryKind.Image ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ImageBodyVisibility =>
        Entry.Kind == ClipboardHistoryEntryKind.Image ? Visibility.Visible : Visibility.Collapsed;
}
