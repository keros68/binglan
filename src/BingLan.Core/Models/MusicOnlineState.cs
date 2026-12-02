namespace BingLan.Core.Models;

/// <summary>
/// 融合版在线音乐设置（AppState 级全局对象，Schema 88 到达）：go-music-dl
/// 跟班（companion-music\music-dl.exe）的托管参数与搜索源偏好。跟班是全局
/// 单例，所以这些量不进逐卡的 <see cref="MusicWidgetState"/>。
/// 源清单以 music-fusion/invest-api.md 的 song 源表为准；默认顺序以主人
/// 2026-12-02 发来的设置页照片定版（自上而下）：汽水、网易云、QQ、酷狗、
/// 咪咕、酷我、千千、JOOX、B站、5sing、Jamendo、Apple（2026-12-02 晚
/// 主人令：Spotify 从主机音乐线整体删除，源清单变 12 家）；local 是
/// 跟班自己的本地库，与冰蓝本地列表是两回事，默认禁用且 Normalize 强制禁用。
/// </summary>
public sealed class MusicOnlineSettings
{
    /// <summary>跟班 Web 服务端口（music-dl web -p）。默认 18765（P0 的 8080 太常用易撞）。</summary>
    public int Port { get; set; } = MusicOnlineRules.DefaultPort;

    /// <summary>在线音乐总开关。关时协调器不拉跟班，音乐卡只剩本地播放。</summary>
    public bool OnlineEnabled { get; set; } = true;

    /// <summary>搜索源顺序（源 key 有序表）；未列出的已知源由 Normalize 按默认序补到尾部。</summary>
    public List<string> SourceOrder { get; set; } = [.. MusicOnlineRules.DefaultSourceOrder];

    /// <summary>被禁用的源 key（排除名单模式，新源默认可用）。local 恒在名单内。</summary>
    public List<string> DisabledSources { get; set; } = [MusicOnlineRules.LocalSource];

    /// <summary>
    /// 默认音质偏好（自由文本，如 "320"）。跟班 v1.1.8 的 inspect/download
    /// 接口不接受 quality 参数（2026-12-01 实查 ai-index 全文无 quality），
    /// 本字段先存而不用，实际音质以 inspect 返回的 bitrate/size 为准。
    /// </summary>
    public string DefaultQuality { get; set; } = string.Empty;
}

public static class MusicOnlineRules
{
    public const int DefaultPort = 18765;
    public const int MinPort = 1;
    public const int MaxPort = 65535;

    /// <summary>跟班本地库源 key：与冰蓝本地列表混淆，恒禁用、不出现在设置开关里。</summary>
    public const string LocalSource = "local";

    /// <summary>
    /// 全部 song 源的默认顺序：主人 2026-12-02 照片定版（设置页自上而下）——
    /// soda、netease、qq、kugou、migu、kuwo、qianqian、joox、bilibili、
    /// fivesing、jamendo、apple；local 垫底且恒禁用。此序只决定
    /// 新装/未存序时的默认，已存 SourceOrder 由 Normalize 原样保留。
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultSourceOrder =
    [
        "soda", "netease", "qq", "kugou",
        "migu", "kuwo", "qianqian", "joox", "bilibili", "fivesing", "jamendo",
        "apple",
        LocalSource
    ];

    private static readonly HashSet<string> KnownSources =
        new(DefaultSourceOrder, StringComparer.OrdinalIgnoreCase);

    public static bool IsKnownSource(string? source) =>
        !string.IsNullOrWhiteSpace(source) && KnownSources.Contains(source.Trim());

    public static bool IsLocalSource(string? source) =>
        string.Equals(source?.Trim(), LocalSource, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 纠偏：端口越界回默认；SourceOrder 去重、剔未知源、按默认序补齐缺失源；
    /// DisabledSources 去重、剔未知源、强制含 local；DefaultQuality 去空白。
    /// 幂等，重跑无害。
    /// </summary>
    public static void Normalize(MusicOnlineSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Port is < MinPort or > MaxPort)
        {
            settings.Port = DefaultPort;
        }

        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in settings.SourceOrder ?? [])
        {
            var key = raw?.Trim().ToLowerInvariant();
            if (key is { Length: > 0 } && KnownSources.Contains(key) && seen.Add(key))
            {
                order.Add(key);
            }
        }
        foreach (var known in DefaultSourceOrder)
        {
            if (seen.Add(known))
            {
                order.Add(known);
            }
        }
        settings.SourceOrder = order;

        var disabled = new List<string>();
        var disabledSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in settings.DisabledSources ?? [])
        {
            var key = raw?.Trim().ToLowerInvariant();
            if (key is { Length: > 0 } && KnownSources.Contains(key) && disabledSeen.Add(key))
            {
                disabled.Add(key);
            }
        }
        if (disabledSeen.Add(LocalSource))
        {
            disabled.Add(LocalSource);
        }
        settings.DisabledSources = disabled;

        settings.DefaultQuality = settings.DefaultQuality?.Trim() ?? string.Empty;
    }

    /// <summary>源 key 的显示名（搜索结果徽标与设置页平台列表共用）；未知 key 原样返回。</summary>
    public static string SourceLabel(string? source) => source?.Trim().ToLowerInvariant() switch
    {
        "netease" => "网易云",
        "migu" => "咪咕",
        "kuwo" => "酷我",
        "qq" => "QQ音乐",
        "qq_wx" => "QQ音乐（微信扫码）",
        "qianqian" => "千千",
        "joox" => "JOOX",
        "bilibili" => "B站",
        "fivesing" => "5sing",
        "jamendo" => "Jamendo",
        "apple" => "Apple",
        "kugou" => "酷狗",
        "soda" => "汽水",
        LocalSource => "本地库",
        _ => source?.Trim() ?? string.Empty
    };

    /// <summary>实际参与搜索的源：按 SourceOrder 排列、去掉 DisabledSources（local 恒不在内）。</summary>
    public static IReadOnlyList<string> EnabledSources(MusicOnlineSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var disabled = new HashSet<string>(
            settings.DisabledSources ?? [], StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var source in settings.SourceOrder ?? [])
        {
            if (!disabled.Contains(source) && !IsLocalSource(source))
            {
                result.Add(source);
            }
        }
        return result;
    }
}
