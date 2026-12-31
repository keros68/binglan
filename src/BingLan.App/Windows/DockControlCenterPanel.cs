using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.TopBar;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace BingLan.App.Windows;

/// <summary>
/// What the control center needs from the app: the same system services the top bar uses,
/// so it works with the top bar turned off and never polls on its own.
/// </summary>
internal interface IDockControlCenterServices
{
    ITopBarEnvironment Environment { get; }

    void ReportActivity(nint monitor, TopBarActivity activity);

    IDisposable? SubscribeAudioChanges(Action changed) => null;

    /// <summary>Whether BingLan's own alert lifts and chimes are held back.</summary>
    bool AlertsMuted { get; }

    void SetAlertsMuted(bool muted);

    /// <summary>The WLAN and Bluetooth radios, read off the UI thread.</summary>
    Task<(DockRadioState Wifi, DockRadioState Bluetooth)> ReadRadiosAsync();

    /// <summary>Switches a radio (<see cref="Interop.RadioNativeInterop.WifiKind"/> or Bluetooth).</summary>
    Task<Interop.RadioSwitchResult> SetRadioAsync(int kind, bool on);

    /// <summary>External screens whose brightness can be set over DDC/CI.</summary>
    Task<IReadOnlyList<Interop.ExternalMonitorBrightness>> ReadExternalMonitorsAsync();

    int? LastExternalBrightnessCount => null;

    /// <summary>Sets an external screen's brightness; a newer call for the same screen wins.</summary>
    Task<bool> SetExternalBrightnessAsync(string deviceName, int percent);
}

/// <summary>
/// The Dock control center: large tiles with a status line, small one-click buttons, and an
/// edit mode that adds, removes and reorders them. It lives inside the Dock's own popup, so
/// it takes the Dock's colours and glass and closes like the Dock's menus.
/// </summary>
internal sealed partial class DockControlCenterPanel
{
    internal const double PanelWidth = 328d;
    private const double PanelMaxHeight = 560d;
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly DockState _state;
    private readonly IDockControlCenterServices _services;
    private readonly nint _monitor;
    private readonly Action _layoutChanged;
    private readonly Action<string> _report;
    private readonly Action? _openTray;
    private readonly NonActivatingPopupMenu _menu;
    private readonly StackPanel _root = new() { Width = PanelWidth, Margin = new Thickness(4, 2, 4, 4) };
    private readonly UniformGrid _largeTiles = new() { Columns = 2, Margin = new Thickness(0, 6, 0, 0) };
    private readonly UniformGrid _smallTiles = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly Brush _onBrush;
    private readonly Brush _tileBrush;
    private DockControlCenterSnapshot _snapshot = new(false, null, false, null, null);
    private bool _editing;
    private bool _timerOpen;
    private bool _busy;
    private DispatcherTimer? _networkRefresh;
    private bool _loadingAudio = true;
    private bool _loadingBattery = true;
    private int _pendingMonitorRows;
    private int _refreshVersion;

    // Start on press. Only slider availability affects the popup height.
    internal sealed class Readings(IDockControlCenterServices services)
    {
        internal Task<TopBarAudioSnapshot> Audio { get; } = services.Environment.ReadAudioSnapshotAsync();
        internal Task<TopBarBatterySnapshot> Battery { get; } = services.Environment.ReadBatterySnapshotAsync();
        internal Task<IReadOnlyList<ExternalMonitorBrightness>> Monitors { get; } = services.ReadExternalMonitorsAsync();
        internal Task<TopBarNetworkSnapshot> Network { get; } = services.Environment.ReadNetworkSnapshotAsync();
        internal Task<bool?> Microphone { get; } = services.Environment.ReadMicrophoneMutedAsync();
        internal Task<(DockRadioState Wifi, DockRadioState Bluetooth)> Radios { get; } = services.ReadRadiosAsync();

        internal async Task WaitForSlidersAsync(CancellationToken cancellationToken)
        {
            try
            {
                // A stalled display driver must not prevent access to the other controls.
                await Task.WhenAll(Audio, Battery, Monitors).WaitAsync(TimeSpan.FromMilliseconds(120), cancellationToken);
            }
            catch (TimeoutException) { }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                System.Diagnostics.Debug.WriteLine($"控制中心滑块读取未完成：{exception.Message}");
            }
        }
    }

    internal DockControlCenterPanel(
        NonActivatingPopupMenu menu,
        DockState state,
        IDockControlCenterServices services,
        Readings readings,
        nint monitor,
        Action layoutChanged,
        Action<string> report,
        Action? openTray = null)
    {
        _openTray = openTray;
        _menu = menu;
        _state = state;
        _services = services;
        _monitor = monitor;
        _layoutChanged = layoutChanged;
        _report = report;
        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        _onBrush = highContrast ? SystemColors.HighlightBrush : Frozen(Color.FromArgb(0x66, 0x1E, 0xA9, 0xFF));
        _tileBrush = highContrast ? SystemColors.ControlBrush : _menu.HoverBrush;
        AutomationProperties.SetName(_root, "控制中心");
        _menu.AddContent(_root, PanelMaxHeight);
        _menu.Closed += (_, _) => OnMenuClosed();
        _audioSubscription = _services.SubscribeAudioChanges(OnAudioChanged);
        // A radio switched on joins its network seconds later; re-read when the addresses change.
        _networkRefresh = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background,
            (_, _) =>
            {
                _networkRefresh?.Stop();
                if (_menu.IsOpen)
                {
                    _ = RefreshNetworkAsync();
                }
            }, _root.Dispatcher);
        _networkRefresh.Stop();
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        _pendingMonitorRows = services.LastExternalBrightnessCount ?? 1;
        _ = RefreshAsync(readings);
        Render();
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e) =>
        _root.Dispatcher.BeginInvoke(() =>
        {
            _networkRefresh?.Stop();
            _networkRefresh?.Start();
        });

    private static Page? PageOf(string id) => id switch
    {
        DockControlCenterRules.Wifi => Page.Wifi,
        DockControlCenterRules.Volume => Page.Sound,
        _ => null
    };

    internal static string? GlyphOf(string id) => id switch
    {
        DockControlCenterRules.Wifi => "\uE701",
        DockControlCenterRules.Bluetooth => "\uE702",
        DockControlCenterRules.Volume => "\uE767",
        DockControlCenterRules.DoNotDisturb => "\uE708",
        DockControlCenterRules.ShutdownTimer => "\uE823",
        DockControlCenterRules.Screenshot => "\uE924",
        DockControlCenterRules.Projection => "\uE7F4",
        DockControlCenterRules.Microphone => "\uE720",
        DockControlCenterRules.Lock => "\uE72E",
        DockControlCenterRules.TouchKeyboard => "\uE765",
        DockControlCenterRules.ShowDesktop => "\uE7F8",
        DockControlCenterRules.NotificationCenter => "\uEA8F",
        _ => null
    };

    private async Task RefreshAsync(Readings? initial = null)
    {
        var version = ++_refreshVersion;
        try
        {
            var readings = initial ?? new Readings(_services);
            var audioVersion = _audioReadVersion;
            var brightnessVersion = _brightnessWriteVersion;
            if (initial is null)
            {
                // Explicit refreshes keep the current controls until the new values are ready. One
                // device that fails or hangs must not hold back the others; each read reports itself.
                await Task.WhenAny(Task.WhenAll(readings.Audio, readings.Battery, readings.Monitors),
                    Task.Delay(TimeSpan.FromSeconds(2)));
                if (_audioClosed || version != _refreshVersion) return;
            }
            _ = ReadSliderAsync(readings.Audio, audio =>
            {
                _loadingAudio = false;
                // The initial endpoint notification can start another read before the first one returns.
                if (audio is not null && !_volumeWritePending && (_audio is null || audioVersion == _audioReadVersion))
                    ApplyAudioSnapshot(audio);
            });
            _ = ReadSliderAsync(readings.Battery, battery =>
            {
                _loadingBattery = false;
                if (brightnessVersion == _brightnessWriteVersion) _battery = battery;
            });
            _ = ReadSliderAsync(readings.Monitors, monitors =>
            {
                _pendingMonitorRows = 0;
                _monitors = monitors ?? [];
            });
            await Task.WhenAll(readings.Network, readings.Microphone, readings.Radios);
            if (_audioClosed || version != _refreshVersion) return;
            _network = readings.Network.Result;
            var wifiConnected = _network.IsConnected && _network.IsWireless;
            _snapshot = _snapshot with
            {
                WifiConnected = wifiConnected,
                WifiSsid = wifiConnected ? _network.CurrentSsid : null,
                DoNotDisturb = _services.AlertsMuted,
                MicrophoneMuted = readings.Microphone.Result,
                ShutdownUtc = _services.Environment.ReadScheduledShutdownUtc(),
                WifiRadio = readings.Radios.Result.Wifi,
                Bluetooth = readings.Radios.Result.Bluetooth
            };
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"控制中心状态读取失败：{exception}");
        }
        if (_audioClosed || version != _refreshVersion || _root.Children.Count == 0) return;
        if (initial is not null && _page == Page.Tiles && !_editing) RenderTiles();
        else if (IsVolumeDragging) _renderAfterDrag = true;
        else Render();
    }

    private async Task ReadSliderAsync<T>(Task<T> reading, Action<T?> apply) where T : class
    {
        var version = _refreshVersion;
        var pending = !reading.IsCompleted;
        T? value = null;
        try
        {
            value = await reading;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"控制中心滑块读取失败：{exception.Message}");
        }
        if (_audioClosed || version != _refreshVersion) return;
        apply(value);
        if (!pending || _root.Children.Count == 0) return;
        if (IsVolumeDragging) _renderAfterDrag = true;
        else Render();
    }

    /// <summary>
    /// Re-reads only the network and radios after an address change (VPN adapters and DHCP
    /// renewals raise these too), and leaves the panel alone while a slider is being dragged.
    /// </summary>
    private async Task RefreshNetworkAsync()
    {
        try
        {
            var network = _services.Environment.ReadNetworkSnapshotAsync();
            var radios = _services.ReadRadiosAsync();
            await Task.WhenAll(network, radios);
            _network = network.Result;
            var wifiConnected = network.Result.IsConnected && network.Result.IsWireless;
            _snapshot = _snapshot with
            {
                WifiConnected = wifiConnected,
                WifiSsid = wifiConnected ? network.Result.CurrentSsid : null,
                WifiRadio = radios.Result.Wifi,
                Bluetooth = radios.Result.Bluetooth
            };
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"控制中心网络状态读取失败：{exception}");
            return;
        }
        if (_menu.IsOpen && !(Mouse.Captured is DependencyObject captured && _root.IsAncestorOf(captured)))
        {
            if (_page == Page.Tiles && !_editing) RenderTiles();
            else Render();
        }
    }

    private void RenderTiles()
    {
        _volumeTile = null;
        _volumeStatus = null;
        _largeTiles.Children.Clear();
        foreach (var id in DockControlCenterRules.EffectiveLarge(_state))
            _largeTiles.Children.Add(BuildLargeTile(id));

        var smallTiles = DockControlCenterRules.EffectiveSmall(_state);
        _smallTiles.Children.Clear();
        _smallTiles.Columns = Math.Clamp(smallTiles.Count, 1, 4);
        foreach (var id in smallTiles)
            _smallTiles.Children.Add(BuildSmallTile(id));
    }

    private void Render()
    {
        _renderAfterDrag = false;
        _volumeSlider = null;
        _volumeMuteButton = null;
        _root.Children.Clear();
        if (_page != Page.Tiles)
        {
            _volumeTile = null;
            _volumeStatus = null;
            RenderPage();
            return;
        }
        _root.Children.Add(BuildHeader());
        RenderTiles();
        _root.Children.Add(_largeTiles);
        if (_timerOpen && !_editing)
        {
            _root.Children.Add(BuildTimerChoices());
        }

        _root.Children.Add(_smallTiles);

        if (_editing)
        {
            _root.Children.Add(BuildEditFooter());
        }
        else
        {
            if (BuildSliders() is { } sliders)
            {
                _root.Children.Add(sliders);
            }
            if (_openTray is { } openTray)
            {
                // Centered like the other full-width links, not a left-aligned row.
                var tray = BuildChip(string.Empty, () =>
                {
                    _menu.IsOpen = false;
                    openTray();
                });
                var content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                var trayIcon = Glyph(DockControlCenterRules.ShowDesktop, 13);
                trayIcon.Text = "\uE8A9";
                trayIcon.Margin = new Thickness(0, 0, 6, 0);
                content.Children.Add(trayIcon);
                content.Children.Add(new TextBlock { Text = "托盘图标", FontSize = 12.5, Foreground = _menu.TextBrush, VerticalAlignment = VerticalAlignment.Center });
                tray.Child = content;
                tray.HorizontalAlignment = HorizontalAlignment.Stretch;
                tray.Padding = new Thickness(10, 7, 10, 7);
                tray.Margin = new Thickness(3, 6, 3, 0);
                AutomationProperties.SetName(tray, "打开托盘图标");
                _root.Children.Add(tray);
            }
            _root.Children.Add(BuildPowerRow());
            _root.Children.Add(BuildLink("Windows 快速设置 ›", "打开 Windows 快速设置（Win+A）", async () =>
            {
                _menu.IsOpen = false;
                if (!await ShellSurfaceService.OpenQuickSettingsAsync("ms-settings:"))
                {
                    _report("无法打开快速设置，请打开 Windows 设置。");
                }
            }));
        }
    }

    private FrameworkElement BuildHeader()
    {
        var header = new DockPanel { Margin = new Thickness(6, 4, 2, 0) };
        var edit = BuildLink(_editing ? "完成" : "编辑", _editing ? "结束编辑" : "增删或排列磁贴", () =>
        {
            _editing = !_editing;
            _timerOpen = false;
            Render();
        });
        edit.Margin = new Thickness(0);
        DockPanel.SetDock(edit, System.Windows.Controls.Dock.Right);
        header.Children.Add(edit);
        header.Children.Add(new TextBlock
        {
            Text = "控制中心",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = _menu.TextBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        return header;
    }

    private FrameworkElement BuildLargeTile(string id)
    {
        var on = DockControlCenterRules.IsOn(id, _snapshot);
        var status = id == DockControlCenterRules.Volume && _loadingAudio && _audio is null
            ? "正在读取音量"
            : DockControlCenterRules.StatusText(id, _snapshot, DateTimeOffset.Now);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        text.Children.Add(new TextBlock
        {
            Text = DockControlCenterRules.DisplayName(id),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = _menu.TextBrush
        });
        if (status is not null)
        {
            var statusText = new TextBlock
            {
                Text = status,
                FontSize = 11,
                Opacity = 0.72,
                Foreground = _menu.TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 100,
                // Left, or a short status is centred under a wider title once MaxWidth applies.
                HorizontalAlignment = HorizontalAlignment.Left
            };
            text.Children.Add(statusText);
            if (id == DockControlCenterRules.Volume) _volumeStatus = statusText;
        }
        var row = new DockPanel();
        if (!_editing && PageOf(id) is { } page)
        {
            var chevron = BuildIconButton("\uE76C", $"{DockControlCenterRules.DisplayName(id)}详细设置", () => OpenPage(page));
            DockPanel.SetDock(chevron, System.Windows.Controls.Dock.Right);
            row.Children.Add(chevron);
        }
        var icon = Glyph(id, 18);
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(text);
        var name = status is null
            ? DockControlCenterRules.DisplayName(id)
            : $"{DockControlCenterRules.DisplayName(id)}：{status}";
        var tile = BuildTile(id, row, name, on, new Thickness(12, 10, 8, 10), 58);
        if (id == DockControlCenterRules.Volume) _volumeTile = tile as Border;
        return tile;
    }

    private FrameworkElement BuildSmallTile(string id)
    {
        var column = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var icon = Glyph(id, 16);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        column.Children.Add(icon);
        column.Children.Add(new TextBlock
        {
            Text = DockControlCenterRules.DisplayName(id),
            FontSize = 11,
            Margin = new Thickness(0, 4, 0, 0),
            Foreground = _menu.TextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var on = DockControlCenterRules.IsToggle(id) && DockControlCenterRules.IsOn(id, _snapshot);
        var name = DockControlCenterRules.StatusText(id, _snapshot, DateTimeOffset.Now) is { } status
            ? $"{DockControlCenterRules.DisplayName(id)}：{status}"
            : DockControlCenterRules.DisplayName(id);
        return BuildTile(id, column, name, on, new Thickness(4, 10, 4, 8), 60);
    }

    private FrameworkElement BuildTile(string id, UIElement content, string name, bool on, Thickness padding, double height)
    {
        var tile = new Border
        {
            Background = on ? _onBrush : _tileBrush,
            CornerRadius = new CornerRadius(12),
            Padding = padding,
            Margin = new Thickness(3),
            Height = height,
            Cursor = _editing ? Cursors.SizeAll : Cursors.Hand,
            Child = content,
            Focusable = true,
            Tag = id
        };
        AutomationProperties.SetName(tile, name);
        if (!_editing)
        {
            tile.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                Activate(id);
            };
            tile.KeyDown += (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Space)
                {
                    e.Handled = true;
                    Activate(id);
                }
            };
            return tile;
        }

        WireReorder(tile, id);

        var grid = new Grid();
        grid.Children.Add(tile);
        var remove = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = _menu.SeparatorBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = "×",
                FontSize = 12,
                Foreground = _menu.TextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        AutomationProperties.SetName(remove, $"移除{DockControlCenterRules.DisplayName(id)}");
        remove.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (DockControlCenterRules.Remove(_state, id))
            {
                _layoutChanged();
                Render();
            }
        };
        grid.Children.Add(remove);
        return grid;
    }

    private string? _dragId;
    private Point _dragStart;
    private bool _dragging;
    private Border? _dropTarget;

    /// <summary>
    /// In edit mode a tile is dragged onto another tile of its row to take that place; arrow
    /// keys move a focused tile one place.
    /// </summary>
    private void WireReorder(Border tile, string id)
    {
        tile.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _dragId = id;
            _dragStart = e.GetPosition(_root);
            _dragging = false;
            tile.CaptureMouse();
        };
        tile.MouseMove += (_, e) =>
        {
            if (_dragId != id || !tile.IsMouseCaptured)
            {
                return;
            }
            var position = e.GetPosition(_root);
            if (!_dragging && (position - _dragStart).Length < SystemParameters.MinimumHorizontalDragDistance * 2)
            {
                return;
            }
            _dragging = true;
            tile.Opacity = 0.6;
            ShowDropTarget(TileAt(position) is { } target && target != tile && SameRow(id, (string)target.Tag) ? target : null);
        };
        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            var target = _dragging ? _dropTarget : null;
            EndDrag(tile);
            if (target is { Tag: string targetId })
            {
                MoveTile(id, IndexInRow(targetId));
            }
        };
        tile.LostMouseCapture += (_, _) => EndDrag(tile);
        tile.KeyDown += (_, e) =>
        {
            var step = e.Key switch
            {
                Key.Left or Key.Up => -1,
                Key.Right or Key.Down => 1,
                _ => 0
            };
            if (step != 0)
            {
                e.Handled = true;
                if (MoveTile(id, IndexInRow(id) + step))
                {
                    FocusTile(id);
                }
            }
        };
    }

    private void EndDrag(Border tile)
    {
        _dragId = null;
        _dragging = false;
        tile.Opacity = 1;
        ShowDropTarget(null);
        if (tile.IsMouseCaptured)
        {
            tile.ReleaseMouseCapture();
        }
    }

    private void ShowDropTarget(Border? target)
    {
        if (ReferenceEquals(_dropTarget, target))
        {
            return;
        }
        if (_dropTarget is { } previous)
        {
            previous.BorderThickness = new Thickness(0);
        }
        _dropTarget = target;
        if (target is not null)
        {
            target.BorderBrush = _menu.TextBrush;
            target.BorderThickness = new Thickness(1.5);
        }
    }

    private Border? TileAt(Point position)
    {
        var hit = _root.InputHitTest(position) as DependencyObject;
        while (hit is not null && !ReferenceEquals(hit, _root))
        {
            if (hit is Border { Tag: string } border)
            {
                return border;
            }
            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    private bool SameRow(string first, string second)
    {
        var large = DockControlCenterRules.EffectiveLarge(_state);
        return large.Contains(first) == large.Contains(second);
    }

    private int IndexInRow(string id)
    {
        var large = DockControlCenterRules.EffectiveLarge(_state);
        return (large.Contains(id) ? large : DockControlCenterRules.EffectiveSmall(_state)).ToList().IndexOf(id);
    }

    private bool MoveTile(string id, int index)
    {
        if (index < 0 || !DockControlCenterRules.Move(_state, id, index))
        {
            return false;
        }
        _layoutChanged();
        Render();
        return true;
    }

    private void FocusTile(string id) =>
        _root.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            foreach (var border in Descendants(_root).OfType<Border>())
            {
                if (border.Tag is string tag && tag == id)
                {
                    border.Focus();
                    return;
                }
            }
        });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var nested in Descendants(child))
            {
                yield return nested;
            }
        }
    }

    private void Activate(string id)
    {
        switch (id)
        {
            case DockControlCenterRules.Wifi:
                _ = SwitchRadioAsync(id);
                break;
            case DockControlCenterRules.Bluetooth:
                _ = SwitchRadioAsync(id);
                break;
            case DockControlCenterRules.DoNotDisturb:
                _services.SetAlertsMuted(!_snapshot.DoNotDisturb);
                _snapshot = _snapshot with { DoNotDisturb = !_snapshot.DoNotDisturb };
                Render();
                break;
            case DockControlCenterRules.ShutdownTimer:
                _timerOpen = !_timerOpen;
                Render();
                break;
            case DockControlCenterRules.Microphone:
                _ = ToggleMicrophoneAsync();
                break;
            case DockControlCenterRules.Volume:
                _ = ToggleSpeakerAsync();
                break;
            case DockControlCenterRules.Screenshot:
                Close(ShellSurfaceService.OpenScreenClip, "无法打开截图工具，请按 Win+Shift+S。");
                break;
            case DockControlCenterRules.Projection:
                Close(ShellSurfaceNativeMethods.OpenProjection, "无法打开投影，请按 Win+P。");
                break;
            case DockControlCenterRules.Lock:
                Close(ShellSurfaceNativeMethods.LockWorkStation, "无法锁定，请按 Win+L。");
                break;
            case DockControlCenterRules.TouchKeyboard:
                Close(ShellSurfaceService.OpenTouchKeyboard, "无法打开触摸键盘。");
                break;
            case DockControlCenterRules.ShowDesktop:
                _menu.IsOpen = false;
                _ = ShowDesktopAsync();
                break;
            case DockControlCenterRules.NotificationCenter:
                _menu.IsOpen = false;
                _ = OpenNotificationCenterAsync();
                break;
        }
    }

    // Closes the panel first, so a system surface it opens is not covered or dismissed by it.
    private void Close(Func<bool> action, string? failure = null)
    {
        _menu.IsOpen = false;
        if (!action())
        {
            _report(failure ?? "无法打开 Windows 设置。");
        }
    }

    private async Task OpenNotificationCenterAsync()
    {
        if (await ShellSurfaceService.OpenNotificationCenterAsync() != ShellSurfaceResult.Opened)
        {
            _report($"无法打开通知中心，请按 Win+{ShellSurfaceNativeMethods.NotificationCenterKey}。");
        }
    }

    private async Task ShowDesktopAsync()
    {
        if (!await ShellSurfaceService.ToggleDesktopAsync(DesktopToggleSource.ControlCenter))
        {
            _report("无法显示桌面，请按 Win+D。");
        }
    }

    private async Task ToggleMicrophoneAsync()
    {
        if (_busy || _snapshot.MicrophoneMuted is not { } muted)
        {
            return;
        }
        _busy = true;
        try
        {
            if (await _services.Environment.SetMicrophoneMutedAsync(!muted))
            {
                _snapshot = _snapshot with { MicrophoneMuted = !muted };
            }
            else
            {
                _report("麦克风静音没有切换成功。");
            }
        }
        finally
        {
            _busy = false;
        }
        if (_menu.IsOpen)
        {
            Render();
        }
    }

    private async Task ToggleSpeakerAsync()
    {
        if (_busy || _snapshot.SpeakerMuted is not { } muted)
        {
            return;
        }
        var version = ++_volumeWriteVersion;
        ++_audioReadVersion;
        _volumeWritePending = true;
        _busy = true;
        try
        {
            if (_audio is { } current) ApplyAudioSnapshot(current with { MasterMuted = !muted });
            UpdateAudioVisuals();
            if (!await _services.Environment.SetMasterMuteAsync(!muted))
            {
                _report("静音没有切换成功。");
            }
            else if (version == _volumeWriteVersion && !_audioClosed && _audio is { } applied)
            {
                _services.ReportActivity(_monitor, new(muted ? TopBarActivityKind.Volume : TopBarActivityKind.Muted,
                    applied.MasterPercent));
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine(exception);
            _report("静音没有切换成功。");
        }
        finally
        {
            _busy = false;
            if (version == _volumeWriteVersion) _volumeWritePending = false;
        }
        if (version == _volumeWriteVersion) await RefreshAudioAsync();
    }

    private FrameworkElement BuildTimerChoices()
    {
        var panel = new WrapPanel { Margin = new Thickness(6, 2, 6, 4) };
        foreach (var minutes in ScheduledShutdownRules.PresetMinutes.Take(4))
        {
            var captured = minutes;
            panel.Children.Add(BuildChip(ScheduledShutdownRules.FormatPresetLabel(captured),
                () => _ = RunShutdownAsync(() => _services.Environment.ScheduleShutdownAsync(captured))));
        }
        if (_snapshot.ShutdownUtc is not null)
        {
            panel.Children.Add(BuildChip("取消定时", () => _ = RunShutdownAsync(_services.Environment.CancelScheduledShutdownAsync)));
        }
        return panel;
    }

    private async Task RunShutdownAsync(Func<Task<ScheduledShutdownResult>> operation)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        ScheduledShutdownResult result;
        try
        {
            result = await operation();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"定时关机失败：{exception}");
            result = new ScheduledShutdownResult(false, "定时关机操作失败，请稍后重试。");
        }
        finally
        {
            _busy = false;
        }
        if (!result.Succeeded && result.Error is { } message)
        {
            _report(message);
        }
        _timerOpen = false;
        await RefreshAsync();
    }

    private FrameworkElement BuildEditFooter()
    {
        var footer = new StackPanel { Margin = new Thickness(6, 6, 6, 2) };
        footer.Children.Add(new TextBlock
        {
            Text = "拖动磁贴排列顺序（键盘用方向键），点 × 移除，点下面的项目加入。",
            FontSize = 11,
            Opacity = 0.72,
            TextWrapping = TextWrapping.Wrap,
            Foreground = _menu.TextBrush
        });
        var available = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var id in DockControlCenterRules.Available(_state))
        {
            var captured = id;
            available.Children.Add(BuildChip("+ " + DockControlCenterRules.DisplayName(id), () =>
            {
                if (DockControlCenterRules.Add(_state, captured))
                {
                    _layoutChanged();
                    Render();
                }
            }));
        }
        if (available.Children.Count == 0)
        {
            available.Children.Add(new TextBlock { Text = "都已加入", FontSize = 11, Opacity = 0.72, Foreground = _menu.TextBrush });
        }
        footer.Children.Add(available);
        var reset = BuildLink("恢复默认", "恢复默认的磁贴", () =>
        {
            DockControlCenterRules.Reset(_state);
            _layoutChanged();
            Render();
        });
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Margin = new Thickness(0, 4, 0, 0);
        footer.Children.Add(reset);
        return footer;
    }

    private Border BuildChip(string label, Action action)
    {
        var chip = new Border
        {
            Background = _tileBrush,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 6, 6),
            Cursor = Cursors.Hand,
            Focusable = true,
            Child = new TextBlock { Text = label, FontSize = 12, Foreground = _menu.TextBrush }
        };
        AutomationProperties.SetName(chip, label);
        chip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            action();
        };
        chip.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space)
            {
                e.Handled = true;
                action();
            }
        };
        return chip;
    }

    private Border BuildLink(string label, string name, Action action)
    {
        var link = BuildChip(label, action);
        link.Background = Brushes.Transparent;
        link.HorizontalAlignment = HorizontalAlignment.Right;
        link.Margin = new Thickness(0, 6, 0, 0);
        AutomationProperties.SetName(link, name);
        return link;
    }

    private TextBlock Glyph(string id, double size) => new()
    {
        Text = GlyphOf(id) ?? string.Empty,
        FontFamily = IconFont,
        FontSize = size,
        Foreground = _menu.TextBrush,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
