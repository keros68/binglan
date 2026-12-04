using System.Windows.Media;
using System.Windows.Media.Imaging;
using BingLan.App.Windows;
using BingLan.Core.Models;

internal static class FileTileProbeTests
{
    internal static void Run()
    {
        var oldIcon = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 30, 30, 30, 255 }, 4);
        var newIcon = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 220, 220, 220, 255 }, 4);
        oldIcon.Freeze();
        newIcon.Freeze();
        var tile = new FileBoxWindow.FileTile(new FileMappingState { Path = @"Q:\offline\probe.txt" }, oldIcon);

        var batchRequest = tile.BeginIconProbe();
        var refreshRequest = tile.BeginIconProbe();
        tile.ApplyProbeResult(isMissing: false, newIcon, hasIconUpdate: true, refreshRequest);
        tile.ApplyProbeResult(isMissing: true, oldIcon, hasIconUpdate: true, batchRequest);
        Check(ReferenceEquals(tile.Icon, newIcon) && tile.IsMissing,
            "旧批次应继续更新文件存在状态，并保留新刷新图标");
        tile.ApplyProbeResult(isMissing: false, icon: null, hasIconUpdate: true, batchRequest);
        Check(ReferenceEquals(tile.Icon, newIcon), "旧批次的空图标不得清掉新刷新结果");

        var currentRequest = tile.BeginIconProbe();
        tile.ApplyProbeResult(isMissing: false, icon: null, hasIconUpdate: false, iconRequest: 0);
        tile.ApplyProbeResult(isMissing: false, oldIcon, hasIconUpdate: true, currentRequest);
        Check(ReferenceEquals(tile.Icon, oldIcon), "仅检查文件存在状态的请求应保留当前图标提取");
        tile.ApplyProbeResult(isMissing: false, icon: null, hasIconUpdate: true, currentRequest);
        Check(tile.Icon is null, "当前请求的空图标结果应沿用既有应用规则");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
