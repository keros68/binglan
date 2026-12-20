using System.Diagnostics;
using System.IO;
using System.Windows;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Themes;
using BingLan.Core.Dock;
using BingLan.Core.Themes;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private void Backup()
    {
        CaptureAll();
        try
        {
            var path = _store.CreateBackup(_state);
            _trayIcon.ShowBalloonTip(
                2500,
                "备份完成",
                $"已保存到 {path}",
                TrayTipKind.Info);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ReportSaveFailure(exception);
        }
    }

    private static Version AppVersion =>
        typeof(WidgetCoordinator).Assembly.GetName().Version ?? new Version(0, 1, 0);

    private static ThemeArea WorkArea()
    {
        var area = SystemParameters.WorkArea;
        return new ThemeArea(area.Left, area.Top, area.Width, area.Height);
    }

    private string ExportTheme(string path, string themeName)
    {
        CaptureAll();
        var package = ThemeRules.Export(_state, themeName, WorkArea(), AppVersion);
        var preview = ThemePreviewRenderer.Render(package);
        var icons = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (_, entry, iconFile) in ThemeRules.IconSources(_state))
        {
            if (_iconStore.ReadPng(iconFile) is { } bytes)
            {
                icons[entry] = bytes;
            }
        }

        bool previewWritten;
        using (var stream = File.Create(path))
        {
            previewWritten = ThemeArchive.Write(stream, package, preview, icons);
        }
        var iconCount = package.Bindings.Apps.Count(binding => binding.IconEntry is not null);
        var message = $"已导出主题“{package.Manifest.Name}”：{package.Tokens.Components.Count} 个组件，{package.Bindings.Apps.Count} 个 Dock 应用槽位";
        if (iconCount > 0)
        {
            message += $"，{iconCount} 个自定义图标";
        }
        return previewWritten ? message : message + "；预览图未能生成，主题包不含预览图";
    }

    private static ThemeReadResult ReadTheme(string path)
    {
        using var stream = File.OpenRead(path);
        return ThemeArchive.Read(stream, AppVersion);
    }

    private async Task<ThemeImportOutcome> ImportThemeAsync(string path)
    {
        var read = ReadTheme(path);
        if (read.Package is not { } package)
        {
            return new ThemeImportOutcome(false, read.Error, []);
        }

        var resolver = await Task.Run(ThemeAppResolver.Create);
        var bindings = ThemeRules.ResolveBindings(package.Bindings, resolver.Resolve);

        CaptureAll();
        _store.CreateBackup(_state, allowWhenReloadRequired: false);
        ThemeRules.ApplyVisuals(package, _state.DesktopExperience, WorkArea(), WindowScreenRecovery.CurrentLayout());
        foreach (var item in package.Layout.Components)
        {
            WindowScreenRecovery.CommitEditedPlacement(_state.DesktopExperience.GetComponent(item.Kind).Placement);
        }
        ApplyDesktopExperience(_state.DesktopExperience);
        var taskbarBefore = _state.Taskbar.Mode;
        ThemeRules.ApplyStyle(package, _state.Style, _state.Taskbar);
        ApplyStyleSettings();
        _lastAppliedStyle = _state.Style.Clone();
        if (_state.Taskbar.Mode != taskbarBefore)
        {
            _ = ApplyTaskbarModeAsync();
            _settingsWindow?.RefreshTaskbarSettings();
        }

        _pendingThemeIcons = read.Icons ?? new Dictionary<string, byte[]>();
        // The replaced pins' icons stay on disk: the backup just made still refers to them.
        // Each import adds at most MaximumIcons small files; prune unreferenced ones if
        // repeated imports ever make the folder matter.
        for (var index = 0; index < bindings.Resolved.Count; index++)
        {
            bindings.Resolved[index].IconFile = SaveThemeIcon(bindings.ResolvedIconEntries[index]);
        }
        _state.Dock.IsEnabled = package.Bindings.DockEnabled;
        _state.Dock.VisibilityMode = package.Bindings.DockVisibility;
        // Pinned folders and files are personal and not part of a theme; they stay.
        _state.Dock.PinnedApps = bindings.Resolved
            .Concat(_state.Dock.PinnedApps.Where(DockPinRules.IsPathPin))
            .ToList();
        ThemeRules.ApplyTopBar(package, _state.TopBar);
        _topBar.Apply();
        _ = SyncTopBarDesktopIconsSuppressionAsync();
        _dock.Apply();
        RefreshInformationCardVisibility();
        UpdateSamplingMode();
        SaveNow();
        _settingsWindow?.RefreshDockSettings();
        _settingsWindow?.RefreshTopBarSettings();

        var message = $"已应用主题“{package.Manifest.Name}”，原设置已备份";
        if (bindings.Missing.Count == 0)
        {
            return new ThemeImportOutcome(true, message, []);
        }

        message += "；本机未找到："
            + string.Join("、", bindings.Missing.Select(binding =>
                binding.DisplayName.Length > 0 ? binding.DisplayName : AppSlotCatalog.GetName(binding.Slot)))
            + "，可在绑定向导或 Dock 页手动添加";
        var missingSlots = bindings.Missing
            .Select(binding => new ThemeMissingSlot(binding, package.Bindings.Apps.IndexOf(binding)))
            .ToList();
        return new ThemeImportOutcome(true, message, missingSlots);
    }

    private string? SaveThemeIcon(string? entry) =>
        entry is not null && _pendingThemeIcons.TryGetValue(entry, out var bytes)
            ? _iconStore.SaveFromPng(bytes)
            : null;

    /// <summary>Pins the app the binding wizard picked for one missing slot, at that
    /// slot's original position among the theme's dock bindings.</summary>
    private BindOutcome PinBoundApp(ThemeAppBinding binding, string executablePath, int originalIndex)
    {
        if (!string.Equals(Path.GetExtension(executablePath), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new BindOutcome(false, "只能绑定应用程序（.exe）或指向应用程序的快捷方式");
        }

        var app = DockPinRules.CreateFromExecutable(executablePath);
        if (app is null)
        {
            return new BindOutcome(false, "无法识别所选应用");
        }
        app.DisplayName = binding.DisplayName.Length > 0
            ? binding.DisplayName
            : DockAppResolver.GetFileDescription(executablePath) ?? app.DisplayName;

        var index = originalIndex >= 0
            ? Math.Min(originalIndex, _state.Dock.PinnedApps.Count)
            : _state.Dock.PinnedApps.Count;
        if (!DockPinRules.Pin(_state.Dock, app, index))
        {
            return new BindOutcome(false, $"{app.DisplayName} 已在 Dock 中");
        }

        app.IconFile = SaveThemeIcon(binding.IconEntry);
        _dock.Apply();
        SaveNow();
        _settingsWindow?.RefreshDockSettings();
        return new BindOutcome(true, $"已将 {app.DisplayName} 绑定到“{AppSlotCatalog.GetName(binding.Slot)}”槽位");
    }

    private void RestoreBackupAndRestart(string backupPath)
    {
        if (!TryLaunchBeforeExit(() =>
        {
            var executable = Environment.ProcessPath ?? throw new IOException("找不到当前程序，未开始恢复。");
            var startInfo = new ProcessStartInfo(executable) { UseShellExecute = false };
            foreach (var argument in _launchArguments.Append(App.WaitForPreviousInstanceSwitch))
            {
                startInfo.ArgumentList.Add(argument);
            }
            startInfo.Environment[App.RestoreConfirmationVariable] = _store.ScheduleRestore(backupPath, _state);
            using var child = Process.Start(startInfo) ?? throw new IOException("未能重新启动，已保留当前设置。");
        }, restoring: true))
        {
            throw new IOException("当前设置未能保存，未开始恢复。请先备份本次修改。");
        }
        _exitWithoutSaving = _store.RequiresReloadBeforeSaving;
        _ = ExitAfterSaveAsync();
    }

    private static bool EvaluateHostUnexpectedlyElevated() =>
        ProcessElevationWarningRules.ShouldWarnElevatedHost(
            Environment.IsPrivilegedProcess,
            ShellSurfaceNativeMethods.GetExplorerElevationStatus());

    private bool RefreshHostUnexpectedlyElevated()
    {
        _isHostUnexpectedlyElevated = EvaluateHostUnexpectedlyElevated();
        if (_elevatedModeMenuItem is not null)
        {
            _elevatedModeMenuItem.Visible = _isHostUnexpectedlyElevated;
        }
        return _isHostUnexpectedlyElevated;
    }

    private async Task<string?> RestartUnelevatedAsync()
    {
        if (_restartingUnelevated || _isExiting)
        {
            return null;
        }
        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable))
        {
            return ProcessElevationWarningRules.RestartFailedMessage;
        }

        _restartingUnelevated = true;
        string? handoffPath = null;
        try
        {
            if (!TrySaveNow())
            {
                return ProcessElevationWarningRules.RestartSaveFailedMessage;
            }

            Directory.CreateDirectory(_store.DataDirectory);
            handoffPath = Path.Combine(_store.DataDirectory, $"handoff-{Guid.NewGuid():N}.status");
            var args = _launchArguments
                .Append(App.WaitForPreviousInstanceSwitch)
                .Append($"{App.WaitForPreviousPidSwitchPrefix}{Environment.ProcessId}")
                .Append($"{App.UnelevatedHandoffSwitchPrefix}{handoffPath}")
                .Select(arg => arg.Contains(' ') ? $"\"{arg}\"" : arg);
            var arguments = string.Join(" ", args);

            var launched = await ShellSurfaceNativeMethods.TryLaunchUnelevatedViaExplorerAsync(
                executable,
                arguments,
                timeoutMs: 5000);
            if (!launched)
            {
                return ProcessElevationWarningRules.RestartFailedMessage;
            }

            var handoffStatus = await WaitForHandoffStatusAsync(handoffPath, timeoutMs: 5000);
            if (string.Equals(handoffStatus, "normal", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryPrepareExit(interactive: false)) return ProcessElevationWarningRules.RestartSaveFailedMessage;
                await ExitAfterSaveAsync();
                return null;
            }
            if (string.Equals(handoffStatus, "elevated", StringComparison.OrdinalIgnoreCase))
            {
                return ProcessElevationWarningRules.RestartStillElevatedMessage;
            }
            return ProcessElevationWarningRules.RestartUnconfirmedMessage;
        }
        finally
        {
            if (handoffPath is not null)
            {
                try
                {
                    if (File.Exists(handoffPath))
                    {
                        File.Delete(handoffPath);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Debug.WriteLine($"清理降权重启握手文件失败：{exception}");
                }
            }
            _restartingUnelevated = false;
        }
    }

    private static async Task<string?> WaitForHandoffStatusAsync(string handoffPath, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            if (File.Exists(handoffPath))
            {
                try
                {
                    var text = File.ReadAllText(handoffPath).Trim();
                    if (!string.IsNullOrEmpty(text))
                    {
                        return text;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // File may still be flushing; retry briefly.
                }
            }

            if (Environment.TickCount64 >= deadline)
            {
                return null;
            }
            await Task.Delay(80);
        }
    }

    private void OpenDataDirectory()
    {
        Directory.CreateDirectory(_store.DataDirectory);
        Process.Start(new ProcessStartInfo(_store.DataDirectory) { UseShellExecute = true });
    }

    private DiagnosticEnvironmentSnapshot BuildDiagnosticEnvironmentSnapshot()
    {
        var liveMonitors = MonitorCatalog.GetAll();
        var monitorInfos = new List<DiagnosticMonitorInfo>(liveMonitors.Count);
        for (var i = 0; i < liveMonitors.Count; i++)
        {
            var m = liveMonitors[i];
            monitorInfos.Add(new DiagnosticMonitorInfo(
                Index: i + 1,
                IsPrimary: m.IsPrimary,
                Width: m.Bounds.Width,
                Height: m.Bounds.Height,
                DpiPercent: (int)(m.Dpi * 100 / 96),
                WorkLeft: m.WorkingArea.Left,
                WorkTop: m.WorkingArea.Top,
                WorkWidth: m.WorkingArea.Width,
                WorkHeight: m.WorkingArea.Height));
        }

        var match = DesktopModeRules.Match(_state.Dock, _state.Taskbar, _state.TopBar);
        var modeName = match.Mode switch
        {
            DesktopMode.AppleStyle => "通透苹果桌面",
            DesktopMode.IceBlueHybrid => "冰蓝经典",
            _ => "原生桌面"
        };
        var modeSummary = match.Differences.Count == 0
            ? modeName
            : $"{modeName}（自定义 {match.Differences.Count} 项）";

        var dockSummary = !_state.Dock.IsEnabled
            ? "关"
            : $"{_state.Dock.Edge}/{_state.Dock.VisibilityMode}" +
              (_state.Dock.ReleaseWhenMaximized ? "/最大化让位" : string.Empty) +
              (_state.Dock.ShowRunningPinsSeparately ? "/运行时移到运行区" : "/运行时原位显示");
        for (var i = 0; i < liveMonitors.Count; i++)
        {
            if (_dock.DescribeLayout(liveMonitors[i].MonitorHandle) is { } layout)
                dockSummary += $" [屏{i + 1} {layout}]";
        }

        var taskbarSummary = _taskbarFullHide.IsActive
            ? "完全隐藏(运行中)"
            : _state.Taskbar.FullHide
                ? $"完全隐藏(未生效:{ReadTaskbarFullHideStatus().Status})"
                : string.IsNullOrEmpty(_taskbar.Problem)
                    ? $"{_state.Taskbar.Mode}(当前:{_taskbar.ActiveMode})"
                    : $"{_state.Taskbar.Mode}(当前:{_taskbar.ActiveMode}，异常:{_taskbar.Problem})";

        var topBarSummary = !_state.TopBar.IsEnabled
            ? "关"
            : $"{_state.TopBar.DisplayMode}/{_state.TopBar.VisibilityMode}";

        var cleanDesktopSummary = _state.CleanDesktopEnabled
            ? $"开(未归类={(_state.UnclaimedDesktopEnabled ? "开" : "关")})"
            : "关";

        var multiScreenEnabled = _state.MultiScreen?.IsEnabled == true;
        var savedScreenCount = _state.MultiScreen?.Screens.Count ?? 0;
        var multiScreenSummary = multiScreenEnabled
            ? $"每屏独立(档案:{savedScreenCount})"
            : "共用桌面";

        return new DiagnosticEnvironmentSnapshot(
            AppVersion: StartupLog.BuildVersion,
            OsVersion: RuntimeDiagnostics.ReadOsVersionDescription(),
            Is64BitProcess: Environment.Is64BitProcess,
            CultureName: System.Globalization.CultureInfo.CurrentCulture.Name,
            OemCodePage: System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage,
            IsElevated: Environment.IsPrivilegedProcess,
            ElevatedHelperEnabled: _state.Dock.AllowElevatedWindowControl,
            ElevatedHelperRunning: _dock.IsElevatedHelperRunning,
            IsRemoteSession: TaskbarNativeMethods.GetSystemMetrics(TaskbarNativeMethods.SmRemoteSession) != 0,
            InteractiveQa: _interactiveQa,
            CapturedAt: DateTimeOffset.Now,
            Monitors: monitorInfos,
            DesktopModeSummary: modeSummary,
            DockSummary: dockSummary,
            TaskbarSummary: taskbarSummary,
            TopBarSummary: topBarSummary,
            CleanDesktopSummary: cleanDesktopSummary,
            MultiScreenSummary: multiScreenSummary,
            GameModeActive: IsGameModeActive,
            DetailedRecordingEnabled: RuntimeDiagnostics.IsDetailedRecordingEnabled,
            ActiveWidgetCount: _windows.Count,
            FileBoxCount: _state.FileBoxes.Count);
    }
}
