using System.IO.Compression;
using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;

namespace BingLan.SmokeTests;

internal static class LauncherHideTests
{
    public static void RunAll()
    {
        TestHiddenAppKeysNormalize();
        TestHideIsHiddenUnhideAndClear();
        TestBatchHide();
        TestDefaultsAndLegacyJsonCompatibility();
        TestLocalStateStoreRoundTrip();
        TestThemeExportExcludesLauncherHidePreferences();
    }

    private static void TestHiddenAppKeysNormalize()
    {
        var nullList = new LauncherPreferencesState { HiddenAppKeys = null! };
        nullList.Normalize();
        Check(nullList.HiddenAppKeys is not null && nullList.HiddenAppKeys.Count == 0,
            "HiddenAppKeys 为 null 时规范化应回退为空列表");

        var prefs = new LauncherPreferencesState
        {
            HiddenAppKeys =
            [
                "",
                "   ",
                null!,
                "  exe:C:\\Windows\\System32\\calc.exe  ",
                "EXE:c:\\windows\\system32\\CALC.EXE",
                "aumid:Microsoft.WindowsNotepad_8wekyb3d8bbwe!App",
                "AUMID:microsoft.windowsnotepad_8wekyb3d8bbwe!app"
            ]
        };
        prefs.Normalize();
        Check(prefs.HiddenAppKeys.Count == 2,
            $"规范化应剔除空白并按忽略大小写去重，实际 {prefs.HiddenAppKeys.Count} 项");
        Check(prefs.HiddenAppKeys[0] == @"exe:C:\Windows\System32\calc.exe"
            && prefs.HiddenAppKeys[1] == "aumid:Microsoft.WindowsNotepad_8wekyb3d8bbwe!App",
            "规范化应裁剪首尾空格并保留首次出现的大小写");

        var overflow = new LauncherPreferencesState
        {
            HiddenAppKeys = Enumerable.Range(0, LauncherPreferencesState.MaxHiddenAppKeys + 40)
                .Select(index => $"exe:C:\\Apps\\App{index:D3}.exe")
                .ToList()
        };
        overflow.Normalize();
        Check(overflow.HiddenAppKeys.Count == LauncherPreferencesState.MaxHiddenAppKeys,
            $"HiddenAppKeys 应截断到上限 {LauncherPreferencesState.MaxHiddenAppKeys}，实际 {overflow.HiddenAppKeys.Count}");
        Check(overflow.HiddenAppKeys[0] == @"exe:C:\Apps\App000.exe"
            && overflow.HiddenAppKeys[^1] == $@"exe:C:\Apps\App{LauncherPreferencesState.MaxHiddenAppKeys - 1:D3}.exe",
            "超限截断应按顺序保留前 MaxHiddenAppKeys 项");
    }

    private static void TestHideIsHiddenUnhideAndClear()
    {
        var prefs = new LauncherPreferencesState();
        Check(!prefs.HideApp(""), "空字符串不得加入隐藏列表");
        Check(!prefs.HideApp("   "), "空白字符串不得加入隐藏列表");
        Check(!prefs.HideApp(null!), "null 不得加入隐藏列表");
        Check(prefs.HiddenAppKeys.Count == 0, "无效键调用后列表应保持为空");

        var calcKey = "aumid:Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
        Check(prefs.HideApp($"  {calcKey}  "), "首次隐藏有效键应返回 true");
        Check(prefs.HiddenAppKeys.Count == 1 && prefs.HiddenAppKeys[0] == calcKey,
            "HideApp 应存储裁剪后的键");
        Check(!prefs.HideApp(calcKey.ToUpperInvariant()),
            "忽略大小写重复隐藏同一应用应返回 false 且不重复写入");
        Check(prefs.HiddenAppKeys.Count == 1, "重复隐藏后数量应仍为 1");

        Check(prefs.IsAppHidden(["exe:other.exe", calcKey.ToLowerInvariant()]),
            "IsAppHidden 应忽略大小写匹配任意候选键");
        Check(prefs.IsAppHidden([$"  {calcKey.ToUpperInvariant()}  "]),
            "IsAppHidden 应兼容带空白的候选键");
        Check(!prefs.IsAppHidden(["exe:other.exe", ""]), "未命中的候选键应返回 false");
        Check(!prefs.IsAppHidden([]), "空候选集合应返回 false");

        Check(!prefs.UnhideApp("exe:not-hidden.exe"), "恢复未隐藏的键应返回 false");
        Check(prefs.UnhideApp($" {calcKey.ToUpperInvariant()} "), "按单个键恢复隐藏应忽略大小写并返回 true");
        Check(!prefs.IsAppHidden([calcKey]) && prefs.HiddenAppKeys.Count == 0,
            "恢复后应用不应再处于隐藏状态");

        Check(prefs.HideApp("exe:C:\\Tools\\Alpha.exe") && prefs.HideApp("exe:C:\\Tools\\Beta.exe"),
            "应可连续隐藏多个应用");
        Check(!prefs.UnhideApp(["exe:C:\\Tools\\Gamma.exe"]), "集合恢复未命中任何键时应返回 false");
        Check(prefs.UnhideApp(["exe:C:\\Tools\\Gamma.exe", "EXE:c:\\tools\\alpha.exe"]),
            "集合恢复命中任一键时应移除并返回 true");
        Check(!prefs.IsAppHidden(["exe:C:\\Tools\\Alpha.exe"])
            && prefs.IsAppHidden(["exe:C:\\Tools\\Beta.exe"]),
            "集合恢复应仅移除匹配项，保留其余隐藏项");

        var cleared = prefs.ClearHiddenApps();
        Check(cleared == 1 && prefs.HiddenAppKeys.Count == 0,
            $"ClearHiddenApps 应返回清除数量 1 并清空列表，实际 {cleared}");
        Check(prefs.ClearHiddenApps() == 0, "空列表再次清空应返回 0");

        // Cap enforcement in HideApp
        for (var i = 0; i < LauncherPreferencesState.MaxHiddenAppKeys; i++)
        {
            Check(prefs.HideApp($"exe:C:\\Cap\\App{i:D3}.exe"), $"第 {i + 1} 项未达上限应允许隐藏");
        }
        Check(!prefs.HideApp(@"exe:C:\Cap\Overflow.exe"),
            "达到 MaxHiddenAppKeys 上限时继续 HideApp 应返回 false");
        Check(prefs.HiddenAppKeys.Count == LauncherPreferencesState.MaxHiddenAppKeys
            && prefs.IsAppHidden([@"exe:C:\Cap\App000.exe"])
            && !prefs.IsAppHidden([@"exe:C:\Cap\Overflow.exe"]),
            "达到上限时应保持已有隐藏项不被挤出且不超过上限");
    }

    private static void TestBatchHide()
    {
        var prefs = new LauncherPreferencesState();
        Check(prefs.HideApps([" alpha ", "ALPHA", "beta", ""]) && prefs.HiddenAppKeys.SequenceEqual(["alpha", "beta"]),
            "批量隐藏按应用标识去重，忽略空项");
        prefs.ShowHiddenAppsInSidebar = false;
        Check(prefs.IsAppHidden(["alpha"]) && prefs.IsAppHidden(["beta"]), "关闭侧栏入口不能改变隐藏状态");
        Check(prefs.UnhideApp(["ALPHA", "beta"]) && prefs.HiddenAppKeys.Count == 0,
            "批量恢复应匹配应用的全部别名");
        prefs.HiddenAppKeys = Enumerable.Range(1, LauncherPreferencesState.MaxHiddenAppKeys - 1)
            .Select(i => $"app-{i}").ToList();
        Check(!prefs.HideApps(["a", "b"]) && !prefs.IsAppHidden(["a", "b"]),
            "批量隐藏超过容量时不得只修改部分应用");
        Check(prefs.HideApps(["APP-1", "a"]) && prefs.HiddenAppKeys.Count == LauncherPreferencesState.MaxHiddenAppKeys,
            "批量隐藏只计算新增项");
    }

    private static void TestDefaultsAndLegacyJsonCompatibility()
    {
        var fresh = new LauncherPreferencesState();
        Check(!fresh.HideSystemToolsInOverview && fresh.HiddenAppKeys.Count == 0,
            "新建 LauncherPreferencesState 的 HideSystemToolsInOverview 应默认为 false 且无隐藏应用");

        var defaultState = LocalStateStore.CreateDefault();
        Check(!defaultState.LauncherPreferences.HideSystemToolsInOverview
            && defaultState.LauncherPreferences.HiddenAppKeys.Count == 0,
            "默认 AppState 的总览卡隐藏设置应保持默认关闭且为空");

        var tempDir = Path.Combine(Path.GetTempPath(), "BingLan-LauncherHide-Legacy-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalStateStore(tempDir);
            Directory.CreateDirectory(tempDir);
            var legacyJson = """
                {
                  "SchemaVersion": 84,
                  "LauncherPreferences": {
                    "LastTab": 0,
                    "ShowRecentFiles": true,
                    "AutoFrequentApps": true
                  }
                }
                """;
            File.WriteAllText(store.StatePath, legacyJson);

            var loaded = store.Load();
            Check(loaded.LauncherPreferences.ShowHiddenAppsInSidebar, "升级时默认保留已隐藏入口");
            Check(loaded.SchemaVersion == AppState.CurrentSchemaVersion,
                $"SchemaVersion 应保持 {AppState.CurrentSchemaVersion}");
            Check(!loaded.LauncherPreferences.HideSystemToolsInOverview,
                "旧 JSON 缺失 HideSystemToolsInOverview 时应默认回退为 false");
            Check(loaded.LauncherPreferences.HiddenAppKeys is not null
                && loaded.LauncherPreferences.HiddenAppKeys.Count == 0,
                "旧 JSON 缺失 HiddenAppKeys 时应默认回退为空列表");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void TestLocalStateStoreRoundTrip()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "BingLan-LauncherHide-RoundTrip-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalStateStore(tempDir);
            var state = LocalStateStore.CreateDefault();
            state.LauncherPreferences.HideSystemToolsInOverview = true;
            state.LauncherPreferences.ShowHiddenAppsInSidebar = false;
            state.LauncherPreferences.DefaultTab = LauncherDefaultTab.Pinned;
            state.LauncherPreferences.LastTab = LauncherMainTab.Files;
            state.LauncherPreferences.FavoriteKeys = ["app:a", "app:b", "app:c"];
            Check(state.LauncherPreferences.MoveFavorite(["app:c"], ["app:a"]), "移动固定应用应成功");
            state.LauncherPreferences.HiddenAppKeys =
            [
                "  exe:C:\\Windows\\System32\\notepad.exe  ",
                "EXE:c:\\windows\\system32\\NOTEPAD.EXE",
                "aumid:Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
                "   "
            ];

            store.Save(state);

            var reloaded = new LocalStateStore(tempDir).Load();
            Check(reloaded.LauncherPreferences.ResolveStartTab() == LauncherMainTab.Pinned
                && reloaded.LauncherPreferences.LastTab == LauncherMainTab.Files
                && reloaded.LauncherPreferences.FavoriteKeys.SequenceEqual(["app:c", "app:a", "app:b"]),
                "重新读取后应保留已固定默认页、上次停留页和拖动后的顺序");
            Check(!reloaded.LauncherPreferences.ShowHiddenAppsInSidebar, "重新读取后侧栏入口应保持关闭");
            Check(reloaded.LauncherPreferences.HideSystemToolsInOverview,
                "LocalStateStore 往返后应保留 HideSystemToolsInOverview=true");
            Check(reloaded.LauncherPreferences.HiddenAppKeys.SequenceEqual(
                [
                    @"exe:C:\Windows\System32\notepad.exe",
                    "aumid:Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"
                ]),
                "LocalStateStore 往返后应保留规范化的 HiddenAppKeys");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void TestThemeExportExcludesLauncherHidePreferences()
    {
        var state = LocalStateStore.CreateDefault();
        state.LauncherPreferences.HideSystemToolsInOverview = true;
        state.LauncherPreferences.ShowHiddenAppsInSidebar = false;
        state.LauncherPreferences.HideApp(@"exe:C:\PrivateApps\SecretUtility.exe");
        state.LauncherPreferences.HideApp("aumid:PrivateVendor.HiddenApp_12345!App");
        state.LauncherPreferences.DefaultTab = LauncherDefaultTab.Pinned;
        state.LauncherPreferences.FavoriteKeys = ["aumid:PrivateVendor.PinnedApp_12345!App"];

        var package = ThemeRules.Export(
            state, "隐私隔离验证主题", new ThemeArea(0, 0, 1920, 1040), new Version(0, 9, 0));

        using var stream = new MemoryStream();
        ThemeArchive.Write(stream, package);
        stream.Position = 0;

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var rawJson = new List<string>();
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            var text = reader.ReadToEnd();
            rawJson.Add(text);
            // Validate JSON parses cleanly
            using var _ = JsonDocument.Parse(text);
        }

        var combined = string.Join("\n", rawJson);
        string[] forbidden =
        [
            "HiddenAppKeys",
            "FavoriteKeys",
            "PrivateVendor.PinnedApp",
            "HideSystemToolsInOverview",
            "ShowHiddenAppsInSidebar",
            "SecretUtility",
            "PrivateApps",
            "PrivateVendor.HiddenApp"
        ];
        foreach (var token in forbidden)
        {
            Check(!combined.Contains(token, StringComparison.OrdinalIgnoreCase),
                $"主题导出 JSON 不得泄露总览卡隐藏偏好：{token}");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
