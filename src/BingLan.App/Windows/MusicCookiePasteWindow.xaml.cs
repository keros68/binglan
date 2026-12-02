using System.Windows;
using System.Windows.Input;
using BingLan.App.Services;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

/// <summary>
/// Paste-a-cookie popup for one of the sources that have no usable
/// QR login (soda / kuwo / migu / qianqian / joox / fivesing /
/// jamendo / apple). The pasted value goes straight to
/// MusicOnlineService.SaveCookieAsync (the companion's own
/// full-form POST /music/cookies channel) and is then re-checked
/// against the live logged-sources list before the caller is told —
/// the same "trust the re-check" rule as the QR popup. The value is
/// never logged, never persisted on this side, and never echoed:
/// the box opens empty every time.
/// </summary>
public partial class MusicCookiePasteWindow : Window
{
    private readonly MusicOnlineService _service;
    private readonly string _source;
    private readonly Action<string, bool>? _onSaved;
    private bool _busy;

    /// <param name="onSaved">
    /// Invoked once on the UI thread after a save the companion
    /// accepted, with the settings-page status line to show and
    /// whether the follow-up re-check actually saw the source.
    /// </param>
    public MusicCookiePasteWindow(
        MusicOnlineService service,
        string source,
        Action<string, bool>? onSaved = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _source = source;
        _onSaved = onSaved;
        InitializeComponent();
        TitleText.Text = $"粘贴 Cookie · {MusicOnlineRules.SourceLabel(source)}";
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }
        var value = CookieBox.Text.Trim();
        if (value.Length == 0)
        {
            StatusText.Text = "先粘贴 Cookie 再保存。";
            return;
        }
        _busy = true;
        SaveButton.IsEnabled = false;
        StatusText.Text = "正在保存…";
        bool saved;
        try
        {
            saved = await _service.SaveCookieAsync(_source, value);
        }
        catch (Exception)
        {
            saved = false;
        }
        if (!saved)
        {
            _busy = false;
            SaveButton.IsEnabled = true;
            StatusText.Text = "保存失败：在线引擎未运行，或账号还没准备好，请重试。";
            return;
        }
        IReadOnlyList<string> logged;
        try
        {
            logged = await _service.GetLoggedSourcesAsync();
        }
        catch (Exception)
        {
            logged = [];
        }
        var label = MusicOnlineRules.SourceLabel(_source);
        var verified = logged.Contains(_source, StringComparer.OrdinalIgnoreCase);
        _onSaved?.Invoke(
            verified
                ? $"{label} Cookie 已保存（复核已见）"
                : $"{label} Cookie 已保存，复核未见——可能没粘对，请检查后重试",
            verified);
        Close();
    }
}
