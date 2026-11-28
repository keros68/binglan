using System.IO;

namespace BingLan.Core.Dock;

public sealed record TaskbarButtonCandidate(
    int Index,
    string AutomationId,
    string ClassName,
    string Name,
    bool IsEnabled,
    bool CanInvoke,
    bool FromTaskListHost = false,
    bool CanExpand = false,
    bool ControlsTargetWindow = false);

public sealed record TaskbarThumbnailCandidate(
    int Index,
    string AutomationId,
    string ClassName,
    string Name,
    bool IsEnabled,
    bool CanInvoke,
    bool CanSelect,
    bool IsListItem = false);

public sealed record TaskbarRestoreTarget(
    string? AppUserModelId,
    string? ExecutablePath,
    string? WindowTitle,
    string? DisplayName,
    int? LiveWindowCount = null);

public sealed record TaskbarButtonMatch(TaskbarButtonCandidate Candidate, bool IsGrouped);

public enum TaskbarRestoreOutcome
{
    NotRestored,
    Restored,
    WindowClosed
}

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

        if (!candidate.IsEnabled || !(candidate.CanInvoke || candidate.CanExpand))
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

    public static TaskbarButtonMatch? SelectTaskbarButton(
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
        // Without any application identity a title alone cannot rule out another application's button.
        if (targetAumid is null && targetExe is null)
        {
            return null;
        }

        var targetTitle = string.IsNullOrWhiteSpace(target.WindowTitle) ? null : target.WindowTitle;
        var targetDisplayName = NullIfBlank(target.DisplayName);
        var exeName = Path.GetFileNameWithoutExtension(targetExe);
        TaskbarButtonMatch? Confirm(TaskbarButtonCandidate candidate) =>
            ConfirmRunningButton(candidate, targetTitle, target.LiveWindowCount);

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
            return Confirm(identityMatches[0]);
        }

        if (identityMatches.Count > 1)
        {
            var exact = identityMatches.Where(c => targetTitle is not null && string.Equals(c.Name, targetTitle, StringComparison.Ordinal)).ToArray();
            if (exact.Length != 1 || !exact[0].CanInvoke
                || !TryExtractAppId(exact[0].AutomationId, out var exactAppId)
                || identityMatches.Count(c => TryExtractAppId(c.AutomationId, out var id)
                    && string.Equals(id, exactAppId, StringComparison.OrdinalIgnoreCase)) < 2
                || TryParseRunningButtonLabel(exact[0].Name, out _, out _))
            {
                return null;
            }

            return new TaskbarButtonMatch(exact[0], IsGrouped: false);
        }

        // Tier 2: Unique name match for Win10 MSTaskListWClass or shortcuts with an opaque AppId.
        // Exclude any button whose AppId resolves to a different concrete executable path.
        var fallbackPool = new List<TaskbarButtonCandidate>(eligible.Length);
        foreach (var candidate in eligible)
        {
            if (TryExtractAppId(candidate.AutomationId, out var rawAppId))
            {
                var conflicts = TryResolveAppIdPath(rawAppId, resolveKnownFolder, out var resolvedPath)
                    ? targetExe is not null && !string.Equals(resolvedPath, targetExe, StringComparison.OrdinalIgnoreCase)
                    : targetAumid is not null && !string.Equals(rawAppId, targetAumid, StringComparison.OrdinalIgnoreCase);
                if (conflicts)
                {
                    continue;
                }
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
                .Where(c => string.Equals(c.Name, targetTitle, StringComparison.Ordinal)
                    || (TryParseRunningButtonLabel(c.Name, out var label, out _)
                        && string.Equals(label, targetTitle, StringComparison.Ordinal)))
                .ToArray();
            if (titleMatches.Length == 1)
            {
                return Confirm(titleMatches[0]);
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
                return Confirm(displayMatches[0]);
            }
            if (displayMatches.Length > 1)
            {
                return null;
            }
        }

        if (!string.IsNullOrWhiteSpace(exeName) && exeName.Length >= 2)
        {
            var exeMatches = fallbackPool
                .Where(c => MatchesRunningButtonLabel(c.Name, exeName))
                .ToArray();
            if (exeMatches.Length == 1)
            {
                return Confirm(exeMatches[0]);
            }
        }

        return null;
    }

    public static TaskbarThumbnailCandidate? SelectThumbnailItem(
        IReadOnlyList<TaskbarThumbnailCandidate> candidates,
        string? windowTitle)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        if (string.IsNullOrWhiteSpace(windowTitle))
        {
            return null;
        }

        var exact = candidates.Where(c => string.Equals(c.Name, windowTitle, StringComparison.Ordinal)).ToArray();
        if (exact.Length != 1 || !exact[0].IsEnabled || !(exact[0].CanInvoke || exact[0].CanSelect))
        {
            return null;
        }

        var item = exact[0];
        if (item.AutomationId.Contains("Close", StringComparison.OrdinalIgnoreCase)
            || item.ClassName.Contains("Close", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return item.IsListItem || item.ClassName == "TaskListThumbnail" ? item : null;
    }

    public static TaskbarRestoreOutcome EvaluateRestore(bool isLive, bool isMinimized, bool isTargetForeground)
    {
        if (!isLive)
        {
            return TaskbarRestoreOutcome.WindowClosed;
        }

        return !isMinimized && isTargetForeground
            ? TaskbarRestoreOutcome.Restored
            : TaskbarRestoreOutcome.NotRestored;
    }

    private static TaskbarButtonMatch? ConfirmRunningButton(
        TaskbarButtonCandidate candidate, string? targetTitle, int? liveWindowCount)
    {
        var hasRunningCount = TryParseRunningButtonLabel(candidate.Name, out _, out var count);
        if (hasRunningCount && count > 1)
        {
            return candidate.CanExpand ? new TaskbarButtonMatch(candidate, IsGrouped: true) : null;
        }

        // A counted label describes the app or shortcut, even when it equals a window title.
        var confirmedTitle = candidate.ControlsTargetWindow
            && string.Equals(candidate.Name, targetTitle, StringComparison.Ordinal);
        return candidate.CanInvoke && !candidate.CanExpand
            && (confirmedTitle || (hasRunningCount && liveWindowCount == 1))
            ? new TaskbarButtonMatch(candidate, IsGrouped: false)
            : null;
    }

    private static bool MatchesRunningButtonLabel(string buttonName, string label) =>
        TryParseRunningButtonLabel(buttonName, out var runningLabel, out _) && EqualsTrimmed(runningLabel, label);

    private static bool TryParseRunningButtonLabel(string buttonName, out string label, out int count)
    {
        label = string.Empty;
        count = 0;
        var name = buttonName.Trim();
        var separator = name.LastIndexOf(" - ", StringComparison.Ordinal);
        if (separator <= 0)
        {
            return false;
        }

        var suffix = name.AsSpan(separator + 3);
        var digits = 0;
        while (digits < suffix.Length && char.IsAsciiDigit(suffix[digits]))
        {
            digits++;
        }

        if (!int.TryParse(suffix[..digits], out count) || count < 1)
        {
            return false;
        }

        // Require a recognized running-window label. A title such as "Build - 2 errors"
        // also ends in digits and text, and is not evidence of a running or combined button.
        var description = suffix[digits..].Trim();
        if (description is not ("个运行窗口" or "個執行中的視窗" or "個執行中視窗" or "個の実行中のウィンドウ" or "個の実行中のウインドウ")
            && !description.Equals(count == 1 ? "running window" : "running windows", StringComparison.OrdinalIgnoreCase)
            && !description.Equals(count == 1 ? "laufendes Fenster" : "laufende Fenster", StringComparison.OrdinalIgnoreCase)
            && !description.Equals(count == 1 ? "ausgeführt Fenster" : "ausgeführte Fenster", StringComparison.OrdinalIgnoreCase)
            && !description.Equals(count == 1 ? "fenêtre en cours d’exécution" : "fenêtres en cours d’exécution", StringComparison.OrdinalIgnoreCase)
            && !description.Equals(count == 1 ? "fenêtre en cours d'exécution" : "fenêtres en cours d'exécution", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        label = name[..separator];
        return true;
    }

    private static bool EqualsTrimmed(string? value, string expected) =>
        !string.IsNullOrWhiteSpace(value)
        && string.Equals(value.Trim(), expected, StringComparison.OrdinalIgnoreCase);

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
