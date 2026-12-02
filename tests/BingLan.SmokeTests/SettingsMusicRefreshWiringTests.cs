using System.Xml.Linq;

namespace BingLan.SmokeTests;

/// <summary>
/// 钉子用例（音乐面板接线）：RefreshMusicPanel 必须由设置页的选中刷新
/// 方法直接调用——该方法同时负责待办等其他卡片的面板加载；音乐面板若
/// 不在这条链上、或藏进某个带守卫提前 return 的面板刷新里，选中音乐卡
/// 时面板永远不会刷新（主机移植时真实踩过的同源缺陷，上游结构不同、
/// 口径相同）。另钉账号区归类与 XAML 面板不嵌套。
/// 手法：源码文本断言，按大括号配平切方法体；仓库根定位自
/// AppContext.BaseDirectory 向上找 BingLan.slnx，对 worktree 稳健。
/// </summary>
internal static class SettingsMusicRefreshWiringTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("MusicRefreshWiring check failed: " + message);
        }
    }

    public static void RunAll()
    {
        var path = Path.Combine(FindRepoRoot(),
            "src", "BingLan.App", "Windows", "SettingsWindow.xaml.cs");
        Check(File.Exists(path), $"source file not found: {path}");
        var source = File.ReadAllText(path);

        // 选中刷新方法＝包含 LoadTodoSettings(entry.Window as TodoWidgetWindow);
        // 直呼的那个方法，动态定位其方法名，不写死。
        const string todoCall = "LoadTodoSettings(entry.Window as TodoWidgetWindow);";
        var callIndex = source.IndexOf(todoCall, StringComparison.Ordinal);
        Check(callIndex >= 0, "selection refresh chain calls LoadTodoSettings for the selected window");
        var selectionMethodName = FindEnclosingMethodName(source, callIndex);
        Check(selectionMethodName is not null, "enclosing method of the todo call is found");
        var selectionBody = ExtractMethodBody(source, selectionMethodName!);
        Check(selectionBody.Contains(todoCall, StringComparison.Ordinal),
            "selection refresh method body contains the todo call");
        Check(selectionBody.Contains("RefreshMusicPanel(entry.Window);", StringComparison.Ordinal),
            "selection refresh method directly calls RefreshMusicPanel(entry.Window); alongside the other panel loads");
    }

    /// <summary>
    /// 账号区归类钉子：扫码区只留四家真扫码（netease/qq/kugou/bilibili），
    /// soda 不许在 MusicQrSources 里；折叠区粘贴 Cookie 名单以 soda 打头
    /// 共八家（本 PR 不含 Spotify 源）。红线配套：SaveCookieAsync 的全量
    /// 合并在 Core 层另有用例保证 soda 值不被其他平台的保存冲掉，此处
    /// 只钉 UI 归类名单本身。
    /// </summary>
    public static void RunAccountSourceClassification()
    {
        var path = Path.Combine(FindRepoRoot(),
            "src", "BingLan.App", "Windows", "SettingsWindow.Components.cs");
        Check(File.Exists(path), $"source file not found: {path}");
        var source = File.ReadAllText(path);
        Check(source.Contains(
                "MusicQrSources = [\"netease\", \"qq\", \"kugou\", \"bilibili\"]",
                StringComparison.Ordinal),
            "QR-login rows are exactly the four real-QR sources (soda moved out)");
        Check(source.Contains(
                "[\"soda\", \"kuwo\", \"migu\", \"qianqian\", \"joox\", \"fivesing\", \"jamendo\", \"apple\"]",
                StringComparison.Ordinal),
            "paste-cookie fold starts with soda and lists eight sources (no spotify)");
    }

    /// <summary>
    /// XAML 结构钉子：SelectedMusicPanel 必须真实存在，且任何
    /// Selected*Panel 都不能是另一个 Selected*Panel 的后代——嵌套时
    /// 外层面板被折叠会连带藏死内层面板（主机移植时真实踩过）。
    /// </summary>
    public static void RunXamlStructure()
    {
        var path = Path.Combine(FindRepoRoot(),
            "src", "BingLan.App", "Windows", "SettingsWindow.xaml");
        Check(File.Exists(path), $"xaml file not found: {path}");
        var doc = XDocument.Load(path);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        string? NameOf(XElement e) =>
            e.Attribute(x + "Name")?.Value ?? e.Attribute("Name")?.Value;

        // SelectedWidgetEditorPanel is the detail-area container itself, not
        // a per-card panel: it is the one allowed Selected*Panel ancestor.
        var panels = doc.Descendants()
            .Where(e => NameOf(e) is { } n && n.StartsWith("Selected", StringComparison.Ordinal)
                        && n.EndsWith("Panel", StringComparison.Ordinal)
                        && n != "SelectedWidgetEditorPanel")
            .ToList();
        var editorPanel = doc.Descendants()
            .First(e => NameOf(e) == "SelectedWidgetEditorPanel");
        var names = panels.Select(NameOf).ToList();
        Check(names.Contains("SelectedMusicPanel"), "SelectedMusicPanel is present in SettingsWindow.xaml");

        foreach (var panel in panels)
        {
            var nestedUnder = panel.Ancestors()
                .FirstOrDefault(a => panels.Contains(a));
            Check(nestedUnder is null,
                $"{NameOf(panel)} must not be nested inside another Selected*Panel"
                + (nestedUnder is null ? "" : $" (found under {NameOf(nestedUnder)})"));
        }

        // 音乐面板必须挂在选中卡片编辑区（SelectedWidgetEditorPanel）之下，
        // 与文件盒等其他卡片的专属面板同级共存。
        var music = panels.First(e => NameOf(e) == "SelectedMusicPanel");
        Check(music.Ancestors().Contains(editorPanel),
            "SelectedMusicPanel must live inside SelectedWidgetEditorPanel");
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

    // 从某处文本位置向前找最近的 "private void Xxx(" 方法签名，返回方法名。
    private static string? FindEnclosingMethodName(string source, int index)
    {
        const string marker = "private void ";
        var searchFrom = index;
        while (searchFrom > 0)
        {
            var sig = source.LastIndexOf(marker, searchFrom, StringComparison.Ordinal);
            if (sig < 0)
            {
                return null;
            }
            var nameStart = sig + marker.Length;
            var paren = source.IndexOf('(', nameStart);
            if (paren > nameStart && paren < index)
            {
                return source[nameStart..paren].Trim();
            }
            searchFrom = sig - 1;
        }
        return null;
    }

    // 按大括号配平切出指定方法的方法体（含外层大括号）。
    private static string ExtractMethodBody(string source, string methodName)
    {
        var sig = source.IndexOf($"void {methodName}(", StringComparison.Ordinal);
        Check(sig >= 0, $"method {methodName} is found");
        var open = source.IndexOf('{', sig);
        Check(open >= 0, $"method {methodName} has an opening brace");
        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return source[open..(i + 1)];
                }
            }
        }
        throw new InvalidOperationException($"method {methodName} body braces never balance");
    }
}
