using BingLan.Core.Dock;

namespace BingLan.Core.TopBar;

public readonly record struct TrayMatchCandidate(
    int Index,
    int Score,
    bool IsLocated,
    bool IsRunning,
    bool PathExists);

public enum LiveTrayArtworkPreference
{
    DefaultSnapshot,
    CurrentAppBrand,
    ExecutableResource
}

public static class TrayArtworkMatchRules
{
    private static readonly string[] SegmentSeparators =
    [
        " - ", " – ", " — ", ": ", "：", " | ", " · ", " (", "（", " [", "【"
    ];

    private static readonly string[] CjkMetadataSuffixes =
    [
        "防护中心", "安全中心", "主程序", "客户端", "桌面版", "电脑版", "启动器", "64位", "32位", "PC版", "服务"
    ];

    private static readonly string[] AsciiMetadataSuffixes =
    [
        "for windows", "64-bit", "32-bit", "64 bit", "32 bit", "desktop", "launcher", "client", "setup", "x64", "x86", "app"
    ];

    private static readonly HashSet<string> GenericConciseLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "助手", "中心", "工具", "服务", "管家", "管理", "设置", "桌面", "安全", "系统",
        "更新", "下载", "客户端", "桌面版", "主程序", "程序", "应用", "软件", "图标", "通知", "提醒"
    };

    private static readonly HashSet<string> IgnoredWindowTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Default IME", "MSCTFIME UI", "Message", "Hidden Window", "TrayIcon", "tray_icon_app",
        "Program Manager", "OleMainThreadWndName", "CiceroUIWndFrame", "Dwm",
        "MCI command handling window", "NVOGLDCInvisibleWindow", "BroadcastEventWindow",
        "Task Host Window", "BluetoothNotificationAreaIconWindowClass", "SystemResourceNotifyWindow",
        "NetDDE Agent", "DDE Server Window", "MediaContextNotificationWindow",
        "MS_WebcheckMonitor", "HiddenFaxWindow"
    };

    private static readonly HashSet<string> MultiDocumentExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge.exe", "chrome.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "arc.exe",
        "360chrome.exe", "360se.exe", "qqbrowser.exe", "sogouexplorer.exe", "explorer.exe",
        "code.exe", "devenv.exe", "notepad.exe", "notepad++.exe",
        "winword.exe", "excel.exe", "powerpnt.exe", "wps.exe", "et.exe", "wpp.exe",
        "cmd.exe", "powershell.exe", "pwsh.exe", "windowsterminal.exe"
    };

    public static string Normalize(string value) =>
        string.Join(' ', value.Replace('\u2024', '.').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static string FirstLine(string value) =>
        value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    public static bool IsMissingName(string name) => name.Trim() is "" or "未命名" or "未命名的托盘图标";

    /// <summary>Use only metadata of the identified application, never a document or account title.</summary>
    public static string ApplicationLabel(string executablePath, string product, string description)
    {
        var label = !IsMissingName(product) ? product.Trim()
            : !IsMissingName(description) ? description.Trim() : "";
        var profile = TrayAppProfile.ForExecutable(executablePath);
        if (profile?.MatchesTrayLabel(label) == true) return profile.DisplayName;
        return AppDisplayNameRules.TryResolveCanonicalName(executablePath, label)
            ?? (label.Length > 0 ? label : Path.GetFileNameWithoutExtension(executablePath));
    }

    public static string Compact(string value) =>
        new(value.Where(char.IsLetterOrDigit).ToArray());

    public static string Product(string application) =>
        application.Equals("WeChat", StringComparison.OrdinalIgnoreCase)
        || application.Equals("Weixin", StringComparison.OrdinalIgnoreCase)
            ? "weixin"
            : application;

    public static string? TryGetSystemGlyph(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return "\uE71D";
        if (trimmed is "蓝牙设备" or "Bluetooth Devices") return "\uE702";
        if (trimmed.StartsWith("安全删除硬件", StringComparison.Ordinal)
            || trimmed.StartsWith("Safely Remove Hardware", StringComparison.OrdinalIgnoreCase))
            return "\uE88E";
        if (trimmed.StartsWith("Windows 安全中心", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Windows Security", StringComparison.OrdinalIgnoreCase))
            return "\uE83D";
        return null;
    }

    public static bool IsKnownSystemGlyphLabel(string name) =>
        !string.IsNullOrWhiteSpace(name) && TryGetSystemGlyph(name) is not null;

    public static bool IsBingLanExecutablePath(string? executablePath) =>
        !string.IsNullOrWhiteSpace(executablePath)
        && Path.GetFileName(executablePath.Trim()).Equals("BingLan.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Apps whose Windows 11 NotifyIconSettings IconSnapshot commonly freezes a stale pre-login
    /// or pre-upgrade icon (for example QQ's gray offline penguin at startup, or BingLan's older
    /// brand icon at the same install path) instead of neutral current artwork.
    /// </summary>
    public static bool PrefersExecutableResourceArtwork(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return false;
        var fileName = Path.GetFileName(executablePath.Trim());
        return fileName.Equals("BingLan.exe", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("QQ.exe", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("QQNT.exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Decides whether a matched tray icon should bypass Windows Registry's cached IconSnapshot
    /// (which Windows 11 rarely refreshes after in-place upgrades or post-login icon swaps) in
    /// favor of BingLan's live brand artwork or the executable's embedded PE icon resource.
    /// </summary>
    public static LiveTrayArtworkPreference ResolveLiveArtworkPreference(
        uint resolvedProcessId,
        uint currentProcessId,
        string? currentProcessPath,
        IReadOnlyList<string> candidatePaths)
    {
        ArgumentNullException.ThrowIfNull(candidatePaths);
        if (resolvedProcessId != 0 && currentProcessId != 0 && resolvedProcessId == currentProcessId)
        {
            return LiveTrayArtworkPreference.CurrentAppBrand;
        }

        var nonEmpty = candidatePaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (nonEmpty.Length == 0 || !nonEmpty.All(PrefersExecutableResourceArtwork))
        {
            return LiveTrayArtworkPreference.DefaultSnapshot;
        }

        if (nonEmpty.All(IsBingLanExecutablePath)
            && !string.IsNullOrWhiteSpace(currentProcessPath)
            && nonEmpty.Any(path => string.Equals(path, currentProcessPath, StringComparison.OrdinalIgnoreCase)))
        {
            return LiveTrayArtworkPreference.CurrentAppBrand;
        }

        return LiveTrayArtworkPreference.ExecutableResource;
    }

    public static bool IsMultiDocumentProcessName(string? executableName) =>
        !string.IsNullOrWhiteSpace(executableName)
        && MultiDocumentExecutables.Contains(executableName.Trim());

    public static bool IsUsableProcessWindowTitle(string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle)) return false;
        var title = Normalize(FirstLine(rawTitle));
        if (title.Length is < 2 or > 48) return false;
        if (IgnoredWindowTitles.Contains(title)) return false;
        if (title.StartsWith("GDI+ Window", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Qt5QWindow", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Qt6QWindow", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Chrome Legacy Window", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }
        if (title.Length >= 3 && char.IsAsciiLetter(title[0]) && title[1] == ':' && title[2] is '\\' or '/')
            return false;
        return true;
    }

    public static string LeadingSegment(string firstLine)
    {
        if (firstLine.Length == 0) return "";
        var cut = firstLine.Length;
        foreach (var separator in SegmentSeparators)
        {
            var index = firstLine.IndexOf(separator, StringComparison.Ordinal);
            if (index > 0 && index < cut) cut = index;
        }
        return firstLine[..cut].Trim();
    }

    public static bool HasLabelPrefix(string current, string label) =>
        label.Length >= 2 && current.Length > label.Length
        && current.StartsWith(label, StringComparison.OrdinalIgnoreCase)
        && IsLabelBoundary(current[label.Length]);

    public static bool MatchesSameAppLabel(string currentFirstLine, string capturedFirstLine)
    {
        var current = Normalize(currentFirstLine);
        var captured = Normalize(capturedFirstLine);
        if (current.Length == 0 || captured.Length == 0) return false;
        if (current.Equals(captured, StringComparison.OrdinalIgnoreCase)) return true;
        if (HasLabelPrefix(current, captured) || HasLabelPrefix(captured, current)) return true;

        var currentLead = LeadingSegment(current);
        var capturedLead = LeadingSegment(captured);
        return currentLead.Length >= 2 && capturedLead.Length >= 2
            && currentLead.Equals(capturedLead, StringComparison.OrdinalIgnoreCase);
    }

    public static string StripMetadataSuffixes(string rawMetadata)
    {
        var text = Normalize(FirstLine(rawMetadata));
        if (text.Length < 2) return text;

        var changed = true;
        while (changed && text.Length >= 2)
        {
            changed = false;

            var parenTrimmed = TrimTrailingParenthesizedQualifier(text);
            if (parenTrimmed.Length >= 2 && parenTrimmed.Length < text.Length)
            {
                text = parenTrimmed;
                changed = true;
                continue;
            }

            var versionTrimmed = TrimTrailingVersionToken(text);
            if (versionTrimmed.Length >= 2 && versionTrimmed.Length < text.Length)
            {
                text = versionTrimmed;
                changed = true;
                continue;
            }

            foreach (var suffix in CjkMetadataSuffixes)
            {
                if (text.Length - suffix.Length >= 2
                    && text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    text = text[..^suffix.Length].TrimEnd(' ', '-', '–', '—', '·', '_');
                    changed = true;
                    break;
                }
            }
            if (changed) continue;

            foreach (var suffix in AsciiMetadataSuffixes)
            {
                if (text.Length - suffix.Length >= 3
                    && text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    var boundary = text[text.Length - suffix.Length - 1];
                    if (char.IsWhiteSpace(boundary) || boundary is '-' or '–' or '—' or '_' or '·')
                    {
                        text = text[..(text.Length - suffix.Length - 1)].TrimEnd(' ', '-', '–', '—', '·', '_');
                        changed = true;
                        break;
                    }
                }
            }
        }

        return text;
    }

    public static int MatchLabel(
        string currentFull,
        string currentFirstLine,
        string registeredTooltip,
        string registeredFirstLine,
        string applicationName,
        string? productName = null,
        string? fileDescription = null,
        IReadOnlyList<string>? aliases = null,
        IReadOnlyList<string>? windowTitles = null)
    {
        if (registeredTooltip.Length > 0 && currentFull.Equals(registeredTooltip, StringComparison.OrdinalIgnoreCase))
            return 5;

        if (registeredFirstLine.Length >= 2 && currentFirstLine.Equals(registeredFirstLine, StringComparison.OrdinalIgnoreCase))
            return 4;

        // Shell tooltips may be truncated at the native tooltip capacity.
        var shorter = currentFull.Length < registeredTooltip.Length ? currentFull : registeredTooltip;
        var longer = currentFull.Length < registeredTooltip.Length ? registeredTooltip : currentFull;
        if (shorter.Length >= 120 && longer.StartsWith(shorter, StringComparison.OrdinalIgnoreCase))
            return 3;

        if (registeredFirstLine.Length >= 2)
        {
            if (HasLabelPrefix(currentFirstLine, registeredFirstLine)
                || HasLabelPrefix(registeredFirstLine, currentFirstLine))
                return 3;

            var currentLead = LeadingSegment(currentFirstLine);
            var registeredLead = LeadingSegment(registeredFirstLine);
            if (currentLead.Length >= 2 && registeredLead.Length >= 2
                && currentLead.Equals(registeredLead, StringComparison.OrdinalIgnoreCase))
                return 3;
        }

        if (MatchesMetadata(currentFirstLine, productName)
            || MatchesMetadata(currentFirstLine, fileDescription)
            || (aliases is not null && aliases.Any(alias => MatchesMetadata(currentFirstLine, alias))))
            return 2;

        if (windowTitles is { Count: > 0 })
        {
            var windowScore = MatchWindowTitles(currentFirstLine, windowTitles);
            if (windowScore >= 2) return 2;
            if (windowScore == 1) return 1;
        }

        if (MatchesConciseBrandAlias(currentFirstLine, productName)
            || MatchesConciseBrandAlias(currentFirstLine, fileDescription)
            || (aliases is not null && aliases.Any(alias => MatchesConciseBrandAlias(currentFirstLine, alias))))
            return 1;

        if (applicationName.Length < 2) return 0;
        if (Product(applicationName) == "weixin" && currentFirstLine is "微信" or "Weixin" or "WeChat")
            return 1;

        var application = Compact(applicationName);
        if (application.Length < 2) return 0;
        var matched = 0;
        for (var index = 0; index < currentFirstLine.Length; index++)
        {
            if (!char.IsLetterOrDigit(currentFirstLine[index])) continue;
            if (char.ToUpperInvariant(currentFirstLine[index]) != char.ToUpperInvariant(application[matched++])) return 0;
            if (matched != application.Length) continue;
            return index + 1 == currentFirstLine.Length || !char.IsLetterOrDigit(currentFirstLine[index + 1]) ? 1 : 0;
        }
        return 0;
    }

    public static int[] SelectBestCandidateIndices(
        IReadOnlyList<TrayMatchCandidate> candidates,
        Func<int, bool>? pathExists = null)
    {
        if (candidates.Count == 0) return [];
        var globalMax = 0;
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Score > globalMax) globalMax = candidates[i].Score;
        }
        if (globalMax <= 0) return [];

        var liveMax = 0;
        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if ((candidate.IsLocated || candidate.IsRunning) && candidate.Score > liveMax)
            {
                liveMax = candidate.Score;
            }
        }
        if (liveMax > 0 && (liveMax >= 2 || globalMax < 4))
        {
            var locatedAtMax = candidates.Where(c => c.IsLocated && c.Score == liveMax).Select(c => c.Index).ToArray();
            if (locatedAtMax.Length > 0) return locatedAtMax;
            return candidates.Where(c => c.IsRunning && c.Score == liveMax).Select(c => c.Index).ToArray();
        }

        var top = candidates.Where(c => c.Score == globalMax).ToArray();
        if (top.Length <= 1) return top.Select(c => c.Index).ToArray();

        var existing = top.Where(c => c.PathExists || (pathExists?.Invoke(c.Index) ?? false)).ToArray();
        return (existing.Length > 0 ? existing : top).Select(c => c.Index).ToArray();
    }

    private static int MatchWindowTitles(string currentFirstLine, IReadOnlyList<string> windowTitles)
    {
        var best = 0;
        var currentLead = LeadingSegment(currentFirstLine);
        for (var i = 0; i < windowTitles.Count; i++)
        {
            var raw = windowTitles[i];
            if (!IsUsableProcessWindowTitle(raw)) continue;
            var title = Normalize(FirstLine(raw));
            var stripped = StripMetadataSuffixes(title);
            if (currentFirstLine.Equals(title, StringComparison.OrdinalIgnoreCase)
                || (stripped.Length >= 2 && currentFirstLine.Equals(stripped, StringComparison.OrdinalIgnoreCase)))
            {
                return 2;
            }
            if (best == 0)
            {
                if (HasLabelPrefix(currentFirstLine, title) || HasLabelPrefix(title, currentFirstLine))
                {
                    best = 1;
                    continue;
                }
                var titleLead = LeadingSegment(title);
                if (currentLead.Length >= 2 && titleLead.Length >= 2
                    && currentLead.Equals(titleLead, StringComparison.OrdinalIgnoreCase))
                {
                    best = 1;
                }
            }
        }
        return best;
    }

    private static bool MatchesMetadata(string currentFirstLine, string? rawMetadata)
    {
        if (string.IsNullOrWhiteSpace(rawMetadata)) return false;
        var metadata = Normalize(FirstLine(rawMetadata));
        if (MatchesMetadataCore(currentFirstLine, metadata)) return true;

        var stripped = StripMetadataSuffixes(metadata);
        return stripped.Length >= 2 && !stripped.Equals(metadata, StringComparison.Ordinal)
            && MatchesMetadataCore(currentFirstLine, stripped);
    }

    private static bool MatchesMetadataCore(string currentFirstLine, string metadata)
    {
        if (metadata.Length < 2) return false;
        if (currentFirstLine.Equals(metadata, StringComparison.OrdinalIgnoreCase)) return true;
        if (HasLabelPrefix(currentFirstLine, metadata) || HasLabelPrefix(metadata, currentFirstLine)) return true;

        var currentLead = LeadingSegment(currentFirstLine);
        var metadataLead = LeadingSegment(metadata);
        return currentLead.Length >= 2 && metadataLead.Length >= 2
            && currentLead.Equals(metadataLead, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesConciseBrandAlias(string currentFirstLine, string? rawMetadata)
    {
        if (string.IsNullOrWhiteSpace(rawMetadata)) return false;
        var currentLead = LeadingSegment(currentFirstLine);
        if (currentLead.Length < 2 || !ContainsCjk(currentLead) || GenericConciseLabels.Contains(currentLead))
            return false;

        var metadata = Normalize(FirstLine(rawMetadata));
        if (MatchesConciseBrandCore(currentLead, metadata)) return true;

        var stripped = StripMetadataSuffixes(metadata);
        return stripped.Length >= 2 && !stripped.Equals(metadata, StringComparison.Ordinal)
            && MatchesConciseBrandCore(currentLead, stripped);
    }

    private static bool MatchesConciseBrandCore(string currentLead, string metadata)
    {
        var candidate = LeadingSegment(metadata);
        var delta = candidate.Length - currentLead.Length;
        if (delta is < 1 or > 4) return false;

        if (candidate.StartsWith(currentLead, StringComparison.OrdinalIgnoreCase))
        {
            var last = currentLead[^1];
            var next = candidate[currentLead.Length];
            return !(IsAsciiAlphaNumeric(last) && IsAsciiAlphaNumeric(next));
        }

        if (candidate.EndsWith(currentLead, StringComparison.OrdinalIgnoreCase))
        {
            var prev = candidate[candidate.Length - currentLead.Length - 1];
            var first = currentLead[0];
            return !(IsAsciiAlphaNumeric(prev) && IsAsciiAlphaNumeric(first));
        }

        return false;
    }

    private static string TrimTrailingParenthesizedQualifier(string text)
    {
        if (text.Length < 5) return text;
        var close = text[^1];
        if (close is not (')' or '）')) return text;
        var openChar = close == ')' ? '(' : '（';
        var openIndex = text.LastIndexOf(openChar);
        if (openIndex < 2) return text;
        var inner = text[(openIndex + 1)..^1].Trim();
        if (inner.Length == 0 || inner.Length > 16) return text;
        if (inner.Equals("x64", StringComparison.OrdinalIgnoreCase)
            || inner.Equals("x86", StringComparison.OrdinalIgnoreCase)
            || inner.Equals("64-bit", StringComparison.OrdinalIgnoreCase)
            || inner.Equals("32-bit", StringComparison.OrdinalIgnoreCase)
            || inner.Equals("64 bit", StringComparison.OrdinalIgnoreCase)
            || inner.Equals("32 bit", StringComparison.OrdinalIgnoreCase)
            || inner.Equals("64位", StringComparison.OrdinalIgnoreCase)
            || inner.Equals("32位", StringComparison.OrdinalIgnoreCase))
        {
            return text[..openIndex].TrimEnd();
        }
        return text;
    }

    internal static string TrimTrailingVersionToken(string text)
    {
        var space = text.LastIndexOf(' ');
        if (space < 2 || space >= text.Length - 1) return text;
        var token = text[(space + 1)..];
        var start = token[0] is 'v' or 'V' ? 1 : 0;
        if (start >= token.Length || !char.IsAsciiDigit(token[start])) return text;
        var hasDot = false;
        for (var i = start; i < token.Length; i++)
        {
            if (token[i] == '.') hasDot = true;
            else if (!char.IsAsciiDigit(token[i])) return text;
        }
        return hasDot ? text[..space].TrimEnd() : text;
    }

    private static bool ContainsCjk(string text)
    {
        foreach (var ch in text)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF') return true;
        }
        return false;
    }

    private static bool IsAsciiAlphaNumeric(char ch) => char.IsAsciiLetterOrDigit(ch);

    private static bool IsLabelBoundary(char ch) =>
        char.IsWhiteSpace(ch) || ch is ':' or '：' or '-' or '–' or '—' or '|' or '·' or '(' or '（' or '[' or '【' or '/';
}
