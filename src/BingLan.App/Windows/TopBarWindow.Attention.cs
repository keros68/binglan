using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.TopBar;
using Button = System.Windows.Controls.Button;

namespace BingLan.App.Windows;

public sealed partial class TopBarWindow
{
    private bool MarkFlashed(nint window)
    {
        if (window == 0 || !DockNativeMethods.IsWindow(window))
        {
            return false;
        }

        // A flash often names a hidden message window; the process lets the bar show
        // the app's name, coalesce duplicate flashes, and clear once the app activates.
        NativeMethods.GetWindowThreadProcessId(window, out var rawProcessId);
        var executablePath = rawProcessId != 0 ? WindowCatalog.ExecutablePathOf(rawProcessId) : null;
        var className = new StringBuilder(64);
        DockNativeMethods.GetClassNameW(window, className, className.Capacity);
        var foreground = DockNativeMethods.GetForegroundWindow();
        if (foreground != 0
            && (NativeMethods.IsIconic(foreground) || !NativeMethods.IsWindowVisible(foreground)))
        {
            foreground = 0;
        }
        var foregroundMinimized = foreground != 0 && NativeMethods.IsIconic(foreground);
        if (!AttentionFlashRules.ShouldRecordFlash(
                window,
                isLiveWindow: true,
                rawProcessId,
                (uint)Environment.ProcessId,
                executablePath,
                className.ToString(),
                foreground,
                EffectiveAttentionProcessId(foreground),
                foregroundMinimized,
                NativeMethods.IsWindowVisible(window)))
        {
            return false;
        }

        return _attention.Flashed(
            window,
            AttentionFlashRules.EffectiveProcessId(rawProcessId, executablePath));
    }

    private bool ClearActivatedAttention(nint window)
    {
        var active = window != 0 ? window : DockNativeMethods.GetForegroundWindow();
        return active != 0 && _attention.Cleared(active, EffectiveAttentionProcessId(active));
    }

    private static uint EffectiveAttentionProcessId(nint window)
    {
        if (window == 0)
        {
            return 0;
        }
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        return processId == 0
            ? 0
            : AttentionFlashRules.EffectiveProcessId(processId, WindowCatalog.ExecutablePathOf(processId));
    }

    private int AttentionCapacity(int count)
    {
        if (count <= 0)
        {
            return 0;
        }

        var surface = Surface.ActualWidth > 0d ? Surface.ActualWidth : ActualWidth;
        var hostSide = ReferenceEquals(_attentionPanel.Parent, LeftModules) ? LeftModules : RightModules;
        var oppositeSide = ReferenceEquals(hostSide, LeftModules) ? RightModules : LeftModules;
        var otherSameSide = 0d;
        foreach (UIElement child in hostSide.Children)
        {
            if (!ReferenceEquals(child, _attentionPanel) && child is FrameworkElement element)
            {
                otherSameSide += Math.Max(0d, element.ActualWidth);
            }
        }

        var centeredSearchActive = !IsCapsule
            && TopBarRules.EffectiveSearchPlacement(_state) == TopBarSearchPlacement.CenterBar;
        return TopBarAttentionQueue.ComputeDisplayCapacity(
            count,
            surface,
            otherSameSide,
            EffectiveSideWidthForCenteredSearch(oppositeSide),
            centeredSearchActive,
            TopBarRules.EffectiveAttentionStyle(_state) == TopBarAttentionStyle.IconOnly,
            TopBarState.MaximumAttentionApps);
    }

    private void ScheduleAttentionCapacitySync()
    {
        if (_closing
            || _attentionCapacitySyncPending
            || _attention.OrderedWindows.Count == 0
            || !TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Attention)
            || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        _attentionCapacitySyncPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _attentionCapacitySyncPending = false;
            if (_closing || _attention.OrderedWindows.Count == 0)
            {
                return;
            }

            var nextCapacity = AttentionCapacity(_attention.OrderedWindows.Count);
            if (nextCapacity != _lastAttentionCapacity)
            {
                RefreshAttention();
            }
        }));
    }

    private void RefreshAttention()
    {
        if (_closing)
        {
            return;
        }

        if (!TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Attention))
        {
            _attentionPanel.Children.Clear();
            return;
        }

        using (UiDiagnostics.Measure("顶栏注意刷新"))
        {
            var running = _catalog.Capture();
            // Only truly destroyed windows lose their notice: flashes often name hidden
            // message windows that an enumeration never sees.
            _attention.RemoveRange(_attention.OrderedWindows
                .Where(handle => !DockNativeMethods.IsWindow(handle))
                .ToArray());
            var activeHandles = _attention.OrderedWindows.ToHashSet();
            foreach (var stale in _attentionMeta.Keys
                .Where(handle => !activeHandles.Contains(handle))
                .ToList())
            {
                _attentionMeta.Remove(stale);
            }
            var groups = WindowGrouping.Group(running);
            var capacity = AttentionCapacity(_attention.OrderedWindows.Count);
            _lastAttentionCapacity = capacity;
            var (shown, overflow) = TopBarAttentionQueue.ResolveDisplay(
                _attention.OrderedWindows,
                capacity);

            _attentionPanel.Children.Clear();
            foreach (var window in shown)
            {
                var processId = _attention.ProcessOf(window);
                if (!_attentionMeta.TryGetValue(window, out var meta))
                {
                    meta = ResolveAttentionTarget(running, groups, window, processId);
                    if (!string.Equals(meta.Name, "消息", StringComparison.Ordinal)
                        || !string.IsNullOrWhiteSpace(meta.ExecutablePath))
                    {
                        _attentionMeta[window] = meta;
                    }
                }

                var name = meta.Name;
                var appIcon = ResolveAttentionIcon(meta.ExecutablePath);
                var iconOnly = TopBarRules.EffectiveAttentionStyle(_state) == TopBarAttentionStyle.IconOnly;
                object buttonContent;
                if (iconOnly)
                {
                    UIElement iconElement;
                    if (appIcon is not null)
                    {
                        var iconImage = new System.Windows.Controls.Image
                        {
                            Source = appIcon,
                            Width = 16,
                            Height = 16,
                            VerticalAlignment = VerticalAlignment.Center,
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                            Stretch = Stretch.Uniform
                        };
                        RenderOptions.SetBitmapScalingMode(iconImage, BitmapScalingMode.HighQuality);
                        iconElement = iconImage;
                    }
                    else
                    {
                        var fallbackGlyph = new TextBlock
                        {
                            Text = "\uE7E7",
                            FontFamily = StatusIconFont,
                            FontSize = 13,
                            Width = 16,
                            Height = 16,
                            TextAlignment = TextAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
                        };
                        fallbackGlyph.SetResourceReference(TextBlock.ForegroundProperty, "TopBarInkBrush");
                        iconElement = fallbackGlyph;
                    }
                    var badgeDot = new System.Windows.Shapes.Ellipse
                    {
                        Width = 5.5,
                        Height = 5.5,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, -1, -2, 0),
                        IsHitTestVisible = false
                    };
                    badgeDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TopBarAttentionBrush");
                    buttonContent = new Grid
                    {
                        Width = 18,
                        Height = 18,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children = { iconElement, badgeDot }
                    };
                }
                else
                {
                    var attentionText = new TextBlock
                    {
                        Text = name,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                        MaxWidth = 120
                    };
                    attentionText.SetResourceReference(TextBlock.ForegroundProperty, "TopBarAttentionBrush");
                    buttonContent = attentionText;
                    if (appIcon is not null)
                    {
                        var iconImage = new System.Windows.Controls.Image
                        {
                            Source = appIcon,
                            Width = 14,
                            Height = 14,
                            Margin = new Thickness(0, 0, 5, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            Stretch = Stretch.Uniform
                        };
                        RenderOptions.SetBitmapScalingMode(iconImage, BitmapScalingMode.HighQuality);
                        buttonContent = new StackPanel
                        {
                            Orientation = System.Windows.Controls.Orientation.Horizontal,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children = { iconImage, attentionText }
                        };
                    }
                }
                var button = new Button
                {
                    Style = (Style)Resources["BarModuleButton"],
                    Padding = iconOnly ? new Thickness(6, 0, 6, 0) : new Thickness(8, 0, 8, 0),
                    MinWidth = 32,
                    Content = buttonContent,
                    Focusable = true,
                    Tag = window
                };
                SetModuleGlassToolTip(button, $"{name} · 有新消息（点击切换）");
                System.Windows.Automation.AutomationProperties.SetName(button, $"{name}有新消息");
                var capturedWindow = window;
                var capturedProcessId = processId;
                button.Click += (_, _) =>
                {
                    if (_attention.Cleared(capturedWindow, capturedProcessId))
                    {
                        RefreshAttention();
                    }
                    _environment.ActivateWindow(capturedWindow, capturedProcessId, ActiveMonitorHandle);
                };
                _attentionPanel.Children.Add(button);
            }
            if (overflow > 0)
            {
                var overflowText = new TextBlock
                {
                    Text = $"+{overflow}",
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 8, 0)
                };
                overflowText.SetResourceReference(TextBlock.ForegroundProperty, "TopBarAttentionBrush");
                _attentionPanel.Children.Add(overflowText);
            }
        }
    }

    private ImageSource? ResolveAttentionIcon(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        if (_attentionIcons.TryGetValue(executablePath, out var cached))
        {
            return cached;
        }

        if (_attentionIconsLoading.Add(executablePath))
        {
            var path = executablePath;
            _ = Task.Run(() => ShellIconProvider.GetIcon(path)).ContinueWith(
                task =>
                {
                    var loaded = task.IsCompletedSuccessfully ? task.Result : null;
                    if (_closing)
                    {
                        return;
                    }
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (_closing)
                        {
                            return;
                        }
                        _attentionIconsLoading.Remove(path);
                        if (_attentionIcons.Count >= 64)
                        {
                            _attentionIcons.Clear();
                        }
                        _attentionIcons[path] = loaded;
                        if (loaded is not null)
                        {
                            RefreshAttention();
                        }
                    });
                },
                TaskScheduler.Default);
        }

        return null;
    }

    private static (string Name, string? ExecutablePath) ResolveAttentionTarget(
        IReadOnlyList<TrackedWindow> running,
        IReadOnlyList<WindowGroup> groups,
        nint window,
        uint processId)
    {
        var group = groups.FirstOrDefault(candidate =>
                candidate.Windows.Any(item => item.Handle == window))
            // A flash often names a hidden message window; its process names the app.
            ?? groups.FirstOrDefault(candidate =>
                processId != 0 && candidate.Windows.Any(item => item.ProcessId == processId));
        var executablePath = group?.Windows
                .Select(item => item.ExecutablePath)
                .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path))
            ?? (processId != 0 ? WindowCatalog.ExecutablePathOf(processId) : null);
        var isSharedHost = !string.IsNullOrWhiteSpace(executablePath)
            && (DockAppResolver.IsFrameHost(executablePath)
                || DockAppResolver.IsPackagedPath(executablePath)
                || AttentionFlashRules.IsWslgRemoteDesktopPath(executablePath));
        var fileDescription = !string.IsNullOrWhiteSpace(executablePath) && !isSharedHost
            ? DockAppResolver.GetFileDescription(executablePath)
            : null;
        var trackedTitle = running.FirstOrDefault(candidate => candidate.Handle == window)?.Title;
        if (string.IsNullOrWhiteSpace(trackedTitle) && window != 0)
        {
            var buffer = new StringBuilder(128);
            if (DockNativeMethods.GetWindowTextW(window, buffer, buffer.Capacity) > 0)
            {
                trackedTitle = buffer.ToString().Trim();
            }
        }

        var name = AttentionFlashRules.ChooseDisplayName(
            fileDescription,
            group?.DisplayName,
            executablePath,
            trackedTitle);
        var iconPath = !string.IsNullOrWhiteSpace(executablePath) && !isSharedHost
            ? executablePath
            : null;
        return (name, iconPath);
    }
}
