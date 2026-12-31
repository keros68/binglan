using System.Buffers;
using System.Runtime.CompilerServices;

namespace BingLan.Core.TopBar;

public enum TopBarSearchItemKind
{
    App,
    Folder,
    File
}

/// <summary>
/// One thing search can open: an application, folder or file from local search
/// sources. Pure data — the app obtains candidates and the rules score them.
/// </summary>
public sealed record TopBarSearchCandidate(
    TopBarSearchItemKind Kind,
    string DisplayName,
    string FullFileName,
    string Path);

/// <summary>A parsed global hotkey: Win32 modifier flags plus a virtual-key code.</summary>
public sealed record TopBarHotkeyBinding(uint Modifiers, int VirtualKey);

/// <summary>
/// Matching and ranking for the top bar's search, plus the hotkey text format the
/// settings persist. Everything here is pure and thread-safe: the window snapshots
/// candidates, scores them off the UI thread and marshals the result back.
/// </summary>
public static class TopBarSearchRules
{
    /// <summary>Results beyond this many matches add scroll without adding signal.</summary>
    public const int MaxResults = 24;

    /// <summary>Preferred and minimum widths (in DIP) for the centered top-bar search entry button.</summary>
    public const double DefaultCenteredEntryWidth = 260d;
    public const double MinCenteredEntryWidth = 48d;
    public const double CenteredEntryMargin = 16d;

    /// <summary>
    /// Computes the centered search entry width from the symmetric clear room left by the
    /// wider side module, preventing overlap on narrow or asymmetric top bars. Returns 0 when
    /// even the minimum width would collide so the bar can temporarily collapse the button
    /// while keeping the global hotkey active.
    /// </summary>
    public static double ComputeCenteredEntryWidth(
        double surfaceWidth,
        double leftWidth,
        double rightWidth,
        double preferredWidth = DefaultCenteredEntryWidth,
        double minWidth = MinCenteredEntryWidth,
        double margin = CenteredEntryMargin)
    {
        if (surfaceWidth <= 0d)
        {
            return preferredWidth;
        }
        var symmetricRoom = surfaceWidth - 2d * Math.Max(Math.Max(0d, leftWidth), Math.Max(0d, rightWidth)) - margin;
        return symmetricRoom < minWidth ? 0d : Math.Min(preferredWidth, symmetricRoom);
    }

    /// <summary>
    /// Reserves headroom for a dynamic-width module (such as network throughput) when
    /// computing the centered search entry's clear room, without adding blank padding to
    /// the module itself.
    /// </summary>
    public static double ComputeReservedSideWidth(
        double actualSideWidth,
        double actualModuleTextWidth,
        double reservedModuleTextWidth)
    {
        var side = Math.Max(0d, actualSideWidth);
        if (reservedModuleTextWidth <= 0d || actualModuleTextWidth <= 0d)
        {
            return side;
        }
        return side + Math.Max(0d, reservedModuleTextWidth - actualModuleTextWidth);
    }

    // Win32 RegisterHotKey modifier flags; the letters are what the settings file stores.
    public const uint ModifierAlt = 0x0001;
    public const uint ModifierControl = 0x0002;
    public const uint ModifierShift = 0x0004;
    public const uint ModifierWindows = 0x0008;

    private const int ScoreExact = 6;
    private const int ScoreWordExact = 5;
    private const int ScorePrefix = 4;
    private const int ScoreContains = 3;
    private const int ScoreFuzzy = 1;
    private static readonly char[] QuerySeparators = [' ', '　', '\t'];
    private static readonly SearchValues<char> WordSeparators = SearchValues.Create(" \t._-()[]+&，、·");
    private static readonly char[] PathSeparators = ['\\', '/'];
    private static readonly ConditionalWeakTable<TopBarSearchCandidate, CandidateKeys> KeyCache = new();

    private sealed record CandidateKeys(
        string Name,
        string FileName,
        string Initials,
        string Acronym,
        string ReadingInitials);

    /// <summary>
    /// Scores candidates against the whitespace-separated query. Every token must hit
    /// the name, pinyin initials or full file name. Regular matches rank by exact,
    /// whole-word, prefix and contains quality. Only an empty regular result enables
    /// typo matching for tokens of 4+ characters. All tokens must still match.
    /// Apps receive a fixed boost; ties fall back to kind, name and path.
    /// </summary>
    public static IReadOnlyList<TopBarSearchCandidate> Search(
        IEnumerable<TopBarSearchCandidate> candidates,
        string query,
        int limit = MaxResults,
        IReadOnlyDictionary<string, int>? openCounts = null,
        string? preferredPath = null) =>
        SearchRows(candidates, static item => item, query, limit, openCounts, preferredPath);

    /// <summary>
    /// Compacts long file paths from the middle so both the root/drive and the immediate
    /// parent folder remain visible instead of being clipped by tail ellipsis.
    /// </summary>
    public static string FormatLocation(string path, int maxLength = 52)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= maxLength)
        {
            return path;
        }

        var parts = path.Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 3)
        {
            return path;
        }

        var tail = string.Join('\\', parts[^2], parts[^1]);
        var head = parts[0] + '\\' + parts[1];
        var candidate = head + @"\…\" + tail;
        if (candidate.Length <= maxLength)
        {
            return candidate;
        }

        var shortCandidate = parts[0] + @"\…\" + tail;
        return shortCandidate.Length <= path.Length ? shortCandidate : path;
    }

    private readonly record struct ScoredRow((int Score, bool Exact, bool Preferred, int Frequency) Rank, int Index);

    /// <summary>Rank the original rows so distinct launch arguments survive without a reverse lookup.</summary>
    public static List<T> SearchRows<T>(
        IEnumerable<T> rows,
        Func<T, TopBarSearchCandidate> candidateFor,
        string query,
        int limit = int.MaxValue,
        IReadOnlyDictionary<string, int>? openCounts = null,
        string? preferredPath = null)
    {
        if (limit <= 0) return [];
        var tokens = query.Split(QuerySeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return [];
        for (var i = 0; i < tokens.Length; i++) tokens[i] = tokens[i].ToLowerInvariant();

        // The fallback may need a second pass, including for a one-shot enumerable.
        var source = rows as IReadOnlyList<T> ?? rows.ToArray();
        var exactQuery = query.Trim();
        var scored = new List<ScoredRow>();
        IComparer<ScoredRow>? bounded = null;
        int Compare(ScoredRow left, ScoredRow right)
        {
            var order = right.Rank.CompareTo(left.Rank);
            if (order != 0) return order;
            var a = candidateFor(source[left.Index]);
            var b = candidateFor(source[right.Index]);
            order = ((int)a.Kind).CompareTo((int)b.Kind);
            if (order == 0) order = string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
            if (order == 0) order = StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
            return order != 0 ? order : left.Index.CompareTo(right.Index);
        }

        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < source.Count; i++)
            {
                var candidate = candidateFor(source[i]);
                var keys = GetCandidateKeys(candidate);
                var total = 0;
                foreach (var token in tokens)
                {
                    var score = TokenScore(keys, token);
                    if (score == 0 && pass == 1)
                    {
                        score = FuzzyScore(keys.Name, token);
                    }
                    if (score == 0)
                    {
                        total = 0;
                        break;
                    }
                    total += score;
                }
                if (total > 0)
                {
                    if (candidate.Kind == TopBarSearchItemKind.App)
                    {
                        total += 2;
                    }
                    var exact = string.Equals(candidate.DisplayName, exactQuery, StringComparison.OrdinalIgnoreCase);
                    var preferred = candidate.Kind == TopBarSearchItemKind.App
                        && string.Equals(candidate.Path, preferredPath, StringComparison.OrdinalIgnoreCase);
                    var match = new ScoredRow((total, exact, preferred, ResolveOpenCount(openCounts, candidate)), i);
                    if (scored.Count < limit || limit > MaxResults)
                    {
                        scored.Add(match);
                        continue;
                    }

                    // The top bar only needs a small prefix. Sort once on overflow, then
                    // insert only better matches. Index breaks ties, so the insertion is unique.
                    if (bounded is null)
                    {
                        bounded = Comparer<ScoredRow>.Create(Compare);
                        scored.Sort(bounded);
                    }
                    if (Compare(match, scored[^1]) >= 0) continue;
                    scored.RemoveAt(scored.Count - 1);
                    scored.Insert(~scored.BinarySearch(match, bounded), match);
                }
            }
            if (scored.Count > 0 || !tokens.Any(token => token.Length >= 4))
            {
                break;
            }
        }

        if (scored.Count == 0) return [];
        if (scored.Count == 1) return [source[scored[0].Index]];
        if (bounded is null) scored.Sort(Compare);
        var count = Math.Min(limit, scored.Count);
        var matches = new List<T>(count);
        for (var i = 0; i < count; i++) matches.Add(source[scored[i].Index]);
        return matches;
    }

    private static int ResolveOpenCount(IReadOnlyDictionary<string, int>? openCounts, TopBarSearchCandidate candidate)
    {
        if (openCounts is not { Count: > 0 })
        {
            return 0;
        }
        var count = 0;
        if (!string.IsNullOrWhiteSpace(candidate.Path)
            && openCounts.TryGetValue(candidate.Path, out var pathCount)
            && pathCount > count)
        {
            count = pathCount;
        }
        return count;
    }

    private static CandidateKeys GetCandidateKeys(TopBarSearchCandidate candidate) =>
        KeyCache.GetValue(candidate, static item =>
        {
            var name = item.DisplayName.ToLowerInvariant();
            var file = item.FullFileName.ToLowerInvariant();
            var initials = Initials(item.DisplayName, out var acronym, out var contextual);
            // A name match always outranks an identical file name or initials.
            return new CandidateKeys(name, file == name ? string.Empty : file,
                initials == name ? string.Empty : initials, acronym, contextual);
        });

    private static int TokenScore(CandidateKeys keys, string token)
    {
        // The full file name carries the extension, so its match always scores one
        // step below the same hit on the display name ("微信" over "微信.lnk").
        var nameScore = Quality(keys.Name, token, 0);
        if (nameScore == ScoreExact) return nameScore;
        var score = Math.Max(
            nameScore,
            Math.Max(Quality(keys.Initials, token, 0),
                Math.Max(Quality(keys.Acronym, token, 0),
                    Math.Max(Quality(keys.ReadingInitials, token, 0), Quality(keys.FileName, token, -1)))));
        if (nameScore > 0 && score < ScoreWordExact)
        {
            foreach (var range in keys.Name.AsSpan().SplitAny(WordSeparators))
            {
                if (keys.Name.AsSpan(range).SequenceEqual(token))
                {
                    return ScoreWordExact;
                }
            }
        }
        return score;
    }

    private static int Quality(string key, string token, int offset) => key.Length < token.Length
        ? 0
        : key.Equals(token, StringComparison.Ordinal)
            ? ScoreExact + offset
            : key.StartsWith(token, StringComparison.Ordinal)
                ? ScorePrefix + offset
                : key.Contains(token, StringComparison.Ordinal)
                    ? ScoreContains + offset
                    : 0;

    private static int FuzzyScore(string name, string token)
    {
        // The distance budget grows with the token so one wrong letter in a short
        // word cannot flood the results with guesses.
        var maxDistance = token.Length switch { >= 7 => 2, >= 4 => 1, _ => 0 };
        if (maxDistance == 0)
        {
            return 0;
        }

        foreach (var range in name.AsSpan().SplitAny(WordSeparators))
        {
            var word = name.AsSpan(range);
            if (word.Length >= token.Length - maxDistance && MatchesTypoPrefix(token, word, maxDistance))
            {
                return ScoreFuzzy;
            }
        }
        return 0;
    }

    private static bool MatchesTypoPrefix(ReadOnlySpan<char> token, ReadOnlySpan<char> word, int maxDistance)
    {
        // Only the bounded word head participates. This quadratic DP is for short
        // filename tokens after an empty regular search; use a banded DP if candidate
        // sources expand to long text. Typical tokens need no heap allocation.
        var windowLength = Math.Min(word.Length, token.Length + maxDistance);
        var width = windowLength + 1;
        Span<int> buffer = width <= 128 ? stackalloc int[width * 3] : new int[width * 3];
        var previousPrevious = buffer[..width];
        var previous = buffer.Slice(width, width);
        var current = buffer.Slice(width * 2, width);
        for (var column = 0; column <= windowLength; column++)
        {
            previous[column] = column;
        }
        for (var row = 1; row <= token.Length; row++)
        {
            current[0] = row;
            var rowMinimum = row;
            for (var column = 1; column <= windowLength; column++)
            {
                var cost = token[row - 1] == word[column - 1] ? 0 : 1;
                var distance = Math.Min(
                    Math.Min(previous[column] + 1, current[column - 1] + 1),
                    previous[column - 1] + cost);
                if (row > 1 && column > 1
                    && token[row - 1] == word[column - 2]
                    && token[row - 2] == word[column - 1])
                {
                    distance = Math.Min(distance, previousPrevious[column - 2] + 1);
                }
                current[column] = distance;
                rowMinimum = Math.Min(rowMinimum, distance);
            }
            if (rowMinimum > maxDistance)
            {
                return false;
            }
            var spare = previousPrevious;
            previousPrevious = previous;
            previous = current;
            current = spare;
        }
        // The best prefix may be shorter or longer than the query after a missing
        // or extra character; the rest of the word does not consume typo budget.
        for (var column = token.Length - maxDistance; column <= windowLength; column++)
        {
            if (previous[column] <= maxDistance)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The pinyin initial letters of the text's Chinese characters, with ASCII letters
    /// and digits kept as-is ("QQ音乐" -> "qqyl"). Everything else is skipped, so the
    /// initials read as one contiguous string that prefix and substring queries match.
    /// </summary>
    public static string PinyinInitials(string text) => Initials(text, out _, out _);

    private static string Initials(string text, out string acronym, out string contextual)
    {
        acronym = contextual = string.Empty;
        if (string.IsNullOrEmpty(text)) return string.Empty;
        Span<char> letters = text.Length <= 256 ? stackalloc char[text.Length] : new char[text.Length];
        // At most every other character can start another word.
        var capacity = text.Length / 2 + 1;
        Span<char> heads = capacity <= 128 ? stackalloc char[capacity] : new char[capacity];
        var wordCount = 0;
        char[]? alternate = null;
        var length = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            char standard, reading;
            if (character >= PinyinInitialsTable.FirstCodePoint && character <= PinyinInitialsTable.LastCodePoint)
            {
                standard = PinyinInitialsTable.Letters[character - PinyinInitialsTable.FirstCodePoint];
                if (standard == '-') continue;
                var before = index > 0 ? text[index - 1] : '\0';
                var after = index + 1 < text.Length ? text[index + 1] : '\0';
                reading = character switch
                {
                    '乐' when before == '音' || after is '器' or '谱' => 'y',
                    '行' when before == '银' || after == '业' => 'h',
                    '重' when after == '庆' => 'c',
                    '长' when after is '沙' or '春' or '安' or '江' or '城' => 'c',
                    '厦' when after == '门' => 'x',
                    _ => standard
                };
            }
            else if (char.IsAsciiLetterOrDigit(character))
            {
                reading = standard = char.ToLowerInvariant(character);
                if (index == 0 || (!char.IsAsciiLetterOrDigit(text[index - 1]) && WordSeparators.Contains(text[index - 1])))
                    heads[wordCount++] = standard;
            }
            else continue;

            // Keep the original key. Allocate a second one only when a known phrase changes it.
            if (reading != standard && alternate is null)
            {
                alternate = new char[text.Length];
                letters[..length].CopyTo(alternate);
            }
            if (alternate is not null) alternate[length] = reading;
            letters[length++] = standard;
        }
        if (wordCount > 1) acronym = new string(heads[..wordCount]);
        if (alternate is not null) contextual = new string(alternate, 0, length);
        return new string(letters[..length]);
    }

    /// <summary>
    /// Parses the persisted hotkey text ("Win+Shift+F"). At least one modifier and
    /// exactly one plain key (letter, digit, F1–F24 or Space) is required — a bare key
    /// would swallow normal typing everywhere. Anything else reads as null.
    /// </summary>
    public static TopBarHotkeyBinding? ParseHotkey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        uint modifiers = 0;
        var hasKey = false;
        var virtualKey = 0;
        foreach (var rawToken in text.Split('+'))
        {
            var token = rawToken.Trim();
            if (token.Length == 0)
            {
                continue;
            }
            switch (token.ToLowerInvariant())
            {
                case "ctrl" or "control":
                    modifiers |= ModifierControl;
                    continue;
                case "alt":
                    modifiers |= ModifierAlt;
                    continue;
                case "shift":
                    modifiers |= ModifierShift;
                    continue;
                case "win" or "windows":
                    modifiers |= ModifierWindows;
                    continue;
            }

            if (hasKey || VirtualKeyFromKeyName(token) is not { } key)
            {
                return null;
            }
            hasKey = true;
            virtualKey = key;
        }

        return modifiers != 0 && hasKey ? new TopBarHotkeyBinding(modifiers, virtualKey) : null;
    }

    public static bool IsValidHotkey(string? text) => ParseHotkey(text) is not null;

    /// <summary>The canonical text form: modifiers in a fixed order, then the key.</summary>
    public static string FormatHotkey(TopBarHotkeyBinding binding)
    {
        var parts = new List<string>(5);
        if ((binding.Modifiers & ModifierControl) != 0)
        {
            parts.Add("Ctrl");
        }
        if ((binding.Modifiers & ModifierAlt) != 0)
        {
            parts.Add("Alt");
        }
        if ((binding.Modifiers & ModifierShift) != 0)
        {
            parts.Add("Shift");
        }
        if ((binding.Modifiers & ModifierWindows) != 0)
        {
            parts.Add("Win");
        }
        parts.Add(KeyNameFromVirtualKey(binding.VirtualKey) ?? "??");
        return string.Join("+", parts);
    }

    /// <summary>Letters, digits, F1–F24 and Space map straight to their virtual keys.</summary>
    public static int? VirtualKeyFromKeyName(string token) => token.ToUpperInvariant() switch
    {
        var letter when letter.Length == 1 && letter[0] is >= 'A' and <= 'Z' => letter[0],
        var digit when digit.Length == 1 && digit[0] is >= '0' and <= '9' => digit[0],
        "SPACE" or "SPACEBAR" => 0x20,
        var function when function.Length > 1
            && function[0] == 'F'
            && int.TryParse(function[1..], out var number)
            && number is >= 1 and <= 24 => 0x70 + number - 1,
        _ => null
    };

    private static string? KeyNameFromVirtualKey(int virtualKey) => virtualKey switch
    {
        0x20 => "Space",
        >= 0x70 and <= 0x87 => "F" + (virtualKey - 0x70 + 1),
        >= 0x30 and <= 0x39 => ((char)virtualKey).ToString(),
        >= 0x41 and <= 0x5A => ((char)virtualKey).ToString(),
        _ => null
    };
}
