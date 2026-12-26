namespace BingLan.Core.Dock;

/// <summary>
/// Explorer windows that can be the foreground window while covering the whole monitor
/// without being a full-screen app: the desktop, the taskbars, and the Microsoft account
/// prompt, which can stay up invisible and screen-sized when its sign-in page never loads.
/// Treating them as full-screen would hide the dock and suspend taskbar corner reveal.
/// </summary>
public static class ShellSurfaceWindows
{
    public static bool IsTaskbar(string className) => className is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    public static bool IsSystemPanelClass(string className) =>
        className is "ControlCenterWindow" or "NotificationCenterWindow" or "Windows.UI.Core.CoreWindow";

    public static bool IsExplorerFolder(string className) => className is "CabinetWClass" or "ExploreWClass";

    public static bool IsTaskbarPopup(string className) => IsTaskbarPopup(className.AsSpan());

    public static bool IsTrayOverflow(ReadOnlySpan<char> className) =>
        className is "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow";

    public static bool IsTaskbarPopup(ReadOnlySpan<char> className) =>
        className is "Xaml_WindowedPopupClass" or "LauncherTipContextMenu" || IsTrayOverflow(className);

    public static bool IsExplorer(string? processName) =>
        string.Equals(processName, "explorer", StringComparison.OrdinalIgnoreCase);

    // Explorer can keep keyboard focus on the taskbar or its overflow after hiding it.
    // Global shell menus do not depend on the taskbar's visible bounds.
    public static bool IsOpenSystemMenu(SystemSurfaceKind kind, PixelRect bounds) =>
        kind == SystemSurfaceKind.GlobalSystemMenu
        || (kind is SystemSurfaceKind.Taskbar or SystemSurfaceKind.TaskbarPopup && bounds.HasArea);

    public static bool IsStartMenu(string className, string processName) =>
        (className == "Windows.UI.Core.CoreWindow"
            && (processName.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase)
                || processName.Equals("SearchHost", StringComparison.OrdinalIgnoreCase)
                || processName.Equals("SearchApp", StringComparison.OrdinalIgnoreCase)
                || processName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase)))
        || (IsExplorer(processName)
            && className is "DV2ControlHost" or "OpenShellMenu.CMenuContainer");

    public static bool IsSharedShellWindow(string className, string processName) =>
        className == "Windows.UI.Core.CoreWindow"
        && (processName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("ShellHost", StringComparison.OrdinalIgnoreCase));

    public static SystemSurfaceKind ClassifySystemMenu(
        string className, string processName, string? shellCaption = null, bool isPresented = true)
    {
        // The toast host shares its class and process with legacy Start. Match only
        // known shell captions, keeping unfamiliar visible panels interactive.
        if (IsSharedShellWindow(className, processName)
            && (!isPresented || shellCaption is "新通知"
                || string.Equals(shellCaption, "New notification", StringComparison.OrdinalIgnoreCase)))
            return SystemSurfaceKind.PassiveShellWindow;

        if (IsExplorer(processName))
        {
            if (IsTaskbar(className)) return SystemSurfaceKind.Taskbar;
            // Explorer can leave focus on the invisible overflow after another window closes.
            if (!isPresented && IsTrayOverflow(className)) return SystemSurfaceKind.PassiveShellWindow;
            if (IsTaskbarPopup(className)) return SystemSurfaceKind.TaskbarPopup;
        }

        if (IsStartMenu(className, processName)
            || ((processName.Equals("ShellHost", StringComparison.OrdinalIgnoreCase)
                || processName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase))
                && IsSystemPanelClass(className)))
            return SystemSurfaceKind.GlobalSystemMenu;

        return SystemSurfaceKind.None;
    }

    public static bool IsShellSurface(string className) => IsShellSurface(className.AsSpan());

    public static bool IsShellSurface(ReadOnlySpan<char> className) =>
        className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Shell_OOBEProxy";
}
