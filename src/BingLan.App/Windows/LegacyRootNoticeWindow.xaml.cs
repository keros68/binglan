using System.Windows;
using System.Windows.Input;

namespace BingLan.App.Windows;

public sealed record LegacyRootNoticeActions
{
    public required Func<string, bool> BindToScreen { get; init; }

    public required Action SwitchToSharedDesktop { get; init; }

    public required Action OpenDisplaySettings { get; init; }
}

public partial class LegacyRootNoticeWindow : Window
{
    private readonly LegacyRootNoticeActions _actions;
    private string? _candidateMonitorKey;

    public LegacyRootNoticeWindow(LegacyRootNoticeActions actions)
    {
        _actions = actions;
        InitializeComponent();
        PlaceInPrimaryWorkAreaCenter();
        SizeChanged += (_, _) => PlaceInPrimaryWorkAreaCenter();
    }

    public void UpdateCandidate(string? monitorKey, string? monitorDescription)
    {
        _candidateMonitorKey = monitorKey;
        if (!string.IsNullOrWhiteSpace(monitorKey) && !string.IsNullOrWhiteSpace(monitorDescription))
        {
            BindTargetText.Text = $"可显示在：{monitorDescription}";
            BindSection.Visibility = Visibility.Visible;
        }
        else
        {
            BindTargetText.Text = string.Empty;
            BindSection.Visibility = Visibility.Collapsed;
        }
    }

    public void SetStatus(string? message)
    {
        StatusText.Text = message ?? string.Empty;
        StatusText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PlaceInPrimaryWorkAreaCenter()
    {
        var area = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : 280d;
        Left = area.Left + Math.Max(0d, (area.Width - width) / 2d);
        Top = area.Top + Math.Max(0d, (area.Height - height) / 2d);
    }

    private void Bind_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_candidateMonitorKey))
        {
            return;
        }

        if (_actions.BindToScreen(_candidateMonitorKey))
        {
            Close();
        }
        else
        {
            SetStatus("这块屏幕现在不能使用，可在屏幕设置中选择。");
        }
    }

    private void SharedDesktop_Click(object sender, RoutedEventArgs e)
    {
        _actions.SwitchToSharedDesktop();
        Close();
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        _actions.OpenDisplaySettings();
        Close();
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e) =>
        Close();

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
