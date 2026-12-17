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
    private CancellationTokenSource? _classicTrayOpening;

    private async Task<bool> SetClassicTrayVisibleAsync(bool visible, ClassicTraySession? expected = null)
    {
        if (_classicTrayOpening is not null || !ClassicTrayOverflow.CanOpen(CancellationToken.None)) return false;
        using var opening = _classicTrayOpening = new CancellationTokenSource();
        try
        {
            if (!visible)
            {
                var closed = await ClassicTrayOverflow.TryCloseAsync(opening.Token, expected);
                RuntimeDiagnostics.RecordDetail("Tray", $"classic=true overflowClosed={closed}");
                return closed;
            }
            // Pinned icons stay on the primary taskbar, outside the native overflow.
            var revealed = _taskbarFullHide.IsActive && await _taskbarFullHide.RevealTemporarilyForSwitchAsync();
            if (_exitRequested || _isExiting || opening.IsCancellationRequested) return false;
            var opened = await ClassicTrayOverflow.TryOpenAsync(opening.Token);
            RuntimeDiagnostics.RecordDetail("Tray", $"classic=true taskbarRevealed={revealed} overflowOpened={opened}");
            if (!opened && !revealed && !_exitRequested && !_isExiting && !opening.IsCancellationRequested)
                _trayIcon.ShowBalloonTip(4000, "未展开隐藏图标",
                    "可从 Windows 任务栏右侧打开托盘图标。", TrayTipKind.Info);
            return opened || revealed;
        }
        finally { _classicTrayOpening = null; }
    }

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
        nint panel, TraySnapshot snapshot, bool manualRetry, Func<bool> beginLoading, CancellationToken cancellationToken)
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
            var missingButtons = snapshot.HasRegistrationShortfall || snapshot.HasOverflowReadError
                || (!snapshot.HasReadableOverflow && observed.HasChevron == true);
            var previous = _trayOverflowAttempt;
            if (previous?.Covers(explorer, unmatched, missingButtons) != true) previous = null;
            if (!snapshot.ShouldCheckHiddenIcons && !manualRetry) return (null, previous?.NeedsRetry ?? true);
            var decision = TrayOverflowBootstrapRules.Decide(explorer, snapshot.HasReadableOverflow,
                observed.HasChevron, manualRetry, snapshot.HasOverflowReadError,
                taskbarHidden: _taskbarFullHide.IsActive, hasMissingRegisteredIcons: snapshot.HasRegistrationShortfall || unmatched.Length > 0,
                previousAttemptNeedsRetry: previous?.NeedsRetry);
            if (decision == TrayOverflowBootstrapDecision.Skip) return default;
            if (decision == TrayOverflowBootstrapDecision.OfferRetry) return (null, true);
            var controller = _trayOverflow ??= new TrayOverflowController();
            if (controller.IsStopping || controller.IsBootstrapping || controller.IsInvoking || controller.HasPendingClaim)
                return (null, true);
            if (!beginLoading()) return (null, true);
            var attempt = new TrayOverflowAttempt(explorer, unmatched.ToHashSet(StringComparer.Ordinal), NeedsRetry: true);
            void RememberAttempt() => _trayOverflowAttempt = attempt;
            var (nativeOverflowClosed, result) =
                await controller.BootstrapAsync(panel, pid, RememberAttempt, cancellationToken);
            if (TrayOverflowBootstrapRules.WasInterrupted(result))
            {
                if (ReferenceEquals(_trayOverflowAttempt, attempt)) _trayOverflowAttempt = null;
                return (null, true);
            }
            if (cancellationToken.IsCancellationRequested) return default;
            // A failed search or unavailable taskbar can return before the toggle callback.
            RememberAttempt();
            var fresh = await TrayReader.ReadSnapshotAsync().WaitAsync(TrayReader.OperationTimeout, cancellationToken);
            var sameExplorer = fresh?.ExplorerProcessId == pid;
            var overflowReady = fresh is { HasOverflowReadError: false, HasRegistrationShortfall: false }
                && (fresh.HasReadableOverflow || result == "no-chevron");
            var needsRetry = TrayOverflowBootstrapRules.NeedsRetry(nativeOverflowClosed, sameExplorer, overflowReady,
                result, fresh?.PendingRegistrationKeys is { Length: > 0 }, fresh?.HasUnresolvedOverflowArtwork == true);
            // A complete read can still leave ambiguous identities (e.g. multiple accounts).
            // Remember that smaller set so it does not trigger another automatic expansion.
            if (sameExplorer && fresh is not null && ReferenceEquals(_trayOverflowAttempt, attempt))
            {
                _trayOverflowAttempt = fresh.ShouldCheckHiddenIcons || fresh.HasUnresolvedOverflowArtwork
                    ? new TrayOverflowAttempt(explorer, fresh.HiddenIconKeys().ToHashSet(StringComparer.Ordinal), needsRetry)
                    : null;
            }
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
        _classicTrayOpening?.Cancel();
        if (_closingTrayOverflow is { } pending) return pending;
        var closeClassic = ClassicTrayOverflow.CloseOwnedAsync();
        if (_trayOverflow is null && closeClassic.IsCompletedSuccessfully && closeClassic.Result)
            return Task.FromResult("closed");
        return _closingTrayOverflow = CloseControllerAsync(_trayOverflow, closeClassic);
    }

    private async Task<string> CloseControllerAsync(TrayOverflowController? controller, Task<bool> closeClassic)
    {
        // Install the shared task before cleanup can finish synchronously.
        await Task.Yield();
        try
        {
            var classicClosed = await closeClassic;
            if (controller is null) return classicClosed ? "closed" : "failed";
            var result = await controller.CloseAsync();
            if (result == "closed")
            {
                controller.Dispose();
                if (ReferenceEquals(_trayOverflow, controller)) _trayOverflow = null;
            }
            return classicClosed ? result : "failed";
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
