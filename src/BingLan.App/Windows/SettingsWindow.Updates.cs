using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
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
            var notes = BingLan.Core.Services.UpdateNotesText.ToPlainText(release.Notes);
            UpdateNotesText.Text = notes.Length > 0 ? notes : "这个版本没有附更新说明。";
            var installable = updater.IsInstalled && release.Installer is not null;
            InstallUpdateButton.Visibility = installable ? Visibility.Visible : Visibility.Collapsed;
            InstallUpdateButton.Content = updater.IsDownloading ? "取消下载" : "下载并安装";
            InstallUpdateButton.IsEnabled = !updater.IsBusy || updater.IsDownloading;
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
            if (!_isClosed && updater.Available is not null)
            {
                // 卡片在页首，页面已往下翻时滚回去，让“下载并安装”直接可见。
                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                    () => UpdateAvailableCard.BringIntoView());
            }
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
            if (updater.IsDownloading)
            {
                updater.CancelDownload();
                return;
            }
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
}
