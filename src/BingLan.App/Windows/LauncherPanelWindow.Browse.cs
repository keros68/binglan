using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.App.Windows;

public partial class LauncherPanelWindow
{
    private LauncherCategoryLayout CategoryLayout => _preferences.Categories;
    private LauncherCategory? _purpose;
    private bool _showingHiddenApps;
    private double _browseOffset;
    private bool _restoreBrowseOffset;
    private bool _iconLoadQueued;
    private int _iconViewVersion;

    private ScrollViewer? ResultViewport => ResultsList.Template?.FindName("ResultViewport", ResultsList) as ScrollViewer;
    private bool IsOverview => _queryWasEmpty && _activeTab == LauncherMainTab.Apps && _purpose is null && !_showingHiddenApps;
    private bool IsHiddenAppsView => _queryWasEmpty && _activeTab == LauncherMainTab.Apps && _showingHiddenApps;
    private bool IsPinnedPage => _queryWasEmpty && _activeTab == LauncherMainTab.Pinned;

    private bool IsHiddenApp(PanelRow row) =>
        row.Entry.Candidate.Kind == TopBarSearchItemKind.App && _preferences.IsAppHidden(row.Keys);

    private bool IsExcludedFromOverview(PanelRow row)
    {
        var kind = row.EffectiveCategory?.BuiltIn;
        return kind == LauncherAppCategory.Auxiliary
            || (_preferences.HideSystemToolsInOverview && kind == LauncherAppCategory.SystemTools);
    }

    private void ComputeEffectiveAppCategories(List<PanelRow> rows)
    {
        var apps = rows.Where(row => row.Entry.Candidate.Kind == TopBarSearchItemKind.App).ToList();
        var hidden = _preferences.HiddenAppKeys.Count == 0 ? null
            : apps.Where(IsHiddenApp).Select(row => row.Entry.Key).ToHashSet(StringComparer.Ordinal);
        var families = LauncherIdentityRules.FindLaunchVariantFamilies(apps
            .Where(row => hidden?.Contains(row.Entry.Key) != true)
            .Select(row => (
                row.Entry.Key,
                LauncherIdentityRules.TargetKey(IdentityOf(row.Entry)),
                row.StartMenuFolder,
                LauncherIdentityRules.StripBenignArguments(row.Entry.Pinned?.Arguments).Length > 0)));
        var effective = CategoryLayout.Resolve(
            apps.Select(row => (row.Entry.Key, row.Keys, row.AutomaticCategory)),
            _readCategoryOverrides?.Invoke(), families, _preferences.HideSystemToolsInOverview, hidden);
        foreach (var row in apps)
        {
            row.EffectiveCategory = effective[row.Entry.Key];
        }
    }

    private void OnTabAllClick(object sender, RoutedEventArgs args)
    {
        if (!_queryWasEmpty) SelectSearchFilter(PanelFilter.All);
    }

    private void OnTabPinnedClick(object sender, RoutedEventArgs args) => SwitchMainTab(LauncherMainTab.Pinned);
    private void OnTabAppsClick(object sender, RoutedEventArgs args) => SwitchMainTab(LauncherMainTab.Apps);
    private void OnTabFilesClick(object sender, RoutedEventArgs args) => SwitchMainTab(LauncherMainTab.Files);
    private void OnTabGroupsClick(object sender, RoutedEventArgs args) => SwitchMainTab(LauncherMainTab.Groups);

    internal bool IsAtFilesCommonPlaces =>
        _queryWasEmpty
        && _activeTab == LauncherMainTab.Files
        && _fileMode == FileBrowseMode.Overview
        && _folderStack.Count == 0
        && _selectedPlaceId is null
        && _selectedFileType is null;

    /// <summary>
    /// Switches an already-open panel to the Files tab's common-places overview without
    /// altering <see cref="LauncherPreferencesState.LastTab"/>.
    /// </summary>
    internal void NavigateToFilesCommonPlaces()
    {
        if (_closed || _dismissing)
        {
            return;
        }
        if (!string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
        }
        _queryWasEmpty = true;
        CancelDirectoryLoad();
        _folderStack.Clear();
        _fileMode = FileBrowseMode.Overview;
        _selectedFileType = null;
        _selectedPlaceId = null;
        SwitchMainTab(LauncherMainTab.Files, persist: false);
        Activate();
        SearchBox.Focus();
    }

    internal bool IsAtGroups => _queryWasEmpty && _activeTab == LauncherMainTab.Groups;

    /// <summary>
    /// Switches an already-open panel to "我的分组" without altering
    /// <see cref="LauncherPreferencesState.LastTab"/>.
    /// </summary>
    internal void NavigateToGroups()
    {
        if (_closed || _dismissing)
        {
            return;
        }
        if (!string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
        }
        _queryWasEmpty = true;
        SwitchMainTab(LauncherMainTab.Groups, persist: false);
        Activate();
        SearchBox.Focus();
    }

    private void SwitchMainTab(LauncherMainTab tab, bool persist = true)
    {
        if (!_queryWasEmpty)
        {
            SelectSearchFilter(tab switch
            {
                LauncherMainTab.Apps => PanelFilter.Apps,
                LauncherMainTab.Files => PanelFilter.Files,
                _ => PanelFilter.Groups
            });
            return;
        }
        EndGroupEditing(focusSearch: false);
        CancelGroupDelete(focusSearch: false);
        if (_snapshot is null && IsAtGroups && tab != LauncherMainTab.Groups)
        {
            CancelSearch();
            _unfilteredRows = [];
            _renderedSearchVersion = -1;
        }
        _activeTab = tab;
        _filter = _browseFilter = FilterForTab(tab);
        _browseSource = null;
        if (tab == LauncherMainTab.Apps)
        {
            _category = null;
            CancelDirectoryLoad();
        }
        else if (tab == LauncherMainTab.Files)
        {
            _purpose = null;
            _showingHiddenApps = false;
            _category = null;
        }
        else
        {
            _purpose = null;
            _showingHiddenApps = false;
            CancelDirectoryLoad();
            if (tab == LauncherMainTab.Groups) EnsureGroupSelected();
            else _category = null;
        }
        if (persist && _preferences.LastTab != tab)
        {
            _preferences.LastTab = tab;
            _saveOrganizer?.Invoke();
        }
        UpdateMainTabButtons();
        _restoreBrowseOffset = false;
        Render(_unfilteredRows, preserveSelection: false);
    }

    private void UpdateMainTabButtons()
    {
        if (TabAppsButton is null) return;
        TabAllButton.Visibility = _queryWasEmpty ? Visibility.Collapsed : Visibility.Visible;
        TabPinnedButton.Visibility = _queryWasEmpty ? Visibility.Visible : Visibility.Collapsed;
        BrowseNavigation.Visibility = _queryWasEmpty && !IsPinnedPage ? Visibility.Visible : Visibility.Collapsed;
        ResultsList.AllowDrop = IsPinnedPage && _saveOrganizer is not null;
        var allSelected = !_queryWasEmpty && _filter == PanelFilter.All;
        var appsSelected = _queryWasEmpty ? _activeTab == LauncherMainTab.Apps : _filter == PanelFilter.Apps;
        var filesSelected = _queryWasEmpty ? _activeTab == LauncherMainTab.Files : _filter == PanelFilter.Files;
        var groupsSelected = _queryWasEmpty ? _activeTab == LauncherMainTab.Groups : _filter == PanelFilter.Groups;

        TabAllButton.Tag = allSelected ? "Selected" : null;
        TabPinnedButton.Tag = IsPinnedPage ? "Selected" : null;
        TabAppsButton.Tag = appsSelected ? "Selected" : null;
        TabFilesButton.Tag = filesSelected ? "Selected" : null;
        TabGroupsButton.Tag = groupsSelected ? "Selected" : null;

        System.Windows.Automation.AutomationProperties.SetItemStatus(TabAllButton, allSelected ? "已选择" : "");
        System.Windows.Automation.AutomationProperties.SetItemStatus(TabPinnedButton, IsPinnedPage ? "已选择" : "");
        System.Windows.Automation.AutomationProperties.SetItemStatus(TabAppsButton, appsSelected ? "已选择" : "");
        System.Windows.Automation.AutomationProperties.SetItemStatus(TabFilesButton, filesSelected ? "已选择" : "");
        System.Windows.Automation.AutomationProperties.SetItemStatus(TabGroupsButton, groupsSelected ? "已选择" : "");

        AppsNavPanel.Visibility = _activeTab == LauncherMainTab.Apps ? Visibility.Visible : Visibility.Collapsed;
        FilesNavPanel.Visibility = _activeTab == LauncherMainTab.Files ? Visibility.Visible : Visibility.Collapsed;
        GroupsNavPanel.Visibility = _activeTab == LauncherMainTab.Groups ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnOverviewClick(object sender, RoutedEventArgs args)
    {
        _activeTab = LauncherMainTab.Apps;
        SelectBrowse(PanelFilter.Apps);
    }

    private void OnHiddenAppsClick(object sender, RoutedEventArgs args)
    {
        _activeTab = LauncherMainTab.Apps;
        SelectBrowse(PanelFilter.Apps, showHiddenApps: true);
    }

    private void OnRestoreHiddenAppsClick(object sender, RoutedEventArgs args)
    {
        if (_closed || _dismissing || _saveOrganizer is null) return;
        var restored = _preferences.ClearHiddenApps();
        if (restored <= 0) return;
        _showingHiddenApps = false;
        _browseSource = null;
        _saveOrganizer();
        Render(_unfilteredRows, preserveSelection: false);
        SetStatusText($"已恢复全部 {restored} 个隐藏应用");
    }

    private void OnSortByCategoryClick(object sender, RoutedEventArgs args)
    {
        if (!_preferences.AppsSortByName) return;
        _preferences.AppsSortByName = false;
        _saveOrganizer?.Invoke();
        Render(_unfilteredRows, preserveSelection: false);
    }

    private void OnSortByNameClick(object sender, RoutedEventArgs args)
    {
        if (_preferences.AppsSortByName) return;
        _preferences.AppsSortByName = true;
        _saveOrganizer?.Invoke();
        Render(_unfilteredRows, preserveSelection: false);
    }

    private void OnFileSortByNameClick(object sender, RoutedEventArgs args)
    {
        if (!_preferences.FilesSortByModified) return;
        _preferences.FilesSortByModified = false;
        _saveOrganizer?.Invoke();
        Render(_unfilteredRows, preserveSelection: false);
    }

    private void OnFileSortByModifiedClick(object sender, RoutedEventArgs args)
    {
        if (_preferences.FilesSortByModified) return;
        _preferences.FilesSortByModified = true;
        _saveOrganizer?.Invoke();
        Render(_unfilteredRows, preserveSelection: false);
    }

    private void OnViewGridClick(object sender, RoutedEventArgs args) => SetListViewMode(false);
    private void OnViewListClick(object sender, RoutedEventArgs args) => SetListViewMode(true);

    private void SetListViewMode(bool listMode)
    {
        var changed = false;
        if (_activeTab == LauncherMainTab.Files && _preferences.FilesUseListView != listMode)
        {
            _preferences.FilesUseListView = listMode;
            changed = true;
        }
        else if (_activeTab == LauncherMainTab.Groups && _preferences.GroupsUseListView != listMode)
        {
            _preferences.GroupsUseListView = listMode;
            changed = true;
        }
        if (changed) _saveOrganizer?.Invoke();
        Render(_unfilteredRows, preserveSelection: true);
    }

    private bool IsListViewActive()
    {
        if (!_queryWasEmpty) return false;
        if (_activeTab == LauncherMainTab.Files)
        {
            return _fileMode == FileBrowseMode.Recent || _preferences.FilesUseListView;
        }
        return _activeTab == LauncherMainTab.Groups && _preferences.GroupsUseListView;
    }

    private void OnCategoryClick(object sender, RoutedEventArgs args)
    {
        if ((sender as FrameworkElement)?.DataContext is not CategoryChip category) return;
        if (category.Purpose is { } purpose)
        {
            _activeTab = LauncherMainTab.Apps;
            SelectBrowse(PanelFilter.Apps, purpose: purpose);
            return;
        }
        if (category.FileKind is { } fileKind)
        {
            SelectFileType(fileKind);
            return;
        }
        if (category.PlaceId is { } placeId)
        {
            SelectPlace(placeId);
            return;
        }
        _activeTab = LauncherMainTab.Groups;
        SelectBrowse(PanelFilter.All, group: category.Key);
    }

    private void SelectBrowse(PanelFilter filter, LauncherCategory? purpose = null, string? group = null,
        bool showHiddenApps = false)
    {
        var changingPurpose = purpose != _purpose || showHiddenApps != _showingHiddenApps;
        if (group != _category || (changingPurpose && (_editingCategory || _categoryToRemove is not null || _restoreCategories)))
        {
            EndGroupEditing(focusSearch: false);
            CancelGroupDelete(focusSearch: false);
        }
        _filter = _browseFilter = filter;
        _category = group;
        _purpose = showHiddenApps ? null : purpose;
        if (_showingHiddenApps != showHiddenApps)
        {
            _browseSource = null;
        }
        _showingHiddenApps = showHiddenApps;
        _restoreBrowseOffset = false;
        UpdateMainTabButtons();
        Render(_unfilteredRows, preserveSelection: false);
    }

    private void EnsureGroupSelected()
    {
        var groups = _readGroups();
        if (groups.Count == 0)
        {
            _category = null;
            return;
        }
        if (_category is null || !groups.Any(g => g.Id.ToString("N") == _category))
        {
            _category = groups[0].Id.ToString("N");
        }
    }

    private void UpdateBrowseNavigation(List<PanelRow> rows, IList<LauncherGroupState> groups)
    {
        var allAppRows = rows.Where(row => row.Entry.Candidate.Kind == TopBarSearchItemKind.App).ToList();
        var hiddenAppCount = allAppRows.Count(row => _preferences.IsAppHidden(row.Keys));
        var appRows = hiddenAppCount > 0
            ? allAppRows.Where(row => !_preferences.IsAppHidden(row.Keys)).ToList()
            : allAppRows;
        var normalAppCount = appRows.Count(row => !IsExcludedFromOverview(row));
        var byPurpose = appRows.ToLookup(row => row.EffectiveCategory);

        OverviewButton.DataContext = new CategoryChip(null, "全部应用", IsOverview, null, "\uE80A",
            normalAppCount > 0 ? normalAppCount.ToString() : "");
        var purposeItems = CategoryLayout.Active
            .Where(purpose =>
                !(_preferences.HideSystemToolsInOverview && purpose.BuiltIn == LauncherAppCategory.SystemTools && _purpose != purpose)
                && (purpose.BuiltIn is null || byPurpose[purpose].Any() || purpose == _purpose))
            .Select(purpose => new CategoryChip(
                null,
                purpose.Name,
                _activeTab == LauncherMainTab.Apps && !_showingHiddenApps && purpose == _purpose,
                purpose,
                purpose.BuiltIn is { } kind ? LauncherAppCategoryRules.Glyph(kind) : "\uE734",
                byPurpose[purpose].Count().ToString()));
        RefreshNavigation(PurposeList, purposeItems);

        var showHiddenNav = hiddenAppCount > 0 && _preferences.ShowHiddenAppsInSidebar;
        HiddenAppsDivider.Visibility = showHiddenNav ? Visibility.Visible : Visibility.Collapsed;
        HiddenAppsButton.Visibility = showHiddenNav ? Visibility.Visible : Visibility.Collapsed;
        HiddenAppsButton.DataContext = new CategoryChip(null, "已隐藏", IsHiddenAppsView, null, "\uED1A",
            hiddenAppCount > 0 ? hiddenAppCount.ToString() : "");

        UpdateFilesNavigation(rows);

        RefreshNavigation(CategoriesList, groups.Select(group =>
        {
            var key = group.Id.ToString("N");
            return new CategoryChip(key, group.Name, _activeTab == LauncherMainTab.Groups && key == _category,
                Glyph: "\uE734", CountText: group.Members.Count.ToString());
        }));
    }

    private static void RefreshNavigation(ItemsControl control, IEnumerable<CategoryChip> choices)
    {
        var items = choices.ToArray();
        if (control.ItemsSource is not IEnumerable<CategoryChip> previous || !previous.SequenceEqual(items))
        {
            control.ItemsSource = items;
        }
    }

    private IReadOnlyList<object> BuildDisplayItems()
    {
        if (!_queryWasEmpty) return _rows;

        if (_activeTab == LauncherMainTab.Files)
        {
            return BuildFilesDisplayItems();
        }

        if (_activeTab == LauncherMainTab.Groups)
        {
            return BuildGroupDisplayItems();
        }

        if (!IsOverview) return _rows;

        var items = new List<object>();
        var width = Width - PanelContentGrid.Margin.Left - PanelContentGrid.Margin.Right - BrowseNavigation.Width
            - NavigationSurface.Margin.Right - SystemParameters.VerticalScrollBarWidth;
        var pinnedLimit = Math.Clamp((int)(width / IconSizeRules.LauncherTileWidth(_preferences.IconSize)), 1, 8);
        var common = new List<PanelRow>();
        if (_preferences.FavoriteMode != LauncherFavoriteMode.Off)
        {
            var favorites = _preferences.FavoriteMode == LauncherFavoriteMode.Independent
                ? _preferences.OrderedFavorites(_rows, row => row.Keys)
                : _rows.Where(row => row.IsFavorite);
            common.AddRange(favorites.Take(pinnedLimit));
            if (_preferences.AutoFrequentApps)
            {
                // Free slots go to what the user opens most, so the row is useful before
                // anything has been starred.
                var taken = common.ToHashSet();
                common.AddRange(LauncherFrequentRules.PickAutomatic(
                    _rows.Where(row => !taken.Contains(row)),
                    row => _preferences.GetOpenCount(row.Entry.Candidate.Path),
                    pinnedLimit - common.Count));
            }
        }
        var pinned = common.ToHashSet();
        if (pinned.Count > 0)
        {
            AddSection(items, "常用", common);
        }

        if (_preferences.AppsSortByName)
        {
            AddSection(items, "全部应用（A–Z）", _rows.Where(row => !pinned.Contains(row))
                .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase));
            return items;
        }

        var categorized = _rows.Where(row => !pinned.Contains(row)).ToLookup(row => row.EffectiveCategory);
        foreach (var purpose in CategoryLayout.Active)
        {
            if (purpose.BuiltIn == LauncherAppCategory.Auxiliary) continue;
            if (_preferences.HideSystemToolsInOverview && purpose.BuiltIn == LauncherAppCategory.SystemTools) continue;
            AddSection(items, purpose.Name, categorized[purpose]);
        }
        return items;
    }

    private IReadOnlyList<object> BuildGroupDisplayItems()
    {
        if (_preferences.GroupsUseListView) return _rows;
        var apps = _rows.Where(row => row.Entry.Candidate.Kind == TopBarSearchItemKind.App).ToList();
        var files = _rows.Where(row => row.Entry.Candidate.Kind != TopBarSearchItemKind.App).ToList();
        if (apps.Count == 0 || files.Count == 0) return _rows;
        var items = new List<object>();
        AddSection(items, "相关应用", apps);
        AddSection(items, "相关文件与文件夹", files);
        return items;
    }

    private static void AddSection(List<object> items, string name, IEnumerable<PanelRow> rows)
    {
        using var iterator = rows.GetEnumerator();
        if (!iterator.MoveNext()) return;
        items.Add(new LauncherPanelSection(name));
        do { items.Add(iterator.Current); } while (iterator.MoveNext());
    }

    private void UpdateContextHeader(string? scope)
    {
        if (!_queryWasEmpty)
        {
            SectionTitle.Visibility = Visibility.Collapsed;
            BreadcrumbBar.Visibility = Visibility.Collapsed;
            FilePlacesBar.Visibility = Visibility.Collapsed;
            return;
        }

        BackFolderButton.Visibility = _activeTab == LauncherMainTab.Files && _folderStack.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        AppSortToggle.Visibility = IsOverview ? Visibility.Visible : Visibility.Collapsed;
        SortByCategoryButton.Tag = !_preferences.AppsSortByName ? "Selected" : null;
        SortByNameButton.Tag = _preferences.AppsSortByName ? "Selected" : null;

        RestoreHiddenAppsButton.Visibility = IsHiddenAppsView
            && _saveOrganizer is not null
            && _preferences.HiddenAppKeys.Count > 0
                ? Visibility.Visible : Visibility.Collapsed;

        var showFileSort = _activeTab == LauncherMainTab.Files
            && (_folderStack.Count > 0 || _fileMode is FileBrowseMode.FileType or FileBrowseMode.Place);
        FileSortToggle.Visibility = showFileSort ? Visibility.Visible : Visibility.Collapsed;
        FileSortByNameButton.Tag = !_preferences.FilesSortByModified ? "Selected" : null;
        FileSortByModifiedButton.Tag = _preferences.FilesSortByModified ? "Selected" : null;

        var showRecentPrivacy = _activeTab == LauncherMainTab.Files
            && _folderStack.Count == 0
            && _fileMode is FileBrowseMode.Overview or FileBrowseMode.Recent;
        RecentPrivacyButton.Visibility = showRecentPrivacy ? Visibility.Visible : Visibility.Collapsed;
        RecentPrivacyButton.Content = _preferences.ShowRecentFiles ? "隐藏最近" : "显示最近";

        var showAddPinnedFolder = _activeTab == LauncherMainTab.Files
            && _folderStack.Count == 0
            && _fileMode == FileBrowseMode.Overview
            && _saveOrganizer is not null;
        AddPinnedFolderButton.Visibility = showAddPinnedFolder ? Visibility.Visible : Visibility.Collapsed;

        var showLayout = _activeTab == LauncherMainTab.Groups
            || (_activeTab == LauncherMainTab.Files && _fileMode != FileBrowseMode.Recent);
        LayoutToggle.Visibility = showLayout ? Visibility.Visible : Visibility.Collapsed;
        var listActive = IsListViewActive();
        ViewGridButton.Tag = !listActive ? "Selected" : null;
        ViewListButton.Tag = listActive ? "Selected" : null;

        var showGroupActions = _activeTab == LauncherMainTab.Groups
            && _saveOrganizer is not null
            && _readGroups().Any(group => group.Id.ToString("N") == _category);
        RenameGroupButton.Visibility = showGroupActions ? Visibility.Visible : Visibility.Collapsed;
        DeleteGroupButton.Visibility = showGroupActions ? Visibility.Visible : Visibility.Collapsed;
        AddGroupApplicationButton.Visibility = showGroupActions ? Visibility.Visible : Visibility.Collapsed;

        OpenDirectoryButton.Visibility = CurrentOpenableDirectoryPath() is not null
            ? Visibility.Visible : Visibility.Collapsed;

        var places = _snapshot?.Places ?? [];
        var showPlacesBar = _activeTab == LauncherMainTab.Files
            && _fileMode == FileBrowseMode.Overview
            && _folderStack.Count == 0
            && places.Count > 0;
        FilePlacesBar.Visibility = showPlacesBar ? Visibility.Visible : Visibility.Collapsed;
        if (showPlacesBar && !ReferenceEquals(FilePlacesBar.ItemsSource, places))
        {
            FilePlacesBar.ItemsSource = places;
        }

        var (title, subtitle) = ResolveHeaderTitle(scope);
        SectionTitle.Text = title;
        var breadcrumbs = BuildFileBreadcrumbs();
        if (breadcrumbs.Count > 0)
        {
            BreadcrumbBar.ItemsSource = breadcrumbs;
            BreadcrumbBar.Visibility = Visibility.Visible;
            SectionTitle.Visibility = Visibility.Collapsed;
        }
        else
        {
            BreadcrumbBar.Visibility = Visibility.Collapsed;
            SectionTitle.Visibility = string.IsNullOrEmpty(title) ? Visibility.Collapsed : Visibility.Visible;
        }
        SectionSubtitle.Text = subtitle;
    }

    private (string Title, string Subtitle) ResolveHeaderTitle(string? scope)
    {
        if (IsPinnedPage) return ("已固定", _rows.Count > 1 ? "拖动图标排序" : "");
        if (_activeTab == LauncherMainTab.Apps)
        {
            if (_showingHiddenApps)
            {
                return ("已隐藏", "按住 Ctrl 或 Shift 多选，右键恢复显示");
            }
            if (_purpose is { } p)
            {
                var hint = p.BuiltIn == LauncherAppCategory.Unclassified
                    ? $"未识别及不足 {LauncherAppCategoryRules.MinimumCategoryItemCount} 项的小类自动归此"
                    : string.Empty;
                return (p.Name, hint);
            }
            return ("全部应用", "右键更改类别或隐藏，按住 Ctrl 或 Shift 多选");
        }
        if (_activeTab == LauncherMainTab.Groups)
        {
            if (scope is null) return ("我的分组", "点左侧新建分组，右键任意应用或文件加入");
            return (scope, "支持应用与文件混排");
        }
        return ResolveFilesHeader();
    }

    private string ResolveEmptyHint()
    {
        if (IsPinnedPage) return "在「应用」或搜索结果中右键应用，选择「固定到总览卡」";
        if (!_queryWasEmpty) return _filter == PanelFilter.Groups ? "我的分组中没有匹配项目" : "没有匹配项目";
        if (_activeTab == LauncherMainTab.Apps)
        {
            if (_showingHiddenApps)
            {
                return _browseSource is not null ? "当前来源下没有已隐藏应用" : "暂无已隐藏应用";
            }
            if (_purpose is { BuiltIn: null } && _browseSource is null)
                return "在「全部应用」中右键应用，选择「更改类别」即可加入";
            if (IsOverview && _browseSource is null
                && (_preferences.HiddenAppKeys.Count > 0 || _preferences.HideSystemToolsInOverview))
            {
                return "当前没有可显示应用，可在「设置 → 冰蓝总览卡」中恢复显示";
            }
        }
        if (_activeTab == LauncherMainTab.Groups)
        {
            if (_saveOrganizer is null) return "此处暂无分组项目";
            return _category is null ? "点击左侧「新建分组」创建你的第一个工作流分组" : "点击「添加应用」选择本地程序，也可右键应用或文件加入此分组";
        }
        if (_activeTab == LauncherMainTab.Files)
        {
            if (_fileMode == FileBrowseMode.Recent && !_preferences.ShowRecentFiles)
                return "已隐藏最近使用文件，点击右上角「显示最近」可重新开启";
            if (_directoryError is { Length: > 0 } error) return error;
            if (_loadingDirectory) return "正在读取文件夹…";
            return "此位置暂无可显示项目";
        }
        return "没有匹配项目";
    }

    private string ResolveStatusText()
    {
        if (!_queryWasEmpty) return _rows.Count == 0 ? "" : $"{_rows.Count} 个项目";
        if (_activeTab == LauncherMainTab.Files && _loadingDirectory) return "正在读取文件夹…";
        if (_activeTab == LauncherMainTab.Files && _directoryError is { Length: > 0 } err) return err;
        if (_activeTab == LauncherMainTab.Files && _directoryTruncated) return $"已显示前 {_rows.Count} 项，点击「打开目录」查看全部";
        if (_browseSource is not null) return _rows.Count == 0 ? "" : $"已筛选 · {_rows.Count} 项";
        return "";
    }

    private void AddPurposeMenu(ContextMenu menu, IReadOnlyList<PanelRow> apps)
    {
        if (_readCategoryOverrides is null || _saveOrganizer is null) return;
        var categoryMenu = new MenuItem { Header = "更改类别" };
        var overrides = _readCategoryOverrides();
        void Assign(LauncherCategory? category)
        {
            foreach (var app in apps)
            {
                if (!CategoryLayout.Assign(app.Entry.Key, app.Keys, category, overrides)) return;
            }
            SaveCategoryChanges();
            Render(_unfilteredRows, preserveSelection: apps.Count == 1);
            SetStatusText(category is null ? "已恢复自动分类" : $"已归入「{category.Name}」");
        }
        foreach (var purpose in CategoryLayout.Active)
        {
            var choice = CategoryMenuItem(purpose, apps.All(app => app.EffectiveCategory == purpose));
            choice.Click += (_, _) => Assign(purpose);
            categoryMenu.Items.Add(choice);
        }
        categoryMenu.Items.Add(new Separator());
        var reset = new MenuItem
        {
            Header = "恢复自动分类",
            IsEnabled = apps.SelectMany(app => app.Keys).Any(alias => overrides.ContainsKey(alias)
                || CategoryLayout.CustomAssignments.ContainsKey(alias) || CategoryLayout.OtherFallbackKeys.Contains(alias))
        };
        reset.Click += (_, _) => Assign(null);
        categoryMenu.Items.Add(reset);
        menu.Items.Add(categoryMenu);
    }

    private void AddHideAppMenu(ContextMenu menu, IReadOnlyList<PanelRow> apps)
    {
        if (_saveOrganizer is null) return;
        var subject = apps.Count == 1 ? $"「{apps[0].Name}」" : $"{apps.Count} 个应用";
        if (IsHiddenApp(apps[0]))
        {
            var restore = new MenuItem { Header = "在总览卡中恢复显示" };
            restore.Click += (_, _) =>
            {
                if (!_preferences.UnhideApp(apps.SelectMany(app => app.Keys))) return;
                _saveOrganizer();
                Render(_unfilteredRows, preserveSelection: false);
                SetStatusText($"已恢复显示{subject}");
            };
            menu.Items.Add(restore);
        }
        else
        {
            var hide = new MenuItem { Header = "从总览卡隐藏" };
            hide.Click += (_, _) =>
            {
                if (!_preferences.HideApps(apps.Select(app => app.Entry.Key)))
                {
                    SetStatusText($"最多可隐藏 {LauncherPreferencesState.MaxHiddenAppKeys} 个应用，本次未隐藏");
                    return;
                }
                _saveOrganizer();
                Render(_unfilteredRows, preserveSelection: false);
                var location = _preferences.ShowHiddenAppsInSidebar ? "「应用 → 已隐藏」" : "「设置 → 冰蓝总览卡」";
                SetStatusText($"已隐藏{subject}，可在{location}恢复");
            };
            menu.Items.Add(hide);
        }
    }

    private void OnResultScrollChanged(object sender, ScrollChangedEventArgs args)
    {
        if (ReferenceEquals(args.OriginalSource, ResultViewport)) QueueVisibleIcons();
    }

    private IEnumerable<(PanelRow Row, Rect Bounds)> TilePositions()
    {
        if (FindGrid(ResultsList) is not { } grid) yield break;
        foreach (var (item, bounds) in grid.ItemPositions())
        {
            if (item is PanelRow row) yield return (row, bounds);
        }
    }

    private static LauncherGridPanel? FindGrid(DependencyObject element)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            var child = VisualTreeHelper.GetChild(element, index);
            if (child is LauncherGridPanel grid) return grid;
            if (FindGrid(child) is { } descendant) return descendant;
        }
        return null;
    }

    private void QueueVisibleIcons()
    {
        if (_closed || _dismissing || _iconLoadQueued) return;
        _iconLoadQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _iconLoadQueued = false;
            if (_closed || _dismissing || ResultViewport is not { } viewport) return;
            var buffer = IsListViewActive() ? LauncherGridPanel.ListRowHeight * 2 : IconSizeRules.LauncherTileHeight(_preferences.IconSize);
            var top = viewport.VerticalOffset;
            var bottom = top + viewport.ViewportHeight + buffer;
            var rows = TilePositions().Where(tile => tile.Bounds.Bottom > top && tile.Bounds.Top < bottom)
                .Select(tile => tile.Row).ToList();
            _ = LoadIconsAsync(rows, ++_iconViewVersion);
        }, DispatcherPriority.Background);
    }

    private List<PanelRow> NavigableRows() =>
        ResultsList.Items.OfType<PanelRow>().ToList();

    private void SelectNeighbor(Key direction)
    {
        var visible = NavigableRows();
        if (visible.Count == 0) return;
        ResultsList.Tag = true;
        var current = ResultsList.SelectedItem as PanelRow;
        if (current is null)
        {
            SelectAndReveal(visible[0]);
            return;
        }
        if (direction is Key.Left or Key.Right)
        {
            var index = visible.IndexOf(current) + (direction == Key.Right ? 1 : -1);
            SelectAndReveal(visible[Math.Clamp(index, 0, visible.Count - 1)]);
            return;
        }
        var positions = TilePositions().ToArray();
        var origin = positions.FirstOrDefault(tile => tile.Row == current).Bounds;
        var step = direction == Key.Down ? 1 : -1;
        var next = positions.Where(tile => (tile.Bounds.Y - origin.Y) * step > 1)
            .OrderBy(tile => Math.Abs(tile.Bounds.Y - origin.Y))
            .ThenBy(tile => Math.Abs(tile.Bounds.X - origin.X))
            .FirstOrDefault().Row;
        if (next is not null) SelectAndReveal(next);
    }

    private void SelectAndReveal(PanelRow row)
    {
        _suggestedSearchResult = null;
        ResultsList.Tag = true;
        ResultsList.SelectedItem = row;
        ResultsList.ScrollIntoView(row);
    }

    private void ScrollResultPage(bool down)
    {
        if (ResultViewport is not { } viewport) return;
        ResultsList.Tag = true;
        var offset = Math.Clamp(viewport.VerticalOffset + (down ? 1 : -1) * viewport.ViewportHeight, 0, viewport.ScrollableHeight);
        viewport.ScrollToVerticalOffset(offset);
        var target = TilePositions().FirstOrDefault(tile => tile.Bounds.Top >= offset).Row
            ?? TilePositions().FirstOrDefault(tile => tile.Bounds.Bottom > offset).Row;
        if (target is not null) SelectAndReveal(target);
    }
}
