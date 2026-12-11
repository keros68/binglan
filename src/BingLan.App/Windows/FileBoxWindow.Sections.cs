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

    /// <summary>Rebuilds the sections around the active one; does nothing visible in tab layout.</summary>
    internal void RefreshSectionLayout()
    {
        if (SectionStack is null)
        {
            return;
        }
        SectionsBefore.ItemsSource ??= _sectionsBefore;
        SectionsAfter.ItemsSource ??= _sectionsAfter;
        _sectionsBefore.Clear();
        _sectionsAfter.Clear();
        if (!IsSectionLayout)
        {
            ActiveSectionHeader.Content = null;
            ActiveSectionHeader.Visibility = Visibility.Collapsed;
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
        FileList.Visibility = State.IsSectionCollapsed ? Visibility.Collapsed : Visibility.Visible;
        // Keep the reader's place when the active section moves within the stack.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
            () => FileListScrollViewer.ScrollToVerticalOffset(offset));
    }

    /// <summary>Keeps the active section's header count in step with its tiles.</summary>
    private void RefreshActiveSectionHeader()
    {
        if (IsSectionLayout && ActiveSectionHeader is not null)
        {
            ActiveSectionHeader.Content = new SectionView(State, isActive: true, _items.Count);
        }
    }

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
        if (pending.Count > 0)
        {
            _ = LoadSectionIconsAsync(pending);
        }
    }

    private async Task LoadSectionIconsAsync(IReadOnlyList<FileTile> tiles)
    {
        var token = _closeCts.Token;
        foreach (var tile in tiles)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }
            var mapping = tile.Mapping;
            var (icon, missing) = await Task.Run(() =>
            {
                var gone = FileMappingService.IsMissing(mapping);
                return (gone ? null : LoadSharedIcon(mapping.Path), gone);
            }, token).ConfigureAwait(true);
            tile.Icon = icon;
            tile.IsMissing = missing;
            // Activating the section later reuses these, so its tiles do not flicker.
            _tabIconCache.Store(mapping, icon, missing);
        }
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
        RefreshSectionLayout();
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
                || FindVisualChild<System.Windows.Controls.Button>(container) is not { ContextMenu: { } menu } button)
            {
                return;
            }
            menu.PlacementTarget = button;
            menu.DataContext = activeTile;
            menu.IsOpen = true;
        });
    }

    private void SectionTile_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_sectionTileDragStart is not { } start
            || e.LeftButton != MouseButtonState.Pressed
            || (sender as FrameworkElement)?.DataContext is not FileTile tile)
        {
            return;
        }
        var position = e.GetPosition(this);
        if (Math.Abs(position.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(position.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }
        _sectionTileDragStart = null;
        if (tile.IsShellEntry || tile.IsMissing)
        {
            return;
        }
        // An inactive section hands over the file only; moving it between sections goes
        // through activating that section or its item menu.
        var data = new DataObject(DataFormats.FileDrop, new[] { tile.Path });
        DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy | DragDropEffects.Link);
    }

    private void Section_DragOver(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SectionView section)
        {
            return;
        }
        var accepts = e.Data.GetDataPresent(DataFormats.FileDrop) || GetBoxDragPayload(e) is not null;
        section.SetDropTarget(accepts);
        e.Effects = accepts ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void Section_DragLeave(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SectionView section)
        {
            section.SetDropTarget(false);
        }
    }

    private async void Section_Drop(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SectionView section)
        {
            return;
        }
        section.SetDropTarget(false);
        e.Handled = true;
        var target = section.Tab;
        if (GetBoxDragPayload(e) is { } payload)
        {
            // Items dragged from a box: move them into this section, like the item menu does.
            var sourceWindow = payload.SourceBoxId == State.Id
                ? this
                : OtherBoxes().FirstOrDefault(other => other.State.Id == payload.SourceBoxId);
            if (sourceWindow is not null && !sourceWindow.IsFolderView)
            {
                var ids = payload.MappingIds.ToHashSet();
                var tiles = sourceWindow._items.Where(item => ids.Contains(item.Mapping.Id)).ToList();
                if (tiles.Count > 0)
                {
                    sourceWindow.TransferTilesToTab(this, target, tiles);
                }
            }
            RefreshSectionLayout();
            return;
        }
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
        {
            var added = await AddMappingsToBoxAsync(target.Id, paths);
            StatusText.Text = added > 0 ? $"已放进“{target.Title}”{added} 项" : StatusText.Text;
            RefreshSectionLayout();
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
        RefreshTabStripLayout();
        RefreshSectionLayout();
        NotifyStateChanged();
    }
}
