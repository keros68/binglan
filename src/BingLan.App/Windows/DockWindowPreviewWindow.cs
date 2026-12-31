using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Taskbar;
using BingLan.Core.Dock;
using Border = System.Windows.Controls.Border;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;
using SystemColors = System.Windows.SystemColors;
using Window = System.Windows.Window;

namespace BingLan.App.Windows;

/// <summary>
/// Single, non-layered, non-activating top-level preview window that directly hosts one or
/// more live DWM thumbnails inside a single HWND while matching Windows 11's native acrylic
/// flyout material (with solid IceBlue and High Contrast fallbacks).
/// </summary>
internal sealed class DockWindowPreviewWindow : Window
{
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private const int MinimumAcrylicBuild = 22621;
    private const int MinimumRoundedCornerBuild = 22000;

    private readonly Window _ownerDock;
    private readonly Action<TrackedWindow> _selectWindow;
    private readonly Action<TrackedWindow> _closeWindow;
    private bool _allowClose;
    private readonly Action _environmentInvalidated;
    private static readonly ControlTemplate CloseButtonTemplate = CreateCloseButtonTemplate();
    private readonly Border _shellBorder;
    private readonly StackPanel _rootStack;
    private readonly DockPanel _headerPanel;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerCount;
    private readonly Border _contentHost;
    private readonly List<ThumbnailRegistration> _thumbnails = [];
    private readonly List<(Border Card, TrackedWindow Window)> _dragTargets = [];
    private bool _hasFileDrag;
    private bool _movingWindow;

    private HwndSource? _source;
    private nint _handle;
    private bool _everShown;
    private bool _isShowing;
    private bool _darkSurface;
    private bool _frostedGlass = true;
    private bool _acrylicActive;
    private bool _inShowPreview;
    private int _activePointerPressCount;
    private PixelRect _currentBoundsPx;
    private PixelRect? _pendingInitialPlacement;
    private double _currentDpiScale = 1d;

    internal DockWindowPreviewWindow(
        Window ownerDock,
        Action<TrackedWindow> selectWindow,
        Action<TrackedWindow> closeWindow,
        Action environmentInvalidated)
    {
        _ownerDock = ownerDock;
        _selectWindow = selectWindow;
        _closeWindow = closeWindow;
        _environmentInvalidated = environmentInvalidated;

        Title = "冰蓝 Dock 窗口预览";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        AllowDrop = true;
        PreviewDragEnter += TrackDrag;
        PreviewDragOver += TrackDrag;
        void TrackDrag(object sender, DragEventArgs e)
        {
            _hasFileDrag = e.Data.GetDataPresent(DataFormats.FileDrop);
            // This surface chooses a destination window, never consumes or moves files.
            e.Effects = System.Windows.DragDropEffects.None;
            e.Handled = true;
        }
        PreviewDrop += (_, e) =>
        {
            _hasFileDrag = false;
            e.Effects = System.Windows.DragDropEffects.None;
            e.Handled = true;
        };
        PreviewDragLeave += (_, _) => _hasFileDrag = false;
        Topmost = false;
        SizeToContent = SizeToContent.Manual;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        _headerTitle = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(_headerTitle, System.Windows.Controls.Dock.Left);

        _headerCount = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.72,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(_headerCount, System.Windows.Controls.Dock.Right);

        _headerPanel = new DockPanel
        {
            Margin = new Thickness(4, 2, 4, 6)
        };
        _headerPanel.Children.Add(_headerCount);
        _headerPanel.Children.Add(_headerTitle);

        _contentHost = new Border();
        _rootStack = new StackPanel
        {
            Orientation = Orientation.Vertical
        };
        _rootStack.Children.Add(_headerPanel);
        _rootStack.Children.Add(_contentHost);

        _shellBorder = new Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(DockPreviewRules.OuterPaddingDip),
            Child = _rootStack,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };
        if (System.Windows.Application.Current?.TryFindResource("UiFont") is System.Windows.Media.FontFamily uiFont)
        {
            TextElement.SetFontFamily(_shellBorder, uiFont);
        }

        Content = _shellBorder;
        AutomationProperties.SetName(this, "冰蓝 Dock 窗口预览");
    }

    internal bool IsShowing => _isShowing;
    internal bool HasActivePointerPress => _activePointerPressCount > 0;
    internal bool IsMovingWindow => _movingWindow;
    internal PixelRect CurrentBoundsPx => _isShowing ? _currentBoundsPx : default;

    internal TrackedWindow? FileDragTarget()
    {
        if (!_hasFileDrag || !DockNativeMethods.GetCursorPos(out var cursor)) return null;
        return FileDragTarget(cursor.X, cursor.Y);
    }

    internal TrackedWindow? FileDragTarget(int screenX, int screenY)
    {
        if (!IsShowing) return null;
        foreach (var (card, window) in _dragTargets)
        {
            if (!card.IsVisible) continue;
            var point = card.PointFromScreen(new Point(screenX, screenY));
            if (point.X >= 0 && point.Y >= 0 && point.X < card.ActualWidth && point.Y < card.ActualHeight)
            {
                return window;
            }
        }
        return null;
    }

    internal void ShowPreview(
        DockItem item,
        string displayName,
        IReadOnlyList<TrackedWindow> windows,
        DockEdge edge,
        PixelRect dockStripPx,
        int magnificationOverflowPx,
        int anchorCenterX,
        int anchorCenterY,
        PixelRect workAreaPx,
        double dpiScale,
        bool darkSurface,
        bool frostedGlass,
        bool allowClose = true)
    {
        _allowClose = allowClose;
        if (windows.Count == 0)
        {
            HidePreview();
            return;
        }

        _inShowPreview = true;
        try
        {
            ShowPreviewCore(
                item,
                displayName,
                windows,
                edge,
                dockStripPx,
                magnificationOverflowPx,
                anchorCenterX,
                anchorCenterY,
                workAreaPx,
                dpiScale,
                darkSurface,
                frostedGlass);
        }
        finally
        {
            _inShowPreview = false;
        }
    }

    private void ShowPreviewCore(
        DockItem item,
        string displayName,
        IReadOnlyList<TrackedWindow> windows,
        DockEdge edge,
        PixelRect dockStripPx,
        int magnificationOverflowPx,
        int anchorCenterX,
        int anchorCenterY,
        PixelRect workAreaPx,
        double dpiScale,
        bool darkSurface,
        bool frostedGlass)
    {
        _darkSurface = darkSurface;
        _frostedGlass = frostedGlass;
        _currentDpiScale = double.IsFinite(dpiScale) && dpiScale > 0.1d ? dpiScale : 1d;

        EnsureInitialized();
        if (_handle == 0)
        {
            return;
        }

        UnregisterThumbnails();
        _activePointerPressCount = 0;

        var palette = ResolvePalette(darkSurface, frostedGlass);
        ApplyBackdrop(palette);

        var availableWidthDip = DockPreviewRules.ComputeAvailableWidthDip(
            edge,
            dockStripPx,
            magnificationOverflowPx,
            workAreaPx,
            _currentDpiScale);
        var availableHeightDip = DockPreviewRules.ComputeAvailableHeightDip(
            edge,
            dockStripPx,
            magnificationOverflowPx,
            workAreaPx,
            _currentDpiScale);
        var layout = DockPreviewRules.ComputeLayout(windows.Count, availableWidthDip, availableHeightDip);

        var showHeader = windows.Count > 1;
        _headerPanel.Visibility = showHeader ? Visibility.Visible : Visibility.Collapsed;
        _headerTitle.Text = showHeader ? (string.IsNullOrWhiteSpace(displayName) ? item.DisplayName : displayName) : string.Empty;
        _headerTitle.Foreground = palette.Text;
        _headerCount.Text = showHeader ? $"{windows.Count} 个窗口" : string.Empty;
        _headerCount.Foreground = palette.MutedText;
        _headerCount.Visibility = showHeader ? Visibility.Visible : Visibility.Collapsed;

        var pendingSlots = new List<ThumbnailSlot>();
        _dragTargets.Clear();
        _contentHost.Child = layout.Presentation == DockPreviewPresentation.ThumbnailCards
            ? BuildThumbnailRow(windows, layout, palette, pendingSlots)
            : BuildCompactList(windows, layout, palette);

        _shellBorder.Width = layout.PanelWidthDip;
        _shellBorder.Height = double.NaN;
        _shellBorder.Measure(new Size(layout.PanelWidthDip, availableHeightDip));
        var desiredHeightDip = Math.Min(availableHeightDip, Math.Max(72d, _shellBorder.DesiredSize.Height));
        var previewWidthPx = Math.Max(1, (int)Math.Ceiling(layout.PanelWidthDip * _currentDpiScale));
        var previewHeightPx = Math.Max(1, (int)Math.Ceiling(desiredHeightDip * _currentDpiScale));

        var placementPx = DockPreviewRules.ComputePlacementPx(
            edge,
            dockStripPx,
            magnificationOverflowPx,
            anchorCenterX,
            anchorCenterY,
            previewWidthPx,
            previewHeightPx,
            workAreaPx,
            _currentDpiScale);

        var wasShowing = _isShowing;
        Width = placementPx.Width / _currentDpiScale;
        Height = placementPx.Height / _currentDpiScale;
        _shellBorder.Height = Height;

        if (!_everShown)
        {
            _pendingInitialPlacement = placementPx;
            try
            {
                Show();
                _everShown = true;
            }
            finally
            {
                _pendingInitialPlacement = null;
            }
            // Re-ensure HwndSource and backdrop once WPF finishes its initial Show().
            AttachSourceIfNeeded();
            ApplyBackdrop(palette);
        }

        var ownerHandle = new WindowInteropHelper(_ownerDock).Handle;
        var ownerTopmost = ownerHandle != 0
            && (NativeMethods.GetExStyleOf(ownerHandle) & NativeMethods.WsExTopmost) != 0;
        var zOrderTarget = ownerTopmost ? DockNativeMethods.HwndTopmost : DockNativeMethods.HwndNoTopmost;

        NativeMethods.SetWindowPos(
            _handle,
            zOrderTarget,
            placementPx.Left,
            placementPx.Top,
            placementPx.Width,
            placementPx.Height,
            NativeMethods.SwpNoActivate);
        _currentBoundsPx = placementPx;

        UpdateLayout();
        RegisterThumbnails(pendingSlots);

        if (!wasShowing)
        {
            NativeMethods.ShowWindow(_handle, NativeMethods.SwShowNoActivate);
            _isShowing = true;
        }
    }

    internal void HidePreview()
    {
        _hasFileDrag = false;
        _dragTargets.Clear();
        _activePointerPressCount = 0;
        UnregisterThumbnails();
        _contentHost.Child = null;
        _currentBoundsPx = default;
        if (_isShowing && _handle != 0)
        {
            NativeMethods.ShowWindow(_handle, NativeMethods.SwHide);
        }
        _isShowing = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        UnregisterThumbnails();
        if (_source is not null)
        {
            _source.RemoveHook(WindowProc);
            _source = null;
        }
        _handle = 0;
        _isShowing = false;
        base.OnClosed(e);
    }

    internal void DestroyPreview()
    {
        HidePreview();
        if (_source is not null)
        {
            _source.RemoveHook(WindowProc);
            _source = null;
        }
        if (_everShown || _handle != 0)
        {
            try
            {
                Close();
            }
            catch (InvalidOperationException)
            {
                // Window is already closing with its owner.
            }
        }
        _handle = 0;
    }

    private void EnsureInitialized()
    {
        if (_handle != 0)
        {
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        var helper = new WindowInteropHelper(this);
        _handle = helper.EnsureHandle();
        if (_handle == 0)
        {
            return;
        }

        var exStyle = (long)NativeMethods.GetWindowLongPtr(_handle, NativeMethods.GwlExStyle);
        exStyle = (exStyle | NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow)
            & ~NativeMethods.WsExAppWindow
            & ~NativeMethods.WsExLayered;
        NativeMethods.SetWindowLongPtr(_handle, NativeMethods.GwlExStyle, (nint)exStyle);

        _source = PresentationSource.FromVisual(this) as HwndSource ?? HwndSource.FromHwnd(_handle);
        _source?.AddHook(WindowProc);
    }

    private void AttachSourceIfNeeded()
    {
        if (_source is not null || _handle == 0)
        {
            return;
        }

        _source = PresentationSource.FromVisual(this) as HwndSource ?? HwndSource.FromHwnd(_handle);
        _source?.AddHook(WindowProc);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        AttachSourceIfNeeded();
    }

    private void ApplyBackdrop(PreviewPalette palette)
    {
        if (_handle == 0 || _source is null)
        {
            return;
        }

        var build = Environment.OSVersion.Version.Build;
        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;

        var darkMode = _darkSurface && !highContrast ? 1 : 0;
        _ = NativeMethods.DwmSetWindowAttribute(
            _handle,
            NativeMethods.DwmwaUseImmersiveDarkMode,
            ref darkMode,
            Marshal.SizeOf<int>());

        if (build >= MinimumRoundedCornerBuild)
        {
            var corner = NativeMethods.DwmWindowCornerRound;
            _ = NativeMethods.DwmSetWindowAttribute(
                _handle,
                NativeMethods.DwmwaWindowCornerPreference,
                ref corner,
                Marshal.SizeOf<int>());
        }

        var wantAcrylic = build >= MinimumAcrylicBuild
            && _frostedGlass
            && !highContrast
            && TaskbarAdapter.IsSystemTransparencyEnabled();
        var backdrop = wantAcrylic
            ? NativeMethods.DwmSystemBackdropTransientWindow
            : NativeMethods.DwmSystemBackdropNone;
        var applied = NativeMethods.DwmSetWindowAttribute(
            _handle,
            NativeMethods.DwmwaSystemBackdropType,
            ref backdrop,
            Marshal.SizeOf<int>()) == 0;
        _acrylicActive = wantAcrylic && applied;

        var frame = _acrylicActive
            ? new NativeMethods.Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 }
            : new NativeMethods.Margins();
        _ = NativeMethods.DwmExtendFrameIntoClientArea(_handle, ref frame);

        if (_acrylicActive)
        {
            _source.CompositionTarget.BackgroundColor = Colors.Transparent;
            Background = Brushes.Transparent;
            _shellBorder.Background = palette.AcrylicTint;
            _shellBorder.BorderBrush = palette.Border;
        }
        else
        {
            _source.CompositionTarget.BackgroundColor = palette.OpaqueColor;
            Background = palette.OpaqueSurface;
            _shellBorder.Background = palette.OpaqueSurface;
            _shellBorder.BorderBrush = palette.Border;
        }
    }

    private UIElement BuildThumbnailRow(
        IReadOnlyList<TrackedWindow> windows,
        DockPreviewLayout layout,
        PreviewPalette palette,
        List<ThumbnailSlot> pendingSlots)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };

        var dwmEnabled = IsDwmCompositionEnabled();
        for (var index = 0; index < windows.Count; index++)
        {
            var window = windows[index];
            var card = BuildThumbnailCard(window, layout, palette, dwmEnabled, pendingSlots);
            if (index > 0)
            {
                card.Margin = new Thickness(DockPreviewRules.CardSpacingDip, 0, 0, 0);
            }
            row.Children.Add(card);
        }

        return row;
    }

    private Border BuildThumbnailCard(
        TrackedWindow window,
        DockPreviewLayout layout,
        PreviewPalette palette,
        bool dwmEnabled,
        List<ThumbnailSlot> pendingSlots)
    {
        var isMinimized = NativeMethods.IsIconic(window.Handle);
        var isCloaked = !isMinimized && NativeMethods.IsWindowCloaked(window.Handle);
        var eligibility = DockPreviewRules.ResolveThumbnailEligibility(isMinimized, isCloaked, dwmEnabled);
        var fallbackKind = DockPreviewRules.ResolveFallbackReason(isMinimized, isCloaked);

        var titleRow = new DockPanel
        {
            Margin = new Thickness(6, 5, 6, 5)
        };
        var windowIcon = DockAppResolver.FromWindow(window.Handle);
        if (windowIcon is not null)
        {
            var iconImage = new System.Windows.Controls.Image
            {
                Source = windowIcon,
                Width = 15,
                Height = 15,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(iconImage, System.Windows.Controls.Dock.Left);
            titleRow.Children.Add(iconImage);
        }
        var closeIdleOpacity = palette.HighContrast ? 1d : (palette.DarkSurface ? 0.74d : 0.80d);
        var (closeButton, closeGlyph) = BuildCloseButton(window, palette, closeIdleOpacity);
        DockPanel.SetDock(closeButton, System.Windows.Controls.Dock.Right);
        titleRow.Children.Add(closeButton);

        var titleBlock = new TextBlock
        {
            Text = FormatWindowTitle(window),
            Foreground = palette.Text,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleRow.Children.Add(titleBlock);

        var fallback = BuildThumbnailFallback(fallbackKind, windowIcon, palette);
        var previewSlot = new Grid
        {
            Height = layout.ThumbnailHeightDip,
            Margin = new Thickness(6, 0, 6, 6),
            Background = palette.ThumbnailSlotFill,
            ClipToBounds = true
        };
        previewSlot.Children.Add(fallback);

        if (eligibility == DockPreviewThumbnailEligibility.LiveThumbnail)
        {
            pendingSlots.Add(new ThumbnailSlot(window.Handle, previewSlot, fallback, isMinimized));
        }

        var stack = new StackPanel { Orientation = Orientation.Vertical };
        stack.Children.Add(titleRow);
        stack.Children.Add(previewSlot);

        var card = new Border
        {
            Width = layout.CardWidthDip,
            Background = palette.CardFill,
            BorderBrush = palette.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Cursor = Cursors.Hand,
            Child = stack
        };
        AutomationProperties.SetName(card, FormatWindowTitle(window));
        AttachCardInteraction(card, window, palette, closeButton, closeGlyph, idleCloseOpacity: closeIdleOpacity);
        return card;
    }

    private UIElement BuildCompactList(
        IReadOnlyList<TrackedWindow> windows,
        DockPreviewLayout layout,
        PreviewPalette palette)
    {
        var list = new StackPanel
        {
            Orientation = Orientation.Vertical
        };

        for (var index = 0; index < windows.Count; index++)
        {
            var window = windows[index];
            var isMinimized = NativeMethods.IsIconic(window.Handle);
            var row = new DockPanel
            {
                Margin = new Thickness(8, 6, 8, 6)
            };

            if (DockAppResolver.FromWindow(window.Handle) is { } icon)
            {
                var iconImage = new System.Windows.Controls.Image
                {
                    Source = icon,
                    Width = 16,
                    Height = 16,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(iconImage, System.Windows.Controls.Dock.Left);
                row.Children.Add(iconImage);
            }

            var closeIdleOpacity = palette.HighContrast ? 1d : (palette.DarkSurface ? 0.76d : 0.82d);
            var (closeButton, closeGlyph) = BuildCloseButton(window, palette, closeIdleOpacity);
            DockPanel.SetDock(closeButton, System.Windows.Controls.Dock.Right);
            row.Children.Add(closeButton);

            if (isMinimized)
            {
                var badge = new TextBlock
                {
                    Text = "已最小化",
                    Foreground = palette.MutedText,
                    FontSize = 11,
                    Margin = new Thickness(8, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(badge, System.Windows.Controls.Dock.Right);
                row.Children.Add(badge);
            }

            row.Children.Add(new TextBlock
            {
                Text = FormatWindowTitle(window),
                Foreground = palette.Text,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });

            var itemBorder = new Border
            {
                Background = palette.CardFill,
                BorderBrush = palette.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, index > 0 ? 4 : 0, 0, 0),
                Cursor = Cursors.Hand,
                Child = row
            };
            AutomationProperties.SetName(itemBorder, FormatWindowTitle(window));
            AttachCardInteraction(itemBorder, window, palette, closeButton, closeGlyph, idleCloseOpacity: closeIdleOpacity);
            list.Children.Add(itemBorder);
        }

        return new ScrollViewer
        {
            Content = list,
            MaxHeight = Math.Max(120d, layout.MaxListHeightDip - 40d),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false
        };
    }

    private (System.Windows.Controls.Button Button, TextBlock Glyph) BuildCloseButton(
        TrackedWindow window,
        PreviewPalette palette,
        double idleOpacity)
    {
        var glyph = new TextBlock
        {
            Text = "\u00D7",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.CloseIdleForeground,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -1, 0, 0)
        };
        var button = new System.Windows.Controls.Button
        {
            Width = DockPreviewRules.CloseButtonSizeDip,
            Visibility = _allowClose ? Visibility.Visible : Visibility.Collapsed,
            Height = DockPreviewRules.CloseButtonSizeDip,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Focusable = false,
            IsTabStop = false,
            Opacity = idleOpacity,
            ToolTip = "关闭窗口",
            Template = CloseButtonTemplate,
            Content = glyph
        };
        AutomationProperties.SetName(button, $"关闭 {FormatWindowTitle(window)}");
        var buttonPressed = false;
        button.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (!buttonPressed)
            {
                buttonPressed = true;
                _activePointerPressCount++;
            }
        };
        void ReleaseButtonPress()
        {
            if (buttonPressed)
            {
                buttonPressed = false;
                _activePointerPressCount = Math.Max(0, _activePointerPressCount - 1);
            }
        }
        button.PreviewMouseLeftButtonUp += (_, _) => ReleaseButtonPress();
        button.LostMouseCapture += (_, _) => ReleaseButtonPress();
        button.MouseLeave += (_, _) =>
        {
            ReleaseButtonPress();
            button.Background = Brushes.Transparent;
            glyph.Foreground = palette.CloseIdleForeground;
        };
        button.MouseEnter += (_, _) =>
        {
            button.Background = palette.CloseHoverFill;
            glyph.Foreground = palette.CloseHoverForeground;
            button.Opacity = 1d;
        };
        button.Click += (_, e) =>
        {
            ReleaseButtonPress();
            e.Handled = true;
            _closeWindow(window);
        };
        return (button, glyph);
    }

    private static ControlTemplate CreateCloseButtonTemplate()
    {
        var template = new ControlTemplate(typeof(System.Windows.Controls.Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(System.Windows.Controls.Control.Background))
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;
        template.Seal();
        return template;
    }

    private static bool IsDescendantOf(DependencyObject? source, DependencyObject ancestor)
    {
        for (var current = source; current is not null; )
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

    private void AttachCardInteraction(
        Border card,
        TrackedWindow window,
        PreviewPalette palette,
        System.Windows.Controls.Button closeButton,
        TextBlock closeGlyph,
        double idleCloseOpacity)
    {
        _dragTargets.Add((card, window));
        var leftPressedOnCard = false;
        var middlePressedOnCard = false;
        var pressPoint = new Point();

        void ReleaseCardPresses()
        {
            if (leftPressedOnCard)
            {
                leftPressedOnCard = false;
                _activePointerPressCount = Math.Max(0, _activePointerPressCount - 1);
            }
            if (middlePressedOnCard)
            {
                middlePressedOnCard = false;
                _activePointerPressCount = Math.Max(0, _activePointerPressCount - 1);
            }
            if (card.IsMouseCaptured) card.ReleaseMouseCapture();
        }

        card.LostMouseCapture += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, card)) ReleaseCardPresses();
        };
        card.MouseEnter += (_, _) =>
        {
            card.Background = palette.CardHoverFill;
            card.BorderBrush = palette.CardHoverBorder;
            closeButton.Opacity = 1d;
            if (!closeButton.IsMouseOver)
            {
                closeGlyph.Foreground = palette.CloseCardHoverForeground;
            }
        };
        closeButton.MouseLeave += (_, _) =>
        {
            if (card.IsMouseOver)
            {
                closeGlyph.Foreground = palette.CloseCardHoverForeground;
            }
        };
        card.MouseLeave += (_, _) =>
        {
            if (!_movingWindow && !card.IsMouseCaptured) ReleaseCardPresses();
            card.Background = palette.CardFill;
            card.BorderBrush = palette.CardBorder;
            closeButton.Opacity = idleCloseOpacity;
            closeGlyph.Foreground = palette.CloseIdleForeground;
        };
        card.MouseDown += (_, e) =>
        {
            if (IsDescendantOf(e.OriginalSource as DependencyObject, closeButton))
            {
                return;
            }
            if (e.ChangedButton == MouseButton.Left && !leftPressedOnCard)
            {
                pressPoint = e.GetPosition(card);
                leftPressedOnCard = true;
                _activePointerPressCount++;
                // The first move can already be outside a thumbnail. Keep the source until
                // the drag threshold or button release, then let OLE own the pointer.
                if (_allowClose) card.CaptureMouse();
            }
            else if (_allowClose && e.ChangedButton == MouseButton.Middle && !middlePressedOnCard)
            {
                middlePressedOnCard = true;
                _activePointerPressCount++;
                e.Handled = true;
            }
        };
        card.MouseMove += (_, e) =>
        {
            if (!leftPressedOnCard || e.LeftButton != MouseButtonState.Pressed || _movingWindow || !_allowClose) return;
            var point = e.GetPosition(card);
            if (Math.Abs(point.X - pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(point.Y - pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            ReleaseCardPresses();
            e.Handled = true;
            TransferWindow(card, window);
        };
        card.MouseUp += (_, e) =>
        {
            if (IsDescendantOf(e.OriginalSource as DependencyObject, closeButton))
            {
                ReleaseCardPresses();
                return;
            }
            if (e.ChangedButton == MouseButton.Left && leftPressedOnCard)
            {
                var point = e.GetPosition(card);
                var inside = new Rect(card.RenderSize).Contains(point)
                    && !IsDescendantOf(card.InputHitTest(point) as DependencyObject, closeButton);
                ReleaseCardPresses();
                e.Handled = true;
                if (inside) _selectWindow(window);
            }
            else if (e.ChangedButton == MouseButton.Middle && middlePressedOnCard)
            {
                ReleaseCardPresses();
                e.Handled = true;
                _closeWindow(window);
            }
        };
    }

    private void TransferWindow(Border card, TrackedWindow window)
    {
        if (DockWindowTransfer.Capture(window) is not { } transfer)
        {
            _headerTitle.Text = UiText.Get("MoveUnsupported");
            return;
        }
        var label = new TextBlock { Margin = new Thickness(8, 5, 8, 5) };
        var tip = new ToolTip { Content = label, Placement = PlacementMode.AbsolutePoint, StaysOpen = true };
        MonitorSnapshot? lastTarget = null;
        label.Text = UiText.Get("MoveHint");
        var released = false;
        var releasePoint = new DockNativeMethods.NativePoint();
        void Continue(object sender, QueryContinueDragEventArgs e)
        {
            if (e.EscapePressed || !IsShowing
                || (e.KeyStates & (DragDropKeyStates.RightMouseButton | DragDropKeyStates.MiddleMouseButton)) != 0)
            {
                e.Action = DragAction.Cancel;
                e.Handled = true;
            }
            else if ((e.KeyStates & DragDropKeyStates.LeftMouseButton) == 0)
            {
                released = DockNativeMethods.GetCursorPos(out releasePoint);
                // No destination application receives a Drop. Only this process commits the move.
                e.Action = DragAction.Cancel;
                e.Handled = true;
            }
        }
        void Feedback(object sender, GiveFeedbackEventArgs e)
        {
            if (!DockNativeMethods.GetCursorPos(out var cursor)) return;
            var landing = transfer.Destination(cursor.X, cursor.Y);
            Mouse.SetCursor(landing is null ? Cursors.No : Cursors.SizeAll);
            if (!ReferenceEquals(lastTarget, landing?.Screen))
            {
                lastTarget = landing?.Screen;
                label.Text = lastTarget is null ? UiText.Get("MoveHint") : UiText.Format("MoveTarget", lastTarget.Label);
            }
            // OLE uses physical screen coordinates. Popup offsets use the source window's DIP scale.
            var scale = VisualTreeHelper.GetDpi(this);
            tip.HorizontalOffset = (cursor.X + 18) / scale.DpiScaleX;
            tip.VerticalOffset = (cursor.Y + 18) / scale.DpiScaleY;
            tip.IsOpen = true;
            e.UseDefaultCursors = false;
            e.Handled = true;
        }
        _movingWindow = true;
        card.QueryContinueDrag += Continue;
        card.GiveFeedback += Feedback;
        try
        {
            var data = new DataObject("BingLan.Private.WindowTransfer", Array.Empty<byte>(), autoConvert: false);
            DragDrop.DoDragDrop(card, data, DragDropEffects.Move);
        }
        catch (COMException)
        {
            released = false;
        }
        finally
        {
            tip.IsOpen = false;
            card.QueryContinueDrag -= Continue;
            card.GiveFeedback -= Feedback;
            _movingWindow = false;
            Mouse.SetCursor(null);
        }
        if (released && IsShowing) transfer.Move(releasePoint.X, releasePoint.Y);
        _environmentInvalidated();
    }

    private static FrameworkElement BuildThumbnailFallback(
        DockPreviewThumbnailEligibility eligibility,
        ImageSource? windowIcon,
        PreviewPalette palette)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8)
        };
        if (windowIcon is not null)
        {
            panel.Children.Add(new System.Windows.Controls.Image
            {
                Source = windowIcon,
                Width = 34,
                Height = 34,
                Margin = new Thickness(0, 0, 0, 6),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            });
        }
        var label = eligibility switch
        {
            DockPreviewThumbnailEligibility.MinimizedFallback => "已最小化 · 单击还原",
            DockPreviewThumbnailEligibility.CloakedFallback => "窗口在后台 · 单击切换",
            _ => "实时画面暂不可用 · 单击切换"
        };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = palette.MutedText,
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        return panel;
    }

    private void RegisterThumbnails(List<ThumbnailSlot> slots)
    {
        if (_handle == 0 || slots.Count == 0)
        {
            return;
        }

        foreach (var slot in slots)
        {
            if (!DockNativeMethods.IsWindow(slot.SourceWindow))
            {
                continue;
            }

            if (slot.SlotElement.ActualWidth < 2d || slot.SlotElement.ActualHeight < 2d)
            {
                continue;
            }

            var localRect = slot.SlotElement
                .TransformToAncestor(this)
                .TransformBounds(new Rect(slot.SlotElement.RenderSize));
            var slotPx = new PixelRect(
                (int)Math.Round(localRect.Left * _currentDpiScale),
                (int)Math.Round(localRect.Top * _currentDpiScale),
                (int)Math.Round(localRect.Right * _currentDpiScale),
                (int)Math.Round(localRect.Bottom * _currentDpiScale));
            if (!slotPx.HasArea)
            {
                continue;
            }

            nint thumbHandle = 0;
            var registered = false;
            try
            {
                if (NativeMethods.DwmRegisterThumbnail(_handle, slot.SourceWindow, out thumbHandle) != 0
                    || thumbHandle == 0)
                {
                    continue;
                }

                if (NativeMethods.DwmQueryThumbnailSourceSize(thumbHandle, out var sourceSize) != 0
                    || !DockPreviewRules.IsUsableThumbnailSourceSize(
                        sourceSize.Width,
                        sourceSize.Height,
                        slot.IsMinimized,
                        _currentDpiScale))
                {
                    continue;
                }

                var fitted = DockPreviewRules.FitThumbnailRect(slotPx, sourceSize.Width, sourceSize.Height);
                var props = new NativeMethods.DwmThumbnailProperties
                {
                    Flags = NativeMethods.DwmTnpRectDestination
                        | NativeMethods.DwmTnpOpacity
                        | NativeMethods.DwmTnpVisible
                        | NativeMethods.DwmTnpSourceClientAreaOnly,
                    Destination = new DockNativeMethods.NativeRect
                    {
                        Left = fitted.Left,
                        Top = fitted.Top,
                        Right = fitted.Right,
                        Bottom = fitted.Bottom
                    },
                    Opacity = 255,
                    Visible = true,
                    SourceClientAreaOnly = false
                };

                if (NativeMethods.DwmUpdateThumbnailProperties(thumbHandle, ref props) != 0)
                {
                    continue;
                }

                if (slot.SlotElement is Panel slotPanel)
                {
                    slotPanel.Children.Remove(slot.FallbackElement);
                }
                else
                {
                    slot.FallbackElement.Visibility = Visibility.Collapsed;
                }
                _thumbnails.Add(new ThumbnailRegistration(thumbHandle, slot.SourceWindow));
                registered = true;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return;
            }
            finally
            {
                if (!registered && thumbHandle != 0)
                {
                    try
                    {
                        NativeMethods.DwmUnregisterThumbnail(thumbHandle);
                    }
                    catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
                    {
                        // DWM unavailable.
                    }
                }
            }
        }
    }

    private void UnregisterThumbnails()
    {
        for (var index = 0; index < _thumbnails.Count; index++)
        {
            var handle = _thumbnails[index].ThumbnailHandle;
            if (handle != 0)
            {
                try
                {
                    NativeMethods.DwmUnregisterThumbnail(handle);
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
                {
                    // Ignore teardown errors when DWM is unavailable.
                }
            }
        }
        _thumbnails.Clear();
    }

    private nint WindowProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == NativeMethods.WmWindowPosChanging && _pendingInitialPlacement is { } initial && lParam != 0)
        {
            var pos = Marshal.PtrToStructure<WindowPos>(lParam);
            pos.X = initial.Left;
            pos.Y = initial.Top;
            pos.Cx = initial.Width;
            pos.Cy = initial.Height;
            pos.Flags &= ~(NativeMethods.SwpNoMove | NativeMethods.SwpNoSize);
            Marshal.StructureToPtr(pos, lParam, fDeleteOld: false);
            return 0;
        }
        if (message == WmMouseActivate)
        {
            handled = true;
            return MaNoActivate;
        }
        if (!_inShowPreview
            && message is DockNativeMethods.WmDpiChanged or DockNativeMethods.WmDisplayChange
            or NativeMethods.WmDwmCompositionChanged)
        {
            _environmentInvalidated();
        }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        internal nint Hwnd;
        internal nint HwndInsertAfter;
        internal int X;
        internal int Y;
        internal int Cx;
        internal int Cy;
        internal uint Flags;
    }

    private static bool IsDwmCompositionEnabled()
    {
        try
        {
            return NativeMethods.DwmIsCompositionEnabled(out var enabled) == 0 && enabled;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static string FormatWindowTitle(TrackedWindow window) =>
        string.IsNullOrWhiteSpace(window.Title) ? "无标题窗口" : window.Title;

    private static PreviewPalette ResolvePalette(bool darkSurface, bool frostedGlass)
    {
        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        if (highContrast)
        {
            return new PreviewPalette(
                HighContrast: true,
                DarkSurface: darkSurface,
                OpaqueColor: SystemColors.MenuColor,
                OpaqueSurface: SystemColors.MenuBrush,
                AcrylicTint: SystemColors.MenuBrush,
                Border: SystemColors.WindowFrameBrush,
                Text: SystemColors.MenuTextBrush,
                MutedText: SystemColors.MenuTextBrush,
                CardFill: SystemColors.ControlBrush,
                CardBorder: SystemColors.WindowFrameBrush,
                CardHoverFill: SystemColors.HighlightBrush,
                CardHoverBorder: SystemColors.HighlightBrush,
                ThumbnailSlotFill: SystemColors.WindowBrush,
                CloseIdleForeground: SystemColors.ControlTextBrush,
                CloseCardHoverForeground: SystemColors.HighlightTextBrush,
                CloseHoverFill: SystemColors.WindowBrush,
                CloseHoverForeground: SystemColors.WindowTextBrush);
        }

        if (darkSurface)
        {
            var opaqueColor = Color.FromRgb(0x1C, 0x28, 0x37);
            var textBrush = FrozenBrush(Color.FromRgb(0xF1, 0xF6, 0xFD));
            return new PreviewPalette(
                HighContrast: false,
                DarkSurface: true,
                OpaqueColor: opaqueColor,
                OpaqueSurface: FrozenBrush(opaqueColor),
                AcrylicTint: FrozenBrush(Color.FromArgb(frostedGlass ? (byte)0xB0 : (byte)0xF0, 0x16, 0x22, 0x30)),
                Border: FrozenBrush(Color.FromArgb(0x78, 0x9B, 0xB8, 0xD6)),
                Text: textBrush,
                MutedText: FrozenBrush(Color.FromRgb(0xB8, 0xCA, 0xDF)),
                CardFill: FrozenBrush(Color.FromArgb(0x46, 0x29, 0x3A, 0x4E)),
                CardBorder: FrozenBrush(Color.FromArgb(0x45, 0xA8, 0xC6, 0xE6)),
                CardHoverFill: FrozenBrush(Color.FromArgb(0x7A, 0x38, 0x52, 0x70)),
                CardHoverBorder: FrozenBrush(Color.FromArgb(0xB8, 0x78, 0xB6, 0xF2)),
                ThumbnailSlotFill: FrozenBrush(Color.FromArgb(0x66, 0x0F, 0x17, 0x22)),
                CloseIdleForeground: textBrush,
                CloseCardHoverForeground: textBrush,
                CloseHoverFill: FrozenBrush(Color.FromRgb(0xE8, 0x11, 0x23)),
                CloseHoverForeground: Brushes.White);
        }

        var lightOpaque = Color.FromRgb(0xF2, 0xF8, 0xFD);
        var lightTextBrush = FrozenBrush(Color.FromRgb(0x1B, 0x30, 0x46));
        return new PreviewPalette(
            HighContrast: false,
            DarkSurface: false,
            OpaqueColor: lightOpaque,
            OpaqueSurface: FrozenBrush(lightOpaque),
            AcrylicTint: FrozenBrush(Color.FromArgb(frostedGlass ? (byte)0x9E : (byte)0xF2, 0xEC, 0xF6, 0xFD)),
            Border: FrozenBrush(Color.FromArgb(0xA6, 0x9E, 0xBE, 0xDC)),
            Text: lightTextBrush,
            MutedText: FrozenBrush(Color.FromRgb(0x4B, 0x67, 0x82)),
            CardFill: FrozenBrush(Color.FromArgb(0x7A, 0xFF, 0xFF, 0xFF)),
            CardBorder: FrozenBrush(Color.FromArgb(0x6E, 0xAD, 0xC8, 0xE2)),
            CardHoverFill: FrozenBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
            CardHoverBorder: FrozenBrush(Color.FromArgb(0xD8, 0x3E, 0x8A, 0xDB)),
            ThumbnailSlotFill: FrozenBrush(Color.FromArgb(0x52, 0xDC, 0xEA, 0xF6)),
            CloseIdleForeground: lightTextBrush,
            CloseCardHoverForeground: lightTextBrush,
            CloseHoverFill: FrozenBrush(Color.FromRgb(0xE8, 0x11, 0x23)),
            CloseHoverForeground: Brushes.White);
    }

    private static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private readonly record struct ThumbnailSlot(
        nint SourceWindow,
        FrameworkElement SlotElement,
        FrameworkElement FallbackElement,
        bool IsMinimized);

    private readonly record struct ThumbnailRegistration(
        nint ThumbnailHandle,
        nint SourceWindow);

    private readonly record struct PreviewPalette(
        bool HighContrast,
        bool DarkSurface,
        Color OpaqueColor,
        Brush OpaqueSurface,
        Brush AcrylicTint,
        Brush Border,
        Brush Text,
        Brush MutedText,
        Brush CardFill,
        Brush CardBorder,
        Brush CardHoverFill,
        Brush CardHoverBorder,
        Brush ThumbnailSlotFill,
        Brush CloseIdleForeground,
        Brush CloseCardHoverForeground,
        Brush CloseHoverFill,
        Brush CloseHoverForeground);
}
