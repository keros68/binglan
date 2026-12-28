using BingLan.Core.Dock;

namespace BingLan.Core.Taskbar;

public readonly record struct TaskbarPassiveFocusInput(
    bool IsTaskbarForeground,
    bool AutoHideEnabled,
    long ElapsedSinceMinimizeMs,
    bool MinimizedWindowStillIconic,
    bool HasNewUserInput,
    bool HasVisibleApplicationWindow,
    bool PointerInTaskbarOrEdge,
    bool AnyModifierHeld,
    bool AnyMouseButtonDown,
    bool HasAttentionFlash,
    bool SystemPopupOpen);

public readonly record struct TaskbarPassiveVanishInput(
    bool IsTaskbarForeground,
    bool AutoHideEnabled,
    long ElapsedSinceVanishMs,
    bool TrackedWindowGoneOrHidden,
    bool CameFromTaskbarNavigation,
    bool HasVisibleApplicationWindow,
    bool PointerInTaskbarOrEdge,
    bool AnyModifierHeld,
    bool AnyMouseButtonDown,
    bool HasAttentionFlash,
    bool SystemPopupOpen,
    bool HasNewUserInput = false);

/// <summary>
/// Pure gating rules for recovering from Windows 11's passive foreground fallback to
/// <c>Shell_TrayWnd</c> right after minimizing or closing/hiding the last visible ordinary
/// application window, which otherwise expands and strands an auto-hidden taskbar over an empty desktop.
/// </summary>
public static class TaskbarPassiveFocusRules
{
    public const long MinimizeGraceWindowMs = 600;

    /// <summary>
    /// Records a user minimize only when it originates from a regular window and the
    /// pointer is not over the taskbar (so clicking a taskbar button to minimize is never
    /// intercepted).
    /// </summary>
    public static bool ShouldRecordMinimize(bool isTaskbarOrShellWindow, bool pointerInTaskbar) =>
        !isTaskbarOrShellWindow && !pointerInTaskbar;

    /// <summary>
    /// Distinguishes intentional post-minimize keyboard/click input (cursor stationary while
    /// <c>GetLastInputInfo</c> advanced after a mouse-button-up minimize) from harmless pointer
    /// drift away from the taskbar or key-release events of a keyboard-initiated minimize.
    /// </summary>
    public static bool HasStationaryPostMinimizeInput(
        bool hadModifierAtMinimizeStart,
        uint? inputTickAtMinimize,
        uint? currentInputTick,
        int originCursorX,
        int originCursorY,
        int currentCursorX,
        int currentCursorY)
    {
        if (hadModifierAtMinimizeStart || inputTickAtMinimize is not { } startTick || currentInputTick is not { } nowTick)
        {
            return false;
        }

        if (startTick == nowTick)
        {
            return false;
        }

        return originCursorX == currentCursorX && originCursorY == currentCursorY;
    }

    public static bool ShouldDeferWhileInputHeld(
        bool isTaskbarForeground,
        bool autoHideEnabled,
        long elapsedMs,
        bool targetGoneOrIconic,
        bool pointerInTaskbarOrEdge,
        bool anyModifierHeld,
        bool anyMouseButtonDown,
        bool systemPopupOpen) =>
        isTaskbarForeground
        && autoHideEnabled
        && targetGoneOrIconic
        && elapsedMs >= 0
        && elapsedMs <= MinimizeGraceWindowMs
        && !pointerInTaskbarOrEdge
        && !systemPopupOpen
        && (anyModifierHeld || anyMouseButtonDown);

    public static bool ShouldRestoreDesktopFocus(TaskbarPassiveFocusInput input) =>
        input.IsTaskbarForeground
        && input.AutoHideEnabled
        && input.MinimizedWindowStillIconic
        && !input.HasNewUserInput
        && !input.HasVisibleApplicationWindow
        && input.ElapsedSinceMinimizeMs >= 0
        && input.ElapsedSinceMinimizeMs <= MinimizeGraceWindowMs
        && !input.PointerInTaskbarOrEdge
        && !input.AnyModifierHeld
        && !input.AnyMouseButtonDown
        && !input.HasAttentionFlash
        && !input.SystemPopupOpen;

    public static bool ShouldRestoreAfterWindowVanished(TaskbarPassiveVanishInput input) =>
        input.IsTaskbarForeground
        && input.AutoHideEnabled
        && input.TrackedWindowGoneOrHidden
        && !input.CameFromTaskbarNavigation
        && !input.HasNewUserInput
        && !input.HasVisibleApplicationWindow
        && input.ElapsedSinceVanishMs >= 0
        && input.ElapsedSinceVanishMs <= MinimizeGraceWindowMs
        && !input.PointerInTaskbarOrEdge
        && !input.AnyModifierHeld
        && !input.AnyMouseButtonDown
        && !input.HasAttentionFlash
        && !input.SystemPopupOpen;

    public static bool IsPointerNearTaskbarOrEdge(
        int cursorX,
        int cursorY,
        PixelRect taskbarBounds,
        PixelRect monitorBounds,
        DockEdge taskbarEdge,
        int edgeTolerancePixels = 16)
    {
        if (taskbarBounds.HasArea
            && taskbarBounds.ContainsPoint(cursorX, cursorY))
        {
            return true;
        }

        if (!monitorBounds.HasArea)
        {
            return false;
        }

        var tol = Math.Max(2, edgeTolerancePixels);
        return taskbarEdge switch
        {
            DockEdge.Top => cursorX >= monitorBounds.Left && cursorX < monitorBounds.Right
                && cursorY >= monitorBounds.Top && cursorY < monitorBounds.Top + tol,
            DockEdge.Left => cursorY >= monitorBounds.Top && cursorY < monitorBounds.Bottom
                && cursorX >= monitorBounds.Left && cursorX < monitorBounds.Left + tol,
            DockEdge.Right => cursorY >= monitorBounds.Top && cursorY < monitorBounds.Bottom
                && cursorX >= monitorBounds.Right - tol && cursorX < monitorBounds.Right,
            _ => cursorX >= monitorBounds.Left && cursorX < monitorBounds.Right
                && cursorY >= monitorBounds.Bottom - tol && cursorY < monitorBounds.Bottom
        };
    }
}
