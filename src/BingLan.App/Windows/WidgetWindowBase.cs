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
using BingLan.Core.Services;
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
using SystemColors = System.Windows.SystemColors;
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

public class WidgetWindowBase : Window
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
    internal event Action<WidgetWindowBase, string>? PlacementCommittedDuringRecovery;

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

    public void CopyPlacementTo(WindowPlacement placement)
    {
        if (_suppressPlacementCaptureDepth > 0 || WindowState != WindowState.Normal)
        {
            return;
        }
        if (_displacedFrom is { } spot)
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

    internal static (Brush Brush, Thickness Thickness) ResolveSurfaceBorder(
        WidgetAppearanceState appearance) =>
        ResolveSurfaceBorder(appearance.BackgroundColor, appearance.BackgroundOpacity);

    internal static (Brush Brush, Thickness Thickness) ResolveSurfaceBorder(
        string backgroundColor,
        double backgroundOpacity)
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            return (SystemColors.WindowTextBrush, new Thickness(1));
        }

        if (backgroundOpacity <= WidgetAppearanceRules.MinimumBackgroundOpacity + 0.005d)
        {
            return (Brushes.Transparent, new Thickness(0));
        }

        var isDark = ColorContrastRules.RelativeLuminance(backgroundColor) < 0.25d;
        if (LitRimEnabled && backgroundOpacity >= DesktopStyleRules.MinimumGlassDensity)
        {
            // A bright top edge that fades into a faint ice tint around the rest of the card;
            // drawn inside the border, so neighbouring cards do not glow into each other.
            var tint = isDark ? Color.FromArgb(0x29, 0x8C, 0xD2, 0xFF) : Color.FromArgb(0x38, 0x1E, 0xA9, 0xFF);
            var rim = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(isDark ? Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF) : Colors.White, 0d),
                    new(tint, 0.18d),
                    new(tint, 1d)
                },
                new Point(0, 0),
                new Point(0, 1));
            rim.Freeze();
            return (rim, new Thickness(1));
        }
        var top = (Color)System.Windows.Media.ColorConverter.ConvertFromString(isDark ? "#38FFFFFF" : "#99FFFFFF")!;
        var bottom = (Color)System.Windows.Media.ColorConverter.ConvertFromString(isDark ? "#18FFFFFF" : "#4DFFFFFF")!;
        var brush = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return (brush, new Thickness(1));
    }

    private void RefreshAppearanceBrushes()
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            SetValue(WidgetBorderBrushPropertyKey, SystemColors.WindowTextBrush);
            SetValue(WidgetBorderThicknessPropertyKey, new Thickness(1));
            SetValue(WidgetBackgroundBrushPropertyKey, SystemColors.WindowBrush);
            SetValue(WidgetHeaderBrushPropertyKey, SystemColors.ControlBrush);
            SetValue(WidgetTextBrushPropertyKey, SystemColors.WindowTextBrush);
            SetValue(WidgetSecondaryTextBrushPropertyKey, SystemColors.WindowTextBrush);
            SetValue(WidgetDisabledTextBrushPropertyKey, SystemColors.WindowTextBrush);
            SetValue(WidgetDividerBrushPropertyKey, SystemColors.WindowTextBrush);
            ClearManagedSurfaceOverrides();
            ApplyEffectiveCardShadow(CardShadow.None);
            OnAppearanceRefreshed();
            return;
        }

        var rendered = DesktopStyleRules.ResolveRenderedCard(WidgetAppearance, _currentStyle);
        var (borderBrush, borderThickness) = ResolveSurfaceBorder(
            rendered.BackgroundColor,
            rendered.BackgroundOpacity);
        SetValue(WidgetBorderBrushPropertyKey, borderBrush);
        SetValue(WidgetBorderThicknessPropertyKey, borderThickness);
        SetValue(
            WidgetBackgroundBrushPropertyKey,
            CreateAppearanceBrush(
                rendered.BackgroundColor,
                rendered.BackgroundOpacity));
        SetValue(
            WidgetHeaderBrushPropertyKey,
            CreateAppearanceBrush(
                WidgetAppearance.HeaderColor,
                WidgetAppearance.HeaderOpacity));
        SetValue(
            WidgetTextBrushPropertyKey,
            CreateAppearanceBrush(WidgetAppearance.TextColor, 1d));
        SetValue(
            WidgetSecondaryTextBrushPropertyKey,
            CreateAppearanceBrush(WidgetAppearance.TextColor, rendered.SecondaryTextAlpha));
        SetValue(
            WidgetDisabledTextBrushPropertyKey,
            CreateAppearanceBrush(WidgetAppearance.TextColor, ColorContrastRules.DisabledTextAlpha));
        var isClear = rendered.BackgroundOpacity <= WidgetAppearanceRules.MinimumBackgroundOpacity + 0.005d;
        SetValue(
            WidgetDividerBrushPropertyKey,
            isClear ? Brushes.Transparent : CreateAppearanceBrush(WidgetAppearance.TextColor, 0.14d));
        ApplyRenderedSurfaceOverrides(rendered);
        ApplyEffectiveCardShadow(rendered.EffectiveShadow);
        OnAppearanceRefreshed();
    }

    protected void ApplyRenderedSurfaceOverrides(RenderedCardLook rendered)
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            ClearManagedSurfaceOverrides();
            return;
        }

        var global = DesktopStyleRules.ResolveRenderedCard(_currentStyle);
        RefreshManagedBrushOverride(
            ref _managedItemSurfaceBrush,
            "WidgetItemSurfaceBrush",
            rendered.ItemSurfaceColor,
            global.ItemSurfaceColor);
        RefreshManagedBrushOverride(
            ref _managedNoteBodySurfaceBrush,
            "WidgetNoteBodySurfaceBrush",
            rendered.NoteBodySurfaceColor,
            global.NoteBodySurfaceColor);
        RefreshManagedBrushOverride(
            ref _managedSubtleControlBrush,
            "WidgetSubtleControlBrush",
            rendered.SubtleControlColor,
            global.SubtleControlColor);
        RefreshManagedBrushOverride(
            ref _managedControlBrush,
            "WidgetControlBrush",
            rendered.ControlColor,
            global.ControlColor);
    }

    private void RefreshManagedBrushOverride(
        ref Brush? managedBrush,
        string resourceKey,
        string resolvedColor,
        string globalColor)
    {
        if (Resources.Contains(resourceKey)
            && !ReferenceEquals(Resources[resourceKey], managedBrush))
        {
            return;
        }

        var parsedResolved = (Color)System.Windows.Media.ColorConverter.ConvertFromString(resolvedColor)!;
        var matchesAppResource =
            System.Windows.Application.Current?.TryFindResource(resourceKey) is SolidColorBrush appBrush
            && appBrush.Color == parsedResolved;

        if (string.Equals(resolvedColor, globalColor, StringComparison.OrdinalIgnoreCase)
            && matchesAppResource)
        {
            ClearManagedBrushOverride(ref managedBrush, resourceKey);
            return;
        }

        managedBrush = CreateHexBrush(resolvedColor);
        Resources[resourceKey] = managedBrush;
    }

    private void ClearManagedSurfaceOverrides()
    {
        ClearManagedBrushOverride(ref _managedItemSurfaceBrush, "WidgetItemSurfaceBrush");
        ClearManagedBrushOverride(ref _managedNoteBodySurfaceBrush, "WidgetNoteBodySurfaceBrush");
        ClearManagedBrushOverride(ref _managedSubtleControlBrush, "WidgetSubtleControlBrush");
        ClearManagedBrushOverride(ref _managedControlBrush, "WidgetControlBrush");
    }

    private void ClearManagedBrushOverride(ref Brush? managedBrush, string resourceKey)
    {
        if (managedBrush is not null
            && Resources.Contains(resourceKey)
            && ReferenceEquals(Resources[resourceKey], managedBrush))
        {
            Resources.Remove(resourceKey);
        }
        managedBrush = null;
    }

    private static Brush CreateHexBrush(string value)
    {
        var color = (Color)System.Windows.Media.ColorConverter.ConvertFromString(value)!;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    protected virtual void OnAppearanceRefreshed()
    {
    }

    private void AccessibilityThemeManager_HighContrastChanged(object? sender, EventArgs e)
    {
        RefreshAppearanceBrushes();
        RefreshBackdrop();
    }

    private void RefreshTitleTypography()
    {
        var family = InstalledFontCatalog.Resolve(WidgetAppearance.TitleFontFamily);
        SetValue(WidgetTitleFontFamilyPropertyKey, InstalledFontCatalog.Create(family));
        SetValue(
            WidgetTitleFontWeightPropertyKey,
            WidgetAppearance.TitleFontBold
                ? FontWeights.Bold
                : InstalledFontCatalog.WeightOf(family, FontWeights.Normal));
        SetValue(
            WidgetTitleFontStylePropertyKey,
            WidgetAppearance.TitleFontItalic ? FontStyles.Italic : FontStyles.Normal);
    }

    private static Brush CreateAppearanceBrush(string value, double opacity)
    {
        var color = (Color)System.Windows.Media.ColorConverter.ConvertFromString(value)!;
        color.A = (byte)Math.Round(Math.Clamp(opacity, 0d, 1d) * byte.MaxValue);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>The card's title box, for cards that have a title.</summary>
    protected virtual System.Windows.Controls.TextBox? TitleEditorBox => null;

    /// <summary>Writes the text in the title box to the card's state.</summary>
    protected virtual void CommitTitleEdit()
    {
    }

    /// <summary>
    /// Optional provider returning titles of other cards of the same kind (excluding self)
    /// so committing a rename or blank fallback avoids colliding with sibling cards.
    /// </summary>
    internal Func<IEnumerable<string>>? SameKindOtherTitles { get; set; }

    /// <summary>
    /// Updates an editable card's title from outside (e.g. SettingsWindow), syncing its
    /// title editor and notifying listeners. Returns whether the stored title changed.
    /// </summary>
    public virtual bool ApplyWidgetTitle(string? title, IEnumerable<string>? otherSameKindTitles = null) => false;

    /// <summary>
    /// Makes the title editable in place. The title is otherwise part of the drag area,
    /// so editing starts on a double-click or F2 and ends on Enter, Esc or leaving the box.
    /// </summary>
    public void BeginTitleEdit()
    {
        if (TitleEditorBox is not { } editor || IsTitleEditing)
        {
            return;
        }

        if (!_titleEditorHooked)
        {
            _titleEditorHooked = true;
            editor.LostKeyboardFocus += (_, _) => EndTitleEdit(commit: true);
            editor.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Escape)
                {
                    EndTitleEdit(commit: e.Key == Key.Enter);
                    e.Handled = true;
                }
            };
        }

        _titleBeforeEdit = editor.Text;
        SetValue(IsTitleEditingPropertyKey, true);
        OnTitleEditingChanged(true);
        Activate();
        editor.Focus();
        editor.SelectAll();
    }

    /// <summary>Ends title editing, keeping the typed title or putting the previous one back.</summary>
    public void EndTitleEdit(bool commit)
    {
        if (TitleEditorBox is not { } editor || !IsTitleEditing)
        {
            return;
        }

        SetValue(IsTitleEditingPropertyKey, false);
        if (!commit && _titleBeforeEdit is not null)
        {
            editor.Text = _titleBeforeEdit;
        }
        CommitTitleEdit();
        OnTitleEditingChanged(false);
        if (editor.IsKeyboardFocused)
        {
            Keyboard.ClearFocus();
        }
    }

    /// <summary>Starts title editing when the point is on the title; used for a double-click.</summary>
    internal bool TryBeginTitleEditAt(Point point)
    {
        if (IsTitleEditing ||
            TitleEditorBox is not { IsVisible: true } editor ||
            !new Rect(editor.TranslatePoint(new Point(), this), editor.RenderSize).Contains(point))
        {
            return false;
        }

        BeginTitleEdit();
        return true;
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

    protected void ApplyAppearance(WidgetAppearanceState appearance)
    {
        WidgetAppearance = appearance;
        WidgetAppearance.BackgroundColor = WidgetAppearance.BackgroundColor;
        WidgetAppearance.BackgroundOpacity = WidgetAppearance.BackgroundOpacity;
        WidgetAppearance.HeaderColor = WidgetAppearance.HeaderColor;
        WidgetAppearance.HeaderOpacity = WidgetAppearance.HeaderOpacity;
        WidgetAppearance.TextColor = WidgetAppearance.TextColor;
        WidgetAppearance.TitleFontFamily = InstalledFontCatalog.Resolve(
            WidgetAppearance.TitleFontFamily);
        RefreshAppearanceBrushes();
        RefreshTitleTypography();
    }

    public void SetWidgetBackgroundColor(string value)
    {
        WidgetAppearance.BackgroundColor = value;
        RefreshAppearanceBrushes();
        NotifyAppearanceChanged();
    }

    public void SetWidgetHeaderColor(string value)
    {
        WidgetAppearance.HeaderColor = value;
        RefreshAppearanceBrushes();
        NotifyAppearanceChanged();
    }

    public void SetWidgetBackgroundOpacity(double value)
    {
        WidgetAppearance.BackgroundOpacity = value;
        RefreshAppearanceBrushes();
        NotifyAppearanceChanged();
    }

    public void SetWidgetHeaderOpacity(double value)
    {
        WidgetAppearance.HeaderOpacity = value;
        RefreshAppearanceBrushes();
        NotifyAppearanceChanged();
    }

    public void SetWidgetTextColor(string value)
    {
        WidgetAppearance.TextColor = value;
        RefreshAppearanceBrushes();
        NotifyAppearanceChanged();
    }

    public void SetWidgetTitleFontFamily(string value)
    {
        WidgetAppearance.TitleFontFamily = InstalledFontCatalog.Resolve(value);
        RefreshTitleTypography();
        NotifyAppearanceChanged();
    }

    public void SetWidgetTitleFontBold(bool value)
    {
        WidgetAppearance.TitleFontBold = value;
        RefreshTitleTypography();
        NotifyAppearanceChanged();
    }

    public void SetWidgetTitleFontItalic(bool value)
    {
        WidgetAppearance.TitleFontItalic = value;
        RefreshTitleTypography();
        NotifyAppearanceChanged();
    }

    public void ResetWidgetAppearance()
    {
        WidgetAppearance.BackgroundColor = WidgetAppearanceRules.DefaultBackgroundColor;
        WidgetAppearance.BackgroundOpacity = WidgetAppearanceRules.DefaultBackgroundOpacity;
        WidgetAppearance.HeaderColor = WidgetAppearanceRules.DefaultHeaderColor;
        WidgetAppearance.HeaderOpacity = WidgetAppearanceRules.DefaultHeaderOpacity;
        WidgetAppearance.TextColor = WidgetAppearanceRules.DefaultTextColor;
        WidgetAppearance.TitleFontFamily = InstalledFontCatalog.Resolve(
            WidgetAppearanceRules.DefaultTitleFontFamily);
        WidgetAppearance.TitleFontBold = WidgetAppearanceRules.DefaultTitleFontBold;
        WidgetAppearance.TitleFontItalic = WidgetAppearanceRules.DefaultTitleFontItalic;
        WidgetCornerRadius = WidgetAppearanceRules.DefaultCornerRadius;
        RefreshAppearanceBrushes();
        RefreshTitleTypography();
        NotifyAppearanceChanged();
    }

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

    internal void ApplyReservedEdges(
        Func<BingLan.Core.Dock.PixelRect, BingLan.Core.Dock.PixelRect?> targetFor,
        string? layout = null)
    {
        if (!KeepDragOutOfReservedEdges)
        {
            _displacedFrom = null;
            return;
        }

        // A work area can change without moving the window, so centre again here.
        ApplyHorizontalCentering();
        layout ??= WindowScreenRecovery.CurrentLayout();
        if (_displacedFrom is not null && _displacedLayout != layout)
        {
            // Pixel spots of another arrangement mean nothing here.
            _displacedFrom = null;
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || !IsVisible || WindowState != WindowState.Normal
            || !DockNativeMethods.GetWindowRect(handle, out var native))
        {
            return;
        }

        var current = new BingLan.Core.Dock.PixelRect(native.Left, native.Top, native.Right, native.Bottom);
        var wanted = _displacedFrom ?? current;
        var resolvedTarget = PreferClampHeightAtBottomEdge
            && targetFor.Target is null
            && targetFor.Method == ReservedEdgeTargetMethod
            ? WindowScreenRecovery.ReservedEdgeTargetClampingBottom(
                wanted,
                MinHeight > 0d ? (int)Math.Ceiling(MinHeight * VisualTreeHelper.GetDpi(this).DpiScaleY) : 1,
                IsWidgetLocked)
            : targetFor(wanted);
        if (resolvedTarget is not { } target)
        {
            return;
        }

        if (target != current)
        {
            _isApplyingReservedEdges = true;
            try
            {
                var sizeChanged = target.Width != current.Width || target.Height != current.Height;
                var flags = NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate
                    | (sizeChanged ? 0u : NativeMethods.SwpNoSize);
                NativeMethods.SetWindowPos(
                    handle,
                    0,
                    target.Left,
                    target.Top,
                    sizeChanged ? target.Width : 0,
                    sizeChanged ? target.Height : 0,
                    flags);
            }
            finally
            {
                _isApplyingReservedEdges = false;
            }
        }
        _displacedFrom = target == wanted ? null : wanted;
        _displacedLayout = _displacedFrom is null ? null : layout;
    }

    // Moves arrive while Windows is still positioning the window, so centre afterwards.
    private void QueueHorizontalCentering()
    {
        if (!_keepHorizontallyCentered || _centeringQueued || _drag is not null)
        {
            return;
        }
        _centeringQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _centeringQueued = false;
            ApplyHorizontalCentering();
        });
    }

    private void ApplyHorizontalCentering()
    {
        if (!_keepHorizontallyCentered || _isClosing || _drag is not null
            || _source is null || _source.IsDisposed || WindowState != WindowState.Normal
            || !DockNativeMethods.GetWindowRect(_source.Handle, out var native))
        {
            return;
        }

        var current = new BingLan.Core.Dock.PixelRect(native.Left, native.Top, native.Right, native.Bottom);
        if (!current.HasArea || MonitorAt(MonitorCatalog.GetAll(), current) is not { } monitor)
        {
            return;
        }

        var target = SnapRules.CenterHorizontally(current, monitor.WorkingArea);
        if (target != current)
        {
            NativeMethods.SetWindowPos(_source.Handle, 0, target.Left, target.Top, 0, 0,
                NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        }
    }

    // The monitor under the middle of the bounds, or the primary one.
    private static MonitorSnapshot? MonitorAt(
        IReadOnlyList<MonitorSnapshot> monitors, BingLan.Core.Dock.PixelRect bounds)
    {
        var centerX = (bounds.Left + bounds.Right) / 2;
        var centerY = (bounds.Top + bounds.Bottom) / 2;
        return monitors.FirstOrDefault(candidate =>
                centerX >= candidate.Bounds.Left && centerX < candidate.Bounds.Right
                && centerY >= candidate.Bounds.Top && centerY < candidate.Bounds.Bottom)
            ?? monitors.FirstOrDefault(candidate => candidate.IsPrimary);
    }

    private void EnsureTaskbarSafeBounds(bool preferClampHeight = false, bool keepTopFixedOnBottom = false)
    {
        if (!KeepDragOutOfReservedEdges ||
            _source is null ||
            _source.IsDisposed ||
            _isApplyingTaskbarSafeBounds ||
            WindowState != WindowState.Normal)
        {
            return;
        }

        _isApplyingTaskbarSafeBounds = true;
        try
        {
            if (preferClampHeight || PreferClampHeightAtBottomEdge)
            {
                var minHeightPx = MinHeight > 0d
                    ? (int)Math.Ceiling(MinHeight * VisualTreeHelper.GetDpi(this).DpiScaleY)
                    : 1;
                TaskbarEdgeGuard.EnsureWindowBoundsClampingBottom(
                    _source.Handle,
                    minHeightPx,
                    keepTopFixed: keepTopFixedOnBottom || IsWidgetLocked);
            }
            else
            {
                TaskbarEdgeGuard.EnsureWindowBounds(_source.Handle);
            }
        }
        finally
        {
            _isApplyingTaskbarSafeBounds = false;
        }
    }

    /// <summary>
    /// Keeps the card fully inside the work area after the app itself grew it —
    /// switching a card's view or unfolding a folded card extends the window to the
    /// right and bottom, and a card parked near a screen edge would hang past it.
    /// Only moves the card; unlike <see cref="WindowScreenRecovery.EnsureOnScreen"/>
    /// it does not accept a partly visible card. Callers dispatch this after layout,
    /// when the native rectangle reflects the new size.
    /// </summary>
    internal void EnsureFullyOnScreen()
    {
        if (!IsLoaded ||
            _source is null ||
            _source.IsDisposed ||
            WindowState != WindowState.Normal ||
            !DockNativeMethods.GetWindowRect(_source.Handle, out var native))
        {
            return;
        }

        var current = new BingLan.Core.Dock.PixelRect(native.Left, native.Top, native.Right, native.Bottom);
        if (!current.HasArea)
        {
            return;
        }

        var centerX = (current.Left + current.Right) / 2;
        var centerY = (current.Top + current.Bottom) / 2;
        BingLan.Core.Dock.PixelRect work;
        if (MonitorIdentityResolver.ResolveOverrideForTests is { } overrideResolver)
        {
            var overrideMonitors = overrideResolver();
            if (overrideMonitors.Count == 0)
            {
                return;
            }

            var monitor = overrideMonitors.FirstOrDefault(candidate =>
                    centerX >= candidate.Bounds.Left && centerX < candidate.Bounds.Right
                    && centerY >= candidate.Bounds.Top && centerY < candidate.Bounds.Bottom)
                ?? overrideMonitors.FirstOrDefault(candidate => candidate.IsPrimary)
                ?? overrideMonitors[0];
            work = monitor.WorkingArea;
        }
        else
        {
            var monitors = MonitorCatalog.GetAll();
            if (monitors.Count == 0)
            {
                return;
            }

            var monitor = monitors.FirstOrDefault(candidate =>
                    centerX >= candidate.Bounds.Left && centerX < candidate.Bounds.Right
                    && centerY >= candidate.Bounds.Top && centerY < candidate.Bounds.Bottom)
                ?? monitors.FirstOrDefault(candidate => candidate.IsPrimary)
                ?? monitors[0];
            work = PreferClampHeightAtBottomEdge
                ? TaskbarEdgeGuard.AvoidNativeTaskbar(monitor.WorkingArea, monitor.Bounds)
                : monitor.WorkingArea;
        }
        var minHeightPx = MinHeight > 0d
            ? (int)Math.Ceiling(MinHeight * VisualTreeHelper.GetDpi(this).DpiScaleY)
            : 1;
        var fitted = BingLan.Core.Dock.PlacementResolver.FitExpandedWithinWorkArea(
            current,
            work,
            minHeightPx,
            anchorTop: PreferClampHeightAtBottomEdge,
            isLocked: IsWidgetLocked);
        if (fitted == current)
        {
            return;
        }

        var sizeChanged = fitted.Width != current.Width || fitted.Height != current.Height;
        var flags = NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate
            | (sizeChanged ? 0u : NativeMethods.SwpNoSize);
        NativeMethods.SetWindowPos(
            _source.Handle,
            0,
            fitted.Left,
            fitted.Top,
            sizeChanged ? fitted.Width : 0,
            sizeChanged ? fitted.Height : 0,
            flags);
    }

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

    /// <summary>
    /// Puts the card behind all ordinary windows without activating it. Does nothing
    /// while the card is raised for "show desktop": the bottom of the ordinary band
    /// is behind the raised desktop surface there, so dropping would hide the card
    /// until the next toggle. <see cref="ReturnBelowOrdinaryWindows"/> ends the state.
    /// </summary>
    internal void SendToBack()
    {
        if (_raisedAboveDesktop)
        {
            return;
        }
        SendToBackCore();
    }

    /// <summary>
    /// Ends the raised state and puts the card back below every ordinary window, for
    /// when the shell stops showing the desktop. Also runs for hidden cards, so a
    /// card hidden while raised cannot keep the state and float when re-shown.
    /// </summary>
    internal void ReturnBelowOrdinaryWindows()
    {
        _raisedAboveDesktop = false;
        SendToBackCore();
    }

    internal static void ReturnBelowOrdinaryWindows(IReadOnlyList<WidgetWindowBase> windows)
    {
        if (windows.Count == 0)
        {
            return;
        }

        // Clear the desktop-layer flags before Win32 applies the shared Z-order change.
        foreach (var window in windows)
        {
            window._raisedAboveDesktop = false;
        }

        const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
        var batch = NativeMethods.BeginDeferWindowPos(windows.Count);
        foreach (var window in windows)
        {
            if (batch == 0)
            {
                break;
            }
            if (window.WindowHandle is var handle && handle != 0)
            {
                batch = NativeMethods.DeferWindowPos(batch, handle, DockNativeMethods.HwndBottom, 0, 0, 0, 0, flags);
            }
        }
        if (batch != 0 && NativeMethods.EndDeferWindowPos(batch))
        {
            return;
        }

        foreach (var window in windows)
        {
            window.SendToBackCore();
        }
    }

    private void SendToBackCore()
    {
        if (_source is { IsDisposed: false } source)
        {
            NativeMethods.SetWindowPos(
                source.Handle,
                DockNativeMethods.HwndBottom,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
        }
    }

    /// <summary>The card's window handle; 0 before the window exists or after it closed.</summary>
    internal nint WindowHandle => _source is { IsDisposed: false } source ? source.Handle : 0;

    /// <summary>
    /// Places the card above the wallpaper in the shell desktop's current Z-order band.
    /// </summary>
    internal void RaiseAboveDesktop(nint insertAfter, bool topmost = true, bool keepDesktopOrder = false)
    {
        if (insertAfter == DockNativeMethods.HwndBottom)
        {
            ReturnBelowOrdinaryWindows();
            return;
        }

        _raisedAboveDesktop = true;
        _keepRaisedDesktopOrder = false;
        if (_source is { IsDisposed: false } source)
        {
            if (NativeMethods.IsIconic(source.Handle) || !NativeMethods.IsWindowVisible(source.Handle))
            {
                NativeMethods.ShowWindow(source.Handle, NativeMethods.SwShowNoActivate);
            }

            NativeMethods.PutAboveDesktop(source.Handle, insertAfter, topmost);
        }
        _keepRaisedDesktopOrder = keepDesktopOrder;
    }

    /// <summary>
    /// Starts following the pointer from a press at this screen position, in pixels: the
    /// card moves, or with edges given, those edges follow the pointer and the card resizes.
    /// </summary>
    internal bool BeginDrag(int cursorX, int cursorY, ResizeEdges edges = ResizeEdges.None)
    {
        if (IsWidgetLocked || _source is null || _source.IsDisposed ||
            !DockNativeMethods.GetWindowRect(_source.Handle, out var bounds))
        {
            return false;
        }

        var startBounds = new BingLan.Core.Dock.PixelRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        LastDragStartBounds = startBounds;
        _drag = new DragState(
            cursorX,
            cursorY,
            startBounds,
            edges);
        return true;
    }

    /// <summary>
    /// Moves the card with the pointer, snapped to nearby cards and the work area and kept
    /// off an auto-hidden taskbar edge. Small jitters before the drag starts are ignored.
    /// </summary>
    internal void DragTo(int cursorX, int cursorY)
    {
        if (_drag is not { } drag || _source is null || _source.IsDisposed)
        {
            return;
        }

        var dx = cursorX - drag.CursorX;
        var dy = cursorY - drag.CursorY;
        if (!drag.Moving)
        {
            if (Math.Abs(dx) < DragStartPixels && Math.Abs(dy) < DragStartPixels)
            {
                return;
            }
            drag.Moving = true;
            if (drag.Edges == ResizeEdges.None)
            {
                EnableDragBitmapCache();
                BeginMoveSession();
            }
        }

        if (drag.Edges != ResizeEdges.None)
        {
            ResizeTo(drag, dx, dy);
            return;
        }

        var proposedLeft = drag.Start.Left + dx;
        var proposedTop = drag.Start.Top + dy;
        var width = drag.Start.Width;
        var height = drag.Start.Height;
        if (DockNativeMethods.GetWindowRect(_source.Handle, out var liveBounds)
            && liveBounds.Right > liveBounds.Left
            && liveBounds.Bottom > liveBounds.Top)
        {
            width = liveBounds.Right - liveBounds.Left;
            height = liveBounds.Bottom - liveBounds.Top;
        }

        var proposed = new BingLan.Core.Dock.PixelRect(
            proposedLeft,
            proposedTop,
            proposedLeft + width,
            proposedTop + height);
        var snapped = Snap(proposed);
        var target = new TaskbarEdgeGuard.PixelRect
        {
            Left = snapped.Left,
            Top = snapped.Top,
            Right = snapped.Right,
            Bottom = snapped.Bottom
        };
        DragPointerBounds = new BingLan.Core.Dock.PixelRect(target.Left, target.Top, target.Right, target.Bottom);
        TaskbarEdgeGuard.ConstrainRect(ref target);
        if (KeepDragOutOfReservedEdges && _moveSession is { } moveSession)
        {
            var kept = BingLan.Core.Dock.PlacementResolver.KeepDragOutOfReservedEdges(
                new BingLan.Core.Dock.PixelRect(target.Left, target.Top, target.Right, target.Bottom),
                moveSession.Areas);
            target = new TaskbarEdgeGuard.PixelRect
            {
                Left = kept.Left,
                Top = kept.Top,
                Right = kept.Right,
                Bottom = kept.Bottom
            };
        }
        NativeMethods.SetWindowPos(
            _source.Handle,
            0,
            target.Left,
            target.Top,
            0,
            0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        OnDragMoved(
            new BingLan.Core.Dock.PixelRect(target.Left, target.Top, target.Right, target.Bottom),
            (Keyboard.Modifiers & ModifierKeys.Alt) != 0);
    }

    // Moves the dragged edges with the pointer, never below the card's minimum size; the
    // opposite edges stay where they are.
    private void ResizeTo(DragState drag, int dx, int dy)
    {
        var scale = VisualTreeHelper.GetDpi(this);
        var minimumWidth = (int)Math.Ceiling(MinWidth * scale.DpiScaleX);
        var minimumHeight = (int)Math.Ceiling(MinHeight * scale.DpiScaleY);
        var start = drag.Start;
        var left = start.Left;
        var top = start.Top;
        var right = start.Right;
        var bottom = start.Bottom;
        if (drag.Edges.HasFlag(ResizeEdges.Left) || drag.Edges.HasFlag(ResizeEdges.Right))
        {
            _savedWidthBelowMin = null;
        }
        if (drag.Edges.HasFlag(ResizeEdges.Top) || drag.Edges.HasFlag(ResizeEdges.Bottom))
        {
            _savedHeightBelowMin = null;
        }
        if (drag.Edges.HasFlag(ResizeEdges.Left))
        {
            left = Math.Min(start.Left + dx, right - minimumWidth);
        }
        if (drag.Edges.HasFlag(ResizeEdges.Right))
        {
            right = Math.Max(start.Right + dx, left + minimumWidth);
        }
        if (drag.Edges.HasFlag(ResizeEdges.Top))
        {
            top = Math.Min(start.Top + dy, bottom - minimumHeight);
        }
        if (drag.Edges.HasFlag(ResizeEdges.Bottom))
        {
            bottom = Math.Max(start.Bottom + dy, top + minimumHeight);
            if (!drag.Edges.HasFlag(ResizeEdges.Top))
            {
                var anchor = new TaskbarEdgeGuard.PixelRect
                {
                    Left = start.Left,
                    Top = start.Top,
                    Right = start.Right,
                    Bottom = start.Bottom
                };
                if (TaskbarEdgeGuard.GetBottomResizeLimit(anchor, includeReservedWorkArea: PreferClampHeightAtBottomEdge) is { } bottomLimit
                    && bottom > bottomLimit)
                {
                    bottom = Math.Max(top + minimumHeight, bottomLimit);
                }
            }
        }
        NativeMethods.SetWindowPos(
            _source!.Handle,
            0,
            left,
            top,
            right - left,
            bottom - top,
            NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
    }

    internal void EndDrag(bool committed = false)
    {
        if (_drag is not { } drag)
        {
            return;
        }

        _drag = null;
        Cursor = null;
        var wasMoving = drag.Moving && drag.Edges == ResizeEdges.None;
        var altHeld = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        if (drag.Moving)
        {
            _moveSession = null;
            TaskbarEdgeGuard.EndMove();
            SnapGuideOverlay.HideGuides();
            SnapGridOverlay.HideGrid();
            EnsureTaskbarSafeBounds(
                preferClampHeight: drag.Edges != ResizeEdges.None,
                keepTopFixedOnBottom: drag.Edges.HasFlag(ResizeEdges.Bottom) && !drag.Edges.HasFlag(ResizeEdges.Top));
        }
        if (_placementChangedDuringDrag)
        {
            _placementChangedDuringDrag = false;
            if (IsLoaded)
            {
                WidgetChanged?.Invoke(this);
            }
        }
        if (drag.Moving && drag.Edges != ResizeEdges.None)
        {
            OnResizeEnded();
        }
        OnDragMoveEnded(wasMoving && committed, altHeld);
        if (committed && drag.Moving && drag.StartLayout.Length > 0
            && WindowScreenRecovery.IsLayoutTransitioning() && drag.StartLayout == WindowScreenRecovery.CurrentLayout())
        {
            PlacementCommittedDuringRecovery?.Invoke(this, drag.StartLayout);
        }
        QueueHorizontalCentering();
        ScheduleDragBitmapCacheRelease();
        OnDragEnded();
        DragPointerBounds = null;
    }

    protected virtual void OnResizeEnded()
    {
    }

    // Moving a transparent window under software rendering redraws it on every step; enabling
    // BitmapCache only during active drags preserves drag smoothness while freeing the duplicate
    // offscreen pixel surface once the card comes to rest.
    private void EnableDragBitmapCache()
    {
        _dragCacheReleaseTimer?.Stop();
        if (!IsBodyCacheInUse && Content is UIElement content && content.CacheMode is null)
        {
            content.CacheMode = new System.Windows.Media.BitmapCache { SnapsToDevicePixels = true };
        }
    }

    private void ScheduleDragBitmapCacheRelease()
    {
        if (IsBodyCacheInUse || Content is not UIElement { CacheMode: not null })
        {
            return;
        }

        if (_dragCacheReleaseTimer is null)
        {
            _dragCacheReleaseTimer = new DispatcherTimer(
                DragBitmapCacheReleaseDelay,
                DispatcherPriority.Background,
                (_, _) =>
                {
                    _dragCacheReleaseTimer?.Stop();
                    if (_drag is null && !IsBodyCacheInUse && Content is UIElement content)
                    {
                        content.CacheMode = null;
                    }
                },
                Dispatcher);
        }

        _dragCacheReleaseTimer.Stop();
        _dragCacheReleaseTimer.Start();
    }

    private void ReleaseDragBitmapCacheImmediately()
    {
        _dragCacheReleaseTimer?.Stop();
        _dragCacheReleaseTimer = null;
        if (!IsBodyCacheInUse && Content is UIElement content)
        {
            content.CacheMode = null;
        }
    }

    // Snaps a proposed position to nearby cards and the work area and shows the matching
    // guides, or to the desktop grid while grid alignment is on. Holding Alt moves freely.
    private BingLan.Core.Dock.PixelRect Snap(BingLan.Core.Dock.PixelRect moving)
    {
        _moveSession ??= CreateMoveSession();
        var session = _moveSession;
        var monitor = MonitorAt(session.Monitors, moving);
        if (_keepHorizontallyCentered && monitor is not null)
        {
            moving = SnapRules.CenterHorizontally(moving, monitor.WorkingArea);
        }

        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0)
        {
            SnapGuideOverlay.HideGuides();
            SnapGridOverlay.HideGrid();
            return moving;
        }

        if (monitor is null)
        {
            return moving;
        }

        var scale = monitor.Dpi / 96d;
        if (GridSnapEnabled)
        {
            var cell = (int)Math.Round(DesktopStyleRules.GridCellDip * scale);
            SnapGridOverlay.ShowGrid(monitor, cell);
            var onGrid = SnapRules.SnapToGrid(moving, monitor.WorkingArea.Left, monitor.WorkingArea.Top, cell);
            return _keepHorizontallyCentered
                ? SnapRules.CenterHorizontally(onGrid, monitor.WorkingArea)
                : onGrid;
        }

        var result = SnapRules.Snap(
            moving,
            session.Others,
            monitor.WorkingArea,
            threshold: (int)Math.Round(SnapThresholdDip * scale),
            gap: (int)Math.Round(CardSpacingDip * scale),
            reach: (int)Math.Round(SnapReachDip * scale));
        SnapGuideOverlay.ShowGuides(monitor, result.Guides);
        return result.Bounds;
    }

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
