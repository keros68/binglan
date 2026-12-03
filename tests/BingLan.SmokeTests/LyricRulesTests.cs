using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

internal static class LyricRulesTests
{
    public static void Run()
    {
        ParsesLineTimestamps();
        ParsesRepeatedTimestamps();
        ParsesWordTimedLines();
        IgnoresBrokenAndEmptyInput();
        SortsOutOfOrderLines();
        ResolvesCurrentLine();
        AppliesUserOffset();
        ComputesTimeToNextLine();
        RejectsImplausibleLyrics();
        CleansTrackTitles();
        BuildsSearchQuery();
        FoldsForComparison();
        TracksAdvancingTimeline();
        FallsBackToOwnClockWhenStatic();
        FreezesWhilePaused();
    }

    private static void ParsesLineTimestamps()
    {
        var document = LyricParserRules.Parse("[00:12.00]第一行\n[00:15.50]第二行\n[01:02.25]第三行");
        Assert(document.Format == LyricFormat.Lrc, "普通 LRC 应识别为逐行格式");
        Assert(document.Lines.Count == 3, "三行歌词应解析出三行");
        Assert(document.Lines[0].Time == TimeSpan.FromSeconds(12), "首行时间应为 12 秒");
        Assert(document.Lines[1].Time == TimeSpan.FromSeconds(15.5), "次行时间应为 15.5 秒");
        Assert(document.Lines[2].Text == "第三行", "第三行文本应保留");
        Assert(document.Lines[2].Time == TimeSpan.FromSeconds(62.25), "分钟进位应正确");
    }

    private static void ParsesRepeatedTimestamps()
    {
        var document = LyricParserRules.Parse("[00:10.00][01:20.00]副歌");
        Assert(document.Lines.Count == 2, "同一行多个时间戳应展开成多行");
        Assert(document.Lines[0].Time == TimeSpan.FromSeconds(10), "首个时间戳应保留");
        Assert(document.Lines[1].Time == TimeSpan.FromSeconds(80), "第二个时间戳应保留");
        Assert(document.Lines[0].Text == "副歌" && document.Lines[1].Text == "副歌", "两行文本应相同");
    }

    private static void ParsesWordTimedLines()
    {
        var document = LyricParserRules.Parse("[00:05.120](0,500,0)你(500,300,0)好\n[00:07.000](0,400,0)世(400,400,0)界");
        Assert(document.Format == LyricFormat.Yrc, "带逐字时间的行应识别为 YRC");
        Assert(document.Lines.Count == 2, "两行逐字歌词应解析出两行");
        Assert(document.Lines[0].Text == "你好", "逐字标注应被剥离，只留行文本");
        Assert(document.Lines[1].Text == "世界", "第二行文本应正确");
        Assert(document.Lines[0].Time == TimeSpan.FromMilliseconds(5120), "逐字行时间应保留毫秒");
    }

    private static void IgnoresBrokenAndEmptyInput()
    {
        Assert(!LyricParserRules.Parse(null).HasLines, "空输入应返回空文档");
        Assert(!LyricParserRules.Parse("   \n  ").HasLines, "空白输入应返回空文档");
        Assert(!LyricParserRules.Parse("没有时间戳的纯文本").HasLines, "无时间戳的行应被丢弃");
        Assert(!LyricParserRules.Parse("[00:99.00]越界秒数").HasLines, "秒数越界的行应被丢弃");
        Assert(!LyricParserRules.Parse("[00:10.00]").HasLines, "只有时间戳没有文本的行应被丢弃");
    }

    private static void SortsOutOfOrderLines()
    {
        var document = LyricParserRules.Parse("[00:30.00]后\n[00:10.00]前\n[00:20.00]中");
        Assert(document.Lines[0].Text == "前" && document.Lines[2].Text == "后", "乱序歌词应按时间排序");
    }

    private static void ResolvesCurrentLine()
    {
        var lines = BuildLines(10, 20, 30);
        Assert(LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(5)) < 0, "首行之前应返回 -1");
        Assert(LyricTimelineRules.ResolveText(lines, TimeSpan.FromSeconds(5)) is null, "首行之前没有文本");
        Assert(LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(10)) == 0, "正好落在首行应返回首行");
        Assert(LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(15)) == 0, "两行之间应返回前一行");
        Assert(LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(25)) == 1, "第二行之后应返回第二行");
        Assert(LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(99)) == 2, "超出末行应停在末行");
        Assert(LyricTimelineRules.ResolveText(lines, TimeSpan.FromSeconds(31)) == "行3", "末行文本应正确");
    }

    private static void AppliesUserOffset()
    {
        var lines = BuildLines(10, 20, 30);

        // Positive offset delays the lyric, negative advances it.
        Assert(
            LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(9.5)) < 0,
            "无偏移时 9.5 秒仍在首行之前");
        Assert(
            LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(9.5), -1000) == 0,
            "提前 1 秒的偏移应让 9.5 秒落在首行");
        Assert(
            LyricTimelineRules.ResolveIndex(lines, TimeSpan.FromSeconds(33), 2000) == 2,
            "延后 2 秒的偏移应让 33 秒落到第三行");
    }

    private static void ComputesTimeToNextLine()
    {
        var lines = BuildLines(10, 20, 30);
        var remaining = LyricTimelineRules.TimeToNextLine(lines, TimeSpan.FromSeconds(15));
        Assert(remaining == TimeSpan.FromSeconds(5), "距下一行应剩 5 秒");
        Assert(
            LyricTimelineRules.TimeToNextLine(lines, TimeSpan.FromSeconds(35)) is null,
            "末行之后没有下一行");
    }

    private static void RejectsImplausibleLyrics()
    {
        var lines = new List<LyricLine>
        {
            new(TimeSpan.FromSeconds(5), "开头"),
            new(TimeSpan.FromSeconds(200), "结尾"),
        };

        Assert(
            LyricTimelineRules.IsPlausibleForDuration(lines, TimeSpan.FromSeconds(240)),
            "歌词跨度落在歌曲时长附近应判为合理");
        Assert(
            !LyricTimelineRules.IsPlausibleForDuration(lines, TimeSpan.FromSeconds(600)),
            "歌词只覆盖歌曲前 1/3 应判为不合理（可能拿到别的版本）");
        Assert(
            !LyricTimelineRules.IsPlausibleForDuration(lines, TimeSpan.FromSeconds(60)),
            "歌词远超歌曲时长应判为不合理（可能拿到加长版）");
        Assert(
            LyricTimelineRules.IsPlausibleForDuration(lines, TimeSpan.Zero),
            "没有时长信息时应放行，不做误杀");
    }

    private static void TracksAdvancingTimeline()
    {
        // QQ音乐/Chromium 这类：位置每秒递增，应该直接采信并把偏移设为 0。
        var tracker = new LyricTimelineTracker();
        var now = DateTimeOffset.UtcNow;
        tracker.Resolve(TimeSpan.FromSeconds(10), playing: true, now);
        var position = tracker.Resolve(TimeSpan.FromSeconds(11), playing: true, now.AddSeconds(1));

        Assert(tracker.Quality == TimelineQuality.Advancing, "位置递增应判定为可采信时间轴");
        Assert(Math.Abs(position.TotalSeconds - 11) < 0.01, "可采信时位置应直接取客户端值");
        Assert(tracker.RecommendedOffsetMilliseconds == 0, "可采信的时间轴不应再加补偿");
    }

    private static void FallsBackToOwnClockWhenStatic()
    {
        // 网易云/酷狗这类：位置恒为 0，连续几次不变后应退化成自己的时钟。
        var tracker = new LyricTimelineTracker();
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < 4; index++)
        {
            tracker.Resolve(TimeSpan.Zero, playing: true, now.AddSeconds(index));
        }

        var position = tracker.Resolve(TimeSpan.Zero, playing: true, now.AddSeconds(5));
        Assert(tracker.Quality == TimelineQuality.Static, "位置长期不变应判定为静态时间轴");
        Assert(Math.Abs(position.TotalSeconds - 5) < 0.01, "静态时间轴应按自己的时钟推进");
        Assert(tracker.RecommendedOffsetMilliseconds < 0, "静态时间轴需要负偏移补偿轮询延迟");
    }

    private static void FreezesWhilePaused()
    {
        var tracker = new LyricTimelineTracker();
        var now = DateTimeOffset.UtcNow;
        tracker.Resolve(TimeSpan.FromSeconds(30), playing: true, now);
        tracker.Resolve(TimeSpan.FromSeconds(31), playing: true, now.AddSeconds(1));
        var paused = tracker.Resolve(TimeSpan.FromSeconds(31), playing: false, now.AddSeconds(20));

        Assert(Math.Abs(paused.TotalSeconds - 31) < 0.01, "暂停后位置应冻结在最后一次值");
    }

    private static void CleansTrackTitles()
    {
        Assert(LyricTitleRules.CleanTitle("污点证人 (Live)") == "污点证人", "应去掉 (Live) 标注");
        Assert(LyricTitleRules.CleanTitle("成全（伴奏）") == "成全", "应去掉全角括号里的伴奏标注");
        Assert(LyricTitleRules.CleanTitle("晴天【4K】") == "晴天", "应去掉画质标注");
        Assert(LyricTitleRules.CleanTitle("晚风 官方MV") == "晚风", "应去掉未加括号的官方MV后缀");
        Assert(LyricTitleRules.CleanTitle("Song feat. Somebody") == "Song", "应去掉 feat. 部分");
        Assert(LyricTitleRules.CleanTitle("  多余   空格  ") == "多余 空格", "多余空格应折叠");
        Assert(LyricTitleRules.CleanTitle("晚风") == "晚风", "干净标题不应被改动");
        Assert(LyricTitleRules.CleanTitle(null) == string.Empty, "空标题应返回空串");
        Assert(
            LyricTitleRules.CleanTitle("500 Miles") == "500 Miles",
            "数字标题不应被误判为画质标注");
    }

    private static void BuildsSearchQuery()
    {
        Assert(
            LyricTitleRules.BuildSearchQuery("晚风", "鹿晗") == "晚风 鹿晗",
            "查询应拼接标题与歌手");
        Assert(
            LyricTitleRules.BuildSearchQuery("污点证人 (Live)", "薛之谦") == "污点证人 薛之谦",
            "查询应使用清洗后的标题");
        Assert(
            LyricTitleRules.BuildSearchQuery("鹿晗 - 晚风", "鹿晗") == "鹿晗 - 晚风",
            "标题已含歌手时不重复拼接");
        Assert(
            LyricTitleRules.BuildSearchQuery("", "鹿晗") == "鹿晗",
            "没有标题时只用歌手");
    }

    private static void FoldsForComparison()
    {
        Assert(
            LyricTitleRules.NormalizeForCompare("ＡＢＣ　１２３") == "abc123",
            "全角字母、全角空格与数字应折叠成小写紧凑形式");
        Assert(
            LyricTitleRules.NormalizeForCompare(" Live 版 ") == "live版",
            "比较用形式应去空白并小写");
    }

    private static List<LyricLine> BuildLines(params int[] seconds)
    {
        var lines = new List<LyricLine>(seconds.Length);
        for (var index = 0; index < seconds.Length; index++)
        {
            lines.Add(new LyricLine(TimeSpan.FromSeconds(seconds[index]), $"行{index + 1}"));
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
