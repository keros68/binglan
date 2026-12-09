using System.Text;

namespace BingLan.Core.TopBar;

/// <summary>
/// Pure path-safety validation and deterministic filename matching rules for optional local <c>.lrc</c> folders.
/// </summary>
public static class LocalLyricsRules
{
    public const string LyricFileExtension = ".lrc";
    public const int MaxFileSizeBytes = 512 * 1024;
    public const int MaxEnumeratedFiles = 2000;

    private const int Gb18030CodePage = 54936;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Decodes a lyric file: a byte-order mark decides when present, otherwise strict UTF-8,
    /// and text that is not valid UTF-8 is read as GB18030, the encoding of the many Chinese
    /// <c>.lrc</c> files saved without a mark.
    /// </summary>
    public static string DecodeLyricBytes(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }
        // UTF-32 marks first: the little-endian one starts with the UTF-16 mark.
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0 && bytes[3] == 0)
        {
            return new UTF32Encoding(bigEndian: false, byteOrderMark: false).GetString(bytes, 4, bytes.Length - 4);
        }
        if (bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xFE && bytes[3] == 0xFF)
        {
            return new UTF32Encoding(bigEndian: true, byteOrderMark: false).GetString(bytes, 4, bytes.Length - 4);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(Gb18030CodePage).GetString(bytes);
        }
    }

    private static readonly char[] InvalidFileNameCharacters =
    [
        '<', '>', ':', '"', '/', '\\', '|', '?', '*'
    ];

    /// <summary>
    /// Validates and normalizes a machine-local lyrics directory path.
    /// Rejects relative paths, UNC shares, device paths, control characters, and <c>..</c> traversal segments.
    /// </summary>
    public static string? NormalizeDirectoryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim();
        if (ContainsControlChar(trimmed))
        {
            return null;
        }

        // Reject UNC shares (\\server\share) and device/extended paths (\\?\ , \\.\).
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal)
            || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return null;
        }

        if (HasParentTraversalSegment(trimmed))
        {
            return null;
        }

        if (trimmed.Length < 3
            || !char.IsAsciiLetter(trimmed[0])
            || trimmed[1] != ':'
            || (trimmed[2] != '\\' && trimmed[2] != '/'))
        {
            return null;
        }

        try
        {
            var full = Path.GetFullPath(trimmed);
            if (full.Length < 3
                || !char.IsAsciiLetter(full[0])
                || full[1] != ':'
                || full[2] != Path.DirectorySeparatorChar)
            {
                return null;
            }

            if (full.Length > 3)
            {
                full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

            return full;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns true only when <paramref name="filePath"/> is a safe <c>.lrc</c> path strictly inside
    /// <paramref name="rootDirectory"/> (with prefix-confusion and traversal guards).
    /// </summary>
    public static bool IsSafeFileInsideDirectory(string? filePath, string? rootDirectory)
    {
        var normalizedRoot = NormalizeDirectoryPath(rootDirectory);
        if (normalizedRoot is null || string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        var trimmedFile = filePath.Trim();
        if (ContainsControlChar(trimmedFile)
            || trimmedFile.StartsWith(@"\\", StringComparison.Ordinal)
            || trimmedFile.StartsWith("//", StringComparison.Ordinal)
            || HasParentTraversalSegment(trimmedFile))
        {
            return false;
        }

        if (!string.Equals(Path.GetExtension(trimmedFile), LyricFileExtension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            var fullFile = Path.GetFullPath(trimmedFile);
            var rootPrefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
                ? normalizedRoot
                : normalizedRoot + Path.DirectorySeparatorChar;
            return fullFile.Length > rootPrefix.Length
                && fullFile.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>Returns true when <paramref name="fileName"/> is a bare <c>.lrc</c> filename with no path components.</summary>
    public static bool IsSafeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        var trimmed = fileName.Trim();
        if (ContainsControlChar(trimmed)
            || trimmed.IndexOfAny(['\\', '/', ':']) >= 0
            || trimmed.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        if (!trimmed.EndsWith(LyricFileExtension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return trimmed.Length > LyricFileExtension.Length;
    }

    /// <summary>
    /// Builds ordered candidate filename stems (without <c>.lrc</c>) for matching local lyric files.
    /// </summary>
    public static IReadOnlyList<string> BuildCandidateStems(string? artist, string? title)
    {
        var result = new List<string>(6);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddStem(string? value)
        {
            var sanitized = SanitizeFileNameStem(value);
            if (sanitized.Length > 0 && seen.Add(sanitized))
            {
                result.Add(sanitized);
            }
        }

        var rawTitle = title?.Trim() ?? string.Empty;
        var rawArtist = artist?.Trim() ?? string.Empty;
        if (rawArtist.Length > 0 && rawTitle.Length > 0)
        {
            AddStem($"{rawArtist} - {rawTitle}");
            AddStem($"{rawTitle} - {rawArtist}");
        }
        AddStem(rawTitle);

        var cleanTitle = LyricTitleRules.CleanTitle(rawTitle);
        var cleanArtist = LyricTitleRules.CleanArtist(rawArtist);
        if (cleanArtist.Length > 0 && cleanTitle.Length > 0)
        {
            AddStem($"{cleanArtist} - {cleanTitle}");
            AddStem($"{cleanTitle} - {cleanArtist}");
        }
        AddStem(cleanTitle);

        return result;
    }

    /// <summary>
    /// Selects the best matching safe <c>.lrc</c> filename from <paramref name="fileNames"/>, or <c>null</c>
    /// when no match exists.
    /// </summary>
    public static string? FindBestMatchFileName(string? artist, string? title, IEnumerable<string> fileNames)
    {
        ArgumentNullException.ThrowIfNull(fileNames);
        var stems = BuildCandidateStems(artist, title);
        if (stems.Count == 0)
        {
            return null;
        }

        var safeEntries = new List<(string FileName, string Stem, string NormalizedStem)>();
        foreach (var entry in fileNames)
        {
            if (!IsSafeFileName(entry))
            {
                continue;
            }

            var stem = Path.GetFileNameWithoutExtension(entry);
            safeEntries.Add((entry, stem, NormalizeStemKey(stem)));
        }

        if (safeEntries.Count == 0)
        {
            return null;
        }

        // Pass 1: exact case-insensitive filename stem match in candidate priority order.
        foreach (var candidate in stems)
        {
            foreach (var entry in safeEntries)
            {
                if (string.Equals(entry.Stem, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return entry.FileName;
                }
            }
        }

        // Pass 2: folded (case, full-width, whitespace and separator insensitive) match in priority order.
        foreach (var candidate in stems)
        {
            var normalizedCandidate = NormalizeStemKey(candidate);
            if (normalizedCandidate.Length == 0)
            {
                continue;
            }

            foreach (var entry in safeEntries)
            {
                if (string.Equals(entry.NormalizedStem, normalizedCandidate, StringComparison.Ordinal))
                {
                    return entry.FileName;
                }
            }
        }

        return null;
    }

    /// <summary>Replaces characters illegal in Windows filenames so track names form safe file stems.</summary>
    public static string SanitizeFileNameStem(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        var lastWasSpace = false;
        foreach (var ch in value.Trim())
        {
            if (char.IsControl(ch))
            {
                continue;
            }

            var mapped = Array.IndexOf(InvalidFileNameCharacters, ch) >= 0 ? ' ' : ch;
            if (char.IsWhiteSpace(mapped))
            {
                if (!lastWasSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }
                continue;
            }

            builder.Append(mapped);
            lastWasSpace = false;
        }

        return builder.ToString().Trim(' ', '.');
    }

    private static string NormalizeStemKey(string value)
    {
        var folded = LyricTitleRules.NormalizeForCompare(value);
        if (folded.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(folded.Length);
        foreach (var ch in folded)
        {
            if (ch is '-' or '_' or '—' or '–' or '·')
            {
                continue;
            }
            builder.Append(ch);
        }

        return builder.ToString();
    }

    private static bool ContainsControlChar(string value)
    {
        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasParentTraversalSegment(string path)
    {
        foreach (var segment in path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
            {
                return true;
            }
        }
        return false;
    }
}
