using System.ComponentModel;
using System.Runtime.InteropServices;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using BingLan.Core.Taskbar;
using static BingLan.App.Interop.DockNativeMethods;
using static BingLan.App.Interop.TaskbarNativeMethods;

namespace BingLan.App.Taskbar;

internal sealed class TaskbarFullHideWindows
{
    private const string PrimaryClass = "Shell_TrayWnd";
    private const string QuickLinkMenuClass = "LauncherTipContextMenu";
    private const string TrayOverflowClass = "TopLevelWindowForOverflowXamlIsland";
    private const string Win32PopupMenuClass = "#32768";
    private const string XamlPopupClass = "Xaml_WindowedPopupClass";
    private const uint SmtoErrorOnExit = 0x0020;
    private const uint GuiInMenuMode = 0x00000004;
    private const uint GuiPopupMenuMode = 0x00000010;
    private const int MinimumXamlMenuHeightPixels = 120;
    private const long FullDesktopEnumFallbackMs = 30_000;
    private readonly Dictionary<nint, (uint Pid, string Class)> _known = [];
    private (uint Pid, long Start) _explorer;
    private long _lastFullEnumAt = -FullDesktopEnumFallbackMs;

    internal void ForceNextFullScan() => _lastFullEnumAt = -FullDesktopEnumFallbackMs;

    internal TaskbarFullHideWindows(TaskbarFullHideShell? shell = null)
    {
        if (shell is null || ReadExplorerStart(shell.ExplorerPid) != shell.ExplorerStartedUtcTicks) return;
        _explorer = (shell.ExplorerPid, shell.ExplorerStartedUtcTicks);
        foreach (var handle in shell.TaskbarHandles)
        {
            var window = (nint)handle;
            var name = ShellSurfaceNativeMethods.ClassNameOf(window);
            if (ShellSurfaceWindows.IsTaskbar(name) && PidOf(window) == shell.ExplorerPid)
                _known[window] = (shell.ExplorerPid, name);
        }
    }

    internal (nint Primary, uint Pid, long Start, nint[] Bars) Read()
    {
        foreach (var (window, info) in _known.ToArray())
        {
            if (!IsWindow(window) || PidOf(window) != info.Pid || ShellSurfaceNativeMethods.ClassNameOf(window) != info.Class)
                _known.Remove(window);
        }

        nint primary = 0;
        uint pid = 0;
        long explorerStart = 0;
        var visitedPrimary = new HashSet<nint>();
        for (nint candidate = NativeMethods.FindWindowExW(0, 0, PrimaryClass, null);
             candidate != 0 && visitedPrimary.Count < 32 && visitedPrimary.Add(candidate);
             candidate = NativeMethods.FindWindowExW(0, candidate, PrimaryClass, null))
        {
            var candidatePid = PidOf(candidate);
            if (candidatePid == 0) continue;
            if (_explorer.Pid == candidatePid && _known.Any(pair => pair.Value.Pid == candidatePid))
            {
                primary = candidate;
                pid = candidatePid;
                explorerStart = _explorer.Start;
                break;
            }
            if (ReadExplorerStart(candidatePid) is { } started)
            {
                primary = candidate;
                pid = candidatePid;
                explorerStart = started;
                break;
            }
        }

        if (primary == 0)
        {
            primary = _known.FirstOrDefault(pair => pair.Value.Class == PrimaryClass).Key;
            if (primary != 0)
            {
                var knownPid = PidOf(primary);
                if (knownPid != 0 && (_explorer.Pid == knownPid || ReadExplorerStart(knownPid) is not null))
                {
                    pid = knownPid;
                    explorerStart = _explorer.Pid == knownPid ? _explorer.Start : ReadExplorerStart(knownPid) ?? 0;
                }
                else
                {
                    primary = 0;
                }
            }
        }

        if (primary == 0)
        {
            NativeMethods.EnumWindows((window, _) =>
            {
                if (ShellSurfaceNativeMethods.ClassNameOf(window) != PrimaryClass) return true;
                var candidatePid = PidOf(window);
                if (candidatePid == 0 || ReadExplorerStart(candidatePid) is not { } started) return true;
                primary = window;
                pid = candidatePid;
                explorerStart = started;
                return false;
            }, 0);
        }

        if (primary == 0 || pid == 0 || explorerStart == 0)
        {
            return (0, 0, 0, []);
        }

        var explorerChanged = _explorer != (pid, explorerStart);
        _explorer = (pid, explorerStart);

        // FindWindowEx traverses top-level taskbar windows directly without per-window managed callbacks;
        // a bounded visited set guards against transient Z-order churn while EnumWindows runs only on
        // shell transitions or a slow 30s sanity cadence.
        foreach (var name in new[] { PrimaryClass, "Shell_SecondaryTrayWnd" })
        {
            var visited = new HashSet<nint>();
            for (nint window = NativeMethods.FindWindowExW(0, 0, name, null);
                 window != 0 && visited.Count < 64 && visited.Add(window);
                 window = NativeMethods.FindWindowExW(0, window, name, null))
            {
                Remember(window, name);
            }
        }

        var now = Environment.TickCount64;
        if (explorerChanged || now - _lastFullEnumAt >= FullDesktopEnumFallbackMs)
        {
            _lastFullEnumAt = now;
            NativeMethods.EnumWindows((window, _) =>
            {
                if (!_known.ContainsKey(window) && PidOf(window) == pid)
                {
                    var name = ShellSurfaceNativeMethods.ClassNameOf(window);
                    if (ShellSurfaceWindows.IsTaskbar(name)) Remember(window, name);
                }
                return true;
            }, 0);
        }

        void Remember(nint window, string name)
        {
            if (PidOf(window) == pid) _known[window] = (pid, name);
        }

        Remember(primary, PrimaryClass);
        return (primary, pid, _explorer.Start, _known.Where(pair => pair.Value.Pid == pid).Select(pair => pair.Key).Order().ToArray());
    }

    internal static long? ReadExplorerStart(uint pid)
    {
        try
        {
            using var process = TaskbarFullHideRecovery.OpenProcess((int)pid);
            return process is not null && ShellSurfaceWindows.IsExplorer(process.ProcessName)
                ? process.StartTime.ToUniversalTime().Ticks : null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    internal static uint PidOf(nint window) =>
        window != 0 && NativeMethods.GetWindowThreadProcessId(window, out var pid) != 0 ? pid : 0;

    internal static int TryReadFlags(nint primary, uint pid)
    {
        if (!IsSameBar(primary, pid) || !Responsive(primary) || !IsSameBar(primary, pid)) return -1;
        var flags = ReadFlags(primary);
        return IsSameBar(primary, pid) ? flags : -1;
    }

    private static int ReadFlags(nint primary)
    {
        var data = AppBar(primary);
        return (int)TaskbarNativeMethods.SHAppBarMessage(AbmGetState, ref data);
    }

    internal static bool SetFlags(nint primary, uint pid, int flags)
    {
        if (!TrySetFlags(primary, pid, flags)) return false;
        TaskbarAdapter.ConfirmAutoHideChange((flags & AbsAutoHide) != 0);
        return true;
    }

    private static bool TrySetFlags(nint primary, uint pid, int flags)
    {
        var current = TryReadFlags(primary, pid);
        if (current < 0) return false;
        if (current == flags) return true;
        var data = AppBar(primary);
        data.Parameter = flags;
        TaskbarNativeMethods.SHAppBarMessage(AbmSetState, ref data);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (!IsSameBar(primary, pid)) return false;
            if (ReadFlags(primary) == flags) return true;
            Thread.Sleep(40);
        }
        return IsSameBar(primary, pid) && ReadFlags(primary) == flags;
    }

    private static TaskbarNativeMethods.AppBarData AppBar(nint primary) =>
        new() { Size = (uint)Marshal.SizeOf<TaskbarNativeMethods.AppBarData>(), Window = primary };

    internal static bool Responsive(nint window) =>
        SendMessageTimeoutW(window, WmNull, 0, 0, DockNativeMethods.SmtoAbortIfHung | SmtoErrorOnExit, 150, out _) != 0;

    internal static bool IsSameBar(nint window, uint pid) =>
        PidOf(window) == pid && ShellSurfaceWindows.IsTaskbar(ShellSurfaceNativeMethods.ClassNameOf(window));

    internal static bool ApplyInput(nint window, uint pid, bool enabled)
    {
        if (!IsSameBar(window, pid)) return false;
        if (IsWindowEnabled(window) != enabled)
        {
            if (!Responsive(window) || !IsSameBar(window, pid)) return false;
            EnableWindow(window, enabled);
        }
        return IsSameBar(window, pid) && IsWindowEnabled(window) == enabled;
    }

    internal static bool ApplyVisibility(nint window, uint pid, bool show, bool forceRequest = false)
    {
        if (!IsSameBar(window, pid) || !TaskbarFullHideRules.CanChangeVisibility(show, IsWindowEnabled(window)))
            return false;
        if (!forceRequest && NativeMethods.IsWindowVisible(window) == show) return true;
        NativeMethods.ShowWindowAsync(window, show ? SwShowNoActivate : SwHide);
        return false; // Visibility is applied asynchronously by Explorer and checked again.
    }

    /// <summary>
    /// Hides the taskbar window without disabling its input, so an owned Win+X XAML menu
    /// stays interactive while the taskbar strip itself never pops onto the screen.
    /// </summary>
    internal static bool HideKeepingInput(nint window, uint pid)
    {
        if (!IsSameBar(window, pid)) return false;
        if (!NativeMethods.IsWindowVisible(window)) return true;
        NativeMethods.ShowWindowAsync(window, SwHide);
        return false;
    }

    internal static bool PointerOverBar(IEnumerable<nint> bars) =>
        GetCursorPos(out var point) && bars.Any(window => NativeMethods.IsWindowVisible(window) && GetWindowRect(window, out var rect)
            && rect.ContainsPoint(point.X, point.Y));

    internal static nint ReadForeground()
    {
        var window = GetForegroundWindow();
        var root = GetAncestor(window, GaRoot);
        return root != 0 ? root : window;
    }

    /// <summary>A visible Explorer XAML popup tall enough to be a menu, or zero.</summary>
    internal static nint FindXamlMenuPopup(uint explorerPid)
    {
        for (nint w = NativeMethods.FindWindowExW(0, 0, XamlPopupClass, null), count = 0;
             w != 0 && count < 32;
             w = NativeMethods.FindWindowExW(0, w, XamlPopupClass, null), count++)
        {
            if (PidOf(w) == explorerPid && IsVisibleNonEmpty(w, out var rect)
                && rect.Bottom - rect.Top >= MinimumXamlMenuHeightPixels) return w;
        }
        return 0;
    }

    /// <summary>
    /// Returns the active Win+X quick-link menu handle, or zero. Generic Explorer XAML popups
    /// are only accepted when a quick-link menu request/session is already active and the popup
    /// is verified as belonging to the taskbar, preventing ordinary tray/taskbar menus from being
    /// pulled into the hidden-bar quick-link branch.
    /// </summary>
    internal static nint FindActiveQuickLinkPopup(nint[] bars, uint explorerPid, bool includeGenericXamlPopup)
    {
        if (explorerPid == 0) return 0;
        for (nint w = NativeMethods.FindWindowExW(0, 0, QuickLinkMenuClass, null), count = 0;
             w != 0 && count < 16;
             w = NativeMethods.FindWindowExW(0, w, QuickLinkMenuClass, null), count++)
        {
            if (PidOf(w) == explorerPid && IsVisibleNonEmpty(w)) return w;
        }
        if (!includeGenericXamlPopup) return 0;
        var xamlPopup = FindXamlMenuPopup(explorerPid);
        return xamlPopup != 0 && IsTaskbarMenuWindow(xamlPopup, bars, explorerPid) ? xamlPopup : 0;
    }

    internal static bool IsQuickLinkMenuForeground(nint foreground, nint[] bars, uint explorerPid, bool includeGenericXamlPopup)
    {
        if (foreground == 0 || explorerPid == 0 || PidOf(foreground) != explorerPid) return false;
        var className = ShellSurfaceNativeMethods.ClassNameOf(foreground);
        if (className == QuickLinkMenuClass) return true;
        return includeGenericXamlPopup && className == XamlPopupClass && IsTaskbarMenuWindow(foreground, bars, explorerPid);
    }

    internal static nint FindVisibleTrayOverflow(uint explorerPid)
    {
        if (explorerPid == 0) return 0;
        for (nint w = NativeMethods.FindWindowExW(0, 0, TrayOverflowClass, null), count = 0;
             w != 0 && count < 8;
             w = NativeMethods.FindWindowExW(0, w, TrayOverflowClass, null), count++)
        {
            if (PidOf(w) == explorerPid && IsVisibleNonEmpty(w)) return w;
        }
        return 0;
    }

    internal static bool IsTrayOverflowForeground(nint foreground, uint explorerPid) =>
        foreground != 0 && explorerPid != 0 && PidOf(foreground) == explorerPid
        && ShellSurfaceNativeMethods.ClassNameOf(foreground) == TrayOverflowClass && IsVisibleNonEmpty(foreground);

    internal static bool IsTrayContextMenuForeground(nint foreground, nint[] bars, uint explorerPid, nint overflowWindow = 0)
    {
        if (foreground == 0 || explorerPid == 0 || PidOf(foreground) != explorerPid) return false;
        var className = ShellSurfaceNativeMethods.ClassNameOf(foreground);
        if (className is not (Win32PopupMenuClass or XamlPopupClass)) return false;

        // Explicit owner chain takes precedence over thread heuristics so unrelated Explorer
        // windows sharing the taskbar UI thread cannot falsely renew a native tray session.
        var sawExplicitOwner = false;
        var owner = NativeMethods.GetWindow(foreground, NativeMethods.GwOwner);
        for (var depth = 0; depth < 4 && owner != 0; depth++)
        {
            sawExplicitOwner = true;
            var root = GetAncestor(owner, GaRoot);
            if (root != 0) owner = root;
            if (overflowWindow != 0 && owner == overflowWindow) return true;
            if (Array.IndexOf(bars, owner) >= 0) return true;
            var ownerClass = ShellSurfaceNativeMethods.ClassNameOf(owner);
            if (ownerClass == QuickLinkMenuClass || IsDesktopOrFolderClass(ownerClass)) return false;
            if (ownerClass == TrayOverflowClass || ShellSurfaceWindows.IsTaskbar(ownerClass)) return true;
            owner = NativeMethods.GetWindow(owner, NativeMethods.GwOwner);
        }

        if (sawExplicitOwner) return false;

        var threadId = NativeMethods.GetWindowThreadProcessId(foreground, out _);
        if (threadId == 0) return false;
        var info = new TopBarNativeMethods.GuiThreadInfo { Size = Marshal.SizeOf<TopBarNativeMethods.GuiThreadInfo>() };
        if (TopBarNativeMethods.GetGUIThreadInfo(threadId, ref info) && info.HwndMenuOwner != 0)
        {
            return IsTrayOrOverflowOwner(info.HwndMenuOwner, bars, overflowWindow);
        }

        if (overflowWindow != 0 && NativeMethods.GetWindowThreadProcessId(overflowWindow, out _) == threadId)
        {
            return true;
        }
        return bars.Any(bar => NativeMethods.GetWindowThreadProcessId(bar, out _) == threadId);
    }

    internal static bool HasActiveTrayContextMenu(nint[] bars, uint explorerPid, nint foreground, nint overflowWindow = 0)
    {
        if (explorerPid == 0) return false;
        if (IsTrayContextMenuForeground(foreground, bars, explorerPid, overflowWindow)) return true;

        var checkedThreads = new HashSet<uint>();
        void CheckWindowThread(nint candidateWindow, ref bool matched)
        {
            if (matched || candidateWindow == 0) return;
            var threadId = NativeMethods.GetWindowThreadProcessId(candidateWindow, out var windowPid);
            if (threadId == 0 || windowPid != explorerPid || !checkedThreads.Add(threadId)) return;
            var info = new TopBarNativeMethods.GuiThreadInfo { Size = Marshal.SizeOf<TopBarNativeMethods.GuiThreadInfo>() };
            if (!TopBarNativeMethods.GetGUIThreadInfo(threadId, ref info)) return;
            if (info.HwndMenuOwner != 0)
            {
                if (IsTrayOrOverflowOwner(info.HwndMenuOwner, bars, overflowWindow))
                {
                    matched = true;
                }
                return;
            }
            if ((info.Flags & (GuiInMenuMode | GuiPopupMenuMode)) != 0)
            {
                var active = info.HwndActive != 0 ? info.HwndActive : foreground;
                if (active != 0 && (IsTrayOrOverflowOwner(active, bars, overflowWindow)
                    || IsTrayContextMenuForeground(active, bars, explorerPid, overflowWindow)))
                {
                    matched = true;
                }
            }
        }

        var found = false;
        CheckWindowThread(overflowWindow, ref found);
        foreach (var bar in bars)
        {
            CheckWindowThread(bar, ref found);
            if (found) return true;
        }

        return found;
    }

    private static bool IsTrayOrOverflowOwner(nint window, nint[] bars, nint overflowWindow)
    {
        var root = GetAncestor(window, GaRoot);
        var candidate = root != 0 ? root : window;
        if (overflowWindow != 0 && candidate == overflowWindow) return true;
        var candidateClass = ShellSurfaceNativeMethods.ClassNameOf(candidate);
        if (candidateClass == QuickLinkMenuClass || IsDesktopOrFolderClass(candidateClass)) return false;
        return candidateClass == TrayOverflowClass
            || Array.IndexOf(bars, candidate) >= 0
            || ShellSurfaceWindows.IsTaskbar(candidateClass);
    }

    internal static bool IsTaskbarMenuWindow(nint window, nint[] bars, uint explorerPid)
    {
        if (window == 0 || explorerPid == 0 || PidOf(window) != explorerPid) return false;
        var className = ShellSurfaceNativeMethods.ClassNameOf(window);
        if (className == QuickLinkMenuClass) return true;
        if (className is not (Win32PopupMenuClass or XamlPopupClass)) return false;

        var owner = NativeMethods.GetWindow(window, NativeMethods.GwOwner);
        for (var depth = 0; depth < 4 && owner != 0; depth++)
        {
            var root = GetAncestor(owner, GaRoot);
            if (root != 0) owner = root;
            if (Array.IndexOf(bars, owner) >= 0) return true;
            var ownerClass = ShellSurfaceNativeMethods.ClassNameOf(owner);
            if (ShellSurfaceWindows.IsTaskbar(ownerClass) || ownerClass == QuickLinkMenuClass) return true;
            if (IsDesktopOrFolderClass(ownerClass)) return false;
            owner = NativeMethods.GetWindow(owner, NativeMethods.GwOwner);
        }

        var threadId = NativeMethods.GetWindowThreadProcessId(window, out _);
        return threadId != 0 && bars.Any(bar => NativeMethods.GetWindowThreadProcessId(bar, out _) == threadId);
    }

    internal static bool HasActiveTaskbarMenu(nint[] bars, uint explorerPid, nint foreground, bool sessionOrRevealing)
    {
        if (bars.Length == 0 || explorerPid == 0) return false;

        for (nint w = NativeMethods.FindWindowExW(0, 0, QuickLinkMenuClass, null), count = 0;
             w != 0 && count < 16;
             w = NativeMethods.FindWindowExW(0, w, QuickLinkMenuClass, null), count++)
        {
            if (PidOf(w) == explorerPid && IsVisibleNonEmpty(w)) return true;
        }

        var checkedThreads = new HashSet<uint>();
        foreach (var bar in bars)
        {
            var threadId = NativeMethods.GetWindowThreadProcessId(bar, out var barPid);
            if (threadId == 0 || barPid != explorerPid || !checkedThreads.Add(threadId)) continue;
            var info = new TopBarNativeMethods.GuiThreadInfo { Size = Marshal.SizeOf<TopBarNativeMethods.GuiThreadInfo>() };
            if (!TopBarNativeMethods.GetGUIThreadInfo(threadId, ref info)) continue;
            if (info.HwndMenuOwner != 0)
            {
                if (IsBarOrQuickLink(info.HwndMenuOwner, bars)) return true;
                continue;
            }
            if ((info.Flags & (GuiInMenuMode | GuiPopupMenuMode)) != 0)
            {
                var active = info.HwndActive != 0 ? info.HwndActive : foreground;
                if (active != 0 && (IsBarOrQuickLink(active, bars) || IsTaskbarMenuWindow(active, bars, explorerPid)))
                    return true;
            }
        }

        if (!sessionOrRevealing && (foreground == 0 || PidOf(foreground) != explorerPid)) return false;

        var hasCursor = GetCursorPos(out var cursor);
        foreach (var className in new[] { Win32PopupMenuClass, XamlPopupClass })
        {
            for (nint w = NativeMethods.FindWindowExW(0, 0, className, null), count = 0;
                 w != 0 && count < 32;
                 w = NativeMethods.FindWindowExW(0, w, className, null), count++)
            {
                if (PidOf(w) != explorerPid || !IsVisibleNonEmpty(w, out var rect)) continue;
                if (!IsTaskbarMenuWindow(w, bars, explorerPid)) continue;
                if (className == Win32PopupMenuClass) return true;
                var isForeground = foreground == w;
                var tallEnough = rect.Bottom - rect.Top >= MinimumXamlMenuHeightPixels;
                var cursorInside = hasCursor && rect.ContainsPoint(cursor.X, cursor.Y);
                if (isForeground || tallEnough || cursorInside) return true;
            }
        }

        return false;
    }

    private static bool IsBarOrQuickLink(nint window, nint[] bars)
    {
        var root = GetAncestor(window, GaRoot);
        var candidate = root != 0 ? root : window;
        if (Array.IndexOf(bars, candidate) >= 0) return true;
        var className = ShellSurfaceNativeMethods.ClassNameOf(candidate);
        return ShellSurfaceWindows.IsTaskbar(className) || className == QuickLinkMenuClass;
    }

    private static bool IsDesktopOrFolderClass(string className) =>
        className is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "CabinetWClass";

    private static bool IsVisibleNonEmpty(nint window) => IsVisibleNonEmpty(window, out _);

    private static bool IsVisibleNonEmpty(nint window, out NativeRect rect)
    {
        rect = default;
        return NativeMethods.IsWindowVisible(window) && !NativeMethods.IsWindowCloaked(window)
            && GetWindowRect(window, out rect) && rect.Right > rect.Left && rect.Bottom > rect.Top;
    }
}
