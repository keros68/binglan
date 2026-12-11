using System.IO;
using System.Windows.Threading;

namespace BingLan.App.Services;

/// <summary>
/// Watches the folders shown by folder boxes, one non-recursive watcher per folder, and
/// reports changed folders through one shared debounce timer on the UI thread. It runs on
/// its own so a folder box stays current whether or not automatic filing is on.
/// </summary>
internal sealed class FolderViewWatchService : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(600);
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _changed = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly DispatcherTimer _timer;
    private bool _disposed;

    internal FolderViewWatchService(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(Debounce, DispatcherPriority.Background, (_, _) => Flush(), dispatcher);
        _timer.Stop();
    }

    /// <summary>A watched folder changed; raised on the UI thread with the folder path.</summary>
    internal event Action<string>? FolderChanged;

    /// <summary>Watches exactly these folders, adding and removing watchers as needed.</summary>
    internal void Watch(IEnumerable<string> folders)
    {
        if (_disposed)
        {
            return;
        }
        var wanted = folders
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Select(Path.TrimEndingDirectorySeparator)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in _watchers.Keys.Where(folder => !wanted.Contains(folder)).ToList())
        {
            _watchers[folder].Dispose();
            _watchers.Remove(folder);
        }
        foreach (var folder in wanted.Where(folder => !_watchers.ContainsKey(folder)))
        {
            if (CreateWatcher(folder) is { } watcher)
            {
                _watchers[folder] = watcher;
            }
        }
    }

    private FileSystemWatcher? CreateWatcher(string folder)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            if (!Directory.Exists(folder))
            {
                return null;
            }
            watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
            };
            watcher.Created += (_, _) => MarkChanged(folder);
            watcher.Deleted += (_, _) => MarkChanged(folder);
            watcher.Renamed += (_, _) => MarkChanged(folder);
            watcher.Changed += (_, _) => MarkChanged(folder);
            // A buffer overflow or a lost network share still ends in a fresh listing.
            watcher.Error += (_, _) => MarkChanged(folder);
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException
            or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            watcher?.Dispose();
            return null;
        }
    }

    private void MarkChanged(string folder)
    {
        lock (_gate)
        {
            _changed.Add(folder);
        }
        _timer.Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed)
            {
                _timer.Stop();
                _timer.Start();
            }
        });
    }

    private void Flush()
    {
        _timer.Stop();
        string[] folders;
        lock (_gate)
        {
            folders = [.. _changed];
            _changed.Clear();
        }
        foreach (var folder in folders)
        {
            FolderChanged?.Invoke(folder);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _timer.Stop();
        foreach (var watcher in _watchers.Values)
        {
            watcher.Dispose();
        }
        _watchers.Clear();
    }
}
