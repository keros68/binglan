using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using BingLan.Core.Services;

namespace BingLan.Core.TopBar;

/// <summary>
/// Diagnostic outcome of querying the running local Everything IPC endpoint.
/// </summary>
public enum EverythingSearchStatus
{
    Available,
    NotRunning,
    IpcFailed
}

/// <summary>
/// Outcome summary for local file index queries (Everything IPC and Windows Search),
/// used to produce concise status hints when local results are empty or degraded.
/// </summary>
public readonly record struct LocalFileSearchDiagnostics(
    bool EverythingEnabled,
    EverythingSearchStatus EverythingStatus,
    bool EverythingWindowPresent,
    bool WindowsIndexAvailable,
    bool UsedEverything);

/// <summary>
/// Pure protocol, query-building, fallback, and status-formatting rules shared by
/// Everything IPC search, Windows Search index fallback, and search UI surfaces.
/// </summary>
public static class LocalFileSearchRules
{
    public const int EverythingMaximumCandidates = 128;
    public const int EverythingMaximumReplyBytes = 2 * 1024 * 1024;
    public const uint EverythingRegexSearchFlag = 8;

    public const int WindowsIndexMaximumCandidates = 128;
    public const int WindowsIndexTimeoutMilliseconds = 1200;
    public const int WindowsIndexCommandTimeoutSeconds = 2;

    /// <summary>
    /// Builds a Unicode Everything IPC query payload using literal regex lookaheads so
    /// multi-word queries match filenames in any order without triggering content scans.
    /// </summary>
    public static byte[] CreateEverythingRequest(ulong replyWindow, uint replyId, string query)
    {
        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(16);
        var pattern = "^" + string.Concat(tokens.Select(token => "(?=.*" + Regex.Escape(token) + ")")) + ".*";
        var text = Encoding.Unicode.GetBytes(pattern + '\0');
        var request = new byte[20 + text.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(request, unchecked((uint)replyWindow));
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(4), replyId);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(8), EverythingRegexSearchFlag);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(16), EverythingMaximumCandidates);
        text.CopyTo(request, 20);
        return request;
    }

    /// <summary>
    /// Parses a raw Everything <c>WM_COPYDATA</c> reply payload into a status and list of
    /// fully-qualified local file/folder candidates. A valid 28-byte zero-result header
    /// reports <see cref="EverythingSearchStatus.Available"/> with an empty candidate list.
    /// </summary>
    public static (EverythingSearchStatus Status, IReadOnlyList<TopBarSearchCandidate> Candidates) ParseEverythingResponse(
        ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 28 || bytes.Length > EverythingMaximumReplyBytes)
        {
            return (EverythingSearchStatus.IpcFailed, []);
        }
        var count = BinaryPrimitives.ReadUInt32LittleEndian(bytes[20..]);
        if (count > EverythingMaximumCandidates || 28L + count * 12L > bytes.Length)
        {
            return (EverythingSearchStatus.IpcFailed, []);
        }
        var candidates = new List<TopBarSearchCandidate>((int)count);
        var stringsStart = 28 + (int)count * 12;
        for (var index = 0; index < count; index++)
        {
            var item = bytes.Slice(28 + index * 12, 12);
            var flags = BinaryPrimitives.ReadUInt32LittleEndian(item);
            var name = ReadUnicodeString(bytes, BinaryPrimitives.ReadUInt32LittleEndian(item[4..]), stringsStart);
            var directory = ReadUnicodeString(bytes, BinaryPrimitives.ReadUInt32LittleEndian(item[8..]), stringsStart);
            if (name is null || directory is null || name.IndexOfAny(['\\', '/']) >= 0)
            {
                return (EverythingSearchStatus.IpcFailed, []);
            }
            var path = Path.Combine(directory, name);
            if (!Path.IsPathFullyQualified(path))
            {
                continue;
            }
            candidates.Add(new TopBarSearchCandidate(
                (flags & 1) != 0 ? TopBarSearchItemKind.Folder : TopBarSearchItemKind.File,
                FileMappingService.GetDisplayName(path), name, path));
        }
        return (EverythingSearchStatus.Available, candidates);
    }

    /// <summary>
    /// Extracts the indexed word-prefix term used in <c>CONTAINS(System.FileName, '"word*"')</c>:
    /// matches a 2+ letter/digit run. Single-character queries (including single CJK characters)
    /// intentionally omit <c>CONTAINS</c> so the primary <c>System.FileName LIKE</c> query finds
    /// mid-word matches as well as prefix matches instead of stopping early on prefix-only hits.
    /// </summary>
    public static string ExtractWindowsIndexWordPrefix(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return string.Empty;
        }
        var run = Regex.Match(query, @"[\p{L}\p{Nd}]{2,}");
        return run.Success ? run.Value : string.Empty;
    }

    /// <summary>
    /// Builds a read-only Windows Search SQL query strictly over <c>System.FileName</c>
    /// (never file contents), with optional word-prefix narrowing.
    /// </summary>
    public static string CreateWindowsIndexQuery(string query, bool useWordPrefix = true)
    {
        var conditions = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(16)
            .Select(token => "System.FileName LIKE '%" + token.Replace("'", "''")
                .Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%'");
        var word = useWordPrefix ? ExtractWindowsIndexWordPrefix(query) : string.Empty;
        var prefix = word.Length > 0 ? $"CONTAINS(System.FileName, '\"{word}*\"') AND " : "";
        return $"SELECT TOP {WindowsIndexMaximumCandidates} System.ItemUrl, System.FileAttributes FROM SystemIndex WHERE scope='file:' AND " + prefix
            + string.Join(" AND ", conditions);
    }

    /// <summary>
    /// Decides whether an EOF result from the word-prefix query should fall back to an
    /// unindexed <c>System.FileName LIKE</c> substring query.
    /// Queries without a word-prefix term (such as single CJK characters) already execute
    /// <c>System.FileName LIKE</c> directly on the first pass and do not repeat it; 2-letter
    /// pure ASCII alphabetic queries (such as pinyin initials like "wx") stay off full-catalog
    /// scans, while multi-char non-ASCII queries, 3+ char ASCII queries (e.g. "pdf", "doc"),
    /// and 2-char alphanumeric/symbol tokens (e.g. "v2", ".md") allow bounded substring fallback.
    /// </summary>
    public static bool ShouldFallbackToSubstringScan(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }
        var prefix = ExtractWindowsIndexWordPrefix(query);
        if (prefix.Length == 0)
        {
            return false;
        }
        var trimmed = query.Trim();
        foreach (var ch in trimmed)
        {
            if (!char.IsAscii(ch))
            {
                return true;
            }
        }
        if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && char.IsAsciiLetter(trimmed[1]))
        {
            return false;
        }
        return trimmed.Length >= 2;
    }

    /// <summary>
    /// Formats an optional concise Chinese status hint for <c>LauncherPanelWindow</c> when
    /// local file results are empty or Everything IPC / Windows Search degraded.
    /// Returns <see langword="null"/> when normal result status is sufficient.
    /// </summary>
    public static string? FormatLauncherStatusHint(int resultCount, LocalFileSearchDiagnostics diagnostics)
    {
        if (diagnostics.EverythingEnabled && diagnostics.EverythingStatus == EverythingSearchStatus.IpcFailed)
        {
            if (resultCount == 0)
            {
                return diagnostics.WindowsIndexAvailable
                    ? "没有匹配项目；Everything 未响应（若以管理员运行请改用 Everything Service），当前已回退 Windows 索引"
                    : "没有匹配项目；Everything 未响应（若以管理员运行请改用 Everything Service），Windows 索引暂不可用";
            }
            return diagnostics.WindowsIndexAvailable
                ? $"{resultCount} 个项目 · Everything 未响应（若以管理员运行请改用 Everything Service），已回退 Windows 索引"
                : $"{resultCount} 个项目 · Everything 未响应（若以管理员运行请改用 Everything Service）";
        }

        if (!diagnostics.EverythingEnabled && diagnostics.EverythingWindowPresent)
        {
            if (resultCount == 0)
            {
                return diagnostics.WindowsIndexAvailable
                    ? "没有匹配项目；当前仅查 Windows 索引范围，在设置中启用 Everything 后可搜全盘文件"
                    : "没有匹配项目；Windows 索引暂不可用，检测到 Everything 已运行，在设置中启用后可搜全盘文件";
            }
            if (!diagnostics.WindowsIndexAvailable)
            {
                return $"{resultCount} 个项目 · Windows 索引暂不可用，在设置中启用 Everything 后可搜全盘文件";
            }
            return null;
        }

        if (!diagnostics.UsedEverything && !diagnostics.WindowsIndexAvailable)
        {
            return resultCount == 0
                ? "没有匹配项目，本机索引暂不可用"
                : $"{resultCount} 个项目 · 本机索引暂不可用";
        }

        if (resultCount == 0 && !diagnostics.UsedEverything && diagnostics.WindowsIndexAvailable)
        {
            return diagnostics.EverythingEnabled && diagnostics.EverythingStatus == EverythingSearchStatus.NotRunning
                ? "没有匹配项目；未检测到 Everything，当前仅查 Windows 索引范围"
                : "没有匹配项目；当前仅查 Windows 索引范围，可安装并启用 Everything 检索全盘文件";
        }

        return null;
    }

    /// <summary>
    /// Formats the status bar line for <c>TopBarSearchWindow</c> based on local match count,
    /// direct-URL detection, and file-index diagnostics.
    /// </summary>
    public static string FormatTopBarStatus(
        int localCount,
        bool isDirectUrl,
        string engineDisplayName,
        bool catalogAvailable,
        LocalFileSearchDiagnostics? diagnostics)
    {
        if (localCount > 0)
        {
            if (diagnostics is { EverythingEnabled: true, EverythingStatus: EverythingSearchStatus.IpcFailed })
            {
                return $"{localCount} 个本机结果 · Everything 未响应（若以管理员运行请改用 Everything Service）";
            }
            return $"{localCount} 个本机结果 · ↑↓ 选择 · Enter 打开";
        }

        if (isDirectUrl)
        {
            return "Enter 在默认浏览器中打开网址";
        }

        if (diagnostics is { } diag)
        {
            if (diag.EverythingEnabled && diag.EverythingStatus == EverythingSearchStatus.IpcFailed)
            {
                return diag.WindowsIndexAvailable
                    ? $"Everything 未响应（若以管理员运行请改用 Everything Service），已回退 Windows 索引 · Enter 用{engineDisplayName}搜索"
                    : $"Everything 未响应（若以管理员运行请改用 Everything Service） · Enter 用{engineDisplayName}搜索";
            }

            if (!diag.EverythingEnabled && diag.EverythingWindowPresent)
            {
                return diag.WindowsIndexAvailable
                    ? $"本机无匹配（仅查 Windows 索引，在设置中启用 Everything 后可搜全盘） · Enter 用{engineDisplayName}搜索"
                    : $"Windows 索引暂不可用（在设置中启用 Everything 后可搜全盘） · Enter 用{engineDisplayName}搜索";
            }

            if (!diag.UsedEverything && !diag.WindowsIndexAvailable)
            {
                return $"本机索引暂不可用 · Enter 用{engineDisplayName}搜索";
            }

            if (!diag.UsedEverything && diag.WindowsIndexAvailable)
            {
                return diag.EverythingEnabled && diag.EverythingStatus == EverythingSearchStatus.NotRunning
                    ? $"未检测到 Everything，当前仅查 Windows 索引范围 · Enter 用{engineDisplayName}搜索"
                    : $"本机无匹配（当前仅查 Windows 索引范围） · Enter 用{engineDisplayName}搜索";
            }

            return $"本机无匹配 · Enter 用{engineDisplayName}搜索";
        }

        return catalogAvailable
            ? $"本机无匹配 · Enter 用{engineDisplayName}搜索"
            : $"本机索引暂不可用 · Enter 用{engineDisplayName}搜索";
    }

    private static string? ReadUnicodeString(ReadOnlySpan<byte> bytes, uint offset, int stringsStart)
    {
        if (offset < stringsStart || offset > bytes.Length - 2 || (offset & 1) != 0)
        {
            return null;
        }
        var start = (int)offset;
        for (var end = start; end + 1 < bytes.Length; end += 2)
        {
            if (bytes[end] == 0 && bytes[end + 1] == 0)
            {
                return Encoding.Unicode.GetString(bytes[start..end]);
            }
        }
        return null;
    }
}
