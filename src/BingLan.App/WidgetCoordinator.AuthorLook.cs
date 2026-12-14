using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    /// <summary>
    /// Puts the author's desktop on this one. The whole configuration is backed up first, and the
    /// previous look stays available for one-step undo.
    /// </summary>
    private async Task<string> ApplyAuthorLookAsync(bool hideTaskbar, bool hideDesktopIcons)
    {
        if (ScreenProfileAccessor.IsMultiScreenEnabled(_state))
        {
            return "各屏正在使用独立桌面。请先在“通用设置”关闭多屏独立桌面，再应用作者同款。";
        }

        CaptureAll();
        _store.CreateBackup(_state, allowWhenReloadRequired: false);
        var hadBoxes = _state.FileBoxes.Select(box => box.Id).ToHashSet();
        var area = System.Windows.SystemParameters.WorkArea;
        AuthorLookRules.Apply(_state, (area.Left, area.Top, area.Right, area.Bottom), hideTaskbar, WindowScreenRecovery.CurrentLayout());
        foreach (var kind in AuthorLookRules.Kinds)
        {
            WindowScreenRecovery.CommitEditedPlacement(_state.DesktopExperience.GetComponent(kind).Placement);
        }
        foreach (var box in _state.FileBoxes.Where(box => !box.IsUnclaimedDesktop && hadBoxes.Contains(box.Id)))
        {
            WindowScreenRecovery.CommitEditedPlacement(box.Placement);
        }
        if (hideTaskbar && !TopBarWindow.CanShowTrayPanel)
        {
            _state.Taskbar.FullHide = false;
        }
        foreach (var box in _state.FileBoxes.Where(box => !hadBoxes.Contains(box.Id)).ToList())
        {
            WindowScreenRecovery.CommitEditedPlacement(box.Placement);
            ShowFileBox(box);
        }
        RefreshAfterLookChange();
        if (hideDesktopIcons && !_state.CleanDesktopEnabled)
        {
            await SetCleanDesktopAsync(true);
        }
        return "已应用作者同款，原设置已备份";
    }

    private async Task<string> UndoAuthorLookAsync()
    {
        CaptureAll();
        var cleanDesktop = AuthorLookRules.Undo(_state);
        if (cleanDesktop is not { } hidden)
        {
            return string.Empty;
        }
        var kept = _state.FileBoxes.Select(box => box.Id).ToHashSet();
        foreach (var window in _windows.OfType<FileBoxWindow>()
                     .Where(box => !box.IsUnclaimedDesktop && box.Tabs.All(tab => !kept.Contains(tab.Id))).ToList())
        {
            _windows.Remove(window);
            _windowsHiddenFromTray.Remove(window);
            window.CanClose = true;
            window.Close();
        }
        RefreshAfterLookChange();
        if (_state.CleanDesktopEnabled != hidden)
        {
            await SetCleanDesktopAsync(hidden);
        }
        return "已恢复应用作者同款之前的桌面";
    }

    private void RefreshAfterLookChange()
    {
        // As one change: otherwise windows still at their old places write those back over the new ones.
        ApplyCardSettings(() =>
        {
            foreach (var todo in _windows.OfType<TodoWidgetWindow>().Where(window => IsPrimaryTodo(window.State)))
            {
                todo.SetCollapsed(todo.State.IsCollapsed);
            }
            ApplyDesktopExperienceCore(_state.DesktopExperience);
            ApplyStyleSettings();
            foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box) && !box.IsUnclaimedDesktop))
            {
                box.WidgetCornerRadius = box.State.CornerRadius;
                box.ApplyPlacement(box.State.Placement, box.IsWidgetLocked);
            }
        }, saveImmediate: false);
        _lastAppliedStyle = _state.Style.Clone();
        _topBar.Apply();
        _ = SyncTopBarDesktopIconsSuppressionAsync();
        _dock.Apply();
        _ = ApplyTaskbarModeAsync();
        RefreshInformationCardVisibility();
        UpdateSamplingMode();
        SaveNow();
        _settingsWindow?.RefreshDesktopExperience();
        _settingsWindow?.RefreshDockSettings();
        _settingsWindow?.RefreshTopBarSettings();
        _settingsWindow?.RefreshTaskbarSettings();
        _settingsWindow?.LoadStyle();
    }
}
