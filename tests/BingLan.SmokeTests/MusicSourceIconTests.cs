using System.Text.RegularExpressions;
using BingLan.Core.Models;

namespace BingLan.SmokeTests;

/// <summary>
/// 钉子用例（2026-12-02 主人令：音乐卡歌曲行来源标记改图标、不要文字）：
/// ①每个已知源 key（MusicOnlineRules.DefaultSourceOrder＝12 平台＋local）
/// 在 MusicSourceIcons 里都有图标映射，防漏配；各映射品牌色互不相同、
/// Path 数据互不相同（彼此可区分的最低线）；qq_wx 别名共用 qq 图标。
/// ②歌曲行模板（搜索结果＋发现歌曲两处）不再有来源文字 TextBlock，
/// 改绑 SourceIconGeometry/Brush 的 Path，且 ToolTip 与
/// AutomationProperties.Name 仍绑 SourceLabel（平台全名可达性保留）；
/// 歌单容器行（DiscoverContainersBox）的 SourceLabel 文字不在本条范围、保留。
/// ③官标换版（2026-12-02 晚主人令）：12 平台每源必须映射到官方品牌图标
/// 原图资源且资源文件真实存在（Assets/MusicSources/&lt;key&gt;.png，来源
/// 留痕 SOURCES.md）；行类走 ImageFor、行模板 Image 绑 SourceIconImage
/// 为正常路径，矢量 Path 只作资源缺失兜底。local 无官图、不在此列。
/// 手法沿用 SettingsMusicRefreshWiringTests 的源码文本断言＋FindRepoRoot 约定
/// （冒烟工程只引用 Core，App 层以源码文本核对）。
/// </summary>
internal static class MusicSourceIconTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("MusicSourceIcon check failed: " + message);
        }
    }

    public static void RunAll()
    {
        var root = FindRepoRoot();
        var iconsPath = Path.Combine(root, "src", "BingLan.App", "Windows", "MusicSourceIcons.cs");
        Check(File.Exists(iconsPath), $"icon mapping file not found: {iconsPath}");
        var icons = File.ReadAllText(iconsPath);

        // ① 每个已知源 key 都有映射条目（DefaultSourceOrder＝12 平台＋local）。
        foreach (var key in MusicOnlineRules.DefaultSourceOrder)
        {
            Check(icons.Contains($"[\"{key}\"] = new(", StringComparison.Ordinal),
                $"source '{key}' has an icon mapping entry");
        }

        // 条目数与已知源数一致（不多不少），且品牌色两两不同。
        var entryMatches = Regex.Matches(icons, @"\[""([a-z_]+)""\] = new\(");
        Check(entryMatches.Count == MusicOnlineRules.DefaultSourceOrder.Count,
            $"mapping entry count {entryMatches.Count} == known source count {MusicOnlineRules.DefaultSourceOrder.Count}");
        var colors = Regex.Matches(icons, @"""(#[0-9A-Fa-f]{6})""")
            .Select(m => m.Groups[1].Value.ToUpperInvariant()).ToList();
        Check(colors.Count == colors.Distinct().Count(),
            "brand colors are pairwise distinct across icon mappings");

        // Path 数据两两不同：按条目切块，取每块首个字符串字面量片段粗比
        // （官方标与自绘兜底的首片段必然不同；同图标复用只许 qq_wx 别名）。
        var firstChunks = entryMatches.Select(m =>
        {
            var start = m.Index + m.Length;
            var tail = icons.AsSpan(start, Math.Min(400, icons.Length - start));
            var quote = tail.IndexOf('"');
            var end = tail[(quote + 1)..].IndexOf('"');
            return tail.Slice(quote + 1, end).ToString();
        }).ToList();
        Check(firstChunks.Count == firstChunks.Distinct().Count(),
            "icon path data are pairwise distinct across mappings");

        // qq_wx 别名与公开取图 API 在场。
        Check(icons.Contains("\"qq_wx\" ? \"qq\"", StringComparison.Ordinal)
              || icons.Contains("qq_wx", StringComparison.Ordinal),
            "qq_wx alias is handled in the icon mapping");
        Check(icons.Contains("GeometryFor", StringComparison.Ordinal)
              && icons.Contains("BrushFor", StringComparison.Ordinal),
            "MusicSourceIcons exposes GeometryFor/BrushFor");

        // ② 行类把图标接上。
        var widgetPath = Path.Combine(root, "src", "BingLan.App", "Windows", "MusicWidgetWindow.xaml.cs");
        var widget = File.ReadAllText(widgetPath);
        Check(widget.Contains("MusicSourceIcons.GeometryFor(track.Source)", StringComparison.Ordinal),
            "OnlineResultRow resolves icon geometry from the track source");
        Check(widget.Contains("MusicSourceIcons.BrushFor(track.Source)", StringComparison.Ordinal),
            "OnlineResultRow resolves icon brush from the track source");

        // ③ XAML：两处歌曲行模板都用 Path 图标、无来源文字；
        //    全文只剩歌单容器行一处 Text SourceLabel（范围外、保留）。
        var xamlPath = Path.Combine(root, "src", "BingLan.App", "Windows", "MusicWidgetWindow.xaml");
        var xaml = File.ReadAllText(xamlPath);
        Check(CountOccurrences(xaml, "Data=\"{Binding SourceIconGeometry}\"") == 2,
            "both song-row templates bind the source icon Path");
        Check(CountOccurrences(xaml, "Fill=\"{Binding SourceIconBrush}\"") == 2,
            "both song-row templates bind the source icon brush");
        Check(CountOccurrences(xaml, "Text=\"{Binding SourceLabel}\"") == 1,
            "only the playlist-container row keeps a SourceLabel text (song rows have none)");
        Check(CountOccurrences(xaml, "ToolTip=\"{Binding SourceLabel}\"") == 2,
            "song-row icons keep the platform name as ToolTip");
        Check(CountOccurrences(xaml, "AutomationProperties.Name=\"{Binding SourceLabel}\"") == 2,
            "song-row icons keep the platform name as UIA name");

        // ④ 官标：每平台映射到官图资源且文件存在；行模板 Image 为正常路径。
        Check(icons.Contains("OfficialImageSources", StringComparison.Ordinal)
              && icons.Contains("ImageFor", StringComparison.Ordinal)
              && icons.Contains("Assets/MusicSources/", StringComparison.Ordinal),
            "MusicSourceIcons exposes the official-image mapping (OfficialImageSources/ImageFor)");
        var assetsDir = Path.Combine(root, "src", "BingLan.App", "Assets", "MusicSources");
        foreach (var key in MusicOnlineRules.DefaultSourceOrder)
        {
            if (string.Equals(key, MusicOnlineRules.LocalSource, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            Check(icons.Contains($"\"{key}\"", StringComparison.Ordinal),
                $"source '{key}' is listed in OfficialImageSources");
            var png = Path.Combine(assetsDir, key + ".png");
            Check(File.Exists(png) && new FileInfo(png).Length > 0,
                $"official icon resource exists for source '{key}': {png}");
        }
        Check(File.Exists(Path.Combine(assetsDir, "SOURCES.md")),
            "official icon provenance file SOURCES.md exists");
        Check(widget.Contains("MusicSourceIcons.ImageFor(track.Source)", StringComparison.Ordinal),
            "OnlineResultRow resolves the official icon image from the track source");
        Check(CountOccurrences(xaml, "Source=\"{Binding SourceIconImage}\"") == 2,
            "both song-row templates bind the official icon Image");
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
