namespace BingLan.Core.TopBar;

/// <summary>How much the player's reported SMTC timeline can be trusted.</summary>
public enum TimelineQuality
{
    /// <summary>Not enough observations yet.</summary>
    Unknown,

    /// <summary>The player reports a position that advances or updates on seek.</summary>
    Advancing,

    /// <summary>The player reports a constant position (typically 0); local clock drives progression.</summary>
    Static
}

/// <summary>
/// Tracks playback position across event-driven SMTC updates and timer ticks, adapting to players
/// that either push live timeline anchors or report a static zero position.
/// </summary>
public sealed class LyricTimelineTracker
{
    private const int StaticAfterObservations = 3;
    private static readonly TimeSpan MaxInitialZeroAnchorSkew = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MaxValidAnchorAgeWithoutDuration = TimeSpan.FromHours(6);

    private TimeSpan _lastRaw = TimeSpan.MinValue;
    private TimeSpan _anchorPosition;
    private DateTimeOffset _anchorAt;
    private int _unchangedObservations;
    private bool _wasPlaying;

    /// <summary>Observed quality of the active player's SMTC timeline.</summary>
    public TimelineQuality Quality { get; private set; } = TimelineQuality.Unknown;

    /// <summary>
    /// Resolves the clamped playback position at <paramref name="now"/> when only raw position is provided.
    /// </summary>
    public TimeSpan Resolve(TimeSpan rawPosition, bool playing, DateTimeOffset now, TimeSpan duration = default)
        => Resolve(rawPosition, duration, now, playing, now);

    /// <summary>
    /// Resolves the clamped playback position at <paramref name="now"/> using the SMTC timeline anchor timestamp.
    /// </summary>
    public TimeSpan Resolve(
        TimeSpan rawPosition,
        TimeSpan duration,
        DateTimeOffset timelineUpdatedUtc,
        bool playing,
        DateTimeOffset now)
    {
        var clampedRaw = LyricTimelineRules.ClampPosition(rawPosition, duration);

        if (_lastRaw == TimeSpan.MinValue)
        {
            _lastRaw = clampedRaw;
            _anchorPosition = clampedRaw;
            _anchorAt = ResolveInitialAnchorTime(clampedRaw, duration, timelineUpdatedUtc, playing, now);
            _wasPlaying = playing;
            if (!playing)
            {
                return _anchorPosition;
            }

            return LyricTimelineRules.ClampPosition(_anchorPosition + NonNegativeElapsed(now, _anchorAt), duration);
        }

        if (clampedRaw != _lastRaw)
        {
            _lastRaw = clampedRaw;
            _anchorPosition = clampedRaw;
            _anchorAt = ResolveUpdatedAnchorTime(timelineUpdatedUtc, playing, now);
            _unchangedObservations = 0;
            Quality = TimelineQuality.Advancing;
            _wasPlaying = playing;
            if (!playing)
            {
                return _anchorPosition;
            }

            return LyricTimelineRules.ClampPosition(_anchorPosition + NonNegativeElapsed(now, _anchorAt), duration);
        }

        if (!playing)
        {
            if (_wasPlaying)
            {
                _anchorPosition = LyricTimelineRules.ClampPosition(
                    _anchorPosition + NonNegativeElapsed(now, _anchorAt),
                    duration);
                _anchorAt = now;
                _wasPlaying = false;
            }

            return _anchorPosition;
        }

        if (!_wasPlaying)
        {
            _anchorAt = now;
            _wasPlaying = true;
        }
        else
        {
            _unchangedObservations++;
            if (_unchangedObservations >= StaticAfterObservations && clampedRaw == TimeSpan.Zero)
            {
                Quality = TimelineQuality.Static;
            }
        }

        return LyricTimelineRules.ClampPosition(_anchorPosition + NonNegativeElapsed(now, _anchorAt), duration);
    }

    /// <summary>
    /// Lead compensation in milliseconds: advancing timelines need none; static timelines get a small lead.
    /// </summary>
    public int RecommendedOffsetMilliseconds => Quality == TimelineQuality.Advancing ? 0 : -600;

    /// <summary>Resets state when switching tracks or stopping playback.</summary>
    public void Reset()
    {
        _lastRaw = TimeSpan.MinValue;
        _anchorPosition = TimeSpan.Zero;
        _anchorAt = default;
        _unchangedObservations = 0;
        _wasPlaying = false;
        Quality = TimelineQuality.Unknown;
    }

    private static DateTimeOffset ResolveInitialAnchorTime(
        TimeSpan clampedRaw,
        TimeSpan duration,
        DateTimeOffset timelineUpdatedUtc,
        bool playing,
        DateTimeOffset now)
    {
        if (!playing || timelineUpdatedUtc == default || timelineUpdatedUtc > now)
        {
            return now;
        }

        var drift = now - timelineUpdatedUtc;
        if (clampedRaw == TimeSpan.Zero)
        {
            return drift <= MaxInitialZeroAnchorSkew ? timelineUpdatedUtc : now;
        }

        var maxDrift = duration > TimeSpan.Zero ? duration : MaxValidAnchorAgeWithoutDuration;
        return drift <= maxDrift ? timelineUpdatedUtc : now;
    }

    private static DateTimeOffset ResolveUpdatedAnchorTime(
        DateTimeOffset timelineUpdatedUtc,
        bool playing,
        DateTimeOffset now)
    {
        if (!playing || timelineUpdatedUtc == default || timelineUpdatedUtc > now)
        {
            return now;
        }

        var drift = now - timelineUpdatedUtc;
        return drift <= TimeSpan.FromSeconds(5) ? timelineUpdatedUtc : now;
    }

    private static TimeSpan NonNegativeElapsed(DateTimeOffset now, DateTimeOffset anchor)
    {
        var elapsed = now - anchor;
        return elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero;
    }
}
