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
            _heroOpeners.Clear();
            BuildBarModuleTiles();
            BuildDesktopCardTiles();
            UpdateHeroStage();
        }
        finally
        {
            _rebuildingModuleTiles = false;
        }
    }

    // ---------------------------------------------------------------- 桌面沙盘

    // Opens the settings of the module a sandbox part stands for; filled while the tiles are built.
    private readonly Dictionary<string, Action> _heroOpeners = new(StringComparer.Ordinal);
    private bool _heroWired;

    private Border[] HeroMinis() =>
        [HeroMiniTopBar, HeroMiniClock, HeroMiniGreeting, HeroMiniWeather, HeroMiniFileBox, HeroMiniTimer, HeroMiniTodo, HeroMiniDock];

    private void UpdateHeroStage()
    {
        if (HeroStage is null)
        {
            return;
        }

        var experience = ActiveDesktopExperience;
        bool Shown(DesktopComponentKind kind) => experience.GetComponent(kind).IsVisible;
        var topBarOn = _topBarState?.IsEnabled == true;
        var fileBoxOn = _widgetProvider().OfType<FileBoxWindow>().Any(box => !box.IsUnclaimedDesktop && IsWidgetShown(box));
        HeroMiniTopBar.Visibility = topBarOn ? Visibility.Visible : Visibility.Collapsed;
        HeroMiniDock.Visibility = _dockState.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        HeroMiniClock.Visibility = Shown(DesktopComponentKind.TimeDate) ? Visibility.Visible : Visibility.Collapsed;
        HeroMiniGreeting.Visibility = Shown(DesktopComponentKind.Greeting) ? Visibility.Visible : Visibility.Collapsed;
        HeroMiniWeather.Visibility = Shown(DesktopComponentKind.Weather) ? Visibility.Visible : Visibility.Collapsed;
        HeroMiniTodo.Visibility = Shown(DesktopComponentKind.Todo) ? Visibility.Visible : Visibility.Collapsed;
        HeroMiniTimer.Visibility = Shown(DesktopComponentKind.FocusAssistant) ? Visibility.Visible : Visibility.Collapsed;
        HeroMiniFileBox.Visibility = fileBoxOn ? Visibility.Visible : Visibility.Collapsed;

        var shownCards = (DesktopComponentList?.ItemsSource as IEnumerable<DesktopComponentSettingsEntry>)?
            .Count(entry => entry.Kind is { } kind ? Shown(kind) : entry.Window is { } window && !entry.IsUnclaimedDesktop && IsWidgetShown(window)) ?? 0;
        var parts = new List<string>();
        if (topBarOn) parts.Add("顶部信息条");
        if (_dockState.IsEnabled) parts.Add("Dock");
        parts.Add($"{shownCards} 张卡片");
        HeroSummaryText.Text = string.Join(" · ", parts);

        if (_heroWired)
        {
            return;
        }
        _heroWired = true;
        foreach (var mini in HeroMinis())
        {
            var captured = mini;
            captured.MouseEnter += (_, _) => SetHeroHot(captured.Tag as string);
            captured.MouseLeave += (_, _) => SetHeroHot(null);
            captured.MouseLeftButtonUp += (_, _) =>
            {
                if (captured.Tag is string key && _heroOpeners.TryGetValue(key, out var open))
                {
                    open();
                }
            };
        }
    }

    private void SetHeroHot(string? key)
    {
        if (HeroStage is null)
        {
            return;
        }
        foreach (var mini in HeroMinis())
        {
            mini.BorderThickness = new Thickness(key is not null && Equals(mini.Tag, key) ? 2 : 0);
        }
    }

    private void HeroSky_SizeChanged(object sender, SizeChangedEventArgs e) =>
        HeroSky.Clip = new RectangleGeometry(new Rect(e.NewSize), 11, 11);

    private void HeroOpenScheme_Click(object sender, RoutedEventArgs e) =>
        SelectNavigationPage(SettingsNavigationRules.SchemePageKey);

    private void HeroOpenAppearance_Click(object sender, RoutedEventArgs e) =>
        SelectNavigationPage(SettingsNavigationRules.AppearancePageKey);

    private static string? HeroKeyFor(DesktopComponentSettingsEntry entry) =>
        entry.Kind is { } kind
            ? kind.ToString()
            : entry.Window is FileBoxWindow { IsUnclaimedDesktop: false } ? "FileBox" : null;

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
                margin: new Thickness(0, 0, 10, 10),
                heroKey: "TopBar"));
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
            margin: new Thickness(0, 0, 10, 10),
            heroKey: "Dock"));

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
                margin: new Thickness(0, 0, 10, 10),
                heroKey: HeroKeyFor(captured),
                compact: true));
        }

        // 卡片网格末尾放一格“新建卡片”：用户在这里找新增入口；此屏尚未设置时与页首按钮一同隐藏。
        if (ComponentCreationButtons.Visibility == Visibility.Visible)
        {
            ModulesCardTilesGrid.Children.Add(CreateNewCardTile());
        }
    }

    private Border CreateNewCardTile()
    {
        Border? tile = null;
        tile = CreateModuleTile(
            title: "新建卡片",
            summary: "待办、便签或文件收纳盒",
            iconResourceKey: null,
            glyph: "\uE710",
            isEnabled: null,
            onToggle: null,
            onOpen: () =>
            {
                var menu = new ContextMenu { PlacementTarget = tile, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                foreach (var (header, kind) in new[]
                         {
                             ("新建待办便签", NewWidgetKind.Todo),
                             ("新建普通便签", NewWidgetKind.Note),
                             ("新建文件收纳盒", NewWidgetKind.FileBox)
                         })
                {
                    var item = new MenuItem { Header = header };
                    item.Click += (_, _) => AddWidget(kind);
                    menu.Items.Add(item);
                }
                var folderBox = new MenuItem { Header = "新建文件夹收纳盒…" };
                folderBox.Click += (_, _) => AddFolderBox();
                menu.Items.Add(folderBox);
                menu.IsOpen = true;
            },
            margin: new Thickness(0, 0, 10, 10),
            compact: true);
        tile.Name = "NewCardTile";
        AutomationProperties.SetName(tile, "新建卡片：待办、便签或文件收纳盒");
        return tile;
    }

    // A file box that shows a folder's contents: the folder is chosen first, so cancelling
    // creates nothing.
    private void AddFolderBox()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择要在收纳盒里显示的文件夹" };
        if (dialog.ShowDialog(this) != true
            || string.IsNullOrWhiteSpace(dialog.FolderName)
            || AddWidgetOnActiveScreen(NewWidgetKind.FileBox) is not FileBoxWindow box)
        {
            return;
        }

        BingLan.Core.Services.FolderViewRules.ShowFolder(box.State, dialog.FolderName);
        box.ApplyWidgetTitle(BingLan.Core.Services.FolderViewRules.TitleFor(dialog.FolderName));
        box.EnterFolderView();
        RefreshComponentList(box);
        ComponentSettingsStatusText.Text = $"已新建“{GetWidgetName(box)}”，显示文件夹内容";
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
        Thickness margin,
        string? heroKey = null,
        bool compact = false)
    {
        var card = new Border
        {
            Style = (Style)FindResource("ModuleTileCardStyle"),
            Margin = margin,
            MinHeight = compact ? 0 : 88
        };
        if (compact)
        {
            card.Padding = new Thickness(12, 9, 12, 9);
        }
        AutomationProperties.SetName(card, $"{title}，{summary}");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Every card keeps the same surface so the switch alone reads as on or off; a
        // switched-off module only greys its icon and title.
        var switchedOff = isEnabled == false;
        var glyphBrushKey = switchedOff ? "SettingsTileGlyphOffBrush" : "SettingsTileGlyphBrush";

        var badge = new Border
        {
            Style = (Style)FindResource("ModuleTileIconBadgeStyle"),
            Margin = new Thickness(0, 0, compact ? 10 : 12, 0)
        };
        if (compact)
        {
            badge.Width = 30;
            badge.Height = 30;
            badge.CornerRadius = new CornerRadius(8);
        }
        if (switchedOff)
        {
            badge.SetResourceReference(Border.BackgroundProperty, "SettingsTileIconOffBgBrush");
        }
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
            path.SetResourceReference(Shape.StrokeProperty, glyphBrushKey);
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
            glyphText.SetResourceReference(TextBlock.ForegroundProperty, glyphBrushKey);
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
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, switchedOff ? "IceMutedInkBrush" : "IceInkBrush");
        // Compact rows keep the title beside the icon; the larger tiles set it under the icon,
        // which leaves room for the switch even at the narrowest window.
        if (compact)
        {
            titleBlock.FontSize = 13;
            Grid.SetColumn(titleBlock, 1);
            header.Children.Add(titleBlock);
        }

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
        if (!compact)
        {
            titleBlock.FontSize = 14.5;
            titleBlock.Margin = new Thickness(0, 14, 0, 0);
            Grid.SetRow(titleBlock, 1);
            root.Children.Add(titleBlock);
        }

        var footer = new Grid { Margin = new Thickness(0, 3, 0, 0) };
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

        Grid.SetRow(footer, 2);
        if (!compact)
        {
            root.Children.Add(footer);
        }

        // Ice rim: a thin line of cold light along the top edge while the pointer is over the card.
        var rim = new Rectangle
        {
            Height = 1,
            Margin = new Thickness(4, -card.Padding.Top - 1, 4, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Opacity = 0,
            IsHitTestVisible = false
        };
        rim.SetResourceReference(Shape.FillProperty, "SettingsRimLightBrush");
        Grid.SetRowSpan(rim, 3);
        root.Children.Add(rim);
        card.MouseEnter += (_, _) =>
        {
            rim.Opacity = 1;
            SetHeroHot(heroKey);
        };
        card.MouseLeave += (_, _) =>
        {
            rim.Opacity = 0;
            SetHeroHot(null);
        };
        if (heroKey is not null)
        {
            _heroOpeners.TryAdd(heroKey, onOpen);
        }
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
            DesktopComponentKind.ResidentLauncher => "\uE8A9",
            _ when entry.Window is FileBoxWindow => "\uE8B7",
            _ when entry.Window is NoteWidgetWindow => "\uE70B",
            _ => "\uE74C"
        };
    }
}
