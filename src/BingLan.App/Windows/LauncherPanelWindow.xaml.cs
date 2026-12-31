using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.TopBar;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.TopBar;

namespace BingLan.App.Windows;

internal sealed record LauncherPanelEntry(
    TopBarSearchCandidate Candidate,
    string Source,
    DockPinnedApp? Pinned = null,
    bool IsSavedFallback = false,
    string? StartMenuFolder = null,
    DateTimeOffset? LastAccessedLocal = null,
    string? IconSource = null,
    long? FileSizeBytes = null)
{
    internal string Key
    {
        get
        {
            var target = Pinned?.AppUserModelId is { Length: > 0 } id
                ? "aumid:" + id : Pinned?.TargetPath ?? Pinned?.ExecutablePath ?? Candidate.Path;
            return DockShortcuts.LaunchVariantKey(target, Pinned?.Arguments, Pinned?.WorkingDirectory);
        }
    }
}

internal sealed record LauncherPanelSnapshot(
    IReadOnlyList<LauncherPanelEntry> Entries,
    IReadOnlyList<LauncherPanelEntry> Favorites,
    bool EverythingEnabled,
    IReadOnlyList<LauncherPlace>? Places = null,
    IReadOnlyList<LauncherPanelEntry>? RecentEntries = null);

public partial class LauncherPanelWindow : Window
{
    // Native file checks cannot be cancelled. Limit the outstanding checks across
    // repeated panel sessions; consider a dedicated provider only if this proves insufficient.
    private static readonly SemaphoreSlim PathCheckGate = new(2, 2);
    private static readonly SemaphoreSlim IconGate = new(4, 4);
    private readonly Func<Task<LauncherPanelSnapshot>> _loadSnapshot;
    internal Func<Task<LauncherPanelSnapshot?>>? LoadGroupPreviewAsync { get; init; }
    private readonly Action<LauncherPanelEntry, bool, string> _openTarget;
    internal SearchChoiceHistory? SearchChoices { get; init; }
    private readonly Action<LauncherPanelEntry>? _runAsAdministrator;
    private readonly Func<IReadOnlyList<(Guid Id, string Title)>> _readFileBoxes;
    private readonly Func<Guid, string, Task<string>> _sendToFileBox;
    private readonly Func<LauncherPanelEntry, string>? _pinToDock;
    private readonly Func<LauncherPanelEntry, string>? _unpinFromDock;
    private readonly Func<IList<LauncherGroupState>> _readGroups;
    private readonly Func<IDictionary<string, LauncherAppCategory>>? _readCategoryOverrides;
    private readonly Action? _saveOrganizer;
    private readonly MonitorSnapshot _monitor;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _debounce;
    private readonly DockGlassSurface _glass;
    private readonly LauncherAppearanceState _appearance;
    private readonly LauncherPreferencesState _preferences;

    /// <summary>The icon size level the tile grid binds to.</summary>
    public IconSizeLevel IconSizeLevel { get; private set; }
    private readonly DesktopStyleState _style;
    private CancellationTokenSource? _searchCancellation;
    private Task _searchRowsReady = Task.CompletedTask;
    private LauncherPanelSnapshot? _snapshot;
    private EverythingSearchClient? _everything;
    private ContextMenu? _menu;
    private List<LauncherPanelEntry> _supplemental = [];
    private List<PanelRow> _unfilteredRows = [];
    private List<PanelRow> _rows = [];
    private LauncherMainTab _activeTab;
    private string? _category;
    private nint _handle;
    private int _searchVersion;
    private int _renderedSearchVersion = -1;
    private DispatcherOperation? _deactivateOperation;
    private bool _closed;
    private bool _closing;
    internal bool IsClosingOrClosed => _closing || _closed;
    private bool _dismissing;
    private bool _composing;
    private bool _openingTarget;
    private bool _pinningTarget;
    private bool _isPinned;
    private bool _modalDialogOpen;
    private bool _draggingOut;
    private bool _suppressNextClick;
    private bool _selectingApps;
    private PanelRow? _suggestedSearchResult;
    private System.Windows.Point? _dragStartPoint;
    private PanelRow? _dragRow;
    private PixelRect? _panelPixelBounds;
    private LauncherPanelBounds _fullBounds;
    private PixelRect _panelWorkArea;
    private MonitorSnapshot? _activeMonitor;
    private bool _hasWallpaperBackdrop;
    private bool _queryWasEmpty = true;
    private PanelFilter _filter = PanelFilter.Apps;
    private PanelFilter _browseFilter = PanelFilter.Apps;

    internal LauncherPanelWindow(
        Func<Task<LauncherPanelSnapshot>> loadSnapshot,
        Action<LauncherPanelEntry, bool, string> openTarget,
        Func<IReadOnlyList<(Guid Id, string Title)>> readFileBoxes,
        Func<Guid, string, Task<string>> sendToFileBox,
        nint previousForeground,
        MonitorSnapshot monitor,
        LauncherAppearanceState? appearance = null,
        DesktopStyleState? style = null,
        Func<LauncherPanelEntry, string>? pinToDock = null,
        Func<IList<LauncherGroupState>>? readGroups = null,
        Action? saveOrganizer = null,
        Func<IDictionary<string, LauncherAppCategory>>? readCategoryOverrides = null,
        LauncherPreferencesState? preferences = null,
        Func<LauncherPanelEntry, string>? unpinFromDock = null,
        LauncherMainTab? initialTab = null,
        Action<LauncherPanelEntry>? runAsAdministrator = null)
    {
        _loadSnapshot = loadSnapshot;
        _openTarget = openTarget;
        _runAsAdministrator = runAsAdministrator;
        _readFileBoxes = readFileBoxes;
        _sendToFileBox = sendToFileBox;
        _pinToDock = pinToDock;
        _unpinFromDock = unpinFromDock;
        _readGroups = readGroups ?? (() => Array.Empty<LauncherGroupState>());
        _saveOrganizer = saveOrganizer;
        _readCategoryOverrides = readCategoryOverrides;
        PreviousForeground = previousForeground;
        _monitor = monitor;
        _appearance = appearance ?? new LauncherAppearanceState();
        _preferences = preferences ?? new LauncherPreferencesState();
        _preferences.Normalize();
        IconSizeLevel = _preferences.IconSize;
        // Direct-jump hotkeys (e.g. LauncherFiles) open the requested tab without overwriting
        // LastTab so the regular launcher hotkey still returns to the user's own last tab.
        // A plain open starts on the tab the user picked as default, or the last one.
        _activeTab = initialTab ?? _preferences.ResolveStartTab();
        _filter = _browseFilter = FilterForTab(_activeTab);
        _style = style ?? new DesktopStyleState();
        InitializeComponent();
        Loaded += (_, _) =>
        {
            UpdateStashButton();
            if (ExecuteQuickAction is not null) SearchBox.ToolTip = UiText.Get("LauncherSearchHelp");
        };
        ManageCategoriesButton.Visibility = _saveOrganizer is not null && _readCategoryOverrides is not null
            ? Visibility.Visible : Visibility.Collapsed;
        Resources["LauncherIconSize"] = IconSizeRules.LauncherIcon(IconSizeLevel);
        _glass = new DockGlassSurface(this, PanelSurface, "FloatingGlassSurfaceBrush",
            "FloatingGlassBorderBrush", "FloatingGlassPanelBrush", fullTintOpacity: true);
        NewGroupButton.Visibility = saveOrganizer is null ? Visibility.Collapsed : Visibility.Visible;
        ApplyAppearance();
        UpdateMainTabButtons();
        InitializeStatusFadeTimer();
        AccessibilityThemeManager.HighContrastChanged += OnHighContrastChanged;
        _debounce = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = SearchAsync(); };
        InputMethod.SetPreferredImeState(SearchBox, InputMethodState.On);
        InputMethod.SetPreferredImeConversionMode(SearchBox, ImeConversionModeValues.Native);
        TextCompositionManager.AddPreviewTextInputStartHandler(SearchBox, (_, args) =>
        {
            if (args.TextComposition.CompositionText.Length > 0) SuspendForComposition();
        });
        TextCompositionManager.AddPreviewTextInputUpdateHandler(SearchBox, (_, args) =>
        {
            if (args.TextComposition.CompositionText.Length > 0) SuspendForComposition();
            else ResumeAfterComposition();
        });
        SearchBox.PreviewTextInput += (_, _) => ResumeAfterComposition();
        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            var style = (long)NativeMethods.GetWindowLongPtr(_handle, NativeMethods.GwlExStyle);
            NativeMethods.SetWindowLongPtr(_handle, NativeMethods.GwlExStyle, (nint)(style | NativeMethods.WsExToolWindow));
            if (HwndSource.FromHwnd(_handle) is { } source) _everything = new EverythingSearchClient(source);
            PositionPanel();
        };
        Loaded += OnPanelLoaded;
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(PositionPanel);
        Closing += (_, _) => _closing = true;
        Closed += (_, _) =>
        {
            AccessibilityThemeManager.HighContrastChanged -= OnHighContrastChanged;
            _closed = true;
            _deactivateOperation?.Abort();
            _deactivateOperation = null;
            _debounce.Stop();
            _statusFade?.Stop();
            PanelContentGrid.BeginAnimation(OpacityProperty, null);
            if (PanelContentGrid.RenderTransform is TranslateTransform rise)
            {
                rise.BeginAnimation(TranslateTransform.YProperty, null);
            }
            PanelContentGrid.RenderTransform = Transform.Identity;
            if (IsKeyboardFocusWithin)
            {
                Keyboard.ClearFocus();
            }
            _lifetime.Cancel();
            _searchCancellation?.Cancel();
            _searchCancellation?.Dispose();
            _searchCancellation = null;
            CancelDirectoryLoad();
            _menu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
            _menu = null;
            _everything?.Dispose();
            _everything = null;
            _glass.Dispose();
            _lifetime.Dispose();
            WallpaperBackdropImage.Source = null;
            ResultsList.ItemsSource = null;
            PurposeList.ItemsSource = null;
            FileTypeList.ItemsSource = null;
            FilePlacesNavList.ItemsSource = null;
            CategoriesList.ItemsSource = null;
            _snapshot = null;
            _rows = [];
            _unfilteredRows = [];
            _supplemental = [];
            _dragRow = null;
            _groupEntries.Clear();
            _folderStack.Clear();
        };
    }

    private void OnHighContrastChanged(object? sender, EventArgs e) => ApplyAppearance();

    internal void ApplyAppearance()
    {
        PanelSurface.CornerRadius = new CornerRadius(_appearance.FollowCardLook
            ? LauncherAppearanceState.DefaultCornerRadius : _appearance.CornerRadius);
        var (glass, readability) = _appearance.ResolveReadableGlass(_style);
        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var clearMode = _appearance.UseClearGlass && !highContrast;
        var effectiveDarkInk = clearMode ? ResolveClearModeDarkInk(readability.DarkInk) : readability.DarkInk;
        System.Windows.Media.Effects.DropShadowEffect? shadow = null;
        if (clearMode)
        {
            shadow = effectiveDarkInk
                ? new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.White,
                    Opacity = 0.85d,
                    BlurRadius = 7d,
                    ShadowDepth = 0d
                }
                : new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    Opacity = 0.65d,
                    BlurRadius = 8d,
                    ShadowDepth = 1d,
                    Direction = 270d
                };
            shadow.Freeze();
        }
        var resources = Resources;
        resources.BeginInit();
        try
        {
            FloatingGlassPalette.Apply(resources, glass, highContrast, launcher: true, darkInk: effectiveDarkInk,
                clearGlass: clearMode);
            resources["LauncherLabelPlateBrush"] = Brushes.Transparent;
            resources["LauncherTextShadowEffect"] = shadow;
        }
        finally
        {
            resources.EndInit();
        }
        _glass.SetClearMode(_appearance.UseClearGlass || _hasWallpaperBackdrop);
        ApplyWallpaperTint(glass, clearMode);
        MaterialButton.Content = UiText.Get(_appearance.UseClearGlass ? "PanelClear" : "PanelFrost");
        MaterialButton.ToolTip = UiText.Get(_appearance.UseClearGlass ? "PanelToFrost" : "PanelToClear");
    }

    private void ApplyWallpaperTint(DockGlass glass, bool clearMode)
    {
        if (WallpaperBackdropHost is null) return;
        var active = _preferences.BackdropMode == LauncherBackdropMode.WallpaperCanvas && _hasWallpaperBackdrop;
        WallpaperBackdropHost.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active) return;

        if (clearMode)
        {
            WallpaperBackdropImage.Effect = null;
            var baseTint = (Color)ColorConverter.ConvertFromString(glass.Surface);
            var tint = new SolidColorBrush(Color.FromArgb(40, baseTint.R, baseTint.G, baseTint.B));
            tint.Freeze();
            WallpaperTintOverlay.Background = tint;
        }
        else
        {
            var blur = new System.Windows.Media.Effects.BlurEffect
            {
                Radius = 18d,
                KernelType = System.Windows.Media.Effects.KernelType.Gaussian,
                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
            };
            blur.Freeze();
            WallpaperBackdropImage.Effect = blur;
            var baseTint = (Color)ColorConverter.ConvertFromString(glass.Surface);
            var tint = new SolidColorBrush(Color.FromArgb(Math.Max((byte)145, baseTint.A), baseTint.R, baseTint.G, baseTint.B));
            tint.Freeze();
            WallpaperTintOverlay.Background = tint;
        }
    }

    private async Task LoadWallpaperBackdropAsync()
    {
        if (_closed || _preferences.BackdropMode != LauncherBackdropMode.WallpaperCanvas
            || _activeMonitor is not { } monitor || _panelPixelBounds is not { } panelBounds)
        {
            return;
        }
        try
        {
            var cropped = await LauncherDesktopBackdropService.TryLoadWallpaperCropAsync(
                monitor.Bounds, panelBounds, _lifetime.Token);
            if (_closed || _dismissing || cropped is null || _panelPixelBounds != panelBounds) return;
            WallpaperBackdropImage.Source = cropped;
            _hasWallpaperBackdrop = true;
            ApplyAppearance();
        }
        catch (OperationCanceledException) { }
    }

    private bool ResolveClearModeDarkInk(bool fallbackDarkInk)
    {
        if (!_appearance.FollowCardLook)
        {
            return fallbackDarkInk;
        }
        return _style.TextInk switch
        {
            TextInk.White => false,
            TextInk.Dark => true,
            TextInk.Custom => ColorContrastRules.RelativeLuminance(
                ColorContrastRules.ParseHex(WidgetAppearanceRules.CoerceTextColor(_style.CustomTextColor))) <= 0.45d,
            _ => fallbackDarkInk
        };
    }

    internal void RefreshRecentPreference()
    {
        if (_closed || _dismissing) return;
        _ = ReloadSnapshotAfterPreferenceChangeAsync();
    }

    internal void RefreshAppVisibilityPreferences()
    {
        if (_closed || _dismissing || _snapshot is null) return;
        Render(_unfilteredRows, preserveSelection: true);
    }

    private async Task ReloadSnapshotAfterPreferenceChangeAsync()
    {
        try
        {
            if (_preferences.ShowRecentFiles && (_snapshot?.RecentEntries is null or { Count: 0 }))
            {
                var snapshot = await _loadSnapshot();
                if (_closed || _dismissing) return;
                _snapshot = snapshot;
                await SearchAsync(preserveView: true);
            }
            else if (_snapshot is not null)
            {
                await SearchAsync(preserveView: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    private void OnMaterialClick(object sender, RoutedEventArgs args)
    {
        _appearance.UseClearGlass = !_appearance.UseClearGlass;
        ApplyAppearance();
        _saveOrganizer?.Invoke();
    }

    private void OnPinPanelClick(object sender, RoutedEventArgs args)
    {
        _isPinned = !_isPinned;
        Topmost = _isPinned;
        UpdatePinPanelButton();
        SetStatusText(_isPinned
            ? "已固定并置顶：切到其他软件不会关闭，可拖动顶部空白处移到屏幕一侧（双击归位）"
            : "已取消固定：切到其他软件时自动收起");
    }

    private void UpdatePinPanelButton()
    {
        if (PinPanelButton is null) return;
        PinPanelButton.Content = _isPinned ? "\uE840" : "\uE718";
        PinPanelButton.Tag = _isPinned ? "Selected" : null;
        PinPanelButton.Background = _isPinned
            ? (Brush)FindResource("FloatingGlassSelectedBrush")
            : (Brush)FindResource("FloatingGlassControlBrush");
        PinPanelButton.BorderBrush = _isPinned
            ? (Brush)FindResource("FloatingGlassFocusBrush")
            : (Brush)FindResource("FloatingGlassControlBorderBrush");
        PinPanelButton.ToolTip = UiText.Get(_isPinned ? "PanelUnpinTip" : "PanelPinTip");
        System.Windows.Automation.AutomationProperties.SetName(
            PinPanelButton, UiText.Get(_isPinned ? "PanelUnpin" : "PanelPin"));
    }

    internal nint PreviousForeground { get; }
    internal bool DismissedOnDeactivation { get; private set; }
    internal bool LaunchedTarget { get; private set; }
    internal IReadOnlyList<LauncherPanelEntry> VisibleEntries => ResultsList.Items.OfType<PanelRow>().Select(row => row.Entry).ToArray();

    // Isolated preview only. Measure the first laid-out, hit-testable item separately
    // from the catalog task. Never record a query, title, path or group name.
    private long? _qaRequest;
    private bool _qaItemReady;
    private bool _qaCatalogReady;

    internal void TraceQaOpening(long requestedAt)
    {
        _qaRequest = requestedAt;
        ContentRendered += FirstRender;
        SearchBox.GotKeyboardFocus += FirstFocus;
        void FirstRender(object? sender, EventArgs args)
        {
            ContentRendered -= FirstRender;
            TraceQaStep("content-rendered");
        }
        void FirstFocus(object sender, KeyboardFocusChangedEventArgs args)
        {
            SearchBox.GotKeyboardFocus -= FirstFocus;
            TraceQaStep("input-focus");
        }
    }

    private void TraceQaStep(string step)
    {
        if (_qaRequest is { } started)
            StartupLog.Write($"Launcher.Open {started} {step} ms={System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}");
    }

    internal void Dismiss(bool restoreForeground = false)
    {
        // Focus and visibility changes leave the input message before ending an IME text store.
        Dispatcher.BeginInvoke(() => ClosePanel(restoreForeground), DispatcherPriority.Input);
    }

    private void ClosePanel(bool restoreForeground)
    {
        if (_closed || _dismissing) return;
        _dismissing = true;
        _isPinned = false;
        Topmost = false;
        _debounce.Stop();
        CancelSearch();
        CancelDirectoryLoad();
        IsHitTestVisible = false;
        var ownsForeground = DockNativeMethods.GetForegroundWindow() == _handle;
        Close();
        if (restoreForeground && ownsForeground && PreviousForeground != 0 && PreviousForeground != _handle
            && DockNativeMethods.IsWindow(PreviousForeground))
            _ = DockNativeMethods.SetForegroundWindow(PreviousForeground);
    }

    // Transient notices (copied, pinned, ...) clear themselves; load errors and progress stay.
    private DispatcherTimer? _statusFade;

    private void InitializeStatusFadeTimer()
    {
        _statusFade = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(4) };
        _statusFade.Tick += (_, _) =>
        {
            _statusFade.Stop();
            if (!_closed && !IsPersistentStatus(StatusText.Text)) StatusText.Text = string.Empty;
        };
    }

    internal void SetStatusText(string text)
    {
        StatusText.Text = text;
        if (_statusFade is null) return;
        _statusFade.Stop();
        if (!_closed && !string.IsNullOrEmpty(text) && !IsPersistentStatus(text))
        {
            _statusFade.Start();
        }
    }

    private static bool IsPersistentStatus(string text) =>
        text.StartsWith("正在", StringComparison.Ordinal) || text.Contains("无法", StringComparison.Ordinal)
        || text.Contains("失败", StringComparison.Ordinal) || text.Contains("没有", StringComparison.Ordinal)
        || text.Contains("不可用", StringComparison.Ordinal) || text.Contains("未响应", StringComparison.Ordinal)
        || text.Contains("索引", StringComparison.Ordinal) || text.Contains("未找到", StringComparison.Ordinal);

    // 160 ms fade and 6 px rise of the content on open; skipped when system or app motion is off.
    // Only the content moves: the glass backdrop reads PanelSurface's opacity and bounds when it
    // updates, so animating the surface itself would leave the glass stuck at a mid-animation value.
    private void PlayOpenAnimation()
    {
        if (!CardMotionAnimator.IsAnimationEnabled) return;
        var rise = new TranslateTransform(0d, 6d);
        PanelContentGrid.RenderTransform = rise;
        var duration = TimeSpan.FromMilliseconds(160);
        var ease = CardMotionAnimator.CreateEase();
        PanelContentGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0d, 1d, duration) { EasingFunction = ease });
        var up = new DoubleAnimation(6d, 0d, duration) { EasingFunction = ease };
        up.Completed += (_, _) => PanelContentGrid.RenderTransform = Transform.Identity;
        rise.BeginAnimation(TranslateTransform.YProperty, up);
    }

    private async void OnPanelLoaded(object sender, RoutedEventArgs args)
    {
        PositionPanel();
        PlayOpenAnimation();
        Activate();
        SearchBox.Focus();
        if (DockNativeMethods.GetForegroundWindow() != _handle)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed) return;
                _ = DockNativeMethods.SetForegroundWindow(_handle);
                Activate();
                SearchBox.Focus();
                // Keep the panel visible if Windows denies foreground activation so the user
                // can click to focus it or click the launcher trigger again to dismiss it.
            }, DispatcherPriority.Input);
        }
        if (_closed) return;
        SetStatusText("正在载入项目…");
        var loadStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var full = _loadSnapshot();
            if (!full.IsCompleted && IsAtGroups && LoadGroupPreviewAsync is { } preview)
            {
                _ = ShowSavedGroupsAsync(preview, full, _searchVersion);
            }
            var snapshot = await full;
            if (_closed || _dismissing || _snapshot is not null) return;
            _snapshot = snapshot;
            if (_composing) SetStatusText("");
            else await SearchAsync(preserveView: IsAtGroups && _renderedSearchVersion == _searchVersion);
            BingLan.App.Services.UiDiagnostics.RecordSpan("总览卡 打开到显示内容",
                System.Diagnostics.Stopwatch.GetElapsedTime(loadStarted).TotalMilliseconds);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            if (!_closed) SetStatusText("暂时无法载入项目，请关闭后重试");
        }
    }

    private async Task ShowSavedGroupsAsync(Func<Task<LauncherPanelSnapshot?>> load,
        Task<LauncherPanelSnapshot> full, int version)
    {
        try
        {
            var preview = await load();
            if (preview is null || full.IsCompleted || _snapshot is not null || _closed || _dismissing
                || _composing || !IsAtGroups || _searchVersion != version) return;
            await SearchAsync(groupPreview: preview);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // The normal catalog is still loading independently.
            System.Diagnostics.Debug.WriteLine($"总览卡分组预载失败：{exception.GetType().Name}");
        }
    }

    private void PositionPanel()
    {
        if (_closed || _handle == 0) return;
        var monitors = MonitorCatalog.GetAll();
        var current = ResolvePanelMonitor(monitors, _monitor,
            _activeMonitor is null ? 0 : DockNativeMethods.MonitorFromWindow(_handle, DockNativeMethods.MonitorDefaultToNearest));
        var monitorWork = MonitorCatalog.TryGetWorkingArea(current.MonitorHandle) ?? current.WorkingArea;
        var work = TaskbarEdgeGuard.AvoidNativeTaskbar(monitorWork, current.Bounds);
        var bounds = LauncherLayoutRules.ComputeBounds(work.Left, work.Top, work.Width, work.Height, current.Dpi);
        _activeMonitor = current;
        _fullBounds = bounds;
        _panelWorkArea = work;
        Width = bounds.DipWidth;
        BrowseNavigation.Width = bounds.NavigationDipWidth;
        ArrangeHeader(bounds.DipWidth);
        PanelContentGrid.Margin = bounds.DipWidth < LauncherLayoutRules.CompactMarginWidth
            ? new Thickness(16, 14, 16, 14)
            : new Thickness(26, 20, 26, 18);
        ApplyPanelHeight(center: true);
    }

    private void ArrangeHeader(double width)
    {
        var rows = LauncherLayoutRules.HeaderRows(width);
        if (Grid.GetRow(MainTabs) == rows - 1) return;
        var stackTabs = rows > 1;
        Grid.SetRow(MainTabs, rows - 1);
        Grid.SetColumn(MainTabs, stackTabs ? 0 : 1);
        Grid.SetColumnSpan(MainTabs, stackTabs ? HeaderPanel.ColumnDefinitions.Count : 1);
        MainTabs.Margin = stackTabs ? new Thickness(0, 8, 0, 0) : new Thickness(10, 0, 0, 0);

        // On a narrow portrait screen keep all commands and give the query its own row.
        var split = rows == 3;
        Grid.SetRow(SearchField, split ? 1 : 0);
        Grid.SetColumnSpan(SearchField, split ? HeaderPanel.ColumnDefinitions.Count : 1);
        SearchField.Margin = split ? new Thickness(0, 8, 0, 0) : default;
        Grid.SetColumn(StashButton, split ? 0 : 2);
        Grid.SetColumnSpan(StashButton, split ? 3 : 1);
        StashButton.Margin = split ? default : new Thickness(8, 0, 0, 0);
        foreach (Button tab in MainTabStrip.Children)
        {
            if (split) tab.Padding = new Thickness(6, 0, 6, 0);
            else tab.ClearValue(Control.PaddingProperty);
        }
    }

    private void ApplyPanelHeight(bool center = false, bool keepTop = false)
    {
        if (_handle == 0 || _closed || _dismissing || _activeMonitor is not { } monitor) return;
        var bounds = _fullBounds;
        var height = QuickActionButton.Visibility == Visibility.Visible
            ? Math.Min(bounds.DipHeight, LauncherLayoutRules.ToolbarHeight(bounds.DipWidth))
            : IsPinnedPage
                ? LauncherLayoutRules.PinnedHeight(bounds.DipWidth, bounds.DipHeight,
                    _snapshot is null ? _preferences.FavoriteKeys.Count : _rows.Count, IconSizeLevel)
                : bounds.DipHeight;
        // WPF may round a half-pixel differently from SetWindowPos. Use a single
        // physical size for both, and don't resize on a same-row reorder.
        var scale = Math.Max(1d, monitor.Dpi / 96d);
        var pixelHeight = Math.Clamp((int)Math.Round(height * scale), 1, bounds.PixelHeight);
        if (!center && _panelPixelBounds?.Height == pixelHeight) return;
        height = pixelHeight / scale;
        var left = bounds.PixelLeft;
        var top = bounds.PixelTop + (bounds.PixelHeight - pixelHeight) / 2;
        if (!center && _panelPixelBounds is { } previous)
        {
            // Keep the user's horizontal position and vertical center after a manual move.
            left = previous.Left;
            top = Math.Clamp(keepTop ? previous.Top : previous.Top + (previous.Height - pixelHeight) / 2,
                _panelWorkArea.Top, Math.Max(_panelWorkArea.Top, _panelWorkArea.Bottom - pixelHeight));
        }
        Height = height;
        var radius = PanelSurface.CornerRadius.TopLeft;
        WallpaperBackdropClip.Rect = new Rect(0, 0, Math.Max(0, bounds.DipWidth - 2), Math.Max(0, height - 2));
        WallpaperBackdropClip.RadiusX = radius;
        WallpaperBackdropClip.RadiusY = radius;
        _panelPixelBounds = new PixelRect(left, top, left + bounds.PixelWidth, top + pixelHeight);
        NativeMethods.SetWindowPos(_handle, 0, left, top, bounds.PixelWidth, pixelHeight,
            NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        if (_preferences.BackdropMode == LauncherBackdropMode.WallpaperCanvas)
        {
            _ = LoadWallpaperBackdropAsync();
        }
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs args)
    {
        if (SearchPlaceholder is null || _debounce is null) return;
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var empty = string.IsNullOrWhiteSpace(SearchBox.Text);
        if (empty != _queryWasEmpty)
        {
            _queryWasEmpty = empty;
            _filter = empty ? _browseFilter : PanelFilter.All;
            ResetSearchScope();
        }
        if (GroupEditor.Visibility == Visibility.Visible) EndGroupEditing(focusSearch: false);
        if (GroupDeleteConfirm.Visibility == Visibility.Visible) CancelGroupDelete(focusSearch: false);
        CancelSearch();
        if (_snapshot is null && _renderedSearchVersion >= 0)
        {
            // Saved group rows must never become stale search matches while the full catalog loads.
            _renderedSearchVersion = -1;
            _unfilteredRows = [];
            _rows = [];
            ResultsList.ItemsSource = null;
        }
        _supplemental = [];
        _debounce.Stop();
        if (UpdateQuickAction()) return;
        if (!_composing) _debounce.Start();
        UpdateFilters();
    }

    private void SuspendForComposition()
    {
        _composing = true;
        UpdateQuickAction();
        _debounce.Stop();
        CancelSearch();
    }

    private void ResumeAfterComposition()
    {
        if (!_composing) return;
        _composing = false;
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed || _composing || _searchCancellation is not null || _renderedSearchVersion == _searchVersion) return;
            _debounce.Stop();
            if (_snapshot is not null && _renderedSearchVersion < 0) _ = SearchAsync();
            else _debounce.Start();
        }, DispatcherPriority.Input);
    }

    private void CancelSearch()
    {
        ++_searchVersion;
        StopSearchWork();
    }

    private void StopSearchWork()
    {
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchCancellation = null;
    }

    private async Task SearchAsync(bool preserveView = false, LauncherPanelSnapshot? groupPreview = null)
    {
        if (_closed || _dismissing || _composing) return;
        if (UpdateQuickAction()) { CancelSearch(); return; }
        if ((groupPreview ?? _snapshot) is not { } snapshot) return;
        snapshot = IncludeGroupEntries(snapshot);
        // Completing the same group view must not invalidate an Enter already queued
        // for a saved target. Text changes and IME composition still advance the version.
        if (preserveView && IsAtGroups && _renderedSearchVersion == _searchVersion) StopSearchWork();
        else CancelSearch();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _searchCancellation = cancellation;
        var token = cancellation.Token;
        var version = _searchVersion;
        var rowsReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _searchRowsReady = rowsReady.Task;
        var query = SearchBox.Text.Trim();
        var filter = _queryWasEmpty ? PanelFilter.All : _filter;
        var supplemental = _supplemental;
        var includeRecent = _preferences.ShowRecentFiles;
        var favoriteMode = _preferences.FavoriteMode;
        var independentFavorites = _preferences.FavoriteKeys.ToHashSet(StringComparer.Ordinal);
        var preferredPath = SearchChoices?.PreferredPath(query);
        var openCounts = _preferences.OpenCounts.Count > 0
            ? new Dictionary<string, int>(_preferences.OpenCounts, StringComparer.OrdinalIgnoreCase)
            : null;
        var canManageGroups = _saveOrganizer is not null;
        var groupApps = GroupApplicationKeys(_readGroups());
        try
        {
            var results = await Task.Run(() => BuildRows(
                snapshot, supplemental, query, filter, includeRecent, favoriteMode, independentFavorites, canManageGroups, groupApps, openCounts, preferredPath), token);
            if (!IsCurrent(version, token)) return;
            if (groupPreview is not null && (_snapshot is not null || !IsAtGroups || _composing || _dismissing)) return;
            Render(results, preserveSelection: preserveView);
            _renderedSearchVersion = version;
            if (groupPreview is null && _qaRequest is not null && !_qaCatalogReady)
            {
                _qaCatalogReady = true;
                TraceQaStep("catalog-rows");
            }
            UpdateFilters();
            rowsReady.TrySetResult();
            if (query.Length == 0 || filter is PanelFilter.Apps or PanelFilter.Groups) return;
            SetStatusText("正在补充本机搜索结果…");
            var raw = new List<LauncherPanelEntry>();
            var everythingStatus = EverythingSearchStatus.NotRunning;
            var everythingWindowPresent = false;
            var usedEverything = false;
            var windowsIndexAvailable = false;

            if (snapshot.EverythingEnabled && _everything is { } everything)
            {
                var found = await everything.SearchAsync(query, token);
                if (!IsCurrent(version, token)) return;
                everythingStatus = found.Status;
                everythingWindowPresent = found.Status != EverythingSearchStatus.NotRunning;
                if (found.Available)
                {
                    usedEverything = true;
                    raw.AddRange(found.Candidates.Select(candidate => new LauncherPanelEntry(candidate, "Everything")));
                }
            }
            else if (!snapshot.EverythingEnabled)
            {
                everythingWindowPresent = EverythingSearchClient.IsServerWindowPresent();
            }

            if (!usedEverything)
            {
                var indexed = await WindowsIndexSearchClient.SearchAsync(query, token);
                if (!IsCurrent(version, token)) return;
                windowsIndexAvailable = indexed.Available;
                if (indexed.Available)
                {
                    raw.AddRange(indexed.Candidates.Select(candidate => new LauncherPanelEntry(candidate, "Windows 索引")));
                }
            }

            var present = await LauncherSupplementalNormalizer.KeepExistingAsync(raw, static entry => entry.Candidate.Path, token);
            if (!IsCurrent(version, token)) return;
            var extra = await Task.Run(() => LauncherSupplementalNormalizer.Normalize(present), token);
            if (!IsCurrent(version, token)) return;
            _supplemental = extra;
            results = await Task.Run(() => BuildRows(
                snapshot, extra, query, filter, includeRecent, favoriteMode, independentFavorites, canManageGroups, groupApps, openCounts, preferredPath), token);
            if (!IsCurrent(version, token)) return;
            Render(results, preserveSelection: true);
            var diagnostics = new LocalFileSearchDiagnostics(
                snapshot.EverythingEnabled,
                everythingStatus,
                everythingWindowPresent,
                windowsIndexAvailable,
                usedEverything);
            if (LocalFileSearchRules.FormatLauncherStatusHint(_rows.Count, diagnostics) is { } statusHint)
            {
                SetStatusText(statusHint);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Runtime.InteropServices.COMException)
        {
            if (IsCurrent(version, token)) SetStatusText("本机搜索暂不可用，可继续使用已有项目");
        }
        finally { rowsReady.TrySetResult(); }
    }

    private bool IsCurrent(int version, CancellationToken token) => !_closed && !token.IsCancellationRequested && version == _searchVersion;

    private static List<PanelRow> BuildRows(
        LauncherPanelSnapshot snapshot,
        IReadOnlyList<LauncherPanelEntry> supplemental,
        string query,
        PanelFilter filter,
        bool includeRecent,
        LauncherFavoriteMode favoriteMode,
        IReadOnlySet<string> independentFavorites,
        bool canManageGroups,
        IReadOnlySet<string> groupApps,
        IReadOnlyDictionary<string, int>? openCounts = null,
        string? preferredPath = null)
    {
        var favoriteKeys = snapshot.Favorites.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        var dockKeys = snapshot.Favorites
            .Where(entry => entry.Pinned is not null)
            .Select(entry => DockPinRules.IdentityKey(entry.Pinned!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var recent = includeRecent ? snapshot.RecentEntries ?? [] : [];
        var all = GroupEntries(snapshot.Favorites.Concat(snapshot.Entries).Concat(recent).Concat(supplemental), groupApps)
            .Select(group =>
            {
                var primary = (group.Count > 1
                        ? group.FirstOrDefault(entry => !entry.IsSavedFallback && entry.Pinned is not null && IsExistingLauncherEntry(entry))
                        : null)
                    ?? group.FirstOrDefault(entry => !entry.IsSavedFallback && entry.Pinned is not null)
                    ?? group.FirstOrDefault(entry => !entry.IsSavedFallback && entry.Source != "最近使用")
                    ?? group.FirstOrDefault(entry => !entry.IsSavedFallback)
                    ?? group[0];
                var sources = primary.IsSavedFallback ? group : group.Where(entry => !entry.IsSavedFallback);
                var folder = group.Select(entry => entry.StartMenuFolder).FirstOrDefault(name => !string.IsNullOrEmpty(name));
                var lastAccessed = group.Select(entry => entry.LastAccessedLocal).Where(t => t.HasValue).Max();
                var fileSize = group.Select(entry => entry.FileSizeBytes).FirstOrDefault(s => s.HasValue);
                var merged = primary;
                if (lastAccessed.HasValue && merged.LastAccessedLocal is null)
                {
                    merged = merged with { LastAccessedLocal = lastAccessed };
                }
                if (fileSize.HasValue && merged.FileSizeBytes is null)
                {
                    merged = merged with { FileSizeBytes = fileSize };
                }
                var preferredName = LauncherIdentityRules.PreferDisplayName(
                    merged.Candidate.DisplayName,
                    merged.Pinned?.ExecutablePath,
                    group.Where(entry => entry.IconSource is not null).Select(entry => entry.Candidate.DisplayName));
                if (!string.Equals(preferredName, merged.Candidate.DisplayName, StringComparison.Ordinal))
                {
                    merged = merged with { Candidate = merged.Candidate with { DisplayName = preferredName } };
                }
                if (merged.IconSource is null
                    && string.IsNullOrWhiteSpace(merged.Pinned?.IconFile)
                    && string.IsNullOrWhiteSpace(merged.Pinned?.AppUserModelId))
                {
                    var shortcutIcon = group.Select(entry => entry.IconSource)
                        .FirstOrDefault(path => !string.IsNullOrEmpty(path));
                    if (shortcutIcon is not null)
                    {
                        merged = merged with { IconSource = shortcutIcon };
                    }
                }
                // Key normalizes the launch path, arguments and working directory on each read.
                var keys = group.Count == 1
                    ? [primary.Key]
                    : group.Select(entry => entry.Key).Prepend(primary.Key).Distinct(StringComparer.Ordinal).ToArray();
                var isDockPinned = favoriteKeys.Overlaps(keys)
                    || group.Any(entry => entry.Pinned is { } pin && dockKeys.Contains(DockPinRules.IdentityKey(pin)));
                var isFavorite = favoriteMode switch
                {
                    LauncherFavoriteMode.FollowDock => isDockPinned,
                    LauncherFavoriteMode.Independent => keys.Any(independentFavorites.Contains),
                    _ => false
                };
                var canToggleFavorite = favoriteMode == LauncherFavoriteMode.Independent && canManageGroups;
                return new PanelRow(merged, isFavorite, isDockPinned,
                    sources.Select(entry => entry.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    folder, keys, canToggleFavorite, canManageGroups);
            })
            .Where(row => MatchesFilter(row.Entry, filter)).ToArray();
        if (query.Length == 0)
        {
            return all.OrderByDescending(row => row.IsFavorite)
                .ThenBy(row => row.IsFavorite ? string.Empty : row.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        return TopBarSearchRules.SearchRows(all, static row => row.Entry.Candidate, query,
            openCounts: openCounts, preferredPath: preferredPath);
    }

    internal static HashSet<string> GroupApplicationKeys(IEnumerable<LauncherGroupState> groups) =>
        groups.SelectMany(group => group.Members).Where(member => member.FallbackPin?.ExecutablePath is not null)
            .Select(member => member.Key).ToHashSet(StringComparer.Ordinal);

    internal static IEnumerable<IReadOnlyList<LauncherPanelEntry>> GroupEntries(
        IEnumerable<LauncherPanelEntry> entries, IReadOnlySet<string> groupApps)
    {
        foreach (var group in LauncherIdentityRules.Group(entries, IdentityOf))
        {
            if (group.Count == 1 || groupApps.Count == 0 || !group.Any(entry => groupApps.Contains(entry.Key)))
            {
                yield return group;
                continue;
            }

            // Keep each chosen launch target, including its working directory. Unselected
            // aliases still share one tile, and origin flags alone do not create a new tile.
            var chosen = group.Where(entry => groupApps.Contains(entry.Key)).Select(LaunchKey).ToHashSet(StringComparer.Ordinal);
            foreach (var variant in group.GroupBy(entry =>
                     {
                         var key = LaunchKey(entry);
                         return chosen.Contains(key) ? key : null;
                     }, StringComparer.Ordinal))
            {
                yield return variant.ToArray();
            }
        }

        static string LaunchKey(LauncherPanelEntry entry) => GroupLaunchKey(entry.Pinned) ?? entry.Key;
    }

    private static string? GroupLaunchKey(DockPinnedApp? pin)
    {
        if (pin?.ExecutablePath is not { } path) return null;
        var arguments = LauncherIdentityRules.StripBenignArguments(pin.Arguments, path);
        return LauncherIdentityRules.TryGetSquirrelAliasKey(path, arguments, pin.WorkingDirectory)
            ?? DockShortcuts.LaunchVariantKey(path, arguments, pin.WorkingDirectory);
    }

    internal static LauncherIdentityInput IdentityOf(LauncherPanelEntry entry) =>
        new(entry.Pinned?.ExecutablePath, entry.Pinned?.AppUserModelId, entry.Pinned?.TargetPath,
            entry.Candidate.Path, entry.Pinned?.Arguments, entry.Candidate.DisplayName);

    private static bool IsExistingLauncherEntry(LauncherPanelEntry entry)
    {
        if (entry.Pinned is not { } pin)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(pin.ExecutablePath))
        {
            return File.Exists(pin.ExecutablePath);
        }

        if (!string.IsNullOrWhiteSpace(pin.TargetPath))
        {
            return FileMappingService.IsShellEntry(pin.TargetPath)
                || File.Exists(pin.TargetPath)
                || Directory.Exists(pin.TargetPath);
        }

        return !string.IsNullOrWhiteSpace(pin.AppUserModelId);
    }

    private static bool MatchesFilter(LauncherPanelEntry entry, PanelFilter filter) =>
        filter is PanelFilter.All or PanelFilter.Groups
        || (entry.Candidate.Kind == TopBarSearchItemKind.App) == (filter == PanelFilter.Apps);

    private static PanelFilter FilterForTab(LauncherMainTab tab) => tab switch
    {
        LauncherMainTab.Apps => PanelFilter.Apps,
        LauncherMainTab.Files => PanelFilter.Files,
        _ => PanelFilter.All
    };

    private void Render(List<PanelRow> rows, bool preserveSelection)
    {
        var previous = preserveSelection ? (ResultsList.SelectedItem as PanelRow)?.Entry : null;
        var canManageGroups = _saveOrganizer is not null;
        foreach (var row in rows)
        {
            row.RefreshFavorite(_preferences, canManageGroups, hideStar: IsPinnedPage);
        }
        foreach (var row in _directoryRows)
        {
            row.RefreshFavorite(_preferences, canManageGroups);
        }
        _unfilteredRows = rows;
        ComputeEffectiveAppCategories(rows);
        var scope = ApplyOrganizerFilters(rows);
        var offset = preserveSelection ? ResultViewport?.VerticalOffset ?? 0 : 0;
        if (_queryWasEmpty && _restoreBrowseOffset)
        {
            offset = _browseOffset;
            _restoreBrowseOffset = false;
        }
        var items = BuildDisplayItems();
        _rows = items.OfType<PanelRow>().ToList();
        ApplyPanelHeight();
        var missingInitial = new List<PanelRow>();
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            if (LauncherIconCache.TryGet(IconIdentity(row.Entry), out var icon))
            {
                row.Icon = icon;
            }
            else if (i < 36)
            {
                missingInitial.Add(row);
            }
        }

        UpdateResultsLayoutMode();
        ResultsList.SelectionMode = _saveOrganizer is not null && _filter == PanelFilter.Apps
            ? SelectionMode.Extended : SelectionMode.Single;
        ResultsList.ItemsSource = items;
        var retained = previous is null ? null : _rows.FirstOrDefault(row => row.Entry.Key == previous.Key);
        var nextSelection = retained ?? (_queryWasEmpty ? null : _rows.FirstOrDefault());
        _suggestedSearchResult = !_queryWasEmpty && (retained is null || previous == _suggestedSearchResult?.Entry)
            ? nextSelection : null;
        ResultsList.Tag = nextSelection is not null;
        ResultsList.SelectedItem = nextSelection;
        UpdateContextHeader(scope);
        EmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Text = ResolveEmptyHint();
        SetStatusText(ResolveStatusText());
        // Kick off first-viewport icon loads immediately instead of waiting for two
        // Dispatcher hops (Loaded -> Background), eliminating the visible pop-in delay.
        if (missingInitial.Count > 0)
        {
            _ = LoadIconsAsync(missingInitial, ++_iconViewVersion);
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed || !ReferenceEquals(ResultsList.ItemsSource, items)) return;
            if (_qaRequest is not null && !_qaItemReady && _rows.Count > 0
                && ResultsList.ItemContainerGenerator.ContainerFromItem(_rows[0]) is ListBoxItem
                    { IsVisible: true, IsEnabled: true, IsHitTestVisible: true, ActualWidth: > 0, ActualHeight: > 0 })
            {
                _qaItemReady = true;
                TraceQaStep("first-item");
            }
            ResultViewport?.ScrollToVerticalOffset(offset);
            if (offset > 0 || missingInitial.Count == 0)
            {
                QueueVisibleIcons();
            }
        }, DispatcherPriority.Loaded);
    }

    private void UpdateResultsLayoutMode()
    {
        var listMode = IsListViewActive();
        ResultsList.ItemTemplate = (DataTemplate)Resources[listMode ? "ListItemTemplate" : "TileItemTemplate"];
        if (FindGrid(ResultsList) is { } grid && grid.IsListMode != listMode)
        {
            grid.IsListMode = listMode;
        }
    }

    private async Task LoadIconsAsync(List<PanelRow> rows, int version)
    {
        // Fan out bounded concurrent icon extractions so a full viewport populates in one
        // quick wave instead of trickling in serially one icon at a time.
        var pending = new List<(string IconKey, LauncherPanelEntry Entry, string Name)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (_closed || _dismissing || version != _iconViewVersion) return;
            var iconKey = IconIdentity(row.Entry);
            if (LauncherIconCache.TryGet(iconKey, out var cached))
            {
                if (row.Icon is null) row.Icon = cached;
                continue;
            }
            if (seen.Add(iconKey))
            {
                pending.Add((iconKey, row.Entry, row.Name));
            }
        }
        if (pending.Count == 0) return;

        var tasks = pending.Select(item => LoadSingleIconAsync(item.IconKey, item.Entry, item.Name, version)).ToArray();
        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) { }
    }

    private async Task LoadSingleIconAsync(string iconKey, LauncherPanelEntry entry, string name, int version)
    {
        if (_closed || _dismissing || version != _iconViewVersion) return;
        try
        {
            var iconTask = LauncherIconCache.GetOrLoadAsync(iconKey, () => ExtractIconGuardedAsync(entry, iconKey, name, _lifetime.Token));
            var icon = await iconTask.WaitAsync(TimeSpan.FromMilliseconds(900), _lifetime.Token);
            if (!_closed && icon is not null)
            {
                ApplyIcon(iconKey, icon);
            }
        }
        catch (TimeoutException)
        {
            // Keep listening so a slow disk icon still populates when it completes.
            _ = LauncherIconCache.GetOrLoadAsync(iconKey, () => Task.FromResult<ImageSource?>(null))
                .ContinueWith(completed =>
                {
                    var resolved = completed.IsCompletedSuccessfully ? completed.Result : null;
                    if (resolved is not null && !_closed)
                    {
                        Dispatcher.BeginInvoke(() => ApplyIcon(iconKey, resolved));
                    }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
        catch (OperationCanceledException) { }
    }

    internal static async Task<ImageSource?> ExtractIconGuardedAsync(
        LauncherPanelEntry entry,
        string iconKey,
        string name,
        CancellationToken token)
    {
        if (!await IconGate.WaitAsync(TimeSpan.FromMilliseconds(900), token).ConfigureAwait(false))
        {
            return null;
        }
        try
        {
            if (token.IsCancellationRequested) return null;
            return await Task.Run(() =>
            {
                try
                {
                    return ExtractIcon(entry, iconKey, name);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
                    or System.Runtime.InteropServices.COMException)
                {
                    return null;
                }
            }, token).ConfigureAwait(false);
        }
        finally
        {
            IconGate.Release();
        }
    }

    private void ApplyIcon(string iconKey, ImageSource? icon)
    {
        if (_closed || icon is null) return;
        foreach (var row in _rows)
        {
            if (string.Equals(IconIdentity(row.Entry), iconKey, StringComparison.OrdinalIgnoreCase))
            {
                row.Icon = icon;
            }
        }
    }

    internal static ImageSource? ExtractIcon(LauncherPanelEntry entry, string iconKey, string name)
    {
        ImageSource? icon;
        if (entry.Pinned is { } customPin
            && (!string.IsNullOrWhiteSpace(customPin.IconFile) || !string.IsNullOrWhiteSpace(customPin.AppUserModelId)))
        {
            icon = DockAppResolver.Resolve(new DockItem(iconKey, name, customPin, null)).Icon;
        }
        else if (!string.IsNullOrWhiteSpace(entry.IconSource))
        {
            icon = ShellIconProvider.GetIcon(entry.IconSource)
                ?? (entry.Pinned is { } pin
                    ? DockAppResolver.Resolve(new DockItem(iconKey, name, pin, null)).Icon
                    : ShellIconProvider.GetIcon(entry.Candidate.Path));
        }
        else if (entry.Pinned is { } pin)
        {
            icon = DockAppResolver.Resolve(new DockItem(iconKey, name, pin, null)).Icon;
        }
        else
        {
            icon = ShellIconProvider.GetIcon(entry.Candidate.Path);
        }

        if (icon is Freezable { IsFrozen: false, CanFreeze: true } freezable)
        {
            freezable.Freeze();
        }
        return icon;
    }

    internal static string IconIdentity(LauncherPanelEntry entry) =>
        (entry.IconSource ?? entry.Candidate.Path) + '\0' + entry.Pinned?.AppUserModelId + '\0' + entry.Pinned?.IconFile;

    private void UpdateFilters()
    {
        ContentHeaderBar.Visibility = _queryWasEmpty ? Visibility.Visible : Visibility.Collapsed;
        UpdateMainTabButtons();
    }

    private void SelectSearchFilter(PanelFilter filter)
    {
        _filter = filter;
        UpdateFilters();
        _debounce.Stop();
        _ = SearchAsync();
    }

    private void OnCloseClick(object sender, RoutedEventArgs args) => Dismiss(restoreForeground: true);

    private void OnPanelKeyDown(object sender, KeyEventArgs args)
    {
        if (_dismissing) { args.Handled = true; return; }
        if (GroupDeleteConfirm.Visibility == Visibility.Visible)
        {
            if (args.Key == Key.Escape) { CancelGroupDelete(); args.Handled = true; }
            return;
        }
        if (GroupEditor.Visibility == Visibility.Visible)
        {
            if (args.Key == Key.Escape)
            {
                EndGroupEditing();
                args.Handled = true;
                return;
            }
            if (GroupNameEditor.IsKeyboardFocusWithin
                && args.Key == Key.Return
                && Keyboard.Modifiers == ModifierKeys.None)
            {
                SaveGroupEdit();
                args.Handled = true;
            }
            return;
        }
        if (SourceFilter.IsKeyboardFocusWithin && (args.Key != Key.Escape || SourceFilter.IsDropDownOpen)) return;
        if (SearchCurrentCategory.IsKeyboardFocusWithin && args.Key == Key.Return)
        {
            SearchCurrentCategory.IsChecked = SearchCurrentCategory.IsChecked != true;
            Render(_unfilteredRows, preserveSelection: false);
            args.Handled = true;
            return;
        }
        if (args.Key == Key.ImeProcessed) { SuspendForComposition(); return; }
        if (_composing) return;
        if (_menu?.IsOpen == true)
        {
            if (args.Key == Key.Escape) { _menu.IsOpen = false; SearchBox.Focus(); args.Handled = true; }
            return;
        }
        if (ResultsList.SelectionMode == SelectionMode.Extended && ResultsList.SelectedItems.Count > 1
            && (ResultsList.IsKeyboardFocusWithin || SearchBox.IsKeyboardFocusWithin))
        {
            if (args.Key == Key.Escape)
            {
                ResultsList.UnselectAll();
                args.Handled = true;
                return;
            }
            if (args.Key is Key.Return or Key.Apps || (args.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
            {
                if (ResultsList.SelectedItems.OfType<PanelRow>().FirstOrDefault() is { } selected) OpenMenu(selected);
                args.Handled = true;
                return;
            }
        }
        if (Keyboard.Modifiers == ModifierKeys.Alt && args.SystemKey == Key.Left && _queryWasEmpty
            && _activeTab == LauncherMainTab.Files && _folderStack.Count > 0)
        {
            NavigateBackFolder();
            args.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (args.Key == Key.C
                && ResultsList.SelectedItem is PanelRow copyRow
                && (!SearchBox.IsKeyboardFocusWithin || SearchBox.SelectionLength == 0))
            {
                if (CopyRowFileToClipboard(copyRow))
                {
                    args.Handled = true;
                    return;
                }
            }
            if (args.Key is Key.D1 or Key.NumPad1) { SwitchMainTab(LauncherMainTab.Apps); args.Handled = true; return; }
            if (args.Key is Key.D2 or Key.NumPad2) { SwitchMainTab(LauncherMainTab.Files); args.Handled = true; return; }
            if (args.Key is Key.D3 or Key.NumPad3) { SwitchMainTab(LauncherMainTab.Groups); args.Handled = true; return; }
            if (_queryWasEmpty && args.Key is (Key.D4 or Key.NumPad4)) { SwitchMainTab(LauncherMainTab.Pinned); args.Handled = true; return; }
            if (args.Key == Key.Tab)
            {
                if (_queryWasEmpty)
                {
                    var next = _activeTab switch
                    {
                        LauncherMainTab.Apps => LauncherMainTab.Files,
                        LauncherMainTab.Files => LauncherMainTab.Groups,
                        LauncherMainTab.Groups => LauncherMainTab.Pinned,
                        _ => LauncherMainTab.Apps
                    };
                    SwitchMainTab(next);
                }
                else
                {
                    var next = _filter switch
                    {
                        PanelFilter.All => PanelFilter.Apps,
                        PanelFilter.Apps => PanelFilter.Files,
                        PanelFilter.Files => PanelFilter.Groups,
                        _ => PanelFilter.All
                    };
                    SelectSearchFilter(next);
                }
                args.Handled = true;
                return;
            }
        }
        if (Keyboard.FocusedElement is Button && args.Key == Key.Return) return;
        var inSearch = SearchBox.IsKeyboardFocusWithin;
        var inResults = ResultsList.IsKeyboardFocusWithin;
        if (args.Key == Key.Back && Keyboard.Modifiers == ModifierKeys.None
            && _queryWasEmpty && SearchBox.Text.Length == 0
            && _activeTab == LauncherMainTab.Files && _folderStack.Count > 0
            && (inSearch || inResults))
        {
            NavigateBackFolder();
            args.Handled = true;
            return;
        }
        switch (args.Key)
        {
            case Key.Escape:
                Dismiss(restoreForeground: true);
                args.Handled = true;
                break;
            case Key.Return when inSearch || inResults:
                if (inSearch && !_composing && Keyboard.Modifiers == ModifierKeys.None && QuickActionButton.IsVisible)
                {
                    RunQuickAction();
                    args.Handled = true;
                    break;
                }
                if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
                {
                    _ = OpenSelectionAsAdministratorAsync();
                }
                else
                {
                    _ = OpenSelectionAsync(Keyboard.Modifiers == ModifierKeys.Control);
                }
                args.Handled = true;
                break;
            case Key.Space when Keyboard.Modifiers == ModifierKeys.None && !inSearch
                && ResultsList.SelectedItem is PanelRow previewRow && LocalPath(previewRow.Entry) is { } previewPath:
                _ = QuickPreviewLauncher.TryTogglePreviewAsync(previewPath);
                args.Handled = true;
                break;
            case Key.Left when inResults || (inSearch && SearchBox.Text.Length == 0):
            case Key.Right when inResults || (inSearch && SearchBox.Text.Length == 0):
                SelectNeighbor(args.Key);
                args.Handled = true;
                break;
            case Key.Up when inSearch || inResults:
            case Key.Down when inSearch || inResults:
                SelectNeighbor(args.Key);
                args.Handled = true;
                break;
            case Key.Home when inResults || (inSearch && SearchBox.Text.Length == 0):
                if (NavigableRows() is { Count: > 0 } homeRows) SelectAndReveal(homeRows[0]);
                args.Handled = true;
                break;
            case Key.End when inResults || (inSearch && SearchBox.Text.Length == 0):
                if (NavigableRows() is { Count: > 0 } endRows) SelectAndReveal(endRows[^1]);
                args.Handled = true;
                break;
            case Key.PageUp when inSearch || inResults:
            case Key.PageDown when inSearch || inResults:
                ScrollResultPage(args.Key == Key.PageDown);
                args.Handled = true;
                break;
            case Key.Apps:
            case Key.F10 when Keyboard.Modifiers == ModifierKeys.Shift:
                if (PurposeList.IsKeyboardFocusWithin) ShowCategoryMenu(args.OriginalSource);
                else if (ResultsList.SelectedItem is PanelRow row) OpenMenu(row);
                args.Handled = true;
                break;
        }
    }

    private void OnPanelMouseDown(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton == MouseButton.XButton1
            && _queryWasEmpty && _activeTab == LauncherMainTab.Files && _folderStack.Count > 0)
        {
            NavigateBackFolder();
            args.Handled = true;
        }
    }

    private void OnPanelSurfaceMouseLeftButtonDown(object sender, MouseButtonEventArgs args)
    {
        if (_closed || _dismissing || _draggingOut || args.Handled
            || args.ButtonState != MouseButtonState.Pressed
            || IsInsideNonDragControl(args.OriginalSource as DependencyObject))
        {
            return;
        }

        if (args.ClickCount == 2)
        {
            PositionPanel();
            args.Handled = true;
            return;
        }

        try
        {
            DragMove();
            SyncMovedBounds();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void SyncMovedBounds()
    {
        if (_closed || _dismissing || _handle == 0 || !DockNativeMethods.GetWindowRect(_handle, out var rect))
        {
            return;
        }

        _panelPixelBounds = new PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
        _activeMonitor = ResolvePanelMonitor(MonitorCatalog.GetAll(), _monitor,
            DockNativeMethods.MonitorFromWindow(_handle, DockNativeMethods.MonitorDefaultToNearest));
        _panelWorkArea = TaskbarEdgeGuard.AvoidNativeTaskbar(
            MonitorCatalog.TryGetWorkingArea(_activeMonitor.MonitorHandle) ?? _activeMonitor.WorkingArea, _activeMonitor.Bounds);

        if (_preferences.BackdropMode == LauncherBackdropMode.WallpaperCanvas)
        {
            _ = LoadWallpaperBackdropAsync();
        }
    }

    internal static MonitorSnapshot ResolvePanelMonitor(IReadOnlyList<MonitorSnapshot> monitors,
        MonitorSnapshot initialMonitor, nint currentMonitor) =>
        monitors.FirstOrDefault(screen => screen.MonitorHandle == currentMonitor && currentMonitor != 0)
        ?? monitors.FirstOrDefault(screen => screen.DeviceName == initialMonitor.DeviceName)
        ?? monitors.FirstOrDefault() ?? initialMonitor;

    private static bool IsInsideNonDragControl(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase
                or TextBoxBase
                or Selector
                or ScrollBar
                or Thumb
                or System.Windows.Controls.MenuItem
                or System.Windows.Controls.ContextMenu)
            {
                return true;
            }
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private static ListBoxItem? FindItem(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ListBoxItem item) return item;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return null;
    }

    private static bool IsInsideScrollBar(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ScrollBar) return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is Button) return true;
            if (source is ListBoxItem) return false;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private void OnResultMouseDown(object sender, MouseButtonEventArgs args)
    {
        _dragStartPoint = null;
        _dragRow = null;
        _suppressNextClick = false;
        _selectingApps = false;
        var source = args.OriginalSource as DependencyObject;
        if (IsInsideButton(source) || IsInsideScrollBar(source)) return;
        if (FindItem(source)?.DataContext is not PanelRow row) return;
        if (row.Entry.Candidate.Kind == TopBarSearchItemKind.App && _saveOrganizer is not null
            && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0)
        {
            // Let ListBox handle toggling and ranges. Releasing the modifier before
            // mouse-up must not launch or drag the selected application.
            _selectingApps = true;
            if (ResultsList.SelectionMode != SelectionMode.Extended)
            {
                SetStatusText("切换到「应用」后可多选");
                args.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && ResultsList.SelectedItems.Count == 1
                && ResultsList.SelectedItem == _suggestedSearchResult)
                ResultsList.UnselectAll();
            _suggestedSearchResult = null;
            ResultsList.Tag = true;
            return;
        }
        if (IsPinnedPage || LocalPath(row.Entry) is not null)
        {
            _dragStartPoint = args.GetPosition(ResultsList);
            _dragRow = row;
        }
    }

    private void OnResultMouseMove(object sender, System.Windows.Input.MouseEventArgs args)
    {
        if (args.LeftButton != MouseButtonState.Pressed || _dragRow is not { } row || _dragStartPoint is not { } start)
        {
            return;
        }
        var current = args.GetPosition(ResultsList);
        if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }
        _dragRow = null;
        _dragStartPoint = null;
        if (IsPinnedPage)
        {
            _suppressNextClick = true;
            args.Handled = true;
            if (ResultsList.IsMouseCaptured) ResultsList.ReleaseMouseCapture();
            DragPinnedApp(row);
            return;
        }
        if (LocalPath(row.Entry) is not { } path || (!File.Exists(path) && !Directory.Exists(path)))
        {
            return;
        }
        _suppressNextClick = true;
        DragFilePathsOut(ResultsList, [path], System.Windows.DragDropEffects.Copy | System.Windows.DragDropEffects.Link);
    }

    private System.Windows.DragDropEffects DragFilePathsOut(UIElement source, string[] paths, System.Windows.DragDropEffects allowedEffects)
    {
        _draggingOut = true;
        var previousExStyle = _handle != 0 ? (long)NativeMethods.GetWindowLongPtr(_handle, NativeMethods.GwlExStyle) : 0L;
        var draggedEffect = System.Windows.DragDropEffects.None;
        try
        {
            var data = BuildFilesCopyDataObject(paths);
            // Make the panel click-through and invisible during drag so the underlying WeChat /
            // browser drop target is unobstructed while keeping the WPF drag source alive.
            Opacity = 0d;
            _glass.SetClearMode(true);
            if (_handle != 0)
            {
                NativeMethods.SetWindowLongPtr(_handle, NativeMethods.GwlExStyle, (nint)(previousExStyle | NativeMethods.WsExTransparent));
            }
            draggedEffect = DragDrop.DoDragDrop(source, data, allowedEffects);
        }
        catch (System.Runtime.InteropServices.ExternalException) { }
        finally
        {
            if (_handle != 0)
            {
                NativeMethods.SetWindowLongPtr(_handle, NativeMethods.GwlExStyle, (nint)previousExStyle);
            }
            Opacity = 1d;
            if (!_closed && !_dismissing)
            {
                _glass.SetClearMode(_appearance.UseClearGlass || _hasWallpaperBackdrop);
            }
            _draggingOut = false;
            if (!_isPinned && draggedEffect != System.Windows.DragDropEffects.None && !_closed && !_dismissing)
            {
                Dismiss(restoreForeground: false);
            }
        }
        return draggedEffect;
    }

    private void OnResultMouseUp(object sender, MouseButtonEventArgs args)
    {
        var pressed = _dragRow;
        _dragRow = null;
        _dragStartPoint = null;
        if (_selectingApps)
        {
            _selectingApps = false;
            return;
        }
        if (_suppressNextClick)
        {
            _suppressNextClick = false;
            args.Handled = true;
            return;
        }
        var source = args.OriginalSource as DependencyObject;
        if (IsInsideButton(source)) return;
        if (FindItem(source)?.DataContext is not PanelRow row)
        {
            if (_queryWasEmpty && !IsInsideScrollBar(source))
            {
                ResultsList.SelectedItem = null;
                ResultsList.Tag = false;
            }
            return;
        }
        if (IsPinnedPage && pressed != row) return;
        ActivateEntry(row.Entry, locate: false);
        args.Handled = true;
    }

    private void OnToggleFavoriteClick(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is PanelRow row)
        {
            ToggleIndependentFavorite(row);
        }
    }

    private void OnQuickLocateClick(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is PanelRow row)
        {
            QueueOpen(row.Entry, locate: true);
        }
    }

    private void OnQuickCopyPathClick(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is PanelRow row && LocalPath(row.Entry) is { } path)
        {
            try
            {
                System.Windows.Clipboard.SetText(path);
                SetStatusText($"已复制路径：{row.Name}");
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                SetStatusText("剪贴板暂忙，请稍后重试");
            }
        }
    }

    private void OnQuickGroupClick(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (_closed || _dismissing || _saveOrganizer is null) return;
        if ((sender as FrameworkElement)?.DataContext is not PanelRow row) return;
        _menu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
        var menu = new ContextMenu();
        AddOrganizerMenu(menu, row);
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_menu, menu)) _menu = null;
        };
        menu.PlacementTarget = sender as UIElement ?? ResultsList;
        menu.Placement = PlacementMode.Bottom;
        _menu = menu;
        menu.IsOpen = true;
    }

    private void ToggleIndependentFavorite(PanelRow row)
    {
        if (_saveOrganizer is null) return;
        var app = row.Entry.Candidate.Kind == TopBarSearchItemKind.App;
        if (!app && _preferences.FavoriteMode != LauncherFavoriteMode.Independent) return;
        if (_preferences.FavoriteKeys.Count >= LauncherPreferencesState.MaxFavoriteKeys
            && !_preferences.IsIndependentFavorite(row.Keys))
        {
            SetStatusText("独立收藏已满，请先移除一个收藏");
            return;
        }
        var added = _preferences.ToggleFavoriteKey(row.Entry.Key, row.Keys);
        _saveOrganizer();
        Render(_unfilteredRows, preserveSelection: true);
        if (app) SetStatusText(added ? $"已将「{row.Name}」固定到总览卡" : $"已取消固定「{row.Name}」");
        else SetStatusText(added ? $"已将「{row.Name}」加入常用" : $"已将「{row.Name}」移出常用");
    }

    private void OnResultRightClick(object sender, MouseButtonEventArgs args)
    {
        if (FindItem(args.OriginalSource as DependencyObject)?.DataContext is not PanelRow row)
        {
            if (_queryWasEmpty)
            {
                ResultsList.SelectedItem = null;
                ResultsList.Tag = false;
            }
            return;
        }
        ResultsList.Tag = true;
        _suggestedSearchResult = null;
        if (!ResultsList.SelectedItems.Contains(row)) ResultsList.SelectedItem = row;
        OpenMenu(row);
        args.Handled = true;
    }

    private void OpenMenu(PanelRow row)
    {
        if (_closed || _dismissing) return;
        _menu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
        var menu = new ContextMenu();
        if (ResultsList.SelectionMode == SelectionMode.Extended && ResultsList.SelectedItems.Count > 1)
        {
            var apps = ResultsList.SelectedItems.OfType<PanelRow>()
                .Where(app => app.Entry.Candidate.Kind == TopBarSearchItemKind.App).ToArray();
            if (apps.Length > 1)
            {
                menu.Items.Add(new MenuItem { Header = $"已选 {apps.Length} 个应用", IsEnabled = false });
                AddPurposeMenu(menu, apps);
                AddHideAppMenu(menu, apps);
                ShowResultMenu(menu, row);
                return;
            }
        }
        if (CanDrillDown(row.Entry))
        {
            var expand = new MenuItem { Header = "在面板内展开" };
            expand.Click += (_, _) => _ = DrillIntoDirectoryAsync(LocalPath(row.Entry)!, row.Name);
            menu.Items.Add(expand);

            var openExplorer = new MenuItem { Header = "在资源管理器中打开" };
            openExplorer.Click += (_, _) => QueueOpen(row.Entry, locate: false);
            menu.Items.Add(openExplorer);
        }
        else
        {
            var open = new MenuItem { Header = "打开" };
            open.Click += (_, _) => QueueOpen(row.Entry, locate: false);
            menu.Items.Add(open);

            if (CanRunAsAdministrator(row.Entry))
            {
                var runAsAdmin = new MenuItem
                {
                    Header = "以管理员身份运行",
                    InputGestureText = "Ctrl+Shift+Enter"
                };
                runAsAdmin.Click += (_, _) => QueueOpen(row.Entry, locate: false, runAsAdministrator: true);
                menu.Items.Add(runAsAdmin);
            }
        }
        if (LocalPath(row.Entry) is { } localPath)
        {
            var locate = new MenuItem { Header = "打开所在位置" };
            locate.Click += (_, _) => QueueOpen(row.Entry, locate: true);
            menu.Items.Add(locate);

            if (File.Exists(localPath) || Directory.Exists(localPath))
            {
                var copyFile = new MenuItem { Header = "复制文件", InputGestureText = "Ctrl+C" };
                copyFile.Click += (_, _) => CopyRowFileToClipboard(row);
                menu.Items.Add(copyFile);
            }

            if (FileStash is not null)
            {
                var stash = new MenuItem { Header = UiText.Get("StashAdd") };
                stash.Click += (_, _) => AddStashPaths([localPath]);
                menu.Items.Add(stash);
            }
            AddLinkedTodoMenu(menu, row, localPath);
            var copyPath = new MenuItem { Header = "复制路径" };
            copyPath.Click += (_, _) => CopyTextToClipboard(localPath, $"已复制路径：{row.Name}");
            menu.Items.Add(copyPath);

            if (Directory.Exists(localPath) && _saveOrganizer is not null)
            {
                var pinned = _preferences.IsFolderPinned(localPath);
                var togglePinnedFolder = new MenuItem { Header = pinned ? "从常用位置移除" : "固定到常用位置" };
                togglePinnedFolder.Click += (_, _) => _ = TogglePinnedFolderAsync(localPath);
                menu.Items.Add(togglePinnedFolder);
            }
        }
        if (_saveOrganizer is not null && row.Entry.Candidate.Kind == TopBarSearchItemKind.App)
        {
            AddPinnedAppMenu(menu, row);
        }
        else if (_preferences.FavoriteMode == LauncherFavoriteMode.Independent && _saveOrganizer is not null)
        {
            var toggleFav = new MenuItem { Header = row.IsFavorite ? "移出常用" : "加入常用" };
            toggleFav.Click += (_, _) => ToggleIndependentFavorite(row);
            menu.Items.Add(toggleFav);
        }
        if ((row.IsDockPinned ? _unpinFromDock is not null || _pinToDock is not null : _pinToDock is not null)
            && (row.Entry.Pinned is not null || LocalPath(row.Entry) is not null))
        {
            if (row.IsDockPinned && _unpinFromDock is not null)
            {
                var unpin = new MenuItem { Header = "从 Dock 取消固定" };
                unpin.Click += async (_, _) => await ChangeDockPinAsync(row.Entry, pin: false);
                menu.Items.Add(unpin);
            }
            else
            {
                var pin = new MenuItem { Header = "固定到 Dock", IsEnabled = !row.IsDockPinned, IsChecked = row.IsDockPinned };
                pin.Click += async (_, _) => await ChangeDockPinAsync(row.Entry, pin: true);
                menu.Items.Add(pin);
            }
        }
        AddOrganizerMenu(menu, row);
        if (row.Entry.Candidate.Kind == TopBarSearchItemKind.App)
        {
            AddPurposeMenu(menu, [row]);
            AddHideAppMenu(menu, [row]);
        }
        if (SendPath(row.Entry) is { } path)
        {
            var send = new MenuItem { Header = "发送到文件收纳盒" };
            var boxes = _readFileBoxes();
            if (boxes.Count == 0) send.Items.Add(new MenuItem { Header = "尚无文件收纳盒", IsEnabled = false });
            for (var index = 0; index < boxes.Count; index++)
            {
                var box = boxes[index];
                var target = new MenuItem { Header = box.Title };
                target.Click += async (_, _) =>
                {
                    try
                    {
                        var message = await _sendToFileBox(box.Id, path);
                        if (!_closed) SetStatusText(message);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        if (!_closed) SetStatusText("暂时无法发送到文件收纳盒");
                    }
                };
                send.Items.Add(target);
            }
            menu.Items.Add(send);
        }
        ShowResultMenu(menu, row);
    }

    private void ShowResultMenu(ContextMenu menu, PanelRow row)
    {
        menu.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            menu.IsOpen = false;
            args.Handled = true;
        };
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_menu, menu)) _menu = null;
            Dispatcher.BeginInvoke(() =>
            {
                if (_closed || _dismissing) return;
                if (IsActive || DockNativeMethods.GetForegroundWindow() == _handle)
                {
                    if (GroupEditor.Visibility != Visibility.Visible) SearchBox.Focus();
                    else GroupNameEditor.Focus();
                }
                else CloseOnDeactivation();
            }, DispatcherPriority.ContextIdle);
        };
        ResultsList.ScrollIntoView(row);
        menu.PlacementTarget = ResultsList.ItemContainerGenerator.ContainerFromItem(row) as UIElement ?? ResultsList;
        menu.Placement = PlacementMode.Bottom;
        _menu = menu;
        menu.IsOpen = true;
    }

    private static string? LocalPath(LauncherPanelEntry entry)
    {
        var path = entry.Pinned?.TargetPath ?? entry.Pinned?.ExecutablePath ?? entry.Candidate.Path;
        return !string.IsNullOrWhiteSpace(path) && !FileMappingService.IsShellEntry(path) && Path.IsPathFullyQualified(path) ? path : null;
    }

    private static bool CanDrillDown(LauncherPanelEntry entry) =>
        entry.Candidate.Kind == TopBarSearchItemKind.Folder
        && LocalPath(entry) is { Length: > 0 } path
        && !path.StartsWith(@"\\", StringComparison.Ordinal);

    private bool CanRunAsAdministrator(LauncherPanelEntry entry) =>
        _runAsAdministrator is not null
        && LauncherElevationRules.CanRunAsAdministrator(
            entry.Candidate.Kind, entry.Pinned, entry.Candidate.Path);

    private static string? SendPath(LauncherPanelEntry entry)
    {
        var path = LocalPath(entry);
        if (path is null || entry.Pinned is not { TargetPath: null } pin) return path;
        // A file mapping cannot carry app activation metadata or shortcut arguments.
        // Only a real shortcut or an ordinary executable can be represented faithfully.
        if (Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
        if (!string.IsNullOrWhiteSpace(pin.AppUserModelId) || !string.IsNullOrWhiteSpace(pin.Arguments)) return null;
        var defaultDirectory = Path.GetDirectoryName(path);
        return string.IsNullOrWhiteSpace(pin.WorkingDirectory)
            || string.Equals(pin.WorkingDirectory.TrimEnd('\\', '/'), defaultDirectory?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                ? path : null;
    }

    private void ActivateEntry(LauncherPanelEntry entry, bool locate, int? searchVersion = null)
    {
        if (!locate && _queryWasEmpty && _activeTab == LauncherMainTab.Files && CanDrillDown(entry))
        {
            _ = DrillIntoDirectoryAsync(LocalPath(entry)!, entry.Candidate.DisplayName);
            return;
        }
        QueueOpen(entry, locate, searchVersion);
    }

    private Task OpenSelectionAsync(bool locate) =>
        OpenSelectionCoreAsync(locate, runAsAdministrator: false);

    private Task OpenSelectionAsAdministratorAsync() =>
        OpenSelectionCoreAsync(locate: false, runAsAdministrator: true);

    private async Task OpenSelectionCoreAsync(bool locate, bool runAsAdministrator)
    {
        if (_closed || _dismissing || _composing) return;
        if (_snapshot is null && !(IsAtGroups && _renderedSearchVersion == _searchVersion)) return;
        _debounce.Stop();
        var version = _searchVersion;
        if (_renderedSearchVersion != version && _searchCancellation is null)
        {
            _ = SearchAsync();
            version = _searchVersion;
            if (_renderedSearchVersion != version && _searchCancellation is null) return;
        }
        await _searchRowsReady;
        if (!IsActivationCurrent(version) || _renderedSearchVersion != version) return;
        if (ResultsList.SelectedItem is not PanelRow selected) return;
        if (runAsAdministrator)
        {
            if (!CanRunAsAdministrator(selected.Entry))
            {
                if (_runAsAdministrator is not null)
                {
                    SetStatusText("此项目不支持以管理员身份运行");
                }
                return;
            }
            QueueOpen(selected.Entry, locate: false, version, runAsAdministrator: true);
            return;
        }
        ActivateEntry(selected.Entry, locate, version);
    }

    private bool IsActivationCurrent(int? version) =>
        !_closed && !_dismissing && (version is null || (!_composing && version == _searchVersion));

    private void QueueOpen(LauncherPanelEntry entry, bool locate, int? searchVersion = null, bool runAsAdministrator = false)
    {
        Dispatcher.BeginInvoke(() => _ = OpenAsync(entry, locate, searchVersion, runAsAdministrator), DispatcherPriority.Input);
    }

    private async Task OpenAsync(LauncherPanelEntry entry, bool locate, int? searchVersion = null, bool runAsAdministrator = false)
    {
        if (!IsActivationCurrent(searchVersion) || _openingTarget) return;
        var elevatedPath = runAsAdministrator
            ? LauncherElevationRules.ResolveElevatedTargetPath(entry.Candidate.Kind, entry.Pinned, entry.Candidate.Path)
            : null;
        if (runAsAdministrator && (_runAsAdministrator is null || elevatedPath is null)) return;
        var path = elevatedPath ?? LocalPath(entry);
        if (locate && path is null) return;
        var query = SearchBox.Text.Trim();
        _openingTarget = true;
        try
        {
            if (path is not null && (locate || runAsAdministrator || string.IsNullOrWhiteSpace(entry.Pinned?.AppUserModelId))
                && !await CheckLocalTargetAsync(path)) return;
            if (!IsActivationCurrent(searchVersion)) return;
            LaunchedTarget = true;
            ShellLauncher.AllowLaunchedForeground();
            if (!_isPinned)
            {
                ClosePanel(restoreForeground: false);
            }
            if (runAsAdministrator)
            {
                _runAsAdministrator!(entry);
            }
            else
            {
                _openTarget(entry, locate, query);
            }
        }
        catch (OperationCanceledException) { }
        finally { _openingTarget = false; }
    }

    private async Task ChangeDockPinAsync(LauncherPanelEntry entry, bool pin)
    {
        var action = pin ? _pinToDock : _unpinFromDock;
        if (_closed || _dismissing || _pinningTarget || action is null) return;
        _pinningTarget = true;
        var updated = false;
        try
        {
            if (pin && string.IsNullOrWhiteSpace(entry.Pinned?.AppUserModelId) && LocalPath(entry) is { } path
                && !await CheckLocalTargetAsync(path)) return;
            if (_closed || _dismissing) return;
            var message = action(entry);
            updated = true;
            var snapshot = await _loadSnapshot();
            if (_closed || _dismissing) return;
            _snapshot = snapshot;
            await SearchAsync(preserveView: true);
            if (!_closed && !_dismissing) SetStatusText(message);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            if (!_closed && !_dismissing)
            {
                SetStatusText(updated
                    ? "已更新 Dock，但暂时无法刷新列表"
                    : "暂时无法更新 Dock，请稍后重试");
            }
        }
        finally { _pinningTarget = false; }
    }

    private async Task<bool> CheckLocalTargetAsync(string path)
    {
        if (_closing || _closed || _dismissing) return false;
        SetStatusText("正在检查项目…");
        var token = _lifetime.Token;
        try
        {
            if (!await PathCheckGate.WaitAsync(TimeSpan.FromMilliseconds(200), token))
            {
                if (!_closed && !_dismissing) SetStatusText("项目响应较慢，请稍后重试");
                return false;
            }
            var check = Task.Run(() =>
            {
                try { return File.Exists(path) || Directory.Exists(path); }
                finally { PathCheckGate.Release(); }
            });
            var exists = await check.WaitAsync(TimeSpan.FromMilliseconds(1200), token);
            if (!exists && !_closed && !_dismissing) SetStatusText("文件或应用已不存在，可继续选择其他项目");
            return exists;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The panel can close while the check is queued or while a worker probes the path.
            return false;
        }
        catch (TimeoutException)
        {
            if (!_closed && !_dismissing) SetStatusText("项目响应较慢，请检查连接后重试");
            return false;
        }
    }

    private void OnPanelDeactivated(object? sender, EventArgs args)
    {
        if (_closed || _dismissing) return;
        _deactivateOperation?.Abort();
        _deactivateOperation = Dispatcher.BeginInvoke(CloseOnDeactivation, DispatcherPriority.ContextIdle);
    }

    private void CloseOnDeactivation()
    {
        if (_closed || _isPinned || _modalDialogOpen || _draggingOut || IsActive || _menu?.IsOpen == true || DockNativeMethods.GetForegroundWindow() == _handle) return;
        DismissedOnDeactivation = true;
        ClosePanel(restoreForeground: false);
    }

    private static System.Windows.DataObject BuildFileCopyDataObject(string path) => BuildFilesCopyDataObject([path]);

    internal static System.Windows.DataObject BuildFilesCopyDataObject(string[] paths)
    {
        var data = new System.Windows.DataObject();
        var list = new System.Collections.Specialized.StringCollection();
        list.AddRange(paths);
        data.SetFileDropList(list);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1)));
        return data;
    }

    private bool CopyRowFileToClipboard(PanelRow row)
    {
        if (LocalPath(row.Entry) is not { } path || (!File.Exists(path) && !Directory.Exists(path)))
        {
            return false;
        }
        try
        {
            System.Windows.Clipboard.SetDataObject(BuildFileCopyDataObject(path), true);
            SetStatusText($"已复制文件：{row.Name}（可直接粘贴）");
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            SetStatusText("剪贴板暂忙，请稍后重试");
            return false;
        }
    }

    private void CopyTextToClipboard(string text, string successMessage)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
            SetStatusText(successMessage);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            SetStatusText("剪贴板暂忙，请稍后重试");
        }
    }

    private enum PanelFilter { All, Apps, Files, Groups }

    private sealed record CategoryChip(
        string? Key,
        string Name,
        bool IsSelected,
        LauncherCategory? Purpose = null,
        string Glyph = "\uE71D",
        string CountText = "",
        LauncherFileCategory? FileKind = null,
        string? PlaceId = null)
    {
        public string SelectionStatus => IsSelected ? "已选择" : "";
    }

    private sealed record BreadcrumbSegment(int Depth, string Title, bool IsCurrent);

    private sealed class PanelRow : INotifyPropertyChanged
    {
        private ImageSource? _icon;
        private bool _isFavorite;
        private bool _canToggleFavorite;
        private bool _canManageGroups;
        public PanelRow(LauncherPanelEntry entry, bool isFavorite, bool isDockPinned, IReadOnlyList<string> sources,
            string? startMenuFolder, IReadOnlyList<string>? keys = null, bool canToggleFavorite = false, bool canManageGroups = false)
        {
            Entry = entry;
            _isFavorite = isFavorite;
            IsDockPinned = isDockPinned;
            _canToggleFavorite = canToggleFavorite;
            _canManageGroups = canManageGroups;
            Sources = sources;
            StartMenuFolder = startMenuFolder;
            Keys = keys is { Count: > 0 } ? keys : [entry.Key];
            AutomaticCategory = entry.Candidate.Kind == TopBarSearchItemKind.App
                ? LauncherAppCategoryRules.Classify(entry.Candidate.DisplayName, entry.Candidate.Path,
                    entry.Pinned?.Arguments, startMenuFolder)
                : LauncherAppCategory.Unclassified;
            FileCategory = entry.Candidate.Kind == TopBarSearchItemKind.App
                ? LauncherFileCategory.Other
                : LauncherFileCategoryRules.Classify(entry.Candidate.Path, entry.Candidate.Kind == TopBarSearchItemKind.Folder);
        }

        public LauncherPanelEntry Entry { get; }
        public bool IsDockPinned { get; }
        public bool IsFavorite
        {
            get => _isFavorite;
            private set
            {
                if (_isFavorite == value) return;
                _isFavorite = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FavoriteGlyph));
                OnPropertyChanged(nameof(FavoriteToolTip));
            }
        }
        public bool CanToggleFavorite
        {
            get => _canToggleFavorite;
            private set { if (_canToggleFavorite != value) { _canToggleFavorite = value; OnPropertyChanged(); } }
        }
        public bool CanManageGroups => _canManageGroups;
        public bool HasLocalPath => LocalPath(Entry) is not null;
        public string FavoriteGlyph => _isFavorite ? "\uE735" : "\uE734";
        public string FavoriteToolTip => Entry.Candidate.Kind == TopBarSearchItemKind.App
            ? (_isFavorite ? "从总览卡取消固定" : "固定到总览卡")
            : (_isFavorite ? "移出常用" : "加入常用");
        public bool IsSection => false;
        public IReadOnlyList<string> Sources { get; }
        public string? StartMenuFolder { get; }
        public IReadOnlyList<string> Keys { get; }
        public LauncherAppCategory AutomaticCategory { get; }
        public LauncherCategory? EffectiveCategory { get; set; }
        public LauncherFileCategory FileCategory { get; }
        public string Name => Entry.Candidate.DisplayName;
        public string Glyph => Entry.Candidate.Kind == TopBarSearchItemKind.App
            ? "\uE71D" : LauncherFileCategoryRules.Glyph(FileCategory);
        public string Location => $"{Name}\n{string.Join("、", Sources)} · {TopBarSearchRules.FormatLocation(Entry.Candidate.Path, 76)}";

        public void RefreshFavorite(LauncherPreferencesState preferences, bool canManageGroups, bool hideStar = false)
        {
            _canManageGroups = canManageGroups;
            var mode = hideStar ? LauncherFavoriteMode.Off : preferences.FavoriteMode;
            CanToggleFavorite = mode == LauncherFavoriteMode.Independent && canManageGroups;
            IsFavorite = mode switch
            {
                LauncherFavoriteMode.FollowDock => IsDockPinned,
                LauncherFavoriteMode.Independent => preferences.IsIndependentFavorite(Keys),
                _ => false
            };
        }

        public string SecondaryText
        {
            get
            {
                var parts = new List<string>(4) { string.Join("、", Sources) };
                if (Entry.LastAccessedLocal is { } time)
                {
                    parts.Add(LauncherFileCategoryRules.FormatRecentTime(time, DateTime.Today));
                }
                if (Entry.FileSizeBytes is { } size)
                {
                    var formatted = LauncherFileCategoryRules.FormatFileSize(size);
                    if (formatted.Length > 0) parts.Add(formatted);
                }
                parts.Add(TopBarSearchRules.FormatLocation(Entry.Candidate.Path, parts.Count > 2 ? 42 : 52));
                return string.Join(" · ", parts);
            }
        }

        public string KindLabel => Entry.Candidate.Kind switch
        {
            TopBarSearchItemKind.App => EffectiveCategory?.Name ?? LauncherAppCategoryRules.DisplayName(AutomaticCategory),
            TopBarSearchItemKind.Folder when CanDrillDown(Entry) => "展开目录 ›",
            _ => LauncherFileCategoryRules.DisplayName(FileCategory)
        };

        public ImageSource? Icon
        {
            get => _icon;
            set { _icon = value; OnPropertyChanged(); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
