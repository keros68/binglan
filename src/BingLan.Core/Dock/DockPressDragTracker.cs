namespace BingLan.Core.Dock;

/// <summary>
/// Decides when a press on a dock icon turns into a reorder drag. A drag starts only
/// while the same press is still held and the pointer moves past the system drag
/// threshold over the icon that was pressed. A release or a lost capture ends the press,
/// so a later press elsewhere on the dock can never drag the icon clicked before.
/// </summary>
public sealed class DockPressDragTracker<TItem>
    where TItem : class
{
    private object? _source;
    private TItem? _item;
    private double _startX;
    private double _startY;

    public bool HasPress => _source is not null;

    /// <summary>Records a left press on <paramref name="source"/> showing <paramref name="item"/>.</summary>
    public void Press(object source, TItem item, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(item);
        _source = source;
        _item = item;
        _startX = x;
        _startY = y;
    }

    /// <summary>Ends the current press without a drag.</summary>
    public void Reset()
    {
        _source = null;
        _item = null;
    }

    /// <summary>
    /// Returns the pressed item when a move on <paramref name="sender"/> should start its
    /// drag, and ends the press; otherwise returns null.
    /// </summary>
    public TItem? TryStart(
        object sender,
        double x,
        double y,
        bool leftButtonPressed,
        double minimumHorizontal,
        double minimumVertical)
    {
        if (_source is null || _item is null)
        {
            return null;
        }
        if (!leftButtonPressed)
        {
            Reset();
            return null;
        }
        if (!ReferenceEquals(sender, _source))
        {
            return null;
        }
        if (Math.Abs(x - _startX) < minimumHorizontal && Math.Abs(y - _startY) < minimumVertical)
        {
            return null;
        }

        var item = _item;
        Reset();
        return item;
    }
}
