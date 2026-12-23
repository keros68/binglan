namespace BingLan.Core.TopBar;

public enum TrayButtonSurface
{
    NativeOverflow,
    TrayPanel,
    ClassicPanel
}

public static class TrayButtonRules
{
    // Only a miss before dispatch permits repeating the lookup on a visible taskbar.
    public static bool NeedsVisibleTrayLookup(string result) =>
        result is "no-visible-button" or "unresolved-owner" or "element-unavailable";

    // Explorer's auto-hide can leave the verified native button offscreen even with input
    // restored. Its Invoke pattern targets the control directly, not a screen coordinate.
    public static bool CanInvokeTrayButton(bool enabled, bool offscreen, bool restored) =>
        enabled && (!offscreen || restored);

    // The registry snapshot is bounded at its source. Keep the classic defaults first.
    public static uint[] ClassicIconIds(IEnumerable<uint> registeredIds) =>
        new uint[] { 0, 1 }.Concat(registeredIds).Distinct().ToArray();

    // Windows 11 can expose either tray. TrayNotifyWnd alone also exists on XAML taskbars.
    public static bool UseClassicTray(int build, uint shellPid, uint taskbarPid,
        uint pinnedToolbarPid, uint overflowToolbarPid, uint xamlOverflowPid) =>
        !TrayOverflowPlacementRules.IsSupportedWindowsBuild(build)
        || (shellPid != 0 && taskbarPid == shellPid && xamlOverflowPid != shellPid
            && (pinnedToolbarPid == shellPid || overflowToolbarPid == shellPid));

    public static TrayButtonSurface LeftClickSurface(bool canShowTrayPanel, bool classicTray) =>
        !canShowTrayPanel ? TrayButtonSurface.NativeOverflow
            : classicTray ? TrayButtonSurface.ClassicPanel : TrayButtonSurface.TrayPanel;
}
