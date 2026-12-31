using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using BingLan.App.Interop;

namespace BingLan.App.Tray;

internal sealed partial class TrayPanelWindow : Window
{
    private static readonly TimeSpan LoadingPromptDelay = TimeSpan.FromMilliseconds(300);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<Button> _entryButtons = [];
    private readonly Dictionary<Button, SuppressedToolTipState> _suppressedToolTips = [];

    private sealed class SuppressedToolTipState(object? originalToolTip, System.Windows.Threading.DispatcherTimer timer)
    {
        public object? OriginalToolTip { get; set; } = originalToolTip;
        public System.Windows.Threading.DispatcherTimer Timer { get; } = timer;
    }
    private TrayPanelEntry[]? _shown;
    private HashSet<int> _highlightedIndices = [];
    private IReadOnlySet<uint>? _focusedAttentionProcessIds;
    private HashSet<uint> _expandedLiveAttentionProcessIds = [];
    private List<BingLan.Core.TopBar.TrayAttentionOrphanHint> _expandedOrphanHints = [];
    private bool _resolvingAttentionInstances;
    private bool _refreshing;
    private int _refreshVersion;
    private bool _loadingHiddenIcons;
    private bool _offerHiddenIconRetry;
    private bool _invoking;
    private bool _requestingContextMenu;
    private bool _offerNativeTrayAfterAction;
    private bool _closed;
    private string? _readMessage;
    private string? _actionMessage;

    private readonly bool _anchored;
    internal bool PreferMenuAbove { get; set; }
    internal bool IsRequestingContextMenu => _requestingContextMenu;
    internal bool IsContextMenuOpen => _requestingContextMenu || TrayContextMenuPlacement.IsTrackedMenuOpen();
    internal Action? OpenWindowsTray { get; init; }
    internal Func<IReadOnlySet<uint>>? ReadAttentionProcessIds { get; init; }
    internal bool IsLoadingHiddenIcons => _loadingHiddenIcons;

    internal void SetFocusedAttentionProcessIds(IReadOnlySet<uint>? processIds)
    {
        _focusedAttentionProcessIds = processIds;
        _ = ExpandLiveAttentionProcessIdsAsync();
        if (_shown is not null)
        {
            ApplyAttentionHighlights(_shown);
        }
    }
    // Letting Windows choose the next window can focus and reveal an auto-hidden taskbar.
    internal void ReturnFocusOnClose(nint previous)
    {
        Closing += (_, _) =>
        {
            if (!IsActive) return;
            var usable = previous != 0 && DockNativeMethods.IsWindow(previous)
                && NativeMethods.IsWindowVisible(previous) && !NativeMethods.IsIconic(previous)
                && ShellSurfaceNativeMethods.ClassNameOf(previous) is not ("Shell_TrayWnd"
                    or "Shell_SecondaryTrayWnd" or "TopLevelWindowForOverflowXamlIsland");
            var target = usable ? previous : DockNativeMethods.GetShellWindow();
            if (target != 0) DockNativeMethods.SetForegroundWindow(target);
        };
    }

    private void CheckFocusAfterHiddenLoad()
    {
        if (_closed || !_anchored || IsActive || IsRequestingContextMenu) return;
        // Explorer can hold focus while the overflow closes. Dismiss only for a different app.
        var foreground = DockNativeMethods.GetForegroundWindow();
        if (foreground != 0 && ShellSurfaceNativeMethods.ClassNameOf(foreground)
            is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "TopLevelWindowForOverflowXamlIsland"))
            Close();
    }

    internal Func<nint, TraySnapshot, bool, Func<bool>, CancellationToken, Task<(TrayPanelEntry[]? Entries, bool NeedsRetry)>>? LoadHiddenIconsAsync { get; init; }

    private readonly Func<TrayActivationOwner, CancellationToken, Task<bool?>>? _activateApp;

    internal TrayPanelWindow(bool anchored = false,
        Func<TrayActivationOwner, CancellationToken, Task<bool?>>? activateApp = null)
    {
        InitializeComponent();
        _activateApp = activateApp;
        _anchored = anchored;
        if (!_anchored)
        {
            var area = SystemParameters.WorkArea;
            Left = Math.Max(area.Left, area.Right - Width - 8);
            Top = area.Top + 16;
        }
        if (SystemParameters.HighContrast)
        {
            Resources["Surface"] = SystemColors.WindowBrush;
            Resources["Ink"] = Resources["SoftInk"] = Resources["Edge"] = SystemColors.WindowTextBrush;
            Resources["Hover"] = SystemColors.ControlBrush;
            Resources["FocusRing"] = SystemColors.HighlightBrush;
        }
        Loaded += async (_, _) =>
        {
            if (_anchored && IsActive && !IsKeyboardFocusWithin)
                MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            _ = ExpandLiveAttentionProcessIdsAsync();
            await RefreshAsync(checkHiddenIcons: true);
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        ShowCachedEntries();
        UpdateStatus();
        base.OnSourceInitialized(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        ClearSuppressedToolTips();
        TrayContextMenuPlacement.CancelPending();
        _lifetime.Cancel();
        _lifetime.Dispose();
        base.OnClosed(e);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnOpenWindowsTray(object sender, RoutedEventArgs e) => OpenWindowsTray?.Invoke();

    internal void ApplyCaptionShadow(Color color)
    {
        var shadow = new DropShadowEffect { Color = color, BlurRadius = 3, ShadowDepth = 1, Opacity = 0.42 };
        shadow.Freeze();
        PanelTitle.Effect = Status.Effect = shadow;
    }
    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        _actionMessage = null;
        _offerNativeTrayAfterAction = false;
        await RefreshAsync(checkHiddenIcons: true);
    }
    private async void OnRetryHiddenIcons(object sender, RoutedEventArgs e)
    {
        _actionMessage = null;
        _offerNativeTrayAfterAction = false;
        await RefreshAsync(checkHiddenIcons: true, manualRetry: true);
    }

    private void OnHeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (!_anchored && e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private void UpdateStatus()
    {
        Entries.IsEnabled = Refresh.IsEnabled = !_loadingHiddenIcons;
        var text = _loadingHiddenIcons ? "正在加载隐藏图标…" : _actionMessage ?? _readMessage
            ?? (_shown is { Length: 0 } ? "暂无可用托盘图标" : null);
        Status.Text = text ?? "";
        Status.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        var readNeedsHelp = !_refreshing && (_readMessage is not null || _shown is { Length: 0 });
        RetryHiddenIconsLink.Visibility = !_refreshing && _offerHiddenIconRetry && LoadHiddenIconsAsync is not null
            ? Visibility.Visible : Visibility.Collapsed;
        NativeTrayLink.Visibility = OpenWindowsTray is not null
            && (readNeedsHelp || _offerNativeTrayAfterAction || _shown is [{ Identity.IsClassic: true }, ..])
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task<bool> RefreshAsync(bool checkHiddenIcons = false, bool manualRetry = false)
    {
        if (_refreshing || _closed) return false;
        _refreshing = true;
        var version = ++_refreshVersion;
        try
        {
            var token = _lifetime.Token;
            var classic = Windows.TopBarWindow.PreferredTraySurface == Core.TopBar.TrayButtonSurface.ClassicPanel;
            var refresh = (classic ? ClassicTrayPanel.ReadAsync() : TrayReader.ReadSnapshotAsync())
                .WaitAsync(TrayReader.OperationTimeout, token);
            // The background read can complete between SourceInitialized and Loaded.
            if (!classic) ShowCachedEntries();
            _readMessage = null;
            UpdateStatus();
            if (_shown is null && !refresh.IsCompleted
                && await Task.WhenAny(refresh, Task.Delay(LoadingPromptDelay, _lifetime.Token)) != refresh && !_closed)
            {
                if (!classic) ShowCachedEntries();
                _readMessage = _shown is null ? "正在读取…" : null;
                UpdateStatus();
            }

            var snapshot = await refresh;
            if (_closed) return false;
            if (snapshot?.IsClassic == true || snapshot?.HasReadableOverflow == true) _offerHiddenIconRetry = false;
            else if (snapshot?.HasOverflowReadError == true) _offerHiddenIconRetry = true;
            if (snapshot is { IsClassic: true, Entries.Length: > 0 })
            {
                var entries = Windows.IceBlueDockWindow.WithClassicTrayArtwork(snapshot.Entries);
                ShowEntries(entries);
                if (entries.Any(ClassicTrayPanel.NeedsArtwork))
                    _ = LoadClassicArtworkAsync(entries, version, token);
            }
            else ShowEntries(snapshot?.Entries);
            if (checkHiddenIcons && snapshot is { IsClassic: false }
                && (snapshot.ShouldCheckHiddenIcons || snapshot.HasUnresolvedOverflowArtwork)
                && LoadHiddenIconsAsync is { } load)
            {
                if (!IsActive || _invoking)
                {
                    Services.RuntimeDiagnostics.Record("Tray",
                        $"hidden skip={(!IsActive ? "inactive" : "busy")} count={_shown?.Length ?? 0}");
                    _offerHiddenIconRetry = true;
                    return true;
                }

                // Keep the current buttons usable during the read-only chevron probe.
                Button? focused = null;
                bool BeginLoading()
                {
                    if (_closed || !IsActive || _invoking || !_refreshing || version != _refreshVersion) return false;
                    focused = Keyboard.FocusedElement as Button;
                    _loadingHiddenIcons = true;
                    UpdateStatus();
                    return true;
                }
                try
                {
                    var loading = load(new WindowInteropHelper(this).Handle, snapshot, manualRetry, BeginLoading, token);
                    try
                    {
                        ApplyHiddenIconResult(version, await loading.WaitAsync(TimeSpan.FromSeconds(12), token), manualRetry);
                    }
                    catch (TimeoutException)
                    {
                        _offerHiddenIconRetry = true;
                        if (manualRetry) _readMessage = "加载隐藏图标超时，可再次尝试。";
                        _ = ApplyLateHiddenIconResultAsync(version, loading, manualRetry);
                    }
                }
                finally
                {
                    if (_loadingHiddenIcons)
                    {
                        _loadingHiddenIcons = false;
                        if (!_closed) UpdateStatus();
                        CheckFocusAfterHiddenLoad();
                        if (!_closed && IsActive)
                        {
                            if (focused is { IsVisible: true, IsEnabled: true }) focused.Focus();
                            else if (!IsKeyboardFocusWithin || focused is not null)
                                (_entryButtons.FirstOrDefault() ?? Refresh).Focus();
                        }
                    }
                }
            }
            Services.RuntimeDiagnostics.RecordDetail("Tray", $"refresh count={_shown?.Length ?? 0}");
            return snapshot is not null;
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (TimeoutException)
        {
            Services.RuntimeDiagnostics.Record("Tray", "refresh result=timeout");
            _readMessage = "读取超时，可再次刷新。";
        }
        catch (Exception exception)
        {
            Services.RuntimeDiagnostics.Record("Tray", $"refresh result=error type={exception.GetType().Name}");
            _readMessage = "无法读取托盘，可再次刷新。";
        }
        finally
        {
            _refreshing = false;
            if (!_closed) UpdateStatus();
        }
        return false;
    }

    private async Task LoadClassicArtworkAsync(TrayPanelEntry[] entries, int version, CancellationToken token)
    {
        try
        {
            var decorated = await Task.Run(() => ClassicTrayPanel.WithApplicationArtwork(
                entries, Dock.WindowCatalog.CaptureRunningProcesses(), token), token);
            if (_closed || version != _refreshVersion || !ReferenceEquals(_shown, entries)
                || ReferenceEquals(decorated, entries)
                || entries[0].Identity.ExplorerProcessId != TrayReader.ReadExplorerProcessId()) return;
            ShowEntries(decorated);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Services.RuntimeDiagnostics.RecordDetail("Tray", $"classicArtwork error={error.GetType().Name}");
        }
    }

    private async Task ApplyLateHiddenIconResultAsync(int version,
        Task<(TrayPanelEntry[]? Entries, bool NeedsRetry)> loading, bool manualRetry)
    {
        ApplyHiddenIconResult(version, await loading, manualRetry);
    }

    private void ApplyHiddenIconResult(int version, (TrayPanelEntry[]? Entries, bool NeedsRetry) result, bool manualRetry)
    {
        if (_closed || version != _refreshVersion) return;
        _offerHiddenIconRetry = result.NeedsRetry;
        if (result.Entries is not null) ShowEntries(result.Entries);
        if (manualRetry)
            _readMessage = result.NeedsRetry ? "未能加载隐藏图标，可再次尝试。" : null;
        UpdateStatus();
        if (!_loadingHiddenIcons && IsActive && !IsKeyboardFocusWithin)
            (_entryButtons.FirstOrDefault() ?? Refresh).Focus();
    }

    private void ShowCachedEntries()
    {
        if (_shown is null && TrayReader.CachedSnapshot is { } snapshot)
        {
            ShowEntries(snapshot);
        }
    }

    internal void ShowEntries(TrayPanelEntry[]? entries)
    {
        _readMessage = entries is null ? "无法读取托盘，可再次刷新。" : null;
        if (entries is null || ReferenceEquals(_shown, entries))
        {
            UpdateStatus();
            return;
        }
        var nextHighlights = ComputeHighlightedIndices(entries);
        if (_shown is { } shown && shown.Select(entry => entry.Identity).SequenceEqual(entries.Select(entry => entry.Identity)))
        {
            for (var i = 0; i < entries.Length; i++)
            {
                if (shown[i] != entries[i] || _highlightedIndices.Contains(i) != nextHighlights.Contains(i))
                {
                    UpdateEntry(_entryButtons[i], entries[i], nextHighlights.Contains(i));
                }
            }
        }
        else
        {
            var focusedIndex = _entryButtons.FindIndex(button => button.IsKeyboardFocused);
            var focusedIdentity = focusedIndex >= 0 ? _shown?[focusedIndex].Identity : null;
            Entries.Children.Clear();
            ClearSuppressedToolTips();
            _entryButtons.Clear();
            for (var i = 0; i < entries.Length; i++)
            {
                var button = CreateEntry(entries[i], nextHighlights.Contains(i));
                _entryButtons.Add(button);
                Entries.Children.Add(button);
            }
            if (focusedIdentity is { } identity)
            {
                var index = Array.FindIndex(entries, entry => entry.Identity == identity);
                if (index >= 0) _entryButtons[index].Focus();
            }
        }
        _shown = entries;
        _highlightedIndices = nextHighlights;
        UpdateStatus();
    }

    private void ApplyAttentionHighlights(TrayPanelEntry[] entries)
    {
        var nextHighlights = ComputeHighlightedIndices(entries);
        for (var i = 0; i < entries.Length && i < _entryButtons.Count; i++)
        {
            if (_highlightedIndices.Contains(i) != nextHighlights.Contains(i))
            {
                UpdateEntry(_entryButtons[i], entries[i], nextHighlights.Contains(i));
            }
        }
        _highlightedIndices = nextHighlights;
    }

    private async Task ExpandLiveAttentionProcessIdsAsync()
    {
        if (_closed || _resolvingAttentionInstances)
        {
            return;
        }
        var seeds = new HashSet<uint>();
        if (_focusedAttentionProcessIds is { Count: > 0 } focused)
        {
            seeds.UnionWith(focused);
        }
        if (ReadAttentionProcessIds?.Invoke() is { Count: > 0 } live)
        {
            seeds.UnionWith(live);
        }
        if (seeds.Count == 0)
        {
            return;
        }

        _resolvingAttentionInstances = true;
        try
        {
            var token = _lifetime.Token;
            var seedPids = seeds.ToArray();
            var (expanded, orphanHints) = await Task.Run(() =>
            {
                var all = new HashSet<uint>(seedPids);
                var hints = new List<BingLan.Core.TopBar.TrayAttentionOrphanHint>();
                foreach (var pid in seedPids)
                {
                    if (token.IsCancellationRequested) break;
                    if (pid == 0) continue;
                    var resolved = Dock.WindowCommandService.ResolveInstanceProcessIds(pid);
                    resolved.Add(pid);
                    all.UnionWith(resolved);

                    var executablePath = Dock.WindowCatalog.ExecutablePathOf(pid);
                    if (string.IsNullOrWhiteSpace(executablePath)) continue;
                    var labels = AttentionLabelCandidates(executablePath);
                    if (labels.Length > 0)
                    {
                        hints.Add(new BingLan.Core.TopBar.TrayAttentionOrphanHint(resolved, labels));
                    }
                }
                return (all, hints);
            }, token);
            if (_closed) return;
            _expandedLiveAttentionProcessIds = expanded;
            _expandedOrphanHints = orphanHints;
            if (_shown is not null)
            {
                ApplyAttentionHighlights(_shown);
            }
        }
        catch (OperationCanceledException)
        {
            // Panel closed while resolving process hierarchy.
        }
        finally
        {
            _resolvingAttentionInstances = false;
        }
    }

    private static string[] AttentionLabelCandidates(string executablePath)
    {
        var labels = new List<string>(3);
        void Add(string? value)
        {
            var trimmed = value?.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.Length < 2) return;
            if (!labels.Contains(trimmed, StringComparer.OrdinalIgnoreCase)) labels.Add(trimmed);
        }

        Add(Dock.DockAppResolver.GetFileDescription(executablePath));
        Add(TrayLocalAliases.ReadPeMetadata(executablePath).Product);
        Add(System.IO.Path.GetFileNameWithoutExtension(executablePath));
        return labels.ToArray();
    }

    private HashSet<int> ComputeHighlightedIndices(TrayPanelEntry[] entries)
    {
        var activePids = new HashSet<uint>();
        if (_focusedAttentionProcessIds is { Count: > 0 })
        {
            activePids.UnionWith(_focusedAttentionProcessIds);
        }
        if (_expandedLiveAttentionProcessIds.Count > 0)
        {
            activePids.UnionWith(_expandedLiveAttentionProcessIds);
        }
        if (ReadAttentionProcessIds?.Invoke() is { Count: > 0 } livePids)
        {
            activePids.UnionWith(livePids);
        }
        if (activePids.Count == 0)
        {
            return [];
        }

        var candidates = entries
            .Select((entry, index) => new BingLan.Core.TopBar.TrayAttentionCandidate(index, entry.OwnerProcessId, entry.ExecutablePath, entry.Name))
            .ToArray();
        return BingLan.Core.TopBar.TrayAttentionMatchRules.FindHighlightedIndices(
            candidates,
            activePids,
            orphanHints: _expandedOrphanHints);
    }

    private Button CreateEntry(TrayPanelEntry entry, bool hasAttention)
    {
        var button = new Button();
        UpdateEntry(button, entry, hasAttention);
        var identity = entry.Identity;
        button.Click += async (_, _) => await InvokeAsync(identity, source: button);
        button.PreviewMouseRightButtonUp += async (_, e) =>
        {
            e.Handled = true;
            await InvokeAsync(identity, contextMenu: true, button, e.GetPosition(button));
        };
        button.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != Key.Apps && !(e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) return;
            e.Handled = true;
            await InvokeAsync(identity, contextMenu: true, button);
        };
        return button;
    }

    /// <summary>
    /// Temporarily dismisses a tile's hover tooltip when its context menu opens so the tooltip
    /// does not paint over the menu. Repeated right-clicks extend the suppression timer without
    /// losing the original tooltip content.
    /// </summary>
    private void SuppressHoverToolTip(Button button)
    {
        if (_suppressedToolTips.TryGetValue(button, out var existing))
        {
            existing.Timer.Stop();
            existing.Timer.Start();
            return;
        }

        var original = button.ToolTip;
        ToolTipService.SetIsEnabled(button, false);
        if (original is not null)
        {
            button.ToolTip = null;
        }

        var timer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background,
            Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1200)
        };
        var state = new SuppressedToolTipState(original, timer);
        _suppressedToolTips[button] = state;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_suppressedToolTips.Remove(button, out var current))
            {
                if (button.ToolTip is null)
                {
                    button.ToolTip = current.OriginalToolTip;
                }
                ToolTipService.SetIsEnabled(button, true);
            }
        };
        timer.Start();
    }

    private void ClearSuppressedToolTips()
    {
        foreach (var entry in _suppressedToolTips.Values)
        {
            entry.Timer.Stop();
        }
        _suppressedToolTips.Clear();
    }

    private void UpdateEntry(Button button, TrayPanelEntry entry, bool hasAttention = false)
    {
        var name = entry.DisplayHint ?? entry.Name.Trim();
        var location = entry.Source == "existing-overflow" ? "折叠区" : "常显区";
        var label = name.Length == 0 ? "未命名的托盘图标" : name;
        var tooltipText = hasAttention ? $"{label} · 有新消息提醒\n{location}" : $"{label}\n{location}";
        if (_suppressedToolTips.TryGetValue(button, out var suppressed))
        {
            suppressed.OriginalToolTip = tooltipText;
        }
        else
        {
            button.ToolTip = tooltipText;
        }
        AutomationProperties.SetName(button, hasAttention ? $"{label}（有新消息提醒）" : label);
        UIElement? visual = null;
        var image = entry.Thumbnail;
        if (image is null && name == "冰蓝桌面") image = (BitmapSource)FindResource("BingLanMark");
        if (image is not null)
        {
            var backing = ContrastBacking(image);
            var size = backing is null ? 21 : 17;
            var icon = new Image { Source = image, Width = size, Height = size, Stretch = Stretch.Uniform };
            visual = backing is not null
                ? new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Background = backing, Child = icon }
                : icon;
            RenderOptions.SetBitmapScalingMode(button, BitmapScalingMode.HighQuality);
        }
        else if (TryGetSystemGlyph(name) is { } glyph)
        {
            visual = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 19 };
        }
        if (visual is null)
        {
            var initial = new TextBlock { Text = StringInfo.GetNextTextElement(name),
                FontSize = 12, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var tile = new Border { Width = 21, Height = 21, CornerRadius = new CornerRadius(6), Child = initial };
            tile.SetResourceReference(BackgroundProperty, "Hover");
            visual = tile;
        }
        if (entry.Identity.IsClassic)
        {
            button.Width = 104;
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(visual);
            content.Children.Add(new TextBlock
            {
                Text = Core.TopBar.TrayArtworkMatchRules.FirstLine(name),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 0, 0),
                MaxWidth = 63,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            visual = content;
        }

        if (hasAttention)
        {
            var host = new Grid { Width = entry.Identity.IsClassic ? 96 : 26, Height = 26 };
            if (visual is FrameworkElement fe)
            {
                fe.HorizontalAlignment = HorizontalAlignment.Center;
                fe.VerticalAlignment = VerticalAlignment.Center;
            }
            host.Children.Add(visual);
            var dotFill = SystemParameters.HighContrast
                ? SystemColors.HighlightBrush
                : new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x0A));
            if (dotFill.CanFreeze) dotFill.Freeze();
            var dotBorder = SystemParameters.HighContrast
                ? SystemColors.WindowBrush
                : new SolidColorBrush(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
            if (dotBorder.CanFreeze) dotBorder.Freeze();
            host.Children.Add(new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = dotFill,
                BorderBrush = dotBorder,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -1, -1, 0),
                IsHitTestVisible = false
            });
            button.Content = host;
            var ringBrush = SystemParameters.HighContrast
                ? SystemColors.HighlightBrush
                : new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0x9F, 0x0A));
            if (ringBrush.CanFreeze) ringBrush.Freeze();
            button.BorderBrush = ringBrush;
            button.BorderThickness = new Thickness(1.25);
        }
        else
        {
            button.Content = visual;
            button.ClearValue(BorderBrushProperty);
            button.ClearValue(BorderThicknessProperty);
        }
    }

    private static string? TryGetSystemGlyph(string name) =>
        BingLan.Core.TopBar.TrayArtworkMatchRules.TryGetSystemGlyph(name);

    private Brush? ContrastBacking(BitmapSource image)
    {
        if (TryFindResource("Ink") is not SolidColorBrush ink) return null;
        bool darkSurface = ink.Color.R * 299 + ink.Color.G * 587 + ink.Color.B * 114 > 128000;
        var size = Math.Min(1, 16d / Math.Max(image.PixelWidth, image.PixelHeight));
        var sample = new TransformedBitmap(image, new ScaleTransform(size, size));
        var pixels = new FormatConvertedBitmap(sample, PixelFormats.Bgra32, null, 0);
        var data = new byte[pixels.PixelWidth * pixels.PixelHeight * 4];
        pixels.CopyPixels(data, pixels.PixelWidth * 4, 0);
        int visible = 0, lowContrast = 0;
        for (var i = 0; i < data.Length; i += 4)
        {
            if (data[i + 3] < 64) continue;
            visible++;
            var value = data[i] * 114 + data[i + 1] * 587 + data[i + 2] * 299;
            if (darkSurface ? value < 96000 : value > 210000) lowContrast++;
        }
        if (visible == 0 || lowContrast < visible * 0.90) return null;
        return darkSurface ? Brushes.WhiteSmoke : Brushes.DarkSlateGray;
    }

    private async Task InvokeAsync(TrayIdentity identity, bool contextMenu = false, Button? source = null,
        Point? rightClick = null)
    {
        if (_invoking || _closed || _loadingHiddenIcons) return;
        var displayedEntry = _shown?.FirstOrDefault(entry => entry.Identity == identity);
        // A Bluetooth label only prepares the anchor. TrayReader verifies the live icon before changing the action.
        var mayOpenMenu = contextMenu || (!identity.IsClassic && displayedEntry is not null
            && TrayIconArtwork.IsBluetoothContextMenuLabel(displayedEntry.Name));
        _invoking = true;
        _requestingContextMenu = mayOpenMenu;
        _offerNativeTrayAfterAction = false;
        _actionMessage = null;
        UpdateStatus();
        TrayContextMenuPlacement.DismissTrackedMenu();
        if (contextMenu)
        {
            // Grant foreground handoff while TrayPanelWindow still holds the foreground lock so
            // target apps calling SetForegroundWindow + TrackPopupMenu (KB135788) receive real
            // foreground activation and dismiss cleanly when the user clicks outside the menu.
            Services.ShellLauncher.AllowLaunchedForeground();
        }
        string? result = null;
        try
        {
            TrayMenuAnchor? anchor = null;
            if (mayOpenMenu && source is { IsVisible: true })
            {
                SuppressHoverToolTip(source);
                var topLeft = source.PointToScreen(new Point(0, 0));
                var bottomRight = source.PointToScreen(new Point(source.ActualWidth, source.ActualHeight));
                anchor = new TrayMenuAnchor(new Rect(topLeft, bottomRight),
                    PresentationSource.FromVisual(source)?.CompositionTarget?.TransformToDevice.M22 ?? 1, PreferMenuAbove)
                {
                    RightClick = rightClick is { } point ? source.PointToScreen(point) : null
                };
            }
            if (!contextMenu && await TryRelaunchFromTrayAsync(displayedEntry?.ExecutablePath))
            {
                if (_closed) return;
                if (_anchored) Close();
                return;
            }
            if (_closed) return;
            Task<string> InvokeIconAsync() =>
                TrayReader.InvokeAsync(identity, contextMenu, _lifetime.Token, _activateApp, displayedEntry, anchor);

            // Classic toolbar messages can be accepted while the shell's input is disabled
            // without reaching an app. Prepare input before issuing the single click.
            if (identity.IsClassic)
            {
                using var input = await Services.ShellSurfaceService.PrepareHiddenTaskbarInputAsync();
                if (_closed) return;
                result = input is { Ready: false } ? "taskbar-unavailable" : await InvokeIconAsync();
            }
            else result = await InvokeIconAsync();
            // A missing element or pattern has done no work. First retry with taskbar input
            // enabled silently (keeping a fully hidden taskbar off screen); only reveal the
            // taskbar window if the silent retry still cannot invoke the item.
            if (!_closed && !identity.IsClassic && result is ("element-unavailable" or "invoke-unavailable"))
            {
                using (var hiddenInput = await Services.ShellSurfaceService.PrepareHiddenTaskbarInputAsync())
                {
                    if (_closed) return;
                    if (hiddenInput is { Ready: true }) result = await InvokeIconAsync();
                }
                if (!_closed && result is ("element-unavailable" or "invoke-unavailable"))
                {
                    using var reveal = await Services.ShellSurfaceService.RevealTaskbarAsync();
                    if (_closed) return;
                    if (reveal is { Ready: true }) result = await InvokeIconAsync();
                    else if (reveal is { Ready: false }) result = "taskbar-unavailable";
                }
            }
            if (result is ("invoked" or "context-opened"))
            {
                Services.RuntimeDiagnostics.RecordDetail("Tray", $"invoke context={contextMenu} result={result}");
            }
            else
            {
                Services.RuntimeDiagnostics.Record("Tray", $"invoke context={contextMenu} result={result}");
            }
            if (_closed) return;
            if (_anchored && result == "invoked")
            {
                Close();
                return;
            }
            if (_anchored && result == "context-opened")
            {
                _ = DismissWithContextMenuAsync();
            }
            if (result == "element-unavailable")
            {
                if (await RefreshAsync() && !_closed && _shown is { Length: > 0 })
                    _actionMessage = "图标已变更，请重新选择。";
                return;
            }
            _actionMessage = result switch
            {
                "invoked" or "context-opened" => null,
                "invoke-pending" => "点击已发出，请稍候确认应用是否响应。",
                "context-unconfirmed" => "未能确认应用菜单的位置。",
                "action-in-progress" => "已有托盘操作正在处理。",
                "taskbar-unavailable" => "Windows 任务栏暂不可用，可稍后重试。",
                _ => "未能操作该图标，请刷新后重试。"
            };
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (OperationCanceledException) { _actionMessage = "操作超时，可重试。"; }
        catch (Exception) { _actionMessage = "未能操作该图标，请刷新后重试。"; }
        finally
        {
            _invoking = false;
            _requestingContextMenu = false;
            if (!_closed)
            {
                _offerNativeTrayAfterAction = (contextMenu || result == "context-unconfirmed")
                    && result != "element-unavailable" && _actionMessage is not null;
                UpdateStatus();
            }
        }
    }

    /// <summary>
    /// Keeps the anchored tray panel open behind a tracked context menu (mirroring the native
    /// Windows tray overflow) and closes the panel as soon as the menu dismisses without focus
    /// returning to the panel.
    /// </summary>
    private async Task DismissWithContextMenuAsync()
    {
        var token = _lifetime.Token;
        var seen = false;
        var unseenAttempts = 0;
        while (!token.IsCancellationRequested && !_closed)
        {
            try
            {
                await Task.Delay(50, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (_closed || token.IsCancellationRequested) return;
            if (TrayContextMenuPlacement.IsTrackedMenuOpen())
            {
                seen = true;
                TrayContextMenuPlacement.KeepBelowTrackedMenu(new WindowInteropHelper(this).Handle);
                continue;
            }
            if (!seen && ++unseenAttempts < 20)
            {
                continue;
            }
            if (!IsActive)
            {
                Close();
            }
            return;
        }
    }
}
