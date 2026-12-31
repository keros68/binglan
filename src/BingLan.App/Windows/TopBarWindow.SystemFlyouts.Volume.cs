using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BingLan.App.Dock;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.App.Windows;

public partial class TopBarWindow
{
    private void AttachVolumeQuickWheel(Button button)
    {
        button.PreviewMouseWheel += (_, args) =>
        {
            if (_facts?.Volume is not { } current)
            {
                return;
            }
            args.Handled = true;
            var nextPercent = TopBarControlRules.AdjustVolumeByWheelDelta(current.Percent, args.Delta);
            var nextMuted = nextPercent == 0 && current.Muted;
            ApplyImmediateVolume(nextPercent, nextMuted);
            var writeId = ++_wheelVolumeWriteVersion;
            _ = _environment.SetMasterVolumeAsync(nextPercent).ContinueWith(_ =>
            {
                if (!_closing && writeId == _wheelVolumeWriteVersion)
                {
                    RefreshSystemFacts();
                }
            }, TaskScheduler.Default);
        };
        button.PreviewMouseDown += (_, args) =>
        {
            if (args.ChangedButton != MouseButton.Middle || _facts?.Volume is not { } current)
            {
                return;
            }
            args.Handled = true;
            var nextMuted = !current.Muted;
            ApplyImmediateVolume(current.Percent, nextMuted);
            _ = _environment.SetMasterMuteAsync(nextMuted).ContinueWith(_ =>
            {
                if (!_closing)
                {
                    RefreshSystemFacts();
                }
            }, TaskScheduler.Default);
        };
    }

    private void ApplyImmediateVolume(int percent, bool muted)
    {
        var clamped = TopBarControlRules.ClampPercent(percent);
        if (_facts is { } current)
        {
            _facts = current with { Volume = (clamped, muted) };
            ShowActivityFeedback(new(muted ? TopBarActivityKind.Muted : TopBarActivityKind.Volume, clamped));
            RenderSystemModules();
        }
    }

    // ---------------------------------------------------------------- 音量控制浮层

    private async void ToggleVolumeFlyout(Button button)
    {
        if (_volumeFlyout?.IsOpen == true)
        {
            CloseVolumeFlyout();
            return;
        }

        CloseFlyoutsBeforeOpening();

        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var look = ResolveSystemFlyoutLook(highContrast);
        var card = CreateSystemFlyoutCard(highContrast, look, width: 292);
        var generation = ++_volumeFlyoutGeneration;
        var snapshotVersion = ++_volumeFlyoutSnapshotVersion;

        var task = _environment.ReadAudioSnapshotAsync();
        var completedSync = task.IsCompletedSuccessfully;
        card.Child = completedSync
            ? BuildVolumeFlyoutContent(task.Result, card, highContrast, look, generation)
            : BuildFlyoutLoadingContent("声音", highContrast, look.Palette);

        var flyout = CreateSystemFlyoutPopup(button, card, look, 292, closed =>
        {
            if (ReferenceEquals(_volumeFlyout, closed))
            {
                _volumeFlyout = null;
            }
        });
        _volumeFlyout = flyout;
        flyout.IsOpen = true;
        OnFlyoutOpened();

        if (completedSync)
        {
            return;
        }

        try
        {
            var snapshot = await task;
            if (_closing
                || generation != _volumeFlyoutGeneration
                || snapshotVersion != _volumeFlyoutSnapshotVersion
                || !ReferenceEquals(_volumeFlyout, flyout))
            {
                return;
            }
            card.Child = BuildVolumeFlyoutContent(snapshot, card, highContrast, look, generation);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StartupLog.WriteCrash("TopBarVolumeFlyout", ex);
            if (!_closing
                && generation == _volumeFlyoutGeneration
                && snapshotVersion == _volumeFlyoutSnapshotVersion
                && ReferenceEquals(_volumeFlyout, flyout))
            {
                card.Child = BuildVolumeFlyoutContent(TopBarAudioSnapshot.Unavailable, card, highContrast, look, generation);
            }
        }
    }

    private FrameworkElement BuildVolumeFlyoutContent(
        TopBarAudioSnapshot snapshot,
        Border card,
        bool highContrast,
        SystemFlyoutLook look,
        int generation)
    {
        var flyoutPalette = look.Palette;
        var inkBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Foreground);
        var accentHex = look.AccentHex;
        var mutedOpacity = highContrast ? 1.0 : 0.72;
        var root = new StackPanel();
        var body = new StackPanel();

        // Header
        var header = new DockPanel { Margin = new Thickness(4, 0, 4, 8) };
        var percentText = new TextBlock
        {
            Text = !snapshot.Available ? "不可用" : snapshot.MasterMuted ? "已静音" : $"{snapshot.MasterPercent}%",
            Foreground = inkBrush,
            Opacity = mutedOpacity,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(percentText, System.Windows.Controls.Dock.Right);
        header.Children.Add(percentText);
        header.Children.Add(new TextBlock
        {
            Text = "声音",
            Foreground = inkBrush,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(header);

        var isMuted = snapshot.MasterMuted;
        var currentPercent = snapshot.MasterPercent;

        if (!snapshot.Available)
        {
            body.Children.Add(new TextBlock
            {
                Text = "未检测到可用的音频输出设备",
                Foreground = inkBrush,
                Opacity = mutedOpacity,
                FontSize = 12,
                Margin = new Thickness(4, 2, 4, 8)
            });
        }
        else
        {

            var masterRow = new Grid { Margin = new Thickness(2, 0, 2, 8) };
            masterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            masterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var muteGlyph = new TextBlock
            {
                Text = VolumeGlyphFor(currentPercent, isMuted),
                FontFamily = StatusIconFont,
                FontSize = 14,
                Foreground = inkBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var muteButton = CreateFlyoutIconButton(
                highContrast,
                flyoutPalette,
                muteGlyph,
                size: 30,
                automationName: isMuted ? "取消静音" : "静音");
            muteButton.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(muteButton, 0);
            masterRow.Children.Add(muteButton);

            var slider = CreateFlyoutSlider(
                currentPercent,
                highContrast,
                flyoutPalette,
                accentHex,
                automationName: "主音量");
            Grid.SetColumn(slider, 1);
            masterRow.Children.Add(slider);

            var syncing = false;
            muteButton.Click += async (_, _) =>
            {
                var targetMuted = !isMuted;
                isMuted = targetMuted;
                muteGlyph.Text = VolumeGlyphFor(currentPercent, isMuted);
                percentText.Text = isMuted ? "已静音" : $"{currentPercent}%";
                AutomationProperties.SetName(muteButton, isMuted ? "取消静音" : "静音");
                ApplyImmediateVolume(currentPercent, isMuted);
                var writeId = ++_masterMuteWriteVersion;
                var applied = await _environment.SetMasterMuteAsync(targetMuted);
                if (_closing) return;
                if (writeId != _masterMuteWriteVersion) return;
                RefreshSystemFacts();
                if (!applied
                    && generation == _volumeFlyoutGeneration
                    && _volumeFlyout?.IsOpen == true)
                {
                    var snapshotVersion = ++_volumeFlyoutSnapshotVersion;
                    var refreshed = await _environment.ReadAudioSnapshotAsync();
                    if (!_closing
                        && writeId == _masterMuteWriteVersion
                        && generation == _volumeFlyoutGeneration
                        && snapshotVersion == _volumeFlyoutSnapshotVersion
                        && _volumeFlyout?.IsOpen == true)
                    {
                        card.Child = BuildVolumeFlyoutContent(refreshed, card, highContrast, look, generation);
                    }
                }
            };
            slider.ValueChanged += (_, args) =>
            {
                if (syncing) return;
                var next = TopBarControlRules.ClampPercent((int)Math.Round(args.NewValue));
                if (next == currentPercent && !isMuted) return;
                currentPercent = next;
                if (next > 0 && isMuted)
                {
                    isMuted = false;
                    AutomationProperties.SetName(muteButton, "静音");
                }
                muteGlyph.Text = VolumeGlyphFor(currentPercent, isMuted);
                percentText.Text = isMuted ? "已静音" : $"{currentPercent}%";
                ApplyImmediateVolume(currentPercent, isMuted);
                var writeId = ++_masterVolumeWriteVersion;
                _ = _environment.SetMasterVolumeAsync(currentPercent).ContinueWith(_ =>
                {
                    if (!_closing && writeId == _masterVolumeWriteVersion)
                    {
                        RefreshSystemFacts();
                    }
                }, TaskScheduler.Default);
            };
            body.Children.Add(masterRow);
        }

        void AddAudioDeviceSection(
            string sectionTitle,
            IReadOnlyList<TopBarAudioDevice> devices,
            bool isInput)
        {
            if (devices.Count == 0)
            {
                return;
            }

            body.Children.Add(CreateFlyoutDivider(highContrast, flyoutPalette));
            body.Children.Add(CreateFlyoutSectionLabel(sectionTitle, inkBrush, mutedOpacity));

            var deviceList = new StackPanel();
            foreach (var device in devices)
            {
                var captured = device;
                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });

                var rowInk = highContrast && device.IsDefault ? SystemColors.HighlightTextBrush : inkBrush;
                var icon = new TextBlock
                {
                    Text = isInput
                        ? GlyphMicrophone
                        : LooksLikeHeadphone(device.Name) ? GlyphHeadphone : GlyphSpeaker,
                    FontFamily = StatusIconFont,
                    FontSize = 13,
                    Foreground = rowInk,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(icon, 0);
                rowGrid.Children.Add(icon);

                var label = new TextBlock
                {
                    Text = device.Name,
                    Foreground = rowInk,
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 6, 0)
                };
                Grid.SetColumn(label, 1);
                rowGrid.Children.Add(label);

                if (device.IsDefault)
                {
                    var check = new TextBlock
                    {
                        Text = "\uE73E",
                        FontFamily = StatusIconFont,
                        FontSize = 11,
                        Foreground = rowInk,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(check, 2);
                    rowGrid.Children.Add(check);
                }

                var deviceButton = CreateInputMethodActionButton(
                    highContrast,
                    isActive: device.IsDefault,
                    flyoutPalette,
                    rowGrid,
                    automationName: isInput ? $"切换输入设备 {device.Name}" : $"切换输出设备 {device.Name}");
                deviceButton.Click += async (_, _) =>
                {
                    if (captured.IsDefault) return;
                    var snapshotVersion = ++_volumeFlyoutSnapshotVersion;
                    var volumeWriteAtClick = _masterVolumeWriteVersion;
                    var muteWriteAtClick = _masterMuteWriteVersion;
                    _ = isInput
                        ? await _environment.SetDefaultInputDeviceAsync(captured.Id)
                        : await _environment.SetDefaultOutputDeviceAsync(captured.Id);
                    if (_closing
                        || generation != _volumeFlyoutGeneration
                        || snapshotVersion != _volumeFlyoutSnapshotVersion)
                    {
                        return;
                    }
                    RefreshSystemFacts();
                    var refreshed = await _environment.ReadAudioSnapshotAsync();
                    if (!_closing
                        && generation == _volumeFlyoutGeneration
                        && snapshotVersion == _volumeFlyoutSnapshotVersion
                        && _volumeFlyout?.IsOpen == true)
                    {
                        if (refreshed.Available
                            && (volumeWriteAtClick != _masterVolumeWriteVersion
                                || muteWriteAtClick != _masterMuteWriteVersion))
                        {
                            refreshed = refreshed with
                            {
                                MasterPercent = currentPercent,
                                MasterMuted = isMuted
                            };
                        }
                        card.Child = BuildVolumeFlyoutContent(refreshed, card, highContrast, look, generation);
                    }
                };
                deviceList.Children.Add(deviceButton);
            }

            body.Children.Add(deviceList);
        }

        // Output & input devices (input switching remains available even when no playback endpoint exists)
        if (snapshot.Available)
        {
            AddAudioDeviceSection("输出设备", snapshot.Devices, isInput: false);
        }
        if (snapshot.InputDevices is { Count: > 0 } inputDevices)
        {
            AddAudioDeviceSection("输入设备", inputDevices, isInput: true);
        }

        // Per-app audio sessions
        if (snapshot.Available && snapshot.Sessions.Count > 0)
        {
            body.Children.Add(CreateFlyoutDivider(highContrast, flyoutPalette));
            body.Children.Add(CreateFlyoutSectionLabel("应用音量", inkBrush, mutedOpacity));

            var sessionPanel = new StackPanel { Margin = new Thickness(0, 0, 8, 2) };
            foreach (var session in snapshot.Sessions)
            {
                sessionPanel.Children.Add(CreateAudioSessionRow(
                    snapshot.DefaultDeviceId, session, highContrast, flyoutPalette, inkBrush, accentHex, mutedOpacity));
            }

            body.Children.Add(sessionPanel);
        }

        root.Children.Add(CreateFlyoutScrollViewer(body, ResolveVolumeFlyoutBodyMaxHeight(), inkBrush, highContrast));

        root.Children.Add(CreateFlyoutDivider(highContrast, flyoutPalette));
        root.Children.Add(CreateFlyoutFooterButton(
            "声音设置…",
            "打开 Windows 声音设置",
            highContrast,
            flyoutPalette,
            inkBrush,
            () =>
            {
                CloseVolumeFlyout();
                _environment.OpenSystemSettings("ms-settings:sound");
            }));
        return root;
    }

    private double ResolveVolumeFlyoutBodyMaxHeight()
    {
        var monitor = _appBar?.Monitor ?? _monitor;
        var scaleY = VisualTreeHelper.GetDpi(this).DpiScaleY;
        if (scaleY <= 0d)
        {
            scaleY = 1d;
        }

        double availableHeightDip;
        if (monitor is not null)
        {
            var workArea = MonitorCatalog.GetLiveWorkingArea(monitor);
            if (!workArea.HasArea)
            {
                workArea = monitor.Bounds;
            }
            availableHeightDip = workArea.Height / scaleY;
        }
        else
        {
            availableHeightDip = SystemParameters.WorkArea.Height;
        }

        // Reserve room for the top bar, flyout header/footer chrome and screen breathing margin
        // without forcing a minimum taller than the short-screen budget.
        var budget = Math.Max(48d, availableHeightDip - 148d);
        return Math.Min(560d, budget);
    }

    private FrameworkElement CreateAudioSessionRow(
        string? deviceId,
        TopBarAudioSession session,
        bool highContrast,
        TopBarFlyoutPalette flyoutPalette,
        Brush inkBrush,
        string accentHex,
        double mutedOpacity)
    {
        var pid = session.ProcessId;
        var sessionPercent = session.VolumePercent;
        var sessionMuted = session.IsMuted;

        var container = new StackPanel { Margin = new Thickness(4, 3, 4, 5) };
        var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var pctLabel = new TextBlock
        {
            Text = sessionMuted ? "静音" : $"{sessionPercent}%",
            Foreground = inkBrush,
            Opacity = mutedOpacity,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(pctLabel, System.Windows.Controls.Dock.Right);
        topRow.Children.Add(pctLabel);
        topRow.Children.Add(new TextBlock
        {
            Text = session.DisplayName,
            Foreground = inkBrush,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        container.Children.Add(topRow);

        var controlRow = new Grid();
        controlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        controlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var glyph = new TextBlock
        {
            Text = VolumeGlyphFor(sessionPercent, sessionMuted),
            FontFamily = StatusIconFont,
            FontSize = 12,
            Foreground = inkBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var muteBtn = CreateFlyoutIconButton(
            highContrast,
            flyoutPalette,
            glyph,
            size: 24,
            automationName: $"{session.DisplayName} 静音切换");
        muteBtn.Margin = new Thickness(0, 0, 6, 0);
        Grid.SetColumn(muteBtn, 0);
        controlRow.Children.Add(muteBtn);

        var slider = CreateFlyoutSlider(
            sessionPercent,
            highContrast,
            flyoutPalette,
            accentHex,
            automationName: $"{session.DisplayName} 音量");
        Grid.SetColumn(slider, 1);
        controlRow.Children.Add(slider);

        muteBtn.Click += (_, _) =>
        {
            sessionMuted = !sessionMuted;
            glyph.Text = VolumeGlyphFor(sessionPercent, sessionMuted);
            pctLabel.Text = sessionMuted ? "静音" : $"{sessionPercent}%";
            _ = _environment.SetAudioSessionMuteAsync(deviceId, pid, sessionMuted);
        };
        slider.ValueChanged += (_, args) =>
        {
            var next = TopBarControlRules.ClampPercent((int)Math.Round(args.NewValue));
            if (next == sessionPercent && !sessionMuted) return;
            sessionPercent = next;
            if (next > 0 && sessionMuted) sessionMuted = false;
            glyph.Text = VolumeGlyphFor(sessionPercent, sessionMuted);
            pctLabel.Text = sessionMuted ? "静音" : $"{sessionPercent}%";
            _ = ++_sessionVolumeWriteVersion;
            _ = _environment.SetAudioSessionVolumeAsync(deviceId, pid, sessionPercent);
        };

        container.Children.Add(controlRow);
        return container;
    }
}
