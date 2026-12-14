using System.Windows;

namespace BingLan.App.Windows;

public partial class Windows10NoticeWindow : Window
{
    public Windows10NoticeWindow() => InitializeComponent();

    private void Acknowledge_Click(object sender, RoutedEventArgs e) => Close();
}
