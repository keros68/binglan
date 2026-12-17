using BingLan.Core.Dock;

namespace BingLan.Core.TopBar;

/// <summary>One expansion of Explorer's reusable classic overflow window.</summary>
public sealed class ClassicTraySession(TrayExplorerInstance explorer, nint initialForeground)
{
    private volatile bool _hidden;
    private volatile bool _closeIssued;
    private bool _focusedTray;
    private nint? _outsideClickForeground;
    private int _dismissAttempts;

    public TrayExplorerInstance Explorer => explorer;
    public nint Window { get; private set; }
    public bool Active => !_hidden && Window != 0;
    public bool CanAutoClose => Active && !_closeIssued;

    public bool TryClaim(nint window)
    {
        if (_hidden || Window != 0 || window == 0 || explorer.ProcessId == 0 || !explorer.StartedUtcTicks.HasValue)
            return false;
        Window = window;
        return true;
    }

    public void ObserveHidden() => _hidden = true;

    // The chevron toggles. An unanswered Invoke may already have closed the panel.
    public void MarkCloseIssued() => _closeIssued = true;

    public bool IsVisible(uint pid, nint visibleWindow) =>
        Active && Window == visibleWindow && explorer.ProcessId == pid;

    public bool Matches(TrayExplorerInstance current, nint visibleWindow) =>
        IsVisible(current.ProcessId, visibleWindow) && explorer == current;

    public static bool IsMenu(string className) =>
        className == "Xaml_WindowedPopupClass" || TrayContextMenuRules.IsStrongMenuClass(className);

    public bool TryBeginDismiss(nint foreground, string className, bool menuActive, bool clickedOutside,
        bool clickedInside = false)
    {
        if (!CanAutoClose || _dismissAttempts >= 3) return false;
        var inTray = foreground == Window || ShellSurfaceWindows.IsTaskbar(className);
        if (inTray) _focusedTray = true;
        // A keyboard-opened menu may take focus without a mouse hit on the panel.
        if (clickedInside || IsMenu(className)
            || ((menuActive || (inTray && !clickedOutside)) && _outsideClickForeground != foreground))
        {
            _outsideClickForeground = null;
            return false;
        }
        if (menuActive) return false;
        // Keep an outside click pending across preparation failures even if focus never changed.
        if (!clickedOutside && !_outsideClickForeground.HasValue
            && (foreground == 0 || (!_focusedTray && foreground == initialForeground))) return false;
        if (clickedOutside) _outsideClickForeground = foreground;
        _dismissAttempts++;
        return true;
    }
}
