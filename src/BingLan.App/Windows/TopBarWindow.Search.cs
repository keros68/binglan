using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.TopBar;
using Button = System.Windows.Controls.Button;

namespace BingLan.App.Windows;

public sealed partial class TopBarWindow
{
    // ---------------------------------------------------------------- 搜索

    /// <summary>
    /// The centre search entry button: clicking it or pressing the global search hotkey
    /// opens the Ice Blue Overview Card and focuses its search box.
    /// </summary>
    private void AddSearchModule()
    {
        if (IsCapsule || !IsSearchEntryEnabled)
        {
            return;
        }

        var searchIcon = new TextBlock
        {
            Text = GlyphSearch,
            FontFamily = StatusIconFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 1)
        };
        searchIcon.SetResourceReference(TextBlock.ForegroundProperty, "TopBarMutedInkBrush");
        var searchPlaceholder = new TextBlock
        {
            Text = "搜索应用、文件…",
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        searchPlaceholder.SetResourceReference(TextBlock.ForegroundProperty, "TopBarMutedInkBrush");
        var content = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { searchIcon, searchPlaceholder }
        };

        var button = new Button
        {
            Style = (Style)Resources["SearchEntryButton"],
            Width = SearchBoxWidth,
            MinWidth = TopBarSearchRules.MinCenteredEntryWidth,
            Height = Math.Clamp(BarHeight - 10d, 18d, 30d),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Center,
            Focusable = true,
            Content = content
        };
        SetModuleGlassToolTip(
            button,
            string.IsNullOrWhiteSpace(_state.SearchHotkey)
                ? "搜索应用、文件"
                : $"搜索应用、文件（{_state.SearchHotkey}）");
        AutomationProperties.SetName(button, "搜索入口");
        button.Click += (_, _) => Dispatcher.BeginInvoke(TriggerSearch, DispatcherPriority.Input);

        _searchButton = button;
        _modules[TopBarModuleKind.Search] = button;
        CenterHost.Children.Add(button);
        UpdateSearchHostWidth();
    }

    private void AddSideSearchModule(StackPanel panel)
    {
        var searchIcon = new TextBlock
        {
            Text = GlyphSearch,
            FontFamily = StatusIconFont,
            FontSize = 13.5,
            Opacity = 0.92,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 1)
        };
        searchIcon.SetResourceReference(TextBlock.ForegroundProperty, "TopBarInkBrush");
        var button = new Button
        {
            Style = (Style)Resources["BarModuleButton"],
            Padding = new Thickness(6, 0, 6, 0),
            MinWidth = 32,
            Focusable = true,
            Content = searchIcon
        };
        SetModuleGlassToolTip(
            button,
            string.IsNullOrWhiteSpace(_state.SearchHotkey)
                ? "搜索应用、文件"
                : $"搜索应用、文件（{_state.SearchHotkey}）");
        AutomationProperties.SetName(button, "搜索入口");
        button.Click += (_, _) => Dispatcher.BeginInvoke(TriggerSearch, DispatcherPriority.Input);
        _searchButton = button;
        _modules[TopBarModuleKind.Search] = button;
        panel.Children.Add(button);
    }

    /// <summary>
    /// Clamps the centered entry button to the symmetric clear room left by the wider
    /// side module so it never overlaps either side; collapses the button only when even
    /// the compact minimum width would collide (the global hotkey remains active).
    /// </summary>
    private void UpdateSearchHostWidth()
    {
        if (IsCapsule
            || TopBarRules.EffectiveSearchPlacement(_state) != TopBarSearchPlacement.CenterBar
            || _searchButton is not { } button
            || Surface.ActualWidth <= 0)
        {
            return;
        }

        var width = TopBarSearchRules.ComputeCenteredEntryWidth(
            Surface.ActualWidth,
            EffectiveSideWidthForCenteredSearch(LeftModules),
            EffectiveSideWidthForCenteredSearch(RightModules));
        if (width <= 0d)
        {
            button.Visibility = Visibility.Collapsed;
            return;
        }

        button.Visibility = Visibility.Visible;
        button.Width = width;
    }

    private double EffectiveSideWidthForCenteredSearch(StackPanel side)
    {
        if (_performanceReservedTextWidth <= 0d
            || !_modules.TryGetValue(TopBarModuleKind.Performance, out var perfElement)
            || !ReferenceEquals(perfElement.Parent, side)
            || perfElement.Visibility != Visibility.Visible
            || ModuleText(TopBarModuleKind.Performance) is not { ActualWidth: > 0d } perfText)
        {
            return side.ActualWidth;
        }

        return TopBarSearchRules.ComputeReservedSideWidth(
            side.ActualWidth,
            perfText.ActualWidth,
            _performanceReservedTextWidth);
    }

    internal void TriggerSearch()
    {
        if (SearchRequested is { } requested) requested();
        else TriggerOwnedSearch();
    }

    internal void TriggerOwnedSearch()
    {
        if (_closing || !IsSearchEntryEnabled)
        {
            return;
        }
        if (IsCapsule)
        {
            UpdateForForeground();
            if (_trueFullScreenForeground) return;
        }
        if (_state.SearchInline == true && _searchPopup is not null)
        {
            CloseSearchPopup();
            return;
        }
        CloseFlyoutsBeforeOpening();
        if (_state.SearchInline == true)
        {
            OpenSearchPopup();
            return;
        }
        _environment.ToggleLauncherPanel();
    }

    /// <summary>
    /// Opens the search popup on the work-area side of the entry.
    /// </summary>
    private void OpenSearchPopup()
    {
        System.Windows.Point anchorPixels;
        if (_searchButton is { ActualWidth: > 0d } button)
        {
            anchorPixels = button.PointToScreen(
                new System.Windows.Point(button.ActualWidth / 2d, _state.ShowAtBottom ? 0d : button.ActualHeight));
        }
        else if (ActualWidth > 0d && ActualHeight > 0d)
        {
            anchorPixels = PointToScreen(new System.Windows.Point(ActualWidth / 2d, _state.ShowAtBottom ? 0d : ActualHeight));
        }
        else
        {
            return;
        }

        var look = ResolveSearchLook();
        var engine = TopBarSearchRowRules.ResolveEngine(_state.SearchEngine, _state.SearchCustomUrl);
        var monitor = _appBar?.Monitor ?? _monitor;
        var popup = new TopBarSearchWindow(
            look,
            engine,
            (int)Math.Round(anchorPixels.X),
            (int)Math.Round(anchorPixels.Y),
            monitor,
            _environment.IsEverythingSearchEnabled,
            _environment.ReadSearchSnapshotAsync,
            _environment.OpenSearchEntry,
            opensUpward: _state.ShowAtBottom,
            readOpenCounts: _environment.ReadSearchOpenCounts,
            choices: _environment.SearchChoices);
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_searchPopup, popup))
            {
                _searchPopup = null;
                _searchPopupPointerLeftSinceTick = null;
                _searchPopupOpenedForegroundWindow = 0;
                _searchPopupObservedForeground = false;
                UpdateForegroundTimerInterval();
            }
        };
        _searchPopup = popup;
        _searchPopupOpenedTick = Environment.TickCount64;
        _searchPopupPointerLeftSinceTick = null;
        _searchPopupOpenedForegroundWindow = DockNativeMethods.GetForegroundWindow();
        _searchPopupObservedForeground = false;
        TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.LeftMouseButton);
        TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.RightMouseButton);
        TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.EscapeKey);
        UpdateForegroundTimerInterval();
        popup.Show();
    }

    internal void CloseSearchPopup()
    {
        if (_searchPopup is not { } popup) return;
        _searchPopup = null;
        _searchPopupPointerLeftSinceTick = null;
        _searchPopupOpenedForegroundWindow = 0;
        _searchPopupObservedForeground = false;
        UpdateForegroundTimerInterval();
        popup.RequestClose();
    }

    private void CheckSearchPopupAutoDismiss()
    {
        if (_searchPopup is not { IsLoaded: true } popup || popup.IsOpeningResult)
        {
            _searchPopupPointerLeftSinceTick = null;
            return;
        }

        if (TopBarNativeMethods.IsMouseButtonDown(TopBarNativeMethods.EscapeKey))
        {
            CloseSearchPopup();
            return;
        }

        var now = Environment.TickCount64;
        var fg = DockNativeMethods.GetForegroundWindow();
        if (fg != 0 && popup.WindowHandle != 0 && fg == popup.WindowHandle)
        {
            _searchPopupObservedForeground = true;
        }
        else if (now - _searchPopupOpenedTick >= 250
            && fg != 0
            && fg != _handle)
        {
            if (_searchPopupObservedForeground
                || (_searchPopupOpenedForegroundWindow != 0 && fg != _searchPopupOpenedForegroundWindow))
            {
                CloseSearchPopup();
                return;
            }
        }

        DockNativeMethods.GetCursorPos(out var cursor);
        var inside = IsPointerInsideSearchPopupOrAnchor(popup, cursor);
        if (now - _searchPopupOpenedTick >= 200
            && (TopBarNativeMethods.IsMouseButtonDown(TopBarNativeMethods.LeftMouseButton)
                || TopBarNativeMethods.IsMouseButtonDown(TopBarNativeMethods.RightMouseButton)))
        {
            if (!inside)
            {
                CloseSearchPopup();
            }
            return;
        }

        if (inside || popup.HasUserInput)
        {
            _searchPopupPointerLeftSinceTick = null;
            return;
        }

        _searchPopupPointerLeftSinceTick ??= now;
        if (TopBarControlRules.ShouldAutoCloseFlyoutOnLeave(
            _searchPopupPointerLeftSinceTick,
            now,
            pointerInsideFlyoutOrAnchor: false,
            interactionBusy: false))
        {
            CloseSearchPopup();
        }
    }

    private bool IsPointerInsideSearchPopupOrAnchor(TopBarSearchWindow popup, DockNativeMethods.NativePoint cursor)
    {
        var popupHandle = popup.WindowHandle;
        if (popupHandle == 0)
        {
            return true;
        }

        DockNativeMethods.GetWindowRect(popupHandle, out var rect);
        const int margin = 6;
        if (cursor.X >= rect.Left - margin && cursor.X < rect.Right + margin
            && cursor.Y >= rect.Top - margin && cursor.Y < rect.Bottom + margin)
        {
            return true;
        }

        if (_searchButton is { IsLoaded: true, ActualWidth: > 0d, ActualHeight: > 0d } button)
        {
            var topLeft = button.PointToScreen(new System.Windows.Point(0, 0));
            var bottomRight = button.PointToScreen(new System.Windows.Point(button.ActualWidth, button.ActualHeight));
            var bridgeBottom = Math.Max(bottomRight.Y, rect.Top);
            if (cursor.X >= topLeft.X - margin && cursor.X < bottomRight.X + margin
                && cursor.Y >= topLeft.Y && cursor.Y <= bridgeBottom + margin)
            {
                return true;
            }
        }

        return false;
    }

    private TopBarSearchLook ResolveSearchLook() =>
        TopBarSearchLook.FromPalette(ResolveTopBarPopupPalette());

    // ---------------------------------------------------------------- 搜索热键

    private nint OnHotkeyMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == TopBarNativeMethods.WmHotkey && (int)wParam == SearchHotkeyId)
        {
            handled = true;
            TriggerSearch();
        }
        return 0;
    }

    /// <summary>
    /// Matches the registration to the settings: the hotkey lives while the search
    /// module and overview card are both on, and a changed hotkey text re-registers in place.
    /// </summary>
    private void SyncSearchHotkey()
    {
        // Global hotkeys are now owned by GlobalHotkeyHost so they remain active even when
        // the top bar is disabled. Ensure any stale registration on this window is cleared.
        UnregisterSearchHotkey();
    }

    private void UnregisterSearchHotkey()
    {
        if (_searchHotkeyRegistered && _handle != 0)
        {
            TopBarNativeMethods.UnregisterHotKey(_handle, SearchHotkeyId);
        }
        _searchHotkeyRegistered = false;
    }

    /// <summary>
    /// Whether a candidate hotkey text is free to register right now. The live
    /// registration is lifted for the probe and restored afterwards, so testing the
    /// bar's own combination succeeds.
    /// </summary>
    internal bool ProbeSearchHotkey(string text)
    {
        if (_handle == 0 || TopBarSearchRules.ParseHotkey(text) is not { } binding)
        {
            return false;
        }
        UnregisterSearchHotkey();
        var free = TopBarNativeMethods.RegisterHotKey(
            _handle,
            SearchHotkeyId,
            binding.Modifiers | TopBarNativeMethods.ModNoRepeat,
            binding.VirtualKey);
        if (free)
        {
            TopBarNativeMethods.UnregisterHotKey(_handle, SearchHotkeyId);
        }
        SyncSearchHotkey();
        return free;
    }

    /// <summary>The centered search entry button, for tests.</summary>
    internal Button? SearchEntryButton => _searchButton;

    /// <summary>The inline search popup while it is open, for tests.</summary>
    internal TopBarSearchWindow? SearchPopup => _searchPopup;
}
