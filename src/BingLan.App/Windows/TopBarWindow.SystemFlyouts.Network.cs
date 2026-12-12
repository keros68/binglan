using System.Windows;
using System.Windows.Controls;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.App.Windows;

public partial class TopBarWindow
{
    // ---------------------------------------------------------------- 网络与 Wi-Fi 浮层

    private async void ToggleNetworkFlyout(Button button)
    {
        if (_networkFlyout?.IsOpen == true)
        {
            CloseNetworkFlyout();
            return;
        }

        CloseFlyoutsBeforeOpening();

        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var look = ResolveSystemFlyoutLook(highContrast);
        var card = CreateSystemFlyoutCard(highContrast, look, width: 300);
        var generation = ++_networkFlyoutGeneration;

        var task = _environment.ReadNetworkSnapshotAsync();
        var completedSync = task.IsCompletedSuccessfully;
        card.Child = completedSync
            ? BuildNetworkFlyoutContent(task.Result, card, highContrast, look.Palette, generation, statusNotice: null)
            : BuildFlyoutLoadingContent("网络", highContrast, look.Palette);

        var flyout = CreateSystemFlyoutPopup(button, card, look, 300, closed =>
        {
            if (ReferenceEquals(_networkFlyout, closed))
            {
                _networkFlyout = null;
            }
        });
        _networkFlyout = flyout;
        flyout.IsOpen = true;
        OnFlyoutOpened();

        if (completedSync)
        {
            return;
        }

        try
        {
            var snapshot = await task;
            if (_closing || generation != _networkFlyoutGeneration || !ReferenceEquals(_networkFlyout, flyout))
            {
                return;
            }
            card.Child = BuildNetworkFlyoutContent(snapshot, card, highContrast, look.Palette, generation, statusNotice: null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StartupLog.WriteCrash("TopBarNetworkFlyout", ex);
            if (!_closing && generation == _networkFlyoutGeneration && ReferenceEquals(_networkFlyout, flyout))
            {
                card.Child = BuildNetworkFlyoutContent(TopBarNetworkSnapshot.Disconnected, card, highContrast, look.Palette, generation, statusNotice: null);
            }
        }
    }

    private FrameworkElement BuildNetworkFlyoutContent(
        TopBarNetworkSnapshot snapshot,
        Border card,
        bool highContrast,
        TopBarFlyoutPalette flyoutPalette,
        int generation,
        string? statusNotice)
    {
        var inkBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Foreground);
        var mutedOpacity = highContrast ? 1.0 : 0.68;
        var root = new StackPanel();

        // Header
        var header = new DockPanel { Margin = new Thickness(4, 0, 2, 8) };
        if (snapshot.HasWifiInterface && snapshot.InterfaceGuid != Guid.Empty)
        {
            var refreshGlyph = new TextBlock
            {
                Text = GlyphRefresh,
                FontFamily = StatusIconFont,
                FontSize = 12,
                Foreground = inkBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var refreshBtn = CreateFlyoutIconButton(
                highContrast,
                flyoutPalette,
                refreshGlyph,
                size: 26,
                automationName: "刷新附近 WLAN 列表");
            refreshBtn.Click += async (_, _) =>
            {
                var actionGen = ++_networkActionGeneration;
                _networkBusyCount++;
                try
                {
                    var scanStarted = await _environment.TriggerWifiScanAsync(snapshot.InterfaceGuid);
                    if (_closing || generation != _networkFlyoutGeneration || actionGen != _networkActionGeneration) return;
                    if (!scanStarted)
                    {
                        card.Child = BuildNetworkFlyoutContent(snapshot, card, highContrast, flyoutPalette, generation, "扫描请求未成功，请稍后重试");
                        return;
                    }
                    card.Child = BuildNetworkFlyoutContent(snapshot, card, highContrast, flyoutPalette, generation, "正在扫描附近网络…");
                    for (var attempt = 0; attempt < 3; attempt++)
                    {
                        await Task.Delay(1200);
                        if (_closing || generation != _networkFlyoutGeneration || actionGen != _networkActionGeneration || _networkFlyout?.IsOpen != true) return;
                        var refreshed = await _environment.ReadNetworkSnapshotAsync();
                        if (_closing || generation != _networkFlyoutGeneration || actionGen != _networkActionGeneration || _networkFlyout?.IsOpen != true) return;
                        card.Child = BuildNetworkFlyoutContent(refreshed, card, highContrast, flyoutPalette, generation, attempt < 2 ? "正在更新网络列表…" : null);
                    }
                }
                finally
                {
                    _networkBusyCount = Math.Max(0, _networkBusyCount - 1);
                }
            };
            DockPanel.SetDock(refreshBtn, System.Windows.Controls.Dock.Right);
            header.Children.Add(refreshBtn);
        }
        header.Children.Add(new TextBlock
        {
            Text = "网络",
            Foreground = inkBrush,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(header);

        // Active connection card
        var connCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = highContrast ? SystemColors.ControlBrush : FrozenBrush(flyoutPalette.BadgeBackground),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(2, 0, 2, 8)
        };
        var connGrid = new Grid();
        connGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        connGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        connGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var connGlyph = new TextBlock
        {
            Text = !snapshot.IsConnected
                ? GlyphWifiOff
                : !snapshot.IsWireless
                    ? GlyphEthernet
                    : WifiGlyphForQuality(snapshot.SignalQuality),
            FontFamily = StatusIconFont,
            FontSize = 15,
            Foreground = highContrast ? SystemColors.ControlTextBrush : inkBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(connGlyph, 0);
        connGrid.Children.Add(connGlyph);

        var connInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        connInfo.Children.Add(new TextBlock
        {
            Text = snapshot.ConnectionTitle,
            Foreground = highContrast ? SystemColors.ControlTextBrush : inkBrush,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var detailParts = new List<string>();
        if (snapshot.IsConnected && snapshot.IsWireless && snapshot.SignalQuality is { } quality)
        {
            detailParts.Add($"信号 {quality}%");
        }
        if (TopBarControlRules.FormatLinkSpeed(snapshot.LinkSpeedBitsPerSecond) is { } speed)
        {
            detailParts.Add(speed);
        }
        if (!string.IsNullOrWhiteSpace(snapshot.Ipv4Address))
        {
            detailParts.Add(snapshot.Ipv4Address);
        }
        connInfo.Children.Add(new TextBlock
        {
            Text = !snapshot.IsConnected
                ? "当前没有活跃网络连接"
                : detailParts.Count > 0 ? string.Join(" · ", detailParts) : "已连接",
            Foreground = highContrast ? SystemColors.ControlTextBrush : inkBrush,
            Opacity = mutedOpacity,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(connInfo, 1);
        connGrid.Children.Add(connInfo);

        if (snapshot.IsConnected && snapshot.IsWireless && snapshot.InterfaceGuid != Guid.Empty)
        {
            var disconnectBtn = CreateInputMethodActionButton(
                highContrast,
                isActive: false,
                flyoutPalette,
                new TextBlock
                {
                    Text = "断开",
                    Foreground = inkBrush,
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                },
                automationName: "断开当前 WLAN 连接");
            disconnectBtn.MinHeight = 26;
            disconnectBtn.Margin = new Thickness(6, 0, 0, 0);
            disconnectBtn.Click += async (_, _) =>
            {
                var actionGen = ++_networkActionGeneration;
                _networkBusyCount++;
                try
                {
                    var ok = await _environment.DisconnectWifiAsync(snapshot.InterfaceGuid);
                    if (_closing || generation != _networkFlyoutGeneration || actionGen != _networkActionGeneration) return;
                    if (!ok)
                    {
                        card.Child = BuildNetworkFlyoutContent(snapshot, card, highContrast, flyoutPalette, generation, "断开请求未成功");
                        return;
                    }
                    card.Child = BuildNetworkFlyoutContent(snapshot, card, highContrast, flyoutPalette, generation, "正在断开连接…");
                    for (var attempt = 0; attempt < 4; attempt++)
                    {
                        await Task.Delay(500);
                        if (_closing || generation != _networkFlyoutGeneration || actionGen != _networkActionGeneration || _networkFlyout?.IsOpen != true) return;
                        RefreshSystemFacts();
                        var refreshed = await _environment.ReadNetworkSnapshotAsync();
                        if (_closing || generation != _networkFlyoutGeneration || actionGen != _networkActionGeneration || _networkFlyout?.IsOpen != true) return;
                        var done = !refreshed.IsConnected || !refreshed.IsWireless;
                        card.Child = BuildNetworkFlyoutContent(refreshed, card, highContrast, flyoutPalette, generation, done || attempt == 3 ? null : "正在断开连接…");
                        if (done) break;
                    }
                }
                finally
                {
                    _networkBusyCount = Math.Max(0, _networkBusyCount - 1);
                }
            };
            Grid.SetColumn(disconnectBtn, 2);
            connGrid.Children.Add(disconnectBtn);
        }

        connCard.Child = connGrid;
        root.Children.Add(connCard);

        if (!string.IsNullOrWhiteSpace(statusNotice))
        {
            root.Children.Add(new TextBlock
            {
                Text = statusNotice,
                Foreground = inkBrush,
                Opacity = mutedOpacity,
                FontSize = 11,
                Margin = new Thickness(6, 0, 6, 6)
            });
        }

        // Available Wi-Fi networks
        if (snapshot.HasWifiInterface)
        {
            root.Children.Add(CreateFlyoutSectionLabel("WLAN 网络", inkBrush, mutedOpacity));
            if (snapshot.WifiListAccessDenied)
            {
                var noticeBox = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = highContrast ? SystemColors.ControlBrush : FrozenBrush(flyoutPalette.BadgeBackground),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(2, 2, 2, 4)
                };
                var noticeStack = new StackPanel();
                noticeStack.Children.Add(new TextBlock
                {
                    Text = "系统未开启桌面应用位置权限，无法列出附近 WLAN。",
                    Foreground = highContrast ? SystemColors.ControlTextBrush : inkBrush,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 6)
                });
                var locBtn = CreateInputMethodActionButton(
                    highContrast,
                    isActive: true,
                    flyoutPalette,
                    new TextBlock
                    {
                        Text = "打开位置权限设置…",
                        Foreground = highContrast ? SystemColors.HighlightTextBrush : inkBrush,
                        FontSize = 12,
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    automationName: "打开 Windows 位置权限设置");
                locBtn.MinHeight = 28;
                locBtn.Click += (_, _) =>
                {
                    CloseNetworkFlyout();
                    _environment.OpenSystemSettings("ms-settings:privacy-location");
                };
                noticeStack.Children.Add(locBtn);
                noticeBox.Child = noticeStack;
                root.Children.Add(noticeBox);
            }
            else if (snapshot.AvailableNetworks.Count == 0)
            {
                root.Children.Add(new TextBlock
                {
                    Text = "附近暂无可用 WLAN 网络",
                    Foreground = inkBrush,
                    Opacity = mutedOpacity,
                    FontSize = 12,
                    Margin = new Thickness(6, 2, 6, 6)
                });
            }
            else
            {
                var wifiList = new StackPanel();
                foreach (var net in snapshot.AvailableNetworks)
                {
                    var captured = net;
                    var rowInk = highContrast && net.IsConnected ? SystemColors.HighlightTextBrush : inkBrush;
                    var rowGrid = new Grid();
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var sigIcon = new TextBlock
                    {
                        Text = WifiGlyphForQuality(net.SignalQuality),
                        FontFamily = StatusIconFont,
                        FontSize = 13,
                        Foreground = rowInk,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(sigIcon, 0);
                    rowGrid.Children.Add(sigIcon);

                    var ssidText = new TextBlock
                    {
                        Text = net.Ssid,
                        Foreground = rowInk,
                        FontSize = 12,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(4, 0, 6, 0)
                    };
                    Grid.SetColumn(ssidText, 1);
                    rowGrid.Children.Add(ssidText);

                    var trailing = new StackPanel
                    {
                        Orientation = System.Windows.Controls.Orientation.Horizontal,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    if (net.IsSecured && !net.IsConnected)
                    {
                        trailing.Children.Add(new TextBlock
                        {
                            Text = GlyphLock,
                            FontFamily = StatusIconFont,
                            FontSize = 10,
                            Foreground = rowInk,
                            Opacity = mutedOpacity,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, 0, 4, 0)
                        });
                    }
                    var tagText = net.IsConnected ? "已连接" : net.IsSaved ? "已保存" : "需在设置连接";
                    trailing.Children.Add(new TextBlock
                    {
                        Text = tagText,
                        Foreground = rowInk,
                        Opacity = net.IsConnected ? 1.0 : mutedOpacity,
                        FontSize = 11,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    Grid.SetColumn(trailing, 2);
                    rowGrid.Children.Add(trailing);

                    var netBtn = CreateInputMethodActionButton(
                        highContrast,
                        isActive: net.IsConnected,
                        flyoutPalette,
                        rowGrid,
                        automationName: net.IsConnected
                            ? $"WLAN {net.Ssid} 已连接"
                            : net.IsSaved ? $"连接到已保存 WLAN {net.Ssid}" : $"在系统设置中连接 {net.Ssid}");
                    netBtn.Click += async (_, _) =>
                    {
                        if (captured.IsConnected) return;
                        if (captured.IsSaved && !string.IsNullOrWhiteSpace(captured.ProfileName) && snapshot.InterfaceGuid != Guid.Empty)
                        {
                            var actionGen = ++_networkActionGeneration;
                            _networkBusyCount++;
                            try
                            {
                                card.Child = BuildNetworkFlyoutContent(
                                    snapshot, card, highContrast, flyoutPalette, generation, $"正在连接 {captured.Ssid}…");
                                var ok = await _environment.ConnectSavedWifiAsync(snapshot.InterfaceGuid, captured.ProfileName!);
                                if (_closing || generation != _networkFlyoutGeneration || actionGen != _networkActionGeneration) return;
                                if (!ok)
                                {
                                    card.Child = BuildNetworkFlyoutContent(
                                        snapshot, card, highContrast, flyoutPalette, generation, $"连接 {captured.Ssid} 未成功，可尝试在系统设置中连接");
                                    return;
                                }
                                for (var attempt = 0; attempt < 4; attempt++)
                                {
                                    await Task.Delay(750);
                                    if (_closing || generation != _networkFlyoutGeneration || actionGen != _networkActionGeneration || _networkFlyout?.IsOpen != true) return;
                                    RefreshSystemFacts();
                                    var refreshed = await _environment.ReadNetworkSnapshotAsync();
                                    if (_closing || generation != _networkFlyoutGeneration || actionGen != _networkActionGeneration || _networkFlyout?.IsOpen != true) return;
                                    var connectedTarget = string.Equals(refreshed.CurrentSsid, captured.Ssid, StringComparison.Ordinal);
                                    card.Child = BuildNetworkFlyoutContent(
                                        refreshed, card, highContrast, flyoutPalette, generation,
                                        connectedTarget || attempt == 3 ? null : $"正在连接 {captured.Ssid}…");
                                    if (connectedTarget) break;
                                }
                            }
                            finally
                            {
                                _networkBusyCount = Math.Max(0, _networkBusyCount - 1);
                            }
                        }
                        else
                        {
                            CloseNetworkFlyout();
                            _environment.OpenSystemSettings("ms-settings:network-wifi");
                        }
                    };
                    wifiList.Children.Add(netBtn);
                }

                root.Children.Add(CreateFlyoutScrollViewer(wifiList, maxHeight: 204, inkBrush, highContrast));
            }
        }

        root.Children.Add(CreateFlyoutDivider(highContrast, flyoutPalette));
        root.Children.Add(CreateFlyoutFooterButton(
            "网络和 Wi-Fi 设置…",
            "打开 Windows 网络和 Wi-Fi 设置",
            highContrast,
            flyoutPalette,
            inkBrush,
            () =>
            {
                CloseNetworkFlyout();
                _environment.OpenSystemSettings("ms-settings:network-wifi");
            }));
        return root;
    }
}
