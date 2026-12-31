using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using BingLan.Core.Services;

namespace BingLan.Core.Models;

public enum DesktopGroupCategory
{
    None,
    Applications,
    Folders,
    Files
}

/// <summary>How a group of file boxes shows its members.</summary>
public enum FileBoxGroupLayout
{
    Tabs,
    Sections
}

/// <summary>How a box shows its mappings: tiles with big icons, or a compact one-line list.</summary>
public enum FileBoxViewMode
{
    Tiles,
    List
}

public sealed class WindowPlacement
{
    public double Left { get; set; } = 92;
    public double Top { get; set; } = 92;
    public double Width { get; set; } = 286;
    public double Height { get; set; } = 336;

    /// <summary>
    /// Where the card last sat on each arrangement of monitors, so plugging a second
    /// screen back in puts the card where it was on that arrangement.
    /// </summary>
    public List<DisplayLayoutPlacement> DisplayLayouts { get; set; } = [];

    /// <summary>
    /// Optional monitor-relative DIP bounds for secondary-display cards so switching monitor
    /// arrangement (left/right, negative Y) or DPI restores exact screen-local layout.
    /// Null on primary-screen cards so single-screen JSON adds zero bytes.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MonitorLocalPlacement? MonitorLocal { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary>Monitor-relative DIP bounds and normalized work-area anchors.</summary>
public sealed class MonitorLocalPlacement
{
    public double LocalLeftDip { get; set; }
    public double LocalTopDip { get; set; }
    public double WidthDip { get; set; }
    public double HeightDip { get; set; }
    public double AnchorX { get; set; }
    public double AnchorY { get; set; }
    public double SourceWorkWidthDip { get; set; }
    public double SourceWorkHeightDip { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary>The work area at the time the card was placed, in physical pixels.</summary>
public sealed record DisplayLayoutSource(string ScreenId, int Left, int Top, int Right, int Bottom, uint Dpi);

/// <summary>The card's bounds, in physical pixels, on one arrangement of monitors.</summary>
public sealed class DisplayLayoutPlacement
{
    public string Layout { get; set; } = string.Empty;
    // An initial capture may still be followed by a matching pre-upgrade resolution.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsAutomatic { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DisplayLayoutSource? Source { get; set; }
    public int Left { get; set; }
    public int Top { get; set; }
    public int Right { get; set; }
    public int Bottom { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class WidgetAppearanceState
{
    private string _backgroundColor = WidgetAppearanceRules.DefaultBackgroundColor;
    private double _backgroundOpacity = WidgetAppearanceRules.DefaultBackgroundOpacity;
    private string _headerColor = WidgetAppearanceRules.DefaultHeaderColor;
    private double _headerOpacity = WidgetAppearanceRules.DefaultHeaderOpacity;
    private string _textColor = WidgetAppearanceRules.DefaultTextColor;
    private string _titleFontFamily = WidgetAppearanceRules.DefaultTitleFontFamily;

    public string BackgroundColor
    {
        get => _backgroundColor;
        set => _backgroundColor = WidgetAppearanceRules.CoerceBackgroundColor(value);
    }

    public double BackgroundOpacity
    {
        get => _backgroundOpacity;
        set => _backgroundOpacity = WidgetAppearanceRules.CoerceBackgroundOpacity(value);
    }

    public string HeaderColor
    {
        get => _headerColor;
        set => _headerColor = WidgetAppearanceRules.CoerceHeaderColor(value);
    }

    public double HeaderOpacity
    {
        get => _headerOpacity;
        set => _headerOpacity = WidgetAppearanceRules.CoerceHeaderOpacity(value);
    }

    public string TextColor
    {
        get => _textColor;
        set => _textColor = WidgetAppearanceRules.CoerceTextColor(value);
    }

    public string TitleFontFamily
    {
        get => _titleFontFamily;
        set => _titleFontFamily = WidgetAppearanceRules.CoerceTitleFontFamily(value);
    }

    public bool TitleFontBold { get; set; } = WidgetAppearanceRules.DefaultTitleFontBold;

    public bool TitleFontItalic { get; set; } = WidgetAppearanceRules.DefaultTitleFontItalic;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class TodoWidgetState
{
    private double _fontScale = 1d;
    private double _cornerRadius = WidgetAppearanceRules.DefaultCornerRadius;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = WidgetTitleRules.DefaultTodoTitle;
    public bool HideCompleted { get; set; }

    /// <summary>The font of the card's text; null keeps the app's interface font.</summary>
    public string? FontFamily { get; set; }

    public double FontScale
    {
        get => _fontScale;
        set => _fontScale = DesktopExperienceRules.CoerceFontScale(value);
    }

    /// <summary>Whether the card shows the five-week calendar view instead of today's list.</summary>
    public bool WeeklyView { get; set; }

    /// <summary>How many weeks (1-5) the weekly calendar window spans; the
    /// renderer and the store both clamp, so hand-edited files stay sane.</summary>
    public int WeeklyWeekCount { get; set; } = 4;

    /// <summary>Whether the weekly calendar starts each row on Sunday instead of Monday.</summary>
    public bool WeekStartsOnSunday { get; set; }

    /// <summary>
    /// Whether incomplete to-dos from earlier calendar days automatically carry over into
    /// today's list until completed or deleted. On by default; cards saved earlier keep their stored choice.
    /// </summary>
    public bool CarryOverIncomplete { get; set; } = true;

    /// <summary>
    /// Whether newly enabled to-do deadline reminders default to playing the soft chime.
    /// Defaults to false so reminders stay silent until the user explicitly opts in.
    /// </summary>
    public bool DefaultReminderSound { get; set; }

    /// <summary>Whether the card is folded up to its title bar.</summary>
    public bool IsCollapsed { get; set; }

    /// <summary>The height to unfold to, in DIPs; 0 while it has never been folded.</summary>
    public double ExpandedHeight { get; set; }

    /// <summary>
    /// The size, in DIPs, the card had when it last left the today list, so switching
    /// back from the calendar returns to it. 0 while the list has not been left yet.
    /// </summary>
    public double ListWidth { get; set; }

    /// <inheritdoc cref="ListWidth"/>
    public double ListHeight { get; set; }

    /// <summary>The size, in DIPs, the card had when it last left the calendar; 0 until then.</summary>
    public double WeeklyWidth { get; set; }

    /// <inheritdoc cref="WeeklyWidth"/>
    public double WeeklyHeight { get; set; }

    public bool IsLocked { get; set; }
    public WidgetAppearanceState Appearance { get; set; } = new();
    public double CornerRadius
    {
        get => _cornerRadius;
        set => _cornerRadius = WidgetAppearanceRules.CoerceCornerRadius(value);
    }
    public WindowPlacement Placement { get; set; } = new();
    public List<TodoItemState> Items { get; set; } = [];

    /// <summary>
    /// Stable hardware monitor key owning this card; null belongs to the primary screen.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScreenKey { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary>Whether an entry is a checkable to-do, a calendar event, or a countdown.</summary>
public enum TodoItemKind
{
    Todo = 0,
    Event = 1,
    Countdown = 2
}

public sealed class TodoItemState : INotifyPropertyChanged
{
    private string _text = "";
    private bool _isCompleted;
    private DateTime? _date;
    private TodoItemKind _kind;
    private TimeOnly? _time;
    private bool _isPersistent;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Text
    {
        get => _text;
        set
        {
            if (_text == value)
            {
                return;
            }
            _text = value;
            OnPropertyChanged();
        }
    }
    public bool IsCompleted
    {
        get => _isCompleted;
        set
        {
            if (_isCompleted == value)
            {
                return;
            }
            _isCompleted = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CountdownLabel));
            OnPropertyChanged(nameof(DeadlineDateLabel));
            OnPropertyChanged(nameof(HasActiveReminder));
            OnPropertyChanged(nameof(IsDueSoon));
        }
    }
    public int Order { get; set; }

    /// <summary>
    /// The calendar day this entry sits on in both the weekly view and today list.
    /// Null is reserved for legacy data awaiting migration. Stored as an
    /// Unspecified-kind midnight so the JSON round trip keeps
    /// the same ticks even when the file moves between time zones.
    /// </summary>
    public DateTime? Date
    {
        get => _date;
        set
        {
            _date = value is { } date
                ? DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified)
                : null;
            OnPropertyChanged(nameof(CountdownLabel));
        }
    }

    /// <summary>
    /// Remaining time for an open to-do with a deadline or a standalone countdown.
    /// </summary>
    [JsonIgnore]
    public string? CountdownLabel => TodoService.CountdownLabel(this, DateTime.Now);

    private DateTime? _deadlineDate;
    private TimeOnly? _deadlineTime;
    private bool _reminderEnabled;
    private bool _reminderSound;
    private DateTime? _reminderSnoozeUntil;
    private DateTime? _reminderAcknowledgedFor;

    /// <summary>Optional local calendar deadline, independent of the entry's calendar placement.</summary>
    public DateTime? DeadlineDate
    {
        get => _deadlineDate;
        set
        {
            _deadlineDate = value is { } date
                ? DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified) : null;
            RefreshCountdownLabel();
        }
    }

    /// <summary>Optional local time of the deadline; null means a calendar-day countdown.</summary>
    public TimeOnly? DeadlineTime
    {
        get => _deadlineTime;
        set
        {
            _deadlineTime = value is { } time ? new TimeOnly(time.Hour, time.Minute) : null;
            RefreshCountdownLabel();
        }
    }

    /// <summary>
    /// Whether a timed deadline fires a non-activating corner reminder when reached.
    /// Defaults to false; requires both <see cref="DeadlineDate"/> and <see cref="DeadlineTime"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReminderEnabled
    {
        get => _reminderEnabled;
        set
        {
            if (_reminderEnabled == value)
            {
                return;
            }
            _reminderEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasActiveReminder));
            OnPropertyChanged(nameof(DeadlineDescription));
        }
    }

    /// <summary>
    /// Whether an armed reminder plays the soft in-memory chime when reached. Defaults to false.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReminderSound
    {
        get => _reminderSound;
        set
        {
            if (_reminderSound == value)
            {
                return;
            }
            _reminderSound = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DeadlineDescription));
        }
    }

    /// <summary>Optional local snooze target time after the user postpones a fired reminder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? ReminderSnoozeUntil
    {
        get => _reminderSnoozeUntil;
        set
        {
            var normalized = value is { } dt ? DateTime.SpecifyKind(dt, DateTimeKind.Unspecified) : (DateTime?)null;
            if (_reminderSnoozeUntil == normalized)
            {
                return;
            }
            _reminderSnoozeUntil = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasActiveReminder));
            OnPropertyChanged(nameof(DeadlineDescription));
        }
    }

    /// <summary>Local trigger timestamp last acknowledged by the user, preventing repeat alerts on restart.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? ReminderAcknowledgedFor
    {
        get => _reminderAcknowledgedFor;
        set
        {
            var normalized = value is { } dt ? DateTime.SpecifyKind(dt, DateTimeKind.Unspecified) : (DateTime?)null;
            if (_reminderAcknowledgedFor == normalized)
            {
                return;
            }
            _reminderAcknowledgedFor = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasActiveReminder));
            OnPropertyChanged(nameof(DeadlineDescription));
        }
    }

    /// <summary>Concise formatted calendar date (and optional clock time) paired with <see cref="CountdownLabel"/>.</summary>
    [JsonIgnore]
    public string? DeadlineDateLabel => TodoService.DeadlineDateLabel(this, DateTime.Now);

    /// <summary>Whether this entry currently has an unacknowledged timed reminder pending.</summary>
    [JsonIgnore]
    public bool HasActiveReminder => TodoReminderRules.GetTargetTriggerTime(this) is not null;

    /// <summary>Whether this entry has any deadline or target date set.</summary>
    [JsonIgnore]
    public bool HasDeadline => DeadlineDate is not null;

    [JsonIgnore]
    public string? DeadlineDescription => DeadlineDate is { } date
        ? $"{(Kind == TodoItemKind.Countdown ? "目标" : "截止")}：{date:yyyy-MM-dd}" +
            (DeadlineTime is { } time ? $" {time:HH:mm}（本机时间）" : "") +
            (HasActiveReminder
                ? (ReminderSound ? " · 已开到点响铃提醒" : " · 已开到点提醒")
                : "")
        : null;

    /// <summary>
    /// Whether the entry is a checkable to-do, an untickable calendar event, or an
    /// untickable day countdown.
    /// </summary>
    public TodoItemKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value)
            {
                return;
            }
            _kind = value;
            OnPropertyChanged();
            RefreshCountdownLabel();
        }
    }

    /// <summary>The event's optional time of day; to-dos do not use it.</summary>
    public TimeOnly? Time
    {
        get => _time;
        set
        {
            if (_time == value)
            {
                return;
            }
            _time = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Whether this to-do stays visible in today's list across calendar days until completed,
    /// without needing a deadline. Only applies when <see cref="Kind"/> is <see cref="TodoItemKind.Todo"/>.
    /// </summary>
    public bool IsPersistent
    {
        get => _isPersistent;
        set
        {
            if (_isPersistent == value)
            {
                return;
            }
            _isPersistent = value;
            OnPropertyChanged();
        }
    }

    /// <summary>When the entry was created; null for entries made before dates were tracked.</summary>
    public DateTimeOffset? CreatedDate { get; set; }

    /// <summary>When the entry was last marked complete; null while it is open.</summary>
    public DateTimeOffset? CompletedDate { get; set; }

    /// <summary>
    /// Files or folders this entry links to, as full local paths, so a long-running
    /// piece of work keeps its documents one click away. Local only: links are never
    /// uploaded and never leave the machine in a theme package.
    /// </summary>
    public ObservableCollection<string> LinkedPaths { get; set; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    /// <summary>Whether an open to-do's deadline is close enough to surface in the list.</summary>
    [JsonIgnore]
    public bool IsDueSoon => TodoService.IsDueSoon(this, DateTime.Now);

    /// <summary>
    /// Refreshes clock-derived bindings without changing persisted state.
    /// </summary>
    public void RefreshCountdownLabel()
    {
        OnPropertyChanged(nameof(CountdownLabel));
        OnPropertyChanged(nameof(DeadlineDateLabel));
        OnPropertyChanged(nameof(DeadlineDescription));
        OnPropertyChanged(nameof(HasDeadline));
        OnPropertyChanged(nameof(HasActiveReminder));
        OnPropertyChanged(nameof(IsDueSoon));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public enum FileBoxEdgeDockSide
{
    Left = 1,
    Right = 2
}

public sealed class FileBoxState
{
    public bool IsUnclaimedDesktop { get; set; }

    private double _cornerRadius = WidgetAppearanceRules.DefaultCornerRadius;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = WidgetTitleRules.DefaultFileBoxTitle;
    public DesktopGroupCategory DesktopCategory { get; set; }

    /// <summary>
    /// File types this box collects when the desktop is organised, as lower-case
    /// extensions such as ".pdf". Empty with <see cref="CollectFolders"/> off means the
    /// box takes no part in organising, unless it is one of the original category boxes.
    /// </summary>
    public List<string> CollectExtensions { get; set; } = [];

    /// <summary>Paths manually removed from this box; automatic desktop collection skips them.</summary>
    public List<string> AutoCollectExcludedPaths { get; set; } = [];

    /// <summary>Whether this box collects desktop folders when the desktop is organised.</summary>
    public bool CollectFolders { get; set; }

    /// <summary>Whether the box is folded up to its title bar.</summary>
    public bool IsCollapsed { get; set; }

    /// <summary>Whether an expanded box folds back after the pointer leaves.</summary>
    public bool AutoCollapse { get; set; }

    /// <summary>Whether hovering the collapsed title bar unfolds the box automatically. Off by default.</summary>
    public bool HoverExpand { get; set; }

    /// <summary>Whether the title stays at the bottom while this box expands upward. Off by default.</summary>
    public bool ExpandUpward { get; set; }

    /// <summary>
    /// Idle delay in seconds before an expanded box folds back when <see cref="AutoCollapse"/> is on.
    /// Null keeps the default 5-second delay for existing profiles.
    /// </summary>
    public double? AutoCollapseDelaySeconds { get; set; }

    /// <summary>
    /// Whether this box stays fully transparent while idle and reveals smoothly when the pointer
    /// or a file drag enters its bounds. Off by default.
    /// </summary>
    public bool HideWhenIdle { get; set; }

    /// <summary>
    /// Delay in seconds after the pointer leaves before an idle-hidden box fades back out.
    /// Null keeps the default 0.5-second delay.
    /// </summary>
    public double? IdleHideDelaySeconds { get; set; }

    /// <summary>
    /// Optional group identifier when multiple file boxes are combined into one tabbed window.
    /// Null means a standalone file box.
    /// </summary>
    public Guid? GroupId { get; set; }

    /// <summary>Zero-based tab order inside the group when <see cref="GroupId"/> is set.</summary>
    public int TabOrder { get; set; }

    /// <summary>Whether this box is the active tab in its group.</summary>
    public bool IsActiveTab { get; set; }

    /// <summary>
    /// When grouped, whether hovering a tab in the vertical tab strip switches to it without clicking.
    /// Off by default; synced across members of the same group.
    /// </summary>
    public bool HoverSwitchTabs { get; set; }

    /// <summary>
    /// How a group shows its members: null or <see cref="FileBoxGroupLayout.Tabs"/> keeps the
    /// vertical tab strip, <see cref="FileBoxGroupLayout.Sections"/> stacks every member as a
    /// section in one box. Synced across the group; null on a standalone box, so groups made
    /// before sections existed stay tabbed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FileBoxGroupLayout? GroupLayout { get; set; }

    /// <summary>Whether this member's section is folded to its header in the section layout.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsSectionCollapsed { get; set; }

    /// <summary>Whether mappings show as tiles or as a compact list; tiles by default.</summary>
    public FileBoxViewMode ViewMode { get; set; }

    /// <summary>Whether the title bar uses the smaller compact height and font; standard size by default.</summary>
    public bool CompactTitle { get; set; }

    /// <summary>How large the tile view draws icons; the standard size by default.</summary>
    public IconSizeLevel IconSize { get; set; }

    /// <summary>The height to unfold to, in DIPs; 0 while it has never been folded.</summary>
    public double ExpandedHeight { get; set; }

    /// <summary>
    /// Optional outer screen edge (Left/Right) this box docks to as a 6 DIP accent strip.
    /// Machine-local nullable fields (never exported in themes; null keeps normal free placement).
    /// </summary>
    public FileBoxEdgeDockSide? EdgeDockSide { get; set; }

    /// <summary>Vertical offset along the docked monitor's work area in DIPs.</summary>
    public double? EdgeDockOffsetDip { get; set; }

    /// <summary>Device name of the monitor this box docks to; falls back if disconnected.</summary>
    public string? EdgeDockMonitorDeviceName { get; set; }

    /// <summary>Whether this box is hidden from the desktop while keeping its mappings and settings.</summary>
    public bool IsHidden { get; set; }

    public bool IsLocked { get; set; }
    public WidgetAppearanceState Appearance { get; set; } = new();
    public double CornerRadius
    {
        get => _cornerRadius;
        set => _cornerRadius = WidgetAppearanceRules.CoerceCornerRadius(value);
    }
    public WindowPlacement Placement { get; set; } = new()
    {
        Left = 432,
        Top = 92,
        Width = 366,
        Height = 306
    };
    public List<FileMappingState> Items { get; set; } = [];

    /// <summary>
    /// A folder whose contents this box shows read-only instead of its own mappings; null for
    /// a normal box. Such a box keeps no mappings, takes no part in organising and is never
    /// merged into a group. Machine-local: boxes are not part of theme packs.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceFolder { get; set; }

    /// <summary>Whether a folder box lists the newest entries first instead of by name.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SourceFolderNewestFirst { get; set; }

    /// <summary>
    /// Stable hardware monitor key owning this box; null belongs to the primary screen.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScreenKey { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class FileMappingState
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Path { get; set; } = "";
    public string? Title { get; set; }
    public int Order { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
