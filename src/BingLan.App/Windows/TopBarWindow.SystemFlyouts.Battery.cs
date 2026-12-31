using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.App.Windows;

public partial class TopBarWindow
{
    // ---------------------------------------------------------------- 电量与电源浮层

    private async void ToggleBatteryFlyout(Button button)
    {
        if (_batteryFlyout?.IsOpen == true)
        {
            CloseBatteryFlyout();
            return;
        }

        CloseFlyoutsBeforeOpening();

        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var look = ResolveSystemFlyoutLook(highContrast);
        var card = CreateSystemFlyoutCard(highContrast, look, width: 286);
        var generation = ++_batteryFlyoutGeneration;

        var task = _environment.ReadBatterySnapshotAsync();
        var completedSync = task.IsCompletedSuccessfully;
        card.Child = completedSync
            ? BuildBatteryFlyoutContent(task.Result, card, highContrast, look, generation)
            : BuildBatteryFlyoutLoadingContent(highContrast, look);

        var flyout = CreateSystemFlyoutPopup(button, card, look, 286, closed =>
        {
            if (ReferenceEquals(_batteryFlyout, closed))
            {
                StopShutdownCountdownTimer();
                _renderBatteryShutdownSection = null;
                _batteryFlyout = null;
            }
        });
        _batteryFlyout = flyout;
        flyout.IsOpen = true;
        OnFlyoutOpened();

        if (completedSync)
        {
            return;
        }

        try
        {
            var snapshot = await task;
            if (_closing || generation != _batteryFlyoutGeneration || !ReferenceEquals(_batteryFlyout, flyout))
            {
                return;
            }
            card.Child = BuildBatteryFlyoutContent(snapshot, card, highContrast, look, generation);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StartupLog.WriteCrash("TopBarBatteryFlyout", ex);
            if (!_closing && generation == _batteryFlyoutGeneration && ReferenceEquals(_batteryFlyout, flyout))
            {
                var fallback = new TopBarBatterySnapshot(-1, TopBarBatteryStatus.Unknown, false, null, false, TopBarPowerMode.Unknown, false, 0);
                card.Child = BuildBatteryFlyoutContent(fallback, card, highContrast, look, generation);
            }
        }
    }

    private FrameworkElement BuildBatteryFlyoutContent(
        TopBarBatterySnapshot snapshot,
        Border card,
        bool highContrast,
        SystemFlyoutLook look,
        int generation)
    {
        var flyoutPalette = look.Palette;
        var inkBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Foreground);
        var accentHex = look.AccentHex;
        var mutedOpacity = highContrast ? 1.0 : 0.72;
        var hasBattery = snapshot.Percent >= 0;
        var root = new StackPanel();

        var header = new DockPanel { Margin = new Thickness(4, 0, 4, 8) };
        var statusBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 2, 6, 2),
            Background = highContrast ? SystemColors.ControlBrush : FrozenBrush(flyoutPalette.BadgeBackground),
            Child = new TextBlock
            {
                Text = TopBarControlRules.FormatBatteryHeadline(snapshot.Status, snapshot.Percent, snapshot.IsPowerSaver),
                Foreground = highContrast ? SystemColors.ControlTextBrush : inkBrush,
                FontSize = 11,
                FontWeight = FontWeights.Medium
            }
        };
        DockPanel.SetDock(statusBadge, System.Windows.Controls.Dock.Right);
        header.Children.Add(statusBadge);
        header.Children.Add(new TextBlock
        {
            Text = hasBattery ? "电池" : "电源",
            Foreground = inkBrush,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(header);

        // Hero battery summary
        if (hasBattery)
        {
            var hero = new StackPanel { Margin = new Thickness(4, 0, 4, 10) };
            var percentRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var glyph = new TextBlock
            {
                Text = TopBarModuleRules.FormatBatteryGlyph(snapshot.Percent, snapshot.Status),
                FontFamily = StatusIconFont,
                FontSize = 20,
                Foreground = inkBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            DockPanel.SetDock(glyph, System.Windows.Controls.Dock.Left);
            percentRow.Children.Add(glyph);
            percentRow.Children.Add(new TextBlock
            {
                Text = $"{snapshot.Percent}%",
                Foreground = inkBrush,
                FontSize = 24,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            hero.Children.Add(percentRow);

            var fillColor = snapshot.Status == TopBarBatteryStatus.Charging
                ? Color.FromRgb(0x34, 0xC7, 0x59)
                : snapshot.Percent <= 20
                    ? Color.FromRgb(0xFF, 0x9F, 0x0A)
                    : ParseColorOrDefault(accentHex, Color.FromRgb(0x1E, 0xA9, 0xFF));
            var barTrack = new Border
            {
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = highContrast ? SystemColors.ControlBrush : FrozenBrush(flyoutPalette.BadgeBackground),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 0, 6)
            };
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(snapshot.Percent, 2), GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(100 - snapshot.Percent, 0), GridUnitType.Star) });
            var fill = new Border
            {
                CornerRadius = new CornerRadius(3),
                Background = highContrast ? SystemColors.HighlightBrush : new SolidColorBrush(fillColor)
            };
            Grid.SetColumn(fill, 0);
            barGrid.Children.Add(fill);
            barTrack.Child = barGrid;
            hero.Children.Add(barTrack);

            hero.Children.Add(new TextBlock
            {
                Text = TopBarControlRules.FormatBatteryRemaining(
                    snapshot.Status,
                    snapshot.Percent,
                    snapshot.RemainingSeconds,
                    snapshot.IsPowerSaver),
                Foreground = inkBrush,
                Opacity = mutedOpacity,
                FontSize = 12
            });
            root.Children.Add(hero);
        }
        else
        {
            root.Children.Add(new TextBlock
            {
                Text = TopBarControlRules.FormatBatteryRemaining(
                    snapshot.Status,
                    snapshot.Percent,
                    snapshot.RemainingSeconds,
                    snapshot.IsPowerSaver),
                Foreground = inkBrush,
                Opacity = mutedOpacity,
                FontSize = 12,
                Margin = new Thickness(4, 0, 4, 8)
            });
        }

        // Power mode segmented selector
        if (snapshot.PowerModeSupported)
        {
            root.Children.Add(CreateFlyoutDivider(highContrast, flyoutPalette));
            root.Children.Add(CreateFlyoutSectionLabel("电源模式", inkBrush, mutedOpacity));

            var segmentBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = highContrast ? SystemColors.ControlBrush : FrozenBrush(flyoutPalette.BadgeBackground),
                Padding = new Thickness(3),
                Margin = new Thickness(2, 2, 2, 6)
            };
            var segmentGrid = new Grid();
            segmentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            segmentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            segmentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TopBarPowerMode[] modes =
            [
                TopBarPowerMode.BestPowerEfficiency,
                TopBarPowerMode.Balanced,
                TopBarPowerMode.BestPerformance
            ];
            for (var i = 0; i < modes.Length; i++)
            {
                var mode = modes[i];
                var active = snapshot.PowerMode == mode;
                var label = TopBarControlRules.PowerModeLabel(mode);
                var pill = CreateInputMethodActionButton(
                    highContrast,
                    isActive: active,
                    flyoutPalette,
                    new TextBlock
                    {
                        Text = label,
                        Foreground = highContrast && active ? SystemColors.HighlightTextBrush : inkBrush,
                        FontSize = 12,
                        FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    automationName: $"电源模式 {label}");
                pill.MinHeight = 28;
                pill.Margin = new Thickness(1, 0, 1, 0);
                pill.Click += async (_, _) =>
                {
                    if (active) return;
                    var applied = await _environment.SetPowerModeAsync(mode);
                    if (!applied || _closing || generation != _batteryFlyoutGeneration) return;
                    var refreshed = await _environment.ReadBatterySnapshotAsync();
                    if (!_closing && generation == _batteryFlyoutGeneration && _batteryFlyout?.IsOpen == true)
                    {
                        card.Child = BuildBatteryFlyoutContent(refreshed, card, highContrast, look, generation);
                    }
                };
                Grid.SetColumn(pill, i);
                segmentGrid.Children.Add(pill);
            }

            segmentBorder.Child = segmentGrid;
            root.Children.Add(segmentBorder);
        }

        // Built-in laptop display brightness
        if (snapshot.BrightnessSupported)
        {
            root.Children.Add(CreateFlyoutDivider(highContrast, flyoutPalette));
            var brightHeader = new DockPanel { Margin = new Thickness(4, 2, 4, 4) };
            var brightPct = new TextBlock
            {
                Text = $"{snapshot.BrightnessPercent}%",
                Foreground = inkBrush,
                Opacity = mutedOpacity,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(brightPct, System.Windows.Controls.Dock.Right);
            brightHeader.Children.Add(brightPct);
            brightHeader.Children.Add(new TextBlock
            {
                Text = "屏幕亮度",
                Foreground = inkBrush,
                Opacity = mutedOpacity,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            });
            root.Children.Add(brightHeader);

            var brightRow = new Grid { Margin = new Thickness(4, 0, 4, 6) };
            brightRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            brightRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var sun = new TextBlock
            {
                Text = GlyphBrightness,
                FontFamily = StatusIconFont,
                FontSize = 14,
                Foreground = inkBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sun, 0);
            brightRow.Children.Add(sun);

            var currentBright = snapshot.BrightnessPercent;
            var brightSlider = CreateFlyoutSlider(
                currentBright,
                highContrast,
                flyoutPalette,
                accentHex,
                automationName: "屏幕亮度");
            brightSlider.ValueChanged += (_, args) =>
            {
                var next = TopBarControlRules.ClampPercent((int)Math.Round(args.NewValue));
                if (next == currentBright) return;
                currentBright = next;
                brightPct.Text = $"{currentBright}%";
                _ = ++_brightnessWriteVersion;
                ShowActivityFeedback(new(TopBarActivityKind.Brightness, currentBright));
                _ = _environment.SetBuiltInBrightnessAsync(currentBright);
            };
            Grid.SetColumn(brightSlider, 1);
            brightRow.Children.Add(brightSlider);
            root.Children.Add(brightRow);
        }

        AddBatteryFlyoutActions(root, highContrast, flyoutPalette, accentHex, generation);
        return root;
    }

    private FrameworkElement BuildBatteryFlyoutLoadingContent(bool highContrast, SystemFlyoutLook look)
    {
        var root = new StackPanel();
        root.Children.Add(BuildFlyoutLoadingContent("电池与电源", highContrast, look.Palette));
        AddBatteryFlyoutActions(root, highContrast, look.Palette, look.AccentHex, _batteryFlyoutGeneration);
        return root;
    }

    private void AddBatteryFlyoutActions(
        Panel root,
        bool highContrast,
        TopBarFlyoutPalette flyoutPalette,
        string accentHex,
        int generation)
    {
        var inkBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Foreground);
        AddScheduledShutdownSection(root, highContrast, flyoutPalette, inkBrush, accentHex, generation);
        root.Children.Add(CreateFlyoutDivider(highContrast, flyoutPalette));
        root.Children.Add(CreateFlyoutFooterButton(
            "关机或重启…",
            "打开 Windows 关机或重启对话框",
            highContrast,
            flyoutPalette,
            inkBrush,
            () =>
            {
                CloseBatteryFlyout();
                _environment.OpenShutdownDialog();
            }));
        root.Children.Add(CreateFlyoutFooterButton(
            "电源与电池设置…",
            "打开 Windows 电源与电池设置",
            highContrast,
            flyoutPalette,
            inkBrush,
            () =>
            {
                CloseBatteryFlyout();
                _environment.OpenSystemSettings("ms-settings:powersleep");
            }));
    }

    private void AddScheduledShutdownSection(
        Panel root,
        bool highContrast,
        TopBarFlyoutPalette flyoutPalette,
        Brush inkBrush,
        string accentHex,
        int generation)
    {
        root.Children.Add(CreateFlyoutDivider(highContrast, flyoutPalette));
        var container = new StackPanel { Margin = new Thickness(4, 2, 4, 4) };
        root.Children.Add(container);

        void RenderSection(string? errorText = null, bool busy = false, bool offerCancelExisting = false)
        {
            StopShutdownCountdownTimer();
            container.Children.Clear();

            var mutedOpacity = highContrast ? 1.0 : 0.72;
            container.Children.Add(new TextBlock
            {
                Text = "定时关机",
                Foreground = inkBrush,
                Opacity = mutedOpacity,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(0, 0, 0, 6)
            });

            async Task RunShutdownOperationAsync(Func<Task<ScheduledShutdownResult>> operation)
            {
                if (_batteryShutdownBusy) return;
                _batteryShutdownBusy = true;
                _renderBatteryShutdownSection?.Invoke(null, true, false);
                ScheduledShutdownResult result;
                try
                {
                    result = await operation();
                }
                catch (Exception)
                {
                    result = new ScheduledShutdownResult(false, "定时关机操作失败，请稍后重试。");
                }
                finally
                {
                    _batteryShutdownBusy = false;
                }
                if (_closing || generation != _batteryFlyoutGeneration || _batteryFlyout?.IsOpen != true) return;
                RenderSystemModules();
                _renderBatteryShutdownSection?.Invoke(
                    result.Succeeded ? null : result.Error,
                    false,
                    !result.Succeeded && result.ExistingSystemSchedule);
            }

            var scheduledUtc = _environment.ReadScheduledShutdownUtc();
            if (scheduledUtc is { } targetUtc && targetUtc > DateTimeOffset.UtcNow)
            {
                var statusText = new TextBlock
                {
                    Foreground = inkBrush,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                };
                void UpdateCountdownText()
                {
                    var nowUtc = DateTimeOffset.UtcNow;
                    if (targetUtc <= nowUtc)
                    {
                        _renderBatteryShutdownSection?.Invoke(null, _batteryShutdownBusy, false);
                        return;
                    }
                    var remaining = ScheduledShutdownRules.FormatRemaining(targetUtc, nowUtc);
                    var clock = ScheduledShutdownRules.FormatTargetClock(targetUtc.ToLocalTime(), DateTimeOffset.Now);
                    statusText.Text = $"剩余 {remaining} · {clock}";
                }
                UpdateCountdownText();

                var banner = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 6),
                    Background = highContrast ? SystemColors.ControlBrush : FrozenBrush(flyoutPalette.BadgeBackground),
                    Child = statusText
                };
                container.Children.Add(banner);

                var cancelButton = CreateShutdownPillButton(
                    busy ? "正在取消…" : "取消定时关机",
                    "取消已设定的定时关机",
                    highContrast,
                    flyoutPalette,
                    inkBrush,
                    accentHex,
                    emphasized: true,
                    enabled: !busy,
                    () => _ = RunShutdownOperationAsync(() => _environment.CancelScheduledShutdownAsync()));
                cancelButton.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                container.Children.Add(cancelButton);

                _shutdownCountdownTimer = new DispatcherTimer(
                    TimeSpan.FromSeconds(1),
                    DispatcherPriority.Background,
                    (_, _) =>
                    {
                        if (_closing || generation != _batteryFlyoutGeneration || _batteryFlyout?.IsOpen != true)
                        {
                            StopShutdownCountdownTimer();
                            return;
                        }
                        UpdateCountdownText();
                    },
                    Dispatcher);
                _shutdownCountdownTimer.Start();
            }
            else
            {
                var presetsGrid = new UniformGrid { Columns = ScheduledShutdownRules.PresetMinutes.Length, Margin = new Thickness(0, 0, 0, 6) };
                foreach (var minutes in ScheduledShutdownRules.PresetMinutes)
                {
                    var capturedMinutes = minutes;
                    var presetButton = CreateShutdownPillButton(
                        ScheduledShutdownRules.FormatPresetLabel(capturedMinutes),
                        $"设定 {ScheduledShutdownRules.FormatDurationMinutes(capturedMinutes)} 后关机",
                        highContrast,
                        flyoutPalette,
                        inkBrush,
                        accentHex,
                        emphasized: false,
                        enabled: !busy,
                        () => _ = RunShutdownOperationAsync(() => _environment.ScheduleShutdownAsync(capturedMinutes)));
                    presetButton.Margin = new Thickness(2, 0, 2, 0);
                    presetsGrid.Children.Add(presetButton);
                }
                container.Children.Add(presetsGrid);

                var customRow = new Grid();
                customRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                customRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                customRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                customRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var customLabel = new TextBlock
                {
                    Text = $"自定义 {ScheduledShutdownRules.FormatDurationMinutes(_customShutdownMinutes)}",
                    Foreground = inkBrush,
                    Opacity = mutedOpacity,
                    FontSize = 12,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                void UpdateCustomLabel() =>
                    customLabel.Text = $"自定义 {ScheduledShutdownRules.FormatDurationMinutes(_customShutdownMinutes)}";

                var minusBtn = CreateShutdownPillButton(
                    "−",
                    "减少 15 分钟",
                    highContrast,
                    flyoutPalette,
                    inkBrush,
                    accentHex,
                    emphasized: false,
                    enabled: !busy,
                    () =>
                    {
                        _customShutdownMinutes = ScheduledShutdownRules.AdjustCustomMinutes(
                            _customShutdownMinutes, -ScheduledShutdownRules.CustomStepMinutes);
                        UpdateCustomLabel();
                    });
                minusBtn.MinWidth = 28;
                Grid.SetColumn(minusBtn, 0);

                Grid.SetColumn(customLabel, 1);

                var plusBtn = CreateShutdownPillButton(
                    "+",
                    "增加 15 分钟",
                    highContrast,
                    flyoutPalette,
                    inkBrush,
                    accentHex,
                    emphasized: false,
                    enabled: !busy,
                    () =>
                    {
                        _customShutdownMinutes = ScheduledShutdownRules.AdjustCustomMinutes(
                            _customShutdownMinutes, ScheduledShutdownRules.CustomStepMinutes);
                        UpdateCustomLabel();
                    });
                plusBtn.MinWidth = 28;
                plusBtn.Margin = new Thickness(0, 0, 6, 0);
                Grid.SetColumn(plusBtn, 2);

                var startBtn = CreateShutdownPillButton(
                    busy ? "设定中…" : "开始",
                    "按自定义时长开始定时关机",
                    highContrast,
                    flyoutPalette,
                    inkBrush,
                    accentHex,
                    emphasized: true,
                    enabled: !busy,
                    () =>
                    {
                        var targetMinutes = _customShutdownMinutes;
                        _ = RunShutdownOperationAsync(() => _environment.ScheduleShutdownAsync(targetMinutes));
                    });
                startBtn.MinWidth = 48;
                Grid.SetColumn(startBtn, 3);

                customRow.Children.Add(minusBtn);
                customRow.Children.Add(customLabel);
                customRow.Children.Add(plusBtn);
                customRow.Children.Add(startBtn);
                container.Children.Add(customRow);
            }

            if (!string.IsNullOrWhiteSpace(errorText))
            {
                container.Children.Add(new TextBlock
                {
                    Text = errorText,
                    Foreground = highContrast ? SystemColors.WindowTextBrush : FreezeColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)),
                    FontSize = 11,
                    Margin = new Thickness(0, 6, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
                if (offerCancelExisting)
                {
                    var cancelExistingButton = CreateShutdownPillButton(
                        busy ? "正在取消…" : "取消现有系统关机计划",
                        "取消 Windows 当前已安排的关机或重启计划",
                        highContrast,
                        flyoutPalette,
                        inkBrush,
                        accentHex,
                        emphasized: false,
                        enabled: !busy,
                        () => _ = RunShutdownOperationAsync(() => _environment.CancelScheduledShutdownAsync()));
                    cancelExistingButton.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                    cancelExistingButton.Margin = new Thickness(0, 6, 0, 0);
                    container.Children.Add(cancelExistingButton);
                }
            }
        }

        _renderBatteryShutdownSection = RenderSection;
        RenderSection(busy: _batteryShutdownBusy);
    }

    private static SolidColorBrush FreezeColorBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Button CreateShutdownPillButton(
        string text,
        string automationName,
        bool highContrast,
        TopBarFlyoutPalette flyoutPalette,
        Brush inkBrush,
        string accentHex,
        bool emphasized,
        bool enabled,
        Action onClick)
    {
        var accent = ParseColorOrDefault(accentHex, Color.FromRgb(0x1E, 0xA9, 0xFF));
        var normalBg = highContrast
            ? (emphasized ? SystemColors.HighlightBrush : SystemColors.ControlBrush)
            : emphasized
                ? FreezeColorBrush(Color.FromArgb(0xD8, accent.R, accent.G, accent.B))
                : FrozenBrush(flyoutPalette.BadgeBackground);
        var hoverBg = highContrast
            ? SystemColors.HighlightBrush
            : emphasized
                ? FreezeColorBrush(accent)
                : FrozenBrush(flyoutPalette.HoverRowBackground);
        var fg = highContrast
            ? (emphasized ? SystemColors.HighlightTextBrush : SystemColors.ControlTextBrush)
            : emphasized
                ? Brushes.White
                : inkBrush;

        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        borderFactory.SetValue(Border.PaddingProperty, new Thickness(6, 5, 6, 5));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        borderFactory.AppendChild(presenter);

        var button = new Button
        {
            Content = text,
            Background = normalBg,
            Foreground = fg,
            FontSize = 12,
            FontWeight = emphasized ? FontWeights.SemiBold : FontWeights.Medium,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            IsEnabled = enabled,
            Opacity = enabled ? 1.0 : 0.6,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory }
        };
        AutomationProperties.SetName(button, automationName);
        button.MouseEnter += (_, _) => { if (button.IsEnabled) button.Background = hoverBg; };
        button.MouseLeave += (_, _) => button.Background = normalBg;
        button.Click += (_, _) => onClick();
        return button;
    }
}
