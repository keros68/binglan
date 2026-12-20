using System.IO;

namespace BingLan.Core.Models;

public readonly record struct LauncherIdentityInput(
    string? ExecutablePath,
    string? AppUserModelId,
    string? TargetPath,
    string? CandidatePath,
    string? Arguments,
    string DisplayName);

public static class LauncherIdentityRules
{
    // 只说明“从哪里启动”的来源统计参数，不改变程序行为（Chrome/Edge/夸克/优化大师等快捷方式常见）。
    private static readonly HashSet<string> AlwaysBenignArgumentKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "source-shortcut-location",
        "launch-from",
        "launchfrom",
        "start-from",
        "startfrom",
        "shortcut-source",
        "shortcut-location",
        "source-shortcut"
    };

    private static readonly HashSet<string> OriginCheckedArgumentKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "from",
        "shortcut",
        "source",
        "entry"
    };

    private static readonly HashSet<string> SplitOriginArgumentKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "source-shortcut-location",
        "launch-from",
        "launchfrom",
        "start-from",
        "startfrom",
        "shortcut-source",
        "shortcut-location",
        "from"
    };

    private static readonly HashSet<string> ShortcutOriginValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop",
        "desktopicon",
        "desk",
        "startmenu",
        "start",
        "taskbar",
        "shortcut",
        "quicklaunch",
        "pinned",
        "program",
        "programs",
        "menu"
    };

    private static readonly HashSet<string> WrapperExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe",
        "powershell.exe",
        "pwsh.exe",
        "wscript.exe",
        "cscript.exe",
        "mshta.exe",
        "rundll32.exe",
        "python.exe",
        "pythonw.exe",
        "conhost.exe",
        "cwp.exe",
        "bgspawn.exe",
        "runcmdu.exe"
    };

    public static string TargetKey(LauncherIdentityInput input)
    {
        if (!string.IsNullOrWhiteSpace(input.ExecutablePath))
        {
            return "exe:" + Normalize(input.ExecutablePath);
        }

        if (!string.IsNullOrWhiteSpace(input.AppUserModelId))
        {
            return "aumid:" + input.AppUserModelId.Trim().ToUpperInvariant();
        }

        return "path:" + Normalize(input.TargetPath ?? input.CandidatePath ?? string.Empty);
    }

    public static string StripBenignArguments(string? arguments, string? executablePath = null)
    {
        if (IsWrapperExecutable(executablePath))
        {
            return string.IsNullOrWhiteSpace(arguments) ? string.Empty : arguments.Trim();
        }

        var tokens = TokenizeArguments(arguments);
        if (tokens.Count == 0)
        {
            return string.Empty;
        }

        var kept = new List<string>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (IsBenignToken(token))
            {
                continue;
            }

            if (i + 1 < tokens.Count && IsBenignSplitFlag(token) && IsShortcutOriginValue(tokens[i + 1]))
            {
                i++;
                continue;
            }

            kept.Add(token);
        }

        return kept.Count == 0 ? string.Empty : string.Join(' ', kept).Trim();
    }

    private static bool IsWrapperExecutable(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        try
        {
            var fileName = Path.GetFileName(executablePath.Trim());
            return !string.IsNullOrEmpty(fileName) && WrapperExecutables.Contains(fileName);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static string NameKey(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return string.Empty;
        }

        var chars = new char[displayName.Length];
        var length = 0;
        foreach (var ch in displayName)
        {
            if (!char.IsWhiteSpace(ch))
            {
                chars[length++] = char.ToUpperInvariant(ch);
            }
        }

        return length == 0 ? string.Empty : new string(chars, 0, length);
    }

    public static IReadOnlyList<IReadOnlyList<T>> Group<T>(
        IEnumerable<T> items,
        Func<T, LauncherIdentityInput> describe)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(describe);

        var groups = new List<List<T>>();
        var roots = new List<int>();
        var groupNonEmptyArg = new List<string?>();
        var byArgs = new Dictionary<(string Target, string Args), int>();
        var byNameAny = new Dictionary<(string Target, string Name), int>();
        var byNameEmpty = new Dictionary<(string Target, string Name), int>();
        var bySquirrel = new Dictionary<string, int>(StringComparer.Ordinal);
        var matched = new List<int>(4);

        int Find(int index)
        {
            var root = index;
            while (roots[root] != root)
            {
                root = roots[root];
            }

            while (roots[index] != root)
            {
                var next = roots[index];
                roots[index] = root;
                index = next;
            }

            return root;
        }

        void Collect(int id)
        {
            var root = Find(id);
            if (!matched.Contains(root))
            {
                matched.Add(root);
            }
        }

        foreach (var item in items)
        {
            var input = describe(item);
            var tk = TargetKey(input);
            var ak = StripBenignArguments(input.Arguments, input.ExecutablePath);
            var nk = NameKey(input.DisplayName);
            var aumidAlias = !string.IsNullOrWhiteSpace(input.ExecutablePath)
                && !string.IsNullOrWhiteSpace(input.AppUserModelId)
                ? "aumid:" + input.AppUserModelId.Trim().ToUpperInvariant()
                : null;
            var squirrelAlias = TryGetSquirrelAliasKey(input.ExecutablePath, ak);

            matched.Clear();
            if (ak.Length == 0)
            {
                if (nk.Length > 0 && byNameAny.TryGetValue((tk, nk), out var idByNameAny))
                {
                    Collect(idByNameAny);
                }

                if (byArgs.TryGetValue((tk, ak), out var idByArgs))
                {
                    Collect(idByArgs);
                }

                if (aumidAlias is not null && byArgs.TryGetValue((aumidAlias, string.Empty), out var idByAumid))
                {
                    Collect(idByAumid);
                }
            }
            else
            {
                if (byArgs.TryGetValue((tk, ak), out var idByArgs))
                {
                    Collect(idByArgs);
                }

                if (nk.Length > 0 && byNameEmpty.TryGetValue((tk, nk), out var idByNameEmpty))
                {
                    Collect(idByNameEmpty);
                }
            }

            if (squirrelAlias is not null && bySquirrel.TryGetValue(squirrelAlias, out var idBySquirrel))
            {
                Collect(idBySquirrel);
            }

            int canonical;
            if (matched.Count == 0)
            {
                canonical = groups.Count;
                groups.Add([]);
                roots.Add(canonical);
                groupNonEmptyArg.Add(ak.Length > 0 ? ak : null);
            }
            else
            {
                // Keep distinct non-empty launch variants separate: an unqualified entry may join
                // a matching variant or bridge a variant with an empty-arg group, but must never
                // merge two groups that carry different non-empty arguments.
                string? effectiveArg = ak.Length > 0 ? ak : null;
                var compatible = new List<int>(matched.Count);
                foreach (var candidate in matched)
                {
                    var existingArg = groupNonEmptyArg[candidate];
                    if (existingArg is null)
                    {
                        compatible.Add(candidate);
                    }
                    else if (effectiveArg is null)
                    {
                        effectiveArg = existingArg;
                        compatible.Add(candidate);
                    }
                    else if (string.Equals(effectiveArg, existingArg, StringComparison.Ordinal))
                    {
                        compatible.Add(candidate);
                    }
                }

                if (compatible.Count == 0)
                {
                    canonical = groups.Count;
                    groups.Add([]);
                    roots.Add(canonical);
                    groupNonEmptyArg.Add(ak.Length > 0 ? ak : null);
                }
                else
                {
                    canonical = compatible[0];
                    for (var i = 1; i < compatible.Count; i++)
                    {
                        if (compatible[i] < canonical)
                        {
                            canonical = compatible[i];
                        }
                    }

                    for (var i = 0; i < compatible.Count; i++)
                    {
                        var other = compatible[i];
                        if (other == canonical)
                        {
                            continue;
                        }

                        roots[other] = canonical;
                        groups[canonical].AddRange(groups[other]);
                        groups[other].Clear();
                    }

                    if (effectiveArg is not null)
                    {
                        groupNonEmptyArg[canonical] = effectiveArg;
                    }
                }
            }

            groups[canonical].Add(item);
            if (ak.Length > 0 || groupNonEmptyArg[canonical] is null)
            {
                byArgs.TryAdd((tk, ak), canonical);
            }

            if (ak.Length == 0 && aumidAlias is not null && groupNonEmptyArg[canonical] is null)
            {
                byArgs.TryAdd((aumidAlias, string.Empty), canonical);
            }

            if (nk.Length > 0)
            {
                byNameAny.TryAdd((tk, nk), canonical);
                if (ak.Length == 0 && groupNonEmptyArg[canonical] is null)
                {
                    byNameEmpty.TryAdd((tk, nk), canonical);
                }
            }

            if (squirrelAlias is not null)
            {
                bySquirrel.TryAdd(squirrelAlias, canonical);
            }
        }

        return groups.Where(group => group.Count > 0).ToList();
    }

    public static string PreferDisplayName(
        string primaryName,
        string? executablePath,
        IEnumerable<string> shortcutNames)
    {
        ArgumentNullException.ThrowIfNull(shortcutNames);

        var trimmed = (primaryName ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            string? exeStem = null;
            try
            {
                exeStem = Path.GetFileNameWithoutExtension(executablePath);
            }
            catch (ArgumentException)
            {
            }

            if (!string.IsNullOrEmpty(exeStem)
                && string.Equals(trimmed, exeStem, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var shortcutName in shortcutNames)
                {
                    var candidate = shortcutName?.Trim();
                    if (!string.IsNullOrWhiteSpace(candidate)
                        && !string.Equals(candidate, trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        return candidate;
                    }
                }
            }
        }

        return primaryName ?? string.Empty;
    }

    public static IReadOnlySet<string> FindLaunchVariantFamilies(
        IEnumerable<(string RowKey, string TargetKey, string? Folder, bool HasArguments)> rows,
        int threshold = 3)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var families = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in rows
                     .Where(row => row.HasArguments)
                     .GroupBy(row => (row.TargetKey, Folder: row.Folder ?? string.Empty)))
        {
            var members = group.ToList();
            if (members.Count >= threshold)
            {
                foreach (var member in members)
                {
                    families.Add(member.RowKey);
                }
            }
        }

        return families;
    }

    internal static List<string> TokenizeArguments(string? arguments)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return tokens;
        }

        var index = 0;
        while (index < arguments.Length)
        {
            while (index < arguments.Length && char.IsWhiteSpace(arguments[index]))
            {
                index++;
            }

            if (index >= arguments.Length)
            {
                break;
            }

            var start = index;
            var inQuotes = false;
            while (index < arguments.Length)
            {
                var ch = arguments[index];
                if (ch == '"')
                {
                    inQuotes = !inQuotes;
                }
                else if (char.IsWhiteSpace(ch) && !inQuotes)
                {
                    break;
                }

                index++;
            }

            tokens.Add(arguments[start..index]);
        }

        return tokens;
    }

    private static bool IsBenignToken(string token)
    {
        var unquoted = token.StartsWith('"') ? token.Trim('"') : token;
        if (!TrySplitOption(unquoted, out var key, out var value))
        {
            return false;
        }

        if (AlwaysBenignArgumentKeys.Contains(key))
        {
            return true;
        }

        return OriginCheckedArgumentKeys.Contains(key) && IsShortcutOriginValue(value);
    }

    private static bool IsBenignSplitFlag(string token)
    {
        var unquoted = token.StartsWith('"') ? token.Trim('"') : token;
        var key = NormalizeOptionKey(unquoted);
        return key.Length > 0 && SplitOriginArgumentKeys.Contains(key);
    }

    private static bool TrySplitOption(string token, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;
        if (string.IsNullOrEmpty(token) || (token[0] != '-' && token[0] != '/'))
        {
            return false;
        }

        var sep = token.IndexOfAny(['=', ':']);
        if (sep <= 1)
        {
            return false;
        }

        key = NormalizeOptionKey(token[..sep]);
        value = token[(sep + 1)..];
        return key.Length > 0;
    }

    private static string NormalizeOptionKey(string rawFlag)
    {
        if (string.IsNullOrEmpty(rawFlag) || (rawFlag[0] != '-' && rawFlag[0] != '/'))
        {
            return string.Empty;
        }

        var trimmed = rawFlag.TrimStart('-', '/');
        return trimmed.Length == 0 ? string.Empty : trimmed.Replace('_', '-');
    }

    private static bool IsShortcutOriginValue(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim().Trim('"');
        if (trimmed.Length == 0)
        {
            return false;
        }

        var compact = trimmed.Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal);
        return ShortcutOriginValues.Contains(compact);
    }

    public static string? TryGetSquirrelAliasKey(string? executablePath, string strippedArgs, string? workingDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        var normalizedExe = Normalize(executablePath);
        var fileName = Path.GetFileName(normalizedExe);
        var parentDir = Path.GetDirectoryName(normalizedExe);
        if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(parentDir))
        {
            return null;
        }

        var updater = string.Equals(fileName, "UPDATE.EXE", StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            var directory = Normalize(workingDirectory);
            if (directory != parentDir && !(updater && SquirrelRoot(directory) == parentDir)) return null;
        }

        if (updater)
        {
            var tokens = TokenizeArguments(strippedArgs);
            string? targetExe = null;
            for (var i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i].Trim('"');
                if (string.Equals(token, "--processStart", StringComparison.OrdinalIgnoreCase))
                {
                    if (targetExe is not null || i + 1 >= tokens.Count)
                    {
                        return null;
                    }

                    targetExe = tokens[++i].Trim('"');
                    continue;
                }

                if (token.StartsWith("--processStart=", StringComparison.OrdinalIgnoreCase))
                {
                    if (targetExe is not null)
                    {
                        return null;
                    }

                    targetExe = token["--processStart=".Length..].Trim('"');
                    continue;
                }

                // Any extra argument (e.g. --process-start-args) represents a distinct launch variant.
                return null;
            }

            if (string.IsNullOrWhiteSpace(targetExe)
                || targetExe.IndexOfAny(['\\', '/']) >= 0)
            {
                return null;
            }

            if (!targetExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                targetExe += ".exe";
            }

            return "squirrel:" + Path.Combine(parentDir, targetExe).ToUpperInvariant();
        }

        if (strippedArgs.Length == 0 && SquirrelRoot(parentDir) is { Length: > 0 } root)
        {
            return "squirrel:" + Path.Combine(root, fileName).ToUpperInvariant();
        }

        return null;

        static string? SquirrelRoot(string directory)
        {
            var name = Path.GetFileName(directory);
            return name.Length > 4 && name.StartsWith("APP-", StringComparison.Ordinal) && char.IsAsciiDigit(name[4])
                ? Path.GetDirectoryName(directory) : null;
        }
    }

    private static string Normalize(string path)
    {
        var trimmed = path.Trim();
        if (Path.IsPathFullyQualified(trimmed))
        {
            try
            {
                trimmed = Path.GetFullPath(trimmed);
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
            {
            }

            trimmed = trimmed.TrimEnd('\\', '/');
        }

        return trimmed.ToUpperInvariant();
    }
}
