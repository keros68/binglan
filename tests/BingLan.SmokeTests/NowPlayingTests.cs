using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;
using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

/// <summary>TopBar now-playing module: title format, default off, theme alignment and the v80 cleanup.</summary>
internal static class NowPlayingTests
{
    public static void Run()
    {
        FormatsTitle();
        EnforcesDefaultOffAndThemeAlignment();
        DropsSavedLyricSettingsOnUpgrade();
    }

    private static void FormatsTitle()
    {
        Assert(NowPlayingTitleRules.Format("周杰伦", "晴天") == "周杰伦 - 晴天", "应展示 歌手 - 歌名");
        Assert(NowPlayingTitleRules.Format("", "晴天") == "晴天", "缺少歌手时应只展示歌名");
        Assert(NowPlayingTitleRules.Format("周杰伦", "周杰伦 - 晴天") == "周杰伦 - 晴天", "歌名已含歌手前缀时不应重复拼接");
        Assert(NowPlayingTitleRules.Format("周杰伦", "晴天\r\n  (Live)") == "周杰伦 - 晴天 (Live)", "多行标题应折叠为一行");
    }

    private static void EnforcesDefaultOffAndThemeAlignment()
    {
        var fresh = new TopBarState();
        Assert(!fresh.Modules.Lyrics, "正在播放模块必须默认关闭");
        Assert(TopBarRules.EffectiveLyricAlignment(fresh) == TopBarLyricAlignment.Left, "默认对齐应为靠左");

        fresh.LyricAlignment = (TopBarLyricAlignment)99;
        TopBarRules.Normalize(fresh);
        Assert(fresh.LyricAlignment is null, "越界对齐枚举值应回退 null");

        var appState = new AppState();
        appState.TopBar.IsEnabled = true;
        appState.TopBar.Modules.Lyrics = true;
        appState.TopBar.LyricAlignment = TopBarLyricAlignment.Center;
        appState.Dock.PinnedApps.Clear();
        var package = ThemeRules.Export(appState, "正在播放主题", new ThemeArea(0, 0, 1920, 1040), new Version(1, 2, 0));
        Assert(package.Bindings.TopBarLyricAlignment == TopBarLyricAlignment.Center, "对齐方式可随主题导出");

        var target = new TopBarState();
        ThemeRules.ApplyTopBar(package, target);
        Assert(target.Modules.Lyrics && target.LyricAlignment == TopBarLyricAlignment.Center,
            "主题导入应带上正在播放模块开关与对齐方式");
    }

    private static void DropsSavedLyricSettingsOnUpgrade()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "BingLan-Verify", $"now-playing-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new LocalStateStore(tempDir);
            File.WriteAllText(store.StatePath, """
            {
              "SchemaVersion": 79,
              "TopBar": {
                "IsEnabled": true,
                "Modules": { "Clock": true, "Lyrics": true },
                "LyricAlignment": 2,
                "OnlineLyricsEnabled": true,
                "LocalLyricsDirectory": "D:\\PrivateUser\\SecretLyrics"
              }
            }
            """);

            var migrated = store.Load();
            Assert(migrated.TopBar.Modules.Lyrics && migrated.TopBar.LyricAlignment == TopBarLyricAlignment.Right,
                "升级应保留用户开着的正在播放模块与对齐方式");
            store.Save(migrated);

            var saved = File.ReadAllText(store.StatePath);
            Assert(!saved.Contains("OnlineLyricsEnabled", StringComparison.Ordinal)
                && !saved.Contains("LocalLyricsDirectory", StringComparison.Ordinal)
                && !saved.Contains("SecretLyrics", StringComparison.Ordinal),
                "升级后保存的配置不应再带歌词文件夹路径或在线歌词开关");
            using var document = JsonDocument.Parse(saved);
            Assert(document.RootElement.GetProperty("SchemaVersion").GetInt32() == AppState.CurrentSchemaVersion,
                "配置应升级到当前版本");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
