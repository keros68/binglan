using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.SmokeTests;

/// <summary>
/// 钉子用例（2026-12-02 晚主人令第八、九条）：
/// 第八条根因——《青花瓷》点的是酷狗行（kugou/37A8F5…），原平台播不了、
/// 看守换源酷我（kuwo/324244）实播后，历史记录把替身来源当成本曲来源
/// 落盘，渲染随之走偏（主人真机所见黄色文件夹样兜底）。钉子分三组：
/// ①记录链：带 PlayOrigin 的替身条目经 RecordHistory 后，历史里落的
///   是原条目身份（kugou＋其平台 ID），不是替身（kuwo）、更不是本地；
///   无 PlayOrigin 的普通在线/本地条目记录行为与从前一致。
/// ②存量回填（MusicService.RepairHistoryOrigins）：与真机存量同形态的
///   坏条目（kuwo/324244）＋同曲酷狗原条目在播放列表中 → 回填为酷狗
///   整组身份；多义候选、无凭据、本地真条目一律不动；来源字段全丢
///   但 Path 仍是跟班流地址的条目凭 URL 里的 source/id 认回。
/// ③接线与第九条（源码文本断言，沿用 MusicSourceIconTests 手法）：
///   Schema 77 迁移与无条件 Normalize 双挂回填；点播链与看守链两处
///   替身产生点都挂 PlayOrigin；正在播放区有来源图标控件且由
///   RefreshFace 同链刷新（RefreshNowPlayingSourceIcon）。
/// ④final5 三修（2026-12-02 晚主人令第八条收尾＋单一事实源升格）：
///   归属优先——复刻 final4 现场序列（酷狗行点播→酷我替身实播→
///   RecordHistory→Normalize），断言历史条目仍为酷狗原行身份、
///   未被打上 OriginRepaired、图标解析落酷狗官标；候选池收紧——
///   唯一候选只存在于当前播放队列（临时队列）时不得回填（QQ 误认
///   形态）；《青花瓷》定向修复——kuwo/324244 与 qq/0007LIOE 两形态
///   凭日志证据认回 kugou/37A8F5…、同名异歌手/异 id 一律不动；
///   单一事实源——MusicSourceIcons 解析入口全局唯一（仅音乐窗口
///   调用）、窗口层归属解析三处共用 AttributedEntry（正在播放图标/
///   历史行/歌手兜底行）。
/// ⑤final7 直通门控（第八条二阶收尾）：通用回填只处理身份丢失/
///   自相矛盾的条目，身份完整自洽的直通点播记录一律跳过——样本
///   历史预置同曲酷狗兄弟时，真 QQ 行与真酷我行（kuwo/324244 强
///   形态）点播《青花瓷》记史后跑 Normalize 仍保持原来源、不合并；
///   原合法回填场景改为源丢失/本地兜底形态条目＋持久名单唯一兄弟。
/// </summary>
internal static class MusicHistorySourceTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("MusicHistorySource check failed: " + message);
        }
    }

    private const string KugouQingHuaCiId = "37A8F50A9EC3B267C3CC6BEC633D9C4A";

    private static MusicTrackState KugouQingHuaCi() => new()
    {
        Path = "http://127.0.0.1:18765/music/download?id=" + KugouQingHuaCiId
            + "&source=kugou&name=%E9%9D%92%E8%8A%B1%E7%93%B7&artist=%E5%91%A8%E6%9D%B0%E4%BC%A6&stream=1",
        Title = "青花瓷",
        Artist = "周杰伦",
        Source = "kugou",
        OnlineId = KugouQingHuaCiId,
        Extra = "{\"album_audio_id\":\"32218352\",\"file_hash\":\"" + KugouQingHuaCiId + "\"}",
        OnlineDurationSeconds = 239
    };

    private static MusicTrackState KuwoQingHuaCiSubstitute() => new()
    {
        Path = "http://127.0.0.1:18765/music/download?id=324244&source=kuwo"
            + "&name=%E9%9D%92%E8%8A%B1%E7%93%B7&artist=%E5%91%A8%E6%9D%B0%E4%BC%A6&extra=%7B%22rid%22%3A%22324244%22%7D&stream=1",
        Title = "青花瓷",
        Artist = "周杰伦",
        Source = "kuwo",
        OnlineId = "324244",
        Extra = "{\"rid\":\"324244\"}",
        OnlineDurationSeconds = 239
    };

    private static MusicTrackState SodaBulaGe() => new()
    {
        Path = "http://127.0.0.1:18765/music/download?id=6696534426169378817&source=soda&stream=1",
        Title = "布拉格广场",
        Artist = "蔡依林 / 周杰伦",
        Source = "soda",
        OnlineId = "6696534426169378817",
        Extra = "{\"track_id\":\"6696534426169378817\"}",
        OnlineDurationSeconds = 294
    };

    public static void RunAll()
    {
        TestRecordAttributesToOrigin();
        TestRepairBackfillsSubstitute();
        TestRepairLeavesAmbiguousAndLocalAlone();
        TestRepairRestoresFromStreamUrl();
        TestAttributionPrecedenceFinal4Sequence();
        TestRepairIgnoresTransientQueue();
        TestTargetedQingHuaCiRepair();
        TestTargetedRepairGateLeavesFreshPlaysAlone();
        TestGenericRepairLeavesFreshDirectPlaysAlone();
        TestWiringAndNowPlayingIcon();
    }

    private static MusicTrackState KuwoDaoXiangSubstitute() => new()
    {
        Path = "http://127.0.0.1:18765/music/download?id=111111&source=kuwo&stream=1",
        Title = "稻香",
        Artist = "周杰伦",
        Source = "kuwo",
        OnlineId = "111111",
        Extra = "{\"rid\":\"111111\"}",
        OnlineDurationSeconds = 223
    };

    private static MusicTrackState KugouDaoXiang() => new()
    {
        Path = "http://127.0.0.1:18765/music/download?id=222222&source=kugou&stream=1",
        Title = "稻香",
        Artist = "周杰伦",
        Source = "kugou",
        OnlineId = "222222",
        Extra = "{\"file_hash\":\"222222\"}",
        OnlineDurationSeconds = 223
    };

    // ① 记录链：替身实播记原条目；普通条目行为不变。
    private static void TestRecordAttributesToOrigin()
    {
        var widget = new MusicWidgetState();
        var substitute = KuwoQingHuaCiSubstitute();
        substitute.PlayOrigin = KugouQingHuaCi();
        MusicService.RecordHistory(widget, substitute);
        Check(widget.PlayHistory.Count == 1, "替身实播应记一条历史");
        var recorded = widget.PlayHistory[0];
        Check(recorded.Source == "kugou" && recorded.OnlineId == KugouQingHuaCiId,
            "历史必须落点选原条目的来源与平台 ID（kugou），不是替身（kuwo）");
        Check(recorded.IsOnline && recorded.Source != MusicOnlineRules.LocalSource,
            "在线曲目的历史条目不得落成本地/兜底身份");
        Check(recorded.PlayOrigin is null, "落盘的历史条目不再嵌套 PlayOrigin");
        Check(recorded.OriginAttributed, "按 PlayOrigin 归属记下的条目必须带归属标记（回填不得再改写）");

        // 重播替身、再播原条目本身：始终同一条、顶置。
        MusicService.RecordHistory(widget, substitute);
        MusicService.RecordHistory(widget, KugouQingHuaCi());
        Check(widget.PlayHistory.Count == 1 && widget.PlayHistory[0].Source == "kugou",
            "替身与原条目应按同一身份去重");

        // 无 PlayOrigin 的在线条目：照旧记自身来源（汽水《布拉格广场》）。
        var plain = new MusicWidgetState();
        MusicService.RecordHistory(plain, SodaBulaGe());
        Check(plain.PlayHistory[0].Source == "soda"
            && plain.PlayHistory[0].OnlineId == "6696534426169378817",
            "未换源的在线条目按自身来源记录");
        Check(!plain.PlayHistory[0].OriginAttributed, "未换源的普通记录不带归属标记");

        // 本地条目：照旧记本地（Source 空），不被误改成在线。
        var localWidget = new MusicWidgetState();
        MusicService.RecordHistory(localWidget, new MusicTrackState
        {
            Path = @"C:\Music\周杰伦 - 青花瓷.mp3",
            Title = "青花瓷",
            Artist = "周杰伦"
        });
        Check(!localWidget.PlayHistory[0].IsOnline
            && localWidget.PlayHistory[0].Source == string.Empty,
            "本地真条目的历史记录保持本地身份");
    }

    // ② 通用存量回填（final5 候选池收紧＋final7 直通门控后）：凭据
    // 只许来自持久名单（PlayHistory 自身）——同曲原条目曾真实入史
    // （主人播过原行）才算凭据；且被修条目必须是「身份丢失形态」
    // （源字段丢失、只剩平台 id 与替身流地址；或来源落成 local 兜底）。
    // 身份完整的替身形态条目与直通点播无从区分，final7 起一律不碰
    // （见 TestGenericRepairLeavesFreshDirectPlaysAlone）。用《稻香》
    // 走通用路径（《青花瓷》由定向修复专管，见
    // TestTargetedQingHuaCiRepair）。
    private static MusicTrackState LostDaoXiang(string source) => new()
    {
        Path = KuwoDaoXiangSubstitute().Path,
        Title = "稻香",
        Artist = "周杰伦",
        Source = source,
        OnlineId = "111111",
        Extra = "{\"rid\":\"111111\"}",
        OnlineDurationSeconds = 223
    };

    private static void TestRepairBackfillsSubstitute()
    {
        // 源字段丢失形态：Source 空、只剩替身的 id 与流地址。
        var widget = new MusicWidgetState();
        widget.PlayHistory.Add(LostDaoXiang(string.Empty));
        widget.PlayHistory.Add(SodaBulaGe());
        widget.PlayHistory.Add(KugouDaoXiang());

        var repaired = MusicService.RepairHistoryOrigins(widget);
        Check(repaired == 1, $"存量回填应只修《稻香》丢失条目一条，实际 {repaired}");
        var fixedEntry = widget.PlayHistory[0];
        Check(fixedEntry.Title == "稻香"
            && fixedEntry.Source == "kugou"
            && fixedEntry.OnlineId == "222222",
            "丢失条目应凭历史中同曲原条目携带的平台 ID 回填为酷狗整组身份");
        Check(fixedEntry.Extra.Contains("222222", StringComparison.Ordinal),
            "回填应连 Extra 一并换成酷狗条目的");
        Check(widget.PlayHistory[1].Source == "soda",
            "来源本就正确的《布拉格广场》（汽水）不得被回填误伤");
        Check(MusicService.RepairHistoryOrigins(widget) == 0, "回填必须幂等");

        // 本地兜底形态：Source 落成 local、在线 id 与流地址仍在。
        var fallback = new MusicWidgetState();
        fallback.PlayHistory.Add(LostDaoXiang("local"));
        fallback.PlayHistory.Add(KugouDaoXiang());
        Check(MusicService.RepairHistoryOrigins(fallback) == 1
            && fallback.PlayHistory[0].Source == "kugou"
            && fallback.PlayHistory[0].OnlineId == "222222",
            "落成 local 兜底的丢失条目应凭唯一兄弟回填为酷狗整组身份");
    }

    // ②′ 多义/无凭据/本地真条目：兄弟回填不动（凭据均置于历史持久
    // 名单内）。多义时只许退回条目自身流地址的身份（硬凭据），不许
    // 翻成任一兄弟候选。
    private static void TestRepairLeavesAmbiguousAndLocalAlone()
    {
        // 多义：丢失形态条目＋历史里同曲另有酷狗、网易云两个候选 →
        // 不猜兄弟；条目按自身流地址认回 kuwo/111111（其原替身身份），
        // 绝不翻成酷狗或网易云。
        var ambiguous = new MusicWidgetState();
        ambiguous.PlayHistory.Add(LostDaoXiang(string.Empty));
        ambiguous.PlayHistory.Add(KugouDaoXiang());
        ambiguous.PlayHistory.Add(new MusicTrackState
        {
            Path = "http://127.0.0.1:18765/music/download?id=347230&source=netease&stream=1",
            Title = "稻香",
            Artist = "周杰伦",
            Source = "netease",
            OnlineId = "347230",
            Extra = "{}",
            OnlineDurationSeconds = 223
        });
        MusicService.RepairHistoryOrigins(ambiguous);
        Check(ambiguous.PlayHistory[0].Source == "kuwo"
            && ambiguous.PlayHistory[0].OnlineId == "111111",
            "多义候选时不得凭兄弟回填，只能认回条目自身流地址身份");

        // 无凭据：历史里只有替身自己（身份完整）→ 不动。
        var noEvidence = new MusicWidgetState();
        noEvidence.PlayHistory.Add(KuwoDaoXiangSubstitute());
        Check(MusicService.RepairHistoryOrigins(noEvidence) == 0
            && noEvidence.PlayHistory[0].Source == "kuwo",
            "没有同曲原条目凭据时不得回填");

        // 无凭据·丢失残缺：只剩一个 id、无流地址、无兄弟 → 不动。
        var lostNoEvidence = new MusicWidgetState();
        lostNoEvidence.PlayHistory.Add(new MusicTrackState
        {
            Path = string.Empty,
            Title = "稻香",
            Artist = "周杰伦",
            Source = string.Empty,
            OnlineId = "999999",
            Extra = "{}"
        });
        Check(MusicService.RepairHistoryOrigins(lostNoEvidence) == 0
            && lostNoEvidence.PlayHistory[0].Source == string.Empty,
            "丢失条目既无兄弟又无自身流地址凭据时不得回填");

        // 本地真条目：即使历史里有同曲在线条目，也不得被改成在线。
        var localWidget = new MusicWidgetState();
        localWidget.PlayHistory.Add(new MusicTrackState
        {
            Path = @"C:\Music\周杰伦 - 青花瓷.mp3",
            Title = "青花瓷",
            Artist = "周杰伦"
        });
        localWidget.PlayHistory.Add(KugouQingHuaCi());
        Check(MusicService.RepairHistoryOrigins(localWidget) == 0
            && !localWidget.PlayHistory[0].IsOnline,
            "本地真条目不得被回填误伤为在线");
    }

    // ④a 归属优先（final5 一修）：复刻 final4 现场序列——点播酷狗
    // 《青花瓷 (Single Version)》→ inspect 不过、酷我替身实播 →
    // RecordHistory 按归属记 → 跑 Normalize（RepairHistoryOrigins，
    // 队列里还坐着替身槽位与 QQ 搜索行）→ 断言历史条目仍是酷狗
    // 原行身份、未被打上 OriginRepaired、图标解析落酷狗官标。
    // （final7：残留替身旧条目身份完整、按直通口径并存不收敛，
    // 见方法内注。）
    private static void TestAttributionPrecedenceFinal4Sequence()
    {
        const string kugouSingleId = "D89EFC4F9EC3B267C3CC6BEC633D9C4A";
        var kugouSingle = new MusicTrackState
        {
            Path = "http://127.0.0.1:18765/music/download?id=" + kugouSingleId + "&source=kugou&stream=1",
            Title = "青花瓷 (Single Version)",
            Artist = "周杰伦",
            Source = "kugou",
            OnlineId = kugouSingleId,
            Extra = "{\"file_hash\":\"" + kugouSingleId + "\"}",
            OnlineDurationSeconds = 240
        };
        var substituteSlot = new MusicTrackState
        {
            Path = "http://127.0.0.1:18765/music/download?id=250384096&source=kuwo&stream=1",
            Title = "青花瓷 (Single Version)",
            Artist = "周杰伦",
            Source = "kuwo",
            OnlineId = "250384096",
            Extra = "{\"rid\":\"250384096\"}",
            OnlineDurationSeconds = 240,
            PlayOrigin = kugouSingle
        };
        var widget = new MusicWidgetState();
        widget.Playlist.Add(substituteSlot);
        // final4 现场：当时搜索队列里还有一条 QQ 的同名行（无后缀版）。
        widget.Playlist.Add(new MusicTrackState
        {
            Path = "http://127.0.0.1:18765/music/download?id=0007LIOE0B9ER7&source=qq&stream=1",
            Title = "青花瓷",
            Artist = "周杰伦",
            Source = "qq",
            OnlineId = "0007LIOE0B9ER7",
            Extra = "{}",
            OnlineDurationSeconds = 239
        });
        // 历史里残留一条修复前形态的同曲替身记录（无归属证据）。
        widget.PlayHistory.Add(new MusicTrackState
        {
            Path = substituteSlot.Path,
            Title = substituteSlot.Title,
            Artist = substituteSlot.Artist,
            Source = "kuwo",
            OnlineId = "250384096",
            Extra = "{\"rid\":\"250384096\"}",
            OnlineDurationSeconds = 240
        });

        MusicService.RecordHistory(widget, substituteSlot);
        var recorded = widget.PlayHistory[0];
        Check(recorded.Source == "kugou" && recorded.OnlineId == kugouSingleId
            && recorded.OriginAttributed,
            "归属记录应落酷狗原行身份并带归属标记");

        MusicService.RepairHistoryOrigins(widget);
        Check(recorded.Source == "kugou" && recorded.OnlineId == kugouSingleId,
            "Normalize 不得把归属记录改写成替身来源（final4 翻案点）");
        Check(!recorded.OriginRepaired,
            "归属记录不得被打上指向替身的 OriginRepaired");
        // final7 口径变更（直通门控）：残留替身旧条目的身份字段完整
        // 自洽（kuwo/250384096＋自身流地址），与一条真从酷我行点播的
        // 记录在落盘字段上无从区分——通用回填一律跳过、不再自动收敛
        // 合一，两条并存、各显各源（与「同曲异源先后点播各记一条」
        // 口径一致）。final5 时此格断言的是自动收敛，现按 final7
        // 钉死口径改判：归属记录本身不翻回，才是本钉子的核心。
        Check(widget.PlayHistory.Count == 2
            && ReferenceEquals(widget.PlayHistory[0], recorded)
            && widget.PlayHistory[1].Source == "kuwo"
            && widget.PlayHistory[1].OnlineId == "250384096"
            && !widget.PlayHistory[1].OriginRepaired,
            "身份完整的残留替身旧条目按直通口径跳过、与归属记录并存不翻");
        Check(MusicService.RepairHistoryOrigins(widget) == 0
            && recorded.Source == "kugou",
            "重复存盘周期不得振荡、不得再翻回");

        // 图标解析：记录的 Source 即行类喂给 MusicSourceIcons 的唯一
        // 键——kugou 必须落官方品牌图（资源真实存在、同套解析）。
        var root = FindRepoRoot();
        Check(File.Exists(Path.Combine(root, "src", "BingLan.App", "Assets", "MusicSources", "kugou.png")),
            "酷狗官标资源必须存在（归属记录的图标解析落点）");
        var icons = File.ReadAllText(Path.Combine(
            root, "src", "BingLan.App", "Windows", "MusicSourceIcons.cs"));
        Check(icons.Contains("\"kugou\"", StringComparison.Ordinal),
            "MusicSourceIcons 必须含 kugou 官标映射");
    }

    // ④b 候选池收紧（final5 二修）：唯一候选只存在于当前播放队列
    // （临时队列/搜索结果）时——哪怕候选是酷狗原行、哪怕是 QQ 行——
    // 一律不作回填凭据、不误认（final4 的 QQ 误认形态）。final7 起
    // 被测条目用「身份丢失形态」：它确属通用回填的适用对象，若候选
    // 池仍含队列就会被翻成队列候选——实测只能认回自身流地址的
    // kuwo/111111，证明队列候选未被采用。
    private static void TestRepairIgnoresTransientQueue()
    {
        var onlyQueueKugou = new MusicWidgetState();
        onlyQueueKugou.PlayHistory.Add(LostDaoXiang(string.Empty));
        onlyQueueKugou.Playlist.Add(KugouDaoXiang());
        MusicService.RepairHistoryOrigins(onlyQueueKugou);
        Check(onlyQueueKugou.PlayHistory[0].Source == "kuwo"
            && onlyQueueKugou.PlayHistory[0].OnlineId == "111111",
            "唯一候选只在当前队列时不得凭它回填（队列是临时名单、不是凭据）");

        var onlyQueueQq = new MusicWidgetState();
        onlyQueueQq.PlayHistory.Add(LostDaoXiang(string.Empty));
        onlyQueueQq.Playlist.Add(new MusicTrackState
        {
            Path = "http://127.0.0.1:18765/music/download?id=0007LIOE0B9ER7&source=qq&stream=1",
            Title = "稻香",
            Artist = "周杰伦",
            Source = "qq",
            OnlineId = "0007LIOE0B9ER7",
            Extra = "{}",
            OnlineDurationSeconds = 223
        });
        MusicService.RepairHistoryOrigins(onlyQueueQq);
        Check(onlyQueueQq.PlayHistory[0].Source == "kuwo"
            && onlyQueueQq.PlayHistory[0].OnlineId == "111111",
            "队列里的 QQ 行不得成为回填凭据（final4 误认形态）");
    }

    // ④c 《青花瓷》定向修复（final5 三修）：凭 music-play.log 证据
    // （主人点选酷狗原行 kugou/37A8F5…）一次性认回。两度错记形态
    // （kuwo/324244、qq/0007LIOE0B9ER7）都修；真机现行条目已被
    // final4 打上 OriginRepaired=true，定向修复必须照样生效；
    // 同名异歌手、同名同歌手但 id 不符，一律不动。
    private static void TestTargetedQingHuaCiRepair()
    {
        var kuwoForm = new MusicWidgetState();
        var badKuwo = KuwoQingHuaCiSubstitute();
        badKuwo.OriginRepaired = true; // final4 已给真机条目打过此标记
        kuwoForm.PlayHistory.Add(badKuwo);
        kuwoForm.PlayHistory.Add(SodaBulaGe());
        Check(MusicService.RepairHistoryOrigins(kuwoForm) == 1,
            "kuwo/324244 形态应被定向修复一条");
        Check(badKuwo.Source == "kugou" && badKuwo.OnlineId == KugouQingHuaCiId
            && badKuwo.OriginRepaired,
            "定向修复应整组改记 kugou/37A8F5… 并保留一次性标记");
        Check(badKuwo.Path.Contains("source=kugou", StringComparison.Ordinal)
            && badKuwo.Path.Contains("id=" + KugouQingHuaCiId, StringComparison.Ordinal),
            "定向修复应把流地址一并改回酷狗身份");
        Check(kuwoForm.PlayHistory[1].Source == "soda", "《布拉格广场》不得被定向修复误伤");
        Check(MusicService.RepairHistoryOrigins(kuwoForm) == 0, "定向修复必须一次性、幂等不振荡");

        var qqForm = new MusicWidgetState();
        var badQq = new MusicTrackState
        {
            Path = "http://127.0.0.1:18765/music/download?id=0007LIOE0B9ER7&source=qq&stream=1",
            Title = "青花瓷",
            Artist = "周杰伦",
            Source = "qq",
            OnlineId = "0007LIOE0B9ER7",
            Extra = "{}",
            OnlineDurationSeconds = 239,
            OriginRepaired = true
        };
        qqForm.PlayHistory.Add(badQq);
        Check(MusicService.RepairHistoryOrigins(qqForm) == 1
            && badQq.Source == "kugou" && badQq.OnlineId == KugouQingHuaCiId,
            "qq/0007LIOE 形态应被定向修复认回酷狗");

        var otherArtist = new MusicWidgetState();
        otherArtist.PlayHistory.Add(new MusicTrackState
        {
            Path = "http://127.0.0.1:18765/music/download?id=324244&source=kuwo&stream=1",
            Title = "青花瓷",
            Artist = "许嵩",
            Source = "kuwo",
            OnlineId = "324244",
            Extra = "{\"rid\":\"324244\"}"
        });
        Check(MusicService.RepairHistoryOrigins(otherArtist) == 0
            && otherArtist.PlayHistory[0].Source == "kuwo",
            "同名异歌手条目不得被定向修复误伤");

        var otherId = new MusicWidgetState();
        otherId.PlayHistory.Add(new MusicTrackState
        {
            Path = "http://127.0.0.1:18765/music/download?id=999999&source=kuwo&stream=1",
            Title = "青花瓷",
            Artist = "周杰伦",
            Source = "kuwo",
            OnlineId = "999999",
            Extra = "{\"rid\":\"999999\"}"
        });
        Check(MusicService.RepairHistoryOrigins(otherId) == 0
            && otherId.PlayHistory[0].Source == "kuwo",
            "同名同歌手但错记 id 不符的条目不得被定向修复误伤");
    }

    // ④d 定向修复一次性门控（final6，独立复核员建议）：(kuwo,324244)
    // 与 (qq,0007LIOE…) 同时是这两家平台上《青花瓷》的真实身份——
    // 今后真从酷我行/QQ 行点播该曲，RecordHistory 如实记下的新条目
    // 不带 OriginRepaired，跑 Normalize 后必须保持原来源、不得被
    // 定向修复改记酷狗。存量两形态带 OriginRepaired=true 仍被修，
    // 由 TestTargetedQingHuaCiRepair 钉死（门控不挡存量修复）。
    private static void TestTargetedRepairGateLeavesFreshPlaysAlone()
    {
        // 真从 QQ 行点播《青花瓷》（无后缀）：记历史 → Normalize。
        var qqWidget = new MusicWidgetState();
        MusicService.RecordHistory(qqWidget, new MusicTrackState
        {
            Path = "http://127.0.0.1:18765/music/download?id=0007LIOE0B9ER7&source=qq&stream=1",
            Title = "青花瓷",
            Artist = "周杰伦",
            Source = "qq",
            OnlineId = "0007LIOE0B9ER7",
            Extra = "{}",
            OnlineDurationSeconds = 239
        });
        Check(!qqWidget.PlayHistory[0].OriginRepaired,
            "真点播新记的 QQ 条目不应带 OriginRepaired（门控前提）");
        Check(MusicService.RepairHistoryOrigins(qqWidget) == 0
            && qqWidget.PlayHistory[0].Source == "qq"
            && qqWidget.PlayHistory[0].OnlineId == "0007LIOE0B9ER7",
            "真从 QQ 行点播的《青花瓷》不得被定向修复改记酷狗");

        // 真从酷我行点播《青花瓷》（无后缀）：记历史 → Normalize。
        var kuwoWidget = new MusicWidgetState();
        MusicService.RecordHistory(kuwoWidget, KuwoQingHuaCiSubstitute());
        Check(!kuwoWidget.PlayHistory[0].OriginRepaired,
            "真点播新记的酷我条目不应带 OriginRepaired（门控前提）");
        Check(MusicService.RepairHistoryOrigins(kuwoWidget) == 0
            && kuwoWidget.PlayHistory[0].Source == "kuwo"
            && kuwoWidget.PlayHistory[0].OnlineId == "324244",
            "真从酷我行点播的《青花瓷》不得被定向修复改记酷狗");
    }

    // ④e 通用回填直通门控（final7，本轮关键——final6 真机漏检形态）：
    // 历史里预置同曲酷狗兄弟（真机存量形态：kugou/37A8F5…＋
    // OriginRepaired=true，即 final5 定向修复后的那条）时，真从 QQ
    // 行 / 酷我行点播无后缀《青花瓷》→ RecordHistory → Normalize →
    // 必须仍记原平台、不得被通用回填凭「同曲异源唯一候选」改记
    // 酷狗、不得与酷狗兄弟去重合并。final6 的钉子样本历史里没有
    // 同曲兄弟、漏了这条路，本钉子专补此形态；酷我用强形态
    // kuwo/324244（真机未实测、按机理推断会被翻写的那一例）。
    private static void TestGenericRepairLeavesFreshDirectPlaysAlone()
    {
        // ① 真 QQ 行点播，历史预置酷狗兄弟。
        var qqWidget = new MusicWidgetState();
        var kugouSibling = KugouQingHuaCi();
        kugouSibling.OriginRepaired = true; // 真机存量形态（定向修复成果）
        qqWidget.PlayHistory.Add(kugouSibling);
        qqWidget.PlayHistory.Add(SodaBulaGe());
        MusicService.RecordHistory(qqWidget, new MusicTrackState
        {
            Path = "http://127.0.0.1:18765/music/download?id=0007LIOE0B9ER7&source=qq&stream=1",
            Title = "青花瓷",
            Artist = "周杰伦",
            Source = "qq",
            OnlineId = "0007LIOE0B9ER7",
            Extra = "{}",
            OnlineDurationSeconds = 239
        });
        var freshQq = qqWidget.PlayHistory[0];
        Check(!freshQq.OriginRepaired && !freshQq.OriginAttributed,
            "真点播新记的 QQ 条目不应带任何丢失/替身标记（门控前提）");
        Check(MusicService.RepairHistoryOrigins(qqWidget) == 0,
            "同曲酷狗兄弟在场时，通用回填也不得改记真 QQ 点播");
        Check(freshQq.Source == "qq" && freshQq.OnlineId == "0007LIOE0B9ER7"
            && !freshQq.OriginRepaired,
            "真 QQ 点播《青花瓷》必须保持 qq/0007LIOE…、不得被改记酷狗");
        Check(qqWidget.PlayHistory.Count == 3
            && qqWidget.PlayHistory.Any(entry => entry.Source == "kugou"
                && entry.OnlineId == KugouQingHuaCiId),
            "QQ 条目必须作为独立条目与酷狗兄弟并存、不得去重合并掉");
        Check(MusicService.RepairHistoryOrigins(qqWidget) == 0
            && freshQq.Source == "qq",
            "重复存盘周期同样不得改记真 QQ 点播");

        // ② 真酷我行点播 kuwo/324244（强形态），历史预置同一酷狗兄弟。
        var kuwoWidget = new MusicWidgetState();
        var kugouSibling2 = KugouQingHuaCi();
        kugouSibling2.OriginRepaired = true;
        kuwoWidget.PlayHistory.Add(kugouSibling2);
        MusicService.RecordHistory(kuwoWidget, KuwoQingHuaCiSubstitute());
        var freshKuwo = kuwoWidget.PlayHistory[0];
        Check(!freshKuwo.OriginRepaired,
            "真点播新记的酷我条目不应带 OriginRepaired（定向修复门控前提）");
        Check(MusicService.RepairHistoryOrigins(kuwoWidget) == 0,
            "同曲酷狗兄弟在场时，通用回填也不得改记真酷我点播");
        Check(freshKuwo.Source == "kuwo" && freshKuwo.OnlineId == "324244"
            && !freshKuwo.OriginRepaired,
            "真酷我点播《青花瓷》必须保持 kuwo/324244、不得被改记酷狗");
        Check(kuwoWidget.PlayHistory.Count == 2
            && kuwoWidget.PlayHistory.Any(entry => entry.Source == "kugou"
                && entry.OnlineId == KugouQingHuaCiId),
            "酷我条目必须作为独立条目与酷狗兄弟并存、不得去重合并掉");
    }

    // ②″ 来源字段全丢、Path 还是跟班流地址 → 凭 URL 认回。
    private static void TestRepairRestoresFromStreamUrl()
    {
        var widget = new MusicWidgetState();
        widget.PlayHistory.Add(new MusicTrackState
        {
            Path = "http://127.0.0.1:18765/music/download?id=" + KugouQingHuaCiId
                + "&source=kugou&name=%E9%9D%92%E8%8A%B1%E7%93%B7&stream=1",
            Title = "青花瓷",
            Artist = "周杰伦",
            Source = string.Empty,
            OnlineId = string.Empty
        });
        Check(MusicService.RepairHistoryOrigins(widget) == 1
            && widget.PlayHistory[0].Source == "kugou"
            && widget.PlayHistory[0].OnlineId == KugouQingHuaCiId
            && widget.PlayHistory[0].IsOnline,
            "来源字段丢失的条目应凭流地址里的 source/id 认回");
    }

    // ③ 接线（源码文本断言）＋第九条正在播放区图标。
    private static void TestWiringAndNowPlayingIcon()
    {
        var root = FindRepoRoot();
        var store = File.ReadAllText(Path.Combine(
            root, "src", "BingLan.Core", "Services", "LocalStateStore.cs"));
        Check(store.Contains("SchemaVersion < 77", StringComparison.Ordinal)
            && CountOccurrences(store, "MusicService.RepairHistoryOrigins(music)") == 2,
            "Schema 77 迁移与无条件 Normalize 必须双挂历史回填");
        var appState = File.ReadAllText(Path.Combine(
            root, "src", "BingLan.Core", "Models", "AppState.cs"));
        Check(appState.Contains("CurrentSchemaVersion = 77", StringComparison.Ordinal),
            "当前 Schema 必须为 77");

        var windowCode = File.ReadAllText(Path.Combine(
            root, "src", "BingLan.App", "Windows", "MusicWidgetWindow.xaml.cs"));
        Check(windowCode.Contains("queuedEntry.PlayOrigin", StringComparison.Ordinal),
            "点播链换源替身必须给队列条目挂 PlayOrigin");
        Check(windowCode.Contains("replacedEntry.PlayOrigin", StringComparison.Ordinal),
            "看守链原位替换替身必须给新条目挂 PlayOrigin");
        Check(windowCode.Contains("RefreshNowPlayingSourceIcon(track)", StringComparison.Ordinal),
            "RefreshFace 必须同链刷新正在播放区来源图标");
        Check(windowCode.Contains("MusicSourceIcons.ImageFor(sourceKey)", StringComparison.Ordinal),
            "正在播放区图标必须走与歌曲行同一套 MusicSourceIcons 解析");

        // ④ 单一事实源（final5 升格令）：图标解析入口全局唯一——
        // App 层除 MusicSourceIcons 本体外，只有音乐窗口调用它，
        // 任何视图都不许另建映射/另行推断来源；窗口层归属解析三处
        // 共用 AttributedEntry（正在播放图标、历史行 HistoryRowTrack、
        // RefreshFace 歌手兜底行）。
        var appDir = Path.Combine(root, "src", "BingLan.App");
        foreach (var file in Directory.EnumerateFiles(appDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }
            var name = Path.GetFileName(file);
            if (name is "MusicSourceIcons.cs" or "MusicWidgetWindow.xaml.cs")
            {
                continue;
            }
            Check(!File.ReadAllText(file).Contains("MusicSourceIcons.", StringComparison.Ordinal),
                $"来源图标解析入口必须全局唯一，{name} 不得另行调用 MusicSourceIcons");
        }
        Check(CountOccurrences(windowCode, "MusicService.AttributedEntry") >= 3,
            "正在播放图标/历史行/歌手兜底行三处必须共用 AttributedEntry 归属解析");
        Check(windowCode.Contains("MusicService.AttributedEntry(entry)", StringComparison.Ordinal),
            "历史行 HistoryRowTrack 必须先经 AttributedEntry 取归属条目再定源");
        var service = File.ReadAllText(Path.Combine(
            root, "src", "BingLan.Core", "Services", "MusicService.cs"));
        Check(service.Contains("TryRepairKnownQingHuaCiOrigin", StringComparison.Ordinal)
            && service.Contains("OriginAttributed", StringComparison.Ordinal),
            "Core 必须含《青花瓷》定向修复与归属标记口径");

        var xaml = File.ReadAllText(Path.Combine(
            root, "src", "BingLan.App", "Windows", "MusicWidgetWindow.xaml"));
        Check(xaml.Contains("x:Name=\"NowPlayingSourceIcon\"", StringComparison.Ordinal)
            && xaml.Contains("x:Name=\"NowPlayingSourceImage\"", StringComparison.Ordinal)
            && xaml.Contains("x:Name=\"NowPlayingSourcePath\"", StringComparison.Ordinal),
            "正在播放区必须有来源图标控件（官图 Image＋矢量兜底 Path）");
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "BingLan.slnx")))
            {
                return current.FullName;
            }
            current = current.Parent;
        }
        throw new InvalidOperationException($"无法从 {AppContext.BaseDirectory} 向上定位仓库根目录");
    }
}
