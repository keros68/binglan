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
        // Two switches, the upper one on: an outline like the other Dock entries, with the
        // "on" knob filled in the same colour.
        var glyph = new Grid { Width = CommandGlyphCanvasSize, Height = CommandGlyphCanvasSize };
        glyph.Children.Add(CreateDockCommandOutline(
            "M6.25,4.5 H17.75 A3.25,3.25 0 0 1 17.75,11 H6.25 A3.25,3.25 0 0 1 6.25,4.5 Z "
            + "M6.25,13 H17.75 A3.25,3.25 0 0 1 17.75,19.5 H6.25 A3.25,3.25 0 0 1 6.25,13 Z "
            + "M5.15,16.25 A1.6,1.6 0 1 1 8.35,16.25 A1.6,1.6 0 1 1 5.15,16.25 Z"));
        var knob = new System.Windows.Shapes.Ellipse
        {
            Width = 3.6,
            Height = 3.6,
            Margin = new System.Windows.Thickness(15.45, 5.95, 0, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = System.Windows.VerticalAlignment.Top
        };
        knob.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "DockRunningDotBrush");
        glyph.Children.Add(knob);
        var button = BuildDockCommandButton(glyph, "打开冰蓝控制中心", "控制中心");
        AutomationProperties.SetHelpText(button, "WLAN、蓝牙、音量、定时关机等常用开关和系统托盘");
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
