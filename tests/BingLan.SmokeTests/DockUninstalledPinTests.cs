using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.SmokeTests;

/// <summary>
/// Pins of uninstalled apps leave the Dock once a check and its confirmation find them gone;
/// offline drives, still-registered packaged apps and folder/file pins stay.
/// </summary>
internal static class DockUninstalledPinTests
{
    internal static void Run()
    {
        static bool Never(string _) => false;
        static bool Always(string _) => true;

        var exe = new DockPinnedApp { DisplayName = "旧应用", ExecutablePath = @"C:\Apps\Old\old.exe" };
        Assert(DockUninstalledPinRules.LooksUninstalled(exe, Never, Always, Never),
            "本机固定盘上程序文件已不存在的应用应判为已卸载");
        Assert(!DockUninstalledPinRules.LooksUninstalled(exe, Always, Always, Never),
            "程序文件仍在时不应判为已卸载");
        Assert(!DockUninstalledPinRules.LooksUninstalled(exe, Never, Never, Never),
            "程序在网络盘、移动盘或未就绪盘上时不应判为已卸载");

        var packaged = new DockPinnedApp { DisplayName = "商店应用", AppUserModelId = "Vendor.App_abc!App" };
        Assert(DockUninstalledPinRules.LooksUninstalled(packaged, Never, Always, Never),
            "系统应用列表里已没有的打包应用应判为已卸载");
        Assert(!DockUninstalledPinRules.LooksUninstalled(packaged, Never, Always, Always),
            "仍可从系统应用列表启动的打包应用不应判为已卸载");

        var both = new DockPinnedApp
        {
            DisplayName = "带模型 ID 的桌面应用",
            AppUserModelId = "Vendor.Browser",
            ExecutablePath = @"C:\Apps\Browser\browser.exe"
        };
        Assert(!DockUninstalledPinRules.LooksUninstalled(both, Never, Always, Always),
            "模型 ID 仍可启动时，程序路径变化不应移除");
        Assert(!DockUninstalledPinRules.LooksUninstalled(both, Always, Always, Never),
            "程序文件仍在时，模型 ID 失效不应移除");
        Assert(DockUninstalledPinRules.LooksUninstalled(both, Never, Always, Never),
            "模型 ID 与程序文件都不在时应判为已卸载");

        var folder = DockPinRules.CreateFromPath(@"C:\不存在的文件夹")!;
        Assert(!DockUninstalledPinRules.LooksUninstalled(folder, Never, Always, Never),
            "文件夹和文件固定项不由卸载检查移除");

        var first = DockUninstalledPinRules.Confirm(new HashSet<string>(), ["a", "b"]);
        Assert(first.Remove.Count == 0 && first.Suspects.SetEquals(["a", "b"]),
            "第一次发现缺失只记为疑似，不应立即移除");
        var second = DockUninstalledPinRules.Confirm(first.Suspects, ["a", "c"]);
        Assert(second.Remove.SequenceEqual(["a"]) && second.Suspects.SetEquals(["c"]),
            "连续两次缺失才移除；恢复的项目清除疑似，新缺失的重新计数");

        var start = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
        Assert(DockUninstalledPinRules.IsCheckDue(DateTime.MinValue, start)
            && !DockUninstalledPinRules.IsCheckDue(start, start.AddSeconds(59))
            && DockUninstalledPinRules.IsCheckDue(start, start.Add(DockUninstalledPinRules.CheckInterval)),
            "卸载检查应在启动后首次刷新时运行，之后按间隔节流");
        Assert(DockUninstalledPinRules.ConfirmDelay < DockUninstalledPinRules.CheckInterval,
            "疑似卸载的复查应早于下一轮常规检查");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
