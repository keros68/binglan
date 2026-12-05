using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Themes;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Themes;
using BingLan.Core.Services;
using BingLan.Core.TopBar;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Control = System.Windows.Controls.Control;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;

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
            TopBarNavItem.Visibility = Visibility.Collapsed;
            TopBarPage.Visibility = Visibility.Collapsed;
            TopBarSection.Visibility = Visibility.Collapsed;
            LauncherSearchHotkeyRow.Visibility = Visibility.Collapsed;
            SchemeTopBarRow.Visibility = Visibility.Collapsed;
            AppearanceTopBarPartRow.Visibility = Visibility.Collapsed;
            AppearanceTopBarPartEditor.Visibility = Visibility.Collapsed;
        }
        else
        {
            LoadTopBarSettings();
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
            LoadTaskbarSettings();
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

    /// <summary>Whether the window shows the Mica material instead of the solid page colour.</summary>
    internal bool IsBackdropActive { get; private set; }

    /// <summary>Whether the window uses its dark palette, following the Windows app mode.</summary>
    internal bool IsDarkTheme { get; private set; }

    private const int WmSettingChange = 0x001A;

    private void ReapplyTheme(object? sender, EventArgs e) => ApplyTheme();

    /// <summary>
    /// Light or dark with the Windows app mode, translucent over Mica and solid without
    /// it, and system colours in high contrast. The palette lives in this window's own
    /// resources, so the cards and other dialogs keep their colours.
    /// </summary>
    private void ApplyTheme()
    {
        IsDarkTheme = AccessibilityThemeManager.IsDarkAppMode && !AccessibilityThemeManager.IsHighContrastEnabled;
        IsBackdropActive = SettingsBackdrop.Apply(this, IsDarkTheme);
        SettingsPalette.Apply(
            Resources,
            AccessibilityThemeManager.IsHighContrastEnabled,
            IsDarkTheme,
            translucent: IsBackdropActive,
            includeShared: true);
    }

    // Switching the app mode or the transparency effects arrives as ImmersiveColorSet.
    private nint ThemeMessageHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmSettingChange
            && lParam != 0
            && System.Runtime.InteropServices.Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet")
        {
            Dispatcher.BeginInvoke(ApplyTheme);
        }
        return 0;
    }

    private void SystemParameters_Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.WorkArea))
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!_isClosed)
                {
                    ApplyHostWorkAreaConstraint(recenter: false);
                }
                UpdatePresetPreview(GetSelectedPreset());
            });
        }
        else if (e.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or null or "")
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!_isClosed)
                {
                    RefreshDockHoverMagnificationHint();
                }
            });
        }
    }

    private void SettingsWindow_DpiChanged(object sender, DpiChangedEventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (!_isClosed)
            {
                ApplyHostWorkAreaConstraint(recenter: false);
            }
        });

    private void SystemEvents_DisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (!_isClosed)
            {
                ApplyHostWorkAreaConstraint(recenter: false);
                RefreshMultiScreenUi();
                RefreshSurfaceMonitorChoices();
            }
        });

    internal void ApplyWorkAreaConstraint(Rect workArea, bool recenter)
    {
        var bounds = SettingsWindowSizingRules.Resolve(
            workArea.Left,
            workArea.Top,
            workArea.Width,
            workArea.Height);

        MinWidth = bounds.MinWidth;
        MinHeight = bounds.MinHeight;

        if (recenter)
        {
            Width = bounds.Width;
            Height = bounds.Height;
            Left = bounds.Left;
            Top = bounds.Top;
            return;
        }

        if (WindowState != WindowState.Normal)
        {
            return;
        }

        var safeLeft = double.IsFinite(workArea.Left) ? workArea.Left : bounds.Left;
        var safeTop = double.IsFinite(workArea.Top) ? workArea.Top : bounds.Top;
        var safeWidth = double.IsFinite(workArea.Width) && workArea.Width > 0d
            ? workArea.Width
            : bounds.Width;
        var safeHeight = double.IsFinite(workArea.Height) && workArea.Height > 0d
            ? workArea.Height
            : bounds.Height;

        if (!double.IsFinite(Width) || Width > safeWidth)
        {
            Width = Math.Max(bounds.MinWidth, Math.Min(SettingsWindowSizingRules.DefaultWidth, safeWidth));
        }
        if (!double.IsFinite(Height) || Height > safeHeight)
        {
            Height = Math.Max(bounds.MinHeight, Math.Min(SettingsWindowSizingRules.DefaultHeight, safeHeight));
        }

        var currentWidth = double.IsFinite(Width) ? Width : bounds.Width;
        var currentHeight = double.IsFinite(Height) ? Height : bounds.Height;
        var maxLeft = safeLeft + Math.Max(0d, safeWidth - currentWidth);
        var maxTop = safeTop + Math.Max(0d, safeHeight - currentHeight);
        Left = double.IsFinite(Left) ? Math.Clamp(Left, safeLeft, maxLeft) : bounds.Left;
        Top = double.IsFinite(Top) ? Math.Clamp(Top, safeTop, maxTop) : bounds.Top;
    }

    private void ApplyHostWorkAreaConstraint(bool recenter)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var monitor = ResolveHostMonitor(handle);
        if (handle == 0 || monitor is null || !monitor.WorkingArea.HasArea)
        {
            ApplyWorkAreaConstraint(ResolveHostWorkAreaDip(), recenter);
            return;
        }

        var scale = monitor.Dpi > 0 ? monitor.Dpi / 96d : 1d;
        var areaWidthDip = monitor.WorkingArea.Width / scale;
        var areaHeightDip = monitor.WorkingArea.Height / scale;
        var bounds = SettingsWindowSizingRules.Resolve(0d, 0d, areaWidthDip, areaHeightDip);

        MinWidth = bounds.MinWidth;
        MinHeight = bounds.MinHeight;

        if (!recenter && WindowState != WindowState.Normal)
        {
            return;
        }

        var workArea = monitor.WorkingArea;
        var targetWidthPx = Math.Clamp((int)Math.Round(bounds.Width * scale), 1, workArea.Width);
        var targetHeightPx = Math.Clamp((int)Math.Round(bounds.Height * scale), 1, workArea.Height);
        int targetLeftPx;
        int targetTopPx;

        if (recenter || !DockNativeMethods.GetWindowRect(handle, out var current))
        {
            targetLeftPx = workArea.Left + Math.Max(0, (workArea.Width - targetWidthPx) / 2);
            targetTopPx = workArea.Top + Math.Max(0, (workArea.Height - targetHeightPx) / 2);
        }
        else
        {
            var currentWidthPx = Math.Max(1, current.Right - current.Left);
            var currentHeightPx = Math.Max(1, current.Bottom - current.Top);
            var minWidthPx = Math.Max(1, (int)Math.Ceiling(bounds.MinWidth * scale));
            var minHeightPx = Math.Max(1, (int)Math.Ceiling(bounds.MinHeight * scale));
            targetWidthPx = currentWidthPx > workArea.Width
                ? Math.Clamp(Math.Max(minWidthPx, targetWidthPx), 1, workArea.Width)
                : currentWidthPx;
            targetHeightPx = currentHeightPx > workArea.Height
                ? Math.Clamp(Math.Max(minHeightPx, targetHeightPx), 1, workArea.Height)
                : currentHeightPx;
            var maxLeftPx = workArea.Left + Math.Max(0, workArea.Width - targetWidthPx);
            var maxTopPx = workArea.Top + Math.Max(0, workArea.Height - targetHeightPx);
            targetLeftPx = Math.Clamp(current.Left, workArea.Left, maxLeftPx);
            targetTopPx = Math.Clamp(current.Top, workArea.Top, maxTopPx);
        }

        var targetRect = new BingLan.Core.Dock.PixelRect(
            targetLeftPx,
            targetTopPx,
            targetLeftPx + targetWidthPx,
            targetTopPx + targetHeightPx);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (DockNativeMethods.GetWindowRect(handle, out var actual)
                && new BingLan.Core.Dock.PixelRect(actual.Left, actual.Top, actual.Right, actual.Bottom) == targetRect)
            {
                break;
            }

            NativeMethods.SetWindowPos(
                handle,
                0,
                targetRect.Left,
                targetRect.Top,
                targetRect.Width,
                targetRect.Height,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        }
    }

    private MonitorSnapshot? ResolveHostMonitor(nint handle)
    {
        var monitors = MonitorCatalog.GetAll();
        if (monitors.Count == 0)
        {
            return null;
        }

        MonitorSnapshot? monitor = null;
        if (handle != 0)
        {
            var monitorHandle = DockNativeMethods.MonitorFromWindow(
                handle,
                DockNativeMethods.MonitorDefaultToNearest);
            monitor = monitors.FirstOrDefault(candidate => candidate.MonitorHandle == monitorHandle);
        }
        else if (DockNativeMethods.GetCursorPos(out var cursor))
        {
            monitor = monitors.FirstOrDefault(candidate =>
                cursor.X >= candidate.Bounds.Left
                && cursor.X < candidate.Bounds.Right
                && cursor.Y >= candidate.Bounds.Top
                && cursor.Y < candidate.Bounds.Bottom);
        }

        return monitor ?? monitors.FirstOrDefault(candidate => candidate.IsPrimary) ?? monitors[0];
    }

    private Rect ResolveHostWorkAreaDip()
    {
        var monitor = ResolveHostMonitor(new WindowInteropHelper(this).Handle);
        if (monitor is null)
        {
            return SystemParameters.WorkArea;
        }

        var scale = monitor.Dpi > 0 ? monitor.Dpi / 96d : 1d;
        return new Rect(
            monitor.WorkingArea.Left / scale,
            monitor.WorkingArea.Top / scale,
            monitor.WorkingArea.Width / scale,
            monitor.WorkingArea.Height / scale);
    }

    private void LoadDesktopExperience()
    {
        _loadingExperience = true;
        try
        {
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

    private void DesktopComponentList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (DesktopComponentList?.SelectedItem is not DesktopComponentSettingsEntry entry
            || SelectedComponentVisibleCheckBox is null)
        {
            return;
        }

        // A change typed for the previous card is saved before its editor is replaced.
        CommitPendingTitleEdits();
        if (_componentApplyTimer.IsEnabled)
        {
            _componentApplyTimer.Stop();
            ApplySelectedComponent(refreshList: false);
        }
        _selectedComponentEntry = entry;
        UpdateSettingsRevealedFileBox(entry.Window as FileBoxWindow);
        ScrollSelectedComponentIntoView(entry);
        UnclaimedDesktopPanel.Visibility = entry.IsUnclaimedDesktop ? Visibility.Visible : Visibility.Collapsed;
        if (entry.IsUnclaimedPlaceholder)
        {
            SelectedWidgetAppearanceHost.Content = null;
            FileBoxCollectPanel.Visibility = Visibility.Collapsed;
            FileBoxDesktopHintPanel.Visibility = Visibility.Collapsed;
            BuiltInComponentHeaderBar.Visibility = Visibility.Collapsed;
            BuiltInComponentEditorPanel.Visibility = Visibility.Collapsed;
            SelectedWidgetHeaderBar.Visibility = Visibility.Collapsed;
            SelectedWidgetEditorPanel.Visibility = Visibility.Collapsed;
            UpdateMoveScreenControls(null);
            RefreshUnclaimedDesktopSettings();
            ComponentDetailsScrollViewer.ScrollToTop();
            return;
        }
        if (entry.Kind is { } kind)
        {
            SelectedWidgetAppearanceHost.Content = null;
            FileBoxCollectPanel.Visibility = Visibility.Collapsed;
            FileBoxDesktopHintPanel.Visibility = Visibility.Collapsed;
            SelectedWidgetHeaderBar.Visibility = Visibility.Collapsed;
            SelectedWidgetEditorPanel.Visibility = Visibility.Collapsed;
            BuiltInComponentHeaderBar.Visibility = Visibility.Visible;
            BuiltInComponentEditorPanel.Visibility = Visibility.Visible;
            LoadSelectedComponentEditor(kind, entry.Window);
            UpdateBuiltInHeaderBarState(kind, entry);
            // A card with its own colours opens its fold, so what was set is in view.
            ResetComponentMoreFolds();
            ComponentOwnLookFold.IsExpanded = UpdateOwnLookSummary(kind);
            // 待办卡片自身走内置组件分支（DesktopExperience 有 Todo 组件项），
            // 周历设置面板必须在这里点亮；其余内置组件保持隐藏。
            if (kind == DesktopComponentKind.Todo && entry.Window is TodoWidgetWindow todoWindow)
            {
                LoadTodoSettings(todoWindow);
            }
            else
            {
                TodoSettingsPanel.Visibility = Visibility.Collapsed;
            }
            DisplayContentSettingsCard.Visibility = kind is DesktopComponentKind.TimeDate or
                DesktopComponentKind.Greeting
                ? Visibility.Visible
                : Visibility.Collapsed;
            var isTimeDate = kind == DesktopComponentKind.TimeDate;
            ShowTimeOfDayGreetingRow.Visibility = kind == DesktopComponentKind.Greeting ? Visibility.Visible : Visibility.Collapsed;
            ShowClockDateRow.Visibility = isTimeDate ? Visibility.Visible : Visibility.Collapsed;
            ShowClockLunarDateRow.Visibility = isTimeDate ? Visibility.Visible : Visibility.Collapsed;
            ClockLayoutRow.Visibility = isTimeDate ? Visibility.Visible : Visibility.Collapsed;
            ClockAlignmentRow.Visibility = isTimeDate ? Visibility.Visible : Visibility.Collapsed;
            ClockDividerRow.Visibility = isTimeDate ? Visibility.Visible : Visibility.Collapsed;
            ComponentMoreFold.Visibility = isTimeDate ? Visibility.Visible : Visibility.Collapsed;
            _loadingDisplaySettings = true;
            ShowClockDateCheckBox.IsChecked = _informationState.ShowDate;
            ShowClockLunarDateCheckBox.IsChecked = _informationState.ShowLunarDate;
            ShowClockLunarDateCheckBox.IsEnabled = _informationState.ShowDate;
            SelectByTag(ClockLayoutSelector, ClockLayoutRules.CoercePreset(_informationState.ClockLayout).ToString());
            SelectByTag(ClockAlignmentSelector, _informationState.ClockAlignment.ToString());
            _loadingDisplaySettings = false;
            _loadingDivider = true;
            var clock = ActiveDesktopExperience.GetComponent(DesktopComponentKind.TimeDate);
            ClockDividerCheckBox.IsChecked = clock.ShowDivider;
            ClockDividerThicknessSlider.Value = clock.DividerThickness;
            ClockDividerThicknessText.Text = $"{clock.DividerThickness:0.#} px";
            _loadingDivider = false;
            WeatherContentSettingsCard.Visibility = kind == DesktopComponentKind.Weather
                ? Visibility.Visible
                : Visibility.Collapsed;
            QuickPlacesSettingsCard.Visibility = kind == DesktopComponentKind.QuickLaunch
                ? Visibility.Visible
                : Visibility.Collapsed;
            // Quick launch shows only icon glyphs, and only the weather and performance
            // cards lay out by density, so the other components hide options that do nothing.
            var isSpectrum = kind == DesktopComponentKind.AudioVisualizer;
            SpectrumSettingsCard.Visibility = isSpectrum ? Visibility.Visible : Visibility.Collapsed;
            var materialVisibility = isSpectrum ? Visibility.Collapsed : Visibility.Visible;
            ComponentMaterialRow.Visibility = materialVisibility;
            ComponentFontScaleRow.Visibility = materialVisibility;
            ComponentPaletteRow.Visibility = materialVisibility;
            ComponentBackgroundColorRow.Visibility = materialVisibility;
            ComponentOpacityRow.Visibility = materialVisibility;
            ComponentCornerRadiusRow.Visibility = materialVisibility;
            ComponentTextColorRow.Header = isSpectrum ? "频谱颜色" : "文字颜色";
            AutomationProperties.SetName(SelectedComponentTextColorEditor, ComponentTextColorRow.Header);
            SelectedComponentFontRow.Visibility = isSpectrum || kind == DesktopComponentKind.QuickLaunch
                ? Visibility.Collapsed
                : Visibility.Visible;
            SelectedComponentDensityRow.Visibility = kind is DesktopComponentKind.Weather or
                DesktopComponentKind.Performance
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (kind == DesktopComponentKind.QuickLaunch)
            {
                ReloadQuickPlaces();
            }
            UpdateMoveScreenControls(entry);
            ComponentDetailsScrollViewer.ScrollToTop();
            return;
        }

        if (entry.Window is null)
        {
            return;
        }

        var panel = new WidgetAppearancePanel { SharedStyle = _maintenance.Style };
        panel.Attach(entry.Window);
        panel.AppearanceEdited += () =>
        {
            if (ReferenceEquals(_selectedComponentEntry?.Window, entry.Window))
            {
                UpdateSelectedWidgetOwnLookSummary(entry.Window);
                RefreshAppearanceOverrides();
            }
        };
        var fileBox = entry.Window as FileBoxWindow;
        LoadFileBoxViewMode(fileBox);
        LoadFileBoxCollect(fileBox);
        LoadTodoSettings(entry.Window as TodoWidgetWindow);
        SelectedWidgetAppearanceHost.Content = panel;
        UpdateSelectedWidgetHeaderBarState(entry);
        ResetComponentMoreFolds();
        // 未归类视图的整理与原文件选项都不适用，折叠区里没有内容，不显示空的“更多选项”。
        SelectedWidgetMoreFold.Visibility = fileBox is { IsUnclaimedDesktop: false } ? Visibility.Visible : Visibility.Collapsed;
        SelectedWidgetOwnLookFold.IsExpanded = UpdateSelectedWidgetOwnLookSummary(entry.Window);
        BuiltInComponentHeaderBar.Visibility = Visibility.Collapsed;
        BuiltInComponentEditorPanel.Visibility = Visibility.Collapsed;
        SelectedWidgetHeaderBar.Visibility = Visibility.Visible;
        SelectedWidgetEditorPanel.Visibility = Visibility.Visible;
        DisplayContentSettingsCard.Visibility = Visibility.Collapsed;
        WeatherContentSettingsCard.Visibility = Visibility.Collapsed;
        QuickPlacesSettingsCard.Visibility = Visibility.Collapsed;
        UpdateMoveScreenControls(entry);
        ComponentDetailsScrollViewer.ScrollToTop();
    }

    private bool IsSecondaryTodoWindow(
        WidgetWindowBase? window,
        [NotNullWhen(true)] out TodoWidgetWindow? todoWindow)
    {
        var primaryId = GetActivePrimaryTodoId()
            ?? GetActiveScreenWindows().OfType<TodoWidgetWindow>().FirstOrDefault()?.State.Id;
        if (window is TodoWidgetWindow candidate
            && primaryId is { } id
            && id != candidate.State.Id)
        {
            todoWindow = candidate;
            return true;
        }

        todoWindow = null;
        return false;
    }

    private void LoadSelectedComponentEditor(
        DesktopComponentKind kind,
        WidgetWindowBase? targetWindow)
    {
        _loadingComponentEditor = true;
        try
        {
            var component = ActiveDesktopExperience.GetComponent(kind);
            TodoWidgetWindow? secondaryTodo = null;
            var isSecondaryTodo = kind == DesktopComponentKind.Todo
                && IsSecondaryTodoWindow(targetWindow, out secondaryTodo);
            var appearance = isSecondaryTodo ? secondaryTodo!.State.Appearance : component.Appearance;
            var fontScale = isSecondaryTodo ? secondaryTodo!.State.FontScale : component.FontScale;
            var fontFamily = isSecondaryTodo ? secondaryTodo!.State.FontFamily : component.FontFamily;
            var cornerRadius = isSecondaryTodo ? secondaryTodo!.State.CornerRadius : component.CornerRadius;
            var placement = isSecondaryTodo ? secondaryTodo!.State.Placement : component.Placement;

            SelectedComponentVisibleCheckBox.IsChecked = component.IsVisible;
            SelectedComponentLockedCheckBox.IsChecked =
                targetWindow?.IsWidgetLocked ?? component.IsLocked;
            SelectedComponentFontScaleSlider.Value = fontScale;
            SpectrumBarWidthSlider.Value = component.SpectrumBarWidth;
            SpectrumBarWidthValueText.Text = $"{component.SpectrumBarWidth * 100:0}%";
            SpectrumStyleSelector.SelectedIndex = (int)component.SpectrumStyle;
            SpectrumBaselineCheckBox.IsChecked = component.ShowSpectrumBaseline;
            SpectrumBaselineThicknessSlider.Value = component.SpectrumBaselineThickness;
            SpectrumBaselineThicknessText.Text = $"{component.SpectrumBaselineThickness:0.##} px";
            UpdateSpectrumStyleEditor();
            WeatherTopLineCheckBox.IsChecked = component.ShowWeatherTopLine;
            PeripheralBatteryHeaderRow.Visibility = kind == DesktopComponentKind.PeripheralBattery
                ? Visibility.Visible
                : Visibility.Collapsed;
            PeripheralBatteryHeaderCheckBox.IsChecked = component.ShowPeripheralBatteryHeader;
            var focusSettingsVisible = kind == DesktopComponentKind.FocusAssistant;
            // Durations, reminders and the record export sit in their own section above the look
            // settings, so they are no longer buried inside "独立外观".
            FocusSettingsSection.Visibility = focusSettingsVisible ? Visibility.Visible : Visibility.Collapsed;
            FocusExportStatusText.Visibility = Visibility.Collapsed;
            if (focusSettingsVisible)
            {
                var focus = _maintenance.FocusAssistant();
                FocusAlertSoundCheckBox.IsChecked = focus.AlertSound;
                FocusAlertGlowCheckBox.IsChecked = focus.AlertGlow;
                FocusAlertTopMostCheckBox.IsChecked = focus.AlertTopMost;
                FocusQuietHoursCheckBox.IsChecked = focus.QuietHoursEnabled;
                UpdateFocusAlertSwatches(FocusAlertPalette.Normalize(focus.AlertGlowColor));
                FocusCountdownMinutesEditor.Text = (focus.CountdownSeconds / 60d).ToString("0.##");
                FocusMinutesEditor.Text = focus.FocusMinutes.ToString();
                ShortBreakMinutesEditor.Text = focus.ShortBreakMinutes.ToString();
                LongBreakMinutesEditor.Text = focus.LongBreakMinutes.ToString();
                RebuildFocusReminderRows(focus);
            }
            SelectedComponentCenteredCheckBox.IsChecked = component.KeepHorizontallyCentered;
            SelectedComponentFontPicker.SelectedItem = fontFamily is { } font
                ? InstalledFontCatalog.Resolve(font)
                : DefaultFontLabel;
            SelectedComponentTextColorEditor.Text = appearance.TextColor;
            SelectedComponentBackgroundColorEditor.Text =
                appearance.BackgroundColor;
            SelectedComponentOpacitySlider.Value = appearance.BackgroundOpacity;
            // 标题栏设置只在有标题栏的组件（待办卡片）上显示；裸文字信息卡没有
            // 这一层，隐藏不等于不可调。
            SelectedComponentHeaderRows.Visibility = kind == DesktopComponentKind.Todo
                ? Visibility.Visible
                : Visibility.Collapsed;
            SelectedComponentHeaderColorEditor.Text = appearance.HeaderColor;
            SelectedComponentHeaderOpacitySlider.Value = appearance.HeaderOpacity;
            SelectedComponentCornerRadiusSlider.Value = cornerRadius;
            SelectedComponentWidthEditor.Text = $"{placement.Width:0.#}";
            SelectedComponentHeightEditor.Text = $"{placement.Height:0.#}";
            SelectedComponentDensitySelector.SelectedIndex = component.Density switch
            {
                DesktopInformationDensity.Comfortable => 0,
                DesktopInformationDensity.Compact => 2,
                _ => 1
            };
            // The segment shows which material this card wears; custom colours read as
            // the nearer of light and dark glass.
            var inferredLook = InferLook(appearance);
            ComponentLookLightRadio.IsChecked = inferredLook == GlassMode.Light;
            ComponentLookDarkRadio.IsChecked = inferredLook == GlassMode.Dark;
            ComponentLookClearRadio.IsChecked = inferredLook == GlassMode.Clear;
            RefreshComponentColorChips();
            UpdateComponentStyleValueText();
            SelectedComponentHeadingText.Text =
                _selectedComponentEntry?.Name ?? DesktopExperienceRules.GetComponentName(kind);
        }
        finally
        {
            _loadingComponentEditor = false;
        }
    }

    private void ScheduleComponentApply()
    {
        if (_loadingComponentEditor || _selectedComponentEntry?.Kind is null)
        {
            return;
        }
        _componentApplyTimer.Stop();
        _componentApplyTimer.Start();
    }

    /// <summary>Applies any change still waiting for its typing pause.</summary>
    public void CommitPendingChanges()
    {
        CommitPendingTitleEdits();
        if (_componentApplyTimer.IsEnabled)
        {
            _componentApplyTimer.Stop();
            ApplySelectedComponent(refreshList: false);
        }
        if (_displaySettingsTimer.IsEnabled)
        {
            _displaySettingsTimer.Stop();
            ApplyDisplaySettings();
        }
    }

    private void ComponentEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        // The swatches follow the boxes so a typed colour shows before it applies.
        RefreshComponentColorChips();
        ScheduleComponentApply();
    }

    /// <summary>
    /// Duration boxes for the focus card. Parsed leniently: a half-typed number is simply
    /// ignored, and out-of-range values are clamped by <see cref="FocusAssistantRules"/>.
    /// </summary>
    private void FocusSetting_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingComponentEditor || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant)
        {
            return;
        }

        var focus = _maintenance.FocusAssistant();
        var before = (focus.CountdownSeconds, focus.FocusMinutes, focus.ShortBreakMinutes,
            focus.LongBreakMinutes);

        if (double.TryParse(FocusCountdownMinutesEditor.Text.Trim(), out var countdownMinutes))
        {
            focus.CountdownSeconds = Math.Clamp(
                (int)Math.Round(countdownMinutes * 60d), 5, FocusAssistantRules.MaxCountdownSeconds);
            if (!focus.CountdownRunning)
            {
                focus.CountdownRemainingSeconds = focus.CountdownSeconds;
            }
        }
        if (int.TryParse(FocusMinutesEditor.Text.Trim(), out var focusMinutes))
        {
            focus.FocusMinutes = Math.Clamp(focusMinutes, 1, 180);
        }
        if (int.TryParse(ShortBreakMinutesEditor.Text.Trim(), out var shortBreakMinutes))
        {
            focus.ShortBreakMinutes = Math.Clamp(shortBreakMinutes, 1, 60);
        }
        if (int.TryParse(LongBreakMinutesEditor.Text.Trim(), out var longBreakMinutes))
        {
            focus.LongBreakMinutes = Math.Clamp(longBreakMinutes, 1, 120);
        }

        FocusAssistantRules.Normalize(focus);
        var after = (focus.CountdownSeconds, focus.FocusMinutes, focus.ShortBreakMinutes,
            focus.LongBreakMinutes);
        if (before == after)
        {
            return;
        }
        if (!focus.PhaseRunning)
        {
            focus.PhaseRemainingSeconds = FocusAssistantRules.PhaseSeconds(focus, focus.Phase);
        }
        _maintenance.SaveFocusAssistant();
        ComponentSettingsStatusText.Text = "已保存“计时”设置";
    }

    /// <summary>
    /// One editor line per repeating reminder: its name, its cycle in minutes and a delete button.
    /// The rows are built here rather than in XAML because the list length is up to the user.
    /// </summary>
    private void RebuildFocusReminderRows(FocusAssistantState focus)
    {
        FocusReminderList.Children.Clear();
        foreach (var reminder in focus.Reminders)
        {
            // One aligned line per reminder: name, interval, loop count, delete all sit on the same
            // baseline, and today's count is a line under them. The boxes live in their own grid so
            // the columns line up down the page; the count line stays outside that grid because a
            // wrapping TextBlock spanning auto-sized columns measures as one line and then gets
            // clipped by the row it was measured into.
            var boxes = new Grid();
            boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = new TextBox
            {
                Width = 170,
                Text = reminder.Name,
                Tag = $"name:{reminder.Id}",
                VerticalContentAlignment = VerticalAlignment.Center,
                // The state keeps names to 12 characters; stopping the typing here beats silently
                // trimming what the user sees.
                MaxLength = FocusAssistantRules.MaxReminderNameLength,
                ToolTip = "提醒的名字"
            };
            AutomationProperties.SetName(nameBox, $"提醒名称（{reminder.Name}）");
            nameBox.TextChanged += FocusReminderText_Changed;

            var everyLabel = new TextBlock
            {
                Text = "每",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
                Opacity = 0.7
            };

            var intervalBox = new TextBox
            {
                Width = 60,
                Margin = new Thickness(6, 0, 0, 0),
                Text = reminder.IntervalMinutes.ToString(),
                Tag = $"interval:{reminder.Id}",
                VerticalContentAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                ToolTip = $"每几分钟提醒一次（{FocusAssistantRules.MinIntervalMinutes}–{FocusAssistantRules.MaxIntervalMinutes}）"
            };
            AutomationProperties.SetName(intervalBox, $"提醒间隔分钟（{reminder.Name}）");
            intervalBox.TextChanged += FocusReminderText_Changed;
            // A clamped interval is written to the state, not the box; snap the box back to the
            // stored value once the user leaves it, so what is shown is what is saved.
            intervalBox.LostFocus += (_, _) =>
            {
                if (_loadingComponentEditor) return;
                var stored = focus.Reminders.Find(item =>
                    string.Equals(item.Id, reminder.Id, StringComparison.Ordinal));
                if (stored is not null) intervalBox.Text = stored.IntervalMinutes.ToString();
            };

            var minuteLabel = new TextBlock
            {
                Text = "分钟",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Opacity = 0.7
            };

            var intervalStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            intervalStack.Children.Add(everyLabel);
            intervalStack.Children.Add(intervalBox);
            intervalStack.Children.Add(minuteLabel);
            Grid.SetColumn(intervalStack, 1);

            var cyclingLabel = new TextBlock
            {
                Text = "循环",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 0, 0),
                Opacity = 0.7
            };

            var repeatBox = new TextBox
            {
                Width = 52,
                Margin = new Thickness(6, 0, 0, 0),
                Text = reminder.RepeatTimes.ToString(),
                Tag = $"repeat:{reminder.Id}",
                VerticalContentAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                ToolTip = "每天提醒几次；0 表示一直循环"
            };
            AutomationProperties.SetName(repeatBox, $"循环次数（{reminder.Name}）");
            repeatBox.TextChanged += FocusReminderText_Changed;
            // Same snap-back as the interval: the stored value is what the card actually uses.
            repeatBox.LostFocus += (_, _) =>
            {
                if (_loadingComponentEditor) return;
                var stored = focus.Reminders.Find(item =>
                    string.Equals(item.Id, reminder.Id, StringComparison.Ordinal));
                if (stored is not null) repeatBox.Text = stored.RepeatTimes.ToString();
            };

            var timesLabel = new TextBlock
            {
                Text = "次",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Opacity = 0.7
            };

            var loopStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            loopStack.Children.Add(cyclingLabel);
            loopStack.Children.Add(repeatBox);
            loopStack.Children.Add(timesLabel);
            Grid.SetColumn(loopStack, 2);

            var remove = new Button
            {
                Content = "删除",
                Margin = new Thickness(16, 0, 0, 0),
                Padding = new Thickness(10, 3, 10, 3),
                Tag = reminder.Id,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = focus.Reminders.Count > 1
            };
            AutomationProperties.SetName(remove, $"删除提醒（{reminder.Name}）");
            remove.Click += FocusReminderRemove_Click;
            Grid.SetColumn(remove, 3);

            var countLabel = new TextBlock
            {
                Text = reminder.RepeatTimes > 0
                    ? $"今日已提醒 {reminder.FiredToday}/{reminder.RepeatTimes} 次"
                    : $"今日 {reminder.TodayCount} 次 · 循环填 0 表示不限",
                Margin = new Thickness(0, 6, 0, 0),
                Opacity = 0.55,
                TextWrapping = TextWrapping.Wrap
            };
            // Same size as the row's own description line, so the count reads as a note under the boxes.
            if (TryFindResource("CaptionStyle") is Style captionStyle)
            {
                countLabel.Style = captionStyle;
                countLabel.Opacity = 0.55;
            }

            boxes.Children.Add(nameBox);
            boxes.Children.Add(intervalStack);
            boxes.Children.Add(loopStack);
            boxes.Children.Add(remove);

            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            row.Children.Add(boxes);
            row.Children.Add(countLabel);
            FocusReminderList.Children.Add(row);
        }

        FocusReminderAddButton.IsEnabled = focus.Reminders.Count < FocusAssistantRules.MaxReminders;
    }

    private void FocusReminderText_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loadingComponentEditor
            || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant
            || sender is not TextBox { Tag: string tag } box)
        {
            return;
        }

        var separator = tag.IndexOf(':');
        if (separator <= 0) return;
        var field = tag[..separator];
        var id = tag[(separator + 1)..];

        var focus = _maintenance.FocusAssistant();
        var reminder = focus.Reminders.Find(item => string.Equals(item.Id, id, StringComparison.Ordinal));
        if (reminder is null) return;

        if (field == "name")
        {
            reminder.Name = box.Text;
        }
        else if (field == "repeat")
        {
            if (!int.TryParse(box.Text.Trim(), out var times)) return;
            reminder.RepeatTimes = Math.Clamp(times, 0, FocusAssistantRules.MaxRepeatTimes);
            // Typing a smaller loop than today's count ends today's loop instead of leaving the
            // reminder waiting for a firing that can never be counted.
            if (FocusAssistantRules.IsReminderExhausted(reminder))
            {
                reminder.NextAt = null;
            }
        }
        else if (int.TryParse(box.Text.Trim(), out var minutes))
        {
            reminder.IntervalMinutes = Math.Clamp(minutes, FocusAssistantRules.MinIntervalMinutes,
                FocusAssistantRules.MaxIntervalMinutes);
        }
        else
        {
            return;
        }

        FocusAssistantRules.Normalize(focus);
        _maintenance.SaveFocusAssistant();
        ComponentSettingsStatusText.Text = "已保存“循环提醒”设置";

        // The screen-reader labels are written when the row is built; keep them in step with the
        // name that was just typed so the row can still be found by its current name. The row now
        // holds two lines of boxes, so the whole row is searched rather than the line the box is on.
        UpdateFocusReminderRowNames(reminder);
    }

    private void UpdateFocusReminderRowNames(FocusReminder reminder)
    {
        foreach (var row in FocusReminderList.Children.OfType<Panel>())
        {
            var boxes = CollectTextBoxes(row).ToList();
            var ownsRow = boxes.Any(box => box.Tag is string tag
                && tag.EndsWith(reminder.Id, StringComparison.Ordinal));
            if (!ownsRow) continue;

            foreach (var box in boxes)
            {
                if (box.Tag is not string tag) continue;
                AutomationProperties.SetName(box, tag switch
                {
                    var value when value.StartsWith("interval:", StringComparison.Ordinal) => $"提醒间隔分钟（{reminder.Name}）",
                    var value when value.StartsWith("repeat:", StringComparison.Ordinal) => $"循环次数（{reminder.Name}）",
                    _ => $"提醒名称（{reminder.Name}）"
                });
            }
            return;
        }
    }

    /// <summary>Every TextBox inside one reminder row, however deeply nested.</summary>
    private static IEnumerable<TextBox> CollectTextBoxes(DependencyObject parent)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
            if (child is TextBox box)
            {
                yield return box;
                continue;
            }
            foreach (var nested in CollectTextBoxes(child))
            {
                yield return nested;
            }
        }
    }

    /// <summary>
    /// Writes one kind of usage log to a CSV the user picks. Each of the three timers exports on
    /// its own so a record can be handed on without the other two mixed in.
    /// </summary>
    private void FocusExport_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant
            || sender is not Button { Tag: string tag })
        {
            return;
        }

        var kind = tag switch
        {
            "Pomodoro" => FocusUsageKind.Pomodoro,
            "Reminder" => FocusUsageKind.Reminder,
            _ => FocusUsageKind.Countdown
        };
        var focus = _maintenance.FocusAssistant();
        var label = FocusUsageRules.KindLabel(kind);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = $"导出{label}使用记录",
            Filter = "CSV 表格 (*.csv)|*.csv",
            InitialDirectory = Directory.Exists(desktop) ? desktop : string.Empty,
            FileName = $"计时-{label}记录-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            DefaultExt = ".csv",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            // A BOM keeps Excel from reading the Chinese columns as mojibake.
            File.WriteAllText(dialog.FileName, FocusUsageRules.ToCsv(focus, kind), new System.Text.UTF8Encoding(true));
            var rows = FocusUsageRules.Count(focus, kind);
            FocusExportStatusText.Text = rows == 0
                ? $"已导出 {Path.GetFileName(dialog.FileName)}，目前还没有{label}记录。"
                : $"已导出 {rows} 条{label}记录到 {Path.GetFileName(dialog.FileName)}。";
            FocusExportStatusText.Visibility = Visibility.Visible;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            FocusExportStatusText.Text = $"导出失败：{exception.Message}";
            FocusExportStatusText.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// Every "time is up" option on this page edits the same component, so the guard and the save
    /// live in one place instead of being repeated by each checkbox.
    /// </summary>
    private bool TryEditFocusAlert(out FocusAssistantState focus)
    {
        focus = null!;
        if (_loadingComponentEditor || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant)
        {
            return false;
        }
        focus = _maintenance.FocusAssistant();
        return true;
    }

    private void SaveFocusAlertEdit(string status)
    {
        _maintenance.SaveFocusAssistant();
        ComponentSettingsStatusText.Text = status;
    }

    private void FocusAlertSound_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus)) return;
        focus.AlertSound = FocusAlertSoundCheckBox.IsChecked == true;
        SaveFocusAlertEdit(focus.AlertSound ? "已开启时间到提示音" : "已关闭时间到提示音");
    }

    private void FocusAlertColor_Click(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus)) return;
        if (sender is not FrameworkElement { Tag: string key }) return;

        focus.AlertGlowColor = FocusAlertPalette.Normalize(key);
        SaveFocusAlertEdit($"闪光颜色：{FocusAlertPalette.Label(focus.AlertGlowColor)}");
        UpdateFocusAlertSwatches(focus.AlertGlowColor);
    }

    /// <summary>
    /// Draws the selected ring around one colour dot. The ring uses the row's own text colour so it
    /// stays visible on both the light and the dark settings surface.
    /// </summary>
    private void UpdateFocusAlertSwatches(string key)
    {
        foreach (var (swatchKey, dot) in FocusAlertSwatchDots())
        {
            var selected = swatchKey == key;
            dot.BorderBrush = selected ? FocusAlertColorRow.Foreground : Brushes.Transparent;
            dot.BorderThickness = selected ? new Thickness(2d) : new Thickness(0d);
        }
    }

    private IEnumerable<(string Key, Border Dot)> FocusAlertSwatchDots()
    {
        yield return ("red", FocusSwatchDotRed);
        yield return ("orange", FocusSwatchDotOrange);
        yield return ("yellow", FocusSwatchDotYellow);
        yield return ("green", FocusSwatchDotGreen);
        yield return ("cyan", FocusSwatchDotCyan);
        yield return ("blue", FocusSwatchDotBlue);
        yield return ("purple", FocusSwatchDotPurple);
        yield return ("white", FocusSwatchDotWhite);
    }

    private void FocusAlertGlow_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus)) return;
        focus.AlertGlow = FocusAlertGlowCheckBox.IsChecked == true;
        SaveFocusAlertEdit(focus.AlertGlow ? "时间到会闪卡片边缘" : "时间到不再闪卡片边缘");
    }

    private void FocusAlertTopMost_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus)) return;
        focus.AlertTopMost = FocusAlertTopMostCheckBox.IsChecked == true;
        SaveFocusAlertEdit(focus.AlertTopMost ? "时间到会把卡片临时提到最前面" : "时间到不改变卡片层级");
    }

    private void FocusQuietHours_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus)) return;
        focus.QuietHoursEnabled = FocusQuietHoursCheckBox.IsChecked == true;
        // Switching it on re-lays every reminder's next due instant, so a reminder that is already
        // sitting inside tonight's window moves to the morning right away.
        foreach (var reminder in focus.Reminders.Where(item => !item.Paused))
        {
            reminder.NextAt = FocusAssistantRules.NextReminderAt(DateTimeOffset.Now, reminder.IntervalMinutes, focus);
        }
        SaveFocusAlertEdit(focus.QuietHoursEnabled
            ? "已开启静默时间：22:00–08:00 不提醒"
            : "已关闭静默时间：按间隔一直提醒");
    }

    private void FocusReminderAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant) return;
        var focus = _maintenance.FocusAssistant();
        if (focus.Reminders.Count >= FocusAssistantRules.MaxReminders) return;
        FocusAssistantRules.AddReminder(focus, DateTimeOffset.Now);
        FocusAssistantRules.Normalize(focus);
        _maintenance.SaveFocusAssistant();
        ReloadFocusReminderRows(focus);
        ComponentSettingsStatusText.Text = "已添加一个循环提醒";
    }

    private void FocusReminderRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }
            || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant)
        {
            return;
        }

        var focus = _maintenance.FocusAssistant();
        FocusAssistantRules.RemoveReminder(focus, id);
        FocusAssistantRules.Normalize(focus);
        _maintenance.SaveFocusAssistant();
        ReloadFocusReminderRows(focus);
        ComponentSettingsStatusText.Text = "已删除该循环提醒";
    }

    private void ReloadFocusReminderRows(FocusAssistantState focus)
    {
        _loadingComponentEditor = true;
        try
        {
            RebuildFocusReminderRows(focus);
        }
        finally
        {
            _loadingComponentEditor = false;
        }
    }

    private const string DefaultFontLabel = "默认（界面字体）";

    private void ComponentFont_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingComponentEditor && _selectedComponentEntry?.Kind is not null)
        {
            _componentApplyTimer.Stop();
            ApplySelectedComponent(refreshList: false);
        }
    }

    // One card takes light glass, dark glass or no backing without changing the others.
    // The segmented radios also show the current material while the editor loads.
    private void ComponentLook_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingComponentEditor
            || sender is not FrameworkElement { Tag: string tag }
            || !Enum.TryParse<GlassMode>(tag, out var mode))
        {
            return;
        }

        var look = CardLook(mode, _maintenance.Style, SelectedComponentOpacitySlider.Value);
        SelectedComponentBackgroundColorEditor.Text = look.BackgroundColor;
        SelectedComponentTextColorEditor.Text = look.TextColor;
        SelectedComponentOpacitySlider.Value = look.BackgroundOpacity;
        SelectedComponentHeaderColorEditor.Text = look.HeaderColor;
        SelectedComponentHeaderOpacitySlider.Value = look.HeaderOpacity;
        _componentApplyTimer.Stop();
        ApplySelectedComponent(refreshList: false);
    }

    /// <summary>
    /// The colours of one card in a material, keeping the card's opacity when it has a
    /// visible body and falling back to the shared glass density when it had none.
    /// </summary>
    internal static GlassAppearance CardLook(GlassMode mode, DesktopStyleState shared, double currentOpacity)
    {
        var density = mode == GlassMode.Clear || currentOpacity >= 0.05d ? currentOpacity : shared.GlassDensity;
        return DesktopStyleRules.Appearance(new DesktopStyleState
        {
            Glass = mode,
            Palette = shared.Palette,
            GlassDensity = density,
            TextInk = TextInk.Auto
        });
    }

    /// <summary>
    /// Which material a card currently wears, for the segment control's checked state;
    /// a custom colour reads as whichever of light or dark glass it is closest to.
    /// </summary>
    internal static GlassMode InferLook(WidgetAppearanceState look)
    {
        if (string.IsNullOrWhiteSpace(look.BackgroundColor) || look.BackgroundOpacity < 0.05d)
        {
            return GlassMode.Clear;
        }

        try
        {
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter
                .ConvertFromString(look.BackgroundColor)!;
            var luminance = (0.2126d * color.R + 0.7152d * color.G + 0.0722d * color.B) / 255d;
            return luminance > 0.5d ? GlassMode.Light : GlassMode.Dark;
        }
        catch (FormatException)
        {
            return GlassMode.Light;
        }
    }

    // A colour dialog for one card's own colour field; cancel keeps the typed value.
    private void ComponentColorPicker_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string target })
        {
            return;
        }

        var editor = target switch
        {
            "Background" => SelectedComponentBackgroundColorEditor,
            "Header" => SelectedComponentHeaderColorEditor,
            _ => SelectedComponentTextColorEditor
        };
        var current = System.Windows.Media.Colors.White;
        try
        {
            if (!string.IsNullOrWhiteSpace(editor.Text))
            {
                current = (System.Windows.Media.Color)System.Windows.Media.ColorConverter
                    .ConvertFromString(editor.Text)!;
            }
        }
        catch (FormatException)
        {
        }

        if (!NativeColorDialog.TryPickColor(this, current, out var chosen))
        {
            return;
        }

        editor.Text = chosen;
    }

    private void RefreshComponentColorChips()
    {
        if (SelectedComponentTextColorChip is null)
        {
            return;
        }

        SetColorChip(SelectedComponentTextColorChip, SelectedComponentTextColorEditor.Text);
        SetColorChip(SelectedComponentBackgroundChip, SelectedComponentBackgroundColorEditor.Text);
        SetColorChip(SelectedComponentHeaderChip, SelectedComponentHeaderColorEditor.Text);
    }

    private static void SetColorChip(Border chip, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            chip.Background = null;
            return;
        }

        try
        {
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(value)!;
            var brush = new System.Windows.Media.SolidColorBrush(color);
            brush.Freeze();
            chip.Background = brush;
        }
        catch (FormatException)
        {
            // Keep the last valid swatch while a colour is still being typed.
        }
    }

    private void ComponentDensity_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingComponentEditor && _selectedComponentEntry?.Kind is not null)
        {
            _componentApplyTimer.Stop();
            ApplySelectedComponent(refreshList: false);
        }
    }

    // Showing or locking a card changes its label in the list, so the list is refreshed.
    private void ComponentToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingComponentEditor && _selectedComponentEntry?.Kind is not null)
        {
            _componentApplyTimer.Stop();
            ApplySelectedComponent(refreshList: true);
        }
    }

    private void DisplaySettings_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _loadingDisplaySettings)
        {
            return;
        }
        _displaySettingsTimer.Stop();
        if (sender is CheckBox)
        {
            ApplyDisplaySettings();
        }
        else
        {
            _displaySettingsTimer.Start();
        }
    }

    private void ClockSettings_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _loadingDisplaySettings)
        {
            return;
        }
        _displaySettingsTimer.Stop();
        ApplyDisplaySettings();
    }

    // The quick-launch icons being edited. An added icon stays here until it has a
    // location; the saved list only holds icons that open something.
    private List<QuickPlaceState> _quickPlaces = [];
    private bool _loadingQuickPlace;

    private sealed record QuickPlaceRow(string Glyph, string Name, string Target);

    private void ReloadQuickPlaces()
    {
        _quickPlaces = GetActiveQuickPlaces()
            .Select(item => new QuickPlaceState { Icon = item.Icon, Name = item.Name, Target = item.Target })
            .ToList();
        ShowQuickPlaces(0);
    }

    private void ShowQuickPlaces(int select)
    {
        QuickPlaceList.ItemsSource = _quickPlaces
            .Select(item => new QuickPlaceRow(QuickPlaceRules.GetIcon(item.Icon).Glyph, item.Name, DescribeTarget(item.Target)))
            .ToList();
        QuickPlaceIconPicker.ItemsSource ??= QuickPlaceRules.Icons;
        QuickPlaceList.SelectedIndex = _quickPlaces.Count == 0 ? -1 : Math.Clamp(select, 0, _quickPlaces.Count - 1);
        LoadQuickPlaceEditor();
    }

    private static string DescribeTarget(string target) => target switch
    {
        "" => "（还没有选择位置）",
        _ when target.StartsWith(QuickPlaceRules.KnownPrefix, StringComparison.OrdinalIgnoreCase) =>
            $"系统{QuickPlaceRules.GetIcon(target[QuickPlaceRules.KnownPrefix.Length..]).Name}文件夹",
        _ when target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) => "系统位置",
        _ => target
    };

    private QuickPlaceState? SelectedQuickPlace =>
        QuickPlaceList.SelectedIndex is var index && index >= 0 && index < _quickPlaces.Count ? _quickPlaces[index] : null;

    private void LoadQuickPlaceEditor()
    {
        _loadingQuickPlace = true;
        var item = SelectedQuickPlace;
        QuickPlaceEditor.IsEnabled = item is not null;
        QuickPlaceIconPicker.SelectedItem = item is null ? null : QuickPlaceRules.GetIcon(item.Icon);
        QuickPlaceNameEditor.Text = item?.Name ?? string.Empty;
        QuickPlaceTargetEditor.Text = item is null || item.Target.StartsWith(QuickPlaceRules.KnownPrefix, StringComparison.OrdinalIgnoreCase)
            || item.Target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            ? DescribeTarget(item?.Target ?? string.Empty)
            : item.Target;
        _loadingQuickPlace = false;
    }

    private void SaveQuickPlaces()
    {
        var index = QuickPlaceList.SelectedIndex;
        SaveActiveQuickPlaces(_quickPlaces
            .Select(item => new QuickPlaceState { Icon = item.Icon, Name = item.Name, Target = item.Target })
            .ToList());
        ShowQuickPlaces(index);
        ComponentSettingsStatusText.Text = "快捷入口已更新";
    }

    private void QuickPlaceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingQuickPlace)
        {
            LoadQuickPlaceEditor();
        }
    }

    private void QuickPlaceIcon_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingQuickPlace || SelectedQuickPlace is not { } item || QuickPlaceIconPicker.SelectedItem is not QuickPlaceIcon icon)
        {
            return;
        }
        item.Icon = icon.Key;
        SaveQuickPlaces();
    }

    private void QuickPlaceName_Commit(object sender, RoutedEventArgs e)
    {
        if (_loadingQuickPlace || SelectedQuickPlace is not { } item || item.Name == QuickPlaceNameEditor.Text.Trim())
        {
            return;
        }
        item.Name = QuickPlaceNameEditor.Text.Trim();
        SaveQuickPlaces();
    }

    // A typed path replaces the location; the friendly text shown for a system place is
    // left alone.
    private void QuickPlaceTarget_Commit(object sender, RoutedEventArgs e)
    {
        var text = QuickPlaceTargetEditor.Text.Trim().Trim('"');
        if (_loadingQuickPlace || SelectedQuickPlace is not { } item || text.Length == 0
            || text == item.Target || text == DescribeTarget(item.Target))
        {
            return;
        }
        item.Target = text;
        SaveQuickPlaces();
    }

    private void QuickPlaceEditor_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
        {
            return;
        }
        if (ReferenceEquals(sender, QuickPlaceNameEditor))
        {
            QuickPlaceName_Commit(sender, e);
        }
        else
        {
            QuickPlaceTarget_Commit(sender, e);
        }
        e.Handled = true;
    }

    private void QuickPlaceChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedQuickPlace is not { } item)
        {
            return;
        }
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择快捷入口打开的文件夹" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        SetQuickPlaceTarget(item, dialog.FolderName, Path.GetFileName(dialog.FolderName.TrimEnd(Path.DirectorySeparatorChar)));
    }

    private void QuickPlaceChooseFile_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedQuickPlace is not { } item)
        {
            return;
        }
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择快捷入口打开的程序或文件",
            Filter = "程序 (*.exe;*.lnk)|*.exe;*.lnk|所有文件 (*.*)|*.*",
            DereferenceLinks = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        var name = Path.GetExtension(dialog.FileName).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            ? BingLan.App.Dock.DockAppResolver.GetFileDescription(dialog.FileName) ?? Path.GetFileNameWithoutExtension(dialog.FileName)
            : Path.GetFileNameWithoutExtension(dialog.FileName);
        SetQuickPlaceTarget(item, dialog.FileName, name);
    }

    // A new icon takes the chosen item's name; a named one keeps the name it was given.
    private void SetQuickPlaceTarget(QuickPlaceState item, string target, string name)
    {
        if (item.Target.Length == 0 && name.Length > 0)
        {
            item.Name = name[..Math.Min(name.Length, QuickPlaceRules.MaximumNameLength)];
        }
        item.Target = target;
        SaveQuickPlaces();
    }

    private void QuickPlaceAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_quickPlaces.Count >= QuickPlaceRules.MaximumItems)
        {
            ComponentSettingsStatusText.Text = $"快捷入口最多 {QuickPlaceRules.MaximumItems} 个";
            return;
        }
        _quickPlaces.Add(new QuickPlaceState { Icon = QuickPlaceRules.FolderIcon, Name = "新入口", Target = string.Empty });
        ShowQuickPlaces(_quickPlaces.Count - 1);
        ComponentSettingsStatusText.Text = "选择图标，再用“选文件夹…”或“选程序或文件…”指定位置";
    }

    private void QuickPlaceRemove_Click(object sender, RoutedEventArgs e)
    {
        if (QuickPlaceList.SelectedIndex is var index and >= 0 && index < _quickPlaces.Count)
        {
            _quickPlaces.RemoveAt(index);
            SaveQuickPlaces();
            ShowQuickPlaces(index);
        }
    }

    private void QuickPlaceUp_Click(object sender, RoutedEventArgs e) => MoveQuickPlace(-1);

    private void QuickPlaceDown_Click(object sender, RoutedEventArgs e) => MoveQuickPlace(1);

    private void MoveQuickPlace(int offset)
    {
        var index = QuickPlaceList.SelectedIndex;
        var target = index + offset;
        if (index < 0 || target < 0 || target >= _quickPlaces.Count)
        {
            return;
        }
        ReorderQuickPlace(index, target);
    }

    private void QuickPlaceReset_Click(object sender, RoutedEventArgs e)
    {
        _quickPlaces = QuickPlaceRules.CreateDefaults();
        SaveQuickPlaces();
        ShowQuickPlaces(0);
    }

    private bool _loadingDivider;

    private void ClockDivider_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDivider || ClockDividerThicknessText is null)
        {
            return;
        }
        var activeExperience = ActiveDesktopExperience;
        var clock = activeExperience.GetComponent(DesktopComponentKind.TimeDate);
        clock.ShowDivider = ClockDividerCheckBox.IsChecked == true;
        clock.DividerThickness = ClockDividerThicknessSlider.Value;
        ClockDividerThicknessText.Text = $"{clock.DividerThickness:0.#} px";
        ApplyActiveDesktopExperience(activeExperience);
        DisplaySettingsStatusText.Text = "已保存";
    }

    private void ApplyDisplaySettings()
    {
        var greetingName = GreetingNameEditor.Text.Trim();
        var use24HourClock = Use24HourClockCheckBox.IsChecked == true;
        _informationState.GreetingName = greetingName;
        _informationState.ShowTimeOfDayGreeting = ShowTimeOfDayGreetingCheckBox.IsChecked == true;
        _informationState.Use24HourClock = use24HourClock;
        _informationState.ShowDate = ShowClockDateCheckBox.IsChecked == true;
        _informationState.ShowLunarDate = ShowClockLunarDateCheckBox.IsChecked == true;
        ShowClockLunarDateCheckBox.IsEnabled = _informationState.ShowDate;
        if (ClockLayoutSelector.SelectedItem is ComboBoxItem { Tag: string layoutTag }
            && Enum.TryParse<ClockLayoutPreset>(layoutTag, out var clockLayout))
        {
            _informationState.ClockLayout = ClockLayoutRules.CoercePreset(clockLayout);
        }
        if (ClockAlignmentSelector.SelectedItem is ComboBoxItem { Tag: string alignmentTag }
            && Enum.TryParse<ClockHorizontalAlignment>(alignmentTag, out var alignment))
        {
            _informationState.ClockAlignment = alignment;
        }

        _applyDisplaySettings(greetingName, use24HourClock);
        foreach (var information in _widgetProvider().OfType<InformationWidgetWindow>())
        {
            information.ApplyDesktopExperience(GetExperienceForInformationWindow(information));
            information.RefreshConfiguredValues(false);
        }
        DisplaySettingsStatusText.Text = "已保存";
    }

    private void ComponentStyleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loadingComponentEditor &&
            SelectedComponentFontScaleSlider is not null &&
            SelectedComponentFontScaleValueText is not null &&
            SelectedComponentOpacitySlider is not null &&
            SelectedComponentOpacityValueText is not null &&
            SelectedComponentHeaderOpacitySlider is not null &&
            SelectedComponentHeaderOpacityValueText is not null &&
            SelectedComponentCornerRadiusSlider is not null &&
            SelectedComponentCornerRadiusValueText is not null)
        {
            UpdateComponentStyleValueText();
            ScheduleComponentApply();
        }
    }

    private void UpdateComponentStyleValueText()
    {
        SelectedComponentFontScaleValueText.Text =
            $"{SelectedComponentFontScaleSlider.Value * 100:0}%";
        SelectedComponentOpacityValueText.Text =
            $"{SelectedComponentOpacitySlider.Value * 100:0}%";
        SelectedComponentHeaderOpacityValueText.Text =
            $"{SelectedComponentHeaderOpacitySlider.Value * 100:0}%";
        SelectedComponentCornerRadiusValueText.Text =
            $"{SelectedComponentCornerRadiusSlider.Value:0}px";
    }

    private void QuickTextColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string color })
        {
            SelectedComponentTextColorEditor.Text = color;
        }
    }

    private void QuickBackgroundColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string color })
        {
            SelectedComponentBackgroundColorEditor.Text = color;
        }
    }

    private void QuickHeaderColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string color })
        {
            SelectedComponentHeaderColorEditor.Text = color;
        }
    }

    private void ApplySelectedComponent(bool refreshList)
    {
        if (_selectedComponentEntry?.Kind is not { } kind)
        {
            return;
        }

        var activeExperience = ActiveDesktopExperience;
        var component = activeExperience.GetComponent(kind);
        var density = SelectedComponentDensitySelector.SelectedIndex switch
        {
            0 => DesktopInformationDensity.Comfortable,
            2 => DesktopInformationDensity.Compact,
            _ => DesktopInformationDensity.Standard
        };
        var (minimumWidth, minimumHeight) = GetMinimumComponentSize(
            kind,
            SelectedComponentFontScaleSlider.Value,
            density,
            component.ShowPeripheralBatteryHeader);
        var fontFamily = SelectedComponentFontPicker.SelectedItem is string font && font != DefaultFontLabel
            ? font
            : null;

        if (kind == DesktopComponentKind.Todo
            && IsSecondaryTodoWindow(_selectedComponentEntry.Window, out var secondaryTodo))
        {
            var visibilityChanged = component.IsVisible != (SelectedComponentVisibleCheckBox.IsChecked == true);
            component.IsVisible = SelectedComponentVisibleCheckBox.IsChecked == true;
            var todoState = secondaryTodo.State;
            todoState.FontScale = SelectedComponentFontScaleSlider.Value;
            todoState.FontFamily = fontFamily;
            todoState.Appearance.TextColor = WidgetAppearanceRules.CoerceTextColor(
                SelectedComponentTextColorEditor.Text);
            todoState.Appearance.BackgroundColor = WidgetAppearanceRules.CoerceBackgroundColor(
                SelectedComponentBackgroundColorEditor.Text);
            todoState.Appearance.BackgroundOpacity =
                WidgetAppearanceRules.CoerceBackgroundOpacity(
                    SelectedComponentOpacitySlider.Value);
            todoState.Appearance.HeaderColor = WidgetAppearanceRules.CoerceHeaderColor(
                SelectedComponentHeaderColorEditor.Text);
            todoState.Appearance.HeaderOpacity =
                WidgetAppearanceRules.CoerceHeaderOpacity(
                    SelectedComponentHeaderOpacitySlider.Value);
            todoState.CornerRadius = SelectedComponentCornerRadiusSlider.Value;
            todoState.Placement.Width = ParseSize(
                SelectedComponentWidthEditor.Text,
                todoState.Placement.Width,
                minimumWidth,
                1600d);
            todoState.Placement.Height = ParseSize(
                SelectedComponentHeightEditor.Text,
                todoState.Placement.Height,
                minimumHeight,
                1200d);

            secondaryTodo.SetWidgetBackgroundColor(todoState.Appearance.BackgroundColor);
            secondaryTodo.SetWidgetBackgroundOpacity(todoState.Appearance.BackgroundOpacity);
            secondaryTodo.SetWidgetHeaderColor(todoState.Appearance.HeaderColor);
            secondaryTodo.SetWidgetHeaderOpacity(todoState.Appearance.HeaderOpacity);
            secondaryTodo.SetWidgetTextColor(todoState.Appearance.TextColor);
            secondaryTodo.SetContentFontScale(todoState.FontScale);
            secondaryTodo.SetContentFontFamily(todoState.FontFamily);
            secondaryTodo.WidgetCornerRadius = todoState.CornerRadius;
            secondaryTodo.ApplyPlacement(todoState.Placement, SelectedComponentLockedCheckBox.IsChecked == true);
            if (visibilityChanged)
            {
                ApplyActiveDesktopExperience(activeExperience);
            }
            _applyWidgetLock(secondaryTodo, SelectedComponentLockedCheckBox.IsChecked == true);
        }
        else
        {
            component.IsVisible = SelectedComponentVisibleCheckBox.IsChecked == true;
            component.FontScale = SelectedComponentFontScaleSlider.Value;
            if (kind == DesktopComponentKind.AudioVisualizer)
            {
                component.SpectrumBarWidth = SpectrumBarWidthSlider.Value;
                component.SpectrumStyle = (AudioSpectrumStyle)SpectrumStyleSelector.SelectedIndex;
                component.ShowSpectrumBaseline = SpectrumBaselineCheckBox.IsChecked == true;
                component.SpectrumBaselineThickness = SpectrumBaselineThicknessSlider.Value;
            }
            if (kind == DesktopComponentKind.Weather)
            {
                component.ShowWeatherTopLine = WeatherTopLineCheckBox.IsChecked == true;
            }
            if (kind == DesktopComponentKind.PeripheralBattery)
            {
                component.ShowPeripheralBatteryHeader = PeripheralBatteryHeaderCheckBox.IsChecked == true;
            }
            if (CanKeepCentered(kind))
            {
                component.KeepHorizontallyCentered = SelectedComponentCenteredCheckBox.IsChecked == true;
            }
            component.FontFamily = fontFamily;
            component.Appearance.TextColor = WidgetAppearanceRules.CoerceTextColor(
                SelectedComponentTextColorEditor.Text);
            component.Appearance.BackgroundColor = WidgetAppearanceRules.CoerceBackgroundColor(
                SelectedComponentBackgroundColorEditor.Text);
            component.Appearance.BackgroundOpacity =
                WidgetAppearanceRules.CoerceBackgroundOpacity(
                    SelectedComponentOpacitySlider.Value);
            component.Appearance.HeaderColor = WidgetAppearanceRules.CoerceHeaderColor(
                SelectedComponentHeaderColorEditor.Text);
            component.Appearance.HeaderOpacity =
                WidgetAppearanceRules.CoerceHeaderOpacity(
                    SelectedComponentHeaderOpacitySlider.Value);
            component.CornerRadius = SelectedComponentCornerRadiusSlider.Value;
            var previousWidth = component.Placement.Width;
            var previousHeight = component.Placement.Height;
            component.Placement.Width = ParseSize(
                SelectedComponentWidthEditor.Text,
                component.Placement.Width,
                minimumWidth,
                1600d);
            if (ShouldApplyEditedHeight(SelectedComponentHeightEditor.Text, component.Placement.Height))
            {
                component.Placement.Height = ParseSize(
                    SelectedComponentHeightEditor.Text,
                    component.Placement.Height,
                    minimumHeight,
                    1200d);
            }
            var sizeEdited = Math.Abs(component.Placement.Width - previousWidth) > 0.5d
                || Math.Abs(component.Placement.Height - previousHeight) > 0.5d;
            if (sizeEdited && IsMultiScreenActive)
            {
                if (component.Placement.MonitorLocal is { } editedLocal)
                {
                    editedLocal.WidthDip = component.Placement.Width;
                    editedLocal.HeightDip = component.Placement.Height;
                }
                // Drop only the current arrangement's stale layout entry so MultiScreenHost applies
                // the edited DIP size while preserving saved placements for other monitor arrangements.
                var currentLayoutKey = _multiScreenOptions.Count > 0
                    ? DisplayLayoutRules.Key(_multiScreenOptions.Select(option => (option.Bounds, option.Dpi)))
                    : BingLan.App.Services.WindowScreenRecovery.CurrentLayout();
                component.Placement.DisplayLayouts.RemoveAll(layout =>
                    layout is null || string.Equals(layout.Layout, currentLayoutKey, StringComparison.Ordinal));
            }
            component.Density = density;
            if (_selectedComponentEntry.Window is { } targetWindow)
            {
                component.IsLocked = SelectedComponentLockedCheckBox.IsChecked == true;
                // 先应用组件状态、再应用锁定：ApplyWidgetLock 会触发窗口状态回写，
                // 把窗口当前尺寸写回组件 Placement。放在后面时窗口已拿到上面写入的
                // 新尺寸，回写与设置一致；若本次把卡片设为隐藏导致窗口已关闭，则跳过
                // 窗口回调避免把已退休的副屏窗口误判为主屏。
                ApplyActiveDesktopExperience(activeExperience);
                if (component.IsVisible && !targetWindow.IsClosingOrClosed)
                {
                    _applyWidgetLock(
                        targetWindow,
                        SelectedComponentLockedCheckBox.IsChecked == true);
                }
            }
            else
            {
                component.IsLocked = SelectedComponentLockedCheckBox.IsChecked == true;
                ApplyActiveDesktopExperience(activeExperience);
            }
        }
        ComponentSettingsStatusText.Text = $"已保存“{_selectedComponentEntry.Name}”设置";
        UpdateOwnLookSummary(kind);
        RefreshAppearanceOverrides();
        if (refreshList)
        {
            RefreshComponentList(_selectedComponentEntry.Window, kind);
        }
    }

    /// <summary>
    /// Says in the fold header whether the card follows the shared look, and offers the
    /// way back when it does not. Returns whether the card has its own colours.
    /// </summary>
    private bool UpdateOwnLookSummary(DesktopComponentKind kind)
    {
        var own = kind == DesktopComponentKind.Todo
            && IsSecondaryTodoWindow(_selectedComponentEntry?.Window, out var secondaryTodo)
            ? !DesktopStyleRules.FollowsSharedCardLook(secondaryTodo.State.Appearance, _maintenance.Style)
            : HasOwnLook(kind);
        ComponentOwnLookSummaryText.Text = own
            ? "已独立设置颜色，不跟随全局外观"
            : "跟随全局外观，展开后可为这张卡片独立设置";
        ComponentFollowSharedLookRow.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        ComponentQuickFollowGlobalButton.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        ComponentUnifiedLookGuideRow.Description = FormatUnifiedLookGuideDescription(
            own,
            "时间、问候、天气等桌面卡片");
        return own;
    }

    private bool UpdateSelectedWidgetOwnLookSummary(WidgetWindowBase window)
    {
        var own = !DesktopStyleRules.FollowsSharedCardLook(window.WidgetAppearance, _maintenance.Style);
        SelectedWidgetOwnLookSummaryText.Text = own
            ? "已独立设置颜色，不跟随全局外观"
            : "跟随全局外观，展开后可为这张卡片独立设置";
        SelectedWidgetFollowSharedLookRow.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        SelectedWidgetQuickFollowGlobalButton.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        SelectedWidgetUnifiedLookGuideRow.Description = FormatUnifiedLookGuideDescription(
            own,
            "所有卡片");
        return own;
    }

    private string FormatUnifiedLookGuideDescription(bool own, string scopeNoun)
    {
        var summary = DesktopStyleRules.DescribeSharedLookSummary(_maintenance.Style);
        return own
            ? $"已单独设置颜色，不随全局变化（当前全局：{summary}）。可点右侧恢复跟随，或前往调整全局统一配色"
            : $"当前跟随全局（{summary}）。{scopeNoun}可在“外观样式”页统一改色；单独定制此卡片请展开下方“独立外观”";
    }

    private bool HasOwnLook(DesktopComponentKind kind) =>
        HasOwnLook(ActiveDesktopExperience, kind);

    private bool HasOwnLook(DesktopExperienceState experience, DesktopComponentKind kind) =>
        !DesktopStyleRules.FollowsSharedLook(
            experience.GetComponent(kind),
            _maintenance.Style,
            QuickPlacesWindow.ClearBarOpacity);

    // Gives one card the colours of the shared material again, as applying the global
    // material would.
    private void FollowSharedLook(DesktopComponentKind kind)
    {
        var activeExperience = ActiveDesktopExperience;
        var component = activeExperience.GetComponent(kind);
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
        ApplyActiveDesktopExperience(activeExperience);
        if (_selectedComponentEntry?.Kind == kind)
        {
            _componentApplyTimer.Stop();
            LoadSelectedComponentEditor(kind, _selectedComponentEntry.Window);
            UpdateOwnLookSummary(kind);
        }
        ComponentSettingsStatusText.Text = $"“{DesktopExperienceRules.GetComponentName(kind)}”已恢复跟随全局外观";
        RefreshAppearanceOverrides();
    }

    private void ApplySharedCardAppearanceToWindow(WidgetWindowBase window)
    {
        var glass = DesktopStyleRules.Appearance(_maintenance.Style);
        window.SetWidgetBackgroundColor(glass.BackgroundColor);
        window.SetWidgetBackgroundOpacity(glass.BackgroundOpacity);
        window.SetWidgetHeaderColor(glass.HeaderColor);
        window.SetWidgetHeaderOpacity(glass.HeaderOpacity);
        window.SetWidgetTextColor(glass.TextColor);
        if (window is NoteWidgetWindow note)
        {
            note.SetBodyColor(glass.TextColor);
        }
    }

    private void FollowSecondaryTodoSharedLook(TodoWidgetWindow todoWindow)
    {
        ApplySharedCardAppearanceToWindow(todoWindow);
        if (ReferenceEquals(_selectedComponentEntry?.Window, todoWindow))
        {
            _componentApplyTimer.Stop();
            LoadSelectedComponentEditor(DesktopComponentKind.Todo, todoWindow);
            UpdateOwnLookSummary(DesktopComponentKind.Todo);
        }
        ComponentSettingsStatusText.Text = $"“{todoWindow.State.Title}”已恢复跟随全局外观";
        RefreshAppearanceOverrides();
    }

    private void FollowWidgetSharedLook(WidgetWindowBase window)
    {
        ApplySharedCardAppearanceToWindow(window);
        if (ReferenceEquals(_selectedComponentEntry?.Window, window))
        {
            if (SelectedWidgetAppearanceHost.Content is WidgetAppearancePanel panel)
            {
                panel.RefreshValues();
            }
            UpdateSelectedWidgetOwnLookSummary(window);
        }
        ComponentSettingsStatusText.Text = $"“{GetWidgetName(window)}”已恢复跟随全局外观";
        RefreshAppearanceOverrides();
    }

    private void ComponentFollowSharedLook_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Kind == DesktopComponentKind.Todo
            && IsSecondaryTodoWindow(_selectedComponentEntry.Window, out var secondaryTodo))
        {
            FollowSecondaryTodoSharedLook(secondaryTodo);
            return;
        }
        if (_selectedComponentEntry?.Kind is { } kind)
        {
            FollowSharedLook(kind);
        }
    }

    private void SelectedWidgetFollowSharedLook_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Window is { } window && _selectedComponentEntry.Kind is null)
        {
            FollowWidgetSharedLook(window);
        }
    }

    private void GoToUnifiedAppearance_Click(object sender, RoutedEventArgs e)
    {
        SelectNavigationPage("Appearance");
        AppearancePage.ScrollToTop();
    }

    public void ShowWidgetSettings(WidgetWindowBase window)
    {
        SyncActiveScreenForTargetWindow(window);
        SelectNavigationPage("Components");
        ShowPage("Components");
        RefreshComponentList(window);
    }

    /// <summary>
    /// Opens the components page with one kind selected, for deep links from surfaces
    /// that show a card's data without the card itself, like the top bar.
    /// </summary>
    public void ShowUnclaimedDesktopSettings()
    {
        SelectNavigationPage("Components");
        ShowPage("Components");
        RefreshComponentList();
        if (DesktopComponentList.ItemsSource is IEnumerable<DesktopComponentSettingsEntry> entries
            && entries.FirstOrDefault(entry => entry.IsUnclaimedDesktop) is { } unclaimed)
        {
            DesktopComponentList.SelectedItem = unclaimed;
            ScrollSelectedComponentIntoView(unclaimed);
        }
    }

    public void ShowComponentSettings(DesktopComponentKind kind)
    {
        var previousSelection = _selectedComponentEntry;
        SelectNavigationPage("Components");
        ShowPage("Components");
        RefreshComponentList(null, kind);
        if (kind == DesktopComponentKind.QuickLaunch
            && previousSelection?.Kind == kind
            && ReferenceEquals(_selectedComponentEntry, previousSelection))
        {
            // The selector can retain an equal row when rebuilding the list.
            ReloadQuickPlaces();
        }
    }

    private bool _loadingCollect;

    private bool _loadingViewMode;

    private bool _loadingTodoWeekCount;

    private void LoadTodoSettings(TodoWidgetWindow? todo)
    {
        TodoSettingsPanel.Visibility = todo is null ? Visibility.Collapsed : Visibility.Visible;
        if (todo is null)
        {
            return;
        }

        _loadingTodoWeekCount = true;
        try
        {
            var weeks = Math.Clamp(todo.State.WeeklyWeekCount, 1, 5);
            TodoWeekCountPicker.SelectedIndex = weeks - 1;
            TodoWeekStartPicker.SelectedIndex = todo.State.WeekStartsOnSunday ? 1 : 0;
            TodoCarryOverCheckBox.IsChecked = todo.State.CarryOverIncomplete;
        }
        finally
        {
            _loadingTodoWeekCount = false;
        }
    }

    private void TodoWeekCount_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingTodoWeekCount
            || TodoWeekCountPicker.SelectedIndex < 0
            || _selectedComponentEntry?.Window is not TodoWidgetWindow todo)
        {
            return;
        }

        todo.SetWeeklyWeekCount(TodoWeekCountPicker.SelectedIndex + 1);
        ComponentSettingsStatusText.Text = $"已应用“{todo.State.Title}”的周历周数";
    }

    private void TodoWeekStart_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingTodoWeekCount
            || TodoWeekStartPicker.SelectedIndex < 0
            || _selectedComponentEntry?.Window is not TodoWidgetWindow todo)
        {
            return;
        }

        todo.SetWeekStartsOnSunday(TodoWeekStartPicker.SelectedIndex == 1);
        ComponentSettingsStatusText.Text = $"已应用“{todo.State.Title}”的每周起始日";
    }

    private void TodoCarryOver_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingTodoWeekCount
            || _selectedComponentEntry?.Window is not TodoWidgetWindow todo)
        {
            return;
        }

        var enabled = TodoCarryOverCheckBox.IsChecked == true;
        todo.SetCarryOverIncomplete(enabled);
        ComponentSettingsStatusText.Text = enabled
            ? $"“{todo.State.Title}”已开启未完成待办跨天保留"
            : $"“{todo.State.Title}”已恢复仅显示当天待办";
    }

    private void LoadFileBoxViewMode(FileBoxWindow? box)
    {
        FileBoxViewModePanel.Visibility = box is null ? Visibility.Collapsed : Visibility.Visible;
        if (box is null)
        {
            return;
        }

        _loadingViewMode = true;
        try
        {
            var list = box.State.ViewMode == FileBoxViewMode.List;
            FileBoxTilesRadio.IsChecked = !list;
            FileBoxListRadio.IsChecked = list;
            SelectIconSize(FileBoxIconSizeComboBox, box.State.IconSize);
            FileBoxAutoCollapseCheckBox.IsChecked = box.State.AutoCollapse;
            FileBoxHoverExpandCheckBox.IsChecked = box.State.HoverExpand;
            FileBoxHoverExpandCheckBox.IsEnabled = !box.IsEdgeDocked;
            FileBoxExpandUpwardCheckBox.IsChecked = box.State.ExpandUpward;
            FileBoxExpandUpwardCheckBox.IsEnabled = !box.IsEdgeDocked;
            FileBoxAutoCollapseDelayRow.Visibility = box.State.AutoCollapse ? Visibility.Visible : Visibility.Collapsed;
            var delaySeconds = FileBoxAutoCollapseRules.CoerceDelaySeconds(box.State.AutoCollapseDelaySeconds);
            FileBoxAutoCollapseDelayComboBox.SelectedItem = FileBoxAutoCollapseDelayComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag is string tag
                    && double.TryParse(tag, System.Globalization.CultureInfo.InvariantCulture, out var option)
                    && Math.Abs(option - delaySeconds) < 0.001d)
                ?? FileBoxAutoCollapseDelayComboBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == "5");

            FileBoxHideWhenIdleRow.Visibility = box.IsUnclaimedDesktop ? Visibility.Collapsed : Visibility.Visible;
            FileBoxHideWhenIdleCheckBox.IsChecked = box.State.HideWhenIdle;
            FileBoxHideWhenIdleCheckBox.IsEnabled = !box.IsEdgeDocked;
            FileBoxIdleHideDelayRow.Visibility = box.State.HideWhenIdle && !box.IsEdgeDocked
                ? Visibility.Visible
                : Visibility.Collapsed;
            var hideDelaySeconds = FileBoxHoverRevealRules.CoerceDelaySeconds(box.State.IdleHideDelaySeconds);
            FileBoxIdleHideDelayComboBox.SelectedItem = FileBoxIdleHideDelayComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag is string tag
                    && double.TryParse(tag, System.Globalization.CultureInfo.InvariantCulture, out var option)
                    && Math.Abs(option - hideDelaySeconds) < 0.001d)
                ?? FileBoxIdleHideDelayComboBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == "0.5");

            FileBoxEdgeDockCheckBox.IsChecked = box.IsEdgeDocked;
            FileBoxEdgeDockCheckBox.IsEnabled = _maintenance.ToggleFileBoxEdgeDock is not null;

            FileBoxGroupTabsRow.Visibility = box.IsGrouped ? Visibility.Visible : Visibility.Collapsed;
            FileBoxHoverSwitchTabsRow.Visibility = box.IsGrouped ? Visibility.Visible : Visibility.Collapsed;
            FileBoxHoverSwitchTabsCheckBox.IsChecked = box.State.HoverSwitchTabs;
            FileBoxGroupTabComboBox.Items.Clear();
            if (box.IsGrouped)
            {
                ComboBoxItem? selectedTabItem = null;
                foreach (var tab in box.Tabs.OrderBy(t => t.TabOrder))
                {
                    var item = new ComboBoxItem
                    {
                        Content = tab.Title,
                        Tag = tab.Id
                    };
                    FileBoxGroupTabComboBox.Items.Add(item);
                    if (tab.Id == box.State.Id)
                    {
                        selectedTabItem = item;
                    }
                }
                FileBoxGroupTabComboBox.SelectedItem = selectedTabItem ?? FileBoxGroupTabComboBox.Items.OfType<ComboBoxItem>().FirstOrDefault();
            }

            var previousMergeTarget = (FileBoxMergeTargetComboBox.SelectedItem as ComboBoxItem)?.Tag as FileBoxWindow;
            FileBoxMergeTargetComboBox.Items.Clear();
            ComboBoxItem? restoredMergeTargetItem = null;
            if (!box.IsEdgeDocked && !box.IsUnclaimedDesktop)
            {
                foreach (var other in GetActiveScreenWindows().OfType<FileBoxWindow>())
                {
                    if (ReferenceEquals(other, box) || !other.IsVisible || other.IsEdgeDocked || other.IsUnclaimedDesktop)
                    {
                        continue;
                    }
                    var mergeItem = new ComboBoxItem
                    {
                        Content = FileBoxGroupRules.FormatGroupDisplayTitle(other.Tabs, other.State.Id),
                        Tag = other
                    };
                    FileBoxMergeTargetComboBox.Items.Add(mergeItem);
                    if (ReferenceEquals(other, previousMergeTarget))
                    {
                        restoredMergeTargetItem = mergeItem;
                    }
                }
            }
            var canMerge = FileBoxMergeTargetComboBox.Items.Count > 0 && _maintenance.MergeFileBoxes is not null;
            FileBoxMergeIntoRow.Visibility = canMerge ? Visibility.Visible : Visibility.Collapsed;
            if (canMerge)
            {
                if (restoredMergeTargetItem is not null)
                {
                    FileBoxMergeTargetComboBox.SelectedItem = restoredMergeTargetItem;
                }
                else
                {
                    FileBoxMergeTargetComboBox.SelectedIndex = 0;
                }
            }
        }
        finally
        {
            _loadingViewMode = false;
        }
    }

    private void FileBoxEdgeDock_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        if (_maintenance.ToggleFileBoxEdgeDock is not { } toggle)
        {
            return;
        }

        var enabled = FileBoxEdgeDockCheckBox.IsChecked == true;
        var applied = toggle(box, enabled);
        LoadFileBoxViewMode(box);
        ComponentSettingsStatusText.Text = !applied
            ? $"“{box.State.Title}”当前无法切换贴边隐藏"
            : enabled
                ? $"“{box.State.Title}”已开启贴边隐藏，鼠标移到屏幕外侧边即可滑出"
                : $"“{box.State.Title}”已取消贴边隐藏并回到桌面";
    }

    private void FileBoxHideWhenIdle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        var enabled = FileBoxHideWhenIdleCheckBox.IsChecked == true;
        box.SetHideWhenIdle(enabled);
        FileBoxIdleHideDelayRow.Visibility = enabled && !box.IsEdgeDocked ? Visibility.Visible : Visibility.Collapsed;
        ComponentSettingsStatusText.Text = enabled
            ? $"“{box.State.Title}”已开启平时全透明，鼠标移入即显示"
            : $"“{box.State.Title}”已恢复常显";
    }

    private void FileBoxIdleHideDelay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        if (FileBoxIdleHideDelayComboBox?.SelectedItem is ComboBoxItem { Tag: string tag }
            && double.TryParse(tag, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            box.SetIdleHideDelay(seconds);
            ComponentSettingsStatusText.Text =
                $"“{box.State.Title}”移出后隐藏延迟已设为 {FileBoxHoverRevealRules.FormatShortDelay(seconds)}";
        }
    }

    private void FileBoxGroupTab_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingViewMode
            || _selectedComponentEntry?.Window is not FileBoxWindow box
            || FileBoxGroupTabComboBox?.SelectedItem is not ComboBoxItem { Tag: Guid tabId })
        {
            return;
        }

        if (box.SwitchActiveTab(tabId))
        {
            LoadFileBoxViewMode(box);
            LoadFileBoxCollect(box);
            UpdateSelectedWidgetHeaderBarState(_selectedComponentEntry);
            UpdateComponentEntryNameInList(box, GetWidgetListDisplayName(box));
        }
    }

    private void FileBoxHoverSwitchTabs_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        var enabled = FileBoxHoverSwitchTabsCheckBox.IsChecked == true;
        box.SetHoverSwitchTabs(enabled);
        ComponentSettingsStatusText.Text = enabled
            ? "已开启悬停标签自动切换"
            : "已改为点击标签切换";
    }

    private void FileBoxDetachTab_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Window is not FileBoxWindow box
            || !box.IsGrouped
            || _maintenance.DetachFileBoxTab is not { } detach)
        {
            return;
        }

        var detachedTitle = box.State.Title;
        detach(box, box.State);
        ComponentSettingsStatusText.Text = $"已将“{detachedTitle}”移出为独立文件收纳盒";
    }

    private void FileBoxSplitGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Window is not FileBoxWindow box
            || !box.IsGrouped
            || _maintenance.SplitFileBoxGroup is not { } split)
        {
            return;
        }

        split(box);
        ComponentSettingsStatusText.Text = "已拆分为独立文件收纳盒";
    }

    private void FileBoxMerge_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Window is not FileBoxWindow source
            || FileBoxMergeTargetComboBox?.SelectedItem is not ComboBoxItem { Tag: FileBoxWindow target }
            || _maintenance.MergeFileBoxes is not { } merge)
        {
            return;
        }

        var merged = merge(source, target);
        if (merged is not null)
        {
            ComponentSettingsStatusText.Text = $"已合并到“{merged.State.Title}”组合收纳盒";
        }
    }

    private void FileBoxAutoCollapse_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        var enabled = FileBoxAutoCollapseCheckBox.IsChecked == true;
        box.SetAutoCollapse(enabled);
        FileBoxAutoCollapseDelayRow.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        var delayText = FileBoxAutoCollapseRules.FormatShortDelay(box.State.AutoCollapseDelaySeconds);
        ComponentSettingsStatusText.Text = enabled
            ? $"“{box.State.Title}”已开启鼠标离开 {delayText} 后自动收起"
            : $"“{box.State.Title}”已关闭自动收起";
    }

    private void FileBoxHoverExpand_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box || box.IsEdgeDocked)
        {
            return;
        }

        var enabled = FileBoxHoverExpandCheckBox.IsChecked == true;
        box.SetHoverExpand(enabled);
        ComponentSettingsStatusText.Text = enabled
            ? $"“{box.State.Title}”已开启鼠标悬停标题栏自动展开"
            : $"“{box.State.Title}”已关闭悬停自动展开";
    }

    private void FileBoxAutoCollapseDelay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        if (FileBoxAutoCollapseDelayComboBox?.SelectedItem is ComboBoxItem { Tag: string tag }
            && double.TryParse(tag, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            box.SetAutoCollapseDelay(seconds);
            ComponentSettingsStatusText.Text =
                $"“{box.State.Title}”自动收起时间已设为 {FileBoxAutoCollapseRules.FormatShortDelay(seconds)}";
        }
    }

    private void FileBoxIconSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box
            || ReadIconSize(FileBoxIconSizeComboBox) is not { } level)
        {
            return;
        }

        box.SetIconSize(level);
        ComponentSettingsStatusText.Text = $"已保存“{box.State.Title}”的图标大小";
    }

    private void FileBoxViewMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        box.SetViewMode(FileBoxListRadio.IsChecked == true ? FileBoxViewMode.List : FileBoxViewMode.Tiles);
        ComponentSettingsStatusText.Text = $"已保存“{box.State.Title}”的显示方式";
    }

    private void LoadFileBoxCollect(FileBoxWindow? box)
    {
        if (box is { IsUnclaimedDesktop: true })
        {
            FileBoxCollectPanel.Visibility = Visibility.Collapsed;
            return;
        }
        FileBoxCollectPanel.Visibility = box is null ? Visibility.Collapsed : Visibility.Visible;
        FileBoxDesktopHintPanel.Visibility = box is null ? Visibility.Collapsed : Visibility.Visible;
        RefreshFileBoxCleanDesktopHint();
        if (box is null)
        {
            return;
        }

        _loadingCollect = true;
        try
        {
            FileBoxCollectTypes.Children.Clear();
            var folders = new CheckBox
            {
                Content = "文件夹",
                Tag = "folders",
                Margin = new Thickness(0, 4, 18, 4),
                IsChecked = box.State.CollectFolders
            };
            folders.Click += FileBoxCollect_Changed;
            FileBoxCollectTypes.Children.Add(folders);
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var type in FileMappingService.CollectTypes)
            {
                var check = new CheckBox
                {
                    Content = type.Name,
                    Tag = type.Key,
                    Margin = new Thickness(0, 4, 18, 4),
                    ToolTip = string.Join(" ", type.Extensions),
                    IsChecked = type.Extensions.All(box.State.CollectExtensions.Contains)
                };
                check.Click += FileBoxCollect_Changed;
                FileBoxCollectTypes.Children.Add(check);
                if (check.IsChecked == true)
                {
                    known.UnionWith(type.Extensions);
                }
            }
            FileBoxExtraExtensionsEditor.Text = string.Join(
                " ",
                box.State.CollectExtensions.Where(extension => !known.Contains(extension)));
        }
        finally
        {
            _loadingCollect = false;
        }
    }

    private void FileBoxCollect_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingCollect || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        var checks = FileBoxCollectTypes.Children.OfType<CheckBox>().ToList();
        var extensions = FileMappingService.CollectTypes
            .Where(type => checks.Any(check => Equals(check.Tag, type.Key) && check.IsChecked == true))
            .SelectMany(type => type.Extensions)
            .Concat(FileMappingService.NormalizeExtensions([FileBoxExtraExtensionsEditor.Text]));
        var folders = checks.Any(check => Equals(check.Tag, "folders") && check.IsChecked == true);
        box.SetCollectRule(extensions, folders);
        ComponentSettingsStatusText.Text = $"已保存“{box.State.Title}”的收纳类型";
    }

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

    private void SettingsNavigationList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (SettingsNavigationList.SelectedItem is ListBoxItem { IsEnabled: true, Visibility: Visibility.Visible, Tag: string page })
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

    private void ShowPage(string page)
    {
        if (SchemePage is null || DisplaysPage is null || ComponentsPage is null || AppearancePage is null
            || DockPage is null || TopBarPage is null || TaskbarPage is null
            || LauncherPage is null || DiagnosticsPage is null || GeneralPage is null)
        {
            return;
        }

        page = SettingsNavigationRules.NormalizePageKey(page, topBarAvailable: _topBarState is not null);
        InvalidatePendingReveal();
        SettingsSearchPopup.IsOpen = false;
        SchemePage.Visibility = page == SettingsNavigationRules.SchemePageKey ? Visibility.Visible : Visibility.Collapsed;
        DisplaysPage.Visibility = page == SettingsNavigationRules.DisplaysPageKey ? Visibility.Visible : Visibility.Collapsed;
        ComponentsPage.Visibility = page == SettingsNavigationRules.ComponentsPageKey ? Visibility.Visible : Visibility.Collapsed;
        AppearancePage.Visibility = page == SettingsNavigationRules.AppearancePageKey ? Visibility.Visible : Visibility.Collapsed;
        DockPage.Visibility = page == SettingsNavigationRules.DockPageKey ? Visibility.Visible : Visibility.Collapsed;
        TopBarPage.Visibility = page == SettingsNavigationRules.TopBarPageKey && _topBarState is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        TaskbarPage.Visibility = page == SettingsNavigationRules.TaskbarPageKey ? Visibility.Visible : Visibility.Collapsed;
        LauncherPage.Visibility = page == SettingsNavigationRules.LauncherPageKey ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsPage.Visibility = page == SettingsNavigationRules.DiagnosticsPageKey ? Visibility.Visible : Visibility.Collapsed;
        GeneralPage.Visibility = page == SettingsNavigationRules.GeneralPageKey ? Visibility.Visible : Visibility.Collapsed;
        RefreshSurfaceMonitorChoices();
        if (!_initializingNavigation)
        {
            _maintenance.SetLastSettingsPage?.Invoke(page);
        }
        if (page == SettingsNavigationRules.AppearancePageKey)
        {
            RefreshAppearanceOverrides();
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

        if (page is SettingsNavigationRules.ComponentsPageKey or SettingsNavigationRules.DisplaysPageKey)
        {
            RefreshMultiScreenUi();
        }
        if (page == SettingsNavigationRules.ComponentsPageKey)
        {
            RefreshComponentList(
                _selectedComponentEntry?.Window,
                _selectedComponentEntry?.Kind);
            ScheduleComponentListOverflowUpdate();
        }
    }

    internal void ShowSettingsPage(string page) => SelectNavigationPage(page);

    // ---------------------------------------------------------------- 设置搜索

    private List<SettingsSearchEntry>? _searchIndex;

    private (FrameworkElement Page, string Tag, string Title)[] SearchPages =>
    [
        (SchemePage, SettingsNavigationRules.SchemePageKey, "桌面方案"),
        (ComponentsPage, SettingsNavigationRules.ComponentsPageKey, "桌面卡片"),
        (DockPage, SettingsNavigationRules.DockPageKey, "冰蓝 Dock"),
        (TopBarPage, SettingsNavigationRules.TopBarPageKey, "顶部信息"),
        (TaskbarPage, SettingsNavigationRules.TaskbarPageKey, "任务栏设置"),
        (LauncherPage, SettingsNavigationRules.LauncherPageKey, "冰蓝总览"),
        (AppearancePage, SettingsNavigationRules.AppearancePageKey, "外观样式"),
        (DisplaysPage, SettingsNavigationRules.DisplaysPageKey, "多屏设置"),
        (DiagnosticsPage, SettingsNavigationRules.DiagnosticsPageKey, "诊断反馈"),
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
        if (entry.AccordionPart is { Length: > 0 } partKey
            && partKey.StartsWith("TopBarModule:", StringComparison.Ordinal)
            && Enum.TryParse<TopBarModuleKind>(partKey["TopBarModule:".Length..], out var topBarModule))
        {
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
        }
    }

    internal void RefreshDesktopExperience()
    {
        LoadDesktopExperience();
        RefreshAppearanceOverrides();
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

    private void LoadPrivacySettings()
    {
        _loadingStartup = true;
        try
        {
            StartupCheckBox.IsChecked = _maintenance.IsStartupEnabled();
            StartupCheckBox.IsEnabled = _maintenance.CanChangeStartup;
            if (!_maintenance.CanChangeStartup)
            {
                StartupNoteText.Text = "测试模式不修改开机启动。";
                StartupNoteText.Visibility = Visibility.Visible;
            }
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
        if (_loadingStartup)
        {
            return;
        }

        _maintenance.SetStartupEnabled(StartupCheckBox.IsChecked == true);
        LoadPrivacySettings();
    }

    internal void RefreshCleanDesktopSettings(string? statusText = null)
    {
        var notice = _maintenance.CleanDesktopNotice();
        var doubleClickAvailable = _maintenance.IsCleanDesktopAvailable()
            && notice.Length == 0
            && CleanDesktopCheckBox.IsEnabled;

        _loadingCleanDesktop = true;
        try
        {
            CleanDesktopCheckBox.IsChecked = _maintenance.IsCleanDesktopEnabled();
            DoubleClickDesktopCheckBox.IsChecked = _maintenance.IsDoubleClickDesktopToToggleIconsEnabled();
            DoubleClickDesktopCheckBox.IsEnabled = doubleClickAvailable;
        }
        finally
        {
            _loadingCleanDesktop = false;
        }

        if (!doubleClickAvailable)
        {
            DoubleClickDesktopStatusText.Text = notice.Length > 0 || !_maintenance.IsCleanDesktopAvailable()
                ? "隐藏桌面图标当前不可用，请先完成上方恢复"
                : "正在切换桌面图标…";
        }
        else
        {
            DoubleClickDesktopStatusText.Text = string.Empty;
        }

        RefreshFileBoxCleanDesktopHint();
        LoadFileBoxAutomation();
        RefreshUnclaimedDesktopSettings();

        // A restore that did not complete stays visible here until it is resolved.
        if (notice.Length > 0)
        {
            CleanDesktopStatusText.Text = notice;
            CleanDesktopRetryButton.Content = "重新恢复";
            CleanDesktopRetryButton.Visibility = Visibility.Visible;
            return;
        }

        if (statusText is not null)
        {
            CleanDesktopStatusText.Text = statusText;
        }

        // With nothing to retry, the icons may still be stuck hidden while the mode is
        // off (a lost record from an earlier version). The Shell query runs off the UI
        // thread; a newer refresh or a closed window cancels applying what it found.
        CleanDesktopRetryButton.Visibility = Visibility.Collapsed;
        var version = ++_cleanDesktopRefreshVersion;
        _ = RefreshCleanDesktopOrphanStateAsync(version);
    }

    private async Task RefreshCleanDesktopOrphanStateAsync(int version)
    {
        var orphaned = await _maintenance.CleanDesktopIconsOrphaned();
        if (!orphaned || version != _cleanDesktopRefreshVersion || _isClosed)
        {
            return;
        }

        CleanDesktopStatusText.Text = "桌面图标当前处于隐藏状态。";
        CleanDesktopRetryButton.Content = "恢复显示";
        CleanDesktopRetryButton.Visibility = Visibility.Visible;
    }

    private async void CleanDesktopRetry_Click(object sender, RoutedEventArgs e)
    {
        CleanDesktopRetryButton.IsEnabled = false;
        CleanDesktopStatusText.Text = "正在恢复桌面图标…";
        try
        {
            CleanDesktopStatusText.Text = await _maintenance.RestoreCleanDesktopIcons();
        }
        finally
        {
            CleanDesktopRetryButton.IsEnabled = true;
            RefreshCleanDesktopSettings();
        }
    }

    internal void LoadStyle()
    {
        _loadingStyle = true;
        try
        {
            SelectByTag(CardShadowSelector, _maintenance.Style.CardShadow.ToString());
            SelectByTag(MotionSelector, _maintenance.Style.Motion.ToString());
            var spacing = CardSpacingSelector.Items.OfType<ComboBoxItem>()
                .OrderBy(item => Math.Abs(double.Parse((string)item.Tag, System.Globalization.CultureInfo.InvariantCulture)
                    - _maintenance.Style.CardSpacing))
                .First();
            CardSpacingSelector.SelectedItem = spacing;
            var style = _maintenance.Style;
            GridSnapCheckBox.IsChecked = style.GridSnap;
            GlassLightRadio.IsChecked = style.Glass == GlassMode.Light;
            GlassDarkRadio.IsChecked = style.Glass == GlassMode.Dark;
            GlassClearRadio.IsChecked = style.Glass == GlassMode.Clear;
            TextInkAutoRadio.IsChecked = style.TextInk == TextInk.Auto;
            TextInkWhiteRadio.IsChecked = style.TextInk == TextInk.White;
            TextInkDarkRadio.IsChecked = style.TextInk == TextInk.Dark;
            TextInkCustomRadio.IsChecked = style.TextInk == TextInk.Custom;
            CustomTextColorChip.Background = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(style.CustomTextColor)!);
            GlassDensitySlider.Value = style.GlassDensity;
            GlassDensityText.Text = $"{style.GlassDensity * 100:0}%";
            GlassDensityPanel.IsEnabled = style.Glass != GlassMode.Clear;
            ItemSurfaceLightRadio.IsChecked = style.ItemSurfaceTone == SurfaceTone.Light;
            ItemSurfaceDarkRadio.IsChecked = style.ItemSurfaceTone == SurfaceTone.Dark;
            ItemSurfaceStrengthSlider.Value = style.ItemSurfaceStrength;
            ItemSurfaceStrengthText.Text = $"{style.ItemSurfaceStrength * 100:0}%";
            ItemSurfacePanel.IsEnabled = style.Glass == GlassMode.Light;
            PaletteSwatches.Select(GlassPaletteSwatches, style.Glass == GlassMode.Light ? style.Palette : null);
        }
        finally
        {
            _loadingStyle = false;
        }
        UpdatePresetPreview(GetSelectedPreset());
        RefreshAppearanceOverrides();
        if (_selectedComponentEntry?.Kind is { } kind)
        {
            UpdateOwnLookSummary(kind);
        }
        else if (_selectedComponentEntry?.Window is { } selectedWidget)
        {
            if (SelectedWidgetAppearanceHost.Content is WidgetAppearancePanel panel)
            {
                panel.RefreshValues();
            }
            UpdateSelectedWidgetOwnLookSummary(selectedWidget);
        }
    }

    private void AppearancePreview_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AppearancePreviewWindow(_maintenance.Style) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.AppliedAppearance is { } selection)
        {
            selection.ApplyTo(_maintenance.Style);
            _maintenance.ApplyGlass();
            LoadStyle();
        }
    }

    private void Glass_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingStyle || GlassClearRadio is null || TextInkCustomRadio is null)
        {
            return;
        }

        var style = _maintenance.Style;
        style.Glass = GlassDarkRadio.IsChecked == true
            ? GlassMode.Dark
            : GlassClearRadio.IsChecked == true ? GlassMode.Clear : GlassMode.Light;
        style.TextInk = TextInkCustomRadio.IsChecked == true
            ? TextInk.Custom
            : TextInkDarkRadio.IsChecked == true
                ? TextInk.Dark
                : TextInkWhiteRadio.IsChecked == true ? TextInk.White : TextInk.Auto;
        _maintenance.ApplyGlass();
        LoadStyle();
    }

    private void RecommendedClearLook_Click(object sender, RoutedEventArgs e)
    {
        DesktopStyleRules.ApplyRecommendedClearLook(_maintenance.Style);
        _maintenance.ApplyGlass();
        _maintenance.ApplyStyle();
        LoadStyle();
    }

    // Reads a skin's look, shows what will change and applies it after a yes.
    private async void ImportRainmeterLook_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择一个 Rainmeter 皮肤文件夹",
            InitialDirectory = BingLan.App.Themes.RainmeterSkinFiles.SkinsFolder() ?? string.Empty
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var folder = dialog.FolderName;
        var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar));
        RainmeterImportStatusText.Text = "正在读取…";
        var look = await Task.Run(() => RainmeterSkinReader.Read(BingLan.App.Themes.RainmeterSkinFiles.Collect(folder)));
        if (look.IsEmpty)
        {
            RainmeterImportStatusText.Text = $"“{name}”中没有找到字体或颜色设置";
            return;
        }

        var lines = new List<string>();
        if (look.FontFace is { } font) lines.Add($"字体：{font}");
        if (look.TextColor is { } text) lines.Add($"文字颜色：{text}");
        if (look.BackgroundColor is { } backing) lines.Add($"卡片底色：{backing}，不透明度 {look.BackgroundOpacity:P0}");
        if (look.AccentColor is { } accent) lines.Add($"强调色：{accent}");
        if (look.CornerRadius is { } radius) lines.Add($"圆角：{radius:0}");
        var answer = System.Windows.MessageBox.Show(
            this,
            $"将按“{name}”调整所有卡片：\n\n{string.Join("\n", lines)}\n\n当前设置会先备份，可在“通用设置”页的备份中恢复。继续吗？",
            "从 Rainmeter 皮肤导入外观",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            RainmeterImportStatusText.Text = "已取消";
            return;
        }

        RainmeterImportStatusText.Text = _maintenance.ImportRainmeterLook(look, name);
        LoadStyle();
    }

    // Picking a colour also switches the cards to it.
    private void CustomTextColor_Click(object sender, RoutedEventArgs e)
    {
        var style = _maintenance.Style;
        var current = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(style.CustomTextColor)!;
        if (!NativeColorDialog.TryPickColor(this, current, out var chosen))
        {
            return;
        }

        style.CustomTextColor = chosen;
        style.TextInk = TextInk.Custom;
        _maintenance.ApplyGlass();
        LoadStyle();
    }

    private void GlassDensity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingStyle || GlassDensityText is null)
        {
            return;
        }

        _maintenance.Style.GlassDensity = e.NewValue;
        GlassDensityText.Text = $"{_maintenance.Style.GlassDensity * 100:0}%";
        _maintenance.ApplyGlass();
        UpdatePresetPreview(GetSelectedPreset());
        if (_topBarState is { FollowCardLook: true } topBar)
        {
            RefreshTopBarMaterialControls(topBar);
        }
    }

    // Inner surfaces only change the shared brushes, so the cards keep their own colours.
    private void ItemSurfaceTone_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingStyle || ItemSurfaceDarkRadio is null)
        {
            return;
        }

        _maintenance.Style.ItemSurfaceTone = ItemSurfaceDarkRadio.IsChecked == true
            ? SurfaceTone.Dark
            : SurfaceTone.Light;
        _maintenance.ApplyStyle();
    }

    private void ItemSurfaceStrength_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingStyle || ItemSurfaceStrengthText is null)
        {
            return;
        }

        _maintenance.Style.ItemSurfaceStrength = e.NewValue;
        ItemSurfaceStrengthText.Text = $"{_maintenance.Style.ItemSurfaceStrength * 100:0}%";
        _maintenance.ApplyStyle();
    }

    private static void SelectByTag(System.Windows.Controls.ComboBox selector, string tag) =>
        selector.SelectedItem = selector.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals((string)item.Tag, tag, StringComparison.Ordinal));

    private void StyleSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingStyle
            || CardShadowSelector.SelectedItem is not ComboBoxItem { Tag: string shadowTag }
            || CardSpacingSelector.SelectedItem is not ComboBoxItem { Tag: string spacingTag }
            || MotionSelector.SelectedItem is not ComboBoxItem { Tag: string motionTag })
        {
            return;
        }

        _maintenance.Style.CardShadow = Enum.Parse<CardShadow>(shadowTag);
        _maintenance.Style.CardSpacing = double.Parse(spacingTag, System.Globalization.CultureInfo.InvariantCulture);
        _maintenance.Style.Motion = Enum.Parse<MotionLevel>(motionTag);
        _maintenance.ApplyStyle();
        RefreshDockHoverMagnificationHint();
    }

    private void GridSnapCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingStyle || GridSnapCheckBox is null)
        {
            return;
        }

        _maintenance.Style.GridSnap = GridSnapCheckBox.IsChecked == true;
        _maintenance.ApplyStyle();
    }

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

    private async void CleanDesktopCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingCleanDesktop)
        {
            return;
        }

        var enable = CleanDesktopCheckBox.IsChecked == true;
        CleanDesktopCheckBox.IsEnabled = false;
        DoubleClickDesktopCheckBox.IsEnabled = false;
        CleanDesktopStatusText.Text = enable ? "正在隐藏桌面图标…" : "正在恢复桌面图标…";
        try
        {
            CleanDesktopStatusText.Text = await _maintenance.SetCleanDesktop(enable);
        }
        finally
        {
            CleanDesktopCheckBox.IsEnabled = true;
            RefreshCleanDesktopSettings();
        }
    }

    private void DoubleClickDesktopCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingCleanDesktop)
        {
            return;
        }

        var enable = DoubleClickDesktopCheckBox.IsChecked == true;
        var problem = _maintenance.SetDoubleClickDesktopToToggleIcons(enable);
        RefreshCleanDesktopSettings();
        if (problem.Length > 0)
        {
            DoubleClickDesktopStatusText.Text = problem;
        }
    }

    // 收纳只记录位置，桌面上的原文件仍可见；分组盒设置里指向清爽桌面开关，避免用户找不到隐藏入口。
    private void RefreshFileBoxCleanDesktopHint()
    {
        var enabled = _maintenance.IsCleanDesktopEnabled();
        GoToCleanDesktopButton.IsEnabled = !enabled;
        GoToCleanDesktopButton.Content = enabled ? "桌面图标已隐藏" : "前往隐藏桌面图标";
    }

    private void GoToCleanDesktop_Click(object sender, RoutedEventArgs e) => SelectNavigationPage("CleanDesktop");

    private void OpenDataDirectory_Click(object sender, RoutedEventArgs e) =>
        _maintenance.OpenDataDirectory();

    private void DiagnosticRecordingCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingStartup)
        {
            return;
        }

        var enabled = DiagnosticRecordingCheckBox.IsChecked == true;
        _maintenance.SetDiagnosticRecordingEnabled(enabled);
        SetDiagnosticStatus(enabled
            ? "已开启详细诊断录制（重启后自动关闭），复现问题后可点击“复制诊断摘要”或“导出完整日志…”。"
            : "已关闭详细诊断录制。");
    }

    private async void CopyDiagnosticSummary_Click(object sender, RoutedEventArgs e)
    {
        CopyDiagnosticSummaryButton.IsEnabled = false;
        try
        {
            var summary = _maintenance.BuildDiagnosticSummaryAsync is { } buildAsync
                ? await buildAsync()
                : await Task.Run(_maintenance.BuildDiagnosticSummary);
            if (_isClosed)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(summary))
            {
                SetDiagnosticStatus("暂时无法生成诊断摘要。");
                return;
            }

            System.Windows.Clipboard.SetDataObject(summary, true);
            SetDiagnosticStatus("已复制诊断摘要，可直接粘贴发送。");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            if (!_isClosed)
            {
                SetDiagnosticStatus($"复制诊断摘要失败：{exception.Message}");
            }
        }
        finally
        {
            if (!_isClosed)
            {
                CopyDiagnosticSummaryButton.IsEnabled = true;
            }
        }
    }

    private async void ExportDiagnosticBundle_Click(object sender, RoutedEventArgs e)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var defaultName = $"BingLan-Diag-{DateTime.Now:yyyyMMdd-HHmmss}.zip";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出冰蓝桌面完整诊断日志",
            Filter = "诊断日志压缩包 (*.zip)|*.zip",
            InitialDirectory = Directory.Exists(desktop) ? desktop : string.Empty,
            FileName = defaultName,
            DefaultExt = ".zip",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        ExportDiagnosticBundleButton.IsEnabled = false;
        SetDiagnosticStatus("正在打包脱敏诊断日志…");
        try
        {
            var targetPath = dialog.FileName;
            if (_maintenance.ExportDiagnosticBundleAsync is { } exportAsync)
            {
                await exportAsync(targetPath);
            }
            else
            {
                await Task.Run(() => _maintenance.ExportDiagnosticBundle(targetPath));
            }
            if (_isClosed)
            {
                return;
            }

            TrySelectFileInExplorer(targetPath);
            SetDiagnosticStatus(
                $"已导出完整日志到 {Path.GetFileName(targetPath)}，可作为附件发送至 {DiagnosticReportBuilder.FeedbackEmail}。");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!_isClosed)
            {
                SetDiagnosticStatus($"导出完整日志失败：{exception.Message}");
            }
        }
        finally
        {
            if (!_isClosed)
            {
                ExportDiagnosticBundleButton.IsEnabled = true;
            }
        }
    }

    private async void EmailDiagnosticFeedback_Click(object sender, RoutedEventArgs e)
    {
        EmailDiagnosticFeedbackButton.IsEnabled = false;
        try
        {
            var summary = _maintenance.BuildDiagnosticSummaryAsync is { } buildAsync
                ? await buildAsync()
                : await Task.Run(_maintenance.BuildDiagnosticSummary);
            if (_isClosed)
            {
                return;
            }

            var mailto = DiagnosticReportBuilder.BuildMailtoUri(Services.StartupLog.BuildVersion, summary);
            try
            {
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(mailto) { UseShellExecute = true })?.Dispose();
                SetDiagnosticStatus(
                    $"已打开邮件草稿（收件人 {DiagnosticReportBuilder.FeedbackEmail}）；如需附完整日志，请添加刚导出的压缩包。");
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                TryCopyText(DiagnosticReportBuilder.FeedbackEmail);
                SetDiagnosticStatus(
                    $"未检测到默认邮件程序，已复制反馈邮箱 {DiagnosticReportBuilder.FeedbackEmail}；请用网页邮箱发送并附上导出的完整日志。");
                Services.StartupLog.Write($"打开反馈邮件失败：{exception.Message}");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!_isClosed)
            {
                SetDiagnosticStatus($"准备反馈邮件失败：{exception.Message}");
            }
        }
        finally
        {
            if (!_isClosed)
            {
                EmailDiagnosticFeedbackButton.IsEnabled = true;
            }
        }
    }

    private void SetDiagnosticStatus(string text)
    {
        DiagnosticStatusText.Text = text;
        DiagnosticStatusText.Visibility = string.IsNullOrWhiteSpace(text)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private static void TrySelectFileInExplorer(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
                {
                    UseShellExecute = true
                })?.Dispose();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Services.StartupLog.Write($"打开日志所在文件夹失败：{exception.Message}");
        }
    }

    private static void TryCopyText(string text)
    {
        try
        {
            System.Windows.Clipboard.SetDataObject(text, true);
        }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }

    private int _backupRefreshVersion;

    private async void RefreshBackupList()
    {
        try
        {
            var version = ++_backupRefreshVersion;
            var paths = _maintenance.ListBackups();
            var entries = paths.Select(path => new BackupEntry(path)).ToList();
            BackupList.ItemsSource = entries;
            BackupEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (entries.Count == 0)
            {
                return;
            }

            var labels = await Task.Run(() =>
                paths.Select(BackupEntry.FormatLabel).ToArray());
            if (_isClosed || version != _backupRefreshVersion)
            {
                return;
            }

            for (var i = 0; i < entries.Count && i < labels.Length; i++)
            {
                entries[i].Label = labels[i];
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"刷新备份列表失败：{exception.Message}");
        }
    }

    private void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = _maintenance.CreateBackup();
            RefreshBackupList();
            BackupStatusText.Text = $"已备份到 {path}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            BackupStatusText.Text = $"备份未完成：{exception.Message}";
        }
    }

    private void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupList.SelectedItem is not BackupEntry entry)
        {
            BackupStatusText.Text = "请先选择一个备份";
            return;
        }

        var answer = System.Windows.MessageBox.Show(
            this,
            $"将用 {entry.Label} 的备份替换当前桌面组件、个人内容和设置。当前状态会先另存为备份，随后冰蓝桌面会重新启动。继续吗？",
            "从备份恢复",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            _maintenance.RestoreBackup(entry.Path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or InvalidDataException)
        {
            BackupStatusText.Text = $"无法使用这个备份：{exception.Message}";
        }
    }

    private void DeleteBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupList.SelectedItem is not BackupEntry entry)
        {
            BackupStatusText.Text = "请先选择一个备份";
            return;
        }

        var answer = System.Windows.MessageBox.Show(
            this,
            $"将删除 {entry.Label} 的备份文件，删除后无法恢复。继续吗？",
            "删除备份",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            if (!_maintenance.DeleteBackup(entry.Path))
            {
                BackupStatusText.Text = "无法删除这个备份";
                RefreshBackupList();
                return;
            }
            RefreshBackupList();
            BackupStatusText.Text = "已删除备份";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            BackupStatusText.Text = $"删除未完成：{exception.Message}";
        }
    }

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

    private void ExportTheme_Click(object sender, RoutedEventArgs e)
    {
        var nameDialog = new ThemeExportDialog { Owner = this };
        if (nameDialog.ShowDialog() != true)
        {
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出冰蓝桌面主题",
            Filter = $"冰蓝桌面主题 (*{ThemeArchive.FileExtension})|*{ThemeArchive.FileExtension}",
            FileName = nameDialog.ThemeName,
            DefaultExt = ThemeArchive.FileExtension,
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            ThemeStatusText.Text = _maintenance.ExportTheme(dialog.FileName, nameDialog.ThemeName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ThemeStatusText.Text = $"导出未完成：{exception.Message}";
        }
    }

    private async void ImportTheme_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入冰蓝桌面主题",
            Filter = $"冰蓝桌面主题 (*{ThemeArchive.FileExtension})|*{ThemeArchive.FileExtension}"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var preview = _maintenance.ReadTheme(dialog.FileName);
            if (preview.Package is not { } package)
            {
                ThemeStatusText.Text = preview.Error;
                return;
            }

            var confirmDialog = new ThemeImportDialog(package, preview.PreviewPng) { Owner = this };
            if (confirmDialog.ShowDialog() != true)
            {
                return;
            }

            ThemeStatusText.Text = "正在匹配本机应用…";
            var outcome = await _maintenance.ImportTheme(dialog.FileName);
            ThemeStatusText.Text = outcome.Message;
            LoadStyle();
            LoadDockSettings();
            LoadDesktopMode();
            RefreshBackupList();

            if (outcome.MissingSlots.Count > 0)
            {
                new ThemeBindingWizardWindow(outcome.MissingSlots, _maintenance.PinBoundApp) { Owner = this }
                    .ShowDialog();
                LoadDockSettings();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Runtime.InteropServices.COMException)
        {
            ThemeStatusText.Text = $"导入未完成：{exception.Message}";
        }
    }

    /// <summary>
    /// The desktop mode is where Dock, taskbar and top bar settings start from; the bars
    /// page fine-tunes them. The scheme page and the bars page each name the mode in use
    /// and what was changed since, with one button back to the mode's defaults.
    /// </summary>
    private void LoadDesktopMode()
    {
        var match = DesktopModeRules.Match(_dockState, _taskbarState, _topBarState);
        _loadingDesktopMode = true;
        try
        {
            WindowsNativeModeRadio.IsChecked = match.Mode == DesktopMode.WindowsNative;
            IceBlueHybridModeRadio.IsChecked = match.Mode == DesktopMode.IceBlueHybrid;
            AppleStyleModeRadio.IsChecked = match.Mode == DesktopMode.AppleStyle;
        }
        finally
        {
            _loadingDesktopMode = false;
        }

        var name = DesktopModeRules.GetName(match.Mode);
        var changes = string.Join("，", match.Differences);
        var restore = $"恢复{name}默认";
        foreach (var button in new[] { RestoreDesktopModeButton, DockRestoreModeButton, TopBarRestoreModeButton, TaskbarRestoreModeButton })
        {
            button.Content = restore;
            button.Tag = match.Mode;
            button.Visibility = match.IsExact ? Visibility.Collapsed : Visibility.Visible;
        }

        var (activeMode, problem) = _taskbarStatus();
        var taskbarHeldBack = problem.Length > 0
            && activeMode == TaskbarMode.SystemDefault
            && _taskbarState.Mode != TaskbarMode.SystemDefault;
        DesktopModeStatusText.Text = taskbarHeldBack
            ? $"任务栏保持系统默认：{problem}"
            : match.IsExact
                ? $"当前桌面方案：{name}。"
                : $"在{name}基础上自定义：{changes}";
        DesktopModeDriftPanel.Visibility = taskbarHeldBack || !match.IsExact
            ? Visibility.Visible
            : Visibility.Collapsed;

        RefreshSchemeSummary(match, activeMode, problem);
    }

    // “当前状态”: what each bar really does now, marked where it left the mode's defaults.
    private void RefreshSchemeSummary(DesktopModeMatch match, TaskbarMode activeMode, string problem)
    {
        SetSummary(
            SchemeDockDot,
            SchemeDockStateText,
            SchemeDockCustomTag,
            _dockState.IsEnabled,
            DesktopModeRules.GetDockVisibilitySummary(_dockState),
            match.DockChanged);
        if (_topBarState is { } topBar)
        {
            SetSummary(
                SchemeTopBarDot,
                SchemeTopBarStateText,
                SchemeTopBarCustomTag,
                topBar.IsEnabled,
                !topBar.IsEnabled
                    ? "已关闭"
                    : $"{(topBar.VisibilityMode == TopBarVisibilityMode.SmartHide ? "智能隐藏" : "始终显示")} · {CountTopBarModules(topBar)} 个模块",
                match.TopBarChanged);
        }
        var activeName = _taskbarState.FullHide && _topBarState is { IsEnabled: true } && TopBarWindow.CanShowTrayPanel
            ? "完全隐藏"
            : DesktopModeRules.GetTaskbarName(activeMode);
        SetSummary(
            SchemeTaskbarDot,
            SchemeTaskbarStateText,
            SchemeTaskbarCustomTag,
            activeMode != TaskbarMode.SystemDefault || _taskbarState.FullHide,
            problem.Length == 0 ? activeName : $"{activeName}（{problem}）",
            match.TaskbarChanged);

        static void SetSummary(System.Windows.Shapes.Ellipse dot, TextBlock text, Border tag, bool on, string state, bool changed)
        {
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, on ? "SettingsOkBrush" : "SettingsFaintInkBrush");
            text.Text = state;
            tag.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static int CountTopBarModules(TopBarState state)
    {
        var modules = state.Modules;
        bool[] shown =
        [
            modules.Clock, modules.TodoSummary, modules.Weather, modules.Performance, modules.Attention,
            modules.InputMethod, modules.Volume, modules.Network, modules.Battery, modules.Search,
            modules.TrayOverflow && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
        ];
        return shown.Count(value => value);
    }

    private void DesktopMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loadingDesktopMode
            || sender is not RadioButton { Tag: string tag }
            || !Enum.TryParse<DesktopMode>(tag, out var mode))
        {
            return;
        }

        ApplyDesktopMode(mode);
    }

    private void RestoreDesktopMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DesktopMode mode })
        {
            ApplyDesktopMode(mode);
        }
    }

    private void ApplyDesktopMode(DesktopMode mode)
    {
        if (_topBarState is null)
        {
            DesktopModeRules.Apply(mode, _dockState, _taskbarState);
        }
        else
        {
            // The apple mode also turns the top bar on and hides the three information
            // cards it replaces, so the same facts do not show twice.
            var perScreenCards = _maintenance.MultiScreen?.IsEnabled() == true;
            DesktopModeRules.Apply(mode, _dockState, _taskbarState, _topBarState, _desktopExperience,
                updateInformationCards: !perScreenCards);
            _applyDesktopExperience(_desktopExperience);
            _applyTopBar?.Invoke();
            LoadTopBarSettings();
        }
        // Without the tray panel the switch cannot work and would only lock the mode cards.
        if (_topBarState is null || !TopBarWindow.CanShowTrayPanel)
        {
            _taskbarState.FullHide = false;
        }
        _applyDock();
        _applyTaskbar();
        LoadDockSettings();
        LoadTaskbarSettings();
        LoadDesktopMode();
    }

    private void LoadTaskbarSettings()
    {
        _loadingTaskbar = true;
        try
        {
            var (canChange, status) = _maintenance.TaskbarFullHideStatus?.Invoke() ?? (false, string.Empty);
            TaskbarFullHideCheck.IsChecked = _taskbarState.FullHide;
            TaskbarFullHideCheck.IsEnabled = canChange;
            TaskbarFullHideStatusText.Text = status;
            TaskbarFullHideStatusText.Visibility = status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            TaskbarModeChoices.IsEnabled = !_taskbarState.FullHide;
            TaskbarDefaultRadio.IsChecked = _taskbarState.Mode == TaskbarMode.SystemDefault;
            TaskbarTransparentRadio.IsChecked = _taskbarState.Mode == TaskbarMode.Transparent;
            TaskbarBlurRadio.IsChecked = _taskbarState.Mode == TaskbarMode.Blur;
            TaskbarSmartHideRadio.IsChecked = _taskbarState.Mode == TaskbarMode.SmartHide;
            TaskbarEdgeRevealComboBox.SelectedItem = TaskbarEdgeRevealComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => (string)item.Tag == _taskbarState.EdgeRevealMode.ToString())
                ?? TaskbarEdgeRevealComboBox.Items.OfType<ComboBoxItem>().First();
            // Both pop-up options only matter while the taskbar hides itself.
            TaskbarPopupPanel.Visibility = !_taskbarState.FullHide && _taskbarState.Mode == TaskbarMode.SmartHide
                ? Visibility.Visible
                : Visibility.Collapsed;
            UpdateTopBarDesktopIconsHint();
        }
        finally
        {
            _loadingTaskbar = false;
        }

        var (activeMode, problem) = _taskbarStatus();
        var activeName = activeMode switch
        {
            TaskbarMode.Transparent => "透明",
            TaskbarMode.Blur => "模糊",
            TaskbarMode.SmartHide => "自动隐藏",
            _ => "系统默认"
        };
        TaskbarStatusText.Text = problem.Length == 0
            ? $"当前：{activeName}"
            : activeMode == TaskbarMode.SystemDefault
                ? $"当前保持系统默认：{problem}"
                : $"当前：{activeName}（{problem}）";

        var mainMonitor = MonitorCatalog.GetAll().FirstOrDefault(monitor => monitor.IsPrimary);
        var edge = mainMonitor is null
            ? null
            : TaskbarEdgeGuard.GetNativeTaskbarLayout(mainMonitor.Bounds)?.Edge;
        var edgeName = edge switch
        {
            DockEdge.Left => "左侧",
            DockEdge.Top => "顶部",
            DockEdge.Right => "右侧",
            DockEdge.Bottom => "底部",
            _ => null
        };
        TaskbarPositionText.Visibility = edgeName is null ? Visibility.Collapsed : Visibility.Visible;
        TaskbarPositionText.Text = edgeName is null ? string.Empty : $"主显示器任务栏位于{edgeName}";

        // The app owns auto-hide only in the auto-hide mode; anywhere else it is Windows' own.
        WindowsAutoHidePanel.Visibility = !_taskbarState.FullHide && _taskbarState.Mode != TaskbarMode.SmartHide
            && Taskbar.TaskbarAdapter.IsWindowsAutoHideOn()
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private void TaskbarFullHide_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingTaskbar || !IsLoaded) return;
        _maintenance.SetTaskbarFullHide?.Invoke(TaskbarFullHideCheck.IsChecked == true);
        LoadTaskbarSettings();
    }

    private void ShowTaskbarAlways_Click(object sender, RoutedEventArgs e)
    {
        var done = Taskbar.TaskbarAdapter.TryShowTaskbarAlways();
        LoadTaskbarSettings();
        if (!done)
        {
            TaskbarStatusText.Text = "Windows 没有接受修改，请在 Windows 任务栏设置中手动关闭自动隐藏";
        }
        else if (Taskbar.TaskbarAdapter.IsAutoHideStored() == true)
        {
            // The live state is off but Windows still stores "hidden" for the next sign-in.
            TaskbarStatusText.Text = "任务栏已显示；Windows 仍记着自动隐藏，重新登录后可能恢复。请打开 Windows 任务栏设置，把“自动隐藏任务栏”关闭一次";
        }
    }

    private void OpenWindowsTaskbarSettings_Click(object sender, RoutedEventArgs e)
    {
        _ = Services.ShellLauncher.StartAsync(
            new System.Diagnostics.ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true });
    }

    private void TaskbarEdgeReveal_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingTaskbar
            || TaskbarEdgeRevealComboBox.SelectedItem is not ComboBoxItem { Tag: string tag }
            || !Enum.TryParse<TaskbarEdgeRevealMode>(tag, out var mode))
        {
            return;
        }

        _taskbarState.EdgeRevealMode = mode;
        _taskbarState.RevealOnlyAtCorners = mode == TaskbarEdgeRevealMode.CornersOnly;
        _applyTaskbar();
        TaskbarStatusText.Text = mode switch
        {
            TaskbarEdgeRevealMode.CornersOnly => "任务栏只在底边左右两端弹出",
            TaskbarEdgeRevealMode.Disabled => "已禁止鼠标触边唤出任务栏（仍可按 Win 键或点击 Dock 开始按钮打开）",
            _ => "已恢复：鼠标碰到底边任何位置都可弹出任务栏",
        };
    }

    private void TaskbarMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loadingTaskbar
            || sender is not RadioButton { Tag: string tag }
            || !Enum.TryParse<TaskbarMode>(tag, out var mode))
        {
            return;
        }

        _taskbarState.Mode = mode;
        _applyTaskbar();
        LoadTaskbarSettings();
        LoadDesktopMode();
    }


    // The Dock page names the screen edge the Dock sits on, so its wording follows the setting.
    private void ApplyDockEdgeWording(DockEdge edge)
    {
        DockPageSubtitleText.Text = DockEdgeWording.PageSubtitle(edge);
        DockEnabledRow.Description = DockEdgeWording.EnabledDescription(edge);
        DockReserveRadio.Content = DockEdgeWording.ReserveLabel(edge);
        AutomationProperties.SetName(DockReserveRadio, DockEdgeWording.ReserveAutomationName(edge));
        DockAdvancedCaptionText.Text = DockEdgeWording.AdvancedCaption(edge);
        DockGapRow.Header = DockEdgeWording.GapHeader(edge);
        DockGapRow.Description = DockEdgeWording.GapDescription(edge);
        AutomationProperties.SetName(DockBottomGapSlider, DockEdgeWording.GapAutomationName(edge));
        DockMaximizeReleaseRow.Header = DockEdgeWording.MaximizeReleaseHeader(edge);
        DockMaximizeReleaseRow.Description = DockEdgeWording.MaximizeReleaseDescription(edge);
        AutomationProperties.SetName(DockMaximizeReleaseCheckBox, DockEdgeWording.MaximizeReleaseHeader(edge));
    }
    private void LoadDockSettings()
    {
        _loadingDock = true;
        try
        {
            DockEnabledCheckBox.IsChecked = _dockState.IsEnabled;
            DockOptionsPanel.IsEnabled = _dockState.IsEnabled;
            DockAdvancedBehaviorPanel.IsEnabled = _dockState.IsEnabled;
            DockReserveRadio.IsChecked =
                _dockState.VisibilityMode == DockVisibilityMode.ReserveWorkArea;
            DockSmartHideRadio.IsChecked =
                _dockState.VisibilityMode == DockVisibilityMode.SmartHide;
            DockIconSizeSlider.Value = _dockState.IconSize;
            DockAutoIconSizeCheckBox.IsChecked = _dockState.AutoIconSize;
            DockHoverWindowPreviewCheckBox.IsChecked = _dockState.HoverWindowPreview;
            DockHoverMagnificationCheckBox.IsChecked = _dockState.HoverMagnification;
            var magScale = DockMagnificationRules.ClampScale(_dockState.HoverMagnificationScale);
            DockHoverMagnificationScaleSlider.Value = magScale;
            DockHoverMagnificationScaleText.Text = $"{magScale:0.00}×";
            DockHoverMagnificationScaleRow.IsEnabled = _dockState.HoverMagnification;
            RefreshDockHoverMagnificationHint();
            QuietTaskbarFlashCheckBox.IsChecked = !BingLan.App.Services.TaskbarFlashingSetting.IsEnabled();
            LoadDockLook();
            DockIconSizeText.Text = $"{_dockState.IconSize:0}";
            DockMaximizeReleaseCheckBox.IsChecked = _dockState.ReleaseWhenMaximized;
            DockMaximizeReleaseRow.IsEnabled =
                _dockState.VisibilityMode == DockVisibilityMode.ReserveWorkArea;
            DockBackgroundMaximizeCheckBox.IsChecked = _dockState.ReleaseForBackgroundMaximizedWindow;
            DockBackgroundMaximizeRow.IsEnabled = DockMaximizeReleaseRow.IsEnabled && _dockState.ReleaseWhenMaximized;
            DockAutoHideAlwaysCheckBox.IsChecked = _dockState.AutoHideAlways;
            DockRevealOnAttentionCheckBox.IsChecked = _dockState.RevealOnAttention;
            DockBounceOnAttentionCheckBox.IsChecked = _dockState.BounceOnAttention;
            DockAutoHideAlwaysRow.IsEnabled = DockRevealOnAttentionRow.IsEnabled =
                _dockState.VisibilityMode == DockVisibilityMode.SmartHide;
            DockRevealModeComboBox.SelectedItem = DockRevealModeComboBox.Items
                .OfType<ComboBoxItem>()
                .First(item => (string)item.Tag == _dockState.RevealMode.ToString());
            var normalizedEdge = DockEdgeRules.Normalize(_dockState.Edge);
            DockEdgeComboBox.SelectedItem = DockEdgeComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals((string)item.Tag, normalizedEdge.ToString(), StringComparison.Ordinal))
                ?? DockEdgeComboBox.Items.OfType<ComboBoxItem>().First();
            ApplyDockEdgeWording(normalizedEdge);
            DockStartMenuButtonCheckBox.IsChecked = _dockState.ShowStartMenuButton;
            DockLauncherButtonCheckBox.IsChecked = _dockState.ShowLauncherButton;
            DockShowDesktopButtonCheckBox.IsChecked = _dockState.ShowDesktopButton;
            DockTaskViewButtonCheckBox.IsChecked = _dockState.ShowTaskViewButton;
            DockQuickSettingsButtonCheckBox.IsChecked = _dockState.ShowQuickSettingsButton;
            DockShowRunningPinsSeparatelyCheckBox.IsChecked = _dockState.ShowRunningPinsSeparately;
            DockAllowElevatedWindowControlCheckBox.IsChecked = _dockState.AllowElevatedWindowControl;
            DockBottomGapSlider.Value = _dockState.BottomGapDip;
            DockBottomGapText.Text = $"{_dockState.BottomGapDip:0} DIP";

            if (DockPage.Visibility == Visibility.Visible)
            {
                LoadSurfaceMonitorChoices(DockMonitorComboBox, _dockState.MonitorKey);
            }

            RefreshDockPinnedList();
            RefreshDockHiddenList();
        }
        finally
        {
            _loadingDock = false;
        }
    }

    private sealed record SurfaceMonitorChoice(string? MonitorKey);

    private static void LoadSurfaceMonitorChoices(ComboBox combo, string? monitorKey)
    {
        combo.Items.Clear();
        var followsPrimary = SurfaceMonitorTargetRules.FollowsPrimary(monitorKey);
        var followItem = new ComboBoxItem
        {
            Content = "跟随 Windows 主显示器",
            Tag = new SurfaceMonitorChoice(null)
        };
        combo.Items.Add(followItem);
        if (followsPrimary)
        {
            combo.SelectedItem = followItem;
        }
        foreach (var monitor in MonitorIdentityResolver.ResolveConnected().Where(monitor => monitor.IsPersistentIdentity))
        {
            var item = new ComboBoxItem
            {
                Content = $"固定在 {monitor.DisplayLabel} · {monitor.ResolutionSummary}",
                Tag = new SurfaceMonitorChoice(monitor.MonitorKey)
            };
            combo.Items.Add(item);
            if (string.Equals(monitor.MonitorKey, monitorKey, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
            }
        }
        if (combo.SelectedItem is null)
        {
            var item = new ComboBoxItem
            {
                Content = "固定显示器未连接，连接后自动恢复",
                Tag = new SurfaceMonitorChoice(monitorKey)
            };
            combo.Items.Add(item);
            combo.SelectedItem = item;
        }
    }

    private void RefreshSurfaceMonitorChoices()
    {
        var loadingDock = _loadingDock;
        var loadingTopBar = _loadingTopBar;
        _loadingDock = _loadingTopBar = true;
        try
        {
            if (DockPage.Visibility == Visibility.Visible)
            {
                LoadSurfaceMonitorChoices(DockMonitorComboBox, _dockState.MonitorKey);
            }
            if (TopBarPage.Visibility == Visibility.Visible && _topBarState is { } state)
            {
                LoadSurfaceMonitorChoices(TopBarMonitorComboBox, state.MonitorKey);
            }
        }
        finally
        {
            _loadingDock = loadingDock;
            _loadingTopBar = loadingTopBar;
        }
    }

    private void RefreshDockPinnedList(DockPinnedApp? selected = null)
    {
        var entries = _dockState.PinnedApps
            .Select(app => new DockPinnedEntry(app))
            .ToList();
        DockPinnedList.ItemsSource = entries;
        DockPinnedList.SelectedItem = entries.FirstOrDefault(entry => ReferenceEquals(entry.App, selected));
        DockPinnedEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DockPinnedFoldText.Text = $"固定的应用（{entries.Count}）";
    }

    private void RefreshDockHiddenList()
    {
        var entries = _dockState.HiddenApps
            .Select(app => new DockPinnedEntry(app))
            .ToList();
        DockHiddenList.ItemsSource = entries;
        DockHiddenEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UnhideDockApp_Click(object sender, RoutedEventArgs e)
    {
        if (DockHiddenList.SelectedItem is not DockPinnedEntry entry)
        {
            DockStatusText.Text = "请先选择一个应用";
            return;
        }

        if (DockPinRules.Unhide(_dockState, DockPinRules.IdentityKey(entry.App)))
        {
            RefreshDockHiddenList();
            ApplyDockChange($"{entry.App.DisplayName} 会重新显示在 Dock 上");
        }
    }

    private void DockSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDock || DockEnabledCheckBox is null || DockMonitorComboBox is null || DockMaximizeReleaseRow is null
            || DockAutoHideAlwaysCheckBox is null || DockRevealOnAttentionCheckBox is null
            || DockBounceOnAttentionCheckBox is null || DockShowRunningPinsSeparatelyCheckBox is null
            || DockHoverWindowPreviewCheckBox is null
            || DockBackgroundMaximizeRow is null || DockBackgroundMaximizeCheckBox is null
            || DockQuickSettingsButtonCheckBox is null || DockAllowElevatedWindowControlCheckBox is null)
        {
            return;
        }

        _dockState.IsEnabled = DockEnabledCheckBox.IsChecked == true;
        DockOptionsPanel.IsEnabled = _dockState.IsEnabled;
        DockAdvancedBehaviorPanel.IsEnabled = _dockState.IsEnabled;
        var previousVisibility = _dockState.VisibilityMode;
        _dockState.VisibilityMode = DockSmartHideRadio.IsChecked == true
            ? DockVisibilityMode.SmartHide
            : DockVisibilityMode.ReserveWorkArea;
        if (previousVisibility == DockVisibilityMode.SmartHide
            && _dockState.VisibilityMode == DockVisibilityMode.ReserveWorkArea
            && ReferenceEquals(sender, DockReserveRadio))
        {
            _loadingDock = true;
            try
            {
                DockMaximizeReleaseCheckBox.IsChecked = false;
            }
            finally
            {
                _loadingDock = false;
            }
        }
        _dockState.ReleaseWhenMaximized = DockMaximizeReleaseCheckBox.IsChecked == true;
        DockMaximizeReleaseRow.IsEnabled =
            _dockState.VisibilityMode == DockVisibilityMode.ReserveWorkArea;
        _dockState.ReleaseForBackgroundMaximizedWindow = DockBackgroundMaximizeCheckBox.IsChecked == true;
        DockBackgroundMaximizeRow.IsEnabled = DockMaximizeReleaseRow.IsEnabled && _dockState.ReleaseWhenMaximized;
        _dockState.AutoHideAlways = DockAutoHideAlwaysCheckBox.IsChecked == true;
        _dockState.RevealOnAttention = DockRevealOnAttentionCheckBox.IsChecked == true;
        _dockState.BounceOnAttention = DockBounceOnAttentionCheckBox.IsChecked == true;
        _dockState.HoverWindowPreview = DockHoverWindowPreviewCheckBox.IsChecked == true;
        DockAutoHideAlwaysRow.IsEnabled = DockRevealOnAttentionRow.IsEnabled =
            _dockState.VisibilityMode == DockVisibilityMode.SmartHide;
        if (DockRevealModeComboBox?.SelectedItem is ComboBoxItem { Tag: string revealTag }
            && Enum.TryParse<DockRevealMode>(revealTag, out var revealMode))
        {
            _dockState.RevealMode = revealMode;
        }
        if (DockEdgeComboBox?.SelectedItem is ComboBoxItem { Tag: string edgeTag }
            && Enum.TryParse<DockEdge>(edgeTag, out var dockEdge))
        {
            _dockState.Edge = DockEdgeRules.Normalize(dockEdge);
            ApplyDockEdgeWording(_dockState.Edge);
        }
        _dockState.ShowStartMenuButton = DockStartMenuButtonCheckBox.IsChecked == true;
        _dockState.ShowLauncherButton = DockLauncherButtonCheckBox.IsChecked == true;
        _dockState.ShowDesktopButton = DockShowDesktopButtonCheckBox.IsChecked == true;
        _dockState.ShowTaskViewButton = DockTaskViewButtonCheckBox.IsChecked == true;
        _dockState.ShowQuickSettingsButton = DockQuickSettingsButtonCheckBox.IsChecked == true;
        _dockState.ShowRunningPinsSeparately = DockShowRunningPinsSeparatelyCheckBox.IsChecked == true;
        _dockState.AllowElevatedWindowControl = DockAllowElevatedWindowControlCheckBox.IsChecked == true;
        if (ReferenceEquals(sender, DockMonitorComboBox)
            && DockMonitorComboBox.SelectedItem is ComboBoxItem { Tag: SurfaceMonitorChoice choice })
        {
            _dockState.MonitorKey = choice.MonitorKey;
            _dockState.MonitorDeviceName = null;
        }
        ApplyDockChange(_dockState.IsEnabled ? "已应用" : "冰蓝 Dock 已关闭");
        LoadDesktopMode();
    }

    private bool _loadingDockLook;

    private void LoadDockLook()
    {
        _loadingDockLook = true;
        try
        {
            DockFrostedRadio.IsChecked = _dockState.FrostedGlass;
            DockClearGlassRadio.IsChecked = !_dockState.FrostedGlass;
            DockFollowLookRadio.IsChecked = _dockState.FollowCardLook;
            DockCustomLookRadio.IsChecked = !_dockState.FollowCardLook;
            DockCustomLookPanel.Visibility = _dockState.FollowCardLook ? Visibility.Collapsed : Visibility.Visible;
            DockColorEditor.Text = _dockState.SurfaceColor;
            DockOpacitySlider.Value = _dockState.SurfaceOpacity;
            DockOpacityText.Text = $"{_dockState.SurfaceOpacity * 100:0}%";
            var preview = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(_dockState.SurfaceColor)!);
            preview.Freeze();
            DockColorPreview.Background = preview;
            PaletteSwatches.Select(
                DockPaletteSwatches,
                _dockState.FollowCardLook
                    ? null
                    : DesktopStyleRules.Palettes.FirstOrDefault(palette => palette.Body == _dockState.SurfaceColor)?.Key);
        }
        finally
        {
            _loadingDockLook = false;
        }
        RefreshAppearanceOverrides();
    }

    private void DockLook_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDockLook || _loadingDock || DockCustomLookRadio is null)
        {
            return;
        }

        _dockState.FollowCardLook = DockFollowLookRadio.IsChecked == true;
        ApplyDockChange(_dockState.FollowCardLook ? "Dock 跟随卡片外观" : "Dock 使用自定义外观");
        LoadDockLook();
    }

    private void DockFrosted_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDockLook || _loadingDock || DockFrostedRadio is null)
        {
            return;
        }

        _dockState.FrostedGlass = DockFrostedRadio.IsChecked == true;
        ApplyDockChange(_dockState.FrostedGlass ? "Dock 已切换为磨砂玻璃" : "Dock 已切换为清透玻璃");
    }

    private void DockOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingDockLook || _loadingDock || DockOpacityText is null)
        {
            return;
        }

        _dockState.SurfaceOpacity = e.NewValue;
        DockOpacityText.Text = $"{e.NewValue * 100:0}%";
        ApplyDockChange("已调整 Dock 玻璃浓度");
    }

    private void DockColorEditor_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            DockColorEditor_Commit(sender, e);
            e.Handled = true;
        }
    }

    private void DockColorEditor_Commit(object sender, RoutedEventArgs e)
    {
        if (_loadingDockLook)
        {
            return;
        }

        var color = WidgetAppearanceRules.CoerceColorOrDefault(DockColorEditor.Text, _dockState.SurfaceColor);
        if (color != _dockState.SurfaceColor)
        {
            _dockState.SurfaceColor = color;
            ApplyDockChange("已调整 Dock 颜色");
        }
        LoadDockLook();
    }

    private void DockChooseColor_Click(object sender, RoutedEventArgs e)
    {
        var current = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(_dockState.SurfaceColor)!;
        if (!NativeColorDialog.TryPickColor(this, current, out var chosen))
        {
            return;
        }

        _dockState.SurfaceColor = chosen;
        ApplyDockChange("已调整 Dock 颜色");
        LoadDockLook();
    }

    // ---------------------------------------------------------------- 顶端信息条

    private void LoadTopBarSettings()
    {
        if (_topBarState is not { } state)
        {
            return;
        }

        _loadingTopBar = true;
        try
        {
            TopBarEnabledCheckBox.IsChecked = state.IsEnabled;
            TopBarOptionsPanel.IsEnabled = state.IsEnabled;
            TopBarSearchBehaviorGroup.IsEnabled = state.IsEnabled;
            TopBarAdvancedBehaviorPanel.IsEnabled = state.IsEnabled;
            TopBarReserveRadio.IsChecked = state.VisibilityMode == TopBarVisibilityMode.ReserveTopEdge;
            TopBarSmartHideRadio.IsChecked = state.VisibilityMode == TopBarVisibilityMode.SmartHide;
            TopBarHideWhenDesktopIconsVisibleCheckBox.IsChecked = state.HideWhenDesktopIconsVisible;
            UpdateTopBarDesktopIconsHint();
            TopBarPositionComboBox.SelectedIndex = state.ShowAtBottom ? 1 : 0;
            ApplyTopBarPositionWording(state.ShowAtBottom);
            TopBarHeightSlider.Value = Math.Clamp(
                double.IsFinite(state.Height) ? state.Height : TopBarState.DefaultHeightDip,
                TopBarState.MinimumHeightDip,
                TopBarState.MaximumHeightDip);
            LoadTopBarSearchHotkey();

            if (TopBarPage.Visibility == Visibility.Visible)
            {
                LoadSurfaceMonitorChoices(TopBarMonitorComboBox, state.MonitorKey);
            }

            LoadTopBarVisualEditor();
            LoadTopBarLook();
        }
        finally
        {
            _loadingTopBar = false;
        }
    }

    private void TopBarSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingTopBar || _topBarState is not { } state
            || TopBarEnabledCheckBox is null || TopBarMonitorComboBox is null || TopBarPositionComboBox is null)
        {
            return;
        }

        state.IsEnabled = TopBarEnabledCheckBox.IsChecked == true;
        TopBarOptionsPanel.IsEnabled = state.IsEnabled;
        TopBarSearchBehaviorGroup.IsEnabled = state.IsEnabled;
        TopBarAdvancedBehaviorPanel.IsEnabled = state.IsEnabled;
        state.VisibilityMode = TopBarSmartHideRadio.IsChecked == true
            ? TopBarVisibilityMode.SmartHide
            : TopBarVisibilityMode.ReserveTopEdge;
        state.HideWhenDesktopIconsVisible = TopBarHideWhenDesktopIconsVisibleCheckBox?.IsChecked == true;
        UpdateTopBarDesktopIconsHint();
        if (ReferenceEquals(sender, TopBarPositionComboBox) && TopBarPositionComboBox.SelectedIndex >= 0)
        {
            state.ShowAtBottom = TopBarPositionComboBox.SelectedIndex == 1;
            ApplyTopBarPositionWording(state.ShowAtBottom);
        }
        if (ReferenceEquals(sender, TopBarMonitorComboBox)
            && TopBarMonitorComboBox.SelectedItem is ComboBoxItem { Tag: SurfaceMonitorChoice choice })
        {
            state.MonitorKey = choice.MonitorKey;
            state.MonitorDeviceName = null;
        }
        LoadTopBarVisualEditor();
        ApplyTopBarChange(state.IsEnabled ? "已应用" : "顶部信息条已关闭");
        RefreshAppearanceOverrides();
    }

    internal void RefreshTopBarDesktopIconsHint() => UpdateTopBarDesktopIconsHint();

    private void UpdateTopBarDesktopIconsHint()
    {
        if (TopBarHideDesktopIconsHintText is null)
        {
            return;
        }

        TopBarHideDesktopIconsHintText.Visibility = _taskbarState.FullHide
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ApplyTopBarPositionWording(bool atBottom)
    {
        TopBarReserveRadio.Content = atBottom ? "始终显示，预留底部空间" : "始终显示，预留顶部空间";
        AutomationProperties.SetName(TopBarReserveRadio, (string)TopBarReserveRadio.Content);
    }

    private void SelectTopBarSearchEngine(string? engineKey)
    {
        if (TopBarSearchEngineComboBox is null)
        {
            return;
        }
        var normalized = TopBarSearchRowRules.NormalizeEngineKey(engineKey);
        foreach (var entry in TopBarSearchEngineComboBox.Items)
        {
            if (entry is ComboBoxItem { Tag: string tag } item
                && string.Equals(tag, normalized, StringComparison.OrdinalIgnoreCase))
            {
                TopBarSearchEngineComboBox.SelectedItem = item;
                return;
            }
        }
        if (TopBarSearchEngineComboBox.Items.Count > 0)
        {
            TopBarSearchEngineComboBox.SelectedIndex = 0;
        }
    }

    private void UpdateTopBarSearchEngineUi(TopBarState state)
    {
        var inlineOn = state.SearchInline == true;
        var customSelected = TopBarSearchRowRules.NormalizeEngineKey(state.SearchEngine)
            == TopBarSearchRowRules.EngineCustom;
        TopBarSearchInlineRow.IsEnabled = state.Modules.Search;
        TopBarSearchEngineRow.Visibility = inlineOn ? Visibility.Visible : Visibility.Collapsed;
        TopBarSearchEngineRow.IsEnabled = state.Modules.Search && inlineOn;
        TopBarSearchCustomUrlRow.Visibility = inlineOn && customSelected ? Visibility.Visible : Visibility.Collapsed;
        TopBarSearchCustomUrlRow.IsEnabled = state.Modules.Search && inlineOn;
    }

    private void TopBarSearchCustomUrl_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitTopBarSearchCustomUrl();
            e.Handled = true;
        }
    }

    private void TopBarSearchCustomUrl_Commit(object sender, RoutedEventArgs e) =>
        CommitTopBarSearchCustomUrl();

    private void CommitTopBarSearchCustomUrl()
    {
        if (_loadingTopBar || _topBarState is not { } state || TopBarSearchCustomUrlTextBox is null)
        {
            return;
        }

        var raw = TopBarSearchCustomUrlTextBox.Text.Trim();
        if (raw.Length == 0)
        {
            SetTopBarSearchCustomUrlError(null);
            if (state.SearchCustomUrl is null)
            {
                return;
            }
            state.SearchCustomUrl = null;
            ApplyTopBarChange("已清空自定义网址，未填写时将回退到必应");
            return;
        }

        if (!TopBarSearchRowRules.IsValidCustomTemplate(raw))
        {
            const string message = "格式无效：需包含 {0} 占位符且为有效的 http/https 网址，当前未保存";
            SetTopBarSearchCustomUrlError(message);
            if (TopBarStatusText is not null)
            {
                TopBarStatusText.Text = message;
            }
            return;
        }

        SetTopBarSearchCustomUrlError(null);
        if (string.Equals(state.SearchCustomUrl, raw, StringComparison.Ordinal))
        {
            return;
        }

        state.SearchCustomUrl = raw;
        TopBarSearchCustomUrlTextBox.Text = raw;
        ApplyTopBarChange("已保存自定义搜索网址");
    }

    private void SetTopBarSearchCustomUrlError(string? message)
    {
        if (TopBarSearchCustomUrlErrorText is null)
        {
            return;
        }

        if (string.IsNullOrEmpty(message))
        {
            TopBarSearchCustomUrlErrorText.Text = string.Empty;
            TopBarSearchCustomUrlErrorText.Visibility = Visibility.Collapsed;
            return;
        }

        TopBarSearchCustomUrlErrorText.Text = message;
        TopBarSearchCustomUrlErrorText.Visibility = Visibility.Visible;
    }

    private static bool IsTopBarOrderModuleAvailable(TopBarModuleKind kind) =>
        kind != TopBarModuleKind.TrayOverflow || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    private void MoveTopBarModule(TopBarModuleKind kind, int delta)
    {
        if (_topBarState is not { } state)
        {
            return;
        }

        if (!TopBarRules.MoveModule(state, kind, delta, IsTopBarOrderModuleAvailable))
        {
            return;
        }

        LoadTopBarVisualEditor();
        ApplyTopBarChange($"已调整“{TopBarRules.ModuleLabel(kind)}”位置");
    }

    private void MoveTopBarModuleSide(TopBarModuleKind kind, TopBarModuleSide targetSide)
    {
        if (_topBarState is not { } state)
        {
            return;
        }

        if (!TopBarRules.MoveModuleToSide(state, kind, targetSide))
        {
            return;
        }

        LoadTopBarVisualEditor();
        var sideName = targetSide == TopBarModuleSide.Left ? "左侧" : "右侧";
        ApplyTopBarChange($"已将“{TopBarRules.ModuleLabel(kind)}”移到{sideName}");
    }

    private void TopBarResetOrder_Click(object sender, RoutedEventArgs e)
    {
        if (_topBarState is not { } state || !TopBarRules.ResetOrder(state))
        {
            return;
        }

        LoadTopBarVisualEditor();
        ApplyTopBarChange("已恢复顶部信息条默认模块顺序");
    }

    // ---------------------------------------------------------------- 顶栏搜索热键

    /// <summary>
    /// A click-to-record capture: the next modifier-plus-key press becomes the search
    /// hotkey. Bare keys are refused (they would swallow typing system-wide) and the
    /// optional probe rejects combinations another program already owns.
    /// </summary>
    private bool _recordingSearchHotkey;

    private void LoadTopBarSearchHotkey()
    {
        if (TopBarSearchHotkeyButton is null || TopBarSearchHotkeyHint is null)
        {
            return;
        }
        var configured = _maintenance.Hotkeys.Launcher;
        TopBarSearchHotkeyHint.Text = string.Empty;
        TopBarSearchHotkeyButton.Content = string.IsNullOrWhiteSpace(configured)
            ? "未设置"
            : TopBarSearchRules.ParseHotkey(configured) is { } binding
                ? TopBarSearchRules.FormatHotkey(binding)
                : configured;
    }

    private void TopBarSearchHotkeyClear_Click(object sender, RoutedEventArgs e)
    {
        _recordingSearchHotkey = false;
        GlobalHotkeyRules.Set(_maintenance.Hotkeys, GlobalHotkeyKind.Launcher, string.Empty);
        if (_topBarState is not null)
        {
            _topBarState.SearchHotkey = string.Empty;
        }
        LoadTopBarSearchHotkey();
        _maintenance.ApplyGlobalHotkeys();
        ApplyTopBarChange("已清空总览卡快捷键");
    }

    private void TopBarSearchHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (_topBarState is null)
        {
            return;
        }
        _recordingSearchHotkey = !_recordingSearchHotkey;
        if (_recordingSearchHotkey)
        {
            TopBarSearchHotkeyHint.Text = string.Empty;
            TopBarSearchHotkeyButton.Content = "按下组合键…";
            TopBarSearchHotkeyButton.Focus();
        }
        else
        {
            LoadTopBarSearchHotkey();
        }
    }

    private void TopBarSearchHotkey_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_recordingSearchHotkey || _topBarState is not { } state)
        {
            return;
        }
        e.Handled = true;
        // With Alt held the real key arrives on SystemKey.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Escape)
        {
            StopSearchHotkeyRecording(state);
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None)
        {
            return;
        }
        if (HotkeyToken(key) is not { } token)
        {
            TopBarSearchHotkeyHint.Text = "这个键不能作为热键主键";
            return;
        }
        var parts = new List<string>(5);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            parts.Add("Ctrl");
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            parts.Add("Alt");
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            parts.Add("Shift");
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows))
        {
            parts.Add("Win");
        }
        if (parts.Count == 0)
        {
            TopBarSearchHotkeyHint.Text = "需要至少一个修饰键（Ctrl/Alt/Shift/Win）";
            return;
        }
        parts.Add(token);
        var text = string.Join("+", parts);
        if (TopBarSearchRules.ParseHotkey(text) is null)
        {
            TopBarSearchHotkeyHint.Text = "组合无效";
            return;
        }
        if (GlobalHotkeyRules.FindInternalConflict(_maintenance.Hotkeys, GlobalHotkeyKind.Launcher, text) is { } conflict)
        {
            TopBarSearchHotkeyHint.Text = GlobalHotkeyRules.FormatConflictHint(
                GlobalHotkeyProbeResult.OwnedByBingLan(conflict));
            return;
        }
        if (_probeTopBarSearchHotkey?.Invoke(text) is { IsAvailable: false } probe)
        {
            TopBarSearchHotkeyHint.Text = GlobalHotkeyRules.FormatConflictHint(probe);
            return;
        }
        GlobalHotkeyRules.Set(_maintenance.Hotkeys, GlobalHotkeyKind.Launcher, text);
        state.SearchHotkey = text;
        StopSearchHotkeyRecording(state);
        _maintenance.ApplyGlobalHotkeys();
        ApplyTopBarChange("已更新搜索热键");
    }

    private void TopBarSearchHotkey_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_recordingSearchHotkey && _topBarState is { } state)
        {
            StopSearchHotkeyRecording(state);
        }
    }

    private void StopSearchHotkeyRecording(TopBarState state)
    {
        _recordingSearchHotkey = false;
        LoadTopBarSearchHotkey();
    }

    private static string? HotkeyToken(Key key) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString(),
        >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(),
        >= Key.F1 and <= Key.F24 => key.ToString(),
        Key.Space => "Space",
        _ => null
    };

    private void LoadTopBarLook()
    {
        if (_topBarState is not { } state)
        {
            return;
        }

        _loadingTopBarLook = true;
        try
        {
            TopBarFollowLookRadio.IsChecked = state.FollowCardLook;
            TopBarCustomLookRadio.IsChecked = !state.FollowCardLook;
            TopBarCustomLookPanel.Visibility = state.FollowCardLook ? Visibility.Collapsed : Visibility.Visible;
            TopBarColorEditor.Text = state.SurfaceColor;
            TopBarOpacitySlider.Value = state.SurfaceOpacity;
            TopBarOpacityText.Text = $"{state.SurfaceOpacity * 100:0}%";
        }
        finally
        {
            _loadingTopBarLook = false;
        }
        RefreshAppearanceOverrides();
    }

    private void RefreshTopBarMaterialControls(TopBarState state)
    {
        if (TopBarColorPreview is null)
        {
            return;
        }

        var surface = DesktopStyleRules.TopBar(_maintenance.Style, state).Surface;
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(surface)!;
        var preview = new System.Windows.Media.SolidColorBrush(color);
        preview.Freeze();
        TopBarColorPreview.Background = preview;
    }

    private void TopBarLook_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingTopBarLook || _loadingTopBar || _topBarState is null || TopBarCustomLookRadio is null)
        {
            return;
        }

        _topBarState.FollowCardLook = TopBarFollowLookRadio.IsChecked == true;
        ApplyTopBarChange(_topBarState.FollowCardLook ? "信息条跟随卡片外观" : "信息条使用自定义外观");
        LoadTopBarLook();
    }

    private void TopBarOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingTopBarLook || _loadingTopBar || _topBarState is not { FollowCardLook: false } state || TopBarOpacityText is null)
        {
            return;
        }

        state.SurfaceOpacity = e.NewValue;
        TopBarOpacityText.Text = $"{e.NewValue * 100:0}%";
        RefreshTopBarMaterialControls(state);
        ApplyTopBarChange("已调整信息条不透明度");
    }

    private void TopBarHeight_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TopBarHeightText is not null)
        {
            TopBarHeightText.Text = $"{e.NewValue:0} DIP";
        }
        // IsLoaded keeps the parse-time coercion (unset Value snapping to the minimum)
        // from counting as a user change before the window even exists.
        if (!IsLoaded || _loadingTopBar || _topBarState is null)
        {
            return;
        }

        _topBarState.Height = e.NewValue;
        ApplyTopBarChange("已调整信息条高度");
    }

    private void TopBarColorEditor_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            TopBarColorEditor_Commit(sender, e);
            e.Handled = true;
        }
    }

    private void TopBarColorEditor_Commit(object sender, RoutedEventArgs e)
    {
        if (_loadingTopBarLook || _topBarState is not { FollowCardLook: false } state)
        {
            return;
        }

        var color = WidgetAppearanceRules.CoerceColorOrDefault(TopBarColorEditor.Text, state.SurfaceColor);
        if (color != state.SurfaceColor)
        {
            state.SurfaceColor = color;
            ApplyTopBarChange("已调整信息条颜色");
        }
        LoadTopBarLook();
    }

    private void TopBarChooseColor_Click(object sender, RoutedEventArgs e)
    {
        if (_topBarState is not { FollowCardLook: false } state)
        {
            return;
        }

        var current = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(state.SurfaceColor)!;
        if (!NativeColorDialog.TryPickColor(this, current, out var chosen))
        {
            return;
        }

        state.SurfaceColor = chosen;
        ApplyTopBarChange("已调整信息条颜色");
        LoadTopBarLook();
    }

    private void ApplyTopBarChange(string status)
    {
        if (TopBarStatusText is not null)
        {
            TopBarStatusText.Text = status;
        }
        // Let the current input/selection message finish, and apply only the latest
        // slider or preset value if several events arrived in the same dispatcher turn.
        if (_topBarApplyQueued) return;
        _topBarApplyQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _topBarApplyQueued = false;
            _applyTopBar?.Invoke();
            LoadDesktopMode();
        }, DispatcherPriority.Background);
    }

    private void QuietTaskbarFlash_Click(object sender, RoutedEventArgs e)
    {
        var quiet = QuietTaskbarFlashCheckBox.IsChecked == true;
        try
        {
            BingLan.App.Services.TaskbarFlashingSetting.SetEnabled(!quiet);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException
            or System.Security.SecurityException or IOException)
        {
            QuietTaskbarFlashCheckBox.IsChecked = !quiet;
            TaskbarStatusText.Text = $"无法更改任务栏闪烁设置：{exception.Message}";
            return;
        }
        TaskbarStatusText.Text = quiet
            ? "已关闭任务栏应用闪烁，新消息只在 Dock 上标记"
            : "已恢复 Windows 默认的任务栏应用闪烁";
    }

    private void DockIconSize_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingDock || DockIconSizeText is null)
        {
            return;
        }

        _dockState.IconSize = e.NewValue;
        DockIconSizeText.Text = $"{e.NewValue:0}";
        ApplyDockChange("已调整图标大小");
    }

    private void DockAutoIconSize_Changed(object sender, RoutedEventArgs e)
    {
        // DockStatusText parses after this row; a null means XAML loading is still
        // running and the checked state is the initial one, not a user action.
        if (_loadingDock || DockAutoIconSizeCheckBox is null || DockStatusText is null)
        {
            return;
        }

        _dockState.AutoIconSize = DockAutoIconSizeCheckBox.IsChecked == true;
        ApplyDockChange(
            _dockState.AutoIconSize ? "已开启自动缩小图标" : "已关闭自动缩小图标");
    }

    private void DockHoverMagnification_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDock || DockHoverMagnificationCheckBox is null || DockHoverMagnificationScaleRow is null || DockStatusText is null)
        {
            return;
        }

        _dockState.HoverMagnification = DockHoverMagnificationCheckBox.IsChecked == true;
        DockHoverMagnificationScaleRow.IsEnabled = _dockState.HoverMagnification;
        RefreshDockHoverMagnificationHint();
        ApplyDockChange(DockMagnificationRules.ToggleStatusMessage(
            _dockState.HoverMagnification,
            _maintenance.Style.Motion,
            SystemParameters.ClientAreaAnimation));
    }

    private void RefreshDockHoverMagnificationHint()
    {
        if (DockHoverMagnificationRow is null)
        {
            return;
        }

        DockHoverMagnificationRow.Description = DockMagnificationRules.SettingDescription(
            _dockState.HoverMagnification,
            _maintenance.Style.Motion,
            SystemParameters.ClientAreaAnimation);
    }

    private void DockHoverMagnificationScale_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingDock || DockHoverMagnificationScaleText is null)
        {
            return;
        }

        var clamped = DockMagnificationRules.ClampScale(Math.Round(e.NewValue, 2));
        _dockState.HoverMagnificationScale = clamped;
        DockHoverMagnificationScaleText.Text = $"{clamped:0.00}×";
        ApplyDockChange("已调整悬停放大强度");
    }

    private void DockBottomGap_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingDock || DockBottomGapText is null)
        {
            return;
        }

        _dockState.BottomGapDip = e.NewValue;
        DockBottomGapText.Text = $"{e.NewValue:0} DIP";
        ApplyDockChange("已调整距底部高度");
    }

    private void ImportTaskbarPins_Click(object sender, RoutedEventArgs e)
    {
        var added = _maintenance.ImportTaskbarPins();
        RefreshDockPinnedList();
        DockStatusText.Text = added > 0 ? $"已导入 {added} 个应用" : "任务栏上的应用都已在 Dock 中";
    }

    private void AddDockApp_Click(object sender, RoutedEventArgs e)
    {
        AppPickerDialog.Open(this, _dockState.PinnedApps, chosen =>
        {
            var pinned = chosen.Where(app => DockPinRules.Pin(_dockState, app)).ToList();
            RefreshDockPinnedList(pinned.LastOrDefault());
            ApplyDockChange(pinned.Count > 0 ? $"已固定 {pinned.Count} 个应用" : "所选应用已在 Dock 中");
        });
    }

    private void MoveDockAppUp_Click(object sender, RoutedEventArgs e) => MoveSelectedDockApp(-1);

    private void MoveDockAppDown_Click(object sender, RoutedEventArgs e) => MoveSelectedDockApp(1);

    private void MoveSelectedDockApp(int offset)
    {
        if (DockPinnedList.SelectedItem is not DockPinnedEntry entry)
        {
            DockStatusText.Text = "请先选择一个应用";
            return;
        }

        var key = DockPinRules.IdentityKey(entry.App);
        if (DockPinRules.Move(_dockState, key, DockPinRules.IndexOf(_dockState, key) + offset))
        {
            RefreshDockPinnedList(entry.App);
            ApplyDockChange("已调整顺序");
        }
    }

    private void UnpinDockApp_Click(object sender, RoutedEventArgs e)
    {
        if (DockPinnedList.SelectedItem is not DockPinnedEntry entry)
        {
            DockStatusText.Text = "请先选择一个应用";
            return;
        }

        if (DockPinRules.Unpin(_dockState, DockPinRules.IdentityKey(entry.App)))
        {
            RefreshDockPinnedList();
            ApplyDockChange($"已取消固定 {entry.App.DisplayName}");
        }
    }

    private bool _loadingUpdates;

    private void LoadUpdateSettings()
    {
        _loadingUpdates = true;
        try
        {
            var updater = _maintenance.Updater;
            AppVersionText.Text = updater is null
                ? "冰蓝桌面"
                : $"冰蓝桌面 {updater.CurrentVersion.ToString(3)}";
            var version = updater?.CurrentVersion ?? typeof(SettingsWindow).Assembly.GetName().Version;
            NavVersionText.Text = version is null ? string.Empty : $"版本 {version.ToString(3)}";
            AutoCheckUpdatesCheckBox.IsChecked = updater?.AutoCheck == true;
            AutoCheckUpdatesCheckBox.IsEnabled = updater is not null;
        }
        finally
        {
            _loadingUpdates = false;
        }
        RefreshUpdateView();
    }

    private void RefreshUpdateView()
    {
        if (_isClosed)
        {
            return;
        }
        var updater = _maintenance.Updater;
        CheckUpdatesButton.IsEnabled = updater is { IsBusy: false };
        UpdateStatusText.Text = updater?.Status ?? "此运行方式不提供更新检查。";
        var badgeText = UpdateService.FormatAvailableBadgeText(updater?.Available);
        if (badgeText is not null)
        {
            NavUpdateBadgeText.Text = badgeText;
            AutomationProperties.SetName(NavUpdateBadgeButton, $"{badgeText}，前往通用设置查看更新");
            NavUpdateBadgeButton.Visibility = Visibility.Visible;
            GeneralNavUpdateDot.Visibility = Visibility.Visible;
        }
        else
        {
            NavUpdateBadgeText.Text = string.Empty;
            AutomationProperties.SetName(NavUpdateBadgeButton, string.Empty);
            NavUpdateBadgeButton.Visibility = Visibility.Collapsed;
            GeneralNavUpdateDot.Visibility = Visibility.Collapsed;
        }
        if (updater?.Available is { } release)
        {
            UpdateAvailableCard.Visibility = Visibility.Visible;
            UpdateAvailableTitle.Text = $"新版本 {release.Version.ToString(3)}";
            UpdateNotesText.Text = release.Notes.Length > 0 ? release.Notes : "这个版本没有附更新说明。";
            var installable = updater.IsInstalled && release.Installer is not null;
            InstallUpdateButton.Visibility = installable ? Visibility.Visible : Visibility.Collapsed;
            InstallUpdateButton.IsEnabled = !updater.IsBusy;
            OpenReleasePageButton.Content = updater.IsInstalled ? "查看发布页" : "获取免安装版";
            if (updater.IsInstalled)
            {
                InstallUpdateNoteText.Text = installable
                    ? "安装时冰蓝桌面会暂时退出，装完自动重新打开。"
                    : "这个版本没有可校验的安装包，请在发布页下载。";
            }
            else
            {
                InstallUpdateNoteText.Text = "从发布页下载免安装 ZIP，退出冰蓝桌面后解压覆盖原目录。";
            }
        }
        else
        {
            UpdateAvailableCard.Visibility = Visibility.Collapsed;
        }
    }

    private void NavUpdateBadge_Click(object sender, RoutedEventArgs e) =>
        SelectNavigationPage(SettingsNavigationRules.GeneralPageKey);

    private bool _loadingGameMode;

    internal void RefreshGameMode()
    {
        if (GameModeCheckBox is null)
        {
            return;
        }
        _loadingGameMode = true;
        try
        {
            GameModeCheckBox.IsChecked = _maintenance.IsGameModeActive();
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
        _maintenance.SetGameMode(GameModeCheckBox.IsChecked == true);
        RefreshGameMode();
    }

    private void AutoCheckUpdates_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingUpdates || _maintenance.Updater is not { } updater)
        {
            return;
        }
        updater.AutoCheck = AutoCheckUpdatesCheckBox.IsChecked == true;
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_maintenance.Updater is not { } updater)
        {
            return;
        }
        try
        {
            await updater.CheckNowAsync();
        }
        catch (Exception exception)
        {
            Services.StartupLog.Write($"检查更新点击异常：{exception.GetType().Name}: {exception.Message}");
            if (!_isClosed)
            {
                UpdateStatusText.Text = "检查更新失败：发生意外错误，请稍后重试";
                CheckUpdatesButton.IsEnabled = !updater.IsBusy;
            }
        }
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_maintenance.Updater is not { } updater)
        {
            return;
        }
        try
        {
            await updater.DownloadAndInstallAsync();
        }
        catch (Exception exception)
        {
            Services.StartupLog.Write($"安装更新点击异常：{exception.GetType().Name}: {exception.Message}");
            if (!_isClosed)
            {
                UpdateStatusText.Text = "下载失败：发生意外错误，请稍后重试";
                CheckUpdatesButton.IsEnabled = !updater.IsBusy;
                InstallUpdateButton.IsEnabled = !updater.IsBusy;
            }
        }
    }

    private void OpenReleasePage_Click(object sender, RoutedEventArgs e) =>
        _maintenance.Updater?.OpenReleasePage();

    private void OpenWebsite_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl("https://binglan.win");

    private void OpenRepository_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl("https://github.com/keros68/binglan");

    private static void OpenExternalUrl(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Services.StartupLog.Write($"打开外部链接失败（{url}）：{exception.Message}");
        }
    }

    private void ApplyDockChange(string status)
    {
        _applyDock();
        DockStatusText.Text = status;
    }

    private void SelectNavigationPage(string link)
    {
        var (page, section) = SettingsNavigationRules.ResolveLink(link, topBarAvailable: _topBarState is not null);
        var item = SettingsNavigationList.Items
            .OfType<ListBoxItem>()
            .FirstOrDefault(candidate => candidate.IsEnabled && candidate.Visibility == Visibility.Visible && Equals(candidate.Tag, page));
        if (item is null)
        {
            page = SettingsNavigationRules.DefaultPageKey;
            section = null;
            item = SettingsNavigationList.Items
                .OfType<ListBoxItem>()
                .FirstOrDefault(candidate => candidate.IsEnabled && candidate.Visibility == Visibility.Visible && Equals(candidate.Tag, page));
            if (item is null)
            {
                return;
            }
        }

        var alreadySelected = ReferenceEquals(SettingsNavigationList.SelectedItem, item);
        SettingsNavigationList.SelectedItem = item;
        if (alreadySelected)
        {
            ShowPage(page);
        }
        ExpandFoldForSection(section);
        switch (section)
        {
            case "Layout":
                RevealElement(AppearanceLayoutFold);
                break;
            case "CleanDesktop":
                RevealElement(CleanDesktopRow);
                break;
            case "Backup":
                RevealElement(BackupList);
                break;
            case "Privacy":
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

    private void RefreshComponentList(
        WidgetWindowBase? preferredWindow = null,
        DesktopComponentKind? preferredKind = null)
    {
        if (DesktopComponentList is null)
        {
            return;
        }

        var windows = GetActiveScreenWindows();
        SyncObservedWidgetTitles(windows);
        var entries = new List<DesktopComponentSettingsEntry>();
        foreach (var kind in CurrentComponentKinds)
        {
            var matchingWindows = windows
                .Where(window =>
                    TryGetDesktopComponentKind(window, out var windowKind) &&
                    windowKind == kind)
                .ToArray();
            if (matchingWindows.Length == 0)
            {
                entries.Add(CreateComponentEntry(kind, null));
                continue;
            }

            entries.AddRange(matchingWindows.Select(window => CreateComponentEntry(kind, window)));
        }
        entries.AddRange(windows
            .Where(window => !TryGetDesktopComponentKind(window, out _))
            .Select(CreateWidgetEntry));
        if (!_widgetProvider().OfType<FileBoxWindow>().Any(box => box.IsUnclaimedDesktop))
        {
            entries.Add(new DesktopComponentSettingsEntry(
                UnclaimedDesktopRules.Title,
                "未归类文件",
                _maintenance.ReadUnclaimedDesktopStatus().Short,
                null,
                null)
            {
                IsUnclaimedPlaceholder = true
            });
        }

        var previousWasUnclaimed = _selectedComponentEntry?.IsUnclaimedDesktop == true;
        DesktopComponentList.ItemsSource = entries;
        if (entries.Any(entry => entry.Window is FileBoxWindow))
        {
            ClearQuickActionFallbackStatus();
        }
        var selected = preferredWindow is not null
            ? entries.FirstOrDefault(entry => ReferenceEquals(entry.Window, preferredWindow))
            : null;
        // The unclaimed box comes and goes as a window; the selection stays on it.
        selected ??= previousWasUnclaimed && preferredKind is null
            ? entries.FirstOrDefault(entry => entry.IsUnclaimedDesktop)
            : null;
        selected ??= preferredKind is { } requestedKind
            ? entries.FirstOrDefault(entry => entry.Kind == requestedKind)
            : null;
        selected ??= entries.FirstOrDefault();
        DesktopComponentList.SelectedItem = selected;
        if (selected is not null)
        {
            ScrollSelectedComponentIntoView(selected);
        }
        else
        {
            UpdateMoveScreenControls(null);
        }
        ScheduleComponentListOverflowUpdate();
    }

    private DesktopComponentSettingsEntry CreateComponentEntry(
        DesktopComponentKind kind,
        WidgetWindowBase? window)
    {
        var component = ActiveDesktopExperience.GetComponent(kind);
        var locked = window?.IsWidgetLocked ?? component.IsLocked;
        return new DesktopComponentSettingsEntry(
            window is null ? DesktopExperienceRules.GetComponentName(kind) : GetWidgetName(window),
            kind == DesktopComponentKind.Todo ? "待办卡片" : "桌面信息",
            !component.IsVisible ? "未显示" : locked ? "已锁定" : "可拖动",
            kind,
            window);
    }

    private static DesktopComponentSettingsEntry CreateWidgetEntry(WidgetWindowBase window)
    {
        var typeName = window switch
        {
            NoteWidgetWindow => "普通便签",
            FileBoxWindow { IsGrouped: true } => "组合收纳盒",
            FileBoxWindow => "文件收纳盒",
            _ => "桌面卡片"
        };
        return new DesktopComponentSettingsEntry(
            GetWidgetListDisplayName(window),
            typeName,
            !IsWidgetShown(window) ? "未显示" : window.IsWidgetLocked ? "已锁定" : "可拖动",
            null,
            window);
    }

    private static bool TryGetDesktopComponentKind(
        WidgetWindowBase window,
        out DesktopComponentKind kind)
    {
        switch (window)
        {
            case TodoWidgetWindow:
                kind = DesktopComponentKind.Todo;
                return true;
            case InformationWidgetWindow { ComponentKind: { } componentKind }:
                kind = componentKind;
                return true;
            case QuickPlacesWindow places:
                kind = places.ComponentKind;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    private static string GetWidgetName(WidgetWindowBase window) => window switch
    {
        TodoWidgetWindow todo => todo.State.Title,
        NoteWidgetWindow note => note.State.Title,
        FileBoxWindow box => box.State.Title,
        InformationWidgetWindow { ComponentKind: { } kind } =>
            DesktopExperienceRules.GetComponentName(kind),
        _ => window.Title
    };

    private static string GetWidgetListDisplayName(WidgetWindowBase window) => window switch
    {
        FileBoxWindow box => FileBoxGroupRules.FormatGroupDisplayTitle(box.Tabs, box.State.Id),
        _ => GetWidgetName(window)
    };

    private void PresetRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loadingExperience || sender is not RadioButton radio || radio.Tag is not string tag)
        {
            return;
        }
        if (Enum.TryParse<DesktopLayoutPreset>(tag, out var preset))
        {
            UpdatePresetPreview(preset);
        }
    }

    // Previews use the same placements as applying a preset, with current card colours.
    private void UpdatePresetPreview(DesktopLayoutPreset preset)
    {
        _previewPreset = preset;
        if (_presetPreviewQueued || _isClosed) return;
        _presetPreviewQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _presetPreviewQueued = false;
            if (_isClosed) return;
            if (!IsPresetPreviewPageVisible())
            {
                _presetPreviewDirty = true;
                return;
            }
            _presetPreviewDirty = false;
            RenderPresetPreviews(_previewPreset);
        }));
    }

    private void RenderPresetPreviews(DesktopLayoutPreset preset)
    {
        var experience = ActiveDesktopExperience;
        var area = GetActiveScreenPreviewWorkAreaDip();
        PresetPreviewImage.Source = ThemePreviewRenderer.RenderPreset(preset, experience, area);
        QuietPresetThumb.Source = ThemePreviewRenderer.RenderPreset(DesktopLayoutPreset.QuietInformation, experience, area);
        GlacierPresetThumb.Source = ThemePreviewRenderer.RenderPreset(DesktopLayoutPreset.GlacierWorkbench, experience, area);
        ApplePresetThumb.Source = ThemePreviewRenderer.RenderPreset(DesktopLayoutPreset.TransparentApple, experience, area);
        CenterClockPresetThumb.Source = ThemePreviewRenderer.RenderPreset(DesktopLayoutPreset.CenterClock, experience, area);
    }

    private Rect GetActiveScreenPreviewWorkAreaDip()
    {
        if (IsMultiScreenActive
            && _multiScreenOptions.FirstOrDefault(option =>
                string.Equals(option.ScreenKey, _activeScreenKey, StringComparison.Ordinal)) is { } selected
            && selected.WorkingArea.HasArea)
        {
            var scale = ScreenProfileAccessor.ResolveScale(selected.Dpi);
            return new Rect(
                selected.WorkingArea.Left / scale,
                selected.WorkingArea.Top / scale,
                selected.WorkingArea.Width / scale,
                selected.WorkingArea.Height / scale);
        }

        return SystemParameters.WorkArea;
    }

    private void ApplyLayout_Click(object sender, RoutedEventArgs e)
    {
        var experience = ActiveDesktopExperience;
        experience.ActivePreset = GetSelectedPreset();
        DesktopExperienceRules.Normalize(experience);
        ApplyActiveLayoutPreset(experience);
        var presetName = DesktopExperienceRules.GetPresetName(experience.ActivePreset);
        LayoutStatusText.Text = IsMultiScreenActive
            ? $"已将“{presetName}”应用到 {ActiveScreenDisplayName()}"
            : $"已应用“{presetName}”";
    }

    private DesktopLayoutPreset GetSelectedPreset()
    {
        if (GlacierWorkbenchPresetRadio.IsChecked == true)
        {
            return DesktopLayoutPreset.GlacierWorkbench;
        }
        if (CenterClockPresetRadio.IsChecked == true)
        {
            return DesktopLayoutPreset.CenterClock;
        }
        return TransparentApplePresetRadio.IsChecked == true
            ? DesktopLayoutPreset.TransparentApple
            : DesktopLayoutPreset.QuietInformation;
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

    private static (double Width, double Height) GetMinimumComponentSize(
        DesktopComponentKind kind,
        double fontScale = 1d,
        DesktopInformationDensity density = DesktopInformationDensity.Standard,
        bool showPeripheralBatteryHeader = true) =>
        kind switch
        {
            DesktopComponentKind.Todo => (226d, 166d),
            DesktopComponentKind.Weather => (180d, DesktopExperienceRules.CalculateWeatherMinHeight(fontScale, density)),
            DesktopComponentKind.PeripheralBattery => (180d, DesktopExperienceRules.CalculatePeripheralBatteryMinHeight(fontScale, density, showPeripheralBatteryHeader)),
            DesktopComponentKind.FocusAssistant => (240d, DesktopExperienceRules.CalculateFocusAssistantMinHeight(fontScale, density)),
            _ => (180d, 72d)
        };

    private static double ParseSize(
        string value,
        double fallback,
        double minimum,
        double maximum) =>
        double.TryParse(value, out var parsed)
            ? Math.Clamp(parsed, minimum, maximum)
            : fallback;

    private void CityAttribution_RequestNavigate(
        object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled = true;
        _ = Services.ShellLauncher.StartAsync(
            new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
    }

    private async void SearchCity_Click(object sender, RoutedEventArgs e) =>
        await SearchCityAsync();

    private async Task SearchCityAsync()
    {
        CancelSearch();
        var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        SearchCityButton.IsEnabled = false;
        ApplyCityButton.IsEnabled = false;
        CityResultsList.ItemsSource = null;
        CityResultsList.Visibility = Visibility.Collapsed;
        CitySearchStatusText.Text = "正在搜索…";

        try
        {
            var outcome = await _citySearchService.SearchAsync(
                CityQueryEditor.Text,
                cancellation.Token);
            if (cancellation.IsCancellationRequested ||
                !ReferenceEquals(_searchCancellation, cancellation))
            {
                return;
            }

            CityResultsList.ItemsSource = outcome.Results;
            // The list only takes room while there is something to choose.
            CityResultsList.Visibility = outcome.Results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            CitySearchStatusText.Text = outcome.Message;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // 关闭窗口或开始新搜索时安静取消旧请求。
        }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cancellation))
            {
                _searchCancellation = null;
                SearchCityButton.IsEnabled = true;
            }
            cancellation.Dispose();
        }
    }

    private void CityQueryEditor_KeyDown(
        object sender,
        System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
        {
            return;
        }

        _ = SearchCityAsync();
        e.Handled = true;
    }

    private void CityResultsList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) =>
        ApplyCityButton.IsEnabled = CityResultsList.SelectedItem is CitySearchResult;

    private void ApplyCity_Click(object sender, RoutedEventArgs e)
    {
        if (CityResultsList.SelectedItem is not CitySearchResult selected)
        {
            return;
        }

        _applyCity(selected);
        UpdateCurrentCity(selected.DisplayName);
        CitySearchStatusText.Text = "城市已保存，正在刷新天气";
    }

    private void UpdateCurrentCity(string city) =>
        CurrentCityText.Text = string.IsNullOrWhiteSpace(city)
            ? "当前城市：未设置"
            : $"当前城市：{city.Trim()}";

    private void CancelSearch()
    {
        _searchCancellation?.Cancel();
        _searchCancellation = null;
    }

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
