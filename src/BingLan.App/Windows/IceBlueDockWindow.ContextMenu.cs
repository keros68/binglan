using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class IceBlueDockWindow
{
    private void OpenItemMenu(DockItem item, string name, UIElement? anchor = null) =>
        BuildItemMenu(item, name, anchor).IsOpen = true;

    internal NonActivatingPopupMenu BuildItemMenu(DockItem item, string name, UIElement? anchor = null)
    {
        _windowPreview.Close();
        var menu = anchor is null
            ? CreateMenu()
            : CreateMenu(anchor, InwardMenuPlacement(CurrentEdge));
        if (item.Group is { Windows.Count: > 1 } windowGroup)
        {
            foreach (var window in windowGroup.Windows)
            {
                var captured = window;
                menu.AddItem(
                    string.IsNullOrWhiteSpace(captured.Title) ? name : captured.Title,
                    () => _ = FocusWindowFromMenuAsync(captured, name));
            }
            menu.AddSeparator();
        }

        var launchPin = item.Pinned ?? DockAppResolver.CreatePin(item, name);
        if (launchPin is not null
            && (!string.IsNullOrWhiteSpace(launchPin.ExecutablePath) || !string.IsNullOrWhiteSpace(launchPin.AppUserModelId))
            && !IsCurrentAppLaunchTarget(launchPin))
        {
            menu.AddItem("启动新实例", async () => Report(await WindowCommandService.LaunchAsync(launchPin)));
            if (item.Pinned is not null && string.IsNullOrWhiteSpace(launchPin.TargetPath)
                && string.IsNullOrWhiteSpace(launchPin.AppUserModelId)
                && LauncherElevationRules.SupportsRunAs(launchPin.ExecutablePath))
            {
                menu.AddItem("以管理员身份运行",
                    async () => Report(await WindowCommandService.LaunchAsAdministratorAsync(launchPin)));
            }
        }
        if (item.Group is { } group)
        {
            menu.AddItem(
                item.HasMultipleWindows ? $"关闭全部 {item.WindowCount} 个窗口" : "关闭窗口",
                () => Report(WindowCommandService.Close(group.Windows.Where(window => IsOnDockMonitor(window.Handle)))));
            // Ending a process can also close windows on other screens.
            if (WindowMonitor == 0 && DockQuitRules.CanOfferQuit(item, _items))
            {
                menu.AddItem("结束应用", () => _ = QuitItemFromMenuAsync(item, name));
            }
        }
        else if (WindowMonitor == 0 && DockQuitRules.CanOfferQuit(item, _items))
        {
            menu.AddItem("结束后台应用", () => _ = QuitItemFromMenuAsync(item, name));
        }

        var isPathPin = item.Pinned is { } pathPin && DockPinRules.IsPathPin(pathPin);
        if (item.Pinned is { } recycleBin && DockPinRules.IsRecycleBinPin(recycleBin))
        {
            menu.AddItem("清空回收站…", async () =>
            {
                if (_closing) return;
                var result = await RecycleBin.EmptyAsync();
                if (!_closing && result == EmptyRecycleBinResult.Failed)
                {
                    CommandFailed?.Invoke("未能清空回收站，请从 Windows 回收站重试。");
                }
            });
        }
        if (item.Pinned is { } stackPin && DockFolderStackRules.MayOpenAsStack(stackPin))
        {
            // A plain click on a folder lists its contents, so the menu keeps a direct way to open it.
            menu.AddItem("打开", async () => ReportWithAnchor(await WindowCommandService.LaunchAsync(stackPin), anchor));
        }
        var executablePath = item.LaunchTarget?.ExecutablePath
            ?? item.Pinned?.TargetPath
            ?? item.Group?.Windows
                .Select(window => window.ExecutablePath)
                .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        if (executablePath is not null
            && !DockPinRules.IsSystemPlace(executablePath)
            && !DockAppResolver.IsFrameHost(executablePath)
            && !DockAppResolver.IsPackagedPath(executablePath))
        {
            menu.AddItem(
                "打开文件位置",
                async () => Report(await Task.Run(() => WindowCommandService.OpenFileLocation(executablePath))));
        }
        var mappingPath = item.Pinned is { AppUserModelId: null } mappingPin
            && string.IsNullOrWhiteSpace(mappingPin.Arguments)
            && (string.IsNullOrWhiteSpace(mappingPin.WorkingDirectory)
                || string.Equals(mappingPin.WorkingDirectory, System.IO.Path.GetDirectoryName(mappingPin.ExecutablePath),
                    StringComparison.OrdinalIgnoreCase))
            ? mappingPin.TargetPath ?? mappingPin.ExecutablePath
            : null;
        if (mappingPath is not null && System.IO.Path.IsPathFullyQualified(mappingPath)
            && ReadFileBoxes is not null && SendToFileBox is not null)
        {
            menu.AddItem("发送到文件收纳盒…", () => OpenSendToFileBoxMenu(mappingPath, anchor));
        }

        if (menu.HasItems)
        {
            menu.AddSeparator();
        }
        if (!isPathPin && item.Pinned is { } iconPin && DockAppResolver.IconStore is { } iconStore)
        {
            menu.AddItem("更换图标…", () => ChangeIcon(item, iconPin, iconStore));
            if (iconPin.IconFile is not null)
            {
                menu.AddItem("恢复默认图标", () => SetIcon(item, iconPin, iconStore, null));
            }
        }
        if (item.Pinned is { } pinned)
        {
            menu.AddItem("从 Dock 取消固定", () =>
            {
                if (DockPinRules.Unpin(_state, DockPinRules.IdentityKey(pinned)))
                {
                    DockAppResolver.IconStore?.Delete(pinned.IconFile);
                    PinsChanged();
                }
            });
        }
        else if (launchPin is { } pin)
        {
            menu.AddItem("固定到 Dock", () =>
            {
                if (DockPinRules.Pin(_state, pin))
                {
                    PinsChanged();
                }
            });
            menu.AddItem("不在 Dock 中显示此应用", () =>
            {
                if (DockPinRules.Hide(_state, pin))
                {
                    PinsChanged();
                }
            });
        }
        menu.AddItem("Dock 设置…", () => SettingsRequested?.Invoke());
        return menu;
    }

    private void OpenSendToFileBoxMenu(string path, UIElement? anchor)
    {
        if (ReadFileBoxes is not { } read || SendToFileBox is not { } send)
        {
            return;
        }

        var boxes = read();
        if (boxes.Count == 0)
        {
            CommandFailed?.Invoke("请先新建文件收纳盒。");
            return;
        }

        var menu = anchor is null ? CreateMenu() : CreateMenu(anchor, InwardMenuPlacement(CurrentEdge));
        foreach (var (id, title) in boxes)
        {
            menu.AddItem(title, async () =>
            {
                var status = await send(id, path);
                CommandFailed?.Invoke(status);
            });
        }
        menu.IsOpen = true;
    }

    private void OnDockSurfaceRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Dispatcher.BeginInvoke(
            () =>
            {
                if (_closing || !IsVisible)
                {
                    return;
                }
                var menu = CreateMenu();
                menu.AddItem("添加到 Dock…", PickAppToPin);
                menu.AddItem("Dock 设置…", () => SettingsRequested?.Invoke());
                if (ScreenSelection is null)
                {
                    menu.AddItem("关闭冰蓝 Dock", () => HideRequested?.Invoke());
                }
                else if (ScreenSelection.IsPersistentIdentity)
                {
                    menu.AddItem("关闭此屏的 Dock", () => HideRequested?.Invoke());
                }
                menu.IsOpen = true;
            },
            DispatcherPriority.Input);
    }

    private NonActivatingPopupMenu CreateMenu(
        UIElement? placementTarget = null,
        PlacementMode placement = PlacementMode.Mouse)
    {
        InvalidatePendingInvocations();
        CloseActionHint();
        if (_openMenu is { IsOpen: true } existing)
        {
            existing.IsOpen = false;
        }
        var palette = BingLan.Core.TopBar.TopBarSearchLookRules.ResolveForDock(_style, _state);
        var menu = new NonActivatingPopupMenu(
            placementTarget ?? DockSurface,
            placement,
            darkSurface: !palette.UseDarkInk,
            palette: palette);
        menu.Opened += (_, _) =>
        {
            _menuOpen = true;
            _openMenu = menu;
            if (_magRegionExpanded)
            {
                StopMagnification(animateReturn: false);
            }
        };
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openMenu, menu))
            {
                _menuOpen = false;
                _openMenu = null;
            }
        };
        return menu;
    }
}
