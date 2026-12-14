using BingLan.Core.Services;

namespace BingLan.SmokeTests;

internal static class ShortcutLaunchRulesTests
{
    public static void Run()
    {
        var path = Path.Combine(Path.GetTempPath(), "Public Desktop", "QQ.lnk");
        Assert(CanRetry(path), "明确的快捷方式默认操作返回 1155 时应允许系统兼容处理");
        Assert(CanRetry(Path.ChangeExtension(path, ".LNK")), "快捷方式扩展名应忽略大小写");

        foreach (var error in new[] { 0, 2, 3, 5, 32, 740, 1223 })
        {
            Assert(!CanRetry(path, error), $"错误 {error} 不应触发第二次启动");
        }
        foreach (var otherPath in new[]
                 {
                     "QQ.lnk", "shell:AppsFolder\\QQ.lnk", "https://example.com/QQ.lnk",
                     Path.ChangeExtension(path, ".exe"), Path.ChangeExtension(path, ".url"),
                     Path.ChangeExtension(path, ".txt"), path + Path.DirectorySeparatorChar, "", null
                 })
        {
            Assert(!CanRetry(otherPath), "普通文件、目录、相对路径和协议入口不应使用快捷方式兼容处理");
        }
        Assert(!ShortcutLaunchRules.CanRetryDefaultAction(path, 1155, false, null, false, false),
            "直接启动程序不能转换为系统默认操作");
        foreach (var verb in new[] { "runas", "open", "print", " " })
        {
            Assert(!ShortcutLaunchRules.CanRetryDefaultAction(path, 1155, true, verb, false, false),
                "调用者指定的操作不能被默认操作替代");
        }
        Assert(!ShortcutLaunchRules.CanRetryDefaultAction(path, 1155, true, null, true, false),
            "含附加参数的启动请求不能丢弃参数后重试");
        Assert(!ShortcutLaunchRules.CanRetryDefaultAction(path, 1155, true, null, false, true),
            "指定账号的启动请求不能改变身份后重试");
    }

    private static bool CanRetry(string? path, int error = 1155) =>
        ShortcutLaunchRules.CanRetryDefaultAction(path, error, true, null, false, false);

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
