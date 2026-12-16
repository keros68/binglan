namespace BingLan.Core.Dock;

/// <summary>
/// Tracks dismissal of a non-activating popup menu opened from the dock or top bar.
/// Because the popup stays non-activating (<c>StaysOpen = true</c>), neither touchpad/stylus
/// trailing button releases nor foreground-activation bounces can collapse it prematurely;
/// instead it arms once the opening press has fully released and closes on an outside click,
/// Escape, a system shell surface taking the foreground, or switching to another window.
/// </summary>
public sealed class MenuDismissState
{
    private nint _initialForeground;
    private bool _openedOverSystemMenu;
    private bool _mouseArmed;
    private bool _escapeArmed;

    public bool IsMouseArmed => _mouseArmed;

    public bool IsEscapeArmed => _escapeArmed;

    /// <summary>Why the last poll asked to close, for the diagnostic record.</summary>
    public string? LastCloseReason { get; private set; }

    public void Start(nint initialForeground, bool anyMouseCurrentlyHeld, bool escapeCurrentlyHeld,
        bool systemMenuForeground = false)
    {
        _initialForeground = initialForeground;
        _openedOverSystemMenu = systemMenuForeground;
        _mouseArmed = !anyMouseCurrentlyHeld;
        _escapeArmed = !escapeCurrentlyHeld;
    }

    public bool ShouldCloseOnPoll(
        bool anyMouseCurrentlyHeld,
        bool anyMousePressedLatch,
        bool escapeCurrentlyHeld,
        bool escapePressedLatch,
        bool pointerInsideMenu,
        nint currentForeground,
        nint menuPopupHandle,
        bool systemMenuForeground,
        out bool newlyArmedMouse,
        out bool newlyArmedEscape)
    {
        newlyArmedMouse = false;
        newlyArmedEscape = false;

        LastCloseReason = null;
        // A non-activating popup can leave focus on the taskbar for its whole lifetime.
        // A shell surface returning after it disappeared counts as a new interaction.
        if (!systemMenuForeground)
        {
            _openedOverSystemMenu = false;
        }
        else if (!_openedOverSystemMenu || currentForeground != _initialForeground)
        {
            LastCloseReason = "system-menu-foreground";
            return true;
        }

        if (!_escapeArmed)
        {
            if (!escapeCurrentlyHeld)
            {
                _escapeArmed = true;
                newlyArmedEscape = true;
            }
        }
        else if (escapeCurrentlyHeld || escapePressedLatch)
        {
            LastCloseReason = "escape";
            return true;
        }

        if (!_mouseArmed)
        {
            if (!anyMouseCurrentlyHeld)
            {
                _mouseArmed = true;
                newlyArmedMouse = true;
            }
        }
        else if ((anyMouseCurrentlyHeld || anyMousePressedLatch) && !pointerInsideMenu)
        {
            LastCloseReason = anyMouseCurrentlyHeld ? "mouse-held-outside" : "mouse-latch-outside";
            return true;
        }

        if (currentForeground != 0
            && currentForeground != menuPopupHandle
            && currentForeground != _initialForeground)
        {
            if (!pointerInsideMenu)
            {
                LastCloseReason = "foreground-changed";
                return true;
            }
            _initialForeground = currentForeground;
        }

        return false;
    }
}
