using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BingLan.Core.Models;
using Control = System.Windows.Controls.Control;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private void SettingsNavigationList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        // SelectNavigationPage opens the requested subview after it sets the list selection.
        if (!_initializingNavigation
            && SettingsNavigationList.SelectedItem is ListBoxItem { IsEnabled: true, Visibility: Visibility.Visible, Tag: string page })
        {
            ShowPage(page);
        }
    }

    private void SettingsNavigationList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down or Key.Home or Key.End))
        {
            return;
        }

        var items = SettingsNavigationList.Items;
        var selectable = new bool[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            selectable[i] = items[i] is ListBoxItem { IsEnabled: true, Visibility: Visibility.Visible, Tag: string };
        }

        var nextIndex = e.Key switch
        {
            Key.Up => SettingsNavigationRules.FindNextSelectableIndex(selectable, SettingsNavigationList.SelectedIndex, -1),
            Key.Down => SettingsNavigationRules.FindNextSelectableIndex(selectable, SettingsNavigationList.SelectedIndex, 1),
            Key.Home => SettingsNavigationRules.FindEdgeSelectableIndex(selectable, fromStart: true),
            Key.End => SettingsNavigationRules.FindEdgeSelectableIndex(selectable, fromStart: false),
            _ => -1
        };

        if (nextIndex >= 0 && items[nextIndex] is ListBoxItem target)
        {
            SettingsNavigationList.SelectedIndex = nextIndex;
            SettingsNavigationList.ScrollIntoView(target);
            target.Focus();
            e.Handled = true;
        }
    }

    /// <summary>
    /// The page and section a settings link opens. Page names from earlier versions
    /// ("Bars", "Layout", "Theme", "About" …) still lead to the settings they used to show.
    /// </summary>
    internal static (string Page, string? Section) ResolveSettingsLink(string link) =>
        SettingsNavigationRules.ResolveLink(link);

    private void ShowPage(string page, string? moduleSubView = null)
    {
        if (SchemePage is null || ModulesHubPage is null || DisplaysPage is null || ComponentsPage is null
            || AppearancePage is null || DockPage is null || TopBarPage is null || TaskbarPage is null
            || LauncherPage is null || GeneralPage is null)
        {
            return;
        }

        if (SettingsNavigationRules.IsModuleSubViewKey(page))
        {
            moduleSubView = page;
            page = SettingsNavigationRules.ModulesPageKey;
        }
        else
        {
            page = SettingsNavigationRules.NormalizePageKey(page, topBarAvailable: _topBarState is not null);
        }

        if (page != SettingsNavigationRules.ModulesPageKey)
        {
            moduleSubView = null;
        }
        else if (moduleSubView == SettingsNavigationRules.TopBarPageKey && _topBarState is null)
        {
            moduleSubView = SettingsNavigationRules.DockPageKey;
        }

        _activeTopPage = page;
        _activeModuleSubView = moduleSubView;
        InvalidatePendingReveal();
        SettingsSearchPopup.IsOpen = false;

        SchemePage.Visibility = page == SettingsNavigationRules.SchemePageKey ? Visibility.Visible : Visibility.Collapsed;
        ModulesHubPage.Visibility = page == SettingsNavigationRules.ModulesPageKey && moduleSubView is null ? Visibility.Visible : Visibility.Collapsed;
        DisplaysPage.Visibility = page == SettingsNavigationRules.ModulesPageKey && moduleSubView == SettingsNavigationRules.DisplaysPageKey ? Visibility.Visible : Visibility.Collapsed;
        ComponentsPage.Visibility = page == SettingsNavigationRules.ModulesPageKey && moduleSubView == SettingsNavigationRules.ComponentsPageKey ? Visibility.Visible : Visibility.Collapsed;
        DockPage.Visibility = page == SettingsNavigationRules.ModulesPageKey && moduleSubView == SettingsNavigationRules.DockPageKey ? Visibility.Visible : Visibility.Collapsed;
        TopBarPage.Visibility = page == SettingsNavigationRules.ModulesPageKey && moduleSubView == SettingsNavigationRules.TopBarPageKey && _topBarState is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        TaskbarPage.Visibility = page == SettingsNavigationRules.ModulesPageKey && moduleSubView == SettingsNavigationRules.TaskbarPageKey ? Visibility.Visible : Visibility.Collapsed;
        LauncherPage.Visibility = page == SettingsNavigationRules.ModulesPageKey && moduleSubView == SettingsNavigationRules.LauncherPageKey ? Visibility.Visible : Visibility.Collapsed;
        AppearancePage.Visibility = page == SettingsNavigationRules.AppearancePageKey ? Visibility.Visible : Visibility.Collapsed;
        GeneralPage.Visibility = page == SettingsNavigationRules.GeneralPageKey ? Visibility.Visible : Visibility.Collapsed;

        UpdateBreadcrumbBar();
        RefreshSurfaceMonitorChoices();
        UpdateMonitorRowVisibility();
        RefreshDockClockRows();
        if (!_initializingNavigation)
        {
            _maintenance.SetLastSettingsPage?.Invoke(page);
        }
        if (page == SettingsNavigationRules.AppearancePageKey)
        {
            RefreshAppearanceOverrides();
            RefreshInlineAppearancePreview();
            UpdatePresetPreview(GetSelectedPreset());
        }
        else if (IsPresetPreviewPageVisible())
        {
            EnsurePresetPreviewRendered();
        }
        if (page == SettingsNavigationRules.GeneralPageKey)
        {
            RefreshBackupList();
        }

        if (page == SettingsNavigationRules.ModulesPageKey)
        {
            RefreshMultiScreenUi();
            RefreshComponentList(
                _selectedComponentEntry?.Window,
                _selectedComponentEntry?.Kind);
            // RefreshComponentList also rebuilds the hub when it is visible.
            if (moduleSubView == SettingsNavigationRules.ComponentsPageKey)
            {
                ScheduleComponentListOverflowUpdate();
            }
        }
    }

    public void ShowSettingsPage(string page) => SelectNavigationPage(page);

    private void SelectNavigationPage(string link)
    {
        var route = SettingsNavigationRules.ResolveRoute(link, topBarAvailable: _topBarState is not null);
        var page = route.TopPage;
        var subView = route.SubView;
        var section = route.Section;
        var item = SettingsNavigationList.Items
            .OfType<ListBoxItem>()
            .FirstOrDefault(candidate => candidate.IsEnabled && candidate.Visibility == Visibility.Visible && Equals(candidate.Tag, page));
        if (item is null)
        {
            page = SettingsNavigationRules.DefaultPageKey;
            subView = null;
            section = null;
            item = SettingsNavigationList.Items
                .OfType<ListBoxItem>()
                .FirstOrDefault(candidate => candidate.IsEnabled && candidate.Visibility == Visibility.Visible && Equals(candidate.Tag, page));
            if (item is null)
            {
                return;
            }
        }

        _initializingNavigation = true;
        try
        {
            SettingsNavigationList.SelectedItem = item;
        }
        finally
        {
            _initializingNavigation = false;
        }

        ShowPage(page, subView);
        ExpandFoldForSection(section);
        switch (section)
        {
            case "Layout":
                ActivateTab(SettingsTabRules.AppearanceLayoutTab);
                RevealElement(ApplyLayoutButton);
                break;
            case "CleanDesktop":
                RevealElement(CleanDesktopRow);
                break;
            case "Hotkeys":
                ActivateTab(SettingsTabRules.GeneralHotkeysTab);
                RevealElement(HotkeysSettingsGroup);
                break;
            case "Diagnostics":
                ActivateTab(SettingsTabRules.GeneralBackupTab);
                RevealElement(CopyDiagnosticSummaryButton);
                break;
            case "Backup":
                ActivateTab(SettingsTabRules.GeneralBackupTab);
                RevealElement(BackupList);
                break;
            case "Privacy":
                ActivateTab(SettingsTabRules.GeneralBackupTab);
                RevealElement(DataDirectoryText);
                break;
        }
    }

    private void BarsJump_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string bar })
        {
            SelectNavigationPage(bar);
            switch (bar)
            {
                case SettingsNavigationRules.DockPageKey:
                    DockPage.ScrollToTop();
                    break;
                case SettingsNavigationRules.TopBarPageKey:
                    TopBarPage.ScrollToTop();
                    break;
                case SettingsNavigationRules.TaskbarPageKey:
                    TaskbarPage.ScrollToTop();
                    break;
            }
        }
    }

    /// <summary>
    /// Scrolls a setting to the middle of its page once layout has caught up, tints it
    /// briefly (a fold only on its header), and optionally moves keyboard focus to its
    /// first control.
    /// </summary>
    private void RevealElement(FrameworkElement target, bool focus = false)
    {
        var generation = BeginRevealGeneration();
        target = ShownAppearanceTarget(target);
        ExpandFoldsForElement(target);
        ScheduleRevealElement(target, focus, generation, SettingsQuickActions.MaxRevealRetries);
    }

    private void CompleteRevealElement(FrameworkElement target, bool focus)
    {
        var flash = target is Expander fold
            ? fold.Template?.FindName("HeaderSite", fold) as FrameworkElement
            : null;
        if (FindVisualAncestor<ScrollViewer>(target) is { } scroller)
        {
            var top = target.TranslatePoint(new System.Windows.Point(), scroller).Y;
            var centred = Math.Max(0, (scroller.ViewportHeight - target.ActualHeight) / 2);
            scroller.ScrollToVerticalOffset(Math.Max(0, scroller.VerticalOffset + top - centred));
            scroller.UpdateLayout();
        }
        SettingsSearch.Flash(flash ?? target);
        if (focus)
        {
            FocusFirstControl(target);
        }
    }

    private static T? FindVisualAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        for (var node = System.Windows.Media.VisualTreeHelper.GetParent(element);
             node is not null;
             node = System.Windows.Media.VisualTreeHelper.GetParent(node))
        {
            if (node is T match)
            {
                return match;
            }
        }
        return null;
    }

    // Depth first, so the first keyboard stop inside the setting takes focus.
    private static bool FocusFirstControl(DependencyObject node)
    {
        if (node is Control { IsVisible: true, IsEnabled: true, Focusable: true, IsTabStop: true } control)
        {
            return control.Focus();
        }
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(node, index);
            if (child is not UIElement { IsVisible: false } && FocusFirstControl(child))
            {
                return true;
            }
        }
        return false;
    }
}
