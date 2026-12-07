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
        Assert(!fresh.TopBar.Modules.Lyrics && !fresh.TopBar.OnlineLyricsEnabled
            && fresh.TopBar.LocalLyricsDirectory is null,
            "新状态的顶栏媒体歌词、在线歌词与本地歌词目录必须默认关闭/为空");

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
            Assert(!migrated.TopBar.Modules.Lyrics && !migrated.TopBar.OnlineLyricsEnabled,
                "v77 迁移后顶栏媒体歌词与在线歌词必须保持关闭");

            // Once on v78, explicit user opt-ins must survive Save + Load intact.
            migrated.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible = true;
            migrated.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible = true;
            migrated.MultiScreen!.Screens["MONITOR-SEC"].Experience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible = true;
            migrated.MultiScreen!.Screens["MONITOR-SEC"].Experience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible = true;
            migrated.FocusAssistant.AlertSound = true;
            migrated.FocusAssistant.AlertTopMost = true;
            migrated.TopBar.Modules.Lyrics = true;
            migrated.TopBar.OnlineLyricsEnabled = true;
            migrated.TopBar.LocalLyricsDirectory = @"D:\MyLyrics";
            migrated.TopBar.PeripheralBatterySource = PeripheralBatterySource.WindowsNative;
            store.Save(migrated);

            var reloaded = store.Load();
            Assert(reloaded.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible
                && reloaded.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible
                && reloaded.MultiScreen!.Screens["MONITOR-SEC"].Experience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible
                && reloaded.MultiScreen!.Screens["MONITOR-SEC"].Experience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible,
                "v78 用户主动开启的主/副屏可选卡片应在重启后保留");
            Assert(reloaded.FocusAssistant.AlertSound && reloaded.FocusAssistant.AlertTopMost,
                "v78 用户主动开启的计时提示音与置顶应在重启后保留");
            Assert(reloaded.TopBar.Modules.Lyrics
                && reloaded.TopBar.OnlineLyricsEnabled
                && reloaded.TopBar.LocalLyricsDirectory == @"D:\MyLyrics"
                && reloaded.TopBar.PeripheralBatterySource == PeripheralBatterySource.WindowsNative,
                "v78 用户主动配置的媒体歌词、本地歌词目录与原生外设来源应在重启后保留");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void TestCombinedThemeExportExcludesAllMachineLocalAndPersonalData()
    {
        var state = new AppState();
        DesktopExperienceRules.Normalize(state.DesktopExperience);
        state.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).ShowPeripheralBatteryHeader = false;
        state.TopBar.PeripheralBatterySource = PeripheralBatterySource.WindowsNative;
        state.TopBar.BatteryHubExecutablePath = @"C:\PrivateTools\SecretBatteryHub.exe";
        state.TopBar.LocalLyricsDirectory = @"E:\PrivateUser\SecretLyricsFolder";
        state.TopBar.OnlineLyricsEnabled = true;
        state.TopBar.LyricAlignment = TopBarLyricAlignment.Center;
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
            "SecretBatteryHub",
            "WindowsNative",
            "SecretLyricsFolder",
            "OnlineLyricsEnabled",
            "LocalLyricsDirectory",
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
        var targetTopBar = new TopBarState
        {
            LocalLyricsDirectory = @"C:\KeepLocalLyrics",
            OnlineLyricsEnabled = false,
            PeripheralBatterySource = PeripheralBatterySource.BatteryHub,
            BatteryHubExecutablePath = @"C:\KeepHub\BatteryHub.exe"
        };
        ThemeRules.ApplyTopBar(theme, targetTopBar);
        Assert(targetTopBar.LyricAlignment == TopBarLyricAlignment.Center,
            "主题导入应应用歌词对齐样式");
        Assert(targetTopBar.LocalLyricsDirectory == @"C:\KeepLocalLyrics"
            && !targetTopBar.OnlineLyricsEnabled
            && targetTopBar.PeripheralBatterySource == PeripheralBatterySource.BatteryHub
            && targetTopBar.BatteryHubExecutablePath == @"C:\KeepHub\BatteryHub.exe",
            "主题导入不得覆盖目标机器的本地歌词路径、在线歌词开关或外设电量来源");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
