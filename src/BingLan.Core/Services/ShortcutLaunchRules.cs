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
}
