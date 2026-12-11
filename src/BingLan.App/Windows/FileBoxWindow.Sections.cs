using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// Section layout for a file box group: every member shows as a section in one box. The
/// active member keeps using <see cref="FileList"/>, so its tiles keep every existing
/// operation; the other members show above and below it in display order with read-only
/// tiles. Gestures on those tiles are routed explicitly instead of first activating the
/// section, because activating rebuilds the list and would swallow the click: a double
/// click opens, a right click activates and then opens the standard menu on the same item,
/// a drop adds to that section, and a drag carries the files only. Folded sections create
/// no tiles and load no icons.
/// </summary>
public partial class FileBoxWindow
{
    private const string SectionChevronOpen = "";
    private const string SectionChevronClosed = "";
    private readonly ObservableCollection<SectionView> _sectionsBefore = [];
    private readonly ObservableCollection<SectionView> _sectionsAfter = [];
    private Point? _sectionTileDragStart;
    private FileTile? _sectionTileDragSource;
    private string? _sectionSignature;

    /// <summary>Whether this group shows its members as stacked sections.</summary>
    internal bool IsSectionLayout => IsGrouped && State.GroupLayout == FileBoxGroupLayout.Sections;

    /// <summary>One member of the group as a section header plus, when unfolded, its tiles.</summary>
    public sealed class SectionView : INotifyPropertyChanged
    {
        internal SectionView(FileBoxState tab, bool isActive, int? count = null)
        {
            Tab = tab;
            IsActive = isActive;
            _count = count;
        }

        private readonly int? _count;

        public event PropertyChangedEventHandler? PropertyChanged;

        internal FileBoxState Tab { get; }

        internal bool IsActive { get; }

        public ObservableCollection<FileTile> Tiles { get; } = [];

        public string Title => Tab.Title;

        public string CountText => CardFoldSummaryRules.FormatFileBoxSummary(_count ?? Tab.Items.Count);

        public string Chevron => Tab.IsSectionCollapsed ? SectionChevronClosed : SectionChevronOpen;

        public string ChevronToolTip => Tab.IsSectionCollapsed ? $"展开“{Tab.Title}”" : $"收起“{Tab.Title}”";

        public string TitleToolTip => IsActive ? "当前分区：添加、排序和右键操作都作用在这里" : "点一下设为当前分区";

        public Visibility TilesVisibility => Tab.IsSectionCollapsed ? Visibility.Collapsed : Visibility.Visible;

        public Visibility ActiveMarkVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;

        private bool _isDropTarget;

        public Brush DropBackground => _isDropTarget
            ? (Brush)(Application.Current?.TryFindResource("WidgetSubtleControlBrush") ?? Brushes.Transparent)
            : Brushes.Transparent;

        internal void SetDropTarget(bool value)
        {
            if (_isDropTarget != value)
            {
                _isDropTarget = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DropBackground)));
            }
        }
    }

    /// <summary>
    /// Rebuilds the sections around the active one; does nothing visible in tab layout. Many
    /// layout refreshes (edge-dock reveal, expansion) leave the sections as they were, so the
    /// rebuild runs only when membership, order, the active section, folding or an inactive
    /// section's items changed, unless <paramref name="force"/> asks for it.
    /// </summary>
    internal void RefreshSectionLayout(bool force = false)
    {
        if (SectionStack is null)
        {
            return;
        }
        SectionsBefore.ItemsSource ??= _sectionsBefore;
        SectionsAfter.ItemsSource ??= _sectionsAfter;
        var signature = IsSectionLayout
            ? string.Join("|", _tabs.OrderBy(tab => tab.TabOrder).Select(tab =>
                $"{tab.Id}:{tab.Title}:{tab.IsSectionCollapsed}:{(tab.Id == State.Id ? "*" : string.Join(",", tab.Items.Select(item => $"{item.Id}{item.Order}{item.Path}")))}"))
            : string.Empty;
        if (!force && signature == _sectionSignature)
        {
            return;
        }
        _sectionSignature = signature;
        _sectionsBefore.Clear();
        _sectionsAfter.Clear();
        if (!IsSectionLayout)
        {
            ActiveSectionHeader.Content = null;
            ActiveSectionHeader.Visibility = Visibility.Collapsed;
            ActiveSectionHeader.Margin = default;
            FileList.Margin = default;
            FileList.Visibility = Visibility.Visible;
            return;
        }

        var offset = FileListScrollViewer.VerticalOffset;
        var ordered = _tabs.OrderBy(tab => tab.TabOrder).ToList();
        var activeIndex = ordered.FindIndex(tab => tab.Id == State.Id);
        for (var index = 0; index < ordered.Count; index++)
        {
            if (index == activeIndex)
            {
                continue;
            }
            var section = new SectionView(ordered[index], isActive: false);
            LoadSectionTiles(section);
            (index < activeIndex ? _sectionsBefore : _sectionsAfter).Add(section);
        }
        ActiveSectionHeader.Content = new SectionView(State, isActive: true, _items.Count);
        ActiveSectionHeader.Visibility = Visibility.Visible;
        // The same outer spacing as SectionTemplate (margin 0,2,0,4 and bottom padding 2), so
        // the stack does not shift when another section becomes current.
        // A folded current section keeps the bottom spacing on its header, since the hidden
        // list takes no space.
        ActiveSectionHeader.Margin = new Thickness(0, 2, 0, State.IsSectionCollapsed ? 6 : 0);
        FileList.Margin = new Thickness(0, 0, 0, 6);
        FileList.Visibility = State.IsSectionCollapsed ? Visibility.Collapsed : Visibility.Visible;
        // Keep the reader's place when the active section moves within the stack.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
            () => FileListScrollViewer.ScrollToVerticalOffset(offset));
        // Icons the system could not give right after sign-in get the same retries as the
        // active list's.
        if (_missingReprobeCts is null)
        {
            ScheduleMissingTileReprobes();
        }
    }

    /// <summary>Keeps the active section's header count in step with its tiles.</summary>
    private void RefreshActiveSectionHeader()
    {
        if (IsSectionLayout && ActiveSectionHeader is not null)
        {
            ActiveSectionHeader.Content = new SectionView(State, isActive: true, _items.Count);
        }
    }

    /// <summary>The tiles the startup retry looks at: the active list and, in section layout, the other sections' tiles.</summary>
    private IEnumerable<FileTile> ReprobeCandidates() =>
        IsSectionLayout ? _items.Concat(_sectionsBefore.Concat(_sectionsAfter).SelectMany(section => section.Tiles)) : _items;

    private void LoadSectionTiles(SectionView section)
    {
        if (section.Tab.IsSectionCollapsed)
        {
            return;
        }
        var pending = new List<FileTile>();
        foreach (var mapping in section.Tab.Items.OrderBy(item => item.Order))
        {
            var cached = _tabIconCache.Get(mapping);
            var tile = new FileTile(mapping, cached?.Icon) { IsMissing = cached?.IsMissing ?? false };
            section.Tiles.Add(tile);
            if (cached?.Icon is null)
            {
                pending.Add(tile);
            }
        }
        // The same probe the active list uses: shared icon cache, missing-file check and
        // the shared limiter.
        _ = ProbeTilesAsync(pending, loadMissingIcons: true);
    }

    private SectionView? SectionOf(object? dataContext) => dataContext switch
    {
        SectionView section => section,
        FileTile tile => _sectionsBefore.Concat(_sectionsAfter).FirstOrDefault(section => section.Tiles.Contains(tile)),
        _ => null
    };

    private void SectionChevron_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SectionView section)
        {
            return;
        }
        section.Tab.IsSectionCollapsed = !section.Tab.IsSectionCollapsed;
        RefreshSectionLayout(force: true);
        NotifyStateChanged();
        e.Handled = true;
    }

    private void SectionTitle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SectionView { IsActive: false } section)
        {
            ActivateSection(section.Tab);
            e.Handled = true;
        }
    }

    private void ActivateSection(FileBoxState tab)
    {
        if (tab.IsSectionCollapsed)
        {
            tab.IsSectionCollapsed = false;
        }
        if (!SwitchActiveTab(tab.Id))
        {
            RefreshSectionLayout();
        }
    }

    private void SectionTile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FileTile tile)
        {
            return;
        }
        if (e.ClickCount >= 2)
        {
            _sectionTileDragStart = null;
            Open(tile);
            ItemOpened?.Invoke();
            e.Handled = true;
            return;
        }
        _sectionTileDragStart = e.GetPosition(this);
        _sectionTileDragSource = tile;
    }

    private void SectionTile_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FileTile tile || SectionOf(tile) is not { } section)
        {
            return;
        }
        e.Handled = true;
        var mappingId = tile.Mapping.Id;
        ActivateSection(section.Tab);
        // After the list is rebuilt for the activated section, open the usual item menu on
        // the same item, so every menu action runs on the active-section code.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            var activeTile = _items.FirstOrDefault(item => item.Mapping.Id == mappingId);
            if (activeTile is null
                || FileList.ItemContainerGenerator.ContainerFromItem(activeTile) is not DependencyObject container
                || FindVisualChild<System.Windows.Controls.Button>(container) is not { } button)
            {
                return;
            }
            // The single-item menu, as a right click on that tile would open it; the menu
            // takes its item from PlacementTarget, so nothing is set on the shared menu.
            ClearSelection();
            var menu = (System.Windows.Controls.ContextMenu)FindResource("FileTileContextMenu");
            button.ContextMenu = menu;
            button.BringIntoView();
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        });
    }

    private void SectionTile_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        // The tile pressed, not the one under the pointer now: a quick move can already be
        // over a neighbour when the drag threshold is crossed.
        if (_sectionTileDragStart is not { } start
            || e.LeftButton != MouseButtonState.Pressed
            || _sectionTileDragSource is not { } tile)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _sectionTileDragStart = null;
                _sectionTileDragSource = null;
            }
            return;
        }
        var position = e.GetPosition(this);
        if (Math.Abs(position.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(position.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }
        _sectionTileDragStart = null;
        _sectionTileDragSource = null;
        if (SectionOf(tile) is not { } section)
        {
            return;
        }
        // Like a tile of the active list: dropped on another section or box it moves there,
        // dropped elsewhere it hands over the file.
        var data = new DataObject();
        data.SetData(InternalBoxDragFormat, new InternalBoxDragPayload(section.Tab.Id, [tile.Mapping.Id]));
        if (tile.IsShellEntry)
        {
            data.SetData(BingLan.App.Dock.DockShortcuts.SystemPlaceDragFormat, new[] { tile.Path });
        }
        else if (!tile.IsMissing)
        {
            data.SetData(DataFormats.FileDrop, new[] { tile.Path });
        }
        DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy | DragDropEffects.Link);
    }

    private void Section_DragOver(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SectionView section)
        {
            return;
        }
        var payload = GetBoxDragPayload(e);
        var accepts = payload is not null
            ? payload.SourceBoxId != section.Tab.Id
            : e.Data.GetDataPresent(DataFormats.FileDrop);
        section.SetDropTarget(accepts);
        // Only an effect the source allows; the drop itself records a path either way. Move
        // is never answered, so the source cannot take the original away after the drop.
        e.Effects = !accepts ? DragDropEffects.None
            : (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link
            : (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void Section_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SectionView section } element)
        {
            return;
        }
        // Moving between the section's own children raises DragLeave too; keep the highlight
        // while the pointer is still inside the section.
        var position = e.GetPosition(element);
        if (position.X >= 0 && position.Y >= 0 && position.X < element.ActualWidth && position.Y < element.ActualHeight)
        {
            return;
        }
        section.SetDropTarget(false);
    }

    // Mirrors TabButton_Drop: items from a box move into the section (Ctrl copies), files
    // dropped from outside are added to it. Handled is set before awaiting so the drop does
    // not bubble to Window_Drop.
    private async void Section_Drop(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SectionView section)
        {
            return;
        }
        section.SetDropTarget(false);
        var targetTab = section.Tab;
        if (GetBoxDragPayload(e) is { } payload)
        {
            e.Handled = true;
            if (payload.SourceBoxId == targetTab.Id)
            {
                return;
            }
            var restoreCollapse = BeginExternalDropCleanup();
            var copyOnly = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
            if (ResolveBoxAndTab(payload.SourceBoxId) is { } resolved)
            {
                TransferMappingIdsBetweenTabs(resolved.Window, resolved.Tab, this, targetTab, payload.MappingIds, copyOnly);
            }
            EndExternalDropCleanup(restoreCollapse);
            RefreshSectionLayout(force: true);
            return;
        }
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } dropped)
        {
            e.Handled = true;
            var restoreCollapse = BeginExternalDropCleanup();
            await AddMappingsWithStatusToBoxAsync(targetTab.Id, dropped);
            EndExternalDropCleanup(restoreCollapse);
            RefreshSectionLayout(force: true);
        }
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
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

    /// <summary>Switches the group between tabs and sections.</summary>
    internal void SetGroupLayout(FileBoxGroupLayout layout)
    {
        if (!IsGrouped || State.GroupLayout == layout)
        {
            return;
        }
        foreach (var tab in _tabs)
        {
            tab.GroupLayout = layout;
        }
        SetOperationStatus(string.Empty);
        RefreshTabStripLayout();
        RefreshSectionLayout();
        NotifyTitleChanged();
        NotifyStateChanged();
    }
}
