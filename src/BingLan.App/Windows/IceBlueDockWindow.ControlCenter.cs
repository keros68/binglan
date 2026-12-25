using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Tray;
using BingLan.Core.Dock;
using Color = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace BingLan.App.Windows;

/// <summary>
/// The control center button at either end of the Dock. The panel opens in the Dock's
/// own popup, so the Dock stays shown and keeps its colours while it is open.
/// </summary>
public partial class IceBlueDockWindow
{
    private const long ControlCenterToggleMilliseconds = 600;

    private const double TrayPanelGapDip = 10d;
    private const double ControlCenterGapDip = 10d;

    private long _controlCenterClosedAt;
    private int? _controlCenterOpening;
    private Button? _controlCenterButton;
    private NonActivatingPopupMenu? _controlCenterMenu;
    private TrayPanelWindow? _trayPanel;
    /// <summary>The app services behind the tiles; the button shows only when this is set.</summary>
    internal IDockControlCenterServices? ControlCenterServices { get; set; }

    internal bool HasTrayEntry => !_closing && _appBar?.Monitor is not null
        && _controlCenterButton is { } button && ItemPanel.Children.Contains(button);

    private Button BuildControlCenterButton()
    {
        // Two switches, the upper one on: an outline like the other Dock entries, with the
        // "on" knob filled in the same colour.
        var glyph = new Grid { Width = CommandGlyphCanvasSize, Height = CommandGlyphCanvasSize };
        glyph.Children.Add(CreateDockCommandOutline(
            "M5.5,4 H18.5 A3.5,3.5 0 0 1 18.5,11 H5.5 A3.5,3.5 0 0 1 5.5,4 Z "
            + "M5.5,13 H18.5 A3.5,3.5 0 0 1 18.5,20 H5.5 A3.5,3.5 0 0 1 5.5,13 Z "
            + "M4.1,16.5 A1.6,1.6 0 1 1 7.3,16.5 A1.6,1.6 0 1 1 4.1,16.5 Z"));
        var knob = new System.Windows.Shapes.Ellipse
        {
            Width = 3.6,
            Height = 3.6,
            Margin = new System.Windows.Thickness(16.7, 5.7, 0, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = System.Windows.VerticalAlignment.Top
        };
        knob.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "DockRunningDotBrush");
        glyph.Children.Add(knob);
        var button = BuildDockCommandButton(glyph, "打开冰蓝控制中心", "控制中心");
        AutomationProperties.SetHelpText(button, "WLAN、蓝牙、音量、定时关机等常用开关和系统托盘");
        DockControlCenterPanel.Readings? pressed = null;
        button.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (_controlCenterMenu is null && _controlCenterOpening is null && ControlCenterServices is { } services)
                pressed = new DockControlCenterPanel.Readings(services);
        };
        // WPF releases capture before Click. Discard an abandoned press after that input event.
        button.LostMouseCapture += (_, _) => Dispatcher.BeginInvoke(() => pressed = null);
        button.Click += async (_, _) =>
        {
            var readings = pressed;
            pressed = null;
            await ToggleControlCenterAsync(button, readings);
        };
        _controlCenterButton = button;
        return button;
    }

    private async Task ToggleControlCenterAsync(Button anchor, DockControlCenterPanel.Readings? readings)
    {
        if (_controlCenterOpening is { } pending && IsInvocationCurrent(pending))
        {
            InvalidatePendingInvocations();
            _controlCenterOpening = null;
            return;
        }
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

        var (generation, token) = BeginInvocation();
        _controlCenterOpening = generation;
        var foreground = DockNativeMethods.GetForegroundWindow();
        readings ??= new DockControlCenterPanel.Readings(services);
        await readings.WaitForSlidersAsync(token);
        if (_controlCenterOpening == generation) _controlCenterOpening = null;
        // The Dock can rebuild its row during the wait; the click then belongs to the new button.
        if (!ItemPanel.Children.Contains(anchor) && _controlCenterButton is { } rebuilt) anchor = rebuilt;
        if (!IsInvocationCurrent(generation) || !ItemPanel.Children.Contains(anchor) || !IsVisible || _hiddenBySmartHide
            || !ReferenceEquals(ControlCenterServices, services) || foreground != DockNativeMethods.GetForegroundWindow())
            return;

        var menu = CreateMenu(anchor, InwardMenuPlacement(CurrentEdge));
        _controlCenterMenu = menu;
        _ = new DockControlCenterPanel(
            menu,
            _state,
            services,
            readings,
            () => DockStateChanged?.Invoke(),
            message => CommandFailed?.Invoke(message),
            () => OpenTraySurface(anchor, services, _state.ControlCenterOnLeft));
        HangFromDockEnd(menu, _state.ControlCenterOnLeft);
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
    /// Lines a panel up with the Dock bar itself: flush with the chosen end and a small gap
    /// away from it, the way a menu-bar panel hangs from its bar.
    /// </summary>
    private void HangFromDockEnd(NonActivatingPopupMenu menu, bool leading = false)
    {
        var edge = CurrentEdge;
        menu.PlaceCustom(DockSurface, (popupSize, targetSize, _) =>
        {
            var gap = ControlCenterGapDip * VisualTreeHelper.GetDpi(DockSurface).DpiScaleY;
            var point = edge switch
            {
                DockEdge.Left => new Point(targetSize.Width + gap, leading ? 0 : targetSize.Height - popupSize.Height),
                DockEdge.Right => new Point(-popupSize.Width - gap, leading ? 0 : targetSize.Height - popupSize.Height),
                _ => new Point(leading ? 0 : targetSize.Width - popupSize.Width, -popupSize.Height - gap)
            };
            return [new CustomPopupPlacement(point, PopupPrimaryAxis.Horizontal)];
        });
    }

    // Classic toolbars supply names, not bitmaps. Reuse only unambiguous running
    // Dock artwork for display. Button identity and activation stay with Explorer.
    internal static TrayPanelEntry[] WithClassicTrayArtwork(TrayPanelEntry[] entries)
    {
        if (Application.Current is not { } app) return entries;
        var images = new Dictionary<string, (string Key, BitmapSource? Image)>(StringComparer.OrdinalIgnoreCase);
        foreach (var dock in app.Windows.OfType<IceBlueDockWindow>())
        {
            foreach (var item in dock._items)
            {
                if (!item.IsRunning || !dock._visuals.TryGetValue(item.Key, out var cached)
                    || cached.Visual.Icon is not BitmapSource image) continue;
                var label = dock.DisplayNameOf(item).Trim();
                if (label.Length == 0) continue;
                if (!images.TryGetValue(label, out var match)) images[label] = (item.Key, image);
                else if (match.Key != item.Key) images[label] = (match.Key, null);
            }
        }
        var result = entries;
        for (var i = 0; i < entries.Length; i++)
        {
            var label = Core.TopBar.TrayArtworkMatchRules.FirstLine(entries[i].Name).Trim();
            if (!images.TryGetValue(label, out var match) || match.Image is null) continue;
            if (ReferenceEquals(result, entries)) result = entries.ToArray();
            result[i] = entries[i] with { Thumbnail = match.Image };
        }
        return result;
    }

    /// <summary>
    /// Opens the same tray panel the top bar uses, next to the control center button. It takes
    /// the Dock's colours and closes when it loses focus.
    /// </summary>
    private void OpenTraySurface(Button anchor, IDockControlCenterServices services, bool leading = false)
    {
        if (_closing || !anchor.IsLoaded || _appBar?.Monitor is not { } monitor)
        {
            return;
        }
        if (!TopBarWindow.LeftClickOpensTrayPanel)
        {
            services.Environment.OpenTrayOverflow();
            return;
        }
        _trayPanel?.Close();
        var environment = services.Environment;
        var previous = DockNativeMethods.GetForegroundWindow();
        var palette = BingLan.Core.TopBar.TopBarSearchLookRules.ResolveForDock(_style, _state);
        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var panel = new TrayPanelWindow(anchored: true, activateApp: TrayPanelWindow.ActivateTrayAppAsync)
        {
            LoadHiddenIconsAsync = environment.LoadHiddenTrayIconsAsync,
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
        var workArea = MonitorCatalog.GetLiveWorkingArea(monitor);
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
                DockEdge.Left => (end.X + gap, leading ? origin.Y : end.Y - height),
                DockEdge.Right => (origin.X - gap - width, leading ? origin.Y : end.Y - height),
                _ => (leading ? origin.X : end.X - width, origin.Y - gap - height)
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
        panel.ReturnFocusOnClose(previous);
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
