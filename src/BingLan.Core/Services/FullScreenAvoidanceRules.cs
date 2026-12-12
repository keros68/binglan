using BingLan.Core.Dock;

namespace BingLan.Core.Services;

public enum GameModeStatus
{
    Off,
    Automatic,
    Manual,
    PausedForFullScreen
}

/// <summary>
/// Pure decision rules coordinating automatic full-screen avoidance with manual
/// do-not-disturb (game mode) so Win32/WPF surfaces and tests share one policy.
/// </summary>
public static class FullScreenAvoidanceRules
{
    public static bool IsActive(GameModeStatus status) =>
        status is GameModeStatus.Manual or GameModeStatus.Automatic;

    /// <summary>
    /// A manual session survives display changes. Dismissing an automatic session
    /// lasts until the last visible full-screen surface goes away.
    /// </summary>
    public static GameModeStatus ResolveGameMode(
        GameModeStatus current, bool automaticEnabled, bool fullScreenVisible, bool? userRequest = null)
    {
        var automatic = automaticEnabled && fullScreenVisible;
        if (userRequest == false)
        {
            return automatic ? GameModeStatus.PausedForFullScreen : GameModeStatus.Off;
        }
        if (current == GameModeStatus.Manual)
        {
            return GameModeStatus.Manual;
        }
        if (!automatic)
        {
            return userRequest == true ? GameModeStatus.Manual : GameModeStatus.Off;
        }
        return current == GameModeStatus.PausedForFullScreen && userRequest is null
            ? GameModeStatus.PausedForFullScreen : GameModeStatus.Automatic;
    }

    /// <summary>
    /// Minimum fraction of a monitor's area a non-foreground normal window must cover
    /// before it counts as obstructing a visible full-screen window beneath it.
    /// Small floating widgets or PiP corners stay below this threshold.
    /// </summary>
    public const double SignificantObstructionAreaRatio = 0.25d;
    /// <summary>
    /// Business hotkeys (launcher, peek, quick todo, etc.) are unregistered while either
    /// manual game mode is active or a game-like full-screen app owns the foreground,
    /// freeing those chords for the game itself.
    /// </summary>
    public static bool ShouldSuspendBusinessHotkeys(
        bool gameModeActive,
        bool gameLikeFullScreenInFront) =>
        gameModeActive || gameLikeFullScreenInFront;

    /// <summary>
    /// Suppresses the bottom-edge auto-hide blocker strip on a monitor when either manual
    /// game mode is active or that monitor currently shows an unobstructed full-screen
    /// surface. While taskbar full-hide owns the edge, blocking stays on unless full-hide
    /// itself is paused.
    /// </summary>
    public static bool ShouldSuppressCornerRevealOnMonitor(
        bool manualGameModeActive,
        bool monitorHasFullScreen,
        bool fullHideBlocking) =>
        !fullHideBlocking && (manualGameModeActive || monitorHasFullScreen);

    /// <summary>
    /// Defers card reflow and state persistence during resolution-only display changes
    /// (such as stretched exclusive full-screen games) while keeping real monitor
    /// plug/unplug topology changes immediate.
    /// </summary>
    public static bool ShouldDeferDisplayLayoutChange(
        bool gameModeActive,
        bool gameLikeFullScreenInFront,
        bool topologyChanged) =>
        !topologyChanged && (gameModeActive || gameLikeFullScreenInFront);

    /// <summary>
    /// When manual game mode is triggered via hotkey while an active taskbar full-hide
    /// session is running and a game-like full-screen surface is visible on any monitor,
    /// defer restoring the native taskbar until no visible full-screen surface remains
    /// so the taskbar does not flash mid-game.
    /// </summary>
    public static bool ShouldDeferTaskbarRestoreOnGameMode(
        bool gameModeActive,
        bool taskbarFullHideActive,
        bool anyVisibleFullScreen) =>
        gameModeActive && taskbarFullHideActive && anyVisibleFullScreen;

    /// <summary>
    /// Determines whether an ordinary visible window intersecting <paramref name="monitorBounds"/>
    /// meaningfully obstructs any full-screen surface beneath it on that monitor.
    /// </summary>
    public static bool IsSignificantMonitorObstruction(
        PixelRect windowBounds,
        PixelRect monitorBounds,
        bool isForegroundWindow)
    {
        if (!windowBounds.HasArea || !monitorBounds.HasArea)
        {
            return false;
        }

        var left = Math.Max(windowBounds.Left, monitorBounds.Left);
        var top = Math.Max(windowBounds.Top, monitorBounds.Top);
        var right = Math.Min(windowBounds.Right, monitorBounds.Right);
        var bottom = Math.Min(windowBounds.Bottom, monitorBounds.Bottom);
        if (right <= left || bottom <= top)
        {
            return false;
        }

        if (isForegroundWindow)
        {
            return true;
        }

        var overlapArea = (double)(right - left) * (bottom - top);
        var monitorArea = (double)monitorBounds.Width * monitorBounds.Height;
        return monitorArea > 0d && overlapArea / monitorArea >= SignificantObstructionAreaRatio;
    }

    /// <summary>
    /// Produces a stable topology fingerprint from connected monitor device names so
    /// resolution/DPI changes on the same monitors are distinguished from monitor
    /// connect/disconnect events.
    /// </summary>
    public static string BuildDisplayTopologyKey(IEnumerable<string> deviceNames)
    {
        ArgumentNullException.ThrowIfNull(deviceNames);
        return string.Join(
            "|",
            deviceNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim().ToUpperInvariant())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal));
    }
}
