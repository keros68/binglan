using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BingLan.Core.Dock;

namespace BingLan.App.Dock;

/// <summary>Only the background splits. The input row, magnified icons and the morph keep the same layout.</summary>
internal sealed class DockSurfaceBorder : Border
{
    private Border? _first, _second;
    private bool _vertical;
    private Rect[]? _slices;

    internal ReadOnlySpan<Rect> Slices => _slices;

    internal void SetGroups(bool vertical, Border? first, Border? second)
    {
        if (first is null && _first is null) return;
        (_vertical, _first, _second) = (vertical, first, second);
        if (first is null) ApplySlices([]);
        InvalidateArrange();
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var size = base.ArrangeOverride(arrangeSize);
        if (_first is null) return size;

        // Use the positions actually arranged by WPF so that DPI rounding and variable widget widths agree.
        var extent = _vertical ? size.Height : size.Width;
        var first = Center(_first);
        double? second = _second is null ? null : Center(_second);
        var fits = DockSegmentRules.Fits(extent, first, second);
        _first.Opacity = fits ? 0 : 1;
        if (_second is not null) _second.Opacity = _first.Opacity;
        if (!fits)
        {
            ApplySlices([]);
            return size;
        }

        const double halfGap = DockSegmentRules.GapDip / 2;
        Span<Rect> parts = stackalloc Rect[3];
        parts[0] = Slice(0, first - halfGap);
        parts[1] = Slice(first + halfGap, second - halfGap ?? extent);
        if (second is { } end) parts[2] = Slice(end + halfGap, extent);
        ApplySlices(parts[..(second is null ? 2 : 3)]);
        return size;

        double Center(Border divider)
        {
            var point = divider.TranslatePoint(new Point(divider.ActualWidth / 2, divider.ActualHeight / 2), this);
            return _vertical ? point.Y : point.X;
        }

        Rect Slice(double start, double end) => _vertical
            ? new Rect(0, start, size.Width, end - start)
            : new Rect(start, 0, end - start, size.Height);
    }

    private void ApplySlices(ReadOnlySpan<Rect> slices)
    {
        if (slices.SequenceEqual(Slices)) return;
        _slices = slices.IsEmpty ? null : slices.ToArray();
        DockGlassSurface.Refresh(this);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_slices is null)
        {
            base.OnRender(dc);
            return;
        }

        // The native path uses alpha-one fill for hit testing. On fallback draw the same rounded groups.
        var width = BorderThickness.Left;
        var pen = BorderBrush is null || width <= 0 ? null : new Pen(BorderBrush, width);
        foreach (var slice in _slices)
        {
            var rect = slice;
            rect.Inflate(-width / 2, -width / 2);
            if (!rect.IsEmpty) dc.DrawRoundedRectangle(Background, pen, rect, CornerRadius.TopLeft, CornerRadius.TopLeft);
        }
    }
}
