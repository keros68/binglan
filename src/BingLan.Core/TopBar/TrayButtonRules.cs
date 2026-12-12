namespace BingLan.Core.TopBar;

public enum TrayButtonSurface
{
    NativeOverflow,
    TrayPanel
}

public static class TrayButtonRules
{
    /// <summary>
    /// Only the BingLan panel can show pinned and overflow icons together.
    /// </summary>
    public static TrayButtonSurface LeftClickSurface(bool canShowTrayPanel) =>
        canShowTrayPanel
            ? TrayButtonSurface.TrayPanel
            : TrayButtonSurface.NativeOverflow;
}
