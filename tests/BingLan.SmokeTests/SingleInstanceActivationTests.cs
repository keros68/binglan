using System.IO.MemoryMappedFiles;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.SmokeTests;

internal static class SingleInstanceActivationTests
{
    public static void Run()
    {
        TestShouldSignalRunningInstance();
        TestStartupCommandMatching();
        TestCurrentExecutableLaunchTarget();
        TestActivateSignalAndPidMapRoundTrip();
    }

    private static void TestShouldSignalRunningInstance()
    {
        Assert(SingleInstanceActivationRules.ShouldSignalRunningInstance(null),
            "无命令行参数列表时应唤醒已运行实例");
        Assert(SingleInstanceActivationRules.ShouldSignalRunningInstance([]),
            "普通再次启动时应唤醒已运行实例打开设置");
        Assert(SingleInstanceActivationRules.ShouldSignalRunningInstance(["--interactive-qa"]),
            "预览/隔离模式再次启动时应唤醒对应运行实例");
        Assert(SingleInstanceActivationRules.ShouldSignalRunningInstance([RedirectionGuardRelaunchRules.RelaunchedSwitch]),
            "脱离 RedirectionGuard 后再次启动仍应唤醒已运行实例");

        Assert(!SingleInstanceActivationRules.ShouldSignalRunningInstance([SingleInstanceActivationRules.StartupSwitch]),
            "延迟到达的登录自启动不应误开设置");
        Assert(!SingleInstanceActivationRules.ShouldSignalRunningInstance(["--STARTUP"]),
            "登录自启动开关匹配应忽略大小写");
        Assert(!SingleInstanceActivationRules.ShouldSignalRunningInstance(["--replace"]),
            "--replace 是替换实例，不应触发打开设置");
        Assert(!SingleInstanceActivationRules.ShouldSignalRunningInstance(["--REPLACE"]),
            "开关匹配应忽略大小写");
        Assert(!SingleInstanceActivationRules.ShouldSignalRunningInstance(["--wait-for-previous"]),
            "--wait-for-previous 等待旧实例退出，不应误开设置");
        Assert(!SingleInstanceActivationRules.ShouldSignalRunningInstance(["--wait-pid=1234"]),
            "--wait-pid 等待指定进程退出，不应误开设置");
        Assert(!SingleInstanceActivationRules.ShouldSignalRunningInstance(["--unelevated-handoff=C:\\temp\\handoff-1.status"]),
            "降权握手不应误开设置");
        Assert(!SingleInstanceActivationRules.ShouldSignalRunningInstance(["--restore-taskbar"]),
            "--restore-taskbar 恢复辅助不应误开设置");
        Assert(!SingleInstanceActivationRules.ShouldSignalRunningInstance(["--interactive-qa", "--replace"]),
            "混有替换开关时不应唤醒旧实例打开设置");
    }

    private static void TestStartupCommandMatching()
    {
        const string exe = @"C:\Users\Test\AppData\Local\Programs\BingLan\BingLan.exe";
        var current = SingleInstanceActivationRules.BuildStartupCommand(exe);
        var legacy = SingleInstanceActivationRules.BuildLegacyStartupCommand(exe);

        Assert(current == $"\"{exe}\" --startup", "新版开机启动命令应带 --startup");
        Assert(legacy == $"\"{exe}\"", "旧版开机启动命令应保持纯引号路径");
        Assert(SingleInstanceActivationRules.MatchesStartupCommand(current, exe), "新版开机启动命令应被识别为已启用");
        Assert(SingleInstanceActivationRules.MatchesStartupCommand(legacy, exe), "旧版开机启动命令应兼容识别为已启用");
        Assert(SingleInstanceActivationRules.MatchesStartupCommand(legacy.ToUpperInvariant(), exe), "启动命令匹配应忽略大小写");
        Assert(SingleInstanceActivationRules.IsLegacyStartupCommand(legacy, exe), "旧版命令应可识别以便无感升级");
        Assert(!SingleInstanceActivationRules.IsLegacyStartupCommand(current, exe), "新版命令不应被视为旧版");
        Assert(!SingleInstanceActivationRules.MatchesStartupCommand($"\"{exe}\" --interactive-qa", exe), "其他参数命令不应误识别为登录启动");
        Assert(!SingleInstanceActivationRules.MatchesStartupCommand(@"C:\Other\BingLan.exe --startup", exe), "其他目录程序不应误匹配");
    }

    private static void TestCurrentExecutableLaunchTarget()
    {
        const string currentExe = @"C:\Users\Test\AppData\Local\Programs\BingLan\BingLan.exe";

        Assert(
            SingleInstanceActivationRules.IsCurrentExecutableLaunchTarget(
                new DockPinnedApp { DisplayName = "冰蓝桌面", ExecutablePath = currentExe },
                currentExe,
                currentIsInteractiveQa: false,
                executableHasPreviewMarker: false),
            "正式版同路径固定项应识别为当前冰蓝实例");
        Assert(
            SingleInstanceActivationRules.IsCurrentExecutableLaunchTarget(
                new DockPinnedApp
                {
                    DisplayName = "冰蓝桌面",
                    ExecutablePath = "  \"c:/users/test/appdata/local/programs/binglan/binglan.exe\"  ",
                    Arguments = "   "
                },
                currentExe,
                currentIsInteractiveQa: false,
                executableHasPreviewMarker: false),
            "大小写、斜杠、引号差异和空白参数仍应识别为当前冰蓝实例");
        Assert(
            SingleInstanceActivationRules.IsCurrentExecutableLaunchTarget(
                new DockPinnedApp { DisplayName = "冰蓝预览版", ExecutablePath = currentExe },
                currentExe,
                currentIsInteractiveQa: true,
                executableHasPreviewMarker: true),
            "带预览标记的预览版自指向固定项应识别为当前预览实例");
        Assert(
            !SingleInstanceActivationRules.IsCurrentExecutableLaunchTarget(
                new DockPinnedApp { DisplayName = "冰蓝桌面", ExecutablePath = currentExe },
                currentExe,
                currentIsInteractiveQa: true,
                executableHasPreviewMarker: false),
            "无预览标记的程序以 --interactive-qa 运行时，不应拦截指向正式版的无参数固定项");
        Assert(
            !SingleInstanceActivationRules.IsCurrentExecutableLaunchTarget(
                new DockPinnedApp { DisplayName = "冰蓝桌面", ExecutablePath = currentExe },
                currentExe,
                currentIsInteractiveQa: false,
                executableHasPreviewMarker: true),
            "启动模式与预览标记不一致时不应拦截");
        Assert(
            !SingleInstanceActivationRules.IsCurrentExecutableLaunchTarget(
                new DockPinnedApp
                {
                    DisplayName = "冰蓝桌面",
                    ExecutablePath = currentExe,
                    Arguments = "--interactive-qa"
                },
                currentExe,
                currentIsInteractiveQa: false,
                executableHasPreviewMarker: false),
            "带显式启动参数时不应绕过正常启动");
        Assert(
            !SingleInstanceActivationRules.IsCurrentExecutableLaunchTarget(
                new DockPinnedApp
                {
                    DisplayName = "冰蓝桌面快捷方式",
                    TargetPath = @"C:\Users\Test\Desktop\冰蓝桌面.lnk"
                },
                currentExe,
                currentIsInteractiveQa: false,
                executableHasPreviewMarker: false),
            "路径固定项应走正常打开流程（再由单实例信号唤醒）");
        Assert(
            !SingleInstanceActivationRules.IsCurrentExecutableLaunchTarget(
                new DockPinnedApp
                {
                    DisplayName = "冰蓝桌面快捷方式",
                    ExecutablePath = currentExe,
                    TargetPath = @"C:\Users\Test\Desktop\冰蓝桌面.lnk"
                },
                currentExe,
                currentIsInteractiveQa: false,
                executableHasPreviewMarker: false),
            "带目标路径的混合固定项应走正常打开流程");
        Assert(
            !SingleInstanceActivationRules.IsCurrentExecutableLaunchTarget(
                new DockPinnedApp
                {
                    DisplayName = "冰蓝预览版",
                    ExecutablePath = @"C:\Users\Test\AppData\Local\BingLan-Preview\BingLan.exe"
                },
                currentExe,
                currentIsInteractiveQa: false,
                executableHasPreviewMarker: false),
            "不同目录的另一份程序不应误判为当前运行实例");
        Assert(
            !SingleInstanceActivationRules.IsCurrentExecutableLaunchTarget(null, currentExe, false, false),
            "空固定项不应匹配");
        Assert(
            !SingleInstanceActivationRules.IsCurrentExecutableLaunchTarget(
                new DockPinnedApp { ExecutablePath = currentExe },
                null,
                false,
                false),
            "未知当前程序路径时不应匹配");
    }

    private static void TestActivateSignalAndPidMapRoundTrip()
    {
        var instanceName = $"Local\\BingLan.Test.Activate.{Guid.NewGuid():N}";
        var signalName = SingleInstanceActivationRules.ActivateSignalName(instanceName);
        var pidMapName = SingleInstanceActivationRules.OwnerPidMapName(instanceName);
        Assert(signalName == instanceName + ".Activate", "唤醒信号名称应附加 .Activate 后缀");
        Assert(pidMapName == instanceName + ".Pid", "PID 共享内存名称应附加 .Pid 后缀");

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using (var ownerMap = MemoryMappedFile.CreateOrOpen(pidMapName, sizeof(int)))
        {
            using (var writer = ownerMap.CreateViewAccessor(0, sizeof(int), MemoryMappedFileAccess.Write))
            {
                writer.Write(0, 42424);
            }

            using var clientMap = MemoryMappedFile.OpenExisting(pidMapName, MemoryMappedFileRights.Read);
            using var reader = clientMap.CreateViewAccessor(0, sizeof(int), MemoryMappedFileAccess.Read);
            Assert(reader.ReadInt32(0) == 42424, "应能读取运行中实例发布的 PID");
        }

        var invocations = 0;
        using var received = new ManualResetEventSlim(false);
        using var ownerSignal = new EventWaitHandle(false, EventResetMode.AutoReset, signalName);
        var waitHandle = ThreadPool.RegisterWaitForSingleObject(
            ownerSignal,
            (_, _) =>
            {
                Interlocked.Increment(ref invocations);
                received.Set();
            },
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
        try
        {
            for (var round = 1; round <= 2; round++)
            {
                received.Reset();
                if (!EventWaitHandle.TryOpenExisting(signalName, out var clientSignal) || clientSignal is null)
                {
                    throw new InvalidOperationException($"第 {round} 次应能打开运行中实例的唤醒信号");
                }
                using (clientSignal)
                {
                    clientSignal.Set();
                }
                Assert(received.Wait(TimeSpan.FromSeconds(5)), $"第 {round} 次唤醒信号未在预期时间内触发");
                Assert(Volatile.Read(ref invocations) == round, $"第 {round} 次唤醒计数应为 {round}");
            }
        }
        finally
        {
            waitHandle.Unregister(null);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
