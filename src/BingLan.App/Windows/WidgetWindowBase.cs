using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Models;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using FontStyle = System.Windows.FontStyle;
using MenuItem = System.Windows.Controls.MenuItem;
using Point = System.Windows.Point;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using Separator = System.Windows.Controls.Separator;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace BingLan.App.Windows;

/// <summary>Which edges of a card a resize drag moves.</summary>
[Flags]
public enum ResizeEdges
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8
}

public partial class WidgetWindowBase : Window
{
    /// <summary>The gap snapped cards keep between each other; part of the desktop style.</summary>
    internal static double CardSpacingDip { get; set; } = DesktopStyleRules.DefaultCardSpacing;

    /// <summary>
    /// Whether drags align to the desktop grid instead of to nearby cards; the grid is
    /// drawn while dragging. Off by default.
    /// </summary>
    internal static bool GridSnapEnabled { get; set; }

    /// <summary>Whether card borders draw the lit ice-blue rim (desktop style, off by default).</summary>
    internal static bool LitRimEnabled { get; set; }

    private MoveSession? _moveSession;
    private DragState? _drag;
    // 拖动或缩放进行中只记下位置变过，松手时再通知一次：每步都通知会在界面线程上
    // 反复记录状态、枚举显示器并重排保存，高回报率鼠标下拖动明显不跟手。
    private bool _placementChangedDuringDrag;
    internal BingLan.Core.Dock.PixelRect? LastDragStartBounds { get; private set; }

    private bool _isOccludedByExpandedBox;

    /// <summary>
    /// Whether an expanded file box currently covers this card. The card is hidden for the
    /// session only: placement, visibility state and desktop-layer ownership stay untouched,
    /// and the visual comes back the moment the box no longer covers it.
    /// </summary>
    internal bool IsOccludedByExpandedBox => _isOccludedByExpandedBox;

    /// <summary>The element that carries the whole card; hiding it leaves an empty window.</summary>
    protected virtual FrameworkElement? OcclusionVisual => Content as FrameworkElement;

    /// <summary>Whether an expanded neighbor may temporarily hide this card.</summary>
    internal virtual bool CanBeOccludedByExpandedBox => true;

    /// <summary>A card the user is moving, editing or typing into never disappears under a box.</summary>
    internal bool IsOcclusionInteractionActive =>
        IsDraggingOrResizing || IsKeyboardFocusWithin || IsWidgetSelected;

    internal void SetOccludedByExpandedBox(bool occluded)
    {
        if (_isOccludedByExpandedBox == occluded)
        {
            return;
        }

        _isOccludedByExpandedBox = occluded;
        if (OcclusionVisual is { } visual)
        {
            // Keep Window.IsVisible true and placement untouched; hiding the root visual inside
            // this AllowsTransparency window makes all pixels alpha=0 (click-through, invisible)
            // without altering persisted state, desktop-layer ownership or Alt+Tab.
            visual.Visibility = occluded ? Visibility.Hidden : Visibility.Visible;
            visual.IsHitTestVisible = !occluded;
        }

        OnOcclusionChanged(occluded);
    }

    internal virtual void OnOcclusionChanged(bool occluded)
    {
    }

    internal void ClearLastDragStartBounds() => LastDragStartBounds = null;

    // Where the pointer has the card during a move, before reserved screen edges hold it
    // back; null outside a move and the handlers of its release.
    internal BingLan.Core.Dock.PixelRect? DragPointerBounds { get; private set; }

    private const double SnapThresholdDip = 8d;
    private const double SnapReachDip = 64d;
    private const int DragStartPixels = 3;
    private const double ResizeBandDip = 8d;
    private const double DefaultHeaderCornerRadius = 8d;
    private const double DefaultItemCornerRadius = 8d;
    private static readonly TimeSpan DragBitmapCacheReleaseDelay = TimeSpan.FromMilliseconds(500);
    private static readonly System.Windows.Media.Effects.DropShadowEffect SoftCardShadow =
        CreateFrozenCardShadow(blurRadius: 6d, shadowDepth: 1d, opacity: 0.28d);
    private static readonly System.Windows.Media.Effects.DropShadowEffect StrongCardShadow =
        CreateFrozenCardShadow(blurRadius: 10d, shadowDepth: 2d, opacity: 0.5d);

    private static readonly DependencyPropertyKey SurfaceCornerRadiusPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(SurfaceCornerRadius),
            typeof(CornerRadius),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(
                new CornerRadius(WidgetAppearanceRules.DefaultCornerRadius)));

    public static readonly DependencyProperty SurfaceCornerRadiusProperty =
        SurfaceCornerRadiusPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey HeaderCornerRadiusPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(HeaderCornerRadius),
            typeof(CornerRadius),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(
                new CornerRadius(DefaultHeaderCornerRadius)));

    public static readonly DependencyProperty HeaderCornerRadiusProperty =
        HeaderCornerRadiusPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey ItemCornerRadiusPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(ItemCornerRadius),
            typeof(CornerRadius),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(
                new CornerRadius(DefaultItemCornerRadius)));

    public static readonly DependencyProperty ItemCornerRadiusProperty =
        ItemCornerRadiusPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey WidgetBackgroundBrushPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(WidgetBackgroundBrush),
            typeof(Brush),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(Brushes.Transparent));

    public static readonly DependencyProperty WidgetBackgroundBrushProperty =
        WidgetBackgroundBrushPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey WidgetHeaderBrushPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(WidgetHeaderBrush),
            typeof(Brush),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(Brushes.Transparent));

    public static readonly DependencyProperty WidgetHeaderBrushProperty =
        WidgetHeaderBrushPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey WidgetTextBrushPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(WidgetTextBrush),
            typeof(Brush),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(Brushes.Black));

    public static readonly DependencyProperty WidgetTextBrushProperty =
        WidgetTextBrushPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey WidgetSecondaryTextBrushPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(WidgetSecondaryTextBrush),
            typeof(Brush),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(Brushes.Gray));

    public static readonly DependencyProperty WidgetSecondaryTextBrushProperty =
        WidgetSecondaryTextBrushPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey WidgetDisabledTextBrushPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(WidgetDisabledTextBrush),
            typeof(Brush),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(Brushes.Gray));

    public static readonly DependencyProperty WidgetDisabledTextBrushProperty =
        WidgetDisabledTextBrushPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey WidgetBorderBrushPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(WidgetBorderBrush),
            typeof(Brush),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(Brushes.Transparent));

    public static readonly DependencyProperty WidgetBorderBrushProperty =
        WidgetBorderBrushPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey WidgetBorderThicknessPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(WidgetBorderThickness),
            typeof(Thickness),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(new Thickness(0)));

    public static readonly DependencyProperty WidgetBorderThicknessProperty =
        WidgetBorderThicknessPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey WidgetDividerBrushPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(WidgetDividerBrush),
            typeof(Brush),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(Brushes.Transparent));

    public static readonly DependencyProperty WidgetDividerBrushProperty =
        WidgetDividerBrushPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey WidgetTitleFontFamilyPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(WidgetTitleFontFamily),
            typeof(FontFamily),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(
                new FontFamily(WidgetAppearanceRules.DefaultTitleFontFamily)));

    public static readonly DependencyProperty WidgetTitleFontFamilyProperty =
        WidgetTitleFontFamilyPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey WidgetTitleFontWeightPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(WidgetTitleFontWeight),
            typeof(FontWeight),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(
                WidgetAppearanceRules.DefaultTitleFontBold
                    ? FontWeights.Bold
                    : FontWeights.Normal));

    public static readonly DependencyProperty WidgetTitleFontWeightProperty =
        WidgetTitleFontWeightPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey WidgetTitleFontStylePropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(WidgetTitleFontStyle),
            typeof(FontStyle),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(
                WidgetAppearanceRules.DefaultTitleFontItalic
                    ? FontStyles.Italic
                    : FontStyles.Normal));

    public static readonly DependencyProperty WidgetTitleFontStyleProperty =
        WidgetTitleFontStylePropertyKey.DependencyProperty;

    public static readonly DependencyProperty WidgetCornerRadiusProperty =
        DependencyProperty.Register(
            nameof(WidgetCornerRadius),
            typeof(double),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(
                WidgetAppearanceRules.DefaultCornerRadius,
                OnWidgetCornerRadiusChanged,
                CoerceWidgetCornerRadius));

    private static readonly DependencyPropertyKey IsTitleEditingPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(IsTitleEditing),
            typeof(bool),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty IsTitleEditingProperty =
        IsTitleEditingPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey IsWidgetSelectedPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(IsWidgetSelected),
            typeof(bool),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty IsWidgetSelectedProperty =
        IsWidgetSelectedPropertyKey.DependencyProperty;

    /// <summary>
    /// When true, title-bar tool buttons are invisible and click-through until the
    /// pointer is over the card or the card is selected; they keep their space so the
    /// title does not shift on hover.
    /// </summary>
    public static readonly DependencyProperty HeaderToolsOnHoverProperty =
        DependencyProperty.Register(
            nameof(HeaderToolsOnHover),
            typeof(bool),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(false));

    public bool HeaderToolsOnHover
    {
        get => (bool)GetValue(HeaderToolsOnHoverProperty);
        set => SetValue(HeaderToolsOnHoverProperty, value);
    }

    private HwndSource? _source;
    private DispatcherTimer? _dragCacheReleaseTimer;
    private WindowPlacement? _placement;
    private bool _isUpdatingNativeWindowShape;
    private bool _isApplyingTaskbarSafeBounds;
    private bool _titleEditorHooked;
    private string? _titleBeforeEdit;
    private bool _isClosing;
    private bool _isChangingVisibilityByApp;
    // Where the user put the card before a reserved screen edge (taskbar, dock, another
    // program's docked toolbar) pushed it aside, in pixels. Saved positions keep this
    // spot, and the card returns to it once the edge is free again.
    private BingLan.Core.Dock.PixelRect? _displacedFrom;
    private BingLan.Core.Dock.PixelRect _displacedTo;
    // The arrangement of monitors the spot above belongs to; another arrangement drops it.
    private string? _displacedLayout;
    private bool _isApplyingReservedEdges;
    private bool _isApplyingMinimumFloor;
    private bool _isApplyingPlacement;
    private bool _isRecoveringPlacement;
    private int _suppressPlacementCaptureDepth;
    private bool _keepHorizontallyCentered;
    private bool _centeringQueued;
    private double? _savedWidthBelowMin;
    private double? _savedHeightBelowMin;
    private DesktopStyleState _currentStyle = new();
    private Brush? _managedItemSurfaceBrush;
    private Brush? _managedNoteBodySurfaceBrush;
    private Brush? _managedSubtleControlBrush;
    private Brush? _managedControlBrush;

    protected DesktopStyleState CurrentStyle => _currentStyle;

    public WidgetWindowBase()
    {
        AccessibilityThemeManager.EnsureInitialized();
        AccessibilityThemeManager.HighContrastChanged += AccessibilityThemeManager_HighContrastChanged;
        AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        SourceInitialized += OnSourceInitialized;
        HookFrost();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true && _source is { IsDisposed: false })
            {
                RecoverPlacementOnShow();
                SendToBack();
            }
        };
        LocationChanged += (_, _) =>
        {
            PlacementChanged();
            QueueHorizontalCentering();
        };
        SizeChanged += (_, _) =>
        {
            QueueHorizontalCentering();
            if (!_isApplyingMinimumFloor
                && !_isApplyingTaskbarSafeBounds
                && !_isApplyingReservedEdges
                && !_isUpdatingNativeWindowShape
                && !_isRecoveringPlacement)
            {
                if (_savedWidthBelowMin is not null
                    && double.IsFinite(Width)
                    && (MinWidth <= 0d || Width >= MinWidth + 1d))
                {
                    _savedWidthBelowMin = null;
                }
                if (_savedHeightBelowMin is not null
                    && double.IsFinite(Height)
                    && (MinHeight <= 0d || Height >= MinHeight + 1d))
                {
                    _savedHeightBelowMin = null;
                }
            }
            PlacementChanged();
            RefreshNativeWindowShape();
        };
        DpiChanged += (_, _) =>
        {
            EnsureTaskbarSafeBounds();
            RefreshNativeWindowShape();
        };
        Loaded += (_, _) =>
        {
            EnsureBackdropApplied();
        };
        ContentRendered += (_, _) =>
        {
            EnsureTaskbarSafeBounds();
            EnsureBackdropApplied();
            SendToBack();
        };
        // Cards belong to the desktop: once another window is used they drop behind every
        // ordinary window again instead of staying on top of it.
        Deactivated += (_, _) =>
        {
            if (_drag is null)
            {
                SendToBack();
            }
        };
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            ApplySelection(true);
            Selected?.Invoke(this);
            var point = e.GetPosition(this);
            if (e.ClickCount == 2 && TryBeginTitleEditAt(point))
            {
                e.Handled = true;
                return;
            }
            if (e.ClickCount == 1 && CanStartDragAt(point) && DockNativeMethods.GetCursorPos(out var cursor)
                && BeginDrag(cursor.X, cursor.Y, ResizeEdgesAt(point)))
            {
                CaptureMouse();
                e.Handled = true;
            }
        };
        PreviewMouseMove += (_, e) =>
        {
            if (_drag is not null && e.LeftButton == MouseButtonState.Pressed
                && DockNativeMethods.GetCursorPos(out var cursor))
            {
                DragTo(cursor.X, cursor.Y);
                return;
            }

            // Show a resize cursor over an edge; elsewhere the controls' own cursors apply.
            var point = e.GetPosition(this);
            Cursor = CanStartDragAt(point) ? ResizeCursor(ResizeEdgesAt(point)) : null;
        };
        MouseLeave += (_, _) =>
        {
            if (_drag is null)
            {
                Cursor = null;
            }
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_drag is not null)
            {
                EndDrag(committed: true);
                ReleaseMouseCapture();
                e.Handled = true;
            }
        };
        LostMouseCapture += (_, _) => EndDrag(committed: false);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F2
                && Keyboard.Modifiers == ModifierKeys.None
                && HandleRenameKey())
            {
                e.Handled = true;
            }
        };
        // Moving keyboard focus into a card selects it, like a click, so its settings
        // entry is reachable without a mouse; that selection lasts until focus leaves. A
        // card selected by a click is deselected once the mouse leaves it.
        IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if (e.NewValue is true && !IsWidgetSelected)
            {
                ApplySelection(true);
                Selected?.Invoke(this);
                // Set after the host has deselected the other cards, which resets it.
                _selectedByFocus = true;
            }
            else if (e.NewValue is false && !IsMouseOver)
            {
                ApplySelection(false);
            }
        };
        MouseLeave += (_, _) =>
        {
            if (!_selectedByFocus && _drag is null && !IsTitleEditing)
            {
                ApplySelection(false);
            }
        };
        Closing += (_, e) =>
        {
            e.Cancel = !CanClose;
            if (!e.Cancel)
            {
                _isClosing = true;
            }
        };
        ContextMenu = BuildContextMenu();
    }

    public event Action<WidgetWindowBase>? WidgetChanged;
    public event Action<WidgetWindowBase>? TitleChanged;
    public event Action<WidgetWindowBase>? Selected;
    public event Action? OrganizeDesktopRequested;
    public event Action<WidgetWindowBase>? OpenAppSettingsRequested;
    public event Action<WidgetWindowBase>? DeleteRequested;
    public event Action? ExitRequested;
    /// <summary>卡片菜单里的“新建”：待办、便签或文件收纳盒。</summary>
    public event Action<NewWidgetKind>? NewWidgetRequested;
    /// <summary>卡片菜单里的“框选新建文件收纳盒”。</summary>
    public event Action? MarqueeFileBoxRequested;

    protected void RequestNewWidget(NewWidgetKind kind) => NewWidgetRequested?.Invoke(kind);

    protected void RequestMarqueeFileBox() => MarqueeFileBoxRequested?.Invoke();
    internal event Action<WidgetWindowBase>? ShellRecovered;
    internal event Action<WidgetWindowBase>? DragCompleted;
    internal event Action<WidgetWindowBase, string>? PlacementCommitted;

    public bool IsWidgetLocked { get; private set; }

    /// <summary>
    /// Holds the card in the horizontal middle of its screen's work area, locked or not;
    /// dragging then only moves it up and down, or onto another screen.
    /// </summary>
    internal bool KeepHorizontallyCentered
    {
        get => _keepHorizontallyCentered;
        set
        {
            if (_keepHorizontallyCentered == value)
            {
                return;
            }
            _keepHorizontallyCentered = value;
            ApplyHorizontalCentering();
        }
    }

    public bool IsTitleEditing => (bool)GetValue(IsTitleEditingProperty);

    public bool IsWidgetSelected => (bool)GetValue(IsWidgetSelectedProperty);

    public bool CanClose { get; set; }

    internal bool IsClosingOrClosed => _isClosing;

    public double WidgetCornerRadius
    {
        get => (double)GetValue(WidgetCornerRadiusProperty);
        set => SetValue(WidgetCornerRadiusProperty, value);
    }

    public CornerRadius SurfaceCornerRadius =>
        (CornerRadius)GetValue(SurfaceCornerRadiusProperty);

    public CornerRadius HeaderCornerRadius =>
        (CornerRadius)GetValue(HeaderCornerRadiusProperty);

    public CornerRadius ItemCornerRadius =>
        (CornerRadius)GetValue(ItemCornerRadiusProperty);

    public Brush WidgetBackgroundBrush =>
        (Brush)GetValue(WidgetBackgroundBrushProperty);

    public Brush WidgetHeaderBrush =>
        (Brush)GetValue(WidgetHeaderBrushProperty);

    public Brush WidgetTextBrush =>
        (Brush)GetValue(WidgetTextBrushProperty);

    public Brush WidgetSecondaryTextBrush =>
        (Brush)GetValue(WidgetSecondaryTextBrushProperty);

    public Brush WidgetDisabledTextBrush =>
        (Brush)GetValue(WidgetDisabledTextBrushProperty);

    public Brush WidgetBorderBrush =>
        (Brush)GetValue(WidgetBorderBrushProperty);

    public Thickness WidgetBorderThickness =>
        (Thickness)GetValue(WidgetBorderThicknessProperty);

    public Brush WidgetDividerBrush =>
        (Brush)GetValue(WidgetDividerBrushProperty);

    public FontFamily WidgetTitleFontFamily =>
        (FontFamily)GetValue(WidgetTitleFontFamilyProperty);

    public FontWeight WidgetTitleFontWeight =>
        (FontWeight)GetValue(WidgetTitleFontWeightProperty);

    public FontStyle WidgetTitleFontStyle =>
        (FontStyle)GetValue(WidgetTitleFontStyleProperty);

    public WidgetAppearanceState WidgetAppearance { get; private set; } = new();

    public WidgetBackdropResult BackdropResult { get; private set; } =
        new(WidgetBackdropMode.SolidFallback, "窗口尚未初始化");

    public string? NativeStyleError { get; private set; }

    public string? NativeShapeError { get; private set; }

    public void ApplyPlacement(WindowPlacement placement, bool isLocked)
    {
        // 先拍下目标值。设置 Left/Top 会同步触发宿主的状态捕获，宿主与窗口
        // 共用同一个 placement 对象时，不能让中途捕获覆盖尚未应用的宽高。
        var left = placement.Left;
        var top = placement.Top;
        var width = Math.Max(MinWidth, placement.Width);
        var height = Math.Max(MinHeight, placement.Height);
        _savedWidthBelowMin = MinWidth > 0d && placement.Width < MinWidth ? placement.Width : null;
        _savedHeightBelowMin = MinHeight > 0d && placement.Height < MinHeight ? placement.Height : null;
        _placement = placement;
        _isApplyingPlacement = true;
        try
        {
            Left = left;
            Top = top;
            _isApplyingMinimumFloor = true;
            try
            {
                Width = width;
                Height = height;
            }
            finally
            {
                _isApplyingMinimumFloor = false;
            }
        }
        finally
        {
            _isApplyingPlacement = false;
        }
        IsWidgetLocked = isLocked;
        OnLockChanged(isLocked);
        EnsureTaskbarSafeBounds();
    }

    protected void RefreshMinimumSizeFloor()
    {
        if (_placement is { } placement)
        {
            _savedWidthBelowMin = MinWidth > 0d && placement.Width < MinWidth ? placement.Width : null;
            _savedHeightBelowMin = MinHeight > 0d && placement.Height < MinHeight ? placement.Height : null;
        }
        var floorWidth = MinWidth > 0d ? MinWidth : 0d;
        var floorHeight = MinHeight > 0d ? MinHeight : 0d;
        var currentWidth = double.IsFinite(Width) ? Width : floorWidth;
        var currentHeight = double.IsFinite(Height) ? Height : floorHeight;
        var nextWidth = _placement is { } pw
            ? (_savedWidthBelowMin is not null
                ? floorWidth
                : Math.Max(floorWidth, pw.Width > 0d && pw.Width >= floorWidth && currentWidth > pw.Width ? pw.Width : currentWidth))
            : Math.Max(floorWidth, currentWidth);
        var nextHeight = _placement is { } ph
            ? (_savedHeightBelowMin is not null
                ? floorHeight
                : Math.Max(floorHeight, ph.Height > 0d && ph.Height >= floorHeight && currentHeight > ph.Height ? ph.Height : currentHeight))
            : Math.Max(floorHeight, currentHeight);
        _isApplyingMinimumFloor = true;
        try
        {
            if (double.IsFinite(nextWidth) && Math.Abs(currentWidth - nextWidth) >= 0.5d)
            {
                Width = nextWidth;
            }
            if (double.IsFinite(nextHeight) && Math.Abs(currentHeight - nextHeight) >= 0.5d)
            {
                Height = nextHeight;
            }
        }
        finally
        {
            _isApplyingMinimumFloor = false;
        }
    }

    private bool _selectedByFocus;

    /// <summary>
    /// Updates the placement object tracked for display recovery without moving the window,
    /// used when a grouped file box switches or detaches its original host tab.
    /// </summary>
    protected void RebindPlacementReference(WindowPlacement placement)
    {
        _placement = placement;
    }

    internal event Action<WidgetWindowBase, bool>? SelectionChanged;

    /// <summary>Whether a subclass animation currently owns the root Content's CacheMode.</summary>
    internal virtual bool IsBodyCacheInUse => false;

    public void ApplySelection(bool isSelected)
    {
        var wasSelected = IsWidgetSelected;
        _selectedByFocus = false;
        SetValue(IsWidgetSelectedPropertyKey, isSelected);
        OnSelectionChanged(isSelected);
        if (wasSelected != isSelected)
        {
            SelectionChanged?.Invoke(this, isSelected);
        }
    }

    public void ApplyWidgetLock(bool isLocked)
    {
        if (IsWidgetLocked == isLocked)
        {
            return;
        }
        IsWidgetLocked = isLocked;
        OnLockChanged(isLocked);
        if (IsLoaded)
        {
            NotifyStateChanged();
        }
    }

    internal IDisposable SuppressPlacementCapture()
    {
        _suppressPlacementCaptureDepth++;
        return new PlacementCaptureSuppressionScope(this);
    }

    private sealed class PlacementCaptureSuppressionScope(WidgetWindowBase owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            owner._suppressPlacementCaptureDepth = Math.Max(0, owner._suppressPlacementCaptureDepth - 1);
        }
    }

    internal bool CanCapturePlacement => _suppressPlacementCaptureDepth == 0
        && WindowScreenRecovery.CanCapturePlacement(IsVisible, WindowState);

    public void CopyPlacementTo(WindowPlacement placement)
    {
        if (!CanCapturePlacement)
        {
            return;
        }
        if (_displacedFrom is not null && DisplacedFrom(WindowScreenRecovery.CurrentLayout()) is { } spot)
        {
            // The saved position stays the user's spot; the arrangement still learns it.
            WindowScreenRecovery.RememberLayout(this, placement, spot);
            return;
        }
        BingLan.Core.Dock.PixelRect? bounds = null;
        if ((_savedWidthBelowMin is not null || _savedHeightBelowMin is not null)
            && _source?.Handle is { } handle
            && handle != 0
            && DockNativeMethods.GetWindowRect(handle, out var native))
        {
            var scale = VisualTreeHelper.GetDpi(this);
            var rememberedWidth = _savedWidthBelowMin is { } savedWidth
                ? Math.Max(1, (int)Math.Round(savedWidth * scale.DpiScaleX))
                : native.Right - native.Left;
            var rememberedHeight = _savedHeightBelowMin is { } savedHeight
                ? Math.Max(1, (int)Math.Round(savedHeight * scale.DpiScaleY))
                : native.Bottom - native.Top;
            bounds = new BingLan.Core.Dock.PixelRect(
                native.Left, native.Top, native.Left + rememberedWidth, native.Top + rememberedHeight);
        }
        // A mode change must preserve the DIP fallback as well as the pixel history.
        if (WindowScreenRecovery.RememberLayout(this, placement, bounds))
        {
            placement.Left = Left;
            placement.Top = Top;
            placement.Width = _savedWidthBelowMin ?? Width;
            placement.Height = _savedHeightBelowMin ?? Height;
        }
    }

    /// <summary>
    /// A size in DIPs the card's own layout fixes (a tile card), or null when the card is
    /// freely sized. Restoring a remembered spot then moves the card but keeps this size, since
    /// the spot may have been remembered before the card changed tile.
    /// </summary>
    internal virtual (double Width, double Height)? FixedLayoutSize => null;

    /// <summary>Puts the card back where it last sat on the arrangement of monitors now in use.</summary>
    internal bool RestoreDisplayLayout() =>
        _placement is not null && WindowScreenRecovery.RestoreLayout(this, _placement);

    /// <summary>Whether this card remembers a spot for the arrangement of monitors now in use.</summary>
    internal bool HasDisplayLayoutMemory() =>
        _placement is not null && WindowScreenRecovery.HasCurrentLayout(_placement);

    private nint _backdropAppliedHandle;

    private void EnsureBackdropApplied()
    {
        if (_source is not null && !_source.IsDisposed && _backdropAppliedHandle != _source.Handle)
        {
            RefreshBackdrop();
        }
    }

    public void RefreshBackdrop()
    {
        if (_source is null || _source.IsDisposed)
        {
            return;
        }

        try
        {
            BackdropResult = WidgetBackdropController.Apply(this, _source);
            _backdropAppliedHandle = _source.Handle;
        }
        catch (Exception exception)
        {
            var color = Color.FromArgb(0, 0, 0, 0);
            _source.CompositionTarget.BackgroundColor = color;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            Background = brush;
            BackdropResult = new WidgetBackdropResult(
                WidgetBackdropMode.SolidFallback,
                $"材质异常，已回退纯色：{exception.GetType().Name}");
        }
    }

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        if (!AllowsTransparency)
        {
            throw new InvalidOperationException(
                "可调抗锯齿圆角必须使用 WPF 逐像素透明窗口。");
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        AccessibilityThemeManager.HighContrastChanged -= AccessibilityThemeManager_HighContrastChanged;
        ReleaseDragBitmapCacheImmediately();
        if (_source is not null && !_source.IsDisposed)
        {
            _source.RemoveHook(WindowProc);
        }
        _source = null;
        base.OnClosed(e);
    }

    protected void NotifyStateChanged() => WidgetChanged?.Invoke(this);

    protected void NotifyTitleChanged() => TitleChanged?.Invoke(this);

    private void NotifyAppearanceChanged()
    {
        if (IsLoaded)
        {
            NotifyStateChanged();
        }
    }

    /// <summary>
    /// Whether a press at this point moves the card: the card is unlocked and the point is
    /// on its surface but not on a control, so typing, ticking and buttons keep working.
    /// </summary>
    public bool CanStartDragAt(Point point) =>
        !IsWidgetLocked && IsInsideRoundedSurface(point) && !IsInteractive(point);

    /// <summary>
    /// The edges a press at this point resizes: a band of 8 DIP along each edge, and both
    /// edges at a corner. Elsewhere a press moves the card.
    /// </summary>
    public ResizeEdges ResizeEdgesAt(Point point)
    {
        var edges = ResizeEdges.None;
        if (point.X <= ResizeBandDip)
        {
            edges |= ResizeEdges.Left;
        }
        else if (point.X >= ActualWidth - ResizeBandDip)
        {
            edges |= ResizeEdges.Right;
        }
        if (point.Y <= ResizeBandDip)
        {
            edges |= ResizeEdges.Top;
        }
        else if (point.Y >= ActualHeight - ResizeBandDip)
        {
            edges |= ResizeEdges.Bottom;
        }
        return edges;
    }

    private static System.Windows.Input.Cursor? ResizeCursor(ResizeEdges edges) => edges switch
    {
        ResizeEdges.Left or ResizeEdges.Right => System.Windows.Input.Cursors.SizeWE,
        ResizeEdges.Top or ResizeEdges.Bottom => System.Windows.Input.Cursors.SizeNS,
        ResizeEdges.Left | ResizeEdges.Top or ResizeEdges.Right | ResizeEdges.Bottom =>
            System.Windows.Input.Cursors.SizeNWSE,
        ResizeEdges.Right | ResizeEdges.Top or ResizeEdges.Left | ResizeEdges.Bottom =>
            System.Windows.Input.Cursors.SizeNESW,
        _ => null
    };

    protected void Settings_Click(object sender, RoutedEventArgs e) => RequestAppSettings();

    protected void RequestDesktopOrganization() => OrganizeDesktopRequested?.Invoke();

    protected void RequestAppSettings() => OpenAppSettingsRequested?.Invoke(this);

    internal bool IsDraggingOrResizing => _drag is not null;

    protected virtual void OnLockChanged(bool locked)
    {
    }

    protected virtual void OnTitleEditingChanged(bool isEditing)
    {
    }

    protected virtual void OnDragEnded()
    {
        DragCompleted?.Invoke(this);
    }

    protected virtual void OnSelectionChanged(bool isSelected)
    {
    }

    protected virtual void OnDragMoved(BingLan.Core.Dock.PixelRect bounds, bool altHeld)
    {
    }

    protected virtual void OnDragMoveEnded(bool wasMoving, bool altHeld)
    {
    }

    private static object CoerceWidgetCornerRadius(
        DependencyObject dependencyObject,
        object baseValue) =>
        WidgetAppearanceRules.CoerceCornerRadius((double)baseValue);

    private static void OnWidgetCornerRadiusChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is not WidgetWindowBase window)
        {
            return;
        }

        var radius = (double)args.NewValue;
        window.SetValue(SurfaceCornerRadiusPropertyKey, new CornerRadius(radius));
        window.SetValue(
            HeaderCornerRadiusPropertyKey,
            ScaleInteriorCornerRadius(radius, DefaultHeaderCornerRadius));
        window.SetValue(
            ItemCornerRadiusPropertyKey,
            ScaleInteriorCornerRadius(radius, DefaultItemCornerRadius));
        window.RefreshNativeWindowShape();
        if (window.IsLoaded)
        {
            window.NotifyStateChanged();
        }
    }

    private static CornerRadius ScaleInteriorCornerRadius(
        double outerRadius,
        double defaultInteriorRadius) =>
        new(outerRadius * defaultInteriorRadius /
            WidgetAppearanceRules.DefaultCornerRadius);

    private void PlacementChanged()
    {
        if (_isApplyingReservedEdges || (_isApplyingPlacement && !IsVisible))
        {
            return;
        }
        // WPF can deliver SizeChanged after SetWindowPos has returned.
        if (_displacedFrom is not null && MultiScreenHost.TryReadWindowPixelBounds(this) == _displacedTo)
        {
            return;
        }
        // Any other move or resize, by the user or by the app, becomes the card's spot.
        _displacedFrom = null;
        if (_drag is { Moving: true })
        {
            _placementChangedDuringDrag = true;
            return;
        }
        if (IsLoaded)
        {
            WidgetChanged?.Invoke(this);
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (!AllowsTransparency)
        {
            throw new InvalidOperationException(
                "可调抗锯齿圆角必须使用 WPF 逐像素透明窗口。");
        }

        var handle = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WindowProc);

        try
        {
            ApplyNativeWindowStyles(handle, ShowInTaskbar);
            NativeStyleError = null;
        }
        catch (Win32Exception exception)
        {
            NativeStyleError = exception.Message;
        }

        RefreshNativeWindowShape();
        RefreshBackdrop();
        RecoverPlacementOnShow();
        SendToBack();
    }

    private void RecoverPlacementOnShow()
    {
        if (_isRecoveringPlacement
            || WindowScreenRecovery.IsShowRecoveryDeferred
            || _source is null
            || _source.IsDisposed
            || WindowState != WindowState.Normal)
        {
            return;
        }

        bool moved;
        _isRecoveringPlacement = true;
        try
        {
            moved = WindowScreenRecovery.RecoverOnShow(
                this,
                _placement,
                anchorTop: PreferClampHeightAtBottomEdge,
                isLocked: IsWidgetLocked);
            EnsureTaskbarSafeBounds();
        }
        finally
        {
            _isRecoveringPlacement = false;
        }

        if (moved)
        {
            _displacedFrom = null;
            if (_placement is not null)
            {
                CopyPlacementTo(_placement);
            }
            if (IsLoaded)
            {
                WidgetChanged?.Invoke(this);
            }
        }

        ApplyReservedEdges(WindowScreenRecovery.ReservedEdgeTarget);
    }

    private void RefreshNativeWindowShape()
    {
        if (_source is null || _source.IsDisposed || _isUpdatingNativeWindowShape)
        {
            return;
        }

        _isUpdatingNativeWindowShape = true;
        try
        {
            string? error = null;
            var cornerPreference = NativeMethods.DwmWindowCornerDoNotRound;
            var cornerResult = NativeMethods.DwmSetWindowAttribute(
                _source.Handle,
                NativeMethods.DwmwaWindowCornerPreference,
                ref cornerPreference,
                Marshal.SizeOf<int>());
            if (cornerResult < 0)
            {
                error = $"关闭 DWM 系统圆角失败：0x{cornerResult:X8}";
            }

            var ncRenderingPolicy = NativeMethods.DwmNcRenderingDisabled;
            var ncRenderingResult = NativeMethods.DwmSetWindowAttribute(
                _source.Handle,
                NativeMethods.DwmwaNcRenderingPolicy,
                ref ncRenderingPolicy,
                Marshal.SizeOf<int>());
            if (ncRenderingResult < 0)
            {
                error = error is null
                    ? $"关闭 DWM 非客户区绘制失败：0x{ncRenderingResult:X8}"
                    : $"{error}；关闭 DWM 非客户区绘制失败：0x{ncRenderingResult:X8}";
            }

            UpdateLayeredClip();
            NativeShapeError = error;
        }
        finally
        {
            _isUpdatingNativeWindowShape = false;
        }
    }

    /// <summary>
    /// Applies the desktop-wide card shadow (and near-clear readability shadow when light text
    /// sits on near-clear light glass). Each card is its own window clipped to its rounded
    /// shape, so the shadow gives the text and icons inside the card depth rather than drawing
    /// outside the card edge.
    /// </summary>
    internal void ApplyStyle(DesktopStyleState style)
    {
        _currentStyle = style.Clone();
        RefreshAppearanceBrushes();
    }

    internal static System.Windows.Media.Effects.DropShadowEffect? CreateCardShadowEffect(CardShadow shadow) =>
        shadow switch
        {
            CardShadow.Soft => SoftCardShadow,
            CardShadow.Strong => StrongCardShadow,
            _ => null
        };

    private static System.Windows.Media.Effects.DropShadowEffect CreateFrozenCardShadow(
        double blurRadius,
        double shadowDepth,
        double opacity)
    {
        var effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = blurRadius,
            ShadowDepth = shadowDepth,
            Opacity = opacity,
            Color = Colors.Black
        };
        effect.Freeze();
        return effect;
    }

    protected virtual void ApplyEffectiveCardShadow(CardShadow shadow)
    {
        if (Content is not UIElement content)
        {
            return;
        }

        content.Effect = AccessibilityThemeManager.IsHighContrastEnabled
            ? null
            : CreateCardShadowEffect(shadow);
    }

    protected virtual bool SuppressLayeredClip => false;

    /// <summary>
    /// When true (scrollable cards such as file boxes), hitting the bottom edge of the work area
    /// or taskbar clamps height while keeping <see cref="Window.Top"/> anchored instead of pushing
    /// the card upward.
    /// </summary>
    internal virtual bool PreferClampHeightAtBottomEdge => false;

    /// <summary>
    /// When true, a drag stops at the reserved screen edges (taskbar, dock, top bar) instead of
    /// entering them and being moved back later.
    /// </summary>
    internal virtual bool KeepDragOutOfReservedEdges => true;

    protected void RefreshLayeredClip() => UpdateLayeredClip();

    private void UpdateLayeredClip()
    {
        if (SuppressLayeredClip)
        {
            Clip = null;
            return;
        }

        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var radius = Math.Min(
            WidgetCornerRadius,
            Math.Min(width, height) / 2d);
        Clip = radius <= 0d
            ? null
            : new RectangleGeometry(new Rect(0d, 0d, width, height), radius, radius);
    }

    protected virtual bool AcceptsLegacyFileDrops => true;

    private void ApplyNativeWindowStyles(nint handle, bool showInTaskbar)
    {
        var style = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlStyle).ToInt64();
        style |= NativeMethods.WsThickFrame;
        // Cards are never maximised; without the maximise box Windows does not snap a
        // card to half the screen when it is dropped at a screen edge.
        style &= ~NativeMethods.WsMaximizeBox;
        SetWindowLongChecked(handle, NativeMethods.GwlStyle, style);

        var exStyle = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle).ToInt64();
        exStyle = AcceptsLegacyFileDrops
            ? exStyle | NativeMethods.WsExAcceptFiles
            : exStyle & ~NativeMethods.WsExAcceptFiles;
        if (showInTaskbar)
        {
            exStyle |= NativeMethods.WsExAppWindow;
            exStyle &= ~NativeMethods.WsExToolWindow;
        }
        else
        {
            exStyle |= NativeMethods.WsExToolWindow;
            exStyle &= ~NativeMethods.WsExAppWindow;
        }
        exStyle &= ~(NativeMethods.WsExNoActivate |
                     NativeMethods.WsExTopmost |
                     NativeMethods.WsExTransparent);
        SetWindowLongChecked(handle, NativeMethods.GwlExStyle, exStyle);

        if (!NativeMethods.SetWindowPos(
                handle,
                0,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove |
                NativeMethods.SwpNoSize |
                NativeMethods.SwpNoZOrder |
                NativeMethods.SwpNoActivate |
                NativeMethods.SwpFrameChanged))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private static void SetWindowLongChecked(nint handle, int index, long value)
    {
        Marshal.SetLastPInvokeError(0);
        var previous = NativeMethods.SetWindowLongPtr(handle, index, (nint)value);
        var error = Marshal.GetLastPInvokeError();
        if (previous == 0 && error != 0)
        {
            throw new Win32Exception(error);
        }
    }

    private nint WindowProc(
        nint window,
        int message,
        nint wParam,
        nint lParam,
        ref bool handled)
    {
        if (message == NativeMethods.WmNcCalcSize && wParam != 0)
        {
            handled = true;
            return 0;
        }

        if (message == NativeMethods.WmNcHitTest)
        {
            return HandleHitTest(lParam, ref handled);
        }

        if (message is DockNativeMethods.WmDisplayChange or DockNativeMethods.WmDpiChanged)
        {
            // A drag across monitors also raises WM_DPICHANGED, without changing the desktop.
            WindowScreenRecovery.NotifyLayoutChangedIfNeeded(displayMessage: message == DockNativeMethods.WmDisplayChange);
        }

        if (message == NativeMethods.WmSettingChange && wParam == NativeMethods.SpiSetWorkArea)
        {
            ApplyReservedEdges(BingLan.App.Services.WindowScreenRecovery.ReservedEdgeTarget);
        }

        if (message is NativeMethods.WmDwmCompositionChanged
            or NativeMethods.WmThemeChanged
            or NativeMethods.WmSettingChange)
        {
            EnsureTaskbarSafeBounds();
            RefreshNativeWindowShape();
            RefreshBackdrop();
        }

        if (message == NativeMethods.WmWindowPosChanging)
        {
            KeepOnDesktopLayer(lParam);
        }
        else if (message == NativeMethods.WmWindowPosChanged)
        {
            // Also covers moves WPF does not report, such as a scaling change that keeps the card's DIP position.
            RefreshWallpaper(force: false);
        }

        if (!_isClosing && !_isChangingVisibilityByApp)
        {
            if (message == NativeMethods.WmSize && wParam == NativeMethods.SizeMinimized)
            {
                // The shell's "minimise all" minimised the card; it is desktop furniture
                // and puts itself back.
                RecoverFromShell(minimized: true);
            }
            else if (message == NativeMethods.WmShowWindow && wParam == 0)
            {
                // The shell's "show desktop" hid the card; it shows itself again.
                RecoverFromShell(minimized: false);
            }
            else if (message == NativeMethods.WmWindowPosChanged
                     && (Marshal.PtrToStructure<NativeMethods.WindowPos>(lParam).Flags
                         & NativeMethods.SwpHideWindow) != 0)
            {
                RecoverFromShell(minimized: false);
            }
        }

        return 0;
    }

    /// <summary>
    /// Cards are pinned to the desktop layer: clicking, editing or dragging one keeps
    /// it below every ordinary window instead of lifting it over them. Only "show
    /// desktop" raises it, because the raised desktop surface would cover it otherwise.
    /// </summary>
    private void KeepOnDesktopLayer(nint lParam)
    {
        if (_raisedAboveDesktop && !_keepRaisedDesktopOrder)
        {
            return;
        }

        var position = Marshal.PtrToStructure<NativeMethods.WindowPos>(lParam);
        if ((position.Flags & NativeMethods.SwpNoZOrder) != 0)
        {
            return;
        }
        if (_raisedAboveDesktop)
        {
            position.Flags |= NativeMethods.SwpNoZOrder;
        }
        else if (position.InsertAfter != DockNativeMethods.HwndBottom)
        {
            position.InsertAfter = DockNativeMethods.HwndBottom;
        }
        else
        {
            return;
        }
        Marshal.StructureToPtr(position, lParam, false);
    }

    /// <summary>
    /// Puts the card back after the shell hid or minimised it, for example through
    /// "show desktop" or "minimise all" on a Windows build that does not skip tool
    /// windows. Runs after the current message so the shell's change completes first;
    /// hides the app itself asked for are marked with <see cref="HideFromApp"/> and
    /// never countered. The state is read from the native window because WPF does not
    /// notice a visibility change made by another process.
    /// </summary>
    private void RecoverFromShell(bool minimized)
    {
        Dispatcher.BeginInvoke(
            DispatcherPriority.Send,
            new Action(() =>
            {
                if (_isClosing || _source is not { IsDisposed: false } source)
                {
                    return;
                }
                var handle = source.Handle;
                if (minimized ? !NativeMethods.IsIconic(handle)
                    : NativeMethods.IsWindowVisible(handle))
                {
                    return;
                }

                // SW_SHOWNOACTIVATE shows (and un-minimises) without stealing the
                // foreground; the card then goes back under every ordinary window.
                NativeMethods.ShowWindow(handle, NativeMethods.SwShowNoActivate);
                SendToBack();
                ShellRecovered?.Invoke(this);
            }));
    }

    /// <summary>
    /// Hides the card for the app's own reason — the tray toggle or a component's
    /// visibility setting — so the shell-hide recovery must leave it hidden.
    /// </summary>
    internal void HideFromApp()
    {
        _isChangingVisibilityByApp = true;
        try
        {
            Hide();
        }
        finally
        {
            _isChangingVisibilityByApp = false;
        }
    }

    /// <summary>
    /// Keeps the card clear of reserved screen edges after the work area changes,
    /// measured from where the user put it: a card pushed aside goes back once the
    /// edge is free. <paramref name="targetFor"/> maps that spot to where it may sit now.
    /// </summary>
    private static readonly System.Reflection.MethodInfo ReservedEdgeTargetMethod =
        ((Func<BingLan.Core.Dock.PixelRect, BingLan.Core.Dock.PixelRect?>)WindowScreenRecovery.ReservedEdgeTarget).Method;

    // Nothing but the dragged card moves during a drag, so the monitors, the other cards
    // and the taskbar edges are read once when it starts instead of on every mouse step.
    private void BeginMoveSession()
    {
        _moveSession = CreateMoveSession();
        TaskbarEdgeGuard.BeginMove();
    }

    private MoveSession CreateMoveSession()
    {
        var others = new List<BingLan.Core.Dock.PixelRect>();
        foreach (var other in System.Windows.Application.Current.Windows.OfType<WidgetWindowBase>())
        {
            if (!ReferenceEquals(other, this)
                && other.IsVisible
                && other is not FileBoxWindow { IsOccludedByExpandedBox: true }
                && other._source is { } source
                && DockNativeMethods.GetWindowRect(source.Handle, out var bounds))
            {
                others.Add(new BingLan.Core.Dock.PixelRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
            }
        }
        return new MoveSession(MonitorCatalog.GetAll(), others);
    }

    private sealed record MoveSession(
        IReadOnlyList<MonitorSnapshot> Monitors,
        IReadOnlyList<BingLan.Core.Dock.PixelRect> Others)
    {
        internal IReadOnlyList<(BingLan.Core.Dock.PixelRect Bounds, BingLan.Core.Dock.PixelRect WorkArea)> Areas { get; } =
            Monitors.Select(monitor => (monitor.Bounds, monitor.WorkingArea)).ToArray();
    }

    private sealed class DragState(int cursorX, int cursorY, BingLan.Core.Dock.PixelRect start, ResizeEdges edges)
    {
        internal int CursorX { get; } = cursorX;
        internal int CursorY { get; } = cursorY;
        internal BingLan.Core.Dock.PixelRect Start { get; } = start;
        internal string StartLayout { get; } = WindowScreenRecovery.CurrentLayout();
        internal ResizeEdges Edges { get; } = edges;
        internal bool Moving { get; set; }
    }

    private bool _raisedAboveDesktop;
    // Shell desktop cards keep their relative position while they receive input.
    private bool _keepRaisedDesktopOrder;

    protected virtual bool IsHitTestPointInside(Point point) =>
        !_isOccludedByExpandedBox && IsInsideRoundedSurface(point);

    internal bool IsScreenPointInsideHitArea(int screenX, int screenY)
    {
        if (!IsVisible || _isOccludedByExpandedBox)
        {
            return false;
        }

        try
        {
            return IsHitTestPointInside(PointFromScreen(new Point(screenX, screenY)));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private nint HandleHitTest(nint lParam, ref bool handled)
    {
        handled = true;
        var point = ClientPoint(lParam);
        if (!IsHitTestPointInside(point))
        {
            return NativeMethods.HtTransparent;
        }

        // The card moves itself while dragged (see BeginDrag), so it follows the pointer
        // even when Windows is set to drag only a window outline; no edge resizes.
        return NativeMethods.HtClient;
    }

    private Point ClientPoint(nint lParam)
    {
        var packed = lParam.ToInt64();
        return PointFromScreen(new Point(
            unchecked((short)(packed & 0xFFFF)),
            unchecked((short)((packed >> 16) & 0xFFFF))));
    }

    private bool IsInsideRoundedSurface(Point point)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (point.X < 0d || point.Y < 0d || point.X > width || point.Y > height)
        {
            return false;
        }

        var radius = Math.Min(WidgetCornerRadius, Math.Min(width, height) / 2d);
        if (radius <= 0d ||
            (point.X >= radius && point.X <= width - radius) ||
            (point.Y >= radius && point.Y <= height - radius))
        {
            return true;
        }

        var centerX = point.X < radius ? radius : width - radius;
        var centerY = point.Y < radius ? radius : height - radius;
        var deltaX = point.X - centerX;
        var deltaY = point.Y - centerY;
        return deltaX * deltaX + deltaY * deltaY <= radius * radius;
    }

    protected bool IsInteractive(Point point)
    {
        DependencyObject? current = InputHitTest(point) as DependencyObject;
        while (current is not null)
        {
            if (current is ButtonBase
                or TextBoxBase
                or PasswordBox
                or Selector
                or RangeBase
                or ScrollBar
                or Thumb
                or FrameworkElement { Tag: "Interactive" })
            {
                return true;
            }

            current = current is Visual or Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    internal virtual string? DeleteBlockedReason => null;

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        var appSettings = new MenuItem { Header = "在冰蓝桌面中设置…" };
        appSettings.Click += (_, _) => RequestAppSettings();
        var rename = new MenuItem { Header = "重命名", InputGestureText = "F2" };
        rename.Click += (_, _) => Dispatcher.BeginInvoke(BeginTitleEdit);
        var delete = new MenuItem { Header = "删除此组件" };
        delete.Click += (_, _) => DeleteRequested?.Invoke(this);
        var exit = new MenuItem { Header = "退出冰蓝桌面" };
        exit.Click += (_, _) => ExitRequested?.Invoke();
        // A locked card can no longer be dragged or resized; its content still works.
        var lockPosition = new MenuItem { Header = "锁定位置和大小", IsCheckable = true };
        lockPosition.Click += (_, _) => ApplyWidgetLock(lockPosition.IsChecked);
        var create = new MenuItem { Header = "新建" };
        foreach (var (header, kind) in new[]
                 {
                     ("待办便签", NewWidgetKind.Todo),
                     ("普通便签", NewWidgetKind.Note),
                     ("文件收纳盒", NewWidgetKind.FileBox)
                 })
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => RequestNewWidget(kind);
            create.Items.Add(item);
        }
        var marquee = new MenuItem { Header = "框选新建文件收纳盒…" };
        marquee.Click += (_, _) => RequestMarqueeFileBox();
        create.Items.Add(marquee);
        menu.Opened += (_, _) =>
        {
            lockPosition.IsChecked = IsWidgetLocked;
            rename.Visibility = TitleEditorBox is not null ? Visibility.Visible : Visibility.Collapsed;
            delete.IsEnabled = DeleteBlockedReason is null;
            delete.ToolTip = DeleteBlockedReason;
            ToolTipService.SetShowOnDisabled(delete, true);
        };

        menu.Items.Add(appSettings);
        menu.Items.Add(rename);
        menu.Items.Add(lockPosition);
        menu.Items.Add(create);
        PopulateContextMenu(menu);
        menu.Items.Add(new Separator());
        menu.Items.Add(delete);
        menu.Items.Add(exit);
        return menu;
    }

    /// <summary>Handles the F2 shortcut; subclasses may rename a focused child item before falling back to the card title.</summary>
    protected virtual bool HandleRenameKey()
    {
        if (IsTitleEditing || TitleEditorBox is null)
        {
            return false;
        }

        BeginTitleEdit();
        return true;
    }

    /// <summary>Allows subclasses to append card-specific entries to the shared context menu.</summary>
    protected virtual void PopulateContextMenu(ContextMenu menu)
    {
    }
}
