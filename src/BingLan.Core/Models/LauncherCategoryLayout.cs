using System.Text.Json.Serialization;

namespace BingLan.Core.Models;

/// <summary>Built-ins keep their classifier identity. Custom categories keep their id across renames.</summary>
public sealed record LauncherCategory(LauncherAppCategory? BuiltIn, string Name, Guid Id = default, bool Removed = false)
{
    [JsonIgnore] public string Key => BuiltIn is { } kind ? "cat:" + kind : "custom:" + Id.ToString("N");
    [JsonIgnore] public bool CanEdit => BuiltIn is not (LauncherAppCategory.Unclassified or LauncherAppCategory.Auxiliary);
}

/// <summary>Machine-local application navigation shared by the panel and the resident card.</summary>
public sealed class LauncherCategoryLayout
{
    private static readonly LauncherCategory[] Defaults = LauncherAppCategoryRules.OrderedCategories
        .Select(kind => new LauncherCategory(kind, LauncherAppCategoryRules.DisplayName(kind))).ToArray();

    public List<LauncherCategory> Items { get; set; } = [.. Defaults];
    public Dictionary<string, Guid> CustomAssignments { get; set; } = new(StringComparer.Ordinal);
    // A deleted category sends its members to Other only if no merged shortcut has an explicit choice.
    public HashSet<string> OtherFallbackKeys { get; set; } = new(StringComparer.Ordinal);

    [JsonIgnore] public IEnumerable<LauncherCategory> Active => Items.Where(item => !item.Removed);

    public void Normalize()
    {
        var clean = new List<LauncherCategory>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var custom = new HashSet<Guid>();
        foreach (var item in Items ?? [])
        {
            if (item is null) continue;
            var original = Defaults.FirstOrDefault(entry => entry.BuiltIn == item.BuiltIn);
            if (original is null && (item.BuiltIn is not null || item.Id == Guid.Empty || item.Removed)) continue;
            if (seen.Contains(item.Key)) continue;
            var name = original is { CanEdit: false } || (original is not null && item.Removed)
                ? original.Name : ValidName(item.Name, item.BuiltIn);
            if (name is null || !names.Add(name))
            {
                if (original is null) continue;
                name = original.Name;
                names.Add(name);
            }
            seen.Add(item.Key);
            if (original is null) custom.Add(item.Id);
            clean.Add(original is null ? item with { Name = name }
                : original.CanEdit ? original with { Name = name, Removed = item.Removed } : original);
        }
        clean.AddRange(Defaults.Where(item => !seen.Contains(item.Key)));
        Items = clean;
        CustomAssignments = (CustomAssignments ?? []).Where(pair =>
                !string.IsNullOrWhiteSpace(pair.Key) && custom.Contains(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        OtherFallbackKeys ??= new(StringComparer.Ordinal);
        OtherFallbackKeys.RemoveWhere(key => string.IsNullOrWhiteSpace(key) || CustomAssignments.ContainsKey(key));
    }

    private static string? ValidName(string? name, LauncherAppCategory? kind)
    {
        var value = LauncherGroupRules.NormalizeName(name);
        // Keep default names available even while a category is removed or renamed.
        return value is null or "全部应用" or "已隐藏" or "恢复自动分类"
            || Defaults.Any(item => item.BuiltIn != kind && string.Equals(item.Name, value, StringComparison.OrdinalIgnoreCase))
            ? null : value;
    }

    public LauncherCategory? SaveName(LauncherCategory? current, string? name)
    {
        var value = ValidName(name, current?.BuiltIn);
        if (value is null || Items.Any(item => item != current && string.Equals(item.Name, value, StringComparison.OrdinalIgnoreCase)))
            return null;
        if (current is null)
        {
            var created = new LauncherCategory(null, value, Guid.NewGuid());
            var index = Items.FindIndex(item => !item.CanEdit);
            Items.Insert(index < 0 ? Items.Count : index, created);
            return created;
        }
        var i = Items.IndexOf(current);
        if (i < 0 || !current.CanEdit || current.Removed) return null;
        return Items[i] = current with { Name = value };
    }

    public bool Move(LauncherCategory source, LauncherCategory destination)
    {
        var from = Items.IndexOf(source);
        var to = Items.IndexOf(destination);
        if (from < 0 || to < 0 || from == to || source.Removed || destination.Removed
            || !source.CanEdit || !destination.CanEdit) return false;
        Items.RemoveAt(from);
        Items.Insert(to, source);
        return true;
    }

    public bool Remove(LauncherCategory item, IDictionary<string, LauncherAppCategory> overrides)
    {
        var i = Items.IndexOf(item);
        if (i < 0 || item.Removed || !item.CanEdit) return false;
        if (item.BuiltIn is { } kind)
        {
            Items[i] = new LauncherCategory(kind, LauncherAppCategoryRules.DisplayName(kind), Removed: true);
        }
        else
        {
            Items.RemoveAt(i);
            foreach (var key in CustomAssignments.Where(pair => pair.Value == item.Id).Select(pair => pair.Key).ToArray())
            {
                CustomAssignments.Remove(key);
                if (!overrides.ContainsKey(key)) OtherFallbackKeys.Add(key);
            }
        }
        return true;
    }

    public void RestoreDefaults() => Items = [.. Defaults.Where(item => item.CanEdit),
        .. Items.Where(item => item.BuiltIn is null), .. Defaults.Where(item => !item.CanEdit)];

    public bool Assign(string key, IReadOnlyList<string> aliases, LauncherCategory? category,
        IDictionary<string, LauncherAppCategory> overrides)
    {
        if (category is not null && (category.Removed || !Active.Any(item => item.Key == category.Key))) return false;
        foreach (var alias in aliases)
        {
            overrides.Remove(alias);
            CustomAssignments.Remove(alias);
            OtherFallbackKeys.Remove(alias);
        }
        if (category?.BuiltIn is { } kind) overrides[key] = kind;
        else if (category is not null) CustomAssignments[key] = category.Id;
        return true;
    }

    public Dictionary<string, LauncherCategory> Resolve(
        IEnumerable<(string Key, IReadOnlyList<string> Aliases, LauncherAppCategory Automatic)> apps,
        IDictionary<string, LauncherAppCategory>? overrides, IReadOnlySet<string> variants, bool hideSystemTools,
        IReadOnlySet<string>? hidden = null)
    {
        var builtIns = Items.Where(item => item.BuiltIn.HasValue).ToDictionary(item => item.BuiltIn!.Value);
        var custom = Items.Where(item => !item.BuiltIn.HasValue).ToDictionary(item => item.Id);
        var result = new Dictionary<string, LauncherCategory>(StringComparer.Ordinal);
        var raw = new List<(string, LauncherAppCategory, bool)>();
        foreach (var (key, aliases, automatic) in apps)
        {
            var kind = automatic;
            var manual = false;
            LauncherCategory? assigned = null;
            foreach (var alias in aliases)
            {
                // Older versions edit built-ins only. Check every alias before using an
                // assignment that an older version could only preserve, not update.
                if (overrides is not null && overrides.TryGetValue(alias, out var chosen))
                {
                    kind = chosen;
                    manual = true;
                    break;
                }
                if (assigned is null && CustomAssignments.TryGetValue(alias, out var id))
                    custom.TryGetValue(id, out assigned);
            }
            if (!manual && assigned is not null)
            {
                result[key] = assigned;
                continue;
            }
            if (!manual && OtherFallbackKeys.Count > 0 && aliases.Any(OtherFallbackKeys.Contains))
            {
                result[key] = builtIns[LauncherAppCategory.Unclassified];
                continue;
            }
            if (!builtIns.ContainsKey(kind)) kind = LauncherAppCategory.Unclassified;
            if (!manual && kind == LauncherAppCategory.Unclassified && variants.Contains(key))
                kind = LauncherAppCategory.Auxiliary;
            // Hidden rows keep their label but never affect the visible category counts.
            if (hidden?.Contains(key) == true)
            {
                result[key] = DisplayCategory(kind);
                continue;
            }
            // System tools hidden as a class must not fold into the visible Other category.
            if (hideSystemTools && kind == LauncherAppCategory.SystemTools)
            {
                result[key] = builtIns[kind];
                continue;
            }
            raw.Add((key, kind, manual));
        }
        foreach (var (key, kind) in LauncherAppCategoryRules.ResolveEffectiveCategories(raw, StringComparer.Ordinal))
            result[key] = DisplayCategory(kind);
        return result;

        LauncherCategory DisplayCategory(LauncherAppCategory kind) =>
            builtIns[kind].Removed ? builtIns[LauncherAppCategory.Unclassified] : builtIns[kind];
    }
}
