using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.App.Services;

internal sealed record ResidentApp(
    LauncherPanelEntry Entry,
    string Name,
    IReadOnlyList<string> Keys,
    LauncherCategory Category,
    bool InOverview);

/// <summary>A chip above the grid: all apps, one category, or one of the user's groups.</summary>
internal sealed record ResidentChip(string Key, string Name, int Count);

internal sealed record ResidentCatalog(IReadOnlyList<ResidentApp> Apps, IReadOnlyList<ResidentChip> Chips,
    IReadOnlyList<LauncherCategory> Categories)
{
    internal const string AllKey = "all";

    internal static ResidentCatalog Empty { get; } = new([], [new ResidentChip(AllKey, "全部", 0)], []);

    /// <summary>The apps a chip shows, in grid order.</summary>
    internal IReadOnlyList<ResidentApp> AppsFor(string? chipKey, IReadOnlyList<LauncherGroupState> groups)
    {
        if (chipKey is null or AllKey)
        {
            return Apps.Where(app => app.InOverview).ToArray();
        }
        if (Categories.Any(category => category.Key == chipKey))
        {
            return Apps.Where(app => app.Category.Key == chipKey).ToArray();
        }
        if (chipKey.StartsWith("group:", StringComparison.Ordinal)
            && Guid.TryParse(chipKey[6..], out var id)
            && groups.FirstOrDefault(group => group.Id == id) is { } match)
        {
            var members = match.Members.Select(member => member.Key).ToHashSet(StringComparer.Ordinal);
            return Apps.Where(app => app.Keys.Any(members.Contains)).ToArray();
        }
        return Apps.Where(app => app.InOverview).ToArray();
    }

    /// <summary>Name and pinyin-initial search across every app the card knows, hidden categories included.</summary>
    internal IReadOnlyList<ResidentApp> Search(string query, IReadOnlyDictionary<string, int>? openCounts)
    {
        var byCandidate = Apps.ToLookup(app => app.Entry.Candidate);
        return TopBarSearchRules.Search(byCandidate.Select(group => group.Key), query, int.MaxValue, openCounts)
            .SelectMany(candidate => byCandidate[candidate])
            .ToArray();
    }
}

/// <summary>
/// Turns the overview card's snapshot into the resident card's app list: one tile per app
/// identity, hidden apps left out, categories resolved the same way the overview card does.
/// </summary>
internal static class ResidentLauncherCatalog
{
    internal static ResidentCatalog Build(
        LauncherPanelSnapshot snapshot,
        IDictionary<string, LauncherAppCategory> overrides,
        LauncherPreferencesState preferences,
        IReadOnlyList<LauncherGroupState> groups)
    {
        var entries = snapshot.Favorites.Concat(snapshot.Entries)
            .Where(entry => entry.Candidate.Kind == TopBarSearchItemKind.App);
        var merged = LauncherPanelWindow.GroupEntries(entries, LauncherPanelWindow.GroupApplicationKeys(groups))
            .Select(Merge)
            .Where(item => !preferences.IsAppHidden(item.Keys))
            .ToList();

        var families = LauncherIdentityRules.FindLaunchVariantFamilies(merged.Select(item => (
            item.Entry.Key,
            LauncherIdentityRules.TargetKey(LauncherPanelWindow.IdentityOf(item.Entry)),
            item.Folder,
            LauncherIdentityRules.StripBenignArguments(item.Entry.Pinned?.Arguments).Length > 0)));
        var effective = preferences.Categories.Resolve(merged.Select(item => (
            item.Entry.Key, item.Keys, LauncherAppCategoryRules.Classify(item.Entry.Candidate.DisplayName,
                item.Entry.Candidate.Path, item.Entry.Pinned?.Arguments, item.Folder))),
            overrides, families, preferences.HideSystemToolsInOverview);

        var apps = merged.Select(item =>
            {
                var category = effective[item.Entry.Key];
                var inOverview = category.BuiltIn != LauncherAppCategory.Auxiliary
                    && !(preferences.HideSystemToolsInOverview && category.BuiltIn == LauncherAppCategory.SystemTools);
                return new ResidentApp(item.Entry, item.Entry.Candidate.DisplayName, item.Keys, category, inOverview);
            })
            .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        var chips = new List<ResidentChip> { new(ResidentCatalog.AllKey, "全部", apps.Count(app => app.InOverview)) };
        var categories = preferences.Categories.Active.ToArray();
        var counts = apps.ToLookup(app => app.Category);
        foreach (var category in categories)
        {
            if (category.BuiltIn == LauncherAppCategory.Auxiliary
                || (preferences.HideSystemToolsInOverview && category.BuiltIn == LauncherAppCategory.SystemTools))
            {
                continue;
            }
            var count = counts[category].Count();
            if (count > 0 || category.BuiltIn is null)
            {
                chips.Add(new ResidentChip(category.Key, category.Name, count));
            }
        }
        foreach (var group in groups)
        {
            var members = group.Members.Select(member => member.Key).ToHashSet(StringComparer.Ordinal);
            var count = apps.Count(app => app.Keys.Any(members.Contains));
            if (count > 0)
            {
                chips.Add(new ResidentChip("group:" + group.Id.ToString("N"), group.Name, count));
            }
        }
        return new ResidentCatalog(apps, chips, categories);
    }

    private static (LauncherPanelEntry Entry, IReadOnlyList<string> Keys, string? Folder) Merge(IReadOnlyList<LauncherPanelEntry> group)
    {
        var primary = group.FirstOrDefault(entry => !entry.IsSavedFallback && entry.Pinned is not null)
            ?? group.FirstOrDefault(entry => !entry.IsSavedFallback)
            ?? group[0];
        var folder = group.Select(entry => entry.StartMenuFolder).FirstOrDefault(name => !string.IsNullOrEmpty(name));
        var merged = primary;
        var preferredName = LauncherIdentityRules.PreferDisplayName(
            merged.Candidate.DisplayName,
            merged.Pinned?.ExecutablePath,
            group.Where(entry => entry.IconSource is not null).Select(entry => entry.Candidate.DisplayName));
        if (!string.Equals(preferredName, merged.Candidate.DisplayName, StringComparison.Ordinal))
        {
            merged = merged with { Candidate = merged.Candidate with { DisplayName = preferredName } };
        }
        if (merged.IconSource is null
            && string.IsNullOrWhiteSpace(merged.Pinned?.IconFile)
            && string.IsNullOrWhiteSpace(merged.Pinned?.AppUserModelId)
            && group.Select(entry => entry.IconSource).FirstOrDefault(path => !string.IsNullOrEmpty(path)) is { } shortcutIcon)
        {
            merged = merged with { IconSource = shortcutIcon };
        }
        var keys = group.Select(entry => entry.Key).Prepend(primary.Key).Distinct(StringComparer.Ordinal).ToArray();
        return (merged, keys, folder);
    }
}
