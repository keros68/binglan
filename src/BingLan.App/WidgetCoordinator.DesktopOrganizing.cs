using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private FileBoxState? EnsureUnclaimedDesktopBox()
    {
        if (!_state.CleanDesktopEnabled)
        {
            return null;
        }

        var box = _state.FileBoxes.FirstOrDefault(box => box.IsUnclaimedDesktop);
        if (box is null)
        {
            var offset = (_state.FileBoxes.Count % 5) * 24;
            box = new FileBoxState
            {
                IsUnclaimedDesktop = true,
                Title = UnclaimedDesktopRules.Title,
                Placement = new WindowPlacement
                {
                    Left = 432 + offset,
                    Top = 92 + offset,
                    Width = 366,
                    Height = 306
                }
            };
            UseSharedLook(box.Appearance);
            _state.FileBoxes.Add(box);
        }
        return box;
    }

    private void SetCleanDesktopPreference(bool enabled)
    {
        if (_state.CleanDesktopEnabled == enabled)
        {
            return;
        }

        _fileBoxAutomationRevision++;
        _state.CleanDesktopEnabled = enabled;
        _unclaimedDesktopNeedsScan = enabled;
        _unclaimedHighlightPaths.Clear();
        SyncUnclaimedDesktopWindow();
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
        ApplyFileBoxAutomation();
        _settingsWindow?.RefreshWidgetsAfterGroupChange(null);
        ScheduleSave();
    }

    /// <summary>
    /// Updates file-box mappings and watched folders after startup, watcher notices or box changes.
    /// Filesystem checks run off the UI thread.
    /// </summary>
    private async Task SweepGoneFileMappings()
    {
        if (_isExiting || !UnclaimedDesktopRules.IsAutomationEffective(_state))
        {
            return;
        }
        if (_isSweepingGoneMappings)
        {
            _sweepGoneAgain = true;
            return;
        }
        _isSweepingGoneMappings = true;
        try
        {
            do
            {
                _sweepGoneAgain = false;
                // Renamed originals keep their mappings instead of being cleared as gone.
                await FollowExternalRenamesAsync();
                foreach (var window in _windows.OfType<FileBoxWindow>().Where(window => window.Tabs.Any(tab =>
                    tab.Items.Any(item => IsUncertainFileMappingPath(item.Path)))))
                {
                    window.SetOperationStatus("目录已更换或暂时无法读取，请核对文件映射");
                }
                var revision = _fileBoxAutomationRevision;
                var items = _state.FileBoxes.Where(box => !box.IsUnclaimedDesktop)
                    .SelectMany(box => box.Items).Select(item => (item.Id, item.Path)).ToArray();
                var excluded = _state.FileBoxes.SelectMany(box => box.AutoCollectExcludedPaths).Distinct().ToArray();
                // Mappings mid-way through a rename chain are not gone yet.
                var goneCandidates = items.Where(item => !IsRenameInFlight(item.Path) && !IsUncertainFileMappingPath(item.Path)).ToArray();
                var goneExclusionCandidates = excluded.Where(path => !IsRenameInFlight(path) && !IsUncertainFileMappingPath(path)).ToArray();
                var readDesktop = _state.CleanDesktopEnabled;
                var (gonePaths, parents, desktop, goneExclusions) = await Task.Run(() =>
                {
                    var desktop = readDesktop ? FileMappingService.ReadDesktopEntries(DesktopDirectories()) : null;
                    return (FileMappingService.CollectGonePaths(goneCandidates),
                        FileMappingService.CollectExistingParentDirectories(items.Select(item => item.Path)),
                        desktop,
                        FileMappingService.CollectGoneAutoCollectionExclusions(goneExclusionCandidates));
                });
                if (_isExiting || !UnclaimedDesktopRules.IsAutomationEffective(_state))
                {
                    return;
                }
                if (revision != _fileBoxAutomationRevision)
                {
                    continue;
                }

                if (FileMappingService.RemoveAutoCollectionExclusions(_state.FileBoxes, goneExclusions) > 0)
                {
                    ScheduleSave();
                }

                if (gonePaths.Count > 0)
                {
                    foreach (var box in _windows.OfType<FileBoxWindow>())
                    {
                        var clearedHere = box.RemoveGoneMappings(gonePaths);
                        if (clearedHere > 0)
                        {
                            box.SetOperationStatus($"已自动移除 {clearedHere} 项已失效映射");
                        }
                    }
                }
                _mappingWatcher.UpdateWatchedDirectories(parents);
                if (_state.CleanDesktopEnabled && desktop is not null)
                {
                    RefreshUnclaimedDesktopMappings(desktop);
                }
            }
            while (_sweepGoneAgain && !_isExiting);
        }
        finally
        {
            _isSweepingGoneMappings = false;
        }
    }

    // Win32 desktops share the same known folders. Tests can supply isolated roots per coordinator.
    internal string[]? DesktopRoots { private get; init; }

    private string[] DesktopDirectories() => DesktopRoots ??
    [
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
    ];

    private IReadOnlyList<string> CollectImportableDesktopEntries() =>
        FileMappingService.EnumerateDirectChildren(DesktopDirectories());

    /// <summary>
    /// Turns file-box automation on or off and applies it: on starts watching the mapped
    /// folders and the desktops, off tears every watcher down so the feature costs nothing.
    /// </summary>
    private void SetFileBoxAutomation(bool enabled)
    {
        if (_state.FileBoxAutomationEnabled == enabled)
        {
            return;
        }

        _fileBoxAutomationRevision++;
        _state.FileBoxAutomationEnabled = enabled;
        _state.FileBoxAutoCollectHintShown = true;
        ApplyFileBoxAutomation();
        ScheduleSave();
    }

    private void ApplyFileBoxAutomation()
    {
        if (UnclaimedDesktopRules.IsAutomationEffective(_state))
        {
            _mappingWatcher.UpdateImportDirectories(DesktopDirectories().Where(path => path.Length > 0));
            // The sweep establishes the watched folders and clears anything already gone.
            _mappingWatcher.RequestSweep();
        }
        else
        {
            _mappingWatcher.UpdateImportDirectories([]);
            _mappingWatcher.UpdateWatchedDirectories([]);
        }
    }

    /// <summary>
    /// Imports items that appeared on the desktop while the app was running into the boxes
    /// that already exist (custom collect rules and the category boxes). No new boxes are
    /// created and partial downloads are skipped; they arrive when renamed to the final
    /// name. Runs off the watcher; the scan stays off the UI thread.
    /// </summary>
    private async Task<IReadOnlySet<string>> ImportNewDesktopEntries(IReadOnlyList<string> paths)
    {
        if (_isExiting || !UnclaimedDesktopRules.IsAutomationEffective(_state))
        {
            return System.Collections.Frozen.FrozenSet<string>.Empty;
        }
        // A renamed desktop item already mapped in a box stays there instead of arriving as new.
        await FollowExternalRenamesAsync();
        var revision = _fileBoxAutomationRevision;
        var prepared = await Task.Run(() => FileMappingService.PrepareAutomaticDesktopEntries(paths));
        if (_isExiting || !UnclaimedDesktopRules.IsAutomationEffective(_state) || revision != _fileBoxAutomationRevision)
        {
            return System.Collections.Frozen.FrozenSet<string>.Empty;
        }
        if (_state.CleanDesktopEnabled)
        {
            _mappingWatcher.RequestSweep();
        }
        if (prepared.Entries.Count == 0 || !UnclaimedDesktopRules.ShouldAutoCollectIntoOrdinaryBoxes(_state))
        {
            return prepared.TemporarilyHiddenPaths;
        }

        // Route and commit together on the UI thread after the filesystem checks finish.
        var boxes = ScreenProfileAccessor.FilterPrimaryFileBoxes(_state.FileBoxes);
        var distribution = FileMappingService.DistributePreparedAutomatically(prepared, boxes, _state.FileBoxes);
        foreach (var (boxId, candidates) in distribution.ByBox)
        {
            if (FindPrimaryFileBoxWindow(boxId) is { } boxWindow)
            {
                var added = boxWindow.AddPreparedAutomaticMappingsToBox(boxId, candidates);
                if (added > 0)
                {
                    boxWindow.SetOperationStatus($"已自动收纳 {added} 项新桌面项目");
                }
            }
            else if (_state.CleanDesktopEnabled
                && FileMappingService.AddPrepared(boxes.First(box => box.Id == boxId), candidates, explicitImport: false) > 0)
            {
                // The saved primary layout can exist while its display is disconnected.
                ScheduleSave();
            }
        }
        return prepared.TemporarilyHiddenPaths;
    }

    /// <summary>
    /// The "自动整理" button of one box. Only the unclaimed desktop view triggers the full
    /// desktop setup (tray "一键整理桌面"). A regular box — including the active tab of a
    /// grouped multi-tab box — operates strictly on <c>window.State</c>: if it has collect
    /// rules or a category, it takes only what its own rules match and clears its own gone
    /// mappings; if it has no collect rules, it only cleans its own confirmed-gone mappings.
    /// </summary>
    private async Task OrganizeFromBoxAsync(FileBoxWindow window)
    {
        var activeTab = window.State;
        var plan = FileMappingService.PlanSingleBoxOrganize(activeTab);
        if (plan.Action == SingleBoxOrganizeAction.FullDesktop)
        {
            await OrganizeDesktopAsync();
            return;
        }
        if (_isOrganizingDesktop)
        {
            return;
        }

        _isOrganizingDesktop = true;
        try
        {
            await FollowExternalRenamesAsync();
            if (_isExiting) return;
            UpdateUncertainFileMappings();
            CaptureAll();
            var items = activeTab.Items.Where(item => !IsUncertainFileMappingPath(item.Path))
                .Select(item => (item.Id, item.Path)).ToArray();
            var gonePaths = await Task.Run(() => FileMappingService.CollectGonePaths(items));
            if (_isExiting)
            {
                return;
            }
            var cleared = gonePaths.Count > 0 ? window.RemoveGoneMappings(gonePaths, activeTab.Id) : 0;

            if (plan.Action == SingleBoxOrganizeAction.ActiveBoxCleanOnly)
            {
                if (cleared > 0)
                {
                    SaveNow();
                }
                window.SetOperationStatus(cleared > 0
                    ? $"已清除 {cleared} 项已失效映射；本盒未设置收纳规则，可在设置中配置规则或用托盘“一键整理桌面”整理全部"
                    : "本盒未设置收纳规则，可在设置中配置规则或用托盘“一键整理桌面”整理全部");
                return;
            }

            var boxes = ScreenProfileAccessor.FilterPrimaryFileBoxes(_state.FileBoxes);
            var claimed = FileMappingService.ClaimedPaths(_state.FileBoxes);
            var distribution = await Task.Run(() =>
                FileMappingService.Distribute(CollectImportableDesktopEntries(), boxes, claimed));
            if (_isExiting)
            {
                return;
            }
            var (mine, elsewhere) = FileMappingService.SliceForBoxes(distribution, plan.TargetBoxIds);
            var added = 0;
            foreach (var (boxId, paths) in mine)
            {
                added += await window.AddMappingsToBoxAsync(boxId, paths);
            }

            SaveNow();
            var status = $"整理完成：新增 {added} 项";
            if (cleared > 0)
            {
                status += $"；清除 {cleared} 项已失效映射";
            }
            if (elsewhere > 0)
            {
                status += $"；另有 {elsewhere} 项不属于本盒，可用托盘“一键整理桌面”整理全部";
            }
            window.SetOperationStatus(status);
        }
        catch (Exception ex)
        {
            window.SetOperationStatus("整理未完成");
            StartupLog.Write($"自动整理单个收纳盒失败：{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _isOrganizingDesktop = false;
        }
    }

    private async Task OrganizeDesktopAsync()
    {
        if (_isOrganizingDesktop)
        {
            return;
        }

        _isOrganizingDesktop = true;
        try
        {
            await FollowExternalRenamesAsync();
            if (_isExiting) return;
            UpdateUncertainFileMappings();
            CaptureAll();
            var boxes = ScreenProfileAccessor.FilterPrimaryFileBoxes(_state.FileBoxes);
            var items = boxes.SelectMany(box => box.Items).Where(item => !IsUncertainFileMappingPath(item.Path))
                .Select(item => (item.Id, item.Path)).ToArray();
            var gonePaths = await Task.Run(() => FileMappingService.CollectGonePaths(items));
            if (_isExiting)
            {
                return;
            }
            var cleared = 0;
            if (gonePaths.Count > 0)
            {
                foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box)))
                {
                    cleared += box.RemoveGoneMappings(gonePaths);
                }
            }

            var claimed = FileMappingService.ClaimedPaths(_state.FileBoxes);
            var distribution = await Task.Run(() =>
                FileMappingService.Distribute(CollectImportableDesktopEntries(), boxes, claimed));

            var added = 0;
            var created = 0;
            var left = 0;
            foreach (var (boxId, paths) in distribution.ByBox)
            {
                if (FindPrimaryFileBoxWindow(boxId) is { } boxWindow)
                {
                    added += await boxWindow.AddMappingsToBoxAsync(boxId, paths);
                }
            }

            // Items no box collects go to the original category boxes, created as needed.
            foreach (var category in new[]
                     {
                         DesktopGroupCategory.Applications,
                         DesktopGroupCategory.Folders,
                         DesktopGroupCategory.Files
                     })
            {
                if (!distribution.Unclaimed.TryGetValue(category, out var paths) || paths.Count == 0)
                {
                    continue;
                }
                if (_state.DismissedDesktopCategories.Contains(category))
                {
                    left += paths.Count;
                    continue;
                }

                FileBoxWindow window;
                var state = _state.FileBoxes.FirstOrDefault(
                    box => ScreenProfileAccessor.IsPrimary(box.ScreenKey) &&
                           !box.IsUnclaimedDesktop &&
                           box.DesktopCategory == DesktopGroupCategory.None &&
                           box.SourceFolder is null &&
                           box.Items.Count == 0 &&
                           box.CollectExtensions.Count == 0 &&
                           !box.CollectFolders &&
                           WidgetTitleRules.IsDefaultFileBoxTitle(box.Title));
                if (state is null)
                {
                    state = CreateCategorizedFileBox(category);
                    _state.FileBoxes.Add(state);
                    window = ShowFileBox(state);
                    created++;
                }
                else
                {
                    window = FindPrimaryFileBoxWindow(state.Id)!;
                    if (window.State.Id == state.Id)
                    {
                        window.AssignDesktopCategory(category, GetCategoryTitle(category));
                    }
                    else
                    {
                        state.DesktopCategory = category;
                        state.Title = GetCategoryTitle(category);
                        window.RefreshTabStripItems();
                    }
                }

                added += await window.AddMappingsToBoxAsync(state.Id, paths);
            }

            MoveSystemPlacesToFolderBox();
            SaveNow();
            var status = $"整理完成：新增 {added} 项，创建 {created} 个分类盒";
            if (cleared > 0)
            {
                status += $"；清除 {cleared} 项已失效映射";
            }
            if (left > 0)
            {
                // Deleted category boxes stay deleted; a box with a collect rule takes them.
                status += $"；{left} 项的分类盒已删除，留在桌面（可给文件收纳盒设置收集规则）";
            }
            foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box)))
            {
                box.SetOperationStatus(status);
            }
            // Hiding the original icons is a separate setting, so the result says where it is
            // while that setting is off.
            var hint = _state.CleanDesktopEnabled
                ? string.Empty
                : "桌面上的原图标仍会显示；在设置的“桌面方案”页开启“隐藏 Windows 桌面图标”后可只显示文件收纳盒。";
            _trayIcon.ShowBalloonTip(
                6000,
                "桌面归类完成",
                $"新增 {added} 项，创建 {created} 个分类盒"
                + (cleared > 0 ? $"，清除 {cleared} 项已失效映射" : string.Empty)
                + $"。{hint}",
                TrayTipKind.Info);
        }
        catch (Exception ex)
        {
            foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box)))
            {
                box.SetOperationStatus("整理未完成");
            }
            _trayIcon.ShowBalloonTip(
                3500,
                "桌面归类未完成",
                ex.Message,
                TrayTipKind.Warning);
        }
        finally
        {
            _isOrganizingDesktop = false;
            if (_state.CleanDesktopEnabled)
            {
                _mappingWatcher.RequestSweep();
            }
        }
    }

    // This PC, the Recycle Bin, Downloads and the desktop folder are places, so they live in
    // the folder box: the desktop-folder category box, or a box that collects folders.
    private (FileBoxWindow Window, FileBoxState Tab)? FolderBoxTarget()
    {
        foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box)))
        {
            if (box.Tabs.FirstOrDefault(tab => tab.DesktopCategory == DesktopGroupCategory.Folders) is { } catTab)
            {
                return (box, catTab);
            }
        }
        foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box)))
        {
            if (box.Tabs.FirstOrDefault(tab => tab.CollectFolders) is { } collectTab)
            {
                return (box, collectTab);
            }
        }
        return null;
    }

    private void MoveSystemPlacesToFolderBox()
    {
        if (FolderBoxTarget() is not { } target)
        {
            return;
        }
        foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box)).ToList())
        {
            box.MoveSystemPlacesToTab(target.Window, target.Tab);
        }
    }

    private FileBoxState CreateCategorizedFileBox(DesktopGroupCategory category)
    {
        var index = category switch
        {
            DesktopGroupCategory.Applications => 0,
            DesktopGroupCategory.Folders => 1,
            DesktopGroupCategory.Files => 2,
            _ => 0
        };
        var state = new FileBoxState
        {
            Title = GetCategoryTitle(category),
            DesktopCategory = category,
            Placement = new WindowPlacement
            {
                Left = 432 + (index * 390),
                Top = 92,
                Width = 366,
                Height = 306
            }
        };
        UseSharedLook(state.Appearance);
        return state;
    }

    private static string GetCategoryTitle(DesktopGroupCategory category) => category switch
    {
        DesktopGroupCategory.Applications => "软件与快捷入口",
        DesktopGroupCategory.Folders => "桌面文件夹",
        DesktopGroupCategory.Files => "桌面文件",
        _ => WidgetTitleRules.DefaultFileBoxTitle
    };
}
