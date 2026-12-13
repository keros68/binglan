using System.Text;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Dock;

namespace BingLan.App.Windows;

public partial class IceBlueDockWindow
{
    private void RefreshAttentionBadges()
    {
        _lastSignature = string.Empty;
        RefreshWindows();
    }

    private bool IsAttentionOnDockMonitor(nint window, IReadOnlyList<DockItem> items)
    {
        if (WindowMonitor == 0) return true;
        if (NativeMethods.IsWindowVisible(window)) return IsOnDockMonitor(window);
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        return AttentionFlashRules.HasLocalMessageTarget(items, processId);
    }

    private bool MarkFlashed(nint window)
    {
        if (window == 0 || !DockNativeMethods.IsWindow(window) || !IsAttentionOnDockMonitor(window, _items))
        {
            return false;
        }

        // Apps like chat clients flash through hidden message windows; remembering the
        // process lets the mark survive on the app's visible windows in the dock, and a
        // count published in the flashed title ("微信(3)") becomes the badge number.
        NativeMethods.GetWindowThreadProcessId(window, out var rawProcessId);
        var executablePath = rawProcessId != 0 ? WindowCatalog.ExecutablePathOf(rawProcessId) : null;
        var className = new StringBuilder(64);
        DockNativeMethods.GetClassNameW(window, className, className.Capacity);
        var foreground = DockNativeMethods.GetForegroundWindow();
        var foregroundMinimized = foreground != 0 && NativeMethods.IsIconic(foreground);
        if (!AttentionFlashRules.ShouldRecordFlash(
                window,
                isLiveWindow: true,
                rawProcessId,
                (uint)Environment.ProcessId,
                executablePath,
                className.ToString(),
                foreground,
                EffectiveAttentionProcessId(foreground),
                foregroundMinimized,
                NativeMethods.IsWindowVisible(window)))
        {
            return false;
        }

        // A chat app keeps flashing while it is marked, and the mark then does not change;
        // each accepted flash still asks for a bounce (the per-app interval limits it).
        _bounceRequested = true;
        var title = new StringBuilder(256);
        DockNativeMethods.GetWindowTextW(window, title, title.Capacity);
        var processId = AttentionFlashRules.EffectiveProcessId(rawProcessId, executablePath);
        var isNewProfileHelper = processId != 0 && TrayAppRevealRules.IsWeChatProfileHelper(executablePath)
            && !_attention.MarkedWindows.Contains(window);
        var changed = _attention.Flashed(
            window,
            processId,
            UnreadBadgeRules.ParseCount(title.ToString()),
            executablePath);
        if (isNewProfileHelper)
        {
            _ = ResolveProfileHelperAttentionAsync(window, processId);
        }
        return changed;
    }

    private async Task ResolveProfileHelperAttentionAsync(nint window, uint processId)
    {
        var (_, rootExecutable) = await Task.Run(() => WindowCommandService.ResolveInstanceInfo(processId));
        if (!_closing && rootExecutable is not null && TrayAppRevealRules.IsWeChatExecutable(rootExecutable)
            && _attention.UpdateExecutablePath(window, processId, rootExecutable))
        {
            RefreshAttentionBadges();
        }
    }

    private bool ClearActivatedAttention(nint window)
    {
        var active = window != 0 ? window : DockNativeMethods.GetForegroundWindow();
        if (active == 0)
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(active, out var rawProcessId);
        var executablePath = rawProcessId == 0 ? null
            : active == DockNativeMethods.GetForegroundWindow() && !NativeMethods.IsIconic(active)
                ? _runtime.ObserveActivation(rawProcessId)
                : WindowCatalog.ExecutablePathOf(rawProcessId);
        var effectivePid = rawProcessId != 0
            ? AttentionFlashRules.EffectiveProcessId(rawProcessId, executablePath)
            : 0;
        var removed = _attention.Cleared(active, effectivePid);

        // If a multi-process app (such as WeChat 4.x) flashed via a child helper process,
        // resolve the instance tree off the UI thread and clear only that instance's helper mark
        // without blocking WndProc or clearing a separate dual-opened instance.
        if (_attention.Count > 0
            && effectivePid != 0
            && _attention.HasMarkedExecutableMatching(executablePath))
        {
            var activeHandle = active;
            var activePid = effectivePid;
            var activeExe = executablePath;
            _ = Task.Run(() => WindowCommandService.ResolveInstanceProcessIds(activePid, activeExe))
                .ContinueWith(
                    task =>
                    {
                        if (!task.IsCompletedSuccessfully || _closing)
                        {
                            return;
                        }

                        var instancePids = task.Result;
                        if (instancePids.Count == 0)
                        {
                            return;
                        }

                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            if (_closing || _attention.Count == 0)
                            {
                                return;
                            }

                            if (_attention.Cleared(activeHandle, instancePids))
                            {
                                RefreshAttentionBadges();
                            }
                        });
                    },
                    TaskScheduler.Default);
        }

        return removed;
    }

    private static uint EffectiveAttentionProcessId(nint window)
    {
        if (window == 0)
        {
            return 0;
        }
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        return processId == 0
            ? 0
            : AttentionFlashRules.EffectiveProcessId(processId, WindowCatalog.ExecutablePathOf(processId));
    }
}
