using System.Text.Json;
using System.Text.Json.Serialization;
using BingLan.Core.Services;

namespace BingLan.Core.Models;

/// <summary>How the player moves on when a track ends (or 下一首 is pressed).</summary>
public enum MusicPlayMode
{
    /// <summary>Play the list top to bottom, then stop at the end.</summary>
    Sequential = 0,

    /// <summary>Loop the current track.</summary>
    RepeatOne = 1,

    /// <summary>Jump to a random other track.</summary>
    Shuffle = 2,

    /// <summary>Play the list top to bottom, then wrap to the first track and keep going.</summary>
    RepeatAll = 3
}

/// <summary>
/// One playlist entry: a path reference only — the audio file itself is
/// never copied into the state file. Title/artist are captured when the
/// track is added (from the file name) so the list renders without opening
/// every file; a missing file simply stays listed and is skipped at play
/// time by the engine.
/// </summary>
public sealed class MusicTrackState
{
    public string Path { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;

    /// <summary>
    /// 在线曲目的来源平台 key（go-music-dl 源 key，如 "netease"）；本地条目
    /// 恒为空串。在线字段全部带默认值，旧状态文件缺这些字段时反序列化即得
    /// 本地条目，行为与从前完全一致（免迁移先例，同 Schema 88 的做法）。
    /// </summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>在线曲目在来源平台上的 id；本地条目恒为空串。</summary>
    public string OnlineId { get; set; } = string.Empty;

    /// <summary>在线曲目的 extra 原文（跟班 inspect/download/lyric 调用要带回）；本地条目恒为空串。</summary>
    public string Extra { get; set; } = string.Empty;

    /// <summary>在线曲目的时长（秒，搜索结果自带）；本地条目恒为 0（时长以播放器读到的为准）。</summary>
    public int OnlineDurationSeconds { get; set; }

    /// <summary>
    /// 换源替身实播时，主人实际点选的原始条目（点行/点历史的那一条，
    /// 含其来源平台身份）。起播链路里原平台播不了、看守换源后，队列
    /// 槽位里坐的是替身条目（实播来源），但这首歌的来源身份属于点选
    /// 的原条目：播放历史按原条目记（见 MusicService.RecordHistory），
    /// 正在播放区的来源图标也按原条目显。未发生换源替身时恒为 null；
    /// 旧状态文件缺此字段即为 null，行为与从前一致（免迁移先例同上）。
    /// 只存一层：原条目自身的 PlayOrigin 不再嵌套。
    /// </summary>
    public MusicTrackState? PlayOrigin { get; set; }

    /// <summary>
    /// 历史来源回填标记：本条目的来源身份已被
    /// MusicService.RepairHistoryOrigins 凭据回填过一次。回填是一次性
    /// 纠正——不设此标记时，队列里残留的替身条目会反过来成为"异源
    /// 候选"，下次加载把已修好的条目又翻回替身来源（振荡）。普通
    /// 条目恒为 false，旧状态文件缺此字段即为 false。
    /// </summary>
    public bool OriginRepaired { get; set; }

    /// <summary>
    /// 历史归属标记：本条目是 RecordHistory 按 PlayOrigin 归属记下的
    /// （实播的是换源替身、身份属于主人点选的原条目）。PlayOrigin 是
    /// 历史归属的权威来源——带此标记的条目在任何存盘周期内都不得被
    /// RepairHistoryOrigins / Normalize 改写成替身来源、不得被打上
    /// 指向替身的 OriginRepaired（final4 真机实锤：归属记对了、又被
    /// 回填按替身身份翻回去）。普通条目恒为 false，旧状态文件缺此
    /// 字段即为 false（免迁移先例同上）。
    /// </summary>
    public bool OriginAttributed { get; set; }

    /// <summary>
    /// 是否在线条目：有来源平台 + 平台 id 才算。在线条目的
    /// <see cref="Path"/> 存的是跟班的 stream 地址（http://127.0.0.1:…），
    /// 引擎照常 MediaPlayer.Open 播放、照常 Publish 到 MusicPlayerService。
    /// </summary>
    [JsonIgnore]
    public bool IsOnline =>
        !string.IsNullOrWhiteSpace(Source) && !string.IsNullOrWhiteSpace(OnlineId);
}

/// <summary>
/// The built-in music player card. Playback itself is in-process
/// (WPF MediaPlayer in the app layer); this state only holds the playlist
/// (path references — online entries hold the companion stream URL plus
/// their source/id/extra identity), the volume, the play mode, which
/// track was current and the player preferences, so a restart restores
/// the list and settings but never auto-plays. Lyrics come from a
/// same-name .lrc file next to a local audio file, or from the companion
/// for online entries, and are parsed on the fly — never stored here.
/// </summary>
public sealed class MusicWidgetState
{
    private double _cornerRadius = WidgetAppearanceRules.DefaultCornerRadius;
    private int _autoHideMinutes;
    private double _volume = MusicService.DefaultVolume;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = WidgetTitleRules.DefaultMusicTitle;

    /// <summary>The playlist, in play order. Path references only.</summary>
    public List<MusicTrackState> Playlist { get; set; } = [];

    /// <summary>
    /// Play history, most recent first: every track that actually
    /// started playing (local and online), de-duplicated by identity
    /// (online: source + platform id; local: file path) and capped at
    /// <see cref="MusicService.HistoryLimit"/>. Persisted with the card
    /// state; files that predate it deserialize to an empty history —
    /// no migration, same precedent as the online track fields.
    /// </summary>
    public List<MusicTrackState> PlayHistory { get; set; } = [];

    /// <summary>Index of the current track in <see cref="Playlist"/>; -1 when the list is empty.</summary>
    public int CurrentTrackIndex { get; set; } = -1;

    /// <summary>Playback volume, 0–1.</summary>
    public double Volume
    {
        get => _volume;
        set => _volume = MusicService.ClampVolume(value);
    }

    /// <summary>What happens when a track ends.</summary>
    public MusicPlayMode PlayMode { get; set; } = MusicPlayMode.Sequential;

    /// <summary>
    /// Folder the settings page offers as the starting point for 添加文件 /
    /// 选文件夹 and that a future "scan folder" can default to. Empty means
    /// no default has been chosen.
    /// </summary>
    public string DefaultMusicFolder { get; set; } = string.Empty;

    /// <summary>Whether the card shows the synced .lrc lyric line while playing.</summary>
    public bool LyricsEnabled { get; set; } = true;

    /// <summary>Whether this card is hidden from the desktop while keeping its settings.</summary>
    public bool IsHidden { get; set; }

    /// <summary>
    /// Minutes the card may stay on the desktop after it appears before it hides itself;
    /// 0 disables timed auto-hide. A player is a tool the owner reaches for, so it
    /// does not auto-hide unless the owner turns the delay on.
    /// </summary>
    public int AutoHideMinutes
    {
        get => _autoHideMinutes;
        set => _autoHideMinutes = WidgetAutoHideRules.ClampMinutes(value);
    }

    public bool IsLocked { get; set; }
    public WidgetAppearanceState Appearance { get; set; } = new();
    public double CornerRadius
    {
        get => _cornerRadius;
        set => _cornerRadius = WidgetAppearanceRules.CoerceCornerRadius(value);
    }
    public WindowPlacement Placement { get; set; } = new()
    {
        Left = 340,
        Top = 280,
        Width = 340,
        Height = 430
    };

    /// <summary>
    /// Stable hardware monitor key owning this card; null belongs to the primary screen.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScreenKey { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
