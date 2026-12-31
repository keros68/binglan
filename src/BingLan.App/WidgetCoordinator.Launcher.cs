using System.Diagnostics;
using System.IO;
using System.Windows.Interop;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.TopBar;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private static readonly TimeSpan LauncherToggleDismissDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan LauncherAppCacheLifetime = TimeSpan.FromMinutes(2);
    private readonly SearchChoiceHistory _searchChoices = new();
    private readonly LauncherFileStash _launcherFileStash = new();
    private LauncherPanelWindow? _launcherPanel;
    private long? _launcherLostFocusAt;
    // 列表过期后，下次打开时先用已有结果，同时在后台刷新。图标另由 LauncherIconCache 按闲置清理。
    private Task<(DockPinnedApp Pin, string? Folder, string? Shortcut)[]>? _launcherApps;
    private Task<(DockPinnedApp Pin, string? Folder, string? Shortcut)[]>? _launcherAppsRefresh;
    private DateTimeOffset _launcherAppsAt;

    internal void ToggleLauncherPanel() => ToggleLauncherPanelForTab(targetTab: null);

    internal void ToggleLauncherPanelForTab(LauncherMainTab? targetTab)
    {
        var requestedAt = _interactiveQa ? Stopwatch.GetTimestamp() : 0;
        if (_interactiveQa) StartupLog.Write($"Launcher.Open {requestedAt} request tab={targetTab?.ToString() ?? "default"}");
        if (_isExiting || _exitRequested || !_state.LauncherEnabled || IsManualGameMode)
        {
            return;
        }
        var foreground = DockNativeMethods.GetForegroundWindow();
        if (FullScreenWatcher.IsFullScreen(foreground, excludeMaximized: true)
            || FullScreenWatcher.IsTrueFullScreenContext(foreground))
        {
            // 开机后第一次点击没反应（#74）时，用这行判断是不是被当成了全屏前台。
            StartupLog.Write($"总览卡未打开：前台窗口被判定为全屏（{ShellSurfaceNativeMethods.ClassNameOf(foreground)} · {ShellSurfaceNativeMethods.ProcessNameOf(foreground)}）");
            return;
        }
        if (_launcherPanel is { } open)
        {
            if (targetTab == LauncherMainTab.Files && !open.IsAtFilesCommonPlaces)
            {
                open.NavigateToFilesCommonPlaces();
                return;
            }
            if (targetTab == LauncherMainTab.Groups && !open.IsAtGroups)
            {
                open.NavigateToGroups();
                return;
            }
            open.Dismiss(restoreForeground: true);
            return;
        }
        if (_launcherLostFocusAt is { } dismissedAt
            && Environment.TickCount64 - dismissedAt < LauncherToggleDismissDelay.TotalMilliseconds)
        {
            _launcherLostFocusAt = null;
            StartupLog.Write("总览卡未打开：刚因失去焦点收起，这次点击视为关闭");
            return;
        }

        var monitors = MonitorCatalog.GetAll();
        var monitor = DockNativeMethods.GetCursorPos(out var cursor)
            ? monitors.FirstOrDefault(screen => screen.Bounds.ContainsPoint(cursor.X, cursor.Y))
            : null;
        monitor ??= monitors.FirstOrDefault();
        if (monitor is null)
        {
            return;
        }

        // With only two logical processors the scan competes with WPF's UI and render threads.
        // Otherwise the panel can load while ReadLauncherSnapshotAsync's cached scan runs.
        if (_launcherApps is null && Environment.ProcessorCount > 2)
        {
            _ = ReadLauncherAppsAsync();
        }

        var minimizedWindows = _state.LauncherPreferences.BackdropMode == LauncherBackdropMode.ShowDesktop
            ? LauncherDesktopBackdropService.MinimizeOtherWindows()
            : Array.Empty<nint>();

        var panel = new LauncherPanelWindow(
            ReadLauncherSnapshotAsync, OpenLauncherTarget, ReadLauncherFileBoxes,
            SendLauncherPathToFileBoxAsync, foreground, monitor, _state.LauncherAppearance, _state.Style,
            PinLauncherEntry, () => _state.LauncherGroups, ScheduleSave, () => _state.LauncherAppCategoryOverrides,
            _state.LauncherPreferences, unpinFromDock: UnpinLauncherEntry, initialTab: targetTab,
            runAsAdministrator: RunLauncherTargetAsAdministrator)
        {
            FileStash = _launcherFileStash,
            ExecuteQuickAction = ExecuteLauncherAction,
            ReadTodoTargets = ReadLauncherTodoTargets,
            CreateLinkedTodo = CreateLauncherLinkedTodo,
            SearchChoices = _searchChoices,
            LoadGroupPreviewAsync = ReadLauncherGroupPreviewAsync,
            CategoriesChanged = () => _ = RefreshResidentLaunchersAsync(categoriesOnly: true)
        };
        _launcherPanel = panel;
        if (_interactiveQa) panel.TraceQaOpening(requestedAt);
        panel.Closed += (_, _) =>
        {
            if (_launcherPanel != panel)
            {
                return;
            }
            _launcherPanel = null;
            _launcherLostFocusAt = panel.DismissedOnDeactivation ? Environment.TickCount64 : null;
            if (minimizedWindows.Count > 0 && !panel.LaunchedTarget)
            {
                LauncherDesktopBackdropService.RestoreWindows(minimizedWindows, foreground);
            }
            LauncherDesktopBackdropService.ScheduleReleaseWallpaperCache();
            ScheduleIdleMemoryTrim(WindowClosedMemoryTrimDelay);
            // Groups, hidden apps and categories may have been edited in the pop-up card.
            _ = RefreshResidentLaunchersAsync();
        };
        panel.Show();
    }

    private void SetLauncherEnabled(bool enabled)
    {
        _state.LauncherEnabled = enabled;
        if (!enabled)
        {
            _launcherPanel?.Dismiss(restoreForeground: false);
            LauncherDesktopBackdropService.ReleaseWallpaperCache();
        }
        _launcherLostFocusAt = null;
        if (_launcherMenuItem is not null)
        {
            _launcherMenuItem.Visible = enabled && !IsManualGameMode;
        }
        _dock.Apply();
        _topBar.Apply();
        ApplyResidentLauncherPreferences();
        SyncGlobalHotkeys();
        ScheduleSave();
    }

    private static readonly TimeSpan LauncherWarmUpDelay = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Scans the Start menu once the desktop has settled after startup, off the UI thread, so
    /// the first open of the overview card shows its apps at once instead of waiting about half
    /// a second for the scan. Later opens reuse the cached list as before.
    /// </summary>
    private void ScheduleLauncherWarmUp()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, dispatcher) { Interval = LauncherWarmUpDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_isExiting && !_exitRequested && _state.LauncherEnabled)
            {
                _ = ReadLauncherAppsAsync();
            }
        };
        timer.Start();
    }

    private Task<(DockPinnedApp Pin, string? Folder, string? Shortcut)[]> ReadLauncherAppsAsync()
    {
        var now = DateTimeOffset.Now;
        if (_launcherApps is null || _launcherApps.IsFaulted || _launcherApps.IsCanceled)
        {
            _launcherAppsAt = now;
            _launcherApps = ScanLauncherAppsAsync();
            return _launcherApps;
        }

        if (_launcherApps.IsCompletedSuccessfully
            && now - _launcherAppsAt >= LauncherAppCacheLifetime
            && _launcherAppsRefresh is null)
        {
            var refresh = ScanLauncherAppsAsync();
            _launcherAppsRefresh = refresh;
            var scheduler = SynchronizationContext.Current is not null
                ? TaskScheduler.FromCurrentSynchronizationContext()
                : TaskScheduler.Default;
            _ = refresh.ContinueWith(task =>
            {
                if (ReferenceEquals(_launcherAppsRefresh, refresh))
                {
                    _launcherAppsRefresh = null;
                }
                if (task.IsCompletedSuccessfully && !_isExiting && !_exitRequested)
                {
                    _launcherApps = refresh;
                    _launcherAppsAt = DateTimeOffset.Now;
                }
            }, CancellationToken.None, TaskContinuationOptions.None, scheduler);
        }

        return _launcherApps;
    }

    private static Task<(DockPinnedApp Pin, string? Folder, string? Shortcut)[]> ScanLauncherAppsAsync() =>
        Task.Run(() =>
        {
            var folders = new Dictionary<DockPinnedApp, string>();
            var shortcuts = new Dictionary<DockPinnedApp, string>();
            return DockShortcuts.ReadStartMenuApps(preserveLaunchVariants: true, folders, shortcutPaths: shortcuts,
                    includePackages: false)
                .Select(pin => (Pin: pin, Folder: folders.GetValueOrDefault(pin), Shortcut: shortcuts.GetValueOrDefault(pin)))
                .ToArray();
        });

    private nint ResolveLauncherForeground(nint current)
    {
        if (_launcherPanel is { } panel)
        {
            var panelHandle = new WindowInteropHelper(panel).Handle;
            var borrowed = DockNativeMethods.IsWindow(panel.PreviousForeground) ? panel.PreviousForeground : 0;
            return DockForegroundRules.EffectiveForeground(current, panelHandle, borrowed);
        }
        return current;
    }

    private IReadOnlyList<(Guid Id, string Title)> ReadLauncherFileBoxes()
    {
        // A folder box shows its folder and cannot receive sent items.
        return WidgetTitleRules.DestinationLabels(_state.FileBoxes
            .Where(box => !box.IsUnclaimedDesktop && box.SourceFolder is null)
            .Select(box => (box.Id, box.Title)));
    }

    private async Task<string> SendLauncherPathToFileBoxAsync(Guid id, string path)
    {
        var box = FindFileBoxWindow(id);
        if (box is null || !_state.FileBoxes.Any(item => item.Id == id))
        {
            return "该文件收纳盒已移除。";
        }

        var status = await box.AddMappingsWithStatusToBoxAsync(id, [path]);
        return _state.FileBoxes.Any(item => item.Id == id) ? status : "该文件收纳盒已移除。";
    }

    private async void OpenLauncherTarget(LauncherPanelEntry entry, bool locate, string query)
    {
        try
        {
            var candidate = entry.Candidate;
            var failure = locate
                ? await Task.Run(() => WindowCommandService.OpenFileLocation(candidate.Path))
                : entry.Pinned is { } pin
                    ? await WindowCommandService.LaunchAsync(pin)
                    : await OpenLauncherFileAsync(candidate.Path, candidate.DisplayName);
            if (failure.Succeeded && !locate && !_isExiting)
                RecordLauncherOpen(candidate, query);
            if (!failure.Succeeded && !_isExiting)
            {
                _trayIcon.ShowBalloonTip(3000, "冰蓝总览卡", failure.Message, TrayTipKind.Info);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StartupLog.WriteCrash("WidgetCoordinator.OpenLauncherTarget", exception);
            if (!_isExiting)
            {
                _trayIcon.ShowBalloonTip(3000, "冰蓝总览卡", "打开目标时发生异常。", TrayTipKind.Warning);
            }
        }
    }

    private static async Task<WindowCommandResult> OpenLauncherFileAsync(string path, string displayName)
    {
        var failure = await ShellLauncher.StartAsync(new ProcessStartInfo(path) { UseShellExecute = true });
        return failure is null
            ? new WindowCommandResult(true, string.Empty)
            : new WindowCommandResult(false, ShellLauncher.OpenFailureMessage(failure, displayName));
    }

    private void RecordLauncherOpen(TopBarSearchCandidate candidate, string query)
    {
        _state.LauncherPreferences.RecordOpen(candidate.Path);
        _searchChoices.Record(query, candidate);
        ScheduleSave();
    }

    private async void RunLauncherTargetAsAdministrator(LauncherPanelEntry entry)
    {
        try
        {
            var candidate = entry.Candidate;
            var result = entry.Pinned is { } pin
                ? await WindowCommandService.LaunchAsAdministratorAsync(pin)
                : await WindowCommandService.StartAsAdministratorAsync(candidate.Path, candidate.DisplayName);
            if (result.Succeeded && !_isExiting) RecordLauncherOpen(candidate, string.Empty);
            if (!result.Succeeded && !_isExiting)
            {
                _trayIcon.ShowBalloonTip(3000, "冰蓝总览卡", result.Message, TrayTipKind.Info);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StartupLog.WriteCrash("WidgetCoordinator.RunLauncherTargetAsAdministrator", exception);
            if (!_isExiting)
            {
                _trayIcon.ShowBalloonTip(3000, "冰蓝总览卡", "以管理员身份启动目标时发生异常。", TrayTipKind.Warning);
            }
        }
    }

    private string PinLauncherEntry(LauncherPanelEntry entry)
    {
        var pin = entry.Pinned is { } source
            ? DockPinRules.Copy(source)
            : DockPinRules.CreateFromPath(entry.Candidate.Path, entry.Candidate.DisplayName);
        if (pin is null) return "此入口无法固定到 Dock";
        if (!DockPinRules.Pin(_state.Dock, pin))
        {
            return entry.Pinned is { ExecutablePath: not null }
                ? "Dock 已固定此程序的入口" : "此入口已固定到 Dock";
        }
        ApplyDock();
        return "已固定到 Dock";
    }

    private string UnpinLauncherEntry(LauncherPanelEntry entry)
    {
        var pin = entry.Pinned ?? DockPinRules.CreateFromPath(entry.Candidate.Path, entry.Candidate.DisplayName);
        if (pin is null || !DockPinRules.Unpin(_state.Dock, DockPinRules.IdentityKey(pin)))
        {
            return "此入口不在 Dock 中";
        }
        ApplyDock();
        ScheduleSave();
        return "已从 Dock 取消固定";
    }

    // Only the Groups tab needs these saved targets before the full catalog is ready.
    // Missing paths, remote items and stale keys wait for normal resolution.
    private Task<LauncherPanelSnapshot?> ReadLauncherGroupPreviewAsync()
    {
        var members = _state.LauncherGroups.SelectMany(group => group.Members)
            .DistinctBy(member => member.Key).ToArray();
        if (members.Length == 0) return Task.FromResult<LauncherPanelSnapshot?>(null);
        var pins = _state.Dock.PinnedApps.Select(DockPinRules.Copy).ToArray();
        return Task.Run<LauncherPanelSnapshot?>(() =>
        {
            var entries = new List<LauncherPanelEntry>();
            foreach (var member in members)
            {
                var pin = member.FallbackPin;
                var path = pin is null ? member.FallbackPath : pin.TargetPath ?? pin.ExecutablePath;
                if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)
                    || !string.IsNullOrEmpty(pin?.AppUserModelId) || LauncherFileCatalog.IsRemotePath(path)
                    || !(File.Exists(path) || Directory.Exists(path))) continue;
                var entry = SavedLauncherEntry(member);
                if (entry is not null && entry.Key == member.Key) entries.Add(entry);
            }
            if (entries.Count == 0) return null;
            var dockKeys = pins.Select(DockPinRules.IdentityKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var favorites = entries.Where(e => e.Pinned is { } pin && dockKeys.Contains(DockPinRules.IdentityKey(pin))).ToArray();
            return new LauncherPanelSnapshot(entries, favorites, false);
        });
    }

    private static LauncherPanelEntry? SavedLauncherEntry(LauncherGroupMember member)
    {
        var pin = member.FallbackPin;
        if (pin is not null) return LauncherPinEntry(pin, "已保存入口", isSavedFallback: true);
        return member.FallbackPath is { } path && (Path.IsPathFullyQualified(path) || FileMappingService.IsShellEntry(path))
            ? LauncherEntry(path, member.FallbackName, "已保存入口", ClassifyLauncherPath(path), isSavedFallback: true)
            : null;
    }

    private static LauncherPanelEntry? LauncherPinEntry(DockPinnedApp pin, string source,
        bool isSavedFallback = false, string? startMenuFolder = null, string? iconSource = null)
    {
        var path = pin.TargetPath ?? pin.ExecutablePath
            ?? (pin.AppUserModelId is { } id ? DockAppResolver.AppsFolderPath(id) : null);
        return path is null ? null : LauncherEntry(path, pin.DisplayName, source,
            pin.TargetPath is null ? TopBarSearchItemKind.App : ClassifyLauncherPath(path),
            pin, isSavedFallback, startMenuFolder, iconSource);
    }

    private static LauncherPanelEntry LauncherEntry(string path, string? name, string source, TopBarSearchItemKind kind,
        DockPinnedApp? pin = null, bool isSavedFallback = false, string? startMenuFolder = null, string? iconSource = null)
    {
        var fullName = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var displayName = string.IsNullOrWhiteSpace(name) ? FileMappingService.GetDisplayName(path) : name;
        return new LauncherPanelEntry(
            new TopBarSearchCandidate(kind, displayName, fullName, path), source, pin, isSavedFallback, startMenuFolder,
            IconSource: iconSource);
    }

    private async Task<LauncherPanelSnapshot> ReadLauncherSnapshotAsync()
    {
        var pins = _state.Dock.PinnedApps.Select(DockPinRules.Copy).ToArray();
        var visibleFileBoxes = _state.FileBoxes.Where(box => !box.IsUnclaimedDesktop || _state.CleanDesktopEnabled);
        var mapped = visibleFileBoxes.SelectMany(box => box.Items.Select(item =>
            (item.Path, item.Title, Source: box.Title))).ToArray();
        var fileBoxSummaries = visibleFileBoxes.Select(box => (
            box.Id,
            box.Title,
            Items: (IReadOnlyList<(string Path, string? Title)>)box.Items.Select(item => (item.Path, (string?)item.Title)).ToArray())).ToArray();
        var quickPlaces = _state.QuickPlaces.Select(place => (place.Target, place.Name)).ToArray();
        var savedEntries = _state.LauncherGroups.SelectMany(group => group.Members)
            .Where(member => member.FallbackPath is not null || member.FallbackPin is not null)
            .DistinctBy(member => member.Key).ToArray();
        var useEverything = _state.LauncherPreferences.UseEverything;
        var showRecentFiles = _state.LauncherPreferences.ShowRecentFiles;
        var pinnedFolders = _state.LauncherPreferences.PinnedFolders.ToArray();
        // Do not cache a transient Shell timeout in the longer-lived shortcut list.
        var packages = PackagedAppCatalog.ReadAsync();
        var appsTask = ReadLauncherAppsAsync();
        return await Task.Run(async () =>
        {
            var stepStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var local = new List<LauncherPanelEntry>();
            // A mapped desktop shortcut can occur twice with different labels. Share only
            // the resolution in this snapshot and keep each source's launch metadata separate.
            var resolved = new Dictionary<string, DockPinnedApp?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, title, source) in mapped)
            {
                AddPath(path, title, source);
            }
            foreach (var (target, name) in quickPlaces)
            {
                if (QuickPlacesWindow.Resolve(target) is { Length: > 0 } path)
                {
                    AddPath(path, name, "快捷入口");
                }
            }
            foreach (var path in CollectImportableDesktopEntries())
            {
                AddPath(path, null, "桌面");
            }
            stepStarted = RecordLauncherStep("总览卡 收纳盒与桌面入口", stepStarted);
            var places = LauncherFileCatalog.BuildPlaces(fileBoxSummaries, pinnedFolders);
            stepStarted = RecordLauncherStep("总览卡 常用位置", stepStarted);
            var recent = showRecentFiles ? LauncherFileCatalog.ReadRecentFiles() : [];
            stepStarted = RecordLauncherStep("总览卡 最近使用", stepStarted);
            // Keep the original precedence for merged identities, regardless of which scan finishes first.
            var apps = await appsTask.ConfigureAwait(false);
            var packageEntries = PackagedAppCatalog.GetAvailable(packages);
            RecordLauncherStep("总览卡 等待应用列表", stepStarted);
            var favorites = pins.Select(pin => LauncherPinEntry(pin, "Dock")).OfType<LauncherPanelEntry>().ToList();
            var entries = new List<LauncherPanelEntry>(favorites);
            foreach (var (app, folder, shortcut) in apps)
            {
                if (LauncherPinEntry(app, "开始菜单", startMenuFolder: folder, iconSource: shortcut) is { } entry)
                    entries.Add(entry);
            }
            var calculator = Path.Combine(Environment.SystemDirectory, "calc.exe");
            var hasCalculator = apps.Any(app => string.Equals(app.Pin.ExecutablePath, calculator, StringComparison.OrdinalIgnoreCase));
            foreach (var app in PackagedAppRules.AdditionalApps(packageEntries, hasCalculator))
            {
                if (LauncherPinEntry(app, "开始菜单") is { } entry) entries.Add(entry);
            }
            entries.AddRange(local);
            if (savedEntries.Length > 0)
            {
                var indexed = entries.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
                foreach (var saved in savedEntries)
                {
                    if (!indexed.Contains(saved.Key) && SavedLauncherEntry(saved) is { } entry) entries.Add(entry);
                }
            }
            return new LauncherPanelSnapshot(entries, favorites, useEverything, places, recent);

            void AddPath(string path, string? name, string source)
            {
                if (!Path.IsPathFullyQualified(path) && !FileMappingService.IsShellEntry(path))
                {
                    return;
                }
                if (Path.IsPathFullyQualified(path) && FileMappingService.IsLauncherName(Path.GetFileName(path)))
                {
                    if (!resolved.TryGetValue(path, out var original))
                        resolved[path] = original = DockShortcuts.CreatePin(path);
                    if (original is not null)
                    {
                        var pin = DockPinRules.Copy(original);
                        if (!string.IsNullOrWhiteSpace(name)) pin.DisplayName = name;
                        var iconSource = Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? path : null;
                        if (LauncherPinEntry(pin, source, iconSource: iconSource) is { } entry) local.Add(entry);
                        return;
                    }
                }
                local.Add(LauncherEntry(path, name, source, ClassifyLauncherPath(path)));
            }
        });
    }

    // 总览卡载入各段超过阈值时写入 stall.log，用来判断打开慢在哪一步。
    private static long RecordLauncherStep(string name, long startedAt)
    {
        UiDiagnostics.RecordSpan(name, System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
        return System.Diagnostics.Stopwatch.GetTimestamp();
    }

    private static TopBarSearchItemKind ClassifyLauncherPath(string path) =>
        FileMappingService.IsShellEntry(path)
        || Path.EndsInDirectorySeparator(path)
        || (!LauncherFileCatalog.IsRemotePath(path) && Directory.Exists(path))
            ? TopBarSearchItemKind.Folder
            : TopBarSearchItemKind.File;

}
