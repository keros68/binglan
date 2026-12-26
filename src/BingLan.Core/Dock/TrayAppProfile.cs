using BingLan.Core.TopBar;

namespace BingLan.Core.Dock;

/// <summary>Executable, tray and window identities used by the shared Dock wake path.</summary>
public sealed class TrayAppProfile
{
    private static readonly TrayAppProfile[] Apps =
    [
        new("微信", ["Weixin.exe", "WeChat.exe"], ["Weixin", "WeChat"])
        {
            Helper = "WeChatAppEx.exe",
            ProfileHelperFolder = @"Tencent\xwechat\xplugin\plugins\RadiumWMPF",
            CallbackClassSuffix = "WxTrayIconMessageWindowClass"
        },
        new("QQ", ["QQ.exe", "QQNT.exe"], ["QQNT", "腾讯QQ"]) { ScopedLauncher = ("QQScLauncher.exe", "QQ") },
        new("TIM", ["TIM.exe"], []) { ScopedLauncher = ("QQScLauncher.exe", "TIM") },
        new("飞书", ["Feishu.exe", "FeishuLauncher.exe"], ["Feishu"])
        {
            MainWindowClass = "Chrome_WidgetWin_1",
            LauncherFolder = @"app\launch"
        },
        new("Lark", ["Lark.exe"], []),
        new("企业微信", ["WXWork.exe", "WeCom.exe"], ["WXWork", "WeCom", "WeChat Work", "WeChatWork"]),
        new("钉钉", ["DingTalk.exe", "DingtalkLauncher.exe"], ["DingTalk", "DingtalkLauncher"])
        {
            ScopedLauncher = ("GRP.exe", "GRP")
        },
        new("YY", ["YY.exe"], []) { SupportsAccounts = false }
    ];

    private TrayAppProfile(string displayName, string[] executables, string[] aliases)
    {
        DisplayName = displayName;
        Executables = executables;
        _aliases = aliases;
    }

    public string DisplayName { get; }
    public IReadOnlyList<string> Executables { get; }
    public bool SupportsAccounts { get; private init; } = true;
    public string? CallbackClassSuffix { get; private init; }
    public string? MainWindowClass { get; private init; }
    private readonly string[] _aliases;
    private string? LauncherFolder { get; init; }
    private string? Helper { get; init; }
    private string? ProfileHelperFolder { get; init; }
    private (string File, string Root)? ScopedLauncher { get; init; }

    public static TrayAppProfile? ForExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var name = Path.GetFileName(path);
        foreach (var app in Apps)
        {
            if (app.Executables.Contains(name, StringComparer.OrdinalIgnoreCase)) return app;
            // Some suites ship the same launcher filename for unrelated products.
            if (app.ScopedLauncher is { } scoped && name.Equals(scoped.File, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetFileName(DockQuitRules.ResolveDedicatedAppRoot(path)), scoped.Root,
                    StringComparison.OrdinalIgnoreCase)) return app;
        }
        return null;
    }

    public IEnumerable<string> ProcessNames()
    {
        foreach (var exe in Executables) yield return Path.GetFileNameWithoutExtension(exe);
        if (ScopedLauncher is { } scoped) yield return Path.GetFileNameWithoutExtension(scoped.File);
    }

    /// <summary>
    /// Whether the process name alone identifies this app. A launcher name shared with other
    /// products (GRP, QQScLauncher) needs its path as well.
    /// </summary>
    public bool IsOwnProcessName(string processName) => Executables.Any(exe =>
        Path.GetFileNameWithoutExtension(exe).Equals(processName, StringComparison.OrdinalIgnoreCase));

    public static TrayAppProfile? ForHelper(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : Apps.FirstOrDefault(app =>
            app.Helper is not null && app.Helper.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));

    public static bool IsProfileHelper(string? path)
    {
        if (ForHelper(path)?.ProfileHelperFolder is not { } folder) return false;
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return roaming.Length != 0 && WindowGrouping.NormalizeExecutablePath(path!).StartsWith(
            Path.Combine(roaming, folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static bool SameInstallation(string? reference, string? candidate) =>
        ForExecutable(reference) is { } app && app == ForExecutable(candidate)
        && (DockQuitRules.MatchesExecutableOrVersionSibling(reference!, candidate!)
            || SameRoot(reference, candidate));

    internal static bool MatchesHelper(string executable, string candidate) =>
        ForExecutable(executable) is { } app && app == ForHelper(candidate) && SameRoot(executable, candidate);

    private static bool SameRoot(string? reference, string? candidate) =>
        InstallRoot(reference) is { } root && string.Equals(root, InstallRoot(candidate), StringComparison.OrdinalIgnoreCase);

    private static string? InstallRoot(string? path)
    {
        if (ForExecutable(path)?.LauncherFolder is { } folder && Path.GetDirectoryName(path) is { } directory
            && directory.EndsWith(Path.DirectorySeparatorChar + folder, StringComparison.OrdinalIgnoreCase))
            path = Path.Combine(directory[..^folder.Length], Path.GetFileName(path)!);
        return DockQuitRules.ResolveDedicatedAppRoot(path);
    }

    internal static TrayAppProfile? ForAlias(string name) =>
        Apps.FirstOrDefault(app => app._aliases.Contains(name, StringComparer.OrdinalIgnoreCase));

    internal static TrayAppProfile? ForTrayLabel(string label) =>
        Apps.FirstOrDefault(app => app.MatchesTrayLabel(label));

    public bool MatchesTrayLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return false;
        var name = TrayArtworkMatchRules.FirstLine(label).Trim();
        // Accept account/status suffixes, but never treat a shared word prefix as ownership.
        var separator = name.IndexOfAny([':', '：', '(', '（', '[', '【']);
        if (separator >= 0) name = name[..separator].TrimEnd();
        return name.Equals(DisplayName, StringComparison.OrdinalIgnoreCase) || ForAlias(name) == this;
    }

    public bool MatchesMainWindow(string title, string windowClass) =>
        MainWindowClass == windowClass && title == DisplayName;
}
