using System.Windows;
using BingLan.App.TopBar;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private int _localLyricsDirectoryChoiceVersion;

    private void LoadLyricsModuleDetails(TopBarState state)
    {
        PopulateStyleCombo(
            "文字对齐方式",
            "歌词或曲目名称在固定宽度区域内靠左、居中或靠右显示",
            [
                ("靠左", "Left"),
                ("居中", "Center"),
                ("靠右", "Right")
            ],
            TopBarRules.EffectiveLyricAlignment(state).ToString());

        TopBarLyricsPanel.Visibility = Visibility.Visible;
        UpdateLyricsSettingsUi(state);
    }

    private void UpdateLyricsSettingsUi(TopBarState state)
    {
        TopBarLocalLyricsPathText.Text = string.IsNullOrWhiteSpace(state.LocalLyricsDirectory)
            ? "尚未配置本地歌词文件夹"
            : state.LocalLyricsDirectory;
        TopBarLocalLyricsClearButton.IsEnabled = !string.IsNullOrWhiteSpace(state.LocalLyricsDirectory);
        TopBarOnlineLyricsCheckBox.IsChecked = state.OnlineLyricsEnabled;
    }

    private async void TopBarLocalLyricsChoose_Click(object sender, RoutedEventArgs e)
    {
        if (_topBarState is not { } state)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择存放本地 .lrc 歌词的文件夹"
        };
        if (!string.IsNullOrWhiteSpace(state.LocalLyricsDirectory))
        {
            dialog.InitialDirectory = state.LocalLyricsDirectory;
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var version = ++_localLyricsDirectoryChoiceVersion;
        var selectedFolder = dialog.FolderName;
        var validated = await Task.Run(() => LocalLyricsReader.ValidateLocalDirectory(selectedFolder));
        if (!IsLoaded || _isClosed || version != _localLyricsDirectoryChoiceVersion || !ReferenceEquals(state, _topBarState))
        {
            return;
        }

        if (validated is null)
        {
            TopBarStatusText.Text = "请选择本机磁盘上有效的本地文件夹（不支持网络共享路径或符号链接）";
            return;
        }

        state.LocalLyricsDirectory = validated;
        UpdateLyricsSettingsUi(state);
        ApplyTopBarChange("已配置本地歌词文件夹");
    }

    private void TopBarLocalLyricsClear_Click(object sender, RoutedEventArgs e)
    {
        _localLyricsDirectoryChoiceVersion++;
        if (_topBarState is not { } state || string.IsNullOrWhiteSpace(state.LocalLyricsDirectory))
        {
            return;
        }

        state.LocalLyricsDirectory = null;
        UpdateLyricsSettingsUi(state);
        ApplyTopBarChange("已清除本地歌词文件夹");
    }

    private void TopBarOnlineLyrics_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingTopBar || _updatingTopBarVisualEditor || _topBarState is not { } state)
        {
            return;
        }

        var enabled = TopBarOnlineLyricsCheckBox.IsChecked == true;
        if (state.OnlineLyricsEnabled == enabled)
        {
            return;
        }

        state.OnlineLyricsEnabled = enabled;
        ApplyTopBarChange(enabled
            ? "已启用在线歌词（LRCLIB HTTPS）"
            : "已关闭在线歌词，仅使用本机播放信息与本地歌词");
    }
}
