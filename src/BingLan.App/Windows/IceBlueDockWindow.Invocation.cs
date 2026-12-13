using System.Windows;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Tray;
using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class IceBlueDockWindow
{
    private async void Invoke(DockItem item) => await InvokeCoreAsync(item, anchor: null);

    private async void InvokeFromButton(DockItem item, UIElement anchor) => await InvokeCoreAsync(item, anchor);

    private async Task InvokeCoreAsync(DockItem item, UIElement? anchor)
    {
        // A move can finish between the last capture and the debounced row refresh.
        if (WindowMonitor != 0 && item.Group is { } group
            && group.Windows.Any(window => DockNativeMethods.IsWindow(window.Handle) && !IsOnDockMonitor(window.Handle)))
        {
            RefreshWindows();
            return;
        }
        var launchTarget = item.LaunchTarget;
        // A rapid second click on the same tray-resident app while its wake/confirm loop is still
        // in flight must not cancel the in-flight BeginInvocation() and swallow both clicks.
        if (TrayAppRevealRules.ShouldIgnoreRapidRepeatClick(
                _revealPending,
                _revealPendingItemKey,
                _revealPendingKey,
                item.Key,
                launchTarget?.ExecutablePath))
        {
            return;
        }
        var (generation, cancellationToken) = BeginInvocation();
        CloseActionHint();
        var displayName = DisplayNameOf(item);
        var attentionEntries = _attention.EntriesFor(item);
        var discardedExpiredAttention = false;
        foreach (var entry in attentionEntries)
        {
            if (!IsAttentionWindowAlive(entry) || !IsAttentionOnDockMonitor(entry.Window, _items))
            {
                discardedExpiredAttention |= _attention.Discard(entry);
            }
        }
        if (discardedExpiredAttention)
        {
            RefreshAttentionBadges();
            attentionEntries = _attention.EntriesFor(item);
        }
        if (attentionEntries.Count > 0)
        {
            var latest = attentionEntries[0];
            bool MatchesAttentionWindow(TrackedWindow window) => window.Handle == latest.Window
                && (latest.ProcessId == 0 || window.ProcessId == latest.ProcessId);
            HashSet<uint> latestInstancePids;
            if (latest.ProcessId != 0
                && (item.Group is null
                    || item.Group.Windows.Count > 1
                    || !item.Group.Windows.Any(w => MatchesAttentionWindow(w) || w.ProcessId == latest.ProcessId)))
            {
                latestInstancePids = await Task.Run(() =>
                    WindowCommandService.ResolveInstanceProcessIds(latest.ProcessId, latest.ExecutablePath));
                if (!IsInvocationCurrent(generation))
                {
                    return;
                }
            }
            else
            {
                latestInstancePids = latest.ProcessId != 0
                    ? new HashSet<uint> { latest.ProcessId }
                    : [];
            }

            var instanceWindows = item.Group?.Windows.Where(window => IsOnDockMonitor(window.Handle)
                && (MatchesAttentionWindow(window)
                    || (window.ProcessId != 0 && latestInstancePids.Contains(window.ProcessId))))
                .ToArray() ?? [];
            if (instanceWindows.Length > 0)
            {
                var exactWindow = instanceWindows.Any(MatchesAttentionWindow) ? latest.Window : 0;
                var result = await WindowCommandService.FocusAttentionAsync(
                    instanceWindows,
                    exactWindow,
                    displayName,
                    cancellationToken,
                    elevatedHelper: ElevatedHelper,
                    allowElevatedWindowControl: _state.AllowElevatedWindowControl);
                if (!IsInvocationCurrent(generation))
                {
                    return;
                }
                if (!result.NoLiveWindows)
                {
                    ReportWithAnchor(result, anchor);
                    return;
                }
                RefreshWindows();
            }

            // A message whose target has disappeared must not activate an instance on another screen.
            if (WindowMonitor != 0) return;
            var targetPin = launchTarget ?? CreateTransientRevealPin(item, latest.ExecutablePath, displayName);
            if (targetPin is not null)
            {
                await RevealOrLaunchWithAttentionAsync(item.Key, targetPin, latest, latestInstancePids, anchor, generation, cancellationToken);
            }
            else
            {
                if (!IsAttentionWindowAlive(latest) && _attention.Discard(latest))
                {
                    RefreshAttentionBadges();
                }
                ReportWithAnchor(new WindowCommandResult(false, $"未找到 {displayName} 提醒对应的窗口"), anchor);
            }
            return;
        }

        if (item.Group is not null)
        {
            var result = await WindowCommandService.ToggleAsync(
                item.Group,
                _toggleCooldown,
                displayName,
                preferredMinimizedHandle: ResolvePreferredMinimizedHandle(item.Group),
                cancellationToken: cancellationToken,
                elevatedHelper: ElevatedHelper,
                allowElevatedWindowControl: _state.AllowElevatedWindowControl);
            if (!IsInvocationCurrent(generation))
            {
                return;
            }
            if (!result.NoLiveWindows)
            {
                ReportWithAnchor(result, anchor);
                return;
            }

            // If the app recreated its window handle right before the click, force a fresh
            // capture once before giving up or falling back to launch.
            var refreshedGroup = CanMatchRefreshedGroup(item)
                ? await FindRefreshedGroupAsync(item)
                : null;
            if (!IsInvocationCurrent(generation))
            {
                return;
            }
            if (refreshedGroup is not null)
            {
                var retryResult = await WindowCommandService.ToggleAsync(
                    refreshedGroup,
                    _toggleCooldown,
                    displayName,
                    preferredMinimizedHandle: ResolvePreferredMinimizedHandle(refreshedGroup),
                    cancellationToken: cancellationToken,
                    elevatedHelper: ElevatedHelper,
                    allowElevatedWindowControl: _state.AllowElevatedWindowControl);
                RefreshWindows();
                if (!IsInvocationCurrent(generation))
                {
                    return;
                }
                if (!retryResult.NoLiveWindows)
                {
                    ReportWithAnchor(retryResult, anchor);
                    return;
                }
            }
            else
            {
                RefreshWindows();
            }
            // A stale running item must not fall through to the shared launcher on another screen.
            if (WindowMonitor != 0) return;
        }

        if (discardedExpiredAttention)
        {
            ReportWithAnchor(new WindowCommandResult(false, $"未找到 {displayName} 提醒对应的窗口"), anchor);
            return;
        }
        if (launchTarget is null)
        {
            return;
        }

        if (IsCurrentAppLaunchTarget(launchTarget))
        {
            OpenAppSettingsFromDock();
            return;
        }

        // A second click while the same invocation is still raising a tray app is ignored;
        // a newer generation supersedes any previous cancelled wake cleanly.
        if (_revealPending && _revealPendingGeneration == generation)
        {
            return;
        }

        _revealPending = true;
        _revealPendingGeneration = generation;
        _revealPendingItemKey = item.Key;
        _revealPendingKey = launchTarget.ExecutablePath;
        NoteDockLaunch(launchTarget);
        try
        {
            var revealResult = await WindowCommandService.RevealOrLaunchAsync(
                launchTarget,
                launchCooldown: _launchCooldown,
                cancellationToken: cancellationToken,
                recentWeChat: _runtime.RecentWeChat);
            if (!IsInvocationCurrent(generation)
                || await TryShowWeChatChoicesAsync(revealResult, anchor, generation, cancellationToken))
            {
                return;
            }
            if (!revealResult.Succeeded && revealResult.OpenTrayRecommended
                && revealResult.DirectTrayProcessIds is { Count: > 0 } directTrayPids)
            {
                var targetExe = System.IO.Path.GetFileName(launchTarget.ExecutablePath) ?? "app";
                var monitorHandle = _appBar?.Monitor?.MonitorHandle ?? 0;
                if ((TryOpenTrayWithAttention?.Invoke(monitorHandle, directTrayPids)
                        ?? TryOpenTrayForApplication?.Invoke(monitorHandle)) == true)
                {
                    Services.RuntimeDiagnostics.Record(
                        "Dock.Wake",
                        $"target={targetExe} path=OpenTrayPanel pids={directTrayPids.Count}");
                    return;
                }
            }
            else if (!revealResult.Succeeded)
            {
                var targetExe = System.IO.Path.GetFileName(launchTarget.ExecutablePath) ?? "app";
                Services.RuntimeDiagnostics.Record(
                    "Dock.Wake",
                    $"target={targetExe} path=RevealOrLaunch result=failed openTray={revealResult.OpenTrayRecommended} elevation={revealResult.BlockedByElevation}");
            }
            if (!IsInvocationCurrent(generation))
            {
                return;
            }
            ReportCommandResultWithAnchor(revealResult, anchor);
        }
        finally
        {
            if (_revealPendingGeneration == generation)
            {
                _revealPending = false;
                _revealPendingItemKey = null;
                _revealPendingKey = null;
            }
        }
    }

    private async Task<bool> TryShowWeChatChoicesAsync(
        WindowCommandResult result, UIElement? anchor, int generation, CancellationToken token)
    {
        if (result.WeChatTray is not { } request || !TopBarWindow.CanShowTrayPanel) return false;
        TrayPanelEntry[] icons;
        try
        {
            icons = await request.ReadButtonsAsync(token);
        }
        catch (OperationCanceledException) { return true; }
        if (!IsInvocationCurrent(generation)) return true;

        if (icons.Length == 0 || icons.Length < TrayAppRevealRules.CountRootInstances(request.Hierarchy))
        {
            // A newly started Explorer may not have populated the hidden icons yet.
            // The Dock's tray panel can request them even when the top bar is off.
            if (anchor is System.Windows.Controls.Button { IsLoaded: true } button
                && ControlCenterServices is { } services && _appBar?.Monitor is not null)
            {
                OpenTraySurface(button, services);
                return _trayPanel is { IsVisible: true };
            }
            return false;
        }

        _windowPreview.Close();
        var menu = anchor is { IsVisible: true }
            ? CreateMenu(anchor, InwardMenuPlacement(CurrentEdge))
            : CreateMenu();
        for (var i = 0; i < icons.Length; i++)
        {
            var icon = icons[i];
            var location = icon.Source == "taskbar" ? "任务栏" : "隐藏图标";
            menu.AddItem($"微信 {i + 1}（{location}）",
                () => _ = OpenWeChatChoiceAsync(request, icon, anchor));
        }
        menu.IsOpen = true;
        return true;
    }

    private async Task OpenWeChatChoiceAsync(WeChatTrayRequest request, TrayPanelEntry icon, UIElement? anchor)
    {
        if (_closing) return;
        var (generation, token) = BeginInvocation();
        var pids = icon.OwnerProcessId != 0
            ? TrayAppRevealRules.InstanceProcessIdsFor(request.Hierarchy, icon.OwnerProcessId)
            : request.Hierarchy.Where(entry => entry.IsIdentityVerified).Select(entry => entry.ProcessId).ToHashSet();
        var woke = await TrayReader.TryInvokeUniqueByProcessIdsAsync(pids, token,
            weChat: request with { Selection = icon });
        if (IsInvocationCurrent(generation) && !woke)
            ReportCommandResultWithAnchor(WindowCommandResult.TrayRevealFailed("微信"), anchor);
    }

    private (int Generation, CancellationToken Token) BeginInvocation()
    {
        var generation = ++_invokeGeneration;
        _invokeCts?.Cancel();
        _invokeCts?.Dispose();
        _invokeCts = new CancellationTokenSource();
        return (generation, _invokeCts.Token);
    }

    private void InvalidatePendingInvocations()
    {
        _invokeGeneration++;
        _invokeCts?.Cancel();
        _invokeCts?.Dispose();
        _invokeCts = null;
    }

    private bool IsInvocationCurrent(int generation) =>
        !_closing && generation == _invokeGeneration;

    private void RecordMinimizedWindow(nint handle)
    {
        NativeMethods.GetWindowThreadProcessId(handle, out var pid);
        if (pid == 0)
        {
            return;
        }
        if (_lastMinimizedByPid.Count >= 64 && !_lastMinimizedByPid.ContainsKey(pid))
        {
            foreach (var stalePid in _lastMinimizedByPid
                         .Where(pair => !DockNativeMethods.IsWindow(pair.Value) || !NativeMethods.IsIconic(pair.Value))
                         .Select(pair => pair.Key)
                         .ToArray())
            {
                _lastMinimizedByPid.Remove(stalePid);
            }
            if (_lastMinimizedByPid.Count >= 64)
            {
                _lastMinimizedByPid.Remove(_lastMinimizedByPid.Keys.First());
            }
        }
        _lastMinimizedByPid[pid] = handle;
    }

    private nint ResolvePreferredMinimizedHandle(WindowGroup group)
    {
        foreach (var window in group.Windows)
        {
            if (window.ProcessId != 0
                && _lastMinimizedByPid.TryGetValue(window.ProcessId, out var handle)
                && handle == window.Handle
                && DockNativeMethods.IsWindow(handle)
                && NativeMethods.IsIconic(handle))
            {
                return handle;
            }
        }
        return 0;
    }

    private static bool CanMatchRefreshedGroup(DockItem item)
    {
        if (item.Pinned is not null)
        {
            return true;
        }
        if (item.Group is not { } group)
        {
            return false;
        }
        if (group.Key.StartsWith("pid:", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(group.Key.AsSpan(4), out var pid) && pid != 0;
        }
        return !string.IsNullOrWhiteSpace(group.Key);
    }

    private async Task<WindowGroup?> FindRefreshedGroupAsync(DockItem item)
    {
        var snapshot = await _runtime.CaptureFreshAsync();
        if (_closing)
        {
            return null;
        }

        var groups = WindowGrouping.Group(snapshot, WindowMonitor);
        if (item.Group is { } original)
        {
            var byKey = groups.FirstOrDefault(group =>
                string.Equals(group.Key, original.Key, StringComparison.OrdinalIgnoreCase));
            if (byKey is not null)
            {
                return byKey;
            }
        }
        if (item.Pinned is { } pinned)
        {
            return groups.FirstOrDefault(group => DockPinRules.Matches(pinned, group))
                ?? groups.FirstOrDefault(group => DockPinRules.MatchesLauncherStub(pinned, group));
        }
        return null;
    }

    private static bool IsAttentionWindowAlive(AttentionEntry entry)
    {
        if (!DockNativeMethods.IsWindow(entry.Window))
        {
            return false;
        }
        NativeMethods.GetWindowThreadProcessId(entry.Window, out var livePid);
        return livePid != 0 && (entry.ProcessId == 0 || entry.ProcessId == livePid);
    }

    private async Task RevealOrLaunchWithAttentionAsync(
        string itemKey,
        DockPinnedApp targetPin,
        AttentionEntry latest,
        IReadOnlySet<uint> instanceProcessIds,
        UIElement? anchor,
        int generation,
        CancellationToken cancellationToken)
    {
        if (_revealPending && _revealPendingGeneration == generation)
        {
            return;
        }

        _revealPending = true;
        _revealPendingGeneration = generation;
        _revealPendingItemKey = itemKey;
        _revealPendingKey = targetPin.ExecutablePath;
        NoteDockLaunch(targetPin);
        try
        {
            var result = await WindowCommandService.RevealOrLaunchAsync(
                targetPin,
                preferredProcessId: latest.ProcessId != 0 ? latest.ProcessId : null,
                launchCooldown: _launchCooldown,
                cancellationToken: cancellationToken);
            if (result.NoLiveWindows && _attention.Discard(latest))
            {
                RefreshAttentionBadges();
            }
            if (!IsInvocationCurrent(generation)
                || await TryShowWeChatChoicesAsync(result, anchor, generation, cancellationToken))
            {
                return;
            }
            if (!result.Succeeded && result.OpenTrayRecommended)
            {
                var targetExe = System.IO.Path.GetFileName(targetPin.ExecutablePath) ?? "app";
                var attentionPids = new HashSet<uint>(instanceProcessIds);
                if (latest.ProcessId != 0) attentionPids.Add(latest.ProcessId);
                var monitorHandle = _appBar?.Monitor?.MonitorHandle ?? 0;
                if ((TryOpenTrayWithAttention?.Invoke(monitorHandle, attentionPids)
                        ?? TryOpenTrayForApplication?.Invoke(monitorHandle)) == true)
                {
                    Services.RuntimeDiagnostics.Record(
                        "Dock.Wake",
                        $"target={targetExe} path=OpenTrayPanel pids={attentionPids.Count}");
                    return;
                }
                Services.RuntimeDiagnostics.Record(
                    "Dock.Wake",
                    $"target={targetExe} path=AttentionFallback result=failed");
            }
            ReportCommandResultWithAnchor(result, anchor);
        }
        finally
        {
            if (_revealPendingGeneration == generation)
            {
                _revealPending = false;
                _revealPendingItemKey = null;
                _revealPendingKey = null;
            }
        }
    }

    private static DockPinnedApp? CreateTransientRevealPin(
        DockItem item,
        string? attentionExecutablePath,
        string displayName)
    {
        var executablePath = !string.IsNullOrWhiteSpace(attentionExecutablePath)
            ? attentionExecutablePath
            : item.Group?.Windows
                .Select(window => window.ExecutablePath)
                .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        if (string.IsNullOrWhiteSpace(executablePath)
            || DockAppResolver.IsFrameHost(executablePath)
            || DockAppResolver.IsPackagedPath(executablePath))
        {
            return null;
        }

        return new DockPinnedApp
        {
            DisplayName = displayName,
            ExecutablePath = executablePath
        };
    }

    private async Task FocusWindowFromMenuAsync(TrackedWindow window, string displayName, UIElement? anchor = null)
    {
        if (!IsOnDockMonitor(window.Handle))
        {
            RefreshWindows();
            return;
        }
        var result = await WindowCommandService.FocusAsync(
            window,
            NativeMethods.IsIconic(window.Handle),
            string.IsNullOrWhiteSpace(displayName) ? window.Title : displayName,
            elevatedHelper: ElevatedHelper,
            allowElevatedWindowControl: _state.AllowElevatedWindowControl);
        if (result.NoLiveWindows)
        {
            RefreshWindows();
            return;
        }
        ReportWithAnchor(result, anchor);
    }
}
