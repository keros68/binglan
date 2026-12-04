using System.Windows;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private bool _loadingUnclaimedDesktop;

    internal void RefreshUnclaimedDesktopSettings()
    {
        var duplicates = _maintenance.FindDuplicateMappings().Count;
        DuplicateMappingsRow.Visibility = duplicates > 0 ? Visibility.Visible : Visibility.Collapsed;
        DuplicateMappingsRow.Description = $"{duplicates} 个文件同时在多个收纳盒里";

        var (enabled, frameless, temporarilyHidden) = _maintenance.ReadUnclaimedDesktopSettings();
        var cleanDesktop = _maintenance.IsCleanDesktopEnabled();
        var showFramelessRow = cleanDesktop && enabled ? Visibility.Visible : Visibility.Collapsed;
        _loadingUnclaimedDesktop = true;
        try
        {
            UnclaimedDesktopRow.IsEnabled = cleanDesktop;
            UnclaimedDesktopCheckBox.IsChecked = enabled;
            UnclaimedDesktopFramelessRow.Visibility = showFramelessRow;
            UnclaimedDesktopFramelessRow.IsEnabled = cleanDesktop && enabled;
            UnclaimedDesktopFramelessCheckBox.IsChecked = frameless;
            UnclaimedDesktopHiddenHint.Visibility = cleanDesktop && !enabled
                ? Visibility.Visible : Visibility.Collapsed;
            UnclaimedDesktopShowNowButton.Visibility = temporarilyHidden
                ? Visibility.Visible : Visibility.Collapsed;

            FileBoxUnclaimedRow.IsEnabled = cleanDesktop;
            FileBoxUnclaimedRow.Description = cleanDesktop
                ? "尚未放入普通文件收纳盒的桌面项目会显示在未归类区"
                : "需先在「桌面方案」页开启「隐藏 Windows 桌面图标」后生效";
            FileBoxUnclaimedCheckBox.IsChecked = enabled;
            FileBoxUnclaimedFramelessRow.Visibility = showFramelessRow;
            FileBoxUnclaimedFramelessRow.IsEnabled = cleanDesktop && enabled;
            FileBoxUnclaimedFramelessCheckBox.IsChecked = frameless;

            var status = _maintenance.ReadUnclaimedDesktopStatus();
            UnclaimedPanelStatusRow.Description = status.Detail;
            UnclaimedPanelShowNowButton.Visibility = temporarilyHidden
                ? Visibility.Visible : Visibility.Collapsed;
            UnclaimedPanelEnabledRow.IsEnabled = cleanDesktop;
            UnclaimedPanelEnabledCheckBox.IsChecked = enabled;
            UnclaimedPanelFramelessRow.IsEnabled = cleanDesktop && enabled;
            UnclaimedPanelFramelessCheckBox.IsChecked = frameless;
            UnclaimedPanelCleanDesktopRow.Visibility = cleanDesktop ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            _loadingUnclaimedDesktop = false;
        }
    }

    private void UnclaimedDesktopCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingUnclaimedDesktop)
        {
            _maintenance.SetUnclaimedDesktopEnabled(UnclaimedDesktopCheckBox.IsChecked == true);
        }
    }

    private void UnclaimedDesktopFramelessCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingUnclaimedDesktop)
        {
            _maintenance.SetUnclaimedDesktopFrameless(UnclaimedDesktopFramelessCheckBox.IsChecked == true);
        }
    }

    private void FileBoxUnclaimedCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingUnclaimedDesktop)
        {
            _maintenance.SetUnclaimedDesktopEnabled(FileBoxUnclaimedCheckBox.IsChecked == true);
        }
    }

    private void FileBoxUnclaimedFramelessCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingUnclaimedDesktop)
        {
            _maintenance.SetUnclaimedDesktopFrameless(FileBoxUnclaimedFramelessCheckBox.IsChecked == true);
        }
    }

    private void UnclaimedPanelEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingUnclaimedDesktop)
        {
            _maintenance.SetUnclaimedDesktopEnabled(UnclaimedPanelEnabledCheckBox.IsChecked == true);
        }
    }

    private void UnclaimedPanelFramelessCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingUnclaimedDesktop)
        {
            _maintenance.SetUnclaimedDesktopFrameless(UnclaimedPanelFramelessCheckBox.IsChecked == true);
        }
    }

    private void UnclaimedDesktopShowNow_Click(object sender, RoutedEventArgs e) =>
        _maintenance.ShowUnclaimedDesktopNow();

    private void CleanDuplicateMappings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new DuplicateMappingsDialog(_maintenance.FindDuplicateMappings()) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            _maintenance.RemoveDuplicateMappings(dialog.Selected);
        }
        RefreshUnclaimedDesktopSettings();
    }
}
