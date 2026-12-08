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

            var status = _maintenance.ReadUnclaimedDesktopStatus();
            UnclaimedPanelStatusRow.Description = status.Detail;
            UnclaimedPanelShowNowButton.Visibility = temporarilyHidden
                ? Visibility.Visible : Visibility.Collapsed;
            var autoCollect = _maintenance.IsFileBoxAutomationEnabled();
            UnclaimedPanelAutoCollectCheckBox.IsChecked = autoCollect;
            UnclaimedPanelAutoCollectRow.Description = autoCollect
                ? "新文件按各盒规则自动收纳，未匹配项留在此区"
                : "关闭时新文件留在此区，可手动拖拽或点击自动整理";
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

    private void UnclaimedPanelEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingUnclaimedDesktop)
        {
            _maintenance.SetUnclaimedDesktopEnabled(UnclaimedPanelEnabledCheckBox.IsChecked == true);
        }
    }

    private void UnclaimedPanelAutoCollectCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingUnclaimedDesktop)
        {
            return;
        }

        _maintenance.SetFileBoxAutomation(UnclaimedPanelAutoCollectCheckBox.IsChecked == true);
        LoadFileBoxAutomation();
        RefreshUnclaimedDesktopSettings();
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
