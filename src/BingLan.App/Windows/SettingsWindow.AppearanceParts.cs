using System.Windows;
using System.Windows.Controls;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    // A custom look's controls are hidden while its part follows the global look. Going to
    // one shows the part's row, where the choice is made, without changing the setting.
    private FrameworkElement ShownAppearanceTarget(FrameworkElement target)
    {
        for (DependencyObject? node = target; node is not null; node = LogicalTreeHelper.GetParent(node))
        {
            if (node is not FrameworkElement { Visibility: Visibility.Collapsed } panel)
            {
                continue;
            }
            if (ReferenceEquals(panel, LauncherCustomLookPanel))
            {
                return AppearanceLauncherPartRow;
            }
            if (ReferenceEquals(panel, DockCustomLookPanel))
            {
                return AppearanceDockPartRow;
            }
            if (ReferenceEquals(panel, TopBarCustomLookPanel))
            {
                return AppearanceTopBarPartRow;
            }
        }
        return target;
    }

    private void AppearanceCardsRestore_Click(object sender, RoutedEventArgs e) =>
        RestoreAllDesktopCardsToGlobalLook();

    private void AppearanceViewCustomCards_Click(object sender, RoutedEventArgs e)
    {
        var firstCustom = FindFirstCustomLookCard();
        if (firstCustom is { BuiltInKind: { } kind } foundBuiltIn)
        {
            if (!string.Equals(_activeScreenKey, foundBuiltIn.ScreenKey, StringComparison.Ordinal))
            {
                SelectActiveScreen(foundBuiltIn.ScreenKey);
            }
            SelectNavigationPage(SettingsNavigationRules.ComponentsPageKey);
            RefreshComponentList(null, kind);
            ActivateTab(SettingsTabRules.ComponentLookTab);
            RevealElement(ComponentLookTabPanel);
            return;
        }

        if (firstCustom is { SecondaryTodo: { } todo })
        {
            SyncActiveScreenForTargetWindow(todo);
            SelectNavigationPage(SettingsNavigationRules.ComponentsPageKey);
            RefreshComponentList(todo);
            ActivateTab(SettingsTabRules.ComponentLookTab);
            RevealElement(ComponentLookTabPanel);
            return;
        }

        if (firstCustom is { Widget: { } widget })
        {
            SyncActiveScreenForTargetWindow(widget);
            SelectNavigationPage(SettingsNavigationRules.ComponentsPageKey);
            RefreshComponentList(widget);
            ActivateTab(SettingsTabRules.WidgetLookTab);
            RevealElement(WidgetLookTabPanel);
            return;
        }

        SelectNavigationPage(SettingsNavigationRules.ModulesPageKey);
    }

    private void AppearanceSummaryJump_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string key }
            || !AppearancePartLookRules.TryParsePartKey(key, out var part))
        {
            return;
        }

        switch (part)
        {
            case AppearancePartKind.Launcher:
                SelectNavigationPage(SettingsNavigationRules.LauncherPageKey);
                ActivateTab(SettingsTabRules.LauncherContentTab);
                RevealElement(AppearanceLauncherPartRow, focus: true);
                break;
            case AppearancePartKind.Dock:
                SelectNavigationPage(SettingsNavigationRules.DockPageKey);
                ActivateTab(SettingsTabRules.DockAdvancedTab);
                RevealElement(AppearanceDockPartRow, focus: true);
                break;
            case AppearancePartKind.TopBar when _topBarState is not null:
                SelectNavigationPage(SettingsNavigationRules.TopBarPageKey);
                ActivateTab(SettingsTabRules.TopBarAdvancedTab);
                RevealElement(AppearanceTopBarPartRow, focus: true);
                break;
        }
    }

    private IReadOnlyList<(string? ScreenKey, DesktopExperienceState Experience)> EnumerateAppearanceScopes()
    {
        var scopes = new List<(string? ScreenKey, DesktopExperienceState Experience)>
        {
            (null, _desktopExperience)
        };
        if (_maintenance.MultiScreen is { } bridge && bridge.IsEnabled())
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var screen in _multiScreenOptions)
            {
                if (screen.ScreenKey is { } key && seen.Add(key))
                {
                    scopes.Add((key, bridge.GetExperience(key)));
                }
            }
        }
        return scopes;
    }

    private void RestoreAllDesktopCardsToGlobalLook()
    {
        var scopes = EnumerateAppearanceScopes();
        var anyBuiltIn = false;
        foreach (var (screenKey, experience) in scopes)
        {
            var changedScope = false;
            foreach (var kind in CurrentComponentKinds.Where(kind =>
                         experience.GetComponent(kind).IsVisible && HasOwnLook(experience, kind)).ToList())
            {
                var component = experience.GetComponent(kind);
                var look = DesktopStyleRules.ComponentLook(kind, _maintenance.Style, QuickPlacesWindow.ClearBarOpacity);
                component.Appearance.BackgroundColor = look.BackgroundColor;
                component.Appearance.BackgroundOpacity = look.BackgroundOpacity;
                component.Appearance.TextColor = look.TextColor;
                if (kind == DesktopComponentKind.Todo)
                {
                    var glass = DesktopStyleRules.Appearance(_maintenance.Style);
                    component.Appearance.HeaderColor = glass.HeaderColor;
                    component.Appearance.HeaderOpacity = glass.HeaderOpacity;
                }
                changedScope = true;
                anyBuiltIn = true;
            }

            if (changedScope)
            {
                if (screenKey is null)
                {
                    _applyDesktopExperience(experience);
                }
                else
                {
                    _maintenance.MultiScreen?.ApplyExperience(screenKey, experience);
                }
            }
        }

        if (anyBuiltIn
            && _selectedComponentEntry?.Kind is { } selectedKind
            && !IsSecondaryTodoWindow(_selectedComponentEntry.Window, out _))
        {
            _componentApplyTimer.Stop();
            LoadSelectedComponentEditor(selectedKind, _selectedComponentEntry.Window);
            UpdateOwnLookSummary(selectedKind);
        }

        foreach (var (screenKey, experience) in scopes)
        {
            if (!experience.GetComponent(DesktopComponentKind.Todo).IsVisible)
            {
                continue;
            }

            var screenWindows = screenKey is null && _maintenance.MultiScreen is not { }
                ? _widgetProvider()
                : (_maintenance.MultiScreen?.IsEnabled() == true
                    ? _maintenance.MultiScreen.GetWindowsForScreen(screenKey)
                    : _widgetProvider());
            var screenPrimaryTodoId = screenKey is null
                ? _maintenance.PrimaryTodoId()
                : _maintenance.MultiScreen?.GetPrimaryTodoId(screenKey);
            foreach (var todoWindow in screenWindows
                         .OfType<TodoWidgetWindow>()
                         .Where(todo => screenPrimaryTodoId is { } id && id != todo.State.Id
                             && !DesktopStyleRules.FollowsSharedCardLook(todo.State.Appearance, _maintenance.Style))
                         .ToList())
            {
                ApplySharedCardAppearanceToWindow(todoWindow);
                if (ReferenceEquals(_selectedComponentEntry?.Window, todoWindow))
                {
                    _componentApplyTimer.Stop();
                    LoadSelectedComponentEditor(DesktopComponentKind.Todo, todoWindow);
                    UpdateOwnLookSummary(DesktopComponentKind.Todo);
                }
            }
        }

        foreach (var widget in _widgetProvider()
                     .Where(w => w is FileBoxWindow or NoteWidgetWindow
                         && !DesktopStyleRules.FollowsSharedCardLook(w.WidgetAppearance, _maintenance.Style))
                     .ToList())
        {
            ApplySharedCardAppearanceToWindow(widget);
            if (ReferenceEquals(_selectedComponentEntry?.Window, widget))
            {
                if (SelectedWidgetAppearanceHost.Content is WidgetAppearancePanel panel)
                {
                    panel.RefreshValues();
                }
                UpdateSelectedWidgetOwnLookSummary(widget);
            }
        }

        RefreshAppearanceOverrides();
    }

    private int CountCustomLookDesktopCards()
    {
        var scopes = EnumerateAppearanceScopes();
        var count = 0;
        foreach (var (screenKey, experience) in scopes)
        {
            foreach (var kind in CurrentComponentKinds)
            {
                if (experience.GetComponent(kind).IsVisible && HasOwnLook(experience, kind))
                {
                    count++;
                }
            }

            if (experience.GetComponent(DesktopComponentKind.Todo).IsVisible)
            {
                var screenWindows = _maintenance.MultiScreen?.IsEnabled() == true
                    ? _maintenance.MultiScreen.GetWindowsForScreen(screenKey)
                    : _widgetProvider();
                var screenPrimaryTodoId = screenKey is null
                    ? _maintenance.PrimaryTodoId()
                    : _maintenance.MultiScreen?.GetPrimaryTodoId(screenKey);
                count += screenWindows
                    .OfType<TodoWidgetWindow>()
                    .Count(todo => screenPrimaryTodoId is { } id && id != todo.State.Id
                        && !DesktopStyleRules.FollowsSharedCardLook(todo.State.Appearance, _maintenance.Style));
            }
        }

        count += _widgetProvider()
            .Count(w => w is FileBoxWindow or NoteWidgetWindow
                && !DesktopStyleRules.FollowsSharedCardLook(w.WidgetAppearance, _maintenance.Style));

        return count;
    }

    private (string? ScreenKey, DesktopComponentKind? BuiltInKind, TodoWidgetWindow? SecondaryTodo, WidgetWindowBase? Widget)? FindFirstCustomLookCard()
    {
        var scopes = EnumerateAppearanceScopes();
        foreach (var (screenKey, experience) in scopes)
        {
            foreach (var kind in CurrentComponentKinds)
            {
                if (experience.GetComponent(kind).IsVisible && HasOwnLook(experience, kind))
                {
                    return (screenKey, kind, null, null);
                }
            }

            if (experience.GetComponent(DesktopComponentKind.Todo).IsVisible)
            {
                var screenWindows = _maintenance.MultiScreen?.IsEnabled() == true
                    ? _maintenance.MultiScreen.GetWindowsForScreen(screenKey)
                    : _widgetProvider();
                var screenPrimaryTodoId = screenKey is null
                    ? _maintenance.PrimaryTodoId()
                    : _maintenance.MultiScreen?.GetPrimaryTodoId(screenKey);
                var todo = screenWindows
                    .OfType<TodoWidgetWindow>()
                    .FirstOrDefault(candidate => screenPrimaryTodoId is { } id && id != candidate.State.Id
                        && !DesktopStyleRules.FollowsSharedCardLook(candidate.State.Appearance, _maintenance.Style));
                if (todo is not null)
                {
                    return (screenKey, null, todo, null);
                }
            }
        }

        var widget = _widgetProvider()
            .FirstOrDefault(candidate => candidate is FileBoxWindow or NoteWidgetWindow
                && !DesktopStyleRules.FollowsSharedCardLook(candidate.WidgetAppearance, _maintenance.Style));
        return widget is not null ? (null, null, null, widget) : null;
    }

    /// <summary>
    /// Refreshes the desktop cards row in AppearancePage's "各部分外观" section and the
    /// one-line appearance summaries on the Launcher, Dock, and TopBar pages.
    /// </summary>
    private void RefreshAppearanceOverrides()
    {
        if (AppearancePartsGroup is null)
        {
            return;
        }

        var customCardCount = CountCustomLookDesktopCards();
        var cardsStatus = AppearancePartLookRules.EvaluateDesktopCardsPart(customCardCount);
        AppearanceCardsPartRow.Description = cardsStatus.StatusText;
        AppearanceCardsRestoreButton.IsEnabled = cardsStatus.CanRestoreFollow;
        AppearanceViewCustomCardsButton.Content = AppearancePartLookRules.FormatViewCardsButtonLabel(customCardCount);

        if (LauncherLookSummaryRow is not null)
        {
            LauncherLookSummaryRow.Header = "冰蓝总览：" + (_maintenance.LauncherAppearance.FollowCardLook ? "跟随全局" : "已自定义");
        }

        if (DockLookSummaryRow is not null)
        {
            DockLookSummaryRow.Header = "冰蓝 Dock：" + (_dockState.FollowCardLook ? "跟随全局" : "已自定义");
        }

        if (_topBarState is { } topBar)
        {
            RefreshTopBarMaterialControls(topBar);
            if (TopBarLookSummaryRow is not null)
            {
                var followsGlobal = topBar.FollowCardLook && topBar.InkMode == TopBarInkMode.Auto;
                TopBarLookSummaryRow.Header = "顶部信息条：" + (followsGlobal ? "跟随全局" : "已自定义");
            }
        }
        else if (TopBarLookSummaryRow is not null)
        {
            TopBarLookSummaryRow.Visibility = Visibility.Collapsed;
        }
    }
}
