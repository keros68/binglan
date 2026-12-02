using System.Security.Cryptography;
using System.Text;
using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>
/// Pure rules for the clipboard history: de-duplication, size cap and
/// search. No Win32, no file IO — the App-side listener feeds entries in
/// and this class decides what the list looks like.
/// </summary>
public static class ClipboardHistoryRules
{
    /// <summary>Longest side of a stored image thumbnail, in pixels.</summary>
    public const int ThumbnailMaxPixels = 96;

    /// <summary>
    /// Privacy notice shown in settings and in the history panel. It
    /// describes the host build's actual behaviour, no more and no less:
    /// with persistence on (the default) the history is saved on this
    /// machine and survives restarts, and nothing tries to recognise
    /// passwords or keys — whatever was copied is recorded.
    /// </summary>
    public const string PrivacyNotice =
        "剪贴板历史保存在本机：条目写入数据目录下的 clipboard-history.json（条目会连同来源应用的名称与图标一并保存），图片原图存为同目录 clipboard-images 文件夹里的 PNG 文件，冰蓝重启后历史还在（在设置里关掉“持久化历史”后，历史只留在本次运行的内存里，退出即清）。" +
        "冰蓝不做敏感内容识别：密码、验证码、密钥等内容复制后同样会进入历史；不需要留存时，请用“清空”清除，或关掉“记录剪贴板历史”。";

    public static int ClampMaxEntries(int value) =>
        Math.Clamp(value, ClipboardHistorySettings.MinMaxEntries, ClipboardHistorySettings.MaxMaxEntries);

    public static void NormalizeSettings(ClipboardHistorySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.MaxEntries = ClampMaxEntries(settings.MaxEntries);
        settings.MaxTextSizeMB = Math.Max(0, settings.MaxTextSizeMB);
        settings.MaxImageSizeMB = Math.Max(0, settings.MaxImageSizeMB);
        settings.ImageMaxHeightPx = Math.Clamp(
            settings.ImageMaxHeightPx,
            ClipboardHistorySettings.MinImageMaxHeightPx,
            ClipboardHistorySettings.MaxImageMaxHeightPx);
        settings.CompactDisplayCount = Math.Clamp(
            settings.CompactDisplayCount,
            ClipboardHistorySettings.MinCompactDisplayCount,
            ClipboardHistorySettings.MaxCompactDisplayCount);
        settings.FormatPriority = NormalizeFormatPriority(settings.FormatPriority);
        settings.Groups = NormalizeGroups(settings.Groups);
        if (!Enum.IsDefined(settings.ClickAction))
        {
            settings.ClickAction = ClipboardClickAction.DoubleClickPaste;
        }
    }

    /// <summary>
    /// The canonical form of a group name: trimmed, with null and
    /// whitespace-only input meaning "no group". Group names are
    /// compared ignoring case everywhere.
    /// </summary>
    public static string? NormalizeGroupName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    /// <summary>
    /// Repairs a persisted group roster: blank names drop out and
    /// repeats (ignoring case) collapse to their first spelling, so
    /// the roster always holds each group once, in the owner's order.
    /// </summary>
    public static List<string> NormalizeGroups(IEnumerable<string>? groups)
    {
        var result = new List<string>();
        if (groups is not null)
        {
            foreach (var group in groups)
            {
                if (NormalizeGroupName(group) is { } name
                    && !result.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(name);
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Adds a name to the group roster. Returns false when the name is
    /// blank or the roster already holds it (ignoring case).
    /// </summary>
    public static bool AddGroup(ClipboardHistorySettings settings, string? name)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (NormalizeGroupName(name) is not { } normalized)
        {
            return false;
        }
        settings.Groups = NormalizeGroups(settings.Groups);
        if (settings.Groups.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }
        settings.Groups.Add(normalized);
        return true;
    }

    /// <summary>
    /// Renames a group: the roster entry changes and every entry that
    /// belonged to the old name follows to the new one. Returns false
    /// when either name is blank, the old group does not exist, or a
    /// different group already carries the new name.
    /// </summary>
    public static bool RenameGroup(
        ClipboardHistorySettings settings,
        IEnumerable<ClipboardHistoryEntry> entries,
        string? oldName,
        string? newName)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(entries);
        if (NormalizeGroupName(oldName) is not { } oldNormalized
            || NormalizeGroupName(newName) is not { } newNormalized)
        {
            return false;
        }
        settings.Groups = NormalizeGroups(settings.Groups);
        var index = settings.Groups.FindIndex(group =>
            string.Equals(group, oldNormalized, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return false;
        }
        var takenByOther = settings.Groups
            .Where((group, i) => i != index)
            .Contains(newNormalized, StringComparer.OrdinalIgnoreCase);
        if (takenByOther
            || string.Equals(settings.Groups[index], newNormalized, StringComparison.Ordinal))
        {
            return false;
        }
        settings.Groups[index] = newNormalized;
        foreach (var entry in entries)
        {
            if (string.Equals(entry.GroupName, oldNormalized, StringComparison.OrdinalIgnoreCase))
            {
                entry.GroupName = newNormalized;
            }
        }
        return true;
    }

    /// <summary>
    /// Deletes a group: the roster entry goes away and its entries
    /// become ungrouped — the entries themselves are never deleted.
    /// Returns true when anything changed (a roster entry or at least
    /// one assignment).
    /// </summary>
    public static bool RemoveGroup(
        ClipboardHistorySettings settings,
        IEnumerable<ClipboardHistoryEntry> entries,
        string? name)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(entries);
        if (NormalizeGroupName(name) is not { } normalized)
        {
            return false;
        }
        settings.Groups = NormalizeGroups(settings.Groups);
        var changed = settings.Groups.RemoveAll(group =>
            string.Equals(group, normalized, StringComparison.OrdinalIgnoreCase)) > 0;
        foreach (var entry in entries)
        {
            if (string.Equals(entry.GroupName, normalized, StringComparison.OrdinalIgnoreCase))
            {
                entry.GroupName = null;
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>The kinds a capture can take, in the default priority order.</summary>
    public static IReadOnlyList<ClipboardHistoryEntryKind> AllCaptureKinds { get; } =
    [
        ClipboardHistoryEntryKind.Files,
        ClipboardHistoryEntryKind.Image,
        ClipboardHistoryEntryKind.Html,
        ClipboardHistoryEntryKind.Rtf,
        ClipboardHistoryEntryKind.Text
    ];

    /// <summary>
    /// Repairs a persisted priority list: unknown values and repeats
    /// drop out, and any kind the list forgot is appended in the
    /// default order, so the result always holds every kind once.
    /// </summary>
    public static List<ClipboardHistoryEntryKind> NormalizeFormatPriority(
        IEnumerable<ClipboardHistoryEntryKind>? priority)
    {
        var result = new List<ClipboardHistoryEntryKind>();
        if (priority is not null)
        {
            foreach (var kind in priority)
            {
                if (AllCaptureKinds.Contains(kind) && !result.Contains(kind))
                {
                    result.Add(kind);
                }
            }
        }
        foreach (var kind in AllCaptureKinds)
        {
            if (!result.Contains(kind))
            {
                result.Add(kind);
            }
        }
        return result;
    }

    /// <summary>Whether copies of <paramref name="kind"/> are recorded at all.</summary>
    public static bool IsCaptureEnabled(ClipboardHistorySettings settings, ClipboardHistoryEntryKind kind)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return kind switch
        {
            ClipboardHistoryEntryKind.Text => settings.CaptureText,
            ClipboardHistoryEntryKind.Html => settings.CaptureHtml,
            ClipboardHistoryEntryKind.Rtf => settings.CaptureRtf,
            ClipboardHistoryEntryKind.Image => settings.CaptureImages,
            ClipboardHistoryEntryKind.Files => settings.CaptureFiles,
            _ => false
        };
    }

    /// <summary>
    /// Whether a payload of <paramref name="sizeBytes"/> breaks the
    /// kind's size cap. Text-family payloads answer to
    /// <see cref="ClipboardHistorySettings.MaxTextSizeMB"/>, images to
    /// <see cref="ClipboardHistorySettings.MaxImageSizeMB"/>; a cap of
    /// 0 means unlimited, and file entries (paths only) are never
    /// capped.
    /// </summary>
    public static bool ExceedsSizeLimit(
        ClipboardHistorySettings settings,
        ClipboardHistoryEntryKind kind,
        long sizeBytes)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var capMB = kind switch
        {
            ClipboardHistoryEntryKind.Text
                or ClipboardHistoryEntryKind.Html
                or ClipboardHistoryEntryKind.Rtf => settings.MaxTextSizeMB,
            ClipboardHistoryEntryKind.Image => settings.MaxImageSizeMB,
            _ => 0
        };
        return capMB > 0 && sizeBytes > capMB * 1024L * 1024L;
    }

    /// <summary>
    /// Picks which format of one copy gets stored: walking the
    /// owner's priority list, the first kind that is present on the
    /// clipboard (<paramref name="presentFormats"/> maps kind → its
    /// payload size in bytes), enabled in settings and within its size
    /// cap wins. A kind blocked by its size cap counts as unavailable,
    /// so the walk continues to the next priority. Returns null when
    /// nothing on the clipboard may be recorded.
    /// </summary>
    public static ClipboardHistoryEntryKind? PickCaptureFormat(
        ClipboardHistorySettings settings,
        IReadOnlyDictionary<ClipboardHistoryEntryKind, long> presentFormats)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(presentFormats);
        foreach (var kind in NormalizeFormatPriority(settings.FormatPriority))
        {
            if (!presentFormats.TryGetValue(kind, out var sizeBytes))
            {
                continue;
            }
            if (!IsCaptureEnabled(settings, kind))
            {
                continue;
            }
            if (ExceedsSizeLimit(settings, kind, sizeBytes))
            {
                continue;
            }
            return kind;
        }
        return null;
    }

    /// <summary>
    /// Normalizes a persisted history list: drops entries without a hash,
    /// de-duplicates by hash (newest wins), trims to the limit, and — when
    /// persistence is off — clears it outright, because session-only history
    /// must never linger on disk.
    /// </summary>
    public static void NormalizePersisted(
        ClipboardHistorySettings settings,
        List<ClipboardHistoryEntry> persisted)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(persisted);
        NormalizeSettings(settings);
        if (!settings.PersistHistory)
        {
            persisted.Clear();
            return;
        }
        Trim(persisted, settings.MaxEntries);
    }

    public static string HashText(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static string HashBytes(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>
    /// Adds an entry: the same content (same kind + hash) is moved to the
    /// top instead of duplicated, and the list is trimmed to the limit.
    /// Returns false when the entry carries nothing usable.
    /// </summary>
    public static bool Add(
        List<ClipboardHistoryEntry> history,
        ClipboardHistoryEntry entry,
        int maxEntries)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.ContentHash))
        {
            return false;
        }
        if (entry.Kind is ClipboardHistoryEntryKind.Text
                or ClipboardHistoryEntryKind.Html
                or ClipboardHistoryEntryKind.Rtf
            && string.IsNullOrWhiteSpace(entry.Text))
        {
            return false;
        }
        if (entry.Kind == ClipboardHistoryEntryKind.Image
            && string.IsNullOrWhiteSpace(entry.ThumbnailBase64))
        {
            return false;
        }
        if (entry.Kind == ClipboardHistoryEntryKind.Files
            && entry.FilePaths.Count == 0)
        {
            return false;
        }

        var existing = history.FindIndex(item =>
            item.Kind == entry.Kind
            && string.Equals(item.ContentHash, entry.ContentHash, StringComparison.Ordinal));
        var pinned = entry.IsPinned;
        var favorite = entry.IsFavorite;
        var note = entry.Note;
        var group = entry.GroupName;
        if (existing >= 0)
        {
            // Re-copying known content keeps the original capture's
            // identity: the pin, the star, the note and the group
            // belong to the content, not to the capture — and so do
            // its provenance and timestamp. A fresh capture carries
            // none of the annotations, and its source/time describe
            // this re-copy, not the copy the owner actually made; the
            // stored entry only moves to the top. (This is also the
            // safety net under the listener's own-write suppression:
            // a repaste that ever slipped through could reorder the
            // entry, never rewrite where it came from.)
            var previous = history[existing];
            pinned |= previous.IsPinned;
            favorite |= previous.IsFavorite;
            note ??= previous.Note;
            group ??= previous.GroupName;
            entry.SourceName = previous.SourceName;
            entry.SourceIconBase64 = previous.SourceIconBase64;
            entry.CapturedAtUtc = previous.CapturedAtUtc;
            history.RemoveAt(existing);
        }
        entry.IsPinned = pinned;
        entry.IsFavorite = favorite;
        entry.Note = note;
        entry.GroupName = group;
        // Display order is pinned-first, then newest-first. A fresh
        // capture is the newest of its group: a pinned one goes to the
        // very top, an unpinned one right below the pinned prefix.
        var insertAt = 0;
        if (!pinned)
        {
            while (insertAt < history.Count && history[insertAt].IsPinned)
            {
                insertAt++;
            }
        }
        history.Insert(insertAt, entry);
        Trim(history, maxEntries);
        return true;
    }

    /// <summary>
    /// Trims the list so at most <paramref name="maxEntries"/> remain.
    /// Eviction takes the oldest unprotected entries first; pinned and
    /// favourited entries are protected and only evicted (oldest
    /// first) when everything left is protected. Also de-duplicates
    /// and restores the pinned-first display order, so every caller
    /// (add, load, save) keeps the same invariant.
    /// </summary>
    public static void Trim(List<ClipboardHistoryEntry> history, int maxEntries)
    {
        ArgumentNullException.ThrowIfNull(history);
        var limit = ClampMaxEntries(maxEntries);
        while (history.Count > limit)
        {
            var victim = history.FindLastIndex(item => !item.IsPinned && !item.IsFavorite);
            history.RemoveAt(victim >= 0 ? victim : history.Count - 1);
        }
        Deduplicate(history);
        SortInDisplayOrder(history);
    }

    /// <summary>
    /// Restores the display order — pinned entries first — as a stable
    /// partition: the relative order inside each group is the list's own
    /// (newest-first) order and is left untouched.
    /// </summary>
    public static void SortInDisplayOrder(List<ClipboardHistoryEntry> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        var firstUnpinned = 0;
        while (firstUnpinned < history.Count && history[firstUnpinned].IsPinned)
        {
            firstUnpinned++;
        }
        if (firstUnpinned == 0 || firstUnpinned == history.Count)
        {
            return;
        }
        var pinned = history.Where(item => item.IsPinned).ToList();
        var rest = history.Where(item => !item.IsPinned).ToList();
        history.Clear();
        history.AddRange(pinned);
        history.AddRange(rest);
    }

    /// <summary>
    /// Pins or unpins an entry. A freshly pinned entry moves to the top
    /// of the pinned group; a freshly unpinned one to the top of the
    /// unpinned group — in both cases it is the most recently touched
    /// entry of its new group. Returns false when nothing changed.
    /// </summary>
    public static bool SetPinned(
        List<ClipboardHistoryEntry> history,
        ClipboardHistoryEntry entry,
        bool pinned)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsPinned == pinned)
        {
            return false;
        }
        entry.IsPinned = pinned;
        if (history.Remove(entry))
        {
            var insertAt = 0;
            if (!pinned)
            {
                while (insertAt < history.Count && history[insertAt].IsPinned)
                {
                    insertAt++;
                }
            }
            history.Insert(insertAt, entry);
        }
        return true;
    }

    /// <summary>
    /// The plain-text form of an entry, for "paste as plain text": a
    /// text entry pastes its own text, a file entry pastes its paths
    /// joined by newlines, and an image entry has no plain-text form.
    /// </summary>
    public static string? PlainTextFor(ClipboardHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Kind switch
        {
            ClipboardHistoryEntryKind.Text
                or ClipboardHistoryEntryKind.Html
                or ClipboardHistoryEntryKind.Rtf => entry.Text,
            ClipboardHistoryEntryKind.Files when entry.FilePaths.Count > 0 =>
                string.Join(Environment.NewLine, entry.FilePaths),
            _ => null
        };
    }

    public static void Deduplicate(List<ClipboardHistoryEntry> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        // The list is newest-first: keep the first (newest) copy of each
        // content hash and drop older repeats.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < history.Count; i++)
        {
            var key = history[i].Kind + ":" + history[i].ContentHash;
            if (!seen.Add(key))
            {
                history.RemoveAt(i);
                i--;
            }
        }
    }

    /// <summary>
    /// Case-insensitive substring search over the text, the preview
    /// line, the owner's note, the group name and — for file entries —
    /// every copied path, so a file name finds the entry that carried
    /// it. The result keeps the list's display order (pinned first,
    /// then newest first); an empty query returns the whole list.
    /// </summary>
    public static List<ClipboardHistoryEntry> Search(
        IReadOnlyList<ClipboardHistoryEntry> history,
        string? query)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (string.IsNullOrWhiteSpace(query))
        {
            return [.. history];
        }
        var needle = query.Trim();
        return history.Where(entry =>
            (entry.Text is not null
             && entry.Text.Contains(needle, StringComparison.OrdinalIgnoreCase))
            || entry.Preview.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || (entry.SourceName is not null
                && entry.SourceName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            || (entry.Note is not null
                && entry.Note.Contains(needle, StringComparison.OrdinalIgnoreCase))
            || (entry.GroupName is not null
                && entry.GroupName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            || entry.FilePaths.Any(path =>
                path.Contains(needle, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>
    /// Whether the entry belongs to the 链接 category: a text-family
    /// entry whose whole body is a single web address. Computed on
    /// the fly from the stored text — no persisted field — using the
    /// same test the entry menu's 打开链接 action uses.
    /// </summary>
    public static bool IsLinkEntry(ClipboardHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Kind is ClipboardHistoryEntryKind.Text
                or ClipboardHistoryEntryKind.Html
                or ClipboardHistoryEntryKind.Rtf
            && IsUrlText(entry.Text);
    }

    /// <summary>
    /// The one filter predicate. The filter is a single value:
    /// 文本 / 图片 / 文件 / 链接 test the entry's kind (文本 is the
    /// text family minus the links, so the four partition the list),
    /// while 收藏 and 置顶 test the entry's marks instead — they are
    /// alternatives to a kind, never additions to one.
    /// </summary>
    public static bool MatchesKindFilter(ClipboardHistoryEntry entry, ClipboardKindFilter filter)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return filter switch
        {
            ClipboardKindFilter.Favorite => entry.IsFavorite,
            ClipboardKindFilter.Pinned => entry.IsPinned,
            // The Schema 82 partition: a link entry answers to 链接
            // alone, never to 文本 — the two categories cannot both
            // claim the same entry.
            ClipboardKindFilter.Text => entry.Kind is ClipboardHistoryEntryKind.Text
                    or ClipboardHistoryEntryKind.Html
                    or ClipboardHistoryEntryKind.Rtf
                && !IsUrlText(entry.Text),
            ClipboardKindFilter.Links => IsLinkEntry(entry),
            ClipboardKindFilter.Image => entry.Kind == ClipboardHistoryEntryKind.Image,
            ClipboardKindFilter.Files => entry.Kind == ClipboardHistoryEntryKind.Files,
            _ => true
        };
    }

    /// <summary>
    /// The group filter stacked on top of search and the kind filter:
    /// a null filter accepts every entry, an empty filter accepts
    /// only ungrouped entries, and a name accepts only that group's
    /// entries (compared ignoring case, like every group operation).
    /// </summary>
    public static bool MatchesGroupFilter(ClipboardHistoryEntry entry, string? groupFilter)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (groupFilter is null)
        {
            return true;
        }
        if (groupFilter.Length == 0)
        {
            return string.IsNullOrWhiteSpace(entry.GroupName);
        }
        return string.Equals(entry.GroupName, groupFilter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The full list pipeline both faces render: search text first,
    /// then the one filter value and the group filter on top. The
    /// filter is a single <see cref="ClipboardKindFilter"/> — 收藏
    /// and 置顶 included — so exactly one narrowing by kind or mark
    /// is ever in force; the group and the search text remain their
    /// own dimensions. The result keeps the display order
    /// throughout.
    /// </summary>
    public static List<ClipboardHistoryEntry> Filter(
        IReadOnlyList<ClipboardHistoryEntry> history,
        string? query,
        ClipboardKindFilter kindFilter,
        string? groupFilter)
    {
        ArgumentNullException.ThrowIfNull(history);
        return Search(history, query)
            .Where(entry => MatchesKindFilter(entry, kindFilter)
                && MatchesGroupFilter(entry, groupFilter))
            .ToList();
    }

    /// <summary>
    /// Whether any narrowing is in force — the faces use this to
    /// pick the empty-state wording: a truly empty history says so,
    /// while a history that merely filters down to nothing says the
    /// filter matched nothing.
    /// </summary>
    public static bool IsFilterActive(
        string? query,
        ClipboardKindFilter kindFilter,
        string? groupFilter) =>
        kindFilter != ClipboardKindFilter.All
        || groupFilter is not null
        || !string.IsNullOrWhiteSpace(query);

    /// <summary>
    /// Whether an entry may be deleted by hand under the owner's
    /// graded delete protection (Schema 81): favourited entries need
    /// <see cref="ClipboardHistorySettings.AllowDeleteFavorites"/>,
    /// pinned entries need
    /// <see cref="ClipboardHistorySettings.AllowDeletePinned"/>, and
    /// both guards default to protecting the entry — the manual
    /// counterpart of the eviction protection <see cref="Trim"/>
    /// already gives keepsakes. Whether an allowed deletion also
    /// asks first is <see cref="ClipboardHistorySettings.ConfirmDelete"/>,
    /// read by the caller.
    /// </summary>
    public static bool CanDelete(ClipboardHistoryEntry entry, ClipboardHistorySettings settings)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(settings);
        if (entry.IsFavorite && !settings.AllowDeleteFavorites)
        {
            return false;
        }
        if (entry.IsPinned && !settings.AllowDeletePinned)
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// The 清空 (clear-all) removal rule: every entry goes except
    /// the protected keepsakes the owner did not opt into clearing —
    /// favourites survive unless
    /// <paramref name="includeFavorites"/>, pins unless
    /// <paramref name="includePinned"/> (an entry that is both needs
    /// both). Returns how many entries were removed.
    /// </summary>
    public static int ClearEntries(
        List<ClipboardHistoryEntry> history,
        bool includeFavorites,
        bool includePinned)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.RemoveAll(entry =>
            (includeFavorites || !entry.IsFavorite)
            && (includePinned || !entry.IsPinned));
    }

    /// <summary>
    /// Whether the text is a single web address and nothing else — such
    /// entries are labelled 链接 (link) instead of by their format.
    /// Only http/https addresses count; a bare host name without a
    /// scheme stays plain text.
    /// </summary>
    public static bool IsUrlText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var trimmed = text.Trim();
        if (trimmed.Any(char.IsWhiteSpace))
        {
            return false;
        }
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrEmpty(uri.Host);
    }

    /// <summary>One-line preview for a text entry: first non-empty line, trimmed.</summary>
    public static string PreviewForText(string text)
    {
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed.Length > 120 ? trimmed[..120] + "…" : trimmed;
            }
        }
        return string.Empty;
    }

    public static string PreviewForImage(int width, int height) => $"图片 · {width}×{height}";

    /// <summary>
    /// One-line preview for a file entry: the first path's file name, with
    /// a count suffix when more than one item was copied. The name is cut
    /// after the last separator of either kind instead of via
    /// <see cref="Path.GetFileName(string?)"/>, so a Windows path previews
    /// the same on any platform the rules run on.
    /// </summary>
    public static string PreviewForFiles(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            return string.Empty;
        }
        var trimmed = paths[0].TrimEnd('\\', '/');
        var cut = trimmed.LastIndexOfAny(['\\', '/']);
        var first = cut >= 0 ? trimmed[(cut + 1)..] : trimmed;
        if (string.IsNullOrWhiteSpace(first))
        {
            first = paths[0];
        }
        return paths.Count > 1 ? $"{first} 等 {paths.Count} 个文件" : first;
    }

    /// <summary>Content hash for a file entry: the joined path list.</summary>
    public static string HashFilePaths(IReadOnlyList<string> paths) =>
        HashText(string.Join("\n", paths));
}
