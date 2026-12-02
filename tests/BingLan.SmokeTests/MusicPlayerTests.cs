using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;

/// <summary>音乐播放器卡：LRC 解析、播放列表规则、播放模式推进、状态往返与 v77 迁移补卡、状态服务契约。</summary>
internal static class MusicPlayerTests
{
    internal static void RunAll()
    {
        TestLrcParsing();
        TestLrcOffsetAndMetadata();
        TestLrcCurrentLine();
        TestTrackNamingAndAddRules();
        TestRemoveTrackIndexFollows();
        TestPlayModeAdvance();
        TestVolumeClampAndFormat();
        TestStateRoundTrip();
        TestMigrationAddsCard();
        TestPlayerServiceContract();
        TestOnlineTrackWhitelist();
        TestOnlineTrackStateRoundTrip();
        TestAddOnlineTrackDedupe();
        TestOnlineQueueAdvance();
        TestReplaceOnlineTrackPreservesSlot();
        TestPlayHistory();
    }

    private static void TestPlayHistory()
    {
        var widget = MusicService.CreateDefaultWidget();
        var localA = new MusicTrackState { Path = @"C:\M\a.mp3", Title = "A", Artist = "甲" };
        var localB = new MusicTrackState { Path = @"C:\M\b.mp3", Title = "B", Artist = "乙" };
        MusicService.RecordHistory(widget, localA);
        MusicService.RecordHistory(widget, OnlineEntry("netease", "11", "在线一"));
        MusicService.RecordHistory(widget, localB);
        Check(widget.PlayHistory.Count == 3
            && widget.PlayHistory[0].Title == "B"
            && widget.PlayHistory[1].Title == "在线一"
            && widget.PlayHistory[2].Title == "A",
            "历史应最近在前、本地与在线都记");

        MusicService.RecordHistory(widget, OnlineEntry("netease", "11", "在线一"));
        Check(widget.PlayHistory.Count == 3 && widget.PlayHistory[0].Title == "在线一",
            "同一首重播只留一条并顶到最前");

        localB.Title = "改名";
        Check(widget.PlayHistory[1].Title == "B", "历史条目应是克隆、改原件不影响已记条目");

        MusicService.RecordHistory(widget, OnlineEntry("qq", "11", "在线一"));
        Check(widget.PlayHistory.Count == 4, "同 id 不同平台应各记一条");

        MusicService.RecordHistory(widget, new MusicTrackState { Path = @"c:\m\A.mp3", Title = "A2" });
        Check(widget.PlayHistory.Count == 4 && widget.PlayHistory[0].Title == "A2",
            "本地同一路径（大小写不同）应去重顶前");

        var big = MusicService.CreateDefaultWidget();
        for (var i = 0; i < MusicService.HistoryLimit + 5; i++)
        {
            MusicService.RecordHistory(
                big, new MusicTrackState { Path = $@"C:\M\{i}.mp3", Title = $"T{i}" });
        }
        Check(big.PlayHistory.Count == MusicService.HistoryLimit
            && big.PlayHistory[0].Title == $"T{MusicService.HistoryLimit + 4}"
            && big.PlayHistory[^1].Title == "T5",
            "历史应截到上限、丢最旧");

        var state = new AppState();
        state.MusicWidgets.Add(widget);
        var back = JsonSerializer.Deserialize<AppState>(
            JsonSerializer.Serialize(state))!.MusicWidgets[0];
        Check(back.PlayHistory.Count == widget.PlayHistory.Count
            && back.PlayHistory[0].Title == widget.PlayHistory[0].Title
            && back.PlayHistory[1].IsOnline && !back.PlayHistory[^1].IsOnline,
            "历史应随状态往返保留（顺序与在线标记不丢）");
    }

    private static MusicTrackState OnlineEntry(string source, string id, string title) =>
        MusicService.CreateOnlineTrackState(
            new MusicOnlineTrack(id, source, title, "手", "", "", "", 200, ""),
            $"http://127.0.0.1:18765/music/download?id={id}&source={source}&stream=1");

    private static void TestOnlineQueueAdvance()
    {
        // Regression pins for 「顺序播放失效」 and 「跨名单串歌」:
        // point-and-play from a search / discover list must install
        // the WHOLE list as the playlist, REPLACING it — the engine
        // advance chain (NextIndex) only walks the playlist, so a
        // single appended song always advanced to -1 (stop), and any
        // earlier list's songs left in the playlist were reachable by
        // list-loop wrap / shuffle after the owner had moved on.
        var widget = MusicService.CreateDefaultWidget();
        MusicService.AddTracks(widget, [@"C:\M\本地.mp3"]);
        var queue = new[]
        {
            OnlineEntry("netease", "1", "一"),
            OnlineEntry("netease", "2", "二"),
            OnlineEntry("qq", "3", "三"),
            OnlineEntry("netease", "2", "二重复"),
        };
        var start = MusicService.AddOnlineQueue(widget, queue, startOffset: 1);
        Check(start == 1 && widget.Playlist.Count == 3,
            "整队列应去重后整体替换播放列表（旧内容含本地条目一并清掉），起点应落在被点曲目");
        Check(widget.Playlist[0].OnlineId == "1" && widget.Playlist[1].OnlineId == "2"
            && widget.Playlist[2].OnlineId == "3",
            "队列在播放列表中应保持原顺序连续排列");
        widget.CurrentTrackIndex = start;
        Check(MusicService.NextIndex(widget, autoAdvance: true) == 2,
            "顺序模式自动推进应走到队列的下一首（修复前恒为 -1 停住）");
        widget.CurrentTrackIndex = 2;
        Check(MusicService.NextIndex(widget, autoAdvance: true) == -1,
            "顺序模式走到队列末尾自动推进应停（-1）");
        Check(MusicService.PreviousIndex(widget) == 1, "队列内上一首应退回前一首");

        // List-loop wrap must land on THIS list's first song — the
        // owner's live repro: an earlier list's song sat in the
        // playlist and the wrap reached it.
        widget.PlayMode = MusicPlayMode.RepeatAll;
        Check(MusicService.NextIndex(widget, autoAdvance: true) == 0,
            "列表循环在队列末尾应绕回本队列第一首、不得跳出本名单");
        widget.PlayMode = MusicPlayMode.Sequential;

        // Switching lists: playing list B after list A leaves ONLY B
        // in the queue — nothing of A remains reachable by any mode.
        var listB = new[] { OnlineEntry("soda", "7", "七"), OnlineEntry("soda", "8", "八") };
        var startB = MusicService.AddOnlineQueue(widget, listB, startOffset: 0);
        Check(startB == 0 && widget.Playlist.Count == 2
            && widget.Playlist[0].OnlineId == "7" && widget.Playlist[1].OnlineId == "8",
            "从名单 B 点播应整体替换为 B 的快照、名单 A 不留残留");
        widget.PlayMode = MusicPlayMode.RepeatAll;
        widget.CurrentTrackIndex = 1;
        Check(MusicService.NextIndex(widget, autoAdvance: true) == 0,
            "换名单后列表循环末首应绕回新名单第一首");
        widget.PlayMode = MusicPlayMode.Shuffle;
        Check(MusicService.NextIndex(widget, autoAdvance: true, _ => 0) == 0,
            "换名单后随机也只能抽到新名单内的曲目");

        // Re-queueing the same list must not grow or duplicate it.
        var again = MusicService.AddOnlineQueue(widget, listB, startOffset: 0);
        Check(again == 0 && widget.Playlist.Count == 2,
            "重复入列同一队列应整体重排、不增长列表");

        // Shuffle / RepeatOne operate on the same playlist, so they
        // inherit the queue once it is installed.
        widget.PlayMode = MusicPlayMode.RepeatOne;
        widget.CurrentTrackIndex = 1;
        Check(MusicService.NextIndex(widget, autoAdvance: true) == 1, "单曲循环在队列内应停在当前");
        widget.PlayMode = MusicPlayMode.Shuffle;
        Check(MusicService.NextIndex(widget, autoAdvance: true, _ => 0) != 1,
            "随机在队列内不应挑中当前曲目");

        Check(MusicService.AddOnlineQueue(widget, [], 0) == -1
            && MusicService.AddOnlineQueue(widget, queue, 99) == -1
            && widget.Playlist.Count == 2,
            "空队列或越界起点应返回 -1 且不改列表");
    }

    private static void TestReplaceOnlineTrackPreservesSlot()
    {
        var widget = MusicService.CreateDefaultWidget();
        var start = MusicService.AddOnlineQueue(widget,
            [OnlineEntry("netease", "1", "一"), OnlineEntry("netease", "2", "二"), OnlineEntry("netease", "3", "三")],
            startOffset: 1);
        Check(start == 1, "换源前置：队列起点应为第二首");
        var replaced = MusicService.ReplaceOnlineTrack(
            widget, "netease", "2", OnlineEntry("qq", "22", "二"));
        Check(replaced == 1 && widget.Playlist.Count == 3 && widget.Playlist[1].Source == "qq",
            "换源应原位替换失败条目、保住队列位置与长度");
        widget.CurrentTrackIndex = replaced;
        Check(MusicService.NextIndex(widget, autoAdvance: true) == 2,
            "换源后顺序推进应继续走到队列下一首、而不是队尾停住");
        Check(MusicService.ReplaceOnlineTrack(widget, "netease", "missing", OnlineEntry("qq", "9", "九")) == -1
            && widget.Playlist.Count == 3,
            "找不到失败条目时原位替换应返回 -1 且不改列表");
        Check(MusicService.ReplaceOnlineTrack(
                widget, "netease", "1", MusicService.CreateTrack(@"C:\M\本地.mp3")) == -1,
            "本地条目不应被当作换源替换件");
    }

    private static void TestOnlineTrackWhitelist()
    {
        Check(MusicService.IsSupportedAudioFile(
                "http://127.0.0.1:18765/music/download?id=1&source=netease&name=x&stream=1"),
            "在线 stream 地址（http）应被白名单放行");
        Check(MusicService.IsSupportedAudioFile("https://example.com/play?id=2"),
            "在线 stream 地址（https）应被白名单放行");
        Check(MusicService.IsSupportedAudioFile(@"C:\M\a.mp3"), "本地 mp3 仍应通过白名单");
        Check(!MusicService.IsSupportedAudioFile(@"C:\M\a.txt"), "本地 txt 仍应被白名单拦下");
        Check(!MusicService.IsSupportedAudioFile(""), "空路径仍应被拦下");
        Check(!MusicService.IsSupportedAudioFile(null), "null 路径仍应被拦下");
    }

    private static void TestOnlineTrackStateRoundTrip()
    {
        var online = new MusicOnlineTrack("42", "netease", "晴天", "周杰伦", "", "", "", 269, "{\"k\":1}");
        var entry = MusicService.CreateOnlineTrackState(
            online, "http://127.0.0.1:18765/music/download?id=42&source=netease&stream=1");
        Check(entry.IsOnline, "带 Source+OnlineId 的条目应判为在线");
        Check(entry.Title == "晴天" && entry.Artist == "周杰伦", "在线条目应带搜索结果的曲名/歌手");

        var local = MusicService.CreateTrack(@"C:\M\甲 - 一.mp3");
        Check(!local.IsOnline && local.Source == string.Empty && local.OnlineId == string.Empty,
            "本地条目在线字段应为空、判为本地");

        var state = new AppState();
        var widget = MusicService.CreateDefaultWidget();
        widget.Playlist.Add(entry);
        widget.Playlist.Add(local);
        state.MusicWidgets.Add(widget);
        var json = JsonSerializer.Serialize(state);
        var back = JsonSerializer.Deserialize<AppState>(json)!.MusicWidgets[0];
        Check(back.Playlist.Count == 2, "混合列表往返后条数不变");
        var backOnline = back.Playlist[0];
        Check(backOnline.IsOnline
            && backOnline.Source == "netease"
            && backOnline.OnlineId == "42"
            && backOnline.Extra == "{\"k\":1}"
            && backOnline.OnlineDurationSeconds == 269
            && backOnline.Path.StartsWith("http://", StringComparison.Ordinal),
            "在线条目的 Source/OnlineId/Extra/时长/流地址应往返保留");
        Check(!back.Playlist[1].IsOnline, "本地条目往返后仍判为本地");

        var rebuilt = MusicService.ToOnlineTrack(backOnline);
        Check(rebuilt.Id == "42" && rebuilt.Source == "netease" && rebuilt.Name == "晴天"
            && rebuilt.Artist == "周杰伦" && rebuilt.DurationSeconds == 269 && rebuilt.Extra == "{\"k\":1}",
            "在线条目应能还原出跟班调用用的 MusicOnlineTrack");

        // Old state files without the online fields deserialize as local.
        var legacy = JsonSerializer.Deserialize<MusicTrackState>(
            """{"Path":"C:\\M\\a.mp3","Title":"一","Artist":"甲"}""")!;
        Check(!legacy.IsOnline && legacy.OnlineDurationSeconds == 0,
            "缺在线字段的旧条目应按本地条目读入（默认值免迁移）");
    }

    private static void TestAddOnlineTrackDedupe()
    {
        var widget = MusicService.CreateDefaultWidget();
        MusicService.AddTracks(widget, [@"C:\M\本地.mp3"]);
        var first = new MusicOnlineTrack("7", "qq", "歌", "手", "", "", "", 200, "");
        var index1 = MusicService.AddOnlineTrack(widget, MusicService.CreateOnlineTrackState(
            first, "http://127.0.0.1:18765/music/download?id=7&source=qq&stream=1"));
        Check(index1 == 1 && widget.Playlist.Count == 2, "在线条目应追加到本地条目之后");
        var index2 = MusicService.AddOnlineTrack(widget, MusicService.CreateOnlineTrackState(
            first, "http://127.0.0.1:19999/music/download?id=7&source=qq&stream=1"));
        Check(index2 == index1 && widget.Playlist.Count == 2,
            "同源同 id 重复添加应去重并命中原条目");
        Check(widget.Playlist[index2].Path.Contains("19999"),
            "去重命中时应刷新流地址（端口可能已变）");
        var otherSource = new MusicOnlineTrack("7", "netease", "歌", "手", "", "", "", 200, "");
        var index3 = MusicService.AddOnlineTrack(widget, MusicService.CreateOnlineTrackState(
            otherSource, "http://127.0.0.1:18765/music/download?id=7&source=netease&stream=1"));
        Check(index3 == 2 && widget.Playlist.Count == 3, "同 id 不同源应视为另一条目");
        var localEntry = MusicService.CreateTrack(@"C:\M\本地.mp3");
        Check(MusicService.AddOnlineTrack(widget, localEntry) == -1 && widget.Playlist.Count == 3,
            "本地条目走 AddOnlineTrack 应被拒绝且不改列表");
    }

    private static void TestLrcParsing()
    {
        var doc = LrcParser.Parse(
            "[00:12.50]第二行\n[00:05.00]第一行\n不是歌词的一行\n[00:20.000][00:30.00]重复行\n[01:02.5]末行");
        Check(doc.Lines.Count == 5, "LRC 应解析出 5 行（含双时间标签展开）");
        Check(doc.Lines[0].Text == "第一行" && doc.Lines[0].Time == TimeSpan.FromSeconds(5),
            "LRC 行应按时间排序");
        Check(doc.Lines[1].Time == TimeSpan.FromMilliseconds(12500), "LRC 厘秒应换算为 12.5 秒");
        Check(doc.Lines[2].Text == "重复行" && doc.Lines[3].Text == "重复行",
            "一行多时间标签应展开为多行");
        Check(doc.Lines[4].Time == TimeSpan.FromSeconds(62.5), "一位小数应按 0.5 秒换算");
        var empty = LrcParser.Parse(null);
        Check(empty.Lines.Count == 0, "空歌词应得到 0 行");
        var garbage = LrcParser.Parse("[xx:yy]坏标签\n[00:99.99]只有时间没有效行");
        Check(garbage.Lines.Count == 1, "坏标签行应被跳过、合法行保留");
    }

    private static void TestLrcOffsetAndMetadata()
    {
        var doc = LrcParser.Parse("[ti:歌名]\n[ar:歌手]\n[offset:500]\n[00:01.00]甲\n[offset:-2000]\n[00:10.00]乙");
        Check(doc.Title == "歌名" && doc.Artist == "歌手", "LRC 元数据 ti/ar 应被读出");
        // The last offset tag wins in this parser's single-pass model only if
        // it appears before lines are shifted — both tags are collected in
        // order, so the effective offset is the final one (-2000ms).
        Check(doc.Lines[0].Time == TimeSpan.Zero, "偏移后为负的行时间应钳制到 0");
        Check(doc.Lines[1].Time == TimeSpan.FromSeconds(8), "负偏移应整体前移");
    }

    private static void TestLrcCurrentLine()
    {
        var doc = LrcParser.Parse("[00:05.00]一\n[00:10.00]二\n[00:20.00]三");
        Check(LrcParser.FindCurrentLineIndex(doc.Lines, TimeSpan.FromSeconds(3)) == -1,
            "第一行之前当前行应为 -1");
        Check(LrcParser.FindCurrentLineIndex(doc.Lines, TimeSpan.FromSeconds(5)) == 0,
            "恰好到点应命中该行");
        Check(LrcParser.FindCurrentLineIndex(doc.Lines, TimeSpan.FromSeconds(19.9)) == 1,
            "行间应停在上一行");
        Check(LrcParser.FindCurrentLineIndex(doc.Lines, TimeSpan.FromMinutes(5)) == 2,
            "结尾之后应停在最后一行");
        Check(LrcParser.FindCurrentLineIndex([], TimeSpan.FromSeconds(1)) == -1,
            "无歌词时当前行应为 -1");
    }

    private static void TestTrackNamingAndAddRules()
    {
        var named = MusicService.CreateTrack(@"C:\Music\周杰伦 - 晴天.mp3");
        Check(named.Artist == "周杰伦" && named.Title == "晴天", "「歌手 - 歌名」命名应拆出歌手与歌名");
        var plain = MusicService.CreateTrack(@"C:\Music\纯音乐.flac");
        Check(plain.Title == "纯音乐" && plain.Artist == string.Empty, "无分隔符时整名作歌名");

        var widget = MusicService.CreateDefaultWidget();
        var added = MusicService.AddTracks(widget,
            [@"C:\Music\a.mp3", @"C:\Music\b.txt", @"C:\Music\A.MP3", @"C:\Music\c.flac", ""]);
        Check(added == 2, "添加应只收支持格式且去重（大小写不敏感）");
        Check(widget.Playlist.Count == 2 && widget.CurrentTrackIndex == 0,
            "首次添加后当前曲目应指向第一首");
        Check(MusicService.AddTracks(widget, [@"C:\Music\a.mp3"]) == 0, "重复添加应为 0");
    }

    private static void TestRemoveTrackIndexFollows()
    {
        var widget = MusicService.CreateDefaultWidget();
        MusicService.AddTracks(widget, [@"C:\M\1.mp3", @"C:\M\2.mp3", @"C:\M\3.mp3"]);
        widget.CurrentTrackIndex = 2;
        MusicService.RemoveTrackAt(widget, 0);
        Check(widget.CurrentTrackIndex == 1 && widget.Playlist.Count == 2,
            "删当前曲目之前的条目时下标应跟随");
        MusicService.RemoveTrackAt(widget, 1);
        Check(widget.CurrentTrackIndex == 0, "删当前曲目时下标应钳制到有效范围");
        MusicService.RemoveTrackAt(widget, 0);
        Check(widget.CurrentTrackIndex == -1 && widget.Playlist.Count == 0,
            "删空后下标应为 -1");
        MusicService.RemoveTrackAt(widget, 5);
        Check(widget.Playlist.Count == 0, "越界删除应无操作");
    }

    private static void TestPlayModeAdvance()
    {
        var widget = MusicService.CreateDefaultWidget();
        MusicService.AddTracks(widget, [@"C:\M\1.mp3", @"C:\M\2.mp3", @"C:\M\3.mp3"]);
        widget.CurrentTrackIndex = 0;
        Check(MusicService.NextIndex(widget, autoAdvance: true) == 1, "顺序模式应进下一首");
        widget.CurrentTrackIndex = 2;
        Check(MusicService.NextIndex(widget, autoAdvance: true) == -1, "顺序自动播完应停（-1）");
        Check(MusicService.NextIndex(widget, autoAdvance: false) == 0, "顺序手动下一首应绕回第一首");
        Check(MusicService.PreviousIndex(widget) == 1, "上一首应退一首");
        widget.CurrentTrackIndex = 0;
        Check(MusicService.PreviousIndex(widget) == 2, "第一首的上一首应绕到最后一首");

        widget.PlayMode = MusicPlayMode.RepeatAll;
        widget.CurrentTrackIndex = 0;
        Check(MusicService.NextIndex(widget, autoAdvance: true) == 1, "列表循环应进下一首");
        widget.CurrentTrackIndex = 2;
        Check(MusicService.NextIndex(widget, autoAdvance: true) == 0, "列表循环自动播完应绕回第一首");
        Check(MusicService.NextIndex(widget, autoAdvance: false) == 0, "列表循环手动下一首也应绕回第一首");
        var singleLoop = MusicService.CreateDefaultWidget();
        MusicService.AddTracks(singleLoop, [@"C:\M\only.mp3"]);
        singleLoop.PlayMode = MusicPlayMode.RepeatAll;
        Check(MusicService.NextIndex(singleLoop, autoAdvance: true) == 0,
            "只有一首时列表循环应停在当前");

        widget.PlayMode = MusicPlayMode.RepeatOne;
        widget.CurrentTrackIndex = 1;
        Check(MusicService.NextIndex(widget, autoAdvance: true) == 1, "单曲循环应停在当前");

        widget.PlayMode = MusicPlayMode.Shuffle;
        // Picker returns 0 → picks index 0 unless current is 0, then shifts to 1.
        Check(MusicService.NextIndex(widget, autoAdvance: true, _ => 0) == 0,
            "随机应能挑到当前之外的曲目");
        widget.CurrentTrackIndex = 0;
        Check(MusicService.NextIndex(widget, autoAdvance: true, _ => 0) == 1,
            "随机不应挑中当前曲目");
        var single = MusicService.CreateDefaultWidget();
        MusicService.AddTracks(single, [@"C:\M\only.mp3"]);
        single.PlayMode = MusicPlayMode.Shuffle;
        Check(MusicService.NextIndex(single, autoAdvance: true, _ => 0) == 0,
            "只有一首时随机应停在当前");

        Check(MusicService.NextMode(MusicPlayMode.Sequential) == MusicPlayMode.RepeatAll
            && MusicService.NextMode(MusicPlayMode.RepeatAll) == MusicPlayMode.RepeatOne
            && MusicService.NextMode(MusicPlayMode.RepeatOne) == MusicPlayMode.Shuffle
            && MusicService.NextMode(MusicPlayMode.Shuffle) == MusicPlayMode.Sequential,
            "模式按钮应顺序→列表→单曲→随机循环");
        Check(MusicService.PlayModeLabel(MusicPlayMode.Sequential) == "顺序播放"
            && MusicService.PlayModeLabel(MusicPlayMode.RepeatAll) == "列表循环"
            && MusicService.PlayModeLabel(MusicPlayMode.RepeatOne) == "单曲循环"
            && MusicService.PlayModeLabel(MusicPlayMode.Shuffle) == "随机播放",
            "四种模式标签应齐全");
        var empty = MusicService.CreateDefaultWidget();
        Check(MusicService.NextIndex(empty, autoAdvance: false) == -1
            && MusicService.PreviousIndex(empty) == -1, "空列表推进应为 -1");
    }

    private static void TestVolumeClampAndFormat()
    {
        Check(MusicService.ClampVolume(-0.5) == 0 && MusicService.ClampVolume(1.5) == 1,
            "音量应钳制到 0–1");
        Check(MusicService.ClampVolume(double.NaN) == MusicService.DefaultVolume,
            "NaN 音量应回落默认");
        var widget = MusicService.CreateDefaultWidget();
        widget.Volume = 2;
        Check(widget.Volume == 1, "状态写入音量应钳制");
        Check(MusicService.FormatTime(TimeSpan.FromSeconds(65)) == "1:05", "时间格式应为 m:ss");
        Check(MusicService.FormatTime(TimeSpan.FromSeconds(600)) == "10:00", "十分钟格式应正确");
    }

    private static void TestStateRoundTrip()
    {
        var state = new AppState();
        var widget = MusicService.CreateDefaultWidget();
        MusicService.AddTracks(widget, [@"C:\M\甲 - 一.mp3", @"C:\M\二.wav"]);
        widget.CurrentTrackIndex = 1;
        widget.Volume = 0.35;
        widget.PlayMode = MusicPlayMode.Shuffle;
        widget.DefaultMusicFolder = @"C:\M";
        widget.LyricsEnabled = false;
        widget.AutoHideMinutes = 60;
        state.MusicWidgets.Add(widget);

        var json = JsonSerializer.Serialize(state);
        var parsed = JsonSerializer.Deserialize<AppState>(json)!;
        var back = parsed.MusicWidgets[0];
        Check(back.Playlist.Count == 2 && back.Playlist[0].Artist == "甲" && back.Playlist[0].Title == "一",
            "播放列表（路径/歌名/歌手）应往返保留");
        Check(back.CurrentTrackIndex == 1 && back.PlayMode == MusicPlayMode.Shuffle,
            "当前下标与播放模式应往返保留");
        Check(Math.Abs(back.Volume - 0.35) < 0.0001, "音量应往返保留");
        Check(back.DefaultMusicFolder == @"C:\M" && !back.LyricsEnabled && back.AutoHideMinutes == 60,
            "默认文件夹、歌词开关、自动隐藏应往返保留");
        Check(parsed.SchemaVersion == AppState.CurrentSchemaVersion, "往返后 Schema 应为当前版本");
    }

    private static void TestMigrationAddsCard()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-music-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var store = new LocalStateStore(temp);
            File.WriteAllText(
                store.StatePath,
                """
                {
                  "SchemaVersion": 76,
                  "TodoWidgets": []
                }
                """);
            var state = store.Load();
            Check(state.SchemaVersion == AppState.CurrentSchemaVersion,
                "v76 状态加载后应推进到当前版本");
            Check(AppState.CurrentSchemaVersion == 77, "音乐 PR Schema 应为 77（上游 76＋音乐迁移步）");
            Check(state.MusicWidgets.Count == 1, "v76 升上来应补一张音乐卡");
            Check(state.MusicWidgets[0].Playlist.Count == 0
                && state.MusicWidgets[0].PlayMode == MusicPlayMode.Sequential,
                "补的音乐卡应为空列表、顺序模式");
            var again = store.Load();
            Check(again.MusicWidgets.Count == 1, "再次加载不应重复补卡（迁移幂等）");
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    private static void TestPlayerServiceContract()
    {
        var service = new MusicPlayerService();
        Check(!service.Snapshot.HasTrack && !service.Snapshot.IsPlaying,
            "初始快照应为无曲目、未播放");
        MusicPlaybackSnapshot? observed = null;
        service.PlaybackStateChanged += snapshot => observed = snapshot;
        service.Publish(new MusicPlaybackSnapshot(
            @"C:\M\a.mp3", "歌", "手", TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(10), true, true));
        Check(service.Snapshot.Title == "歌" && service.Snapshot.IsPlaying,
            "发布后快照应可读出当前曲目与播放状态");
        Check(observed is not null && observed.Position == TimeSpan.FromSeconds(10),
            "状态变更事件应带上新快照");
        service.Publish(service.Snapshot);
        Check(observed!.Position == TimeSpan.FromSeconds(10), "相同快照不应重复发布");

        var requested = 0;
        service.PlayPauseRequested += () => requested++;
        service.NextRequested += () => requested += 10;
        service.PreviousRequested += () => requested += 100;
        service.RequestPlayPause();
        service.RequestNext();
        service.RequestPrevious();
        Check(requested == 111, "灵动岛侧控制请求应分别触发三个事件");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
