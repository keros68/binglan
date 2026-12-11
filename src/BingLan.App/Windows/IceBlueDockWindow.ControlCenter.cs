using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Tray;
using BingLan.Core.Dock;
using Color = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace BingLan.App.Windows;

/// <summary>
/// The control center button at the trailing end of the Dock. The panel opens in the Dock's
/// own popup, so the Dock stays shown and keeps its colours while it is open.
/// </summary>
public partial class IceBlueDockWindow
{
    private const long ControlCenterToggleMilliseconds = 600;

    private const double TrayPanelGapDip = 10d;
    private const double ControlCenterGapDip = 10d;

    private long _controlCenterClosedAt;
    private NonActivatingPopupMenu? _controlCenterMenu;
    private TrayPanelWindow? _trayPanel;
    private bool _nativeTrayShown;
    private bool _nativeTrayOpening;

    /// <summary>
    /// Keeps the Dock shown while Windows' tray panel it opened is up. The window lookup runs
    /// only after such an open, not on every reveal check.
    /// </summary>
    private bool NativeTrayShownFromDock
    {
        get
        {
            if (_nativeTrayShown && !BingLan.App.Taskbar.TrayOverflowController.IsVisible)
            {
                _nativeTrayShown = false;
            }
            return _nativeTrayShown;
        }
    }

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
        // The press on the button counts as a click outside the panel and starts closing it,
        // but the popup reports Closed only a moment later, after this click. Until then the
        // panel is still tracked here, so this click finishes the close instead of reopening.
        if (_controlCenterMenu is { } current)
        {
            current.IsOpen = false;
            _controlCenterMenu = null;
            _controlCenterClosedAt = 0;
            return;
        }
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
        _controlCenterMenu = menu;
        _ = new DockControlCenterPanel(
            menu,
            _state,
            services,
            () => DockStateChanged?.Invoke(),
            message => CommandFailed?.Invoke(message),
            () => _ = OpenTraySurfaceAsync(anchor, services));
        HangFromTrailingEnd(menu);
        // A Closed that lands before the click (a slow click) still swallows that click.
        menu.Closed += (_, _) =>
        {
            _controlCenterClosedAt = Environment.TickCount64;
            if (ReferenceEquals(_controlCenterMenu, menu))
            {
                _controlCenterMenu = null;
            }
        };
        menu.IsOpen = true;
    }

    /// <summary>
    /// Lines a panel up with the Dock bar itself: flush with its trailing end and a small gap
    /// away from it, the way a menu-bar panel hangs from its bar.
    /// </summary>
    private void HangFromTrailingEnd(NonActivatingPopupMenu menu)
    {
        var edge = CurrentEdge;
        menu.PlaceCustom(DockSurface, (popupSize, targetSize, _) =>
        {
            var gap = ControlCenterGapDip * VisualTreeHelper.GetDpi(DockSurface).DpiScaleY;
            var point = edge switch
            {
                DockEdge.Left => new Point(targetSize.Width + gap, targetSize.Height - popupSize.Height),
                DockEdge.Right => new Point(-popupSize.Width - gap, targetSize.Height - popupSize.Height),
                _ => new Point(targetSize.Width - popupSize.Width, -popupSize.Height - gap)
            };
            return [new CustomPopupPlacement(point, PopupPrimaryAxis.Horizontal)];
        });
    }

    /// <summary>
    /// Shows the tray icons next to the control center button. A bottom Dock moves Windows' own
    /// "hidden icons" panel there, which needs no read of the icons first and so does not bring
    /// the taskbar out; otherwise, or when that fails, BingLan's own tray panel opens instead.
    /// </summary>
    private async Task OpenTraySurfaceAsync(Button anchor, IDockControlCenterServices services)
    {
        if (_closing || !anchor.IsLoaded || _appBar?.Monitor is not { } monitor)
        {
            return;
        }
        var loadHiddenIcons = true;
        if (CurrentEdge == DockEdge.Bottom && PresentationSource.FromVisual(anchor) is not null)
        {
            var scale = VisualTreeHelper.GetDpi(anchor);
            var workArea = DockAppBarController.GetLiveWorkingArea(monitor);
            if (!workArea.HasArea) workArea = monitor.Bounds;
            // Hang from the Dock bar's trailing end, like the control center panel.
            var origin = DockSurface.PointToScreen(new Point());
            var end = DockSurface.PointToScreen(new Point(DockSurface.ActualWidth, DockSurface.ActualHeight));
            var spec = new BingLan.App.Taskbar.TrayOverflowAnchor(
                new PixelRect((int)Math.Round(origin.X), (int)Math.Round(origin.Y), (int)Math.Round(end.X), (int)Math.Round(end.Y)),
                workArea,
                (int)Math.Round(TrayPanelGapDip * scale.DpiScaleY),
                (int)Math.Round(TrayPanelGapDip * scale.DpiScaleX),
                PreferAbove: true,
                AlignRight: true);
            NativeTrayOverflowOpenResult result;
            _nativeTrayOpening = true;
            try
            {
                result = await services.Environment.OpenAnchoredTrayOverflowAsync(spec);
            }
            finally
            {
                _nativeTrayOpening = false;
            }
            switch (result)
            {
                case NativeTrayOverflowOpenResult.Opened:
                    _nativeTrayShown = true;
                    return;
                case NativeTrayOverflowOpenResult.Closed:
                case NativeTrayOverflowOpenResult.Busy:
                case NativeTrayOverflowOpenResult.Failed:
                    return;
                case NativeTrayOverflowOpenResult.FallbackWithoutHiddenSync:
                    loadHiddenIcons = false;
                    break;
            }
        }
        if (!_closing && anchor.IsLoaded)
        {
            OpenTrayPanel(anchor, services, loadHiddenIcons);
        }
    }

    /// <summary>
    /// Opens the same tray panel the top bar uses, next to the control center button. It takes
    /// the Dock's colours and closes when it loses focus.
    /// </summary>
    private void OpenTrayPanel(Button anchor, IDockControlCenterServices services, bool loadHiddenIcons)
    {
        if (_closing || !anchor.IsLoaded || _appBar?.Monitor is not { } monitor)
        {
            return;
        }
        _trayPanel?.Close();
        var environment = services.Environment;
        var previous = DockNativeMethods.GetForegroundWindow();
        var palette = BingLan.Core.TopBar.TopBarSearchLookRules.ResolveForDock(_style, _state);
        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var panel = new TrayPanelWindow(anchored: true, activateApp: TrayPanelWindow.ActivateTrayAppAsync)
        {
            LoadHiddenIconsAsync = loadHiddenIcons ? environment.LoadHiddenTrayIconsAsync : null,
            ReadAttentionProcessIds = environment.ReadActiveAttentionProcessIds,
            OpenWindowsTray = () =>
            {
                _trayPanel?.Close();
                environment.OpenTrayOverflow();
            },
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        if (!highContrast)
        {
            panel.Resources["Surface"] = Brush(palette.FallbackSurface);
            panel.Resources["Edge"] = Brush(palette.Border);
            panel.Resources["Ink"] = Brush(palette.Foreground);
            panel.Resources["SoftInk"] = Brush(palette.MutedForeground);
            panel.Resources["Hover"] = Brush(palette.HoverRowBackground);
            panel.Resources["FocusRing"] = Brush("#1EA9FF");
            if (palette.UseTextShadow)
            {
                panel.ApplyCaptionShadow(palette.UseDarkInk ? Colors.White : Colors.Black);
            }
            if (palette.AllowBackdropBlur)
            {
                _ = new PopupGlassBackdrop(panel, panel.SurfaceCard, new PopupBackdropSpec(
                    ColorOf(palette.GlassTint), ColorOf(palette.FallbackSurface), ColorOf(palette.Border), AllowBackdropBlur: true));
            }
        }

        var edge = CurrentEdge;
        var scale = VisualTreeHelper.GetDpi(anchor);
        var workArea = DockAppBarController.GetLiveWorkingArea(monitor);
        if (!workArea.HasArea) workArea = monitor.Bounds;
        var gap = TrayPanelGapDip * scale.DpiScaleY;
        var origin = DockSurface.PointToScreen(new Point());
        var end = DockSurface.PointToScreen(new Point(DockSurface.ActualWidth, DockSurface.ActualHeight));
        panel.PreferMenuAbove = edge == DockEdge.Bottom;
        panel.MaxHeight = Math.Max(1, (edge == DockEdge.Bottom ? origin.Y - gap - workArea.Top : workArea.Height) / scale.DpiScaleY);

        void Place()
        {
            var handle = new WindowInteropHelper(panel).Handle;
            if (handle == 0 || !ReferenceEquals(_trayPanel, panel)) return;
            var width = (panel.ActualWidth > 0 ? panel.ActualWidth : panel.Width) * scale.DpiScaleX;
            var height = (panel.ActualHeight > 0 ? panel.ActualHeight : panel.DesiredSize.Height) * scale.DpiScaleY;
            var (left, top) = edge switch
            {
                DockEdge.Left => (end.X + gap, end.Y - height),
                DockEdge.Right => (origin.X - gap - width, end.Y - height),
                _ => (end.X - width, origin.Y - gap - height)
            };
            left = Math.Clamp(left, workArea.Left, Math.Max(workArea.Left, workArea.Right - width));
            top = Math.Clamp(top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - height));
            NativeMethods.SetWindowPos(handle, 0, (int)Math.Round(left), (int)Math.Round(top), 0, 0,
                NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        }

        panel.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(panel).Handle;
            NativeMethods.SetWindowLongPtr(handle, NativeMethods.GwlExStyle,
                (nint)(NativeMethods.GetExStyleOf(handle) | NativeMethods.WsExToolWindow));
            Place();
        };
        panel.Loaded += (_, _) => Place();
        panel.SizeChanged += (_, _) => Place();
        panel.Deactivated += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (ReferenceEquals(_trayPanel, panel) && !panel.IsActive
                && !panel.IsContextMenuOpen && !panel.IsLoadingHiddenIcons)
            {
                panel.Close();
            }
        });
        panel.Closing += (_, _) =>
        {
            // Closing a focused window lets Windows pick the taskbar; go back to the earlier window.
            if (panel.IsActive && previous != 0 && DockNativeMethods.IsWindow(previous))
            {
                DockNativeMethods.SetForegroundWindow(previous);
            }
        };
        panel.Closed += (_, _) =>
        {
            if (ReferenceEquals(_trayPanel, panel)) _trayPanel = null;
        };
        _trayPanel = panel;
        panel.Show();
        if (DockNativeMethods.GetForegroundWindow() != new WindowInteropHelper(panel).Handle && panel.Activate())
        {
            panel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }

        static Color ColorOf(string value) => (Color)ColorConverter.ConvertFromString(value);

        static SolidColorBrush Brush(string value)
        {
            var brush = new SolidColorBrush(ColorOf(value));
            brush.Freeze();
            return brush;
        }
    }
}
