using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;

namespace BingLan.App.Windows;

public partial class IceBlueDockWindow
{
    private void ApplyItems(IReadOnlyList<DockItem> items)
        => ApplyItemsCore(items, applyState: true);

    private void ApplyItemsCore(IReadOnlyList<DockItem> items, bool applyState)
    {
        using var _ = UiDiagnostics.Measure("Dock 应用行");
        if (_state.ShowRecentWindowsButton)
            (_recentWindows ??= new RecentDockWindows()).Observe(items);
        if (applyState && _appBar?.Monitor is { } monitor)
        {
            // The row is built from the fitted size; the reserved length follows it.
            UpdateEffectiveIconSize(monitor, items);
        }
        var commands = VisibleCommands;
        var edge = CurrentEdge;
        var infoWidgets = InfoWidgetKey;
        var rowSettings = $"{_effectiveIconSize}|{commands}|{_state.ControlCenterOnLeft}|{infoWidgets}|{_dockOverflowing}|{edge}";
        var signature = $"{rowSettings}|{BuildSignature(items)}|{string.Join(",", items.Select(item => $"{(_attention.Wants(item) ? '!' : '-')}{_attention.UnreadCount(item)}"))}";
        if (string.Equals(signature, _lastSignature, StringComparison.Ordinal) && _itemButtons.Count == items.Count)
        {
            // A fresh snapshot may change launch arguments or replace a pin object without changing the row.
            _items = items;
            for (var index = 0; index < items.Count; index++)
            {
                _itemButtons[index].Button.Item = items[index];
            }
            _windowPreview.Refresh();
            return;
        }

        var countChanged = items.Count != _items.Count
            || HasRunningDivider(items) != HasRunningDivider(_items)
            || _renderedCommandButtons != commands
            || _renderedControlCenterOnLeft != _state.ControlCenterOnLeft
            || !string.Equals(_renderedInfoWidgets, infoWidgets, StringComparison.Ordinal);
        _renderedCommandButtons = commands;
        _renderedControlCenterOnLeft = _state.ControlCenterOnLeft;
        _renderedInfoWidgets = infoWidgets;
        _lastSignature = signature;
        _items = items;

        var structureKey = $"{rowSettings}|{BuildStructureKey(items)}";
        if (string.Equals(structureKey, _lastStructureKey, StringComparison.Ordinal)
            && _itemButtons.Count == items.Count)
        {
            for (var index = 0; index < items.Count; index++)
            {
                UpdateItemButton(_itemButtons[index], items[index]);
            }
            if (countChanged && applyState)
            {
                ApplyState();
            }
            _windowPreview.Refresh();
            return;
        }

        _windowPreview.Close();
        ClearDragTargetVisual();
        ClearPinDragIndicator();
        StopMagnification(animateReturn: false);
        _lastStructureKey = structureKey;
        _itemButtons.Clear();
        _magSlots.Clear();
        ResetWidgets();
        ItemPanel.Children.Clear();
        if (commands.Start)
        {
            ItemPanel.Children.Add(BuildStartMenuButton());
        }
        if (commands.Launcher)
        {
            ItemPanel.Children.Add(BuildLauncherButton());
        }
        if (commands.Desktop)
        {
            ItemPanel.Children.Add(BuildShowDesktopButton());
        }
        if (commands.TaskView)
        {
            ItemPanel.Children.Add(BuildTaskViewButton());
        }
        _recentButton = commands.Recent ? BuildRecentWindowsButton() : null;
        if (_recentButton is not null)
        {
            ItemPanel.Children.Add(_recentButton);
        }
        if (commands.QuickSettings)
        {
            ItemPanel.Children.Add(BuildQuickSettingsButton());
        }
        if (commands.ControlCenter && _state.ControlCenterOnLeft)
        {
            ItemPanel.Children.Add(BuildControlCenterButton());
        }
        if (LeadingButtonCount > 0 && items.Count > 0)
        {
            ItemPanel.Children.Add(BuildDivider());
        }
        for (var index = 0; index < items.Count; index++)
        {
            if (index > 0 && !items[index - 1].IsInRunningSection && items[index].IsInRunningSection)
            {
                ItemPanel.Children.Add(BuildDivider());
            }
            var parts = BuildItem(items[index]);
            _itemButtons.Add(parts);
            ItemPanel.Children.Add(parts.Button);
        }
        if (TrailingButtonCount > 0 && items.Count > 0)
        {
            ItemPanel.Children.Add(BuildDivider());
        }
        if (commands.Music)
        {
            ItemPanel.Children.Add(BuildMusicWidget());
        }
        AddInfoWidgets();
        if (commands.Clock)
        {
            ItemPanel.Children.Add(BuildClockWidget());
        }
        if (commands.ControlCenter && !_state.ControlCenterOnLeft)
        {
            ItemPanel.Children.Add(BuildControlCenterButton());
        }

        if (_dockOverflowing)
        {
            // Too many apps even at the minimum icon: the row scrolls, and this menu
            // keeps every app reachable without hunting for the scroll position.
            ItemPanel.Children.Add(BuildOverflowButton());
        }

        if (countChanged && applyState)
        {
            ApplyState();
        }
    }

    private Button BuildOverflowButton()
    {
        var glyph = new TextBlock
        {
            Text = "\uE712",
            FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons"),
            FontSize = Math.Max(10, _effectiveIconSize * 0.5),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "DockRunningDotBrush");
        var button = new Button
        {
            Content = glyph,
            Width = _effectiveIconSize + 16,
            Height = _effectiveIconSize + 16,
            Margin = IsVertical ? new Thickness(0, 4, 0, 4) : new Thickness(4, 0, 4, 0),
            Style = (Style)Resources["DockCommandButtonStyle"],
            ToolTip = IsVertical ? "应用较多，点击查看全部应用；也可用滚轮纵向滚动" : "应用较多，点击查看全部应用；也可用滚轮横向滚动",
            Focusable = true
        };
        ApplyToolTipPlacement(button);
        button.MouseEnter += (_, _) => _windowPreview.HoverNonPreviewAnchor();
        AutomationProperties.SetName(button, "查看全部应用");
        button.Click += (_, _) =>
        {
            var menu = CreateMenu(button, InwardMenuPlacement(CurrentEdge));
            foreach (var item in _items)
            {
                var icon = _visuals.TryGetValue(item.Key, out var visual) ? visual.Visual.Icon : null;
                var captured = item;
                menu.AddItem(
                    DisplayNameOf(item),
                    () => Invoke(captured),
                    icon);
            }
            menu.IsOpen = true;
        };
        return button;
    }

    private Button BuildStartMenuButton()
    {
        var glyph = new Grid { Width = CommandGlyphCanvasSize, Height = CommandGlyphCanvasSize };
        glyph.RowDefinitions.Add(new RowDefinition());
        glyph.RowDefinitions.Add(new RowDefinition());
        glyph.ColumnDefinitions.Add(new ColumnDefinition());
        glyph.ColumnDefinitions.Add(new ColumnDefinition());
        for (var row = 0; row < 2; row++)
        {
            for (var column = 0; column < 2; column++)
            {
                var tile = new Border
                {
                    Margin = new Thickness(1.15),
                    CornerRadius = new CornerRadius(1.25)
                };
                tile.SetResourceReference(Border.BackgroundProperty, "DockRunningDotBrush");
                Grid.SetRow(tile, row);
                Grid.SetColumn(tile, column);
                glyph.Children.Add(tile);
            }
        }

        var button = BuildDockCommandButton(glyph, "打开 Windows 开始菜单", "打开 Windows 开始菜单；右键打开系统快捷菜单");
        AutomationProperties.SetHelpText(button, "单击打开 Windows 开始菜单；右键或按菜单键、Shift+F10 打开系统快捷菜单");
        button.Click += async (_, _) =>
        {
            _windowPreview.Close();
            var result = await ShellSurfaceService.ToggleStartMenuAsync(_appBar?.Monitor?.MonitorHandle ?? 0);
            if (result != ShellSurfaceResult.Opened)
            {
                CommandFailed?.Invoke(WindowActivationRules.FormatStartMenuBlockedMessage(
                    ShellSurfaceNativeMethods.IsTaskbarElevated(),
                    result == ShellSurfaceResult.ElevatedForeground
                        || ShellSurfaceNativeMethods.IsForegroundElevated()));
            }
        };
        button.MouseRightButtonUp += async (_, e) =>
        {
            e.Handled = true;
            await OpenQuickLinkMenuAsync();
        };
        button.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
            {
                e.Handled = true;
                if (!e.IsRepeat) await OpenQuickLinkMenuAsync();
            }
        };
        return button;
    }

    private Button BuildShowDesktopButton()
    {
        var glyph = CreateDockCommandOutline("M4,3.5 H20 A2,2 0 0 1 22,5.5 V15.5 A2,2 0 0 1 20,17.5 H4 A2,2 0 0 1 2,15.5 V5.5 A2,2 0 0 1 4,3.5 Z M12,17.5 V21 M7.5,21 H16.5");
        var button = BuildDockCommandButton(glyph, "显示桌面", "显示桌面；再次点击恢复窗口（快捷键 Win+D）");
        AutomationProperties.SetHelpText(button, "最小化所有窗口显示桌面，再次点击恢复；全屏时可按 Win+D");
        button.Click += async (_, _) =>
        {
            if (!await ShellSurfaceService.ToggleDesktopAsync())
            {
                CommandFailed?.Invoke("无法显示桌面，请按 Win+D。");
                return;
            }
            ShowDesktopTriggered?.Invoke();
        };
        return button;
    }

    private Button BuildLauncherButton()
    {
        var glyph = CreateDockCommandOutline("M4,4 H20 A2,2 0 0 1 22,6 V18 A2,2 0 0 1 20,20 H4 A2,2 0 0 1 2,18 V6 A2,2 0 0 1 4,4 Z M2,9 H22 M6,13 H13 M6,16 H17");
        var button = BuildDockCommandButton(glyph, "打开冰蓝总览卡", "打开冰蓝总览卡");
        button.Click += (_, _) => LauncherRequested?.Invoke();
        return button;
    }

    private Button BuildTaskViewButton()
    {
        var glyph = CreateDockCommandOutline("M5,8 H19 A2,2 0 0 1 21,10 V18 A2,2 0 0 1 19,20 H5 A2,2 0 0 1 3,18 V10 A2,2 0 0 1 5,8 Z M7,4 H17 M8,14 H16");
        var button = BuildDockCommandButton(glyph, "打开任务视图", "任务视图（Win+Tab）");
        AutomationProperties.SetHelpText(button, "选择打开的窗口或切换虚拟桌面");
        button.Click += async (_, _) =>
        {
            if (await ShellSurfaceService.OpenTaskViewAsync() != ShellSurfaceResult.Opened)
            {
                CommandFailed?.Invoke("无法打开任务视图，请按 Win+Tab。");
            }
        };
        return button;
    }

    private Button BuildRecentWindowsButton()
    {
        var glyph = CreateDockCommandOutline("M8,4 H20 A1,1 0 0 1 21,5 V17 A1,1 0 0 1 20,18 H8 A1,1 0 0 1 7,17 V5 A1,1 0 0 1 8,4 Z M7,8 H21 M3,9 V19 A2,2 0 0 0 5,21 H15");
        var button = BuildDockCommandButton(glyph, "最近窗口", "最近窗口");
        button.Click += (_, _) =>
        {
            if (!_windowPreview.Toggle(button))
            {
                CommandFailed?.Invoke("没有可切换的窗口。");
            }
        };
        return button;
    }

    private Button BuildQuickSettingsButton()
    {
        var glyph = CreateDockCommandOutline("M3,6 H21 M8,3 V9 M3,12 H21 M16,9 V15 M3,18 H21 M10,15 V21");
        var button = BuildDockCommandButton(glyph, "打开 Windows 快速设置", "快速设置（Win+A）");
        AutomationProperties.SetHelpText(button, "在 Windows 快速设置中调节音量、网络和蓝牙");
        button.Click += async (_, _) =>
        {
            if (!await ShellSurfaceService.OpenQuickSettingsAsync("ms-settings:"))
            {
                CommandFailed?.Invoke("无法打开快速设置，请打开 Windows 设置。");
            }
        };
        return button;
    }

    private static System.Windows.Shapes.Path CreateDockCommandOutline(string data)
    {
        var frame = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(data),
            Width = CommandGlyphCanvasSize,
            Height = CommandGlyphCanvasSize,
            StrokeThickness = 1.75,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        frame.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "DockRunningDotBrush");
        return frame;
    }

    /// <param name="besideApps">Lines the glyph up with app icons, which sit off centre to leave
    /// room for their running dot. Buttons among the widgets are centred in the Dock like them.</param>
    private Button BuildDockCommandButton(FrameworkElement glyph, string name, string toolTip, bool besideApps = true)
    {
        var size = _effectiveIconSize * 0.72;
        var icon = new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = glyph,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconSlot = new Grid { Width = _effectiveIconSize, Height = _effectiveIconSize };
        iconSlot.Children.Add(icon);
        // Reserve the running-indicator slot on the screen-edge side to align with app icons.
        var edge = CurrentEdge;
        var vertical = DockEdgeRules.IsVertical(edge);
        var content = new StackPanel
        {
            Orientation = vertical ? Orientation.Horizontal : Orientation.Vertical
        };
        if (!besideApps)
        {
            content.Children.Add(iconSlot);
        }
        else if (edge == DockEdge.Left)
        {
            content.Children.Add(new Border { Width = 7, Visibility = Visibility.Hidden });
            content.Children.Add(iconSlot);
        }
        else if (edge == DockEdge.Right)
        {
            content.Children.Add(iconSlot);
            content.Children.Add(new Border { Width = 7, Visibility = Visibility.Hidden });
        }
        else
        {
            content.Children.Add(iconSlot);
            content.Children.Add(new Border { Height = 7, Visibility = Visibility.Hidden });
        }
        var button = new Button
        {
            Content = content,
            Width = _effectiveIconSize + 16,
            Height = _effectiveIconSize + 16,
            Margin = vertical ? new Thickness(0, 4, 0, 4) : new Thickness(4, 0, 4, 0),
            Style = (Style)Resources["DockCommandButtonStyle"],
            ToolTip = toolTip,
            Focusable = true
        };
        ApplyToolTipPlacement(button);
        button.MouseEnter += (_, _) => _windowPreview.HoverNonPreviewAnchor();
        AutomationProperties.SetName(button, name);
        return button;
    }

    private async Task OpenQuickLinkMenuAsync()
    {
        CancelQuickLinkWatch();
        var beforePopups = ShellSurfaceNativeMethods.SnapshotVisibleExplorerTaskbarPopups();
        switch (await ShellSurfaceService.OpenQuickLinkMenuAsync())
        {
            case ShellSurfaceResult.ElevatedForeground:
                CommandFailed?.Invoke("当前前台是管理员程序，Windows 不允许向它发送快捷键。请先切换到其他窗口再试。");
                break;
            case ShellSurfaceResult.Failed:
                CommandFailed?.Invoke("无法打开 Windows 系统快捷菜单，请稍后重试。");
                break;
            case ShellSurfaceResult.Opened:
                await WatchQuickLinkPopupAsync(beforePopups);
                break;
        }
    }

    private void CancelQuickLinkWatch()
    {
        var previous = Interlocked.Exchange(ref _quickLinkWatchCts, null);
        if (previous is null)
        {
            return;
        }

        try
        {
            previous.Cancel();
        }
        finally
        {
            previous.Dispose();
        }
    }

    /// <summary>
    /// The Win+X flyout is an Explorer XAML popup that does not always take the foreground
    /// or enter the topmost band, so the topmost dock can paint over its lower edge. Capture
    /// the specific opened popup and keep only that handle above the dock until it closes.
    /// </summary>
    private async Task WatchQuickLinkPopupAsync(IReadOnlySet<nint> beforePopups)
    {
        var cts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _quickLinkWatchCts, cts);
        if (previous is not null)
        {
            try { previous.Cancel(); } finally { previous.Dispose(); }
        }

        var token = cts.Token;
        nint trackedPopup = 0;
        uint trackedThreadId = 0;
        uint trackedProcessId = 0;
        string? trackedClassName = null;
        var promotedFromNonTopmost = false;
        try
        {
            for (var waitAttempt = 0; waitAttempt < 12 && !_closing && !token.IsCancellationRequested; waitAttempt++)
            {
                await Task.Delay(120, token);
                if (_closing || token.IsCancellationRequested)
                {
                    return;
                }

                if (ShellSurfaceNativeMethods.TryGetVisibleExplorerTaskbarPopup(out var found, beforePopups))
                {
                    trackedPopup = found;
                    break;
                }
            }

            if (trackedPopup == 0)
            {
                return;
            }

            if (!ShellSurfaceNativeMethods.TryCapturePopupIdentity(
                    trackedPopup,
                    out trackedThreadId,
                    out trackedProcessId,
                    out var capturedClassName))
            {
                trackedPopup = 0;
                return;
            }
            trackedClassName = capturedClassName;

            promotedFromNonTopmost = !ShellSurfaceNativeMethods.IsTopmost(trackedPopup);
            while (!_closing && !token.IsCancellationRequested)
            {
                if (!ShellSurfaceNativeMethods.IsSameVisibleExplorerTaskbarPopup(
                        trackedPopup,
                        trackedThreadId,
                        trackedProcessId,
                        trackedClassName))
                {
                    break;
                }

                ShellSurfaceNativeMethods.RaiseAboveTopmost(trackedPopup);
                await Task.Delay(150, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (promotedFromNonTopmost && trackedPopup != 0 && trackedClassName is not null)
            {
                ShellSurfaceNativeMethods.RestoreNoTopmost(
                    trackedPopup,
                    trackedThreadId,
                    trackedProcessId,
                    trackedClassName);
            }
            if (Interlocked.CompareExchange(ref _quickLinkWatchCts, null, cts) == cts)
            {
                cts.Dispose();
            }
        }
    }

    private string DisplayNameOf(DockItem item) =>
        item.IsPinned
            ? item.DisplayName
            : _visuals.TryGetValue(item.Key, out var visual) && visual.Visual.DisplayName is { } name
                ? name
                : item.DisplayName;

    private Border BuildDivider()
    {
        if (IsVertical)
        {
            var horizontalDivider = new Border
            {
                Width = _effectiveIconSize * 0.8,
                Height = 1,
                Margin = new Thickness(0, 6, 0, 6),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            };
            horizontalDivider.SetResourceReference(Border.BackgroundProperty, "DockDividerBrush");
            return horizontalDivider;
        }

        var divider = new Border
        {
            Width = 1,
            Height = _effectiveIconSize * 0.8,
            Margin = new Thickness(6, 0, 6, 0),
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };
        divider.SetResourceReference(Border.BackgroundProperty, "DockDividerBrush");
        return divider;
    }

    internal sealed class DockItemButton : Button
    {
        internal DockItem? Item { get; set; }
    }

    private sealed record DockButtonParts(
        DockItemButton Button,
        Image Icon,
        Grid IconHost,
        Border Dot,
        ScaleTransform IconScale)
    {
        public (bool WantsAttention, int Unread) Badge { get; set; }
    }

    private DockButtonParts BuildItem(DockItem item)
    {
        var edge = CurrentEdge;
        var vertical = DockEdgeRules.IsVertical(edge);
        var (originX, originY) = DockEdgeRules.MagnificationOrigin(edge);
        var content = new StackPanel
        {
            Orientation = vertical ? Orientation.Horizontal : Orientation.Vertical
        };
        var icon = new Image
        {
            Width = _effectiveIconSize,
            Height = _effectiveIconSize,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        // The attention bounce moves icon and marks together, apart from the hover zoom.
        var iconHost = new Grid { RenderTransform = new TranslateTransform() };
        iconHost.Children.Add(icon);
        // The attention dot and unread pill live on their own layer that shares the icon's
        // zoom transform, so they follow the icon without changing how the icon itself scales.
        var badgeLayer = new Grid
        {
            Width = _effectiveIconSize,
            Height = _effectiveIconSize,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(originX, originY)
        };
        iconHost.Children.Add(badgeLayer);
        // Running indicator sits on the screen-facing side of the icon (bottom / left / right).
        var dot = new Border
        {
            Width = 4,
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Margin = edge switch
            {
                DockEdge.Left => new Thickness(0, 0, 3, 0),
                DockEdge.Right => new Thickness(3, 0, 0, 0),
                _ => new Thickness(0, 3, 0, 0)
            },
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        dot.SetResourceReference(Border.BackgroundProperty, "DockRunningDotBrush");
        if (edge == DockEdge.Left)
        {
            content.Children.Add(dot);
            content.Children.Add(iconHost);
        }
        else
        {
            content.Children.Add(iconHost);
            content.Children.Add(dot);
        }

        var button = new DockItemButton
        {
            Content = content,
            Width = _effectiveIconSize + 16,
            Height = _effectiveIconSize + 16,
            Margin = vertical ? new Thickness(0, 4, 0, 4) : new Thickness(4, 0, 4, 0),
            Style = (Style)Resources["DockItemButtonStyle"],
            AllowDrop = true
        };
        ApplyToolTipPlacement(button);

        button.MouseEnter += (_, _) => _windowPreview.Hover(button);
        button.Click += (_, _) =>
        {
            _windowPreview.Close();
            if (button.Item is not DockItem current) return;
            var currentName = DisplayNameOf(current);
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                LaunchNewInstance(current, currentName);
            }
            else if (!TryOpenFolderStack(current, button))
            {
                InvokeFromButton(current, button);
            }
        };
        button.MouseUp += (_, eventArgs) =>
        {
            if (eventArgs.ChangedButton == MouseButton.Middle && button.Item is DockItem current)
            {
                eventArgs.Handled = true;
                LaunchNewInstance(current, DisplayNameOf(current));
            }
        };
        var iconScale = AddHoverZoom(button, icon);
        badgeLayer.RenderTransform = icon.RenderTransform;
        button.ContextMenuOpening += (_, eventArgs) => eventArgs.Handled = true;
        button.MouseRightButtonUp += (_, eventArgs) =>
        {
            eventArgs.Handled = true;
            Dispatcher.BeginInvoke(
                () =>
                {
                    if (!_closing && IsVisible && button.Item is DockItem current && ItemPanel.Children.Contains(button))
                    {
                        OpenItemMenu(current, DisplayNameOf(current), button);
                    }
                },
                DispatcherPriority.Input);
        };
        button.PreviewKeyDown += (_, eventArgs) =>
        {
            if ((eventArgs.Key == Key.Apps || (eventArgs.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
                && button.Item is DockItem current)
            {
                eventArgs.Handled = true;
                if (!eventArgs.IsRepeat)
                {
                    OpenItemMenu(current, DisplayNameOf(current), button);
                }
            }
        };
        button.PreviewMouseLeftButtonDown += (_, eventArgs) =>
        {
            _windowPreview.Close();
            if (button.Item is not DockItem current) return;
            // Pinned apps are dragged to reorder; running apps are dragged in to pin them.
            var start = eventArgs.GetPosition(this);
            _pressDrag.Press(button, current, start.X, start.Y);
        };
        button.PreviewMouseLeftButtonUp += (_, _) => _pressDrag.Reset();
        button.LostMouseCapture += (_, _) => _pressDrag.Reset();
        button.PreviewMouseMove += OnItemMouseMove;

        var parts = new DockButtonParts(button, icon, iconHost, dot, iconScale);
        button.DragOver += (_, eventArgs) => OnItemDragOver(parts, eventArgs);
        button.Drop += (_, eventArgs) =>
        {
            if (parts.Button.Item is DockItem current)
            {
                OnItemDrop(parts, current, eventArgs);
            }
        };
        UpdateItemButton(parts, item);
        return parts;
    }

    // Hops the icons of apps that are asking for attention. A hidden dock cannot show them,
    // so its handle pulses instead.
    private void BounceFlashedItems()
    {
        if (!_bounceRequested)
        {
            return;
        }

        _bounceRequested = false;
        var count = DockBounceRules.BounceCount(
            _state.BounceOnAttention,
            Motion,
            SystemParameters.ClientAreaAnimation);
        if (count == 0 || _closing || _trueFullScreenForeground || _suppressedBySystemMenu)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var bounced = false;
        foreach (var parts in _itemButtons)
        {
            if (parts.Button.Item is not DockItem item
                || !_attention.Wants(item))
            {
                continue;
            }

            DateTimeOffset? last = _lastBounce.TryGetValue(item.Key, out var previous) ? previous : null;
            if (!DockBounceRules.IntervalElapsed(last, now))
            {
                continue;
            }

            _lastBounce[item.Key] = now;
            bounced = true;
            StartBounce(parts, count);
        }

        if (bounced && UsesSmartHide && !_autoHide.IsShown && _handleAllowed)
        {
            _handleWindow?.PulseAttention(count);
        }
    }

    private void StartBounce(DockButtonParts parts, int count)
    {
        if (parts.IconHost.RenderTransform is not TranslateTransform translate)
        {
            return;
        }

        var edge = CurrentEdge;
        var amplitude = DockBounceRules.AmplitudeDip(_effectiveIconSize, Motion);
        // Away from the screen edge the dock sits on.
        var (property, peak) = edge switch
        {
            DockEdge.Left => (TranslateTransform.XProperty, amplitude),
            DockEdge.Right => (TranslateTransform.XProperty, -amplitude),
            _ => (TranslateTransform.YProperty, -amplitude)
        };
        var hop = new DoubleAnimationUsingKeyFrames();
        var time = TimeSpan.Zero;
        for (var index = 0; index < count; index++)
        {
            time += DockBounceRules.RiseDuration;
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(peak, KeyTime.FromTimeSpan(time))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
            time += DockBounceRules.FallDuration;
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(0d, KeyTime.FromTimeSpan(time))
            {
                EasingFunction = new BounceEase { Bounces = 1, Bounciness = 3, EasingMode = EasingMode.EaseOut }
            });
        }
        hop.Duration = new Duration(time);
        // Back to rest when it ends, with nothing held by the animation.
        hop.FillBehavior = FillBehavior.Stop;
        translate.BeginAnimation(property, hop);
    }

    private void UpdateItemButton(DockButtonParts parts, DockItem item)
    {
        var previous = parts.Button.Item;
        parts.Button.Item = item;
        parts.Icon.Source = _visuals.TryGetValue(item.Key, out var visual) ? visual.Visual.Icon : null;

        var wantsAttention = _attention.Wants(item);
        var unread = wantsAttention ? Math.Min(100, _attention.UnreadCount(item)) : 0;
        var attentionChanged = parts.Badge.WantsAttention != wantsAttention;
        if (parts.Badge != (wantsAttention, unread))
        {
            UpdateAttentionBadge((Grid)parts.IconHost.Children[1], wantsAttention, unread);
            parts.Badge = (wantsAttention, unread);
        }

        if (previous?.HasMultipleWindows != item.HasMultipleWindows)
        {
            if (IsVertical)
            {
                parts.Dot.Width = 4;
                parts.Dot.Height = item.HasMultipleWindows ? 10 : 4;
            }
            else
            {
                parts.Dot.Width = item.HasMultipleWindows ? 10 : 4;
                parts.Dot.Height = 4;
            }
        }
        var runningChanged = previous?.IsRunning != item.IsRunning;
        if (runningChanged)
        {
            parts.Dot.Visibility = item.IsRunning ? Visibility.Visible : Visibility.Hidden;
        }
        var isActive = item.IsActive;
        var activeChanged = previous?.IsActive != isActive;
        if (previous is null || runningChanged || attentionChanged || (!wantsAttention && activeChanged))
        {
            if (wantsAttention)
            {
                parts.Dot.Background = AttentionBrush;
            }
            else
            {
                parts.Dot.SetResourceReference(
                    Border.BackgroundProperty,
                    isActive ? "DockActiveDotBrush" : "DockRunningDotBrush");
            }
        }

        var name = DisplayNameOf(item);
        var nameChanged = !string.Equals(AutomationProperties.GetName(parts.Button), name, StringComparison.Ordinal);
        if (nameChanged || !HaveSameWindowTitles(previous?.Group, item.Group))
        {
            parts.Button.ToolTip = BuildToolTip(item, name);
        }
        if (nameChanged)
        {
            AutomationProperties.SetName(parts.Button, name);
        }
        if (attentionChanged || activeChanged || runningChanged || previous?.WindowCount != item.WindowCount)
        {
            AutomationProperties.SetHelpText(parts.Button, wantsAttention ? "有新提醒" : item.State switch
            {
                DockItemState.Active => "当前窗口",
                DockItemState.Running => item.HasMultipleWindows ? $"{item.WindowCount} 个窗口" : "正在运行",
                _ => "已固定，未运行"
            });
        }
    }

    private void UpdateAttentionBadge(Grid badgeLayer, bool wantsAttention, int unread)
    {
        badgeLayer.Children.Clear();
        if (wantsAttention && unread > 0)
        {
            // A count the app published becomes a red pill; like macOS, "99+" past the cap.
            var pill = new Border
            {
                MinWidth = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4, 0, 4, 0),
                Margin = new Thickness(0, -4, -4, 0),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                VerticalAlignment = System.Windows.VerticalAlignment.Top,
                Background = UnreadPillBrush,
                BorderBrush = System.Windows.Media.Brushes.White,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = UnreadBadgeRules.BadgeText(unread),
                    Foreground = System.Windows.Media.Brushes.White,
                    FontSize = Math.Max(9, _effectiveIconSize * 0.28),
                    FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                    FontWeight = System.Windows.FontWeights.SemiBold,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            badgeLayer.Children.Add(pill);
        }
        else if (wantsAttention)
        {
            badgeLayer.Children.Add(new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, -2, -2, 0),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                VerticalAlignment = System.Windows.VerticalAlignment.Top,
                Background = AttentionBrush,
                BorderBrush = System.Windows.Media.Brushes.White,
                BorderThickness = new Thickness(1.5)
            });
        }

    }

    private static bool HaveSameWindowTitles(WindowGroup? previous, WindowGroup? current)
    {
        if (ReferenceEquals(previous, current))
        {
            return true;
        }
        if (previous is null || current is null || previous.Windows.Count != current.Windows.Count)
        {
            return false;
        }
        for (var index = 0; index < current.Windows.Count; index++)
        {
            if (!string.Equals(previous.Windows[index].Title, current.Windows[index].Title, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    private static string BuildToolTip(DockItem item, string name)
    {
        if (item.Group is null)
        {
            return name;
        }

        var builder = new StringBuilder(name);
        foreach (var window in item.Group.Windows)
        {
            if (!string.IsNullOrWhiteSpace(window.Title) && window.Title != name)
            {
                builder.AppendLine().Append(window.Title);
            }
        }
        return builder.ToString();
    }

    private static string BuildStructureKey(IReadOnlyList<DockItem> items)
    {
        var builder = new StringBuilder(items.Count * 24);
        foreach (var item in items)
        {
            builder.Append(item.Key)
                .Append(':')
                .Append(item.IsPinned ? 'P' : '-')
                .Append(item.IsInRunningSection ? 'S' : '-')
                .Append('|');
        }
        return builder.ToString();
    }

    private string BuildSignature(IReadOnlyList<DockItem> items)
    {
        var builder = new StringBuilder();
        foreach (var item in items)
        {
            builder.Append(item.Key)
                .Append(':')
                .Append(DisplayNameOf(item))
                .Append(item.IsPinned ? 'P' : '-')
                .Append(item.IsInRunningSection ? 'S' : '-')
                .Append(item.IsRunning ? 'R' : '-')
                .Append(item.IsActive ? 'A' : '-')
                .Append(item.WindowCount)
                .Append(':');
            if (item.Group is not null)
            {
                foreach (var window in item.Group.Windows)
                {
                    builder.Append(window.Handle)
                        .Append(window.IsMinimized ? 'M' : '-')
                        .Append('`')
                        .Append(window.Title)
                        .Append('`');
                }
            }
            builder.Append('|');
        }
        return builder.ToString();
    }
}
