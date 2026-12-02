namespace BingLan.Core.Dock;

public enum WindowElevationStatus
{
    Normal = 0,
    Elevated = 1,
    Unknown = 2
}

public sealed record WindowCandidateInfo(
    nint Handle,
    bool IsMinimized,
    bool IsEnabled,
    bool HasEnabledPopup,
    bool HasTitle)
{
    public bool CanActivateDirectly => IsEnabled || HasEnabledPopup;
}

public readonly record struct AttentionWindowFacts(
    bool Exists,
    bool IsVisible,
    bool IsCloaked,
    bool IsTopLevel,
    bool IsShellWindow,
    bool IsOwnProcess,
    bool IsNoActivate,
    bool IsMinimized,
    bool IsLayeredClickThrough,
    bool IsDisabled,
    bool HasTitle,
    int Width,
    int Height);

public static class WindowActivationRules
{
    public static bool IsWindowOrOwnedPopup(nint window, nint candidate, Func<nint, nint> readOwner)
    {
        for (var depth = 0; depth < 8 && candidate != 0; depth++)
        {
            if (candidate == window)
            {
                return true;
            }
            candidate = readOwner(candidate);
        }
        return false;
    }

    public static bool CanRetryForegroundRequest(
        nint originalForegroundRoot,
        nint currentForegroundRoot,
        uint? inputTickAtRequest,
        uint? currentInputTick,
        nint targetRoot = 0) =>
        inputTickAtRequest.HasValue
        && inputTickAtRequest == currentInputTick
        && (currentForegroundRoot == 0
            || currentForegroundRoot == originalForegroundRoot
            || (targetRoot != 0 && currentForegroundRoot == targetRoot));

    /// <summary>
    /// Walks the <c>GetLastActivePopup</c> chain from <paramref name="rootOwner"/> and returns
    /// the first eligible popup window. When neither the popup nor <paramref name="rootOwner"/>
    /// itself is eligible (for example a hidden root owner H whose last active popup is a
    /// filtered tool window T while H also owns a visible main window M), falls back to the
    /// first eligible candidate sharing the same root owner if provided.
    /// </summary>
    public static nint ResolveRepresentativeWindow(
        nint rootOwner,
        Func<nint, nint> getLastActivePopup,
        Func<nint, bool> isEligible,
        IReadOnlyList<nint>? fallbackEligibleInRootOwner = null)
    {
        ArgumentNullException.ThrowIfNull(getLastActivePopup);
        ArgumentNullException.ThrowIfNull(isEligible);
        if (rootOwner == 0)
        {
            return 0;
        }

        var current = rootOwner;
        var lastEligible = isEligible(rootOwner) ? rootOwner : 0;
        var visited = new HashSet<nint> { rootOwner };
        for (var depth = 0; depth < 16; depth++)
        {
            var popup = getLastActivePopup(current);
            if (popup == 0 || popup == current || !visited.Add(popup))
            {
                break;
            }

            current = popup;
            if (isEligible(popup))
            {
                lastEligible = popup;
                break;
            }
        }

        if (lastEligible != 0)
        {
            return lastEligible;
        }

        if (fallbackEligibleInRootOwner is { Count: > 0 })
        {
            foreach (var candidate in fallbackEligibleInRootOwner)
            {
                if (candidate != 0 && isEligible(candidate))
                {
                    return candidate;
                }
            }
        }

        return rootOwner;
    }

    public static bool ShouldIncludeTopLevelWindow(
        bool isAppWindow,
        bool isToolWindow,
        bool isNoActivate,
        bool isCloaked,
        bool isMinimized,
        bool isLayeredClickThrough,
        bool isDisabled,
        bool hasTitle,
        int width,
        int height)
    {
        if (!isAppWindow && (isToolWindow || isNoActivate))
        {
            return false;
        }

        if (isCloaked)
        {
            return false;
        }

        if (isAppWindow)
        {
            return true;
        }

        // Windows moves or collapses minimized windows off-screen, so size and auxiliary
        // style checks only apply while a window is not minimized.
        if (!isMinimized)
        {
            if (width <= 1 || height <= 1)
            {
                return false;
            }

            if (isLayeredClickThrough)
            {
                return false;
            }

            if (isDisabled && !hasTitle)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether a window that asked for attention can be raised by its own handle when the
    /// dock catalog holds no window of its app instance. Accepts a live, visible top-level
    /// window of another process that passes the catalog's top-level checks with the
    /// tool-window style disregarded; child windows, hidden or cloaked windows, the shell
    /// window, the app's own surfaces and degenerate helper windows are rejected.
    /// </summary>
    public static bool ShouldActivateAttentionWindowDirectly(AttentionWindowFacts window) =>
        window.Exists
        && window.IsVisible
        && !window.IsCloaked
        && window.IsTopLevel
        && !window.IsShellWindow
        && !window.IsOwnProcess
        && ShouldIncludeTopLevelWindow(
            isAppWindow: false,
            isToolWindow: false,
            window.IsNoActivate,
            isCloaked: false,
            window.IsMinimized,
            window.IsLayeredClickThrough,
            window.IsDisabled,
            window.HasTitle,
            window.Width,
            window.Height);

    public static WindowCandidateInfo? SelectActivationTarget(
        IReadOnlyList<WindowCandidateInfo> liveWindows,
        Func<nint, int>? attentionPriority = null,
        nint preferredMinimizedHandle = 0)
    {
        ArgumentNullException.ThrowIfNull(liveWindows);
        if (liveWindows.Count == 0)
        {
            return null;
        }

        if (attentionPriority is not null)
        {
            var activatable = liveWindows.Where(w => w.CanActivateDirectly).ToArray();
            if (activatable.Length > 0)
            {
                var exactFlashing = activatable.Where(w => attentionPriority(w.Handle) >= 2).ToArray();
                if (exactFlashing.Length > 0)
                {
                    return PickPreferredCandidate(exactFlashing, preferredMinimizedHandle);
                }

                var processFlashing = activatable.Where(w => attentionPriority(w.Handle) >= 1).ToArray();
                if (processFlashing.Length > 0)
                {
                    return PickPreferredCandidate(processFlashing, preferredMinimizedHandle);
                }
            }
        }

        return PickPreferredCandidate(liveWindows, preferredMinimizedHandle);
    }

    private static WindowCandidateInfo PickPreferredCandidate(
        IReadOnlyList<WindowCandidateInfo> candidates,
        nint preferredMinimizedHandle = 0) =>
        candidates.FirstOrDefault(w => !w.IsMinimized && w.CanActivateDirectly && w.HasTitle)
        ?? (preferredMinimizedHandle != 0
            ? candidates.FirstOrDefault(w =>
                w.Handle == preferredMinimizedHandle && w.IsMinimized && w.CanActivateDirectly && w.HasTitle)
            : null)
        ?? candidates.FirstOrDefault(w => !w.IsMinimized && w.CanActivateDirectly)
        ?? (preferredMinimizedHandle != 0
            ? candidates.FirstOrDefault(w =>
                w.Handle == preferredMinimizedHandle && w.IsMinimized && w.CanActivateDirectly)
            : null)
        ?? candidates.FirstOrDefault(w => w.IsMinimized && w.CanActivateDirectly && w.HasTitle)
        ?? candidates.FirstOrDefault(w => w.IsMinimized && w.CanActivateDirectly)
        ?? candidates[0];

    public static string FormatSwitchBlockedMessage(string displayName, bool targetElevated, bool foregroundElevated) =>
        FormatSwitchBlockedMessage(
            displayName,
            targetElevated ? WindowElevationStatus.Elevated : WindowElevationStatus.Normal,
            foregroundElevated ? WindowElevationStatus.Elevated : WindowElevationStatus.Normal);

    public static string FormatSwitchBlockedMessage(
        string displayName,
        WindowElevationStatus targetElevation,
        WindowElevationStatus foregroundElevation,
        bool stillMinimized = false)
    {
        var name = string.IsNullOrWhiteSpace(displayName) ? "该应用" : displayName;
        if (targetElevation == WindowElevationStatus.Elevated)
        {
            return stillMinimized
                ? $"{name} 正在以管理员身份运行，Windows 不允许普通权限的 Dock 还原它，请从原生任务栏或按 Alt+Tab 切换。"
                : $"{name} 正在以管理员身份运行，Windows 不允许普通权限的 Dock 切换它。";
        }

        if (targetElevation == WindowElevationStatus.Unknown)
        {
            return stillMinimized
                ? $"无法读取 {name} 的权限（可能以管理员运行或受系统保护），Dock 无法直接还原它，请从原生任务栏或按 Alt+Tab 切换。"
                : $"无法读取 {name} 的权限（可能以管理员运行或受系统保护），Windows 阻止了 Dock 切换它。";
        }

        if (foregroundElevation == WindowElevationStatus.Elevated)
        {
            return stillMinimized
                ? $"当前前台是管理员程序，Windows 阻止了还原 {name}，请从原生任务栏或按 Alt+Tab 切换。"
                : $"当前前台是管理员程序，Windows 阻止了切换到 {name}，已闪烁提醒";
        }

        if (foregroundElevation == WindowElevationStatus.Unknown)
        {
            return stillMinimized
                ? $"当前前台受系统权限保护，Windows 阻止了还原 {name}，请从原生任务栏或按 Alt+Tab 切换。"
                : $"当前前台受系统权限保护，Windows 阻止了切换到 {name}，已闪烁提醒";
        }

        return stillMinimized
            ? $"Windows 阻止了还原 {name}，请从原生任务栏或按 Alt+Tab 切换。"
            : $"Windows 阻止了切换到 {name}，已闪烁提醒";
    }

    public static string FormatMinimizeBlockedMessage(string displayName, WindowElevationStatus targetElevation)
    {
        var name = string.IsNullOrWhiteSpace(displayName) ? "该应用" : displayName;
        return targetElevation switch
        {
            WindowElevationStatus.Elevated => $"{name} 以管理员权限运行，Dock 无法最小化它。请使用该窗口的最小化按钮。",
            WindowElevationStatus.Unknown => $"无法读取 {name} 的权限（可能以管理员运行或受系统保护），Dock 无法最小化它。请使用该窗口的最小化按钮。",
            _ => $"Dock 无法最小化 {name}。请使用该窗口的最小化按钮。"
        };
    }

    public static string FormatStartMenuBlockedMessage(bool taskbarElevated, bool foregroundElevated)
    {
        if (taskbarElevated)
        {
            return "Windows 资源管理器正在以管理员身份运行，普通权限的 Dock 无法打开开始菜单，请按键盘 Win 键。";
        }

        if (foregroundElevated)
        {
            return "当前前台是管理员程序，Windows 阻止了打开开始菜单。请先切换到其他窗口或按键盘 Win 键。";
        }

        return "无法打开 Windows 开始菜单，请稍后重试。";
    }
}
