namespace BingLan.Core.Services;

public readonly record struct EnvironmentSyncDelta(
    IReadOnlyList<KeyValuePair<string, string>> Upserts,
    IReadOnlyList<string> Removals)
{
    public bool HasChanges => Upserts.Count > 0 || Removals.Count > 0;
}

/// <summary>
/// Pure parsing and diff rules for refreshing the host process environment block from an
/// authoritative Windows user environment snapshot (<c>CreateEnvironmentBlock</c>).
/// </summary>
public static class EnvironmentBlockRules
{
    private static readonly string[] PreservedProcessPrefixes =
    [
        "BINGLAN_"
    ];

    private static readonly HashSet<string> ProtectedCoreKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "USERNAME",
        "USERDOMAIN",
        "USERPROFILE",
        "APPDATA",
        "LOCALAPPDATA",
        "SYSTEMDRIVE",
        "SYSTEMROOT",
        "WINDIR",
        "COMSPEC",
        "TEMP",
        "TMP",
        "OS",
        "NUMBER_OF_PROCESSORS",
        "PROCESSOR_ARCHITECTURE"
    };

    /// <summary>
    /// Parses a double-null-terminated Win32 Unicode environment block (<c>k=v\0k2=v2\0\0</c>),
    /// skipping hidden per-drive current-directory entries such as <c>=C:=C:\...</c>.
    /// </summary>
    public static Dictionary<string, string> ParseUnicodeBlock(ReadOnlySpan<char> block)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        while (index < block.Length)
        {
            var remaining = block[index..];
            var nul = remaining.IndexOf('\0');
            var entry = nul >= 0 ? remaining[..nul] : remaining;
            if (entry.IsEmpty)
            {
                break;
            }

            var eq = entry.IndexOf('=');
            if (eq > 0)
            {
                var key = entry[..eq].ToString();
                var value = entry[(eq + 1)..].ToString();
                result[key] = value;
            }

            if (nul < 0)
            {
                break;
            }

            index += nul + 1;
        }

        return result;
    }

    public static EnvironmentSyncDelta ComputeDelta(
        IReadOnlyDictionary<string, string> currentProcessEnv,
        IReadOnlyDictionary<string, string> freshOsEnv)
    {
        if (freshOsEnv.Count == 0)
        {
            return new EnvironmentSyncDelta([], []);
        }

        var upserts = new List<KeyValuePair<string, string>>();
        var removals = new List<string>();

        foreach (var (key, newValue) in freshOsEnv)
        {
            if (string.IsNullOrEmpty(key) || key[0] == '=')
            {
                continue;
            }

            if (HasPreservedPrefix(key) && currentProcessEnv.ContainsKey(key))
            {
                continue;
            }

            if (ProtectedCoreKeys.Contains(key)
                && string.IsNullOrWhiteSpace(newValue)
                && currentProcessEnv.TryGetValue(key, out var existingProtected)
                && !string.IsNullOrWhiteSpace(existingProtected))
            {
                continue;
            }

            if (!currentProcessEnv.TryGetValue(key, out var currentValue)
                || !string.Equals(currentValue, newValue, StringComparison.Ordinal))
            {
                upserts.Add(new KeyValuePair<string, string>(key, newValue));
            }
        }

        foreach (var (key, _) in currentProcessEnv)
        {
            if (string.IsNullOrEmpty(key)
                || key[0] == '='
                || freshOsEnv.ContainsKey(key)
                || HasPreservedPrefix(key)
                || ProtectedCoreKeys.Contains(key))
            {
                continue;
            }

            removals.Add(key);
        }

        return new EnvironmentSyncDelta(upserts, removals);
    }

    /// <summary>
    /// Computes an incremental update between two OS environment snapshots on live
    /// <c>WM_SETTINGCHANGE("Environment")</c> broadcasts so transient variables inherited
    /// only from a parent terminal session (for example <c>HTTPS_PROXY</c>) are preserved.
    /// </summary>
    public static EnvironmentSyncDelta ComputeIncrementalDelta(
        IReadOnlyDictionary<string, string> previousOsEnv,
        IReadOnlyDictionary<string, string> freshOsEnv,
        IReadOnlyDictionary<string, string> currentProcessEnv)
    {
        if (freshOsEnv.Count == 0)
        {
            return new EnvironmentSyncDelta([], []);
        }

        var upserts = new List<KeyValuePair<string, string>>();
        var removals = new List<string>();

        foreach (var (key, newValue) in freshOsEnv)
        {
            if (string.IsNullOrEmpty(key) || key[0] == '=')
            {
                continue;
            }

            var changedInOs = !previousOsEnv.TryGetValue(key, out var previousOsValue)
                || !string.Equals(previousOsValue, newValue, StringComparison.Ordinal);
            if (!changedInOs)
            {
                continue;
            }

            if (HasPreservedPrefix(key) && currentProcessEnv.ContainsKey(key))
            {
                continue;
            }

            if (ProtectedCoreKeys.Contains(key)
                && string.IsNullOrWhiteSpace(newValue)
                && currentProcessEnv.TryGetValue(key, out var existingProtected)
                && !string.IsNullOrWhiteSpace(existingProtected))
            {
                continue;
            }

            if (!currentProcessEnv.TryGetValue(key, out var currentValue)
                || !string.Equals(currentValue, newValue, StringComparison.Ordinal))
            {
                upserts.Add(new KeyValuePair<string, string>(key, newValue));
            }
        }

        foreach (var (key, _) in previousOsEnv)
        {
            if (string.IsNullOrEmpty(key)
                || key[0] == '='
                || freshOsEnv.ContainsKey(key)
                || !currentProcessEnv.ContainsKey(key)
                || HasPreservedPrefix(key)
                || ProtectedCoreKeys.Contains(key))
            {
                continue;
            }

            removals.Add(key);
        }

        return new EnvironmentSyncDelta(upserts, removals);
    }

    public static EnvironmentSyncDelta ComputeLiveBroadcastDelta(
        IReadOnlyDictionary<string, string>? previousOsEnv,
        IReadOnlyDictionary<string, string> freshOsEnv,
        IReadOnlyDictionary<string, string> currentProcessEnv)
    {
        if (previousOsEnv is not null)
        {
            return ComputeIncrementalDelta(previousOsEnv, freshOsEnv, currentProcessEnv);
        }

        // Startup OS baseline was unavailable: apply new/updated OS variables without
        // removing process-only variables inherited from a parent terminal session.
        var full = ComputeDelta(currentProcessEnv, freshOsEnv);
        return new EnvironmentSyncDelta(full.Upserts, []);
    }

    private static bool HasPreservedPrefix(string key)
    {
        foreach (var prefix in PreservedProcessPrefixes)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
