using BingLan.Core.Models;

namespace BingLan.Core.Dock;

public static class PackagedAppRules
{
    // AppsFolder also exposes desktop shortcuts, arbitrary desktop IDs and paths.
    // Only package-family!application entries are launchable through this route.
    public static bool IsPackageEntry(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        var separator = id.IndexOf('!');
        var publisher = separator - 14;
        if (publisher <= 0 || separator == id.Length - 1 || id[publisher] != '_') return false;
        for (var i = 0; i < id.Length; i++)
        {
            if (i == separator || i == publisher || char.IsAsciiLetterOrDigit(id[i])) continue;
            if ((i < publisher || i > separator) && id[i] is '.' or '-') continue;
            return false;
        }
        return true;
    }

    public static IEnumerable<DockPinnedApp> AdditionalApps(
        IEnumerable<(string Id, string Name)> entries, bool hasCalculator)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (hasCalculator) seen.Add("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App");
        foreach (var (id, name) in entries)
        {
            if (!IsPackageEntry(id) || string.IsNullOrWhiteSpace(name) || !seen.Add(id)) continue;
            yield return new DockPinnedApp { AppUserModelId = id, DisplayName = name.Trim() };
        }
    }
}
