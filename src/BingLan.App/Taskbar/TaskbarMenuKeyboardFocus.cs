using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace BingLan.App.Taskbar;

/// <summary>
/// Win+X pressed while the taskbar is fully hidden, and therefore disabled, opens the menu
/// with keyboard focus left on the bar, so Esc and the arrow keys do nothing. Once the bar
/// is shown, this moves focus to the first menu item.
/// </summary>
internal static class TaskbarMenuKeyboardFocus
{
    private const string TaskbarClass = "Shell_TrayWnd";
    private const string MenuItemClass = "MenuFlyoutItem";

    /// <summary>UI Automation calls can block; run this off the UI thread.</summary>
    internal static void Repair(nint popup)
    {
        try
        {
            // Focus already inside a menu, or anywhere but the bar itself, is left alone.
            if (AutomationElement.FocusedElement?.Current.ClassName != TaskbarClass) return;
            AutomationElement.FromHandle(popup).FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                new PropertyCondition(AutomationElement.ClassNameProperty, MenuItemClass)))?.SetFocus();
        }
        catch (Exception exception) when (exception is ElementNotAvailableException or InvalidOperationException
            or COMException or ArgumentException)
        {
            // The menu closed while being read; the next evaluation tries again if it is still open.
            Debug.WriteLine(exception);
        }
    }
}
