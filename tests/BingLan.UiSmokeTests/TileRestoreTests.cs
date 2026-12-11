using System.Net.Http;
using System.Windows;
using System.Windows.Interop;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;

/// <summary>
/// A tile card that goes back to a spot remembered for the monitors in use keeps its tile size:
/// the spot may have been remembered while the card still had its earlier size.
/// </summary>
internal static class TileRestoreTests
{
    internal static void Run(Action<Window> show, Action pump)
    {
        var experience = DesktopExperienceRules.CreateDefault();
        var component = experience.GetComponent(DesktopComponentKind.Performance);
        component.IsVisible = true;
        component.Tile = CardTile.Large;
        component.TileStyle = 0;
        component.Placement.Left = 60d;
        component.Placement.Top = 60d;
        using var sampler = new WindowsPerformanceSamplingService();
        using var handler = new NoWeather();
        var window = new InformationWidgetWindow(new InformationWidgetState(), sampler, new WeatherService(handler),
            experience, DesktopComponentKind.Performance);
        window.ApplyDesktopExperience(experience);
        window.ApplyPlacement(component.Placement, false);
        try
        {
            show(window);
            pump();
            var handle = new WindowInteropHelper(window).Handle;
            Check(DockNativeMethods.GetWindowRect(handle, out var before), "读取窗口位置失败");
            var expected = (Width: before.Right - before.Left, Height: before.Bottom - before.Top);
            // A spot remembered before the card took its large tile: same corner moved a little, old small size.
            DisplayLayoutRules.Remember(component.Placement, WindowScreenRecovery.CurrentLayout(),
                new PixelRect(before.Left + 40, before.Top + 30, before.Left + 40 + expected.Width / 2, before.Top + 30 + expected.Height / 3));
            Check(window.RestoreDisplayLayout(), "应回到记住的位置");
            pump();
            Check(DockNativeMethods.GetWindowRect(handle, out var after), "读取窗口位置失败");
            Check(after.Left == before.Left + 40 && after.Top == before.Top + 30, "格子卡应回到记住的位置");
            Check(after.Right - after.Left == expected.Width && after.Bottom - after.Top == expected.Height,
                $"格子卡回到记住的位置时应保持大档尺寸 {expected.Width}×{expected.Height}，实际 {after.Right - after.Left}×{after.Bottom - after.Top}");
        }
        finally
        {
            window.CanClose = true;
            window.Close();
            pump();
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class NoWeather : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("性能卡不得请求天气");
    }
}
