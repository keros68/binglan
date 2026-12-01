using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// Clipboard-history card: the desktop face of the history owned by
/// <see cref="ClipboardHistoryService"/>. The list itself is the
/// shared <see cref="ClipboardListView"/> — the very control the
/// standalone panel renders — so rows, menus, search, filters,
/// groups, preview and drag-out are one implementation, never two.
/// Collapsed, the control is in compact mode (newest three entries,
/// no filter chrome); expanding flips the same control to the full
/// mode and grows the window by a fixed delta. There is only ever
/// one list in the card: the old layout kept a compact list and an
/// expanded list stacked in two rows, so with few entries the same
/// entry showed twice with a gap between them. The expanded height
/// is a temporary peek in the roll-call card's sense: it is never
/// written into the saved placement, so a restart can never
/// resurrect the card as an empty tall shell.
/// </summary>
public partial class ClipboardWidgetWindow : WidgetWindowBase
{
    /// <summary>
    /// How much taller the window gets while expanded: room for the
    /// toolbar, the filter row and a panel-sized stretch of list.
    /// Kept as one constant so <see cref="CaptureState"/> can take
    /// exactly the same amount back out of the saved placement.
    /// </summary>
    private const double ExpandedGrowth = 260;

    private readonly ClipboardHistoryService _service;
    private readonly DispatcherTimer _changeTimer;
    private bool _isSyncingTitle;
    private bool _expanded;
    private double _expandedDelta;

    internal ClipboardWidgetWindow(ClipboardWidgetState state, ClipboardHistoryService service)
    {
        State = state;
        _service = service;
        InitializeComponent();
        DataContext = state;
        ApplyAppearance(state.Appearance);
        ApplyPlacement(state.Placement, state.IsLocked);
        WidgetCornerRadius = state.CornerRadius;

        TitleEditor.Text = state.Title;
        ListView.Bind(_service);
        ListView.Compact = true;
        // The compact face's height follows its content: the view
        // measures the rows it shows and reports the difference, so
        // the 显示数量 setting resizes the card the moment it is
        // saved (the saved placement's height no longer freezes the
        // count at whatever it was when the card was first placed).
        // While expanded the peek owns the height; the fit resumes
        // on collapse. The work-area clamp is a coarse guard for a
        // very tall count on a short screen — and it must clamp the
        // position as well as the height: a card parked low on the
        // screen otherwise grows straight through the bottom edge,
        // taking its footer row (and last entries) off-screen.
        ListView.CompactHeightDeltaChanged += delta =>
        {
            if (_expanded)
            {
                return;
            }
            var workArea = SystemParameters.WorkArea;
            var fitted = Math.Clamp(
                Height + delta,
                MinHeight,
                Math.Max(MinHeight, workArea.Height));
            if (Math.Abs(fitted - Height) > 0.5)
            {
                Height = fitted;
            }
            ClampIntoWorkArea(workArea);
        };
        RefreshCount();

        _changeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(400)
        };
        _changeTimer.Tick += (_, _) =>
        {
            _changeTimer.Stop();
            var previousTitle = State.Title;
            CommitTitle();
            NotifyStateChanged();
            if (!string.Equals(previousTitle, State.Title, StringComparison.Ordinal))
            {
                NotifyTitleChanged();
            }
        };

        _service.HistoryChanged += OnHistoryChanged;
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                RefreshCount();
                ListView.RefreshView();
            }
        };

        // Same deal as the roll-call detail layer: while expanded the
        // card holds the front, losing activation must not sink it.
        Deactivated += (_, _) =>
        {
            if (_expanded)
            {
                BringDetailToFront();
            }
        };
    }

    /// <summary>
    /// Pulls the live window back inside the primary work area after
    /// a compact height fit, shifting it by exactly the overshoot:
    /// bottom overflow moves the card up, a top above the work area
    /// moves it down, and the horizontal axis is clamped the same
    /// way for symmetry. The fitted height itself is never touched —
    /// only the position gives. The base class hears the move
    /// (LocationChanged → PlacementChanged), so the clamped spot is
    /// what a later <see cref="CaptureState"/> persists: the card
    /// reopens where it was last fully visible, which is precisely
    /// the point of the clamp. Compact path only; the expanded peek
    /// and the panel keep their own placement logic.
    /// </summary>
    private void ClampIntoWorkArea(Rect workArea)
    {
        // The Height property leads: in the same dispatch that set
        // it, ActualHeight can still hold the pre-layout value and
        // would leave the card short of the full correction.
        var width = double.IsFinite(Width) ? Width : ActualWidth;
        var height = double.IsFinite(Height) ? Height : ActualHeight;
        if (!double.IsFinite(Left) || !double.IsFinite(Top)
            || !double.IsFinite(width) || !double.IsFinite(height)
            || width <= 0 || height <= 0)
        {
            return;
        }
        var left = Math.Clamp(
            Left, workArea.Left, Math.Max(workArea.Left, workArea.Right - width));
        var top = Math.Clamp(
            Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - height));
        if (Math.Abs(left - Left) > 0.5)
        {
            Left = left;
        }
        if (Math.Abs(top - Top) > 0.5)
        {
            Top = top;
        }
    }

    public ClipboardWidgetState State { get; }

    /// <summary>Whether the full list is currently open. The coordinator
    /// reads this when it re-stacks the cards, mirroring the roll-call
    /// card: the expanded card must end the pass at the front.</summary>
    public bool IsDetailExpanded => _expanded;

    /// <summary>Set by the coordinator: opens the standalone history panel.</summary>
    internal Action? PanelOpenRequested { get; set; }

    protected override TextBox? TitleEditorBox => TitleEditor;

    public override bool ApplyWidgetTitle(string? title, IEnumerable<string>? otherSameKindTitles = null)
    {
        var committed = WidgetTitleRules.CommitUniqueTitle(
            title,
            EditableWidgetTitleKind.Clipboard,
            otherSameKindTitles ?? SameKindOtherTitles?.Invoke());
        var changed = !string.Equals(State.Title, committed, StringComparison.Ordinal);
        State.Title = committed;
        if (!string.Equals(TitleEditor.Text, committed, StringComparison.Ordinal))
        {
            _isSyncingTitle = true;
            try
            {
                TitleEditor.Text = committed;
            }
            finally
            {
                _isSyncingTitle = false;
            }
        }
        if (changed)
        {
            NotifyStateChanged();
            NotifyTitleChanged();
        }
        return changed;
    }

    protected override void CommitTitleEdit()
    {
        var previousTitle = State.Title;
        CommitNow();
        _isSyncingTitle = true;
        try
        {
            TitleEditor.Text = State.Title;
        }
        finally
        {
            _isSyncingTitle = false;
        }
        if (!string.Equals(previousTitle, State.Title, StringComparison.Ordinal))
        {
            NotifyTitleChanged();
        }
    }

    protected override void OnLockChanged(bool locked) => State.IsLocked = locked;

    protected override void OnClosed(EventArgs e)
    {
        _service.HistoryChanged -= OnHistoryChanged;
        _changeTimer.Stop();
        base.OnClosed(e);
    }

    public void CaptureState()
    {
        CommitTitle();
        CopyPlacementTo(State.Placement);
        if (_expanded)
        {
            // The saved placement describes the collapsed card; the
            // expanded list is a temporary peek, not the standing size —
            // the roll-call card's fix, so a restart never restores a
            // tall empty shell.
            State.Placement.Height = Math.Max(MinHeight, State.Placement.Height - _expandedDelta);
        }
        State.CornerRadius = WidgetCornerRadius;
    }

    /// <summary>Sets the timed auto-hide delay (minutes, 0 disables) and persists it.</summary>
    public void SetAutoHideMinutes(int minutes)
    {
        if (State.AutoHideMinutes == minutes)
        {
            return;
        }
        State.AutoHideMinutes = minutes;
        NotifyStateChanged();
    }

    /// <summary>
    /// The settings page can clear the history behind the card's back;
    /// this re-reads the live list and persists through the coordinator.
    /// </summary>
    public void RefreshAfterExternalEdit()
    {
        RefreshCount();
        ListView.RefreshView();
        NotifyStateChanged();
    }

    // ------------------------------------------------------------------
    // Expansion (the roll-call detail layer's pattern)

    public void SetDetailExpanded(bool expanded)
    {
        if (_expanded == expanded)
        {
            if (expanded)
            {
                ListView.RefreshView();
            }
            return;
        }
        _expanded = expanded;
        ExpandToggle.Content = expanded ? "收起" : "展开";
        AutomationProperties.SetName(ExpandToggle, expanded ? "收起剪贴板历史" : "展开剪贴板历史");
        if (expanded)
        {
            // Suspend the desktop-layer pin before raising, or the pin
            // rewrites the raise in the window proc (roll-call's lesson).
            IsDesktopLayerPinSuspended = true;
            ListView.Compact = false;
            _expandedDelta = ExpandedGrowth;
            Height = Math.Max(MinHeight, Height + _expandedDelta);
            BringDetailToFront();
            ListView.FocusSearch();
        }
        else
        {
            ListView.Compact = true;
            Height = Math.Max(MinHeight, Height - _expandedDelta);
            _expandedDelta = 0;
            LeaveDetailFront();
            IsDesktopLayerPinSuspended = false;
            SendToBack();
        }
    }

    /// <summary>
    /// While the full list is open it must sit above the neighbouring
    /// cards, so the window promotes itself into the topmost band for
    /// exactly as long as it is open. The coordinator calls this again
    /// after its stacking passes, whose ordinary-band lifts would
    /// otherwise demote the window mid-pass.
    /// </summary>
    internal void BringDetailToFront()
    {
        if (WindowHandle is var handle && handle != 0)
        {
            NativeMethods.SetWindowPos(
                handle,
                DockNativeMethods.HwndTopmost,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
        }
    }

    /// <summary>Undoes <see cref="BringDetailToFront"/> when the list closes.</summary>
    private void LeaveDetailFront()
    {
        if (WindowHandle is var handle && handle != 0)
        {
            NativeMethods.SetWindowPos(
                handle,
                DockNativeMethods.HwndNoTopmost,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
        }
    }

    // ------------------------------------------------------------------
    // Face events

    private void OnHistoryChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshCount);
            return;
        }
        RefreshCount();
    }

    private void RefreshCount()
    {
        var count = _service.Entries.Count;
        CountText.Text = count > 0 ? $"共 {count} 条" : string.Empty;
    }

    private void HideButton_Click(object sender, RoutedEventArgs e) => RequestHide();

    private void TitleEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded && !_isSyncingTitle)
        {
            _changeTimer.Stop();
            _changeTimer.Start();
        }
    }

    private void ExpandToggle_Click(object sender, RoutedEventArgs e) =>
        SetDetailExpanded(!_expanded);

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        // The same 清空 confirmation as everywhere else: favourites
        // and pins survive unless the owner ticks them in.
        ClipboardClearWindow.Run(this, _service);
        RefreshCount();
    }

    private void PanelButton_Click(object sender, RoutedEventArgs e) =>
        PanelOpenRequested?.Invoke();

    private void CommitNow()
    {
        _changeTimer.Stop();
        CommitTitle();
        NotifyStateChanged();
    }

    private void CommitTitle() =>
        ClipboardWidgetService.CommitTitle(State, TitleEditor.Text, SameKindOtherTitles?.Invoke());
}
