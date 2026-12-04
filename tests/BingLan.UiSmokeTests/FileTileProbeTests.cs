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
        var batchStatus = tile.BeginStatusProbe();
        var refreshRequest = tile.BeginIconProbe();
        var refreshStatus = tile.BeginStatusProbe();
        tile.ApplyProbeResult(isMissing: false, newIcon, hasIconUpdate: true, refreshRequest, refreshStatus);
        tile.ApplyProbeResult(isMissing: true, oldIcon, hasIconUpdate: true, batchRequest, batchStatus);
        Check(ReferenceEquals(tile.Icon, newIcon) && !tile.IsMissing,
            "旧批次不得覆盖新刷新图标或文件存在状态");
        tile.ApplyProbeResult(isMissing: false, icon: null, hasIconUpdate: true, batchRequest, batchStatus);
        Check(ReferenceEquals(tile.Icon, newIcon), "旧批次的空图标不得清掉新刷新结果");

        var currentRequest = tile.BeginIconProbe();
        var currentStatus = tile.BeginStatusProbe();
        var existenceOnlyStatus = tile.BeginStatusProbe();
        tile.ApplyProbeResult(isMissing: false, icon: null, hasIconUpdate: false, iconRequest: 0, existenceOnlyStatus);
        tile.ApplyProbeResult(isMissing: true, oldIcon, hasIconUpdate: true, currentRequest, currentStatus);
        Check(ReferenceEquals(tile.Icon, oldIcon) && !tile.IsMissing,
            "仅检查文件存在状态的新请求应保留当前图标提取，并拒绝旧存在状态");
        tile.ApplyProbeResult(isMissing: false, icon: null, hasIconUpdate: true, currentRequest, currentStatus);
        Check(tile.Icon is null && !tile.IsMissing, "当前图标请求失败时应沿用既有图标规则并保留最新存在状态");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
