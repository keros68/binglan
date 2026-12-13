using System.ComponentModel;
using System.IO;
using System.Windows.Threading;

namespace BingLan.App.Services;

/// <summary>
/// Watches the folders that hold file-box mappings, plus the desktop folders. Deletes and
/// renames request a coalesced sweep so mappings whose originals were deleted stop lingering
/// as “已失效”, and renames are also kept, in order, for the sweep to carry mappings over to
/// the new names (<see cref="TakeRenames"/>); creations and in-place renames on the desktops request a coalesced import so
/// new desktop items join their boxes on their own. One service covers every box; each
/// folder gets a single watcher. Callbacks start on the UI thread and must do filesystem
/// work off it; they return tasks that are discarded, so failures must be caught inside.
/// </summary>
public sealed class FileMappingWatchService : IDisposable
{
    private static readonly TimeSpan BatchDelay = TimeSpan.FromSeconds(1);
    // Renames are taken at every sweep; the cap only bounds a burst between two sweeps.
    private const int MaxPendingRenames = 4096;

    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingImports = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Directory, FileSystemWatcher Source, string OldPath, string NewPath)> _pendingRenames = [];
    private readonly Dictionary<FileSystemWatcher, DirectoryIdentity> _identities = [];
    private readonly Dictionary<string, (object Token, Task Batch)> _registrations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DirectoryIdentity> _uncertainIdentities = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _visibilityCandidates = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _sweepTimer;
    private readonly DispatcherTimer _importTimer;
    private readonly Func<Task> _sweep;
    private readonly Func<IReadOnlyList<string>, Task<IReadOnlySet<string>>> _import;
    private HashSet<string> _mappingDirectories = new(StringComparer.OrdinalIgnoreCase);
    // Watcher threads read the routing table. Directory snapshots are updated on the UI thread.
    private volatile Dictionary<string, DesktopSnapshot> _importDirectories = new(StringComparer.OrdinalIgnoreCase);
    private bool _isImporting;
    private volatile bool _disposed;
    private long _candidateRevision;

    private sealed class DesktopSnapshot
    {
        public HashSet<string>? Entries { get; set; }
        public Dictionary<string, bool>? ChangesDuringScan { get; set; }
        public bool ScanAgain { get; set; }
    }

    public FileMappingWatchService(Func<Task> sweep, Func<IReadOnlyList<string>, Task<IReadOnlySet<string>>> import)
    {
        _sweep = sweep;
        _import = import;
        _sweepTimer = new DispatcherTimer { Interval = BatchDelay };
        _sweepTimer.Tick += (_, _) =>
        {
            _sweepTimer.Stop();
            _ = _sweep();
        };
        _importTimer = new DispatcherTimer { Interval = BatchDelay };
        _importTimer.Tick += (_, _) =>
        {
            _importTimer.Stop();
            if (!_isImporting && _pendingImports.Count > 0)
            {
                _ = ImportPendingPathsAsync();
            }
        };
    }

    /// <summary>
    /// Keeps exactly the given folders under watch. The caller filters to folders that
    /// still exist, off the UI thread.
    /// </summary>
    public void UpdateWatchedDirectories(IEnumerable<string> directories)
    {
        _mappingDirectories = new HashSet<string>(directories, StringComparer.OrdinalIgnoreCase);
        UpdateWatchers();
    }

    /// <summary>Keeps desktop folders under watch even when they have no mappings.</summary>
    public void UpdateImportDirectories(IEnumerable<string> directories)
    {
        var previous = _importDirectories;
        var updated = new Dictionary<string, DesktopSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in directories)
        {
            updated.TryAdd(directory, previous.GetValueOrDefault(directory) ?? new DesktopSnapshot());
        }

        _importDirectories = updated;
        foreach (var path in _visibilityCandidates.Keys.Where(path => !updated.ContainsKey(Path.GetDirectoryName(path) ?? string.Empty)).ToArray())
        {
            ForgetCandidate(path);
        }
        if (_pendingImports.Count == 0)
        {
            _importTimer.Stop();
        }

        UpdateWatchers();
    }

    private void UpdateWatchers()
    {
        if (_disposed)
        {
            return;
        }

        var wanted = new HashSet<string>(_mappingDirectories, StringComparer.OrdinalIgnoreCase);
        wanted.UnionWith(_importDirectories.Keys);
        foreach (var stale in _watchers.Keys.Where(directory => !wanted.Contains(directory)).ToList())
        {
            RemoveWatcher(stale);
        }
        foreach (var stale in _uncertainIdentities.Keys.Where(directory => !wanted.Contains(directory)).ToArray())
            _uncertainIdentities.Remove(stale);
        foreach (var stale in _registrations.Keys.Where(directory => !wanted.Contains(directory)).ToArray())
        {
            _registrations.Remove(stale);
        }
        var missing = wanted.Where(path => !_watchers.ContainsKey(path) && !_registrations.ContainsKey(path)).ToArray();
        if (missing.Length > 0)
        {
            // Bound each batch of blocking metadata reads without serializing behind one slow folder.
            var token = new object();
            var batch = Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 4 },
                (path, _) => RegisterWatcherAsync(path, token));
            foreach (var path in missing) _registrations[path] = (token, batch);
        }
        foreach (var (directory, snapshot) in _importDirectories)
        {
            if (snapshot.Entries is null && snapshot.ChangesDuringScan is null && _watchers.ContainsKey(directory))
            {
                _ = ScanDesktopAsync(directory, snapshot);
            }
        }
    }

    /// <summary>Completes the current background watcher registrations. UI caller awaits this task.</summary>
    public Task WaitForWatchersAsync() => _registrations.Count == 0
        ? Task.CompletedTask
        : Task.WhenAll(_registrations.Values.Select(value => value.Batch).Distinct());

    private async ValueTask RegisterWatcherAsync(string directory, object token)
    {
        if (_disposed) return;
        var initial = DirectoryIdentity.Read(directory);
        var watcher = initial is not null ? CreateWatcher(directory) : null;
        var adopted = false;
        try
        {
            var verified = watcher is not null && DirectoryIdentity.Read(directory) == initial;
            await _sweepTimer.Dispatcher.InvokeAsync(() =>
            {
                if (_disposed || !ReferenceEquals(_registrations.GetValueOrDefault(directory).Token, token)) return;
                _registrations.Remove(directory);
                if (verified && watcher is not null && initial is { } identity)
                {
                    _watchers[directory] = watcher;
                    _identities[watcher] = identity;
                    adopted = true;
                    if (_importDirectories.TryGetValue(directory, out var snapshot))
                        _ = ScanDesktopAsync(directory, snapshot);
                }
            });
        }
        finally
        {
            if (!adopted) watcher?.Dispose();
        }
    }

    /// <summary>
    /// Validates directory identities off the UI thread before consuming filesystem events.
    /// Uncertain mappings stay visible until the user reviews them or removes their directory.
    /// </summary>
    public async Task RefreshWatchersAsync()
    {
        if (_disposed || (_mappingDirectories.Count == 0 && _importDirectories.Count == 0)) return;
        await WaitForWatchersAsync();
        if (_disposed) return;
        var current = await _sweepTimer.Dispatcher.InvokeAsync(() => _watchers.Select(pair =>
            (Directory: pair.Key, Watcher: pair.Value, Identity: _identities[pair.Value])).ToArray());
        var identities = await Task.Run(() => current.Select(entry => DirectoryIdentity.Read(entry.Directory)).ToArray());
        await _sweepTimer.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            var changed = false;
            for (var i = 0; i < current.Length; i++)
            {
                var entry = current[i];
                if (!ReferenceEquals(_watchers.GetValueOrDefault(entry.Directory), entry.Watcher)
                    || identities[i] == entry.Identity) continue;
                changed = true;
                _uncertainIdentities.TryAdd(entry.Directory, entry.Identity);
                RemoveWatcher(entry.Directory);
                _pendingRenames.RemoveAll(rename => string.Equals(rename.Directory, entry.Directory,
                    StringComparison.OrdinalIgnoreCase));
                foreach (var path in _visibilityCandidates.Keys.Where(path => string.Equals(
                    Path.GetDirectoryName(path), entry.Directory, StringComparison.OrdinalIgnoreCase)).ToArray())
                    ForgetCandidate(path);
                if (_importDirectories.TryGetValue(entry.Directory, out var old))
                    _importDirectories = new Dictionary<string, DesktopSnapshot>(_importDirectories, StringComparer.OrdinalIgnoreCase)
                    { [entry.Directory] = new DesktopSnapshot { Entries = old.Entries } };
            }
            if (changed || _mappingDirectories.Any(path => !_watchers.ContainsKey(path))
                || _importDirectories.Keys.Any(path => !_watchers.ContainsKey(path)))
                UpdateWatchers();
            if (changed) RequestSweep();
        });
        var ready = await _sweepTimer.Dispatcher.InvokeAsync(WaitForWatchersAsync);
        await ready;
    }

    internal bool IsUncertainMappingPath(string path) =>
        _uncertainIdentities.ContainsKey(Path.GetDirectoryName(path) ?? string.Empty);

    internal DirectoryIdentity? RegisteredIdentity(string directory) =>
        _watchers.TryGetValue(directory, out var watcher) ? _identities[watcher] : null;

    internal IReadOnlyDictionary<string, DirectoryIdentity> TakeUncertainDirectories()
    {
        var directories = new Dictionary<string, DirectoryIdentity>(_uncertainIdentities, StringComparer.OrdinalIgnoreCase);
        _uncertainIdentities.Clear();
        return directories;
    }

    private void RemoveWatcher(string directory)
    {
        if (_watchers.Remove(directory, out var watcher))
        {
            _identities.Remove(watcher);
            watcher.Dispose();
        }
    }

    /// <summary>Schedules a coalesced sweep; safe to call from any thread.</summary>
    public void RequestSweep() =>
        _sweepTimer.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }
            // Start leaves an already enabled timer due at its original deadline.
            _sweepTimer.Start();
        });

    /// <summary>Returns and clears the renames seen since the last call, oldest first. UI thread.</summary>
    public IReadOnlyList<(string OldPath, string NewPath)> TakeRenames()
    {
        var renames = _pendingRenames.Where(rename => !_disposed
                && ReferenceEquals(_watchers.GetValueOrDefault(rename.Directory), rename.Source))
            .Select(rename => (rename.OldPath, rename.NewPath)).ToArray();
        _pendingRenames.Clear();
        return renames;
    }

    private void RecordRename(string directory, object sender, string oldPath, string newPath) =>
        _sweepTimer.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !ReferenceEquals(_watchers.GetValueOrDefault(directory), sender))
            {
                return;
            }
            if (_pendingRenames.Count >= MaxPendingRenames)
            {
                _pendingRenames.RemoveAt(0);
            }
            _pendingRenames.Add((directory, (FileSystemWatcher)sender, oldPath, newPath));
        });

    private FileSystemWatcher? CreateWatcher(string directory)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(directory)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Attributes,
                IncludeSubdirectories = false
            };
            watcher.Deleted += (sender, e) =>
            {
                RequestSweep();
                RequestDesktopChange(directory, sender, removed: e.FullPath, added: null);
            };
            watcher.Renamed += (sender, e) =>
            {
                RecordRename(directory, sender, e.OldFullPath, e.FullPath);
                RequestSweep();
                // An in-place rename lands the new name in this folder; a finished download
                // (.crdownload → final name) arrives exactly this way.
                RequestDesktopChange(directory, sender, removed: e.OldFullPath, added: e.FullPath);
            };
            watcher.Created += (sender, e) => RequestDesktopChange(directory, sender, removed: null, added: e.FullPath);
            watcher.Changed += (sender, e) => RequestVisibilityCheck(directory, sender, e.FullPath);
            watcher.Error += (sender, e) =>
            {
                RequestSweep();
                if (e.GetException() is InternalBufferOverflowException)
                {
                    RequestDesktopRecovery(directory, sender);
                }
            };
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception exception) when (exception is ArgumentException
            or IOException
            or UnauthorizedAccessException
            or Win32Exception)
        {
            watcher?.Dispose();
            return null;
        }
    }

    private void RequestDesktopChange(string directory, object sender, string? removed, string? added)
    {
        if (!_importDirectories.TryGetValue(directory, out var snapshot))
        {
            return;
        }

        _importTimer.Dispatcher.BeginInvoke(() =>
        {
            if (!IsCurrentDesktopWatcher(directory, snapshot, sender))
            {
                return;
            }

            if (removed is not null)
            {
                ForgetCandidate(removed);
                snapshot.Entries?.Remove(removed);
                if (snapshot.ChangesDuringScan is { } changes)
                {
                    changes[removed] = false;
                }
            }
            if (added is not null)
            {
                snapshot.Entries?.Add(added);
                if (snapshot.ChangesDuringScan is { } changes)
                {
                    changes[added] = true;
                }
                TrackCandidate(added);
                _importTimer.Start();
            }
        });
    }

    private void RequestVisibilityCheck(string directory, object sender, string path)
    {
        if (!_importDirectories.TryGetValue(directory, out var snapshot))
        {
            return;
        }

        _importTimer.Dispatcher.BeginInvoke(() =>
        {
            if (!IsCurrentDesktopWatcher(directory, snapshot, sender))
            {
                return;
            }

            if (_visibilityCandidates.ContainsKey(path))
            {
                _pendingImports.Add(path);
                _importTimer.Start();
            }
            else
            {
                RequestSweep();
            }
        });
    }

    private void TrackCandidate(string path)
    {
        _visibilityCandidates[path] = ++_candidateRevision;
        _pendingImports.Add(path);
    }

    private void ForgetCandidate(string path)
    {
        _visibilityCandidates.Remove(path);
        _pendingImports.Remove(path);
    }

    private void RequestDesktopRecovery(string directory, object sender)
    {
        if (!_importDirectories.TryGetValue(directory, out var snapshot))
        {
            return;
        }

        _importTimer.Dispatcher.BeginInvoke(() =>
        {
            if (!IsCurrentDesktopWatcher(directory, snapshot, sender))
            {
                return;
            }

            if (snapshot.ChangesDuringScan is null)
            {
                _ = ScanDesktopAsync(directory, snapshot);
            }
            else
            {
                snapshot.ScanAgain = true;
            }
        });
    }

    private bool IsCurrentDesktopSnapshot(string directory, DesktopSnapshot snapshot) =>
        !_disposed && ReferenceEquals(_importDirectories.GetValueOrDefault(directory), snapshot);

    private bool IsCurrentDesktopWatcher(string directory, DesktopSnapshot snapshot, object sender) =>
        IsCurrentDesktopSnapshot(directory, snapshot) && ReferenceEquals(_watchers.GetValueOrDefault(directory), sender);

    private async Task ScanDesktopAsync(string directory, DesktopSnapshot snapshot)
    {
        snapshot.ScanAgain = false;
        var changes = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        snapshot.ChangesDuringScan = changes;
        var current = await Task.Run(() => ReadDesktopSnapshot(directory)).ConfigureAwait(false);
        await _importTimer.Dispatcher.InvokeAsync(() => CompleteDesktopScan(directory, snapshot, changes, current));
    }

    private void CompleteDesktopScan(string directory, DesktopSnapshot snapshot, Dictionary<string, bool> changes,
        HashSet<string>? current)
    {
        snapshot.ChangesDuringScan = null;
        if (!IsCurrentDesktopSnapshot(directory, snapshot))
        {
            return;
        }

        if (current is not null)
        {
            foreach (var (path, exists) in changes)
            {
                if (exists)
                {
                    current.Add(path);
                }
                else
                {
                    current.Remove(path);
                }
            }

            // The first successful scan is a baseline. Recovery only enqueues paths
            // absent from the preceding snapshot or normal directory notifications.
            if (snapshot.Entries is { } before)
            {
                foreach (var path in current.Where(path => !before.Contains(path)))
                {
                    TrackCandidate(path);
                }
                foreach (var path in before.Where(path => !current.Contains(path)))
                {
                    ForgetCandidate(path);
                }
                if (_pendingImports.Count > 0)
                {
                    _importTimer.Start();
                }
            }
            snapshot.Entries = current;
        }
        if (snapshot.ScanAgain)
        {
            _ = ScanDesktopAsync(directory, snapshot);
        }
    }

    private static HashSet<string>? ReadDesktopSnapshot(string directory)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private async Task ImportPendingPathsAsync()
    {
        await RefreshWatchersAsync();
        if (_disposed || _pendingImports.Count == 0 || _isImporting) return;
        var paths = _pendingImports.ToArray();
        var revisions = paths.Select(path => _visibilityCandidates[path]).ToArray();
        _pendingImports.Clear();
        _isImporting = true;
        try
        {
            var hidden = await _import(paths);
            for (var i = 0; i < paths.Length; i++)
            {
                var path = paths[i];
                if (!hidden.Contains(path) && _visibilityCandidates.GetValueOrDefault(path) == revisions[i])
                {
                    ForgetCandidate(path);
                }
            }
        }
        finally
        {
            _isImporting = false;
            if (!_disposed && _pendingImports.Count > 0)
            {
                _importTimer.Start();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _sweepTimer.Stop();
        _importTimer.Stop();
        _pendingImports.Clear();
        _pendingRenames.Clear();
        _visibilityCandidates.Clear();
        foreach (var watcher in _watchers.Values)
        {
            watcher.Dispose();
        }
        _watchers.Clear();
        _identities.Clear();
        _registrations.Clear();
        _uncertainIdentities.Clear();
    }
}
