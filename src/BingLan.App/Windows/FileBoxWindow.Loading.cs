using System.IO;
using System.Windows;
using System.Windows.Media;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class FileBoxWindow
{
    private async void ReloadItems()
    {
        if (IsFolderView)
        {
            await RefreshFolderViewAsync();
            return;
        }
        if (_missingReprobeTabId is { } reprobeTabId && reprobeTabId != State.Id)
        {
            CancelMissingTileReprobe();
        }
        var previous = _items.ToDictionary(
            tile => tile.Mapping.Id,
            tile => (tile.Icon, tile.IsMissing, tile.IsNewUnclaimedItem));
        _items.Clear();
        var pendingProbe = new List<FileTile>();
        foreach (var item in State.Items.OrderBy(x => x.Order))
        {
            var known = previous.TryGetValue(item.Id, out var prev);
            var tile = CreateTile(item, known ? prev.Icon : null);
            if (known)
            {
                tile.IsMissing = prev.IsMissing;
                tile.IsNewUnclaimedItem = prev.IsNewUnclaimedItem;
            }
            if (!known || tile.Icon is null)
            {
                pendingProbe.Add(tile);
            }
            _items.Add(tile);
        }
        RefreshCount();
        if (pendingProbe.Count == 0)
        {
            return;
        }

        // Existence and missing icons are probed off the UI thread so sorting, moving or
        // relinking never blocks the window on offline network paths or shell icon extraction.
        await ProbeTilesAsync(pendingProbe, loadMissingIcons: true);
    }

    // Drop sources can hand over malformed paths; those are skipped instead of failing the drop.
    private static string? TryGetFullPath(string path)
    {
        try
        {
            return FileMappingService.NormalizePath(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    internal async Task<int> AddMappingsAsync(
        IEnumerable<string> paths, Func<string, ImageSource?>? iconLoader = null) =>
        (await PrepareAndAddMappingsForTabAsync(State, paths, countInvalid: false, moveExisting: true, iconLoader)).Added;

    private static string FormatMovedFrom(IReadOnlyList<string> titles) =>
        titles.Count > 0 ? $"；已从{string.Join("、", titles.Select(title => $"「{title}」"))}移到这里" : string.Empty;

    private async Task<(int Added, int Invalid, int Total, IReadOnlyList<string> MovedFrom)> PrepareAndAddMappingsForTabAsync(
        FileBoxState targetTab,
        IEnumerable<string> paths,
        bool countInvalid,
        bool moveExisting,
        Func<string, ImageSource?>? iconLoader = null)
    {
        if (targetTab.IsUnclaimedDesktop || targetTab.SourceFolder is not null)
        {
            return (0, 0, 0, []);
        }

        var knownPaths = (targetTab.Id == State.Id
                ? _items.Select(tile => FileMappingService.NormalizePath(tile.Path))
                : targetTab.Items.Select(item => FileMappingService.NormalizePath(item.Path)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var normalized = paths.Select(TryGetFullPath).ToArray();
        var candidates = normalized
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => countInvalid || !knownPaths.Contains(path))
            .ToArray();
        if (candidates.Length == 0)
        {
            return (0, countInvalid ? normalized.Length : 0, normalized.Length, []);
        }

        var loadIcons = targetTab.Id == State.Id;
        var (existingCandidates, preparedIcons, invalid) = await Task.Run(() =>
        {
            var existing = candidates.Where(path => File.Exists(path) || Directory.Exists(path))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var invalidCount = countInvalid ? normalized.Count(path => path is null || !existing.Contains(path)) : 0;
            var newPaths = candidates.Where(path => existing.Contains(path) && !knownPaths.Contains(path)).ToArray();
            var icons = loadIcons ? LoadIcons(newPaths, iconLoader ?? LoadSharedIcon) : new Dictionary<string, ImageSource?>(StringComparer.OrdinalIgnoreCase);
            return (newPaths, icons, invalidCount);
        });
        if (existingCandidates.Length == 0 || _closeCts.IsCancellationRequested || !ContainsBox(targetTab.Id))
        {
            return (0, invalid, normalized.Length, []);
        }

        var (added, movedFrom) = CommitPreparedMappingsForTab(targetTab, existingCandidates, preparedIcons,
            explicitImport: true, moveExisting);
        return (added, invalid, normalized.Length, movedFrom);
    }

    private (int Added, IReadOnlyList<string> MovedFrom) CommitPreparedMappingsForTab(
        FileBoxState targetTab, IReadOnlyList<string> paths, IReadOnlyDictionary<string, ImageSource?>? preparedIcons,
        bool explicitImport, bool moveExisting)
    {
        CaptureState();
        if (!moveExisting)
        {
            paths = ExcludeClaimedByOtherBoxes(targetTab, paths);
        }
        var existingIds = targetTab.Items.Select(item => item.Id).ToHashSet();
        var added = FileMappingService.AddPrepared(targetTab, paths, explicitImport);
        if (added == 0)
        {
            return (0, []);
        }

        var newMappings = targetTab.Items
            .Where(item => !existingIds.Contains(item.Id))
            .OrderBy(item => item.Order)
            .ToList();
        // Inherit the source name before building the tiles.
        var movedFrom = moveExisting ? ReleaseFromOtherBoxes(targetTab, newMappings) : [];
        if (targetTab.Id == State.Id)
        {
            var addedTiles = new List<FileTile>(newMappings.Count);
            foreach (var mapping in newMappings)
            {
                var icon = preparedIcons?.GetValueOrDefault(mapping.Path);
                var tile = new FileTile(mapping, icon);
                _items.Add(tile);
                addedTiles.Add(tile);
            }
            RefreshCount();
            NotifyStateChanged();
            if (IsLoaded)
            {
                AnimateTileEnter(addedTiles);
            }
            if (preparedIcons is null)
            {
                _ = ProbeTilesAsync(addedTiles, loadMissingIcons: true);
            }
        }
        else
        {
            foreach (var mapping in newMappings)
            {
                if (preparedIcons?.GetValueOrDefault(mapping.Path) is { } icon)
                {
                    _tabIconCache.Store(mapping, icon, false);
                }
            }
            RefreshTabStripItems();
            NotifyStateChanged();
        }
        return (added, movedFrom);
    }

    internal int RemoveGoneMappings(IReadOnlyDictionary<Guid, string> gonePaths, Guid? targetBoxId = null)
    {
        CaptureState();
        var totalRemoved = 0;
        var activeRemoved = 0;
        foreach (var tab in _tabs)
        {
            if (targetBoxId is { } onlyTabId && tab.Id != onlyTabId)
            {
                continue;
            }
            var removed = FileMappingService.RemoveGone(tab, gonePaths);
            totalRemoved += removed;
            if (tab.Id == State.Id)
            {
                activeRemoved = removed;
            }
        }
        if (activeRemoved > 0)
        {
            ReloadItems();
            PruneSelection();
        }
        if (totalRemoved > 0)
        {
            RefreshTabStripItems();
            NotifyStateChanged();
        }
        return totalRemoved;
    }

    internal void SetOperationStatus(string message)
    {
        _lastSelectionStatusText = null;
        StatusText.ToolTip = string.IsNullOrEmpty(message) ? null : message;
        StatusText.Text = message;
    }

    internal async Task<string> AddMappingsWithStatusAsync(
        IEnumerable<string> paths, Func<string, ImageSource?>? iconLoader = null) =>
        await AddMappingsWithStatusToBoxAsync(State.Id, paths, iconLoader);

    private void RefreshTile(FileTile tile)
    {
        _ = ProbeTilesAsync([tile], loadMissingIcons: tile.Icon is null);
    }

    private void CancelMissingTileReprobe()
    {
        var cts = _missingReprobeCts;
        _missingReprobeCts = null;
        _missingReprobeTabId = null;
        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private void ScheduleMissingTileReprobes()
    {
        CancelMissingTileReprobe();
        if (IsClosingOrClosed || _closeCts.IsCancellationRequested || !ReprobeCandidates().Any(NeedsStartupReprobe))
        {
            return;
        }

        var tabId = State.Id;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_closeCts.Token);
        _missingReprobeCts = cts;
        _missingReprobeTabId = tabId;
        _ = RunMissingTileReprobesAsync(tabId, cts);
    }

    // 开机早期系统可能还给不出某些文件类型的图标（如关联程序装在尚未就绪的盘上），
    // 这类磁贴和暂时缺失的文件一起在启动后的几次有限重试里补取，不必重启冰蓝。
    private static bool NeedsStartupReprobe(FileTile tile) => tile.IsMissing || tile.Icon is null;

    private async Task RunMissingTileReprobesAsync(Guid tabId, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            await FileMappingService.RunBoundedMissingReprobesAsync(
                FileMappingService.StartupMissingReprobeIntervals,
                hasMissingItems: () => !token.IsCancellationRequested
                    && !IsClosingOrClosed
                    && State.Id == tabId
                    && ReprobeCandidates().Any(NeedsStartupReprobe),
                reprobeMissingAsync: async ct =>
                {
                    var missing = ReprobeCandidates().Where(NeedsStartupReprobe).ToArray();
                    if (missing.Length > 0)
                    {
                        await ProbeTilesAsync(missing, loadMissingIcons: true, cancellationToken: ct);
                    }
                },
                cancellationToken: token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (ReferenceEquals(_missingReprobeCts, cts))
            {
                _missingReprobeCts = null;
                _missingReprobeTabId = null;
                cts.Dispose();
            }
        }
    }

    private async Task ProbeTilesAsync(
        IReadOnlyList<FileTile> tiles,
        bool loadMissingIcons,
        bool forceReloadIcon = false,
        CancellationToken cancellationToken = default)
    {
        if (tiles.Count == 0 || IsClosingOrClosed)
        {
            return;
        }

        var token = cancellationToken.CanBeCanceled ? cancellationToken : _closeCts.Token;
        if (token.IsCancellationRequested)
        {
            return;
        }

        var snapshots = tiles
            .Select(tile =>
            {
                var needIcon = forceReloadIcon || (loadMissingIcons && tile.Icon is null);
                var iconRequest = needIcon ? tile.BeginIconProbe() : 0;
                var statusRequest = tile.BeginStatusProbe();
                return (Tile: tile, tile.Mapping, NeedIcon: needIcon, IconRequest: iconRequest, StatusRequest: statusRequest);
            })
            .ToArray();

        try
        {
            await ProbeLimiter.WaitAsync(token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        (FileTile Tile, bool IsMissing, ImageSource? Icon, bool HasIconUpdate, long IconRequest, long StatusRequest)[] results;
        try
        {
            results = await Task.Run(() =>
            {
                var computed = new List<(FileTile, bool, ImageSource?, bool, long, long)>(snapshots.Length);
                foreach (var (tile, mapping, needIcon, iconRequest, statusRequest) in snapshots)
                {
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }

                    var isMissing = FileMappingService.IsMissing(mapping);
                    ImageSource? icon = null;
                    var shouldLoadIcon = needIcon && (!isMissing || forceReloadIcon);
                    if (shouldLoadIcon)
                    {
                        try
                        {
                            icon = forceReloadIcon
                                ? ReloadSharedIcon(mapping.Path)
                                : LoadSharedIcon(mapping.Path);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            icon = null;
                        }
                    }
                    computed.Add((tile, isMissing, icon, shouldLoadIcon, iconRequest, statusRequest));
                }
                return computed.ToArray();
            }, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            ProbeLimiter.Release();
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        foreach (var (tile, isMissing, icon, hasIconUpdate, iconRequest, statusRequest) in results)
        {
            tile.ApplyProbeResult(isMissing, icon, hasIconUpdate, iconRequest, statusRequest);
        }
    }

    private static ImageSource? LoadSharedIcon(string path) =>
        LauncherIconCache.GetOrLoadSync(LauncherIconCache.KeyForFileBoxPath(path), () => LoadTileIcon(path));

    // 收纳盒磁贴太小，光靠图标分不出是哪张图，所以图片文件直接画缩略图；
    // 其他文件、云端占位文件、过大的图片和解不出来的图片仍旧走系统图标。
    private static ImageSource? LoadTileIcon(string path) =>
        (CanDrawThumbnail(path)
            ? ShellIconProvider.LoadRasterImageFile(path, TileThumbnailPixels, cropToSquare: true)
            : null)
        ?? ShellIconProvider.GetIcon(path);

    private static bool CanDrawThumbnail(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists
                && FileBoxThumbnailRules.ShouldDecode(info.Extension, info.Attributes, info.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static ImageSource? ReloadSharedIcon(string path)
    {
        var key = LauncherIconCache.KeyForFileBoxPath(path);
        LauncherIconCache.Remove(key);
        ShellIconProvider.InvalidateIconForPath(path);
        return LoadSharedIcon(path);
    }

    private static IReadOnlyDictionary<string, ImageSource?> LoadIcons(
        IEnumerable<string> paths, Func<string, ImageSource?> iconLoader)
    {
        var icons = new Dictionary<string, ImageSource?>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            try
            {
                icons[path] = iconLoader(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                icons[path] = null;
            }
        }
        return icons;
    }

    private async Task ApplySort(FileMappingSortMode mode)
    {
        CaptureState();
        var box = State;
        if (mode is not (FileMappingSortMode.Type or FileMappingSortMode.Modified))
        {
            _pendingSorts.Remove(box.Id);
            FileMappingService.Sort(box, mode);
            ReloadItems();
            NotifyStateChanged();
            return;
        }

        var revision = ++_sortRevision;
        _pendingSorts[box.Id] = revision;
        var snapshot = box.Items.Select(SortValues).ToArray();
        var token = _closeCts.Token;
        try
        {
            await ProbeLimiter.WaitAsync(token);
            Dictionary<Guid, int> order;
            try
            {
                if (_pendingSorts.GetValueOrDefault(box.Id) != revision)
                {
                    return;
                }

                order = await Task.Run(() =>
                {
                    var detached = new FileBoxState
                    {
                        Items = snapshot.Select(item => new FileMappingState
                        {
                            Id = item.Id,
                            Path = item.Path,
                            Title = item.Title,
                            Order = item.Order
                        }).ToList()
                    };
                    FileMappingService.Sort(detached, mode);
                    return detached.Items.ToDictionary(item => item.Id, item => item.Order);
                }, token);
            }
            finally
            {
                ProbeLimiter.Release();
            }

            if (token.IsCancellationRequested || _pendingSorts.GetValueOrDefault(box.Id) != revision || !_tabs.Contains(box))
            {
                return;
            }
            var isActiveTab = ReferenceEquals(State, box);
            if (isActiveTab)
            {
                CaptureState();
            }
            if (!box.Items.Select(SortValues).SequenceEqual(snapshot))
            {
                return;
            }
            foreach (var item in box.Items)
            {
                item.Order = order[item.Id];
            }
            if (isActiveTab)
            {
                ReloadItems();
            }
            NotifyStateChanged();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (_pendingSorts.GetValueOrDefault(box.Id) == revision)
            {
                _pendingSorts.Remove(box.Id);
            }
        }
    }

    private static (Guid Id, string Path, string? Title, int Order) SortValues(FileMappingState item) =>
        (item.Id, item.Path, item.Title, item.Order);

    private void AnimateTileEnter(IReadOnlyList<FileTile> tiles)
    {
        if (tiles.Count == 0)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (!FileList.IsVisible)
            {
                return;
            }
            foreach (var tile in tiles.Take(8))
            {
                if (FileList.ItemContainerGenerator.ContainerFromItem(tile) is FrameworkElement visual)
                {
                    CardMotionAnimator.AnimateItemEnter(visual);
                }
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void AnimateTileExit(FileTile tile)
    {
        if (FileList.ItemContainerGenerator.ContainerFromItem(tile) is FrameworkElement visual)
        {
            CardMotionAnimator.AnimateItemExit(visual, FileBoxMotionOverlay);
        }
    }

    internal void RefreshCollapsedSummary()
    {
        CollapsedSummaryText.Text = FileBoxGroupRules.FormatCollapsedSummary(_items.Count, _tabs?.Count ?? 1);
    }

    private void RefreshCount()
    {
        var summary = CardFoldSummaryRules.FormatFileBoxSummary(_items.Count);
        CountText.Text = _browsedFolder is { } folder ? $"{FolderViewRules.TitleFor(folder)} · {summary}" : summary;
        CountText.ToolTip = _browsedFolder;
        RefreshActiveSectionHeader();
        RefreshCollapsedSummary();
        RefreshTabStripItems();
        // 分区显示时空分区只显示标题，不在整盒中间浮出“拖到这里”的提示。
        var isEmpty = _items.Count == 0 && !IsSectionLayout;
        var becameEmpty = isEmpty && FileBoxEmptyState.Visibility != Visibility.Visible;
        FileBoxEmptyState.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        CountText.Visibility = isEmpty && _browsedFolder is null ? Visibility.Collapsed : Visibility.Visible;
        if (becameEmpty && IsLoaded)
        {
            CardMotionAnimator.AnimateEmptyStateReveal(FileBoxEmptyState);
        }
        else if (isEmpty)
        {
            FileBoxEmptyState.BeginAnimation(UIElement.OpacityProperty, null);
            FileBoxEmptyState.Opacity = 1d;
        }
    }
}
