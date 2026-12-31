namespace BingLan.Core.Services;

/// <summary>
/// The last few readings of one value, oldest first, kept by a card that draws a short trend
/// line from the samples it already receives (no sampling of its own).
/// </summary>
public sealed class RecentValues(int capacity, TimeSpan? maxAge = null)
{
    private readonly Queue<(double Value, long Ticks)> _values = new(Math.Max(1, capacity));
    private long _lastTicks;
    private readonly int _capacity = Math.Max(1, capacity);

    public int Count => _values.Count;

    public void Add(double value, DateTimeOffset? capturedAt = null)
    {
        if (!double.IsFinite(value))
        {
            return;
        }
        // Reduced sampling and visibility changes must not stretch a one-minute
        // chart across many minutes. Start a new series after a clock rollback.
        if (maxAge is { } age)
        {
            var now = (capturedAt ?? DateTimeOffset.UtcNow).UtcTicks;
            if (now < _lastTicks) _values.Clear();
            _lastTicks = now;
            while (_values.TryPeek(out var first) && now - first.Ticks >= age.Ticks)
                _values.Dequeue();
        }
        if (_values.Count == _capacity)
        {
            _values.Dequeue();
        }
        _values.Enqueue((value, _lastTicks));
    }

    public IReadOnlyList<double> ToList()
    {
        var values = new double[_values.Count];
        var index = 0;
        foreach (var item in _values) values[index++] = item.Value;
        return values;
    }
}
