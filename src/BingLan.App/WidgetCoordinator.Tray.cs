using System.Diagnostics;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.App.Tray;
using BingLan.Core.TopBar;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private bool TryOpenTrayForApplication(nint monitorHandle, IReadOnlySet<uint>? focusedAttentionProcessIds = null)
    {
        if (_exitRequested || _isExiting)
        {
            return false;
        }

        try
        {
            return _topBar.TryOpenTrayForApplication(monitorHandle, focusedAttentionProcessIds);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"冰蓝托盘入口自动唤起失败：{exception}");
            return false;
        }
    }

    private async Task<(TrayPanelEntry[]? Entries, bool NeedsRetry)> LoadHiddenTrayIconsAsync(
        nint panel, TraySnapshot snapshot, bool manualRetry, CancellationToken cancellationToken)
    {
        if (_exitRequested || _isExiting || _closingTrayOverflow is not null) return (null, true);
        var pid = snapshot.ExplorerProcessId;
        var unmatched = snapshot.HiddenIconKeys();
        var probe = _hiddenTrayProbe;
        if (probe is null || probe.IsCompleted || _hiddenTrayProbePid != pid)
        {
            _hiddenTrayProbePid = pid;
            probe = _hiddenTrayProbe = Task.Run(() =>
                (pid, TrayOverflowController.HasOverflowChevron(pid), TaskbarFullHideWindows.ReadExplorerStart(pid)));
        }
        try
        {
            var observed = await probe.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
            if (observed.Pid != pid || TrayReader.ReadExplorerProcessId() != pid) return (null, true);
            if (_exitRequested || _isExiting || _closingTrayOverflow is not null
                || DockNativeMethods.GetForegroundWindow() != panel) return (null, true);
            var explorer = new TrayExplorerInstance(pid, observed.Start);
            if (_syncedTrayExplorer is { } syncedExplorer && (syncedExplorer.ProcessId != explorer.ProcessId
                || (syncedExplorer.StartedUtcTicks.HasValue && explorer.StartedUtcTicks.HasValue
                    && syncedExplorer.StartedUtcTicks != explorer.StartedUtcTicks)))
            {
                _syncedTrayRegisteredKeys.Clear();
            }
            var hasNewUnmatched = TrayOverflowBootstrapRules.HasNewUnmatchedRegisteredIcons(unmatched, _syncedTrayRegisteredKeys)
                || (manualRetry && unmatched.Length > 0);
            var decision = TrayOverflowBootstrapRules.Decide(explorer, snapshot.HasReadableOverflow,
                observed.HasChevron, manualRetry, snapshot.HasOverflowReadError,
                taskbarHidden: _taskbarFullHide.IsActive, hasNewUnmatchedRegisteredIcons: hasNewUnmatched);
            if (decision == TrayOverflowBootstrapDecision.Skip) return default;
            if (decision == TrayOverflowBootstrapDecision.OfferRetry) return (null, true);
            var controller = _trayOverflow ??= new TrayOverflowController();
            if (controller.IsStopping || controller.IsBootstrapping || controller.IsInvoking) return (null, true);
            void MarkSynced()
            {
                _syncedTrayExplorer = explorer;
                _syncedTrayRegisteredKeys.UnionWith(unmatched);
            }
            var (nativeOverflowClosed, noChevron) =
                await controller.BootstrapAsync(panel, pid, MarkSynced, cancellationToken);
            if (cancellationToken.IsCancellationRequested) return default;
            MarkSynced();

            var fresh = await TrayReader.ReadSnapshotAsync().WaitAsync(TrayReader.OperationTimeout, cancellationToken);
            var sameExplorer = fresh?.ExplorerProcessId == pid;
            var overflowReady = fresh?.HasReadableOverflow == true || noChevron;
            var needsRetry = TrayOverflowBootstrapRules.NeedsRetry(nativeOverflowClosed, sameExplorer, overflowReady);
            if (!needsRetry && fresh is { HasUnresolvedOverflowArtwork: true })
                _syncedTrayRegisteredKeys.UnionWith(fresh.MissingArtworkKeys());
            return (fresh?.Entries, needsRetry);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return default; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"隐藏托盘图标读取失败：{exception}");
            return (null, true);
        }
    }

    internal Task<string> CloseTrayOverflowAsync()
    {
        if (_closingTrayOverflow is { } pending) return pending;
        if (_trayOverflow is not { } controller) return Task.FromResult("closed");
        return _closingTrayOverflow = CloseControllerAsync(controller);
    }

    private async Task<string> CloseControllerAsync(TrayOverflowController controller)
    {
        // Install the shared task before cleanup can finish synchronously.
        await Task.Yield();
        try
        {
            var result = await controller.CloseAsync();
            if (result == "closed")
            {
                controller.Dispose();
                if (ReferenceEquals(_trayOverflow, controller)) _trayOverflow = null;
            }
            return result;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"系统托盘清理失败：{exception}");
            return "failed";
        }
        finally
        {
            _closingTrayOverflow = null;
        }
    }

    private TrayIconHost BuildTrayIcon(bool interactiveQa)
    {
        _trayBaseText = interactiveQa ? "冰蓝桌面（测试预览）" : "冰蓝桌面";
        var trayIcon = new TrayIconHost(_trayBaseText);
        _legacyRootNoticeMenuItem = trayIcon.AddItem("原桌面卡片未显示…", OpenLegacyRootNoticeFromTray);
        _legacyRootNoticeMenuItem.Visible = false;
        _elevatedModeMenuItem = trayIcon.AddItem("当前为管理员模式 · 切回普通权限…", () => OpenSettings("General"));
        _elevatedModeMenuItem.Visible = _isHostUnexpectedlyElevated;
        _launcherMenuItem = trayIcon.AddItem("打开冰蓝总览卡", () => RunWhenDesktopReady(ToggleLauncherPanel));
        _launcherMenuItem.Visible = _state.LauncherEnabled && !IsManualGameMode;
        _peekMenuItem = trayIcon.AddItem("临时浮起文件收纳盒", () => RunWhenDesktopReady(TogglePeekFileBoxes));
        _peekMenuItem.Visible = !IsManualGameMode;
        trayIcon.AddItem("一键整理桌面", () => RunWhenDesktopReady(async () => await OrganizeDesktopAsync()));
        trayIcon.AddSeparator();
        _toggleDesktopMenuItem = trayIcon.AddItem("隐藏桌面组件", () => RunWhenDesktopReady(ToggleDesktop));
        _gameModeMenuItem = trayIcon.AddItem("免打扰（游戏模式）",
            () => SelectGameModeFromTray(GameModeStatus.Off));
        trayIcon.AddSeparator();
        trayIcon.AddItem("显示桌面信息", () => RunWhenDesktopReady(AddInformation));
        trayIcon.AddItem("新建待办便签", () => RunWhenDesktopReady(AddTodo));
        trayIcon.AddItem("新建普通便签", () => RunWhenDesktopReady(AddNote));
        trayIcon.AddItem("新建文件收纳盒", () => RunWhenDesktopReady(() => AddFileBox()));
        trayIcon.AddItem("框选新建文件收纳盒…", () => RunWhenDesktopReady(StartMarqueeFileBox));
        trayIcon.AddSeparator();
        _updateMenuItem = trayIcon.AddItem(string.Empty, () => OpenSettings("About"));
        _updateMenuItem.Visible = false;
        trayIcon.AddItem("冰蓝桌面设置…", () => OpenSettings());
        trayIcon.AddItem("立即备份", Backup);
        trayIcon.AddItem("打开数据目录", OpenDataDirectory);
        trayIcon.AddSeparator();
        trayIcon.AddItem("退出", Exit);

        trayIcon.Activated += (_, _) => OpenSettings();
        trayIcon.SessionEndingResolved += OnSessionEndingResolved;
        // Only the update notice acts on a click; other notices are plain information.
        trayIcon.BalloonTipClicked += (_, _) => _balloonClicked?.Invoke();
        trayIcon.BalloonTipClosed += (_, _) => _balloonClicked = null;
        return trayIcon;
    }
}
