using System.IO;
using BingLan.Core.Dock;
using BingLan.Core.Services;
using BingLan.Core.TopBar;

namespace BingLan.Core.Models;

/// <summary>
/// Pure rules deciding which launcher entries can be started with Windows UAC elevation
/// (ShellExecute "runas") and recognizing user-cancelled UAC prompts.
/// </summary>
public static class LauncherElevationRules
{
    public const int ErrorCancelled = 1223;

    private static readonly HashSet<string> ElevatedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe",
        ".com",
        ".bat",
        ".cmd",
        ".msc",
        ".msi",
        ".lnk"
    };

    public static string? ResolveElevatedTargetPath(
        TopBarSearchItemKind kind,
        DockPinnedApp? pinned,
        string? candidatePath)
    {
        if (kind == TopBarSearchItemKind.Folder)
        {
            return null;
        }

        var path = pinned is not null
            ? pinned.TargetPath ?? pinned.ExecutablePath
            : candidatePath;
        return SupportsRunAs(path) ? path!.Trim() : null;
    }

    public static bool CanRunAsAdministrator(
        TopBarSearchItemKind kind,
        DockPinnedApp? pinned,
        string? candidatePath) =>
        ResolveElevatedTargetPath(kind, pinned, candidatePath) is not null;

    public static bool SupportsRunAs(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var trimmed = path.Trim();
        if (FileMappingService.IsShellEntry(trimmed)
            || !Path.IsPathFullyQualified(trimmed)
            || Path.EndsInDirectorySeparator(trimmed))
        {
            return false;
        }

        if (DockFileDropRules.IsFrameHostPath(trimmed) || IsProtectedPackagePath(trimmed))
        {
            return false;
        }

        var extension = Path.GetExtension(trimmed);
        return !string.IsNullOrEmpty(extension) && ElevatedExtensions.Contains(extension);
    }

    // Protected Store package install folders (e.g. C:\Program Files\WindowsApps\<pkg>\...)
    // cannot be launched directly via ShellExecute "runas", while per-user App Execution
    // Aliases under %LOCALAPPDATA%\Microsoft\WindowsApps\ (such as wt.exe) can.
    public static bool IsProtectedPackagePath(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)
        && !path.Contains(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    public static bool IsUacCancelled(int nativeErrorCode) =>
        nativeErrorCode == ErrorCancelled;
}
