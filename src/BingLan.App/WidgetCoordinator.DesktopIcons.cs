using System.Diagnostics;
using System.Windows.Threading;
using BingLan.App.Services;
using BingLan.Core.TopBar;
using BingLan.Core.Models;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private bool HasEnabledTopBarTarget() =>
        _state.TopBar.IsEnabled || _topBar.HasConfiguredTargets();

    private bool _hideTopBarForDesktopIcons;

    private (bool SuppressTopBar, bool PauseFullHide) DesktopIconsBarPlan =>
        TopBarVisibilityRules.ResolveDesktopIconsBars(
            _hideTopBarForDesktopIcons, _state.Taskbar.FullHide, HasPendingTaskbarFullHideRestore());

    private void SyncTopBarDesktopIconsWatcher()
    {
        if (!_isExiting
            && !_exitRequested
            && HasEnabledTopBarTarget()
            && _state.TopBar.HideWhenDesktopIconsVisible)
        {
            _desktopIconsWatcher.Start();
        }
        else
        {
            _desktopIconsWatcher.Stop();
        }
    }

    private void ClearTopBarDesktopIconsSuppression()
    {
        _desktopIconsSyncVersion++;
        _desktopIconsConsecutiveUnknowns = 0;
        SetDesktopIconsHideRequest(false);
    }

    private void SetDesktopIconsHideRequest(bool requested)
    {
        if (_hideTopBarForDesktopIcons == requested) return;
        _hideTopBarForDesktopIcons = requested;
        if (DesktopIconsBarPlan.PauseFullHide)
        {
            // Restore through the same gate as a mode change. Keep the top bar until recovery succeeds.
            _fullHideAvailable = false;
            _fullHideRequest++;
            _ = ApplyTaskbarModeAsync();
            return;
        }

        ReconcileDesktopIconsSuppression();
        // A quick toggle can cancel a pending restore before the top bar ever closed.
        SyncTaskbarWithTopBar();
    }

    private void ReconcileDesktopIconsSuppression()
    {
        var wasSuppressed = _topBar.IsSuppressed;
        _topBar.SetSuppressed(TopBarSuppressionReason.DesktopIconsVisible, DesktopIconsBarPlan.SuppressTopBar);
        if (_topBar.IsSuppressed != wasSuppressed)
        {
            _dock.Apply();
            RefreshInformationCardVisibility();
            UpdateSamplingMode();
        }
    }

    private async Task SyncTopBarDesktopIconsSuppressionAsync()
    {
        if (_isExiting || _exitRequested)
        {
            return;
        }

        SyncTopBarDesktopIconsWatcher();

        if (!HasEnabledTopBarTarget() || !_state.TopBar.HideWhenDesktopIconsVisible)
        {
            ClearTopBarDesktopIconsSuppression();
            return;
        }

        var version = ++_desktopIconsSyncVersion;
        DesktopIconsVisibility observed;
        try
        {
            observed = await _cleanDesktop.ReadIconsVisibilityNowAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"读取桌面图标可见状态失败：{exception.Message}");
            observed = DesktopIconsVisibility.Unknown;
        }

        if (_isExiting || _exitRequested || version != _desktopIconsSyncVersion)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher?.HasShutdownStarted == true)
        {
            return;
        }
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            await dispatcher.InvokeAsync(() => ApplyDesktopIconsSuppressionResult(version, observed));
        }
        else
        {
            ApplyDesktopIconsSuppressionResult(version, observed);
        }
    }

    private void ApplyDesktopIconsSuppressionResult(int version, DesktopIconsVisibility observed)
    {
        if (_isExiting || _exitRequested || version != _desktopIconsSyncVersion)
        {
            return;
        }

        _desktopIconsConsecutiveUnknowns = TopBarVisibilityRules.NextConsecutiveUnknownCount(
            observed,
            _desktopIconsConsecutiveUnknowns);
        var requested = TopBarVisibilityRules.ShouldHideForDesktopIcons(
            hideWhenDesktopIconsVisible: HasEnabledTopBarTarget() && _state.TopBar.HideWhenDesktopIconsVisible,
            observedVisibility: observed,
            previouslyRequested: _hideTopBarForDesktopIcons,
            consecutiveUnknownCount: _desktopIconsConsecutiveUnknowns);

        SetDesktopIconsHideRequest(requested);

        if (observed == DesktopIconsVisibility.Unknown && requested)
        {
            _ = RetryUnknownDesktopIconsVisibilityAsync(version);
        }
    }

    private async Task RetryUnknownDesktopIconsVisibilityAsync(int version)
    {
        await Task.Delay(500);
        if (_isExiting || _exitRequested || version != _desktopIconsSyncVersion)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasShutdownStarted && !dispatcher.CheckAccess())
        {
            await dispatcher.InvokeAsync(() =>
            {
                if (!_isExiting && !_exitRequested && version == _desktopIconsSyncVersion)
                {
                    _ = SyncTopBarDesktopIconsSuppressionAsync();
                }
            });
        }
        else
        {
            await SyncTopBarDesktopIconsSuppressionAsync();
        }
    }

    private async Task ToggleTemporaryNativeDesktopAsync(bool cancelInGameMode = false)
    {
        if (_isExiting || _exitRequested || !_state.CleanDesktopEnabled || (cancelInGameMode && IsManualGameMode))
        {
            return;
        }
        await _cleanDesktopGate.WaitAsync();
        try
        {
            if (!_state.CleanDesktopEnabled || _isExiting || (cancelInGameMode && IsManualGameMode))
            {
                return;
            }
            if (!_temporaryNativeDesktopActive)
            {
                if (_peek.IsActive)
                {
                    _peek.End(restoreForeground: false);
                }
                // Only undo what this toggle did: widgets the user hid from the tray stay hidden.
                var hidWidgets = !_desktopHidden;
                if (hidWidgets)
                {
                    ToggleDesktop();
                }
                _temporaryNativeDesktopActive = true;
                if (!await _cleanDesktop.DisableAsync())
                {
                    _temporaryNativeDesktopActive = false;
                    if (hidWidgets && _desktopHidden)
                    {
                        ToggleDesktop();
                    }
                    return;
                }
                _widgetsHiddenByNativeToggle = hidWidgets;
                _nativeToggleVersion = _desktopToggleVersion;
            }
            else
            {
                if ((await _cleanDesktop.EnableAsync()).Length > 0)
                {
                    // Icons are still visible, so the temporary native state is still true.
                    return;
                }
                _temporaryNativeDesktopActive = false;
                RestoreWidgetsHiddenByNativeToggle();
            }
        }
        finally
        {
            _cleanDesktopGate.Release();
            _ = SyncTopBarDesktopIconsSuppressionAsync();
        }
    }

    // Shows the widgets only if this toggle hid them and the user has not toggled them since.
    private void RestoreWidgetsHiddenByNativeToggle()
    {
        if (_widgetsHiddenByNativeToggle && _desktopHidden && _desktopToggleVersion == _nativeToggleVersion)
        {
            ToggleDesktop();
        }
        _widgetsHiddenByNativeToggle = false;
        SyncUnclaimedDesktopWindow();
    }

    private bool IsCleanDesktopAvailable() => _cleanDesktopRecovered && !_cleanDesktopRestoreFailed;

    private string SyncDesktopDoubleClickWatcher()
    {
        // Raw mouse input wakes this process on every mouse move; a full-screen game (where the
        // desktop cannot be double-clicked anyway) stops it like the manual game mode does.
        var shouldRun = !_isExiting
            && !_exitRequested
            && !IsManualGameMode
            && !_fullScreenWatcher.IsGameLikeFullScreenInFront
            && _state.DoubleClickDesktopToToggleIcons == true
            && IsCleanDesktopAvailable();
        if (!shouldRun)
        {
            StopDesktopDoubleClickWatcher();
            return string.Empty;
        }

        if (_doubleClickWatcher is { IsRegistered: true })
        {
            return string.Empty;
        }

        StopDesktopDoubleClickWatcher();
        var watcher = new DesktopDoubleClickWatcher(Dispatcher.CurrentDispatcher);
        watcher.DoubleClickDetected += OnDesktopDoubleClickDetected;
        if (!watcher.Start())
        {
            watcher.DoubleClickDetected -= OnDesktopDoubleClickDetected;
            watcher.Dispose();
            return "无法启用桌面空白处双击监听，请稍后再试";
        }

        _doubleClickWatcher = watcher;
        return string.Empty;
    }

    private void StopDesktopDoubleClickWatcher()
    {
        if (_doubleClickWatcher is null)
        {
            return;
        }

        _doubleClickWatcher.DoubleClickDetected -= OnDesktopDoubleClickDetected;
        _doubleClickWatcher.Dispose();
        _doubleClickWatcher = null;
    }

    private string SetDoubleClickDesktopToToggleIcons(bool enabled)
    {
        if (!enabled)
        {
            _state.DoubleClickDesktopToToggleIcons = false;
            StopDesktopDoubleClickWatcher();
            ScheduleSave();
            return string.Empty;
        }

        if (!IsCleanDesktopAvailable())
        {
            return "隐藏桌面图标当前不可用，请先完成上方恢复";
        }

        _state.DoubleClickDesktopToToggleIcons = true;
        var problem = SyncDesktopDoubleClickWatcher();
        if (problem.Length > 0)
        {
            _state.DoubleClickDesktopToToggleIcons = false;
            ScheduleSave();
            return problem;
        }

        ScheduleSave();
        return string.Empty;
    }

    private async void OnDesktopDoubleClickDetected(int x, int y)
    {
        if (_isExiting
            || _exitRequested
            || IsManualGameMode
            || _isHandlingDesktopDoubleClick
            || _state.DoubleClickDesktopToToggleIcons != true
            || !IsCleanDesktopAvailable()
            || _cleanDesktopGate.CurrentCount == 0)
        {
            return;
        }

        _isHandlingDesktopDoubleClick = true;
        try
        {
            if (!await _desktopBlankHitTester.IsDesktopBlankAtAsync(x, y))
            {
                return;
            }
            if (_isExiting
                || _exitRequested
                || IsManualGameMode
                || _state.DoubleClickDesktopToToggleIcons != true
                || !IsCleanDesktopAvailable())
            {
                return;
            }

            if (_state.CleanDesktopEnabled)
            {
                // Showing the native desktop also tucks the widgets away so they do not cover the icons.
                await ToggleTemporaryNativeDesktopAsync(cancelInGameMode: true);
                return;
            }

            var status = await SetCleanDesktopAsync(true, cancelInGameMode: true);
            if (status.Length > 0)
            {
                _settingsWindow?.RefreshCleanDesktopSettings(status);
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"双击桌面空白处切换桌面图标失败：{exception.Message}");
        }
        finally
        {
            _isHandlingDesktopDoubleClick = false;
        }
    }

    private string CleanDesktopNotice() =>
        _cleanDesktopRestoreFailed
            ? "上次隐藏的桌面图标未能自动恢复。可点“重新恢复”再试。"
            : !_cleanDesktopRecovered
                ? "无法确认隐藏桌面图标前的原状态。可点“重新恢复”显示桌面图标，再开启“隐藏 Windows 桌面图标”。"
                : string.Empty;

    /// <summary>
    /// Whether the desktop icons are hidden while clean desktop is off — the orphaned
    /// leftover of a lost checkpoint, which the settings page offers to restore.
    /// </summary>
    private async Task<bool> CleanDesktopIconsOrphanedAsync() =>
        !_cleanDesktop.IsActive && await _cleanDesktop.AreIconsHiddenNowAsync();

    /// <summary>
    /// Shows the desktop icons again from the settings page: a leftover checkpoint is
    /// honoured first and the icons are shown even without one, so a stuck hidden
    /// desktop is fixed from inside the app instead of the desktop context menu.
    /// </summary>
    private async Task<string> RestoreCleanDesktopIconsAsync()
    {
        await _cleanDesktopGate.WaitAsync();
        try
        {
            if (_isExiting)
            {
                return string.Empty;
            }

            var restored = await _cleanDesktop.RestoreIconsFromSettingsAsync();
            _cleanDesktopRestoreFailed = !restored;
            // The icons are verified visible again, so the state before the mode is
            // known once more; the restore clears an unreadable record's marker.
            _cleanDesktopRecovered = restored
                && CleanDesktopAdapter.IsOriginalStateKnown(CleanDesktopCheckpointPath(_store.DataDirectory));
            _ = SyncDesktopDoubleClickWatcher();
            return restored ? "桌面图标已恢复" : "仍未能恢复，可稍后再试";
        }
        finally
        {
            _cleanDesktopGate.Release();
            _ = SyncTopBarDesktopIconsSuppressionAsync();
        }
    }

    /// <summary>
    /// Turns clean desktop on or off and returns a status line. Before hiding the icons,
    /// the row of place icons (this PC, the Recycle Bin, Downloads and others) is shown so
    /// they stay reachable.
    /// </summary>
    private Task<string> SetCleanDesktopAsync(bool enabled) =>
        SetCleanDesktopAsync(enabled, cancelInGameMode: false);

    private async Task<string> SetCleanDesktopAsync(bool enabled, bool cancelInGameMode)
    {
        // Requests run in order, so a later turn-off always wins over an earlier turn-on.
        await _cleanDesktopGate.WaitAsync();
        try
        {
            if (_isExiting || (cancelInGameMode && IsManualGameMode))
            {
                return string.Empty;
            }

            if (!enabled)
            {
                _temporaryNativeDesktopActive = false;
                RestoreWidgetsHiddenByNativeToggle();
                SetCleanDesktopPreference(false);
                SyncGlobalHotkeys();
                ScheduleSave();
                return await _cleanDesktop.DisableAsync()
                    ? "桌面图标已恢复"
                    : "桌面图标未能恢复，可点“重新恢复”再试";
            }

            // This PC, the Recycle Bin and the other places stay one click away in the row
            // of place icons while the desktop icons are hidden.
            var places = _state.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch);
            if (!places.IsVisible)
            {
                places.IsVisible = true;
                ApplyQuickPlaces();
                _settingsWindow?.RefreshDesktopExperience();
            }

            var problem = await _cleanDesktop.EnableAsync();
            _temporaryNativeDesktopActive = false;
            RestoreWidgetsHiddenByNativeToggle();
            SetCleanDesktopPreference(problem.Length == 0);
            SyncGlobalHotkeys();
            // A successful turn-on either recorded visible icons or found them hidden with
            // a known history, so the original state is known again from here on.
            _cleanDesktopRecovered |= problem.Length == 0;
            _ = SyncDesktopDoubleClickWatcher();
            ScheduleSave();
            return problem.Length == 0
                ? "桌面图标已隐藏，可从快捷入口打开此电脑、回收站、下载和桌面"
                : problem;
        }
        finally
        {
            _cleanDesktopGate.Release();
            _ = SyncTopBarDesktopIconsSuppressionAsync();
        }
    }
}
