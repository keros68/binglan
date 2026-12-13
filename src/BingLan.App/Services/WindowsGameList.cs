using System.IO;
using System.Security;
using BingLan.App.Dock;
using BingLan.Core.Dock;
using Microsoft.Win32;

namespace BingLan.App.Services;

/// <summary>
/// Programs Windows itself has recorded as games for Game Bar and Game Mode, including those
/// the user marked there. Read in the background when asked for; nothing is stored or sent.
/// </summary>
internal static class WindowsGameList
{
    private const string ChildrenKey = @"System\GameConfigStore\Children";
    private const long RefreshMs = 60_000;
    private static volatile IReadOnlySet<string> _paths = new HashSet<string>();
    private static long _nextReadAt;

    internal static bool IsKnownGame(uint processId)
    {
        RefreshIfStale();
        return DockVacateRules.IsKnownGameExecutable(WindowCatalog.ExecutablePathOf(processId), _paths);
    }

    // The caller gets the previous list. The full-screen watcher asks again within seconds.
    private static void RefreshIfStale()
    {
        var now = Environment.TickCount64;
        var due = Volatile.Read(ref _nextReadAt);
        if (now >= due && Interlocked.CompareExchange(ref _nextReadAt, now + RefreshMs, due) == due)
        {
            _ = Task.Run(() =>
            {
                if (Read() is { } paths)
                {
                    _paths = paths;
                }
            });
        }
    }

    /// <summary>The recorded games, or null when the list cannot be read.</summary>
    internal static IReadOnlySet<string>? Read()
    {
        try
        {
            using var children = Registry.CurrentUser.OpenSubKey(ChildrenKey);
            if (children is null)
            {
                return DockVacateRules.GamePaths([]);
            }
            var paths = new List<string?>();
            foreach (var name in children.GetSubKeyNames())
            {
                using var child = children.OpenSubKey(name);
                paths.Add(child?.GetValue("MatchedExeFullPath") as string);
            }
            return DockVacateRules.GamePaths(paths);
        }
        catch (Exception exception) when (exception is IOException or SecurityException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
