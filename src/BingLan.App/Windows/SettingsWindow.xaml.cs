using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class SettingsWindow : Window
{
    private static IReadOnlyList<DesktopComponentKind> CurrentComponentKinds => DesktopExperienceRules.ComponentOrder;

    private readonly CityLookupService _citySearchService;
    private readonly Action<string, bool> _applyDisplaySettings;
    private readonly Action<CitySearchResult> _applyCity;
    private readonly Action<DesktopExperienceState> _applyDesktopExperience;
    private readonly Action<DesktopExperienceState> _applyLayoutPreset;
    private readonly Func<IReadOnlyList<WidgetWindowBase>> _widgetProvider;
    private readonly Action<WidgetWindowBase, bool> _applyWidgetLock;
    private readonly DesktopExperienceState _desktopExperience;
    private readonly InformationWidgetState _informationState;
    private readonly DockState _dockState;
    private readonly Action _applyDock;
    private readonly TaskbarState _taskbarState;
    private readonly Action _applyTaskbar;
    private readonly Func<(TaskbarMode ActiveMode, string Problem)> _taskbarStatus;
    private readonly SettingsMaintenance _maintenance;
    private readonly TopBarState? _topBarState;
    private readonly Action? _applyTopBar;
    private readonly Func<string, GlobalHotkeyProbeResult>? _probeTopBarSearchHotkey;
    private DesktopComponentSettingsEntry? _selectedComponentEntry;
    private CancellationTokenSource? _searchCancellation;
    private bool _loadingExperience;
    private bool _loadingComponentEditor;
    private bool _loadingDisplaySettings;
    // Settings apply as soon as they change; typed values wait for a short pause first.
    private readonly DispatcherTimer _componentApplyTimer =
        new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _displaySettingsTimer =
        new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _loadingDock;
    private bool _loadingTaskbar;
    private bool _loadingDesktopMode;
    private bool _loadingStartup;
    private bool _loadingCleanDesktop;
    private int _cleanDesktopRefreshVersion;
    private bool _loadingFileBoxAutomation;
    private bool _loadingStyle;
    private bool _loadingTopBar;
    private bool _loadingTopBarLook;
    private bool _topBarApplyQueued;
    private bool _presetPreviewQueued;
    private bool _initializingNavigation;
    private bool _isClosed;
    private DesktopLayoutPreset _previewPreset;

    public SettingsWindow(
        CityLookupService citySearchService,
        InformationWidgetState state,
        Action<string, bool> applyDisplaySettings,
        Action<CitySearchResult> applyCity)
        : this(
            citySearchService,
            state,
            DesktopExperienceRules.CreateDefault(),
            applyDisplaySettings,
            applyCity,
            _ => { })
    {
    }

    public SettingsWindow(
        CityLookupService citySearchService,
        InformationWidgetState state,
        DesktopExperienceState desktopExperience,
        Action<string, bool> applyDisplaySettings,
        Action<CitySearchResult> applyCity,
        Action<DesktopExperienceState> applyDesktopExperience,
        Action<DesktopExperienceState>? applyLayoutPreset = null,
        Func<IReadOnlyList<WidgetWindowBase>>? widgetProvider = null,
        Action<WidgetWindowBase, bool>? applyWidgetLock = null,
        DockState? dockState = null,
        Action? applyDock = null,
        TaskbarState? taskbarState = null,
        Action? applyTaskbar = null,
        Func<(TaskbarMode ActiveMode, string Problem)>? taskbarStatus = null,
        SettingsMaintenance? maintenance = null,
        TopBarState? topBarState = null,
        Action? applyTopBar = null,
        Func<string, GlobalHotkeyProbeResult>? probeTopBarSearchHotkey = null)
    {
        AccessibilityThemeManager.EnsureInitialized();
        _citySearchService = citySearchService;
        _applyDisplaySettings = applyDisplaySettings;
        _applyCity = applyCity;
        _applyDesktopExperience = applyDesktopExperience;
        _applyLayoutPreset = applyLayoutPreset ?? applyDesktopExperience;
        _widgetProvider = widgetProvider ?? (() => []);
        _applyWidgetLock = applyWidgetLock ?? ((_, _) => { });
        _desktopExperience = desktopExperience;
        _informationState = state;
        DesktopExperienceRules.Normalize(_desktopExperience);
        _dockState = dockState ?? new DockState();
        _applyDock = applyDock ?? (() => { });
        _taskbarState = taskbarState ?? new TaskbarState();
        _applyTaskbar = applyTaskbar ?? (() => { });
        _taskbarStatus = taskbarStatus ?? (() => (TaskbarMode.SystemDefault, string.Empty));
        _maintenance = maintenance ?? new SettingsMaintenance();
        _topBarState = topBarState;
        _applyTopBar = applyTopBar;
        _probeTopBarSearchHotkey = probeTopBarSearchHotkey;

        InitializeComponent();
        ApplyTheme();
        SourceInitialized += (_, _) =>
        {
            ApplyTheme();
            ApplyHostWorkAreaConstraint(recenter: true);
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(ThemeMessageHook);
        };
        AccessibilityThemeManager.HighContrastChanged += ReapplyTheme;
        AccessibilityThemeManager.DarkModeOverrideChanged += ReapplyTheme;
        Closed += (_, _) =>
        {
            AccessibilityThemeManager.HighContrastChanged -= ReapplyTheme;
            AccessibilityThemeManager.DarkModeOverrideChanged -= ReapplyTheme;
        };
        InitializeQuickActions();
        PaletteSwatches.Fill(GlassPaletteSwatches, palette =>
        {
            _maintenance.Style.Palette = palette.Key;
            _maintenance.Style.Glass = GlassMode.Light;
            _maintenance.ApplyGlass();
            LoadStyle();
        });
        PaletteSwatches.Fill(DockPaletteSwatches, palette =>
        {
            _dockState.FollowCardLook = false;
            _dockState.SurfaceColor = palette.Body;
            ApplyDockChange($"Dock 已改为{palette.Name}配色");
            LoadDockLook();
        });
        PaletteSwatches.Fill(ComponentPaletteSwatches, palette =>
        {
            SelectedComponentBackgroundColorEditor.Text = palette.Body;
            SelectedComponentTextColorEditor.Text = palette.Text;
            ScheduleComponentApply();
        });
        SelectedComponentFontPicker.ItemsSource = new[] { DefaultFontLabel }.Concat(InstalledFontCatalog.Names).ToList();
        _componentApplyTimer.Tick += (_, _) =>
        {
            _componentApplyTimer.Stop();
            ApplySelectedComponent(refreshList: false);
        };
        _displaySettingsTimer.Tick += (_, _) =>
        {
            _displaySettingsTimer.Stop();
            ApplyDisplaySettings();
        };

        _loadingDisplaySettings = true;
        GreetingNameEditor.Text = state.GreetingName;
        ShowTimeOfDayGreetingCheckBox.IsChecked = state.ShowTimeOfDayGreeting;
        Use24HourClockCheckBox.IsChecked = state.Use24HourClock;
        ShowClockSecondsCheckBox.IsChecked = state.ShowSeconds;
        ShowClockDateCheckBox.IsChecked = state.ShowDate;
        ShowClockLunarDateCheckBox.IsChecked = state.ShowLunarDate;
        ShowClockLunarDateCheckBox.IsEnabled = state.ShowDate;
        SelectByTag(ClockLayoutSelector, state.ClockLayout.ToString());
        SelectByTag(ClockAlignmentSelector, state.ClockAlignment.ToString());
        _loadingDisplaySettings = false;
        UpdateCurrentCity(state.WeatherCity);
        LoadDesktopExperience();
        RefreshComponentList();
        LoadDockSettings();
        InitializeLauncherLook();
        if (_topBarState is null)
        {
            // Tests and older call sites construct the window without a top bar; every
            // place that shows or changes it stays out of sight.
            TopBarPage.Visibility = Visibility.Collapsed;
            TopBarSection.Visibility = Visibility.Collapsed;
            LauncherSearchHotkeyRow.Visibility = Visibility.Collapsed;
            SchemeTopBarRow.Visibility = Visibility.Collapsed;
            AppearanceTopBarPartRow.Visibility = Visibility.Collapsed;
            AppearanceTopBarPartEditor.Visibility = Visibility.Collapsed;
            if (TopBarLookSummaryRow is not null)
            {
                TopBarLookSummaryRow.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            LoadTopBarSettings();
        }
        if (ReplayOnboardingRow is not null)
        {
            ReplayOnboardingRow.Visibility = _maintenance.ReplayOnboarding is not null
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        LoadTaskbarSettings();
        LoadDesktopMode();
        LoadPrivacySettings();
        LoadUpdateSettings();
        RefreshGameMode();
        RefreshCleanDesktopSettings();
        LoadFileBoxAutomation();
        LoadGlobalHotkeys();
        LoadStyle();
        RefreshBackupList();
        InitializeComponentsPageEnhancements();
        InitializeMultiScreenUi();
        RefreshModulesHub();
        RefreshInlineAppearancePreview();
        _initializingNavigation = true;
        try
        {
            var initialPage = SettingsNavigationRules.NormalizePageKey(
                _maintenance.GetLastSettingsPage?.Invoke(),
                topBarAvailable: _topBarState is not null);
            SelectNavigationPage(initialPage);
        }
        finally
        {
            _initializingNavigation = false;
        }
        Closing += (_, _) => CommitPendingChanges();
        StateChanged += (_, _) => UpdateSettingsRevealedFileBox(
            WindowState == WindowState.Minimized ? null : _selectedComponentEntry?.Window as FileBoxWindow);
        Closed += (_, _) => { _isClosed = true; InvalidatePendingReveal(); StopQuickActionTimers(); CancelSearch(); UnsubscribeObservedWidgetTitles(); };
        Deactivated += (_, _) => SettingsSearchPopup.IsOpen = false;
        // Back from Windows' own taskbar or visual-effects settings: show what is there now.
        Activated += (_, _) =>
        {
            if (_isClosed) return;
            LoadTaskbarSettings();
            LoadDesktopMode();
            RefreshDockHoverMagnificationHint();
        };
        LocationChanged += (_, _) => SettingsSearchPopup.IsOpen = false;
        SystemParameters.StaticPropertyChanged += SystemParameters_Changed;
        DpiChanged += SettingsWindow_DpiChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;
        Closed += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= SystemParameters_Changed;
            DpiChanged -= SettingsWindow_DpiChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
        };
        if (_maintenance.Updater is { } updater)
        {
            updater.Changed += RefreshUpdateView;
            Closed += (_, _) => updater.Changed -= RefreshUpdateView;
        }
        ApplyWorkAreaConstraint(ResolveHostWorkAreaDip(), recenter: true);
    }

    private void LoadDesktopExperience()
    {
        _loadingExperience = true;
        try
        {
            SnowPresetRadio.IsChecked = ActiveDesktopExperience.ActivePreset == DesktopLayoutPreset.Snow;
            QuietInformationPresetRadio.IsChecked =
                ActiveDesktopExperience.ActivePreset == DesktopLayoutPreset.QuietInformation;
            GlacierWorkbenchPresetRadio.IsChecked =
                ActiveDesktopExperience.ActivePreset == DesktopLayoutPreset.GlacierWorkbench;
            TransparentApplePresetRadio.IsChecked =
                ActiveDesktopExperience.ActivePreset == DesktopLayoutPreset.TransparentApple;
            CenterClockPresetRadio.IsChecked =
                ActiveDesktopExperience.ActivePreset == DesktopLayoutPreset.CenterClock;
            UpdatePresetPreview(ActiveDesktopExperience.ActivePreset);
        }
        finally
        {
            _loadingExperience = false;
        }
    }

    // The quick-launch icons being edited. An added icon stays here until it has a
    // location; the saved list only holds icons that open something.
    private List<QuickPlaceState> _quickPlaces = [];
    private bool _loadingQuickPlace;

    private bool _loadingDivider;
    private bool _loadingCardTile;
    private DesktopComponentKind? _cardTileKind;

    private bool _loadingCollect;

    private bool _loadingViewMode;

    private bool _loadingTodoWeekCount;

    private void SelectedWidgetLockedCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Window is not { } window)
        {
            return;
        }

        _applyWidgetLock(window, SelectedWidgetLockedCheckBox.IsChecked == true);
        RefreshComponentList(window);
    }

    private void AddTodo_Click(object sender, RoutedEventArgs e) => AddWidget(NewWidgetKind.Todo);

    private void AddNote_Click(object sender, RoutedEventArgs e) => AddWidget(NewWidgetKind.Note);

    private void AddFileBox_Click(object sender, RoutedEventArgs e) => AddWidget(NewWidgetKind.FileBox);

    // The new card is selected so it can be adjusted right away.
    private void AddWidget(NewWidgetKind kind)
    {
        if (AddWidgetOnActiveScreen(kind) is { } window)
        {
            if (kind == NewWidgetKind.FileBox)
            {
                ClearQuickActionFallbackStatus();
            }
            RefreshComponentList(window);
            ComponentSettingsStatusText.Text = $"已新建“{GetWidgetName(window)}”";
        }
    }

    private void ExitApp_Click(object sender, RoutedEventArgs e) => _maintenance.ExitApp();

    private void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if (_maintenance.Uninstall() is { } error)
        {
            UninstallStatusText.Text = $"无法打开卸载程序：{error}。也可以在 Windows 设置 > 应用 > 已安装的应用中卸载。";
            UninstallStatusText.Visibility = Visibility.Visible;
        }
    }

    // ---------------------------------------------------------------- 设置搜索

    private List<SettingsSearchEntry>? _searchIndex;

    internal void RefreshDesktopExperience()
    {
        LoadDesktopExperience();
        RefreshAppearanceOverrides();
        LoadResidentLauncher();
    }

    internal void RefreshDockSettings()
    {
        LoadDockSettings();
        LoadDesktopMode();
    }

    internal void RefreshTopBarSettings()
    {
        if (_topBarState is null)
        {
            return;
        }

        LoadTopBarSettings();
        LoadDesktopMode();
    }

    internal void RefreshTaskbarSettings()
    {
        LoadTaskbarSettings();
        LoadDesktopMode();
    }

    internal void LoadPrivacySettings(bool startupChangeFailed = false)
    {
        _loadingStartup = true;
        try
        {
            var enabled = _maintenance.CanChangeStartup ? _maintenance.IsStartupEnabled() : false;
            StartupCheckBox.IsChecked = enabled;
            StartupCheckBox.IsEnabled = _maintenance.CanChangeStartup && enabled.HasValue;
            StartupRow.Description = !_maintenance.CanChangeStartup ? "测试模式不修改开机启动。"
                : !enabled.HasValue ? "无法读取开机启动状态，请检查 Windows 启动应用设置。"
                : startupChangeFailed ? "未能更改开机启动设置，请检查 Windows 启动应用设置。"
                : string.Empty;
            DiagnosticRecordingCheckBox.IsChecked = _maintenance.IsDiagnosticRecordingEnabled();
        }
        finally
        {
            _loadingStartup = false;
        }
        DataDirectoryText.Text = _maintenance.DataDirectory;
        UninstallRow.Visibility = _maintenance.CanUninstall ? Visibility.Visible : Visibility.Collapsed;
        if (_maintenance.IsHostUnexpectedlyElevated())
        {
            ElevatedProcessTitleText.Text = ProcessElevationWarningRules.BannerTitle;
            ElevatedProcessBodyText.Text = ProcessElevationWarningRules.BannerDescription;
            ElevatedProcessCompatHintText.Text = ProcessElevationWarningRules.CompatibilityHint;
            ElevatedProcessCard.Visibility = Visibility.Visible;
        }
        else
        {
            ElevatedProcessCard.Visibility = Visibility.Collapsed;
        }
    }

    private async void RestartUnelevated_Click(object sender, RoutedEventArgs e)
    {
        RestartUnelevatedButton.IsEnabled = false;
        RestartUnelevatedStatusText.Text = "正在保存设置并以普通权限启动新实例…";
        RestartUnelevatedStatusText.Visibility = Visibility.Visible;
        try
        {
            var failureMessage = await _maintenance.RestartUnelevatedAsync();
            if (!string.IsNullOrWhiteSpace(failureMessage))
            {
                RestartUnelevatedButton.IsEnabled = true;
                RestartUnelevatedStatusText.Text = failureMessage;
                RestartUnelevatedStatusText.Visibility = Visibility.Visible;
            }
        }
        catch (Exception)
        {
            RestartUnelevatedButton.IsEnabled = true;
            RestartUnelevatedStatusText.Text = ProcessElevationWarningRules.RestartFailedMessage;
            RestartUnelevatedStatusText.Visibility = Visibility.Visible;
        }
    }

    private void StartupCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingStartup || !StartupCheckBox.IsEnabled)
        {
            return;
        }

        var applied = _maintenance.TrySetStartupEnabled(StartupCheckBox.IsChecked == true);
        LoadPrivacySettings(startupChangeFailed: !applied);
    }

    /// <summary>Re-reads the file box switches after a box changed one of them.</summary>
    internal void RefreshFileBoxAutomationSettings() => LoadFileBoxAutomation();

    private void LoadFileBoxAutomation()
    {
        _loadingFileBoxAutomation = true;
        try
        {
            FileBoxAutomationCheckBox.IsChecked = _maintenance.IsFileBoxAutomationEnabled();
            FileBoxAutomationCheckBox.IsEnabled = true;
            FileBoxAutomationRow.Description =
                "自动收纳符合规则的新桌面项目，只记路径不搬原文件；关闭时新项目留在桌面或「未归类」区";
            FileBoxDeleteOriginalsCheckBox.IsChecked = _maintenance.IsFileBoxDeleteOriginalsEnabled();
            HeaderToolsOnHoverCheckBox.IsChecked = _maintenance.IsHeaderToolsOnHover();
        }
        finally
        {
            _loadingFileBoxAutomation = false;
        }
    }

    private void FileBoxAutomationCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingFileBoxAutomation)
        {
            return;
        }

        _maintenance.SetFileBoxAutomation(FileBoxAutomationCheckBox.IsChecked == true);
        RefreshUnclaimedDesktopSettings();
    }

    private void FileBoxDeleteOriginalsCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingFileBoxAutomation)
        {
            return;
        }

        _maintenance.SetFileBoxDeleteOriginals(FileBoxDeleteOriginalsCheckBox.IsChecked == true);
    }

    private void HeaderToolsOnHoverCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingFileBoxAutomation)
        {
            return;
        }

        _maintenance.SetHeaderToolsOnHover(HeaderToolsOnHoverCheckBox.IsChecked == true);
    }

    private void OpenDataDirectory_Click(object sender, RoutedEventArgs e) =>
        _maintenance.OpenDataDirectory();

    private int _backupRefreshVersion;

    private void ResetComponentPlacement_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry is not { } entry)
        {
            return;
        }

        var reset = ResetActiveWidgetPlacement(entry.Window, entry.Kind);
        ComponentSettingsStatusText.Text = reset ? "已恢复默认位置" : "这张卡片没有默认位置";
        RefreshComponentList(entry.Window, entry.Kind);
    }

    // Same as the card's own "删除" menu: it asks first, and built-in cards are hidden
    // rather than losing their settings.
    private void DeleteComponent_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry is not { Window: { } window } entry)
        {
            ComponentSettingsStatusText.Text = "这张卡片当前没有显示在桌面上";
            return;
        }
        var isBuiltInInfo = entry.Kind is { } kind && kind != DesktopComponentKind.Todo;
        if (_maintenance.DeleteWidget(window))
        {
            ComponentSettingsStatusText.Text = isBuiltInInfo ? "已从桌面移除" : "已删除";
            RefreshComponentList(null, isBuiltInInfo ? entry.Kind : null);
        }
    }

    private bool _loadingDockLook;

    // ---------------------------------------------------------------- 顶栏搜索热键

    /// <summary>
    /// A click-to-record capture: the next modifier-plus-key press becomes the search
    /// hotkey. Bare keys are refused (they would swallow typing system-wide) and the
    /// optional probe rejects combinations another program already owns.
    /// </summary>
    private bool _recordingSearchHotkey;

    private bool _loadingUpdates;

    private void NavUpdateBadge_Click(object sender, RoutedEventArgs e) =>
        SelectNavigationPage(SettingsNavigationRules.GeneralPageKey);

    private bool _loadingGameMode;

    internal void RefreshGameMode()
    {
        if (GameModeCheckBox is null || AutomaticGameModeCheckBox is null)
        {
            return;
        }
        _loadingGameMode = true;
        try
        {
            var status = _maintenance.GetGameModeStatus();
            AutomaticGameModeCheckBox.IsChecked = _maintenance.IsAutomaticGameModeEnabled();
            GameModeCheckBox.IsChecked = FullScreenAvoidanceRules.IsActive(status);
            GameModeRow.Description = status switch
            {
                GameModeStatus.Automatic => "已自动开启。现在关闭，仅本次全屏暂停自动开启",
                GameModeStatus.Manual => "已手动开启。关闭或重启冰蓝后恢复",
                GameModeStatus.PausedForFullScreen => "本次全屏已暂停。下次全屏会自动开启",
                _ => "手动开启可临时收起所有屏幕的顶栏、Dock 与贴边盒"
            };
        }
        finally
        {
            _loadingGameMode = false;
        }
    }

    private void GameModeCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingGameMode)
        {
            return;
        }
        if (sender == AutomaticGameModeCheckBox)
        {
            _maintenance.SetAutomaticGameMode(AutomaticGameModeCheckBox.IsChecked == true);
        }
        else
        {
            _maintenance.SetGameMode(GameModeCheckBox.IsChecked == true);
        }
        RefreshGameMode();
    }

    private static bool ShouldApplyEditedHeight(string editorText, double currentHeight)
    {
        var trimmed = editorText.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        return !string.Equals(trimmed, currentHeight.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            && !string.Equals(trimmed, currentHeight.ToString("0", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private static double ParseSize(
        string value,
        double fallback,
        double minimum,
        double maximum) =>
        double.TryParse(value, out var parsed)
            ? Math.Clamp(parsed, minimum, maximum)
            : fallback;

    public sealed class DesktopComponentSettingsEntry(
        string name,
        string typeName,
        string status,
        DesktopComponentKind? kind,
        WidgetWindowBase? window) : INotifyPropertyChanged
    {
        private string _name = name;

        public string Name
        {
            get => _name;
            internal set
            {
                if (string.Equals(_name, value, StringComparison.Ordinal))
                {
                    return;
                }
                _name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }

        public string TypeName { get; } = typeName;
        public string Status { get; } = status;
        public DesktopComponentKind? Kind { get; } = kind;
        public WidgetWindowBase? Window { get; } = window;

        /// <summary>The unclaimed-desktop box has no window while off, empty or temporarily hidden.</summary>
        public bool IsUnclaimedPlaceholder { get; init; }

        public bool IsUnclaimedDesktop =>
            IsUnclaimedPlaceholder || Window is FileBoxWindow { IsUnclaimedDesktop: true };

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}

internal sealed class DockPinnedEntry(DockPinnedApp app)
{
    public DockPinnedApp App { get; } = app;
    public string DisplayName => App.DisplayName;
    public string Detail => App.ExecutablePath ?? App.TargetPath ?? "Microsoft Store 或网页应用";
}

internal sealed class BackupEntry(string path) : INotifyPropertyChanged
{
    public string Path { get; } = path;

    public event PropertyChangedEventHandler? PropertyChanged;

    private string _label = $"{System.IO.Path.GetFileNameWithoutExtension(path)}  ·  正在读取…";

    // The time plus what the backup holds, so the right one can be picked without opening it.
    public string Label
    {
        get => _label;
        internal set
        {
            if (_label == value)
            {
                return;
            }
            _label = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
        }
    }

    internal static string FormatLabel(string path)
    {
        var timestamp = File.Exists(path)
            ? File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm")
            : System.IO.Path.GetFileNameWithoutExtension(path);
        return LocalStateStore.DescribeBackup(path) is { } summary
            ? $"{timestamp}  ·  {summary.PresetName}  ·  {summary.CardCount} 张卡片  ·  Dock {summary.DockAppCount} 个应用"
            : $"{timestamp}  ·  无法读取此备份";
    }
}
