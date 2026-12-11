using System.IO;
using System.Windows.Threading;

namespace BingLan.App.Services;

/// <summary>
/// Watches the folders shown by folder boxes, one non-recursive watcher per folder, and
/// reports changed folders through one shared timer on the UI thread: the first change
/// starts it and later ones join the same batch, so a folder that never stops changing
/// cannot hold back the others. A folder that cannot be watched (offline share, missing
/// drive) is retried by one slow timer that runs only while such a folder exists. It runs
/// on its own so a folder box stays current whether or not automatic filing is on.
/// </summary>
internal sealed class FolderViewWatchService : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan UnavailableRetry = TimeSpan.FromSeconds(30);
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _changed = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _retryTimer;
    private readonly HashSet<string> _unavailable = new(StringComparer.OrdinalIgnoreCase);
    private bool _batchScheduled;
    // Unavailable folders whose retry check is still running; each folder waits only for
    // its own check, never for a slow neighbour.
    private readonly HashSet<string> _retrying = new(StringComparer.OrdinalIgnoreCase);
    // Folders handed to Watch whose first check is still running off the UI thread, with
    // the request number of that check, so a check left over from an earlier request for
    // the same folder cannot settle the current one.
    private readonly Dictionary<string, long> _pending = new(StringComparer.OrdinalIgnoreCase);
    private long _request;
    private bool _disposed;

    internal FolderViewWatchService(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(Debounce, DispatcherPriority.Background, (_, _) => Flush(), dispatcher);
        _timer.Stop();
        _retryTimer = new DispatcherTimer(UnavailableRetry, DispatcherPriority.Background, (_, _) => RetryUnavailable(), dispatcher);
        _retryTimer.Stop();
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
        _unavailable.IntersectWith(wanted);
        foreach (var folder in _pending.Keys.Where(folder => !wanted.Contains(folder)).ToList())
        {
            _pending.Remove(folder);
        }
        foreach (var folder in wanted.Where(folder => !_watchers.ContainsKey(folder)
            && !_unavailable.Contains(folder) && !_pending.ContainsKey(folder)))
        {
            var request = ++_request;
            _pending[folder] = request;
            _ = ProbeAndWatchAsync(folder, request);
        }
    }

    /// <summary>
    /// Checks one folder off the UI thread, since a lost share or a sleeping drive can hold
    /// the check for the network timeout, then watches it if it answered; each folder is
    /// checked on its own so a slow one holds back no other. Once a watch is in place the
    /// folder is reported changed, which covers anything that changed while it was being
    /// checked or while it was away. A folder that did not answer waits for the retry timer.
    /// </summary>
    /// <param name="request">The pending request number, or null for a retry.</param>
    private async Task ProbeAndWatchAsync(string folder, long? request)
    {
        bool reachable;
        try
        {
            reachable = await Task.Run(() => Directory.Exists(folder)).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            reachable = false;
        }
        var current = request is { } number
            ? _pending.TryGetValue(folder, out var pendingNumber) && pendingNumber == number
            : _unavailable.Contains(folder);
        if (_disposed || !current || _watchers.ContainsKey(folder))
        {
            return;
        }
        _pending.Remove(folder);
        if (reachable && CreateWatcher(folder) is { } watcher)
        {
            _watchers[folder] = watcher;
            _unavailable.Remove(folder);
            FolderChanged?.Invoke(folder);
        }
        else
        {
            _unavailable.Add(folder);
        }
        UpdateRetryTimer();
    }

    private void RetryUnavailable()
    {
        foreach (var folder in _unavailable.Where(folder => !_retrying.Contains(folder)).ToList())
        {
            _retrying.Add(folder);
            _ = RetryOneAsync(folder);
        }
    }

    private async Task RetryOneAsync(string folder)
    {
        try
        {
            await ProbeAndWatchAsync(folder, request: null).ConfigureAwait(true);
        }
        finally
        {
            _retrying.Remove(folder);
        }
    }

    private void UpdateRetryTimer()
    {
        if (_unavailable.Count > 0 && !_disposed)
        {
            if (!_retryTimer.IsEnabled)
            {
                _retryTimer.Start();
            }
        }
        else
        {
            _retryTimer.Stop();
        }
    }

    private FileSystemWatcher? CreateWatcher(string folder)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = false,
                // Attributes too: hiding or unhiding an entry changes what the box shows.
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                    | NotifyFilters.Attributes
            };
            watcher.Created += (_, _) => MarkChanged(folder);
            watcher.Deleted += (_, _) => MarkChanged(folder);
            watcher.Renamed += (_, _) => MarkChanged(folder);
            watcher.Changed += (_, _) => MarkChanged(folder);
            // A buffer overflow or a lost network share: list again, and rebuild the watcher
            // through the retry path, since a broken watcher may raise nothing more.
            watcher.Error += (_, _) =>
            {
                MarkChanged(folder);
                _timer.Dispatcher.BeginInvoke(() => RebuildBroken(folder, watcher));
            };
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

    private void RebuildBroken(string folder, FileSystemWatcher broken)
    {
        if (_disposed || !_watchers.TryGetValue(folder, out var current) || !ReferenceEquals(current, broken))
        {
            return;
        }
        _watchers.Remove(folder);
        broken.Dispose();
        _unavailable.Add(folder);
        UpdateRetryTimer();
    }

    private void MarkChanged(string folder)
    {
        bool schedule;
        lock (_gate)
        {
            _changed.Add(folder);
            // One dispatch per batch: a folder raising events nonstop queues nothing more
            // until the batch has been reported.
            schedule = !_batchScheduled;
            _batchScheduled = true;
        }
        if (schedule)
        {
            _timer.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (!_disposed && !_timer.IsEnabled)
                {
                    _timer.Start();
                }
            });
        }
    }

    private void Flush()
    {
        _timer.Stop();
        string[] folders;
        lock (_gate)
        {
            folders = [.. _changed];
            _changed.Clear();
            _batchScheduled = false;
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
        _retryTimer.Stop();
        foreach (var watcher in _watchers.Values)
        {
            watcher.Dispose();
        }
        _watchers.Clear();
    }
}
