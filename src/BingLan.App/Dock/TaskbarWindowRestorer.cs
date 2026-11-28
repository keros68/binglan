using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using BingLan.App.Interop;
using BingLan.Core.Dock;

namespace BingLan.App.Dock;

internal enum TaskbarRestoreOutcome
{
    NotRestored,
    Restored,
    WindowClosed
}

/// <summary>
/// Restores a minimized elevated window by invoking its matching button on Explorer's
/// taskbar via UI Automation. Explorer runs as the registered shell at Medium integrity,
/// so Windows allows it to un-minimize higher-integrity windows that UIPI blocks from
/// direct ShowWindowAsync calls.
/// </summary>
internal static class TaskbarWindowRestorer
{
    private const int UiaOperationTimeoutMs = 1500;
    private const int InitialRestorePollPasses = 5;
    private const int ThumbnailRestorePollPasses = 8;
    private const int PollDelayMs = 40;
    private const int MaxTaskbarButtons = 256;
    private const int MaxThumbnailItems = 64;
    private const int MaxChildWindows = 64;

    private static readonly ConcurrentDictionary<Guid, string?> KnownFolderCache = new();
    private static int _inFlight;

    internal static async Task<TaskbarRestoreOutcome> TryRestoreElevatedWindowAsync(
        TrackedWindow target,
        string displayName,
        int liveWindowCount,
        Func<TrackedWindow, bool> isLiveFocusWindow,
        Func<nint, nint> resolvePopupOrSelf,
        Func<nint, nint> readOwner)
    {
        var handle = target.Handle;
        if (!isLiveFocusWindow(target))
        {
            return TaskbarRestoreOutcome.WindowClosed;
        }
        if (!DockNativeMethods.IsIconic(handle))
        {
            return TaskbarRestoreOutcome.Restored;
        }
        if (ShellSurfaceNativeMethods.IsTaskbarElevated())
        {
            return TaskbarRestoreOutcome.NotRestored;
        }

        if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0)
        {
            return TaskbarRestoreOutcome.NotRestored;
        }

        var releaseOnExit = true;
        try
        {
            var liveTitle = ReadWindowTitle(handle);
            if (string.IsNullOrWhiteSpace(liveTitle))
            {
                liveTitle = target.Title;
            }
            var restoreTarget = new TaskbarRestoreTarget(
                target.AppUserModelId,
                target.ExecutablePath,
                liveTitle,
                displayName,
                liveWindowCount);

            var invokeTask = Task.Run(() => TryInvokeTaskbarButton(handle, restoreTarget));
            var completed = await Task.WhenAny(invokeTask, Task.Delay(UiaOperationTimeoutMs));
            if (completed != invokeTask)
            {
                // Keep the guard held until the sluggish UIA provider returns so repeated
                // clicks cannot pile up overlapping COM walks.
                releaseOnExit = false;
                _ = invokeTask.ContinueWith(
                    static _ => Volatile.Write(ref _inFlight, 0),
                    TaskScheduler.Default);
                Debug.WriteLine("通过任务栏还原管理员窗口超时");
                return DockNativeMethods.IsWindow(handle) && !DockNativeMethods.IsIconic(handle)
                    ? TaskbarRestoreOutcome.Restored
                    : TaskbarRestoreOutcome.NotRestored;
            }

            var (invoked, explorerPid) = await invokeTask;
            if (!invoked)
            {
                if (!isLiveFocusWindow(target))
                {
                    return TaskbarRestoreOutcome.WindowClosed;
                }
                return !DockNativeMethods.IsIconic(handle)
                    ? TaskbarRestoreOutcome.Restored
                    : TaskbarRestoreOutcome.NotRestored;
            }

            var initialOutcome = await WaitForRestoreAsync(
                target, InitialRestorePollPasses, isLiveFocusWindow, resolvePopupOrSelf, readOwner);
            if (initialOutcome != TaskbarRestoreOutcome.NotRestored)
            {
                return initialOutcome;
            }

            // Combined multi-window taskbar buttons open a thumbnail flyout on first invoke.
            // Try matching the specific window thumbnail by title once before giving up.
            if (explorerPid != 0 && !string.IsNullOrWhiteSpace(liveTitle))
            {
                var thumbnailTask = Task.Run(() => TryInvokeThumbnailItem(handle, explorerPid, liveTitle));
                if (await Task.WhenAny(thumbnailTask, Task.Delay(UiaOperationTimeoutMs)) != thumbnailTask)
                {
                    releaseOnExit = false;
                    _ = thumbnailTask.ContinueWith(
                        static _ => Volatile.Write(ref _inFlight, 0),
                        TaskScheduler.Default);
                }
                else if (await thumbnailTask)
                {
                    return await WaitForRestoreAsync(
                        target, ThumbnailRestorePollPasses, isLiveFocusWindow, resolvePopupOrSelf, readOwner);
                }
            }

            if (!isLiveFocusWindow(target))
            {
                return TaskbarRestoreOutcome.WindowClosed;
            }
            return !DockNativeMethods.IsIconic(handle)
                ? TaskbarRestoreOutcome.Restored
                : TaskbarRestoreOutcome.NotRestored;
        }
        finally
        {
            if (releaseOnExit)
            {
                Volatile.Write(ref _inFlight, 0);
            }
        }
    }

    private static async Task<TaskbarRestoreOutcome> WaitForRestoreAsync(
        TrackedWindow target,
        int passes,
        Func<TrackedWindow, bool> isLiveFocusWindow,
        Func<nint, nint> resolvePopupOrSelf,
        Func<nint, nint> readOwner)
    {
        var handle = target.Handle;
        for (var pass = 0; pass < passes; pass++)
        {
            await Task.Delay(PollDelayMs);
            if (!isLiveFocusWindow(target))
            {
                return TaskbarRestoreOutcome.WindowClosed;
            }
            if (!DockNativeMethods.IsIconic(handle))
            {
                var foreground = DockNativeMethods.GetForegroundWindow();
                if (!WindowActivationRules.IsWindowOrOwnedPopup(handle, foreground, readOwner))
                {
                    _ = DockNativeMethods.SetForegroundWindow(resolvePopupOrSelf(handle));
                    await Task.Delay(PollDelayMs);
                }
                return isLiveFocusWindow(target) && !DockNativeMethods.IsIconic(handle)
                    ? TaskbarRestoreOutcome.Restored
                    : TaskbarRestoreOutcome.NotRestored;
            }
        }

        return TaskbarRestoreOutcome.NotRestored;
    }

    private static (bool Invoked, uint ExplorerPid) TryInvokeTaskbarButton(
        nint targetHandle,
        TaskbarRestoreTarget target)
    {
        var primaryTray = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (primaryTray == 0)
        {
            return (false, 0);
        }

        DockNativeMethods.GetWindowThreadProcessId(primaryTray, out var explorerPid);
        if (explorerPid == 0)
        {
            return (false, 0);
        }

        var taskbars = CollectTaskbarWindows(primaryTray, explorerPid, targetHandle);
        foreach (var taskbar in taskbars)
        {
            if (TryInvokeFromTaskbarWindow(taskbar, explorerPid, targetHandle, target))
            {
                return (true, explorerPid);
            }
        }

        return (false, explorerPid);
    }

    private static List<nint> CollectTaskbarWindows(nint primaryTray, uint explorerPid, nint targetHandle)
    {
        var found = new List<nint>();
        DockNativeMethods.EnumWindows((window, _) =>
        {
            var className = ClassNameOf(window);
            if (className is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            {
                DockNativeMethods.GetWindowThreadProcessId(window, out var pid);
                if (pid == explorerPid)
                {
                    found.Add(window);
                }
            }
            return true;
        }, 0);

        if (!found.Contains(primaryTray))
        {
            found.Insert(0, primaryTray);
        }

        var targetMonitor = DockNativeMethods.MonitorFromWindow(targetHandle, DockNativeMethods.MonitorDefaultToNearest);
        return found
            .OrderBy(window =>
                targetMonitor != 0
                && DockNativeMethods.MonitorFromWindow(window, DockNativeMethods.MonitorDefaultToNearest) == targetMonitor
                    ? 0
                    : window == primaryTray ? 1 : 2)
            .ToList();
    }

    private static bool TryInvokeFromTaskbarWindow(
        nint taskbarWindow,
        uint explorerPid,
        nint targetHandle,
        TaskbarRestoreTarget target)
    {
        var roots = CollectTaskbarSearchRoots(taskbarWindow, explorerPid);
        var buttonCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);

        foreach (var (rootHandle, isTaskListHost) in roots)
        {
            try
            {
                var root = AutomationElement.FromHandle(rootHandle);
                var elements = root.FindAll(TreeScope.Descendants, buttonCondition);
                var count = Math.Min(elements.Count, MaxTaskbarButtons);
                if (count == 0)
                {
                    continue;
                }

                var candidates = new List<TaskbarButtonCandidate>(count);
                var liveElements = new List<AutomationElement>(count);
                for (var i = 0; i < count; i++)
                {
                    var element = elements[i];
                    try
                    {
                        var current = element.Current;
                        if (current.ProcessId != explorerPid)
                        {
                            continue;
                        }

                        var canInvoke = element.TryGetCurrentPattern(InvokePattern.Pattern, out _);
                        candidates.Add(new TaskbarButtonCandidate(
                            liveElements.Count,
                            current.AutomationId ?? string.Empty,
                            current.ClassName ?? string.Empty,
                            current.Name ?? string.Empty,
                            current.IsEnabled,
                            canInvoke,
                            FromTaskListHost: isTaskListHost));
                        liveElements.Add(element);
                    }
                    catch (Exception exception) when (IsRecoverableUiaException(exception))
                    {
                    }
                }

                var matched = TaskbarButtonMatchRules.SelectTaskbarButton(candidates, target, ResolveKnownFolderPath);
                if (matched is null)
                {
                    continue;
                }

                // Re-verify the window is still minimized right before invoking so we never
                // accidentally minimize a window the user already restored.
                if (!DockNativeMethods.IsWindow(targetHandle) || !DockNativeMethods.IsIconic(targetHandle))
                {
                    return false;
                }

                var button = liveElements[matched.Index];
                if (button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)
                    && pattern is InvokePattern invoke)
                {
                    _ = DockNativeMethods.AllowSetForegroundWindow(explorerPid);
                    invoke.Invoke();
                    return true;
                }
            }
            catch (Exception exception) when (IsRecoverableUiaException(exception))
            {
                Debug.WriteLine($"读取任务栏按钮失败：{exception.Message}");
            }
        }

        return false;
    }

    private static List<(nint Handle, bool IsTaskListHost)> CollectTaskbarSearchRoots(nint taskbarWindow, uint explorerPid)
    {
        var taskListHosts = new List<nint>();
        var inputSites = new List<nint>();
        var inspected = 0;

        DockNativeMethods.EnumChildWindows(taskbarWindow, (child, _) =>
        {
            if (inspected++ >= MaxChildWindows)
            {
                return false;
            }

            DockNativeMethods.GetWindowThreadProcessId(child, out var pid);
            if (pid != explorerPid)
            {
                return true;
            }

            var className = ClassNameOf(child);
            if (className == "MSTaskListWClass")
            {
                taskListHosts.Add(child);
            }
            else if (className == "Windows.UI.Input.InputSite.WindowClass")
            {
                // Hidden XAML taskbar providers remain reachable via their existing InputSite child HWND.
                inputSites.Add(child);
            }
            return true;
        }, 0);

        var roots = new List<(nint Handle, bool IsTaskListHost)>(taskListHosts.Count + inputSites.Count + 1);
        foreach (var host in taskListHosts)
        {
            roots.Add((host, true));
        }
        foreach (var site in inputSites)
        {
            roots.Add((site, false));
        }
        roots.Add((taskbarWindow, false));
        return roots;
    }

    private static bool TryInvokeThumbnailItem(nint targetHandle, uint explorerPid, string windowTitle)
    {
        var thumbnailWindows = new List<nint>();
        DockNativeMethods.EnumWindows((window, _) =>
        {
            if (!DockNativeMethods.IsWindowVisible(window) || NativeMethods.IsWindowCloaked(window))
            {
                return true;
            }

            DockNativeMethods.GetWindowThreadProcessId(window, out var pid);
            if (pid != explorerPid)
            {
                return true;
            }

            var className = ClassNameOf(window);
            if (className is "TaskListThumbnailWnd" or "XamlExplorerHostIslandWindow")
            {
                thumbnailWindows.Add(window);
            }
            return true;
        }, 0);

        if (thumbnailWindows.Count == 0)
        {
            return false;
        }

        var itemCondition = new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));

        foreach (var thumbnailWindow in thumbnailWindows)
        {
            try
            {
                var root = AutomationElement.FromHandle(thumbnailWindow);
                var elements = root.FindAll(TreeScope.Descendants, itemCondition);
                var count = Math.Min(elements.Count, MaxThumbnailItems);
                if (count == 0)
                {
                    continue;
                }

                var candidates = new List<TaskbarThumbnailCandidate>(count);
                var liveElements = new List<AutomationElement>(count);
                for (var i = 0; i < count; i++)
                {
                    var element = elements[i];
                    try
                    {
                        var current = element.Current;
                        if (current.ProcessId != explorerPid)
                        {
                            continue;
                        }

                        var canInvoke = element.TryGetCurrentPattern(InvokePattern.Pattern, out _);
                        var canSelect = element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _);
                        candidates.Add(new TaskbarThumbnailCandidate(
                            liveElements.Count,
                            current.AutomationId ?? string.Empty,
                            current.ClassName ?? string.Empty,
                            current.Name ?? string.Empty,
                            current.IsEnabled,
                            canInvoke,
                            canSelect));
                        liveElements.Add(element);
                    }
                    catch (Exception exception) when (IsRecoverableUiaException(exception))
                    {
                    }
                }

                var matched = TaskbarButtonMatchRules.SelectThumbnailItem(candidates, windowTitle);
                if (matched is null)
                {
                    continue;
                }

                if (!DockNativeMethods.IsWindow(targetHandle) || !DockNativeMethods.IsIconic(targetHandle))
                {
                    return false;
                }

                var targetElement = liveElements[matched.Index];
                _ = DockNativeMethods.AllowSetForegroundWindow(explorerPid);
                if (targetElement.TryGetCurrentPattern(InvokePattern.Pattern, out var invokeObj)
                    && invokeObj is InvokePattern invoke)
                {
                    invoke.Invoke();
                    return true;
                }
                if (targetElement.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selectObj)
                    && selectObj is SelectionItemPattern select)
                {
                    select.Select();
                    return true;
                }
            }
            catch (Exception exception) when (IsRecoverableUiaException(exception))
            {
                Debug.WriteLine($"读取任务栏缩略图失败：{exception.Message}");
            }
        }

        return false;
    }

    private static string? ResolveKnownFolderPath(Guid folderId) =>
        KnownFolderCache.GetOrAdd(folderId, static id => KnownFolders.GetPath(id));

    private static string ClassNameOf(nint window)
    {
        var buffer = new StringBuilder(128);
        DockNativeMethods.GetClassNameW(window, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private static string ReadWindowTitle(nint window)
    {
        var length = DockNativeMethods.GetWindowTextLengthW(window);
        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new StringBuilder(length + 1);
        DockNativeMethods.GetWindowTextW(window, buffer, buffer.Capacity);
        return buffer.ToString().Trim();
    }

    private static bool IsRecoverableUiaException(Exception exception) => exception is
        ElementNotAvailableException
        or ElementNotEnabledException
        or InvalidOperationException
        or COMException
        or ArgumentException;
}
