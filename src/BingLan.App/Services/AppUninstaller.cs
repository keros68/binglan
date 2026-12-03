using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace BingLan.App.Services;

/// <summary>
/// Starts the uninstaller that setup placed next to the app. The portable zip copy has
/// none, so it offers no uninstall.
/// </summary>
internal static class AppUninstaller
{
    private const string FallbackFileName = "unins000.exe";
    private const string UninstallRegistrySubKey =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6DCB614F-9EE3-4A65-AA58-B132F45F12F8}_is1";

    internal static string? Find(string? executablePath)
    {
        if (string.IsNullOrEmpty(executablePath) ||
            Path.GetDirectoryName(executablePath) is not { } folder)
        {
            return null;
        }

        var normalizedFolder = NormalizeFolder(folder);
        if (TryFindFromRegistry(normalizedFolder, out var registeredPath, out var hasRegistryEntry))
        {
            return registeredPath;
        }

        // If BingLan's own uninstall key exists for a different install location, do not
        // mistake another Inno app's unins000.exe in a portable folder for BingLan's.
        if (hasRegistryEntry)
        {
            return null;
        }

        var fallback = Path.Combine(folder, FallbackFileName);
        return File.Exists(fallback) ? fallback : null;
    }

    private static bool TryFindFromRegistry(string normalizedFolder, out string? uninstallerPath, out bool hasRegistryEntry)
    {
        uninstallerPath = null;
        hasRegistryEntry = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegistrySubKey);
            if (key is null)
            {
                return false;
            }
            hasRegistryEntry = true;

            if (key.GetValue("UninstallString") is string rawCommand
                && ExtractExecutablePath(rawCommand) is { } candidate
                && Path.GetDirectoryName(candidate) is { } candidateFolder
                && string.Equals(NormalizeFolder(candidateFolder), normalizedFolder, StringComparison.OrdinalIgnoreCase)
                && File.Exists(candidate))
            {
                uninstallerPath = candidate;
                return true;
            }
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }

        return false;
    }

    private static string? ExtractExecutablePath(string command)
    {
        var trimmed = command.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }
        if (trimmed[0] == '"')
        {
            var endQuote = trimmed.IndexOf('"', 1);
            return endQuote > 1 ? trimmed[1..endQuote] : null;
        }
        var space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    private static string NormalizeFolder(string folder)
    {
        try
        {
            return Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    /// <summary>Returns null once started, or why it could not start.</summary>
    internal static string? Start(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
            or InvalidOperationException)
        {
            return exception.Message;
        }
    }
}
