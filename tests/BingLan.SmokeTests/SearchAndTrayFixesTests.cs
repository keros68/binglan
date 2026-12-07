using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

internal static class SearchAndTrayFixesTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void Run()
    {
        TestWindowsIndexQueryAndFallbackRules();
        TestEverythingRequestAndResponseParsing();
        TestLocalFileSearchStatusHints();
        TestTrayPopupMetricsAndShadowFiltering();
        TestTrayMultiInstanceAndDefenderOwnershipRules();
        TestTrayNonMenuChromeAndCandidateStratification();
        TestTrayCanPlaceGraceAndForeignMenuGuardrails();
    }

    private static void TestWindowsIndexQueryAndFallbackRules()
    {
        Assert(LocalFileSearchRules.WindowsIndexTimeoutMilliseconds == 1200
            && LocalFileSearchRules.WindowsIndexCommandTimeoutSeconds >= 2,
            "Windows 索引查询超时应保持 1200ms 有界上限且 ADODB 命令超时不早于外层等待");

        var sql = LocalFileSearchRules.CreateWindowsIndexQuery("年度 报告'_%[");
        Assert(sql.StartsWith("SELECT TOP 128 ", StringComparison.Ordinal)
            && sql.Contains("System.ItemUrl, System.FileAttributes", StringComparison.Ordinal)
            && sql.Contains("scope='file:'", StringComparison.Ordinal)
            && sql.Contains("CONTAINS(System.FileName, '\"年度*\"')", StringComparison.Ordinal)
            && sql.Contains("System.FileName LIKE '%年度%' AND System.FileName LIKE '%报告''[_][%][[]%'", StringComparison.Ordinal),
            "Windows 索引 SQL 应限制返回条数、先按词前缀过滤并正确转义通配符");

        Assert(!LocalFileSearchRules.CreateWindowsIndexQuery("报告", useWordPrefix: false)
                .Contains("CONTAINS", StringComparison.Ordinal),
            "回退子串查询不应带 CONTAINS 词前缀条件");

        var contentLiteral = LocalFileSearchRules.CreateWindowsIndexQuery("content:hello");
        Assert(contentLiteral.Contains("System.FileName LIKE '%content:hello%'", StringComparison.Ordinal)
            && !contentLiteral.Contains("FREETEXT", StringComparison.OrdinalIgnoreCase),
            "查询词应只作为文件名字面量，不得触发文件内容扫描");

        // Single CJK character must NOT add a CONTAINS prefix filter (which would hide mid-word
        // matches like "周报.txt" whenever a prefix hit like "报告.docx" exists); it runs LIKE directly.
        var singleCjk = LocalFileSearchRules.CreateWindowsIndexQuery("报");
        Assert(!singleCjk.Contains("CONTAINS", StringComparison.Ordinal)
            && singleCjk.Contains("System.FileName LIKE '%报%'", StringComparison.Ordinal),
            "单字中文查询应直接执行文件名 LIKE 子串匹配，避免命中前缀后漏掉词中匹配");
        Assert(!LocalFileSearchRules.ShouldFallbackToSubstringScan("报")
            && LocalFileSearchRules.ShouldFallbackToSubstringScan("报告")
            && LocalFileSearchRules.ShouldFallbackToSubstringScan("报a"),
            "单字中文首轮已直接子串匹配不再重复查询，多字中文查询在前缀无结果时应允许回退文件名子串查询");

        // 2-letter pure ASCII alphabetic queries stay false (preserving existing pinyin-initial guard);
        // 3+ char ASCII and 2-char alphanumeric/symbol tokens allow bounded substring fallback.
        Assert(!LocalFileSearchRules.ShouldFallbackToSubstringScan("wx")
            && !LocalFileSearchRules.ShouldFallbackToSubstringScan("WX")
            && !LocalFileSearchRules.ShouldFallbackToSubstringScan(" wx "),
            "2 字母纯 ASCII 拼音首字母查询不应触发全表无索引子串回退");

        Assert(LocalFileSearchRules.ShouldFallbackToSubstringScan("pdf")
            && LocalFileSearchRules.ShouldFallbackToSubstringScan("doc")
            && LocalFileSearchRules.ShouldFallbackToSubstringScan("report")
            && LocalFileSearchRules.ShouldFallbackToSubstringScan("v2")
            && LocalFileSearchRules.ShouldFallbackToSubstringScan("01")
            && LocalFileSearchRules.ShouldFallbackToSubstringScan(".md")
            && LocalFileSearchRules.ShouldFallbackToSubstringScan("wx 2"),
            "3 字符以上 ASCII 及含数字/符号的短文件名查询应在前缀 EOF 时允许回退");

        Assert(!LocalFileSearchRules.ShouldFallbackToSubstringScan("")
            && !LocalFileSearchRules.ShouldFallbackToSubstringScan("   ")
            && !LocalFileSearchRules.ShouldFallbackToSubstringScan("a")
            && !LocalFileSearchRules.ShouldFallbackToSubstringScan("1")
            && !LocalFileSearchRules.ShouldFallbackToSubstringScan("---")
            && !LocalFileSearchRules.ShouldFallbackToSubstringScan("c#"),
            "无有效词前缀的查询首轮已直接执行 LIKE，不应重复触发回退");
    }

    private static void TestEverythingRequestAndResponseParsing()
    {
        var request = LocalFileSearchRules.CreateEverythingRequest(0x1234, 91, "年度 报告");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(0)) == 0x1234
            && BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(4)) == 91
            && BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(8)) == LocalFileSearchRules.EverythingRegexSearchFlag
            && BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(16)) == LocalFileSearchRules.EverythingMaximumCandidates,
            "Everything IPC 请求头字段应完整编码并限制最大候选数");

        var pattern = Encoding.Unicode.GetString(request.AsSpan(20)).TrimEnd('\0');
        Assert(Regex.IsMatch("2026_报告_年度.pdf", pattern)
            && !Regex.IsMatch("2026_年度.pdf", pattern),
            "Everything 多词查询应匹配无序文件名且要求所有词均出现");

        var response = BuildEverythingResponse(("年度报告.pdf", @"D:\资料", 0u), ("年度报告", @"D:\资料", 1u));
        var (status, candidates) = LocalFileSearchRules.ParseEverythingResponse(response);
        Assert(status == EverythingSearchStatus.Available
            && candidates.Count == 2
            && candidates[0].Kind == TopBarSearchItemKind.File
            && candidates[0].Path == @"D:\资料\年度报告.pdf"
            && candidates[1].Kind == TopBarSearchItemKind.Folder
            && candidates[1].Path == @"D:\资料\年度报告",
            "有效的 Everything IPC 回复应解析为 Available 与对应文件/目录候选");

        var (emptyStatus, emptyCandidates) = LocalFileSearchRules.ParseEverythingResponse(new byte[28]);
        Assert(emptyStatus == EverythingSearchStatus.Available && emptyCandidates.Count == 0,
            "有效的零结果回复应标记为 Available 而不是 IpcFailed");

        var (truncatedStatus, _) = LocalFileSearchRules.ParseEverythingResponse(new byte[12]);
        Assert(truncatedStatus == EverythingSearchStatus.IpcFailed, "截断回复应归类为 IpcFailed");

        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(32), uint.MaxValue);
        var (corruptStatus, _) = LocalFileSearchRules.ParseEverythingResponse(response);
        Assert(corruptStatus == EverythingSearchStatus.IpcFailed, "损坏的偏移应归类为 IpcFailed");

        var badName = BuildEverythingResponse((@"sub\evil.txt", @"D:\资料", 0u));
        Assert(LocalFileSearchRules.ParseEverythingResponse(badName).Status == EverythingSearchStatus.IpcFailed,
            "文件名包含路径分隔符时应拒绝并归类为 IpcFailed");
    }

    private static void TestLocalFileSearchStatusHints()
    {
        // 1. Everything enabled + IPC failed (e.g. elevated Everything blocked by UIPI)
        var ipcFailedWithFallback = new LocalFileSearchDiagnostics(
            EverythingEnabled: true,
            EverythingStatus: EverythingSearchStatus.IpcFailed,
            EverythingWindowPresent: true,
            WindowsIndexAvailable: true,
            UsedEverything: false);
        var launcherIpc = LocalFileSearchRules.FormatLauncherStatusHint(0, ipcFailedWithFallback);
        var topBarIpc = LocalFileSearchRules.FormatTopBarStatus(0, false, "必应", true, ipcFailedWithFallback);
        var topBarIpcWithLocal = LocalFileSearchRules.FormatTopBarStatus(2, false, "必应", true, ipcFailedWithFallback);
        Assert(launcherIpc is not null && launcherIpc.Contains("Everything 未响应") && launcherIpc.Contains("Everything Service"),
            $"总览卡应在 Everything IPC 失败时给出管理员/服务提示，实际：{launcherIpc}");
        Assert(topBarIpc.Contains("Everything 未响应") && topBarIpc.Contains("Everything Service") && topBarIpc.Contains("必应"),
            $"顶栏搜索应在 Everything IPC 失败时给出明确提示，实际：{topBarIpc}");
        Assert(topBarIpcWithLocal.Contains("2 个本机结果") && topBarIpcWithLocal.Contains("Everything Service"),
            $"有部分本机结果时顶栏搜索也应提示 Everything IPC 失败，实际：{topBarIpcWithLocal}");

        // 2. Everything running while UseEverything is OFF
        var everythingOffButRunning = new LocalFileSearchDiagnostics(
            EverythingEnabled: false,
            EverythingStatus: EverythingSearchStatus.NotRunning,
            EverythingWindowPresent: true,
            WindowsIndexAvailable: true,
            UsedEverything: false);
        var launcherEnableHint = LocalFileSearchRules.FormatLauncherStatusHint(0, everythingOffButRunning);
        var topBarEnableHint = LocalFileSearchRules.FormatTopBarStatus(0, false, "必应", true, everythingOffButRunning);
        Assert(launcherEnableHint is not null && launcherEnableHint.Contains("启用 Everything") && launcherEnableHint.Contains("Windows 索引"),
            $"未开启 Everything 但检测到运行时应提示可在设置中启用，实际：{launcherEnableHint}");
        Assert(topBarEnableHint.Contains("启用 Everything") && topBarEnableHint.Contains("Windows 索引"),
            $"顶栏搜索应提示开启 Everything，实际：{topBarEnableHint}");
        Assert(LocalFileSearchRules.FormatLauncherStatusHint(3, everythingOffButRunning) is null,
            "已匹配到本地项目且索引正常时总览卡不应额外覆盖状态栏");

        // 3. Windows Search only with empty result
        var windowsOnly = new LocalFileSearchDiagnostics(
            EverythingEnabled: false,
            EverythingStatus: EverythingSearchStatus.NotRunning,
            EverythingWindowPresent: false,
            WindowsIndexAvailable: true,
            UsedEverything: false);
        var launcherWinOnly = LocalFileSearchRules.FormatLauncherStatusHint(0, windowsOnly);
        var topBarWinOnly = LocalFileSearchRules.FormatTopBarStatus(0, false, "必应", true, windowsOnly);
        Assert(launcherWinOnly is not null && launcherWinOnly.Contains("Windows 索引范围"),
            $"仅用 Windows 搜索无结果时应提示 Windows 索引范围，实际：{launcherWinOnly}");
        Assert(topBarWinOnly.Contains("Windows 索引范围"),
            $"顶栏仅用 Windows 搜索无结果时应提示 Windows 索引范围，实际：{topBarWinOnly}");

        // 4. Everything enabled but not running, fell back to Windows Search
        var everythingNotRunning = new LocalFileSearchDiagnostics(
            EverythingEnabled: true,
            EverythingStatus: EverythingSearchStatus.NotRunning,
            EverythingWindowPresent: false,
            WindowsIndexAvailable: true,
            UsedEverything: false);
        var launcherNotRunning = LocalFileSearchRules.FormatLauncherStatusHint(0, everythingNotRunning);
        Assert(launcherNotRunning is not null && launcherNotRunning.Contains("未检测到 Everything") && launcherNotRunning.Contains("Windows 索引范围"),
            $"启用但未运行 Everything 时应说明未检测到并仅查 Windows 索引范围，实际：{launcherNotRunning}");

        // 5. Neither Everything nor Windows Index available
        var noneAvailable = new LocalFileSearchDiagnostics(
            EverythingEnabled: false,
            EverythingStatus: EverythingSearchStatus.NotRunning,
            EverythingWindowPresent: false,
            WindowsIndexAvailable: false,
            UsedEverything: false);
        Assert(LocalFileSearchRules.FormatLauncherStatusHint(0, noneAvailable) == "没有匹配项目，本机索引暂不可用"
            && LocalFileSearchRules.FormatTopBarStatus(0, false, "必应", true, noneAvailable).Contains("本机索引暂不可用"),
            "两种本机文件索引均不可用时应明确提示本机索引暂不可用");

        // 6. Everything succeeded & direct URL priority
        var everythingOk = new LocalFileSearchDiagnostics(
            EverythingEnabled: true,
            EverythingStatus: EverythingSearchStatus.Available,
            EverythingWindowPresent: true,
            WindowsIndexAvailable: false,
            UsedEverything: true);
        Assert(LocalFileSearchRules.FormatLauncherStatusHint(0, everythingOk) is null
            && LocalFileSearchRules.FormatTopBarStatus(0, false, "必应", true, everythingOk) == "本机无匹配 · Enter 用必应搜索"
            && LocalFileSearchRules.FormatTopBarStatus(2, false, "必应", true, everythingOk) == "2 个本机结果 · ↑↓ 选择 · Enter 打开"
            && LocalFileSearchRules.FormatTopBarStatus(0, true, "必应", true, everythingOk) == "Enter 在默认浏览器中打开网址",
            "Everything 正常可用及直接网址场景应保持简洁默认提示");
    }

    private static void TestTrayPopupMetricsAndShadowFiltering()
    {
        const long wsPopup = TrayContextMenuRules.WsPopup;
        const long wsDisabled = TrayContextMenuRules.WsDisabled;
        const long wsThickFrame = TrayContextMenuRules.WsThickFrame;
        const long wsMinMax = TrayContextMenuRules.WsMinimizeBox | TrayContextMenuRules.WsMaximizeBox;
        const long wsExTool = TrayContextMenuRules.WsExToolWindow;
        const long wsExTopmost = TrayContextMenuRules.WsExTopmost;
        const long wsExTransparent = TrayContextMenuRules.WsExTransparent;
        const long wsExApp = TrayContextMenuRules.WsExAppWindow;

        // Compact single-item WeChat 3.x / 4.x "退出" popup menus must be accepted.
        Assert(TrayContextMenuRules.IsMenuShapedPopupMetrics(
                "CMenuWnd", wsPopup, wsExTool | wsExTopmost, false, 48, 22, 1920, 1040, 1.0),
            "微信 3.x 单项「退出」窄短菜单（48x22）应被允许归位");
        Assert(TrayContextMenuRules.IsMenuShapedPopupMetrics(
                "Qt672QWindowPopupDropShadowSaveBits", wsPopup, wsExTool | wsExTopmost, false, 44, 20, 1920, 1040, 1.0),
            "微信 4.x Qt6 带阴影类名的单项菜单（44x20）应被允许归位");

        // Too-small popups or owner-only non-popup windows below threshold must be rejected.
        Assert(!TrayContextMenuRules.IsMenuShapedPopupMetrics(
                "CMenuWnd", wsPopup, wsExTool, false, 40, 22, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsMenuShapedPopupMetrics(
                "CMenuWnd", wsPopup, wsExTool, false, 48, 18, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsMenuShapedPopupMetrics(
                "CustomOwned", 0, 0, true, 52, 22, 1920, 1040, 1.0),
            "过小的辅助浮层或无弹窗/工具窗标志的窄窗口应被拒绝");

        // Shadow, click-through, disabled, tooltip, IME, and drag windows must all be rejected.
        foreach (var helperClass in new[]
                 {
                     "ShadowWnd", "PerryShadowWnd", "CShadowWnd", "WeChatShadowWnd", "SysShadow",
                     "PopupShadowWindow", "tooltips_class32", "sysdragimage", "ForegroundHitTestWindow",
                     "IME", "MSCTFIME UI", "Qt51514QWindowToolTipSaveBits", "Qt672QWindowToolTipDropShadowSaveBits"
                 })
        {
            Assert(TrayContextMenuRules.IsShadowOrHelperWindow(helperClass, wsPopup, wsExTool | wsExTopmost)
                && !TrayContextMenuRules.IsMenuShapedPopupMetrics(
                    helperClass, wsPopup, wsExTool | wsExTopmost, false, 160, 120, 1920, 1040, 1.0),
                $"阴影、提示或辅助窗口 {helperClass} 不得被当作托盘右键菜单");
        }

        Assert(TrayContextMenuRules.IsShadowOrHelperWindow("CMenuWnd", wsPopup, wsExTool | wsExTransparent)
            && !TrayContextMenuRules.IsMenuShapedPopupMetrics(
                "CMenuWnd", wsPopup, wsExTool | wsExTransparent, false, 160, 120, 1920, 1040, 1.0),
            "带 WS_EX_TRANSPARENT 的鼠标穿透覆盖层不得被当作右键菜单");
        Assert(TrayContextMenuRules.IsShadowOrHelperWindow("CMenuWnd", wsPopup | wsDisabled, wsExTool)
            && !TrayContextMenuRules.IsMenuShapedPopupMetrics(
                "CMenuWnd", wsPopup | wsDisabled, wsExTool, false, 160, 120, 1920, 1040, 1.0),
            "带 WS_DISABLED 的不可交互窗口不得被当作右键菜单");

        // Qt popup classification preserves existing assertions and adds DropShadowSaveBits.
        Assert(TrayContextMenuRules.IsQtPopup("Qt6120QWindowPopupSaveBits")
            && TrayContextMenuRules.IsQtPopup("Qt51514QWindowPopupSaveBits")
            && TrayContextMenuRules.IsQtPopup("Qt672QWindowPopupDropShadowSaveBits")
            && !TrayContextMenuRules.IsQtPopup("Qt6120QWindowIcon")
            && !TrayContextMenuRules.IsQtPopup("QtQWindowPopupSaveBits")
            && !TrayContextMenuRules.IsQtPopup("Qt51514QWindowToolTipSaveBits")
            && !TrayContextMenuRules.IsQtPopup("Qt672QWindowToolTipDropShadowSaveBits"),
            "Qt 菜单类名识别应覆盖标准与带阴影弹出菜单并排除主窗和提示窗");

        // Electron narrow tray menu still allowed, wide app window & WS_EX_APPWINDOW still rejected.
        Assert(TrayContextMenuRules.IsMenuShapedPopupMetrics(
                "Chrome_WidgetWin_1", wsPopup | wsThickFrame | wsMinMax, wsExTool, false, 256, 868, 3840, 2034, 1.75)
            && !TrayContextMenuRules.IsMenuShapedPopupMetrics(
                "Chrome_WidgetWin_1", wsPopup | wsThickFrame | wsMinMax, wsExTool, false, 1400, 900, 3840, 2034, 1.75)
            && !TrayContextMenuRules.IsMenuShapedPopupMetrics(
                "Chrome_WidgetWin_1", wsPopup, wsExApp | wsExTool, false, 256, 400, 3840, 2034, 1.75),
            "Electron 窄条托盘菜单规则应保持兼容并拒绝主窗与任务栏窗口");

        Assert(TrayContextMenuRules.GenericMenuTrackAttempts * TrayContextMenuRules.GenericMenuTrackIntervalMs == 1200,
            "通用菜单二次归位跟踪时长应覆盖 1200ms（48 × 25ms）");
    }

    private static void TestTrayMultiInstanceAndDefenderOwnershipRules()
    {
        // Multi-instance WeChat/Weixin: different PID sharing the same executable path matches when !StandardMenusOnly.
        Assert(TrayContextMenuRules.MatchesOwnerProcess(1001, 1001, null, null, standardMenusOnly: false)
            && TrayContextMenuRules.MatchesOwnerProcess(
                1002, 1001, @"C:\Program Files\Tencent\Weixin\Weixin.exe", @"c:\program files\tencent\weixin\weixin.exe",
                standardMenusOnly: false),
            "双开同路径进程（如双微信）应允许按可执行路径匹配同应用弹窗");

        Assert(!TrayContextMenuRules.MatchesOwnerProcess(
                1002, 1001, @"C:\Program Files\Tencent\Weixin\Weixin.exe", @"C:\Program Files\Tencent\Weixin\Weixin.exe",
                standardMenusOnly: true)
            && !TrayContextMenuRules.MatchesOwnerProcess(
                1002, 1001, @"C:\Other\Other.exe", @"C:\Program Files\Tencent\Weixin\Weixin.exe",
                standardMenusOnly: false)
            && !TrayContextMenuRules.MatchesOwnerProcess(0, 1001, @"C:\Program Files\Tencent\Weixin\Weixin.exe",
                @"C:\Program Files\Tencent\Weixin\Weixin.exe", standardMenusOnly: false),
            "StandardMenusOnly、不同路径或零 PID 不得跨进程匹配");

        // Defender (#32768 where info.MenuOwner is another HWND in same PID) & dual-instance #32768.
        Assert(TrayContextMenuRules.MatchesStandardMenuOwner(
                registeredWindow: (nint)100, registeredProcessId: 2000, standardMenusOnly: false,
                menuOwnerWindow: (nint)100, menuOwnerProcessId: 0),
            "精确匹配回调窗口的 #32768 菜单应通过校验");
        Assert(TrayContextMenuRules.MatchesStandardMenuOwner(
                registeredWindow: (nint)100, registeredProcessId: 2000, standardMenusOnly: false,
                menuOwnerWindow: (nint)200, menuOwnerProcessId: 2000),
            "Defender 等应用使用同进程另一窗口弹出 #32768 菜单时应允许归位与跟踪");
        Assert(TrayContextMenuRules.MatchesStandardMenuOwner(
                registeredWindow: (nint)100, registeredProcessId: 2000, standardMenusOnly: false,
                menuOwnerWindow: (nint)300, menuOwnerProcessId: 2001, sameExecutableProcess: true),
            "双开同路径应用的 #32768 菜单应允许归位");

        // System Explorer Bluetooth icon (standardMenusOnly == true) MUST stay strictly bound to registeredWindow.
        Assert(TrayContextMenuRules.MatchesStandardMenuOwner(
                registeredWindow: (nint)100, registeredProcessId: 101, standardMenusOnly: true,
                menuOwnerWindow: (nint)100, menuOwnerProcessId: 101)
            && !TrayContextMenuRules.MatchesStandardMenuOwner(
                registeredWindow: (nint)100, registeredProcessId: 101, standardMenusOnly: true,
                menuOwnerWindow: (nint)200, menuOwnerProcessId: 101, sameExecutableProcess: true)
            && !TrayContextMenuRules.MatchesStandardMenuOwner(
                registeredWindow: (nint)100, registeredProcessId: 2000, standardMenusOnly: false,
                menuOwnerWindow: 0, menuOwnerProcessId: 2000)
            && !TrayContextMenuRules.MatchesStandardMenuOwner(
                registeredWindow: 0, registeredProcessId: 2000, standardMenusOnly: false,
                menuOwnerWindow: (nint)100, menuOwnerProcessId: 2000),
            "系统 Explorer 蓝牙等 StandardMenusOnly 图标及空句柄必须保持严格窗口校验");
    }

    private static void TestTrayNonMenuChromeAndCandidateStratification()
    {
        const long wsPopup = TrayContextMenuRules.WsPopup;
        const long wsExTool = TrayContextMenuRules.WsExToolWindow;
        const long wsExTopmost = TrayContextMenuRules.WsExTopmost;

        // Expanded IsNonMenuChrome classes (PR #65 shell/IME/drag/state chrome + existing filters).
        foreach (var chromeClass in new[]
                 {
                     "", "OimeCandidate", "OimeUIWindow", "IME", "MSCTFIME UI",
                     "tooltips_class32", "sysdragimage", "ForegroundHitTestWindow", "DragWindow",
                     "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
                     "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW",
                     "TaskListThumbnailWnd", "MultitaskingViewFrame", "XamlExplorerHostIslandWindow",
                     "Windows.UI.Core.CoreWindow", "ApplicationFrameWindow",
                     "Shell_InputSwitchTopLevelWindow", "LegacyIContextMenuStateWindow"
                 })
        {
            Assert(TrayContextMenuRules.IsNonMenuChrome(chromeClass)
                && TrayContextMenuRules.IsShadowOrHelperWindow(chromeClass, wsPopup, wsExTool | wsExTopmost)
                && !TrayContextMenuRules.IsMenuShapedPopupMetrics(
                    chromeClass, wsPopup, wsExTool | wsExTopmost, false, 180, 140, 1920, 1040, 1.0),
                $"非菜单系统壳层/输入法/拖拽辅助类 {chromeClass} 必须被 IsNonMenuChrome 与弹窗筛选拒绝");
        }
        Assert(TrayContextMenuRules.IsNonMenuChrome(null), "null 类名应归类为非菜单壳层");

        foreach (var menuClass in new[]
                 {
                     "#32768", "Qt672QWindowPopupSaveBits", "Qt672QWindowPopupDropShadowSaveBits",
                     "OneDriveReactNativeWin32WindowClass", "LenovoTrayMenuV2", "MenuWnd",
                     "CMenuWnd", "Chrome_WidgetWin_1", "Xaml_WindowedPopupClass", "oimeLowercaseCustom"
                 })
        {
            Assert(!TrayContextMenuRules.IsNonMenuChrome(menuClass),
                $"真实菜单类 {menuClass} 不应被误判为非菜单系统壳层");
        }

        // Strong vs Weak menu class stratification.
        Assert(TrayContextMenuRules.IsStrongMenuClass("#32768")
            && TrayContextMenuRules.IsStrongMenuClass("Qt51514QWindowPopupSaveBits")
            && TrayContextMenuRules.IsStrongMenuClass("Qt672QWindowPopupDropShadowSaveBits")
            && TrayContextMenuRules.IsStrongMenuClass("OneDriveReactNativeWin32WindowClass")
            && TrayContextMenuRules.IsStrongMenuClass("LenovoTrayMenuV2")
            && TrayContextMenuRules.IsStrongMenuClass("MenuWnd"),
            "#32768、Qt 弹出菜单与已知应用专用菜单类应归类为强信号");
        Assert(!TrayContextMenuRules.IsStrongMenuClass("CMenuWnd")
            && !TrayContextMenuRules.IsStrongMenuClass("Chrome_WidgetWin_1")
            && !TrayContextMenuRules.IsStrongMenuClass("Xaml_WindowedPopupClass")
            && !TrayContextMenuRules.IsStrongMenuClass("Qt672QWindowToolTipSaveBits")
            && !TrayContextMenuRules.IsStrongMenuClass("Qt6120QWindowIcon"),
            "未知形状匹配类及非菜单类应归类为弱信号");

        // ResolveAmbiguousCandidates:
        // 1. Empty and single-candidate inputs.
        Assert(TrayContextMenuRules.ResolveAmbiguousCandidates([]).Count == 0,
            "空候选集应返回空");
        var singleWeak = new TrayContextMenuRules.UnclaimedMenuCandidate((nint)1, 100, 10, "CMenuWnd", IsStrong: false);
        var singleResolved = TrayContextMenuRules.ResolveAmbiguousCandidates([singleWeak]);
        Assert(singleResolved.Count == 1 && singleResolved[0].Window == (nint)1,
            "单个候选应直接保留");

        // 2. Strong beats weak (across different PIDs and within same PID).
        var strongA = new TrayContextMenuRules.UnclaimedMenuCandidate((nint)10, 100, 11, "#32768", IsStrong: true);
        var strongA2 = new TrayContextMenuRules.UnclaimedMenuCandidate((nint)11, 100, 12, "Qt672QWindowPopupDropShadowSaveBits", IsStrong: true);
        var strongB = new TrayContextMenuRules.UnclaimedMenuCandidate((nint)20, 200, 21, "MenuWnd", IsStrong: true);
        var weakA = new TrayContextMenuRules.UnclaimedMenuCandidate((nint)30, 100, 13, "CMenuWnd", IsStrong: false);
        var weakA2 = new TrayContextMenuRules.UnclaimedMenuCandidate((nint)31, 100, 14, "Chrome_WidgetWin_1", IsStrong: false);
        var weakB = new TrayContextMenuRules.UnclaimedMenuCandidate((nint)40, 200, 22, "UnknownPopup", IsStrong: false);

        var strongOverWeakCrossPid = TrayContextMenuRules.ResolveAmbiguousCandidates([weakB, strongA]);
        Assert(strongOverWeakCrossPid.Count == 1 && strongOverWeakCrossPid[0].Window == strongA.Window,
            "不同进程同时出现强/弱候选时，强信号菜单应胜出而不被弱候选一票否决");

        var strongOverWeakSamePid = TrayContextMenuRules.ResolveAmbiguousCandidates([weakA, strongA]);
        Assert(strongOverWeakSamePid.Count == 1 && strongOverWeakSamePid[0].Window == strongA.Window,
            "同进程同时出现强/弱候选时，应仅保留强信号候选");

        // 3. Multi-PID strong candidates abort safely.
        Assert(TrayContextMenuRules.ResolveAmbiguousCandidates([strongA, strongB]).Count == 0
            && TrayContextMenuRules.ResolveAmbiguousCandidates([strongA, strongB, weakA]).Count == 0,
            "多个强信号菜单分属不同进程时必须安全放弃本轮");

        // 4. Multi-PID weak candidates abort safely.
        Assert(TrayContextMenuRules.ResolveAmbiguousCandidates([weakA, weakB]).Count == 0,
            "仅弱候选且分属不同进程时必须安全放弃本轮");

        // 5. Same-PID candidates (strong or weak) are preserved.
        var samePidStrong = TrayContextMenuRules.ResolveAmbiguousCandidates([strongA, strongA2, weakB]);
        Assert(samePidStrong.Count == 2
            && samePidStrong[0].Window == strongA.Window
            && samePidStrong[1].Window == strongA2.Window,
            "同进程的多个强信号候选应全部保留并剔除弱候选");

        var samePidWeak = TrayContextMenuRules.ResolveAmbiguousCandidates([weakA, weakA2]);
        Assert(samePidWeak.Count == 2
            && samePidWeak[0].Window == weakA.Window
            && samePidWeak[1].Window == weakA2.Window,
            "同进程的多个弱候选应保留");

        // Weak candidates in WatchUnclaimedMenuAsync must belong to foreground process; strong bypasses foreground gate.
        Assert(TrayContextMenuRules.CanAcceptUnclaimedCandidate(isStrong: true, candidateProcessId: 100, foregroundProcessId: 200)
            && TrayContextMenuRules.CanAcceptUnclaimedCandidate(isStrong: true, candidateProcessId: 100, foregroundProcessId: 0)
            && TrayContextMenuRules.CanAcceptUnclaimedCandidate(isStrong: false, candidateProcessId: 100, foregroundProcessId: 100)
            && !TrayContextMenuRules.CanAcceptUnclaimedCandidate(isStrong: false, candidateProcessId: 100, foregroundProcessId: 200)
            && !TrayContextMenuRules.CanAcceptUnclaimedCandidate(isStrong: false, candidateProcessId: 100, foregroundProcessId: 0)
            && !TrayContextMenuRules.CanAcceptUnclaimedCandidate(isStrong: false, candidateProcessId: 0, foregroundProcessId: 0),
            "未认领路径中弱候选必须属于当前前台进程，强信号候选允许直接处理");
    }

    private static void TestTrayCanPlaceGraceAndForeignMenuGuardrails()
    {
        const long wsPopup = TrayContextMenuRules.WsPopup;
        const long wsChild = TrayContextMenuRules.WsChild;
        const long wsCaption = TrayContextMenuRules.WsCaption;
        const long wsThickFrame = TrayContextMenuRules.WsThickFrame;
        const long wsDisabled = TrayContextMenuRules.WsDisabled;
        const long wsExTool = TrayContextMenuRules.WsExToolWindow;
        const long wsExTopmost = TrayContextMenuRules.WsExTopmost;
        const long wsExTransparent = TrayContextMenuRules.WsExTransparent;
        const long wsExApp = TrayContextMenuRules.WsExAppWindow;

        // 150ms CanPlace grace rules.
        Assert(TrayContextMenuRules.CanPlaceGraceMs == 150
            && TrayContextMenuRules.ForeignMenuFallbackWindowMs == 600,
            "CanPlace 宽限阈值应为 150ms，跨进程回退窗口应为 600ms");
        Assert(!TrayContextMenuRules.CanUseCanPlaceGraceFallback("#32768", standardMenusOnly: false, isNewlyAppeared: true, elapsedSinceFirstObservedMs: 149)
            && TrayContextMenuRules.CanUseCanPlaceGraceFallback("#32768", standardMenusOnly: false, isNewlyAppeared: true, elapsedSinceFirstObservedMs: 150)
            && TrayContextMenuRules.CanUseCanPlaceGraceFallback("Qt672QWindowPopupSaveBits", standardMenusOnly: false, isNewlyAppeared: true, elapsedSinceFirstObservedMs: 180)
            && !TrayContextMenuRules.CanUseCanPlaceGraceFallback("#32768", standardMenusOnly: false, isNewlyAppeared: false, elapsedSinceFirstObservedMs: 300)
            && !TrayContextMenuRules.CanUseCanPlaceGraceFallback("", standardMenusOnly: false, isNewlyAppeared: true, elapsedSinceFirstObservedMs: 300)
            && TrayContextMenuRules.CanUseCanPlaceGraceFallback("#32768", standardMenusOnly: true, isNewlyAppeared: true, elapsedSinceFirstObservedMs: 150)
            && !TrayContextMenuRules.CanUseCanPlaceGraceFallback("Qt672QWindowPopupSaveBits", standardMenusOnly: true, isNewlyAppeared: true, elapsedSinceFirstObservedMs: 200)
            && !TrayContextMenuRules.CanUseCanPlaceGraceFallback("MenuWnd", standardMenusOnly: true, isNewlyAppeared: true, elapsedSinceFirstObservedMs: 200),
            "CanPlace 150ms 宽限回退应仅对新出现菜单生效且严格遵守 StandardMenusOnly 约束");

        // IsStrictMenuCandidateMetrics guardrails.
        Assert(TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup, wsExTool, null, 240, 320, 1920, 1040, 1.0)
            && TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup, wsExTopmost, "VendorHiddenHost", 864, 728, 1920, 1040, 1.0)
            && TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Chrome_WidgetWin_1", wsPopup, wsExTool | wsExTopmost, null, 260, 420, 1920, 1040, 1.0),
            "严格菜单候选应接受符合工具/置顶样式与 45%x70% 尺寸上限的弹出菜单");

        Assert(!TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup, 0, "VendorHiddenHost", 240, 320, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup | wsCaption, wsExTool | wsExTopmost, null, 240, 320, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Chrome_WidgetWin_1", wsPopup | wsThickFrame, wsExTool | wsExTopmost, null, 240, 320, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup | wsChild, wsExTool | wsExTopmost, null, 240, 320, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup, wsExTool | wsExApp, null, 240, 320, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup, wsExTool | wsExTransparent, null, 240, 320, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup | wsDisabled, wsExTool, null, 240, 320, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup, wsExTool | wsExTopmost, "Shell_TrayWnd", 240, 320, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup, wsExTool | wsExTopmost, "Shell_SecondaryTrayWnd", 240, 320, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup, wsExTool | wsExTopmost, null, 865, 320, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup, wsExTool | wsExTopmost, null, 240, 729, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Xaml_WindowedPopupClass", wsPopup, wsExTool | wsExTopmost, null, 40, 20, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "OimeCandidate", wsPopup, wsExTool | wsExTopmost, null, 240, 320, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "Windows.UI.Core.CoreWindow", wsPopup, wsExTool | wsExTopmost, null, 240, 320, 1920, 1040, 1.0)
            && !TrayContextMenuRules.IsStrictMenuCandidateMetrics(
                "SysShadow", wsPopup, wsExTool | wsExTopmost, null, 240, 320, 1920, 1040, 1.0),
            "严格菜单候选必须拒绝普通窗体、带标题/粗边框/子窗/任务栏按钮样式、任务栏宿主、超尺寸及壳层阴影窗口");

        // Same-directory helper.
        Assert(TrayContextMenuRules.HasSameExecutableDirectory(
                @"C:\Program Files\Vendor\App\MenuHost.exe",
                @"c:\program files\vendor\app\TrayIcon.exe")
            && !TrayContextMenuRules.HasSameExecutableDirectory(
                @"C:\Program Files\Vendor\Other\MenuHost.exe",
                @"C:\Program Files\Vendor\App\TrayIcon.exe")
            && !TrayContextMenuRules.HasSameExecutableDirectory("MenuHost.exe", "TrayIcon.exe")
            && !TrayContextMenuRules.HasSameExecutableDirectory(null, @"C:\Program Files\Vendor\App\TrayIcon.exe"),
            "同目录校验应不区分大小写且拒绝空目录或不同目录");

        // SelectForeignMenuCandidate 6-guardrail verification.
        const uint ownPid = 9000;
        const string ownerExe = @"C:\Program Files\Vendor\App\TrayIcon.exe";
        var fgCandidate = new TrayContextMenuRules.ForeignMenuCandidate(
            (nint)0x101, ProcessId: 3001, ClassName: "Xaml_WindowedPopupClass",
            ExecutablePath: @"C:\Windows\SystemApps\Host.exe", PassesStrictCriteria: true);
        var sameDirCandidate = new TrayContextMenuRules.ForeignMenuCandidate(
            (nint)0x102, ProcessId: 3002, ClassName: "VendorMenuHost",
            ExecutablePath: @"c:\program files\vendor\app\HelperMenu.exe", PassesStrictCriteria: true);
        var nativeMenuCandidate = new TrayContextMenuRules.ForeignMenuCandidate(
            (nint)0x103, ProcessId: 3003, ClassName: "#32768",
            ExecutablePath: @"C:\Other\Helper.exe", PassesStrictCriteria: false);
        var unrelatedCandidate = new TrayContextMenuRules.ForeignMenuCandidate(
            (nint)0x104, ProcessId: 3004, ClassName: "VendorMenuHost",
            ExecutablePath: @"C:\Other\Random.exe", PassesStrictCriteria: true);
        var nonStrictCandidate = new TrayContextMenuRules.ForeignMenuCandidate(
            (nint)0x105, ProcessId: 3001, ClassName: "VendorMenuHost",
            ExecutablePath: @"C:\Program Files\Vendor\App\Doc.exe", PassesStrictCriteria: false);
        var ownPidCandidate = new TrayContextMenuRules.ForeignMenuCandidate(
            (nint)0x106, ProcessId: ownPid, ClassName: "Xaml_WindowedPopupClass",
            ExecutablePath: ownerExe, PassesStrictCriteria: true);
        var chromeCandidate = new TrayContextMenuRules.ForeignMenuCandidate(
            (nint)0x107, ProcessId: 3001, ClassName: "ApplicationFrameWindow",
            ExecutablePath: ownerExe, PassesStrictCriteria: true);

        // Guardrail (a): 600ms window boundary.
        Assert(TrayContextMenuRules.SelectForeignMenuCandidate([fgCandidate], ownPid, 3001, ownerExe, elapsedSinceInvokeMs: 0) == (nint)0x101
            && TrayContextMenuRules.SelectForeignMenuCandidate([fgCandidate], ownPid, 3001, ownerExe, elapsedSinceInvokeMs: 600) == (nint)0x101
            && TrayContextMenuRules.SelectForeignMenuCandidate([fgCandidate], ownPid, 3001, ownerExe, elapsedSinceInvokeMs: 601) == 0
            && TrayContextMenuRules.SelectForeignMenuCandidate([fgCandidate], ownPid, 3001, ownerExe, elapsedSinceInvokeMs: -1) == 0,
            "跨进程回退必须严格限制在调用完成后 0~600ms 窗口内");

        // Guardrail (b): foreground OR same directory gate.
        Assert(TrayContextMenuRules.SelectForeignMenuCandidate([fgCandidate], ownPid, foregroundProcessId: 3001, ownerExe, 200) == (nint)0x101
            && TrayContextMenuRules.SelectForeignMenuCandidate([sameDirCandidate], ownPid, foregroundProcessId: 9999, ownerExe, 200) == (nint)0x102
            && TrayContextMenuRules.SelectForeignMenuCandidate([unrelatedCandidate], ownPid, foregroundProcessId: 9999, ownerExe, 200) == 0
            && TrayContextMenuRules.SelectForeignMenuCandidate([fgCandidate], ownPid, foregroundProcessId: 0, ownerExe, 200) == 0,
            "跨进程候选必须命中当前前台进程或与原托盘进程同目录，否则不得选取");

        // Guardrail (c): globally unique among qualifying foreign candidates (never pick first by Z-order).
        var secondSameDir = sameDirCandidate with { Window = (nint)0x109 };
        Assert(TrayContextMenuRules.SelectForeignMenuCandidate([fgCandidate, sameDirCandidate], ownPid, foregroundProcessId: 3001, ownerExe, 200) == 0
            && TrayContextMenuRules.SelectForeignMenuCandidate([sameDirCandidate, secondSameDir], ownPid, foregroundProcessId: 9999, ownerExe, 200) == 0
            && TrayContextMenuRules.SelectForeignMenuCandidate([sameDirCandidate, sameDirCandidate], ownPid, foregroundProcessId: 9999, ownerExe, 200) == (nint)0x102,
            "存在两个及以上不同合格跨进程候选时必须返回 0，不得按 Z 序猜第一个");

        // Non-qualifying noise alongside a single qualifying candidate does not trigger false ambiguity.
        Assert(TrayContextMenuRules.SelectForeignMenuCandidate(
                [unrelatedCandidate, nonStrictCandidate, ownPidCandidate, chromeCandidate, sameDirCandidate],
                ownPid, foregroundProcessId: 3001, ownerExe, 200) == (nint)0x102,
            "过滤掉不合格噪声后仅剩唯一合格跨进程候选时应准确选中");

        // Guardrail (d) & StandardMenusOnly gate: #32768 allowed without PassesStrictCriteria; StandardMenusOnly always blocked.
        Assert(TrayContextMenuRules.SelectForeignMenuCandidate([nativeMenuCandidate], ownPid, foregroundProcessId: 3003, ownerExe, 200) == (nint)0x103
            && TrayContextMenuRules.SelectForeignMenuCandidate([fgCandidate], ownPid, foregroundProcessId: 3001, ownerExe, 200, standardMenusOnly: true) == 0
            && TrayContextMenuRules.SelectForeignMenuCandidate([ownPidCandidate], ownPid, foregroundProcessId: ownPid, ownerExe, 200) == 0
            && TrayContextMenuRules.SelectForeignMenuCandidate([nonStrictCandidate], ownPid, foregroundProcessId: 3001, ownerExe, 200) == 0
            && TrayContextMenuRules.SelectForeignMenuCandidate([chromeCandidate], ownPid, foregroundProcessId: 3001, ownerExe, 200) == 0,
            "#32768 跨进程菜单应允许放行，StandardMenusOnly、自身进程、非严格弹窗及系统壳层窗口必须被拦截");

        // Shared Windows system directories (%SystemRoot%, System32, SysWOW64) must not match by directory alone.
        Assert(TrayContextMenuRules.IsSharedSystemDirectory(@"C:\Windows\System32\SecurityHealthSystray.exe")
            && TrayContextMenuRules.IsSharedSystemDirectory(@"c:\windows\syswow64\Helper.exe")
            && TrayContextMenuRules.IsSharedSystemDirectory(@"C:\Windows\explorer.exe")
            && !TrayContextMenuRules.IsSharedSystemDirectory(@"C:\Windows\SystemApps\Host\Menu.exe")
            && !TrayContextMenuRules.IsSharedSystemDirectory(ownerExe),
            "Windows 共享系统根目录应被识别，独立应用目录与 SystemApps 子目录不受误伤");
        const string defenderExe = @"C:\Windows\System32\SecurityHealthSystray.exe";
        var unrelatedSystem32Candidate = new TrayContextMenuRules.ForeignMenuCandidate(
            (nint)0x10A, ProcessId: 3010, ClassName: "VendorMenuHost",
            ExecutablePath: @"C:\Windows\System32\OtherTool.exe", PassesStrictCriteria: true);
        Assert(TrayContextMenuRules.SelectForeignMenuCandidate(
                [unrelatedSystem32Candidate], ownPid, foregroundProcessId: 9999, defenderExe, 200) == 0
            && TrayContextMenuRules.SelectForeignMenuCandidate(
                [unrelatedSystem32Candidate], ownPid, foregroundProcessId: 3010, defenderExe, 200) == (nint)0x10A,
            "共享系统目录内的托盘进程不得仅凭同目录命中非前台跨进程弹窗，但仍允许命中当前前台进程");
    }

    private static byte[] BuildEverythingResponse(params (string Name, string Directory, uint Flags)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);
        writer.Write(new byte[28 + entries.Length * 12]);
        var offsets = new (uint NameOffset, uint DirOffset)[entries.Length];
        for (var i = 0; i < entries.Length; i++)
        {
            var nameOffset = (uint)stream.Position;
            writer.Write(Encoding.Unicode.GetBytes(entries[i].Name + '\0'));
            var dirOffset = (uint)stream.Position;
            writer.Write(Encoding.Unicode.GetBytes(entries[i].Directory + '\0'));
            offsets[i] = (nameOffset, dirOffset);
        }
        var buffer = stream.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(20), (uint)entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            var entrySpan = buffer.AsSpan(28 + i * 12, 12);
            BinaryPrimitives.WriteUInt32LittleEndian(entrySpan, entries[i].Flags);
            BinaryPrimitives.WriteUInt32LittleEndian(entrySpan[4..], offsets[i].NameOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(entrySpan[8..], offsets[i].DirOffset);
        }
        return buffer;
    }
}
