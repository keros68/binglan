using System.IO;

namespace BingLan.Core.Dock;

public sealed record TaskbarButtonCandidate(
    int Index,
    string AutomationId,
    string ClassName,
    string Name,
    bool IsEnabled,
    bool CanInvoke,
    bool FromTaskListHost = false);

public sealed record TaskbarThumbnailCandidate(
    int Index,
    string AutomationId,
    string ClassName,
    string Name,
    bool IsEnabled,
    bool CanInvoke,
    bool CanSelect);

public sealed record TaskbarRestoreTarget(
    string? AppUserModelId,
    string? ExecutablePath,
    string? WindowTitle,
    string? DisplayName,
    int LiveWindowCount = 1);

/// <summary>
/// Matches a minimized elevated window to its Explorer taskbar button (and, for combined
/// multi-window buttons, its thumbnail item) without clicking unrelated shell buttons.
/// </summary>
public static class TaskbarButtonMatchRules
{
    private const string AppIdPrefix = "Appid:";
    private const string TaskListButtonClass = "Taskbar.TaskListButton";

    public static bool IsExcludedSystemButton(string? automationId, string? className)
    {
        var id = automationId?.Trim() ?? string.Empty;
        var cls = className?.Trim() ?? string.Empty;

        if (id is "StartButton" or "SearchButton" or "TaskViewButton" or "WidgetsButton"
            or "SystemTrayIcon" or "NotifyItemIcon" or "InputIndicatorButton"
            or "ShowDesktopButton" or "ClockButton" or "OverflowButton")
        {
            return true;
        }

        return cls is "Start" or "TrayShowDesktopButtonWClass"
            || cls.StartsWith("SystemTray.", StringComparison.Ordinal);
    }

    public static bool IsTaskbarAppButton(TaskbarButtonCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (!candidate.IsEnabled || !candidate.CanInvoke)
        {
            return false;
        }

        if (IsExcludedSystemButton(candidate.AutomationId, candidate.ClassName))
        {
            return false;
        }

        return candidate.FromTaskListHost
            || string.Equals(candidate.ClassName.Trim(), TaskListButtonClass, StringComparison.Ordinal)
            || TryExtractAppId(candidate.AutomationId, out _);
    }

    public static bool TryExtractAppId(string? automationId, out string appId)
    {
        appId = string.Empty;
        if (string.IsNullOrWhiteSpace(automationId))
        {
            return false;
        }

        var trimmed = automationId.Trim();
        if (!trimmed.StartsWith(AppIdPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var value = trimmed[AppIdPrefix.Length..].Trim();
        if (value.Length == 0)
        {
            return false;
        }

        appId = value;
        return true;
    }

    public static bool TryResolveAppIdPath(
        string? appId,
        Func<Guid, string?>? resolveKnownFolder,
        out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(appId))
        {
            return false;
        }

        var trimmed = appId.Trim();
        if (trimmed.StartsWith('{'))
        {
            var closeBrace = trimmed.IndexOf('}');
            if (closeBrace <= 1 || !Guid.TryParse(trimmed[..(closeBrace + 1)], out var folderId))
            {
                return false;
            }

            var folderPath = resolveKnownFolder?.Invoke(folderId);
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                return false;
            }

            var relative = trimmed[(closeBrace + 1)..].TrimStart('\\', '/');
            if (relative.Length == 0)
            {
                return false;
            }

            normalizedPath = WindowGrouping.NormalizeExecutablePath(Path.Combine(folderPath, relative));
            return true;
        }

        if (Path.IsPathFullyQualified(trimmed))
        {
            normalizedPath = WindowGrouping.NormalizeExecutablePath(trimmed);
            return true;
        }

        return false;
    }

    public static TaskbarButtonCandidate? SelectTaskbarButton(
        IReadOnlyList<TaskbarButtonCandidate> candidates,
        TaskbarRestoreTarget target,
        Func<Guid, string?>? resolveKnownFolder = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(target);

        var eligible = candidates.Where(IsTaskbarAppButton).ToArray();
        if (eligible.Length == 0)
        {
            return null;
        }

        var targetAumid = NullIfBlank(target.AppUserModelId);
        var targetExe = string.IsNullOrWhiteSpace(target.ExecutablePath)
            ? null
            : WindowGrouping.NormalizeExecutablePath(target.ExecutablePath);
        var targetTitle = NullIfBlank(target.WindowTitle);
        var targetDisplayName = NullIfBlank(target.DisplayName);

        // Tier 1: Exact AppId match (AUMID or normalized executable path after KnownFolder expansion).
        var identityMatches = new List<TaskbarButtonCandidate>();
        foreach (var candidate in eligible)
        {
            if (!TryExtractAppId(candidate.AutomationId, out var rawAppId))
            {
                continue;
            }

            if (targetAumid is not null
                && string.Equals(rawAppId, targetAumid, StringComparison.OrdinalIgnoreCase))
            {
                identityMatches.Add(candidate);
                continue;
            }

            if (targetExe is not null
                && TryResolveAppIdPath(rawAppId, resolveKnownFolder, out var resolvedPath)
                && string.Equals(resolvedPath, targetExe, StringComparison.OrdinalIgnoreCase))
            {
                identityMatches.Add(candidate);
            }
        }

        if (identityMatches.Count == 1)
        {
            return identityMatches[0];
        }

        if (identityMatches.Count > 1)
        {
            return DisambiguateByWindowTitle(identityMatches, targetTitle);
        }

        // Tier 2: Unique name match for Win10 MSTaskListWClass or shortcuts with an opaque AppId.
        // Exclude any button whose AppId resolves to a different concrete executable path.
        var fallbackPool = new List<TaskbarButtonCandidate>(eligible.Length);
        foreach (var candidate in eligible)
        {
            if (targetExe is not null
                && TryExtractAppId(candidate.AutomationId, out var rawAppId)
                && TryResolveAppIdPath(rawAppId, resolveKnownFolder, out var resolvedPath)
                && !string.Equals(resolvedPath, targetExe, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            fallbackPool.Add(candidate);
        }

        if (fallbackPool.Count == 0)
        {
            return null;
        }

        if (targetTitle is not null)
        {
            var titleMatches = fallbackPool
                .Where(c => EqualsTrimmed(c.Name, targetTitle) || MatchesRunningButtonLabel(c.Name, targetTitle))
                .ToArray();
            if (titleMatches.Length == 1)
            {
                return titleMatches[0];
            }
            if (titleMatches.Length > 1)
            {
                return null;
            }
        }

        if (targetDisplayName is not null)
        {
            var displayMatches = fallbackPool
                .Where(c => MatchesRunningButtonLabel(c.Name, targetDisplayName))
                .ToArray();
            if (displayMatches.Length == 1)
            {
                return displayMatches[0];
            }
            if (displayMatches.Length > 1)
            {
                return null;
            }
        }

        if (targetExe is not null)
        {
            var exeName = Path.GetFileNameWithoutExtension(targetExe);
            if (!string.IsNullOrWhiteSpace(exeName) && exeName.Length >= 2)
            {
                var exeMatches = fallbackPool
                    .Where(c => MatchesRunningButtonLabel(c.Name, exeName))
                    .ToArray();
                if (exeMatches.Length == 1)
                {
                    return exeMatches[0];
                }
            }
        }

        return null;
    }

    public static TaskbarThumbnailCandidate? SelectThumbnailItem(
        IReadOnlyList<TaskbarThumbnailCandidate> candidates,
        string? windowTitle)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var title = NullIfBlank(windowTitle);
        if (title is null)
        {
            return null;
        }

        var actionable = candidates
            .Where(c => c.IsEnabled
                && (c.CanInvoke || c.CanSelect)
                && !string.IsNullOrWhiteSpace(c.Name)
                && !IsCloseThumbnailButton(c, title))
            .ToArray();
        if (actionable.Length == 0)
        {
            return null;
        }

        var exact = actionable.Where(c => EqualsTrimmed(c.Name, title)).ToArray();
        if (exact.Length == 1)
        {
            return exact[0];
        }
        if (exact.Length > 1)
        {
            return null;
        }

        var prefix = actionable.Where(c => StartsWithTitleBoundary(c.Name, title)).ToArray();
        return prefix.Length == 1 ? prefix[0] : null;
    }

    internal static bool MatchesRunningButtonLabel(string? buttonName, string label)
    {
        if (string.IsNullOrWhiteSpace(buttonName) || string.IsNullOrWhiteSpace(label))
        {
            return false;
        }

        var trimmed = buttonName.Trim();
        var prefix = label.Trim() + " - ";
        if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || trimmed.Length <= prefix.Length)
        {
            return false;
        }

        // Windows formats running taskbar labels across locales as "<Name> - <count> <localized text>".
        return char.IsAsciiDigit(trimmed[prefix.Length]);
    }

    private static TaskbarButtonCandidate? DisambiguateByWindowTitle(
        IReadOnlyList<TaskbarButtonCandidate> matches,
        string? targetTitle)
    {
        if (targetTitle is null)
        {
            return null;
        }

        var exact = matches.Where(c => EqualsTrimmed(c.Name, targetTitle)).ToArray();
        if (exact.Length == 1)
        {
            return exact[0];
        }

        var prefix = matches.Where(c => StartsWithTitleBoundary(c.Name, targetTitle)).ToArray();
        if (prefix.Length == 1)
        {
            return prefix[0];
        }

        var contains = matches
            .Where(c => !string.IsNullOrWhiteSpace(c.Name)
                && c.Name.Contains(targetTitle, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return contains.Length == 1 ? contains[0] : null;
    }

    private static bool IsCloseThumbnailButton(TaskbarThumbnailCandidate candidate, string windowTitle)
    {
        if (candidate.AutomationId.Contains("Close", StringComparison.OrdinalIgnoreCase)
            || candidate.ClassName.Contains("Close", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var name = candidate.Name.Trim();
        return (name.StartsWith("关闭", StringComparison.Ordinal)
                && !windowTitle.StartsWith("关闭", StringComparison.Ordinal))
            || (name.StartsWith("Close", StringComparison.OrdinalIgnoreCase)
                && !windowTitle.StartsWith("Close", StringComparison.OrdinalIgnoreCase));
    }

    private static bool EqualsTrimmed(string? value, string expected) =>
        !string.IsNullOrWhiteSpace(value)
        && string.Equals(value.Trim(), expected, StringComparison.OrdinalIgnoreCase);

    private static bool StartsWithTitleBoundary(string? value, string title)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (!trimmed.StartsWith(title, StringComparison.OrdinalIgnoreCase) || trimmed.Length <= title.Length)
        {
            return false;
        }

        var next = trimmed[title.Length];
        return char.IsWhiteSpace(next) || next is '-' or '—' or '–';
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
