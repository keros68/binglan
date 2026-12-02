using System.Text.Json.Serialization;
using BingLan.Core.Services;

namespace BingLan.Core.Models;

/// <summary>What kind of clipboard content a history entry holds.</summary>
public enum ClipboardHistoryEntryKind
{
    Text = 0,
    Image = 1,
    Files = 2,

    /// <summary>
    /// A web-page / rich-editor copy captured in its HTML form: the entry
    /// keeps the full "HTML Format" payload plus the plain-text rendering.
    /// Added after Files so history files written earlier keep meaning
    /// the same kinds by number.
    /// </summary>
    Html = 3,

    /// <summary>
    /// A document-editor copy captured in its RTF form: the entry keeps
    /// the full "Rich Text Format" payload plus the plain-text rendering.
    /// </summary>
    Rtf = 4
}

/// <summary>
/// One captured clipboard entry. Text entries keep the full text; image
/// entries keep a small thumbnail (base64 PNG, longest side 96 px) for the
/// list plus — on the host build — the original PNG on disk next to the
/// state file (see <see cref="ImageFileName"/>), so pasting an old
/// screenshot back returns the full-resolution picture; file entries keep
/// only the copied paths, never the files themselves.
/// </summary>
public sealed class ClipboardHistoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public ClipboardHistoryEntryKind Kind { get; set; } = ClipboardHistoryEntryKind.Text;

    /// <summary>
    /// Full text for text entries; the plain-text rendering for HTML and
    /// RTF entries (their rich payload lives in <see cref="RichContent"/>);
    /// null for image and file entries.
    /// </summary>
    public string? Text { get; set; }

    /// <summary>
    /// The rich payload for HTML entries (the clipboard's "HTML Format"
    /// data, header included, so it can be written back verbatim) and
    /// RTF entries (the "Rich Text Format" data). Null for other kinds
    /// and for entries captured before rich capture existed.
    /// </summary>
    public string? RichContent { get; set; }

    /// <summary>
    /// Friendly name of the application that put the content on the
    /// clipboard (its file description, falling back to the process
    /// name), captured when the entry was recorded; null when the owner
    /// could not be identified, and on entries from before source
    /// capture existed.
    /// </summary>
    public string? SourceName { get; set; }

    /// <summary>
    /// Base64 PNG of the source application's icon, extracted once per
    /// executable path and shared by its entries; null when no icon
    /// could be extracted.
    /// </summary>
    public string? SourceIconBase64 { get; set; }

    /// <summary>
    /// One-line preview shown in the list: the first line of the text, a
    /// short "图片 · 宽×高" label for image entries, or the first file
    /// name (with a count suffix) for file entries.
    /// </summary>
    public string Preview { get; set; } = string.Empty;

    /// <summary>Base64 PNG thumbnail for image entries; null otherwise.</summary>
    public string? ThumbnailBase64 { get; set; }

    /// <summary>
    /// File name (not a full path) of the original PNG stored under the
    /// data directory's clipboard-images folder for image entries on the
    /// host build; null when the original was never saved (older entries,
    /// or a save that failed). Repasting falls back to the session image
    /// and then to the thumbnail.
    /// </summary>
    public string? ImageFileName { get; set; }

    /// <summary>Copied file/folder paths for file entries; empty otherwise.</summary>
    public List<string> FilePaths { get; set; } = [];

    /// <summary>Content hash used for de-duplication (same content, one entry).</summary>
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>
    /// Pinned entries sort ahead of everything else and are the last to
    /// be evicted when the history overflows. Absent from history files
    /// written before pinning existed, where it reads back as false.
    /// </summary>
    public bool IsPinned { get; set; }

    /// <summary>
    /// Favourited entries are the owner's long-term keepsakes: they
    /// carry a star in the list, answer to the 收藏 filter chip and —
    /// like pinned entries — are protected from cap eviction. Unlike
    /// pinning, favouriting does not change the sort order. Absent
    /// from history files written before favourites existed, where it
    /// reads back as false.
    /// </summary>
    public bool IsFavorite { get; set; }

    /// <summary>
    /// A free-form note the owner attached to the entry from the
    /// entry menu. Shown under the entry's preview and matched by
    /// search. Null when the entry has no note (and on every entry
    /// written before notes existed).
    /// </summary>
    public string? Note { get; set; }

    /// <summary>
    /// Name of the custom group the entry belongs to (one of
    /// <see cref="ClipboardHistorySettings.Groups"/>), or null when
    /// the entry is ungrouped — the state of every entry written
    /// before groups existed.
    /// </summary>
    public string? GroupName { get; set; }

    public DateTime CapturedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// The category filter over the history list, shared by the panel
/// and the desktop card (both render the one shared list view). The
/// categories form a true partition (Schema 82): every entry falls
/// in exactly one of 文本 / 图片 / 文件 / 链接 — 文本 is the text
/// family (plain, HTML and RTF entries all read as text) whose body
/// is not a bare web address, and 链接 is the text family whose body
/// is one (see <see cref="ClipboardHistoryRules.IsUrlText"/>).
/// 收藏 and 置顶 are full members of the same single-select group:
/// the faces hold exactly one of these seven values at a time, so
/// picking 收藏 unpicks 全部 and picking 置顶 unpicks everything
/// else — no two chips are ever lit together. (An earlier build
/// stacked 收藏 / 置顶 as orthogonal range switches on top of the
/// category; the owner rejected the combinations outright, so the
/// stacking overloads are gone and this enum is the only filter
/// state there is.)
/// </summary>
public enum ClipboardKindFilter
{
    All = 0,
    Favorite = 1,
    Pinned = 2,
    Text = 3,
    Image = 4,
    Files = 5,

    /// <summary>Text-family entries whose whole body is a web address.</summary>
    Links = 6
}

/// <summary>
/// What activating an entry in the shared list view does (Schema 80,
/// modelled on EcoPaste's AutoPaste). The click family is split by
/// click count and by outcome: paste writes the entry back and sends
/// the paste keystroke to the window the owner was using; copy only
/// writes it back, leaving the paste to the owner. The keyboard flow
/// is deliberately outside this setting: Enter and the number keys
/// always paste.
/// </summary>
public enum ClipboardClickAction
{
    /// <summary>Clicks only select; nothing is written or pasted.</summary>
    None = 0,

    /// <summary>A single click pastes the entry.</summary>
    SingleClickPaste = 1,

    /// <summary>A double click pastes the entry (the default).</summary>
    DoubleClickPaste = 2,

    /// <summary>A single click writes the entry back to the clipboard.</summary>
    SingleClickCopy = 3,

    /// <summary>A double click writes the entry back to the clipboard.</summary>
    DoubleClickCopy = 4
}

/// <summary>
/// Clipboard-history preferences. These live in widgets.json; the history
/// entries themselves are written to clipboard-history.json (and image
/// originals to the clipboard-images folder) only when
/// <see cref="PersistHistory"/> is on — on the host build that defaults to
/// on, so the history survives restarts (see
/// <see cref="ClipboardHistoryRules"/>).
/// </summary>
public sealed class ClipboardHistorySettings
{
    public const int DefaultMaxEntries = 1000;
    public const int MinMaxEntries = 10;
    public const int MaxMaxEntries = 1000;

    /// <summary>Whether the listener records clipboard changes at all.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How many entries the history keeps (10–1000, default 1000).</summary>
    public int MaxEntries { get; set; } = DefaultMaxEntries;

    /// <summary>
    /// Whether entries are written to disk next to widgets.json. On by
    /// default on the host build: history then survives restarts. Off:
    /// history lives only in memory and is gone when BingLan exits.
    /// </summary>
    public bool PersistHistory { get; set; } = true;

    // --------------------------------------------------------------
    // Capture shaping (Schema 79, modelled on EcoPaste's 采集 page):
    // per-kind switches, size caps and a format priority. Defaults:
    // everything recorded, generous caps, and (since Schema 81)
    // EcoPaste's priority order — files and images first.

    /// <summary>Whether plain-text copies are recorded.</summary>
    public bool CaptureText { get; set; } = true;

    /// <summary>Whether copies offering an HTML form are recorded (as HTML entries).</summary>
    public bool CaptureHtml { get; set; } = true;

    /// <summary>Whether copies offering an RTF form are recorded (as RTF entries).</summary>
    public bool CaptureRtf { get; set; } = true;

    /// <summary>Whether copied images are recorded.</summary>
    public bool CaptureImages { get; set; } = true;

    /// <summary>Whether copied files/folders are recorded.</summary>
    public bool CaptureFiles { get; set; } = true;

    /// <summary>
    /// Largest text-family payload (plain text, HTML or RTF) recorded,
    /// in megabytes; 0 means no limit. Default 4.
    /// </summary>
    public int MaxTextSizeMB { get; set; } = 4;

    /// <summary>
    /// Largest image (as encoded PNG bytes) recorded, in megabytes;
    /// 0 means no limit. Default 100.
    /// </summary>
    public int MaxImageSizeMB { get; set; } = 100;

    /// <summary>
    /// When one copy offers several formats, the first kind in this
    /// list that is enabled, present and within its size cap is the one
    /// stored. Normalized on load: every kind appears exactly once.
    /// The default order is EcoPaste's (Schema 81): files and images
    /// first, so copying files in Explorer stores a file entry rather
    /// than the file-name text the same copy also offers. A priority
    /// the owner already rearranged is stored in the state file and
    /// is never rewritten by the new default.
    /// </summary>
    public List<ClipboardHistoryEntryKind> FormatPriority { get; set; } =
    [
        ClipboardHistoryEntryKind.Files,
        ClipboardHistoryEntryKind.Image,
        ClipboardHistoryEntryKind.Html,
        ClipboardHistoryEntryKind.Rtf,
        ClipboardHistoryEntryKind.Text
    ];

    /// <summary>
    /// Whether the desktop clipboard card is shown. Turning it off
    /// hides only the card; the listener, the panel and the hotkeys
    /// keep working. Distinct from the card's own session hide.
    /// </summary>
    public bool ShowDesktopCard { get; set; } = true;

    /// <summary>
    /// Whether Win+V is intercepted to open the BingLan clipboard
    /// panel instead of the Windows clipboard-history panel. Off by
    /// default: the system shortcut keeps its system meaning until the
    /// owner opts in.
    /// </summary>
    public bool TakeOverWinV { get; set; }

    /// <summary>
    /// The custom group roster (Schema 80): the names an entry's
    /// <see cref="ClipboardHistoryEntry.GroupName"/> may point at, in
    /// the owner's order. Groups are pure organisation — an entry
    /// belongs to at most one, and deleting a group only unassigns
    /// its entries. Normalized on load (trimmed, non-empty,
    /// de-duplicated ignoring case).
    /// </summary>
    public List<string> Groups { get; set; } = [];

    /// <summary>
    /// What clicking an entry does in the panel and on the desktop
    /// card (Schema 80). Defaults to double-click paste — the
    /// EcoPaste behaviour the owner asked for — so state files
    /// written before the setting existed (where the field is
    /// absent) read back with the new default, not the old
    /// single-click paste. Out-of-range values normalize back to
    /// the default.
    /// </summary>
    public ClipboardClickAction ClickAction { get; set; } = ClipboardClickAction.DoubleClickPaste;

    // --------------------------------------------------------------
    // Display + deletion guards (Schema 81, closing the EcoPaste
    // diff-report gaps SHOW-07 / ACT-08): the image band's height
    // cap, and a graded delete protection — ordinary deletions ask
    // first, and the owner's long-term keepsakes (favourites and
    // pins) cannot be deleted by hand at all until the owner
    // explicitly allows it, mirroring the eviction protection the
    // cap trim already gives them.

    public const int DefaultImageMaxHeightPx = 64;
    public const int MinImageMaxHeightPx = 16;
    public const int MaxImageMaxHeightPx = 400;

    /// <summary>
    /// Tallest band an image entry may occupy in the list, in
    /// pixels (EcoPaste's image_max_height). The picture's own
    /// aspect ratio decides the height within this cap; the picture
    /// itself is always shown whole. Default 64.
    /// </summary>
    public int ImageMaxHeightPx { get; set; } = DefaultImageMaxHeightPx;

    /// <summary>
    /// Whether deleting an entry (menu or Delete key) asks for
    /// confirmation first. On by default.
    /// </summary>
    public bool ConfirmDelete { get; set; } = true;

    /// <summary>
    /// Whether favourited entries may be deleted by hand at all.
    /// Off by default: favourites are protected, the delete action
    /// is disabled for them.
    /// </summary>
    public bool AllowDeleteFavorites { get; set; }

    /// <summary>
    /// Whether pinned entries may be deleted by hand at all. Off by
    /// default: pins are protected, the delete action is disabled
    /// for them.
    /// </summary>
    public bool AllowDeletePinned { get; set; }

    // --------------------------------------------------------------
    // Compact-face size (Schema 82): how many entries the desktop
    // card's standing (unexpanded) face shows. Until now this was a
    // hard-coded three in the shared list view; the owner asked for
    // the number itself in the clipboard settings.

    public const int DefaultCompactDisplayCount = 3;
    public const int MinCompactDisplayCount = 1;
    public const int MaxCompactDisplayCount = 10;

    /// <summary>
    /// How many entries the desktop card shows while unexpanded
    /// (its compact face). The panel always shows the full filtered
    /// list. Default 3 — the count the compact face has always used —
    /// clamped to 1–10 on load.
    /// </summary>
    public int CompactDisplayCount { get; set; } = DefaultCompactDisplayCount;

    // --------------------------------------------------------------
    // Panel paste behaviour (no schema bump: a purely additive key,
    // absent from older state files, where it reads back as the
    // default below).

    /// <summary>
    /// Whether the floating panel closes itself after a pick pastes.
    /// On by default — the long-standing quick-paste flow: pick,
    /// paste, panel gone. Off: the panel stays up after a paste so
    /// the owner can paste the next entry (or the same one again)
    /// without re-summoning it, and leaves via Esc, the summon
    /// hotkey or a click outside instead. Pin mode keeps the panel
    /// open regardless of this setting. The desktop card never
    /// closes on a paste either way.
    /// </summary>
    public bool CloseAfterPaste { get; set; } = true;
}
