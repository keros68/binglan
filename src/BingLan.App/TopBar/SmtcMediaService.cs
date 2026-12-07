using System.Globalization;
using BingLan.App.Interop;
using BingLan.Core.TopBar;

namespace BingLan.App.TopBar;

internal enum LyricMatchSource
{
    None,
    LocalLrc,
    OnlineLrclib
}

/// <summary>
/// Shared event-driven Windows SMTC media service with single-track in-memory lyric resolution
/// (local <c>.lrc</c> directory first, optional opt-in HTTPS LRCLIB second).
/// Zero background polling and zero disk caching of media metadata or lyrics.
/// </summary>
internal sealed class SmtcMediaService : IDisposable
{
    private readonly object _sync = new();
    private readonly object _nativeLifecycleGate = new();

    private bool _started;
    private bool _disposed;
    private string? _localLyricsDirectory;
    private bool _onlineLyricsEnabled;

    private SmtcMediaSnapshot _snapshot = SmtcMediaSnapshot.Empty;
    private LyricDocument _currentLyrics = LyricDocument.Empty;
    private LyricMatchSource _currentSource = LyricMatchSource.None;
    private string _loadedTrackKey = string.Empty;
    private string _loadedConfigKey = string.Empty;
    private CancellationTokenSource? _fetchCts;
    private int _fetchGeneration;

    internal SmtcMediaService()
    {
    }

    /// <summary>Raised when SMTC playback metadata/timeline or the active track's in-memory lyrics change.</summary>
    internal event Action? Changed;

    internal SmtcMediaSnapshot CurrentSnapshot
    {
        get
        {
            lock (_sync)
            {
                return _snapshot;
            }
        }
    }

    internal LyricDocument CurrentLyrics
    {
        get
        {
            lock (_sync)
            {
                return _currentLyrics;
            }
        }
    }

    internal LyricMatchSource CurrentLyricSource
    {
        get
        {
            lock (_sync)
            {
                return _currentSource;
            }
        }
    }

    internal string CurrentLyricSourceLabel => CurrentLyricSource switch
    {
        LyricMatchSource.LocalLrc => "本地歌词 (.lrc)",
        LyricMatchSource.OnlineLrclib => "在线歌词 (LRCLIB)",
        _ => string.Empty
    };

    internal void EnsureStarted(string? localLyricsDirectory, bool onlineLyricsEnabled)
    {
        var normalizedDir = LocalLyricsRules.NormalizeDirectoryPath(localLyricsDirectory);
        var shouldNotify = false;
        PendingFetch? pendingFetch = null;

        var startedNative = false;
        lock (_nativeLifecycleGate)
        {
            var shouldStartNative = false;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                var configChanged = !string.Equals(_localLyricsDirectory, normalizedDir, StringComparison.OrdinalIgnoreCase)
                    || _onlineLyricsEnabled != onlineLyricsEnabled;
                _localLyricsDirectory = normalizedDir;
                _onlineLyricsEnabled = onlineLyricsEnabled;

                if (!_started)
                {
                    _started = true;
                    shouldStartNative = true;
                }
                else if (configChanged)
                {
                    // Immediately drop online lyrics from memory if the user turned off the online switch.
                    if (!onlineLyricsEnabled && _currentSource == LyricMatchSource.OnlineLrclib)
                    {
                        _currentLyrics = LyricDocument.Empty;
                        _currentSource = LyricMatchSource.None;
                        shouldNotify = true;
                    }

                    pendingFetch = PrepareLyricFetchLocked(_snapshot, forceReload: true);
                }
            }

            if (shouldStartNative)
            {
                if (!SmtcNativeInterop.Start(OnNativeChanged))
                {
                    lock (_sync)
                    {
                        _started = false;
                    }
                    return;
                }

                bool stillActive;
                lock (_sync)
                {
                    stillActive = _started && !_disposed;
                }
                if (!stillActive)
                {
                    SmtcNativeInterop.Shutdown();
                    return;
                }

                startedNative = true;
            }
        }

        if (startedNative)
        {
            if (SmtcNativeInterop.TryGetSnapshot(out var initial))
            {
                ApplySnapshot(initial);
            }
            return;
        }

        if (pendingFetch is { } fetch)
        {
            StartFetchTask(fetch);
        }

        if (shouldNotify)
        {
            Changed?.Invoke();
        }
    }

    internal bool SendCommand(SmtcCommand command)
    {
        lock (_sync)
        {
            if (!_started || _disposed)
            {
                return false;
            }
        }

        return SmtcNativeInterop.SendCommand(command);
    }

    internal void Stop()
    {
        var hadContent = false;
        CancellationTokenSource? ctsToDispose;

        lock (_nativeLifecycleGate)
        {
            var wasRunning = false;
            lock (_sync)
            {
                wasRunning = _started;
                hadContent = _snapshot.HasSession || _currentLyrics.HasLines;
                _started = false;
                _fetchGeneration++;
                ctsToDispose = _fetchCts;
                _fetchCts = null;
                _snapshot = SmtcMediaSnapshot.Empty;
                _currentLyrics = LyricDocument.Empty;
                _currentSource = LyricMatchSource.None;
                _loadedTrackKey = string.Empty;
                _loadedConfigKey = string.Empty;
            }

            CancelAndDispose(ctsToDispose);

            if (wasRunning)
            {
                SmtcNativeInterop.Shutdown();
            }
        }

        if (hadContent)
        {
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }

        Stop();
    }

    private void OnNativeChanged()
    {
        if (!SmtcNativeInterop.TryGetSnapshot(out var snapshot))
        {
            return;
        }

        ApplySnapshot(snapshot);
    }

    private void ApplySnapshot(SmtcMediaSnapshot snapshot)
    {
        PendingFetch? pendingFetch;
        var snapshotChanged = false;
        lock (_sync)
        {
            if (!_started || _disposed)
            {
                return;
            }

            snapshotChanged = snapshot != _snapshot;
            _snapshot = snapshot;
            pendingFetch = PrepareLyricFetchLocked(snapshot, forceReload: false);
        }

        if (pendingFetch is { } fetch)
        {
            StartFetchTask(fetch);
        }

        if (snapshotChanged)
        {
            Changed?.Invoke();
        }
    }

    private PendingFetch? PrepareLyricFetchLocked(SmtcMediaSnapshot snapshot, bool forceReload)
    {
        var trackKey = BuildTrackKey(snapshot);
        var configKey = BuildConfigKey(_localLyricsDirectory, _onlineLyricsEnabled);

        if (trackKey.Length == 0 || snapshot.Status == SmtcPlaybackStatus.Closed)
        {
            CancelFetchLocked();
            _loadedTrackKey = string.Empty;
            _loadedConfigKey = configKey;
            _currentLyrics = LyricDocument.Empty;
            _currentSource = LyricMatchSource.None;
            return null;
        }

        var trackChanged = !string.Equals(trackKey, _loadedTrackKey, StringComparison.Ordinal);
        var configChanged = !string.Equals(configKey, _loadedConfigKey, StringComparison.Ordinal);
        if (!forceReload && !trackChanged && !configChanged)
        {
            return null;
        }

        // Single-track in-memory policy: always discard the previous track's lyrics immediately.
        CancelFetchLocked();
        if (trackChanged || (!_onlineLyricsEnabled && _currentSource == LyricMatchSource.OnlineLrclib))
        {
            _currentLyrics = LyricDocument.Empty;
            _currentSource = LyricMatchSource.None;
        }

        _loadedTrackKey = trackKey;
        _loadedConfigKey = configKey;

        if (_localLyricsDirectory is null && !_onlineLyricsEnabled)
        {
            _currentLyrics = LyricDocument.Empty;
            _currentSource = LyricMatchSource.None;
            return null;
        }

        var cts = new CancellationTokenSource();
        _fetchCts = cts;
        var generation = ++_fetchGeneration;
        return new PendingFetch(
            generation,
            trackKey,
            configKey,
            snapshot.Title,
            snapshot.Artist,
            snapshot.Album,
            snapshot.Duration,
            _localLyricsDirectory,
            _onlineLyricsEnabled,
            cts);
    }

    private void CancelFetchLocked()
    {
        _fetchGeneration++;
        var previous = _fetchCts;
        _fetchCts = null;
        CancelAndDispose(previous);
    }

    private void StartFetchTask(PendingFetch fetch)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var token = fetch.Cts.Token;
                var document = LyricDocument.Empty;
                var source = LyricMatchSource.None;

                if (fetch.LocalLyricsDirectory is not null)
                {
                    token.ThrowIfCancellationRequested();
                    document = LocalLyricsReader.TryLoad(fetch.LocalLyricsDirectory, fetch.Artist, fetch.Title);
                    if (document.HasLines)
                    {
                        source = LyricMatchSource.LocalLrc;
                    }
                }

                if (!document.HasLines && fetch.OnlineLyricsEnabled)
                {
                    token.ThrowIfCancellationRequested();
                    document = await LrclibClient.FetchAsync(
                        fetch.Title,
                        fetch.Artist,
                        fetch.Album,
                        fetch.Duration,
                        token).ConfigureAwait(false);
                    if (document.HasLines)
                    {
                        source = LyricMatchSource.OnlineLrclib;
                    }
                }

                var applied = false;
                lock (_sync)
                {
                    if (_started
                        && !_disposed
                        && fetch.Generation == _fetchGeneration
                        && string.Equals(fetch.TrackKey, _loadedTrackKey, StringComparison.Ordinal)
                        && string.Equals(fetch.ConfigKey, _loadedConfigKey, StringComparison.Ordinal))
                    {
                        _currentLyrics = document;
                        _currentSource = source;
                        applied = true;
                    }
                }

                if (applied)
                {
                    Changed?.Invoke();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Services.StartupLog.WriteCrash("SmtcMediaService.FetchLyrics", exception);
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_fetchCts, fetch.Cts))
                    {
                        _fetchCts = null;
                    }
                }
                fetch.Cts.Dispose();
            }
        });
    }

    private static string BuildTrackKey(SmtcMediaSnapshot snapshot)
    {
        if (!snapshot.HasSession || string.IsNullOrWhiteSpace(snapshot.Title))
        {
            return string.Empty;
        }

        var durationBucket = (int)Math.Round(snapshot.Duration.TotalSeconds / 5d);
        return string.Concat(
            LyricTitleRules.NormalizeForCompare(snapshot.Title),
            "|",
            LyricTitleRules.NormalizeForCompare(snapshot.Artist),
            "|",
            LyricTitleRules.NormalizeForCompare(snapshot.Album),
            "|",
            durationBucket.ToString(CultureInfo.InvariantCulture));
    }

    private static string BuildConfigKey(string? localDir, bool onlineEnabled) =>
        $"{(onlineEnabled ? '1' : '0')}|{localDir ?? string.Empty}";

    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private readonly record struct PendingFetch(
        int Generation,
        string TrackKey,
        string ConfigKey,
        string Title,
        string Artist,
        string Album,
        TimeSpan Duration,
        string? LocalLyricsDirectory,
        bool OnlineLyricsEnabled,
        CancellationTokenSource Cts);
}
