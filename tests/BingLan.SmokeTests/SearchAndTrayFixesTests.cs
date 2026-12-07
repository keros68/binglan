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
