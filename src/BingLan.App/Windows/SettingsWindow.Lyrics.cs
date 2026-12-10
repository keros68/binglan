using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private void LoadLyricsModuleDetails(TopBarState state)
    {
        PopulateStyleCombo(
            "文字对齐方式",
            "曲目名称在固定宽度区域内靠左、居中或靠右显示",
            [
                ("靠左", "Left"),
                ("居中", "Center"),
                ("靠右", "Right")
            ],
            TopBarRules.EffectiveLyricAlignment(state).ToString());
    }
}
