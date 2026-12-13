using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using BingLan.Core.Services;
using Button = System.Windows.Controls.Button;
using Panel = System.Windows.Controls.Panel;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace BingLan.App.Windows;

public sealed partial class TopBarWindow
{
    // ---------------------------------------------------------------- 日历信息栏
    private CalendarPanel? _calendar;

    /// <summary>
    /// The calendar flyout under the clock module: the current time, today's date and a
    /// read-only month view. The system's calendar panel only anchors to the taskbar, so
    /// the bar shows its own month the same way it shows the to-do list.
    /// </summary>
    private void ToggleClockFlyout(Button button)
    {
        if (_clockFlyout?.IsOpen == true)
        {
            CloseClockFlyout();
            return;
        }

        CloseFlyoutsBeforeOpening();

        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var look = ResolveSystemFlyoutLook(highContrast);
        var flyoutPalette = look.Palette;
        var inkBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Foreground);
        var calendar = new CalendarPanel(inkBrush, (Style)Resources["ModuleButton"], TimeOnlyText);
        var card = new FlyoutCard(look)
        {
            Background = highContrast ? SystemColors.WindowBrush : FrozenBrush(flyoutPalette.Background),
            BorderBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16, 12, 16, 14),
            Child = calendar
        };
        var onRight = ReferenceEquals(button.Parent, RightModules);
        var flyout = new Popup
        {
            PlacementTarget = button,
            Placement = InwardPlacement,
            HorizontalOffset = onRight ? -156 : -6,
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
            if (ReferenceEquals(_clockFlyout, flyout))
            {
                _clockFlyout = null;
                _calendar = null;
            }
            if (flyout.Parent is Panel parent)
            {
                parent.Children.Remove(flyout);
            }
            UpdateForegroundTimerInterval();
        };
        (button.Parent as Panel ?? RightModules).Children.Add(flyout);
        _clockFlyout = flyout;
        _calendar = calendar;
        flyout.IsOpen = true;
        OnFlyoutOpened();
    }

    private void CloseClockFlyout()
    {
        _clockFlyout?.SetCurrentValue(Popup.IsOpenProperty, false);
        _clockFlyout = null;
        _calendar = null;
        UpdateForegroundTimerInterval();
    }

    /// <summary>The open calendar flyout, for tests; popups sit outside the visual tree.</summary>
    internal Popup? ClockFlyout => _clockFlyout;
}
