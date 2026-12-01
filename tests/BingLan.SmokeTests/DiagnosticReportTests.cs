using System.IO.Compression;
using BingLan.Core.Services;

namespace BingLan.SmokeTests;

internal static class DiagnosticReportTests
{
    public static void RunAll()
    {
        TestRingBufferCapacityAndOrder();
        TestSanitizeTextRemovesUserNamesAndControlChars();
        TestSummarizeCrashLogKeepsRecentBoundedBlocks();
        TestFormatSummaryAndMailtoLengthBound();
        TestExportZipWhitelistAndSanitization();
    }

    private static void TestRingBufferCapacityAndOrder()
    {
        var ring = new DiagnosticRingBuffer(capacity: 3);
        var t0 = new DateTimeOffset(2026, 12, 1, 14, 0, 0, TimeSpan.FromHours(8));
        ring.Add(t0, "Dock", "first");
        ring.Add(t0.AddSeconds(1), "Tray", "second");
        ring.Add(t0.AddSeconds(2), "Taskbar", "third");
        ring.Add(t0.AddSeconds(3), "Update", "fourth");

        var items = ring.Snapshot();
        Check(items.Count == 3, $"环形缓冲容量应为 3，实际 {items.Count}");
        Check(items[0].Message == "second" && items[1].Message == "third" && items[2].Message == "fourth",
            $"环形缓冲淘汰顺序不正确：{string.Join(",", items.Select(i => i.Message))}");

        ring.Clear();
        Check(ring.Count == 0 && ring.Snapshot().Count == 0, "清空后环形缓冲应为空");
    }

    private static void TestSanitizeTextRemovesUserNamesAndControlChars()
    {
        var raw = "读取失败：C:\\Users\\SecretAlice\\AppData\\Local\\BingLanWidgets\\startup.log 和 D:/Users/Bob/Desktop/a.txt\0\u0007\n第二行";
        var sanitized = DiagnosticReportBuilder.SanitizeText(raw, userProfilePath: @"C:\Users\SecretAlice");

        Check(!sanitized.Contains("SecretAlice", StringComparison.OrdinalIgnoreCase),
            $"脱敏结果仍包含本机用户名：{sanitized}");
        Check(!sanitized.Contains("Bob", StringComparison.OrdinalIgnoreCase),
            $"脱敏结果仍包含其他用户目录名：{sanitized}");
        Check(sanitized.Contains("<USER_DIR>", StringComparison.Ordinal),
            $"应将当前用户目录替换为 <USER_DIR>：{sanitized}");
        Check(sanitized.Contains("<USER>", StringComparison.Ordinal),
            $"应将通用 Users 目录下的用户名替换为 <USER>：{sanitized}");
        Check(!sanitized.Contains('\0') && !sanitized.Contains('\u0007'),
            "脱敏结果不应包含控制字符");
        Check(sanitized.Contains("第二行", StringComparison.Ordinal),
            "脱敏不应破坏正常中文与换行");
    }

    private static void TestSummarizeCrashLogKeepsRecentBoundedBlocks()
    {
        var crashLog = """
            [2026-11-29 10:00:00.000] version=0.8.6 os=Win11 source=Dispatcher thread=1
            System.InvalidOperationException: old crash
               at Frame1()
               at Frame2()
            [2026-11-30 11:00:00.000] version=0.9.0 os=Win11 source=TaskScheduler thread=4
            System.IO.IOException: C:\Users\Alice\file.txt locked
               at FrameA()
               at FrameB()
               at FrameC()
               at FrameD()
               at FrameE()
            [2026-12-01 12:00:00.000] version=0.9.0 os=Win11 source=Startup thread=1
            System.TimeoutException: latest crash
               at FrameX()
            """;

        var entries = DiagnosticReportBuilder.SummarizeCrashLog(
            crashLog,
            maxEntries: 2,
            maxLinesPerEntry: 4,
            userProfilePath: @"C:\Users\Alice");

        Check(entries.Count == 2, $"应保留最近 2 条崩溃摘要，实际 {entries.Count}");
        Check(!entries[0].Contains("old crash", StringComparison.Ordinal), "不应包含更早的崩溃记录");
        Check(!entries[0].Contains("Alice", StringComparison.OrdinalIgnoreCase), "崩溃摘要应脱敏用户名");
        Check(!entries[0].Contains("FrameE", StringComparison.Ordinal), "单条崩溃应限制保留行数");
        Check(entries[1].Contains("latest crash", StringComparison.Ordinal), "应保留最新崩溃记录");
    }

    private static void TestFormatSummaryAndMailtoLengthBound()
    {
        var env = CreateSampleEnv(detailedRecording: true);
        var logs = new DiagnosticLogSections(
            StartupTail: ["2026-12-01 14:00:00.000  [0.9.0]  开机后 30 秒  启动"],
            CrashEntries: [],
            StallTail: ["2026-12-01 14:01:00.000  [0.9.0]  慢段 Dock 玻璃同步 210 毫秒"],
            RecentEvents:
            [
                new DiagnosticEventEntry(env.CapturedAt, "Dock.Wake", "target=QQ.exe path=DirectTray pids=1 result=ok")
            ]);

        var summary = DiagnosticReportBuilder.FormatSummary(env, logs, userProfilePath: @"C:\Users\Alice");
        Check(summary.Contains("=== 冰蓝桌面诊断摘要 ===", StringComparison.Ordinal), "摘要应包含标题");
        Check(summary.Contains("keros68@qq.com", StringComparison.Ordinal), "摘要应包含反馈邮箱");
        Check(summary.Contains("详细录制：已开启", StringComparison.Ordinal), "摘要应反映详细录制状态");
        Check(summary.Contains("2560×1440 @125%", StringComparison.Ordinal), "摘要应包含显示器分辨率与 DPI");
        Check(summary.Contains("Dock.Wake", StringComparison.Ordinal), "摘要应包含诊断事件");

        var hugeSummary = summary + "\n" + new string('测', 4000) + @" C:\Users\Alice\secret";
        var mailto = DiagnosticReportBuilder.BuildMailtoUri("0.9.0", hugeSummary, userProfilePath: @"C:\Users\Alice");
        Check(mailto.StartsWith("mailto:keros68@qq.com?subject=", StringComparison.Ordinal),
            $"mailto 前缀不正确：{mailto[..Math.Min(60, mailto.Length)]}");
        Check(mailto.Length <= 1850, $"mailto 长度应受限防止系统拒绝，实际 {mailto.Length}");
        Check(!mailto.Contains("Alice", StringComparison.OrdinalIgnoreCase), "mailto 正文不应泄露用户名");
    }

    private static void TestExportZipWhitelistAndSanitization()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "BingLan-DiagTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var zipPath = Path.Combine(tempDir, "diag.zip");
            var env = CreateSampleEnv(detailedRecording: true);
            var logs = new Dictionary<string, string?>
            {
                ["startup.log"] = @"2026-12-01 14:00:00  path=C:\Users\Alice\AppData\Local\BingLanWidgets",
                ["diag.log"] = "2026-12-01 14:01:00  [Dock.Wake]  target=QQ.exe result=ok",
                ["widgets.json"] = "{\"greetingName\":\"机密姓名\",\"todos\":[\"私人待办\"]}",
                ["../evil.log"] = "traversal",
                ["Backups/widgets.json"] = "backup"
            };

            DiagnosticReportBuilder.ExportZip(
                zipPath,
                env,
                "摘要内容 C:\\Users\\Alice\\test",
                logs,
                userProfilePath: @"C:\Users\Alice");

            Check(File.Exists(zipPath), "应写出完整诊断压缩包");

            using var archive = ZipFile.OpenRead(zipPath);
            var names = archive.Entries.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Check(names.Contains("summary.txt"), "压缩包应包含 summary.txt");
            Check(names.Contains("environment.json"), "压缩包应包含 environment.json");
            Check(names.Contains("logs/startup.log"), "压缩包应包含白名单日志 startup.log");
            Check(names.Contains("logs/diag.log"), "压缩包应包含白名单日志 diag.log");
            Check(!names.Any(n => n.Contains("widgets.json", StringComparison.OrdinalIgnoreCase)),
                "压缩包绝不能包含 widgets.json");
            Check(!names.Any(n => n.Contains("evil.log", StringComparison.OrdinalIgnoreCase)),
                "压缩包必须拒绝路径穿越文件");
            Check(!names.Any(n => n.Contains("Backups", StringComparison.OrdinalIgnoreCase)),
                "压缩包绝不能包含备份文件");

            var startupEntry = archive.GetEntry("logs/startup.log")!;
            using var reader = new StreamReader(startupEntry.Open());
            var startupContent = reader.ReadToEnd();
            Check(!startupContent.Contains("Alice", StringComparison.OrdinalIgnoreCase),
                $"压缩包内日志必须完成脱敏：{startupContent}");
            Check(startupContent.Contains("<USER_DIR>", StringComparison.Ordinal),
                $"压缩包内日志应替换用户目录：{startupContent}");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static DiagnosticEnvironmentSnapshot CreateSampleEnv(bool detailedRecording) =>
        new(
            AppVersion: "0.9.0",
            OsVersion: "Windows 11 24H2 (26100.3775)",
            Is64BitProcess: true,
            CultureName: "zh-CN",
            OemCodePage: 936,
            IsElevated: false,
            ElevatedHelperEnabled: true,
            ElevatedHelperRunning: true,
            IsRemoteSession: false,
            InteractiveQa: false,
            CapturedAt: new DateTimeOffset(2026, 12, 1, 14, 15, 0, TimeSpan.FromHours(8)),
            Monitors:
            [
                new DiagnosticMonitorInfo(1, true, 2560, 1440, 125, 0, 0, 2560, 1380)
            ],
            DesktopModeSummary: "通透苹果桌面",
            DockSummary: "Bottom/SmartHide",
            TaskbarSummary: "完全隐藏(运行中)",
            TopBarSummary: "FullWidth/ReserveTopEdge",
            CleanDesktopSummary: "开(未归类=开)",
            MultiScreenSummary: "共用桌面",
            GameModeActive: false,
            DetailedRecordingEnabled: detailedRecording,
            ActiveWidgetCount: 4,
            FileBoxCount: 2);

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
