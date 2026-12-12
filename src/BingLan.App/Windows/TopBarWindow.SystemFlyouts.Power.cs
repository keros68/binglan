using System.Windows;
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
    // ---------------------------------------------------------------- 电源菜单浮层

    private void TogglePowerFlyout(Button button)
    {
        if (_powerFlyout?.IsOpen == true)
        {
            ClosePowerFlyout();
            return;
        }

        OpenPowerFlyout(button, initialFeedback: null, offerNativePowerDialog: false);
    }

    private void OpenPowerFlyout(Button button, string? initialFeedback, bool offerNativePowerDialog)
    {
        CloseFlyoutsBeforeOpening();
        StopPowerConfirmTimer();
        _powerConfirm.Reset();

        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var look = ResolveSystemFlyoutLook(highContrast);
        const double width = 256;
        var card = CreateSystemFlyoutCard(highContrast, look, width);
        var generation = ++_powerFlyoutGeneration;
        var capabilities = _environment.ReadPowerCapabilities();

        card.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                ClosePowerFlyout();
            }
        };

        var flyout = CreateSystemFlyoutPopup(button, card, look, width, closed =>
        {
            if (ReferenceEquals(_powerFlyout, closed))
            {
                StopPowerConfirmTimer();
                _powerConfirm.Reset();
                _powerFlyout = null;
            }
        });
        _powerFlyout = flyout;
        card.Child = BuildPowerFlyoutContent(
            button,
            card,
            flyout,
            generation,
            capabilities,
            highContrast,
            look,
            initialFeedback,
            offerNativePowerDialog);
        flyout.IsOpen = true;
        OnFlyoutOpened();
    }

    private FrameworkElement BuildPowerFlyoutContent(
        Button anchor,
        Border card,
        Popup flyout,
        int generation,
        PowerCapabilities capabilities,
        bool highContrast,
        SystemFlyoutLook look,
        string? initialFeedback,
        bool initialOfferNativeDialog)
    {
        var flyoutPalette = look.Palette;
        var inkBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Foreground);
        var mutedOpacity = highContrast ? 1.0 : 0.72;
        var accentHex = look.AccentHex;
        var root = new StackPanel();
        var feedbackMessage = initialFeedback;
        var offerNativeDialog = initialOfferNativeDialog;

        void Render()
        {
            if (_closing || generation != _powerFlyoutGeneration || !ReferenceEquals(_powerFlyout, flyout))
            {
                return;
            }

            root.Children.Clear();
            var executing = _powerConfirm.Phase == PowerConfirmPhase.Executing;
            var armedAction = _powerConfirm.Phase == PowerConfirmPhase.Armed ? _powerConfirm.ArmedAction : null;

            root.Children.Add(new TextBlock
            {
                Text = "电源",
                Foreground = inkBrush,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Margin = new Thickness(4, 0, 4, 8)
            });

            var scheduledUtc = _environment.ReadScheduledShutdownUtc();
            if (scheduledUtc is { } targetUtc && targetUtc > DateTimeOffset.UtcNow)
            {
                root.Children.Add(new TextBlock
                {
                    Text = $"已设定定时关机（{ScheduledShutdownRules.FormatTargetClock(targetUtc.ToLocalTime(), DateTimeOffset.Now)}）",
                    Foreground = inkBrush,
                    Opacity = mutedOpacity,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(4, 0, 4, 8)
                });
            }

            Button? cancelConfirmButton = null;
            AddPowerActionRow(PowerAction.Sleep, GlyphPowerSleep, capabilities.CanSleep, capabilities.SleepDisabledReason);
            AddPowerActionRow(PowerAction.Restart, GlyphPowerRestart, capabilities.CanShutdown, capabilities.ShutdownDisabledReason);
            AddPowerActionRow(PowerAction.Shutdown, GlyphPower, capabilities.CanShutdown, capabilities.ShutdownDisabledReason);

            if (executing && _powerConfirm.ExecutingAction is { } runningAction)
            {
                root.Children.Add(new TextBlock
                {
                    Text = PowerActionRules.ExecutingLabel(runningAction),
                    Foreground = inkBrush,
                    Opacity = mutedOpacity,
                    FontSize = 11.5,
                    Margin = new Thickness(4, 6, 4, 2)
                });
            }
            else if (!string.IsNullOrWhiteSpace(feedbackMessage))
            {
                root.Children.Add(new TextBlock
                {
                    Text = feedbackMessage,
                    Foreground = highContrast ? SystemColors.WindowTextBrush : FreezeColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)),
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(4, 6, 4, 2)
                });
                if (offerNativeDialog)
                {
                    var dialogBtn = CreateShutdownPillButton(
                        "打开 Windows 电源对话框…",
                        "打开 Windows 原生电源选择对话框",
                        highContrast,
                        flyoutPalette,
                        inkBrush,
                        accentHex,
                        emphasized: false,
                        enabled: !executing,
                        () =>
                        {
                            ClosePowerFlyout();
                            _environment.OpenShutdownDialog();
                        });
                    dialogBtn.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                    dialogBtn.Margin = new Thickness(2, 6, 2, 2);
                    root.Children.Add(dialogBtn);
                }
            }

            root.Children.Add(CreateFlyoutDivider(highContrast, flyoutPalette));
            var moreRow = new DockPanel();
            var moreGlyph = new TextBlock
            {
                Text = GlyphPowerSettings,
                FontFamily = StatusIconFont,
                FontSize = 12,
                Foreground = inkBrush,
                Opacity = mutedOpacity,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            DockPanel.SetDock(moreGlyph, System.Windows.Controls.Dock.Left);
            moreRow.Children.Add(moreGlyph);
            moreRow.Children.Add(new TextBlock
            {
                Text = "更多电源选项",
                Foreground = inkBrush,
                Opacity = highContrast ? 1.0 : 0.88,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            });
            var moreBtn = CreateInputMethodActionButton(
                highContrast,
                isActive: false,
                flyoutPalette,
                moreRow,
                automationName: "打开 Windows 电源与睡眠设置");
            moreBtn.IsEnabled = !executing;
            moreBtn.Click += (_, _) =>
            {
                ClosePowerFlyout();
                _environment.OpenSystemSettings("ms-settings:powersleep");
            };
            root.Children.Add(moreBtn);

            if (cancelConfirmButton is { } focusCancel)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (focusCancel.IsLoaded && focusCancel.IsEnabled)
                    {
                        focusCancel.Focus();
                    }
                });
            }

            void AddPowerActionRow(PowerAction action, string glyph, bool supported, string? disabledReason)
            {
                var isArmed = armedAction == action;
                var isRunning = executing && _powerConfirm.ExecutingAction == action;
                var labelText = isRunning
                    ? PowerActionRules.ExecutingLabel(action)
                    : isArmed
                        ? PowerActionRules.ConfirmPromptLabel(action)
                        : PowerActionRules.ActionLabel(action);

                var rowContent = new DockPanel();
                var iconBlock = new TextBlock
                {
                    Text = glyph,
                    FontFamily = StatusIconFont,
                    FontSize = 13,
                    Foreground = isArmed && !highContrast
                        ? FreezeColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B))
                        : inkBrush,
                    Opacity = supported ? 0.92 : 0.45,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                DockPanel.SetDock(iconBlock, System.Windows.Controls.Dock.Left);
                rowContent.Children.Add(iconBlock);

                var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                textStack.Children.Add(new TextBlock
                {
                    Text = labelText,
                    Foreground = isArmed && !highContrast
                        ? FreezeColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B))
                        : inkBrush,
                    FontSize = 12.5,
                    FontWeight = isArmed ? FontWeights.SemiBold : FontWeights.Normal,
                    Opacity = supported ? 1.0 : 0.5
                });
                if (!supported && !string.IsNullOrWhiteSpace(disabledReason))
                {
                    textStack.Children.Add(new TextBlock
                    {
                        Text = disabledReason,
                        Foreground = inkBrush,
                        Opacity = mutedOpacity * 0.85,
                        FontSize = 10.5,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                rowContent.Children.Add(textStack);

                var actionBtn = CreateInputMethodActionButton(
                    highContrast,
                    isActive: isArmed,
                    flyoutPalette,
                    rowContent,
                    automationName: labelText);
                actionBtn.IsEnabled = supported && !executing;
                actionBtn.Click += (_, _) => HandlePowerActionClick(action);
                root.Children.Add(actionBtn);

                if (isArmed)
                {
                    var confirmBar = new DockPanel { Margin = new Thickness(6, 2, 6, 4) };
                    var cancelBtn = CreateShutdownPillButton(
                        "取消",
                        $"取消{PowerActionRules.ActionLabel(action)}确认",
                        highContrast,
                        flyoutPalette,
                        inkBrush,
                        accentHex,
                        emphasized: false,
                        enabled: !executing,
                        () =>
                        {
                            StopPowerConfirmTimer();
                            _powerConfirm.Reset();
                            feedbackMessage = null;
                            offerNativeDialog = false;
                            Render();
                        });
                    cancelBtn.MinWidth = 52;
                    DockPanel.SetDock(cancelBtn, System.Windows.Controls.Dock.Right);
                    confirmBar.Children.Add(cancelBtn);
                    confirmBar.Children.Add(new TextBlock
                    {
                        Text = "再次点击上方按钮确认，或点取消",
                        Foreground = inkBrush,
                        Opacity = mutedOpacity,
                        FontSize = 11,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 8, 0)
                    });
                    root.Children.Add(confirmBar);
                    cancelConfirmButton = cancelBtn;
                }
            }
        }

        void ArmConfirmExpiryTimer()
        {
            StopPowerConfirmTimer();
            _powerConfirmTimer = new DispatcherTimer(
                PowerConfirmStateMachine.DefaultArmTimeout,
                DispatcherPriority.Background,
                (_, _) =>
                {
                    StopPowerConfirmTimer();
                    if (_powerConfirm.ExpireIfDue(DateTimeOffset.UtcNow))
                    {
                        Render();
                    }
                },
                Dispatcher);
            _powerConfirmTimer.Start();
        }

        async void HandlePowerActionClick(PowerAction action)
        {
            if (_closing || generation != _powerFlyoutGeneration || !ReferenceEquals(_powerFlyout, flyout))
            {
                return;
            }

            var decision = _powerConfirm.Trigger(action, DateTimeOffset.UtcNow);
            if (decision.Kind == PowerConfirmDecisionKind.Ignored)
            {
                return;
            }

            feedbackMessage = null;
            offerNativeDialog = false;
            if (decision.Kind == PowerConfirmDecisionKind.Armed)
            {
                ArmConfirmExpiryTimer();
                Render();
                return;
            }

            StopPowerConfirmTimer();
            if (action == PowerAction.Sleep)
            {
                // SetSuspendState blocks synchronously until wake; close flyout before invoking.
                ClosePowerFlyout();
                var closedGeneration = _powerFlyoutGeneration;
                PowerActionResult sleepResult;
                try
                {
                    sleepResult = await _environment.RunPowerActionAsync(PowerAction.Sleep);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    StartupLog.WriteCrash("TopBarPowerSleep", ex);
                    sleepResult = new PowerActionResult(
                        PowerAction.Sleep,
                        PowerActionOutcome.Failed,
                        0,
                        PowerActionRules.Describe(PowerAction.Sleep, PowerActionOutcome.Failed, 0));
                }

                if (!_closing
                    && IsLoaded
                    && IsVisible
                    && _powerFlyoutGeneration == closedGeneration
                    && !HasAnyOpenFlyout
                    && sleepResult.Outcome != PowerActionOutcome.Started)
                {
                    var liveAnchor = _modules.TryGetValue(TopBarModuleKind.Power, out var powerModule)
                        && powerModule is Button liveButton
                        ? liveButton
                        : anchor;
                    if (liveAnchor.IsLoaded)
                    {
                        OpenPowerFlyout(
                            liveAnchor,
                            initialFeedback: sleepResult.Message,
                            offerNativePowerDialog: sleepResult.Outcome == PowerActionOutcome.Unsupported);
                    }
                }
                return;
            }

            Render();
            PowerActionResult result;
            try
            {
                result = await _environment.RunPowerActionAsync(action);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                StartupLog.WriteCrash("TopBarPowerAction", ex);
                result = new PowerActionResult(
                    action,
                    PowerActionOutcome.Failed,
                    0,
                    PowerActionRules.Describe(action, PowerActionOutcome.Failed, 0));
            }

            if (_closing || generation != _powerFlyoutGeneration || !ReferenceEquals(_powerFlyout, flyout))
            {
                return;
            }

            if (result.Outcome == PowerActionOutcome.Started)
            {
                ClosePowerFlyout();
                return;
            }

            _powerConfirm.CompleteExecution();
            feedbackMessage = result.Message;
            offerNativeDialog = result.Outcome == PowerActionOutcome.Unsupported;
            Render();
        }

        Render();
        return root;
    }
}
