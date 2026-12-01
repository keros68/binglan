using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Services;

/// <summary>
/// In-process clipboard-history listener. It owns a lightweight Win32
/// message-only window (the same shape as <see cref="GlobalHotkeyHost"/>)
/// and registers it with AddClipboardFormatListener, so no extra process
/// or polling loop is needed: Windows posts WM_CLIPBOARDUPDATE whenever
/// the clipboard changes.
///
/// Host-build behaviour (see also <see cref="ClipboardHistoryRules.PrivacyNotice"/>):
/// text, images and copied files are all recorded — nothing tries to
/// recognise passwords or keys. One copy offering several formats is
/// stored once, in the form the settings' format priority picks
/// (HTML/RTF copies keep their rich payload and paste back rich), and
/// every entry remembers which application put it on the clipboard.
/// With persistence on (the default) the entries are written to
/// clipboard-history.json and image originals to the clipboard-images
/// folder next to it, so the history survives restarts; with
/// persistence off it lives only in this process's memory.
/// Picking an entry pastes it straight into the window the owner was
/// using: a WinEvent hook remembers the last foreground window outside
/// this process, and the pick writes the entry back, pulls that window
/// forward and sends it Ctrl+V.
/// </summary>
internal sealed class ClipboardHistoryService : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private static readonly nint HwndMessage = new(-3);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(nint hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(nint hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    private const uint EventSystemForeground = 0x0003;
    private const uint WineventOutOfContext = 0x0000;

    private delegate void WinEventDelegate(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWinEventHook(
        uint eventMin,
        uint eventMax,
        nint hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(nint hWinEventHook);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern nint GetClipboardOwner();

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public nint HIcon;
        public int IIcon;
        public uint DwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string SzDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string SzTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        ref ShFileInfo psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    private const uint ShgfiIcon = 0x00000100;
    private const uint ShgfiLargeIcon = 0x00000000;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, Input[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    // The union must span the largest INPUT member (MOUSEINPUT, 32 bytes
    // on x64): with only KEYBDINPUT inside, Marshal.SizeOf<Input>() comes
    // out as 32 instead of the native 40 and SendInput rejects every call
    // with ERROR_INVALID_PARAMETER — the paste silently never happens.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public KeyboardInput Keyboard;

        [FieldOffset(0)]
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    private const uint InputKeyboard = 1;
    private const uint KeyEventKeyUp = 0x0002;
    private const ushort VkControl = 0x11;
    private const ushort VkV = 0x56;

    private readonly HwndSource _source;
    private readonly List<ClipboardHistoryEntry> _entries = [];
    private readonly Dictionary<Guid, BitmapSource> _sessionImages = [];
    private readonly Dictionary<string, (string? Name, string? IconBase64)> _sourceCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly WinEventDelegate _foregroundHookCallback;
    private readonly nint _foregroundHook;
    private ClipboardHistorySettings _settings = new();
    private int _maxEntries = ClipboardHistorySettings.DefaultMaxEntries;
    private string? _imagesDirectory;
    private nint _lastExternalForeground;
    private bool _listening;

    /// <summary>
    /// The clipboard sequence number left by this service's own
    /// latest write-back (repaste / plain-text paste). The listener
    /// compares every update against it: a matching sequence is our
    /// own write coming back as a notification — however many
    /// notifications one write produces — and is never re-captured,
    /// so a pasted entry keeps its original source and time. (The
    /// one-shot flag this replaces was eaten by the first of the two
    /// notifications a single SetDataObject can raise; the second
    /// then re-recorded the pasted entry as a fresh BingLan copy.)
    /// </summary>
    private uint _ownWriteSequence;
    private bool _disposed;

    internal ClipboardHistoryService()
    {
        var parameters = new HwndSourceParameters("BingLanClipboardHistory")
        {
            ParentWindow = HwndMessage,
            WindowStyle = 0,
            Width = 0,
            Height = 0
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);

        // Remember the window the owner is actually working in, so a pick
        // from the card or the panel can paste straight back into it.
        // Events for this process's own windows (the card, the panel, the
        // settings window) are ignored on purpose.
        _foregroundHookCallback = OnForegroundChanged;
        _foregroundHook = SetWinEventHook(
            EventSystemForeground,
            EventSystemForeground,
            0,
            _foregroundHookCallback,
            0,
            0,
            WineventOutOfContext);
    }

    /// <summary>Raised after the history list changes (add, clear, reseed).</summary>
    internal event Action? HistoryChanged;

    /// <summary>
    /// Raised after the group roster changes (a group created,
    /// renamed or deleted). The roster lives in widgets.json, so the
    /// coordinator answers this by scheduling a state save; entry
    /// changes ride <see cref="HistoryChanged"/> as usual.
    /// </summary>
    internal event Action? GroupsChanged;

    internal IReadOnlyList<ClipboardHistoryEntry> Entries => _entries;

    /// <summary>The custom group roster, in the owner's order.</summary>
    internal IReadOnlyList<string> Groups => ClipboardHistoryRules.NormalizeGroups(_settings.Groups);

    internal bool IsListening => _listening;

    /// <summary>
    /// Points the service at the data directory: image originals are kept
    /// as PNG files in its clipboard-images subfolder. The coordinator
    /// calls this once, before seeding.
    /// </summary>
    internal void ConfigureStorage(string dataDirectory)
    {
        _imagesDirectory = Path.Combine(dataDirectory, "clipboard-images");
    }

    /// <summary>Seeds the in-memory list from persisted entries at startup.</summary>
    internal void Seed(IEnumerable<ClipboardHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries.Clear();
        _sessionImages.Clear();
        foreach (var entry in entries)
        {
            _entries.Add(entry);
        }
        // A group an entry points at must exist in the roster, or the
        // group filter and the move-to-group menu could never reach
        // it (a hand-edited history file is the realistic way this
        // happens). Union the names in; the settings object is the
        // state file's own instance, so the union persists with it.
        foreach (var entry in _entries)
        {
            ClipboardHistoryRules.AddGroup(_settings, entry.GroupName);
        }
        PruneOrphanImages();
        HistoryChanged?.Invoke();
    }

    /// <summary>
    /// Adopts the owner's settings object (the same instance the state
    /// file holds): the entry cap, the Enabled switch and the whole
    /// capture shaping — per-kind switches, size caps, format priority.
    /// The settings page mutates that object and calls this to apply.
    /// </summary>
    internal void SyncSettings(ClipboardHistorySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ClipboardHistoryRules.NormalizeSettings(settings);
        _settings = settings;
        _maxEntries = settings.MaxEntries;
        SyncEnabled(settings.Enabled);
        // A lowered cap applies at once, not at the next capture:
        // the trim evicts the oldest unprotected entries first
        // (favourites and pins keep their protection), exactly as
        // an add over the cap would; the orphan sweep then drops
        // the image files of whatever the trim removed.
        var countBeforeTrim = _entries.Count;
        ClipboardHistoryRules.Trim(_entries, _maxEntries);
        if (_entries.Count != countBeforeTrim)
        {
            PruneOrphanImages();
        }
        // Display-shaping settings (the image band cap, the compact
        // face's entry count) are read by the faces at rebuild time;
        // raising the change signal here makes a settings edit land
        // on the open faces at once instead of at the next capture.
        HistoryChanged?.Invoke();
    }

    /// <summary>
    /// The owner's click-activation choice, read live by the shared
    /// list view on every press: the settings page mutates the adopted
    /// settings object in place, so a change applies to the very next
    /// click without rebinding anything.
    /// </summary>
    internal ClipboardClickAction ClickAction => _settings.ClickAction;

    /// <summary>
    /// The image band's height cap, read live by the shared list
    /// view on every rebuild (see
    /// <see cref="ClipboardHistorySettings.ImageMaxHeightPx"/>).
    /// </summary>
    internal int ImageMaxHeightPx => _settings.ImageMaxHeightPx;

    /// <summary>
    /// How many entries the desktop card's compact face shows, read
    /// live by the shared list view on every rebuild (see
    /// <see cref="ClipboardHistorySettings.CompactDisplayCount"/>).
    /// </summary>
    internal int CompactDisplayCount => _settings.CompactDisplayCount;

    /// <summary>Whether an allowed deletion asks for confirmation first (the owner's 删除确认 switch).</summary>
    internal bool ConfirmDelete => _settings.ConfirmDelete;

    /// <summary>
    /// Whether the floating panel closes after a paste (the owner's
    /// 粘贴后关闭浮窗 switch), read live by the panel on every pick:
    /// the settings page mutates the adopted settings object in
    /// place, so a change applies to the very next paste.
    /// </summary>
    internal bool CloseAfterPaste => _settings.CloseAfterPaste;

    /// <summary>
    /// Whether this entry may be deleted by hand under the graded
    /// delete protection: favourites and pins are protected unless
    /// the owner allowed deleting them in settings.
    /// </summary>
    internal bool CanDelete(ClipboardHistoryEntry entry) =>
        ClipboardHistoryRules.CanDelete(entry, _settings);

    /// <summary>Starts or stops listening, following the owner's Enabled switch.</summary>
    private void SyncEnabled(bool enabled)
    {
        if (_disposed)
        {
            return;
        }
        if (enabled && !_listening && _source.Handle != 0)
        {
            _listening = AddClipboardFormatListener(_source.Handle);
        }
        else if (!enabled && _listening && _source.Handle != 0)
        {
            RemoveClipboardFormatListener(_source.Handle);
            _listening = false;
        }
    }

    /// <summary>Writes the entry back to the clipboard so the owner can paste it (Ctrl+V).</summary>
    internal void Repaste(ClipboardHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var sequenceBefore = GetClipboardSequenceNumber();
        try
        {
            if (entry.Kind == ClipboardHistoryEntryKind.Html && entry.RichContent is not null)
            {
                // Rich entries paste back rich: the original format plus
                // the plain text, so both web editors and plain fields
                // get the form they understand.
                var data = new DataObject();
                data.SetData(DataFormats.Html, entry.RichContent);
                if (entry.Text is not null)
                {
                    data.SetText(entry.Text, TextDataFormat.UnicodeText);
                }
                Clipboard.SetDataObject(data, copy: true);
            }
            else if (entry.Kind == ClipboardHistoryEntryKind.Rtf && entry.RichContent is not null)
            {
                var data = new DataObject();
                data.SetData(DataFormats.Rtf, entry.RichContent);
                if (entry.Text is not null)
                {
                    data.SetText(entry.Text, TextDataFormat.UnicodeText);
                }
                Clipboard.SetDataObject(data, copy: true);
            }
            else if (entry.Kind is ClipboardHistoryEntryKind.Text
                    or ClipboardHistoryEntryKind.Html
                    or ClipboardHistoryEntryKind.Rtf
                && entry.Text is not null)
            {
                Clipboard.SetText(entry.Text);
            }
            else if (entry.Kind == ClipboardHistoryEntryKind.Files && entry.FilePaths.Count > 0)
            {
                var paths = new StringCollection();
                paths.AddRange([.. entry.FilePaths]);
                Clipboard.SetFileDropList(paths);
            }
            else if (entry.Kind == ClipboardHistoryEntryKind.Image)
            {
                var image = GetImageForRepaste(entry);
                if (image is not null)
                {
                    Clipboard.SetImage(image);
                }
            }
            // Claim the write as our own: the listener skips every
            // update that still carries this sequence number, so the
            // pasted entry is never re-captured as a new copy. When
            // nothing was actually written the sequence is unchanged
            // and no claim is made.
            var sequenceAfter = GetClipboardSequenceNumber();
            if (sequenceAfter != sequenceBefore)
            {
                _ownWriteSequence = sequenceAfter;
            }
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ExternalException)
        {
            // The clipboard is owned by another app right now; the entry
            // stays in history and the owner can try again.
        }
    }

    /// <summary>
    /// The paste half of a pick, split from the write-back: the
    /// faces call this AFTER the write-back and after their shell
    /// has had its chance to close, so the order is write back →
    /// hide → short beat → foreground pull → Ctrl+V into the last
    /// window the owner was using outside this process. When no
    /// such window is known (or it is gone), the entry is simply
    /// left on the clipboard. The panel no longer has to be the
    /// foreground window for this to land: a non-activating panel
    /// never took the foreground from the target, and the pull
    /// inside covers the paths where it did (the panel activated
    /// for search typing, the desktop card).
    /// </summary>
    internal void PasteToLastExternalWindow()
    {
        // The beat that lets the shell finish disappearing before
        // the keys land in the target window.
        Thread.Sleep(80);
        PasteIntoLastExternalWindow();
    }

    /// <summary>
    /// Writes the entry's plain-text form back to the clipboard
    /// without pasting (the menu's 复制为纯文本): a text entry copies
    /// its text, a file entry copies its paths one per line. Image
    /// entries have no plain-text form; false is returned and nothing
    /// is written. The write is claimed like every other write-back,
    /// so the listener never re-captures it.
    /// </summary>
    internal bool RepastePlainText(ClipboardHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var text = ClipboardHistoryRules.PlainTextFor(entry);
        if (text is null)
        {
            return false;
        }
        var sequenceBefore = GetClipboardSequenceNumber();
        try
        {
            Clipboard.SetText(text);
            var sequenceAfter = GetClipboardSequenceNumber();
            if (sequenceAfter != sequenceBefore)
            {
                _ownWriteSequence = sequenceAfter;
            }
            return true;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ExternalException)
        {
            return false;
        }
    }

    /// <summary>Pins or unpins an entry and re-sorts the list (pinned first).</summary>
    internal void SetPinned(ClipboardHistoryEntry entry, bool pinned)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (ClipboardHistoryRules.SetPinned(_entries, entry, pinned))
        {
            HistoryChanged?.Invoke();
        }
    }

    /// <summary>Deletes one entry (and its on-disk image, via the orphan sweep).</summary>
    internal void Remove(ClipboardHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_entries.Remove(entry))
        {
            PruneOrphanImages();
            HistoryChanged?.Invoke();
        }
    }

    /// <summary>
    /// Stars or unstars an entry. Favourites are the owner's long-term
    /// keepsakes: they answer to the 收藏 filter and, like pins, are
    /// protected from cap eviction — but they keep their place in the
    /// time order.
    /// </summary>
    internal void SetFavorite(ClipboardHistoryEntry entry, bool favorite)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsFavorite == favorite)
        {
            return;
        }
        entry.IsFavorite = favorite;
        HistoryChanged?.Invoke();
    }

    /// <summary>Attaches (or, with blank text, clears) the owner's note on an entry.</summary>
    internal void SetNote(ClipboardHistoryEntry entry, string? note)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var normalized = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (string.Equals(entry.Note, normalized, StringComparison.Ordinal))
        {
            return;
        }
        entry.Note = normalized;
        HistoryChanged?.Invoke();
    }

    /// <summary>
    /// Moves an entry into a group (null/blank moves it out). A name
    /// the roster does not hold yet joins the roster first, so an
    /// entry can never point at a group that does not exist.
    /// </summary>
    internal void SetGroup(ClipboardHistoryEntry entry, string? groupName)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var normalized = ClipboardHistoryRules.NormalizeGroupName(groupName);
        var rosterChanged = normalized is not null
            && ClipboardHistoryRules.AddGroup(_settings, normalized);
        if (!string.Equals(entry.GroupName, normalized, StringComparison.Ordinal))
        {
            entry.GroupName = normalized;
            HistoryChanged?.Invoke();
        }
        if (rosterChanged)
        {
            GroupsChanged?.Invoke();
        }
    }

    /// <summary>Creates a group in the roster; false when the name is blank or taken.</summary>
    internal bool CreateGroup(string? name)
    {
        if (!ClipboardHistoryRules.AddGroup(_settings, name))
        {
            return false;
        }
        GroupsChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Renames a group; its entries follow to the new name. False when
    /// the rename is not possible (blank name, missing group, or the
    /// new name belongs to another group).
    /// </summary>
    internal bool RenameGroup(string? oldName, string? newName)
    {
        if (!ClipboardHistoryRules.RenameGroup(_settings, _entries, oldName, newName))
        {
            return false;
        }
        HistoryChanged?.Invoke();
        GroupsChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Deletes a group; its entries become ungrouped and are never
    /// deleted themselves. False when nothing changed.
    /// </summary>
    internal bool DeleteGroup(string? name)
    {
        if (!ClipboardHistoryRules.RemoveGroup(_settings, _entries, name))
        {
            return false;
        }
        HistoryChanged?.Invoke();
        GroupsChanged?.Invoke();
        return true;
    }

    private void PasteIntoLastExternalWindow()
    {
        var target = _lastExternalForeground;
        if (target == 0 || !IsWindow(target))
        {
            return;
        }
        try
        {
            if (!SetForegroundWindow(target))
            {
                return;
            }
            // Give the window its beat to take focus before the keys land.
            Thread.Sleep(100);
            var inputs = new[]
            {
                KeyInput(VkControl, keyUp: false),
                KeyInput(VkV, keyUp: false),
                KeyInput(VkV, keyUp: true),
                KeyInput(VkControl, keyUp: true)
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        }
        catch (Exception exception) when (exception is InvalidOperationException or ExternalException)
        {
            // Pasting is a convenience on top of the clipboard write; a
            // failed focus switch must never surface as an error.
        }
    }

    private static Input KeyInput(ushort virtualKey, bool keyUp) => new()
    {
        Type = InputKeyboard,
        Union = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                VirtualKey = virtualKey,
                Flags = keyUp ? KeyEventKeyUp : 0
            }
        }
    };

    private void OnForegroundChanged(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (hwnd == 0)
        {
            return;
        }
        GetWindowThreadProcessId(hwnd, out var processId);
        if (processId != (uint)Environment.ProcessId)
        {
            _lastExternalForeground = hwnd;
        }
    }

    internal void Clear() => Clear(includeFavorites: true, includePinned: true);

    /// <summary>
    /// Clears the history, sparing the protected keepsakes the owner
    /// did not opt into clearing: favourites survive unless
    /// <paramref name="includeFavorites"/>, pins unless
    /// <paramref name="includePinned"/> (the 清空 confirmation's two
    /// checkboxes; every clear entry point routes through it).
    /// </summary>
    internal void Clear(bool includeFavorites, bool includePinned)
    {
        ClipboardHistoryRules.ClearEntries(_entries, includeFavorites, includePinned);
        // The sweep also drops the session images of removed entries.
        PruneOrphanImages();
        HistoryChanged?.Invoke();
    }

    /// <summary>
    /// Saves an image entry's picture to <paramref name="path"/> (the
    /// menu's 图片另存为): the stored original is copied verbatim when
    /// it exists; otherwise the best in-memory image is encoded to
    /// PNG. False when the entry holds no image or the write failed.
    /// </summary>
    internal bool SaveImageCopyTo(ClipboardHistoryEntry entry, string path)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Kind != ClipboardHistoryEntryKind.Image)
        {
            return false;
        }
        try
        {
            var original = OriginalImagePath(entry);
            if (original is not null)
            {
                File.Copy(original, path, overwrite: true);
                return true;
            }
            var image = GetImageForRepaste(entry);
            var bytes = image is null ? null : EncodePng(image);
            if (bytes is null)
            {
                return false;
            }
            File.WriteAllBytes(path, bytes);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or InvalidOperationException)
        {
            return false;
        }
    }

    internal List<ClipboardHistoryEntry> Snapshot() => [.. _entries];

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (_foregroundHook != 0)
        {
            UnhookWinEvent(_foregroundHook);
        }
        if (_listening && _source.Handle != 0)
        {
            RemoveClipboardFormatListener(_source.Handle);
            _listening = false;
        }
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    private BitmapSource? GetImageForRepaste(ClipboardHistoryEntry entry)
    {
        // Best copy first: the original PNG on disk, then the image kept
        // for this session, then the list thumbnail.
        if (_imagesDirectory is not null
            && !string.IsNullOrWhiteSpace(entry.ImageFileName))
        {
            var fromDisk = LoadImageFromDisk(Path.Combine(_imagesDirectory, entry.ImageFileName));
            if (fromDisk is not null)
            {
                return fromDisk;
            }
        }
        if (_sessionImages.TryGetValue(entry.Id, out var full))
        {
            return full;
        }
        if (string.IsNullOrWhiteSpace(entry.ThumbnailBase64))
        {
            return null;
        }
        try
        {
            var bytes = Convert.FromBase64String(entry.ThumbnailBase64);
            return LoadImageFromBytes(bytes);
        }
        catch (Exception exception) when (exception is FormatException or NotSupportedException)
        {
            return null;
        }
    }

    private static BitmapSource? LoadImageFromDisk(
        string path,
        int decodePixelWidth = 0,
        bool preservePixelFormat = false)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            // Read fully, then decode from memory: the file is never
            // held open, so a later prune/rewrite can never collide
            // with a lingering decoder lock.
            return LoadImageFromBytes(File.ReadAllBytes(path), decodePixelWidth, preservePixelFormat);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static BitmapImage? LoadImageFromBytes(
        byte[] bytes,
        int decodePixelWidth = 0,
        bool preservePixelFormat = false)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (preservePixelFormat)
            {
                // Keep the file's own pixel format (straight-alpha
                // BGRA for a PNG) instead of WPF's default conversion
                // to premultiplied Pbgra32. The conversion matters for
                // the broken zero-alpha form: premultiplying by a zero
                // alpha destroys the RGB before the classifier can see
                // a picture was ever there, so the rescue in
                // FlattenZeroAlpha can only read it as blank.
                image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
            }
            if (decodePixelWidth > 0)
            {
                // Decode at display size: a 100 MB screenshot must not
                // land in memory at full resolution just to fill a card.
                image.DecodePixelWidth = decodePixelWidth;
            }
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The image a list face should show for an entry, resolved down
    /// the fallback chain: the original PNG on disk first (decoded at
    /// display width), then the stored thumbnail, then null — the
    /// caller renders a placeholder block, never a blank band. The
    /// chain matters because thumbnails written by the first host
    /// build can be blank (see <see cref="MakeThumbnail"/>), while the
    /// originals next to them are intact. Both decodes preserve the
    /// stored pixel format: the default WPF decode premultiplies a
    /// zero-alpha file's RGB away (see <see cref="LoadImageFromBytes"/>),
    /// which is why the <see cref="FlattenZeroAlpha"/> rescue behind
    /// this method can only work on a format-preserved decode.
    /// </summary>
    internal BitmapSource? LoadEntryImage(ClipboardHistoryEntry entry, int decodePixelWidth = 720)
    {
        if (entry.Kind != ClipboardHistoryEntryKind.Image)
        {
            return null;
        }
        if (_imagesDirectory is not null
            && !string.IsNullOrWhiteSpace(entry.ImageFileName))
        {
            var fromDisk = LoadImageFromDisk(
                Path.Combine(_imagesDirectory, entry.ImageFileName),
                decodePixelWidth,
                preservePixelFormat: true);
            if (fromDisk is not null)
            {
                return FlattenZeroAlpha(fromDisk);
            }
        }
        if (string.IsNullOrWhiteSpace(entry.ThumbnailBase64))
        {
            return null;
        }
        try
        {
            var thumbnail = LoadImageFromBytes(
                Convert.FromBase64String(entry.ThumbnailBase64),
                decodePixelWidth,
                preservePixelFormat: true);
            return thumbnail is null ? null : FlattenZeroAlpha(thumbnail);
        }
        catch (Exception exception) when (exception is FormatException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Rescues the broken image form where the picture sits in RGB but
    /// every alpha byte is zero — some applications (WeChat image
    /// copies are the verified case) hand over a bitmap whose alpha
    /// was never written, and the PNG round-trip preserves the zeros,
    /// so WPF faithfully renders the entry fully transparent: a blank
    /// card. When <see cref="ClipboardImageRules.ClassifyBgra32"/>
    /// proves that exact shape, the pixels are re-issued with the
    /// alpha forced opaque. Honest transparency (any non-zero alpha
    /// anywhere, e.g. a PNG icon) and genuinely empty images pass
    /// through untouched, as does every format without an alpha
    /// channel to break. Applied on the way in (capture) so new
    /// originals and thumbnails are stored clean, and on the way out
    /// (<see cref="LoadEntryImage"/>) so entries already on disk show
    /// their picture again.
    /// </summary>
    private static BitmapSource FlattenZeroAlpha(BitmapSource source)
    {
        try
        {
            var bgra = source;
            if (source.Format == PixelFormats.Pbgra32)
            {
                // Work on straight alpha: converting a materialised
                // copy keeps the classifier's reading honest (a
                // premultiplied zero-alpha source has already lost its
                // RGB and classifies as blank, never falsely rescued).
                bgra = new FormatConvertedBitmap(
                    MaterializePixels(source),
                    PixelFormats.Bgra32,
                    null,
                    0);
            }
            else if (source.Format != PixelFormats.Bgra32)
            {
                return source;
            }
            var width = Math.Max(1, bgra.PixelWidth);
            var height = Math.Max(1, bgra.PixelHeight);
            var stride = width * 4;
            var pixels = new byte[stride * height];
            bgra.CopyPixels(pixels, stride, 0);
            if (!ClipboardImageRules.TryFlattenZeroAlpha(pixels, width, height, stride))
            {
                return source;
            }
            var flattened = BitmapSource.Create(
                width,
                height,
                source.DpiX,
                source.DpiY,
                PixelFormats.Bgra32,
                null,
                pixels,
                stride);
            flattened.Freeze();
            return flattened;
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            return source;
        }
    }

    /// <summary>Full path of an image entry's original PNG when it exists on disk; null otherwise.</summary>
    internal string? OriginalImagePath(ClipboardHistoryEntry entry)
    {
        if (_imagesDirectory is null
            || string.IsNullOrWhiteSpace(entry.ImageFileName))
        {
            return null;
        }
        var path = Path.Combine(_imagesDirectory, entry.ImageFileName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>The fullest image available for handing to another app (drag-out): original, session image, thumbnail.</summary>
    internal BitmapSource? LoadBestImage(ClipboardHistoryEntry entry) => GetImageForRepaste(entry);

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate)
        {
            handled = true;
            OnClipboardUpdate();
        }
        return 0;
    }

    /// <summary>
    /// Backoff between capture retries when the clipboard is
    /// momentarily busy (another application holds it open): three
    /// more attempts at 15 / 35 / 75 ms before the copy is given up
    /// on (EcoPaste's schedule). Without them a busy clipboard meant
    /// the copy was lost for good — the content did not change
    /// afterwards, so no further notification ever arrived.
    /// </summary>
    private static readonly int[] CaptureRetryDelaysMs = [15, 35, 75];

    private void OnClipboardUpdate()
    {
        var sequence = GetClipboardSequenceNumber();
        if (sequence != 0 && sequence == _ownWriteSequence)
        {
            // Our own write-back coming back as a notification — one
            // write can raise more than one, and every one of them is
            // skipped: a pasted entry is never re-captured, so it
            // keeps the source and time of the copy the owner made.
            return;
        }
        // Any other sequence is a genuinely new clipboard state; the
        // own-write claim has served its purpose.
        _ownWriteSequence = 0;
        if (!TryCaptureClipboard())
        {
            _ = RetryCaptureAsync(sequence);
        }
    }

    private bool TryCaptureClipboard()
    {
        try
        {
            CaptureClipboard();
            return true;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ExternalException)
        {
            // Clipboard busy or in an unexpected format right now.
            return false;
        }
    }

    /// <summary>
    /// Retries a failed capture on the backoff schedule, off the UI
    /// thread while waiting and back on it for the read itself. A
    /// retry only runs while the clipboard still carries the state
    /// that failed: once the sequence moves on, that newer state
    /// brings its own notification and its own capture, and reading
    /// late for the old one could only record stale content.
    /// </summary>
    private async Task RetryCaptureAsync(uint sequence)
    {
        foreach (var delay in CaptureRetryDelaysMs)
        {
            await Task.Delay(delay).ConfigureAwait(false);
            if (_disposed)
            {
                return;
            }
            var done = false;
            var stale = false;
            try
            {
                await _source.Dispatcher.InvokeAsync(() =>
                {
                    if (_disposed)
                    {
                        stale = true;
                        return;
                    }
                    var current = GetClipboardSequenceNumber();
                    if (sequence != 0 && current != 0 && current != sequence)
                    {
                        stale = true;
                        return;
                    }
                    if (sequence != 0 && current == sequence && sequence == _ownWriteSequence)
                    {
                        // Our own write-back landed in the meantime;
                        // its notification path owns this state.
                        stale = true;
                        return;
                    }
                    done = TryCaptureClipboard();
                });
            }
            catch (Exception exception) when (exception is TaskCanceledException or InvalidOperationException)
            {
                // The dispatcher is going away (shutdown); the retry
                // simply ends with the process.
                return;
            }
            if (done || stale)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Reads the clipboard once, inventories the formats it offers and
    /// stores the single form the settings' priority picks (see
    /// <see cref="ClipboardHistoryRules.PickCaptureFormat"/>): a browser
    /// copy lands as an HTML entry with its plain-text rendering, a
    /// Notepad copy as a text entry, and a format blocked by its kind
    /// switch or size cap simply yields to the next priority.
    /// </summary>
    private void CaptureClipboard()
    {
        var data = Clipboard.GetDataObject();
        if (data is null)
        {
            return;
        }

        var present = new Dictionary<ClipboardHistoryEntryKind, long>();
        string[]? filePaths = null;
        if (data.GetDataPresent(DataFormats.FileDrop)
            && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
        {
            var cleaned = paths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToArray();
            if (cleaned.Length > 0)
            {
                filePaths = cleaned;
                // File entries store paths only; no size cap applies.
                present[ClipboardHistoryEntryKind.Files] = 0;
            }
        }

        string? html = null;
        if (data.GetDataPresent(DataFormats.Html)
            && data.GetData(DataFormats.Html) is string htmlText
            && htmlText.Length > 0)
        {
            html = htmlText;
            present[ClipboardHistoryEntryKind.Html] = Encoding.UTF8.GetByteCount(htmlText);
        }

        string? rtf = null;
        if (data.GetDataPresent(DataFormats.Rtf)
            && data.GetData(DataFormats.Rtf) is string rtfText
            && rtfText.Length > 0)
        {
            rtf = rtfText;
            present[ClipboardHistoryEntryKind.Rtf] = Encoding.UTF8.GetByteCount(rtfText);
        }

        string? text = null;
        if (data.GetDataPresent(DataFormats.UnicodeText)
            && data.GetData(DataFormats.UnicodeText) is string textValue
            && !string.IsNullOrWhiteSpace(textValue))
        {
            text = textValue;
            present[ClipboardHistoryEntryKind.Text] = Encoding.UTF8.GetByteCount(textValue);
        }

        BitmapSource? image = null;
        byte[]? imagePng = null;
        if (data.GetDataPresent(DataFormats.Bitmap))
        {
            image = Clipboard.GetImage();
            if (image is not null)
            {
                // Normalise the zero-alpha broken form before anything
                // is encoded or stored, so neither the original PNG nor
                // the thumbnail inherits invisible pixels (see
                // FlattenZeroAlpha; the display path rescues entries
                // stored before this normalisation existed).
                image = FlattenZeroAlpha(image);
                imagePng = EncodePng(image);
                // An image whose PNG encoding failed counts as huge, so
                // a size cap still treats it as unavailable rather than
                // waving it through unmeasured.
                present[ClipboardHistoryEntryKind.Image] = imagePng?.Length ?? long.MaxValue;
            }
        }

        var picked = ClipboardHistoryRules.PickCaptureFormat(_settings, present);
        while (picked is not null)
        {
            var (sourceName, sourceIcon) = CaptureSource();
            switch (picked.Value)
            {
                case ClipboardHistoryEntryKind.Files when filePaths is not null:
                    AddEntry(new ClipboardHistoryEntry
                    {
                        Kind = ClipboardHistoryEntryKind.Files,
                        FilePaths = [.. filePaths],
                        Preview = ClipboardHistoryRules.PreviewForFiles(filePaths),
                        ContentHash = ClipboardHistoryRules.HashFilePaths(filePaths),
                        SourceName = sourceName,
                        SourceIconBase64 = sourceIcon
                    });
                    return;

                case ClipboardHistoryEntryKind.Html when html is not null:
                {
                    var plain = text ?? PlainTextFromHtml(html);
                    if (string.IsNullOrWhiteSpace(plain))
                    {
                        break; // unusable in this form; try the next priority
                    }
                    AddEntry(new ClipboardHistoryEntry
                    {
                        Kind = ClipboardHistoryEntryKind.Html,
                        Text = plain,
                        RichContent = html,
                        Preview = ClipboardHistoryRules.PreviewForText(plain),
                        ContentHash = ClipboardHistoryRules.HashText(html),
                        SourceName = sourceName,
                        SourceIconBase64 = sourceIcon
                    });
                    return;
                }

                case ClipboardHistoryEntryKind.Rtf when rtf is not null:
                {
                    var plain = text ?? PlainTextFromRtf(rtf);
                    if (string.IsNullOrWhiteSpace(plain))
                    {
                        break; // unusable in this form; try the next priority
                    }
                    AddEntry(new ClipboardHistoryEntry
                    {
                        Kind = ClipboardHistoryEntryKind.Rtf,
                        Text = plain,
                        RichContent = rtf,
                        Preview = ClipboardHistoryRules.PreviewForText(plain),
                        ContentHash = ClipboardHistoryRules.HashText(rtf),
                        SourceName = sourceName,
                        SourceIconBase64 = sourceIcon
                    });
                    return;
                }

                case ClipboardHistoryEntryKind.Text when text is not null:
                    AddEntry(new ClipboardHistoryEntry
                    {
                        Kind = ClipboardHistoryEntryKind.Text,
                        Text = text,
                        Preview = ClipboardHistoryRules.PreviewForText(text),
                        ContentHash = ClipboardHistoryRules.HashText(text),
                        SourceName = sourceName,
                        SourceIconBase64 = sourceIcon
                    });
                    return;

                case ClipboardHistoryEntryKind.Image when image is not null:
                    AddImageEntry(image, imagePng, sourceName, sourceIcon);
                    return;
            }
            present.Remove(picked.Value);
            picked = ClipboardHistoryRules.PickCaptureFormat(_settings, present);
        }
    }

    /// <summary>
    /// Identifies the application the owner copied from. The
    /// foreground window's process is asked first (EcoPaste's rule):
    /// it is the application the owner was actually looking at,
    /// whereas the clipboard owner can be an intermediary — an input
    /// method, a remote-desktop client, a clipboard tool writing on
    /// another app's behalf — and naming it would mislabel the entry.
    /// The clipboard owner is only the fallback, for when no
    /// foreground window can be resolved (a background writer, a
    /// window already gone). The resolved process is described by
    /// its file description (falling back to the executable name),
    /// plus its icon as a base64 PNG; both are cached per executable
    /// path, so repeated copies from one app cost one lookup. Any
    /// failure simply yields no source, never a failed capture.
    /// </summary>
    private (string? Name, string? IconBase64) CaptureSource()
    {
        var source = ResolveSourceWindow(GetForegroundWindow());
        return source ?? ResolveSourceWindow(GetClipboardOwner()) ?? (null, null);
    }

    private (string? Name, string? IconBase64)? ResolveSourceWindow(nint window)
    {
        if (window == 0)
        {
            return null;
        }
        try
        {
            GetWindowThreadProcessId(window, out var processId);
            if (processId == 0)
            {
                return null;
            }
            using var process = Process.GetProcessById((int)processId);
            var path = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(path))
            {
                return (process.ProcessName, null);
            }
            if (_sourceCache.TryGetValue(path, out var cached))
            {
                return cached;
            }
            string? name = null;
            try
            {
                name = FileVersionInfo.GetVersionInfo(path).FileDescription;
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException)
            {
                // Fall through to the executable name below.
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                name = Path.GetFileNameWithoutExtension(path);
            }
            var result = (name, ExtractIconBase64(path));
            _sourceCache[path] = result;
            return result;
        }
        catch (Exception exception) when (exception is ArgumentException
            or InvalidOperationException
            or System.ComponentModel.Win32Exception
            or NotSupportedException)
        {
            return null;
        }
    }

    private static string? ExtractIconBase64(string exePath)
    {
        var info = new ShFileInfo();
        var result = SHGetFileInfo(
            exePath,
            0,
            ref info,
            (uint)Marshal.SizeOf<ShFileInfo>(),
            ShgfiIcon | ShgfiLargeIcon);
        if (result == 0 || info.HIcon == 0)
        {
            return null;
        }
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                info.HIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return Convert.ToBase64String(stream.ToArray());
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or NotSupportedException
            or COMException)
        {
            return null;
        }
        finally
        {
            DestroyIcon(info.HIcon);
        }
    }

    /// <summary>
    /// Fallback plain text for an HTML copy that brought no UnicodeText
    /// of its own: the fragment between the StartFragment/EndFragment
    /// markers with its tags stripped and entities decoded.
    /// </summary>
    private static string PlainTextFromHtml(string html)
    {
        var fragment = html;
        const string startMarker = "<!--StartFragment-->";
        const string endMarker = "<!--EndFragment-->";
        var start = fragment.IndexOf(startMarker, StringComparison.OrdinalIgnoreCase);
        var end = fragment.IndexOf(endMarker, StringComparison.OrdinalIgnoreCase);
        if (start >= 0 && end > start)
        {
            fragment = fragment[(start + startMarker.Length)..end];
        }
        var withoutTags = Regex.Replace(fragment, "<[^>]+>", " ");
        var decoded = System.Net.WebUtility.HtmlDecode(withoutTags);
        return Regex.Replace(decoded, @"\s+", " ").Trim();
    }

    /// <summary>
    /// Fallback plain text for an RTF copy that brought no UnicodeText:
    /// lets WPF's own RTF reader render it once and reads the text back.
    /// </summary>
    private static string? PlainTextFromRtf(string rtf)
    {
        try
        {
            var box = new System.Windows.Controls.RichTextBox();
            var range = new System.Windows.Documents.TextRange(
                box.Document.ContentStart,
                box.Document.ContentEnd);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(rtf));
            range.Load(stream, DataFormats.Rtf);
            return range.Text.Trim();
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or NotSupportedException
            or IOException)
        {
            return null;
        }
    }

    private void AddImageEntry(
        BitmapSource image,
        byte[]? originalBytes,
        string? sourceName,
        string? sourceIcon)
    {
        var width = Math.Max(1, image.PixelWidth);
        var height = Math.Max(1, image.PixelHeight);
        var thumbnail = MakeThumbnail(image, width, height);
        if (thumbnail is null)
        {
            return;
        }
        var entry = new ClipboardHistoryEntry
        {
            Kind = ClipboardHistoryEntryKind.Image,
            Preview = ClipboardHistoryRules.PreviewForImage(width, height),
            ThumbnailBase64 = thumbnail,
            ContentHash = originalBytes is not null
                ? ClipboardHistoryRules.HashBytes(originalBytes)
                : ClipboardHistoryRules.HashText(thumbnail),
            SourceName = sourceName,
            SourceIconBase64 = sourceIcon
        };
        if (originalBytes is not null)
        {
            entry.ImageFileName = SaveOriginalImage(entry.Id, originalBytes);
        }
        if (ClipboardHistoryRules.Add(_entries, entry, MaxEntries))
        {
            _sessionImages[entry.Id] = image;
            PruneOrphanImages();
            HistoryChanged?.Invoke();
        }
        else if (entry.ImageFileName is not null)
        {
            DeleteImageFile(entry.ImageFileName);
        }
    }

    private void AddEntry(ClipboardHistoryEntry entry)
    {
        if (ClipboardHistoryRules.Add(_entries, entry, MaxEntries))
        {
            PruneOrphanImages();
            HistoryChanged?.Invoke();
        }
    }

    private int MaxEntries => _maxEntries;

    /// <summary>
    /// Writes an image entry's original PNG into the images folder and
    /// returns its file name, or null when storage is not configured or
    /// the write failed (the entry then pastes back from the session
    /// image or the thumbnail instead).
    /// </summary>
    private string? SaveOriginalImage(Guid entryId, byte[] pngBytes)
    {
        if (_imagesDirectory is null)
        {
            return null;
        }
        var fileName = entryId.ToString("N") + ".png";
        try
        {
            Directory.CreateDirectory(_imagesDirectory);
            var path = Path.Combine(_imagesDirectory, fileName);
            File.WriteAllBytes(path, pngBytes);
            RepairSavedOriginal(path);
            return fileName;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Post-write guard on a freshly saved original: reads the file
    /// back, decodes it with its pixel format preserved and, when the
    /// pixels prove to be the zero-alpha broken form, rewrites the
    /// file with the alpha forced opaque. The in-memory capture path
    /// flattens before encoding, but whatever step between encoder and
    /// disk might still drop the alpha, the file that stays on disk is
    /// a good one. Best effort — a validation failure leaves the
    /// written file as it is; the display path rescues it in memory.
    /// </summary>
    private static void RepairSavedOriginal(string path)
    {
        try
        {
            var repaired = RepairZeroAlphaPngBytes(File.ReadAllBytes(path));
            if (repaired is not null)
            {
                File.WriteAllBytes(path, repaired);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort only; the saved original stands as written.
        }
    }

    /// <summary>
    /// Re-issues PNG bytes whose pixels are the broken zero-alpha form
    /// with the alpha forced opaque, or returns null when the bytes
    /// are fine, genuinely blank, or undecodable. The decode preserves
    /// the file's own pixel format — the default premultiplying decode
    /// would destroy the very RGB the classifier needs to see (see
    /// <see cref="LoadImageFromBytes"/>). Returning the identical
    /// instance from <see cref="FlattenZeroAlpha"/> is the "nothing to
    /// repair" signal.
    /// </summary>
    private static byte[]? RepairZeroAlphaPngBytes(byte[] pngBytes)
    {
        var decoded = LoadImageFromBytes(pngBytes, preservePixelFormat: true);
        if (decoded is null)
        {
            return null;
        }
        var repaired = FlattenZeroAlpha(decoded);
        return ReferenceEquals(repaired, decoded) ? null : EncodePng(repaired);
    }

    private void DeleteImageFile(string fileName)
    {
        if (_imagesDirectory is null)
        {
            return;
        }
        try
        {
            var path = Path.Combine(_imagesDirectory, fileName);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort only; the next reconciliation sweep retries.
        }
    }

    /// <summary>
    /// Deletes image files no live entry references anymore (trimmed,
    /// de-duplicated or cleared entries), and drops session images of
    /// entries that left the list. Best effort: failures stay silent and
    /// the next change sweeps again.
    /// </summary>
    private void PruneOrphanImages()
    {
        var liveIds = _entries.Select(entry => entry.Id).ToHashSet();
        foreach (var staleId in _sessionImages.Keys.Where(id => !liveIds.Contains(id)).ToList())
        {
            _sessionImages.Remove(staleId);
        }
        if (_imagesDirectory is null || !Directory.Exists(_imagesDirectory))
        {
            return;
        }
        var referenced = _entries
            .Select(entry => entry.ImageFileName)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in Directory.EnumerateFiles(_imagesDirectory, "*.png"))
            {
                if (!referenced.Contains(Path.GetFileName(file)))
                {
                    DeleteImageFile(Path.GetFileName(file));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort only.
        }
    }

    private static byte[]? EncodePng(BitmapSource image)
    {
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private static string? MakeThumbnail(BitmapSource image, int width, int height)
    {
        try
        {
            var scale = Math.Min(1d, (double)ClipboardHistoryRules.ThumbnailMaxPixels / Math.Max(width, height));
            // Clipboard images arrive as an InteropBitmap over the
            // clipboard's shared DIB section. Encoding it directly is
            // fine (the original PNG proves it), but a TransformedBitmap
            // wrapped around it encodes as a fully transparent image —
            // the blank thumbnails in early host histories came from
            // exactly that. Materialize the pixels into a standalone
            // bitmap first, then scale and encode.
            var source = MaterializePixels(image);
            var scaled = scale < 1d
                ? new TransformedBitmap(source, new ScaleTransform(scale, scale))
                : source;
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(scaled));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            var pngBytes = stream.ToArray();
            // Same post-encode guard as the saved original (see
            // RepairSavedOriginal): a thumbnail never leaves carrying
            // the invisible zero-alpha form, whichever step dropped
            // the alpha.
            return Convert.ToBase64String(RepairZeroAlphaPngBytes(pngBytes) ?? pngBytes);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Copies a bitmap's pixels into a standalone, frozen bitmap so
    /// downstream transforms and encoders read real pixels even when
    /// the source is a clipboard InteropBitmap. Falls back to the
    /// source itself when the copy is not possible.
    /// </summary>
    private static BitmapSource MaterializePixels(BitmapSource source)
    {
        try
        {
            var width = Math.Max(1, source.PixelWidth);
            var height = Math.Max(1, source.PixelHeight);
            var stride = (width * source.Format.BitsPerPixel + 7) / 8;
            var pixels = new byte[stride * height];
            source.CopyPixels(pixels, stride, 0);
            var copy = BitmapSource.Create(
                width,
                height,
                source.DpiX,
                source.DpiY,
                source.Format,
                source.Palette,
                pixels,
                stride);
            copy.Freeze();
            return copy;
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            return source;
        }
    }
}
