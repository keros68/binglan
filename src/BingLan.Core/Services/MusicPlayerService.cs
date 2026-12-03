namespace BingLan.Core.Services;

/// <summary>Immutable view of what the music player is doing right now.</summary>
public sealed record MusicPlaybackSnapshot(
    string? TrackPath,
    string Title,
    string Artist,
    TimeSpan Duration,
    TimeSpan Position,
    bool IsPlaying,
    bool HasTrack);

/// <summary>
/// In-process, process-wide music playback status hub.
///
/// INTERFACE CONTRACT (consumed by the dynamic-island line, feat/dynamic-island):
/// - Singleton: <see cref="Instance"/>.
/// - Read: <see cref="Snapshot"/> — thread-safe, never null; Title/Artist are
///   display-ready (empty string when unknown), HasTrack false when nothing
///   is loaded, IsPlaying false when paused/stopped.
/// - Observe: <see cref="PlaybackStateChanged"/> — raised (outside the lock,
///   on whichever thread published) whenever any snapshot field changes,
///   including position ticks while playing. Subscribers that touch UI must
///   marshal to their dispatcher themselves.
/// - Control (island → player): <see cref="RequestPlayPause"/>,
///   <see cref="RequestNext"/>, <see cref="RequestPrevious"/> raise
///   <see cref="PlayPauseRequested"/> / <see cref="NextRequested"/> /
///   <see cref="PreviousRequested"/>, which the app-layer playback engine
///   subscribes to. With no engine attached the requests are no-ops.
/// - Publish (engine → everyone): the engine calls <see cref="Publish"/>
///   with a fresh snapshot; nobody else should.
///
/// The service holds no WPF or OS types, so it stays unit-testable and the
/// island can consume it without taking a dependency on the player window.
/// </summary>
public sealed class MusicPlayerService
{
    public static MusicPlayerService Instance { get; } = new();

    private readonly object _gate = new();
    private MusicPlaybackSnapshot _snapshot =
        new(null, string.Empty, string.Empty, TimeSpan.Zero, TimeSpan.Zero, false, false);

    public MusicPlaybackSnapshot Snapshot
    {
        get { lock (_gate) { return _snapshot; } }
    }

    /// <summary>Raised after <see cref="Snapshot"/> changes; argument is the new snapshot.</summary>
    public event Action<MusicPlaybackSnapshot>? PlaybackStateChanged;

    public event Action? PlayPauseRequested;
    public event Action? NextRequested;
    public event Action? PreviousRequested;

    /// <summary>Engine-side: replace the current snapshot and notify observers.</summary>
    public void Publish(MusicPlaybackSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            if (_snapshot == snapshot)
            {
                return;
            }
            _snapshot = snapshot;
        }
        PlaybackStateChanged?.Invoke(snapshot);
    }

    public void RequestPlayPause() => PlayPauseRequested?.Invoke();
    public void RequestNext() => NextRequested?.Invoke();
    public void RequestPrevious() => PreviousRequested?.Invoke();
}
