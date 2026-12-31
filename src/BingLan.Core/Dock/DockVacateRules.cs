using BingLan.Core.Models;
using BingLan.Core.Taskbar;

namespace BingLan.Core.Dock;

/// <summary>
/// Decides when a reserved dock gives up its work-area strip: while a window is
/// maximized on the dock's monitor, the strip is released so the window can use
/// the full height, and the dock follows smart-hide rules until it is restored.
/// Smart hide already clears the dock for maximized windows, so the rule only
/// applies to the reserved mode.
/// </summary>
public static class DockVacateRules
{
    public static bool ShouldReleaseForMaximized(
        DockVisibilityMode visibilityMode,
        bool releaseWhenMaximized,
        bool foregroundMaximizedOnDockMonitor,
        bool releaseForBackgroundMaximizedWindow = false,
        bool backgroundMaximizedOnDockMonitor = false) =>
        CanReleaseForMaximized(visibilityMode, releaseWhenMaximized)
        && (foregroundMaximizedOnDockMonitor || (releaseForBackgroundMaximizedWindow && backgroundMaximizedOnDockMonitor));

    public static bool CanReleaseForMaximized(DockVisibilityMode visibilityMode, bool releaseWhenMaximized) =>
        visibilityMode == DockVisibilityMode.ReserveWorkArea
        && releaseWhenMaximized;

    /// <summary>
    /// Per-edge tolerance in physical pixels when deciding whether a foreground window covers a
    /// monitor. Fractional DPI scales (such as 125% or 150%, e.g. 2560x1600 -> 1706.67x1066.67 DIP)
    /// can round a full-screen window's DWM extended frame bounds inward by 1-2 physical pixels.
    /// </summary>
    public const int FullScreenEdgeTolerancePixels = 2;

    /// <summary>
    /// Intrusion tolerance in physical pixels along the dock's inner edge so minor frame rounding
    /// next to the work-area boundary does not count as covering a reserved dock.
    /// </summary>
    public const int ReservedDockIntrusionTolerancePixels = 4;

    public static bool CoversMonitor(
        PixelRect windowBounds,
        PixelRect monitorBounds,
        int edgeTolerancePixels = FullScreenEdgeTolerancePixels)
    {
        if (!windowBounds.HasArea || !monitorBounds.HasArea)
        {
            return false;
        }

        var tolerance = Math.Max(0, edgeTolerancePixels);
        return windowBounds.Left <= monitorBounds.Left + tolerance
            && windowBounds.Top <= monitorBounds.Top + tolerance
            && windowBounds.Right >= monitorBounds.Right - tolerance
            && windowBounds.Bottom >= monitorBounds.Bottom - tolerance;
    }

    /// <summary>
    /// Whether an external non-overlay foreground window spans along the dock's screen edge and
    /// intrudes into the reserved dock strip (for example a fullscreen video clipped below a top bar
    /// or a maximized browser that ignored the AppBar work-area reservation). Ordinary floating
    /// windows dragged partway onto the dock do not span the monitor edge and return false.
    /// </summary>
    public static bool IsSpanningWindowCoveringReservedDock(
        PixelRect foregroundBounds,
        PixelRect dockBounds,
        PixelRect monitorBounds,
        DockEdge edge)
    {
        if (!foregroundBounds.HasArea || !dockBounds.HasArea || !monitorBounds.HasArea)
        {
            return false;
        }

        var normalizedEdge = DockEdgeRules.Normalize(edge);
        var edgeTol = FullScreenEdgeTolerancePixels;
        var seamTol = ReservedDockIntrusionTolerancePixels;

        return normalizedEdge switch
        {
            DockEdge.Left =>
                foregroundBounds.Left <= monitorBounds.Left + edgeTol
                && foregroundBounds.Left < dockBounds.Right - seamTol
                && foregroundBounds.Right > dockBounds.Left
                && (foregroundBounds.Top <= monitorBounds.Top + edgeTol
                    || foregroundBounds.Bottom >= monitorBounds.Bottom - edgeTol)
                && foregroundBounds.Height >= monitorBounds.Height * 85 / 100,
            DockEdge.Right =>
                foregroundBounds.Right >= monitorBounds.Right - edgeTol
                && foregroundBounds.Right > dockBounds.Left + seamTol
                && foregroundBounds.Left < dockBounds.Right
                && (foregroundBounds.Top <= monitorBounds.Top + edgeTol
                    || foregroundBounds.Bottom >= monitorBounds.Bottom - edgeTol)
                && foregroundBounds.Height >= monitorBounds.Height * 85 / 100,
            _ =>
                foregroundBounds.Bottom >= monitorBounds.Bottom - edgeTol
                && foregroundBounds.Bottom > dockBounds.Top + seamTol
                && foregroundBounds.Top < dockBounds.Bottom
                && foregroundBounds.Left <= monitorBounds.Left + edgeTol
                && foregroundBounds.Right >= monitorBounds.Right - edgeTol
        };
    }

    /// <summary>
    /// Decides whether a Dock actively reserving work area should drop behind the foreground
    /// window. Unlike smart-hide mode (where a maximized window legitimately fills an unreserved
    /// monitor), an ordinary maximized window obeying our AppBar reservation stops at the work-area
    /// boundary and never covers the monitor or spans across the reserved dock strip.
    /// </summary>
    public static bool ShouldReservedDockYield(
        bool isTrueFullScreen,
        bool coversMonitor,
        bool foregroundOwnProcess,
        bool isToolOrOverlayWindow,
        PixelRect foregroundBounds,
        PixelRect dockBounds,
        PixelRect monitorBounds,
        DockEdge edge)
    {
        if (isTrueFullScreen)
        {
            return true;
        }

        if (foregroundOwnProcess || isToolOrOverlayWindow)
        {
            return false;
        }

        if (coversMonitor)
        {
            return true;
        }

        return IsSpanningWindowCoveringReservedDock(foregroundBounds, dockBounds, monitorBounds, edge);
    }

    /// <summary>
    /// Work-area geometry alone cannot distinguish games from ordinary custom-framed apps.
    /// A verified game executable may use the work area with or without maximization or a border.
    /// </summary>
    public static bool IsGameCoveringWorkArea(
        bool coversWorkArea,
        bool isKnownGame,
        bool isToolOrOverlayWindow) =>
        coversWorkArea && isKnownGame && !isToolOrOverlayWindow;

    // Riot documents the in-game process separately from LeagueClient and its launcher.
    // Keep this name limited to verified reports. Other games come from Windows' own list by
    // full path. Store folders are no evidence: they also hold ordinary tools. Unknown games
    // still use true-full-screen detection and the existing session game-mode control.
    public static bool IsKnownGameExecutable(string? executablePath, IReadOnlySet<string>? windowsGames = null) =>
        !string.IsNullOrWhiteSpace(executablePath)
        && (string.Equals(Path.GetFileName(executablePath), "League of Legends.exe", StringComparison.OrdinalIgnoreCase)
            || windowsGames?.Contains(WindowGrouping.NormalizeExecutablePath(executablePath)) == true);

    /// <summary>Full executable paths usable for an exact match; bare names and other files are dropped.</summary>
    public static IReadOnlySet<string> GamePaths(IEnumerable<string?> recordedPaths) =>
        recordedPaths
            .Select(path => path?.Trim().Trim('"') ?? string.Empty)
            .Where(Path.IsPathFullyQualified)
            .Select(WindowGrouping.NormalizeExecutablePath)
            .Where(path => path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// How long after the Dock appears from hiding its buttons ignore presses. A click aimed at
    /// the window under the pointer (a game pushing the pointer to the screen edge) would
    /// otherwise land on the Dock that just slid in under it and open an app.
    /// </summary>
    public static readonly TimeSpan RevealClickGuard = TimeSpan.FromMilliseconds(400);

    public static bool IgnoresPressAfterReveal(long revealedAtTicks, long nowTicks) =>
        revealedAtTicks > 0 && nowTicks - revealedAtTicks >= 0
        && nowTicks - revealedAtTicks < (long)RevealClickGuard.TotalMilliseconds;

    public static bool IsTrueFullScreen(
        bool coversMonitor,
        bool foregroundIsZoomed,
        bool hasStandardWindowChrome = false,
        bool isToolOrOverlayWindow = false,
        bool isTopmost = false) =>
        coversMonitor
        && !foregroundIsZoomed
        && !isToolOrOverlayWindow
        && (!hasStandardWindowChrome || isTopmost);

    /// <summary>
    /// Whether an unowned foreground window may inherit full-screen status from a same-process
    /// full-screen window immediately behind it in Z-order (for example Chromium's unowned F11
    /// download bubble or a Save As dialog). Normal standalone top-level application windows
    /// (maximized, or with standard resizable caption/frame chrome without popup/dialog/tool
    /// characteristics) return false so switching between two windows of the same browser
    /// restores normal Dock/TopBar behavior.
    /// </summary>
    public static bool IsTransientFullScreenChildWindow(
        bool isZoomed,
        bool isPopup,
        bool isDialogClass,
        bool isToolWindow,
        bool hasStandardResizableFrame,
        bool isAppWindow)
    {
        if (isZoomed)
        {
            return false;
        }
        if (isDialogClass || isToolWindow)
        {
            return true;
        }
        if (isPopup && !hasStandardResizableFrame && !isAppWindow)
        {
            return true;
        }
        return !hasStandardResizableFrame && !isAppWindow;
    }

    /// <summary>
    /// Effective full-screen state on the bar's monitor: true when either the foreground window
    /// itself is a true full-screen surface, or the foreground window is an owned dialog/popup
    /// (e.g. a browser download bubble or Save As dialog) sitting directly in front of a true
    /// full-screen window belonging to the same owner/process on that monitor.
    /// </summary>
    public static bool IsEffectiveFullScreen(
        bool foregroundIsTrueFullScreen,
        bool backingWindowIsTrueFullScreen) =>
        foregroundIsTrueFullScreen || backingWindowIsTrueFullScreen;

    /// <summary>
    /// Whether a taskbar flash notification (<c>HSHELL_FLASH</c>) may temporarily reveal a
    /// smart-hidden dock. Never reveals over a true full-screen app or while suppressed.
    /// </summary>
    public static bool ShouldRevealOnAttention(
        bool usesSmartHide,
        bool revealOnAttention,
        bool isFullScreen,
        bool isSuppressed = false) =>
        usesSmartHide && revealOnAttention && !isFullScreen && !isSuppressed;

    /// <summary>
    /// Whether a foreground window is a transient menu, popup, dialog, or tool overlay
    /// (such as a Win32 <c>#32768</c> context menu or an app's custom popup menu) whose
    /// underlying owner/same-process window should remain counted for smart-hide overlap
    /// and maximized-window vacation.
    /// </summary>
    public static bool IsTransientPopupForSmartHide(
        string className,
        bool isZoomed,
        bool isPopup,
        bool isToolWindow,
        bool hasStandardResizableFrame,
        bool isAppWindow)
    {
        if (isZoomed)
        {
            return false;
        }

        if (string.Equals(className, "#32768", StringComparison.Ordinal))
        {
            return true;
        }

        return IsTransientFullScreenChildWindow(
            isZoomed: false,
            isPopup: isPopup,
            isDialogClass: string.Equals(className, "#32770", StringComparison.Ordinal),
            isToolWindow: isToolWindow,
            hasStandardResizableFrame: hasStandardResizableFrame,
            isAppWindow: isAppWindow);
    }

    /// <summary>
    /// Combines the direct foreground window with a resolved backing host window (when
    /// foreground is a transient popup/context menu) so smart-hide and maximize-vacate
    /// stay stable while menus open over an overlapping or maximized application.
    /// </summary>
    public static (bool WindowOverlapsDock, bool OverlapIsMaximizedWindow) ResolveEffectiveSmartHideOverlap(
        bool foregroundOverlapsDock,
        bool foregroundMaximizedOnDockMonitor,
        bool backingOverlapsDock,
        bool backingMaximizedOnDockMonitor) =>
        (foregroundOverlapsDock || backingOverlapsDock,
            foregroundMaximizedOnDockMonitor || backingMaximizedOnDockMonitor);

    /// <summary>
    /// A visible native taskbar can expand on hover without becoming foreground.
    /// Ignore its collapsed edge strip and keep the test local to this monitor.
    /// </summary>
    public static bool ShouldYieldToVisibleTaskbar(
        PixelRect taskbarBounds,
        PixelRect monitorBounds,
        PixelRect dockBounds,
        DockEdge taskbarEdge,
        bool silentTrayBootstrapActive = false) =>
        !silentTrayBootstrapActive
        && taskbarBounds.HasArea && monitorBounds.HasArea && dockBounds.HasArea
        && taskbarBounds.Intersects(monitorBounds)
        && taskbarBounds.Intersects(dockBounds)
        && !TaskbarLayoutRules.IsCollapsedAutoHideTaskbar(taskbarBounds, monitorBounds, taskbarEdge);

    /// <summary>
    /// The taskbar and its local popups only need the space they actually occupy.
    /// A screen-sized popup host provides no usable popup bounds. Global menus
    /// (Start, Search, Quick Settings) keep their dedicated yield behavior.
    /// During a silent background tray-overflow bootstrap, transient Explorer taskbar
    /// or overflow-popup focus/visibility spikes must not make the Dock flicker away.
    /// </summary>
    public static bool ShouldYieldToSystemSurface(
        SystemSurfaceKind surfaceKind,
        PixelRect surfaceBounds,
        PixelRect monitorBounds,
        PixelRect dockBounds,
        bool silentTrayBootstrapActive = false) =>
        surfaceKind switch
        {
            SystemSurfaceKind.GlobalSystemMenu => true,
            SystemSurfaceKind.Taskbar => !silentTrayBootstrapActive && surfaceBounds.Intersects(dockBounds),
            SystemSurfaceKind.TaskbarPopup => !silentTrayBootstrapActive
                && surfaceBounds.Intersects(dockBounds)
                && !CoversMonitor(surfaceBounds, monitorBounds),
            _ => false
        };
}

public enum SystemSurfaceKind
{
    None,
    Taskbar,
    TaskbarPopup,
    GlobalSystemMenu,
    PassiveShellWindow
}
