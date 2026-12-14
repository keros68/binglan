using System.Windows;
using System.Windows.Controls;
using BingLan.Core.Models;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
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

        UndoAuthorLookButton.Visibility = _maintenance.CanUndoAuthorLook() ? Visibility.Visible : Visibility.Collapsed;
        RefreshSchemeSummary(match, activeMode, problem);
        RefreshModulesHub();
    }

    private async void ApplyAuthorLook_Click(object sender, RoutedEventArgs e) =>
        await RunAuthorLookAsync(() => _maintenance.ApplyAuthorLook(
            AuthorLookTaskbarCheckBox.IsChecked == true, AuthorLookIconsCheckBox.IsChecked == true),
            "。右键卡片可改样式和大小，右键 Dock 空白处可调整 Dock");

    private async void UndoAuthorLook_Click(object sender, RoutedEventArgs e) =>
        await RunAuthorLookAsync(_maintenance.UndoAuthorLook, string.Empty);

    private async Task RunAuthorLookAsync(Func<Task<string>> change, string hint)
    {
        ApplyAuthorLookButton.IsEnabled = UndoAuthorLookButton.IsEnabled = false;
        try
        {
            var message = await change();
            AuthorLookStatusText.Text = message.Length > 0 && _maintenance.CanUndoAuthorLook() ? message + hint : message;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AuthorLookStatusText.Text = $"未能完成：{ex.Message}";
        }
        finally
        {
            AuthorLookStatusText.Visibility = AuthorLookStatusText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ApplyAuthorLookButton.IsEnabled = UndoAuthorLookButton.IsEnabled = true;
            LoadDesktopMode();
        }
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
                !topBar.IsEnabled ? "已关闭" : TopBarSummary(topBar, includePosition: false),
                match.TopBarChanged);
        }
        var activeName = IsTaskbarFullyHidden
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

    private string TopBarSummary(TopBarState state, bool includePosition)
    {
        if (_maintenance.IsTopBarHiddenForDesktopIcons?.Invoke() == true)
            return "桌面图标可见，顶栏已隐藏";
        var position = includePosition ? (state.ShowAtBottom ? "底部 · " : "顶部 · ") : string.Empty;
        var mode = state.VisibilityMode == TopBarVisibilityMode.SmartHide ? "智能隐藏" : "始终显示";
        return $"{position}{mode} · {CountTopBarModules(state)} 个模块";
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
}
