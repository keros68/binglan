using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using Microsoft.Win32;
using Border = System.Windows.Controls.Border;
using Brushes = System.Windows.Media.Brushes;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Window = System.Windows.Window;

namespace BingLan.App.Dock;

/// <summary>Shared glass lifetime, theme and animation binding for floating surfaces.</summary>
internal sealed class DockGlassSurface : IDisposable
{
    private static readonly DependencyProperty ControllerProperty = DependencyProperty.RegisterAttached(
        "Controller", typeof(DockGlassSurface), typeof(DockGlassSurface));
    private static readonly DependencyProperty FillProperty = DependencyProperty.RegisterAttached(
        "Fill", typeof(Brush), typeof(DockGlassSurface), new PropertyMetadata(null, BrushChanged));
    private static readonly DependencyProperty GlassFillProperty = DependencyProperty.RegisterAttached(
        "GlassFill", typeof(Brush), typeof(DockGlassSurface), new PropertyMetadata(null, BrushChanged));
    private static readonly DependencyProperty StrokeProperty = DependencyProperty.RegisterAttached(
        "Stroke", typeof(Brush), typeof(DockGlassSurface), new PropertyMetadata(null, BrushChanged));
    private readonly Window _window;
    private readonly Border _surface;
    private readonly string _fillKey;
    private readonly string _strokeKey;
    private bool _fullTintOpacity;
    private bool _frostedGlass = true;
    private HwndSource? _source;
    private DockCompositionBackdrop? _backdrop;
    private bool _failed;
    private bool _syncing;
    private bool _disposed;
    private bool _tracking;
    private bool _usingGlassFill;
    private bool _clearMode;
    private (Rect Rect, double RadiusX, double RadiusY, double Opacity, Color Fill, Color Stroke, bool FullTint)? _lastVisual;
    private bool _transparency = ReadTransparency();
    private bool _batterySaver = ReadBatterySaver();

    internal DockGlassSurface(Window window, Border surface, string fillKey, string strokeKey, string? glassFillKey = null,
        bool fullTintOpacity = false)
    {
        _window = window;
        _surface = surface;
        _fillKey = fillKey;
        _strokeKey = strokeKey;
        _fullTintOpacity = fullTintOpacity;
        surface.SetValue(ControllerProperty, this);
        surface.SetResourceReference(FillProperty, fillKey);
        if (glassFillKey is not null)
        {
            surface.SetResourceReference(GlassFillProperty, glassFillKey);
        }
        surface.SetResourceReference(StrokeProperty, strokeKey);
        window.Loaded += Loaded;
        window.IsVisibleChanged += VisibilityChanged;
        window.LocationChanged += PlacementChanged;
        window.SizeChanged += SizeChanged;
        window.Closed += Closed;
        surface.SizeChanged += SurfaceSizeChanged;
        AccessibilityThemeManager.HighContrastChanged += ThemeChanged;
        SystemEvents.PowerModeChanged += PowerModeChanged;
        if (window.IsLoaded)
        {
            AttachWindow();
            Sync(true);
        }
    }

    internal bool IsActive => _backdrop is { IsShown: true };
    internal nint BackgroundHandle => _backdrop?.Handle ?? 0;
    internal PixelRect? BackgroundBounds => _backdrop?.Bounds;

    internal void SetClearMode(bool clear)
    {
        if (_clearMode == clear) return;
        _clearMode = clear;
        Release();
        Sync(true);
    }

    internal void SetFrostedGlass(bool enabled)
    {
        if (_frostedGlass == enabled) return;
        _frostedGlass = enabled;
        if (!enabled)
        {
            Release();
        }
        else
        {
            _failed = false;
            _lastVisual = null;
        }
        Sync(true);
    }

    internal void SetFullTintOpacity(bool fullTintOpacity)
    {
        if (_fullTintOpacity == fullTintOpacity) return;
        _fullTintOpacity = fullTintOpacity;
        _lastVisual = null;
        Sync();
    }

    internal void TrackAnimation(bool active)
    {
        if (_disposed) return;
        if (active != _tracking)
        {
            _tracking = active;
            if (active) CompositionTarget.Rendering += Rendering;
            else CompositionTarget.Rendering -= Rendering;
        }
        Sync();
    }

    internal static void Refresh(DependencyObject surface) =>
        (surface.GetValue(ControllerProperty) as DockGlassSurface)?.Sync();

    private static void BrushChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) => Refresh(sender);
    private void Loaded(object sender, RoutedEventArgs e)
    {
        AttachWindow();
        Sync(true);
    }

    private void AttachWindow()
    {
        if (_source is null)
        {
            _source = PresentationSource.FromVisual(_window) as HwndSource;
            _source?.AddHook(WindowProc);
        }
    }
    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => Sync(true);
    private void PlacementChanged(object? sender, EventArgs e) => Sync(true);
    private void SizeChanged(object sender, SizeChangedEventArgs e) => Sync(true);
    private void SurfaceSizeChanged(object sender, SizeChangedEventArgs e) => Sync();
    private void Rendering(object? sender, EventArgs e) => Sync();
    private void ThemeChanged(object? sender, EventArgs e) => Sync();
    private void PowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is PowerModes.Resume or PowerModes.StatusChange)
        {
            _window.Dispatcher.BeginInvoke(() =>
            {
                if (_disposed)
                {
                    return;
                }
                if (e.Mode == PowerModes.Resume)
                {
                    _failed = false;
                }
                _batterySaver = ReadBatterySaver();
                _lastVisual = null;
                Sync(true);
            });
        }
    }
    private void Closed(object? sender, EventArgs e) => Dispose();

    private nint WindowProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message is NativeMethods.WmSettingChange or NativeMethods.WmThemeChanged or NativeMethods.WmDwmCompositionChanged)
        {
            if (message == NativeMethods.WmDwmCompositionChanged)
            {
                _failed = false;
            }
            _transparency = ReadTransparency();
            _batterySaver = ReadBatterySaver();
            _lastVisual = null;
            Sync(true);
        }
        else if (message == NativeMethods.WmWindowPosChanged)
        {
            Sync(true);
        }
        else if (message is DockNativeMethods.WmDpiChanged or DockNativeMethods.WmDisplayChange)
        {
            Sync(true);
            _window.Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded,
                () =>
                {
                    if (!_disposed)
                    {
                        Sync(true);
                    }
                });
        }
        return 0;
    }

    private void Sync(bool reorder = false)
    {
        if (_disposed || _syncing) return;
        UiDiagnostics.Hit(UiActivity.GlassSync);
        _syncing = true;
        using var syncSpan = UiDiagnostics.Measure("Dock 玻璃同步");
        try
        {
            var fill = _surface.GetValue(FillProperty) as SolidColorBrush;
            var glassFill = _surface.GetValue(GlassFillProperty) as SolidColorBrush ?? fill;
            var stroke = _surface.GetValue(StrokeProperty) as SolidColorBrush;
            if (glassFill is null
                || !DockGlassRules.ShouldUseCompositionBackdrop(
                    OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000),
                    _frostedGlass,
                    _transparency,
                    _batterySaver,
                    AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast,
                    glassFill.Color.A))
            {
                Release();
                return;
            }
            if (_clearMode)
            {
                _backdrop?.Dispose();
                _backdrop = null;
                _lastVisual = null;
                // Match the native backdrop's tint strength while leaving the desktop unblurred.
                var clearColor = glassFill.Color;
                clearColor.A = (byte)Math.Max(1, Math.Round(clearColor.A * 0.24));
                if (_surface.Background is not SolidColorBrush clearBrush || clearBrush.Color != clearColor)
                {
                    var clearFill = new SolidColorBrush(clearColor);
                    clearFill.Freeze();
                    _surface.Background = clearFill;
                }
                _surface.BorderBrush = stroke;
                _usingGlassFill = true;
                return;
            }
            var slices = _surface is DockSurfaceBorder dock ? dock.Slices : ReadOnlySpan<Rect>.Empty;
            if (!slices.IsEmpty && !DockCompositionBackdrop.SupportsSegments)
            {
                Release();
                return;
            }
            if (_failed)
            {
                Release();
                return;
            }
            if (!_window.IsVisible)
            {
                _backdrop?.Hide();
                return;
            }
            if (!_surface.IsLoaded || _surface.ActualWidth <= 0 || _surface.ActualHeight <= 0) return;
            var handle = new WindowInteropHelper(_window).Handle;
            if (handle == 0 || !DockNativeMethods.GetWindowRect(handle, out var native)) return;
            var bounds = new PixelRect(native.Left, native.Top, native.Right, native.Bottom);
            if (!bounds.HasArea) return;
            var dpi = PresentationSource.FromVisual(_window)!.CompositionTarget.TransformToDevice;
            var transform = _surface.TransformToAncestor(_window);
            var rect = transform.TransformBounds(new Rect(_surface.RenderSize));
            var radius = _surface.CornerRadius.TopLeft;
            var radiusX = radius * rect.Width / _surface.ActualWidth * dpi.M11;
            var radiusY = radius * rect.Height / _surface.ActualHeight * dpi.M22;
            rect.Transform(dpi);
            var (backdropBounds, leftInsetPx, topInsetPx) = DockMagnificationRules.ComputeBackdropSurfaceBounds(
                bounds,
                (int)Math.Floor(rect.X),
                (int)Math.Floor(rect.Y),
                (int)Math.Ceiling(rect.Width),
                (int)Math.Ceiling(rect.Height),
                _tracking);
            var visualRect = leftInsetPx > 0 || topInsetPx > 0
                ? new Rect(rect.X - leftInsetPx, rect.Y - topInsetPx, rect.Width, rect.Height)
                : rect;
            _backdrop ??= new DockCompositionBackdrop();
            var visual = (Rect: visualRect, RadiusX: radiusX, RadiusY: radiusY,
                Opacity: _surface.Opacity * _window.Opacity, Fill: glassFill.Color, Stroke: stroke?.Color ?? Colors.Transparent,
                FullTint: _fullTintOpacity);
            if (_lastVisual != visual)
            {
                _backdrop.Update(
                    visual.Rect,
                    visual.RadiusX,
                    visual.RadiusY,
                    visual.Opacity,
                    visual.Fill,
                    visual.Stroke,
                    DockGlassRules.ComputeBackdropTintAlpha(visual.Fill.A, visual.FullTint));
                _lastVisual = visual;
            }
            if (!slices.IsEmpty || _backdrop.HasSegments)
            {
                Span<Rect> segments = stackalloc Rect[3];
                for (var i = 0; i < slices.Length; i++)
                {
                    var segment = transform.TransformBounds(slices[i]);
                    segment.Transform(dpi);
                    segment.Offset(-leftInsetPx, -topInsetPx);
                    segments[i] = segment;
                }
                if (!_backdrop.SetSegments(segments[..slices.Length]))
                {
                    Release();
                    return;
                }
            }
            // Alpha 1 retains native layered-window hit testing over the whole surface.
            if (_surface.Background is not SolidColorBrush { Color.A: 1 })
            {
                _surface.Background = new SolidColorBrush(Color.FromArgb(1, glassFill.Color.R, glassFill.Color.G, glassFill.Color.B));
                _surface.BorderBrush = Brushes.Transparent;
                _usingGlassFill = true;
            }
            _backdrop.Position(handle, backdropBounds, reorder);
        }
        catch (Exception error)
        {
            _failed = true;
            Debug.WriteLine($"Dock glass unavailable: {error}");
            Release();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void Release()
    {
        _backdrop?.Dispose();
        _backdrop = null;
        _lastVisual = null;
        if (_usingGlassFill)
        {
            _usingGlassFill = false;
            _surface.SetResourceReference(Border.BackgroundProperty, _fillKey);
            _surface.SetResourceReference(Border.BorderBrushProperty, _strokeKey);
        }
    }

    private static bool ReadTransparency()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("EnableTransparency") is not int value || value != 0;
        }
        catch { return false; }
    }

    private static bool ReadBatterySaver()
    {
        try
        {
            var status = default(TopBarNativeMethods.SystemPowerStatus);
            return TopBarNativeMethods.GetSystemPowerStatus(ref status)
                && (status.SystemStatusFlag & 1) != 0;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_tracking) CompositionTarget.Rendering -= Rendering;
        _source?.RemoveHook(WindowProc);
        _window.Loaded -= Loaded;
        _window.IsVisibleChanged -= VisibilityChanged;
        _window.LocationChanged -= PlacementChanged;
        _window.SizeChanged -= SizeChanged;
        _window.Closed -= Closed;
        _surface.SizeChanged -= SurfaceSizeChanged;
        AccessibilityThemeManager.HighContrastChanged -= ThemeChanged;
        SystemEvents.PowerModeChanged -= PowerModeChanged;
        _surface.ClearValue(ControllerProperty);
        _surface.ClearValue(FillProperty);
        _surface.ClearValue(GlassFillProperty);
        _surface.ClearValue(StrokeProperty);
        Release();
    }
}
