using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Button = System.Windows.Controls.Button;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfOpenFolderDialog = Microsoft.Win32.OpenFolderDialog;

namespace BingLan.App.Windows;

public partial class FileBoxWindow : WidgetWindowBase
{
    private const string MyComputerEntry = "shell:MyComputerFolder";
    private const string RecycleBinEntry = "shell:RecycleBinFolder";
    // 磁贴最大档 54 DIP，300% 缩放约 162 物理像素；留点余量，别把整张大图读进内存。
    private const int TileThumbnailPixels = 160;
    private const double StandardTitleFontSize = 19d;
    private const double CompactTitleFontSize = 15d;
    private const double StandardTitleBarHeight = 48d;
    private const double CompactTitleBarHeight = 40d;
    private static readonly SemaphoreSlim ProbeLimiter = new(2, 2);

    private readonly ObservableCollection<FileTile> _items;
    private readonly HashSet<Button> _singleClickFileTiles = [];
    // The selection lives on mapping ids so it survives tiles being replaced (icon refresh)
    // or the list being rebuilt; the anchor remembers where a Shift range starts.
    private readonly HashSet<Guid> _selectedIds = [];
    private readonly CancellationTokenSource _closeCts = new();
    private CancellationTokenSource? _missingReprobeCts;
    private Guid? _missingReprobeTabId;
    private readonly Dictionary<Guid, long> _pendingSorts = [];
    private long _sortRevision;
    private readonly CardFoldAnimator _foldAnimator;
    private readonly System.Windows.Threading.DispatcherTimer _autoCollapseTimer = new()
    {
        Interval = FileBoxAutoCollapseRules.IdleDelay
    };
    private readonly System.Windows.Threading.DispatcherTimer _dragExpandTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(220)
    };
    private readonly System.Windows.Threading.DispatcherTimer _hoverExpandTimer = new()
    {
        Interval = FileBoxAutoCollapseRules.HoverExpandDelay
    };
    private Guid? _selectionAnchor;
    private bool _initialIconLoadStarted;
    private int _modalDialogDepth;
    private bool _isTileOrFileDragActive;
    private bool _externalDragOver;
    private bool _expandedForExternalDrag;
    private bool _pinnedOpenForSession;
    private bool _suppressHoverExpandUntilLeave;
    private bool _expandedHeightTemporarilyClamped;
    private (int X, int Y)? _foldedTitlePressPoint;

    internal event Action? DragOutStarted;
    internal event Action? DragOutEnded;
    internal event Action? ItemOpened;
    internal event Action? PeekEscapeRequested;

    public FileBoxWindow(FileBoxState state)
        : this([state])
    {
    }

    public FileBoxWindow(IReadOnlyList<FileBoxState> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        if (members.Count == 0)
        {
            throw new ArgumentException("A file box window requires at least one box state.", nameof(members));
        }

        _tabs = members.OrderBy(m => m.TabOrder).ToList();
        var state = _tabs.FirstOrDefault(m => m.IsActiveTab) ?? _tabs[0];
        State = state;
        ConfirmDeleteOriginal = AskDeleteOriginal;
        ConfirmFolderMove = prompt => MessageBox.Show(this, prompt, "移动原文件", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        ConfirmDeleteOriginals = AskDeleteOriginals;
        ConfirmEnableDeleteOriginals = AskEnableDeleteOriginals;
        AllBoxStates = () => _tabs.Concat(OtherBoxes().SelectMany(other => other.Tabs));
        _items = new ObservableCollection<FileTile>(
            state.Items.OrderBy(x => x.Order).Select(x => new FileTile(x, null)));
        InitializeComponent();
        _foldAnimator = new CardFoldAnimator(this, BodySurface);
        DataContext = state;
        if (state.IsUnclaimedDesktop)
        {
            AddButton.Visibility = Visibility.Collapsed;
            TemporarilyHideButton.Visibility = Visibility.Visible;
            FileBoxEmptyTitleText.Text = "没有未归类的桌面项目";
            FileBoxEmptyGuideText.Visibility = Visibility.Collapsed;
            AutoOrganizeButton.ToolTip = "按规则和类型一键整理全部桌面项目，并清除各盒已失效项";
            FileList.IsVisibleChanged += (_, _) => RefreshUnclaimedHighlights();
        }
        ApplyAppearance(state.Appearance);
        FileList.ItemsSource = _items;
        ApplyViewMode();
        ApplyPlacement(state.Placement, state.IsLocked);
        WidgetCornerRadius = state.CornerRadius;
        RefreshExpansionLayout();
        InitializeGroups();
        InitializeRecycleBinWatch();
        RefreshCount();
        if (state.IsCollapsed)
        {
            SetCollapsed(true);
        }
        RefreshPinOpenButton();
        InitializeHoverReveal();
        InitializeUnclaimedFrameless();
        _autoCollapseTimer.Tick += (_, _) => OnAutoCollapseTimerTick();
        _dragExpandTimer.Tick += (_, _) => OnDragExpandTimerTick();
        _hoverExpandTimer.Tick += (_, _) => OnHoverExpandTimerTick();
        HookAutoCollapseContextMenus();
        LocationChanged += (_, _) => NotifyOverlapLayoutChanged();
        SizeChanged += (_, _) => NotifyOverlapLayoutChanged();
        IsVisibleChanged += (_, _) => NotifyOverlapLayoutChanged();
        Activated += (_, _) =>
        {
            if (!State.IsCollapsed)
            {
                TouchOverlapRecency();
            }
            NotifyOverlapLayoutChanged();
        };
        PreviewMouseDown += (_, _) =>
        {
            if (!State.IsCollapsed)
            {
                TouchOverlapRecency();
                NotifyOverlapLayoutChanged();
            }
        };
        MouseEnter += (_, _) =>
        {
            RefreshAutoCollapseTimer();
            RefreshHoverExpandTimer();
            RefreshHoverRevealState();
        };
        MouseLeave += (_, _) =>
        {
            _suppressHoverExpandUntilLeave = false;
            RefreshAutoCollapseTimer();
            RefreshHoverExpandTimer();
            RefreshHoverRevealState();
        };
        DragEnter += (_, e) =>
        {
            if (IsUnclaimedDesktop && RejectIncomingUnclaimedDrop(e, GetBoxDragPayload(e)))
            {
                return;
            }
            _externalDragOver = true;
            _hoverExpandTimer.Stop();
            if (IsEdgeDocked && !IsEdgeDockExpanded && e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
            {
                EdgeDockFileDragNear?.Invoke(this);
            }
            else if (State.IsCollapsed && e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
            {
                _dragExpandTimer.Stop();
                _dragExpandTimer.Start();
            }
            RefreshAutoCollapseTimer();
            RefreshHoverRevealState();
            NotifyOverlapLayoutChanged();
        };
        DragLeave += (_, _) =>
        {
            ClearDropIndicators();
            _externalDragOver = false;
            _dragExpandTimer.Stop();
            if (_expandedForExternalDrag && !IsCursorInsideWindow())
            {
                _expandedForExternalDrag = false;
                SetCollapsed(true, animate: true);
            }
            RefreshAutoCollapseTimer();
            RefreshHoverExpandTimer();
            RefreshHoverRevealState();
            NotifyOverlapLayoutChanged();
        };
        Loaded += FileBoxWindow_Loaded;
        ActiveTabSwitching += _ => CancelMissingTileReprobe();
        ActiveTabChanged += _ =>
        {
            if (_missingReprobeTabId is { } tabId && tabId != State.Id)
            {
                CancelMissingTileReprobe();
            }
        };
        PreviewKeyDown += FileBoxWindow_PreviewKeyDown;
        // The base window marks a press it starts a drag from as handled; that press still clears the selection.
        AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(FileBoxWindow_BackgroundPointerDown), handledEventsToo: true);
        PreviewMouseLeftButtonDown += FileBoxWindow_TitleBarPointerDown;
        PreviewMouseLeftButtonUp += FileBoxWindow_TitleBarPointerUp;
        PreviewMouseRightButtonDown += (_, _) =>
        {
            _hoverExpandTimer.Stop();
            if (State.IsCollapsed)
            {
                _suppressHoverExpandUntilLeave = true;
            }
        };
    }

    public FileBoxState State { get; private set; }

    internal bool IsFoldAnimating => _foldAnimator.IsAnimating;

    internal bool InitialProbeCompleted { get; private set; }

    internal bool IsAutoCollapseTimerRunning => _autoCollapseTimer.IsEnabled;

    internal bool IsHoverExpandTimerRunning => _hoverExpandTimer.IsEnabled;

    internal bool IsEdgeDocked => State.EdgeDockSide is not null;

    private bool _edgeDockExpanded;

    // The saved docking preference stays checked while a shared interior edge temporarily shows a full box.
    internal bool IsEdgeDockSuspended { get; private set; }

    internal bool IsEdgeDockExpanded
    {
        get => _edgeDockExpanded || IsEdgeDockSuspended;
        private set => _edgeDockExpanded = value;
    }

    internal bool IsEdgeDockInteractionBusy =>
        IsTitleEditing
        || HasOpenContextMenu()
        || _modalDialogDepth > 0
        || _isTileOrFileDragActive
        || _externalDragOver
        || IsDraggingOrResizing;

    internal event Action<FileBoxWindow, bool>? EdgeDockToggled;

    internal event Action<FileBoxWindow, bool>? EdgeDockStateChanged;

    internal event Action<FileBoxWindow>? EdgeDockFileDragNear;

    internal void NotifyEdgeDockStateChanged() =>
        EdgeDockStateChanged?.Invoke(this, IsEdgeDocked);

    protected override void PopulateContextMenu(System.Windows.Controls.ContextMenu menu)
    {
        var hoverExpand = new System.Windows.Controls.MenuItem
        {
            Header = "悬停标题栏自动展开",
            IsCheckable = true
        };
        hoverExpand.Click += (_, _) => SetHoverExpand(hoverExpand.IsChecked);

        var hideWhenIdle = new System.Windows.Controls.MenuItem
        {
            Header = "平时隐藏（移入显示）",
            IsCheckable = true
        };
        hideWhenIdle.Click += (_, _) => SetHideWhenIdle(hideWhenIdle.IsChecked);

        var edgeDock = new System.Windows.Controls.MenuItem
        {
            Header = "贴边隐藏",
            IsCheckable = true
        };
        edgeDock.Click += (_, _) => EdgeDockToggled?.Invoke(this, edgeDock.IsChecked);

        var mergeInto = new System.Windows.Controls.MenuItem
        {
            Header = "和其他收纳盒合成一个",
            Visibility = Visibility.Collapsed
        };

        var hoverSwitch = new System.Windows.Controls.MenuItem
        {
            Header = "悬停标签自动切换",
            IsCheckable = true,
            Visibility = Visibility.Collapsed
        };
        hoverSwitch.Click += (_, _) => SetHoverSwitchTabs(hoverSwitch.IsChecked);

        var detachTab = new System.Windows.Controls.MenuItem
        {
            Header = "移出当前标签",
            Visibility = Visibility.Collapsed
        };
        detachTab.Click += (_, _) => DetachTabRequested?.Invoke(this, State);

        var splitGroup = new System.Windows.Controls.MenuItem
        {
            Header = "拆分为独立收纳盒",
            Visibility = Visibility.Collapsed
        };
        splitGroup.Click += (_, _) => SplitGroupRequested?.Invoke(this);

        var deleteTab = new System.Windows.Controls.MenuItem
        {
            Header = "删除当前标签…",
            Visibility = Visibility.Collapsed
        };
        deleteTab.Click += (_, _) => DeleteTabRequested?.Invoke(this, State);

        var groupSeparator = new System.Windows.Controls.Separator
        {
            Visibility = Visibility.Collapsed
        };

        var sectionLayout = new System.Windows.Controls.MenuItem
        {
            Header = "分区显示（各分类同时可见）",
            IsCheckable = true,
            Visibility = Visibility.Collapsed
        };
        sectionLayout.Click += (_, _) => SetGroupLayout(sectionLayout.IsChecked
            ? FileBoxGroupLayout.Sections
            : FileBoxGroupLayout.Tabs);

        var showFolder = new System.Windows.Controls.MenuItem
        {
            Header = "改为显示文件夹内容…",
            ToolTip = "只有空的收纳盒可以改；显示的是文件夹里的内容，只能打开和复制",
            Visibility = Visibility.Collapsed
        };
        showFolder.Click += (_, _) => ShowFolderInBox();

        var stopFolder = new System.Windows.Controls.MenuItem
        {
            Header = "改回普通收纳盒",
            Visibility = Visibility.Collapsed
        };
        stopFolder.Click += (_, _) => StopShowingFolder();

        menu.Opened += (_, _) =>
        {
            hoverExpand.IsChecked = State.HoverExpand;
            hoverExpand.IsEnabled = !IsEdgeDocked;
            hideWhenIdle.IsChecked = State.HideWhenIdle;
            hideWhenIdle.IsEnabled = !IsEdgeDocked;
            edgeDock.IsChecked = IsEdgeDocked;

            mergeInto.Items.Clear();
            foreach (var other in OtherBoxes())
            {
                if (!other.IsVisible || other.IsEdgeDocked || other.IsUnclaimedDesktop || other.IsFolderView)
                {
                    continue;
                }
                var captured = other;
                var label = FileBoxGroupRules.FormatGroupDisplayTitle(captured.Tabs, captured.State.Id);
                var target = new System.Windows.Controls.MenuItem { Header = label };
                target.Click += (_, _) => MergeRequested?.Invoke(this, captured);
                mergeInto.Items.Add(target);
            }
            showFolder.Visibility = FolderViewRules.CanShowFolder(State) ? Visibility.Visible : Visibility.Collapsed;
            stopFolder.Visibility = IsFolderView ? Visibility.Visible : Visibility.Collapsed;
            mergeInto.Visibility = !IsUnclaimedDesktop && !IsEdgeDocked && !IsFolderView && mergeInto.Items.Count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;

            var groupedVisibility = IsGrouped ? Visibility.Visible : Visibility.Collapsed;
            groupSeparator.Visibility = groupedVisibility;
            sectionLayout.Visibility = groupedVisibility;
            sectionLayout.IsChecked = IsSectionLayout;
            // 分区显示没有标签条，悬停切换无从谈起；删除与移出改叫“分区”。
            hoverSwitch.Visibility = IsGrouped && !IsSectionLayout ? Visibility.Visible : Visibility.Collapsed;
            detachTab.Header = IsSectionLayout ? "移出当前分区" : "移出当前标签";
            deleteTab.Header = IsSectionLayout ? "删除当前分区…（不删文件）" : "删除当前标签…";
            hoverSwitch.IsChecked = State.HoverSwitchTabs;
            detachTab.Visibility = groupedVisibility;
            splitGroup.Visibility = groupedVisibility;
            deleteTab.Visibility = groupedVisibility;
        };

        menu.Items.Add(hoverExpand);
        menu.Items.Add(hideWhenIdle);
        menu.Items.Add(edgeDock);
        menu.Items.Add(showFolder);
        menu.Items.Add(stopFolder);
        menu.Items.Add(mergeInto);
        menu.Items.Add(groupSeparator);
        menu.Items.Add(sectionLayout);
        menu.Items.Add(hoverSwitch);
        menu.Items.Add(detachTab);
        menu.Items.Add(splitGroup);
        menu.Items.Add(deleteTab);
        AddUnclaimedDesktopMenuItems(menu);
    }

    protected override bool SuppressLayeredClip => IsEdgeDocked && !IsEdgeDockExpanded;

    internal override bool PreferClampHeightAtBottomEdge => !ExpandsUpward;

    internal override bool KeepDragOutOfReservedEdges => !IsEdgeDocked;

    protected override bool IsHitTestPointInside(System.Windows.Point point)
    {
        if (IsOccludedByExpandedBox)
        {
            return false;
        }
        if (IsEdgeDocked && !IsEdgeDockExpanded && State.EdgeDockSide is { } side)
        {
            var width = ActualWidth;
            var height = ActualHeight;
            if (point.Y < 0d || point.Y > height || width <= 0d || height <= 0d)
            {
                return false;
            }
            var strip = Math.Min(FileBoxEdgeDockRules.VisibleTabWidthDip, width);
            return side == FileBoxEdgeDockSide.Left
                ? point.X >= 0d && point.X <= strip
                : point.X >= width - strip && point.X <= width;
        }
        if (!base.IsHitTestPointInside(point))
        {
            return false;
        }
        if (IsFramelessVisual)
        {
            return IsInUnclaimedTitleStrip(point)
                || IsInsideFileTileButton(InputHitTest(point) as DependencyObject);
        }
        return true;
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        ClearTransientTileHighlightOnDeactivate();
    }

    protected override void OnClosed(EventArgs e)
    {
        ClearDropIndicators();
        CancelMissingTileReprobe();
        _autoCollapseTimer.Stop();
        _dragExpandTimer.Stop();
        _hoverExpandTimer.Stop();
        CancelEmptyClose();
        _unclaimedHighlightTimer?.Stop();
        DisposeUnclaimedFrameless();
        DisposeHoverReveal();
        DisposeGroups();
        DisposeRecycleBinWatch();
        _closeCts.Cancel();
        _closeCts.Dispose();
        base.OnClosed(e);
    }

    protected override void OnTitleEditingChanged(bool isEditing)
    {
        RefreshAutoCollapseTimer();
        RefreshHoverExpandTimer();
        RefreshHoverRevealState();
        NotifyOverlapLayoutChanged();
    }

    protected override void OnResizeEnded()
    {
        _expandedHeightTemporarilyClamped = false;
        base.OnResizeEnded();
        NotifyOverlapLayoutChanged();
    }

    protected override void OnDragEnded()
    {
        if (State.IsCollapsed && IsMouseOver)
        {
            _suppressHoverExpandUntilLeave = true;
        }
        RefreshAutoCollapseTimer();
        RefreshHoverExpandTimer();
        RefreshHoverRevealState();
        base.OnDragEnded();
    }

    /// <summary>The other open boxes a mapping can be transferred to.</summary>
    internal Func<IReadOnlyList<FileBoxWindow>> OtherBoxes { get; set; } = () => [];

    /// <summary>Every saved box, including tabs and boxes of disconnected screens; renaming an original updates them all.</summary>
    internal Func<IEnumerable<FileBoxState>> AllBoxStates { get; set; }

    /// <summary>Whether the user turned on deleting originals to the Recycle Bin.</summary>
    internal Func<bool> IsDeleteOriginalsEnabled { get; set; } = () => false;

    /// <summary>
    /// Turns on deleting originals after the user agreed in this box. Without it the
    /// "删除到回收站" entry only appears once the setting is on.
    /// </summary>
    internal Action? EnableDeleteOriginals { get; set; }

    /// <summary>Asks whether to turn on deleting originals for this many items; true to continue.</summary>
    internal Func<int, bool> ConfirmEnableDeleteOriginals { get; set; }

    // 菜单里始终给出“删除到回收站…”，未开启时点它先说明并请用户开启，
    // 免得用户以为收纳盒里的文件删不掉。Delete 键仍只在开启后生效。
    private bool CanOfferDeleteOriginals => IsDeleteOriginalsEnabled() || EnableDeleteOriginals is not null;

    /// <summary>Asks before an original goes to the Recycle Bin; true to continue.</summary>
    internal Func<FileTile, bool> ConfirmDeleteOriginal { get; set; }

    /// <summary>Asks once before several originals go to the Recycle Bin; true to continue.</summary>
    internal Func<IReadOnlyList<FileTile>, bool> ConfirmDeleteOriginals { get; set; }

    internal Func<string, nint, Task<RecycleResult>> RecycleOriginal { get; set; } = RecycleBin.SendAsync;

    /// <summary>Sets the file types and whether folders this box collects when organising.</summary>
    internal void SetCollectRule(IEnumerable<string> extensions, bool folders)
    {
        if (IsUnclaimedDesktop)
        {
            return;
        }

        State.CollectExtensions = FileMappingService.NormalizeExtensions(extensions);
        State.CollectFolders = folders;
        NotifyStateChanged();
    }

    /// <summary>Switches the box between the tile view and the compact list view.</summary>
    internal void SetViewMode(FileBoxViewMode mode)
    {
        if (State.ViewMode == mode)
        {
            return;
        }
        State.ViewMode = mode;
        ApplyViewMode();
        NotifyStateChanged();
    }

    internal void SetIconSize(IconSizeLevel level)
    {
        level = IconSizeRules.Normalize(level);
        if (State.IconSize == level)
        {
            return;
        }
        State.IconSize = level;
        ApplyIconSize();
        NotifyStateChanged();
    }

    internal void SetCompactTitle(bool enabled)
    {
        if (State.CompactTitle == enabled)
        {
            return;
        }
        if (_foldAnimator.IsAnimating)
        {
            SetCollapsed(State.IsCollapsed);
        }
        State.CompactTitle = enabled;
        ApplyCompactTitle();
        SyncGroupSharedProperties();
        NotifyStateChanged();
    }

    private double TitleBarHeight => State.CompactTitle ? CompactTitleBarHeight : StandardTitleBarHeight;

    private void ApplyCompactTitle()
    {
        var compact = State.CompactTitle;
        TitleEditor.FontSize = compact ? CompactTitleFontSize : StandardTitleFontSize;
        TitleBarSurface.Height = TitleBarHeight;
        TitleAccentTag.Height = compact ? 14d : 16d;
        UnclaimedTitleHitStrip.Height = TitleBarHeight;
        if (State.IsCollapsed)
        {
            var previousHeight = State.Placement.Height;
            if (!IsEdgeDocked)
            {
                var upwardBounds = ExpandsUpward && IsLoaded ? CurrentExpansionBounds() : null;
                MinHeight = TitleBarHeight;
                MaxHeight = TitleBarHeight;
                Height = TitleBarHeight;
                if (upwardBounds is { } bounds)
                {
                    var collapsedBounds = FileBoxExpansionRules.ResolveUpwardCollapsedBounds(
                        bounds,
                        VisualTreeHelper.GetDpi(this).DpiScaleY,
                        TitleBarHeight);
                    UpdateEdgeDockPosition(collapsedBounds);
                    WindowScreenRecovery.RememberLayout(this, State.Placement, collapsedBounds);
                }
            }
            else if (State.ExpandUpward && double.IsFinite(previousHeight) && previousHeight > 0d)
            {
                // Keep the saved upward-expanding collapsed placement bottom-anchored when compact
                // title is toggled while edge-docked so undocking restores cleanly without drift.
                var delta = previousHeight - TitleBarHeight;
                if (Math.Abs(delta) > 0.01d)
                {
                    State.Placement.Top += delta;
                    if (State.Placement.MonitorLocal is { } local)
                    {
                        local.LocalTopDip += delta;
                        local.HeightDip = TitleBarHeight;
                    }
                }
            }
            else if (State.Placement.MonitorLocal is { } local)
            {
                local.HeightDip = TitleBarHeight;
            }
            State.Placement.Height = TitleBarHeight;
        }
        // 标题条所在行由展开方向决定，交给同一处布局代码设置，避免向上展开时改错行。
        RefreshExpansionLayout();
    }

    private void ApplyIconSize()
    {
        var level = State.IconSize;
        Resources["FileTileIconSize"] = IconSizeRules.FileBoxIcon(level);
        Resources["FileTileHeight"] = IconSizeRules.FileBoxTileHeight(level);
        Resources["FileTileMinWidth"] = IconSizeRules.FileBoxTileMinWidth(level);
        Resources["FileTileIconRow"] = new GridLength(IconSizeRules.FileBoxIconRow(level));
        Resources["FileTileNameFontSize"] = IconSizeRules.FileBoxNameFontSize(level);
        Resources["FileTileNameLineHeight"] = IconSizeRules.FileBoxNameLineHeight(level);
        Resources["FileTileNameMaxHeight"] = IconSizeRules.FileBoxNameLineHeight(level) * IconSizeRules.FileBoxNameMaxLines;
    }

    /// <summary>Applies the item template and panel that match the box's view mode.</summary>
    private void ApplyViewMode()
    {
        ApplyIconSize();
        ApplyCompactTitle();
        var list = State.ViewMode == FileBoxViewMode.List;
        FileList.ItemTemplate = (DataTemplate)FindResource(list ? "FileRowTemplate" : "FileTileTemplate");
        FileList.ItemsPanel = (System.Windows.Controls.ItemsPanelTemplate)FindResource(
            list ? "FileListPanelTemplate" : "FileTilePanelTemplate");
    }

    internal void AssignDesktopCategory(DesktopGroupCategory category, string title)
    {
        var previous = State.Title;
        State.DesktopCategory = category;
        State.Title = title;
        TitleEditor.Text = title;
        RefreshEdgeDockTabToolTip();
        NotifyStateChanged();
        if (!string.Equals(previous, State.Title, StringComparison.Ordinal))
        {
            NotifyTitleChanged();
        }
    }

    protected override System.Windows.Controls.TextBox? TitleEditorBox => IsUnclaimedDesktop ? null : TitleEditor;

    private void RefreshEdgeDockTabToolTip()
    {
        if (EdgeDockTab is not null)
        {
            EdgeDockTab.ToolTip = FileBoxEdgeDockRules.FormatTabToolTip(State.Title);
        }
    }

    private IEnumerable<string> GetOtherFileBoxTitles() =>
        SameKindOtherTitles?.Invoke() ?? OtherBoxes().Select(other => other.State.Title);

    public override bool ApplyWidgetTitle(string? title, IEnumerable<string>? otherSameKindTitles = null)
    {
        if (IsUnclaimedDesktop)
        {
            return false;
        }

        var committed = WidgetTitleRules.CommitUniqueTitle(
            title,
            EditableWidgetTitleKind.FileBox,
            otherSameKindTitles ?? GetOtherFileBoxTitles());
        var changed = !string.Equals(State.Title, committed, StringComparison.Ordinal);
        State.Title = committed;
        if (!string.Equals(TitleEditor.Text, committed, StringComparison.Ordinal))
        {
            TitleEditor.Text = committed;
        }
        RefreshTabStripItems();
        RefreshEdgeDockTabToolTip();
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
            EditableWidgetTitleKind.FileBox,
            GetOtherFileBoxTitles());
        TitleEditor.Text = State.Title;
        RefreshTabStripItems();
        RefreshEdgeDockTabToolTip();
        NotifyStateChanged();
        if (!string.Equals(previous, State.Title, StringComparison.Ordinal))
        {
            NotifyTitleChanged();
        }
    }

    protected override void OnLockChanged(bool locked)
    {
        State.IsLocked = locked;
        SyncGroupSharedProperties();
    }

    private const double DefaultMinHeight = 166d;

    private void CollapseButton_Click(object sender, RoutedEventArgs e)
    {
        var collapsing = !State.IsCollapsed;
        if (collapsing && IsMouseOver)
        {
            // Keep the box folded until the pointer leaves the title bar so hovering over
            // the collapse button does not immediately bounce it back open.
            _suppressHoverExpandUntilLeave = true;
        }
        SetCollapsed(collapsing, animate: true);
        NotifyStateChanged();
    }

    private async void FileBoxWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (State.IsCollapsed)
        {
            SetCollapsed(true);
        }
        RefreshTabStripLayout();
        RefreshAutoCollapseTimer();
        RefreshHoverRevealState();
        NotifyOverlapLayoutChanged();
        if (_initialIconLoadStarted)
        {
            return;
        }

        _initialIconLoadStarted = true;
        ApplyFolderViewChrome();
        if (IsFolderView)
        {
            await RefreshFolderViewAsync();
            InitialProbeCompleted = true;
            return;
        }
        var initialTabId = State.Id;
        try
        {
            await ProbeTilesAsync(_items.ToArray(), loadMissingIcons: true);
        }
        finally
        {
            InitialProbeCompleted = true;
        }
        if (!IsClosingOrClosed && State.Id == initialTabId)
        {
            ScheduleMissingTileReprobes();
        }
    }

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            e.Handled = true;
        }
    }

    private async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = "选择要映射到文件收纳盒的文件",
            CheckFileExists = true,
            Multiselect = true
        };
        if (RunModalInteraction(() => dialog.ShowDialog(this) == true))
        {
            await AddMappingsWithStatusAsync(dialog.FileNames);
        }
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFolderDialog
        {
            Title = "选择要映射到文件收纳盒的文件夹"
        };
        if (RunModalInteraction(() => dialog.ShowDialog(this) == true))
        {
            await AddMappingsWithStatusAsync([dialog.FolderName]);
        }
    }

    private async void ImportDesktop_Click(object sender, RoutedEventArgs e)
    {
        if (IsFolderView)
        {
            StatusText.Text = FolderViewDropStatus;
            return;
        }
        var targetTab = State;
        AddButton.IsEnabled = false;
        StatusText.Text = "正在扫描用户与公共桌面…";

        try
        {
            var desktopDirectories = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            };
            var children = await Task.Run(
                () => FileMappingService.EnumerateDirectChildren(desktopDirectories));
            // Importing leaves items that already sit in a box where they are.
            var claimed = ClaimedPaths();
            var paths = children.Where(path => !claimed.Contains(path)).ToArray();
            var added = await AddMappingsToBoxAsync(targetTab.Id, paths);
            StatusText.Text = added > 0
                ? (targetTab.Id == State.Id
                    ? $"已新增 {added} 项"
                    : $"已向“{targetTab.Title}”新增 {added} 项")
                : "没有新的桌面项目可导入";
        }
        finally
        {
            AddButton.IsEnabled = true;
        }
    }

    private void AutoOrganize_Click(object sender, RoutedEventArgs e)
    {
        SetOperationStatus(State.IsUnclaimedDesktop
            ? "正在扫描并整理桌面…"
            : FileMappingService.HasCollectRules(State)
                ? "正在整理当前收纳盒…"
                : "正在检查本盒已失效映射…");
        RequestDesktopOrganization();
    }

    private void SortButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            e.Handled = true;
        }
    }

    private async void SortManual_Click(object sender, RoutedEventArgs e) =>
        await ApplySort(FileMappingSortMode.Manual);

    private async void SortName_Click(object sender, RoutedEventArgs e) =>
        await ApplySort(FileMappingSortMode.Name);

    private async void SortType_Click(object sender, RoutedEventArgs e) =>
        await ApplySort(FileMappingSortMode.Type);

    private async void SortModified_Click(object sender, RoutedEventArgs e) =>
        await ApplySort(FileMappingSortMode.Modified);

    public void CaptureState()
    {
        if (!IsEdgeDocked && CanCapturePlacement)
        {
            CopyPlacementTo(State.Placement);
            if (State.IsCollapsed)
            {
                CaptureCollapsedExpansionPlacement();
                State.Placement.Height = TitleBarHeight;
            }
        }
        State.CornerRadius = WidgetCornerRadius;
        // A folder box's tiles come from its folder and are never saved as mappings.
        if (!IsFolderView)
        {
            State.Items = _items.Select(x => x.Mapping).ToList();
        }
        SyncGroupSharedProperties();
    }

    internal bool IsUnclaimedDesktop => State.IsUnclaimedDesktop;

    // Explorer can otherwise fall back to WM_DROPFILES after an OLE file drop is rejected.
    protected override bool AcceptsLegacyFileDrops => !IsUnclaimedDesktop;

    private const string UnclaimedDeleteReason = "隐藏桌面图标期间不能删除「未归类」";
    private const string UnclaimedAddStatus = "「未归类」自动显示桌面上尚未收纳的项目";

    internal override string? DeleteBlockedReason => IsUnclaimedDesktop ? UnclaimedDeleteReason : null;

    private const string InternalBoxDragFormat = "BingLan.FileBoxMappings";

    private sealed record InternalBoxDragPayload(Guid SourceBoxId, Guid[] MappingIds);

    private System.Windows.Point? _tileDragStart;

    // A tile can be dragged out to external apps/Dock (copy or link only; Move is never
    // offered so dragging out cannot move original files on disk), or dropped onto another
    // BingLan file box to transfer (or Ctrl-drag to copy) its mapping directly.
    // 放大预览只在悬停提示打开期间存在，关闭即释放，不进图标缓存。
    private const int PreviewThumbnailPixels = 480;
    private CancellationTokenSource? _previewCts;
    private FileTile? _previewTile;

    private void FileTile_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FileTile tile })
        {
            return;
        }

        ReleasePreview();
        var cts = _previewCts = new CancellationTokenSource();
        _previewTile = tile;
        _ = LoadPreviewAsync(tile, cts);
    }

    private void FileTile_ToolTipClosing(object sender, ToolTipEventArgs e) => ReleasePreview();

    private void ReleasePreview()
    {
        _previewCts?.Cancel();
        _previewCts = null;
        if (_previewTile is { } tile)
        {
            tile.PreviewImage = null;
            _previewTile = null;
        }
    }

    private async Task LoadPreviewAsync(FileTile tile, CancellationTokenSource cts)
    {
        var path = tile.Path;
        var image = await Task.Run(() => CanDrawThumbnail(path)
            ? ShellIconProvider.LoadRasterImageFile(path, PreviewThumbnailPixels, cropToSquare: false)
            : null);
        if (!cts.IsCancellationRequested && ReferenceEquals(_previewCts, cts))
        {
            tile.PreviewImage = image;
        }
    }

    private string? _lastSelectionStatusText;

    // Tiles are immutable snapshots; whenever one is replaced the selection follows the
    // mapping id instead of being lost with the old instance.
    private FileTile CreateTile(FileMappingState mapping, ImageSource? icon)
    {
        var tile = new FileTile(mapping, icon);
        tile.IsSelected = _selectedIds.Contains(mapping.Id);
        return tile;
    }

    private void RemoveMapping_Click(object sender, RoutedEventArgs e)
    {
        if (IsUnclaimedDesktop || (sender as FrameworkElement)?.DataContext is not FileTile tile)
        {
            return;
        }
        AnimateTileExit(tile);
        _items.Remove(tile);
        _selectedIds.Remove(tile.Mapping.Id);
        FileMappingService.Remove(State, tile.Mapping.Id);
        CaptureState();
        RefreshCount();
        NotifyStateChanged();
    }

    private async void DeleteOriginal_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FileTile tile)
        {
            await DeleteOriginalAsync(tile);
        }
    }

    // Delete acts only on focused or selected items and only while deleting originals is
    // on; it never falls back to removing the mapping, so the key has a single meaning.
    // Esc clears a multi-selection; while a title is being edited the key stays with the
    // editor, which commits or cancels the edit itself.
    private async void FileBoxWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (IsTitleEditing)
        {
            return;
        }

        if (e.Key == Key.Back && Keyboard.Modifiers == ModifierKeys.None && TryGoUpFolder())
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (_selectedIds.Count > 0)
            {
                ClearSelection();
                e.Handled = true;
                return;
            }
            PeekEscapeRequested?.Invoke();
            return;
        }

        if (e.Key == Key.Space
            && Keyboard.Modifiers == ModifierKeys.None
            && Keyboard.FocusedElement is FrameworkElement { DataContext: FileTile spaceTile } spaceFocus
            && FileList.IsAncestorOf(spaceFocus)
            && !spaceTile.IsShellEntry
            && !spaceTile.IsMissing)
        {
            e.Handled = true;
            _ = QuickPreviewLauncher.TryTogglePreviewAsync(spaceTile.Path);
            return;
        }

        if (e.Key == Key.C
            && Keyboard.Modifiers == ModifierKeys.Control
            && Keyboard.FocusedElement is FrameworkElement { DataContext: FileTile copyTile } copyFocus
            && FileList.IsAncestorOf(copyFocus))
        {
            e.Handled = true;
            var selection = SelectedTiles();
            CopyToClipboard(selection.Count > 1 && _selectedIds.Contains(copyTile.Mapping.Id) ? selection : [copyTile]);
            return;
        }

        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && IsFolderView)
        {
            StatusText.Text = FolderViewDropStatus;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
        {
            string[]? clipboardPaths = null;
            try
            {
                if (System.Windows.Clipboard.ContainsFileDropList())
                {
                    var list = System.Windows.Clipboard.GetFileDropList();
                    if (list is { Count: > 0 })
                    {
                        clipboardPaths = list.Cast<string>().Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
                    }
                }
            }
            catch
            {
                // Clipboard may be briefly locked by another application; stay quiet.
            }

            if (clipboardPaths is { Length: > 0 })
            {
                e.Handled = true;
                await AddMappingsWithStatusAsync(clipboardPaths);
                return;
            }
        }

        if (e.Key != Key.Delete
            || IsFolderView
            || Keyboard.Modifiers != ModifierKeys.None
            || !IsDeleteOriginalsEnabled()
            || Keyboard.FocusedElement is not FrameworkElement { DataContext: FileTile focusedTile } focused
            || !FileList.IsAncestorOf(focused))
        {
            return;
        }

        var selected = SelectedTiles();
        if (selected.Count > 1 && _selectedIds.Contains(focusedTile.Mapping.Id))
        {
            e.Handled = true;
            await DeleteOriginalsAsync(selected);
            return;
        }

        e.Handled = true;
        await DeleteOriginalAsync(focusedTile);
    }

    private void FileTileBatchContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.ContextMenu menu)
        {
            return;
        }

        var selected = SelectedTiles();
        if (selected.Count == 0)
        {
            menu.IsOpen = false;
            return;
        }

        // Shell entries and stale mappings have no original to recycle.
        var deletable = selected
            .Where(tile => !tile.IsShellEntry && !tile.IsMissing)
            .ToList();
        var deleteVisibility = CanOfferDeleteOriginals && deletable.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        foreach (var element in menu.Items.OfType<FrameworkElement>()
                     .Where(element => Equals(element.Tag, "DeleteOriginal")))
        {
            element.Visibility = deleteVisibility;
        }
        foreach (var item in menu.Items.OfType<System.Windows.Controls.MenuItem>())
        {
            switch (item.Tag as string)
            {
                case "BatchRemove":
                    item.Visibility = IsUnclaimedDesktop ? Visibility.Collapsed : Visibility.Visible;
                    item.Header = $"从收纳盒移除 {selected.Count} 项（不删文件）";
                    break;
                case "DeleteOriginal":
                    item.Header = $"删除 {deletable.Count} 项到回收站…";
                    break;
                case "BatchTransfer":
                    PopulateTransferTargets(item, selected);
                    break;
            }
        }
        if (IsFolderView)
        {
            foreach (var element in menu.Items.OfType<FrameworkElement>()
                         .Where(element => element.Tag is "BatchRemove" or "BatchTransfer" or "DeleteOriginal"))
            {
                element.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void BatchRemoveMappings_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedTiles();
        if (IsUnclaimedDesktop || selected.Count == 0)
        {
            return;
        }

        foreach (var tile in selected)
        {
            AnimateTileExit(tile);
            _items.Remove(tile);
            FileMappingService.Remove(State, tile.Mapping.Id);
        }
        ClearSelection();
        CaptureState();
        RefreshCount();
        NotifyStateChanged();
        StatusText.Text = $"已从收纳盒移除 {selected.Count} 项，原文件未动";
    }

    internal void TransferMappingsByIdsTo(IReadOnlyList<Guid> mappingIds, FileBoxWindow target)
    {
        var idSet = mappingIds.ToHashSet();
        var tiles = _items.Where(tile => idSet.Contains(tile.Mapping.Id)).ToList();
        if (tiles.Count == 0)
        {
            return;
        }
        var (moved, skipped) = BatchTransferMappings(target, tiles);
        target.StatusText.Text = moved > 0
            ? (skipped > 0
                ? $"已从“{State.Title}”转入 {moved} 项（跳过 {skipped} 项重复）"
                : $"已从“{State.Title}”转入 {moved} 项")
            : "所选项目已在此收纳盒中";
    }

    internal void CopyMappingsFrom(FileBoxWindow sourceBox, IReadOnlyList<Guid> mappingIds)
    {
        var idSet = mappingIds.ToHashSet();
        var tiles = sourceBox._items.Where(tile => idSet.Contains(tile.Mapping.Id)).ToList();
        if (tiles.Count == 0)
        {
            return;
        }

        CaptureState();
        var added = 0;
        var skipped = 0;
        foreach (var tile in tiles)
        {
            if (!FileMappingService.CopyMapping(sourceBox.State, State, tile.Mapping.Id, out var clone)
                || clone is null)
            {
                skipped++;
                continue;
            }

            var copyTile = CreateTile(clone, tile.Icon);
            copyTile.IsMissing = tile.IsMissing;
            _items.Add(copyTile);
            added++;
        }

        if (added > 0)
        {
            RefreshCount();
            NotifyStateChanged();
        }

        StatusText.Text = added > 0
            ? (skipped > 0
                ? $"已从“{sourceBox.State.Title}”复制 {added} 项（跳过 {skipped} 项重复）"
                : $"已从“{sourceBox.State.Title}”复制 {added} 项")
            : "所选项目已在此收纳盒中";
    }

    private (int Moved, int Skipped) BatchTransferMappings(FileBoxWindow target, IReadOnlyList<FileTile> selected)
    {
        CaptureState();
        target.CaptureState();
        var moved = 0;
        var skipped = 0;
        foreach (var tile in selected)
        {
            if (!FileMappingService.Transfer(State, target.State, tile.Mapping.Id))
            {
                skipped++;
                continue;
            }
            _tabIconCache.Remove(tile.Mapping);

            _items.Remove(tile);
            _selectedIds.Remove(tile.Mapping.Id);
            var transferred = target.CreateTile(tile.Mapping, tile.Icon);
            transferred.IsMissing = tile.IsMissing;
            target._items.Add(transferred);
            moved++;
        }

        ClearSelection();
        RefreshCount();
        NotifyStateChanged();
        target.RefreshCount();
        target.NotifyStateChanged();
        StatusText.Text = skipped > 0
            ? $"已转移 {moved} 项；{skipped} 项已存在于“{target.State.Title}”"
            : $"已转移 {moved} 项到“{target.State.Title}”";
        return (moved, skipped);
    }

    private bool _deletingOriginal;
    private bool _renamingOriginal;
    private static readonly TimeSpan RenameProbeTimeout = TimeSpan.FromSeconds(2);

    private void MoveMappingUp_Click(object sender, RoutedEventArgs e) =>
        MoveMapping(sender, -1);

    private void MoveMappingDown_Click(object sender, RoutedEventArgs e) =>
        MoveMapping(sender, 1);

    private void MoveMapping(object sender, int offset)
    {
        if ((sender as FrameworkElement)?.DataContext is not FileTile tile)
        {
            return;
        }

        CaptureState();
        if (!FileMappingService.Move(State, tile.Mapping.Id, offset))
        {
            return;
        }

        ReloadItems();
        NotifyStateChanged();
    }

    /// <summary>Paths already held by a box on any screen.</summary>
    internal Func<IReadOnlySet<string>> ClaimedPaths { get; set; } = () => new HashSet<string>();

    /// <summary>Drops newly added items from their other boxes and returns those boxes' titles.</summary>
    internal Func<FileBoxState, IReadOnlyList<FileMappingState>, IReadOnlyList<string>> ReleaseFromOtherBoxes
        { get; set; } = (_, _) => [];

    internal Func<FileBoxState, IReadOnlyList<string>, IReadOnlyList<string>> ExcludeClaimedByOtherBoxes
        { get; set; } = (_, paths) => paths;

    public sealed class FileTile : INotifyPropertyChanged
    {
        public FileTile(FileMappingState mapping)
            : this(mapping, LoadSharedIcon(mapping.Path))
        {
            _isMissing = FileMappingService.IsMissing(mapping);
        }

        public FileTile(FileMappingState mapping, ImageSource? icon)
        {
            Mapping = mapping;
            Path = mapping.Path;
            IsShellEntry = FileMappingService.IsShellEntry(mapping.Path);
            SourceLabel = FileMappingService.FormatSourceLocation(mapping.Path);
            _name = FileMappingService.GetDisplayName(mapping);
            _icon = icon;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public FileMappingState Mapping { get; }
        internal bool CanBrowseFolder { get; init; }
        public string Path { get; }
        public bool IsShellEntry { get; }
        public string SourceLabel { get; }

        private long _iconRequest;
        private long _statusRequest;

        internal long BeginIconProbe() => ++_iconRequest;
        internal long BeginStatusProbe() => ++_statusRequest;

        internal void ApplyProbeResult(bool isMissing, ImageSource? icon, bool hasIconUpdate, long iconRequest, long statusRequest)
        {
            if (statusRequest == _statusRequest)
            {
                IsMissing = isMissing;
            }
            // A completed batch may reach the UI after a newer one-tile refresh.
            if (hasIconUpdate && iconRequest == _iconRequest)
            {
                Icon = icon;
            }
        }

        private string _name;
        public string Name => _name;

        internal void RefreshName()
        {
            var next = FileMappingService.GetDisplayName(Mapping);
            if (_name == next)
            {
                return;
            }
            _name = next;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }

        private bool _isMissing;
        public bool IsMissing
        {
            get => _isMissing;
            internal set
            {
                if (_isMissing == value)
                {
                    return;
                }
                _isMissing = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMissing)));
            }
        }

        private ImageSource? _previewImage;

        /// <summary>The enlarged picture shown in the hover tip; only set while the tip is open.</summary>
        public ImageSource? PreviewImage
        {
            get => _previewImage;
            internal set
            {
                if (ReferenceEquals(_previewImage, value))
                {
                    return;
                }
                _previewImage = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewImage)));
            }
        }

        private ImageSource? _icon;
        public ImageSource? Icon
        {
            get => _icon;
            internal set
            {
                if (ReferenceEquals(_icon, value))
                {
                    return;
                }
                _icon = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
            }
        }

        private bool _isNewUnclaimedItem;
        public bool IsNewUnclaimedItem
        {
            get => _isNewUnclaimedItem;
            internal set
            {
                if (_isNewUnclaimedItem == value)
                {
                    return;
                }
                _isNewUnclaimedItem = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsNewUnclaimedItem)));
            }
        }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                {
                    return;
                }
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
    }
}
