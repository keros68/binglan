using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BingLan.Core.Services;

/// <summary>One connected monitor's DPI and work-area summary for diagnostics (no device serials).</summary>
public sealed record DiagnosticMonitorInfo(
    int Index,
    bool IsPrimary,
    int Width,
    int Height,
    int DpiPercent,
    int WorkLeft,
    int WorkTop,
    int WorkWidth,
    int WorkHeight);

/// <summary>
/// Privacy-safe snapshot of the runtime environment and active feature modes.
/// Excludes personal data (name, city, todos, notes, custom paths, window titles).
/// </summary>
public sealed record DiagnosticEnvironmentSnapshot(
    string AppVersion,
    string OsVersion,
    bool Is64BitProcess,
    string CultureName,
    int OemCodePage,
    bool IsElevated,
    bool ElevatedHelperEnabled,
    bool ElevatedHelperRunning,
    bool IsRemoteSession,
    bool InteractiveQa,
    DateTimeOffset CapturedAt,
    IReadOnlyList<DiagnosticMonitorInfo> Monitors,
    string DesktopModeSummary,
    string DockSummary,
    string TaskbarSummary,
    string TopBarSummary,
    string CleanDesktopSummary,
    string MultiScreenSummary,
    bool GameModeActive,
    bool DetailedRecordingEnabled,
    int ActiveWidgetCount,
    int FileBoxCount);

/// <summary>One structured diagnostic trace entry (process/class/state only, never window titles or user paths).</summary>
public sealed record DiagnosticEventEntry(
    DateTimeOffset Timestamp,
    string Category,
    string Message);

/// <summary>Sanitized excerpts from local logs and in-memory trace buffer used to render a copyable summary.</summary>
public sealed record DiagnosticLogSections(
    IReadOnlyList<string> StartupTail,
    IReadOnlyList<string> CrashEntries,
    IReadOnlyList<string> StallTail,
    IReadOnlyList<DiagnosticEventEntry> RecentEvents);

/// <summary>Thread-safe bounded ring buffer for runtime diagnostic events.</summary>
public sealed class DiagnosticRingBuffer
{
    private readonly object _gate = new();
    private readonly DiagnosticEventEntry[] _items;
    private int _next;
    private int _count;

    public DiagnosticRingBuffer(int capacity = 200)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }
        _items = new DiagnosticEventEntry[capacity];
    }

    public int Capacity => _items.Length;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    public void Add(DateTimeOffset timestamp, string category, string message)
    {
        if (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        lock (_gate)
        {
            _items[_next] = new DiagnosticEventEntry(timestamp, category.Trim(), message.Trim());
            _next = (_next + 1) % _items.Length;
            if (_count < _items.Length)
            {
                _count++;
            }
        }
    }

    public IReadOnlyList<DiagnosticEventEntry> Snapshot()
    {
        lock (_gate)
        {
            if (_count == 0)
            {
                return [];
            }

            var result = new DiagnosticEventEntry[_count];
            var start = (_next - _count + _items.Length) % _items.Length;
            for (var i = 0; i < _count; i++)
            {
                result[i] = _items[(start + i) % _items.Length];
            }
            return result;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_items);
            _next = 0;
            _count = 0;
        }
    }
}

/// <summary>
/// Sanitizes local diagnostic logs, formats concise copyable summaries for chat/issue reports,
/// builds bounded mailto links, and writes whitelist-checked diagnostic zip archives.
/// </summary>
public static partial class DiagnosticReportBuilder
{
    public const string FeedbackEmail = "keros68@qq.com";
    private const int MaxMailtoUriLength = 1850;

    private static readonly HashSet<string> AllowedLogFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "startup.log",
        "crash.log",
        "stall.log",
        "diag.log",
        "diag.prev.log",
        "update-status.log"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [GeneratedRegex(@"(?<prefix>[A-Za-z]:[\\/]+Users[\\/]+)[^\\/\r\n""'<>|]+(?=[\\/])", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsUserProfileSegmentRegex();

    [GeneratedRegex(@"(?<prefix>[A-Za-z]:[\\/]+Users[\\/]+)[^\\/\r\n\s""'<>|]+", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsUserProfileRegex();

    [GeneratedRegex(@"(?<prefix>[A-Za-z]:[\\/]+Documents and Settings[\\/]+)[^\\/\r\n""'<>|]+(?=[\\/])", RegexOptions.IgnoreCase)]
    private static partial Regex LegacyUserProfileSegmentRegex();

    [GeneratedRegex(@"(?<prefix>[A-Za-z]:[\\/]+Documents and Settings[\\/]+)[^\\/\r\n\s""'<>|]+", RegexOptions.IgnoreCase)]
    private static partial Regex LegacyUserProfileRegex();

    [GeneratedRegex(@"(?<quote>[""'])(?<prefix><USER_DIR>|[A-Za-z]:[\\/]+(?:Users|Documents and Settings)[\\/]+<USER>)[\\/][^""'\r\n]+(?=\k<quote>)", RegexOptions.IgnoreCase)]
    private static partial Regex QuotedUserSubPathRegex();

    [GeneratedRegex(@"(?<prefix><USER_DIR>|[A-Za-z]:[\\/]+(?:Users|Documents and Settings)[\\/]+<USER>)[\\/][^\r\n\s""'<>|，。；：！？]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserSubPathRegex();

    [GeneratedRegex(@"(?<quote>[""'])[A-Za-z]:[\\/][^""'\r\n]+(?=\k<quote>)", RegexOptions.IgnoreCase)]
    private static partial Regex QuotedLocalPathRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])[A-Za-z]:[\\/][^\r\n\s""'<>|，。；：！？]+", RegexOptions.IgnoreCase)]
    private static partial Regex LocalPathRegex();

    [GeneratedRegex(@"(?<quote>[""'])\\\\[^\\/\r\n\s""'<>|]+[\\/][^""'\r\n]+(?=\k<quote>)")]
    private static partial Regex QuotedUncPathRegex();

    [GeneratedRegex(@"\\\\[^\\/\r\n\s""'<>|]+[\\/][^\r\n\s""'<>|，。；：！？]+")]
    private static partial Regex UncPathRegex();

    [GeneratedRegex(@"^\[\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}")]
    private static partial Regex CrashEntryHeaderRegex();

    public static bool IsAllowedLogFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        if (fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        return AllowedLogFileNames.Contains(fileName);
    }

    /// <summary>
    /// Removes Windows user profile directory names and control characters so text can be
    /// safely pasted in public chats/issues or emailed without leaking local usernames.
    /// </summary>
    public static string SanitizeText(string? text, string? userProfilePath = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = text;
        if (!string.IsNullOrWhiteSpace(userProfilePath))
        {
            var trimmed = userProfilePath.TrimEnd('\\', '/');
            if (trimmed.Length > 0)
            {
                result = result.Replace(trimmed, "<USER_DIR>", StringComparison.OrdinalIgnoreCase);
                var forward = trimmed.Replace('\\', '/');
                if (!string.Equals(forward, trimmed, StringComparison.Ordinal))
                {
                    result = result.Replace(forward, "<USER_DIR>", StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        result = WindowsUserProfileSegmentRegex().Replace(result, "${prefix}<USER>");
        result = WindowsUserProfileRegex().Replace(result, "${prefix}<USER>");
        result = LegacyUserProfileSegmentRegex().Replace(result, "${prefix}<USER>");
        result = LegacyUserProfileRegex().Replace(result, "${prefix}<USER>");
        result = QuotedUserSubPathRegex().Replace(result, "${quote}${prefix}\\<PATH>");
        result = UserSubPathRegex().Replace(result, "${prefix}\\<PATH>");
        result = QuotedUncPathRegex().Replace(result, "${quote}<UNC_PATH>");
        result = UncPathRegex().Replace(result, "<UNC_PATH>");
        result = QuotedLocalPathRegex().Replace(result, match =>
            match.Value.Contains("<USER>", StringComparison.Ordinal) ? match.Value : $"{match.Groups["quote"].Value}<LOCAL_PATH>");
        result = LocalPathRegex().Replace(result, match =>
            match.Value.Contains("<USER>", StringComparison.Ordinal) ? match.Value : "<LOCAL_PATH>");

        var cleaned = new StringBuilder(result.Length);
        foreach (var ch in result)
        {
            if (ch == '\r' || ch == '\n' || ch == '\t' || !char.IsControl(ch))
            {
                cleaned.Append(ch);
            }
        }
        return cleaned.ToString();
    }

    public static IReadOnlyList<string> TailLines(
        string? content,
        int maxLines,
        int maxLineLength = 220,
        string? userProfilePath = null)
    {
        if (string.IsNullOrWhiteSpace(content) || maxLines <= 0)
        {
            return [];
        }

        var sanitized = SanitizeText(content, userProfilePath);
        var rawLines = sanitized.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var nonEmpty = new List<string>();
        foreach (var raw in rawLines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            nonEmpty.Add(TruncateLine(line, maxLineLength));
        }

        if (nonEmpty.Count <= maxLines)
        {
            return nonEmpty;
        }

        return nonEmpty.GetRange(nonEmpty.Count - maxLines, maxLines);
    }

    public static IReadOnlyList<string> SummarizeCrashLog(
        string? crashLogContent,
        int maxEntries = 2,
        int maxLinesPerEntry = 5,
        int maxLineLength = 220,
        string? userProfilePath = null)
    {
        if (string.IsNullOrWhiteSpace(crashLogContent) || maxEntries <= 0 || maxLinesPerEntry <= 0)
        {
            return [];
        }

        var sanitized = SanitizeText(crashLogContent, userProfilePath);
        var lines = sanitized.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var blocks = new List<List<string>>();
        List<string>? current = null;

        foreach (var raw in lines)
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (CrashEntryHeaderRegex().IsMatch(trimmed))
            {
                current = [TruncateLine(trimmed, maxLineLength)];
                blocks.Add(current);
                continue;
            }

            if (current is null)
            {
                current = [];
                blocks.Add(current);
            }

            if (current.Count < maxLinesPerEntry)
            {
                current.Add(TruncateLine(trimmed, maxLineLength));
            }
        }

        if (blocks.Count == 0)
        {
            return [];
        }

        var start = Math.Max(0, blocks.Count - maxEntries);
        var summarized = new List<string>(blocks.Count - start);
        for (var i = start; i < blocks.Count; i++)
        {
            summarized.Add(string.Join("\n  ", blocks[i]));
        }
        return summarized;
    }

    public static string FormatSummary(
        DiagnosticEnvironmentSnapshot env,
        DiagnosticLogSections logs,
        int maxEvents = 25,
        string? userProfilePath = null)
    {
        var sb = new StringBuilder(2048);
        sb.AppendLine("=== 冰蓝桌面诊断摘要 ===");
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "时间：{0:yyyy-MM-dd HH:mm:ss} | 版本：{1} | 详细录制：{2}{3}",
            env.CapturedAt.LocalDateTime,
            SanitizeText(env.AppVersion, userProfilePath),
            env.DetailedRecordingEnabled ? "已开启" : "未开启",
            env.InteractiveQa ? " | 隔离测试模式" : string.Empty));

        var helperText = !env.ElevatedHelperEnabled
            ? "未启用"
            : env.ElevatedHelperRunning ? "运行中" : "已启用未启动";
        var elevationText = env.IsElevated ? "管理员" : "普通";
        var remoteText = env.IsRemoteSession ? " | 远程桌面" : string.Empty;
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "系统：{0} ({1}) | 区域：{2} (CP{3}) | 权限：{4}（提权助手：{5}）{6}",
            SanitizeText(env.OsVersion, userProfilePath),
            env.Is64BitProcess ? "x64" : "x86",
            SanitizeText(env.CultureName, userProfilePath),
            env.OemCodePage,
            elevationText,
            helperText,
            remoteText));

        if (env.Monitors.Count == 0)
        {
            sb.AppendLine("屏幕：未检测到显示器");
        }
        else
        {
            var monitorParts = env.Monitors.Select(m => string.Format(
                CultureInfo.InvariantCulture,
                "{0}{1} {2}×{3} @{4}% 工作区({5},{6},{7}×{8})",
                m.IsPrimary ? "主屏" : "副屏",
                m.Index,
                m.Width,
                m.Height,
                m.DpiPercent,
                m.WorkLeft,
                m.WorkTop,
                m.WorkWidth,
                m.WorkHeight));
            sb.AppendLine($"屏幕：{env.Monitors.Count} 块（{string.Join("；", monitorParts)}）");
        }

        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "模式：方案={0} | Dock={1} | 任务栏={2} | 顶栏={3}",
            SanitizeText(env.DesktopModeSummary, userProfilePath),
            SanitizeText(env.DockSummary, userProfilePath),
            SanitizeText(env.TaskbarSummary, userProfilePath),
            SanitizeText(env.TopBarSummary, userProfilePath)));

        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "状态：清爽桌面={0} | 多屏={1} | 免打扰={2} | 卡片={3}（收纳盒={4}）",
            SanitizeText(env.CleanDesktopSummary, userProfilePath),
            SanitizeText(env.MultiScreenSummary, userProfilePath),
            env.GameModeActive ? "开" : "关",
            env.ActiveWidgetCount,
            env.FileBoxCount));

        sb.AppendLine();
        sb.AppendLine("[最近崩溃]");
        if (logs.CrashEntries.Count == 0)
        {
            sb.AppendLine("- 无");
        }
        else
        {
            foreach (var entry in logs.CrashEntries)
            {
                sb.AppendLine($"- {SanitizeText(entry, userProfilePath)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("[最近卡顿与慢段]");
        if (logs.StallTail.Count == 0)
        {
            sb.AppendLine("- 无");
        }
        else
        {
            foreach (var line in logs.StallTail)
            {
                sb.AppendLine($"- {SanitizeText(line, userProfilePath)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("[最近启动与系统记录]");
        if (logs.StartupTail.Count == 0)
        {
            sb.AppendLine("- 无");
        }
        else
        {
            foreach (var line in logs.StartupTail)
            {
                sb.AppendLine($"- {SanitizeText(line, userProfilePath)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine(env.DetailedRecordingEnabled ? "[最近诊断事件（详细录制已开启）]" : "[最近诊断事件]");
        if (logs.RecentEvents.Count == 0)
        {
            sb.AppendLine("- 无（如遇操作异常，可先开启「录制详细诊断日志」，复现后再复制摘要）");
        }
        else
        {
            var start = Math.Max(0, logs.RecentEvents.Count - Math.Max(1, maxEvents));
            for (var i = start; i < logs.RecentEvents.Count; i++)
            {
                var item = logs.RecentEvents[i];
                sb.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "- {0:HH:mm:ss.fff} [{1}] {2}",
                    item.Timestamp.LocalDateTime,
                    SanitizeText(item.Category, userProfilePath),
                    TruncateLine(SanitizeText(item.Message, userProfilePath), 220)));
            }
        }

        sb.AppendLine();
        sb.AppendLine($"（已脱敏：不含称呼、城市、待办、便签、文件路径与窗口标题；完整日志可发送至 {FeedbackEmail}）");
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Builds a length-bounded mailto URI for <see cref="FeedbackEmail"/> so Windows ShellExecute
    /// and local mail clients never reject it for exceeding URL limits.
    /// </summary>
    public static string BuildMailtoUri(string appVersion, string summaryText, string? userProfilePath = null)
    {
        var safeVersion = string.IsNullOrWhiteSpace(appVersion) ? "unknown" : SanitizeText(appVersion.Trim(), userProfilePath);
        var subject = $"冰蓝桌面 {safeVersion} 问题反馈";
        var prefix = $"mailto:{FeedbackEmail}?subject={Uri.EscapeDataString(subject)}&body=";
        const string footer = "\n\n（如需发送完整日志，请把导出的 BingLan-Diag-*.zip 作为附件发送）";
        const string intro = "【问题描述】\n（请简要说明复现步骤和现象）\n\n";

        var sanitizedSummary = SanitizeText(summaryText, userProfilePath);
        var remainingBudget = MaxMailtoUriLength - prefix.Length;
        if (remainingBudget <= 0)
        {
            return $"mailto:{FeedbackEmail}";
        }

        var fullBody = intro + sanitizedSummary + footer;
        var encodedFull = Uri.EscapeDataString(fullBody);
        if (encodedFull.Length <= remainingBudget)
        {
            return prefix + encodedFull;
        }

        var staticBudget = Uri.EscapeDataString(intro + "…" + footer).Length;
        var availableForSummary = Math.Max(0, remainingBudget - staticBudget);
        var clippedSummary = FitEncodedSubstring(sanitizedSummary, availableForSummary);
        var clippedBody = intro + clippedSummary + (clippedSummary.Length < sanitizedSummary.Length ? "…" : string.Empty) + footer;
        return prefix + Uri.EscapeDataString(clippedBody);
    }

    /// <summary>
    /// Atomically writes a diagnostic zip archive containing <c>summary.txt</c>,
    /// <c>environment.json</c>, and sanitized contents of whitelisted log files only.
    /// Any non-whitelisted filename in <paramref name="rawLogs"/> is ignored.
    /// </summary>
    public static void ExportZip(
        string outputZipPath,
        DiagnosticEnvironmentSnapshot env,
        string summaryText,
        IReadOnlyDictionary<string, string?> rawLogs,
        string? userProfilePath = null)
    {
        if (string.IsNullOrWhiteSpace(outputZipPath))
        {
            throw new ArgumentException("导出路径不能为空。", nameof(outputZipPath));
        }

        var directory = Path.GetDirectoryName(outputZipPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = outputZipPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
            {
                WriteTextEntry(archive, "summary.txt", SanitizeText(summaryText, userProfilePath));

                var sanitizedEnv = env with
                {
                    AppVersion = SanitizeText(env.AppVersion, userProfilePath),
                    OsVersion = SanitizeText(env.OsVersion, userProfilePath),
                    CultureName = SanitizeText(env.CultureName, userProfilePath),
                    DesktopModeSummary = SanitizeText(env.DesktopModeSummary, userProfilePath),
                    DockSummary = SanitizeText(env.DockSummary, userProfilePath),
                    TaskbarSummary = SanitizeText(env.TaskbarSummary, userProfilePath),
                    TopBarSummary = SanitizeText(env.TopBarSummary, userProfilePath),
                    CleanDesktopSummary = SanitizeText(env.CleanDesktopSummary, userProfilePath),
                    MultiScreenSummary = SanitizeText(env.MultiScreenSummary, userProfilePath)
                };
                var envJson = JsonSerializer.Serialize(sanitizedEnv, JsonOptions);
                WriteTextEntry(archive, "environment.json", envJson);

                foreach (var pair in rawLogs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                {
                    if (!IsAllowedLogFileName(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                    {
                        continue;
                    }

                    var sanitizedLog = SanitizeText(pair.Value, userProfilePath);
                    WriteTextEntry(archive, $"logs/{pair.Key}", sanitizedLog);
                }
            }

            File.Move(tempPath, outputZipPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void WriteTextEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), Utf8NoBom);
        writer.Write(content);
    }

    private static string TruncateLine(string line, int maxLength)
    {
        if (maxLength <= 1 || line.Length <= maxLength)
        {
            return line;
        }
        return line[..(maxLength - 1)] + "…";
    }

    private static string FitEncodedSubstring(string text, int maxEncodedLength)
    {
        if (maxEncodedLength <= 0 || text.Length == 0)
        {
            return string.Empty;
        }

        var low = 0;
        var high = text.Length;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            var safeMid = mid > 0 && char.IsHighSurrogate(text[mid - 1]) ? mid - 1 : mid;
            if (safeMid == low)
            {
                // A surrogate pair starts at `low`; test taking the whole pair together.
                if (mid < text.Length && char.IsLowSurrogate(text[mid]))
                {
                    safeMid = mid + 1;
                }
                else
                {
                    break;
                }
            }
            var candidate = text[..safeMid];
            if (Uri.EscapeDataString(candidate).Length <= maxEncodedLength)
            {
                low = safeMid;
            }
            else
            {
                high = mid - 1;
            }
        }
        if (low > 0 && char.IsHighSurrogate(text[low - 1]))
        {
            low--;
        }
        return text[..low];
    }
}
