using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.SmokeTests;

/// <summary>
/// 在线音乐（go-music-dl 融合 P1 第一棒）：搜索页 HTML 解析器（真实页面
/// fixture）、MusicOnlineSettings 的 Normalize 纠偏、Schema v77 迁移。
/// fixture 是 2026-12-01 在副机真跟班上搜「周杰伦 晴天」单源 netease
/// 抓的真实 /music/search 整页，未做任何改写。
/// </summary>
internal static class MusicOnlineTests
{
    public static void RunAll()
    {
        TestParseRealFixture();
        TestParserRobustness();
        TestParseToplistFixture();
        TestParsePlaylistFixture();
        TestContainerSongPagesReuseSongParser();
        TestContainerParserRobustness();
        TestContainerPageUrls();
        TestKaraokeTailTags();
        TestNormalizeDefaults();
        TestNormalizeRepairs();
        TestStateRoundTrip();
        TestMigrationFromV87();
        TestPerSourceTimeoutSemantics();
        Check(AppState.CurrentSchemaVersion == 77, "the schema version carries the music step (upstream 76 + music migration 77)");
        TestSetupProbeClassification();
        TestStartGuardDecisions();
        Check(AppState.CurrentSchemaVersion == 77, "the schema version carries the music step (upstream 76 + music migration 77)");
    }

    /// <summary>P3 补项一新增用例（独立 Run 条目注册，见 Program.cs）。</summary>
    public static void RunAuthAdditions()
    {
        TestAdminCredentialRules();
        TestAuthFlowDecisions();
    }

    /// <summary>P3 补项二新增用例（独立 Run 条目注册，见 Program.cs）。</summary>
    public static void RunMyPlaylistsAdditions()
    {
        TestUserPlaylistsPageUrl();
        TestParseUserPlaylistsUnloggedFixtures();
    }

    /// <summary>汽水扫码＋qq_wx＋粘贴 Cookie 新增用例（独立 Run 条目注册，见 Program.cs）。</summary>
    public static void RunQrCookieAdditions()
    {
        TestQrSourceMappings();
        TestSmsStateParsing();
        TestSmsActionKeys();
        TestCookiePayloadRules();
    }

    // qq_wx 的 Cookie 落 qq（复核/行状态都按 qq 查）；轮询间隔只有
    // soda 是上游专属 2000 ms，其余 2200 ms；远程图只认 http(s)。
    private static void TestQrSourceMappings()
    {
        Check(MusicQrLoginRules.CookieSourceFor("qq_wx") == "qq",
            "qq_wx feeds the qq cookie source");
        Check(MusicQrLoginRules.CookieSourceFor("QQ_WX") == "qq",
            "the qq_wx mapping is case-insensitive");
        Check(MusicQrLoginRules.CookieSourceFor("soda") == "soda"
                && MusicQrLoginRules.CookieSourceFor("netease") == "netease",
            "ordinary sources feed their own cookie");
        Check(MusicQrLoginRules.PollIntervalMs("soda") == 2000,
            "soda polls at its upstream-specific 2000 ms");
        Check(MusicQrLoginRules.PollIntervalMs("qq") == 2200
                && MusicQrLoginRules.PollIntervalMs("qq_wx") == 2200,
            "qq and qq_wx poll at the 2200 ms default");
        Check(MusicQrLoginRules.IsRemoteImageUrl("https://open.weixin.qq.com/connect/qrcode/abc"),
            "the qq_wx qrcode URL is a remote image");
        Check(!MusicQrLoginRules.IsRemoteImageUrl("data:image/png;base64,AAAA")
                && !MusicQrLoginRules.IsRemoteImageUrl(null),
            "data URIs and null are not remote images");
    }

    // soda 短信支线：extra 字段全集按 invest-soda-qr.md §2 的 app.js
    // 原文（need_sms/need_sms_code 是字符串 "true" 比较；上行模式由
    // need_user_sms="true" 或 sms_mode="up" 触发）。
    private static void TestSmsStateParsing()
    {
        Check(MusicQrLoginRules.NeedsSms("{\"need_sms\":\"true\"}"),
            "need_sms string true opens the SMS branch");
        Check(!MusicQrLoginRules.NeedsSms("{\"need_sms\":\"false\"}")
                && !MusicQrLoginRules.NeedsSms("{}")
                && !MusicQrLoginRules.NeedsSms(null)
                && !MusicQrLoginRules.NeedsSms("not json"),
            "absent, false, null and unparseable extras never open the SMS branch");

        var state = MusicQrLoginRules.ParseSmsState(
            "{\"encrypt_uid\":\"uid-1\",\"verify_params\":\"vp-1\",\"mobile\":\"138****0000\","
            + "\"need_sms_code\":\"true\",\"need_user_sms\":\"false\"}");
        Check(state.EncryptUid == "uid-1" && state.VerifyParams == "vp-1"
                && state.Mobile == "138****0000",
            "the SMS state carries encrypt uid, verify params and the masked mobile");
        Check(state.NeedSmsCode && !state.IsUpSms,
            "need_sms_code marks the code as already sent in down-SMS mode");

        var upByFlag = MusicQrLoginRules.ParseSmsState(
            "{\"need_user_sms\":\"true\",\"up_sms_mobile\":\"10690000\",\"up_sms_content\":\"登录\"}");
        Check(upByFlag.IsUpSms && upByFlag.UpSmsMobile == "10690000" && upByFlag.UpSmsContent == "登录",
            "need_user_sms switches to up-SMS mode with its number and content");
        var upByMode = MusicQrLoginRules.ParseSmsState("{\"sms_mode\":\"up\"}");
        Check(upByMode.IsUpSms, "sms_mode=up also switches to up-SMS mode");
        var empty = MusicQrLoginRules.ParseSmsState(null);
        Check(empty.EncryptUid == string.Empty && !empty.NeedSmsCode && !empty.IsUpSms,
            "a missing extra parses to the all-empty SMS state");
    }

    // 拼 key 规则（app.js sodaSMSActionKey）：base|action|uid|vp，
    // 只有 validate 追加验证码；verify_params 为空仍占位；缺
    // base 或 uid 返回 null。
    private static void TestSmsActionKeys()
    {
        Check(MusicQrLoginRules.BuildSmsActionKey("tok_lq", "send_code", "uid", "vp")
                == "tok_lq|send_code|uid|vp",
            "send_code key is base|action|uid|verify_params");
        Check(MusicQrLoginRules.BuildSmsActionKey("tok_lq", "validate", "uid", "vp", "123456")
                == "tok_lq|validate|uid|vp|123456",
            "validate appends the code as the fifth part");
        Check(MusicQrLoginRules.BuildSmsActionKey("tok_lq", "up_sms", "uid", "vp")
                == "tok_lq|up_sms|uid|vp",
            "up_sms uses the same shape without a code");
        Check(MusicQrLoginRules.BuildSmsActionKey("tok_lq", "send_code", "uid", "")
                == "tok_lq|send_code|uid|",
            "an empty verify_params still occupies its slot");
        Check(MusicQrLoginRules.BuildSmsActionKey("tok_lq", "send_code", "", "vp") is null
                && MusicQrLoginRules.BuildSmsActionKey("", "send_code", "uid", "vp") is null,
            "a missing base key or encrypt uid refuses to build a key");
        Check(MusicQrLoginRules.BuildSmsActionKey("tok_lq", "send_code", "uid", "vp", "999999")
                == "tok_lq|send_code|uid|vp",
            "a code passed for a non-validate action is never appended");
    }

    // Cookie 保存走 app.js saveCookies 的全量表单：其余源原值照带、
    // 目标源替换（两端去空白）、空值即清除；登录态只认非空值。
    private static void TestCookiePayloadRules()
    {
        var current = new Dictionary<string, string>
        {
            ["kuwo"] = "old-kuwo-value",
            ["migu"] = "migu-value"
        };
        var payload = MusicQrLoginRules.BuildCookiePayload(current, "kuwo", "  new-value  ");
        Check(payload["kuwo"] == "new-value",
            "the target source is replaced with the trimmed new value");
        Check(payload["migu"] == "migu-value",
            "every other source is carried over verbatim in the full form");
        var cleared = MusicQrLoginRules.BuildCookiePayload(current, "kuwo", "");
        Check(cleared["kuwo"] == string.Empty && cleared["migu"] == "migu-value",
            "an empty value clears exactly the target source");
        var added = MusicQrLoginRules.BuildCookiePayload(null, "joox", "v");
        Check(added.Count == 1 && added["joox"] == "v",
            "a null current map still yields the single-source form");
        Check(MusicQrLoginRules.HasCookie(current, "migu")
                && MusicQrLoginRules.HasCookie(current, "kuwo"),
            "a non-empty stored value counts as logged in");
        Check(!MusicQrLoginRules.HasCookie(cleared, "kuwo")
                && !MusicQrLoginRules.HasCookie(current, "joox")
                && !MusicQrLoginRules.HasCookie(null, "kuwo"),
            "cleared, absent and null maps count as logged out");
    }

    // P3 补项二：/music/user_playlists 的 URL 拼法与支持源白名单
    // （实查定版：参数名复数 sources、按源单拉；单数 source= 与逗号
    // 拼接都会被跟班静默忽略/过滤后回落默认全量页，绝不许用）。
    private static void TestUserPlaylistsPageUrl()
    {
        Check(MusicContainerPageUrls.UserPlaylistsPage("netease")
                == "/music/user_playlists?sources=netease",
            "the user-playlists page uses the plural sources parameter with one source");
        Check(MusicContainerPageUrls.UserPlaylistsPage("qq")
                == "/music/user_playlists?sources=qq",
            "each source is fetched with its own single-source page");
        Check(MusicContainerPageUrls.UserPlaylistsPage("netease").Contains("?sources=", StringComparison.Ordinal)
                && !MusicContainerPageUrls.UserPlaylistsPage("netease").Contains("?source=", StringComparison.Ordinal),
            "the query opens with the plural sources= parameter, never the singular source=");
        Check(!MusicContainerPageUrls.UserPlaylistsPage("netease").Contains(',', StringComparison.Ordinal),
            "sources are never comma-joined on the user-playlists page");

        Check(MusicContainerPageUrls.UserPlaylistSources.SequenceEqual(
                ["netease", "qq", "kugou", "soda"]),
            "the user-playlist whitelist is exactly netease/qq/kugou/soda (spotify removed 2026-12-02)");
        Check(MusicContainerPageUrls.SupportsUserPlaylists("netease")
                && MusicContainerPageUrls.SupportsUserPlaylists("soda"),
            "whitelisted sources report user-playlist support");
        Check(!MusicContainerPageUrls.SupportsUserPlaylists("bilibili"),
            "bilibili can QR-login but has no user playlists and is not listed");
        Check(!MusicContainerPageUrls.SupportsUserPlaylists("migu")
                && !MusicContainerPageUrls.SupportsUserPlaylists(null),
            "other sources and null report no user-playlist support");
    }

    // P3 补项二：未登录态真实页面（副机现行跟班裁剪样本）喂给现行
    // 解析器必须 0 卡且不抛——未登录与真空歌单在卡片层同形。
    private static void TestParseUserPlaylistsUnloggedFixtures()
    {
        var all = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "user_playlists-unlogged-all-trimmed.html"));
        Check(MusicContainerPageParser.ParsePlaylistCards(all).Count == 0,
            "the unlogged all-sources user-playlists page parses to zero cards without throwing");
        var two = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "user_playlists-unlogged-sources-netease-qq-trimmed.html"));
        Check(MusicContainerPageParser.ParsePlaylistCards(two).Count == 0,
            "the unlogged two-source user-playlists page parses to zero cards without throwing");
    }

    private static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "search-netease.html");

    private static void TestParseRealFixture()
    {
        var html = File.ReadAllText(FixturePath);
        var tracks = MusicSearchPageParser.ParseSongCards(html);
        Check(tracks.Count == 4, $"the real netease page yields its 4 song cards (got {tracks.Count})");

        var first = tracks[0];
        Check(first.Id == "2668397359", "first card id comes from data-id");
        Check(first.Source == "netease", "first card source comes from data-source");
        Check(first.Name == "晴天 (原唱 周杰伦)", "first card name comes from data-name");
        Check(first.Artist == "RyaVocal", "first card artist comes from data-artist");
        Check(first.Album == "晴天", "first card album comes from data-album");
        Check(first.DurationSeconds == 270, "first card duration is parsed as seconds");
        Check(first.Cover.StartsWith("http://p1.music.126.net/", StringComparison.Ordinal),
            "first card cover comes from data-cover");
        Check(first.Extra == "{\"song_id\":\"2668397359\"}",
            "data-extra is HTML-decoded back to the raw JSON string");

        var second = tracks[1];
        Check(second.Name == "晴天" && second.Artist == "Jay" && second.DurationSeconds == 112,
            "second card keeps the page order and its own fields");
        Check(tracks.All(track => track.Source == "netease" && track.Id.Length > 0),
            "every card on the single-source page carries its source and id");
    }

    private static void TestParserRobustness()
    {
        Check(MusicSearchPageParser.ParseSongCards(null).Count == 0, "null page parses to nothing");
        Check(MusicSearchPageParser.ParseSongCards(string.Empty).Count == 0, "empty page parses to nothing");
        Check(MusicSearchPageParser.ParseSongCards("<html><body>没有结果</body></html>").Count == 0,
            "a page without song cards parses to nothing");

        const string broken = """
            <li class="song-card" data-source="netease" data-name="缺id"></li>
            <li class="song-card" data-id="42" data-source="qq" data-name="完整卡" data-artist="歌手"
                data-album="" data-duration="abc" data-extra=''></li>
            """;
        var tracks = MusicSearchPageParser.ParseSongCards(broken);
        Check(tracks.Count == 1 && tracks[0].Id == "42" && tracks[0].DurationSeconds == 0,
            "cards missing id/source/name are skipped; a bad duration falls back to 0");

        var a = new MusicOnlineTrack("1", "netease", "晴天", "周杰伦", "", "", "", 269, "");
        var b = new MusicOnlineTrack("2", "qq", " 晴天 ", "周杰伦", "", "", "", 269, "");
        Check(MusicSearchPageParser.DedupeKey(a) == MusicSearchPageParser.DedupeKey(b),
            "the dedupe key ignores source and surrounding whitespace");
    }

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    /// <summary>
    /// P2 榜单卡：参数全在 href query 里（无 data-*）。fixture 是
    /// 2026-12-02 副机真跟班 /music/toplists 的裁剪样本（前 2 卡原文）。
    /// </summary>
    private static void TestParseToplistFixture()
    {
        var cards = MusicContainerPageParser.ParseToplistCards(Fixture("toplists.html"));
        Check(cards.Count == 2, $"the real toplists page yields its 2 chart cards (got {cards.Count})");

        var first = cards[0];
        Check(first.Source == "netease", "toplist source comes from the href query");
        Check(first.ToplistId == "19723756", "toplist id comes from the href query");
        Check(first.Name == "飙升榜", "toplist name is URL-decoded from toplist_name");
        Check(first.TrackCount == 99, "toplist track count is parsed");
        Check(first.UpdateFrequency == "每天更新", "toplist update frequency is URL-decoded");
        Check(first.Cover.StartsWith("https://p1.music.126.net/", StringComparison.Ordinal),
            "toplist cover is URL-decoded from the href query");
        Check(first.Link == "https://music.163.com/#/discover/toplist?id=19723756",
            "toplist origin link is URL-decoded from the href query");
        Check(first.Description.Contains("热度上升最快"), "toplist description is URL-decoded");

        var second = cards[1];
        Check(second.Name == "新歌榜" && second.ToplistId == "3779629" && second.TrackCount == 99,
            "second toplist card keeps the page order and its own fields");
    }

    /// <summary>
    /// P2 歌单卡：参数藏在 onclick 的 navigateTo('...') JS 转义串里
    /// （\/ 与 \u0026 转义），须反转义后解析 query。fixture 同为真跟班
    /// /music/recommend 裁剪样本（前 2 卡原文）。
    /// </summary>
    private static void TestParsePlaylistFixture()
    {
        var cards = MusicContainerPageParser.ParsePlaylistCards(Fixture("recommend.html"));
        Check(cards.Count == 2, $"the real recommend page yields its 2 playlist cards (got {cards.Count})");

        var first = cards[0];
        Check(first.Id == "509265479", "playlist id comes from the unescaped onclick URL");
        Check(first.Source == "netease", "playlist source comes from the unescaped onclick URL");
        Check(first.Name == "「后摇」一只孤独的巨兽在深海里呼喊",
            "playlist name is URL-decoded after JS unescaping");
        Check(first.Creator == "网易云推荐", "playlist creator is URL-decoded");
        Check(first.TrackCount == 111, "playlist track count is parsed");
        Check(first.Cover.StartsWith("https://p2.music.126.net/", StringComparison.Ordinal),
            "playlist cover is URL-decoded from the onclick URL");
        Check(first.Link == "https://music.163.com/#/playlist?id=509265479",
            "playlist origin link survives the JS unescape + URL decode chain");

        var second = cards[1];
        Check(second.Id == "748209731" && second.TrackCount == 80 && second.Source == "netease",
            "second playlist card keeps the page order and its own fields");
    }

    /// <summary>
    /// P2 定版：榜单详情/歌单详情页的歌曲卡与搜索页完全同构，现有
    /// ParseSongCards 零改动直用——用两份真实详情页 fixture 锁死。
    /// </summary>
    private static void TestContainerSongPagesReuseSongParser()
    {
        var toplistSongs = MusicSearchPageParser.ParseSongCards(Fixture("toplist_songs-netease.html"));
        Check(toplistSongs.Count == 2, $"the toplist_songs page yields its 2 song cards (got {toplistSongs.Count})");
        Check(toplistSongs[0].Id == "1365690402" && toplistSongs[0].Source == "netease",
            "toplist song cards parse with the search parser unchanged");
        Check(toplistSongs[0].Extra.Contains("\"toplist_id\":\"19723756\""),
            "toplist song extra carries rank/toplist_id through verbatim");

        var playlistSongs = MusicSearchPageParser.ParseSongCards(Fixture("playlist-netease.html"));
        Check(playlistSongs.Count == 2, $"the playlist page yields its 2 song cards (got {playlistSongs.Count})");
        Check(playlistSongs.All(track => track.Id.Length > 0 && track.Source == "netease"),
            "playlist song cards parse with the search parser unchanged");
    }

    /// <summary>
    /// P2 前端棒：发现页 URL 构造（Service 薄封装的纯函数部分）——容器
    /// 列表页带启用源清单，容器歌曲页只带定位所需的 source + id，
    /// 参数值经 URL 转义；卡片直接取自真实 fixture 解析结果，等于把
    /// 「容器行 → 歌曲拉取地址」这一段在无跟班时先验通。
    /// </summary>
    private static void TestContainerPageUrls()
    {
        Check(MusicContainerPageUrls.ToplistsPage(["netease", "qq"])
                == "/music/toplists?sources=netease,qq",
            "toplists page carries the enabled sources comma-joined");
        Check(MusicContainerPageUrls.RecommendPage(["netease"])
                == "/music/recommend?sources=netease",
            "recommend page carries the enabled sources");

        var toplist = MusicContainerPageParser.ParseToplistCards(Fixture("toplists.html"))[0];
        Check(MusicContainerPageUrls.ToplistSongsPage(toplist)
                == "/music/toplist_songs?source=netease&toplist_id=19723756",
            "toplist songs page is built from the parsed card's source + id");

        var playlist = MusicContainerPageParser.ParsePlaylistCards(Fixture("recommend.html"))[0];
        var playlistUrl = MusicContainerPageUrls.PlaylistSongsPage(playlist);
        Check(playlistUrl.StartsWith("/music/playlist?id=", StringComparison.Ordinal)
                && playlistUrl.Contains("&source=netease"),
            "playlist songs page is built from the parsed card's id + source");

        var hostile = new MusicToplistCard("a&b", "1 2", "x", "", "", "", 0, "");
        Check(MusicContainerPageUrls.ToplistSongsPage(hostile)
                == "/music/toplist_songs?source=a%26b&toplist_id=1%202",
            "container page urls escape query values");
    }

    private static void TestContainerParserRobustness()
    {
        Check(MusicContainerPageParser.ParseToplistCards(null).Count == 0, "null toplists page parses to nothing");
        Check(MusicContainerPageParser.ParsePlaylistCards(string.Empty).Count == 0, "empty recommend page parses to nothing");
        Check(MusicContainerPageParser.ParseToplistCards("<html><body>无榜单</body></html>").Count == 0,
            "a page without toplist cards parses to nothing");
        Check(MusicContainerPageParser.ParsePlaylistCards("<html><body>无歌单</body></html>").Count == 0,
            "a page without playlist cards parses to nothing");

        const string brokenToplist = """
            <a class="toplist-card" href="/music/toplist_songs?source=netease&amp;toplist_name=缺id榜">x</a>
            <a class="toplist-card" href="/music/toplist_songs?source=qq&amp;toplist_id=62&amp;toplist_name=巅峰榜&amp;track_count=abc">y</a>
            """;
        var toplists = MusicContainerPageParser.ParseToplistCards(brokenToplist);
        Check(toplists.Count == 1 && toplists[0].Name == "巅峰榜" && toplists[0].TrackCount == 0,
            "toplist cards missing toplist_id are skipped; a bad track_count falls back to 0");

        const string brokenPlaylist = """
            <div class="playlist-card" onclick="navigateTo('\/music\/playlist?id=7\u0026name=缺源歌单')">x</div>
            <div class="playlist-card" onclick="navigateTo('\/music\/playlist?id=8\u0026source=qq\u0026name=完整歌单\u0026track_count=12')">y</div>
            <div class="playlist-card">z</div>
            """;
        var playlists = MusicContainerPageParser.ParsePlaylistCards(brokenPlaylist);
        Check(playlists.Count == 1 && playlists[0].Id == "8" && playlists[0].Name == "完整歌单"
            && playlists[0].TrackCount == 12,
            "playlist cards missing source or onclick are skipped; the escaped URL still parses");
    }

    /// <summary>
    /// karaoke 尾戳结论（invest-p2 §2.2 样本形态：每行尾随下一行起始
    /// 时间戳）：实测现有 LrcParser —— 尾戳不会被当文本渲染（解析器
    /// 剥掉全部时间标签），但会把同一句歌词在尾戳时刻再生成一条，
    /// 当前行查找可能把上一句「复活」。故下载落盘前用
    /// StripKaraokeTailTags 剥行尾第二时间戳，剥后一行一条。
    /// </summary>
    private static void TestKaraokeTailTags()
    {
        const string karaoke = """
            [ti:晴天]
            [ar:RyaVocal]
            [00:00.00]故事的小黄花[00:03.50]
            [00:03.50]飘着的模样[00:07.25]
            [00:07.25]最后的尾行
            """;

        var raw = LrcParser.Parse(karaoke);
        Check(raw.Lines.All(line => !line.Text.Contains('[') && !line.Text.Contains(']')),
            "the karaoke tail tag is never rendered as lyric text by the existing parser");
        Check(raw.Lines.Count == 5,
            $"the tail tag duplicates its line at the tail time (got {raw.Lines.Count} entries for 3 lyric lines)");
        Check(raw.Lines.Count(line => line.Text == "故事的小黄花") == 2,
            "the duplicated entry carries the previous line's text at the next line's start");

        var stripped = LrcParser.StripKaraokeTailTags(karaoke);
        var parsed = LrcParser.Parse(stripped);
        Check(parsed.Lines.Count == 3, "after stripping, one entry per lyric line remains");
        Check(parsed.Lines[0].Time == TimeSpan.Zero && parsed.Lines[0].Text == "故事的小黄花",
            "the first stripped line keeps its own time and text");
        Check(parsed.Lines[1].Time == TimeSpan.FromSeconds(3.5) && parsed.Lines[1].Text == "飘着的模样",
            "the second stripped line keeps its own time and text");
        Check(parsed.Lines[2].Time == TimeSpan.FromSeconds(7.25) && parsed.Lines[2].Text == "最后的尾行",
            "a line without a tail tag is untouched");
        Check(parsed.Title == "晴天" && parsed.Artist == "RyaVocal",
            "metadata tags survive the karaoke strip");

        const string plain = "[00:01.00][00:02.00]合唱行\n[00:03.00]普通行\n[ti:标题]";
        Check(LrcParser.StripKaraokeTailTags(plain) == plain,
            "multi-tag prefixes and plain lines pass the strip untouched");
        Check(LrcParser.StripKaraokeTailTags(null) == string.Empty, "null lyric strips to empty");
    }

    private static void TestNormalizeDefaults()
    {
        var settings = new MusicOnlineSettings();
        MusicOnlineRules.Normalize(settings);
        Check(settings.Port == 18765, "the default companion port is 18765");
        Check(settings.OnlineEnabled, "online music is enabled by default");
        Check(settings.SourceOrder.SequenceEqual(MusicOnlineRules.DefaultSourceOrder),
            "the default source order follows the owner's 2026-12-02 photo order (soda/netease/qq/kugou first)");
        Check(settings.DisabledSources.SequenceEqual([MusicOnlineRules.LocalSource]),
            "only the companion's local library source is disabled by default");

        var enabled = MusicOnlineRules.EnabledSources(settings);
        Check(enabled.Count == 12, "12 of the 13 sources take part in search (spotify removed 2026-12-02)");
        Check(enabled.Take(4).SequenceEqual(["soda", "netease", "qq", "kugou"]),
            "the enabled order starts with soda/netease/qq/kugou");
        Check(!enabled.Contains(MusicOnlineRules.LocalSource), "the local source never takes part");
    }

    private static void TestNormalizeRepairs()
    {
        var settings = new MusicOnlineSettings
        {
            Port = 0,
            SourceOrder = ["qq", "bogus", "QQ", "netease"],
            DisabledSources = [],
            DefaultQuality = "  320  "
        };
        MusicOnlineRules.Normalize(settings);
        Check(settings.Port == MusicOnlineRules.DefaultPort, "port 0 is repaired to the default");
        Check(settings.SourceOrder.Count == MusicOnlineRules.DefaultSourceOrder.Count
            && settings.SourceOrder.Distinct().Count() == settings.SourceOrder.Count,
            "the source order is completed to the full known list without duplicates");
        Check(settings.SourceOrder[0] == "qq" && settings.SourceOrder[1] == "netease",
            "the user's own order wins; unknown and duplicate entries are dropped");
        Check(settings.DisabledSources.Contains(MusicOnlineRules.LocalSource),
            "the local source is forced back into the disabled list");
        Check(settings.DefaultQuality == "320", "the default quality is trimmed");

        settings.Port = 70000;
        MusicOnlineRules.Normalize(settings);
        Check(settings.Port == MusicOnlineRules.DefaultPort, "an out-of-range port is repaired to the default");
        settings.Port = 19000;
        MusicOnlineRules.Normalize(settings);
        Check(settings.Port == 19000, "a valid custom port survives normalization");

        settings.DisabledSources = ["KUGOU", "bogus"];
        MusicOnlineRules.Normalize(settings);
        Check(settings.DisabledSources.Contains("kugou") && !settings.DisabledSources.Contains("bogus"),
            "disabled entries are lower-cased and unknown sources are dropped");
        Check(!MusicOnlineRules.EnabledSources(settings).Contains("kugou"),
            "a disabled source leaves the enabled list");
    }

    private static void TestStateRoundTrip()
    {
        var state = new AppState();
        state.MusicOnline.Port = 19001;
        state.MusicOnline.OnlineEnabled = false;
        state.MusicOnline.DefaultQuality = "flac";
        var json = JsonSerializer.Serialize(state);
        var parsed = JsonSerializer.Deserialize<AppState>(json)!;
        Check(parsed.MusicOnline.Port == 19001
            && !parsed.MusicOnline.OnlineEnabled
            && parsed.MusicOnline.DefaultQuality == "flac",
            "online settings survive the state round-trip");
    }

    private static void TestMigrationFromV87()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "binglan-musiconline-" + Guid.NewGuid().ToString("N")));
        try
        {
            // v87 文件完全没有 MusicOnline 一节。
            var legacy = new AppState { SchemaVersion = 76 };  // 音乐步的前一版是上游 76
            legacy.MusicOnline = null!;
            File.WriteAllText(Path.Combine(dir.FullName, "widgets.json"), JsonSerializer.Serialize(legacy));
            var store = new LocalStateStore(dir.FullName);
            var loaded = store.Load();
            Check(loaded.MusicOnline is not null, "migration restores the online-music section");
            Check(loaded.MusicOnline.Port == 18765 && loaded.MusicOnline.OnlineEnabled,
                "migration fills the defaults (port 18765, online on)");
            Check(loaded.SchemaVersion == 77, "migration stamps schema 77");

            // v87 文件带着半截 MusicOnline：用户值保留，缺的源被 Normalize 补齐。
            var partial = new AppState { SchemaVersion = 76 };
            partial.MusicOnline.Port = 19000;
            partial.MusicOnline.OnlineEnabled = false;
            partial.MusicOnline.SourceOrder = ["qq"];
            partial.MusicOnline.DisabledSources = [];
            File.WriteAllText(Path.Combine(dir.FullName, "widgets.json"), JsonSerializer.Serialize(partial));
            var reloaded = store.Load();
            Check(reloaded.MusicOnline.Port == 19000 && !reloaded.MusicOnline.OnlineEnabled,
                "migration keeps the user's port and switch");
            Check(reloaded.MusicOnline.SourceOrder.Count == MusicOnlineRules.DefaultSourceOrder.Count
                && reloaded.MusicOnline.SourceOrder[0] == "qq",
                "migration completes a partial source order around the user's choice");
            Check(reloaded.MusicOnline.DisabledSources.Contains(MusicOnlineRules.LocalSource),
                "migration forces the local source off");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>
    /// 单源超时语义（P1 缺陷回归）：spotify 单源实测 42.5s 超过客户端
    /// 超时，抛出的 TaskCanceledException 曾被 SearchAsync 当成「用户
    /// 取消」静默吞掉、搜索永不收尾。MusicOnlineService 在 WPF 工程里、
    /// 冒烟工程（只引用 Core）够不着，所以超时/取消的甄别逻辑下沉在
    /// Core 的 MusicPerSourceRequest，Service 的每次请求都经它——
    /// 这里测的就是 Service 实际走的那段语义：外部 ct 未取消时，
    /// 内部超时必须变成 TimeoutException（SearchAsync 的 catch 据此
    /// 走 onSourceFailed 标失败源、聚合搜索正常收尾）；外部 ct 真
    /// 取消时，OperationCanceledException 必须原样透传（静默取消）。
    /// </summary>
    private static void TestPerSourceTimeoutSemantics()
    {
        // ① 假抓取直接抛 TaskCanceledException（HttpClient.Timeout 的
        // 实际形态），外部 ct 未取消 → 必须是 TimeoutException，
        // 且不能再是 OperationCanceledException。
        Exception? caught = null;
        try
        {
            MusicPerSourceRequest.RunAsync<string>(
                _ => throw new TaskCanceledException("simulated HttpClient.Timeout"),
                TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            caught = ex;
        }
        Check(caught is TimeoutException && caught is not OperationCanceledException,
            "a transport timeout with a live caller token becomes TimeoutException, not a silent cancellation");

        // ② 假抓取只等自己的 token：每源预算到期 → TimeoutException，
        // 且真的在预算量级内收尾（不会被慢源拖住整轮）。
        var started = System.Diagnostics.Stopwatch.StartNew();
        caught = null;
        try
        {
            MusicPerSourceRequest.RunAsync<string>(
                async token =>
                {
                    await Task.Delay(Timeout.Infinite, token);
                    return "never";
                },
                TimeSpan.FromMilliseconds(150)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            caught = ex;
        }
        Check(caught is TimeoutException && started.Elapsed < TimeSpan.FromSeconds(5),
            "a source that only answers to its token is cut off at its own budget as TimeoutException");

        // ③ 外部 ct 真取消 → OperationCanceledException 原样透传，
        // 不许被改写成超时（用户取消必须静默）。
        using var caller = new CancellationTokenSource();
        caller.Cancel();
        caught = null;
        try
        {
            MusicPerSourceRequest.RunAsync<string>(
                async token =>
                {
                    await Task.Delay(Timeout.Infinite, token);
                    return "never";
                },
                TimeSpan.FromSeconds(5),
                caller.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            caught = ex;
        }
        Check(caught is OperationCanceledException && caught is not TimeoutException,
            "a real caller cancellation still propagates as OperationCanceledException");

        // ④ 正常返回原样透传。
        var value = MusicPerSourceRequest.RunAsync(
            _ => Task.FromResult("ok"),
            TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Check(value == "ok", "a successful request passes its result through untouched");
    }

    // P2-D1: 探针三态判定（纯函数）。302→/music/setup 是跟班对无
    // Accept 头请求的浏览器形态回答，必须与 401+setupRequired 同判。
    private static void TestSetupProbeClassification()
    {
        Check(MusicSetupProbeRules.Classify(200, null, null) == MusicSetupProbeVerdict.LoggedIn,
            "probe 200 means logged in");
        Check(MusicSetupProbeRules.Classify(401, null, true) == MusicSetupProbeVerdict.SetupRequired,
            "probe 401 with setupRequired means setup required");
        Check(MusicSetupProbeRules.Classify(401, null, false) == MusicSetupProbeVerdict.NotLoggedIn,
            "probe 401 without setupRequired means not logged in");
        Check(MusicSetupProbeRules.Classify(302, "/music/setup", null) == MusicSetupProbeVerdict.SetupRequired,
            "probe 302 to /music/setup means setup required (browser-form fallback)");
        Check(MusicSetupProbeRules.Classify(302, "http://127.0.0.1:18765/music/setup?next=/music", null)
                == MusicSetupProbeVerdict.SetupRequired,
            "probe 302 with an absolute /music/setup location means setup required");
        Check(MusicSetupProbeRules.Classify(302, "/music/login", null) == MusicSetupProbeVerdict.Unreachable,
            "probe 302 anywhere else stays unreachable");
        Check(MusicSetupProbeRules.Classify(500, null, null) == MusicSetupProbeVerdict.Unreachable,
            "probe 500 stays unreachable");
    }

    // 播放链修复：双击起播有界看守的纯决策表。现场实锤形状＝载入后
    // POS 0:00 / DUR 0:00 静默停在暂停（MediaFailed 被旧「跳下一首」
    // 吞掉、打开永不完成则无人管），而同曲跟班流实拉健康——决策表
    // 必须保证：真播才算播、失败/超时必换源、换源有界、尽则放弃。
    private static void TestStartGuardDecisions()
    {
        var t = MusicStartGuardRules.StartTimeout;
        Check(MusicStartGuardRules.MaxSwitchAttempts == 2,
            "start guard allows exactly two switch-source attempts");
        Check(t >= TimeSpan.FromSeconds(10) && t <= TimeSpan.FromSeconds(15),
            "start guard timeout sits inside the 10-15 s bound");

        // Really playing: duration known and playing, at any elapsed time.
        Check(MusicStartGuardRules.Decide(TimeSpan.FromSeconds(1), true, true, false, 0)
                == MusicStartVerdict.Playing,
            "duration+playing counts as started");
        Check(MusicStartGuardRules.Decide(t + TimeSpan.FromSeconds(5), true, true, false, 2)
                == MusicStartVerdict.Playing,
            "duration+playing wins even after the timeout and with attempts spent");

        // Still loading inside the window: keep waiting.
        Check(MusicStartGuardRules.Decide(TimeSpan.FromSeconds(1), false, false, false, 0)
                == MusicStartVerdict.KeepWaiting,
            "no duration, no failure, inside the window keeps waiting");
        Check(MusicStartGuardRules.Decide(TimeSpan.FromSeconds(3), false, true, false, 0)
                == MusicStartVerdict.KeepWaiting,
            "playing flag without duration is not proof of start (the 0:00 stall shape)");

        // Media failure: switch while attempts remain, give up when spent.
        Check(MusicStartGuardRules.Decide(TimeSpan.FromSeconds(1), false, false, true, 0)
                == MusicStartVerdict.SwitchSource,
            "media failure switches source immediately");
        Check(MusicStartGuardRules.Decide(TimeSpan.FromSeconds(1), false, false, true, 1)
                == MusicStartVerdict.SwitchSource,
            "media failure with one attempt left still switches");
        Check(MusicStartGuardRules.Decide(TimeSpan.FromSeconds(1), false, false, true, 2)
                == MusicStartVerdict.GiveUp,
            "media failure with attempts spent gives up");

        // Timeout without ever reaching duration+playing: same bounded path.
        Check(MusicStartGuardRules.Decide(t, false, false, false, 0)
                == MusicStartVerdict.SwitchSource,
            "timeout at the bound switches source");
        Check(MusicStartGuardRules.Decide(t + TimeSpan.FromSeconds(30), true, false, false, 2)
                == MusicStartVerdict.GiveUp,
            "timeout with duration but never playing and attempts spent gives up");

        // The switch loop guard: same source+id is no switch; source
        // case differs is still the same track; a different id is a switch.
        Check(MusicStartGuardRules.IsSameOnlineTrack("fivesing", "3797573|bz", "fivesing", "3797573|bz"),
            "identical source+id is the same track");
        Check(MusicStartGuardRules.IsSameOnlineTrack("FiveSing", "3797573|bz", "fivesing", "3797573|bz"),
            "source comparison is case-insensitive");
        Check(!MusicStartGuardRules.IsSameOnlineTrack("netease", "2668397359", "fivesing", "3797573|bz"),
            "a different source+id is a real switch");
    }

    // P3 补项一：内部管理员凭据的纯规则（生成映射/校验/序列化）。
    private static void TestAdminCredentialRules()
    {
        Check(MusicAdminCredentialRules.InternalUsername == "binglan",
            "the internal admin username is fixed");
        Check(MusicAdminCredentialRules.PasswordLength >= 24,
            "generated passwords meet the 24-character floor");

        var alphabet = MusicAdminCredentialRules.PasswordAlphabet;
        var zeros = MusicAdminCredentialRules.PasswordFromBytes(new byte[64]);
        Check(zeros is not null && zeros.Length == MusicAdminCredentialRules.PasswordLength
                && zeros.All(c => c == alphabet[0]),
            "all-zero bytes map deterministically to the first alphabet character");

        // Bytes >= 224 are rejected by the sampler; later bytes fill in.
        var mixed = new List<byte> { 255, 224, 230 };
        mixed.AddRange(Enumerable.Repeat((byte)1, 64));
        var fromMixed = MusicAdminCredentialRules.PasswordFromBytes(mixed.ToArray());
        Check(fromMixed is not null && fromMixed.All(c => c == alphabet[1]),
            "bytes at or above 224 are skipped and later bytes fill the password");

        Check(MusicAdminCredentialRules.PasswordFromBytes(new byte[10]) is null,
            "too few acceptable bytes yield null so the caller draws fresh randomness");
        Check(zeros is not null && MusicAdminCredentialRules.IsValidPassword(zeros),
            "a generated password passes validation");

        Check(!MusicAdminCredentialRules.IsValidPassword(new string(alphabet[0], 23)),
            "a 23-character password is too short");
        Check(MusicAdminCredentialRules.IsValidPassword(new string(alphabet[0], 24)),
            "a 24-character password passes");
        Check(!MusicAdminCredentialRules.IsValidPassword(new string(alphabet[0], 23) + "0"),
            "the excluded character 0 fails validation");
        Check(!MusicAdminCredentialRules.IsValidPassword(new string(alphabet[0], 23) + " "),
            "a space fails validation");
        Check(!MusicAdminCredentialRules.IsValidPassword(null)
                && !MusicAdminCredentialRules.IsValidPassword(string.Empty),
            "null and empty passwords fail validation");

        var password = new string(alphabet[2], 32);
        var payload = MusicAdminCredentialRules.Serialize("binglan", password);
        Check(MusicAdminCredentialRules.TryParse(payload, out var user, out var pass)
                && user == "binglan" && pass == password,
            "serialize/parse round-trips username and password");
        Check(!MusicAdminCredentialRules.TryParse("binglan", out _, out _),
            "a single-line payload is rejected");
        Check(!MusicAdminCredentialRules.TryParse(payload + "\nextra", out _, out _),
            "a three-line payload is rejected");
        Check(!MusicAdminCredentialRules.TryParse("binglan\nshort", out _, out _),
            "a payload with an invalid password is rejected");
        Check(!MusicAdminCredentialRules.TryParse("\n" + password, out _, out _),
            "a payload with an empty username is rejected");
        Check(!MusicAdminCredentialRules.TryParse(null, out _, out _),
            "a null payload is rejected");
    }

    // P3 补项一：一键直开登录的决策表逐格断言（施工图 §1.4）。
    private static void TestAuthFlowDecisions()
    {
        Check(MusicAuthFlowRules.Decide(MusicSetupProbeVerdict.LoggedIn, false, false)
                == MusicAuthFlowAction.ShowSources,
            "logged in shows the sources regardless of credential/token");
        Check(MusicAuthFlowRules.Decide(MusicSetupProbeVerdict.LoggedIn, true, true)
                == MusicAuthFlowAction.ShowSources,
            "logged in shows the sources (all inputs present)");
        Check(MusicAuthFlowRules.Decide(MusicSetupProbeVerdict.SetupRequired, false, true)
                == MusicAuthFlowAction.Setup,
            "setup required with a token sets up directly");
        Check(MusicAuthFlowRules.Decide(MusicSetupProbeVerdict.SetupRequired, true, true)
                == MusicAuthFlowAction.Setup,
            "setup required with a token sets up even when a credential file exists");
        Check(MusicAuthFlowRules.Decide(MusicSetupProbeVerdict.SetupRequired, false, false)
                == MusicAuthFlowAction.RestartCompanionThenSetup,
            "setup required without a token restarts the companion first");
        Check(MusicAuthFlowRules.Decide(MusicSetupProbeVerdict.SetupRequired, true, false)
                == MusicAuthFlowAction.RestartCompanionThenSetup,
            "setup required without a token restarts first even with a credential file");
        Check(MusicAuthFlowRules.Decide(MusicSetupProbeVerdict.NotLoggedIn, true, false)
                == MusicAuthFlowAction.Login,
            "not logged in with a credential file logs in");
        Check(MusicAuthFlowRules.Decide(MusicSetupProbeVerdict.NotLoggedIn, true, true)
                == MusicAuthFlowAction.Login,
            "not logged in with a credential file logs in regardless of token");
        Check(MusicAuthFlowRules.Decide(MusicSetupProbeVerdict.NotLoggedIn, false, false)
                == MusicAuthFlowAction.FailExternalInitialized,
            "not logged in without a credential file is the external-initialized unknown state");
        Check(MusicAuthFlowRules.Decide(MusicSetupProbeVerdict.NotLoggedIn, false, true)
                == MusicAuthFlowAction.FailExternalInitialized,
            "the unknown state holds even when a token is available");
        Check(MusicAuthFlowRules.Decide(MusicSetupProbeVerdict.Unreachable, true, true)
                == MusicAuthFlowAction.FailUnreachable,
            "unreachable fails as unreachable");
    }

    /// <summary>搜索结果按源序分组＋高优先级去重替换新增用例（独立 Run 条目注册，见 Program.cs）。</summary>
    public static void RunSearchOrderingAdditions()
    {
        TestMergerGroupsBySourceOrder();
        TestMergerDedupeKeepsEarliestSource();
        TestMergerReplacementTakesGroupPosition();
        TestMergerDeltaReplayReproducesResults();
    }

    /// <summary>「我的歌单」平台筛选新增用例（独立 Run 条目注册，见 Program.cs）。</summary>
    public static void RunMineFilterAdditions()
    {
        TestMineFilterSources();
        TestMineFilterApply();
    }

    private static MusicOnlineTrack Song(string source, string name, string artist = "周杰伦", string id = "") =>
        new(id.Length > 0 ? id : $"{source}-{name}", source, name, artist, "", "", "", 200, "");

    private static string Shape(IReadOnlyList<MusicOnlineTrack> tracks) =>
        string.Join(",", tracks.Select(track => $"{track.Source}:{track.Name}"));

    // 渐进合并：后到的高优先级源整组插到前面，组内保持服务端原序。
    private static void TestMergerGroupsBySourceOrder()
    {
        var merger = new MusicSearchResultMerger(MusicOnlineRules.DefaultSourceOrder);
        var delta = merger.MergeBatch([Song("kugou", "甲"), Song("kugou", "乙")]);
        Check(Shape(merger.Results) == "kugou:甲,kugou:乙",
            "the first batch lands as-is");
        Check(delta.Insertions.Count == 2 && delta.Insertions[0].Index == 0 && delta.Removed.Count == 0,
            "the first delta inserts both tracks at 0..1");

        delta = merger.MergeBatch([Song("soda", "丙")]);
        Check(Shape(merger.Results) == "soda:丙,kugou:甲,kugou:乙",
            "a later soda batch inserts ahead of the kugou group");
        Check(delta.Insertions.Count == 1 && delta.Insertions[0].Index == 0,
            "the soda delta inserts at index 0");

        merger.MergeBatch([Song("netease", "丁")]);
        Check(Shape(merger.Results) == "soda:丙,netease:丁,kugou:甲,kugou:乙",
            "netease lands between soda and kugou");

        merger.MergeBatch([Song("qq", "戊"), Song("qq", "己")]);
        Check(Shape(merger.Results) == "soda:丙,netease:丁,qq:戊,qq:己,kugou:甲,kugou:乙",
            "the qq group keeps its page order between netease and kugou");

        var unknown = new MusicSearchResultMerger(MusicOnlineRules.DefaultSourceOrder);
        unknown.MergeBatch([Song("mystery", "庚")]);
        unknown.MergeBatch([Song("apple", "辛")]);
        Check(Shape(unknown.Results) == "apple:辛,mystery:庚",
            "a source missing from the order ranks behind every listed source");
    }

    // 去重：保留源序最靠前那家的版本——低优先级后到直接丢弃。
    private static void TestMergerDedupeKeepsEarliestSource()
    {
        var merger = new MusicSearchResultMerger(MusicOnlineRules.DefaultSourceOrder);
        merger.MergeBatch([Song("soda", "晴天")]);
        var delta = merger.MergeBatch([Song("qq", "晴天"), Song("kugou", "晴天")]);
        Check(delta.IsEmpty, "later lower-priority duplicates change nothing");
        Check(merger.Results.Count == 1 && merger.Results[0].Source == "soda",
            "the soda copy of the song survives");

        var sameSource = new MusicSearchResultMerger(MusicOnlineRules.DefaultSourceOrder);
        sameSource.MergeBatch([Song("qq", "晴天", id: "first"), Song("qq", "晴天", id: "second")]);
        Check(sameSource.Results.Count == 1 && sameSource.Results[0].Id == "first",
            "within one source the first card on the page wins");
    }

    // 去重替换：高优先级版本后到时替换先到的低优先级同歌，位置按其源组走。
    private static void TestMergerReplacementTakesGroupPosition()
    {
        var merger = new MusicSearchResultMerger(MusicOnlineRules.DefaultSourceOrder);
        var qqCopy = Song("qq", "晴天", id: "qq-copy");
        merger.MergeBatch([qqCopy, Song("qq", "独唱")]);
        var sodaCopy = Song("soda", "晴天", id: "soda-copy");
        var delta = merger.MergeBatch([sodaCopy]);
        Check(Shape(merger.Results) == "soda:晴天,qq:独唱",
            "the soda copy replaces the qq copy and takes the soda group position");
        Check(delta.Removed.Count == 1 && delta.Removed[0].Equals(qqCopy),
            "the delta reports the displaced qq copy as removed");
        Check(delta.Insertions.Count == 1 && delta.Insertions[0].Index == 0
                && delta.Insertions[0].Track.Equals(sodaCopy),
            "the delta inserts the soda copy at index 0");

        var middle = new MusicSearchResultMerger(MusicOnlineRules.DefaultSourceOrder);
        middle.MergeBatch([Song("soda", "开场")]);
        middle.MergeBatch([Song("qq", "晴天", id: "qq-copy")]);
        middle.MergeBatch([Song("netease", "晴天", id: "netease-copy")]);
        Check(Shape(middle.Results) == "soda:开场,netease:晴天",
            "a mid-order replacement lands in its own group, not at the head");
    }

    // 窗口侧的增量应用（先移除、再按下标升序插入）必须逐步复现合并结果。
    private static void TestMergerDeltaReplayReproducesResults()
    {
        var merger = new MusicSearchResultMerger(MusicOnlineRules.DefaultSourceOrder);
        var visible = new List<MusicOnlineTrack>();
        var batches = new[]
        {
            new[] { Song("apple", "晴天", id: "ap"), Song("apple", "尾") },
            new[] { Song("kugou", "晴天", id: "kg") },
            new[] { Song("soda", "头"), Song("soda", "晴天", id: "sd") },
            new[] { Song("migu", "晴天", id: "mg"), Song("migu", "独唱") },
            new[] { Song("netease", "晴天", id: "ne") }
        };
        foreach (var batch in batches)
        {
            var delta = merger.MergeBatch(batch);
            foreach (var removed in delta.Removed)
            {
                visible.RemoveAll(track => track.Equals(removed));
            }
            foreach (var insertion in delta.Insertions)
            {
                visible.Insert(Math.Min(insertion.Index, visible.Count), insertion.Track);
            }
            Check(visible.SequenceEqual(merger.Results),
                "replaying every delta reproduces the merged list step by step");
        }
        Check(Shape(merger.Results) == "soda:头,soda:晴天,migu:独唱,apple:尾",
            "the final list is grouped by source order with the soda copy of the duplicated song");
    }

    // 筛选钮集：支持个人歌单 ∩ 已登录，按主人源序；未登录不占位，
    // 能登录但不支持的平台（bilibili）不出现。
    private static void TestMineFilterSources()
    {
        var logged = new[] { "netease", "qq", "soda", "kugou", "bilibili" };
        var sources = MusicMineFilterRules.FilterSources(logged, MusicOnlineRules.DefaultSourceOrder);
        Check(string.Join(",", sources) == "soda,netease,qq,kugou",
            "chips are the logged-in capable sources in the owner's source order");
        Check(MusicMineFilterRules.FilterSources([], MusicOnlineRules.DefaultSourceOrder).Count == 0,
            "no login means no chips");
        var offOrder = MusicMineFilterRules.FilterSources(
            ["kugou"], ["netease", "qq"]);
        Check(offOrder.Count == 1 && offOrder[0] == "kugou",
            "a capable logged-in source missing from the order still earns its chip");
    }

    // 筛选只过滤本地已拉回的卡：全部=原分组平铺，单平台只剩该平台，
    // 已登录但 0 歌单的平台过滤结果为空（窗口据此显空态）。
    private static void TestMineFilterApply()
    {
        var cards = new[]
        {
            new MusicPlaylistCard("1", "soda", "汽水一", "", "", "", 10),
            new MusicPlaylistCard("2", "netease", "云一", "", "", "", 20),
            new MusicPlaylistCard("3", "soda", "汽水二", "", "", "", 30),
            new MusicPlaylistCard("4", "kugou", "狗一", "", "", "", 40)
        };
        var all = MusicMineFilterRules.Apply(cards, card => card.Source, null);
        Check(all.Count == 4 && all[0].Id == "1" && all[3].Id == "4",
            "the all filter keeps every card in fetched order");
        var soda = MusicMineFilterRules.Apply(cards, card => card.Source, "soda");
        Check(soda.Count == 2 && soda[0].Id == "1" && soda[1].Id == "3",
            "the soda filter keeps only soda cards, order preserved");
        Check(MusicMineFilterRules.Apply(cards, card => card.Source, "qq").Count == 0,
            "a logged-in platform with no playlists filters to empty");
        Check(MusicMineFilterRules.Apply(cards, card => card.Source, "NETEASE").Count == 1,
            "the filter match is case-insensitive");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("MusicOnline check failed: " + message);
        }
    }
}
