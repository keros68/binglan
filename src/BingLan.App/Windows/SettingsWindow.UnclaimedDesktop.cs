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
        _loadingUnclaimedDesktop = true;
        try
        {
            UnclaimedDesktopRow.IsEnabled = cleanDesktop;
            UnclaimedDesktopCheckBox.IsChecked = enabled;
            UnclaimedDesktopFramelessCheckBox.IsChecked = frameless;
            UnclaimedDesktopFramelessCheckBox.Visibility = cleanDesktop && enabled
                ? Visibility.Visible : Visibility.Collapsed;
            UnclaimedDesktopHiddenHint.Visibility = cleanDesktop && !enabled
                ? Visibility.Visible : Visibility.Collapsed;
            UnclaimedDesktopShowNowButton.Visibility = temporarilyHidden
                ? Visibility.Visible : Visibility.Collapsed;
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
