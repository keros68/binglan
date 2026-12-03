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
    /// Resolves whether the <see cref="TopBarSuppressionReason.DesktopIconsVisible"/> reason
    /// should currently suppress the top bar.
    /// </summary>
    /// <remarks>
    /// Enforces TASKBAR-13 priority: whenever taskbar full-hide is configured, active, or
    /// pending restore (<paramref name="fullHideBlocked"/>), desktop-icon suppression is
    /// unconditionally disabled so the user is never left without both taskbar and top bar.
    /// </remarks>
    public static bool ResolveDesktopIconsSuppression(
        bool hideWhenDesktopIconsVisible,
        DesktopIconsVisibility observedVisibility,
        bool previousSuppressed,
        bool fullHideBlocked,
        bool temporaryNativeDesktopActive,
        int consecutiveUnknownCount)
    {
        if (fullHideBlocked || !hideWhenDesktopIconsVisible || temporaryNativeDesktopActive)
        {
            return false;
        }

        return observedVisibility switch
        {
            DesktopIconsVisibility.Visible => true,
            DesktopIconsVisibility.Hidden => false,
            _ => consecutiveUnknownCount < UnknownFailOpenThreshold && previousSuppressed
        };
    }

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
