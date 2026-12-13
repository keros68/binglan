using System.Windows;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using Microsoft.Win32;

internal static class DisplaySessionTests
{
    internal static void TestResizeDuringDisplayChange()
    {
        var local = new LayoutScreen("Laptop", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 96, true);
        var office = new LayoutScreen("Office", new(0, 0, 2560, 1440), new(0, 0, 2560, 1400), 144, true);
        var oldBounds = new PixelRect(100, 0, 450, 260);
        var pushed = PlacementResolver.KeepOutOfReservedEdges(oldBounds, local.Bounds, local.WorkingArea with { Top = 60 });
        var remembered = new PixelRect(790, 320, 1315, 710);
        WindowScreenRecovery.BeginLayoutChange();
        try
        {
            foreach (var independent in new[] { false, true })
            {
                var source = new DisplayProfile([local], independent, false);
                var target = new DisplayProfile([office], independent, false);
                var card = new WindowPlacement { Width = 420, Height = 260 };
                DisplayLayoutRules.Remember(card, target.LayoutKey, remembered, target);
                DisplayLayoutRules.Remember(card, source.LayoutKey, oldBounds, source);
                var owner = independent ? office.Id : null;
                var displacement = WindowScreenRecovery.CommitEditedSize(card, target, owner, pushed, null);
                DisplayLayoutRules.Capture(card, target, pushed);
                Check(displacement is null && DisplayLayoutRules.TryRecall(card, target.LayoutKey, out var edited)
                    && edited == remembered with { Right = 1420 }
                    && DisplayLayoutRules.TryRecall(card, source.LayoutKey, out var original) && original == oldBounds,
                    "切屏期间应用尺寸应使用目标屏角点和 DPI，源屏记录保持不变");

                var fresh = new WindowPlacement { Width = 420, Height = 260 };
                DisplayLayoutRules.Remember(fresh, source.LayoutKey, oldBounds, source);
                var projected = DisplayLayoutRules.Project(fresh, target)!.Value;
                displacement = WindowScreenRecovery.CommitEditedSize(fresh, target, owner, pushed, oldBounds);
                Check(displacement is null && DisplayLayoutRules.TryRecall(fresh, target.LayoutKey, out edited)
                    && edited == projected with { Right = projected.Left + 630 },
                    "首次切入目标屏时按来源工作区换算角点，忽略旧窗口和临时避让位置");
            }

            var left = local with
            {
                IsPrimary = false, Bounds = new(-1920, 0, 0, 1080), WorkingArea = new(-1920, 0, 0, 1040)
            };
            var extended = new DisplayProfile([office, left], true, false);
            var solo = new DisplayProfile([local], true, false);
            var moved = new WindowPlacement { Width = 420, Height = 260 };
            DisplayLayoutRules.Remember(moved, solo.LayoutKey, oldBounds, solo);
            WindowScreenRecovery.CommitEditedSize(moved, extended, local.Id, pushed, null);
            Check(DisplayLayoutRules.TryRecall(moved, extended.LayoutKey, out var onLeft)
                && onLeft == new PixelRect(-1820, 0, -1400, 260),
                "笔记本变成左侧副屏时按屏幕身份查找位置和缩放，不能沿用设置页的旧边界");
        }
        finally
        {
            WindowScreenRecovery.SettleLayout();
        }
    }

    internal static void TestCardRecovery()
    {
        var laptop = new LayoutScreen("Laptop", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 96, true);
        var solo = new DisplayProfile([laptop], true, false);
        var shifted = laptop with
        {
            IsPrimary = false, Bounds = new(-1920, 0, 0, 1080), WorkingArea = new(-1920, 0, 0, 1040)
        };
        var desk = new LayoutScreen("Desk", new(0, 0, 2560, 1440), new(0, 0, 2560, 1400), 144, true);
        var pair = new DisplayProfile([desk, shifted], true, false);
        var card = new WindowPlacement();
        var stale = new PixelRect(1100, 500, 1460, 840);
        DisplayLayoutRules.Remember(card, solo.LayoutKey, stale, solo);
        void Save(bool visible, PixelRect bounds)
        {
            if (WindowScreenRecovery.CanCapturePlacement(visible, WindowState.Normal))
                DisplayLayoutRules.Capture(card, pair, bounds);
        }

        Save(false, stale);
        Check(card.DisplayLayouts.Count == 1, "隐藏时旧窗口落在新主屏上也不能写入新布局");
        var projected = DisplayLayoutRules.Project(card, pair)!.Value;
        WindowScreenRecovery.ArrangeCards(() => Save(true, stale), () => Save(true, projected));
        Check(card.DisplayLayouts.Count == 1, "显示和避让期间不得保存中间位置");
        Save(true, projected);
        Check(DisplayLayoutRules.TryRecall(card, pair.LayoutKey, out var restored)
            && restored == new PixelRect(-820, 500, -460, 840)
            && DisplayLayoutRules.TryRecall(card, solo.LayoutKey, out var original) && original == stale,
            "恢复显示后应记住笔记本屏上的位置，同时保留单屏方案");

        var weather = DesktopExperienceRules.CreateDefaultComponent(DesktopComponentKind.Weather).Placement;
        var performance = DesktopExperienceRules.CreateDefaultComponent(DesktopComponentKind.Performance).Placement;
        var a = new PixelRect(-1266, 100, -866, 350);
        var b = new PixelRect(-1124, 100, -724, 350);
        var work = new PixelRect(-1366, 0, 0, 728);
        IReadOnlyList<PixelRect> targets = [];
        for (var i = 0; i < 2; i++)
        {
            WindowScreenRecovery.ArrangeCards(
                () => targets = [a, b],
                () => targets = DisplayLayoutRules.GatherOnMonitor(
                    [(weather, targets[0]), (performance, targets[1])], pair.LayoutKey, work));
            Check(!targets[0].Intersects(targets[1]), "刷新天气和性能卡后应按屏幕统一避让");
        }
    }

    internal static void TestConnectionReasons()
    {
        foreach (var reason in new[] { SessionSwitchReason.ConsoleConnect, SessionSwitchReason.RemoteConnect })
        {
            Check(DisplaySession.IsConnecting(reason) && !DisplaySession.IsDisconnecting(reason),
                "本机和远程连接必须触发布局复核并离开断开状态");
        }
        foreach (var reason in new[] { SessionSwitchReason.ConsoleDisconnect, SessionSwitchReason.RemoteDisconnect })
        {
            Check(DisplaySession.IsDisconnecting(reason) && !DisplaySession.IsConnecting(reason),
                "本机和远程断开必须冻结位置记录，不能当作连接完成");
        }
        foreach (var reason in new[]
        {
            SessionSwitchReason.SessionLock,
            SessionSwitchReason.SessionUnlock,
            SessionSwitchReason.SessionLogon,
            SessionSwitchReason.SessionLogoff,
            SessionSwitchReason.SessionRemoteControl
        })
        {
            Check(!DisplaySession.IsConnecting(reason) && !DisplaySession.IsDisconnecting(reason),
                "锁屏、登录和远程控制事件应由各自的生命周期处理");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
