using System.Windows;
using System.Windows.Input;

namespace BingLan.App.Windows;

/// <summary>
/// Small dark confirmation in the clipboard panel's colours, centred
/// on the host window it was opened from. Used where a destructive
/// pick must not fire on a single stray click — deleting one entry
/// while the owner's 删除确认 switch is on. <see cref="Confirm"/>
/// returns true only when the owner pressed the confirm button.
/// </summary>
public partial class ClipboardConfirmWindow : Window
{
    private ClipboardConfirmWindow(string title, string message, string confirmText)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
    }

    internal static bool Confirm(Window? owner, string title, string message, string confirmText)
    {
        var window = new ClipboardConfirmWindow(title, message, confirmText)
        {
            Owner = owner
        };
        return window.ShowDialog() == true;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1)
        {
            DragMove();
        }
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
