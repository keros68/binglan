using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private void SyncGlobalHotkeys()
    {
        GlobalHotkeyRules.Normalize(_state.Hotkeys);
        var suspendBusiness = FullScreenAvoidanceRules.ShouldSuspendBusinessHotkeys(
            IsManualGameMode,
            _fullScreenWatcher.IsGameLikeFullScreenInFront);
        _hotkeys.Sync(_state.Hotkeys, _state.LauncherEnabled, _state.CleanDesktopEnabled, suspendAll: suspendBusiness);
    }

    private static bool IsTrueFullScreenInFront()
    {
        var foreground = DockNativeMethods.GetForegroundWindow();
        return FullScreenWatcher.IsFullScreen(foreground, excludeMaximized: true)
            || FullScreenWatcher.IsTrueFullScreenContext(foreground);
    }

    private void OnGlobalHotkeyPressed(GlobalHotkeyKind kind)
    {
        if (_isExiting || _exitRequested)
        {
            return;
        }

        if (kind == GlobalHotkeyKind.ToggleGameMode)
        {
            ToggleGameMode();
            return;
        }

        if (IsManualGameMode)
        {
            return;
        }

        // Both panels can change foreground focus across monitors, including when closing each other.
        if ((kind is GlobalHotkeyKind.Launcher or GlobalHotkeyKind.LauncherFiles
                or GlobalHotkeyKind.LauncherGroups or GlobalHotkeyKind.PeekFileBoxes)
            && IsTrueFullScreenInFront())
        {
            return;
        }

        switch (kind)
        {
            case GlobalHotkeyKind.Launcher:
                if (_peek.IsActive)
                {
                    _peek.End(restoreForeground: false);
                }
                ToggleLauncherPanel();
                break;
            case GlobalHotkeyKind.LauncherFiles:
                if (_peek.IsActive)
                {
                    _peek.End(restoreForeground: false);
                }
                ToggleLauncherPanelForTab(LauncherMainTab.Files);
                break;
            case GlobalHotkeyKind.LauncherGroups:
                if (_peek.IsActive)
                {
                    _peek.End(restoreForeground: false);
                }
                ToggleLauncherPanelForTab(LauncherMainTab.Groups);
                break;
            case GlobalHotkeyKind.PeekFileBoxes:
                if (_launcherPanel is { } openPanel)
                {
                    openPanel.Dismiss(restoreForeground: false);
                }
                TogglePeekFileBoxes();
                break;
            case GlobalHotkeyKind.ToggleWidgets:
                if (!IsTrueFullScreenInFront())
                {
                    if (_peek.IsActive)
                    {
                        _peek.End(restoreForeground: false);
                    }
                    ToggleDesktop();
                }
                break;
            case GlobalHotkeyKind.QuickTodo:
                if (!IsTrueFullScreenInFront())
                {
                    if (_peek.IsActive)
                    {
                        _peek.End(restoreForeground: false);
                    }
                    TriggerQuickTodo();
                }
                break;
            case GlobalHotkeyKind.ToggleDesktopIcons:
                if (!IsTrueFullScreenInFront() && _state.CleanDesktopEnabled)
                {
                    _ = ToggleTemporaryNativeDesktopAsync(cancelInGameMode: true);
                }
                break;
        }
    }

    internal void TogglePeekFileBoxes()
    {
        if (_isExiting || _exitRequested || IsManualGameMode)
        {
            return;
        }
        if (_desktopHidden)
        {
            ToggleDesktop();
        }
        var boxes = _windows.OfType<FileBoxWindow>().ToList();
        if (boxes.Count == 0)
        {
            _trayIcon.ShowBalloonTip(2500, "文件收纳盒", "当前还没有文件收纳盒，可在托盘菜单新建。", TrayTipKind.Info);
            return;
        }
        _edgeDock.CollapseAllExpanded();
        _peek.Toggle(boxes, CardMotionAnimator.IsAnimationEnabled);
    }

    private void ReturnPeekedFileBoxes(IReadOnlyList<FileBoxWindow> boxes)
    {
        if (_desktopSurfaceWatcher.IsDesktopShown)
        {
            RaiseCardsAboveDesktop();
            return;
        }
        WidgetWindowBase.ReturnBelowOrdinaryWindows(boxes);
    }

    private void ReturnSingleFileBoxToDesktop(FileBoxWindow box)
    {
        if (_desktopSurfaceWatcher.IsDesktopShown)
        {
            PlaceCardAboveShellDesktop(box);
            return;
        }
        WidgetWindowBase.ReturnBelowOrdinaryWindows([box]);
    }

    private void TriggerQuickTodo()
    {
        if (_desktopHidden)
        {
            ToggleDesktop();
        }
        var todo = _windows.OfType<TodoWidgetWindow>().FirstOrDefault(window => window.IsVisible)
            ?? _windows.OfType<TodoWidgetWindow>().FirstOrDefault();
        if (todo is null)
        {
            AddTodo();
            todo = _windows.OfType<TodoWidgetWindow>().LastOrDefault();
        }
        else if (!todo.IsVisible)
        {
            todo.Show();
        }
        todo?.QuickAddAndFocus();
    }
}
