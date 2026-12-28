using System.IO;

namespace BingLan.Core.Services;

/// <summary>Limits shortcut compatibility handling to a failed default shell operation.</summary>
public static class ShortcutLaunchRules
{
    public const int ErrorNoAssociation = 1155;

    public static bool CanRetryDefaultAction(
        string? path,
        int nativeErrorCode,
        bool useShellExecute,
        string? verb,
        bool hasArguments,
        bool hasCredentials) =>
        nativeErrorCode == ErrorNoAssociation
        && useShellExecute
        && string.IsNullOrEmpty(verb)
        && !hasArguments
        && !hasCredentials
        && !string.IsNullOrWhiteSpace(path)
        && Path.IsPathFullyQualified(path)
        && !Path.EndsInDirectorySeparator(path)
        && string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> DirectExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".com", ".ps1", ".msc"
    };

    /// <summary>
    /// Checks whether a direct program/script launch without an explicit working directory or
    /// custom arguments should default its working directory to the target file's folder.
    /// Excludes shortcuts (.lnk/.url/.appref-ms) and passive documents (.pdf/.docx/etc.).
    /// </summary>
    public static bool CanAssignParentWorkingDirectory(
        string? fileName,
        string? explicitWorkingDirectory,
        bool hasArguments)
    {
        if (!string.IsNullOrWhiteSpace(explicitWorkingDirectory)
            || hasArguments
            || string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        if (!Path.IsPathFullyQualified(fileName)
            || Path.EndsInDirectorySeparator(fileName)
            || fileName.StartsWith(@"\\", StringComparison.Ordinal)
            || fileName.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        var extension = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(extension) && DirectExecutableExtensions.Contains(extension);
    }

    public static string? TryResolveDefaultWorkingDirectory(
        string? fileName,
        string? explicitWorkingDirectory,
        bool hasArguments,
        Func<string, bool> fileExists)
    {
        if (!CanAssignParentWorkingDirectory(fileName, explicitWorkingDirectory, hasArguments))
        {
            return null;
        }

        var candidate = fileName!;
        if (!fileExists(candidate))
        {
            return null;
        }

        var parent = Path.GetDirectoryName(candidate);
        return string.IsNullOrWhiteSpace(parent) ? null : parent;
    }
}
