using BingLan.App.Services;
using BingLan.Core.Dock;

internal static class RecycleBinTests
{
    // All operations below are injected delegates. No Shell deletion API is called.
    internal static void Run()
    {
        foreach (var path in new[] { "shell:RecycleBinFolder", "SHELL:RECYCLEBINFOLDER", "::{645FF040-5081-101B-9F08-00AA002F954E}" })
        {
            Check(DockPinRules.IsRecycleBinPin(DockPinRules.CreateFromSystemPlace(path)!), "真实系统回收站入口应提供清空命令");
        }
        foreach (var path in new[] { "shell:MyComputerFolder", @"D:\回收站", "shell:RecycleBinFolder/fake", "shell:RecycleBinFolder --fake" })
        {
            Check(!DockPinRules.IsRecycleBinPin(DockPinRules.CreateFromPath(path, "回收站")!), "类似名称和伪路径不得提供清空命令");
        }
        var executable = DockPinRules.CreateFromExecutable(@"D:\回收站.exe")!;
        executable.TargetPath = "shell:RecycleBinFolder";
        Check(!DockPinRules.IsRecycleBinPin(executable), "程序路径与系统入口冲突时不能提供清空命令");
        var arguments = DockPinRules.CreateFromSystemPlace("shell:RecycleBinFolder")!;
        arguments.Arguments = "--example";
        Check(!DockPinRules.IsRecycleBinPin(arguments), "带额外启动参数时不作为回收站命令目标");

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var thread = Environment.CurrentManagedThreadId;
        Check(RecycleBin.EmptyAsync((_, _, _) => throw new InvalidOperationException("空回收站不应发出删除请求"),
            () => true).GetAwaiter().GetResult() == EmptyRecycleBinResult.Completed, "回收站已空不应误报失败");
        var queries = 0;
        var commands = 0;
        Check(RecycleBin.EmptyAsync((_, _, _) => { commands++; return unchecked((int)0x8000FFFF); },
            () => ++queries == 2).GetAwaiter().GetResult() == EmptyRecycleBinResult.Completed && commands == 1,
            "首次查询后变空时应只复核状态，不得重复执行清空命令");
        Check(RecycleBin.EmptyAsync((_, _, _) => unchecked((int)0x8000FFFF),
            () => false).GetAwaiter().GetResult() == EmptyRecycleBinResult.Failed,
            "无法确认已空时不得忽略 Windows 的错误");
        var first = RecycleBin.EmptyAsync((owner, root, flags) =>
        {
            Check(owner == 0 && root is null && flags == 0, "须保留 Windows 确认与进度界面，且不跨线程依赖 Dock 句柄");
            Check(Environment.CurrentManagedThreadId != thread && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
                "Shell 操作须在后台 STA 执行");
            entered.Set();
            Check(release.Wait(TimeSpan.FromSeconds(5)), "测试操作等待超时");
            return 0;
        });
        try
        {
            Check(entered.Wait(TimeSpan.FromSeconds(5)), "后台操作应开始");
            Check(RecycleBin.EmptyAsync((_, _, _) => throw new InvalidOperationException("不得二次调用"))
                .GetAwaiter().GetResult() == EmptyRecycleBinResult.AlreadyRunning, "所有 Dock 实例应共用防重复调用状态");
        }
        finally { release.Set(); }
        Check(first.GetAwaiter().GetResult() == EmptyRecycleBinResult.Completed, "已确认完成应返回成功");
        foreach (var code in new[] { unchecked((int)0x800704C7), unchecked((int)0x80004004), unchecked((int)0x80270000) })
        {
            Check(RecycleBin.EmptyAsync((_, _, _) => code).GetAwaiter().GetResult() == EmptyRecycleBinResult.Cancelled,
                "Windows 取消应安静返回");
        }
        Check(RecycleBin.EmptyAsync((_, _, _) => -1).GetAwaiter().GetResult() == EmptyRecycleBinResult.Failed,
            "Shell 失败应返回可恢复结果");
        Check(RecycleBin.EmptyAsync((_, _, _) => throw new InvalidOperationException()).GetAwaiter().GetResult() == EmptyRecycleBinResult.Failed,
            "后台失败应释放状态");
        Check(RecycleBin.EmptyAsync((_, _, _) => 0, () => false).GetAwaiter().GetResult() == EmptyRecycleBinResult.Completed,
            "取消和失败之后均能再次请求");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
