using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using BingLan.App.Services;
using BingLan.Core.TopBar;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace BingLan.App.Windows;

/// <summary>
/// The parts of the control center that change things in place: the WLAN and sound pages,
/// the volume and brightness sliders, and the power row. They call the same environment the
/// top bar's flyouts call, with the same stale-result guards; only the layout is the Dock's.
/// </summary>
internal sealed partial class DockControlCenterPanel
{
    private const string AccentHex = "#1EA9FF";
    private const string GlyphBack = "";
    private const string GlyphRefresh = "";
    private const string GlyphSpeakerMuted = "";
    private const string GlyphBrightness = "";
    private const string GlyphSleep = "";
    private const string GlyphRestart = "";
    private const string GlyphPower = "";

    private enum Page
    {
        Tiles,
        Wifi,
        Sound
    }

    private readonly PowerConfirmStateMachine _powerConfirm = new();
    private Page _page = Page.Tiles;
    private TopBarNetworkSnapshot? _network;
    private TopBarAudioSnapshot? _audio;
    private TopBarBatterySnapshot? _battery;
    private IReadOnlyList<Interop.ExternalMonitorBrightness> _monitors = [];
    private string? _pageNotice;
    private int _actionGeneration;
    private long _volumeWriteVersion;
    private long _brightnessWriteVersion;
    private DispatcherTimer? _powerConfirmTimer;
    private string? _powerFeedback;

    private bool IsHighContrast => AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;

    private void OnMenuClosed()
    {
        _audioClosed = true;
        _audioSubscription?.Dispose();
        _audioSubscription = null;
        ++_audioReadVersion;
        _actionGeneration++;
        _powerConfirmTimer?.Stop();
        _powerConfirmTimer = null;
        _powerConfirm.Reset();
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        _networkRefresh?.Stop();
        _networkRefresh = null;
    }

    private void OpenPage(Page page)
    {
        _page = page;
        _pageNotice = null;
        _actionGeneration++;
        Render();
    }

    private bool IsCurrent(int generation, Page page) =>
        _menu.IsOpen && generation == _actionGeneration && _page == page;

    private void RenderPage()
    {
        var header = new DockPanel { Margin = new Thickness(0, 2, 2, 6) };
        var back = BuildLink("‹ 返回", "返回控制中心", () => OpenPage(Page.Tiles));
        back.Margin = new Thickness(0);
        DockPanel.SetDock(back, System.Windows.Controls.Dock.Left);
        header.Children.Add(back);
        if (_page == Page.Wifi && _network is { HasWifiInterface: true } network && network.InterfaceGuid != Guid.Empty)
        {
            var refresh = BuildIconButton(GlyphRefresh, "刷新附近 WLAN 列表", () => _ = ScanWifiAsync(network.InterfaceGuid));
            DockPanel.SetDock(refresh, System.Windows.Controls.Dock.Right);
            header.Children.Add(refresh);
        }
        header.Children.Add(new TextBlock
        {
            Text = _page == Page.Wifi ? "WLAN" : "声音",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = _menu.TextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        _root.Children.Add(header);
        if (!string.IsNullOrWhiteSpace(_pageNotice))
        {
            _root.Children.Add(Muted(_pageNotice, new Thickness(6, 0, 6, 6)));
        }
        if (_page == Page.Wifi)
        {
            RenderWifiPage();
        }
        else
        {
            RenderSoundPage();
        }
    }

    // ---- WLAN ----

    private void RenderWifiPage()
    {
        if (_network is not { } network)
        {
            _root.Children.Add(Muted("正在读取网络…", new Thickness(6, 4, 6, 8)));
            return;
        }

        var current = new DockPanel { Margin = new Thickness(6, 0, 6, 8) };
        if (network.IsConnected && network.IsWireless && network.InterfaceGuid != Guid.Empty)
        {
            var disconnect = BuildChip("断开", () => _ = DisconnectWifiAsync(network.InterfaceGuid));
            AutomationProperties.SetName(disconnect, "断开当前 WLAN 连接");
            disconnect.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(disconnect, System.Windows.Controls.Dock.Right);
            current.Children.Add(disconnect);
        }
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock
        {
            Text = network.ConnectionTitle,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = _menu.TextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        title.Children.Add(Muted(network.IsConnected
            ? network.IsWireless && network.SignalQuality is { } quality ? $"信号 {quality}%" : "已连接"
            : "当前没有活跃网络连接", new Thickness(0)));
        current.Children.Add(title);
        _root.Children.Add(current);

        if (!network.HasWifiInterface)
        {
            _root.Children.Add(Muted("这台电脑没有 WLAN 网卡。", new Thickness(6, 0, 6, 8)));
        }
        else if (network.WifiListAccessDenied)
        {
            _root.Children.Add(Muted("系统未开启桌面应用位置权限，无法列出附近 WLAN。", new Thickness(6, 0, 6, 4)));
            _root.Children.Add(BuildRow("", "打开位置权限设置…", null, () => OpenSettings("ms-settings:privacy-location")));
        }
        else if (network.AvailableNetworks.Count == 0)
        {
            _root.Children.Add(Muted("附近暂无可用 WLAN 网络", new Thickness(6, 0, 6, 8)));
        }
        else
        {
            var list = new StackPanel();
            foreach (var item in network.AvailableNetworks)
            {
                var captured = item;
                var tag = item.IsConnected ? "已连接" : item.IsSaved ? "已保存" : "需输入密码";
                var row = BuildRow("", item.Ssid, tag, () =>
                {
                    if (captured.IsConnected)
                    {
                        return;
                    }
                    if (captured.IsSaved && !string.IsNullOrWhiteSpace(captured.ProfileName))
                    {
                        _ = ConnectWifiAsync(network.InterfaceGuid, captured);
                    }
                    else
                    {
                        // A new network needs a password, which this popup cannot take.
                        OpenSettings("ms-settings:network-wifi");
                    }
                });
                AutomationProperties.SetName(row, item.IsConnected
                    ? $"WLAN {item.Ssid} 已连接"
                    : item.IsSaved ? $"连接到已保存 WLAN {item.Ssid}" : $"在系统设置中连接 {item.Ssid}");
                if (item.IsConnected)
                {
                    row.Background = _onBrush;
                }
                list.Children.Add(row);
            }
            _root.Children.Add(Scroll(list, 220));
        }
        _root.Children.Add(BuildLink("网络和 Internet 设置 ›", "打开 Windows 网络和 Internet 设置",
            () => OpenSettings("ms-settings:network-wifi")));
    }

    private async Task ScanWifiAsync(Guid interfaceGuid)
    {
        var generation = ++_actionGeneration;
        if (!await _services.Environment.TriggerWifiScanAsync(interfaceGuid))
        {
            ShowNotice(generation, Page.Wifi, "扫描请求未成功，请稍后重试");
            return;
        }
        ShowNotice(generation, Page.Wifi, "正在扫描附近网络…");
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await Task.Delay(1200);
            if (!IsCurrent(generation, Page.Wifi)) return;
            _network = await _services.Environment.ReadNetworkSnapshotAsync();
            ShowNotice(generation, Page.Wifi, attempt < 2 ? "正在更新网络列表…" : null);
        }
    }

    private async Task ConnectWifiAsync(Guid interfaceGuid, TopBarWifiNetwork network)
    {
        var generation = ++_actionGeneration;
        ShowNotice(generation, Page.Wifi, $"正在连接 {network.Ssid}…");
        if (!await _services.Environment.ConnectSavedWifiAsync(interfaceGuid, network.ProfileName!))
        {
            ShowNotice(generation, Page.Wifi, $"连接 {network.Ssid} 未成功，可尝试在系统设置中连接");
            return;
        }
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await Task.Delay(750);
            if (!IsCurrent(generation, Page.Wifi)) return;
            _network = await _services.Environment.ReadNetworkSnapshotAsync();
            var connected = string.Equals(_network.CurrentSsid, network.Ssid, StringComparison.Ordinal);
            ShowNotice(generation, Page.Wifi, connected || attempt == 3 ? null : $"正在连接 {network.Ssid}…");
            if (connected) break;
        }
        _ = RefreshAsync();
    }

    private async Task DisconnectWifiAsync(Guid interfaceGuid)
    {
        var generation = ++_actionGeneration;
        if (!await _services.Environment.DisconnectWifiAsync(interfaceGuid))
        {
            ShowNotice(generation, Page.Wifi, "断开请求未成功");
            return;
        }
        ShowNotice(generation, Page.Wifi, "正在断开连接…");
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await Task.Delay(500);
            if (!IsCurrent(generation, Page.Wifi)) return;
            _network = await _services.Environment.ReadNetworkSnapshotAsync();
            var done = !_network.IsConnected || !_network.IsWireless;
            ShowNotice(generation, Page.Wifi, done || attempt == 3 ? null : "正在断开连接…");
            if (done) break;
        }
        _ = RefreshAsync();
    }

    private void ShowNotice(int generation, Page page, string? notice)
    {
        if (!IsCurrent(generation, page))
        {
            return;
        }
        _pageNotice = notice;
        Render();
    }

    // ---- Sound ----

    private void RenderSoundPage()
    {
        if (_audio is not { Available: true } audio)
        {
            _root.Children.Add(Muted("没有可用的输出设备。", new Thickness(6, 4, 6, 8)));
            _root.Children.Add(BuildLink("声音设置 ›", "打开 Windows 声音设置", () => OpenSettings("ms-settings:sound")));
            return;
        }

        _root.Children.Add(BuildVolumeSlider(audio));
        _root.Children.Add(SectionLabel("输出设备"));
        foreach (var device in audio.Devices)
        {
            var captured = device;
            var row = BuildRow("", device.Name, device.IsDefault ? "使用中" : null,
                () => _ = SetDefaultDeviceAsync(captured, output: true));
            AutomationProperties.SetName(row, device.IsDefault ? $"{device.Name}（使用中）" : $"切换到 {device.Name}");
            if (device.IsDefault) row.Background = _onBrush;
            _root.Children.Add(row);
        }
        if (audio.InputDevices is { Count: > 0 } inputs)
        {
            _root.Children.Add(SectionLabel("输入设备"));
            foreach (var device in inputs)
            {
                var captured = device;
                var row = BuildRow("", device.Name, device.IsDefault ? "使用中" : null,
                    () => _ = SetDefaultDeviceAsync(captured, output: false));
                AutomationProperties.SetName(row, device.IsDefault ? $"{device.Name}（使用中）" : $"切换到 {device.Name}");
                if (device.IsDefault) row.Background = _onBrush;
                _root.Children.Add(row);
            }
        }
        var sessions = audio.Sessions.Where(session => session.IsActive).ToList();
        if (sessions.Count > 0)
        {
            _root.Children.Add(SectionLabel("应用音量"));
            var list = new StackPanel();
            foreach (var session in sessions)
            {
                list.Children.Add(BuildSessionRow(audio, session));
            }
            _root.Children.Add(Scroll(list, 180));
        }
        _root.Children.Add(BuildLink("声音设置 ›", "打开 Windows 声音设置", () => OpenSettings("ms-settings:sound")));
    }

    private async Task SetDefaultDeviceAsync(TopBarAudioDevice device, bool output)
    {
        if (device.IsDefault)
        {
            return;
        }
        var generation = ++_actionGeneration;
        var ok = output
            ? await _services.Environment.SetDefaultOutputDeviceAsync(device.Id)
            : await _services.Environment.SetDefaultInputDeviceAsync(device.Id);
        if (!IsCurrent(generation, Page.Sound)) return;
        if (!ok)
        {
            ShowNotice(generation, Page.Sound, $"没能切换到 {device.Name}");
            return;
        }
        _pageNotice = null;
        await RefreshAudioAsync();
    }

    private FrameworkElement BuildSessionRow(TopBarAudioSnapshot audio, TopBarAudioSession session)
    {
        var row = new DockPanel { Margin = new Thickness(6, 2, 6, 2) };
        var name = new TextBlock
        {
            Text = session.DisplayName,
            Width = 92,
            FontSize = 12,
            Foreground = _menu.TextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(name, System.Windows.Controls.Dock.Left);
        row.Children.Add(name);
        var slider = TopBarWindow.CreateFlyoutSlider(session.IsMuted ? 0 : session.VolumePercent, IsHighContrast,
            _menu.UseDarkInk, AccentHex, $"{session.DisplayName} 音量");
        slider.ValueChanged += (_, e) =>
        {
            var percent = (int)Math.Round(e.NewValue);
            _ = _services.Environment.SetAudioSessionVolumeAsync(audio.DefaultDeviceId, session.ProcessId, percent);
        };
        row.Children.Add(slider);
        return row;
    }

    // ---- Sliders under the tiles ----

    private FrameworkElement? BuildSliders()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        if (_audio is { Available: true } audio)
        {
            panel.Children.Add(BuildVolumeSlider(audio));
        }
        else if (_loadingAudio && _audio is null)
        {
            panel.Children.Add(BuildPendingSlider("", "正在读取音量"));
        }
        // One slider per lit screen: the laptop panel, then each external screen with DDC/CI.
        var builtIn = _battery is { BrightnessSupported: true } ? _battery : null;
        var named = (builtIn is not null || _loadingBattery ? 1 : 0) + _pendingMonitorRows + _monitors.Count > 1;
        if (builtIn is not null)
        {
            panel.Children.Add(BuildBrightnessRow(named ? "笔记本屏幕" : null, "屏幕亮度", builtIn.BrightnessPercent,
                percent => _ = SetBrightnessAsync(percent)));
        }
        else if (_loadingBattery)
        {
            panel.Children.Add(BuildPendingSlider(GlyphBrightness, "正在读取屏幕亮度", named ? "笔记本屏幕" : null));
        }
        for (var index = 0; index < _pendingMonitorRows; index++)
        {
            panel.Children.Add(BuildPendingSlider(GlyphBrightness, "正在读取外接屏亮度"));
        }
        foreach (var monitor in _monitors)
        {
            var captured = monitor;
            panel.Children.Add(BuildBrightnessRow(named ? monitor.Label : null, $"{monitor.Label}亮度", monitor.Percent,
                percent => _ = SetBrightnessAsync(percent, captured.DeviceName)));
        }
        return panel.Children.Count == 0 ? null : panel;
    }

    // DDC/CI only identifies adjustable screens on completion. Reserve the last known count
    // (one on first use) until the driver responds, never a guessed brightness value.
    private FrameworkElement BuildPendingSlider(string glyph, string name, string? caption = null)
    {
        var row = BuildSliderRow(glyph, caption);
        row.IsHitTestVisible = false;
        row.MinHeight = 22;
        AutomationProperties.SetName(row, name);
        row.Children.Add(new Border
        {
            Height = 4, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(2),
            Background = _menu.SeparatorBrush
        });
        return row;
    }

    private DockPanel BuildSliderRow(string glyph, string? caption)
    {
        var row = new DockPanel { Margin = new Thickness(6, 2, 6, 2) };
        // Same 28-wide slot as the mute button, so the icons line up.
        var icon = new Border { Width = 28, Padding = new Thickness(4), Child = Icon(glyph, 14), ToolTip = caption };
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        row.Children.Add(icon);
        if (caption is not null)
        {
            var label = Muted(caption, new Thickness(0, 0, 6, 0));
            label.Width = 64;
            label.TextWrapping = TextWrapping.NoWrap;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(label, System.Windows.Controls.Dock.Left);
            row.Children.Add(label);
        }
        return row;
    }

    private FrameworkElement BuildBrightnessRow(string? caption, string name, int percent, Action<int> changed)
    {
        var row = BuildSliderRow(GlyphBrightness, caption);
        var slider = TopBarWindow.CreateFlyoutSlider(percent, IsHighContrast, _menu.UseDarkInk, AccentHex, name);
        slider.ValueChanged += (_, e) => changed((int)Math.Round(e.NewValue));
        row.Children.Add(slider);
        return row;
    }

    private FrameworkElement BuildVolumeSlider(TopBarAudioSnapshot audio)
    {
        var row = new DockPanel { Margin = new Thickness(6, 2, 6, 2) };
        var mute = BuildIconButton(audio.MasterMuted ? GlyphSpeakerMuted : "",
            audio.MasterMuted ? "取消静音" : "静音", () => _ = ToggleSpeakerAsync());
        mute.Width = 28;
        DockPanel.SetDock(mute, System.Windows.Controls.Dock.Left);
        row.Children.Add(mute);
        _volumeMuteButton = mute;
        var slider = TopBarWindow.CreateFlyoutSlider(audio.MasterPercent, IsHighContrast, _menu.UseDarkInk, AccentHex, "音量");
        _volumeSlider = slider;
        slider.ValueChanged += (_, e) =>
        {
            if (!_syncingAudio) _ = SetVolumeAsync((int)Math.Round(e.NewValue));
        };
        slider.LostMouseCapture += (_, _) =>
        {
            if (_audioRefreshPending || _renderAfterDrag)
                _ = _root.Dispatcher.BeginInvoke(DispatcherPriority.Background, FinishVolumeDrag);
        };
        row.Children.Add(slider);
        return row;
    }

    private async Task SetVolumeAsync(int percent)
    {
        percent = TopBarControlRules.ClampPercent(percent);
        var version = ++_volumeWriteVersion;
        ++_audioReadVersion;
        _volumeWritePending = true;
        if (_audio is { } audio)
        {
            ApplyAudioSnapshot(audio with { MasterPercent = percent, MasterMuted = percent == 0 && audio.MasterMuted });
            UpdateAudioVisuals();
        }
        try
        {
            var applied = await _services.Environment.SetMasterVolumeAsync(percent);
            if (version == _volumeWriteVersion && !_audioClosed)
            {
                if (applied) _services.ReportActivity(_monitor, new(TopBarActivityKind.Volume, percent));
                else _report("音量没有调整成功。");
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine(exception);
            if (version == _volumeWriteVersion && !_audioClosed) _report("音量没有调整成功。");
        }
        finally
        {
            if (version == _volumeWriteVersion) _volumeWritePending = false;
        }
        if (version == _volumeWriteVersion) await RefreshAudioAsync();
    }

    private async Task SetBrightnessAsync(int percent, string? externalDevice = null)
    {
        var version = ++_brightnessWriteVersion;
        var ok = externalDevice is null
            ? await _services.Environment.SetBuiltInBrightnessAsync(percent)
            : await _services.SetExternalBrightnessAsync(externalDevice, percent);
        if (!ok || version != _brightnessWriteVersion || _audioClosed) return;
        if (externalDevice is null && _battery is { } battery)
            _battery = battery with { BrightnessPercent = percent };
        _services.ReportActivity(_monitor, new(TopBarActivityKind.Brightness, percent));
    }

    // ---- Power row ----

    private FrameworkElement BuildPowerRow()
    {
        var capabilities = _services.Environment.ReadPowerCapabilities();
        var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var row = new UniformGrid { Columns = 4 };
        row.Children.Add(BuildPowerButton("", "锁定", true, null, LockNow));
        row.Children.Add(BuildPowerButton(GlyphSleep, PowerLabel(PowerAction.Sleep), capabilities.CanSleep,
            capabilities.SleepDisabledReason, () => _ = RunPowerAsync(PowerAction.Sleep)));
        row.Children.Add(BuildPowerButton(GlyphRestart, PowerLabel(PowerAction.Restart), capabilities.CanShutdown,
            capabilities.ShutdownDisabledReason, () => _ = RunPowerAsync(PowerAction.Restart), _powerConfirm.IsArmed(PowerAction.Restart)));
        row.Children.Add(BuildPowerButton(GlyphPower, PowerLabel(PowerAction.Shutdown), capabilities.CanShutdown,
            capabilities.ShutdownDisabledReason, () => _ = RunPowerAsync(PowerAction.Shutdown), _powerConfirm.IsArmed(PowerAction.Shutdown)));
        panel.Children.Add(row);
        if (_powerConfirm.Phase == PowerConfirmPhase.Armed && _powerConfirm.ArmedAction is { } armed)
        {
            panel.Children.Add(Muted($"{PowerActionRules.ConfirmPromptLabel(armed)}，几秒内不点自动取消", new Thickness(6, 2, 6, 0)));
        }
        else if (_powerConfirm.ExecutingAction is { } running)
        {
            panel.Children.Add(Muted(PowerActionRules.ExecutingLabel(running), new Thickness(6, 2, 6, 0)));
        }
        else if (!string.IsNullOrWhiteSpace(_powerFeedback))
        {
            panel.Children.Add(Muted(_powerFeedback, new Thickness(6, 2, 6, 0)));
        }
        return panel;
    }

    private static string PowerLabel(PowerAction action) => PowerActionRules.ActionLabel(action);

    private void LockNow()
    {
        _menu.IsOpen = false;
        if (!Interop.ShellSurfaceNativeMethods.LockWorkStation())
        {
            _report("无法锁定，请按 Win+L。");
        }
    }

    private async Task RunPowerAsync(PowerAction action)
    {
        var decision = _powerConfirm.Trigger(action, DateTimeOffset.UtcNow);
        if (decision.Kind == PowerConfirmDecisionKind.Ignored)
        {
            return;
        }
        _powerFeedback = null;
        if (decision.Kind == PowerConfirmDecisionKind.Armed)
        {
            _powerConfirmTimer?.Stop();
            _powerConfirmTimer = new DispatcherTimer(PowerConfirmStateMachine.DefaultArmTimeout, DispatcherPriority.Background,
                (_, _) =>
                {
                    _powerConfirmTimer?.Stop();
                    if (_powerConfirm.ExpireIfDue(DateTimeOffset.UtcNow) && _menu.IsOpen)
                    {
                        Render();
                    }
                }, _root.Dispatcher);
            _powerConfirmTimer.Start();
            Render();
            return;
        }

        _powerConfirmTimer?.Stop();
        if (action == PowerAction.Sleep)
        {
            // Sleep blocks until the computer wakes; close the panel first.
            _menu.IsOpen = false;
        }
        else
        {
            Render();
        }
        PowerActionResult result;
        try
        {
            result = await _services.Environment.RunPowerActionAsync(action);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StartupLog.WriteCrash("DockControlCenterPower", exception);
            result = new PowerActionResult(action, PowerActionOutcome.Failed, 0,
                PowerActionRules.Describe(action, PowerActionOutcome.Failed, 0));
        }
        _powerConfirm.CompleteExecution();
        if (result.Outcome == PowerActionOutcome.Started)
        {
            _menu.IsOpen = false;
            return;
        }
        if (_menu.IsOpen)
        {
            _powerFeedback = result.Message;
            Render();
        }
        else if (!string.IsNullOrWhiteSpace(result.Message))
        {
            _report(result.Message);
        }
    }

    private FrameworkElement BuildPowerButton(
        string glyph, string label, bool supported, string? disabledReason, Action action, bool armed = false)
    {
        var column = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var icon = Icon(glyph, 15);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        column.Children.Add(icon);
        column.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            Margin = new Thickness(0, 3, 0, 0),
            Foreground = _menu.TextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var button = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(2, 6, 2, 6),
            Margin = new Thickness(3),
            Background = armed ? _onBrush : System.Windows.Media.Brushes.Transparent,
            Cursor = supported ? Cursors.Hand : Cursors.Arrow,
            Opacity = supported ? 1 : 0.45,
            Child = column,
            Focusable = supported,
            ToolTip = supported ? null : disabledReason
        };
        AutomationProperties.SetName(button, armed ? $"确认{label}" : label);
        if (supported && !armed)
        {
            button.MouseEnter += (_, _) => button.Background = _menu.HoverBrush;
            button.MouseLeave += (_, _) => button.Background = System.Windows.Media.Brushes.Transparent;
        }
        if (supported)
        {
            button.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                action();
            };
            button.KeyDown += (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Space)
                {
                    e.Handled = true;
                    action();
                }
            };
        }
        return button;
    }

    // ---- Radios ----

    private async Task SwitchRadioAsync(string id)
    {
        var wifi = id == Core.Dock.DockControlCenterRules.Wifi;
        var current = wifi ? _snapshot.WifiRadio : _snapshot.Bluetooth;
        if (current == Core.Dock.DockRadioState.Disabled)
        {
            _report("无线已被飞行模式或硬件开关关闭，请先在 Windows 快速设置里打开。");
            return;
        }
        if (current == Core.Dock.DockRadioState.None)
        {
            if (wifi)
            {
                OpenPage(Page.Wifi);
            }
            return;
        }
        if (_busy || current == Core.Dock.DockRadioState.Busy)
        {
            return;
        }

        _busy = true;
        var on = current != Core.Dock.DockRadioState.On;
        _snapshot = wifi
            ? _snapshot with { WifiRadio = Core.Dock.DockRadioState.Busy }
            : _snapshot with { Bluetooth = Core.Dock.DockRadioState.Busy };
        Render();
        Interop.RadioSwitchResult result;
        try
        {
            result = await _services.SetRadioAsync(
                wifi ? Interop.RadioNativeInterop.WifiKind : Interop.RadioNativeInterop.BluetoothKind, on);
        }
        finally
        {
            _busy = false;
        }
        var message = result switch
        {
            Interop.RadioSwitchResult.Done => null,
            Interop.RadioSwitchResult.Denied =>
                "Windows 不允许切换无线电：请在“设置 → 隐私和安全性 → 无线电”里允许桌面应用控制。",
            Interop.RadioSwitchResult.Unavailable => "这台电脑没有这个无线设备。",
            _ => "没有切换成功，可以在 Windows 快速设置里再试。"
        };
        if (message is not null)
        {
            _report(message);
        }
        await RefreshAsync();
    }

    // ---- Small helpers ----

    private void OpenSettings(string uri)
    {
        _menu.IsOpen = false;
        _services.Environment.OpenSystemSettings(uri);
    }

    private Border BuildRow(string glyph, string label, string? tag, Action action)
    {
        var row = new DockPanel();
        var icon = Icon(glyph, 14);
        icon.Width = 24;
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        row.Children.Add(icon);
        if (tag is not null)
        {
            var tagText = Muted(tag, new Thickness(6, 0, 0, 0));
            tagText.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(tagText, System.Windows.Controls.Dock.Right);
            row.Children.Add(tagText);
        }
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13,
            Foreground = _menu.TextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        var border = BuildChip(string.Empty, action);
        border.Child = row;
        border.Background = System.Windows.Media.Brushes.Transparent;
        border.Padding = new Thickness(6, 6, 8, 6);
        border.Margin = new Thickness(2, 1, 2, 1);
        border.CornerRadius = new CornerRadius(8);
        AutomationProperties.SetName(border, label);
        border.MouseEnter += (_, _) => { if (border.Background == System.Windows.Media.Brushes.Transparent) border.Background = _menu.HoverBrush; };
        border.MouseLeave += (_, _) => { if (ReferenceEquals(border.Background, _menu.HoverBrush)) border.Background = System.Windows.Media.Brushes.Transparent; };
        return border;
    }

    private Border BuildIconButton(string glyph, string name, Action action)
    {
        var button = BuildChip(string.Empty, action);
        button.Background = System.Windows.Media.Brushes.Transparent;
        button.Padding = new Thickness(4);
        button.Margin = new Thickness(0);
        button.Child = Icon(glyph, 14);
        AutomationProperties.SetName(button, name);
        return button;
    }

    private TextBlock Icon(string glyph, double size) => new()
    {
        Text = glyph,
        FontFamily = IconFont,
        FontSize = size,
        Foreground = _menu.TextBrush,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private TextBlock Muted(string text, Thickness margin) => new()
    {
        Text = text,
        FontSize = 11,
        Opacity = 0.72,
        Margin = margin,
        TextWrapping = TextWrapping.Wrap,
        Foreground = _menu.TextBrush
    };

    private TextBlock SectionLabel(string text)
    {
        var label = Muted(text, new Thickness(6, 8, 6, 2));
        label.FontWeight = FontWeights.SemiBold;
        return label;
    }

    private static ScrollViewer Scroll(UIElement content, double maxHeight) => new()
    {
        Content = content,
        MaxHeight = maxHeight,
        Focusable = false,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
}
