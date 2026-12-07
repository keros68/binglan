namespace BingLan.Core.TopBar;

/// <summary>
/// Pure classification and ownership rules for tray context menu placement:
/// Qt popup/tooltip detection, click-through shadow helper filtering, popup geometry
/// metrics (including compact single-item menus such as WeChat "退出"), same-executable
/// multi-instance process matching, and standard <c>#32768</c> menu owner checks.
/// </summary>
public static class TrayContextMenuRules
{
    public const long WsPopup = 0x80000000L;
    public const long WsChild = 0x40000000L;
    public const long WsDisabled = 0x08000000L;
    public const long WsCaption = 0x00C00000L;
    public const long WsThickFrame = 0x00040000L;
    public const long WsMinimizeBox = 0x00020000L;
    public const long WsMaximizeBox = 0x00010000L;
    public const long WsExTopmost = 0x00000008L;
    public const long WsExTransparent = 0x00000020L;
    public const long WsExToolWindow = 0x00000080L;
    public const long WsExAppWindow = 0x00040000L;
    public const long WsExNoRedirectionBitmap = 0x00200000L;

    public const int GenericMenuTrackAttempts = 48;
    public const int GenericMenuTrackIntervalMs = 25;

    /// <summary>
    /// Recognizes Qt5/Qt6 popup menu classes (<c>Qt&lt;ver&gt;QWindowPopupSaveBits</c> and
    /// <c>Qt&lt;ver&gt;QWindowPopupDropShadowSaveBits</c>) while rejecting main windows and tooltips.
    /// </summary>
    public static bool IsQtPopup(string className)
    {
        if (string.IsNullOrEmpty(className) || !className.StartsWith("Qt", StringComparison.Ordinal))
        {
            return false;
        }
        var suffixLength = className.EndsWith("QWindowPopupSaveBits", StringComparison.Ordinal)
            ? "QWindowPopupSaveBits".Length
            : className.EndsWith("QWindowPopupDropShadowSaveBits", StringComparison.Ordinal)
                ? "QWindowPopupDropShadowSaveBits".Length
                : 0;
        if (suffixLength == 0 || className.Length <= 2 + suffixLength)
        {
            return false;
        }
        var version = className.AsSpan(2, className.Length - 2 - suffixLength);
        return !version.IsEmpty && !version.ContainsAnyExceptInRange('0', '9');
    }

    /// <summary>
    /// Recognizes Qt5/Qt6 tooltip helper classes such as <c>Qt51514QWindowToolTipSaveBits</c>
    /// or <c>Qt672QWindowToolTipDropShadowSaveBits</c>.
    /// </summary>
    public static bool IsQtToolTip(string className)
    {
        if (string.IsNullOrEmpty(className) || !className.StartsWith("Qt", StringComparison.Ordinal))
        {
            return false;
        }
        var marker = className.IndexOf("QWindowToolTip", 2, StringComparison.Ordinal);
        if (marker <= 2)
        {
            return false;
        }
        var version = className.AsSpan(2, marker - 2);
        return !version.IsEmpty && !version.ContainsAnyExceptInRange('0', '9');
    }

    /// <summary>
    /// Returns <see langword="true"/> for click-through overlays, disabled windows, drop-shadow
    /// helpers (e.g. <c>SysShadow</c>, <c>ShadowWnd</c>, <c>PerryShadowWnd</c>), tooltips, drag
    /// visuals, and IME windows that must never be mistaken for an interactive context menu.
    /// </summary>
    public static bool IsShadowOrHelperWindow(string className, long style, long extendedStyle)
    {
        if ((extendedStyle & WsExTransparent) != 0 || (style & WsDisabled) != 0)
        {
            return true;
        }
        if (string.IsNullOrEmpty(className))
        {
            return true;
        }
        if (className is "tooltips_class32" or "sysdragimage" or "ForegroundHitTestWindow"
            or "IME" or "MSCTFIME UI" or "SysShadow")
        {
            return true;
        }
        if (className.EndsWith("ShadowWnd", StringComparison.OrdinalIgnoreCase)
            || className.EndsWith("ShadowWindow", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (IsQtToolTip(className) || className.Contains("ToolTip", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    /// <summary>
    /// Evaluates whether a top-level popup window has context-menu style bits and dimensions.
    /// Popup/toolwindow/topmost menus allow compact single-item dimensions (<c>&gt;= 44x20</c>)
    /// for narrow single-action menus such as WeChat "退出", while rejecting shadow helpers,
    /// click-through overlays, tooltips, IME/drag windows, and full application windows.
    /// </summary>
    public static bool IsMenuShapedPopupMetrics(
        string className,
        long style,
        long extendedStyle,
        bool hasOwner,
        int width,
        int height,
        int workAreaWidth,
        int workAreaHeight,
        double dpiScale)
    {
        if ((style & WsChild) != 0 || (extendedStyle & WsExAppWindow) != 0)
        {
            return false;
        }
        if (IsShadowOrHelperWindow(className, style, extendedStyle))
        {
            return false;
        }
        if (workAreaWidth <= 0 || workAreaHeight <= 0)
        {
            return false;
        }
        var isPopupOrTool = className == "#32768"
            || (style & WsPopup) != 0
            || (extendedStyle & (WsExToolWindow | WsExTopmost)) != 0;
        if (!isPopupOrTool && !hasOwner)
        {
            return false;
        }
        var minWidth = isPopupOrTool ? 44 : 60;
        var minHeight = isPopupOrTool ? 20 : 24;
        if (width < minWidth || height < minHeight)
        {
            return false;
        }

        var scale = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1d;

        // Electron/Chromium frameless tray menus (e.g. QQ Chrome_WidgetWin_1) often keep
        // WS_THICKFRAME / WS_MINIMIZEBOX / WS_MAXIMIZEBOX for DWM shadows while hiding the frame.
        // Restrict them to narrow menu-shaped popups without WS_EX_APPWINDOW.
        if (className is "Chrome_WidgetWin_1" or "Chrome_WidgetWin_0")
        {
            return width <= Math.Min(560d * scale, workAreaWidth * 0.35)
                && height <= workAreaHeight * 0.9;
        }

        if ((style & (WsThickFrame | WsMinimizeBox | WsMaximizeBox)) != 0)
        {
            return false;
        }
        return width <= workAreaWidth * 0.65 && height <= workAreaHeight * 0.9;
    }

    /// <summary>
    /// Verifies whether a <c>#32768</c> standard menu's <c>GUITHREADINFO.hwndMenuOwner</c>
    /// belongs to the expected tray owner. System Explorer icons (<paramref name="standardMenusOnly"/>)
    /// require an exact HWND match so unrelated Explorer windows are never claimed; app icons
    /// (such as Windows Defender <c>SecurityHealthSystray.exe</c> or dual WeChat instances) also
    /// match menu owners in the same process or same executable path.
    /// </summary>
    public static bool MatchesStandardMenuOwner(
        nint registeredWindow,
        uint registeredProcessId,
        bool standardMenusOnly,
        nint menuOwnerWindow,
        uint menuOwnerProcessId,
        bool sameExecutableProcess = false)
    {
        if (registeredWindow == 0 || menuOwnerWindow == 0)
        {
            return false;
        }
        if (menuOwnerWindow == registeredWindow)
        {
            return true;
        }
        if (standardMenusOnly)
        {
            return false;
        }
        return (registeredProcessId != 0 && menuOwnerProcessId == registeredProcessId)
            || sameExecutableProcess;
    }

    /// <summary>
    /// Matches a popup's owning PID against the resolved tray icon's PID, permitting a sibling
    /// instance sharing the exact same executable path (e.g. dual WeChat / Weixin instances)
    /// whenever <paramref name="standardMenusOnly"/> is <see langword="false"/>.
    /// </summary>
    public static bool MatchesOwnerProcess(
        uint candidateProcessId,
        uint expectedProcessId,
        string? candidateExecutablePath,
        string? expectedExecutablePath,
        bool standardMenusOnly = false)
    {
        if (candidateProcessId == 0)
        {
            return false;
        }
        if (candidateProcessId == expectedProcessId)
        {
            return true;
        }
        if (standardMenusOnly)
        {
            return false;
        }
        return !string.IsNullOrEmpty(expectedExecutablePath)
            && !string.IsNullOrEmpty(candidateExecutablePath)
            && string.Equals(candidateExecutablePath, expectedExecutablePath, StringComparison.OrdinalIgnoreCase);
    }
}
