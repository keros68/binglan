using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.App.TopBar;
using BingLan.App.Tray;
using BingLan.Core.Dock;
using BingLan.Core.TopBar;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    /// <summary>
    /// The top bar's view of the app: shared facts and actions only, so the bar itself
    /// stays a dumb surface and tests can fake every input.
    /// </summary>
    private sealed class TopBarEnvironment(WidgetCoordinator owner) : ITopBarEnvironment
    {
        private volatile bool _weatherInFlight;
        private bool _peripheralSourceStarted;
        private PeripheralBatteryService? _peripheralBattery;
        private Task? _peripheralRefresh;
        private CancellationTokenSource? _peripheralCancellation;
        private int _peripheralSourceGeneration;
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
        private SmtcMediaService? _mediaService;
        // Kept while paused (e.g. game mode) so cards keep their last reading instead of flashing unconfigured.
        private PeripheralBatterySnapshot? _peripheralLastSnapshot;

        public bool Use24HourClock => owner.InformationState().Use24HourClock;

        public bool ShowSeconds => owner.InformationState().ShowSeconds;

        public bool ShowDate => owner.InformationState().ShowDate;

        public bool ShowLunarDate => owner.InformationState().ShowLunarDate;

        public WeatherSnapshot? ReadWeather()
        {
            var information = owner.InformationState();
            return information.HasWeatherLocation
                ? owner._weatherService.GetLastSnapshot(
                    information.WeatherCity,
                    information.WeatherLatitude!.Value,
                    information.WeatherLongitude!.Value)
                : null;
        }

        public void RefreshWeatherIfDue()
        {
            var information = owner.InformationState();
            if (!information.HasWeatherLocation || _weatherInFlight)
            {
                return;
            }

            var city = information.WeatherCity;
            var latitude = information.WeatherLatitude!.Value;
            var longitude = information.WeatherLongitude!.Value;
            var now = DateTimeOffset.Now;
            if (!owner._weatherService.IsAutomaticRefreshDue(
                    now,
                    city,
                    latitude,
                    longitude))
            {
                return;
            }

            _weatherInFlight = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    await owner._weatherService.RefreshAsync(city, latitude, longitude);
                }
                finally
                {
                    _weatherInFlight = false;
                }
            });
        }

        public PeripheralBatterySnapshot ReadPeripheralBattery()
        {
            UpdatePeripheralBatterySource();
            return _peripheralBattery?.GetSnapshot()
                ?? _peripheralLastSnapshot
                ?? PeripheralBatterySnapshot.Empty;
        }

        public void RefreshPeripheralBatteryIfDue() => RefreshPeripheralBattery(force: false);

        public void ForceRefreshPeripheralBattery() => RefreshPeripheralBattery(force: true);

        public bool TryForceRefreshPeripheralBattery() => RefreshPeripheralBattery(force: true);

        public void UpdatePeripheralBatterySource()
        {
            var settings = owner._state.TopBar;
            var active = !owner._isExiting && !owner._sessionEndedHandled && !owner.IsManualGameMode
                && ((owner._topBar.HasWindow
                        && TopBarRules.IsModuleOn(settings.Modules, TopBarModuleKind.PeripheralBattery))
                    || owner.HasActivePeripheralBatteryCard());
            if (!active)
            {
                StopPeripheralBatteryCore();
                return;
            }

            owner.StartPeripheralBatteryMonitoring();

            // Peripheral battery reads only what Windows itself reports (Bluetooth and HID
            // battery properties); vendor 2.4 GHz receivers are out of scope.
            if (_peripheralSourceStarted && _peripheralBattery is not null)
            {
                return;
            }

            StopPeripheralBatteryCore(stopMonitoring: false);
            _peripheralLastSnapshot = null;
            _peripheralSourceStarted = true;
            var reader = new WindowsPeripheralBatteryReader();
            _peripheralBattery = PeripheralBatteryService.Create(reader.ReadSnapshotAsync);
        }

        public void StopPeripheralBattery()
        {
            if (owner._isExiting || owner._sessionEndedHandled)
            {
                StopPeripheralBatteryCore();
                return;
            }

            UpdatePeripheralBatterySource();
        }

        private void StopPeripheralBatteryCore(bool stopMonitoring = true)
        {
            if (stopMonitoring)
            {
                owner.StopPeripheralBatteryMonitoring();
            }

            if (!_peripheralSourceStarted
                && _peripheralBattery is null
                && _peripheralCancellation is null
                && _peripheralRefresh is null)
            {
                return;
            }

            _peripheralSourceGeneration++;
            _peripheralSourceStarted = false;
            _peripheralBattery = null;
            _peripheralRefresh = null;
            try
            {
                _peripheralCancellation?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            _peripheralCancellation = null;
        }

        public SmtcMediaSnapshot ReadMediaSnapshot()
        {
            UpdateMediaService();
            return _mediaService?.CurrentSnapshot ?? SmtcMediaSnapshot.Empty;
        }

        public bool SendMediaCommand(SmtcCommand command) =>
            _mediaService?.SendCommand(command) == true;

        public void UpdateMediaService()
        {
            var settings = owner._state.TopBar;
            var active = !owner._isExiting
                && !owner._sessionEndedHandled
                && !owner.IsManualGameMode
                && ((owner._topBar.HasWindow && TopBarRules.IsModuleOn(settings.Modules, TopBarModuleKind.Lyrics))
                    || (owner._state.Dock.ShowMusicWidget && owner._dock.HasWindows));
            if (!active)
            {
                if (_mediaService is not null)
                {
                    StopMediaService();
                }
                return;
            }

            if (_mediaService is null)
            {
                var service = new SmtcMediaService();
                service.Changed += OnMediaServiceChanged;
                _mediaService = service;
            }

            _mediaService.EnsureStarted();
        }

        public void StopMediaService()
        {
            var service = _mediaService;
            _mediaService = null;
            if (service is null)
            {
                return;
            }

            service.Changed -= OnMediaServiceChanged;
            service.Dispose();
        }

        private void OnMediaServiceChanged()
        {
            if (owner._isExiting || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
            {
                return;
            }

            _ = _dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                () =>
                {
                    if (!owner._isExiting)
                    {
                        owner._topBar.RefreshLyrics();
                        owner._dock.RefreshMusicWidgets();
                    }
                });
        }

        private bool RefreshPeripheralBattery(bool force)
        {
            UpdatePeripheralBatterySource();
            if (_peripheralBattery is not { } service)
            {
                return false;
            }
            if (_peripheralRefresh is { IsCompleted: false })
            {
                return true;
            }
            if (!force && !service.IsAutomaticRefreshDue())
            {
                return false;
            }

            var generation = _peripheralSourceGeneration;
            var cancellation = new CancellationTokenSource();
            _peripheralCancellation = cancellation;
            _peripheralRefresh = RunPeripheralRefreshAsync(service, force, generation, cancellation);
            return true;
        }

        private async Task RunPeripheralRefreshAsync(
            PeripheralBatteryService service, bool force, int generation, CancellationTokenSource cancellation)
        {
            using (cancellation)
            {
                try
                {
                    await service.RefreshAsync(force, cancellation.Token);
                    if (!cancellation.IsCancellationRequested
                        && generation == _peripheralSourceGeneration
                        && ReferenceEquals(_peripheralBattery, service))
                    {
                        _peripheralLastSnapshot = service.GetSnapshot();
                        owner._topBar.RefreshPeripheralBattery();
                        owner.RefreshPeripheralBatteryCards();
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    // The selected source changed or the top bar shut down.
                }
                finally
                {
                    if (ReferenceEquals(_peripheralCancellation, cancellation))
                    {
                        _peripheralCancellation = null;
                    }
                }
            }
        }

        public int CountIncompleteTodos() =>
            TopBarModuleRules.CountIncompleteTodosToday(owner._state.TodoWidgets);

        public TopBarTodoList? ReadTodoList() =>
            owner._state.TodoWidgets.FirstOrDefault() is { } todo
                ? new TopBarTodoList(
                    todo.Title,
                    todo.Items
                        .Where(item => !string.IsNullOrWhiteSpace(item.Text))
                        .Where(item => TodoService.BelongsToTodayList(item, DateTime.Today, todo.CarryOverIncomplete))
                        .ToList(),
                    todo.CarryOverIncomplete)
                : null;

        public void AddTodayTodo(string text)
        {
            var todo = owner._state.TodoWidgets.FirstOrDefault();
            if (todo is null)
            {
                todo = TodoService.CreateDefaultWidget();
                owner._state.TodoWidgets.Add(todo);
            }
            if (owner._windows.OfType<TodoWidgetWindow>().FirstOrDefault(window => window.State == todo) is { } card)
            {
                card.AddDatedItem(DateTime.Today, text);
                return;
            }

            TodoService.Add(todo, text, DateTime.Today);
            TodoService.NormalizeTodayCompletionOrder(todo, DateTime.Today);
            owner.RefreshTodoIndicators();
            owner.ScheduleSave();
        }

        public void TodoItemToggled()
        {
            foreach (var todo in owner._windows.OfType<TodoWidgetWindow>())
            {
                todo.RefreshCollapsedSummary();
            }
            owner.ScheduleSave();
        }

        public bool IsLauncherEnabled => owner._state.LauncherEnabled;

        public bool IsEverythingSearchEnabled => owner._state.LauncherPreferences.UseEverything;

        public async Task<LauncherPanelSnapshot?> ReadSearchSnapshotAsync() =>
            await owner.ReadLauncherSnapshotAsync();

        public void OpenSearchEntry(LauncherPanelEntry entry) =>
            owner.OpenLauncherTarget(entry, locate: false);

        public void ToggleLauncherPanel() => owner.ToggleLauncherPanel();

        public void OpenTopBarSettings() => owner.OpenSettings("TopBar");

        public void OpenAppMenuSettings()
        {
            owner.OpenSettings("TopBar");
            owner._settingsWindow?.ShowAppMenuSettings();
        }

        public void OpenAppSettings() => owner.OpenSettings();

        public void OpenTopBarSettings(TopBarModuleKind? focusModule) => owner.OpenTopBarSettings(focusModule);

        public void TopBarStateChanged()
        {
            owner.ApplyTopBar();
            owner._settingsWindow?.RefreshTopBarSettings();
            owner.ScheduleSave();
        }

        public Task<(TrayPanelEntry[]? Entries, bool NeedsRetry)> LoadHiddenTrayIconsAsync(
            nint panel, TraySnapshot snapshot, bool manualRetry, Func<bool> beginLoading, CancellationToken cancellationToken) =>
            owner.LoadHiddenTrayIconsAsync(panel, snapshot, manualRetry, beginLoading, cancellationToken);

        public bool IsTaskbarFullHideActive => owner._taskbarFullHide.IsActive;

        public void RevealNativeTaskbarTemporarily(nint monitorHandle)
        {
            if (owner._exitRequested || owner._isExiting || !owner._taskbarFullHide.IsActive) return;
            _ = owner._taskbarFullHide.RevealTemporarilyForSwitchAsync(monitorHandle);
        }

        public async Task<NativeTrayOverflowOpenResult> OpenAnchoredTrayOverflowAsync(TrayOverflowAnchor anchor)
        {
            if (owner._exitRequested || owner._isExiting || owner._closingTrayOverflow is not null)
                return NativeTrayOverflowOpenResult.Busy;
            try
            {
                if (owner._trayOverflow is { IsStopping: true }
                    && await owner.CloseTrayOverflowAsync() != "closed")
                {
                    return NativeTrayOverflowOpenResult.FallbackToPanel;
                }
                if (owner._exitRequested || owner._isExiting) return NativeTrayOverflowOpenResult.Busy;
                var controller = owner._trayOverflow ??= new TrayOverflowController();
                if (controller.IsOpening || controller.IsBootstrapping || controller.HasPendingClaim)
                {
                    return NativeTrayOverflowOpenResult.Busy;
                }
                if (TrayOverflowController.IsVisible)
                {
                    var closed = controller.OwnsPanel
                        ? await controller.CloseOwnedPanelAsync()
                        : await controller.CloseVisiblePanelAsync();
                    return closed ? NativeTrayOverflowOpenResult.Closed : NativeTrayOverflowOpenResult.Busy;
                }

                var result = await controller.OpenAnchoredAsync(anchor);
                if (owner._exitRequested || owner._isExiting) return NativeTrayOverflowOpenResult.Busy;
                return result switch
                {
                    "opened" or "already-open" => NativeTrayOverflowOpenResult.Opened,
                    "busy" or "pending" => NativeTrayOverflowOpenResult.Busy,
                    "no-chevron" or "search-timeout" => TopBarWindow.CanShowTrayPanel
                        ? NativeTrayOverflowOpenResult.FallbackWithoutHiddenSync
                        : ReportFailureAndFail(),
                    "elevated-foreground" => TopBarWindow.CanShowTrayPanel
                        ? NativeTrayOverflowOpenResult.FallbackToPanel
                        : ReportElevatedAndFail(),
                    _ => TopBarWindow.CanShowTrayPanel
                        ? NativeTrayOverflowOpenResult.FallbackToPanel
                        : ReportFailureAndFail()
                };
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Debug.WriteLine($"重定位系统托盘入口失败，回退冰蓝面板：{exception}");
                return TopBarWindow.CanShowTrayPanel
                    ? NativeTrayOverflowOpenResult.FallbackToPanel
                    : ReportFailureAndFail();
            }

            NativeTrayOverflowOpenResult ReportElevatedAndFail()
            {
                ReportElevatedForeground();
                return NativeTrayOverflowOpenResult.Failed;
            }

            NativeTrayOverflowOpenResult ReportFailureAndFail()
            {
                ReportShellFailure();
                return NativeTrayOverflowOpenResult.Failed;
            }
        }

        public async Task<bool> CloseNativeTrayOverflowIfOpenAsync()
        {
            if (owner._exitRequested || owner._isExiting || owner._closingTrayOverflow is not null) return false;
            try
            {
                if (ClassicTrayOverflow.IsVisible)
                    return await owner.SetClassicTrayVisibleAsync(false);
                if (!TrayOverflowController.IsVisible) return true;
                var controller = owner._trayOverflow ??= new TrayOverflowController();
                if (controller.IsStopping || controller.IsOpening || controller.IsBootstrapping || controller.HasPendingClaim) return false;
                return controller.OwnsPanel
                    ? await controller.CloseOwnedPanelAsync()
                    : await controller.CloseVisiblePanelAsync();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Debug.WriteLine($"收起系统托盘面板失败：{exception}");
                return false;
            }
        }

        public async void OpenTrayOverflow()
        {
            if (owner._exitRequested || owner._isExiting || owner._closingTrayOverflow is not null) return;
            try
            {
                if (ClassicTrayOverflow.IsSupported)
                {
                    var session = ClassicTrayOverflow.OwnedPanel;
                    await owner.SetClassicTrayVisibleAsync(session is null, session);
                    return;
                }
                if (owner._trayOverflow is { IsStopping: true }
                    && await owner.CloseTrayOverflowAsync() != "closed")
                {
                    ReportShellFailure();
                    return;
                }
                if (owner._exitRequested || owner._isExiting) return;
                var controller = owner._trayOverflow ??= new TrayOverflowController();
                if (controller.IsBootstrapping)
                {
                    ReportShellFailure();
                    return;
                }
                if (controller.IsOpening || controller.HasPendingClaim) return;
                // A second click closes the panel this button opened, like the native chevron.
                if (controller.OwnsPanel && TrayOverflowController.IsVisible)
                {
                    if (!await controller.CloseOwnedPanelAsync() && TrayOverflowController.IsVisible
                        && !owner._exitRequested && !owner._isExiting) ReportShellFailure();
                    return;
                }
                var result = await controller.OpenAsync();
                if (owner._exitRequested || owner._isExiting) return;
                if (result == "elevated-foreground") ReportElevatedForeground();
                else if (result is not ("opened" or "already-open" or "busy" or "pending")) ReportShellFailure();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Debug.WriteLine($"系统托盘入口不可用：{exception}");
                if (!owner._isExiting) ReportShellFailure();
            }
        }

        public async void CloseTrayOverflow()
        {
            if (owner._isExiting) return;
            var result = await owner.CloseTrayOverflowAsync();
            if (result != "closed" && !owner._isExiting && !owner._exitRequested)
                owner._trayIcon.ShowBalloonTip(4000, "系统托盘尚未关闭",
                    "可点击其他窗口收起面板，或稍后重试退出冰蓝桌面。", TrayTipKind.Info);
        }

        public async void OpenQuickSettings(TopBarModuleKind kind)
        {
            var uri = kind switch
            {
                TopBarModuleKind.Network => "ms-settings:network-status",
                TopBarModuleKind.Battery => "ms-settings:batterysaver",
                _ => "ms-settings:sound"
            };
            if (!await ShellSurfaceService.OpenQuickSettingsAsync(uri))
            {
                ReportShellFailure();
            }
        }

        public void OpenSystemSettings(string settingsUri)
        {
            if (!ShellSurfaceService.OpenSystemSettings(settingsUri))
            {
                ReportShellFailure();
            }
        }

        public async void OpenShutdownDialog()
        {
            if (!await ShellSurfaceService.OpenShutdownDialogAsync() && !owner._isExiting && !owner._exitRequested)
            {
                ReportShellFailure();
            }
        }

        public DateTimeOffset? ReadScheduledShutdownUtc() =>
            owner._scheduledShutdown.GetTargetUtc();

        public Task<ScheduledShutdownResult> ScheduleShutdownAsync(int minutes) =>
            owner._scheduledShutdown.ScheduleAsync(minutes);

        public Task<ScheduledShutdownResult> CancelScheduledShutdownAsync() =>
            owner._scheduledShutdown.CancelAsync();

        public PowerCapabilities ReadPowerCapabilities() =>
            owner._powerActions.ReadCapabilities();

        public Task<PowerActionResult> RunPowerActionAsync(PowerAction action) =>
            owner._powerActions.RunActionAsync(action);

        public IReadOnlySet<uint> ReadActiveAttentionProcessIds()
        {
            var pids = owner._topBar.CollectAttentionProcessIds();
            pids.UnionWith(owner._dock.CollectAttentionProcessIds());
            return pids;
        }

        private readonly SemaphoreSlim _audioWriteGate = new(1, 1);
        private readonly SemaphoreSlim _powerWriteGate = new(1, 1);
        private readonly SemaphoreSlim _brightnessWriteGate = new(1, 1);
        private long _audioWriteTicket;
        private long _brightnessWriteTicket;

        private async Task<bool> RunSerializedAsync(SemaphoreSlim gate, Func<bool> work)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(work).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }

        public Task<TopBarAudioSnapshot> ReadAudioSnapshotAsync() =>
            Task.Run(TopBarSystemInfo.ReadAudioSnapshot);

        public async Task<bool> SetMasterVolumeAsync(int percent)
        {
            var ticket = Interlocked.Increment(ref _audioWriteTicket);
            await _audioWriteGate.WaitAsync().ConfigureAwait(false);
            try
            {
                // Skip superseded slider drags so rapid motion never leaves Windows at an older value.
                if (ticket != Interlocked.Read(ref _audioWriteTicket))
                {
                    return true;
                }
                return await Task.Run(() => TopBarSystemInfo.SetMasterVolume(percent)).ConfigureAwait(false);
            }
            finally
            {
                _audioWriteGate.Release();
            }
        }

        public async Task<bool> SetMasterMuteAsync(bool muted)
        {
            // Advance the ticket so any queued earlier volume drag is skipped and cannot unmute after this mute.
            Interlocked.Increment(ref _audioWriteTicket);
            return await RunSerializedAsync(_audioWriteGate, () => TopBarSystemInfo.SetMasterMute(muted)).ConfigureAwait(false);
        }

        public async Task<bool> SetDefaultOutputDeviceAsync(string deviceId)
        {
            Interlocked.Increment(ref _audioWriteTicket);
            return await RunSerializedAsync(_audioWriteGate, () => TopBarSystemInfo.SetDefaultOutputDevice(deviceId)).ConfigureAwait(false);
        }

        public Task<bool?> ReadMicrophoneMutedAsync() =>
            Task.Run(AudioEndpointVolumeInterop.ReadMicrophoneMuted);

        public Task<bool> SetMicrophoneMutedAsync(bool muted) =>
            RunSerializedAsync(_audioWriteGate, () => AudioEndpointVolumeInterop.SetMicrophoneMuted(muted));

        public Task<bool> SetDefaultInputDeviceAsync(string deviceId) =>
            RunSerializedAsync(_audioWriteGate, () => TopBarSystemInfo.SetDefaultInputDevice(deviceId));

        public Task<bool> SetAudioSessionVolumeAsync(string? deviceId, uint processId, int percent) =>
            RunSerializedAsync(_audioWriteGate, () => TopBarSystemInfo.SetAudioSessionVolume(deviceId, processId, percent));

        public Task<bool> SetAudioSessionMuteAsync(string? deviceId, uint processId, bool muted) =>
            RunSerializedAsync(_audioWriteGate, () => TopBarSystemInfo.SetAudioSessionMute(deviceId, processId, muted));

        public Task<TopBarBatterySnapshot> ReadBatterySnapshotAsync() =>
            Task.Run(TopBarSystemInfo.ReadBatterySnapshot);

        public Task<bool> SetPowerModeAsync(TopBarPowerMode mode) =>
            RunSerializedAsync(_powerWriteGate, () => TopBarSystemInfo.SetPowerMode(mode));

        public async Task<bool> SetBuiltInBrightnessAsync(int percent)
        {
            var ticket = Interlocked.Increment(ref _brightnessWriteTicket);
            await _brightnessWriteGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (ticket != Interlocked.Read(ref _brightnessWriteTicket))
                {
                    return true;
                }
                return await Task.Run(() => TopBarSystemInfo.SetBuiltInBrightness(percent)).ConfigureAwait(false);
            }
            finally
            {
                _brightnessWriteGate.Release();
            }
        }

        public Task<TopBarNetworkSnapshot> ReadNetworkSnapshotAsync() =>
            Task.Run(TopBarSystemInfo.ReadNetworkSnapshot);

        public Task<bool> ConnectSavedWifiAsync(Guid interfaceGuid, string profileName) =>
            Task.Run(() => TopBarSystemInfo.ConnectSavedWifi(interfaceGuid, profileName));

        public Task<bool> DisconnectWifiAsync(Guid interfaceGuid) =>
            Task.Run(() => TopBarSystemInfo.DisconnectWifi(interfaceGuid));

        public Task<bool> TriggerWifiScanAsync(Guid interfaceGuid) =>
            Task.Run(() => TopBarSystemInfo.TriggerWifiScan(interfaceGuid));

        public void OpenInputMethod()
        {
            if (!ShellSurfaceService.OpenInputMethodSettings())
            {
                ReportShellFailure();
            }
        }

        public IReadOnlyList<TopBarInputMethodOption> ReadInputMethodOptions() =>
            TopBarSystemInfo.ReadInputMethodOptions();

        public bool ActivateInputMethod(TopBarInputMethodOption option, nint foregroundWindow) =>
            TopBarSystemInfo.ActivateInputMethod(option, foregroundWindow);

        private void ReportShellFailure() => owner._trayIcon.ShowBalloonTip(
            4000, "系统入口暂不可用", "可将鼠标移到屏幕底边或角落唤出 Windows 任务栏。", TrayTipKind.Info);

        private void ReportElevatedForeground() => owner._trayIcon.ShowBalloonTip(
            4000, "当前前台是管理员程序", "Windows 不允许普通程序向它发送快捷键，请先切换到其他窗口再试。", TrayTipKind.Info);

        public void OpenTaskManagerPerformance()
        {
            int? launchedPid = null;
            try
            {
                using var started = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("taskmgr.exe")
                {
                    UseShellExecute = true
                });
                launchedPid = started?.Id;
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
                or InvalidOperationException)
            {
                return;
            }

            // Task Manager rebuilds its window while starting and drops in-flight UIA
            // reads, so each attempt re-reads and the loop gives up quietly.
            _ = Task.Run(async () =>
            {
                for (var attempt = 0; attempt < 30; attempt++)
                {
                    await Task.Delay(300);
                    try
                    {
                        var manager = FindTaskManagerWindow(launchedPid);
                        var page = FindTaskManagerPerformanceTab(manager);
                        if (page is null)
                        {
                            continue;
                        }
                        // The side navigation is a list: selection first, invoke second.
                        if (page.GetCurrentPattern(
                                System.Windows.Automation.SelectionItemPattern.Pattern)
                            is System.Windows.Automation.SelectionItemPattern selection)
                        {
                            selection.Select();
                            return;
                        }
                        if (page.GetCurrentPattern(
                                System.Windows.Automation.InvokePattern.Pattern)
                            is System.Windows.Automation.InvokePattern invoke)
                        {
                            invoke.Invoke();
                            return;
                        }
                    }
                    catch (Exception exception)
                        when (exception is System.Windows.Automation.ElementNotAvailableException
                            or System.Windows.Automation.ElementNotEnabledException
                            or InvalidOperationException
                            or System.Runtime.InteropServices.COMException)
                    {
                        // Window rebuilt mid-read or elevated UIA denied; try again quietly.
                    }
                }
            });
        }

        private static System.Windows.Automation.AutomationElement? FindTaskManagerWindow(int? launchedPid)
        {
            var root = System.Windows.Automation.AutomationElement.RootElement;
            if (launchedPid is { } pid)
            {
                var byPid = root.FindFirst(
                    System.Windows.Automation.TreeScope.Children,
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.ProcessIdProperty,
                        pid));
                if (byPid is not null)
                {
                    return byPid;
                }
            }
            var byClass = root.FindFirst(
                System.Windows.Automation.TreeScope.Children,
                new System.Windows.Automation.PropertyCondition(
                    System.Windows.Automation.AutomationElement.ClassNameProperty,
                    "TaskManagerWindow"));
            if (byClass is not null)
            {
                return byClass;
            }
            return root.FindFirst(
                System.Windows.Automation.TreeScope.Children,
                new System.Windows.Automation.OrCondition(
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.NameProperty,
                        "任务管理器"),
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.NameProperty,
                        "Task Manager")));
        }

        private static System.Windows.Automation.AutomationElement? FindTaskManagerPerformanceTab(
            System.Windows.Automation.AutomationElement? manager)
        {
            if (manager is null)
            {
                return null;
            }
            // Prefer locale-neutral AutomationIds on Windows 11 Task Manager, falling back to
            // localized labels when older builds expose only the visible name.
            return manager.FindFirst(
                System.Windows.Automation.TreeScope.Descendants,
                new System.Windows.Automation.OrCondition(
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.AutomationIdProperty,
                        "Performance"),
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.AutomationIdProperty,
                        "PerformancePage"),
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.AutomationIdProperty,
                        "NavigationViewItem_Performance"),
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.NameProperty,
                        "性能"),
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.NameProperty,
                        "Performance")));
        }

        public void OpenComponentSettings(DesktopComponentKind kind) => owner.OpenSettings(kind);

        public bool ActivateWindow(nint handle, uint processId, nint monitorHandle)
        {
            if (handle == 0 && processId == 0)
            {
                return false;
            }

            if (processId == 0 && handle != 0 && DockNativeMethods.IsWindow(handle))
            {
                NativeMethods.GetWindowThreadProcessId(handle, out processId);
            }

            // A visible top-level window can be raised directly (with async restore retries);
            // hidden message windows or non-top-level ghosts delegate to the owning instance.
            if (handle != 0
                && DockNativeMethods.IsWindow(handle)
                && NativeMethods.IsWindowVisible(handle)
                && !NativeMethods.IsWindowCloaked(handle)
                && WindowCatalog.ShouldInclude(handle, DockNativeMethods.GetShellWindow()))
            {
                _ = ActivateHandleOrProcessAsync(handle, processId, monitorHandle);
                return true;
            }

            if (processId == 0)
            {
                return false;
            }

            _ = ActivateProcessAttentionAsync(handle, processId, monitorHandle);
            return true;
        }

        private async Task ActivateHandleOrProcessAsync(nint handle, uint processId, nint monitorHandle)
        {
            var restore = NativeMethods.IsIconic(handle);
            var result = await WindowCommandService.FocusAsync(
                new TrackedWindow(handle, processId, "窗口", null, null, false, restore),
                restore, flashOnFailure: false);
            if (result.Succeeded)
            {
                return;
            }

            if (result.NoLiveWindows && processId != 0)
            {
                await ActivateProcessAttentionAsync(handle, processId, monitorHandle);
                return;
            }

            if (!owner._isExiting && !string.IsNullOrWhiteSpace(result.Message))
            {
                owner._trayIcon.ShowBalloonTip(3000, "顶端信息条", result.Message, TrayTipKind.Info);
            }
        }

        private async Task ActivateProcessAttentionAsync(nint attentionWindow, uint processId, nint monitorHandle)
        {
            var (running, instancePids, rootExecutablePath) = await Task.Run(() =>
            {
                var captured = new WindowCatalog().Capture();
                var (pids, rootExe) = WindowCommandService.ResolveInstanceInfo(processId);
                return (captured, pids, rootExe);
            });

            var instanceWindows = running
                .Where(window => window.ProcessId == processId || instancePids.Contains(window.ProcessId))
                .ToArray();
            if (instanceWindows.Length > 0)
            {
                var group = WindowGrouping.Group(instanceWindows)[0];
                var exactWindow = instanceWindows.Any(window =>
                    window.Handle == attentionWindow && window.ProcessId == processId) ? attentionWindow : 0;
                var focusResult = await WindowCommandService.FocusAttentionAsync(instanceWindows, exactWindow, group.DisplayName);
                if (!focusResult.NoLiveWindows)
                {
                    if (!focusResult.Succeeded && !owner._isExiting && !string.IsNullOrWhiteSpace(focusResult.Message))
                    {
                        owner._trayIcon.ShowBalloonTip(3000, group.DisplayName, focusResult.Message, TrayTipKind.Info);
                    }
                    return;
                }
            }

            // With no catalog window left to resolve, an attention window that is itself a
            // live interactive top-level surface (such as a tool-window system dialog) is
            // raised directly before the owning app is revealed or launched.
            if (WindowActivationRules.ShouldActivateAttentionWindowDirectly(ReadAttentionWindowFacts(attentionWindow)))
            {
                var restore = NativeMethods.IsIconic(attentionWindow);
                var directResult = await WindowCommandService.FocusAsync(
                    new TrackedWindow(attentionWindow, processId, "窗口", null, null, false, restore),
                    restore,
                    flashOnFailure: false);
                if (directResult.Succeeded
                    || !directResult.NoLiveWindows
                    || directResult.BlockedByElevation != WindowElevationStatus.Normal)
                {
                    return;
                }
            }

            var executablePath = rootExecutablePath;
            if (string.IsNullOrWhiteSpace(executablePath)
                || DockAppResolver.IsFrameHost(executablePath)
                || DockAppResolver.IsPackagedPath(executablePath))
            {
                return;
            }

            var pinned = owner._state.Dock.PinnedApps.FirstOrDefault(candidate =>
                    !string.IsNullOrWhiteSpace(candidate.ExecutablePath)
                    && (DockPinRules.MatchesExecutablePath(candidate, executablePath)
                        || DockQuitRules.MatchesExecutableOrVersionSibling(candidate.ExecutablePath, executablePath)))
                ?? new DockPinnedApp
                {
                    DisplayName = DockAppResolver.GetFileDescription(executablePath)
                        ?? Path.GetFileNameWithoutExtension(executablePath),
                    ExecutablePath = executablePath
                };
            var result = await WindowCommandService.RevealOrLaunchAsync(pinned, preferredProcessId: processId);
            if (!result.Succeeded && !owner._isExiting)
            {
                if (result.OpenTrayRecommended)
                {
                    if (result.TrayChoices is not null && ClassicTrayOverflow.IsSupported)
                    {
                        OpenTrayOverflow();
                        return;
                    }
                    var attentionPids = new HashSet<uint>(instancePids);
                    if (processId != 0) attentionPids.Add(processId);
                    if (!owner._isExiting && owner.TryOpenTrayForApplication(monitorHandle, attentionPids))
                    {
                        return;
                    }
                }
                if (!string.IsNullOrWhiteSpace(result.Message))
                {
                    owner._trayIcon.ShowBalloonTip(3000, pinned.DisplayName, result.Message, TrayTipKind.Info);
                }
            }
        }

        private static AttentionWindowFacts ReadAttentionWindowFacts(nint handle)
        {
            if (handle == 0 || !DockNativeMethods.IsWindow(handle))
            {
                return default;
            }

            var isVisible = NativeMethods.IsWindowVisible(handle);
            var isCloaked = isVisible && NativeMethods.IsWindowCloaked(handle);
            NativeMethods.GetWindowThreadProcessId(handle, out var windowProcessId);
            var extendedStyle = (long)NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle);
            var isMinimized = NativeMethods.IsIconic(handle);
            var isDisabled = !DockNativeMethods.IsWindowEnabled(handle);
            var width = 0;
            var height = 0;
            var hasTitle = true;
            if (!isMinimized)
            {
                if (DockNativeMethods.GetWindowRect(handle, out var rect))
                {
                    width = rect.Right - rect.Left;
                    height = rect.Bottom - rect.Top;
                }

                if (isDisabled)
                {
                    hasTitle = DockNativeMethods.GetWindowTextLengthW(handle) > 0;
                }
            }

            return new AttentionWindowFacts(
                Exists: true,
                IsVisible: isVisible,
                IsCloaked: isCloaked,
                IsTopLevel: !NativeMethods.IsChildWindow(handle)
                    && DockNativeMethods.GetAncestor(handle, DockNativeMethods.GaRoot) == handle,
                IsShellWindow: handle == DockNativeMethods.GetShellWindow(),
                IsOwnProcess: windowProcessId == (uint)Environment.ProcessId,
                IsNoActivate: (extendedStyle & DockNativeMethods.WsExNoActivate) != 0,
                IsMinimized: isMinimized,
                IsLayeredClickThrough: (extendedStyle & NativeMethods.WsExLayered) != 0
                    && (extendedStyle & NativeMethods.WsExTransparent) != 0,
                IsDisabled: isDisabled,
                HasTitle: hasTitle,
                Width: width,
                Height: height);
        }

        public void ExitApp() => owner.Exit();
    }
}
