using System.Windows;
using System.Windows.Media;
using BingLan.App.Dock;

internal static class DockSegmentedGlassTests
{
    internal static void NativeLifetime()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        if (!DockCompositionBackdrop.SupportsSegments)
            throw new InvalidOperationException("当前原生组件必须提供分段接口");
        using var backdrop = new DockCompositionBackdrop();
        backdrop.Update(new Rect(0, 0, 480, 80), 18, 18, 1,
            Colors.LightBlue, Colors.White, 32);
        Rect[] segments = [new(0, 0, 100, 80), new(112, 0, 250, 80), new(374, 0, 106, 80)];
        // Exercise 0 -> 3 -> 2 -> 1 -> 0 -> 3 and disposal without ever showing the HWND.
        foreach (var count in new[] { 3, 2, 1, 0, 3 })
        {
            if (!backdrop.SetSegments(segments.AsSpan(0, count)))
                throw new InvalidOperationException("有效分段必须可以更新和恢复");
            backdrop.Update(new Rect(0, 0, 480, 80), 18, 18, 0.7,
                Colors.DarkBlue, Colors.White, 32);
        }
        try
        {
            backdrop.SetSegments(new Rect[4]);
            throw new InvalidOperationException("超过三段必须被拒绝");
        }
        catch (ArgumentOutOfRangeException) { }
    }
}
