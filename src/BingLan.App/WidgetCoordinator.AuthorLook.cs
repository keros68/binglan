using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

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
        // First the icons: where the cards go depends on whether they are really gone.
        var iconsHiddenBefore = _state.CleanDesktopEnabled;
        if (hideDesktopIcons && !iconsHiddenBefore)
        {
            await SetCleanDesktopAsync(true);
        }
        await ApplyUntilWorkAreaSettlesAsync(applyNow: true, () => ApplyAuthorLook(hideTaskbar, hadBoxes, iconsHiddenBefore));
        var filed = await FillAddedBoxesAsync();
        return filed > 0
            ? $"已应用作者同款，{filed} 个桌面项目已归类，原文件没有移动；原设置已备份"
            : "已应用作者同款，原设置已备份";
    }

    /// <summary>
    /// Files what is on the desktop into the two boxes the look added. Only paths are recorded, the
    /// user's own boxes get nothing, and undoing takes the boxes away with what they list.
    /// </summary>
    private async Task<int> FillAddedBoxesAsync()
    {
        if (_isExiting || _isOrganizingDesktop || _state.BeforeAuthorLook is not { AddedBoxes.Count: > 0 } look)
        {
            return 0;
        }
        _isOrganizingDesktop = true;
        try
        {
            var boxes = ScreenProfileAccessor.FilterPrimaryFileBoxes(_state.FileBoxes);
            var claimed = FileMappingService.ClaimedPaths(_state.FileBoxes);
            var distribution = await Task.Run(() =>
                FileMappingService.Distribute(CollectImportableDesktopEntries(), boxes, claimed));
            var filed = 0;
            foreach (var (boxId, paths) in distribution.ByBox.Where(entry => look.AddedBoxes.Contains(entry.Key)))
            {
                if (!_isExiting && FindPrimaryFileBoxWindow(boxId) is { } window)
                {
                    filed += await window.AddMappingsToBoxAsync(boxId, paths);
                }
            }
            SaveNow();
            return filed;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StartupLog.Write($"作者同款归类桌面项目失败：{ex.GetType().Name}: {ex.Message}");
            return 0;
        }
        finally
        {
            _isOrganizingDesktop = false;
        }
    }

    private void ApplyAuthorLook(bool hideTaskbar, HashSet<Guid> hadBoxes, bool iconsHiddenBefore)
    {
        WriteAuthorLook(hideTaskbar, iconsHiddenBefore);
        foreach (var box in _state.FileBoxes.Where(box => !hadBoxes.Contains(box.Id)).ToList())
        {
            if (_windows.OfType<FileBoxWindow>().All(window => window.State.Id != box.Id))
            {
                ShowFileBox(box);
            }
        }
        RefreshAfterLookChange();
    }

    /// <summary>Changes the settings only; open windows follow in <see cref="RefreshAfterLookChange"/>.</summary>
    private void WriteAuthorLook(bool hideTaskbar, bool iconsHiddenBefore)
    {
        var area = System.Windows.SystemParameters.WorkArea;
        AuthorLookRules.Apply(_state, (area.Left, area.Top, area.Right, area.Bottom), hideTaskbar, WindowScreenRecovery.CurrentLayout(),
            iconsVisible: !_state.CleanDesktopEnabled, iconsHiddenBefore);
        foreach (var kind in AuthorLookRules.Kinds)
        {
            WindowScreenRecovery.CommitEditedPlacement(_state.DesktopExperience.GetComponent(kind).Placement);
        }
        foreach (var box in _state.FileBoxes.Where(box => !box.IsUnclaimedDesktop))
        {
            WindowScreenRecovery.CommitEditedPlacement(box.Placement);
        }
        if (hideTaskbar && !TopBarWindow.CanShowTrayPanel)
        {
            _state.Taskbar.FullHide = false;
        }
    }

    /// <summary>
    /// Sets the first desktop up before any card opens, so cards do not flash at their default places.
    /// </summary>
    private void PrepareFirstLayout(bool useAuthorLook)
    {
        ApplyLayoutPreset(_state.DesktopExperience);
        if (_state.FileBoxes.FirstOrDefault(box => !box.IsUnclaimedDesktop) is { } box)
        {
            // Beside the column on the right; the desktop icons start from the left.
            var column = _state.DesktopExperience.GetComponent(DesktopComponentKind.TimeDate).Placement;
            box.Placement.Left = Math.Max(System.Windows.SystemParameters.WorkArea.Left, column.Left - CardTileRules.CellGap - box.Placement.Width);
            box.Placement.Top = column.Top;
        }
        if (useAuthorLook)
        {
            // Over the standard layout, so undoing leaves a tidy desktop.
            WriteAuthorLook(hideTaskbar: true, iconsHiddenBefore: false);
            ApplyStyleSettings();
            _lastAppliedStyle = _state.Style.Clone();
        }
    }

    /// <summary>
    /// The guide places the cards before the top bar, the Dock and the taskbar have taken or freed
    /// their space; once they have, the cards are placed again for the area that is really left.
    /// </summary>
    private async Task FinishFirstLayoutAsync(bool useAuthorLook)
    {
        Action apply = useAuthorLook
            ? () => ApplyAuthorLook(hideTaskbar: true, _state.FileBoxes.Select(box => box.Id).ToHashSet(), iconsHiddenBefore: false)
            : () => ApplyLayoutPreset(_state.DesktopExperience);
        if (!useAuthorLook)
        {
            apply();
        }
        var placedFor = System.Windows.SystemParameters.WorkArea;
        // The whole start also ends this wait, in case it stopped before the bars.
        await Task.WhenAny(_barsApplied.Task, _shellModules);
        if (_isExiting)
        {
            return;
        }
        // The Dock and the top bar are new since the first time and take the look over as well.
        await ApplyUntilWorkAreaSettlesAsync(
            applyNow: useAuthorLook || System.Windows.SystemParameters.WorkArea != placedFor, apply);
        if (useAuthorLook)
        {
            await FillAddedBoxesAsync();
        }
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
