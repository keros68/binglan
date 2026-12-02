using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;

namespace BingLan.App.Windows;

/// <summary>
/// Clipboard-history panel: the floating shell around the shared
/// <see cref="ClipboardListView"/>. Everything about the list itself
/// — search, kind chips, group filter, entry cards, menus, keyboard
/// flow, drag-out, preview — lives in the control, identically to
/// the desktop card; this window only adds what a floating panel
/// needs: follow-the-cursor placement (never screen-centre), a
/// pin-mode toggle that keeps it open across picks, blank-area
/// dragging, and hide-instead-of-close semantics.
///
/// The panel is presented WITHOUT activation: summoning it never
/// takes the foreground — or the half-typed input state — from the
/// app the owner is pasting into, and clicking it does not either.
/// The one exception is a press into a text box (the search box),
/// which makes the panel the real foreground window (explicitly —
/// WS_EX_NOACTIVATE defeats the activation a click would normally
/// grant) and lands keyboard focus in the box, so the owner can
/// type a query. A
/// non-activated window gets no Deactivated when the owner clicks
/// away — and Deactivated no longer hides the panel in any case:
/// that coupling was the old design's core defect (the panel
/// vanished on a plain click or a drag whenever activation
/// flickered, and every summon stole the foreground). Hiding is
/// explicit now: Esc, the summon hotkey again, a paste (subject to
/// pin mode and the 粘贴后关闭浮窗 setting), or a genuine outside
/// click watched by a low-level mouse hook for exactly the panel's
/// visible life (suspended while pinned, deferred while one of the
/// panel's own child interactions is open). Opened from the global
/// hotkey (default Alt+C), Win+V when taken over, the desktop card,
/// or settings — always through the coordinator's one singleton
/// instance. Closing only ever hides the panel; the coordinator
/// closes it for real at shutdown via
/// <see cref="CloseForShutdown"/>, so reopening is a plain Show
/// with no rebuild.
/// </summary>
public partial class ClipboardHistoryWindow : Window
{
    /// <summary>Gap between the mouse cursor and the panel's top-left corner, in physical pixels.</summary>
    private const int CursorOffsetPx = 8;

    private const int WmMouseActivate = 0x0021;
    private const int MaActivate = 1;
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
    private const int WmRButtonDown = 0x0204;

    private readonly ClipboardHistoryService _service;
    private readonly Button _pinModeButton;
    private bool _pinMode;
    private bool _realClose;

    /// <summary>
    /// The click-outside watch: a low-level mouse hook lives exactly
    /// as long as the panel is visible. The delegate is kept in a
    /// field — an unrooted hook callback would be collected and the
    /// hook would silently die.
    /// </summary>
    private NativeMethods.LowLevelMouseProc? _outsideClickHookProc;
    private nint _outsideClickHook;

    /// <summary>
    /// An outside press landed while a child interaction held the
    /// click-outside hide back. The hide falls due when the last
    /// child closes — that press is what dismissed it. A later
    /// press inside the family clears this again: a child closed
    /// through its own buttons never trips the deferred hide.
    /// </summary>
    private bool _outsidePressDeferred;

    // Manual drag state: where the press started (physical pixels)
    // and where the window stood then. DragMove is not used — it
    // needs an active window, and this panel is never activated by
    // a blank-area press.
    private bool _dragging;
    private int _dragStartCursorX;
    private int _dragStartCursorY;
    private double _dragStartLeft;
    private double _dragStartTop;

    /// <summary>
    /// How many of the panel's own child interactions are currently
    /// open (entry menus, the note editor, the group dialogs, the
    /// delete/clear confirmations, the image save dialog). While any
    /// is open, an outside press belongs to that interaction first,
    /// so the click-outside hide defers until it closes. The shared
    /// list view brackets every child it opens with
    /// Begin/EndChildInteraction.
    /// </summary>
    private int _childInteractionDepth;

    /// <summary>
    /// Set once the owner drags the panel somewhere by hand: for the
    /// rest of this run the panel reopens where it was left instead of
    /// jumping back to the mouse cursor. Session-level on purpose —
    /// a restart restores the follow-the-cursor behaviour.
    /// </summary>
    private bool _userDragged;

    internal ClipboardHistoryWindow(ClipboardHistoryService service)
    {
        _service = service;
        InitializeComponent();

        // The panel's own tools ride in the shared view's toolbar.
        // They are built here rather than declared inside the
        // control's HeaderTools property in XAML: a UserControl's
        // namescope will not register names for elements handed in
        // through a property element (MC3093).
        _pinModeButton = new Button
        {
            Style = (Style)FindResource("ClipHeaderToolStyle"),
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 14,
            Content = "\uE718",
            ToolTip = "置顶模式：粘贴条目后不关闭面板"
        };
        AutomationProperties.SetName(_pinModeButton, "置顶模式");
        _pinModeButton.Click += PinModeButton_Click;
        var closeButton = new Button
        {
            Style = (Style)FindResource("ClipHeaderToolStyle"),
            Content = "✕"
        };
        AutomationProperties.SetName(closeButton, "关闭剪贴板历史");
        closeButton.Click += CloseButton_Click;
        ListView.HeaderTools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _pinModeButton, closeButton }
        };

        ListView.Bind(_service);
        ListView.PasteCompleted += () =>
        {
            // A paste closes the panel — the quick-paste flow —
            // unless pin mode is on (the standing batch-paste
            // exception) or the owner turned 粘贴后关闭浮窗 off to
            // paste several entries in a row.
            if (!_pinMode && _service.CloseAfterPaste)
            {
                HidePanel();
            }
        };
        ListView.EscapeRequested += HidePanel;
        LostMouseCapture += (_, _) => _dragging = false;
    }

    internal void BeginChildInteraction() => _childInteractionDepth++;

    internal void EndChildInteraction()
    {
        if (_childInteractionDepth > 0)
        {
            _childInteractionDepth--;
        }
        // An outside press that landed while a child interaction
        // held the click-outside hide back falls due now: the child
        // it dismissed is gone, and with it the reason to keep the
        // panel up. Presses inside the family cleared the flag
        // again, so a child closed through its own buttons (the
        // note editor's save button, the save dialog's) never
        // trips this.
        if (_childInteractionDepth == 0 && _outsidePressDeferred)
        {
            _outsidePressDeferred = false;
            if (!_realClose && !_pinMode && IsVisible)
            {
                HidePanel();
            }
        }
    }

    /// <summary>
    /// Shows the panel ready for a fresh pick: the list resets its
    /// filters and preselects the first row, the window parks by the
    /// cursor — all before Show, so it never flashes at a stale
    /// position. Deliberately no Activate() and no search focus:
    /// the app the owner is working in keeps the foreground and its
    /// input state, and the paste a pick sends lands there.
    /// </summary>
    internal void ShowPanel()
    {
        ListView.ResetView();
        if (!_userDragged)
        {
            PlaceNearCursor();
        }
        _outsidePressDeferred = false;
        if (!IsVisible)
        {
            Show();
        }
        InstallOutsideClickHook();
    }

    internal void HidePanel()
    {
        RemoveOutsideClickHook();
        _outsidePressDeferred = false;
        _dragging = false;
        Hide();
    }

    /// <summary>Closes the singleton for real; only the coordinator's shutdown path calls this.</summary>
    internal void CloseForShutdown()
    {
        _realClose = true;
        RemoveOutsideClickHook();
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_realClose)
        {
            e.Cancel = true;
            HidePanel();
            return;
        }
        base.OnClosing(e);
    }

    // ------------------------------------------------------------------
    // Non-activation and the click-outside watch

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        // WS_EX_NOACTIVATE on top of ShowActivated=False: neither
        // showing the panel nor clicking it may take activation from
        // the owner's app. The message hook below carves out the
        // single exception — a press into a text box.
        var exStyle = NativeMethods.GetExStyleOf(handle);
        NativeMethods.SetWindowLongPtr(
            handle, NativeMethods.GwlExStyle, (nint)(exStyle | NativeMethods.WsExNoActivate));
        HwndSource.FromHwnd(handle)?.AddHook(WindowMessageHook);
    }

    private nint WindowMessageHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmMouseActivate && IsVisible)
        {
            // A press that lands in a text box (the search box)
            // activates the panel, so the owner can type the query;
            // every other press keeps the no-activate behaviour —
            // the click still reaches its control, the foreground
            // stays with the owner's app.
            var hit = VisualTreeHelper.HitTest(this, Mouse.GetPosition(this))?.VisualHit
                as DependencyObject;
            if (FindTextBox(hit) is { } textBox)
            {
                handled = true;
                // MA_ACTIVATE below activates the window, but the
                // handled flag short-circuits the standard sequence
                // that would also land keyboard focus in the box:
                // activation alone leaves focus wherever it was (the
                // list), and the query keystrokes fall into the
                // panel's keyboard flow instead of the edit — a real
                // press into the search box left it unfocused, and
                // only an explicit focus (UIA SetFocus) let typing
                // through. Post the focus move so it runs once the
                // activation this message grants has completed.
                //
                // The explicit focus alone was still not enough on a
                // real machine: WS_EX_NOACTIVATE outranks the
                // MA_ACTIVATE this hook returns, so the window never
                // truly becomes the foreground window — WPF logical
                // focus sits in the box (the caret blinks, UIA reads
                // HasKeyboardFocus=True) yet system keyboard input
                // keeps following the real foreground window, and
                // the query lands in the app behind the panel. UIA
                // SetFocus worked precisely because it also drags
                // the window to the foreground. So the posted action
                // forces the foreground first, then focuses the box:
                // this press is a deliberate edit entry — the one
                // moment the panel is allowed to take the foreground
                // at all.
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (IsVisible)
                    {
                        ForceForeground();
                        Keyboard.Focus(textBox);
                    }
                }));
                return MaActivate;
            }
        }
        return 0;
    }

    private static TextBoxBase? FindTextBox(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is TextBoxBase textBox)
            {
                return textBox;
            }
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    /// <summary>
    /// Makes the panel the real foreground window — the step
    /// MA_ACTIVATE cannot perform under WS_EX_NOACTIVATE. Only the
    /// search-box edit entry calls this: the press that triggers it
    /// is genuine user input aimed at this window, so the system
    /// normally grants the foreground transfer to a plain
    /// SetForegroundWindow. When the foreground lock still refuses,
    /// fall back to the standard AttachThreadInput transfer —
    /// briefly attach this thread's input queue to the current
    /// foreground thread's, set the foreground while attached, then
    /// detach — rather than leaving logical focus stranded in a
    /// window the keyboard does not follow. If even that fails the
    /// caller still applies Keyboard.Focus, which is exactly the
    /// previous behaviour, so nothing regresses.
    /// </summary>
    private void ForceForeground()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || DockNativeMethods.GetForegroundWindow() == handle)
        {
            return;
        }
        if (DockNativeMethods.SetForegroundWindow(handle)
            && DockNativeMethods.GetForegroundWindow() == handle)
        {
            return;
        }
        var foreground = DockNativeMethods.GetForegroundWindow();
        var foregroundThread = foreground != 0
            ? DockNativeMethods.GetWindowThreadProcessId(foreground, out _)
            : 0;
        var ourThread = DockNativeMethods.GetCurrentThreadId();
        var attached = foregroundThread != 0
            && foregroundThread != ourThread
            && DockNativeMethods.AttachThreadInput(ourThread, foregroundThread, true);
        try
        {
            DockNativeMethods.SetForegroundWindow(handle);
        }
        finally
        {
            if (attached)
            {
                DockNativeMethods.AttachThreadInput(ourThread, foregroundThread, false);
            }
        }
    }

    private void InstallOutsideClickHook()
    {
        if (_outsideClickHook != 0)
        {
            return;
        }
        _outsideClickHookProc = OutsideClickHookProc;
        _outsideClickHook = NativeMethods.SetWindowsHookEx(
            WhMouseLl, _outsideClickHookProc, NativeMethods.GetModuleHandle(null), 0);
    }

    private void RemoveOutsideClickHook()
    {
        if (_outsideClickHook != 0)
        {
            NativeMethods.UnhookWindowsHookEx(_outsideClickHook);
            _outsideClickHook = 0;
        }
        _outsideClickHookProc = null;
    }

    private nint OutsideClickHookProc(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && (wParam == WmLButtonDown || wParam == WmRButtonDown))
        {
            var info = Marshal.PtrToStructure<NativeMethods.MsLlHookStruct>(lParam);
            if (IsPanelFamilyPoint(info.PointX, info.PointY))
            {
                // The latest press intent is inside the family: an
                // outside press deferred by an open child is moot.
                // (A drag that starts here is likewise safe — the
                // hook only ever judges the press that starts a
                // gesture, never its path or its release outside.)
                _outsidePressDeferred = false;
            }
            else if (_pinMode || _realClose)
            {
                // Standing exceptions: never hide, nothing to defer.
            }
            else if (_childInteractionDepth > 0)
            {
                // A child interaction (menu, dialog) is open: this
                // press dismisses it first. Whether the panel also
                // goes is decided when the child closes — see
                // EndChildInteraction.
                _outsidePressDeferred = true;
            }
            else
            {
                // Never hide from inside the hook callback itself.
                Dispatcher.BeginInvoke(HidePanel);
            }
        }
        return NativeMethods.CallNextHookEx(_outsideClickHook, code, wParam, lParam);
    }

    /// <summary>
    /// Whether a physical point belongs to the panel's window
    /// family: the panel itself, or any window whose root owner is
    /// the panel — its context menus, the group dropdown, the
    /// preview's dialogs, the note/groups/confirm windows (all
    /// owned by the panel). The preview overlay itself is in-window
    /// and hit-tests as the panel. Pure hit test only: the pin-mode
    /// and child-interaction stand-downs live in the caller.
    /// </summary>
    private bool IsPanelFamilyPoint(int x, int y)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0)
        {
            return true;
        }
        var hit = NativeMethods.WindowFromPoint(
            new DockNativeMethods.NativePoint { X = x, Y = y });
        return hit != 0
            && DockNativeMethods.GetAncestor(hit, DockNativeMethods.GaRootOwner) == handle;
    }

    /// <summary>
    /// Parks the window next to the mouse cursor: top-left offset a few
    /// pixels right-down from the pointer, clamped into the work area
    /// of the monitor the cursor is on. All math happens in physical
    /// pixels and is converted back with that monitor's DPI scale, so
    /// multi-monitor and mixed-DPI setups land correctly.
    /// </summary>
    private void PlaceNearCursor()
    {
        if (!DockNativeMethods.GetCursorPos(out var cursor))
        {
            return;
        }
        var monitors = MonitorCatalog.GetAll();
        var monitor = monitors.FirstOrDefault(screen =>
                cursor.X >= screen.Bounds.Left && cursor.X < screen.Bounds.Right
                && cursor.Y >= screen.Bounds.Top && cursor.Y < screen.Bounds.Bottom)
            ?? monitors.FirstOrDefault();
        if (monitor is null)
        {
            return;
        }
        var scale = monitor.Dpi > 0 ? monitor.Dpi / 96d : 1d;
        var work = monitor.WorkingArea;
        var widthPx = Width * scale;
        var heightPx = Height * scale;
        var leftPx = Math.Clamp(
            cursor.X + CursorOffsetPx,
            work.Left,
            Math.Max(work.Left, work.Right - widthPx));
        var topPx = Math.Clamp(
            cursor.Y + CursorOffsetPx,
            work.Top,
            Math.Max(work.Top, work.Bottom - heightPx));
        Left = leftPx / scale;
        Top = topPx / scale;
    }

    // ------------------------------------------------------------------
    // Header tools (hosted in the shared view's toolbar)

    private void PinModeButton_Click(object sender, RoutedEventArgs e)
    {
        _pinMode = !_pinMode;
        _pinModeButton.Foreground = _pinMode
            ? (Brush)FindResource("ClipAccentBrush")
            : Brushes.White;
        _pinModeButton.Background = _pinMode
            ? (Brush)FindResource("ClipCardSelectedBrush")
            : Brushes.Transparent;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => HidePanel();

    // ------------------------------------------------------------------
    // Window dragging (blank parts of the header area)

    /// <summary>
    /// Pressing a blank part of the panel — the gaps around the
    /// search box, the tool buttons and the filter chips — drags the
    /// window, tracked by hand: DragMove needs an active window and
    /// a blank-area press never activates this one. The press is
    /// captured and the window follows the cursor until the release,
    /// wherever the path leads — the click-outside hook only judges
    /// the press that starts a gesture, and that press was inside
    /// the family, so a drag can never read as "clicked away".
    /// Presses that start on a control keep their own meaning;
    /// presses inside the list are the rows' drag-out gesture, never
    /// a window drag. A double press is not a drag either: it stays
    /// a panel-local gesture and never falls through to the desktop
    /// underneath (whose double-click toggles the widgets).
    /// </summary>
    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 1 || IsInteractiveSource(e.OriginalSource as DependencyObject))
        {
            return;
        }
        if (!DockNativeMethods.GetCursorPos(out var cursor))
        {
            return;
        }
        _dragging = true;
        _dragStartCursorX = cursor.X;
        _dragStartCursorY = cursor.Y;
        _dragStartLeft = Left;
        _dragStartTop = Top;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        if (!DockNativeMethods.GetCursorPos(out var cursor))
        {
            return;
        }
        // Same physical-pixel discipline as the placement code: the
        // delta is converted with the DPI scale of the monitor the
        // cursor is on right now, so a drag across mixed-DPI
        // monitors tracks the pointer instead of drifting.
        var scale = CursorMonitorScale();
        Left = _dragStartLeft + (cursor.X - _dragStartCursorX) / scale;
        Top = _dragStartTop + (cursor.Y - _dragStartCursorY) / scale;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging)
        {
            return;
        }
        _dragging = false;
        ReleaseMouseCapture();
        _userDragged = true;
    }

    /// <summary>The DPI scale (1 = 96 dpi) of the monitor the cursor is currently on.</summary>
    private static double CursorMonitorScale()
    {
        if (!DockNativeMethods.GetCursorPos(out var cursor))
        {
            return 1d;
        }
        var monitors = MonitorCatalog.GetAll();
        var monitor = monitors.FirstOrDefault(screen =>
                cursor.X >= screen.Bounds.Left && cursor.X < screen.Bounds.Right
                && cursor.Y >= screen.Bounds.Top && cursor.Y < screen.Bounds.Bottom)
            ?? monitors.FirstOrDefault();
        return monitor is { Dpi: > 0 } ? monitor.Dpi / 96d : 1d;
    }

    private static bool IsInteractiveSource(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase
                or TextBoxBase
                or Selector
                or ScrollBar
                or Thumb)
            {
                return true;
            }
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    /// <summary>
    /// Esc fallback for the rare case focus sits outside the list
    /// view (the view's own keyboard flow handles Esc whenever focus
    /// is inside it, including closing an open preview first).
    /// </summary>
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !ListView.IsPreviewOpen && !ListView.IsKeyboardFocusWithin)
        {
            HidePanel();
            e.Handled = true;
        }
    }
}
