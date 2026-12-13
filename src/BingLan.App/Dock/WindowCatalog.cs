using System.Runtime.InteropServices;
using System.Text;
using BingLan.App.Interop;
using BingLan.Core.Dock;

namespace BingLan.App.Dock;

internal sealed class WindowCatalog
{
    private const int ErrorInsufficientBuffer = 122;
    private const long NullAumidRetryMs = 5000;
    private static readonly object RunningProcessCacheGate = new();
    private static readonly Dictionary<uint, (long CreationTime, RunningAppProcess? Identity)> RunningProcessCache = [];
    private static readonly HashSet<uint> SeenRunningPids = [];
    private static uint[] _runningPidBuffer = new uint[1024];
    private static RunningAppProcess[]? _lastRunningProcesses;
    private readonly object _cacheGate = new();
    private readonly Dictionary<uint, (long CreationTime, ProcessIdentity Identity)> _processCache = [];
    private readonly Dictionary<nint, (uint ProcessId, string? AppUserModelId, long CheckedTick)> _windowAumidCache = [];
    private volatile RecentWeChatProcess? _recentWeChat;
    internal RecentWeChatProcess? RecentWeChat => _recentWeChat;

    internal IReadOnlyList<TrackedWindow> Capture(bool includeMonitors = false)
    {
        var windows = new List<TrackedWindow>();
        var foreground = DockNativeMethods.GetForegroundWindow();
        var foregroundRootOwner = GetRootOwnerOrSelf(foreground);
        var shell = DockNativeMethods.GetShellWindow();
        var identities = new Dictionary<uint, ProcessIdentity>();
        var seenWindows = new HashSet<nint>();

        lock (_cacheGate)
        {
            var eligibleCandidates = new List<(nint Window, bool AppWindow, nint RootOwner)>();
            var eligibleByRootOwner = new Dictionary<nint, List<nint>>();
            NativeMethods.EnumWindows((window, _) =>
            {
                if (!IsEligibleTopLevelCandidate(window, shell, out var appWindow))
                {
                    return true;
                }

                var rootOwner = appWindow ? 0 : DockNativeMethods.GetAncestor(window, DockNativeMethods.GaRootOwner);
                eligibleCandidates.Add((window, appWindow, rootOwner));
                if (!appWindow && rootOwner != 0)
                {
                    if (!eligibleByRootOwner.TryGetValue(rootOwner, out var list))
                    {
                        list = [];
                        eligibleByRootOwner.Add(rootOwner, list);
                    }
                    list.Add(window);
                }
                return true;
            }, 0);

            var eligibleSet = new HashSet<nint>(eligibleCandidates.Select(entry => entry.Window));
            var representativeCache = new Dictionary<nint, nint>();
            foreach (var (window, appWindow, rootOwner) in eligibleCandidates)
            {
                if (!appWindow && rootOwner != 0)
                {
                    if (!representativeCache.TryGetValue(rootOwner, out var representative))
                    {
                        eligibleByRootOwner.TryGetValue(rootOwner, out var sameRootCandidates);
                        representative = WindowActivationRules.ResolveRepresentativeWindow(
                            rootOwner,
                            DockNativeMethods.GetLastActivePopup,
                            candidate => eligibleSet.Contains(candidate),
                            sameRootCandidates);
                        representativeCache.Add(rootOwner, representative);
                    }
                    if (window != representative)
                    {
                        continue;
                    }
                }

                // The app's own cards, dock and guides are tool windows and already left out;
                // its settings window is an ordinary window and shows like any other app.
                NativeMethods.GetWindowThreadProcessId(window, out var processId);
                if (processId == 0)
                {
                    continue;
                }

                seenWindows.Add(window);
                if (!identities.TryGetValue(processId, out var identity))
                {
                    identity = ResolveCachedProcessIdentity(processId);
                    identities.Add(processId, identity);
                }

                // Closing to the tray removes the window from the next capture. Keep only
                // the foreground process identity, independent of the recent-windows button.
                if (window == foreground && !NativeMethods.IsIconic(window)
                    && TrayAppRevealRules.IsWeChatExecutable(identity.ExecutablePath)
                    && foreground == DockNativeMethods.GetForegroundWindow())
                {
                    _recentWeChat = _processCache.TryGetValue(processId, out var live)
                        ? new RecentWeChatProcess(processId, live.CreationTime)
                        : null;
                }
                var windowAumid = ResolveCachedWindowAppUserModelId(window, processId, identity.ExecutablePath);
                windows.Add(new TrackedWindow(
                    window,
                    processId,
                    GetTitle(window),
                    windowAumid ?? identity.AppUserModelId,
                    identity.ExecutablePath,
                    window == foreground
                        || GetRootOwnerOrSelf(window) == foregroundRootOwner,
                    NativeMethods.IsIconic(window))
                {
                    // MonitorFromWindow uses the pre-minimize rectangle for minimized windows.
                    MonitorHandle = includeMonitors
                        ? DockNativeMethods.MonitorFromWindow(window, DockNativeMethods.MonitorDefaultToNearest)
                        : 0
                });
            }

            if (_windowAumidCache.Count > seenWindows.Count)
            {
                foreach (var staleWindow in _windowAumidCache.Keys.Where(handle => !seenWindows.Contains(handle)).ToArray())
                {
                    _windowAumidCache.Remove(staleWindow);
                }
            }

            if (_processCache.Count > identities.Count)
            {
                foreach (var stalePid in _processCache.Keys.Where(pid => !identities.ContainsKey(pid)).ToArray())
                {
                    _processCache.Remove(stalePid);
                }
            }
        }

        return windows;
    }

    private ProcessIdentity ResolveCachedProcessIdentity(uint processId)
    {
        var process = DockNativeMethods.OpenProcess(
            DockNativeMethods.ProcessQueryLimitedInformation,
            false,
            processId);
        if (process == 0)
        {
            _processCache.Remove(processId);
            return new ProcessIdentity(null, null);
        }

        try
        {
            var hasCreationTime = DockNativeMethods.GetProcessTimes(
                process, out var creationTime, out _, out _, out _);
            if (hasCreationTime
                && _processCache.TryGetValue(processId, out var cached)
                && cached.CreationTime == creationTime)
            {
                return cached.Identity;
            }

            var identity = new ProcessIdentity(
                TryGetAppUserModelId(process),
                TryGetExecutablePath(process));
            if (hasCreationTime)
            {
                _processCache[processId] = (creationTime, identity);
            }
            return identity;
        }
        finally
        {
            DockNativeMethods.CloseHandle(process);
        }
    }

    private string? ResolveCachedWindowAppUserModelId(nint window, uint processId, string? executablePath)
    {
        var nowTick = Environment.TickCount64;
        if (_windowAumidCache.TryGetValue(window, out var cached)
            && cached.ProcessId == processId
            && (cached.AppUserModelId is not null
                || (!DockAppResolver.IsFrameHost(executablePath) && nowTick - cached.CheckedTick < NullAumidRetryMs)))
        {
            return cached.AppUserModelId;
        }

        var resolved = TryGetWindowAppUserModelId(window);
        if (resolved is not null || !DockAppResolver.IsFrameHost(executablePath))
        {
            _windowAumidCache[window] = (processId, resolved, nowTick);
        }
        return resolved;
    }

    private static nint GetRootOwnerOrSelf(nint window)
    {
        if (window == 0)
        {
            return 0;
        }

        var rootOwner = DockNativeMethods.GetAncestor(window, DockNativeMethods.GaRootOwner);
        return rootOwner != 0 ? rootOwner : window;
    }

    internal static bool ShouldInclude(nint window, nint shell)
    {
        if (!IsEligibleTopLevelCandidate(window, shell, out var appWindow))
        {
            return false;
        }

        if (appWindow)
        {
            return true;
        }

        var rootOwner = DockNativeMethods.GetAncestor(window, DockNativeMethods.GaRootOwner);
        if (rootOwner == 0)
        {
            return true;
        }

        var representative = WindowActivationRules.ResolveRepresentativeWindow(
            rootOwner,
            DockNativeMethods.GetLastActivePopup,
            candidate => candidate == window || IsEligibleTopLevelCandidate(candidate, shell, out _));

        return window == representative;
    }

    private static bool IsEligibleTopLevelCandidate(nint window, nint shell, out bool appWindow)
    {
        appWindow = false;
        if (window == 0
            || window == shell
            || !NativeMethods.IsWindowVisible(window))
        {
            return false;
        }

        var extendedStyle = (long)NativeMethods.GetWindowLongPtr(window, NativeMethods.GwlExStyle);
        appWindow = (extendedStyle & NativeMethods.WsExAppWindow) != 0;
        var isToolWindow = (extendedStyle & NativeMethods.WsExToolWindow) != 0;
        var isNoActivate = (extendedStyle & DockNativeMethods.WsExNoActivate) != 0;
        var isCloaked = DockNativeMethods.DwmGetWindowAttribute(
                window,
                DockNativeMethods.DwmwaCloaked,
                out int cloaked,
                sizeof(int)) == 0
            && cloaked != 0;
        var isMinimized = NativeMethods.IsIconic(window);
        var isLayeredClickThrough = (extendedStyle & NativeMethods.WsExLayered) != 0
            && (extendedStyle & NativeMethods.WsExTransparent) != 0;
        var isDisabled = !DockNativeMethods.IsWindowEnabled(window);
        var width = 100;
        var height = 100;
        var hasTitle = true;
        if (!appWindow && !isMinimized && !isToolWindow && !isNoActivate && !isCloaked)
        {
            if (DockNativeMethods.GetWindowRect(window, out var rect))
            {
                width = rect.Right - rect.Left;
                height = rect.Bottom - rect.Top;
            }
            else
            {
                width = 0;
                height = 0;
            }

            if (isDisabled)
            {
                hasTitle = DockNativeMethods.GetWindowTextLengthW(window) > 0;
            }
        }

        return WindowActivationRules.ShouldIncludeTopLevelWindow(
            appWindow,
            isToolWindow,
            isNoActivate,
            isCloaked,
            isMinimized,
            isLayeredClickThrough,
            isDisabled,
            hasTitle,
            width,
            height);
    }

    private static string GetTitle(nint window)
    {
        var length = DockNativeMethods.GetWindowTextLengthW(window);
        if (length <= 0)
        {
            return string.Empty;
        }

        var title = new StringBuilder(length + 1);
        DockNativeMethods.GetWindowTextW(window, title, title.Capacity);
        return title.ToString().Trim();
    }

    // Packaged apps hosted by ApplicationFrameHost and browser web apps publish their
    // identity on the window rather than on the process that owns it.
    private static string? TryGetWindowAppUserModelId(nint window)
    {
        DockNativeMethods.IPropertyStore? store = null;
        try
        {
            if (DockNativeMethods.SHGetPropertyStoreForWindow(
                    window,
                    DockNativeMethods.PropertyStoreId,
                    out store) != 0)
            {
                return null;
            }

            if (store.GetValue(DockNativeMethods.AppUserModelIdKey, out var value) != 0)
            {
                return null;
            }

            try
            {
                return value.ValueType == DockNativeMethods.VtLpwstr && value.Value != 0
                    ? NullIfBlank(Marshal.PtrToStringUni(value.Value))
                    : null;
            }
            finally
            {
                DockNativeMethods.PropVariantClear(ref value);
            }
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (store is not null)
            {
                Marshal.ReleaseComObject(store);
            }
        }
    }

    internal static string? ExecutablePathOf(uint processId) => ExecutablePathOf(processId, null);

    // A smart-hidden Dock defers window captures, but still receives shell activations.
    internal static string? ExecutablePathOf(uint processId, WindowCatalog? activatedIn)
    {
        var process = DockNativeMethods.OpenProcess(
            DockNativeMethods.ProcessQueryLimitedInformation,
            false,
            processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            var path = TryGetExecutablePath(process);
            if (activatedIn is not null && TrayAppRevealRules.IsWeChatExecutable(path))
            {
                activatedIn._recentWeChat = DockNativeMethods.GetProcessTimes(
                    process, out var creationTime, out _, out _, out _)
                    ? new RecentWeChatProcess(processId, creationTime)
                    : null;
            }
            return path;
        }
        finally
        {
            DockNativeMethods.CloseHandle(process);
        }
    }

    internal static IReadOnlyList<RunningAppProcess> CaptureRunningProcesses()
    {
        var currentPid = (uint)Environment.ProcessId;
        if (!DockNativeMethods.ProcessIdToSessionId(currentPid, out var currentSession))
        {
            return [];
        }

        lock (RunningProcessCacheGate)
        {
            // Only PIDs are needed here. Materializing Process objects also captures thread
            // metadata for the entire machine on each refresh.
            uint bytes;
            while (true)
            {
                var capacity = checked((uint)_runningPidBuffer.Length * sizeof(uint));
                if (!DockNativeMethods.K32EnumProcesses(_runningPidBuffer, capacity, out bytes))
                {
                    return [];
                }
                if (bytes < capacity) break;
                _runningPidBuffer = new uint[checked(_runningPidBuffer.Length * 2)];
            }

            SeenRunningPids.Clear();
            var topologyChanged = _lastRunningProcesses is null;
            StringBuilder? pathBuffer = null;
            List<RunningAppProcess>? uncachedIdentities = null;
            var count = (int)(bytes / sizeof(uint));
            for (var index = 0; index < count; index++)
            {
                var pid = _runningPidBuffer[index];
                if (pid == 0 || pid == currentPid) continue;
                // Filter out Session 0 and other sessions before opening a process handle.
                if (!DockNativeMethods.ProcessIdToSessionId(pid, out var session) || session != currentSession)
                {
                    continue;
                }

                var handle = DockNativeMethods.OpenProcess(DockNativeMethods.ProcessQueryLimitedInformation, false, pid);
                if (handle == 0) continue;
                try
                {
                    var hasCreationTime = DockNativeMethods.GetProcessTimes(
                        handle, out var creationTime, out _, out _, out _);
                    if (hasCreationTime
                        && RunningProcessCache.TryGetValue(pid, out var cached)
                        && cached.CreationTime == creationTime)
                    {
                        SeenRunningPids.Add(pid);
                        continue;
                    }

                    pathBuffer ??= new StringBuilder(512);
                    var path = TryGetExecutablePath(handle, pathBuffer);
                    var appId = TryGetAppUserModelId(handle);
                    RunningAppProcess? identity = path is not null || appId is not null
                        ? new RunningAppProcess(path, appId)
                        : null;
                    // Only a process with a known creation time and a readable identity is cached;
                    // anything else is read again on the next scan and still counted this time.
                    if (hasCreationTime && identity is not null)
                    {
                        RunningProcessCache[pid] = (creationTime, identity);
                        SeenRunningPids.Add(pid);
                        topologyChanged = true;
                    }
                    else
                    {
                        topologyChanged |= RunningProcessCache.Remove(pid);
                        if (identity is not null)
                        {
                            (uncachedIdentities ??= []).Add(identity.Value);
                            topologyChanged = true;
                        }
                    }
                }
                finally
                {
                    DockNativeMethods.CloseHandle(handle);
                }
            }

            if (RunningProcessCache.Count > SeenRunningPids.Count)
            {
                List<uint>? stale = null;
                foreach (var pid in RunningProcessCache.Keys)
                {
                    if (!SeenRunningPids.Contains(pid))
                    {
                        (stale ??= []).Add(pid);
                    }
                }
                if (stale is not null)
                {
                    foreach (var pid in stale)
                    {
                        RunningProcessCache.Remove(pid);
                    }
                    topologyChanged = true;
                }
            }

            if (!topologyChanged && _lastRunningProcesses is not null)
            {
                return _lastRunningProcesses;
            }

            var identities = uncachedIdentities is null
                ? new HashSet<RunningAppProcess>()
                : new HashSet<RunningAppProcess>(uncachedIdentities);
            foreach (var entry in RunningProcessCache.Values)
            {
                if (entry.Identity is { } identity)
                {
                    identities.Add(identity);
                }
            }
            _lastRunningProcesses = identities.ToArray();
            return _lastRunningProcesses;
        }
    }

    internal static string? AppUserModelIdOf(uint processId)
    {
        var process = DockNativeMethods.OpenProcess(
            DockNativeMethods.ProcessQueryLimitedInformation,
            false,
            processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            return TryGetAppUserModelId(process);
        }
        finally
        {
            DockNativeMethods.CloseHandle(process);
        }
    }

    internal static string? TryGetExecutablePath(nint process) => TryGetExecutablePath(process, new StringBuilder(512));

    private static string? TryGetExecutablePath(nint process, StringBuilder buffer)
    {
        buffer.Clear();
        var size = (uint)buffer.Capacity;
        if (DockNativeMethods.QueryFullProcessImageNameW(process, 0, buffer, ref size))
        {
            return buffer.ToString();
        }
        if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer)
        {
            return null;
        }
        buffer.EnsureCapacity(32768);
        size = (uint)buffer.Capacity;
        return DockNativeMethods.QueryFullProcessImageNameW(process, 0, buffer, ref size)
            ? buffer.ToString()
            : null;
    }

    internal static string? TryGetAppUserModelId(nint process)
    {
        uint length = 0;
        var result = DockNativeMethods.GetApplicationUserModelId(process, ref length, null);
        if (result != ErrorInsufficientBuffer || length == 0)
        {
            return null;
        }

        var buffer = new StringBuilder((int)length);
        result = DockNativeMethods.GetApplicationUserModelId(process, ref length, buffer);
        return result == 0 ? NullIfBlank(buffer.ToString()) : null;
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record ProcessIdentity(string? AppUserModelId, string? ExecutablePath);
}
