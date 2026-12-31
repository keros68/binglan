namespace BingLan.Core.Dock;

public static class DockWindowTransferRules
{
    /// <summary>Place a normal window under a pointer on another screen, preserving its DIP size.</summary>
    public static PixelRect? Landing(PixelRect source, uint sourceDpi, PixelRect workArea, uint targetDpi,
        int pointerX, int pointerY)
    {
        if (!source.HasArea || !workArea.HasArea || sourceDpi == 0 || targetDpi == 0) return null;
        var ratio = (double)targetDpi / sourceDpi;
        var width = (int)Math.Clamp(Math.Round(source.Width * ratio), 1, workArea.Width);
        var height = (int)Math.Clamp(Math.Round(source.Height * ratio), 1, workArea.Height);
        var titleOffset = Math.Min(height / 2, (int)Math.Round(24 * targetDpi / 96d));
        var left = (int)Math.Clamp((long)pointerX - width / 2, workArea.Left, (long)workArea.Right - width);
        var top = (int)Math.Clamp((long)pointerY - titleOffset, workArea.Top, (long)workArea.Bottom - height);
        return new PixelRect(left, top, left + width, top + height);
    }
}
