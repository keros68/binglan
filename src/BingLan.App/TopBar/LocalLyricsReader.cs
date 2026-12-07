using System.IO;
using System.Text;
using BingLan.Core.TopBar;

namespace BingLan.App.TopBar;

/// <summary>
/// Read-only loader for user-selected local <c>.lrc</c> lyric directories with strict path-traversal
/// and reparse-point guards. Never creates or modifies files on disk.
/// </summary>
internal static class LocalLyricsReader
{
    /// <summary>
    /// Validates that <paramref name="directoryPath"/> points to an existing local non-reparse directory.
    /// </summary>
    internal static string? ValidateLocalDirectory(string? directoryPath)
    {
        var normalized = LocalLyricsRules.NormalizeDirectoryPath(directoryPath);
        if (normalized is null)
        {
            return null;
        }

        try
        {
            if (!Directory.Exists(normalized)
                || !LocalFileSecurity.IsLocalDrive(normalized)
                || !LocalFileSecurity.TryCheckNoReparsePoint(normalized))
            {
                return null;
            }

            return normalized;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Attempts to find and parse a matching local <c>.lrc</c> file from <paramref name="directoryPath"/>.
    /// </summary>
    internal static LyricDocument TryLoad(string? directoryPath, string? artist, string? title)
    {
        var root = ValidateLocalDirectory(directoryPath);
        if (root is null || string.IsNullOrWhiteSpace(title))
        {
            return LyricDocument.Empty;
        }

        try
        {
            var fileNames = new List<string>();
            foreach (var filePath in Directory.EnumerateFiles(root, "*.lrc", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(filePath);
                if (!string.IsNullOrEmpty(name))
                {
                    fileNames.Add(name);
                    if (fileNames.Count >= LocalLyricsRules.MaxEnumeratedFiles)
                    {
                        break;
                    }
                }
            }

            var matchedName = LocalLyricsRules.FindBestMatchFileName(artist, title, fileNames);
            if (matchedName is null)
            {
                return LyricDocument.Empty;
            }

            var candidatePath = Path.Combine(root, matchedName);
            if (!LocalLyricsRules.IsSafeFileInsideDirectory(candidatePath, root)
                || !LocalFileSecurity.TryCheckNoReparsePoint(candidatePath))
            {
                return LyricDocument.Empty;
            }

            using var stream = new FileStream(
                candidatePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete);

            var finalPath = LocalFileSecurity.TryGetFinalLocalPath(stream.SafeFileHandle);
            if (finalPath is null || !LocalFileSecurity.IsPathUnderDirectory(finalPath, root))
            {
                return LyricDocument.Empty;
            }

            if (stream.Length <= 0 || stream.Length > LocalLyricsRules.MaxFileSizeBytes)
            {
                return LyricDocument.Empty;
            }

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var text = reader.ReadToEnd();
            var document = LyricParserRules.Parse(text);
            return document.HasLines && !LyricParserRules.IsPlaceholder(document)
                ? document
                : LyricDocument.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return LyricDocument.Empty;
        }
    }
}
