using BingLan.Core.Dock;

namespace BingLan.Core.TopBar;

/// <summary>Maps a toolbar label to artwork only. A label never identifies a clickable button.</summary>
public sealed class ClassicTrayArtworkIndex
{
    private readonly Dictionary<string, string?> _sources = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string? label, string source)
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        var name = TrayArtworkMatchRules.FirstLine(label).Trim();
        if (name.Length == 0) return;
        if (!_sources.TryAdd(name, source)
            && !string.Equals(_sources[name], source, StringComparison.OrdinalIgnoreCase))
            _sources[name] = null;
    }

    public string? Find(string label)
    {
        var name = TrayArtworkMatchRules.FirstLine(label).Trim();
        if (_sources.TryGetValue(name, out var source)) return source;

        // Preserve product names containing spaces. Strip only a dotted version,
        // optionally followed by a build number. Account suffixes need a known profile.
        var build = name.IndexOf(" #", StringComparison.Ordinal);
        var versioned = build > 0 ? name[..build] : name;
        var marker = versioned.LastIndexOf(" Ver", StringComparison.OrdinalIgnoreCase);
        if (marker >= 2 && versioned.Length > marker + 4 && char.IsAsciiDigit(versioned[marker + 4]))
            versioned = versioned.Remove(marker + 1, 3);
        var product = TrayArtworkMatchRules.TrimTrailingVersionToken(versioned);
        if (product != versioned && _sources.TryGetValue(product, out source)) return source;
        return TrayAppProfile.ForTrayLabel(name) is { } app ? _sources.GetValueOrDefault(app.DisplayName) : null;
    }
}
