namespace BingLan.Core.TopBar;

public enum TrayButtonSurface
{
    NativeOverflow,
    TrayPanel
}

public static class TrayButtonRules
{
    /// <summary>
    /// Surface opened by a left click on the top bar tray button. A fully hidden taskbar cannot
    /// host the native overflow without being revealed, so BingLan's own panel takes over.
    /// </summary>
    public static TrayButtonSurface LeftClickSurface(bool taskbarFullHideActive, bool canShowTrayPanel) =>
        taskbarFullHideActive && canShowTrayPanel
            ? TrayButtonSurface.TrayPanel
            : TrayButtonSurface.NativeOverflow;
}
