using System.Text.Json;
using System.Text.Json.Serialization;
using BingLan.Core.Dock;

namespace BingLan.Core.Taskbar;

public enum TaskbarFullHideForeground { Unknown, Ordinary, Panel, Taskbar, Popup }

public readonly record struct TaskbarFullHideDecision(bool Show, bool PanelSession, bool SessionEnded);

public enum TaskbarHidePhase { Preparing, Confirming, Auxiliary }

public sealed class TaskbarHideTimeout
{
    private const int PreparationMs = 3000;
    private const int ConfirmationMs = 1500;
    private long? _pendingSince;
    private long? _preparationSince;
    private long? _visibilitySince;
    private long? _auxiliarySince;

    public void Reset() => _pendingSince = _preparationSince = _visibilitySince = _auxiliarySince = null;

    public bool HasExpired(long now, TaskbarHidePhase phase)
    {
        _pendingSince ??= now;
        var elapsed = now - _pendingSince.Value;
        if (elapsed >= PreparationMs + ConfirmationMs) return true;

        // All menu paths need the same hidden, input-enabled bars. Switching
        // between them must not renew the deadline for that native state.
        if (phase == TaskbarHidePhase.Auxiliary)
        {
            _preparationSince = null;
            _auxiliarySince ??= now;
            return now - _auxiliarySince.Value >= ConfirmationMs;
        }
        _auxiliarySince = null;
        _preparationSince ??= now;
        // A periodic flags check can temporarily make the bars look unprepared
        // again. Only the first ready observation starts the confirmation clock.
        if (phase == TaskbarHidePhase.Confirming) _visibilitySince ??= now;
        return _visibilitySince is { } since ? now - since >= ConfirmationMs : now - _preparationSince.Value >= PreparationMs;
    }
}

public static class TaskbarFullHideRules
{
    public static TaskbarHidePhase HidePhase(bool maskReady, bool settingsReady, bool inputsReady) =>
        maskReady && settingsReady && inputsReady ? TaskbarHidePhase.Confirming : TaskbarHidePhase.Preparing;

    /// <summary>Attempts every taskbar even when an earlier display needs another recovery attempt.</summary>
    public static bool ApplyToAll<T>(IReadOnlyList<T> taskbars, Func<T, bool> apply)
    {
        var completed = true;
        for (var index = 0; index < taskbars.Count; index++)
            completed &= apply(taskbars[index]);
        return completed;
    }

    public static string? UnavailableReason(bool supported, bool hasTopBarTray, bool hasDockTray) =>
        !supported ? "当前环境不支持冰蓝托盘面板。"
        : !hasTopBarTray && !hasDockTray ? "请开启 Dock 的「控制中心按钮」或顶部信息条的「托盘」模块。"
        : null;

    public static bool ShouldDeferTrayClose(bool restorePending, bool keepFullHide, bool otherTrayAvailable) =>
        restorePending && !(keepFullHide && otherTrayAvailable);

    public static TaskbarFullHideForeground Classify(string name, string? process)
    {
        if (name.Length == 0 || process is null) return TaskbarFullHideForeground.Unknown;
        return Classify(name, ShellSurfaceWindows.ClassifySystemMenu(name, process));
    }

    public static TaskbarFullHideForeground Classify(string name, SystemSurfaceKind surface) =>
        surface switch
        {
            SystemSurfaceKind.Taskbar => TaskbarFullHideForeground.Taskbar,
            SystemSurfaceKind.TaskbarPopup => name is "TopLevelWindowForOverflowXamlIsland"
                or "NotifyIconOverflowWindow" or "LauncherTipContextMenu"
                ? TaskbarFullHideForeground.Panel : TaskbarFullHideForeground.Popup,
            SystemSurfaceKind.GlobalSystemMenu => TaskbarFullHideForeground.Panel,
            _ => TaskbarFullHideForeground.Ordinary
        };

    public static TaskbarFullHideDecision Decide(TaskbarFullHideForeground foreground, bool panelSession,
        bool revealing, long foregroundMs, bool pointerOverBar, bool taskbarMenuOpen = false)
    {
        if (revealing || foreground == TaskbarFullHideForeground.Panel) return new(true, true, false);
        if (taskbarMenuOpen && foreground is TaskbarFullHideForeground.Taskbar or TaskbarFullHideForeground.Popup
            or TaskbarFullHideForeground.Unknown)
            return new(true, true, false);
        if (!panelSession) return default;
        if (foreground == TaskbarFullHideForeground.Taskbar && foregroundMs >= 600 && !pointerOverBar)
            return new(false, false, true);
        return foreground is TaskbarFullHideForeground.Taskbar or TaskbarFullHideForeground.Popup
            or TaskbarFullHideForeground.Unknown ? new(true, true, false) : new(false, false, true);
    }

    public static bool ShouldReleaseFocus(bool initial, bool sessionEnded, long? sinceMinimizeMs, bool modifierHeld) =>
        initial || (sinceMinimizeMs is >= 0 and <= TaskbarPassiveFocusRules.MinimizeGraceWindowMs && !modifierHeld) || (sessionEnded && !modifierHeld);

    public static bool CanChangeVisibility(bool show, bool inputEnabled) => show == inputEnabled;

    public static bool IsStillHidden(bool? lastSettledShow, bool show, bool inputEnabled, bool visible) =>
        lastSettledShow == false && !show && !inputEnabled && !visible;

    /// <summary>
    /// Win+X quick-link menu only needs taskbar input enabled so its owned XAML popup can
    /// take focus; keeping the taskbar window hidden avoids popping the native bar into view.
    /// </summary>
    public static bool ShouldKeepTaskbarHiddenForQuickLink(
        bool quickLinkActive,
        bool explicitReveal,
        bool otherPanelForeground) =>
        quickLinkActive && !explicitReveal && !otherPanelForeground;

    public const int MaxTransientStartupAttempts = 3;
    public const int TransientStartupRetryDelayMs = 2000;

    /// <summary>
    /// Start menu opened from the Dock only needs taskbar input enabled while keeping the
    /// fully hidden native taskbar off screen. An explicit reveal or another non-Start
    /// system panel (such as Quick Settings or tray overflow) still reveals the bar.
    /// </summary>
    public static bool ShouldKeepTaskbarHiddenForStartMenu(
        bool startMenuActive,
        bool explicitReveal,
        bool otherPanelForeground) =>
        startMenuActive && !explicitReveal && !otherPanelForeground;

    /// <summary>
    /// Native tray overflow opened from the BingLan top bar only needs taskbar input enabled
    /// while keeping the fully hidden native taskbar off screen. An explicit reveal or another
    /// system panel (such as Start or Quick Settings) still reveals the bar.
    /// </summary>
    public static bool ShouldKeepTaskbarHiddenForNativeTray(
        bool nativeTrayActive,
        bool explicitReveal,
        bool otherPanelForeground) =>
        nativeTrayActive && !explicitReveal && !otherPanelForeground;

    /// <summary>
    /// Transient startup failures while Explorer settles (boot or Explorer restart) may
    /// retry a bounded number of times; permanent environment blocks or active restores
    /// never retry.
    /// </summary>
    public static bool ShouldRetryStartupFailure(
        int failureCount,
        bool permanentEnvironmentBlock,
        bool isRestoring) =>
        !permanentEnvironmentBlock && !isRestoring && failureCount is >= 1 and < MaxTransientStartupAttempts;

    /// <summary>
    /// Silent tray-icon invocation only needs taskbar input enabled while keeping the fully
    /// hidden native taskbar off screen. An explicit reveal, active panel session, or another
    /// system panel taking foreground takes precedence.
    /// </summary>
    public static bool ShouldKeepTaskbarHiddenForSilentInput(
        bool silentInputActive,
        bool explicitReveal,
        bool panelSession,
        bool otherPanelForeground) =>
        silentInputActive && !explicitReveal && !panelSession && !otherPanelForeground;
}

// The recovery state describes the user's original setting across Explorer restarts.
public sealed record TaskbarFullHideShell(uint ExplorerPid, long ExplorerStartedUtcTicks, long[] TaskbarHandles);

public sealed record TaskbarFullHideJournal(int SchemaVersion, Guid RunId, int HostPid,
    long HostStartedUtcTicks, [property: JsonRequired] int OriginalAppBarFlags,
    TaskbarFullHideShell? Shell = null)
{
    public const int CurrentSchemaVersion = 1;

    public bool MatchesShell(uint pid, long started, ReadOnlySpan<long> handles) =>
        Shell is { } shell && shell.ExplorerPid == pid && shell.ExplorerStartedUtcTicks == started
        && shell.TaskbarHandles.AsSpan().SequenceEqual(handles);

    public bool CanApplyTo(TaskbarFullHideJournal? current) =>
        Shell is { } shell && current?.RunId == RunId
        && current.MatchesShell(shell.ExplorerPid, shell.ExplorerStartedUtcTicks, shell.TaskbarHandles);

    public static TaskbarFullHideJournal? Parse(string json)
    {
        try
        {
            var record = JsonSerializer.Deserialize<TaskbarFullHideJournal>(json);
            return record is { SchemaVersion: CurrentSchemaVersion, HostPid: > 0,
                HostStartedUtcTicks: > 0 and <= 3155378975999999999L, OriginalAppBarFlags: >= 0 and <= 3 }
                && record.RunId != Guid.Empty
                && (record.Shell is null || record.Shell is { ExplorerPid: > 0,
                    ExplorerStartedUtcTicks: > 0 and <= 3155378975999999999L, TaskbarHandles.Length: > 0 }
                    && record.Shell.TaskbarHandles.All(handle => handle != 0)) ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
