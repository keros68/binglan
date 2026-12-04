namespace BingLan.Core.Services;

/// <summary>
/// Removes what an in-app update leaves behind: the downloaded installer, which is no
/// longer needed once the new version runs, and old installer logs.
/// </summary>
public static class UpdateLeftoverCleaner
{
    public const string InstallerPattern = "BingLan-Setup-*.exe";
    public const string InstallLogPattern = "update-install-*.log";

    /// <summary>The newest log stays so a failed update can still be diagnosed.</summary>
    public const int InstallLogsToKeep = 1;

    /// <summary>
    /// Deletes downloaded installers in <paramref name="downloadDirectory"/> and all but the
    /// newest <see cref="InstallLogsToKeep"/> install logs in <paramref name="logDirectory"/>.
    /// Run it at startup, when no download is in progress. A file still held open (an
    /// installer that has not finished) is left for the next start. Returns the count removed.
    /// </summary>
    public static int Clean(string downloadDirectory, string logDirectory)
    {
        var removed = 0;
        foreach (var path in Enumerate(downloadDirectory, InstallerPattern))
        {
            removed += TryDelete(path) ? 1 : 0;
        }

        var logs = Enumerate(logDirectory, InstallLogPattern)
            .OrderByDescending(path => File.GetLastWriteTimeUtc(path))
            .Skip(InstallLogsToKeep);
        foreach (var path in logs.ToList())
        {
            removed += TryDelete(path) ? 1 : 0;
        }
        return removed;
    }

    private static IEnumerable<string> Enumerate(string directory, string pattern)
    {
        try
        {
            return Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, pattern).ToList()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
