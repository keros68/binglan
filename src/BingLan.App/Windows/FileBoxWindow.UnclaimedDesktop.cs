using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class FileBoxWindow
{
    public static readonly DependencyProperty IsFramelessVisualProperty = DependencyProperty.Register(
        nameof(IsFramelessVisual),
        typeof(bool),
        typeof(FileBoxWindow),
        new PropertyMetadata(false));

    private const string TemporaryHideHint = "暂时隐藏，有新文件时再出现";
    private DispatcherTimer? _emptyCloseTimer;
    private DispatcherTimer? _unclaimedHighlightTimer;
    private long? _emptyIdleSince;
    private const int UnclaimedHighlightMilliseconds = 3000;
    private long _unclaimedVisibleElapsed;
    private long? _unclaimedVisibleSince;
    private readonly Dictionary<string, long?> _unclaimedHighlights = new(StringComparer.OrdinalIgnoreCase);

    private bool _unclaimedFramelessEnabled;
    private bool _isFramelessChromeRevealed;
    private bool _keyboardNavigationActive;
    private readonly DispatcherTimer _framelessHideTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(600)
    };

    // 纯图标态下只有图标和标题栏位置可点；指针移出图标后窗口收不到任何鼠标消息，
    // WPF 会一直认为指针还停在图标上，悬停底色因此残留。指针还在图标上时定时让
    // WPF 按当前位置重新判断，离开后即恢复。
    private readonly DispatcherTimer _framelessHoverWatch = new()
    {
        Interval = TimeSpan.FromMilliseconds(100)
    };

    /// <summary>The invisible title-bar zone that brings the frame back when the pointer rests on it.</summary>
    private bool IsInUnclaimedTitleStrip(System.Windows.Point point)
    {
        if (point.X < 0d || point.X > ActualWidth)
        {
            return false;
        }

        if (ExpandsUpward && ActualHeight > 0d)
        {
            return point.Y >= Math.Max(0d, ActualHeight - TitleBarHeight) && point.Y <= ActualHeight;
        }

        return point.Y >= 0d && point.Y <= TitleBarHeight;
    }

    internal bool IsFramelessVisual
    {
        get => (bool)GetValue(IsFramelessVisualProperty);
        private set => SetValue(IsFramelessVisualProperty, value);
    }

    internal event Action<FileBoxWindow>? TemporarilyHideRequested;
    internal event Action? StopShowingRequested;
    internal event Action<bool>? FramelessModeToggled;

    internal bool IsWaitingToCloseEmpty => _emptyCloseTimer?.IsEnabled == true;

    private void InitializeUnclaimedFrameless()
    {
        if (IsUnclaimedDesktop && TryFindResource("FileTileContextMenu") is ContextMenu tileMenu)
        {
            var reveal = new MenuItem { Header = "显示未归类边框与工具栏", Tag = "UnclaimedArea" };
            reveal.Click += RevealUnclaimedChrome_Click;
            var frameless = new MenuItem
            {
                Header = "隐藏底纹和边框（仅显示图标）",
                Tag = "UnclaimedFrameless",
                IsCheckable = true
            };
            frameless.Click += ToggleUnclaimedFrameless_Click;
            var hide = new MenuItem { Header = "暂时隐藏未归类", Tag = "UnclaimedArea" };
            hide.Click += TemporarilyHideButton_Click;
            tileMenu.Items.Add(new Separator { Tag = "UnclaimedArea" });
            tileMenu.Items.Add(reveal);
            tileMenu.Items.Add(frameless);
            tileMenu.Items.Add(hide);
        }

        _framelessHideTimer.Tick += (_, _) =>
        {
            _framelessHideTimer.Stop();
            if (_isFramelessChromeRevealed && !IsMouseOver && !IsCursorInsideWindow())
            {
                _isFramelessChromeRevealed = false;
                RefreshFramelessVisualState();
            }
        };
        // 纯图标态下点选只是临时高亮：窗口收不到点在别处的鼠标消息，选中描边不会自己消失，
        // 所以指针离开图标区域就清掉选中（拖拽进行中不清，以免打断拖出）。
        MouseLeave += (_, _) =>
        {
            if (IsUnclaimedDesktop && IsFramelessVisual && !_isTileOrFileDragActive && !IsDraggingOrResizing && !HasOpenContextMenu())
            {
                ClearSelection();
                ClearTileFocus();
            }
        };
        if (IsUnclaimedDesktop)
        {
            // 图标容器生成之后再算一次遮挡，新出现的图标才不会盖在展开的盒子上。
            FileList.ItemContainerGenerator.StatusChanged += (_, _) =>
            {
                if (FileList.ItemContainerGenerator.Status == System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
                {
                    NotifyOverlapLayoutChanged();
                }
            };
        }
        _framelessHoverWatch.Tick += (_, _) =>
        {
            if (!IsFramelessVisual)
            {
                _framelessHoverWatch.Stop();
                return;
            }
            System.Windows.Input.Mouse.Synchronize();
            if (!IsMouseOver)
            {
                _framelessHoverWatch.Stop();
            }
        };
        PreviewMouseMove += (_, e) =>
        {
            if (!IsUnclaimedDesktop || !IsFramelessVisual)
            {
                return;
            }
            if (IsInUnclaimedTitleStrip(e.GetPosition(this)))
            {
                RevealUnclaimedChrome();
            }
            else if (!_framelessHoverWatch.IsEnabled)
            {
                _framelessHoverWatch.Start();
            }
        };
        PreviewKeyDown += (_, _) =>
        {
            if (IsUnclaimedDesktop && !_keyboardNavigationActive)
            {
                _keyboardNavigationActive = true;
                RefreshFramelessVisualState();
            }
        };
        PreviewMouseDown += (_, _) =>
        {
            if (_keyboardNavigationActive)
            {
                _keyboardNavigationActive = false;
                RefreshFramelessVisualState();
            }
        };
        IsKeyboardFocusWithinChanged += (_, _) =>
        {
            if (!IsKeyboardFocusWithin)
            {
                _keyboardNavigationActive = false;
            }
            RefreshFramelessVisualState();
        };
        RefreshFramelessVisualState();
    }

    private void DisposeUnclaimedFrameless()
    {
        _framelessHideTimer.Stop();
        _framelessHoverWatch.Stop();
    }

    internal void SetUnclaimedFramelessEnabled(bool enabled)
    {
        if (_unclaimedFramelessEnabled == enabled)
        {
            RefreshFramelessVisualState();
            return;
        }

        _unclaimedFramelessEnabled = enabled;
        if (!enabled)
        {
            _isFramelessChromeRevealed = false;
            _framelessHideTimer.Stop();
        }
        RefreshFramelessVisualState();
    }

    internal void RevealUnclaimedChrome()
    {
        if (!IsUnclaimedDesktop || !_unclaimedFramelessEnabled)
        {
            return;
        }

        _framelessHideTimer.Stop();
        _isFramelessChromeRevealed = true;
        RefreshFramelessVisualState();
    }

    private void RevealUnclaimedChrome_Click(object sender, RoutedEventArgs e) =>
        RevealUnclaimedChrome();

    private void ToggleUnclaimedFrameless_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem menuItem)
        {
            FramelessModeToggled?.Invoke(menuItem.IsChecked);
        }
    }

    internal void RefreshFramelessVisualState()
    {
        if (BodySurface is null)
        {
            return;
        }

        var interactionActive = _modalDialogDepth > 0
            || _isTileOrFileDragActive
            || _externalDragOver
            || _isMergeHighlightVisible
            || HasOpenChromeContextMenu();

        var framelessIdle = UnclaimedDesktopRules.ShouldUseFramelessIdleVisual(
            IsUnclaimedDesktop,
            _unclaimedFramelessEnabled,
            State.HideWhenIdle,
            IsEdgeDocked,
            State.IsCollapsed,
            AccessibilityThemeManager.IsHighContrastEnabled,
            _isFramelessChromeRevealed,
            interactionActive,
            IsDraggingOrResizing,
            IsWidgetSelected,
            IsKeyboardFocusWithin && _keyboardNavigationActive,
            _isPeekRevealed,
            _isSettingsRevealed);

        if (IsFramelessVisual != framelessIdle)
        {
            IsFramelessVisual = framelessIdle;
            RefreshWallpaper(force: true);
            UnclaimedTitleHitStrip.Visibility = framelessIdle ? Visibility.Visible : Visibility.Collapsed;
            ApplyEffectiveCardShadow(_effectiveCardShadow);
            if (framelessIdle)
            {
                // 回到纯图标态时不留选中描边，桌面上只剩图标本身。
                ClearSelection();
                ClearTileFocus();
            }
        }

        var pointerInside = IsMouseOver || IsCursorInsideWindow();
        var pinnedByState = interactionActive
            || IsDraggingOrResizing
            || IsWidgetSelected
            || (IsKeyboardFocusWithin && _keyboardNavigationActive)
            || _isPeekRevealed
            || _isSettingsRevealed;
        if (_isFramelessChromeRevealed && !pointerInside && !pinnedByState)
        {
            if (!_framelessHideTimer.IsEnabled)
            {
                _framelessHideTimer.Start();
            }
        }
        else
        {
            _framelessHideTimer.Stop();
        }
    }

    private void TemporarilyHideButton_Click(object sender, RoutedEventArgs e) =>
        TemporarilyHideRequested?.Invoke(this);

    // The base constructor builds the menu before State is assigned, so the entries are
    // always added and only shown when the menu opens on the unclaimed view.
    private void AddUnclaimedDesktopMenuItems(ContextMenu menu)
    {
        var frameless = new MenuItem
        {
            Header = "隐藏底纹和边框（仅显示图标）",
            IsCheckable = true
        };
        frameless.Click += (_, _) => FramelessModeToggled?.Invoke(frameless.IsChecked);
        var hide = new MenuItem { Header = "暂时隐藏", ToolTip = TemporaryHideHint };
        hide.Click += (_, _) => TemporarilyHideRequested?.Invoke(this);
        var stopShowing = new MenuItem { Header = "不再显示…" };
        stopShowing.Click += (_, _) =>
        {
            if (RunModalInteraction(() => MessageBox.Show(this,
                "隐藏桌面图标期间，未归类的文件在桌面上看不到。可在设置中重新打开。",
                "未归类文件", MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK))
            {
                StopShowingRequested?.Invoke();
            }
        };
        Control[] entries = [new Separator(), frameless, hide, stopShowing];
        foreach (var entry in entries)
        {
            entry.Visibility = Visibility.Collapsed;
            menu.Items.Add(entry);
        }
        menu.Opened += (_, _) =>
        {
            var visibility = IsUnclaimedDesktop ? Visibility.Visible : Visibility.Collapsed;
            foreach (var entry in entries)
            {
                entry.Visibility = visibility;
            }
            if (IsUnclaimedDesktop)
            {
                frameless.IsChecked = _unclaimedFramelessEnabled;
                frameless.IsEnabled = !IsEdgeDocked && !State.HideWhenIdle;
            }
        };
    }

    /// <summary>
    /// Hides the icons an expanded file box covers, like the other desktop cards, so they never
    /// draw on top of the box. Icons stay while the pointer is on this box or while one is dragged.
    /// </summary>
    internal void ApplyIconOcclusion(IReadOnlyList<BingLan.Core.Dock.PixelRect> occluders)
    {
        if (!IsUnclaimedDesktop)
        {
            return;
        }

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var interacting = IsMouseOver || IsOcclusionInteractionActive || _isTileOrFileDragActive;
        foreach (var tile in _items)
        {
            if (FileList.ItemContainerGenerator.ContainerFromItem(tile) is not FrameworkElement container)
            {
                continue;
            }

            var covered = false;
            if (!interacting && occluders.Count > 0 && container.IsVisible
                && container.ActualWidth > 0 && container.ActualHeight > 0)
            {
                var origin = container.PointToScreen(new System.Windows.Point(0, 0));
                var rect = new BingLan.Core.Dock.PixelRect(
                    (int)origin.X, (int)origin.Y,
                    (int)(origin.X + container.ActualWidth * dpi.DpiScaleX),
                    (int)(origin.Y + container.ActualHeight * dpi.DpiScaleY));
                covered = occluders.Any(occluder =>
                    WidgetOcclusionRules.IsCoveredByExpandedBox(occluder, rect, dpi.DpiScaleX, dpi.DpiScaleY));
            }

            container.Opacity = covered ? 0d : 1d;
            container.IsHitTestVisible = !covered;
        }
    }

    internal void RefreshDesktopReconciledItems(FileBoxState tab)
    {
        if (tab.Id == State.Id)
        {
            ReloadItems();
            PruneSelection();
            RefreshUnclaimedHighlights();
        }
        if (IsGrouped)
        {
            RefreshTabStripItems();
        }
    }

    internal void CloseWhenEmptyAfterInteraction(Action close)
    {
        if (_emptyCloseTimer is not null)
        {
            return;
        }
        // Only sample while this open box is empty. The edge handle also has a
        // native cursor hit area, so checking WPF mouse events alone misses it.
        _emptyCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _emptyCloseTimer.Tick += (_, _) =>
        {
            if (State.Items.Count > 0)
            {
                CancelEmptyClose();
                return;
            }
            if (IsMouseOver || IsCursorInsideWindow() || IsEdgeDockInteractionBusy)
            {
                _emptyIdleSince = null;
                return;
            }

            var now = Environment.TickCount64;
            _emptyIdleSince ??= now;
            if (now - _emptyIdleSince >= 1500)
            {
                CancelEmptyClose();
                close();
            }
        };
        _emptyCloseTimer.Start();
    }

    internal void CancelEmptyClose()
    {
        _emptyCloseTimer?.Stop();
        _emptyCloseTimer = null;
        _emptyIdleSince = null;
    }

    internal IEnumerable<string> PendingUnclaimedHighlightPaths =>
        _unclaimedHighlights.Where(pair => pair.Value is null).Select(pair => pair.Key);

    internal void HighlightNewUnclaimedItems(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            _unclaimedHighlights.TryAdd(path, null);
        }
        if (_unclaimedHighlightTimer is null)
        {
            _unclaimedHighlightTimer = new DispatcherTimer();
            _unclaimedHighlightTimer.Tick += (_, _) => RefreshUnclaimedHighlights();
        }
        RefreshUnclaimedHighlights();
    }

    internal void RefreshUnclaimedHighlights()
    {
        if (!IsUnclaimedDesktop || _unclaimedHighlightTimer is not { } timer)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (_unclaimedVisibleSince is { } visibleSince)
        {
            _unclaimedVisibleElapsed += now - visibleSince;
        }
        var itemsVisible = FileList.IsVisible && !State.IsCollapsed && !_isIdleHiddenVisual
            && (!IsEdgeDocked || IsEdgeDockExpanded);
        _unclaimedVisibleSince = itemsVisible && _unclaimedHighlights.Count > 0 ? now : null;

        var paths = State.Items.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, expiresAt) in _unclaimedHighlights.ToArray())
        {
            if (!paths.Contains(path) || expiresAt <= _unclaimedVisibleElapsed)
            {
                _unclaimedHighlights.Remove(path);
            }
            else if (itemsVisible && expiresAt is null)
            {
                _unclaimedHighlights[path] = _unclaimedVisibleElapsed + UnclaimedHighlightMilliseconds;
            }
        }

        // Pending items keep the edge tab highlighted until the list becomes visible.
        EdgeDockTab.Tag = _unclaimedHighlights.ContainsValue(null) ? "PendingUnclaimedItems" : null;
        foreach (var tile in _items)
        {
            tile.IsNewUnclaimedItem = _unclaimedHighlights.ContainsKey(tile.Path);
        }

        timer.Stop();
        if (_unclaimedHighlights.Count == 0)
        {
            _unclaimedVisibleSince = null;
            _unclaimedVisibleElapsed = 0;
            _unclaimedHighlightTimer = null;
        }
        else if (itemsVisible)
        {
            var nextExpiry = _unclaimedHighlights.Values.Min()!.Value;
            timer.Interval = TimeSpan.FromMilliseconds(nextExpiry - _unclaimedVisibleElapsed);
            timer.Start();
        }
    }
}
