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
        await ApplyUntilWorkAreaSettlesAsync(applyNow: true, () => ApplyAuthorLook(hideTaskbar, hadBoxes));
        if (hideDesktopIcons && !_state.CleanDesktopEnabled)
        {
            await SetCleanDesktopAsync(true);
        }
        return "已应用作者同款，原设置已备份";
    }

    private void ApplyAuthorLook(bool hideTaskbar, HashSet<Guid> hadBoxes)
    {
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
            if (_windows.OfType<FileBoxWindow>().All(window => window.State.Id != box.Id))
            {
                ShowFileBox(box);
            }
        }
        RefreshAfterLookChange();
    }

    /// <summary>
    /// The guide places the cards before the top bar, the Dock and the taskbar have taken or freed
    /// their space; once they have, the cards are placed again for the area that is really left.
    /// </summary>
    private async Task FinishFirstLayoutAsync(bool useAuthorLook)
    {
        var placedFor = System.Windows.SystemParameters.WorkArea;
        // The whole start also ends this wait, in case it stopped before the bars.
        await Task.WhenAny(_barsApplied.Task, _shellModules);
        if (_isExiting)
        {
            return;
        }
        if (useAuthorLook)
        {
            // Over the standard layout, so undoing leaves a tidy desktop.
            await ApplyAuthorLookAsync(hideTaskbar: true, hideDesktopIcons: _state.CleanDesktopEnabled);
            return;
        }
        await ApplyUntilWorkAreaSettlesAsync(
            applyNow: System.Windows.SystemParameters.WorkArea != placedFor,
            () => ApplyLayoutPreset(_state.DesktopExperience));
    }

    // Reserving an edge or hiding the taskbar changes the work area a moment later, so the layout is
    // applied again when that happens. Stops as soon as the user moves a card.
    private async Task ApplyUntilWorkAreaSettlesAsync(bool applyNow, Action apply)
    {
        var area = System.Windows.SystemParameters.WorkArea;
        if (applyNow)
        {
            apply();
        }
        // The taskbar may still be on its way out at startup; wait for it, but not for ever.
        for (int quiet = 0, round = 0; round < 60 && (quiet < 3 || !_shellModules.IsCompleted); round++)
        {
            await Task.Delay(500);
            if (_isExiting || _windows.Any(window => window.IsDraggingOrResizing))
            {
                return;
            }
            var now = System.Windows.SystemParameters.WorkArea;
            if (now == area)
            {
                quiet++;
                continue;
            }
            quiet = 0;
            area = now;
            apply();
        }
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
