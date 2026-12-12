using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.TopBar;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;

namespace BingLan.App.Windows;

public sealed partial class TopBarWindow
{
    private void OnFlyoutOpened()
    {
        _flyoutPointerLeftSinceTick = null;
        _flyoutOpenedForegroundWindow = DockNativeMethods.GetForegroundWindow();
        UpdateForegroundTimerInterval();
        TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.LeftMouseButton);
        TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.RightMouseButton);
        TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.EscapeKey);
    }

    private void CloseFlyoutsBeforeOpening()
    {
        CloseAllOpenFlyouts(animateTodo: false);
        CloseSearchPopup();
        CloseAllHoverToolTips();
    }

    private void CloseAllOpenFlyouts(bool animateTodo = true)
    {
        if (_capsuleExpanded || _todoFlyout?.IsOpen == true) CloseTodoFlyout(animateTodo);
        if (_clockFlyout?.IsOpen == true) CloseClockFlyout();
        if (_inputMethodFlyout?.IsOpen == true) CloseInputMethodFlyout();
        if (HasOpenSystemFlyout) CloseSystemFlyouts();
        if (_peripheralFlyout?.IsOpen == true) ClosePeripheralBatteryFlyout();
        if (_lyricsFlyout?.IsOpen == true) CloseLyricsFlyout();
        _flyoutPointerLeftSinceTick = null;
        _flyoutOpenedForegroundWindow = 0;
    }

    private Popup? ActiveOpenPopup() =>
        _volumeFlyout is { IsOpen: true } v ? v
        : _batteryFlyout is { IsOpen: true } b ? b
        : _powerFlyout is { IsOpen: true } p ? p
        : _networkFlyout is { IsOpen: true } n ? n
        : _inputMethodFlyout is { IsOpen: true } im ? im
        : _peripheralFlyout is { IsOpen: true } peripheral ? peripheral
        : _lyricsFlyout is { IsOpen: true } lyrics ? lyrics
        : _clockFlyout is { IsOpen: true } c ? c
        : _todoFlyout is { IsOpen: true } t ? t
        : null;

    /// <summary>
    /// A StaysOpen=false popup never hears clicks that land in other processes: the
    /// system drops the capture instead of telling the popup. While the flyout is open
    /// the bar polls the button state and closes it when a click lands outside it,
    /// when the foreground window changes, or after the pointer stays outside for a grace period.
    /// </summary>
    private void CloseFlyoutOnOutsideClick()
    {
        CheckSearchPopupAutoDismiss();
        CheckTrayPanelDismissal();
        if (HasOpenTrayPanel)
        {
            return;
        }
        if (!HasAnyOpenFlyout && !_capsuleExpanded)
        {
            _flyoutPointerLeftSinceTick = null;
            _flyoutOpenedForegroundWindow = 0;
            return;
        }

        if (TopBarNativeMethods.IsMouseButtonDown(TopBarNativeMethods.EscapeKey))
        {
            CloseAllOpenFlyouts();
            return;
        }

        var activePopup = ActiveOpenPopup();
        var sliderCaptured = activePopup?.Child is FrameworkElement activeChild
            && Mouse.Captured is DependencyObject capturedObj
            && IsDescendantOfVisual(capturedObj, activeChild);

        var fg = DockNativeMethods.GetForegroundWindow();
        if (!sliderCaptured
            && fg != 0
            && _flyoutOpenedForegroundWindow != 0
            && fg != _flyoutOpenedForegroundWindow
            && fg != _handle)
        {
            CloseAllOpenFlyouts();
            return;
        }

        DockNativeMethods.GetCursorPos(out var cursor);
        if (TopBarNativeMethods.IsMouseButtonDown(TopBarNativeMethods.LeftMouseButton)
            || TopBarNativeMethods.IsMouseButtonDown(TopBarNativeMethods.RightMouseButton))
        {
            if (_capsuleExpanded && _appBar is { } appBar
                && !(appBar.Bounds.ContainsPoint(cursor.X, cursor.Y)))
            {
                CloseTodoFlyout();
            }
            TryCloseOnOutsideClick(_todoFlyout, cursor);
            TryCloseOnOutsideClick(_clockFlyout, cursor);
            TryCloseOnOutsideClick(_inputMethodFlyout, cursor);
            TryCloseOnOutsideClick(_peripheralFlyout, cursor);
            TryCloseOnOutsideClick(_lyricsFlyout, cursor);
            TryCloseSystemFlyoutsOnOutsideClick(cursor);
            return;
        }

        // Auto-close after the pointer leaves both the open popup and its bar button
        // (with a short grace delay and vertical bridge so moving into the popup never flickers).
        if (activePopup is null)
        {
            _flyoutPointerLeftSinceTick = null;
            return;
        }

        var inside = IsPointerInsideFlyoutOrAnchor(activePopup, cursor);
        var busy = sliderCaptured || IsSystemFlyoutBusy;
        if (inside || busy)
        {
            _flyoutPointerLeftSinceTick = null;
            return;
        }

        var now = Environment.TickCount64;
        _flyoutPointerLeftSinceTick ??= now;
        if (TopBarControlRules.ShouldAutoCloseFlyoutOnLeave(_flyoutPointerLeftSinceTick, now, pointerInsideFlyoutOrAnchor: false, interactionBusy: false))
        {
            CloseAllOpenFlyouts();
        }
    }

    private bool IsPointerInsideFlyoutOrAnchor(Popup flyout, DockNativeMethods.NativePoint cursor)
    {
        if (flyout.Child is not FrameworkElement child
            || System.Windows.PresentationSource.FromVisual(child) is not HwndSource source
            || source.Handle == 0)
        {
            return true;
        }

        DockNativeMethods.GetWindowRect(source.Handle, out var rect);
        const int margin = 6;
        if (cursor.X >= rect.Left - margin && cursor.X < rect.Right + margin
            && cursor.Y >= rect.Top - margin && cursor.Y < rect.Bottom + margin)
        {
            return true;
        }

        TopBarModuleKind? owner = flyout == _todoFlyout
            ? TopBarModuleKind.TodoSummary
            : flyout == _clockFlyout ? TopBarModuleKind.Clock
            : flyout == _inputMethodFlyout ? TopBarModuleKind.InputMethod
            : flyout == _peripheralFlyout ? TopBarModuleKind.PeripheralBattery
            : flyout == _lyricsFlyout ? TopBarModuleKind.Lyrics
            : ResolveSystemFlyoutOwner(flyout);
        if (owner is { } kind
            && _modules.TryGetValue(kind, out var element)
            && element is Button button
            && button.IsLoaded)
        {
            var topLeft = button.PointToScreen(new System.Windows.Point(0, 0));
            var bottomRight = button.PointToScreen(new System.Windows.Point(button.ActualWidth, button.ActualHeight));
            var bridgeTop = Math.Min(topLeft.Y, rect.Bottom);
            var bridgeBottom = Math.Max(bottomRight.Y, rect.Top);
            if (cursor.X >= topLeft.X - margin && cursor.X < bottomRight.X + margin
                && cursor.Y >= bridgeTop - margin && cursor.Y <= bridgeBottom + margin)
            {
                return true;
            }
        }
        return false;
    }

    private void TryCloseOnOutsideClick(Popup? flyout, DockNativeMethods.NativePoint cursor)
    {
        if (flyout is not { IsOpen: true } || flyout.Child is not FrameworkElement child)
        {
            return;
        }

        if (Mouse.Captured is DependencyObject captured && IsDescendantOfVisual(captured, child))
        {
            return;
        }

        if (System.Windows.PresentationSource.FromVisual(child) is not HwndSource source || source.Handle == 0)
        {
            return;
        }
        DockNativeMethods.GetWindowRect(source.Handle, out var rect);
        if (rect.ContainsPoint(cursor.X, cursor.Y))
        {
            return;
        }

        // A click on a module that owns an open flyout toggles it; letting the poll
        // close it here would only make the same click re-open it.
        TopBarModuleKind? owner = flyout == _todoFlyout
            ? TopBarModuleKind.TodoSummary
            : flyout == _clockFlyout ? TopBarModuleKind.Clock
            : flyout == _inputMethodFlyout ? TopBarModuleKind.InputMethod
            : flyout == _peripheralFlyout ? TopBarModuleKind.PeripheralBattery
            : flyout == _lyricsFlyout ? TopBarModuleKind.Lyrics
            : ResolveSystemFlyoutOwner(flyout);
        if (owner is { } kind
            && _modules.TryGetValue(kind, out var element)
            && element is Button button)
        {
            var topLeft = button.PointToScreen(new System.Windows.Point(0, 0));
            var bottomRight = button.PointToScreen(new System.Windows.Point(button.ActualWidth, button.ActualHeight));
            if (cursor.X >= topLeft.X && cursor.X < bottomRight.X
                && cursor.Y >= topLeft.Y && cursor.Y < bottomRight.Y)
            {
                return;
            }
        }

        flyout.IsOpen = false;
    }

    private static bool IsDescendantOfVisual(DependencyObject node, DependencyObject ancestor)
    {
        var current = node;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    /// <summary>The open to-do flyout, for tests; popups sit outside the visual tree.</summary>
    internal Popup? TodoFlyout => _todoFlyout;
}
