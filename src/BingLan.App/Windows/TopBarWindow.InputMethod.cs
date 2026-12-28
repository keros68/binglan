using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.TopBar;
using BingLan.Core.Models;
using BingLan.Core.TopBar;
using Button = System.Windows.Controls.Button;
using Cursors = System.Windows.Input.Cursors;
using Panel = System.Windows.Controls.Panel;
using Brushes = System.Windows.Media.Brushes;
using ToolTip = System.Windows.Controls.ToolTip;

namespace BingLan.App.Windows;

public sealed partial class TopBarWindow
{
    /// <summary>
    /// The input method module is a display-only element wearing the taskbar indicator's
    /// shape: the mode badge in a rounded tile, followed by the input method's own name
    /// ("微信输入法"). The name collapses for plain keyboard layouts; the full layout
    /// name lives on the tooltip.
    /// </summary>
    private void StyleInputMethodModule()
    {
        if (!_modules.TryGetValue(TopBarModuleKind.InputMethod, out var module)
            || module is not Button { Content: TextBlock badgeText } block)
        {
            return;
        }

        block.Padding = new Thickness(2, 0, 2, 0);
        // Detach the existing content before placing the badge inside its layout panel.
        block.Content = null;
        var nameText = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 120,
            Margin = new Thickness(4, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        nameText.SetResourceReference(TextBlock.ForegroundProperty, "TopBarInkBrush");
        var badgeBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeText
        };
        badgeBorder.SetResourceReference(Border.BackgroundProperty, "TopBarBadgeBackgroundBrush");
        block.Content = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { badgeBorder, nameText }
        };
        _inputMethodBadgeText = badgeText;
        _inputMethodNameText = nameText;
        var toolTip = CreateGlassToolTip();
        AttachHoverToolTip(block, toolTip);
        block.ToolTip = toolTip;
        ApplyInputMethodSnapshot(TopBarSystemInfo.ReadInputMethod(TopBarNativeMethods.IsCapsLockOn()));
    }

    private const long SubscribedInputProfileRefreshIntervalMs = 15_000;
    private const long FallbackInputProfileRefreshIntervalMs = 2_000;
    private const long IdleImeRecheckIntervalMs = 10_000;
    private const uint PostInputSettleWindowMs = 1_500;
    private nint _lastPolledImeForeground;
    private bool _lastPolledCapsLock;
    private uint? _lastPolledInputTick;
    private long _lastActualImePollAt = -IdleImeRecheckIntervalMs;
    private int _forceInputProfileRefresh = 1;

    internal bool HasSharedInputMethodSubscription { get; set; }

    /// <summary>
    /// Re-reads the input method on the fast focus tick off the UI thread so a busy or
    /// hung foreground IME window cannot stall the bar; Caps Lock is read on the UI thread
    /// before dispatching so GetKeyState queries a thread with a message queue. When the
    /// foreground window, Caps Lock, and user input have settled for 1.5s, skips spawning
    /// background cross-process IME probes until the next input or 10s fallback cadence.
    /// </summary>
    private void PollInputMethod(bool forceProfileRefresh = false)
    {
        var capsLock = TopBarNativeMethods.IsCapsLockOn();
        var currentForeground = DockNativeMethods.GetForegroundWindow();
        var inputTick = ShellSurfaceNativeMethods.GetLastInputTick();
        var now = Environment.TickCount64;
        var profileInterval = (_inputMethodSubscription is not null || HasSharedInputMethodSubscription)
            ? SubscribedInputProfileRefreshIntervalMs
            : FallbackInputProfileRefreshIntervalMs;
        var profileRefreshDue = forceProfileRefresh
            || Volatile.Read(ref _forceInputProfileRefresh) != 0
            || currentForeground != _lastInputForeground
            || now - Interlocked.Read(ref _lastInputProfileCheckAt) >= profileInterval;
        var inputSettled = inputTick is { } tick
            && tick == _lastPolledInputTick
            && unchecked((int)((uint)now - tick)) >= (int)PostInputSettleWindowMs;

        if (!profileRefreshDue
            && currentForeground != 0
            && currentForeground == _lastPolledImeForeground
            && capsLock == _lastPolledCapsLock
            && inputSettled
            && now - _lastActualImePollAt < IdleImeRecheckIntervalMs)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _imeReadInFlight, 1, 0) != 0)
        {
            return;
        }

        _lastPolledImeForeground = currentForeground;
        _lastPolledCapsLock = capsLock;
        _lastPolledInputTick = inputTick;
        _lastActualImePollAt = now;
        var forcedFlag = Interlocked.Exchange(ref _forceInputProfileRefresh, 0) != 0;
        var previousState = _inputMethodState;
        var lastForeground = _lastInputForeground;

        Task.Run(() =>
        {
            try
            {
                if (_closing) return;
                var snapshot = TopBarSystemInfo.ReadInputMethod(capsLock);
                if (_closing) return;
                var foreground = DockNativeMethods.GetForegroundWindow();
                var tickNow = Environment.TickCount64;
                var shouldRefreshProfile = forceProfileRefresh
                    || forcedFlag
                    || snapshot.Layout != previousState.Layout
                    || foreground != lastForeground
                    || tickNow - Interlocked.Read(ref _lastInputProfileCheckAt) >= profileInterval;
                var nextState = TopBarModuleRules.ResolveInputMethodState(
                    previousState,
                    snapshot.Layout,
                    snapshot.ConversionMode,
                    snapshot.CapsLock);
                if (!shouldRefreshProfile && nextState == previousState)
                {
                    return;
                }
                Dispatcher.BeginInvoke(() =>
                {
                    if (!_closing) ApplyInputMethodSnapshot(snapshot, refreshProfile: shouldRefreshProfile, foreground);
                });
            }
            finally
            {
                Interlocked.Exchange(ref _imeReadInFlight, 0);
            }
        });
    }

    private void RefreshActiveInputMethodName()
    {
        Interlocked.Exchange(ref _forceInputProfileRefresh, 0);
        Interlocked.Exchange(ref _lastInputProfileCheckAt, Environment.TickCount64);
        var active = TopBarSystemInfo.ReadActiveInputMethod();
        var displayName = TopBarModuleRules.ResolveInputMethodDisplayName(
            active.Name,
            _inputMethodState.Layout != 0 ? _inputMethodState.Layout : active.Layout,
            _inputMethodFullName,
            active.IsInputProcessor ? active.LanguageId : null);
        var tooltip = displayName ?? (_inputMethodFullName.Length > 0 ? _inputMethodFullName : _inputMethodToolTip);
        if (displayName == _inputMethodName && tooltip == _inputMethodToolTip)
        {
            return;
        }
        _inputMethodName = displayName;
        _inputMethodToolTip = tooltip;
        UpdateInputMethodVisuals();
    }

    private void ApplyInputMethodSnapshot(
        TopBarSystemInfo.InputMethodSnapshot snapshot,
        bool refreshProfile = false,
        nint foreground = 0)
    {
        var layoutChanged = snapshot.Layout != _inputMethodState.Layout;
        if (foreground != 0)
        {
            _lastInputForeground = foreground;
        }
        _inputMethodFullName = snapshot.FullName;
        _inputMethodState = TopBarModuleRules.ResolveInputMethodState(
            _inputMethodState,
            snapshot.Layout,
            snapshot.ConversionMode,
            snapshot.CapsLock);

        if (layoutChanged || refreshProfile)
        {
            Interlocked.Exchange(ref _lastInputProfileCheckAt, Environment.TickCount64);
            var active = TopBarSystemInfo.ReadActiveInputMethod();
            _inputMethodName = TopBarModuleRules.ResolveInputMethodDisplayName(
                active.Name,
                snapshot.Layout,
                snapshot.FullName,
                active.IsInputProcessor ? active.LanguageId : null);
            _inputMethodToolTip = _inputMethodName ?? snapshot.FullName;
        }

        UpdateInputMethodVisuals();
    }

    private void UpdateInputMethodVisuals()
    {
        if (_inputMethodBadgeText is { } badge)
        {
            badge.Text = _inputMethodState.Label ?? string.Empty;
        }
        if (_inputMethodNameText is { } name)
        {
            var badgeOnly = TopBarRules.EffectiveInputMethodStyle(_state) == TopBarInputMethodStyle.BadgeOnly;
            name.Text = _inputMethodName ?? string.Empty;
            name.Visibility = badgeOnly || _inputMethodName is null
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        if (_modules.TryGetValue(TopBarModuleKind.InputMethod, out var module)
            && module.ToolTip is ToolTip toolTip
            && (toolTip.Content as TextBlock)?.Text != _inputMethodToolTip)
        {
            toolTip.Content = new TextBlock
            {
                Text = _inputMethodToolTip
            };
        }
    }

    // ---------------------------------------------------------------- 输入法切换浮层

    private void ToggleInputMethodFlyout(Button button)
    {
        if (_inputMethodFlyout?.IsOpen == true)
        {
            CloseInputMethodFlyout();
            return;
        }

        CloseFlyoutsBeforeOpening();
        _inputMethodTargetForeground = DockNativeMethods.GetForegroundWindow();

        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var look = ResolveSystemFlyoutLook(highContrast);
        var flyoutPalette = look.Palette;
        var card = new FlyoutCard(look)
        {
            Background = highContrast ? SystemColors.WindowBrush : FrozenBrush(flyoutPalette.Background),
            BorderBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(10, 10, 10, 10),
            Child = BuildInputMethodCard(highContrast, flyoutPalette)
        };
        var onRight = ReferenceEquals(button.Parent, RightModules);
        var hostPanel = button.Parent as Panel ?? RightModules;
        var flyout = new Popup
        {
            PlacementTarget = button,
            Placement = InwardPlacement,
            HorizontalOffset = onRight ? -110 : -6,
            VerticalOffset = InwardFlyoutOffset,
            StaysOpen = true,
            AllowsTransparency = true,
            Child = card
        };
        PopupGlassBackdrop? glass = look.AllowBackdropBlur ? new PopupGlassBackdrop(flyout, card, ToBackdropSpec(look)) : null;
        flyout.Closed += (_, _) =>
        {
            glass?.Dispose();
            glass = null;
            if (ReferenceEquals(_inputMethodFlyout, flyout))
            {
                _inputMethodFlyout = null;
            }
            if (flyout.Parent is Panel parent)
            {
                parent.Children.Remove(flyout);
            }
            UpdateForegroundTimerInterval();
        };
        hostPanel.Children.Add(flyout);
        _inputMethodFlyout = flyout;
        flyout.IsOpen = true;
        OnFlyoutOpened();
    }

    private FrameworkElement BuildInputMethodCard(bool highContrast, TopBarFlyoutPalette flyoutPalette)
    {
        var inkBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Foreground);
        var mutedOpacity = highContrast ? 1.0 : 0.68;
        var panel = new StackPanel { MinWidth = 228, MaxWidth = 280 };

        var header = new DockPanel { Margin = new Thickness(6, 0, 6, 8) };
        var title = new TextBlock
        {
            Text = "切换输入法",
            Foreground = inkBrush,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        var hint = new TextBlock
        {
            Text = "Win+Space",
            Foreground = inkBrush,
            Opacity = mutedOpacity,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(hint, System.Windows.Controls.Dock.Right);
        header.Children.Add(hint);
        header.Children.Add(title);
        panel.Children.Add(header);

        var options = _environment.ReadInputMethodOptions();
        if (options.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "未检测到可切换的输入法",
                Foreground = inkBrush,
                Opacity = mutedOpacity,
                Margin = new Thickness(6, 4, 6, 8)
            });
        }
        else
        {
            foreach (var option in options)
            {
                panel.Children.Add(CreateInputMethodRow(option, highContrast, inkBrush, flyoutPalette));
            }
        }

        panel.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(4, 6, 4, 6),
            Background = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Divider)
        });

        var settingsButton = CreateInputMethodActionButton(
            highContrast,
            isActive: false,
            flyoutPalette,
            content: new TextBlock
            {
                Text = "键盘与语言设置…",
                Foreground = inkBrush,
                Opacity = highContrast ? 1.0 : 0.85,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            },
            automationName: "打开 Windows 键盘与语言设置");
        settingsButton.Click += (_, _) =>
        {
            CloseInputMethodFlyout();
            _environment.OpenInputMethod();
        };
        panel.Children.Add(settingsButton);
        return panel;
    }

    private Button CreateInputMethodRow(
        TopBarInputMethodOption option,
        bool highContrast,
        Brush inkBrush,
        TopBarFlyoutPalette flyoutPalette)
    {
        var rowInk = highContrast && option.IsActive ? SystemColors.HighlightTextBrush : inkBrush;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });

        var tagBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = highContrast
                ? SystemColors.ControlBrush
                : FrozenBrush(option.IsActive ? flyoutPalette.ActiveBadgeBackground : flyoutPalette.BadgeBackground),
            Padding = new Thickness(4, 1, 4, 1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = option.LanguageTag,
                Foreground = highContrast ? SystemColors.ControlTextBrush : inkBrush,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            }
        };
        Grid.SetColumn(tagBorder, 0);
        grid.Children.Add(tagBorder);

        var nameText = new TextBlock
        {
            Text = option.DisplayName,
            Foreground = rowInk,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0)
        };
        Grid.SetColumn(nameText, 1);
        grid.Children.Add(nameText);

        if (option.IsActive)
        {
            var check = new TextBlock
            {
                Text = "\uE73E",
                FontFamily = StatusIconFont,
                FontSize = 12,
                Foreground = rowInk,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(check, 2);
            grid.Children.Add(check);
        }

        var button = CreateInputMethodActionButton(
            highContrast,
            option.IsActive,
            flyoutPalette,
            grid,
            automationName: option.DisplayName);
        button.Click += (_, _) => SelectInputMethod(option);
        return button;
    }

    private static Button CreateInputMethodActionButton(
        bool highContrast,
        bool isActive,
        TopBarFlyoutPalette flyoutPalette,
        object content,
        string automationName)
    {
        var normalBg = isActive
            ? (highContrast ? SystemColors.HighlightBrush : FrozenBrush(flyoutPalette.ActiveRowBackground))
            : Brushes.Transparent;
        var hoverBg = highContrast ? SystemColors.HighlightBrush : FrozenBrush(flyoutPalette.HoverRowBackground);

        var shellFactory = new FrameworkElementFactory(typeof(Border));
        shellFactory.Name = "Shell";
        shellFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        shellFactory.SetValue(Border.PaddingProperty, new Thickness(8, 6, 8, 6));
        shellFactory.SetValue(Border.BackgroundProperty, normalBg);
        shellFactory.SetValue(Border.SnapsToDevicePixelsProperty, true);

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        shellFactory.AppendChild(presenter);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = shellFactory };
        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "Shell"));
        if (highContrast)
        {
            hoverTrigger.Setters.Add(new Setter(System.Windows.Documents.TextElement.ForegroundProperty, SystemColors.HighlightTextBrush));
        }
        template.Triggers.Add(hoverTrigger);

        var button = new Button
        {
            Template = template,
            MinHeight = 32,
            Margin = new Thickness(0, 1, 0, 1),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Content = content
        };
        AutomationProperties.SetName(button, automationName);
        return button;
    }

    private void SelectInputMethod(TopBarInputMethodOption option)
    {
        var targetForeground = _inputMethodTargetForeground;
        CloseInputMethodFlyout();
        if (_environment.ActivateInputMethod(option, targetForeground))
        {
            _inputMethodName = option.IsInputProcessor || TopBarModuleRules.IsLegacyImeLayout(option.KeyboardLayout)
                ? option.DisplayName
                : null;
            _inputMethodToolTip = option.DisplayName;
            var capsLock = TopBarNativeMethods.IsCapsLockOn();
            var isChineseIme = TopBarModuleRules.IsChineseImeLayout(option.KeyboardLayout);
            var label = isChineseIme && capsLock ? "英" : option.LanguageTag;
            _inputMethodState = new InputMethodBadgeState(
                option.KeyboardLayout != 0 ? option.KeyboardLayout : _inputMethodState.Layout,
                label,
                option.LanguageTag,
                capsLock);
            UpdateInputMethodVisuals();
            PollInputMethod(forceProfileRefresh: true);
        }
    }

    private void CloseInputMethodFlyout()
    {
        _inputMethodFlyout?.SetCurrentValue(Popup.IsOpenProperty, false);
        _inputMethodFlyout = null;
        UpdateForegroundTimerInterval();
    }
}
