using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;

namespace BingLan.App.Windows;

/// <summary>
/// The control center button at the trailing end of the Dock. The panel opens in the Dock's
/// own popup, so the Dock stays shown and keeps its colours while it is open.
/// </summary>
public partial class IceBlueDockWindow
{
    private const long ControlCenterToggleMilliseconds = 400;

    private long _controlCenterClosedAt;

    /// <summary>The app services behind the tiles; the button shows only when this is set.</summary>
    internal IDockControlCenterServices? ControlCenterServices { get; set; }

    private Button BuildControlCenterButton()
    {
        var glyph = CreateDockCommandOutline(
            "M3,7 H11 M15,7 H21 M3,17 H7 M11,17 H21 M13,4.5 A2.5,2.5 0 1 1 13,9.5 A2.5,2.5 0 1 1 13,4.5 Z M9,14.5 A2.5,2.5 0 1 1 9,19.5 A2.5,2.5 0 1 1 9,14.5 Z");
        var button = BuildDockCommandButton(glyph, "打开冰蓝控制中心", "控制中心");
        AutomationProperties.SetHelpText(button, "WLAN、蓝牙、免打扰、定时关机等常用开关");
        button.Click += (_, _) => ToggleControlCenter(button);
        return button;
    }

    private void ToggleControlCenter(Button anchor)
    {
        // The press on the button already closed an open panel; this click must not reopen it.
        if (Environment.TickCount64 - _controlCenterClosedAt < ControlCenterToggleMilliseconds)
        {
            _controlCenterClosedAt = 0;
            return;
        }
        if (ControlCenterServices is not { } services)
        {
            return;
        }

        var menu = CreateMenu(anchor, InwardMenuPlacement(CurrentEdge));
        _ = new DockControlCenterPanel(
            menu,
            _state,
            services,
            () => DockStateChanged?.Invoke(),
            message => CommandFailed?.Invoke(message));
        menu.Closed += (_, _) =>
        {
            if (Mouse.LeftButton == MouseButtonState.Pressed && anchor.IsMouseOver)
            {
                _controlCenterClosedAt = Environment.TickCount64;
            }
        };
        menu.IsOpen = true;
    }
}
