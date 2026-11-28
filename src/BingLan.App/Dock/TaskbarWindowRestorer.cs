using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using BingLan.App.Interop;
using BingLan.App.Taskbar;
using BingLan.Core.Dock;

namespace BingLan.App.Dock;

/// <summary>
/// Restores a minimized elevated window by invoking its matching button on Explorer's
/// taskbar via UI Automation. Explorer runs as the registered shell at Medium integrity,
/// so Windows allows it to un-minimize higher-integrity windows that UIPI blocks from
/// direct ShowWindowAsync calls.
/// </summary>
internal static class TaskbarWindowRestorer
{
    private const int UiaOperationTimeoutMs = 1500;
    private const int LateShellSurfaceTimeoutMs = 1500;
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
        int? liveWindowCount,
        nint originalForeground,
        uint? inputTick,
        Func<TrackedWindow, bool> isLiveFocusWindow,
        Func<nint, nint> resolvePopupOrSelf,
        Func<nint, nint> readOwner)
    {
        var handle = target.Handle;
        bool InputUnchanged() => inputTick.HasValue && inputTick == ShellSurfaceNativeMethods.GetLastInputTick();
        TaskbarRestoreOutcome Evaluate()
        {
            var live = isLiveFocusWindow(target);
            return TaskbarButtonMatchRules.EvaluateRestore(live, DockNativeMethods.IsIconic(handle),
                WindowActivationRules.IsWindowOrOwnedPopup(handle, DockNativeMethods.GetForegroundWindow(), readOwner));
        }

        if (!isLiveFocusWindow(target) || !DockNativeMethods.IsIconic(handle))
        {
            return Evaluate();
        }
        if (!InputUnchanged() || ShellSurfaceNativeMethods.IsTaskbarElevated()
            || Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0)
        {
            return TaskbarRestoreOutcome.NotRestored;
        }

        Task? pending = null;
        ShellSnapshot? shell = null;
        var gaveBackForeground = false;
        var restored = false;
        var requestedForeground = false;
        try
        {
            var liveTitle = ReadWindowTitle(handle);
            var restoreTarget = new TaskbarRestoreTarget(
                target.AppUserModelId, target.ExecutablePath, liveTitle, displayName, liveWindowCount);
            bool CanAct() => isLiveFocusWindow(target) && DockNativeMethods.IsIconic(handle)
                && string.Equals(ReadWindowTitle(handle), liveTitle, StringComparison.Ordinal)
                && InputUnchanged();

            var button = await RunStageAsync(stage => TryInvokeTaskbarButton(
                handle, restoreTarget, stage, snapshot => Volatile.Write(ref shell, snapshot)), timeoutResult: null);
            if (button is null)
            {
                return Finish();
            }

            var outcome = await WaitForRestoreAsync(InitialRestorePollPasses);
            if (outcome != TaskbarRestoreOutcome.NotRestored)
            {
                return Finish();
            }

            if (button.IsGrouped && shell is { } opened && CanAct()
                && await RunStageAsync(stage => TryInvokeThumbnailItem(opened, liveTitle, stage), timeoutResult: false))
            {
                await WaitForRestoreAsync(ThumbnailRestorePollPasses);
            }

            return Finish();

            async Task<T> RunStageAsync<T>(Func<UiaStage, T> operation, T timeoutResult)
            {
                var stage = new UiaStage(CanAct);
                var worker = Task.Run(() => operation(stage));
                if (await Task.WhenAny(worker, Task.Delay(UiaOperationTimeoutMs)) == worker)
                {
                    return await worker;
                }

                stage.Expire();
                pending = worker;
                Debug.WriteLine("通过任务栏还原管理员窗口超时");
                return timeoutResult;
            }

            async Task<TaskbarRestoreOutcome> WaitForRestoreAsync(int passes)
            {
                for (var pass = 0; pass < passes; pass++)
                {
                    await Task.Delay(PollDelayMs);
                    var result = Evaluate();
                    if (result != TaskbarRestoreOutcome.NotRestored || !InputUnchanged())
                    {
                        return result;
                    }

                    if (!DockNativeMethods.IsIconic(handle) && !requestedForeground)
                    {
                        requestedForeground = true;
                        var popup = resolvePopupOrSelf(handle);
                        if (InputUnchanged() && isLiveFocusWindow(target))
                        {
                            _ = DockNativeMethods.SetForegroundWindow(popup);
                        }
                    }
                }

                return Evaluate();
            }

            TaskbarRestoreOutcome Finish()
            {
                var result = Evaluate();
                restored = result == TaskbarRestoreOutcome.Restored;
                return result;
            }
        }
        finally
        {
            if (pending is null && !CanGiveBackForeground())
            {
                Volatile.Write(ref _inFlight, 0);
            }
            else
            {
                _ = FinishShellCleanupAsync(pending);
            }
        }

        bool CanGiveBackForeground() => !restored && !gaveBackForeground && InputUnchanged()
            && Volatile.Read(ref shell) is { } snapshot
            && DockNativeMethods.IsWindow(originalForeground)
            && !DockNativeMethods.IsIconic(originalForeground)
            && !IsTaskbarSurface(originalForeground, snapshot.ExplorerPid);

        void TryGiveBackForeground()
        {
            if (!CanGiveBackForeground() || Volatile.Read(ref shell) is not { } snapshot)
            {
                return;
            }

            var foreground = DockNativeMethods.GetForegroundWindow();
            if (foreground != 0 && foreground != originalForeground
                && !IsTaskbarSurface(foreground, snapshot.ExplorerPid))
            {
                return;
            }

            var newFlyout = CollectNewThumbnailHosts(snapshot).Any(window => IsTaskbarThumbnailHost(window, snapshot));
            var revealed = snapshot.WasAutoHidden && IsTaskbarRevealed(snapshot.Taskbar);
            if ((newFlyout || revealed) && InputUnchanged()
                && DockNativeMethods.GetForegroundWindow() == foreground)
            {
                gaveBackForeground = true;
                _ = DockNativeMethods.SetForegroundWindow(originalForeground);
            }
        }

        async Task FinishShellCleanupAsync(Task? worker)
        {
            try
            {
                TryGiveBackForeground();
                if (worker is not null)
                {
                    var pendingDeadline = Environment.TickCount64 + LateShellSurfaceTimeoutMs;
                    while (!worker.IsCompleted && CanGiveBackForeground() && Environment.TickCount64 < pendingDeadline)
                    {
                        await Task.WhenAny(worker, Task.Delay(PollDelayMs));
                        TryGiveBackForeground();
                    }

                    try
                    {
                        await worker;
                    }
                    catch (Exception exception)
                    {
                        Debug.WriteLine($"任务栏还原后台操作失败：{exception.Message}");
                    }
                }

                // Explorer can show the flyout after the UIA action returns.
                var deadline = Environment.TickCount64 + LateShellSurfaceTimeoutMs;
                while (CanGiveBackForeground() && Environment.TickCount64 < deadline)
                {
                    TryGiveBackForeground();
                    if (!gaveBackForeground)
                    {
                        await Task.Delay(PollDelayMs);
                    }
                }
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"任务栏还原收尾失败：{exception.Message}");
            }
            finally
            {
                Volatile.Write(ref _inFlight, 0);
            }
        }
    }

    private sealed record ShellSnapshot(
        uint ExplorerPid, nint Taskbar, HashSet<nint> VisibleThumbnails, bool WasAutoHidden);

    private sealed class UiaStage(Func<bool> canAct)
    {
        private const int Ready = 0;
        private const int Claimed = 1;
        private const int Expired = 2;
        private readonly long _deadline = Environment.TickCount64 + UiaOperationTimeoutMs;
        private int _state;

        internal bool IsOpen => Volatile.Read(ref _state) == Ready && Environment.TickCount64 < _deadline && canAct();

        internal void Expire() => Interlocked.Exchange(ref _state, Expired);

        internal bool TryAct(Action action)
        {
            if (!IsOpen || Interlocked.CompareExchange(ref _state, Claimed, Ready) != Ready)
            {
                return false;
            }

            // A timeout can disarm an action up to the final call. UIA calls already
            // handed to the provider cannot be canceled.
            if (!canAct() || Environment.TickCount64 >= _deadline || Volatile.Read(ref _state) != Claimed)
            {
                return false;
            }

            action();
            return true;
        }
    }

    private static TaskbarButtonMatch? TryInvokeTaskbarButton(
        nint targetHandle,
        TaskbarRestoreTarget target,
        UiaStage stage,
        Action<ShellSnapshot> captureShell)
    {
        var primaryTray = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (primaryTray == 0)
        {
            return null;
        }

        DockNativeMethods.GetWindowThreadProcessId(primaryTray, out var explorerPid);
        if (explorerPid == 0)
        {
            return null;
        }

        foreach (var taskbar in CollectTaskbarWindows(primaryTray, explorerPid, targetHandle))
        {
            if (!stage.IsOpen)
            {
                break;
            }

            var button = TryInvokeFromTaskbarWindow(taskbar, explorerPid, targetHandle, target, stage, captureShell);
            if (button is not null)
            {
                return button;
            }
        }

        return null;
    }

    private static bool IsTaskbarSurface(nint window, uint explorerPid)
    {
        DockNativeMethods.GetWindowThreadProcessId(window, out var pid);
        return pid == explorerPid && (ClassNameOf(window) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "TaskListThumbnailWnd" or "XamlExplorerHostIslandWindow");
    }

    private static bool IsTaskbarRevealed(nint window)
    {
        var monitor = DockNativeMethods.MonitorFromWindow(window, DockNativeMethods.MonitorDefaultToNearest);
        var info = new DockNativeMethods.MonitorInfo
        {
            Size = (uint)Marshal.SizeOf<DockNativeMethods.MonitorInfo>(),
            DeviceName = string.Empty
        };
        if (!DockNativeMethods.IsWindowVisible(window)
            || !DockNativeMethods.GetWindowRect(window, out var bounds)
            || monitor == 0 || !DockNativeMethods.GetMonitorInfoW(monitor, ref info))
        {
            return false;
        }

        var area = info.Monitor;
        var width = Math.Min(bounds.Right, area.Right) - Math.Max(bounds.Left, area.Left);
        var height = Math.Min(bounds.Bottom, area.Bottom) - Math.Max(bounds.Top, area.Top);
        return Math.Min(width, height) > TaskbarEdgeGuard.RevealInsetPixels;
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

    private static TaskbarButtonMatch? TryInvokeFromTaskbarWindow(
        nint taskbarWindow,
        uint explorerPid,
        nint targetHandle,
        TaskbarRestoreTarget target,
        UiaStage stage,
        Action<ShellSnapshot> captureShell)
    {
        var roots = CollectTaskbarSearchRoots(taskbarWindow, explorerPid);
        var buttonCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);

        foreach (var (rootHandle, isTaskListHost) in roots)
        {
            if (!stage.IsOpen)
            {
                break;
            }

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
                        var canExpand = CanExpandButton(element);
                        candidates.Add(new TaskbarButtonCandidate(
                            liveElements.Count,
                            current.AutomationId ?? string.Empty,
                            current.ClassName ?? string.Empty,
                            current.Name ?? string.Empty,
                            current.IsEnabled,
                            canInvoke,
                            FromTaskListHost: isTaskListHost,
                            CanExpand: canExpand,
                            ControlsTargetWindow: current.Name == target.WindowTitle && ControlsWindow(element, targetHandle)));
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

                var candidate = matched.Candidate;
                var button = liveElements[candidate.Index];
                Action? action = null;
                if (matched.IsGrouped)
                {
                    if (!string.IsNullOrWhiteSpace(target.WindowTitle)
                        && button.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern)
                        && pattern is ExpandCollapsePattern expand
                        && expand.Current.ExpandCollapseState == ExpandCollapseState.Collapsed)
                    {
                        action = expand.Expand;
                    }
                }
                else if (button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)
                    && pattern is InvokePattern invoke
                    && !CanExpandButton(button))
                {
                    action = invoke.Invoke;
                }

                if (action is null)
                {
                    continue;
                }

                var snapshot = new ShellSnapshot(explorerPid, taskbarWindow, CollectVisibleThumbnailWindows(explorerPid),
                    TaskbarAdapter.GetAutoHide() && !IsTaskbarRevealed(taskbarWindow));
                var currentButton = button.Current;
                if (currentButton.ProcessId != explorerPid || !currentButton.IsEnabled
                    || currentButton.AutomationId != candidate.AutomationId || currentButton.ClassName != candidate.ClassName
                    || currentButton.Name != candidate.Name
                    || (candidate.ControlsTargetWindow && !ControlsWindow(button, targetHandle)))
                {
                    continue;
                }

                _ = DockNativeMethods.AllowSetForegroundWindow(explorerPid);
                return stage.TryAct(() =>
                {
                    captureShell(snapshot);
                    action();
                }) ? matched : null;
            }
            catch (Exception exception) when (IsRecoverableUiaException(exception))
            {
                Debug.WriteLine($"读取任务栏按钮失败：{exception.Message}");
            }
        }

        return null;
    }

    private static bool CanExpandButton(AutomationElement element) =>
        element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern)
        && pattern is ExpandCollapsePattern expandable
        && expandable.Current.ExpandCollapseState != ExpandCollapseState.LeafNode;

    private static bool ControlsWindow(AutomationElement element, nint target)
    {
        try
        {
            return element.GetCurrentPropertyValue(AutomationElementIdentifiers.ControllerForProperty, ignoreDefaultValue: true)
                is AutomationElement[] controlled && controlled.Length == 1 && controlled[0].Current.NativeWindowHandle == target;
        }
        catch (Exception exception) when (IsRecoverableUiaException(exception))
        {
            return false;
        }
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

    private static HashSet<nint> CollectVisibleThumbnailWindows(uint explorerPid)
    {
        var windows = new HashSet<nint>();
        DockNativeMethods.EnumWindows((window, _) =>
        {
            if (IsVisibleThumbnailWindow(window, explorerPid))
            {
                windows.Add(window);
            }
            return true;
        }, 0);
        return windows;
    }

    private static bool IsVisibleThumbnailWindow(nint window, uint explorerPid)
    {
        if (!DockNativeMethods.IsWindowVisible(window) || NativeMethods.IsWindowCloaked(window)
            || ClassNameOf(window) is not ("TaskListThumbnailWnd" or "XamlExplorerHostIslandWindow"))
        {
            return false;
        }

        DockNativeMethods.GetWindowThreadProcessId(window, out var pid);
        return pid == explorerPid;
    }

    private static bool IsTaskbarThumbnailHost(nint window, ShellSnapshot shell) =>
        ClassNameOf(window) == "TaskListThumbnailWnd"
        || WindowActivationRules.IsWindowOrOwnedPopup(shell.Taskbar, window,
            static candidate => NativeMethods.GetWindow(candidate, NativeMethods.GwOwner));

    private static HashSet<nint> CollectNewThumbnailHosts(ShellSnapshot shell)
    {
        var windows = CollectVisibleThumbnailWindows(shell.ExplorerPid);
        windows.ExceptWith(shell.VisibleThumbnails);
        return windows;
    }

    private static bool TryInvokeThumbnailItem(ShellSnapshot shell, string windowTitle, UiaStage stage)
    {
        var itemCondition = new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));

        while (stage.IsOpen)
        {
            var hosts = CollectNewThumbnailHosts(shell);
            var candidates = new List<TaskbarThumbnailCandidate>();
            var liveElements = new List<(nint Host, AutomationElement Element)>();
            try
            {
                foreach (var host in hosts)
                {
                    if (!stage.IsOpen)
                    {
                        return false;
                    }

                    var root = AutomationElement.FromHandle(host);
                    var elements = root.FindAll(TreeScope.Descendants, itemCondition);
                    var count = Math.Min(elements.Count, MaxThumbnailItems);
                    var identifiedHost = IsTaskbarThumbnailHost(host, shell);
                    for (var i = 0; i < count; i++)
                    {
                        var element = elements[i];
                        var current = element.Current;
                        if (current.ProcessId != shell.ExplorerPid || current.Name != windowTitle
                            || (!identifiedHost && current.ClassName != "TaskListThumbnail"))
                        {
                            continue;
                        }

                        var canInvoke = element.TryGetCurrentPattern(InvokePattern.Pattern, out _);
                        var canSelect = element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _);
                        candidates.Add(new TaskbarThumbnailCandidate(
                            liveElements.Count,
                            current.AutomationId ?? string.Empty,
                            current.ClassName ?? string.Empty,
                            current.Name,
                            current.IsEnabled,
                            canInvoke,
                            canSelect,
                            IsListItem: identifiedHost && current.ControlType == ControlType.ListItem));
                        liveElements.Add((host, element));
                    }
                }

                var matched = TaskbarButtonMatchRules.SelectThumbnailItem(candidates, windowTitle);
                if (matched is not null)
                {
                    var (host, targetElement) = liveElements[matched.Index];
                    Action? action = null;
                    if (targetElement.TryGetCurrentPattern(InvokePattern.Pattern, out var invokeObj)
                        && invokeObj is InvokePattern invoke)
                    {
                        action = invoke.Invoke;
                    }
                    else if (targetElement.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selectObj)
                        && selectObj is SelectionItemPattern select)
                    {
                        action = select.Select;
                    }

                    var current = targetElement.Current;
                    var identifiedHost = IsTaskbarThumbnailHost(host, shell);
                    if (action is not null && current.IsEnabled && current.ProcessId == shell.ExplorerPid
                        && current.Name == matched.Name && current.ClassName == matched.ClassName
                        && current.AutomationId == matched.AutomationId
                        && (identifiedHost && current.ControlType == ControlType.ListItem) == matched.IsListItem
                        && IsVisibleThumbnailWindow(host, shell.ExplorerPid)
                        && hosts.SetEquals(CollectNewThumbnailHosts(shell)))
                    {
                        _ = DockNativeMethods.AllowSetForegroundWindow(shell.ExplorerPid);
                        return stage.TryAct(action);
                    }
                }
            }
            catch (Exception exception) when (IsRecoverableUiaException(exception))
            {
                Debug.WriteLine($"读取任务栏缩略图失败：{exception.Message}");
            }

            Thread.Sleep(PollDelayMs);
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
        return buffer.ToString();
    }

    private static bool IsRecoverableUiaException(Exception exception) => exception is
        ElementNotAvailableException
        or ElementNotEnabledException
        or InvalidOperationException
        or COMException
        or ArgumentException;
}
