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
    public const int CanPlaceGraceMs = 150;
    public const int ForeignMenuFallbackWindowMs = 600;

    /// <summary>
    /// Candidate popup observed during unclaimed tray menu watching.
    /// </summary>
    public readonly record struct UnclaimedMenuCandidate(
        nint Window,
        uint ProcessId,
        uint ThreadId,
        string ClassName,
        bool IsStrong);

    /// <summary>
    /// Candidate top-level popup from another process evaluated by the guarded foreign fallback.
    /// </summary>
    public readonly record struct ForeignMenuCandidate(
        nint Window,
        uint ProcessId,
        string ClassName,
        string? ExecutablePath,
        bool PassesStrictCriteria);

    /// <summary>
    /// Recognizes verified vendor context menu classes in addition to Win32 <c>#32768</c> and Qt popups.
    /// </summary>
    public static bool IsKnownAppPopupClass(string className) =>
        className is "OneDriveReactNativeWin32WindowClass" or "LenovoTrayMenuV2" or "MenuWnd";

    /// <summary>
    /// Classifies strong context menu signals: classic Win32 <c>#32768</c>, Qt popups, and
    /// known vendor menu host classes. Unknown shape-matched classes are treated as weak.
    /// </summary>
    public static bool IsStrongMenuClass(string className) =>
        className == "#32768" || IsQtPopup(className) || IsKnownAppPopupClass(className);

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
    /// Returns <see langword="true"/> for shell chrome, IME candidate/composition windows,
    /// drag visuals, tooltips, and legacy shell state hosts that are never tray context menus.
    /// </summary>
    public static bool IsNonMenuChrome(string? className)
    {
        if (string.IsNullOrEmpty(className))
        {
            return true;
        }
        if (className.StartsWith("Oime", StringComparison.Ordinal))
        {
            return true;
        }
        return className is "tooltips_class32" or "sysdragimage" or "ForegroundHitTestWindow"
            or "IME" or "MSCTFIME UI" or "DragWindow"
            or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland"
            or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW"
            or "TaskListThumbnailWnd" or "MultitaskingViewFrame" or "XamlExplorerHostIslandWindow"
            or "Windows.UI.Core.CoreWindow" or "ApplicationFrameWindow"
            or "Shell_InputSwitchTopLevelWindow" or "LegacyIContextMenuStateWindow";
    }

    /// <summary>
    /// Returns <see langword="true"/> for click-through overlays, disabled windows, non-menu
    /// shell/IME chrome, drop-shadow helpers (e.g. <c>SysShadow</c>, <c>ShadowWnd</c>,
    /// <c>PerryShadowWnd</c>), tooltips, and drag visuals that must never be mistaken for an
    /// interactive context menu.
    /// </summary>
    public static bool IsShadowOrHelperWindow(string className, long style, long extendedStyle)
    {
        if ((extendedStyle & WsExTransparent) != 0 || (style & WsDisabled) != 0)
        {
            return true;
        }
        if (IsNonMenuChrome(className) || className == "SysShadow")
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

    /// <summary>
    /// Resolves competing candidates observed in the same tick before a process has been claimed.
    /// Strong menu signals (<c>#32768</c>, Qt popups, known vendor classes) win over weak
    /// shape-matched lookalikes; competing candidates spanning more than one process are dropped.
    /// </summary>
    public static List<UnclaimedMenuCandidate> ResolveAmbiguousCandidates(
        IReadOnlyList<UnclaimedMenuCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            return [];
        }

        List<UnclaimedMenuCandidate>? strong = null;
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].IsStrong)
            {
                strong ??= [];
                strong.Add(candidates[i]);
            }
        }

        if (strong is not null)
        {
            return SpansMultipleProcesses(strong) ? [] : strong;
        }

        if (SpansMultipleProcesses(candidates))
        {
            return [];
        }

        var result = new List<UnclaimedMenuCandidate>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            result.Add(candidates[i]);
        }
        return result;
    }

    /// <summary>
    /// Strong unclaimed candidates may be acted on directly; weak shape-matched candidates must
    /// additionally belong to the current foreground window's process so unrelated background
    /// popups are never moved.
    /// </summary>
    public static bool CanAcceptUnclaimedCandidate(
        bool isStrong,
        uint candidateProcessId,
        uint foregroundProcessId) =>
        isStrong || (candidateProcessId != 0 && foregroundProcessId == candidateProcessId);

    /// <summary>
    /// Determines whether a newly appeared menu of a verified owner process has exceeded the
    /// <see cref="CanPlaceGraceMs"/> grace window and may fall back to generic placement.
    /// </summary>
    public static bool CanUseCanPlaceGraceFallback(
        string className,
        bool standardMenusOnly,
        bool isNewlyAppeared,
        long elapsedSinceFirstObservedMs) =>
        isNewlyAppeared
        && elapsedSinceFirstObservedMs >= CanPlaceGraceMs
        && !string.IsNullOrEmpty(className)
        && (!standardMenusOnly || className == "#32768");

    /// <summary>
    /// Evaluates strict popup criteria for last-resort foreign-process candidates so regular
    /// document windows, taskbar-owned surfaces, oversized popups, and shell chrome are rejected.
    /// </summary>
    public static bool IsStrictMenuCandidateMetrics(
        string className,
        long style,
        long extendedStyle,
        string? ownerClassName,
        int width,
        int height,
        int workAreaWidth,
        int workAreaHeight,
        double dpiScale)
    {
        if (IsShadowOrHelperWindow(className, style, extendedStyle))
        {
            return false;
        }
        if ((style & (WsCaption | WsThickFrame | WsChild)) != 0
            || (extendedStyle & WsExAppWindow) != 0)
        {
            return false;
        }
        if ((extendedStyle & (WsExToolWindow | WsExTopmost)) == 0)
        {
            return false;
        }
        if (ownerClassName is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
        {
            return false;
        }
        if (!IsMenuShapedPopupMetrics(
                className,
                style,
                extendedStyle,
                hasOwner: !string.IsNullOrEmpty(ownerClassName),
                width,
                height,
                workAreaWidth,
                workAreaHeight,
                dpiScale))
        {
            return false;
        }
        return width <= workAreaWidth * 0.45 && height <= workAreaHeight * 0.7;
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="executablePath"/> resides directly in a
    /// shared Windows system directory (<c>%SystemRoot%</c>, <c>System32</c>, or <c>SysWOW64</c>),
    /// where sharing a directory does not imply the same vendor application.
    /// </summary>
    public static bool IsSharedSystemDirectory(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }
        var directory = NormalizeDirectoryPath(Path.GetDirectoryName(executablePath));
        if (string.IsNullOrEmpty(directory))
        {
            return false;
        }

        if (MatchesDirectory(directory, Environment.GetFolderPath(Environment.SpecialFolder.Windows))
            || MatchesDirectory(directory, Environment.GetFolderPath(Environment.SpecialFolder.System))
            || MatchesDirectory(directory, Environment.GetFolderPath(Environment.SpecialFolder.SystemX86)))
        {
            return true;
        }

        var normalized = directory.Replace('/', '\\');
        var root = NormalizeDirectoryPath(Path.GetPathRoot(normalized));
        if (string.IsNullOrEmpty(root))
        {
            return false;
        }
        var relative = normalized.Length > root.Length
            ? normalized[root.Length..].TrimStart('\\')
            : string.Empty;
        return relative.Equals("Windows", StringComparison.OrdinalIgnoreCase)
            || relative.Equals(@"Windows\System32", StringComparison.OrdinalIgnoreCase)
            || relative.Equals(@"Windows\SysWOW64", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Checks whether two executable paths reside in the same non-empty directory (case-insensitive).
    /// </summary>
    public static bool HasSameExecutableDirectory(string? candidateExecutablePath, string? ownerExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(candidateExecutablePath) || string.IsNullOrWhiteSpace(ownerExecutablePath))
        {
            return false;
        }
        var candidateDir = NormalizeDirectoryPath(Path.GetDirectoryName(candidateExecutablePath));
        var ownerDir = NormalizeDirectoryPath(Path.GetDirectoryName(ownerExecutablePath));
        return !string.IsNullOrEmpty(candidateDir)
            && !string.IsNullOrEmpty(ownerDir)
            && string.Equals(candidateDir, ownerDir, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Selects a foreign-process tray menu candidate only when all guardrails hold:
    /// non-<c>StandardMenusOnly</c> owner, within <see cref="ForeignMenuFallbackWindowMs"/> (600ms)
    /// after invoke, not own PID, not non-menu chrome, <c>#32768</c> or strict popup criteria,
    /// owning the foreground window or sharing the owner's executable directory, and globally
    /// unique among all qualifying foreign candidates in the scan.
    /// </summary>
    public static nint SelectForeignMenuCandidate(
        IReadOnlyList<ForeignMenuCandidate> candidates,
        uint ownProcessId,
        uint foregroundProcessId,
        string? ownerExecutablePath,
        long elapsedSinceInvokeMs,
        bool standardMenusOnly = false)
    {
        if (standardMenusOnly
            || candidates.Count == 0
            || elapsedSinceInvokeMs < 0
            || elapsedSinceInvokeMs > ForeignMenuFallbackWindowMs)
        {
            return 0;
        }

        nint uniqueWindow = 0;
        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (candidate.Window == 0
                || candidate.ProcessId == 0
                || candidate.ProcessId == ownProcessId
                || IsNonMenuChrome(candidate.ClassName))
            {
                continue;
            }
            if (candidate.ClassName != "#32768" && !candidate.PassesStrictCriteria)
            {
                continue;
            }
            var matchesForeground = foregroundProcessId != 0 && candidate.ProcessId == foregroundProcessId;
            var matchesDirectory = !IsSharedSystemDirectory(ownerExecutablePath)
                && HasSameExecutableDirectory(candidate.ExecutablePath, ownerExecutablePath);
            if (!matchesForeground && !matchesDirectory)
            {
                continue;
            }
            if (uniqueWindow == 0)
            {
                uniqueWindow = candidate.Window;
            }
            else if (uniqueWindow != candidate.Window)
            {
                return 0;
            }
        }

        return uniqueWindow;
    }

    private static bool SpansMultipleProcesses(IReadOnlyList<UnclaimedMenuCandidate> candidates)
    {
        if (candidates.Count <= 1)
        {
            return false;
        }
        var firstPid = candidates[0].ProcessId;
        for (var i = 1; i < candidates.Count; i++)
        {
            if (candidates[i].ProcessId != firstPid)
            {
                return true;
            }
        }
        return false;
    }

    private static bool MatchesDirectory(string normalizedDirectory, string? targetDirectory)
    {
        var normalizedTarget = NormalizeDirectoryPath(targetDirectory);
        return !string.IsNullOrEmpty(normalizedTarget)
            && string.Equals(normalizedDirectory, normalizedTarget, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizeDirectoryPath(string? directory) =>
        string.IsNullOrWhiteSpace(directory)
            ? null
            : Path.TrimEndingDirectorySeparator(directory.Trim());
}
