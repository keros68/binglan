using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;
using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

internal static class LyricsSmtcTests
{
    public static void Run()
    {
        ParsesLrcAndYrcTimestamps();
        IgnoresBrokenInputAndDetectsPlaceholders();
        ResolvesActiveLineAndDurationPlausibility();
        TracksAdaptiveTimelineAndClampsDuration();
        CleansTitlesAndFormatsFallback();
        ParsesLrclibResponsesAndBuildsHttpsUris();
        ValidatesLocalLyricsPathsAndMatchesFiles();
        EnforcesDefaultOffAndThemeExclusion();
        DecodesLyricFilesWithoutByteOrderMark();
    }

    private static void DecodesLyricFilesWithoutByteOrderMark()
    {
        const string text = "[00:12.00]第一行歌词";
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var gbk = System.Text.Encoding.GetEncoding(54936).GetBytes(text);
        Assert(LocalLyricsRules.DecodeLyricBytes(gbk) == text, "无 BOM 的 GB18030 歌词应正确解码");
        var utf8 = System.Text.Encoding.UTF8.GetBytes(text);
        Assert(LocalLyricsRules.DecodeLyricBytes(utf8) == text, "无 BOM 的 UTF-8 歌词应正确解码");
        var utf8Bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(utf8).ToArray();
        Assert(LocalLyricsRules.DecodeLyricBytes(utf8Bom) == text, "带 BOM 的 UTF-8 歌词应去掉 BOM");
        var utf16 = new byte[] { 0xFF, 0xFE }.Concat(System.Text.Encoding.Unicode.GetBytes(text)).ToArray();
        Assert(LocalLyricsRules.DecodeLyricBytes(utf16) == text, "UTF-16 歌词应按 BOM 解码");
        var utf32Le = new System.Text.UTF32Encoding(false, true).GetPreamble()
            .Concat(new System.Text.UTF32Encoding(false, false).GetBytes(text)).ToArray();
        Assert(LocalLyricsRules.DecodeLyricBytes(utf32Le) == text, "UTF-32 LE 歌词应按 BOM 解码，不能误判为 UTF-16");
        var utf32Be = new System.Text.UTF32Encoding(true, true).GetPreamble()
            .Concat(new System.Text.UTF32Encoding(true, false).GetBytes(text)).ToArray();
        Assert(LocalLyricsRules.DecodeLyricBytes(utf32Be) == text, "UTF-32 BE 歌词应按 BOM 解码");
        var document = LyricParserRules.Parse(LocalLyricsRules.DecodeLyricBytes(gbk));
        Assert(document.HasLines && document.Lines[0].Text == "第一行歌词", "GB18030 歌词解码后应能解析");
    }

    private static void ParsesLrcAndYrcTimestamps()
    {
        var lrc = LyricParserRules.Parse("[ti:测试]\n[00:12.00]第一行\n[00:15.50]第二行\n[01:02]第三行\n[01:05.250]第四行");
        Assert(lrc.Format == LyricFormat.Lrc, "普通 LRC 应识别为逐行格式");
        Assert(lrc.Lines.Count == 4, $"应解析出 4 行，实际 {lrc.Lines.Count}");
        Assert(lrc.Lines[0].Time == TimeSpan.FromSeconds(12) && lrc.Lines[0].Text == "第一行", "首行时间与文本应正确");
        Assert(lrc.Lines[1].Time == TimeSpan.FromSeconds(15.5), "次行小数秒应正确");
        Assert(lrc.Lines[2].Time == TimeSpan.FromSeconds(62) && lrc.Lines[2].Text == "第三行", "无毫秒 [mm:ss] 标签应支持");
        Assert(lrc.Lines[3].Time == TimeSpan.FromMilliseconds(65_250), "三位毫秒标签应保留精度");

        var repeated = LyricParserRules.Parse("[00:10.00][01:20.00]副歌");
        Assert(repeated.Lines.Count == 2
            && repeated.Lines[0].Time == TimeSpan.FromSeconds(10)
            && repeated.Lines[1].Time == TimeSpan.FromSeconds(80)
            && repeated.Lines[0].Text == "副歌"
            && repeated.Lines[1].Text == "副歌",
            "同一行多时间戳应展开为多条有序记录");

        var sorted = LyricParserRules.Parse("[00:30.00]后\n[00:10.00]前\n[00:20.00]中");
        Assert(sorted.Lines[0].Text == "前" && sorted.Lines[1].Text == "中" && sorted.Lines[2].Text == "后",
            "乱序歌词应按时间升序排序");

        var yrcInline = LyricParserRules.Parse("[00:05.120](0,500,0)你(500,300,0)好\n[00:07.000](0,400,0)世(400,400,0)界");
        Assert(yrcInline.Format == LyricFormat.Yrc, "带逐字括号时间戳的行应识别为 YRC");
        Assert(yrcInline.Lines.Count == 2
            && yrcInline.Lines[0].Text == "你好"
            && yrcInline.Lines[0].Time == TimeSpan.FromMilliseconds(5120)
            && yrcInline.Lines[1].Text == "世界",
            "YRC 逐字标注应被剥离并保留行时间戳");

        var yrcMillisHeader = LyricParserRules.Parse("[12340,2500](12340,300,0)星(12640,400,0)辰\n[15000,2000](15000,500,0)大海");
        Assert(yrcMillisHeader.Format == LyricFormat.Yrc
            && yrcMillisHeader.Lines.Count == 2
            && yrcMillisHeader.Lines[0].Time == TimeSpan.FromMilliseconds(12_340)
            && yrcMillisHeader.Lines[0].Text == "星辰"
            && yrcMillisHeader.Lines[1].Text == "大海",
            "毫秒头 [start,dur] YRC 格式应正确解析");
    }

    private static void IgnoresBrokenInputAndDetectsPlaceholders()
    {
        Assert(!LyricParserRules.Parse(null).HasLines, "null 应返回空文档");
        Assert(!LyricParserRules.Parse("   \r\n  ").HasLines, "空白输入应返回空文档");
        Assert(!LyricParserRules.Parse("没有时间戳的文本").HasLines, "无时间戳文本应丢弃");
        Assert(!LyricParserRules.Parse("[00:99.00]越界秒数").HasLines, "秒数 >= 60 应丢弃");
        Assert(!LyricParserRules.Parse("[00:10.00]   ").HasLines, "无文本行应丢弃");

        Assert(LyricParserRules.IsPlaceholder(LyricParserRules.Parse("[00:00.00]纯音乐，请欣赏")),
            "单行纯音乐占位提示应判为占位词");
        Assert(LyricParserRules.IsPlaceholder(LyricParserRules.Parse("[00:00.00]暂无歌词")),
            "单行暂无歌词应判为占位词");
        Assert(LyricParserRules.IsPlaceholder(LyricParserRules.Parse("[00:00.00]Instrumental")),
            "单行 Instrumental 应判为占位词");
        Assert(!LyricParserRules.IsPlaceholder(LyricParserRules.Parse("[00:05.00]第一句\n[00:10.00]第二句")),
            "正常多行歌词不应误判为占位词");
    }

    private static void ResolvesActiveLineAndDurationPlausibility()
    {
        var lines = BuildLines(10, 20, 30);
        Assert(LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(5)) < 0, "首行之前应返回 -1");
        Assert(LyricTimelineRules.ResolveText(lines, TimeSpan.FromSeconds(5)) is null, "首行之前文本应为 null");
        Assert(LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(10)) == 0, "命中首行时间应返回 0");
        Assert(LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(15)) == 0, "行间应保持前一行");
        Assert(LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(25)) == 1, "第二行区间应返回 1");
        Assert(LyricTimelineRules.ResolveText(lines, TimeSpan.FromSeconds(99)) == "行3", "超出末行应停在末行");

        Assert(LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(9.5)) < 0, "无偏移时 9.5s 仍在首行前");
        Assert(LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(9.5), -1000) == 0, "负偏移应提前进入首行");
        Assert(LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(33), 2000) == 2, "正偏移应延后歌词");

        Assert(LyricTimelineRules.TimeToNextLine(lines, TimeSpan.FromSeconds(15)) == TimeSpan.FromSeconds(5),
            "距下一行剩余时间应为 5 秒");
        Assert(LyricTimelineRules.TimeToNextLine(lines, TimeSpan.FromSeconds(35)) is null,
            "末行之后应无下一行定时需求");

        Assert(LyricTimelineRules.ClampPosition(TimeSpan.FromSeconds(-5), TimeSpan.FromSeconds(180)) == TimeSpan.Zero,
            "负位置应钳制到 0");
        Assert(LyricTimelineRules.ClampPosition(TimeSpan.FromSeconds(220), TimeSpan.FromSeconds(180)) == TimeSpan.FromSeconds(180),
            "超出曲目总时长的位置应钳制到总时长");

        var songLines = new List<LyricLine>
        {
            new(TimeSpan.FromSeconds(5), "开头"),
            new(TimeSpan.FromSeconds(200), "结尾")
        };
        Assert(LyricTimelineRules.IsPlausibleForDuration(songLines, TimeSpan.FromSeconds(240)), "跨度匹配应放行");
        Assert(!LyricTimelineRules.IsPlausibleForDuration(songLines, TimeSpan.FromSeconds(600)), "覆盖不足一半应拒绝");
        Assert(!LyricTimelineRules.IsPlausibleForDuration(songLines, TimeSpan.FromSeconds(60)), "远超歌曲时长应拒绝");
        Assert(LyricTimelineRules.IsPlausibleForDuration(songLines, TimeSpan.Zero), "未知时长应放行");
    }

    private static void TracksAdaptiveTimelineAndClampsDuration()
    {
        var duration = TimeSpan.FromSeconds(120);
        var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

        // 1. Advancing player (e.g., Chromium / Spotify / Media Player)
        var advancing = new LyricTimelineTracker();
        advancing.Resolve(TimeSpan.FromSeconds(10), duration, now, playing: true, now);
        var pos1 = advancing.Resolve(TimeSpan.FromSeconds(11), duration, now.AddSeconds(1), playing: true, now.AddSeconds(1));
        Assert(advancing.Quality == TimelineQuality.Advancing, "递增上报应判定为 Advancing");
        Assert(Math.Abs(pos1.TotalSeconds - 11d) < 0.01d, "Advancing 时应直接对齐上报位置");
        Assert(advancing.RecommendedOffsetMilliseconds == 0, "Advancing 时间轴不附加静态延迟补偿");

        // Clamped to duration when extrapolated past end
        var clamped = advancing.Resolve(TimeSpan.FromSeconds(11), duration, now.AddSeconds(1), playing: true, now.AddSeconds(300));
        Assert(clamped == duration, "推算进度超出总时长时应钳制到总时长");

        // 2. Static-zero player: advances locally, freezes on pause, resumes without jumping forward
        var staticTracker = new LyricTimelineTracker();
        for (var i = 0; i < 4; i++)
        {
            staticTracker.Resolve(TimeSpan.Zero, duration, now, playing: true, now.AddSeconds(i));
        }
        var posStatic = staticTracker.Resolve(TimeSpan.Zero, duration, now, playing: true, now.AddSeconds(10));
        Assert(staticTracker.Quality == TimelineQuality.Static, "持续上报 0 应判定为 Static");
        Assert(Math.Abs(posStatic.TotalSeconds - 10d) < 0.01d, "Static 模式下应按本地时钟平稳推进");
        Assert(staticTracker.RecommendedOffsetMilliseconds < 0, "Static 模式应带负偏移补偿");

        // Pause at t=10s for 20s, then resume at t=30s -> at t=32s should be 12s (not 32s!)
        var pausedAt10 = staticTracker.Resolve(TimeSpan.Zero, duration, now, playing: false, now.AddSeconds(10));
        var stillPausedAt25 = staticTracker.Resolve(TimeSpan.Zero, duration, now, playing: false, now.AddSeconds(25));
        Assert(Math.Abs(pausedAt10.TotalSeconds - 10d) < 0.01d
            && Math.Abs(stillPausedAt25.TotalSeconds - 10d) < 0.01d,
            "暂停期间进度应冻结在 10 秒");
        staticTracker.Resolve(TimeSpan.Zero, duration, now, playing: true, now.AddSeconds(30));
        var resumedAt32 = staticTracker.Resolve(TimeSpan.Zero, duration, now, playing: true, now.AddSeconds(32));
        Assert(Math.Abs(resumedAt32.TotalSeconds - 12d) < 0.01d,
            $"暂停 20 秒后恢复播放 2 秒应为 12 秒而非跳变，实际 {resumedAt32.TotalSeconds:F2}s");

        staticTracker.Reset();
        Assert(staticTracker.Quality == TimelineQuality.Unknown, "Reset 应清空时间轴质量状态");
    }

    private static void CleansTitlesAndFormatsFallback()
    {
        Assert(LyricTitleRules.CleanTitle("晴天 (Live)") == "晴天", "应清除 (Live)");
        Assert(LyricTitleRules.CleanTitle("成全（伴奏）") == "成全", "应清除全角括号伴奏标注");
        Assert(LyricTitleRules.CleanTitle("晚风【4K】") == "晚风", "应清除画质标注");
        Assert(LyricTitleRules.CleanTitle("晚风 官方MV") == "晚风", "应清除官方MV后缀");
        Assert(LyricTitleRules.CleanTitle("500 Miles") == "500 Miles", "数字歌名不应误删");
        Assert(LyricTitleRules.NormalizeForCompare("ＡＢＣ　１２３") == "abc123", "全角字符与空格应折叠");

        Assert(LyricTitleRules.FormatNowPlayingFallback("周杰伦", "晴天") == "周杰伦 - 晴天",
            "无歌词时应展示 歌手 - 歌名");
        Assert(LyricTitleRules.FormatNowPlayingFallback("", "晴天") == "晴天",
            "缺少歌手时应只展示歌名");
        Assert(LyricTitleRules.FormatNowPlayingFallback("周杰伦", "周杰伦 - 晴天") == "周杰伦 - 晴天",
            "歌名已含歌手前缀时不应重复拼接");
    }

    private static void ParsesLrclibResponsesAndBuildsHttpsUris()
    {
        var getUri = LrclibResponseParser.BuildGetUri("晴天 (Live)", "周杰伦", "叶惠美", TimeSpan.FromSeconds(269));
        Assert(getUri is not null
            && getUri.Scheme == Uri.UriSchemeHttps
            && string.Equals(getUri.Host, "lrclib.net", StringComparison.OrdinalIgnoreCase)
            && getUri.AbsolutePath == "/api/get"
            && getUri.Query.Contains("duration=269", StringComparison.Ordinal),
            "LRCLIB /api/get URI 必须走 HTTPS lrclib.net 并包含时长参数");

        Assert(LrclibResponseParser.BuildGetUri("晴天", "", "", TimeSpan.Zero) is null,
            "缺少歌手时不应构造 /api/get 请求");

        var searchUri = LrclibResponseParser.BuildSearchUri("晴天", "");
        Assert(searchUri is not null
            && searchUri.Scheme == Uri.UriSchemeHttps
            && string.Equals(searchUri.Host, "lrclib.net", StringComparison.OrdinalIgnoreCase)
            && searchUri.AbsolutePath == "/api/search",
            "LRCLIB /api/search URI 必须走 HTTPS lrclib.net");

        // Lone UTF-16 surrogates must never throw UriFormatException, while valid surrogate pairs survive.
        var surrogateGetUri = LrclibResponseParser.BuildGetUri(
            "Song\uD83D",
            "Artist\uDC00\uD83C\uDFB5",
            "Album\uD83D",
            TimeSpan.FromSeconds(120));
        Assert(surrogateGetUri is not null
            && surrogateGetUri.Scheme == Uri.UriSchemeHttps
            && surrogateGetUri.Query.Contains("track_name=Song", StringComparison.Ordinal)
            && surrogateGetUri.Query.Contains("%F0%9F%8E%B5", StringComparison.Ordinal),
            "孤立 UTF-16 代理项应被安全剥离且保留合法 Emoji 代理对");
        var surrogateSearchUri = LrclibResponseParser.BuildSearchUri("Title\uD83D", null);
        Assert(surrogateSearchUri is not null && surrogateSearchUri.Query.Contains("q=Title", StringComparison.Ordinal),
            "搜索 URI 构造应安全处理孤立代理项");

        var singleJson = """
            {
              "id": 1001,
              "trackName": "晴天",
              "artistName": "周杰伦",
              "albumName": "叶惠美",
              "duration": 269.0,
              "instrumental": false,
              "syncedLyrics": "[00:28.50]故事的小黄花\n[03:45.00]刮风这天我试过握着你手"
            }
            """;
        var parsedSingle = LrclibResponseParser.ParseSingleResponse(singleJson, TimeSpan.FromSeconds(269));
        Assert(parsedSingle.HasLines
            && parsedSingle.Lines.Count == 2
            && parsedSingle.Lines[0].Text == "故事的小黄花",
            "LRCLIB 单条响应应解析出同步歌词");

        var instrumentalJson = """
            {
              "trackName": "Canon",
              "artistName": "Pachelbel",
              "instrumental": true,
              "syncedLyrics": "[00:01.00]测试"
            }
            """;
        Assert(!LrclibResponseParser.ParseSingleResponse(instrumentalJson, TimeSpan.FromSeconds(180)).HasLines,
            "instrumental=true 的 LRCLIB 响应应返回空文档");

        var searchJson = """
            [
              {
                "trackName": "晴天 (Live)",
                "artistName": "翻唱歌手",
                "albumName": "演唱会现场",
                "duration": 310.0,
                "instrumental": false,
                "syncedLyrics": "[00:10.00]现场版歌词\n[04:30.00]结尾"
              },
              {
                "trackName": "晴天",
                "artistName": "周杰伦",
                "albumName": "叶惠美",
                "duration": 269.0,
                "instrumental": false,
                "syncedLyrics": "[00:28.50]故事的小黄花\n[03:45.00]刮风这天我试过握着你手"
              }
            ]
            """;
        var parsedSearch = LrclibResponseParser.ParseSearchResponse(
            searchJson, "晴天", "周杰伦", "叶惠美", TimeSpan.FromSeconds(269));
        Assert(parsedSearch.HasLines && parsedSearch.Lines[0].Text == "故事的小黄花",
            "LRCLIB 搜索数组应按歌名/歌手/专辑/时长优选最匹配条目");

        Assert(!LrclibResponseParser.ParseSingleResponse("{broken", TimeSpan.Zero).HasLines,
            "损坏 JSON 应安全返回空文档");
    }

    private static void ValidatesLocalLyricsPathsAndMatchesFiles()
    {
        Assert(LocalLyricsRules.NormalizeDirectoryPath(@"C:\Music\Lyrics\") == @"C:\Music\Lyrics",
            "合法本地盘路径应规范化并去掉尾斜杠");
        Assert(LocalLyricsRules.NormalizeDirectoryPath(@"D:/Lyrics") == @"D:\Lyrics",
            "正斜杠本地盘路径应规范化");
        Assert(LocalLyricsRules.NormalizeDirectoryPath(null) is null, "null 应返回 null");
        Assert(LocalLyricsRules.NormalizeDirectoryPath("   ") is null, "空白应返回 null");
        Assert(LocalLyricsRules.NormalizeDirectoryPath(@"lyrics\local") is null, "相对路径应被拒绝");
        Assert(LocalLyricsRules.NormalizeDirectoryPath(@"C:\Music\..\Windows") is null, "包含 .. 的穿越路径应被拒绝");
        Assert(LocalLyricsRules.NormalizeDirectoryPath(@"\\server\share\lyrics") is null, "UNC 网络共享路径应被拒绝");
        Assert(LocalLyricsRules.NormalizeDirectoryPath(@"\\?\C:\Lyrics") is null, "扩展设备路径应被拒绝");
        Assert(LocalLyricsRules.NormalizeDirectoryPath("C:\\Lyrics\0bad") is null, "含控制字符路径应被拒绝");

        Assert(LocalLyricsRules.IsSafeFileInsideDirectory(@"C:\Lyrics\周杰伦 - 晴天.lrc", @"C:\Lyrics"),
            "目录内 .lrc 文件应判定安全");
        Assert(!LocalLyricsRules.IsSafeFileInsideDirectory(@"C:\Lyrics2\晴天.lrc", @"C:\Lyrics"),
            "前缀混淆目录 C:\\Lyrics2 应被拒绝");
        Assert(!LocalLyricsRules.IsSafeFileInsideDirectory(@"C:\Lyrics\..\evil.lrc", @"C:\Lyrics"),
            "父目录穿越文件应被拒绝");
        Assert(!LocalLyricsRules.IsSafeFileInsideDirectory(@"C:\Lyrics\song.txt", @"C:\Lyrics"),
            "非 .lrc 文件应被拒绝");

        Assert(LocalLyricsRules.IsSafeFileName("晴天.lrc"), "纯 .lrc 文件名合法");
        Assert(!LocalLyricsRules.IsSafeFileName(@"..\晴天.lrc"), "含 .. 的文件名非法");
        Assert(!LocalLyricsRules.IsSafeFileName(@"sub\晴天.lrc"), "含子目录分隔符的文件名非法");
        Assert(!LocalLyricsRules.IsSafeFileName(".lrc"), "空主文件名非法");

        string[] files =
        [
            @"..\逃逸.lrc",
            "other.lrc",
            "晴天.lrc",
            "周杰伦 - 晴天.lrc"
        ];
        Assert(LocalLyricsRules.FindBestMatchFileName("周杰伦", "晴天 (Live)", files) == "周杰伦 - 晴天.lrc",
            "应优先匹配 歌手 - 歌名.lrc（并兼容清洗后的歌名）");

        string[] titleOnlyFiles = ["other.lrc", "晴天.lrc"];
        Assert(LocalLyricsRules.FindBestMatchFileName("周杰伦", "晴天", titleOnlyFiles) == "晴天.lrc",
            "无歌手前缀文件时应回退匹配 歌名.lrc");

        string[] foldedFiles = ["jaychou_sunnyday.lrc"];
        Assert(LocalLyricsRules.FindBestMatchFileName("Jay Chou", "Sunny Day", foldedFiles) == "jaychou_sunnyday.lrc",
            "大小写与分隔符差异应通过归一化匹配命中");

        Assert(LocalLyricsRules.FindBestMatchFileName("周杰伦", "不存在", files) is null,
            "无匹配文件时返回 null");
    }

    private static void EnforcesDefaultOffAndThemeExclusion()
    {
        var fresh = new TopBarState();
        Assert(!fresh.Modules.Lyrics, "TopBarModuleSwitches.Lyrics 必须默认关闭");
        Assert(!fresh.OnlineLyricsEnabled, "TopBarState.OnlineLyricsEnabled 必须默认关闭");
        Assert(fresh.LocalLyricsDirectory is null, "TopBarState.LocalLyricsDirectory 必须默认为空");
        Assert(TopBarRules.EffectiveLyricAlignment(fresh) == TopBarLyricAlignment.Left, "默认歌词对齐应为靠左");

        // Normalize cleans invalid enum & unsafe path
        fresh.LyricAlignment = (TopBarLyricAlignment)99;
        fresh.LocalLyricsDirectory = @"C:\Music\..\Windows";
        TopBarRules.Normalize(fresh);
        Assert(fresh.LyricAlignment is null, "越界对齐枚举值应回退 null");
        Assert(fresh.LocalLyricsDirectory is null, "非法穿越本地歌词目录应在 Normalize 时清空");

        // Theme export must exclude LocalLyricsDirectory AND OnlineLyricsEnabled
        var appState = new AppState();
        appState.TopBar.IsEnabled = true;
        appState.TopBar.Modules.Lyrics = true;
        appState.TopBar.LyricAlignment = TopBarLyricAlignment.Center;
        appState.TopBar.OnlineLyricsEnabled = true;
        appState.TopBar.LocalLyricsDirectory = @"C:\Users\Alice\Music\SecretLyrics";
        appState.Dock.PinnedApps.Clear();

        var package = ThemeRules.Export(appState, "歌词隐私检查主题", new ThemeArea(0, 0, 1920, 1040), new Version(0, 9, 14));
        var json = JsonSerializer.Serialize(package);
        Assert(!json.Contains("SecretLyrics", StringComparison.OrdinalIgnoreCase)
            && !json.Contains(nameof(TopBarState.LocalLyricsDirectory), StringComparison.Ordinal),
            "主题导出绝不能包含 LocalLyricsDirectory 本机路径");
        Assert(!json.Contains(nameof(TopBarState.OnlineLyricsEnabled), StringComparison.Ordinal),
            "主题导出绝不能包含 OnlineLyricsEnabled 联网开关");
        Assert(package.Bindings.TopBarLyricAlignment == TopBarLyricAlignment.Center,
            "纯视觉对齐方式可随主题导出");

        // Theme import must preserve target machine's local lyrics directory and online switch
        var target = new TopBarState
        {
            OnlineLyricsEnabled = false,
            LocalLyricsDirectory = @"D:\MyLocalLrc"
        };
        ThemeRules.ApplyTopBar(package, target);
        Assert(target.Modules.Lyrics, "主题导入可保留纯本地媒体模块开关");
        Assert(target.LyricAlignment == TopBarLyricAlignment.Center, "主题导入应应用对齐样式");
        Assert(!target.OnlineLyricsEnabled, "主题导入绝不能开启目标机的 OnlineLyricsEnabled");
        Assert(target.LocalLyricsDirectory == @"D:\MyLocalLrc", "主题导入绝不能覆盖目标机的 LocalLyricsDirectory");

        // Persistence round-trip keeps Lyrics settings cleanly
        var tempDir = Path.Combine(Path.GetTempPath(), "binglan-lyrics-smtc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new LocalStateStore(tempDir);
            var persisted = store.Load();
            Assert(!persisted.TopBar.Modules.Lyrics && !persisted.TopBar.OnlineLyricsEnabled && persisted.TopBar.LocalLyricsDirectory is null,
                "新建状态文件的媒体/在线歌词开关应默认关闭");

            persisted.TopBar.Modules.Lyrics = true;
            persisted.TopBar.OnlineLyricsEnabled = true;
            persisted.TopBar.LocalLyricsDirectory = @"D:\LyricsStore";
            persisted.TopBar.LyricAlignment = TopBarLyricAlignment.Right;
            store.Save(persisted);

            var reloaded = store.Load();
            Assert(reloaded.TopBar.Modules.Lyrics
                && reloaded.TopBar.OnlineLyricsEnabled
                && reloaded.TopBar.LocalLyricsDirectory == @"D:\LyricsStore"
                && reloaded.TopBar.LyricAlignment == TopBarLyricAlignment.Right,
                "媒体与歌词本机配置应正确持久化往返");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static List<LyricLine> BuildLines(params int[] seconds)
    {
        var lines = new List<LyricLine>(seconds.Length);
        for (var i = 0; i < seconds.Length; i++)
        {
            lines.Add(new LyricLine(TimeSpan.FromSeconds(seconds[i]), $"行{i + 1}"));
        }
        return lines;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
