using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using BingLan.App.Themes;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Themes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Orientation = System.Windows.Controls.Orientation;

namespace BingLan.App.Windows;

/// <summary>
/// Mandatory first-run onboarding guide (and replayable setup wizard from Settings).
/// On fresh installs, settings are committed once at completion and closing early prompts
/// the user to either continue or exit cleanly without marking onboarding completed.
/// </summary>
public partial class OnboardingWindow : Window
{
    private static readonly string[] StepSubtitles =
    [
        "选一套最顺手的桌面形态，之后随时可在设置中心切换。",
        "可选填写称呼与天气城市；所有内容仅保存在本机。",
        "为你自动匹配常用应用，完成即可一键启动。",
        "了解这三条，日常使用更顺手。"
    ];

    private readonly OnboardingActions _actions;
    private readonly FrameworkElement[] _steps;
    private readonly Border[] _stepChips;
    private readonly TextBlock[] _stepChipTexts;
    private readonly List<EntryRow> _entryRows = [];
    private CancellationTokenSource? _searchCancellation;
    private int _step;
    private bool _themeImported;
    private bool _completed;
    private bool _confirmedExit;
    private string? _selectedMonitorKey;
    private bool _monitorChangedByUser;
    private OnboardingTrialWindow? _trial;
    private string? _downloadsFolder;

    public OnboardingWindow(OnboardingActions actions)
    {
        _actions = actions;
        AccessibilityThemeManager.EnsureInitialized();
        InitializeComponent();
        ApplyWindowTheme();
        SourceInitialized += (_, _) => ApplyWindowTheme();

        _steps = [StyleStep, PersonalStep, EntriesStep, ReadyStep];
        _stepChips = [StepChip0, StepChip1, StepChip2, StepChip3];
        _stepChipTexts = [StepChipText0, StepChipText1, StepChipText2, StepChipText3];

        // Mode & glass defaults (fresh install defaults to AppleStyle per OnboardingFlowRules).
        AppleModeRadio.IsChecked = actions.InitialDesktopMode == DesktopMode.AppleStyle;
        HybridModeRadio.IsChecked = actions.InitialDesktopMode == DesktopMode.IceBlueHybrid;
        NativeModeRadio.IsChecked = actions.InitialDesktopMode == DesktopMode.WindowsNative;
        GuideGlassLightRadio.IsChecked = actions.InitialGlassMode == GlassMode.Light;
        GuideGlassDarkRadio.IsChecked = actions.InitialGlassMode == GlassMode.Dark;
        GuideGlassClearRadio.IsChecked = actions.InitialGlassMode == GlassMode.Clear;

        // Multi-screen picker only appears when multiple displays exist.
        if (actions.Monitors.Count > 1)
        {
            MonitorRow.Visibility = Visibility.Visible;
            MonitorSelector.ItemsSource = actions.Monitors;
            MonitorSelector.SelectedItem = actions.Monitors.FirstOrDefault(monitor => monitor.IsPrimary)
                ?? actions.Monitors.FirstOrDefault();
        }

        GreetingNameEditor.Text = actions.GreetingName;
        if (!string.IsNullOrWhiteSpace(actions.CurrentWeatherCity))
        {
            CitySearchStatusText.Text = $"当前城市：{actions.CurrentWeatherCity}";
            CitySearchStatusText.Visibility = Visibility.Visible;
        }
        GuideCleanDesktopRow.Visibility = actions.CanCleanDesktop ? Visibility.Visible : Visibility.Collapsed;
        GuideCleanDesktopCheckBox.IsChecked = actions.InitialCleanDesktop;

        SetDownloadsFolder(actions.DownloadsFolder);
        // A replay adds the downloads entry again only when the user ticks it.
        DownloadsCheckBox.IsChecked &= actions.IsMandatory;
        StartupCheckBox.IsEnabled = actions.CanChangeStartup && actions.InitialStartupEnabled.HasValue;
        StartupCheckBox.IsChecked = actions.CanChangeStartup ? actions.InitialStartupEnabled : false;
        if (actions.CanChangeStartup && !actions.InitialStartupEnabled.HasValue)
        {
            StartupRow.Description = "无法读取开机启动状态，可继续完成引导。";
        }
        CancelReplayButton.Visibility = actions.IsMandatory ? Visibility.Collapsed : Visibility.Visible;

        ShowStep(0);
        Loaded += async (_, _) => await LoadEntriesAsync();
        Closing += OnClosing;
    }

    private DesktopMode SelectedDesktopMode =>
        HybridModeRadio?.IsChecked == true
            ? DesktopMode.IceBlueHybrid
            : NativeModeRadio?.IsChecked == true
                ? DesktopMode.WindowsNative
                : DesktopMode.AppleStyle;

    private GlassMode SelectedGlassMode =>
        GuideGlassDarkRadio?.IsChecked == true
            ? GlassMode.Dark
            : GuideGlassClearRadio?.IsChecked == true
                ? GlassMode.Clear
                : GlassMode.Light;

    private void ApplyWindowTheme()
    {
        var dark = AccessibilityThemeManager.IsDarkAppMode && !AccessibilityThemeManager.IsHighContrastEnabled;
        var translucent = new WindowInteropHelper(this).Handle != IntPtr.Zero
            && SettingsBackdrop.Apply(this, dark);
        SettingsPalette.ApplyToWindow(
            Resources,
            AccessibilityThemeManager.IsHighContrastEnabled,
            dark,
            translucent);
    }

    private void ModeChoice_Changed(object sender, RoutedEventArgs e)
    {
        // The author's desktop hides the icons; the next step shows the switch, so it can be turned off there.
        if (IsLoaded && _actions.CanCleanDesktop && GuideCleanDesktopCheckBox is not null)
        {
            GuideCleanDesktopCheckBox.IsChecked = AuthorLookRadio.IsChecked == true || _actions.InitialCleanDesktop;
        }
        if (GuideGlassGroup is not null && AuthorLookRadio is not null)
        {
            // The author's look brings its own card material.
            GuideGlassGroup.Visibility = AuthorLookRadio.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        }
        if (IsLoaded && _step == (int)OnboardingStep.Style)
        {
            UpdateReadyTipText();
        }
    }

    private void ShowStep(int step)
    {
        _step = Math.Clamp(step, 0, _steps.Length - 1);
        for (var index = 0; index < _steps.Length; index++)
        {
            _steps[index].Visibility = index == _step ? Visibility.Visible : Visibility.Collapsed;
            UpdateStepChip(index);
        }

        var currentStep = (OnboardingStep)_step;
        var mode = SelectedDesktopMode;
        StepText.Text = $"第 {_step + 1} / {_steps.Length} 步";
        StepTitleText.Text = OnboardingFlowRules.GetStepTitle(currentStep, mode);
        StepSubtitleText.Text = StepSubtitles[_step];

        // Importing applies the theme to the live desktop at once, which the first-run guide
        // has not started yet; it stays available from the settings and when replaying.
        ImportThemeButton.Visibility = _step == 0 && !_actions.IsMandatory
            ? Visibility.Visible
            : Visibility.Collapsed;
        TrialCardsButton.Visibility = _step == 0 && _actions.IsMandatory ? Visibility.Visible : Visibility.Collapsed;

        if (currentStep == OnboardingStep.StarterApps)
        {
            var showDockApps = OnboardingFlowRules.IncludesDockStarterApps(mode);
            DockAppsSection.Visibility = showDockApps ? Visibility.Visible : Visibility.Collapsed;
            NativeNoDockNotice.Visibility = showDockApps ? Visibility.Collapsed : Visibility.Visible;
        }
        else if (currentStep == OnboardingStep.Ready)
        {
            UpdateReadyTipText();
        }

        BackButton.Visibility = _step > 0 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = _step == _steps.Length - 1 ? "开始使用冰蓝桌面" : "下一步";
    }

    private void UpdateReadyTipText()
    {
        if (ReadyModeTipText is not null)
        {
            ReadyModeTipText.Text = OnboardingFlowRules.GetModeTipForReadyStep(SelectedDesktopMode);
        }
    }

    private void UpdateStepChip(int index)
    {
        var chip = _stepChips[index];
        var text = _stepChipTexts[index];
        var label = OnboardingFlowRules.GetShortStepLabel((OnboardingStep)index);
        if (index < _step)
        {
            text.Text = $"✓ {label}";
            chip.SetResourceReference(Border.BackgroundProperty, "SettingsAccentSoftBrush");
            chip.SetResourceReference(Border.BorderBrushProperty, "SettingsCardBorderBrush");
            text.SetResourceReference(TextBlock.ForegroundProperty, "IceActionBrush");
            text.FontWeight = FontWeights.Medium;
        }
        else if (index == _step)
        {
            text.Text = $"{index + 1} {label}";
            chip.SetResourceReference(Border.BackgroundProperty, "SettingsAccentFillBrush");
            chip.BorderBrush = System.Windows.Media.Brushes.Transparent;
            text.SetResourceReference(TextBlock.ForegroundProperty, "IceActionTextBrush");
            text.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            text.Text = $"{index + 1} {label}";
            chip.SetResourceReference(Border.BackgroundProperty, "SettingsPillTrackBrush");
            chip.SetResourceReference(Border.BorderBrushProperty, "SettingsCardBorderBrush");
            text.SetResourceReference(TextBlock.ForegroundProperty, "IceMutedInkBrush");
            text.FontWeight = FontWeights.Normal;
        }
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_step < _steps.Length - 1)
        {
            ShowStep(_step + 1);
            return;
        }

        CommitAndFinish();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => ShowStep(Math.Max(0, _step - 1));

    private void CancelReplay_Click(object sender, RoutedEventArgs e)
    {
        _confirmedExit = true;
        Close();
    }

    private void CommitAndFinish()
    {
        var mode = SelectedDesktopMode;
        // A replay keeps the current desktop for anything left as it was; only choices the
        // user changed in the guide are applied.
        var modeChanged = OnboardingFlowRules.ShouldApplyChoice(_actions.IsMandatory, mode, _actions.InitialDesktopMode);
        var glassChanged = OnboardingFlowRules.ShouldApplyChoice(_actions.IsMandatory, SelectedGlassMode, _actions.InitialGlassMode);
        if ((_actions.IsMandatory && _selectedMonitorKey is not null) || _monitorChangedByUser)
        {
            _actions.ApplyMonitor(_selectedMonitorKey);
        }
        if (!_themeImported)
        {
            if (modeChanged)
            {
                _actions.ApplyPreset(OnboardingFlowRules.DefaultPreset);
            }
            if (glassChanged)
            {
                _actions.ApplyGlassMode(SelectedGlassMode);
            }
            if (AuthorLookRadio.IsChecked == true)
            {
                _actions.UseAuthorLook();
            }
        }

        _actions.ApplyGreetingName(GreetingNameEditor.Text.Trim());
        if (CityResultsList.SelectedItem is CitySearchResult city)
        {
            _actions.ApplyCity(city);
        }

        var pinnedApps = OnboardingFlowRules.IncludesDockStarterApps(mode)
            ? _entryRows
                .Where(row => row.CheckBox.IsChecked == true && row.App is not null)
                .Select(row => row.App!)
                .ToList()
            : [];
        _actions.ApplyEntries(pinnedApps, DownloadsCheckBox.IsChecked == true ? _downloadsFolder : null);
        if (modeChanged)
        {
            _actions.ApplyDesktopMode(mode);
        }

        if (_actions.CanCleanDesktop)
        {
            _actions.ApplyCleanDesktop(GuideCleanDesktopCheckBox.IsChecked == true);
        }
        var startupEnabled = StartupCheckBox.IsChecked == true;
        if (_actions.CanChangeStartup && _actions.InitialStartupEnabled.HasValue
            && (_actions.IsMandatory || startupEnabled != _actions.InitialStartupEnabled))
        {
            _actions.SetStartupEnabled(startupEnabled);
        }

        _actions.Complete();
        _completed = true;
        Close();
        if (OpenSettingsCheckBox.IsChecked == true)
        {
            _actions.OpenSettings();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        var action = OnboardingFlowRules.EvaluateCloseAttempt(_actions.IsMandatory, _completed, _confirmedExit);
        if (action == OnboardingCloseAction.PromptContinueOrExit)
        {
            e.Cancel = true;
            ExitConfirmOverlay.Visibility = Visibility.Visible;
            ContinueOnboardingButton.Focus();
            return;
        }

        _searchCancellation?.Cancel();
        _trial?.Close();
    }

    private void TrialCards_Click(object sender, RoutedEventArgs e)
    {
        if (_trial is not null) { _trial.Activate(); return; }
        var trial = new OnboardingTrialWindow(SelectedGlassMode) { Owner = this };
        _trial = trial;
        Hide();
        try { trial.ShowDialog(); }
        catch
        {
            trial.Close();
            Show();
            throw;
        }
        finally { _trial = null; }
        if (trial.ContinueSetup)
        {
            Show();
            Activate();
        }
        else
        {
            _confirmedExit = true;
            Close();
            (_actions.ExitTrial ?? _actions.ExitApp)();
        }
    }

    private void ContinueOnboarding_Click(object sender, RoutedEventArgs e)
    {
        ExitConfirmOverlay.Visibility = Visibility.Collapsed;
    }

    private void ConfirmExitApp_Click(object sender, RoutedEventArgs e)
    {
        _confirmedExit = true;
        ExitConfirmOverlay.Visibility = Visibility.Collapsed;
        Close();
        _actions.ExitApp();
    }

    private void MonitorSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MonitorSelector.SelectedItem is OnboardingMonitor monitor)
        {
            _selectedMonitorKey = monitor.MonitorKey;
            _monitorChangedByUser |= IsLoaded;
        }
    }

    private void SetDownloadsFolder(string? folder)
    {
        _downloadsFolder = folder;
        DownloadsFolderText.Text = folder ?? "未找到下载文件夹";
        DownloadsCheckBox.IsEnabled = folder is not null;
        DownloadsCheckBox.IsChecked = folder is not null;
    }

    private void ChooseDownloads_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择作为“下载”入口的文件夹",
            InitialDirectory = _downloadsFolder ?? string.Empty
        };
        if (dialog.ShowDialog(this) == true)
        {
            SetDownloadsFolder(dialog.FolderName);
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
            var preview = _actions.ReadTheme(dialog.FileName);
            if (preview.Package is null)
            {
                ThemeStatusText.Text = preview.Error;
                ThemeStatusText.Visibility = Visibility.Visible;
                return;
            }

            ThemeStatusText.Text = "正在匹配本机应用…";
            ThemeStatusText.Visibility = Visibility.Visible;
            var outcome = await _actions.ImportTheme(dialog.FileName);
            ThemeStatusText.Text = outcome.Message;
            _themeImported = outcome.Succeeded;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Runtime.InteropServices.COMException)
        {
            ThemeStatusText.Text = $"导入未完成：{exception.Message}";
            ThemeStatusText.Visibility = Visibility.Visible;
        }
    }

    private void CityAttribution_RequestNavigate(
        object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled = true;
        _ = Services.ShellLauncher.StartAsync(
            new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
    }

    private async void SearchCity_Click(object sender, RoutedEventArgs e) => await SearchCityAsync();

    private void CityQueryEditor_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _ = SearchCityAsync();
            e.Handled = true;
        }
    }

    private async Task SearchCityAsync()
    {
        _searchCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        SearchCityButton.IsEnabled = false;
        CityResultsList.ItemsSource = null;
        CityResultsContainer.Visibility = Visibility.Collapsed;
        CitySearchStatusText.Text = "正在搜索…";
        CitySearchStatusText.Visibility = Visibility.Visible;
        try
        {
            var outcome = await _actions.CitySearch.SearchAsync(CityQueryEditor.Text, cancellation.Token);
            if (!ReferenceEquals(_searchCancellation, cancellation))
            {
                return;
            }
            CityResultsList.ItemsSource = outcome.Results;
            if (outcome.Results.Count > 0)
            {
                CityResultsList.SelectedIndex = 0;
                CityResultsContainer.Visibility = Visibility.Visible;
                CitySearchStatusText.Text = "已选中首个匹配城市，也可在列表中改选。";
            }
            else
            {
                CitySearchStatusText.Text = outcome.Message;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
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

    private async Task LoadEntriesAsync()
    {
        EntriesStatusText.Text = "正在匹配本机常用应用…";
        IReadOnlyList<OnboardingEntry> entries;
        try
        {
            entries = await _actions.DetectEntries();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"查找本机应用失败：{exception}");
            EntriesStatusText.Text = "未检测到常用应用，之后可在 Dock 设置中手动添加。";
            return;
        }
        EntryRows.Children.Clear();
        _entryRows.Clear();
        foreach (var entry in entries)
        {
            var row = new EntryRow(entry.Slot, entry.App);
            if (!_actions.IsMandatory)
            {
                // A replay must not re-pin apps the user has since removed from the Dock.
                row.CheckBox.IsChecked = false;
            }
            _entryRows.Add(row);
            EntryRows.Children.Add(BuildRow(row));
        }
        var found = entries.Count(entry => entry.App is not null);
        EntriesStatusText.Text = found > 0
            ? $"已自动匹配 {found} 个常用应用，勾选后将固定到冰蓝 Dock："
            : "未自动匹配到常用应用，可点击「选择…」手动指定。";
    }

    private FrameworkElement BuildRow(EntryRow row)
    {
        var border = new Border
        {
            Margin = new Thickness(4),
            Padding = new Thickness(12, 8, 10, 8),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1)
        };
        border.SetResourceReference(Border.BackgroundProperty, "SettingsSurfaceHoverBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "SettingsCardBorderBrush");

        var panel = new DockPanel { LastChildFill = true };
        var choose = new Button
        {
            Content = "选择…",
            Padding = new Thickness(10, 3, 10, 3),
            MinHeight = 28,
            FontSize = 12,
            Margin = new Thickness(8, 0, 0, 0)
        };
        AutomationProperties.SetName(choose, $"为{AppSlotCatalog.GetName(row.Slot)}选择应用");
        DockPanel.SetDock(choose, System.Windows.Controls.Dock.Right);
        choose.Click += (_, _) => ChooseApp(row);
        panel.Children.Add(choose);
        row.CheckBox.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(row.CheckBox);
        row.Refresh();
        border.Child = panel;
        return border;
    }

    private void ChooseApp(EntryRow row)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"选择{AppSlotCatalog.GetName(row.Slot)}应用",
            Filter = "应用程序 (*.exe;*.lnk)|*.exe;*.lnk",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            DereferenceLinks = true
        };
        if (dialog.ShowDialog(this) != true
            || !string.Equals(Path.GetExtension(dialog.FileName), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        row.App = DockPinRules.CreateFromExecutable(dialog.FileName);
        if (row.App is not null)
        {
            row.App.DisplayName = BingLan.App.Dock.DockAppResolver.GetFileDescription(dialog.FileName) ?? row.App.DisplayName;
        }
        row.CheckBox.IsChecked = row.App is not null;
        row.Refresh();
    }

    private sealed class EntryRow(string slot, DockPinnedApp? app)
    {
        public string Slot { get; } = slot;
        public DockPinnedApp? App { get; set; } = app;
        public CheckBox CheckBox { get; } = new() { IsChecked = app is not null };

        public void Refresh()
        {
            CheckBox.IsEnabled = App is not null;
            CheckBox.Content = App is null
                ? $"{AppSlotCatalog.GetName(Slot)}：未找到"
                : $"{AppSlotCatalog.GetName(Slot)} · {App.DisplayName}";
            AutomationProperties.SetName(CheckBox, $"固定{CheckBox.Content}");
        }
    }
}
