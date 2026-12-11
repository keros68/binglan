namespace BingLan.Core.Services;

/// <summary>
/// The last few readings of one value, oldest first, kept by a card that draws a short trend
/// line from the samples it already receives (no sampling of its own).
/// </summary>
public sealed class RecentValues(int capacity)
{
    private readonly Queue<double> _values = new(Math.Max(1, capacity));
    private readonly int _capacity = Math.Max(1, capacity);

    public int Count => _values.Count;

    public void Add(double value)
    {
        if (!double.IsFinite(value))
        {
            return;
        }
        if (_values.Count == _capacity)
        {
            _values.Dequeue();
        }
        _values.Enqueue(value);
    }

    public IReadOnlyList<double> ToList() => [.. _values];
}
