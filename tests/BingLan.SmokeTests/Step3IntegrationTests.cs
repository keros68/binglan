using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;

namespace BingLan.SmokeTests;

internal static class Step3IntegrationTests
{
    public static void Run()
    {
        TestV77ToV78MigrationAndOptInRoundTrip();
        TestCombinedThemeExportExcludesAllMachineLocalAndPersonalData();
    }

    private static void TestV77ToV78MigrationAndOptInRoundTrip()
    {
        Assert(AppState.CurrentSchemaVersion >= 78,
            $"SchemaVersion 应已递增至至少 78，当前为 {AppState.CurrentSchemaVersion}");

        var fresh = new AppState();
        DesktopExperienceRules.Normalize(fresh.DesktopExperience);
        Assert(!fresh.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible,
            "新状态的外设电量卡片必须默认关闭");
        Assert(!fresh.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible,
            "新状态的计时卡片必须默认关闭");
        Assert(!fresh.FocusAssistant.AlertSound && !fresh.FocusAssistant.AlertTopMost,
            "新状态的计时提示音与置顶必须默认关闭");

        var tempDir = Path.Combine(Path.GetTempPath(), $"BingLan-Step3Migration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new LocalStateStore(tempDir);
            // Simulate a v77 multi-screen config upgrading to v78 (including stray flags to prove < 78 clamp).
            var v77Json = """
            {
              "SchemaVersion": 77,
              "DesktopExperience": {
                "ActivePreset": 0,
                "Components": [
                  { "Kind": 0, "IsVisible": true },
                  { "Kind": 1, "IsVisible": true },
                  { "Kind": 2, "IsVisible": true },
                  { "Kind": 3, "IsVisible": true },
                  { "Kind": 4, "IsVisible": true },
                  { "Kind": 5, "IsVisible": false },
                  { "Kind": 6, "IsVisible": false },
                  { "Kind": 7, "IsVisible": true },
                  { "Kind": 8, "IsVisible": true }
                ]
              },
              "MultiScreen": {
                "Enabled": true,
                "RootMonitorKey": "MONITOR-PRIMARY",
                "Screens": {
                  "MONITOR-SEC": {
                    "MonitorKey": "MONITOR-SEC",
                    "Experience": {
                      "ActivePreset": 0,
                      "Components": [
                        { "Kind": 0, "IsVisible": true },
                        { "Kind": 7, "IsVisible": true },
                        { "Kind": 8, "IsVisible": true }
                      ]
                    }
                  }
                }
              },
              "FocusAssistant": {
                "AlertSound": true,
                "AlertTopMost": true
              },
              "TopBar": {
                "IsEnabled": true,
                "Modules": {
                  "Clock": true,
                  "Lyrics": true
                },
                "OnlineLyricsEnabled": true
              }
            }
            """;
            File.WriteAllText(store.StatePath, v77Json);

            var migrated = store.Load();
            Assert(migrated.SchemaVersion == AppState.CurrentSchemaVersion,
                $"v77 配置应迁移至 v{AppState.CurrentSchemaVersion}，实际 {migrated.SchemaVersion}");
            Assert(!migrated.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible,
                "v77 迁移后主屏外设电量卡片必须保持关闭");
            Assert(!migrated.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible,
                "v77 迁移后主屏计时卡片必须保持关闭");
            Assert(migrated.MultiScreen is not null
                && !migrated.MultiScreen.Screens["MONITOR-SEC"].Experience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible
                && !migrated.MultiScreen.Screens["MONITOR-SEC"].Experience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible,
                "v77 迁移后副屏新增可选卡片也必须保持关闭");
            Assert(!migrated.FocusAssistant.AlertSound && !migrated.FocusAssistant.AlertTopMost,
                "v77 迁移后计时提示音与置顶必须保持关闭");
            Assert(!JsonSerializer.Serialize(migrated.TopBar).Contains("Lyrics", StringComparison.OrdinalIgnoreCase),
                "v77 迁移后不应保留已停用的歌词字段");

            // Once on v78, explicit user opt-ins must survive Save + Load intact.
            migrated.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible = true;
            migrated.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible = true;
            migrated.MultiScreen!.Screens["MONITOR-SEC"].Experience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible = true;
            migrated.MultiScreen!.Screens["MONITOR-SEC"].Experience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible = true;
            migrated.FocusAssistant.AlertSound = true;
            migrated.FocusAssistant.AlertTopMost = true;
            store.Save(migrated);

            var reloaded = store.Load();
            Assert(reloaded.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible
                && reloaded.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible
                && reloaded.MultiScreen!.Screens["MONITOR-SEC"].Experience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible
                && reloaded.MultiScreen!.Screens["MONITOR-SEC"].Experience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible,
                "v78 用户主动开启的主/副屏可选卡片应在重启后保留");
            Assert(reloaded.FocusAssistant.AlertSound && reloaded.FocusAssistant.AlertTopMost,
                "v78 用户主动开启的计时提示音与置顶应在重启后保留");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    public static void PlaybackMigration()
    {
        Assert((int)TopBarModuleKind.AppMenu == 14 && !Enum.IsDefined((TopBarModuleKind)13),
            "旧播放模块编号不能映射到菜单或其他模块");
        var directory = Path.Combine(Path.GetTempPath(), "BingLan-Verify", $"playback-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var store = new LocalStateStore(directory);
            File.WriteAllText(store.StatePath, """
                {
                  "SchemaVersion": 89,
                  "Dock": { "ShowMusicWidget": true, "ShowClockWidget": true, "OtherDock": 17 },
                  "TopBar": {
                    "Modules": { "Lyrics": true, "Weather": false, "OtherModule": true },
                    "LeftOrder": [9, 13, 8, 1], "RightOrder": [5, 6],
                    "AppMenuSide": 0, "AppMenuIndex": 2, "LyricAlignment": 2,
                    "LocalLyricsDirectory": "D:\\Private\\SongFiles", "OnlineLyricsEnabled": true,
                    "OtherBar": 5
                  },
                  "BeforeAuthorLook": { "Look": {
                    "Dock": { "ShowMusicWidget": true, "ShowWeatherWidget": true },
                    "TopBar": { "Modules": { "Lyrics": true, "Volume": true }, "RightOrder": [8, 13, 5] }
                  } }
                }
                """);
            var state = store.Load();
            store.Save(state);
            var loaded = store.Load();
            var (left, right) = TopBarRules.ArrangeOrder(loaded.TopBar);
            Assert(loaded.SchemaVersion == AppState.CurrentSchemaVersion && loaded.Dock.ShowClockWidget
                && !loaded.TopBar.Modules.Weather && loaded.TopBar.AppMenuIndex == 1
                && left.Take(3).SequenceEqual([TopBarModuleKind.Clock, TopBarModuleKind.AppMenu, TopBarModuleKind.Weather])
                && right.Take(2).SequenceEqual([TopBarModuleKind.Volume, TopBarModuleKind.Network]),
                "升级及二次读取后应保留其他开关和居中搜索旁菜单的相对位置");
            var saved = File.ReadAllText(store.StatePath);
            Assert(!saved.Contains("Lyric", StringComparison.OrdinalIgnoreCase)
                && !saved.Contains("ShowMusicWidget") && !saved.Contains("SongFiles")
                && saved.Contains("OtherDock") && saved.Contains("OtherBar") && saved.Contains("OtherModule"),
                "清理播放偏好和旧歌词目录，同时保留无关扩展字段");
            Assert(loaded.BeforeAuthorLook?.Look.TopBar["RightOrder"]?.ToJsonString() == "[8,5]"
                && loaded.BeforeAuthorLook.Look.Dock["ShowWeatherWidget"]?.GetValue<bool>() == true,
                "恢复作者同款之前的布局时不应恢复播放模块");
            File.WriteAllText(store.StatePath,
                """{"SchemaVersion":89,"TopBar":{"AppMenuSide":1,"AppMenuIndex":2}}""");
            var defaults = store.Load();
            Assert(TopBarRules.ArrangeOrder(defaults.TopBar).Right[1] == TopBarModuleKind.AppMenu,
                "默认右栏隐藏的模块也占用旧菜单位置");
            File.WriteAllText(store.StatePath, """
                {
                  "SchemaVersion": 89,
                  "TopBar": { "LeftOrder": [0, 7, 1, 2, 13], "AppMenuSide": 0, "AppMenuIndex": 2 },
                  "BeforeAuthorLook": { "Look": { "TopBar": {
                    "LeftOrder": [1, 13, 8, 0, 2], "RightOrder": [5, 6], "SearchPlacement": 1
                  } } }
                }
                """);
            var applied = store.Load();
            Assert(TopBarRules.ArrangeOrder(applied.TopBar).Left[2] == TopBarModuleKind.AppMenu,
                "作者同款布局中播放模块在菜单之后，菜单应保持原位");
            store.Save(applied);
            var undo = store.Load();
            AuthorLookRules.Undo(undo);
            Assert(TopBarRules.ArrangeOrder(undo.TopBar).Left.Take(3).SequenceEqual(
                [TopBarModuleKind.Weather, TopBarModuleKind.AppMenu, TopBarModuleKind.Clock]),
                "撤销作者同款后应按个人布局把菜单恢复在天气和时钟之间");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void TestCombinedThemeExportExcludesAllMachineLocalAndPersonalData()
    {
        var state = new AppState();
        DesktopExperienceRules.Normalize(state.DesktopExperience);
        state.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).ShowPeripheralBatteryHeader = false;
        state.TopBar.Modules.Volume = false;
        state.FocusAssistant.AlertSound = true;
        state.FocusAssistant.AlertTopMost = true;
        state.FocusAssistant.TaskName = "机密项目评审";
        state.FocusAssistant.CountdownTaskName = "个人药物提醒";
        state.FocusAssistant.Reminders =
        [
            new FocusReminder { Id = "priv-1", Name = "私密日程提醒", IntervalMinutes = 30, Paused = false }
        ];
        FocusUsageRules.Log(
            state.FocusAssistant,
            FocusUsageKind.Countdown,
            "敏感使用记录",
            "完成",
            15d,
            new DateTimeOffset(2026, 12, 7, 14, 0, 0, TimeSpan.FromHours(8)));

        var theme = ThemeRules.Export(state, "Step3PrivacyCheck", new ThemeArea(0, 0, 1920, 1080), new Version(0, 9, 14));
        var json = JsonSerializer.Serialize(theme);

        string[] forbiddenTokens =
        [
            "机密项目评审",
            "个人药物提醒",
            "私密日程提醒",
            "敏感使用记录",
            "AlertSound",
            "AlertTopMost"
        ];

        foreach (var token in forbiddenTokens)
        {
            Assert(!json.Contains(token, StringComparison.Ordinal),
                $"主题导出不得泄露本机或个人字段：{token}");
        }

        // Verify shareable appearance tokens round-trip while target machine-local preferences remain untouched.
        var targetTopBar = new TopBarState();
        ThemeRules.ApplyTopBar(theme, targetTopBar);
        Assert(!targetTopBar.Modules.Volume, "主题导入应保留顶栏音量开关");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
