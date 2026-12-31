namespace BingLan.Core.TopBar;

/// <summary>Paths retained only for this application session. No file is inspected or modified.</summary>
public sealed class LauncherFileStash
{
    public const int MaximumItems = 128;
    private readonly List<string> _paths = [];
    public IReadOnlyList<string> Paths => _paths;

    public (int Added, int Skipped) Add(IEnumerable<string> paths)
    {
        var added = 0;
        var skipped = 0;
        foreach (var path in paths)
        {
            string normalized;
            try
            {
                if (_paths.Count == MaximumItems || string.IsNullOrWhiteSpace(path)
                    || path.Length > 4096 || !Path.IsPathFullyQualified(path))
                { skipped++; continue; }
                normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            { skipped++; continue; }
            if (_paths.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            { skipped++; continue; }
            _paths.Add(normalized);
            added++;
        }
        return (added, skipped);
    }

    public void Remove(IEnumerable<string> paths)
    {
        var removed = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _paths.RemoveAll(removed.Contains);
    }

    public void Clear() => _paths.Clear();
}
