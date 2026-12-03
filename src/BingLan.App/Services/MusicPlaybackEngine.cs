using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Services;

/// <summary>
/// The in-process playback engine for the music card: one WPF
/// <see cref="MediaPlayer"/> (Windows Media Foundation underneath — no
/// external player process, no new dependency) driven by the card's
/// <see cref="MusicWidgetState"/> playlist.
///
/// Spectrum link: the player renders through the machine's default output
/// endpoint like every other app, so the existing spectrum cards keep
/// working unchanged — SharedAudioSpectrumService captures the default
/// render endpoint with WASAPI loopback, which includes this player's
/// output. The engine never touches the capture side.
///
/// The engine publishes every change to
/// <see cref="MusicPlayerService.Instance"/> (Core) — that snapshot is the
/// contract the dynamic island consumes — and honours the island's
/// play/pause/next/previous requests. All members are UI-thread only
/// (MediaPlayer and the position timer live on the dispatcher), except
/// the request handlers, which marshal themselves.
/// </summary>
internal sealed class MusicPlaybackEngine : IDisposable
{
    private readonly MusicWidgetState _state;
    private readonly MediaPlayer _player = new();
    private readonly DispatcherTimer _positionTimer;
    private bool _isPlaying;
    private bool _disposed;
    private int _loadGeneration;

    public MusicPlaybackEngine(MusicWidgetState state)
    {
        _state = state;
        _player.Volume = MusicService.ClampVolume(state.Volume);
        _player.MediaEnded += OnMediaEnded;
        _player.MediaFailed += OnMediaFailed;
        _player.MediaOpened += OnMediaOpened;
        _positionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _positionTimer.Tick += (_, _) => Publish();
        _positionTimer.Start();

        var hub = MusicPlayerService.Instance;
        hub.PlayPauseRequested += OnPlayPauseRequested;
        hub.NextRequested += OnNextRequested;
        hub.PreviousRequested += OnPreviousRequested;
        Publish();
    }

    /// <summary>Raised after any visible change (track, state, position) so the card can repaint.</summary>
    public event Action? Changed;

    /// <summary>
    /// Raised when a track start was recorded into the play history.
    /// The history lives in the card state, and engine-side mutation
    /// alone has no save trigger — the window subscribes and runs the
    /// normal state-changed (debounced save) chain, so a re-record's
    /// move-to-front survives a restart instead of reverting to the
    /// order of whatever save happened last (acceptance 7d catch).
    /// </summary>
    public event Action? HistoryRecorded;

    /// <summary>
    /// Raised when opening an ONLINE track fails (MediaFailed or a
    /// synchronous Open error), carrying the load generation and the
    /// failed entry. Online failures are NOT auto-skipped: the old
    /// skip-to-next behaviour walked to the playlist end and stopped
    /// there, leaving the card paused at 0:00 / 0:00 with no message —
    /// the owner (the music card) runs the bounded switch-source retry
    /// chain instead. Local files keep the historical skip behaviour.
    /// </summary>
    public event Action<int, MusicTrackState>? OnlinePlaybackFailed;

    /// <summary>Bumped on every load; lets a start guard tell loads apart.</summary>
    public int LoadGeneration => _loadGeneration;

    /// <summary>Lyrics of the current track, reloaded on every track change.</summary>
    public LrcDocument? CurrentLyrics { get; private set; }

    /// <summary>
    /// Lyric source for online tracks: given the playlist entry, returns
    /// its LRC text (the card wires this to the companion client). Online
    /// tracks never look for a same-name .lrc file — their Path is a
    /// stream URL — they go through this fetcher and the same
    /// <see cref="LrcParser"/> / rendering / position sync as local files.
    /// Null (no fetcher wired) simply means no lyrics, never an error.
    /// </summary>
    public Func<MusicTrackState, Task<string?>>? OnlineLyricFetcher { get; set; }

    public bool IsPlaying => _isPlaying;

    public TimeSpan Position => _player.Position;

    public TimeSpan Duration =>
        _player.NaturalDuration.HasTimeSpan ? _player.NaturalDuration.TimeSpan : TimeSpan.Zero;

    public MusicTrackState? CurrentTrack =>
        _state.CurrentTrackIndex >= 0 && _state.CurrentTrackIndex < _state.Playlist.Count
            ? _state.Playlist[_state.CurrentTrackIndex]
            : null;

    /// <summary>Loads the current track (if any) and starts playing it.</summary>
    public void PlayCurrent()
    {
        var track = CurrentTrack;
        if (track is null)
        {
            Stop();
            return;
        }
        _loadGeneration++;
        MusicPlayLog.Write("engine.playcurrent.enter",
            $"gen={_loadGeneration} online={track.IsOnline} " +
            MusicPlayLog.Describe(track.Source, track.OnlineId, track.Title));
        try
        {
            _player.Open(new Uri(track.Path));
            MusicPlayLog.Write("engine.open.called", $"gen={_loadGeneration}");
            _player.Play();
            _isPlaying = true;
            MusicPlayLog.Write("engine.play.called", $"gen={_loadGeneration} isPlaying=True");
        }
        catch (Exception ex)
        {
            // A missing or unreadable file must not take the card down:
            // stay stopped on this track; the owner can pick another.
            _isPlaying = false;
            MusicPlayLog.Write("engine.open.syncfail",
                $"gen={_loadGeneration} ex={ex.GetType().Name} hr=0x{ex.HResult:X8} online={track.IsOnline}");
            if (track.IsOnline)
            {
                OnlinePlaybackFailed?.Invoke(_loadGeneration, track);
            }
        }
        LoadLyrics(track);
        Publish();
    }

    public void TogglePlayPause()
    {
        if (CurrentTrack is null)
        {
            return;
        }
        if (_isPlaying)
        {
            _player.Pause();
            _isPlaying = false;
        }
        else if (_player.Source is not null)
        {
            _player.Play();
            _isPlaying = true;
        }
        else
        {
            PlayCurrent();
            return;
        }
        Publish();
    }

    public void PlayNext(bool autoAdvance)
    {
        var next = MusicService.NextIndex(_state, autoAdvance);
        if (next < 0)
        {
            Stop();
            Publish();
            return;
        }
        _state.CurrentTrackIndex = next;
        PlayCurrent();
    }

    public void PlayPrevious()
    {
        // Past the first three seconds 上一首 restarts the track, like most players.
        if (_isPlaying && _player.Position > TimeSpan.FromSeconds(3))
        {
            Seek(TimeSpan.Zero);
            return;
        }
        var previous = MusicService.PreviousIndex(_state);
        if (previous < 0)
        {
            return;
        }
        _state.CurrentTrackIndex = previous;
        PlayCurrent();
    }

    public void PlayAt(int index)
    {
        if (index < 0 || index >= _state.Playlist.Count)
        {
            return;
        }
        _state.CurrentTrackIndex = index;
        PlayCurrent();
    }

    public void Seek(TimeSpan position)
    {
        if (_player.Source is null)
        {
            return;
        }
        var duration = Duration;
        _player.Position = duration > TimeSpan.Zero
            ? TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, duration.Ticks))
            : TimeSpan.Zero;
        Publish();
    }

    public void SetVolume(double volume)
    {
        _state.Volume = MusicService.ClampVolume(volume);
        _player.Volume = _state.Volume;
    }

    /// <summary>
    /// Called when the playlist was edited under a playing track: keeps the
    /// engine consistent (stops when the current track vanished).
    /// </summary>
    public void OnPlaylistEdited()
    {
        MusicService.ClampCurrentIndex(_state);
        if (CurrentTrack is null)
        {
            Stop();
        }
        Publish();
    }

    public void Stop()
    {
        if (_player.Source is not null)
        {
            _player.Stop();
        }
        _isPlaying = false;
    }

    /// <summary>
    /// Stops playback AND unloads the media. <see cref="Stop"/> alone
    /// leaves <see cref="MediaPlayer.Source"/> in place, so a following
    /// play press resumes the loaded media — right for an ordinary stop,
    /// wrong when the loaded track has just been deleted from the
    /// playlist (Codex review on this PR): the deleted song would play
    /// again while the card already shows another track. Callers that
    /// remove the current track use this instead; every other Stop
    /// caller keeps the resume-from-Source semantics.
    /// </summary>
    public void StopAndClear()
    {
        _player.Close();
        _isPlaying = false;
    }

    private void OnMediaEnded(object? sender, EventArgs e) => PlayNext(autoAdvance: true);

    private void OnMediaOpened(object? sender, EventArgs e)
    {
        MusicPlayLog.Write("engine.mediaopened",
            $"gen={_loadGeneration} dur={( _player.NaturalDuration.HasTimeSpan ? _player.NaturalDuration.TimeSpan.ToString() : "none")} isPlaying={_isPlaying}");
        // History records what actually started (media opened), not
        // what was merely clicked: failed opens never land here.
        if (CurrentTrack is { } opened)
        {
            MusicService.RecordHistory(_state, opened);
            MusicPlayLog.Write("engine.history",
                $"count={_state.PlayHistory.Count} " +
                MusicPlayLog.Describe(opened.Source, opened.OnlineId, opened.Title));
            HistoryRecorded?.Invoke();
        }
    }

    private void OnMediaFailed(object? sender, ExceptionEventArgs e)
    {
        var err = e.ErrorException;
        MusicPlayLog.Write("engine.mediafailed",
            $"gen={_loadGeneration} ex={err?.GetType().Name ?? "null"} hr=0x{(err?.HResult ?? 0):X8} " +
            $"online={CurrentTrack?.IsOnline} track={(CurrentTrack is null ? "-" : MusicPlayLog.Describe(CurrentTrack.Source, CurrentTrack.OnlineId, CurrentTrack.Title))}");
        _isPlaying = false;
        if (CurrentTrack is { IsOnline: true } onlineTrack)
        {
            // Online: do NOT skip — the failed track stays current and
            // the card's start guard runs the bounded switch-source
            // retry. Skipping here is what silently stranded the card
            // at the playlist end (paused, 0:00 / 0:00, no message).
            Publish();
            OnlinePlaybackFailed?.Invoke(_loadGeneration, onlineTrack);
            return;
        }
        // Unreadable local file: skip forward once instead of stalling on it.
        PlayNext(autoAdvance: true);
    }

    private void LoadLyrics(MusicTrackState track)
    {
        CurrentLyrics = null;
        if (track.IsOnline)
        {
            // Online: fetch the LRC text from the companion and feed the
            // same parser. The fetch is async; the result only lands if
            // this entry is still the current track when it arrives.
            var fetcher = OnlineLyricFetcher;
            if (fetcher is null)
            {
                return;
            }
            _ = FetchOnlineLyricsAsync(track, fetcher);
            return;
        }
        try
        {
            var lrcPath = Path.ChangeExtension(track.Path, ".lrc");
            if (File.Exists(lrcPath))
            {
                CurrentLyrics = LrcParser.Parse(File.ReadAllText(lrcPath));
            }
        }
        catch (Exception)
        {
            CurrentLyrics = null;
        }
    }

    private async Task FetchOnlineLyricsAsync(
        MusicTrackState track,
        Func<MusicTrackState, Task<string?>> fetcher)
    {
        string? text;
        try
        {
            text = await fetcher(track);
        }
        catch (Exception)
        {
            return;
        }
        if (_disposed || text is null)
        {
            return;
        }
        var dispatcher = _positionTimer.Dispatcher;
        if (dispatcher.HasShutdownStarted)
        {
            return;
        }
        _ = dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !ReferenceEquals(CurrentTrack, track))
            {
                return;
            }
            CurrentLyrics = LrcParser.Parse(text);
            Publish();
        });
    }

    private void Publish()
    {
        if (_disposed)
        {
            return;
        }
        var track = CurrentTrack;
        MusicPlayerService.Instance.Publish(new MusicPlaybackSnapshot(
            track?.Path,
            track?.Title ?? string.Empty,
            track?.Artist ?? string.Empty,
            Duration,
            _player.Source is null ? TimeSpan.Zero : _player.Position,
            _isPlaying,
            track is not null));
        Changed?.Invoke();
    }

    private void OnPlayPauseRequested() => RunOnDispatcher(TogglePlayPause);
    private void OnNextRequested() => RunOnDispatcher(() => PlayNext(autoAdvance: false));
    private void OnPreviousRequested() => RunOnDispatcher(PlayPrevious);

    private void RunOnDispatcher(Action action)
    {
        var dispatcher = _positionTimer.Dispatcher;
        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        var hub = MusicPlayerService.Instance;
        hub.PlayPauseRequested -= OnPlayPauseRequested;
        hub.NextRequested -= OnNextRequested;
        hub.PreviousRequested -= OnPreviousRequested;
        _positionTimer.Stop();
        _player.MediaEnded -= OnMediaEnded;
        _player.MediaFailed -= OnMediaFailed;
        _player.MediaOpened -= OnMediaOpened;
        _player.Close();
        MusicPlayerService.Instance.Publish(new MusicPlaybackSnapshot(
            null, string.Empty, string.Empty, TimeSpan.Zero, TimeSpan.Zero, false, false));
    }
}
