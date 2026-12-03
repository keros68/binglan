namespace BingLan.Core.Services;

/// <summary>Verdict of the online start-of-playback guard for one poll tick.</summary>
public enum MusicStartVerdict
{
    /// <summary>No verdict yet: the load may still open inside the bounded window.</summary>
    KeepWaiting,

    /// <summary>The load is really playing (duration known and the player reports playing).</summary>
    Playing,

    /// <summary>The load failed or timed out and a switch-source attempt remains.</summary>
    SwitchSource,

    /// <summary>The load failed or timed out and every switch-source attempt is spent.</summary>
    GiveUp
}

/// <summary>
/// Pure decision table of the bounded online start guard (playback-chain
/// fix, 2026-12-02). Field evidence: double-clicking a search row loaded
/// the track but the card then sat paused at POS 0:00 / DUR 0:00 for
/// 30 s+ across three verification rounds — the engine's MediaPlayer
/// open failure was routed to a silent "skip to next", which stops at
/// the playlist end, and an open that never completes raised nothing at
/// all. The companion stream for the very same track was verified
/// healthy at the same time (inspect valid, HTTP 200 audio/mpeg, MP3
/// frame sync, Range 206), so a failed/stalled open must be retried via
/// the existing switch-source chain instead of stalling silently.
///
/// The guard's contract: a start is only "playing" when the player has
/// a natural duration AND reports playing. A media failure, or
/// <see cref="StartTimeout"/> without reaching that state, consumes one
/// switch-source attempt; at most <see cref="MaxSwitchAttempts"/> are
/// spent, then the caller must give up with a plain status line — never
/// an unbounded spinner and never a silent pause dressed as success.
/// </summary>
public static class MusicStartGuardRules
{
    /// <summary>How long one source gets to reach duration+playing before it counts as failed.</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(12);

    /// <summary>Switch-source attempts allowed after the originally picked source fails.</summary>
    public const int MaxSwitchAttempts = 2;

    /// <summary>Poll cadence of the guard loop.</summary>
    public const int PollIntervalMilliseconds = 500;

    public static MusicStartVerdict Decide(
        TimeSpan elapsed,
        bool hasDuration,
        bool isPlaying,
        bool mediaFailed,
        int switchAttemptsUsed)
    {
        if (hasDuration && isPlaying)
        {
            return MusicStartVerdict.Playing;
        }
        if (mediaFailed || elapsed >= StartTimeout)
        {
            return switchAttemptsUsed < MaxSwitchAttempts
                ? MusicStartVerdict.SwitchSource
                : MusicStartVerdict.GiveUp;
        }
        return MusicStartVerdict.KeepWaiting;
    }

    /// <summary>
    /// Whether two online tracks are the same recording on the same
    /// source (the switch-source loop guard: a "switch" that returns
    /// the failed track itself is no switch at all and ends the chain).
    /// Source compares case-insensitively, the source-scoped id exactly,
    /// mirroring the playlist de-duplication in MusicService.
    /// </summary>
    public static bool IsSameOnlineTrack(
        string sourceA, string idA, string sourceB, string idB) =>
        string.Equals(sourceA, sourceB, StringComparison.OrdinalIgnoreCase)
        && string.Equals(idA, idB, StringComparison.Ordinal);
}
