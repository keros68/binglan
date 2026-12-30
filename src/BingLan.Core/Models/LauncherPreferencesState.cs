using System.Text.Json;
using System.Text.Json.Serialization;

namespace BingLan.Core.Models;

public enum LauncherMainTab
{
    Apps = 0,
    Files = 1,
    Groups = 2,
    Pinned = 3
}

/// <summary>Which tab the overview card opens on when no hotkey asks for a specific one.</summary>
public enum LauncherDefaultTab
{
    /// <summary>Back to where the user last was.</summary>
    Last = 0,
    Apps = 1,
    Files = 2,
    Groups = 3,
    Pinned = 4
}

public enum LauncherFavoriteMode
{
    FollowDock = 0,
    Independent = 1,
    Off = 2
}

public enum LauncherBackdropMode
{
    LiveWindow = 0,
    WallpaperCanvas = 1,
    ShowDesktop = 2
}

public readonly record struct WallpaperCropRect(int X, int Y, int Width, int Height);

public static class LauncherBackdropRules
{
    /// <summary>
    /// Computes the source-image pixel rectangle that corresponds to a launcher panel
    /// placed on a monitor whose wallpaper fills the screen with UniformToFill scaling.
    /// </summary>
    public static WallpaperCropRect? ComputeWallpaperCrop(
        int imageWidth,
        int imageHeight,
        int monitorLeft,
        int monitorTop,
        int monitorWidth,
        int monitorHeight,
        int panelLeft,
        int panelTop,
        int panelWidth,
        int panelHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || monitorWidth <= 0 || monitorHeight <= 0
            || panelWidth <= 0 || panelHeight <= 0)
        {
            return null;
        }

        // UniformToFill: scale the wallpaper until both axes cover the monitor, centered.
        var scale = Math.Max((double)monitorWidth / imageWidth, (double)monitorHeight / imageHeight);
        var scaledWidth = imageWidth * scale;
        var scaledHeight = imageHeight * scale;
        var offsetX = (scaledWidth - monitorWidth) / 2d;
        var offsetY = (scaledHeight - monitorHeight) / 2d;

        var relLeft = panelLeft - monitorLeft;
        var relTop = panelTop - monitorTop;

        var srcLeft = (relLeft + offsetX) / scale;
        var srcTop = (relTop + offsetY) / scale;
        var srcRight = (relLeft + panelWidth + offsetX) / scale;
        var srcBottom = (relTop + panelHeight + offsetY) / scale;

        var x = Math.Clamp((int)Math.Floor(srcLeft), 0, imageWidth - 1);
        var y = Math.Clamp((int)Math.Floor(srcTop), 0, imageHeight - 1);
        var right = Math.Clamp((int)Math.Ceiling(srcRight), x + 1, imageWidth);
        var bottom = Math.Clamp((int)Math.Ceiling(srcBottom), y + 1, imageHeight);
        return new WallpaperCropRect(x, y, right - x, bottom - y);
    }
}

/// <summary>
/// Machine-local browsing and privacy preferences for the Ice Blue Overview Card.
/// Never exported in theme packs.
/// </summary>
public sealed class LauncherPreferencesState
{
    public const int MaxFavoriteKeys = 64;
    public const int MaxPinnedFolders = 16;
    public const int MaxOpenCounts = 200;
    public const int MaxHiddenAppKeys = 256;

    public LauncherMainTab LastTab { get; set; } = LauncherMainTab.Apps;
    public LauncherDefaultTab DefaultTab { get; set; } = LauncherDefaultTab.Last;

    /// <summary>How large the tile view draws icons; the standard size by default.</summary>
    public IconSizeLevel IconSize { get; set; }

    /// <summary>
    /// Fills free slots of the Apps page's "常用" row with the apps opened most often from
    /// the card, after the user's own favourites.
    /// </summary>
    public bool AutoFrequentApps { get; set; } = true;
    public bool ShowRecentFiles { get; set; } = true;
    public bool AppsSortByName { get; set; }
    public bool FilesSortByModified { get; set; }
    public bool FilesUseListView { get; set; }
    public bool GroupsUseListView { get; set; }
    public bool UseEverything { get; set; }
    /// <summary>
    /// Hides apps categorized as <see cref="LauncherAppCategory.SystemTools"/> from the overview card's
    /// "全部应用" overview and left-side category list while still keeping them searchable by name.
    /// </summary>
    public bool HideSystemToolsInOverview { get; set; }
    public bool ShowHiddenAppsInSidebar { get; set; } = true;
    public LauncherCategoryLayout Categories { get; set; } = new();
    public LauncherFavoriteMode FavoriteMode { get; set; } = LauncherFavoriteMode.FollowDock;
    public LauncherBackdropMode BackdropMode { get; set; } = LauncherBackdropMode.LiveWindow;
    public LauncherResidentPreferences Resident { get; set; } = new();
    public List<string> FavoriteKeys { get; set; } = [];
    public List<string> HiddenAppKeys { get; set; } = [];
    public List<string> PinnedFolders { get; set; } = [];
    public Dictionary<string, int> OpenCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public void Normalize()
    {
        if (!Enum.IsDefined(LastTab))
        {
            LastTab = LauncherMainTab.Apps;
        }
        if (!Enum.IsDefined(DefaultTab))
        {
            DefaultTab = LauncherDefaultTab.Last;
        }
        IconSize = IconSizeRules.Normalize(IconSize);
        if (!Enum.IsDefined(FavoriteMode))
        {
            FavoriteMode = LauncherFavoriteMode.FollowDock;
        }
        if (!Enum.IsDefined(BackdropMode))
        {
            BackdropMode = LauncherBackdropMode.LiveWindow;
        }
        Resident ??= new LauncherResidentPreferences();
        Resident.Normalize();
        Categories ??= new LauncherCategoryLayout();
        Categories.Normalize();
        FavoriteKeys = (FavoriteKeys ?? [])
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(MaxFavoriteKeys)
            .ToList();
        HiddenAppKeys = (HiddenAppKeys ?? [])
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxHiddenAppKeys)
            .ToList();
        PinnedFolders = (PinnedFolders ?? [])
            .Select(NormalizeFolderPath)
            .Where(path => path is not null)
            .Select(path => path!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxPinnedFolders)
            .ToList();
        var cleanedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (OpenCounts is { Count: > 0 })
        {
            foreach (var pair in OpenCounts
                         .Where(p => !string.IsNullOrWhiteSpace(p.Key) && p.Value > 0)
                         .OrderByDescending(p => p.Value)
                         .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                var key = pair.Key.Trim();
                if (!cleanedCounts.ContainsKey(key))
                {
                    cleanedCounts[key] = pair.Value;
                    if (cleanedCounts.Count >= MaxOpenCounts)
                    {
                        break;
                    }
                }
            }
        }
        OpenCounts = cleanedCounts;
    }

    /// <summary>The tab a plain open of the card starts on.</summary>
    public LauncherMainTab ResolveStartTab() => DefaultTab switch
    {
        LauncherDefaultTab.Apps => LauncherMainTab.Apps,
        LauncherDefaultTab.Files => LauncherMainTab.Files,
        LauncherDefaultTab.Groups => LauncherMainTab.Groups,
        LauncherDefaultTab.Pinned => LauncherMainTab.Pinned,
        _ => LastTab
    };

    public static string? NormalizeFolderPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        var trimmed = path.Trim();
        if (!Path.IsPathFullyQualified(trimmed))
        {
            return null;
        }
        try
        {
            var full = Path.GetFullPath(trimmed);
            var root = Path.GetPathRoot(full);
            return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
                ? full
                : full.TrimEnd('\\', '/');
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    public bool IsFolderPinned(string? path)
    {
        if (NormalizeFolderPath(path) is not { } normalized || PinnedFolders is not { Count: > 0 })
        {
            return false;
        }
        return PinnedFolders.Any(existing => string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase));
    }

    public bool PinFolder(string? path)
    {
        if (NormalizeFolderPath(path) is not { } normalized)
        {
            return false;
        }
        PinnedFolders ??= [];
        if (PinnedFolders.Any(existing => string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }
        if (PinnedFolders.Count >= MaxPinnedFolders)
        {
            PinnedFolders.RemoveAt(0);
        }
        PinnedFolders.Add(normalized);
        return true;
    }

    public bool UnpinFolder(string? path)
    {
        if (NormalizeFolderPath(path) is not { } normalized || PinnedFolders is null)
        {
            return false;
        }
        return PinnedFolders.RemoveAll(existing => string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    public void RecordOpen(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }
        OpenCounts ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var trimmed = key.Trim();
        OpenCounts[trimmed] = OpenCounts.TryGetValue(trimmed, out var count)
            ? Math.Min(count + 1, 10000)
            : 1;
        if (OpenCounts.Count > MaxOpenCounts)
        {
            // Halve older counts and prune least-used entries so the dictionary stays bounded.
            foreach (var existingKey in OpenCounts.Keys.ToArray())
            {
                if (string.Equals(existingKey, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var decayed = OpenCounts[existingKey] / 2;
                if (decayed <= 0)
                {
                    OpenCounts.Remove(existingKey);
                }
                else
                {
                    OpenCounts[existingKey] = decayed;
                }
            }
            while (OpenCounts.Count > MaxOpenCounts)
            {
                var lowest = OpenCounts
                    .Where(p => !string.Equals(p.Key, trimmed, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(p => p.Value)
                    .Select(p => p.Key)
                    .FirstOrDefault();
                if (lowest is null) break;
                OpenCounts.Remove(lowest);
            }
        }
    }

    public int GetOpenCount(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || OpenCounts is not { Count: > 0 })
        {
            return 0;
        }
        return OpenCounts.TryGetValue(key.Trim(), out var count) ? count : 0;
    }

    public bool IsIndependentFavorite(IEnumerable<string> keys)
    {
        if (FavoriteKeys is not { Count: > 0 }) return false;
        foreach (var key in keys)
        {
            if (FavoriteKeys.Contains(key, StringComparer.Ordinal)) return true;
        }
        return false;
    }

    public IEnumerable<T> OrderedFavorites<T>(IEnumerable<T> items, Func<T, IReadOnlyList<string>> keys)
    {
        if (FavoriteKeys.Count == 0) return [];
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < FavoriteKeys.Count; i++)
            positions.TryAdd(FavoriteKeys[i], i);

        int Position(T item)
        {
            var first = int.MaxValue;
            foreach (var key in keys(item))
                if (positions.TryGetValue(key, out var index)) first = Math.Min(first, index);
            return first;
        }

        return items.Select(item => (Item: item, Index: Position(item)))
            .Where(pair => pair.Index != int.MaxValue).OrderBy(pair => pair.Index).Select(pair => pair.Item);
    }

    public bool MoveFavorite(IReadOnlyList<string> source, IReadOnlyList<string> target)
    {
        // A single tile may represent several shortcuts. Keep all its keys together,
        // retaining unmatched keys (e.g. temporarily unavailable apps) in the list.
        var from = FavoriteKeys.FindIndex(source.Contains);
        var to = FavoriteKeys.FindIndex(target.Contains);
        if (from < 0 || to < 0 || source.Any(target.Contains)) return false;

        var moving = FavoriteKeys.Where(source.Contains).ToList();
        FavoriteKeys.RemoveAll(source.Contains);
        var insert = FavoriteKeys.FindIndex(target.Contains) + (from < to ? 1 : 0);
        FavoriteKeys.InsertRange(insert, moving);
        return true;
    }

    public bool ToggleFavoriteKey(string primaryKey, IEnumerable<string>? allKeys = null)
    {
        FavoriteKeys ??= [];
        var candidates = allKeys is null ? [primaryKey] : allKeys.Prepend(primaryKey).Distinct(StringComparer.Ordinal).ToArray();
        var removed = FavoriteKeys.RemoveAll(existing => candidates.Contains(existing, StringComparer.Ordinal)) > 0;
        if (removed)
        {
            return false;
        }
        if (!string.IsNullOrWhiteSpace(primaryKey) && FavoriteKeys.Count < MaxFavoriteKeys)
        {
            FavoriteKeys.Add(primaryKey);
            return true;
        }
        return false;
    }

    public bool IsAppHidden(IEnumerable<string> keys)
    {
        if (keys is null || HiddenAppKeys is not { Count: > 0 })
        {
            return false;
        }
        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }
            var trimmed = key.Trim();
            if (HiddenAppKeys.Any(existing =>
                !string.IsNullOrWhiteSpace(existing)
                && string.Equals(existing.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    public bool HideApp(string key) => HideApps([key]);

    public bool HideApps(IEnumerable<string> keys)
    {
        HiddenAppKeys ??= [];
        var additions = keys.Where(key => !string.IsNullOrWhiteSpace(key)).Select(key => key.Trim())
            .Except(HiddenAppKeys.Select(key => key?.Trim() ?? ""), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (additions.Length == 0 || additions.Length > MaxHiddenAppKeys - HiddenAppKeys.Count) return false;
        HiddenAppKeys.AddRange(additions);
        return true;
    }

    public bool UnhideApp(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || HiddenAppKeys is not { Count: > 0 })
        {
            return false;
        }
        var trimmed = key.Trim();
        return HiddenAppKeys.RemoveAll(existing =>
            !string.IsNullOrWhiteSpace(existing)
            && string.Equals(existing.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    public bool UnhideApp(IEnumerable<string> keys)
    {
        if (keys is null || HiddenAppKeys is not { Count: > 0 })
        {
            return false;
        }
        var targets = keys
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (targets.Count == 0)
        {
            return false;
        }
        return HiddenAppKeys.RemoveAll(existing =>
            !string.IsNullOrWhiteSpace(existing) && targets.Contains(existing.Trim())) > 0;
    }

    public int ClearHiddenApps()
    {
        if (HiddenAppKeys is not { Count: > 0 })
        {
            return 0;
        }
        var count = HiddenAppKeys.Count;
        HiddenAppKeys.Clear();
        return count;
    }
}
