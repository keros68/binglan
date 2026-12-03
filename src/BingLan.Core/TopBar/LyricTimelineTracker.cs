namespace BingLan.Core.TopBar;

/// <summary>How much the player's own timeline can be trusted.</summary>
public enum TimelineQuality
{
    /// <summary>Not enough observations yet.</summary>
    Unknown,

    /// <summary>The player reports a position that actually advances.</summary>
    Advancing,

    /// <summary>The player reports a constant position; only our own clock moves.</summary>
    Static
}

/// <summary>
/// Decides where the playback position comes from, based on what the player actually reports
/// rather than on which application it is.
/// </summary>
/// <remarks>
/// Players differ wildly: QQ Music and Chromium report a position that advances every
/// second, while the NetEase and Kugou clients report a constant zero. Observing the value
/// is the only reliable test, so this tracks it:
/// <list type="bullet">
/// <item>position advances while playing → trust it, and let a change (seek) resync;</item>
/// <item>position stays put for a few polls → treat it as static and advance our own clock
/// from the last value we saw.</item>
/// </list>
/// </remarks>
public sealed class LyricTimelineTracker
{
    /// <summary>Polls a position must stay unchanged before it is treated as static.</summary>
    private const int StaticAfterPolls = 3;

    /// <summary>Extra lead applied to clients whose position has to be guessed.</summary>
    private static readonly TimeSpan StaticLead = TimeSpan.FromMilliseconds(600);

    private TimeSpan _lastRaw = TimeSpan.MinValue;
    private TimeSpan _anchorPosition;
    private DateTimeOffset _anchorAt;
    private int _unchangedPolls;
    private bool _playing;

    /// <summary>What the last observation concluded.</summary>
    public TimelineQuality Quality { get; private set; } = TimelineQuality.Unknown;

    /// <summary>Position to use for lyric lookup at <paramref name="now"/>.</summary>
    public TimeSpan Resolve(TimeSpan rawPosition, bool playing, DateTimeOffset now)
    {
        _playing = playing;

        if (_lastRaw == TimeSpan.MinValue)
        {
            // 第一次观测：先记下基准，用时钟推进。
            _lastRaw = rawPosition;
            _anchorPosition = rawPosition;
            _anchorAt = now;
            return rawPosition;
        }

        if (rawPosition != _lastRaw)
        {
            // 位置变了（播放推进或拖动进度条）：以它为准重新对齐。
            _anchorPosition = rawPosition;
            _anchorAt = now;
            _lastRaw = rawPosition;
            _unchangedPolls = 0;
            Quality = TimelineQuality.Advancing;
            return rawPosition;
        }

        if (playing)
        {
            _unchangedPolls++;
            if (_unchangedPolls >= StaticAfterPolls)
            {
                Quality = TimelineQuality.Static;
            }
        }

        if (!playing)
        {
            // 暂停：冻结在锚点，不推进。
            return _anchorPosition;
        }

        return _anchorPosition + (now - _anchorAt);
    }

    /// <summary>
    /// Lead applied when picking the lyric line. Clients that report a live position need
    /// none; clients whose position has to be guessed need to compensate for the poll lag.
    /// </summary>
    public int RecommendedOffsetMilliseconds => Quality == TimelineQuality.Advancing ? 0 : -600;

    /// <summary>Forgets the current track so a new song starts from a clean baseline.</summary>
    public void Reset()
    {
        _lastRaw = TimeSpan.MinValue;
        _anchorPosition = TimeSpan.Zero;
        _anchorAt = default;
        _unchangedPolls = 0;
        Quality = TimelineQuality.Unknown;
    }
}
