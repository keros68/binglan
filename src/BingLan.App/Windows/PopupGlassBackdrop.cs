using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using Microsoft.Win32;
using Border = System.Windows.Controls.Border;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace BingLan.App.Windows;

/// <summary>Colours and blur toggle needed to attach a Windows 11 frosted backdrop to a popup or flyout window.</summary>
internal readonly record struct PopupBackdropSpec(
    Color GlassTint,
    Color FallbackSurface,
    Color BorderColor,
    bool AllowBackdropBlur);

/// <summary>
/// Shared real-time Windows Composition frosted-glass backdrop for TopBar flyouts,
/// Tray panel, and Dock/TopBar non-activating context menus.
/// Automatically falls back to the opaque/high-opacity fallback fill when blur is unavailable.
/// </summary>
internal sealed class PopupGlassBackdrop : IDisposable
{
    private static readonly DropShadowEffect DarkInkShadow = CreateInkShadow(Colors.White);
    private static readonly DropShadowEffect LightInkShadow = CreateInkShadow(Colors.Black);

    private readonly Popup? _popup;
    private readonly Window? _window;
    private readonly Border _card;
    private readonly PopupBackdropSpec _spec;
    private HwndSource? _hookedSource;
    private DockCompositionBackdrop? _backdrop;
    private bool _disposed;
    private bool _failed;
    private bool _usingGlassFill;

    internal static DropShadowEffect InkShadow(bool useDarkInk) =>
        useDarkInk ? DarkInkShadow : LightInkShadow;

    private static DropShadowEffect CreateInkShadow(Color color)
    {
        var shadow = new DropShadowEffect
        {
            Color = color,
            Opacity = 0.65d,
            BlurRadius = 8d,
            ShadowDepth = 1d,
            Direction = 270d
        };
        shadow.Freeze();
        return shadow;
    }

    private PopupGlassBackdrop(Border card, PopupBackdropSpec spec)
    {
        _card = card;
        _spec = spec;
        _card.Loaded += OnTrigger;
        _card.SizeChanged += OnTrigger;
    }

    internal PopupGlassBackdrop(Popup popup, Border card, PopupBackdropSpec spec) : this(card, spec)
    {
        _popup = popup;
        popup.Opened += OnTrigger;
        popup.Closed += OnClosed;
    }

    internal PopupGlassBackdrop(Window window, Border card, PopupBackdropSpec spec) : this(card, spec)
    {
        _window = window;
        window.Closed += OnClosed;
    }

    private bool IsSurfaceOpen => _popup?.IsOpen == true || _window?.IsVisible == true;

    private void OnTrigger(object? sender, EventArgs e)
    {
        Sync(reorder: true);
        _card.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Sync(reorder: true));
    }

    private nint OnPopupWindowMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg is NativeMethods.WmWindowPosChanged or DockNativeMethods.WmDpiChanged)
        {
            Sync(reorder: msg == DockNativeMethods.WmDpiChanged);
        }
        return 0;
    }

    private void AttachHook(HwndSource source)
    {
        if (ReferenceEquals(_hookedSource, source))
        {
            return;
        }
        DetachHook();
        _hookedSource = source;
        _hookedSource.AddHook(OnPopupWindowMessage);
    }

    private void DetachHook()
    {
        if (_hookedSource is not null)
        {
            _hookedSource.RemoveHook(OnPopupWindowMessage);
            _hookedSource = null;
        }
    }

    private void OnClosed(object? sender, EventArgs e) => Dispose();

    internal void Sync(bool reorder = false)
    {
        if (_disposed || _failed || !IsSurfaceOpen || !_spec.AllowBackdropBlur)
        {
            return;
        }

        if (!DockGlassRules.ShouldUseCompositionBackdrop(
                OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000),
                frostedGlassEnabled: true,
                transparencyEnabled: ReadTransparencyEnabled(),
                batterySaverActive: ReadBatterySaverActive(),
                highContrastEnabled: AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast,
                surfaceAlpha: _spec.GlassTint.A))
        {
            ReleaseBackdrop();
            return;
        }

        if (!_card.IsLoaded || _card.ActualWidth <= 0 || _card.ActualHeight <= 0)
        {
            return;
        }

        if (PresentationSource.FromVisual(_card) is not HwndSource source || source.Handle == 0 || source.CompositionTarget is null)
        {
            return;
        }

        AttachHook(source);

        if (!DockNativeMethods.GetWindowRect(source.Handle, out var native))
        {
            return;
        }

        var bounds = new PixelRect(native.Left, native.Top, native.Right, native.Bottom);
        if (!bounds.HasArea)
        {
            return;
        }

        try
        {
            var dpi = source.CompositionTarget.TransformToDevice;
            var rect = source.RootVisual is Visual root
                ? _card.TransformToAncestor(root).TransformBounds(new Rect(_card.RenderSize))
                : new Rect(_card.RenderSize);
            var radius = _card.CornerRadius.TopLeft;
            var radiusX = radius * dpi.M11;
            var radiusY = radius * dpi.M22;
            rect.Transform(dpi);

            var (backdropBounds, leftInsetPx, topInsetPx) = DockMagnificationRules.ComputeBackdropSurfaceBounds(
                bounds,
                (int)Math.Floor(rect.X),
                (int)Math.Floor(rect.Y),
                (int)Math.Ceiling(rect.Width),
                (int)Math.Ceiling(rect.Height),
                false);
            var visualRect = leftInsetPx > 0 || topInsetPx > 0
                ? new Rect(rect.X - leftInsetPx, rect.Y - topInsetPx, rect.Width, rect.Height)
                : rect;

            _backdrop ??= new DockCompositionBackdrop();
            _backdrop.Update(
                visualRect,
                radiusX,
                radiusY,
                opacity: 1.0,
                fill: _spec.GlassTint,
                border: _spec.BorderColor,
                tintAlpha: _spec.GlassTint.A);

            // Alpha 1 retains layered-window hit testing across the full card while Composition renders the blur behind it.
            if (_card.Background is not SolidColorBrush { Color.A: 1 })
            {
                var sentinel = new SolidColorBrush(Color.FromArgb(1, _spec.GlassTint.R, _spec.GlassTint.G, _spec.GlassTint.B));
                sentinel.Freeze();
                _card.Background = sentinel;
                _card.BorderBrush = Brushes.Transparent;
                _usingGlassFill = true;
            }

            _backdrop.Position(source.Handle, backdropBounds, reorder);
        }
        catch
        {
            _failed = true;
            ReleaseBackdrop();
        }
    }

    private void ReleaseBackdrop()
    {
        _backdrop?.Dispose();
        _backdrop = null;
        if (_usingGlassFill)
        {
            _usingGlassFill = false;
            var bg = new SolidColorBrush(_spec.FallbackSurface);
            bg.Freeze();
            var border = new SolidColorBrush(_spec.BorderColor);
            border.Freeze();
            _card.Background = bg;
            _card.BorderBrush = border;
        }
    }

    private static bool ReadTransparencyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("EnableTransparency") is not int value || value != 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool ReadBatterySaverActive()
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
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (_popup is { } popup)
        {
            popup.Opened -= OnTrigger;
            popup.Closed -= OnClosed;
        }
        if (_window is { } window)
        {
            window.Closed -= OnClosed;
        }
        _card.Loaded -= OnTrigger;
        _card.SizeChanged -= OnTrigger;
        DetachHook();
        ReleaseBackdrop();
    }
}
