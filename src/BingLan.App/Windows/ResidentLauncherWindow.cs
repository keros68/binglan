using BingLan.Core.TopBar;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using BingLan.App.Services;
using BingLan.Core.Models;
using Binding = System.Windows.Data.Binding;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;

namespace BingLan.App.Windows;

/// <summary>
/// The overview card's apps kept on the desktop: a grid of large icons over a faint tint,
/// with a search box and group chips that fade in on hover. It reads the same snapshot as
/// the pop-up card and only ever launches apps; it never moves, renames or deletes files.
/// </summary>
public sealed class ResidentLauncherWindow : WidgetWindowBase
{
    private const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
    private static readonly TimeSpan ChromeFade = TimeSpan.FromMilliseconds(160);

    private readonly Grid _chrome = new() { Margin = new Thickness(18, 14, 18, 0) };
    private readonly TextBox _search = new();
    private readonly TextBlock _searchPlaceholder = new() { Text = "搜索应用", IsHitTestVisible = false };
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer _chipScroller;
    private readonly WrapPanel _tiles = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ContextMenu _tileMenu = new();
    private readonly ScrollViewer _tileScroller;
    private readonly TextBlock _empty = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 40, 0, 0),
        Visibility = Visibility.Collapsed
    };
    private readonly Button _openFullButton;
    private readonly DispatcherTimer _searchDebounce;

    private ResidentCatalog _catalog = ResidentCatalog.Empty;
    private IReadOnlyList<LauncherGroupState> _groups = [];
    private LauncherResidentPreferences _preferences = new();
    private CancellationTokenSource? _iconLoad;
    private System.Windows.Media.Effects.Effect? _labelEffect;
    // One contrast shadow on the whole grid and one on the chip row: a shadow per label would
    // give every tile its own offscreen surface, which cost tens of MB on a full card.
    private readonly Grid _tileHost;
    private bool _chromeShown;

    internal SearchChoiceHistory? SearchChoices { get; set; }
    internal Func<IReadOnlyDictionary<string, int>>? ReadOpenCounts { get; set; }
    internal string CurrentSearchQuery => _search.Text.Trim();
    internal event Action<LauncherPanelEntry>? LaunchRequested;
    internal event Action<LauncherPanelEntry>? LocateRequested;
    internal event Action<LauncherPanelEntry>? RunAsAdministratorRequested;
    internal event Action? RefreshRequested;
    internal event Action? OpenFullCardRequested;
    internal event Action<string?>? SelectedChipChanged;
    /// <summary>The user moved an app to a category, or back to automatic sorting (null).</summary>
    internal event Action<ResidentApp, LauncherCategory?>? CategoryChangeRequested;

    private const string DragFormat = "BingLan.ResidentApp";
    private Point? _tilePress;

    public ResidentLauncherWindow()
    {
        Title = DesktopExperienceRules.GetComponentName(DesktopComponentKind.ResidentLauncher);
        MinWidth = DesktopExperienceRules.ResidentLauncherMinWidth;
        MinHeight = DesktopExperienceRules.ResidentLauncherMinHeight;

        _searchDebounce = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); RenderTiles(); };

        var body = new Grid { ClipToBounds = true };
        body.SetBinding(Panel.BackgroundProperty, new Binding(nameof(WidgetBackgroundBrush)) { Source = this });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _chipScroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _chips,
            Margin = new Thickness(0, 10, 0, 0)
        };
        _openFullButton = CreateGhostButton("", "打开完整总览卡");
        _openFullButton.Click += (_, _) => OpenFullCardRequested?.Invoke();
        BuildChrome();
        body.Children.Add(_chrome);

        _tileHost = new Grid();
        _tileHost.Children.Add(_tiles);
        _tileHost.Children.Add(_empty);
        _tileScroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _tileHost,
            Margin = new Thickness(12, 12, 12, 14),
            Focusable = false,
            // The last visible row fades out instead of being cut at the edge.
            OpacityMask = CreateBottomFade()
        };
        _tileScroller.ScrollChanged += (_, _) => LoadVisibleIcons();
        Grid.SetRow(_tileScroller, 1);
        body.Children.Add(_tileScroller);

        var surface = new Border { IsHitTestVisible = false };
        surface.SetBinding(Border.BorderBrushProperty, new Binding(nameof(WidgetBorderBrush)) { Source = this });
        surface.SetBinding(Border.BorderThicknessProperty, new Binding(nameof(WidgetBorderThickness)) { Source = this });
        surface.SetBinding(Border.CornerRadiusProperty, new Binding(nameof(SurfaceCornerRadius)) { Source = this });
        Grid.SetRowSpan(surface, 2);
        body.Children.Add(surface);
        Content = body;

        MouseEnter += (_, _) => UpdateChromeVisibility();
        MouseLeave += (_, _) => UpdateChromeVisibility();
        IsKeyboardFocusWithinChanged += (_, _) => UpdateChromeVisibility();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                RenderTiles();
            }
            else
            {
                ReleaseIcons();
            }
        };
        Closed += (_, _) =>
        {
            _searchDebounce.Stop();
            ReleaseIcons();
        };
        ApplyStyle(CurrentStyle);
        ApplyChromeMode(animate: false);
    }

    public DesktopComponentKind ComponentKind => DesktopComponentKind.ResidentLauncher;

    /// <summary>Takes the component's colours and corner; the grid look comes from the preferences.</summary>
    internal void ApplyComponent(DesktopComponentState component)
    {
        ArgumentNullException.ThrowIfNull(component);
        SetWidgetBackgroundColor(component.Appearance.BackgroundColor);
        SetWidgetBackgroundOpacity(component.Appearance.BackgroundOpacity);
        SetWidgetTextColor(component.Appearance.TextColor);
        WidgetCornerRadius = component.CornerRadius;
        ApplyTextBrushes();
    }

    internal void ApplyPreferences(LauncherResidentPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        _preferences = preferences;
        ApplyChromeMode(animate: false);
        RenderChips();
        RenderTiles();
    }

    internal void SetCatalog(ResidentCatalog catalog, IReadOnlyList<LauncherGroupState> groups)
    {
        _catalog = catalog ?? ResidentCatalog.Empty;
        _groups = groups ?? [];
        if (_preferences.SelectedGroup is { } selected && _catalog.Chips.All(chip => chip.Key != selected))
        {
            _preferences.SelectedGroup = null;
        }
        RenderChips();
        RenderTiles();
    }

    internal void SetFullCardAvailable(bool available) =>
        _openFullButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;

    protected override void ApplyEffectiveCardShadow(CardShadow shadow)
    {
        // Names need a contrast shadow once the tint is nearly clear, as on the quick launch bar.
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            _labelEffect = null;
        }
        else if (WidgetAppearance.BackgroundOpacity < ColorContrastRules.NearClearBackgroundOpacityThreshold)
        {
            var lightText = ColorContrastRules.RelativeLuminance(WidgetAppearance.TextColor)
                > ColorContrastRules.LightTextLuminanceThreshold;
            _labelEffect = lightText ? QuickPlacesWindow.CreateNakedTextContrastShadow() : CreateLightHalo();
        }
        else
        {
            _labelEffect = null;
        }
        if (_tileHost is not null) _tileHost.Effect = _labelEffect;
        _chips.Effect = _labelEffect;
    }

    protected override void OnAppearanceRefreshed()
    {
        base.OnAppearanceRefreshed();
        ApplyTextBrushes();
    }

    protected override void PopulateContextMenu(ContextMenu menu)
    {
        var refresh = new MenuItem { Header = "刷新应用列表" };
        refresh.Click += (_, _) => RefreshRequested?.Invoke();
        var openFull = new MenuItem { Header = "打开完整总览卡" };
        openFull.Click += (_, _) => OpenFullCardRequested?.Invoke();
        menu.Opened += (_, _) => openFull.Visibility = _openFullButton.Visibility;
        menu.Items.Add(new Separator());
        menu.Items.Add(refresh);
        menu.Items.Add(openFull);
    }

    private void BuildChrome()
    {
        _chrome.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _chrome.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _chrome.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _chrome.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _search.Background = Brushes.Transparent;
        _search.BorderThickness = new Thickness(0);
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        _search.FontSize = 13;
        _search.Padding = new Thickness(0);
        AutomationProperties.SetName(_search, "搜索应用");
        InputMethod.SetPreferredImeState(_search, InputMethodState.On);
        _search.TextChanged += (_, _) =>
        {
            _searchPlaceholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _searchDebounce.Stop();
            _searchDebounce.Start();
        };
        _search.PreviewKeyDown += OnSearchKeyDown;
        _searchPlaceholder.VerticalAlignment = VerticalAlignment.Center;
        _searchPlaceholder.FontSize = 13;

        var glyph = new TextBlock
        {
            Text = "",
            FontFamily = new FontFamily(IconFont),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Opacity = 0.8
        };
        var field = new Grid();
        field.Children.Add(_searchPlaceholder);
        field.Children.Add(_search);
        var searchRow = new DockPanel();
        DockPanel.SetDock(glyph, System.Windows.Controls.Dock.Left);
        searchRow.Children.Add(glyph);
        searchRow.Children.Add(field);
        var capsule = new Border
        {
            Height = 32,
            MaxWidth = 300,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(13, 0, 14, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = searchRow,
            Tag = "Interactive",
            Cursor = Cursors.IBeam
        };
        capsule.MouseLeftButtonDown += (_, e) => { _search.Focus(); e.Handled = true; };
        _chrome.Children.Add(capsule);

        Grid.SetColumn(_openFullButton, 1);
        _chrome.Children.Add(_openFullButton);

        Grid.SetRow(_chipScroller, 1);
        Grid.SetColumnSpan(_chipScroller, 2);
        _chrome.Children.Add(_chipScroller);
    }

    private Button CreateGhostButton(string glyph, string name)
    {
        var button = new Button
        {
            Content = glyph,
            FontFamily = new FontFamily(IconFont),
            FontSize = 14,
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
            ToolTip = name,
            Template = CreateRoundTemplate(15)
        };
        button.SetBinding(ForegroundProperty, new Binding(nameof(WidgetTextBrush)) { Source = this });
        AutomationProperties.SetName(button, name);
        return button;
    }

    private void RenderChips()
    {
        _chips.Children.Clear();
        var categories = _catalog.Categories.ToDictionary(category => category.Key, StringComparer.Ordinal);
        var selected = _preferences.SelectedGroup ?? ResidentCatalog.AllKey;
        foreach (var chip in _catalog.Chips)
        {
            var isSelected = chip.Key == selected;
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock { Text = chip.Name, VerticalAlignment = VerticalAlignment.Center });
            label.Children.Add(new TextBlock
            {
                Text = chip.Count.ToString(System.Globalization.CultureInfo.CurrentCulture),
                FontSize = 11,
                Opacity = 0.7,
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            var button = new Button
            {
                Content = label,
                Height = 26,
                Padding = new Thickness(11, 0, 11, 0),
                Margin = new Thickness(0, 0, 6, 0),
                BorderThickness = new Thickness(0),
                FontSize = 13,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                Background = new SolidColorBrush(Color.FromArgb(isSelected ? (byte)0x4D : (byte)0x1A, 0xFF, 0xFF, 0xFF)),
                Template = CreateRoundTemplate(13),
                Tag = chip.Key
            };
            button.SetBinding(ForegroundProperty, new Binding(nameof(WidgetTextBrush)) { Source = this });
            AutomationProperties.SetName(button, chip.Name);
            AutomationProperties.SetItemStatus(button, isSelected ? "已选择" : string.Empty);
            if (categories.TryGetValue(chip.Key, out var chipCategory))
            {
                // Dropping an app on a category chip moves it there.
                button.AllowDrop = true;
                button.DragOver += (_, e) =>
                {
                    e.Effects = e.Data.GetData(DragFormat) is ResidentApp dragged && dragged.Category != chipCategory
                        ? DragDropEffects.Move
                        : DragDropEffects.None;
                    e.Handled = true;
                };
                button.Drop += (_, e) =>
                {
                    if (e.Data.GetData(DragFormat) is ResidentApp dragged && dragged.Category != chipCategory)
                    {
                        CategoryChangeRequested?.Invoke(dragged, chipCategory);
                    }
                    e.Handled = true;
                };
            }
            button.Click += (_, _) =>
            {
                _preferences.SelectedGroup = chip.Key == ResidentCatalog.AllKey ? null : chip.Key;
                if (_search.Text.Length > 0) _search.Clear();
                RenderChips();
                RenderTiles();
                SelectedChipChanged?.Invoke(_preferences.SelectedGroup);
            };
            _chips.Children.Add(button);
        }
    }

    private void RenderTiles()
    {
        if (!IsVisible)
        {
            return;
        }
        var query = _search.Text.Trim();
        var apps = query.Length > 0
            ? _catalog.Search(query, ReadOpenCounts?.Invoke(), SearchChoices?.PreferredPath(query))
            : _catalog.AppsFor(_preferences.SelectedGroup, _groups);

        ReleaseIcons();
        _iconLoad = new CancellationTokenSource();
        foreach (var app in apps)
        {
            _tiles.Children.Add(CreateTile(app));
        }
        _empty.Text = query.Length > 0 ? $"没有找到“{query}”" : "这里还没有应用";
        _empty.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _tileScroller.ScrollToTop();
        Dispatcher.BeginInvoke(LoadVisibleIcons, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Asks for icons only for tiles in view and one screen below. Windows keeps a large copy
    /// of every extracted icon in the process, so loading the whole list up front would hold
    /// tens of MB for tiles nobody has scrolled to.
    /// </summary>
    private void LoadVisibleIcons()
    {
        if (!IsVisible || _iconLoad is not { } load || load.IsCancellationRequested)
        {
            return;
        }
        var top = _tileScroller.VerticalOffset;
        var bottom = top + Math.Max(_tileScroller.ViewportHeight, 1) * 2;
        foreach (var tile in _tiles.Children.OfType<Button>())
        {
            if (tile.Tag is not TileInfo { Requested: false } info || !tile.IsLoaded)
            {
                continue;
            }
            var y = tile.TranslatePoint(new Point(0, 0), _tileHost).Y;
            if (y + tile.ActualHeight < top || y > bottom)
            {
                continue;
            }
            info.Requested = true;
            _ = LoadIconAsync(info, load.Token);
        }
    }

    private sealed class TileInfo(ResidentApp app, Image image)
    {
        public ResidentApp App { get; } = app;
        public Image Image { get; } = image;
        public bool Requested { get; set; }
    }

    private Button CreateTile(ResidentApp app)
    {
        var iconSize = _preferences.IconSize;
        var cellWidth = iconSize + _preferences.GapX + 14;
        var inset = _preferences.NormalizeIcons ? iconSize * (1 - IconNormalizationRules.ContentScale) / 2 : 0;
        // Normalised art fills ContentScale of the slot; the slot keeps the full size so rows align.
        var image = new Image
        {
            Width = iconSize - inset * 2,
            Height = iconSize - inset * 2,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var iconHost = new Grid { Width = iconSize, Height = iconSize };
        iconHost.Children.Add(image);

        var name = new TextBlock
        {
            Text = app.Name,
            FontSize = _preferences.LabelSize,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = _preferences.LabelMode == ResidentLabelMode.TwoLines ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MaxHeight = _preferences.LabelMode == ResidentLabelMode.TwoLines ? _preferences.LabelSize * 1.35 * 2 : double.PositiveInfinity,
            Width = cellWidth - 8,
            Margin = new Thickness(0, 6, 0, 0),
            Visibility = _preferences.LabelMode == ResidentLabelMode.Hidden ? Visibility.Collapsed : Visibility.Visible
        };
        name.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(WidgetTextBrush)) { Source = this });

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(iconHost);
        stack.Children.Add(name);
        var tile = new Button
        {
            Content = stack,
            Width = cellWidth,
            Margin = new Thickness(0, 0, 0, _preferences.GapY),
            Padding = new Thickness(4, 6, 4, 4),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ToolTip = app.Name,
            Template = CreateTileTemplate(),
            Tag = new TileInfo(app, image)
        };
        AutomationProperties.SetName(tile, app.Name);
        tile.Click += (_, _) => LaunchRequested?.Invoke(app.Entry);
        // Provide a menu for the first mouse or keyboard invocation, but only populate it on demand.
        tile.ContextMenu = _tileMenu;
        tile.ContextMenuOpening += OnTileMenuOpening;
        tile.PreviewMouseLeftButtonDown += (_, e) => _tilePress = e.GetPosition(this);
        tile.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _tilePress is not { } press)
            {
                return;
            }
            var delta = e.GetPosition(this) - press;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance * 2
                && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance * 2)
            {
                return;
            }
            _tilePress = null;
            // Drag onto a category chip to move the app there; a drop anywhere else does nothing.
            DragDrop.DoDragDrop(tile, new DataObject(DragFormat, app), DragDropEffects.Move);
        };
        tile.PreviewMouseLeftButtonUp += (_, _) => _tilePress = null;

        if (LauncherIconCache.TryGet(ResidentLauncherIcons.Key(app.Entry, _preferences.HighResolutionIcons, _preferences.NormalizeIcons), out var cached))
        {
            image.Source = cached;
            ((TileInfo)tile.Tag).Requested = true;
        }
        return tile;
    }

    private async Task LoadIconAsync(TileInfo info, CancellationToken token)
    {
        var icon = await ResidentLauncherIcons.LoadAsync(
            info.App.Entry, _preferences.HighResolutionIcons, _preferences.NormalizeIcons);
        if (token.IsCancellationRequested)
        {
            return;
        }
        if (icon is null)
        {
            // Ask again on the next scroll instead of leaving the tile blank for good.
            info.Requested = false;
            return;
        }
        info.Image.Source = icon;
    }

    private void OnTileMenuOpening(object sender, ContextMenuEventArgs args)
    {
        if (sender is not Button { Tag: TileInfo tile }) return;
        var app = tile.App;
        var menu = _tileMenu;
        menu.Items.Clear();
        var open = new MenuItem { Header = "打开" };
        open.Click += (_, _) => LaunchRequested?.Invoke(app.Entry);
        var admin = new MenuItem { Header = "以管理员身份运行" };
        admin.Click += (_, _) => RunAsAdministratorRequested?.Invoke(app.Entry);
        var locate = new MenuItem { Header = "打开文件所在位置" };
        locate.Click += (_, _) => LocateRequested?.Invoke(app.Entry);
        menu.Items.Add(open);
        menu.Items.Add(admin);
        menu.Items.Add(locate);
        menu.Items.Add(new Separator());
        var category = new MenuItem { Header = "更改类别" };
        foreach (var purpose in _catalog.Categories)
        {
            var choice = LauncherPanelWindow.CategoryMenuItem(purpose, purpose.Key == app.Category.Key);
            choice.Click += (_, _) => CategoryChangeRequested?.Invoke(app, purpose);
            category.Items.Add(choice);
        }
        category.Items.Add(new Separator());
        var reset = new MenuItem { Header = "恢复自动分类" };
        reset.Click += (_, _) => CategoryChangeRequested?.Invoke(app, null);
        category.Items.Add(reset);
        menu.Items.Add(category);
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _search.Clear();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (_searchDebounce.IsEnabled)
            {
                _searchDebounce.Stop();
                RenderTiles();
            }
            if (_tiles.Children.OfType<Button>().FirstOrDefault()?.Tag is TileInfo first)
                LaunchRequested?.Invoke(first.App.Entry);
            e.Handled = true;
        }
    }

    private void ApplyChromeMode(bool animate)
    {
        _chrome.Visibility = _preferences.ChromeMode == ResidentChromeMode.Hidden ? Visibility.Collapsed : Visibility.Visible;
        UpdateChromeVisibility(animate, force: true);
    }

    private void UpdateChromeVisibility() => UpdateChromeVisibility(animate: true, force: false);

    private void UpdateChromeVisibility(bool animate, bool force)
    {
        var show = _preferences.ChromeMode == ResidentChromeMode.Always
            || (_preferences.ChromeMode == ResidentChromeMode.OnHover
                && (IsMouseOver || IsKeyboardFocusWithin || _search.Text.Length > 0));
        if (show == _chromeShown && !force)
        {
            return;
        }
        _chromeShown = show;
        _chrome.IsHitTestVisible = show;
        var target = show ? 1d : 0d;
        if (animate && CardMotionAnimator.IsAnimationEnabled)
        {
            _chrome.BeginAnimation(OpacityProperty, new DoubleAnimation(target, ChromeFade)
            {
                EasingFunction = CardMotionAnimator.CreateEase()
            });
        }
        else
        {
            _chrome.BeginAnimation(OpacityProperty, null);
            _chrome.Opacity = target;
        }
    }

    private void ApplyTextBrushes()
    {
        _search.Foreground = WidgetTextBrush;
        _search.CaretBrush = WidgetTextBrush;
        _searchPlaceholder.Foreground = WidgetSecondaryTextBrush;
        _empty.Foreground = WidgetTextBrush;
    }

    private void ReleaseIcons()
    {
        _iconLoad?.Cancel();
        _iconLoad = null;
        _tileMenu.IsOpen = false;
        _tileMenu.Items.Clear();
        _tiles.Children.Clear();
    }

    private static Brush CreateBottomFade()
    {
        var fade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        fade.GradientStops.Add(new GradientStop(Colors.Black, 0));
        fade.GradientStops.Add(new GradientStop(Colors.Black, 0.94));
        fade.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        fade.Freeze();
        return fade;
    }

    private static System.Windows.Media.Effects.DropShadowEffect CreateLightHalo()
    {
        var effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Colors.White,
            Opacity = 0.75,
            BlurRadius = 8,
            ShadowDepth = 0
        };
        effect.Freeze();
        return effect;
    }

    private static ControlTemplate CreateRoundTemplate(double radius)
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "Frame");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetBinding(Border.BackgroundProperty, new Binding(nameof(Background)) { RelativeSource = RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new Binding(nameof(Padding)) { RelativeSource = RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(OpacityProperty, 0.85, "Frame"));
        template.Triggers.Add(hover);
        return template;
    }

    private static ControlTemplate CreateTileTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "Frame");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetBinding(Border.PaddingProperty, new Binding(nameof(Padding)) { RelativeSource = RelativeSource.TemplatedParent });
        border.SetValue(RenderTransformOriginProperty, new Point(0.5, 0.5));
        border.SetValue(RenderTransformProperty, new ScaleTransform(1, 1));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        border.AppendChild(presenter);
        template.VisualTree = border;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)), "Frame"));
        template.Triggers.Add(hover);
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)), "Frame"));
        template.Triggers.Add(focus);
        var pressed = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(RenderTransformProperty, new ScaleTransform(0.96, 0.96), "Frame"));
        template.Triggers.Add(pressed);
        return template;
    }
}
