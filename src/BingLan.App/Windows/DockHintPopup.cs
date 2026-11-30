using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using Border = System.Windows.Controls.Border;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using Orientation = System.Windows.Controls.Orientation;
using SystemColors = System.Windows.SystemColors;

namespace BingLan.App.Windows;

/// <summary>
/// A non-activating inline hint anchored beside a Dock item or surface so blocked-action
/// explanations stay visible even when Windows Do Not Disturb suppresses tray balloons.
/// </summary>
internal sealed class NonActivatingHintPopup
{
    private static readonly TimeSpan OutsideWatchInterval = TimeSpan.FromMilliseconds(45);
    private static readonly TimeSpan DefaultAutoClose = TimeSpan.FromSeconds(4.2);
    private static readonly TimeSpan ActionAutoClose = TimeSpan.FromSeconds(6.8);
    private static readonly TimeSpan LeaveAutoClose = TimeSpan.FromSeconds(2.2);

    private readonly Popup _popup;
    private readonly Border _card;
    private readonly MenuDismissState _dismissState = new();
    private readonly DispatcherTimer _watchTimer;
    private readonly DispatcherTimer _autoCloseTimer;
    private bool _watchingInput;
    private bool _openedOverSystemMenu;
    private nint _initialForeground;

    internal NonActivatingHintPopup(
        UIElement placementTarget,
        PlacementMode placement,
        bool darkSurface,
        string message,
        string? actionLabel = null,
        Action? action = null,
        TimeSpan? autoCloseAfter = null,
        string? secondaryActionLabel = null,
        Action? secondaryAction = null)
    {
        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        Brush surfaceBrush;
        Brush borderBrush;
        Brush textBrush;
        Brush actionFill;
        Brush actionHover;
        Brush actionText;
        Brush secondaryFill;
        Brush secondaryHover;
        Brush secondaryText;
        if (highContrast)
        {
            surfaceBrush = SystemColors.MenuBrush;
            borderBrush = SystemColors.WindowFrameBrush;
            textBrush = SystemColors.MenuTextBrush;
            actionFill = SystemColors.HighlightBrush;
            actionHover = SystemColors.HighlightBrush;
            actionText = SystemColors.HighlightTextBrush;
            secondaryFill = SystemColors.ControlBrush;
            secondaryHover = SystemColors.ControlBrush;
            secondaryText = SystemColors.ControlTextBrush;
        }
        else if (darkSurface)
        {
            surfaceBrush = FrozenBrush(Color.FromRgb(0x1E, 0x2A, 0x3A));
            borderBrush = FrozenBrush(Color.FromRgb(0x52, 0x67, 0x7E));
            textBrush = FrozenBrush(Color.FromRgb(0xF1, 0xF6, 0xFD));
            actionFill = FrozenBrush(Color.FromRgb(0x3B, 0x82, 0xD6));
            actionHover = FrozenBrush(Color.FromRgb(0x4F, 0x95, 0xE8));
            actionText = FrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            secondaryFill = FrozenBrush(Color.FromRgb(0x2E, 0x3D, 0x52));
            secondaryHover = FrozenBrush(Color.FromRgb(0x3A, 0x4D, 0x66));
            secondaryText = FrozenBrush(Color.FromRgb(0xE4, 0xEE, 0xFA));
        }
        else
        {
            surfaceBrush = FrozenBrush(Color.FromRgb(0xF5, 0xF9, 0xFE));
            borderBrush = FrozenBrush(Color.FromRgb(0xBC, 0xCE, 0xE2));
            textBrush = FrozenBrush(Color.FromRgb(0x1E, 0x33, 0x4A));
            actionFill = FrozenBrush(Color.FromRgb(0x28, 0x74, 0xCE));
            actionHover = FrozenBrush(Color.FromRgb(0x1F, 0x64, 0xB8));
            actionText = FrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            secondaryFill = FrozenBrush(Color.FromRgb(0xE1, 0xEB, 0xF7));
            secondaryHover = FrozenBrush(Color.FromRgb(0xD2, 0xE1, 0xF2));
            secondaryText = FrozenBrush(Color.FromRgb(0x1E, 0x33, 0x4A));
        }

        var content = new StackPanel { Orientation = Orientation.Vertical };
        content.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = textBrush,
            FontSize = 12.5,
            LineHeight = 18,
            MaxWidth = 286,
            TextWrapping = TextWrapping.Wrap
        });

        var hasPrimaryAction = !string.IsNullOrWhiteSpace(actionLabel) && action is not null;
        var hasSecondaryAction = !string.IsNullOrWhiteSpace(secondaryActionLabel) && secondaryAction is not null;
        var hasAction = hasPrimaryAction || hasSecondaryAction;
        if (hasPrimaryAction && hasSecondaryAction)
        {
            var actionsPanel = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                MaxWidth = 286,
                Margin = new Thickness(0, 8, 0, 0)
            };
            var primaryButton = BuildActionButton(actionLabel!, actionFill, actionHover, actionText);
            primaryButton.Margin = new Thickness(0, 0, 8, 4);
            primaryButton.Click += (_, _) =>
            {
                Close();
                action!();
            };
            var secondaryButton = BuildActionButton(secondaryActionLabel!, secondaryFill, secondaryHover, secondaryText);
            secondaryButton.Margin = new Thickness(0, 0, 0, 4);
            secondaryButton.Click += (_, _) =>
            {
                Close();
                secondaryAction!();
            };
            actionsPanel.Children.Add(primaryButton);
            actionsPanel.Children.Add(secondaryButton);
            content.Children.Add(actionsPanel);
        }
        else if (hasPrimaryAction)
        {
            var actionButton = BuildActionButton(actionLabel!, actionFill, actionHover, actionText);
            actionButton.Click += (_, _) =>
            {
                Close();
                action!();
            };
            content.Children.Add(actionButton);
        }
        else if (hasSecondaryAction)
        {
            var actionButton = BuildActionButton(secondaryActionLabel!, actionFill, actionHover, actionText);
            actionButton.Click += (_, _) =>
            {
                Close();
                secondaryAction!();
            };
            content.Children.Add(actionButton);
        }

        _card = new Border
        {
            Background = surfaceBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9, 12, 9),
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            Child = content
        };
        if (System.Windows.Application.Current?.TryFindResource("UiFont") is System.Windows.Media.FontFamily uiFont)
        {
            System.Windows.Documents.TextElement.SetFontFamily(_card, uiFont);
        }

        _popup = new Popup
        {
            PlacementTarget = placementTarget,
            Placement = placement,
            VerticalOffset = placement == PlacementMode.Top ? -8 : 0,
            HorizontalOffset = placement switch
            {
                PlacementMode.Right => 8,
                PlacementMode.Left => -8,
                _ => 0
            },
            StaysOpen = true,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Child = _card
        };

        _watchTimer = new DispatcherTimer(
            OutsideWatchInterval,
            DispatcherPriority.Input,
            (_, _) => OnWatchTick(),
            placementTarget.Dispatcher);
        _watchTimer.Stop();

        var duration = autoCloseAfter ?? (hasAction ? ActionAutoClose : DefaultAutoClose);
        _autoCloseTimer = new DispatcherTimer(
            duration,
            DispatcherPriority.Background,
            (_, _) => Close(),
            placementTarget.Dispatcher);
        _autoCloseTimer.Stop();

        _card.MouseEnter += (_, _) => _autoCloseTimer.Stop();
        _card.MouseLeave += (_, _) =>
        {
            if (_popup.IsOpen)
            {
                _autoCloseTimer.Interval = LeaveAutoClose;
                _autoCloseTimer.Start();
            }
        };

        _popup.Opened += OnPopupOpened;
        _popup.Closed += OnPopupClosed;
    }

    internal event EventHandler? Opened;

    internal event EventHandler? Closed;

    internal bool IsOpen => _popup.IsOpen;

    internal nint PopupHandle =>
        _popup.IsOpen && PresentationSource.FromVisual(_card) is HwndSource source
            ? source.Handle
            : 0;

    internal void Open() => _popup.IsOpen = true;

    internal void Close()
    {
        _autoCloseTimer.Stop();
        if (_popup.IsOpen)
        {
            _popup.IsOpen = false;
        }
    }

    private void OnPopupOpened(object? sender, EventArgs e)
    {
        EnsurePopupNonActivating();
        StopWatching();

        var mouseHeld = ShellSurfaceNativeMethods.IsAnyMouseButtonPressed();
        var escapeHeld = TopBarNativeMethods.IsKeyCurrentlyDown(TopBarNativeMethods.EscapeKey);
        if (!mouseHeld)
        {
            ConsumeMouseLatches();
        }
        if (!escapeHeld)
        {
            TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.EscapeKey);
        }
        _initialForeground = DockNativeMethods.GetForegroundWindow();
        _openedOverSystemMenu = ShellSurfaceNativeMethods.IsSystemMenuForeground();
        _dismissState.Start(_initialForeground, mouseHeld, escapeHeld);

        InputManager.Current.PreProcessInput += OnPreProcessInput;
        _watchingInput = true;
        _watchTimer.Start();
        _autoCloseTimer.Start();
        Opened?.Invoke(this, EventArgs.Empty);
    }

    private void OnPopupClosed(object? sender, EventArgs e)
    {
        _autoCloseTimer.Stop();
        StopWatching();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void StopWatching()
    {
        _watchTimer.Stop();
        if (_watchingInput)
        {
            InputManager.Current.PreProcessInput -= OnPreProcessInput;
            _watchingInput = false;
        }
    }

    private void EnsurePopupNonActivating()
    {
        _popup.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!_popup.IsOpen
                || PresentationSource.FromVisual(_card) is not HwndSource source
                || source.Handle == 0)
            {
                return;
            }
            var style = (long)NativeMethods.GetWindowLongPtr(source.Handle, NativeMethods.GwlExStyle);
            if ((style & DockNativeMethods.WsExNoActivate) == 0)
            {
                NativeMethods.SetWindowLongPtr(
                    source.Handle,
                    NativeMethods.GwlExStyle,
                    (nint)(style | DockNativeMethods.WsExNoActivate));
            }
        });
    }

    private void OnPreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        if (!_popup.IsOpen)
        {
            return;
        }

        if (e.StagingItem.Input is MouseButtonEventArgs { ButtonState: MouseButtonState.Pressed } mouseArgs)
        {
            var popupSource = PresentationSource.FromVisual(_card);
            if (popupSource is not null && ReferenceEquals(mouseArgs.MouseDevice.ActiveSource, popupSource))
            {
                return;
            }
            if (!IsCursorInsidePopup())
            {
                Close();
            }
        }
    }

    private void OnWatchTick()
    {
        if (!_popup.IsOpen)
        {
            StopWatching();
            return;
        }

        TopBarNativeMethods.ReadKeyState(TopBarNativeMethods.LeftMouseButton, out var leftHeld, out var leftLatch);
        TopBarNativeMethods.ReadKeyState(TopBarNativeMethods.RightMouseButton, out var rightHeld, out var rightLatch);
        TopBarNativeMethods.ReadKeyState(TopBarNativeMethods.MiddleMouseButton, out var middleHeld, out var middleLatch);
        var anyMouseHeld = leftHeld || rightHeld || middleHeld;
        var anyMouseLatch = _dismissState.IsMouseArmed && (leftLatch || rightLatch || middleLatch);

        TopBarNativeMethods.ReadKeyState(TopBarNativeMethods.EscapeKey, out var escapeHeld, out var escapePressed);
        var escapeLatch = _dismissState.IsEscapeArmed && escapePressed;
        var pointerInside = IsCursorInsidePopup();
        var foreground = DockNativeMethods.GetForegroundWindow();
        var rawSystemMenu = ShellSurfaceNativeMethods.IsSystemMenuForeground();
        // If a system surface (such as the native taskbar) was already foreground before
        // opening the hint, do not immediately self-close on the first poll; only close
        // when a different or newly opened system surface takes focus.
        var systemMenu = rawSystemMenu && (!_openedOverSystemMenu || foreground != _initialForeground);
        if (!rawSystemMenu)
        {
            _openedOverSystemMenu = false;
        }

        if (_dismissState.ShouldCloseOnPoll(
                anyMouseHeld,
                anyMouseLatch,
                escapeHeld,
                escapeLatch,
                pointerInside,
                foreground,
                PopupHandle,
                systemMenu,
                out var newlyArmedMouse,
                out var newlyArmedEscape))
        {
            Close();
            return;
        }

        if (newlyArmedMouse)
        {
            ConsumeMouseLatches();
        }
        if (newlyArmedEscape)
        {
            TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.EscapeKey);
        }
    }

    private static Button BuildActionButton(string label, Brush fill, Brush hover, Brush foreground)
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.Name = "ActionChrome";
        borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        borderFactory.SetValue(Border.PaddingProperty, new Thickness(10, 5, 10, 5));

        var presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        presenterFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
        presenterFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        borderFactory.AppendChild(presenterFactory);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };
        var button = new Button
        {
            Margin = new Thickness(0, 8, 0, 0),
            Background = fill,
            Foreground = foreground,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            Cursor = Cursors.Hand,
            BorderThickness = new Thickness(0),
            Content = label,
            Template = template
        };
        AutomationProperties.SetName(button, label);
        button.MouseEnter += (_, _) => button.Background = hover;
        button.MouseLeave += (_, _) => button.Background = fill;
        return button;
    }

    private bool IsCursorInsidePopup()
    {
        if (PopupHandle is var handle && handle != 0
            && DockNativeMethods.GetCursorPos(out var cursor)
            && DockNativeMethods.GetWindowRect(handle, out var rect))
        {
            return cursor.X >= rect.Left && cursor.X < rect.Right
                && cursor.Y >= rect.Top && cursor.Y < rect.Bottom;
        }
        return false;
    }

    private static void ConsumeMouseLatches()
    {
        TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.LeftMouseButton);
        TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.RightMouseButton);
        TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.MiddleMouseButton);
    }

    private static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
