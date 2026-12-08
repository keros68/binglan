using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using BingLan.Core.Models;
using CheckBox = System.Windows.Controls.CheckBox;
using Path = System.Windows.Shapes.Path;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private string _activeTopPage = SettingsNavigationRules.DefaultPageKey;
    private string? _activeModuleSubView;
    private bool _rebuildingModuleTiles;

    private void ModuleBackButton_Click(object sender, RoutedEventArgs e)
    {
        _activeModuleSubView = null;
        ShowPage(SettingsNavigationRules.ModulesPageKey);
    }

    private void OpenMultiScreenManage_Click(object sender, RoutedEventArgs e) =>
        SelectNavigationPage(SettingsNavigationRules.DisplaysPageKey);

    private bool HasMultiScreenContext() =>
        _maintenance.MultiScreen is { } bridge
        && (bridge.HasMultipleMonitors() || bridge.IsEnabled() || bridge.HasSavedSecondaryState());

    private void UpdateMonitorRowVisibility()
    {
        var showMonitorChoice = HasMultiScreenContext();
        var visibility = showMonitorChoice ? Visibility.Visible : Visibility.Collapsed;
        if (DockMonitorRow is not null)
        {
            DockMonitorRow.Visibility = visibility;
        }
        if (TopBarMonitorRow is not null)
        {
            TopBarMonitorRow.Visibility = visibility;
        }
        if (OpenMultiScreenManageButton is not null)
        {
            OpenMultiScreenManageButton.Visibility = visibility;
        }
    }

    private void UpdateBreadcrumbBar()
    {
        if (ModuleBreadcrumbBar is null || ModuleBreadcrumbTitleText is null)
        {
            return;
        }

        if (_activeTopPage == SettingsNavigationRules.ModulesPageKey && _activeModuleSubView is { } subView)
        {
            ModuleBreadcrumbBar.Visibility = Visibility.Visible;
            ModuleBreadcrumbTitleText.Text = ResolveModuleSubViewTitle(subView);
        }
        else
        {
            ModuleBreadcrumbBar.Visibility = Visibility.Collapsed;
            ModuleBreadcrumbTitleText.Text = string.Empty;
        }
    }

    private string ResolveModuleSubViewTitle(string subView) => subView switch
    {
        SettingsNavigationRules.TopBarPageKey => "顶部信息条",
        SettingsNavigationRules.DockPageKey => "冰蓝 Dock",
        SettingsNavigationRules.TaskbarPageKey => "Windows 任务栏",
        SettingsNavigationRules.LauncherPageKey => "冰蓝总览",
        SettingsNavigationRules.DisplaysPageKey => "多屏设置",
        SettingsNavigationRules.ComponentsPageKey => _selectedComponentEntry?.Name ?? "桌面卡片",
        _ => "桌面模块"
    };

    /// <summary>
    /// Refreshes the Lume-style module card grid on the "桌面模块" hub page so outer-card
    /// switches and live summaries stay in sync with coordinator state.
    /// </summary>
    internal void RefreshModulesHub()
    {
        if (ModulesBarTilesGrid is null || ModulesCardTilesGrid is null)
        {
            return;
        }

        UpdateMonitorRowVisibility();
        _rebuildingModuleTiles = true;
        try
        {
            BuildBarModuleTiles();
            BuildDesktopCardTiles();
        }
        finally
        {
            _rebuildingModuleTiles = false;
        }
    }

    private void BuildBarModuleTiles()
    {
        ModulesBarTilesGrid.Children.Clear();

        if (_topBarState is { } topBar)
        {
            var topBarSummary = !topBar.IsEnabled
                ? "未开启"
                : $"{(topBar.ShowAtBottom ? "底部" : "顶部")} · {(topBar.VisibilityMode == TopBarVisibilityMode.SmartHide ? "智能隐藏" : "始终显示")} · {CountTopBarModules(topBar)} 个模块";
            ModulesBarTilesGrid.Children.Add(CreateModuleTile(
                title: "顶部信息条",
                summary: topBarSummary,
                iconResourceKey: "NavIcon.TopBar",
                glyph: null,
                isEnabled: topBar.IsEnabled,
                onToggle: enabled =>
                {
                    if (TopBarEnabledCheckBox is not null)
                    {
                        TopBarEnabledCheckBox.IsChecked = enabled;
                    }
                    RefreshModulesHub();
                },
                onOpen: () => SelectNavigationPage(SettingsNavigationRules.TopBarPageKey),
                margin: new Thickness(0, 0, 10, 10)));
        }

        var dockSummary = !_dockState.IsEnabled
            ? "未开启"
            : $"{DesktopModeRules.GetDockVisibilitySummary(_dockState)} · {_dockState.PinnedApps.Count} 个固定应用";
        ModulesBarTilesGrid.Children.Add(CreateModuleTile(
            title: "冰蓝 Dock",
            summary: dockSummary,
            iconResourceKey: "NavIcon.Dock",
            glyph: null,
            isEnabled: _dockState.IsEnabled,
            onToggle: enabled =>
            {
                if (DockEnabledCheckBox is not null)
                {
                    DockEnabledCheckBox.IsChecked = enabled;
                }
                RefreshModulesHub();
            },
            onOpen: () => SelectNavigationPage(SettingsNavigationRules.DockPageKey),
            margin: new Thickness(0, 0, 10, 10)));

        var (activeTaskbarMode, _) = _taskbarStatus();
        var taskbarSummary = _taskbarState.FullHide && _topBarState is { IsEnabled: true } && TopBarWindow.CanShowTrayPanel
            ? "完全隐藏 · 按 Win 键唤出"
            : DesktopModeRules.GetTaskbarName(activeTaskbarMode);
        ModulesBarTilesGrid.Children.Add(CreateModuleTile(
            title: "Windows 任务栏",
            summary: taskbarSummary,
            iconResourceKey: "NavIcon.Taskbar",
            glyph: null,
            isEnabled: null,
            onToggle: null,
            onOpen: () => SelectNavigationPage(SettingsNavigationRules.TaskbarPageKey),
            margin: new Thickness(0, 0, 10, 10)));

        var launcherEnabled = _maintenance.IsLauncherEnabled();
        var hotkeyText = TopBarSearchHotkeyButton?.Content as string;
        var launcherSummary = !launcherEnabled
            ? "未开启"
            : string.IsNullOrWhiteSpace(hotkeyText) || hotkeyText == "未设置"
                ? "已启用"
                : $"快捷键 {hotkeyText}";
        ModulesBarTilesGrid.Children.Add(CreateModuleTile(
            title: "冰蓝总览",
            summary: launcherSummary,
            iconResourceKey: "NavIcon.Launcher",
            glyph: null,
            isEnabled: launcherEnabled,
            onToggle: enabled =>
            {
                if (LauncherEnabledCheckBox is not null)
                {
                    LauncherEnabledCheckBox.IsChecked = enabled;
                }
                RefreshModulesHub();
            },
            onOpen: () => SelectNavigationPage(SettingsNavigationRules.LauncherPageKey),
            margin: new Thickness(0, 0, 10, 10)));
    }

    private void BuildDesktopCardTiles()
    {
        ModulesCardTilesGrid.Children.Clear();
        if (DesktopComponentList?.ItemsSource is not IEnumerable<DesktopComponentSettingsEntry> entries)
        {
            return;
        }

        foreach (var entry in entries)
        {
            var captured = entry;
            var glyph = ResolveCardTileGlyph(captured);
            bool? toggleValue = null;
            Action<bool>? onToggle = null;

            if (captured.IsUnclaimedDesktop)
            {
                var (enabled, _, _) = _maintenance.ReadUnclaimedDesktopSettings();
                toggleValue = enabled;
                onToggle = value =>
                {
                    _maintenance.SetUnclaimedDesktopEnabled(value);
                    RefreshUnclaimedDesktopSettings();
                    RefreshModulesHub();
                };
            }
            else if (captured.Kind is { } kind)
            {
                var isSecondaryTodo = IsSecondaryTodoWindow(captured.Window, out var secondaryTodo);
                toggleValue = isSecondaryTodo
                    ? IsWidgetShown(secondaryTodo!)
                    : ActiveDesktopExperience.GetComponent(kind).IsVisible;
                onToggle = value => ToggleBuiltInComponentFromTile(captured, value);
            }
            else if (captured.Window is { } widgetWindow)
            {
                toggleValue = IsWidgetShown(widgetWindow);
                onToggle = value =>
                {
                    _maintenance.SetWidgetVisibility?.Invoke(widgetWindow, value);
                    RefreshComponentList(widgetWindow);
                    RefreshModulesHub();
                };
            }

            var summary = captured.IsUnclaimedDesktop
                ? "桌面未收纳项目"
                : $"{captured.TypeName} · {captured.Status}";

            ModulesCardTilesGrid.Children.Add(CreateModuleTile(
                title: captured.Name,
                summary: summary,
                iconResourceKey: null,
                glyph: glyph,
                isEnabled: toggleValue,
                onToggle: onToggle,
                onOpen: () => OpenCardDetailFromHub(captured),
                margin: new Thickness(0, 0, 10, 10)));
        }
    }

    private void ToggleBuiltInComponentFromTile(DesktopComponentSettingsEntry entry, bool visible)
    {
        if (entry.Kind is not { } kind)
        {
            return;
        }

        if (IsSecondaryTodoWindow(entry.Window, out var secondaryTodo))
        {
            _maintenance.SetWidgetVisibility?.Invoke(secondaryTodo!, visible);
        }
        else
        {
            var experience = ActiveDesktopExperience;
            var component = experience.GetComponent(kind);
            if (component.IsVisible != visible)
            {
                component.IsVisible = visible;
                ApplyActiveDesktopExperience(experience);
            }
        }

        RefreshComponentList(entry.Window, entry.Kind);
        RefreshModulesHub();
    }

    private void OpenCardDetailFromHub(DesktopComponentSettingsEntry entry)
    {
        DesktopComponentList.SelectedItem = entry;
        SelectNavigationPage(SettingsNavigationRules.ComponentsPageKey);
        UpdateBreadcrumbBar();
    }

    private Border CreateModuleTile(
        string title,
        string summary,
        string? iconResourceKey,
        string? glyph,
        bool? isEnabled,
        Action<bool>? onToggle,
        Action onOpen,
        Thickness margin)
    {
        var card = new Border
        {
            Style = (Style)FindResource("ModuleTileCardStyle"),
            Margin = margin,
            MinHeight = 88
        };
        AutomationProperties.SetName(card, $"{title}，{summary}");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badge = new Border
        {
            Style = (Style)FindResource("ModuleTileIconBadgeStyle"),
            Margin = new Thickness(0, 0, 12, 0)
        };
        if (iconResourceKey is not null && TryFindResource(iconResourceKey) is Geometry geometry)
        {
            var path = new Path
            {
                Data = geometry,
                Width = 20,
                Height = 20,
                Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                StrokeThickness = 1.6,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            path.SetResourceReference(Shape.StrokeProperty, "SettingsTileGlyphBrush");
            badge.Child = path;
        }
        else
        {
            var glyphText = new TextBlock
            {
                Text = glyph ?? "\uE74C",
                FontFamily = (FontFamily)FindResource("SettingsIconFont"),
                FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            glyphText.SetResourceReference(TextBlock.ForegroundProperty, "SettingsTileGlyphBrush");
            badge.Child = glyphText;
        }
        header.Children.Add(badge);

        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "IceInkBrush");
        Grid.SetColumn(titleBlock, 1);
        header.Children.Add(titleBlock);

        if (isEnabled.HasValue && onToggle is not null)
        {
            var toggle = new CheckBox
            {
                Style = (Style)FindResource("ToggleSwitchStyle"),
                IsChecked = isEnabled.Value,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(toggle, $"开关{title}");
            toggle.PreviewMouseLeftButtonDown += (_, args) => args.Handled = false;
            toggle.Click += (_, args) =>
            {
                args.Handled = true;
                if (!_rebuildingModuleTiles)
                {
                    onToggle(toggle.IsChecked == true);
                }
            };
            Grid.SetColumn(toggle, 2);
            header.Children.Add(toggle);
        }
        else
        {
            var chevron = new TextBlock
            {
                Text = "›",
                FontSize = 16,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            chevron.SetResourceReference(TextBlock.ForegroundProperty, "SettingsFaintInkBrush");
            Grid.SetColumn(chevron, 2);
            header.Children.Add(chevron);
        }

        root.Children.Add(header);

        var footer = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var summaryBlock = new TextBlock
        {
            Text = summary,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        summaryBlock.SetResourceReference(TextBlock.ForegroundProperty, "IceMutedInkBrush");
        footer.Children.Add(summaryBlock);

        if (isEnabled.HasValue)
        {
            var detailHint = new TextBlock
            {
                Text = "设置 ›",
                FontSize = 11.5,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            detailHint.SetResourceReference(TextBlock.ForegroundProperty, "SettingsFaintInkBrush");
            Grid.SetColumn(detailHint, 1);
            footer.Children.Add(detailHint);
        }

        Grid.SetRow(footer, 1);
        root.Children.Add(footer);
        card.Child = root;

        card.MouseLeftButtonUp += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject source && FindVisualAncestor<CheckBox>(source) is not null)
            {
                return;
            }
            onOpen();
        };

        return card;
    }

    private static string ResolveCardTileGlyph(DesktopComponentSettingsEntry entry)
    {
        if (entry.IsUnclaimedDesktop)
        {
            return "\uE8B7";
        }
        return entry.Kind switch
        {
            DesktopComponentKind.TimeDate => "\uE823",
            DesktopComponentKind.Greeting => "\uE8BD",
            DesktopComponentKind.Weather => "\uE753",
            DesktopComponentKind.Performance => "\uE9D9",
            DesktopComponentKind.Todo => "\uE73A",
            DesktopComponentKind.QuickLaunch => "\uE71B",
            DesktopComponentKind.AudioVisualizer => "\uE8D6",
            DesktopComponentKind.PeripheralBattery => "\uE83F",
            DesktopComponentKind.FocusAssistant => "\uE916",
            _ when entry.Window is FileBoxWindow => "\uE8B7",
            _ when entry.Window is NoteWidgetWindow => "\uE70B",
            _ => "\uE74C"
        };
    }
}
