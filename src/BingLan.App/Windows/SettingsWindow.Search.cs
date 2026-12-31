using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BingLan.Core.Models;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    internal void OpenLauncherSearch(string query)
    {
        SettingsSearchBox.Text = query;
        SettingsSearchBox.Focus();
        SettingsSearchBox.SelectAll();
    }

    private (FrameworkElement Page, string Tag, string Title)[] SearchPages =>
    [
        (SchemePage, SettingsNavigationRules.SchemePageKey, "桌面方案"),
        (ComponentsPage, SettingsNavigationRules.ComponentsPageKey, "桌面模块 › 桌面卡片"),
        (DockPage, SettingsNavigationRules.DockPageKey, "桌面模块 › 冰蓝 Dock"),
        (TopBarPage, SettingsNavigationRules.TopBarPageKey, "桌面模块 › 顶部信息条"),
        (TaskbarPage, SettingsNavigationRules.TaskbarPageKey, "桌面模块 › Windows 任务栏"),
        (LauncherPage, SettingsNavigationRules.LauncherPageKey, "桌面模块 › 冰蓝总览"),
        (AppearancePage, SettingsNavigationRules.AppearancePageKey, "外观主题"),
        (DisplaysPage, SettingsNavigationRules.DisplaysPageKey, "桌面模块 › 多屏设置"),
        (GeneralPage, SettingsNavigationRules.GeneralPageKey, "通用设置")
    ];

    /// <summary>Built once from the pages; see <see cref="SettingsSearch"/>.</summary>
    internal IReadOnlyList<SettingsSearchEntry> SearchIndex => _searchIndex ??= SettingsSearch.Build(
        SearchPages.Select(page => (page.Page, page.Title)),
        (Style)FindResource("SectionHeaderStyle"),
        (Style)FindResource("ChoiceCardStyle"));

    /// <summary>The results the search box shows for a query, best match first.</summary>
    internal IReadOnlyList<SettingsSearchEntry> SearchSettings(string query) =>
        SettingsSearch.Find(SearchIndex, query.Trim(), IsSearchEntryAvailable);

    // A row that is hidden right now (a feature this computer lacks, an option of
    // another mode) is left out; component rows need a matching card to select.
    private bool IsSearchEntryAvailable(SettingsSearchEntry entry)
    {
        if (_topBarState is null
            && (ReferenceEquals(entry.Page, TopBarPage)
                || string.Equals(entry.AccordionPart, AppearancePartLookRules.TopBarPartKey, StringComparison.Ordinal)
                || ReferenceEquals(entry.Target, AppearanceTopBarPartRow)))
        {
            return false;
        }
        if (entry.Scope is { } scope)
        {
            return DesktopComponentList.Items.OfType<DesktopComponentSettingsEntry>().Any(item => MatchesSearchScope(item, scope));
        }
        return SettingsSearch.IsShown(entry.Target, entry.Page);
    }

    private static bool MatchesSearchScope(DesktopComponentSettingsEntry item, string scope) => scope switch
    {
        "Builtin" => item.Kind is not null,
        "Widget" => item.Kind is null,
        "FileBox" => item.Window is FileBoxWindow,
        "Todo" => item.Window is TodoWidgetWindow,
        _ => scope.StartsWith("Kind:", StringComparison.Ordinal) && item.Kind?.ToString() == scope["Kind:".Length..]
    };

    /// <summary>
    /// Goes to a setting: switches page, selects a card the setting belongs to,
    /// opens the folds around it, then scrolls it into the middle, tints it and focuses it.
    /// </summary>
    internal void OpenSearchResult(SettingsSearchEntry entry, bool focus = true)
    {
        SettingsSearchPopup.IsOpen = false;
        var tag = SearchPages.First(page => ReferenceEquals(page.Page, entry.Page)).Tag;
        SelectNavigationPage(tag);
        if (entry.Scope is { } scope)
        {
            SelectSearchScope(scope, entry.Target);
        }
        if (entry.TabKey is { Length: > 0 } tabKey)
        {
            ActivateTab(tabKey);
        }
        if (entry.AccordionPart is { Length: > 0 } partKey
            && partKey.StartsWith("TopBarModule:", StringComparison.Ordinal)
            && Enum.TryParse<TopBarModuleKind>(partKey["TopBarModule:".Length..], out var topBarModule))
        {
            ActivateTab(SettingsTabRules.TopBarModulesTab);
            SelectTopBarModule(topBarModule);
        }
        foreach (var fold in entry.Folds)
        {
            fold.IsExpanded = true;
        }
        ExpandFoldsForElement(entry.Target);
        RevealElement(entry.Target, focus);
    }

    // The current card is kept when it shows the setting; otherwise the first matching
    // card that shows it is selected.
    private void SelectSearchScope(string scope, FrameworkElement target)
    {
        var candidates = DesktopComponentList.Items.OfType<DesktopComponentSettingsEntry>()
            .Where(item => MatchesSearchScope(item, scope))
            .ToList();
        if (DesktopComponentList.SelectedItem is DesktopComponentSettingsEntry current && candidates.Remove(current))
        {
            candidates.Insert(0, current);
        }
        foreach (var candidate in candidates)
        {
            if (!ReferenceEquals(DesktopComponentList.SelectedItem, candidate))
            {
                DesktopComponentList.SelectedItem = candidate;
            }
            if (SettingsSearch.IsShown(target, ComponentsPage))
            {
                return;
            }
        }
    }

    private void UpdateSearchResults()
    {
        var query = SettingsSearchBox.Text.Trim();
        if (query.Length == 0)
        {
            SettingsSearchPopup.IsOpen = false;
            return;
        }

        var hits = SearchSettings(query);
        SettingsSearchResults.ItemsSource = hits;
        SettingsSearchResults.SelectedIndex = hits.Count > 0 ? 0 : -1;
        SettingsSearchResults.Visibility = hits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SettingsSearchEmptyText.Text = hits.Count > 0 ? string.Empty : $"没有找到“{query}”。试试 透明、圆角、热键。";
        SettingsSearchEmptyText.Visibility = hits.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        SettingsSearchPopup.IsOpen = SettingsSearchBox.IsKeyboardFocusWithin;
    }

    private void SettingsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SettingsSearchPlaceholder.Visibility = SettingsSearchBox.Text.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateSearchResults();
    }

    private void SettingsSearchBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        UpdateSearchResults();

    private void SettingsSearchBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        SettingsSearchPopup.IsOpen = false;

    private void SettingsSearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var count = SettingsSearchResults.Items.Count;
        switch (e.Key)
        {
            case Key.Down or Key.Up when count > 0 && SettingsSearchBox.Text.Trim().Length > 0:
                var step = e.Key == Key.Down ? 1 : -1;
                SettingsSearchResults.SelectedIndex = (SettingsSearchResults.SelectedIndex + step + count) % count;
                SettingsSearchResults.ScrollIntoView(SettingsSearchResults.SelectedItem);
                SettingsSearchPopup.IsOpen = SettingsSearchBox.IsKeyboardFocusWithin;
                e.Handled = true;
                break;
            case Key.Enter when SettingsSearchResults.SelectedItem is SettingsSearchEntry entry:
                OpenSearchResult(entry);
                e.Handled = true;
                break;
            case Key.Escape when SettingsSearchPopup.IsOpen:
                SettingsSearchPopup.IsOpen = false;
                e.Handled = true;
                break;
            case Key.Escape when SettingsSearchBox.Text.Length > 0:
                SettingsSearchBox.Clear();
                e.Handled = true;
                break;
        }
    }

    private void SettingsSearchResults_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(SettingsSearchResults, source) is ListBoxItem { DataContext: SettingsSearchEntry entry })
        {
            OpenSearchResult(entry);
            e.Handled = true;
        }
    }

    // Ctrl+F reaches the search from anywhere in the window, except while a hotkey is
    // being recorded, where the keys belong to the recording.
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && !_recordingSearchHotkey && _recordingGlobalHotkey is null)
        {
            SettingsSearchBox.Focus();
            SettingsSearchBox.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.System && e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt
            && _activeTopPage == SettingsNavigationRules.ModulesPageKey && _activeModuleSubView is not null)
        {
            _activeModuleSubView = null;
            ShowPage(SettingsNavigationRules.ModulesPageKey);
            e.Handled = true;
        }
    }
}
