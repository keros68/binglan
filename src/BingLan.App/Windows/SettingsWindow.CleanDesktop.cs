using System.Windows;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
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
}
