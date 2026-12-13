namespace BingLan.Core.TopBar;

/// <summary>
/// Observed visibility state of Windows native desktop icons (<c>FWF_NOICONS</c>).
/// <see cref="Unknown"/> represents a transient Explorer query failure and must never
/// be collapsed into <see cref="Visible"/>.
/// </summary>
public enum DesktopIconsVisibility
{
    Unknown = 0,
    Visible = 1,
    Hidden = 2
}

/// <summary>
/// Independent reasons that suppress the top bar window. The top bar remains closed while
/// any flag is set and reopens only when all active reasons clear back to <see cref="None"/>.
/// </summary>
[Flags]
public enum TopBarSuppressionReason
{
    None = 0,
    GameMode = 1 << 0,
    DesktopIconsVisible = 1 << 1
}

/// <summary>
/// Pure rules for top bar suppression reasons and desktop-icon-driven visibility hiding.
/// </summary>
public static class TopBarVisibilityRules
{
    /// <summary>
    /// Number of consecutive <see cref="DesktopIconsVisibility.Unknown"/> observations
    /// after which desktop-icon suppression fails open so the top bar cannot get stuck hidden.
    /// </summary>
    public const int UnknownFailOpenThreshold = 2;

    /// <summary>
    /// Tracks the user's request while the taskbar may still be restoring. Temporary desktop
    /// toggles and external Explorer changes use the same observed icon visibility.
    /// </summary>
    public static bool ShouldHideForDesktopIcons(
        bool hideWhenDesktopIconsVisible,
        DesktopIconsVisibility observedVisibility,
        bool previouslyRequested,
        int consecutiveUnknownCount)
    {
        if (!hideWhenDesktopIconsVisible)
        {
            return false;
        }

        return observedVisibility switch
        {
            DesktopIconsVisibility.Visible => true,
            DesktopIconsVisibility.Hidden => false,
            _ => consecutiveUnknownCount < UnknownFailOpenThreshold && previouslyRequested
        };
    }

    // Keep a tray entry available until Windows has confirmed recovery, including on startup.
    public static (bool SuppressTopBar, bool PauseFullHide) ResolveDesktopIconsBars(
        bool hideRequested, bool fullHideEnabled, bool restorePending) =>
        (hideRequested && !restorePending, hideRequested && fullHideEnabled);

    /// <summary>
    /// Updates the consecutive <see cref="DesktopIconsVisibility.Unknown"/> observation counter.
    /// </summary>
    public static int NextConsecutiveUnknownCount(
        DesktopIconsVisibility observedVisibility,
        int previousUnknownCount)
    {
        if (observedVisibility != DesktopIconsVisibility.Unknown)
        {
            return 0;
        }

        var normalized = previousUnknownCount < 0 ? 0 : previousUnknownCount;
        return normalized < int.MaxValue ? normalized + 1 : int.MaxValue;
    }

    public static TopBarSuppressionReason UpdateSuppression(
        TopBarSuppressionReason current,
        TopBarSuppressionReason reason,
        bool suppressed) =>
        reason == TopBarSuppressionReason.None
            ? current
            : suppressed
                ? current | reason
                : current & ~reason;

    public static bool IsSuppressed(TopBarSuppressionReason reasons) =>
        reasons != TopBarSuppressionReason.None;

    public static bool IsSuppressedBy(
        TopBarSuppressionReason current,
        TopBarSuppressionReason reason) =>
        reason != TopBarSuppressionReason.None && (current & reason) == reason;

    public static bool DidEffectiveSuppressionChange(
        TopBarSuppressionReason before,
        TopBarSuppressionReason after) =>
        IsSuppressed(before) != IsSuppressed(after);
}
