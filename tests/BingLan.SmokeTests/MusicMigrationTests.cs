using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.SmokeTests;

/// <summary>
/// 音乐 PR 迁移专项：一份上游 Schema 76 形态的富样本状态（待办/便签各带
/// 内容）经 LocalStateStore 加载升到 77 后，既有数据必须逐项还在，音乐卡
/// 与在线音乐设置按定版默认值补齐（源序为定版序、12 家、无 Spotify）。
/// 另有 RunLegacySourcePurge：76 样本的 MusicOnline 里带着 spotify 残留
/// （源序中段＋禁用名单）升 77，其余 12 家相对顺序与开关逐项保留、
/// spotify 无残影、二次加载幂等。样本全用假数据。
/// </summary>
internal static class MusicMigrationTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("MusicMigration check failed: " + message);
        }
    }

    public static void RunAll()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-music77-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var store = new LocalStateStore(directory);
            File.WriteAllText(store.StatePath,
                """
                {
                  "SchemaVersion": 76,
                  "TodoWidgets": [{ "Title": "样本待办卡" }],
                  "NoteWidgets": [{ "Title": "样本便签卡" }]
                }
                """);
            var state = store.Load();

            Check(state.SchemaVersion == 77, "76 state migrates to 77");
            Check(AppState.CurrentSchemaVersion == 77, "current schema is 77");

            // 既有数据逐项还在
            Check(state.TodoWidgets.Count == 1 && state.TodoWidgets[0].Title == "样本待办卡", "todo card preserved");
            Check(state.NoteWidgets.Count == 1 && state.NoteWidgets[0].Title == "样本便签卡", "note card preserved");

            // 音乐新增面按定版补齐
            Check(state.MusicWidgets.Count == 1, "exactly one music card added");
            Check(state.MusicWidgets[0].Playlist.Count == 0, "added music card starts with an empty playlist");
            Check(state.MusicOnline is not null, "online-music section added");
            Check(state.MusicOnline.Port == 18765, "companion port defaults to 18765");
            Check(state.MusicOnline.OnlineEnabled, "online music defaults to enabled");
            var expectedOrder = new[]
            {
                "soda", "netease", "qq", "kugou", "migu", "kuwo", "qianqian",
                "joox", "bilibili", "fivesing", "jamendo", "apple"
            };
            var actualOrder = state.MusicOnline.SourceOrder
                .Where(source => source != "local").ToArray();
            Check(actualOrder.SequenceEqual(expectedOrder),
                "default source order is the fixed order (12 sources, no spotify)");

            // 幂等：再加载一次不重复补卡、数据不漂移
            var again = store.Load();
            Check(again.MusicWidgets.Count == 1 && again.SchemaVersion == 77, "migration is idempotent");
            Check(again.TodoWidgets.Count == 1 && again.NoteWidgets.Count == 1, "values stable across reload");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    /// <summary>
    /// 旧源残留清理：76 形态样本——源序是自排的乱序且 spotify 居中、
    /// 禁用名单含 spotify 与 migu、端口与音质都改过——升 77 后：
    /// spotify 在源序/禁用名单里无残影，其余 12 家相对顺序与开关逐项
    /// 保留，端口/音质/总开关原样，二次加载幂等。
    /// </summary>
    public static void RunLegacySourcePurge()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-musicpurge77-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var store = new LocalStateStore(directory);
            File.WriteAllText(store.StatePath,
                """
                {
                  "SchemaVersion": 76,
                  "MusicOnline": {
                    "Port": 19001,
                    "OnlineEnabled": false,
                    "SourceOrder": ["qq", "spotify", "soda", "apple", "netease", "kugou", "migu", "kuwo", "qianqian", "joox", "bilibili", "fivesing", "jamendo"],
                    "DisabledSources": ["spotify", "migu"],
                    "DefaultQuality": " 320 "
                  }
                }
                """);
            var state = store.Load();

            Check(state.SchemaVersion == 77, "76 state with legacy sources migrates to 77");
            Check(state.MusicOnline.Port == 19001, "custom port preserved");
            Check(!state.MusicOnline.OnlineEnabled, "online-enabled flag preserved");
            Check(state.MusicOnline.DefaultQuality == "320", "quality text preserved (trimmed)");

            var expectedOrder = new[]
            {
                "qq", "soda", "apple", "netease", "kugou", "migu", "kuwo",
                "qianqian", "joox", "bilibili", "fivesing", "jamendo", "local"
            };
            Check(state.MusicOnline.SourceOrder.SequenceEqual(expectedOrder),
                "source order keeps the stored relative order with spotify cut out");
            Check(!state.MusicOnline.SourceOrder.Contains("spotify"), "no spotify left in source order");
            Check(state.MusicOnline.DisabledSources.SequenceEqual(["migu", "local"]),
                "disabled list keeps migu (+forced local) with spotify cut out");
            Check(!state.MusicOnline.DisabledSources.Contains("spotify"), "no spotify left in disabled list");
            Check(!MusicOnlineRules.IsKnownSource("spotify"), "spotify is not a known source");
            Check(MusicOnlineRules.EnabledSources(state.MusicOnline).Count == 11,
                "enabled sources are the 12 minus disabled migu (local never counts)");

            var again = store.Load();
            Check(again.SchemaVersion == 77, "reload stays at 77");
            Check(again.MusicOnline.SourceOrder.SequenceEqual(expectedOrder), "reload order is stable");
            Check(again.MusicOnline.DisabledSources.SequenceEqual(["migu", "local"]), "reload disabled list is stable");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
