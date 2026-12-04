using BingLan.Core.Services;

namespace BingLan.SmokeTests;

internal static class RedirectionGuardRelaunchTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void Run()
    {
        TestShouldRelaunchDecisions();
        TestBuildCommandLine();
    }

    private static void TestShouldRelaunchDecisions()
    {
        Assert(RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: true,
                isElevated: false,
                isGuardImage: false,
                arguments: Array.Empty<string>()),
            "普通权限主进程继承 RedirectionGuard 且未带排除开关时应重新启动");

        Assert(RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: true,
                isElevated: false,
                isGuardImage: false,
                arguments: null),
            "参数列表为空引用时也应按无排除开关处理并重新启动");

        Assert(RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: true,
                isElevated: false,
                isGuardImage: false,
                arguments: ["--wait-for-previous", "--wait-pid=1234", "--replace", "--interactive-qa", "--open-launcher"]),
            "携带常规启动参数时仍应重新启动");

        Assert(!RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: false,
                isElevated: false,
                isGuardImage: false,
                arguments: Array.Empty<string>()),
            "未启用 RedirectionGuard 时不应重新启动");

        Assert(!RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: true,
                isElevated: false,
                isGuardImage: false,
                arguments: [RedirectionGuardRelaunchRules.RelaunchedSwitch]),
            "已携带内部重启开关时不得再次重新启动");

        Assert(!RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: true,
                isElevated: false,
                isGuardImage: false,
                arguments: ["--replace", RedirectionGuardRelaunchRules.RelaunchedSwitch.ToUpperInvariant(), "--wait-pid=42"]),
            "内部重启开关与其他参数混排且大小写不同时也不得再次重新启动");

        Assert(RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: true,
                isElevated: false,
                isGuardImage: false,
                arguments: [RedirectionGuardRelaunchRules.RelaunchedSwitch + "=1", "--restore-taskbar-extra"]),
            "仅以前缀匹配开关名但并非完整开关的参数不应阻止重新启动");

        Assert(!RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: true,
                isElevated: false,
                isGuardImage: true,
                arguments: Array.Empty<string>()),
            "恢复守护进程映像不应重新启动");

        Assert(!RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: true,
                isElevated: false,
                isGuardImage: true,
                arguments: ["--watch-taskbar-host", "0123456789abcdef0123456789abcdef"]),
            "带监视参数的恢复守护进程不应重新启动");

        Assert(!RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: true,
                isElevated: false,
                isGuardImage: false,
                arguments: ["--restore-taskbar"]),
            "携带 --restore-taskbar 辅助开关时不应重新启动");

        Assert(!RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: true,
                isElevated: false,
                isGuardImage: false,
                arguments: ["--interactive-qa", "--RESTORE-TASKBAR"]),
            "携带不同大小写的 --restore-taskbar 且与其他参数混排时也不应重新启动");

        Assert(!RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: true,
                isElevated: false,
                isGuardImage: false,
                arguments: [RedirectionGuardRelaunchRules.RestoreTaskbarGuardSwitch, "7b22536368656d6156657273696f6e223a317d"]),
            "原生守护回调的 --restore-taskbar-guard 恢复命令不应触发重启脱离");

        Assert(!RedirectionGuardRelaunchRules.ShouldRelaunch(
                redirectionTrustEnforced: true,
                isElevated: true,
                isGuardImage: false,
                arguments: Array.Empty<string>()),
            "提升权限（管理员）进程不应以外壳进程为父重新启动");
    }

    private static void TestBuildCommandLine()
    {
        var simple = RedirectionGuardRelaunchRules.BuildCommandLine(
            @"C:\Program Files\Bing Lan\BingLan.exe",
            Array.Empty<string>());
        Assert(
            simple == "\"C:\\Program Files\\Bing Lan\\BingLan.exe\" \"--redirection-guard-relaunched\"",
            $"含空格的可执行路径与空参数拼接结果异常：{simple}");

        var fromNull = RedirectionGuardRelaunchRules.BuildCommandLine(
            @"C:\Apps\BingLan.exe",
            null);
        Assert(
            fromNull == "\"C:\\Apps\\BingLan.exe\" \"--redirection-guard-relaunched\"",
            $"参数列表为空引用时拼接结果异常：{fromNull}");

        var withSwitches = RedirectionGuardRelaunchRules.BuildCommandLine(
            @"C:\Apps\BingLan.exe",
            ["--wait-for-previous", "--wait-pid=42", "--replace", "--interactive-qa"]);
        Assert(
            withSwitches == "\"C:\\Apps\\BingLan.exe\" \"--wait-for-previous\" \"--wait-pid=42\" \"--replace\" \"--interactive-qa\" \"--redirection-guard-relaunched\"",
            $"原有开关顺序应保持不变并在末尾追加内部开关：{withSwitches}");

        var withSpecialCharacters = RedirectionGuardRelaunchRules.BuildCommandLine(
            @"C:\Users\Test User\BingLan.exe",
            [string.Empty, "with space", @"C:\dir\", "say \"hi\"", "a\\\"b"]);
        var expectedSpecial =
            "\"C:\\Users\\Test User\\BingLan.exe\" "
            + "\"\" "
            + "\"with space\" "
            + "\"C:\\dir\\\\\" "
            + "\"say \\\"hi\\\"\" "
            + "\"a\\\\\\\"b\" "
            + "\"--redirection-guard-relaunched\"";
        Assert(
            withSpecialCharacters == expectedSpecial,
            $"含空参数、空格、尾部反斜杠与内嵌引号时应按 Windows 规则转义：{withSpecialCharacters}");

        var alreadyTagged = RedirectionGuardRelaunchRules.BuildCommandLine(
            @"C:\Apps\BingLan.exe",
            ["--replace", RedirectionGuardRelaunchRules.RelaunchedSwitch]);
        Assert(
            alreadyTagged == "\"C:\\Apps\\BingLan.exe\" \"--replace\" \"--redirection-guard-relaunched\"",
            $"参数中已含内部开关时不应重复追加：{alreadyTagged}");
    }
}
