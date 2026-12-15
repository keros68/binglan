namespace BingLan.Core.TopBar;

public enum TrayButtonSurface
{
    NativeOverflow,
    TrayPanel
}

public static class TrayButtonRules
{
    // Windows 11 can expose either tray. TrayNotifyWnd alone also exists on XAML taskbars.
    public static bool UseClassicTray(int build, uint shellPid, uint taskbarPid,
        uint pinnedToolbarPid, uint overflowToolbarPid, uint xamlOverflowPid) =>
        !TrayOverflowPlacementRules.IsSupportedWindowsBuild(build)
        || (shellPid != 0 && taskbarPid == shellPid && xamlOverflowPid != shellPid
            && (pinnedToolbarPid == shellPid || overflowToolbarPid == shellPid));

    /// <summary>
    /// Only the BingLan panel can show pinned and overflow icons together.
    /// </summary>
    public static TrayButtonSurface LeftClickSurface(bool canShowTrayPanel, bool classicTray) =>
        canShowTrayPanel && !classicTray
            ? TrayButtonSurface.TrayPanel
            : TrayButtonSurface.NativeOverflow;
}
