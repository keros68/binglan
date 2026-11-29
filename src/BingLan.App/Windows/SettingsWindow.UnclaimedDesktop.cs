using System.Windows;
using System.Windows.Controls;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private sealed record UnclaimedDesktopTarget(Guid Id, string Label);

    private bool _loadingUnclaimedDesktop;
    private bool _choosingUnclaimedDesktopTarget;

    internal void RefreshUnclaimedDesktopSettings()
    {
        var duplicates = _maintenance.FindDuplicateMappings().Count;
        DuplicateMappingsRow.Visibility = duplicates > 0 ? Visibility.Visible : Visibility.Collapsed;
        DuplicateMappingsRow.Description = $"{duplicates} 个文件同时在多个收纳盒里";

        var (mode, targetId, temporarilyHidden, targets) = _maintenance.ReadUnclaimedDesktopSettings();
        var enabled = _maintenance.IsCleanDesktopEnabled();
        if (!enabled || targets.Count == 0)
        {
            _choosingUnclaimedDesktopTarget = false;
        }

        var selectingTarget = enabled && (mode == UnclaimedDesktopMode.RouteToBox || _choosingUnclaimedDesktopTarget);
        _loadingUnclaimedDesktop = true;
        try
        {
            UnclaimedDesktopRow.IsEnabled = enabled;
            UnclaimedDesktopRouteOption.IsEnabled = targets.Count > 0;
            UnclaimedDesktopModeSelector.SelectedIndex = (int)(_choosingUnclaimedDesktopTarget
                ? UnclaimedDesktopMode.RouteToBox
                : mode);
            if (selectingTarget)
            {
                var choices = targets.Select(box => new UnclaimedDesktopTarget(box.Id,
                    box.GroupId is not null
                        ? FileBoxGroupRules.FormatGroupDisplayTitle(
                            targets.Where(tab => tab.GroupId == box.GroupId).ToList(), box.Id)
                        : box.Title)).ToArray();
                if (UnclaimedDesktopTargetSelector.ItemsSource is not UnclaimedDesktopTarget[] current
                    || !choices.SequenceEqual(current))
                {
                    UnclaimedDesktopTargetSelector.ItemsSource = choices;
                }
                UnclaimedDesktopTargetSelector.SelectedValue = targetId;
            }
            UnclaimedDesktopTargetSelector.Visibility = selectingTarget ? Visibility.Visible : Visibility.Collapsed;
            UnclaimedDesktopTargetHint.Visibility = _choosingUnclaimedDesktopTarget ? Visibility.Visible : Visibility.Collapsed;
            UnclaimedDesktopHiddenHint.Visibility = enabled && !_choosingUnclaimedDesktopTarget && mode == UnclaimedDesktopMode.Hidden
                ? Visibility.Visible : Visibility.Collapsed;
            UnclaimedDesktopShowNowButton.Visibility = temporarilyHidden && !_choosingUnclaimedDesktopTarget
                ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _loadingUnclaimedDesktop = false;
        }
    }

    private void UnclaimedDesktopMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingUnclaimedDesktop || UnclaimedDesktopModeSelector.SelectedIndex < 0)
        {
            return;
        }

        var mode = (UnclaimedDesktopMode)UnclaimedDesktopModeSelector.SelectedIndex;
        _choosingUnclaimedDesktopTarget = mode == UnclaimedDesktopMode.RouteToBox
            && _maintenance.ReadUnclaimedDesktopSettings().TargetId is null;
        if (mode != UnclaimedDesktopMode.RouteToBox)
        {
            _maintenance.SetUnclaimedDesktopPreference(mode, null);
        }
        RefreshUnclaimedDesktopSettings();
    }

    private void UnclaimedDesktopTarget_Opened(object sender, EventArgs e) =>
        RefreshUnclaimedDesktopSettings();

    private void UnclaimedDesktopTarget_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingUnclaimedDesktop && UnclaimedDesktopTargetSelector.SelectedValue is Guid targetId)
        {
            _choosingUnclaimedDesktopTarget = false;
            _maintenance.SetUnclaimedDesktopPreference(UnclaimedDesktopMode.RouteToBox, targetId);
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
