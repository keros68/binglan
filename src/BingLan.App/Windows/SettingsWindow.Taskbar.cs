using System.Windows;
using System.Windows.Controls;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using RadioButton = System.Windows.Controls.RadioButton;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private bool IsTaskbarFullyHidden =>
        _taskbarState.FullHide && (_maintenance.IsTaskbarFullHideActiveOrRestoring?.Invoke()
            ?? (TopBarWindow.CanShowTrayPanel && (_topBarState is { IsEnabled: true, Modules.TrayOverflow: true }
                || _dockState is { IsEnabled: true, ShowControlCenterButton: true })));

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
            ? !_taskbarState.FullHide && _taskbarState.Mode == TaskbarMode.SmartHide && activeMode == TaskbarMode.SmartHide
                ? "当前：自动隐藏（如需任务栏始终显示，请在上方改选“系统默认”、“透明”或“模糊”）"
                : $"当前：{activeName}"
            : activeMode == TaskbarMode.SystemDefault
                ? $"当前保持系统默认：{problem}"
                : $"当前：{activeName}（{problem}）";

        var fullHideHoldingOrRestoring = _maintenance.IsTaskbarFullHideActiveOrRestoring?.Invoke() == true;
        TaskbarRetryTransparentButton.Visibility = !_taskbarState.FullHide && !fullHideHoldingOrRestoring
            && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
            && _taskbarState.Mode is TaskbarMode.Transparent or TaskbarMode.Blur
            && _maintenance.IsTaskbarTransparentTripped?.Invoke() == true
                ? Visibility.Visible
                : Visibility.Collapsed;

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
        // Skip while SmartHide/FullHide is still restoring asynchronously to avoid a transient flash.
        var showResidualWindowsAutoHide = !_taskbarState.FullHide
            && !fullHideHoldingOrRestoring
            && _taskbarState.Mode != TaskbarMode.SmartHide
            && activeMode != TaskbarMode.SmartHide
            && Taskbar.TaskbarAdapter.IsWindowsAutoHideOn();
        WindowsAutoHidePanel.Visibility = showResidualWindowsAutoHide
            ? Visibility.Visible
            : Visibility.Collapsed;
        DesktopModeWindowsAutoHideText.Text = "Windows 的“自动隐藏任务栏”仍处于开启状态，当前任务栏设置不需要它。";
        DesktopModeWindowsAutoHidePanel.Visibility = showResidualWindowsAutoHide
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void TaskbarRetryTransparent_Click(object sender, RoutedEventArgs e)
    {
        TaskbarRetryTransparentButton.IsEnabled = false;
        try
        {
            if (_maintenance.RetryTaskbarTransparentAsync is { } retryAsync)
            {
                var statusMessage = await retryAsync();
                if (!IsLoaded)
                {
                    return;
                }
                LoadTaskbarSettings();
                LoadDesktopMode();
                if (!string.IsNullOrEmpty(statusMessage))
                {
                    TaskbarStatusText.Text = statusMessage;
                }
            }
            else
            {
                _maintenance.RetryTaskbarTransparent?.Invoke();
                LoadTaskbarSettings();
                LoadDesktopMode();
            }
        }
        finally
        {
            if (IsLoaded)
            {
                TaskbarRetryTransparentButton.IsEnabled = true;
            }
        }
    }

    private void TaskbarFullHide_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingTaskbar || !IsLoaded) return;
        var enabled = TaskbarFullHideCheck.IsChecked == true;
        _maintenance.SetTaskbarFullHide?.Invoke(enabled);
        LoadTaskbarSettings();
        LoadDesktopMode();
        if (!enabled && _taskbarState.Mode == TaskbarMode.SmartHide && _taskbarStatus().Problem.Length == 0)
        {
            TaskbarStatusText.Text = "已关闭完全隐藏；当前样式仍为“自动隐藏”，如需始终显示请在上方改选“系统默认”或“透明”";
        }
    }

    private void ShowTaskbarAlways_Click(object sender, RoutedEventArgs e)
    {
        var done = Taskbar.TaskbarAdapter.TryShowTaskbarAlways();
        LoadTaskbarSettings();
        LoadDesktopMode();
        if (!done)
        {
            const string message = "Windows 没有接受修改，请在 Windows 任务栏设置中手动关闭自动隐藏";
            TaskbarStatusText.Text = message;
            DesktopModeWindowsAutoHideText.Text = message;
            DesktopModeWindowsAutoHidePanel.Visibility = Visibility.Visible;
        }
        else if (Taskbar.TaskbarAdapter.IsAutoHideStored() == true)
        {
            // The live state is off but Windows still stores "hidden" for the next sign-in.
            const string message = "任务栏已显示；Windows 仍记着自动隐藏，重新登录后可能恢复。请打开 Windows 任务栏设置，把“自动隐藏任务栏”关闭一次";
            TaskbarStatusText.Text = message;
            DesktopModeWindowsAutoHideText.Text = message;
            DesktopModeWindowsAutoHidePanel.Visibility = Visibility.Visible;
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
}
