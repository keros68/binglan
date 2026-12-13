using System.Windows;

namespace BingLan.App.Windows;

internal enum ExitSaveChoice { Cancel, Retry, Backup, Discard }

public partial class ExitSaveDialog : Window
{
    internal ExitSaveChoice Choice { get; private set; }

    internal ExitSaveDialog(bool requiresReload)
    {
        InitializeComponent();
        if (requiresReload)
        {
            RetryButton.Visibility = Visibility.Collapsed;
            Explanation.Text = "启动时无法读取原设置。请先另存本次修改，再在原设置可读取后重新启动。";
        }
    }

    private void Retry_Click(object sender, RoutedEventArgs e) => Choose(ExitSaveChoice.Retry);
    private void Backup_Click(object sender, RoutedEventArgs e) => Choose(ExitSaveChoice.Backup);
    private void Discard_Click(object sender, RoutedEventArgs e) => Choose(ExitSaveChoice.Discard);

    private void Choose(ExitSaveChoice choice)
    {
        Choice = choice;
        DialogResult = true;
    }
}
