using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using BingLan.Core.Models;
using BingLan.Core.TopBar;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;

namespace BingLan.App.Windows;

public sealed partial class TopBarWindow
{
    // ---------------------------------------------------------------- 外设电量浮层

    internal Popup? PeripheralBatteryFlyout => _peripheralFlyout;

    /// <summary>外设电量显示设备图标和百分比，数据不变时复用现有内容。</summary>
    internal void RenderPeripheralModule()
    {
        if (_peripheralRoot is null)
        {
            return;
        }

        var snapshot = _environment.ReadPeripheralBattery();
        if (_peripheralFlyout is { IsOpen: true, Child: Border flyoutCard }
            && !ReferenceEquals(_peripheralFlyoutSnapshot, snapshot))
        {
            var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
            flyoutCard.Child = BuildPeripheralBatteryCard(highContrast, ResolveSystemFlyoutLook(highContrast).Palette, snapshot);
        }
        var shown = TopBarModuleRules.ShownPeripherals(snapshot);
        if (_modules.TryGetValue(TopBarModuleKind.PeripheralBattery, out var element))
        {
            SetModuleGlassToolTip(element, TopBarModuleRules.FormatPeripheralBatteryTooltip(snapshot));
        }

        var signature = shown.Count == 0
            ? $"empty:{snapshot.Status}"
            : $"{snapshot.Status}|" + string.Join(";", shown.Select(d =>
                $"{d.Key}:{d.Kind}:{d.Percent}:{d.Charging}:{d.Asleep}"));
        if (signature == _peripheralSignature)
        {
            return;
        }
        _peripheralSignature = signature;

        _peripheralRoot.Children.Clear();
        if (shown.Count == 0)
        {
            _peripheralRoot.Children.Add(new TextBlock
            {
                Text = GlyphBatteryUnknown,
                FontFamily = StatusIconFont,
                FontSize = 16,
                Opacity = 0.92,
                VerticalAlignment = VerticalAlignment.Center
            });
            return;
        }

        var first = true;
        foreach (var device in shown)
        {
            var group = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = first ? new Thickness(0) : new Thickness(10, 0, 0, 0),
                Opacity = device.Asleep ? 0.55 : 1.0
            };
            first = false;
            var kindIcon = new TextBlock
            {
                Text = PeripheralKindGlyph(device.Kind),
                FontFamily = StatusIconFont,
                FontSize = 14,
                Opacity = 0.92,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 1)
            };
            kindIcon.SetResourceReference(TextBlock.ForegroundProperty, "TopBarInkBrush");
            group.Children.Add(kindIcon);
            var value = CreateValueText();
            value.Text = TopBarModuleRules.FormatPeripheralPercent(device.Percent);
            value.Margin = new Thickness(0, 0, 0, 1);
            group.Children.Add(value);
            _peripheralRoot.Children.Add(group);
        }
    }

    private void TogglePeripheralBatteryFlyout(Button button)
    {
        if (_peripheralFlyout?.IsOpen == true)
        {
            ClosePeripheralBatteryFlyout();
            return;
        }

        CloseFlyoutsBeforeOpening();
        _environment.RefreshPeripheralBatteryIfDue();

        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var look = ResolveSystemFlyoutLook(highContrast);
        const double width = 286;
        var card = CreateSystemFlyoutCard(highContrast, look, width);
        card.Child = BuildPeripheralBatteryCard(highContrast, look.Palette, _environment.ReadPeripheralBattery());
        var flyout = CreateSystemFlyoutPopup(button, card, look, width, closed =>
        {
            if (ReferenceEquals(_peripheralFlyout, closed))
            {
                _peripheralFlyout = null;
                _peripheralFlyoutSnapshot = null;
            }
        });
        _peripheralFlyout = flyout;
        flyout.IsOpen = true;
        OnFlyoutOpened();
    }

    private FrameworkElement BuildPeripheralBatteryCard(
        bool highContrast, TopBarFlyoutPalette flyoutPalette, PeripheralBatterySnapshot snapshot)
    {
        var inkBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Foreground);
        var mutedOpacity = highContrast ? 1.0 : 0.68;
        var panel = new StackPanel();

        _peripheralFlyoutSnapshot = snapshot;
        var header = new DockPanel { Margin = new Thickness(6, 0, 6, 8) };
        var title = new TextBlock
        {
            Text = "外设电量",
            Foreground = inkBrush,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        var hint = new TextBlock
        {
            Text = snapshot.Status switch
            {
                PeripheralBatteryStatus.SourceUnavailable => "暂不可用",
                PeripheralBatteryStatus.Stale => "显示上次数据",
                _ => snapshot.UpdatedAt is { } updated ? $"{updated.LocalDateTime:HH:mm} 更新" : string.Empty
            },
            Foreground = inkBrush,
            Opacity = mutedOpacity,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(hint, System.Windows.Controls.Dock.Right);
        header.Children.Add(hint);
        header.Children.Add(title);
        panel.Children.Add(header);

        if (snapshot.Status is PeripheralBatteryStatus.SourceUnavailable)
        {
            var unavailableMessage = !string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                ? snapshot.ErrorMessage
                : "暂时读不到系统设备电量，稍后会自动重试。";
            panel.Children.Add(new TextBlock
            {
                Text = unavailableMessage,
                Foreground = inkBrush,
                Opacity = mutedOpacity,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(6, 0, 6, 6)
            });
        }
        else
        {
            if (snapshot.Status == PeripheralBatteryStatus.Stale && !string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = snapshot.ErrorMessage,
                    Foreground = highContrast ? SystemColors.WindowTextBrush : FreezeColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)),
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6, 0, 6, 6)
                });
            }

            if (snapshot.Devices.Count == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = !string.IsNullOrWhiteSpace(snapshot.ErrorMessage) && snapshot.Status != PeripheralBatteryStatus.Stale
                        ? snapshot.ErrorMessage
                        : snapshot.Status == PeripheralBatteryStatus.NoData
                            ? "正在读取外设电量…"
                            : "暂未检测到 Windows 能读到电量的蓝牙设备",
                    Foreground = inkBrush,
                    Opacity = mutedOpacity,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6, 0, 6, 6)
                });
            }
            else
            {
                foreach (var device in snapshot.Devices)
                {
                    panel.Children.Add(BuildPeripheralBatteryRow(device, inkBrush, mutedOpacity));
                }
            }
        }

        panel.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(4, 6, 4, 6),
            Background = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Divider)
        });

        var refreshButton = CreateInputMethodActionButton(
            highContrast,
            isActive: false,
            flyoutPalette,
            content: new TextBlock
            {
                Text = "立即刷新",
                Foreground = inkBrush,
                Opacity = highContrast ? 1.0 : 0.85,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            },
            automationName: "立即刷新外设电量");
        refreshButton.Click += (_, _) =>
        {
            _environment.ForceRefreshPeripheralBattery();
            RenderPeripheralModule();
        };
        panel.Children.Add(refreshButton);

        var settingsButton = CreateInputMethodActionButton(
            highContrast,
            isActive: false,
            flyoutPalette,
            content: new TextBlock
            {
                Text = "外设电量设置…",
                Foreground = inkBrush,
                Opacity = highContrast ? 1.0 : 0.85,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            },
            automationName: "打开外设电量设置");
        settingsButton.Click += (_, _) =>
        {
            ClosePeripheralBatteryFlyout();
            _environment.OpenTopBarSettings(TopBarModuleKind.PeripheralBattery);
        };
        panel.Children.Add(settingsButton);
        return panel;
    }

    private FrameworkElement BuildPeripheralBatteryRow(
        PeripheralDevice device, Brush inkBrush, double mutedOpacity)
    {
        var grid = new Grid { Margin = new Thickness(6, 3, 6, 3), Opacity = device.Asleep ? 0.55 : 1.0 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock
        {
            Text = PeripheralKindGlyph(device.Kind),
            FontFamily = StatusIconFont,
            Foreground = inkBrush,
            FontSize = 16,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });

        var left = new StackPanel();
        left.Children.Add(new TextBlock
        {
            Text = device.Name,
            Foreground = inkBrush,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        left.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(device.Via)
                ? TopBarModuleRules.PeripheralConnectionLabel(device)
                : $"{device.Via} · {TopBarModuleRules.PeripheralConnectionLabel(device)}",
            Foreground = inkBrush,
            Opacity = mutedOpacity,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(left, 1);
        grid.Children.Add(left);

        var right = new TextBlock
        {
            Text = TopBarModuleRules.FormatPeripheralPercent(device.Percent),
            Foreground = inkBrush,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0)
        };
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }

    private static string PeripheralKindGlyph(PeripheralDeviceKind kind) => kind switch
    {
        PeripheralDeviceKind.Mouse => "\uE962",
        PeripheralDeviceKind.Headset => "\uE95B",
        PeripheralDeviceKind.Keyboard => "\uE765",
        PeripheralDeviceKind.Gamepad => "\uE7FC",
        PeripheralDeviceKind.Phone => "\uE694",
        _ => GlyphBatteryUnknown
    };

    private void ClosePeripheralBatteryFlyout()
    {
        _peripheralFlyout?.SetCurrentValue(Popup.IsOpenProperty, false);
        _peripheralFlyout = null;
        _peripheralFlyoutSnapshot = null;
        UpdateForegroundTimerInterval();
    }
}
