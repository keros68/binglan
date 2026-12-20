using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using BingLan.App.Interop;
using BingLan.App.Services;

internal static class ShortcutDefaultActionTests
{
    internal static void Run()
    {
        var select = ShellLauncher.CreateSelectInExplorerRequest(@"D:\Program Files (x86)\办公,工具\ksolaunch.exe");
        Assert(select.FileName == "explorer.exe" && select.ArgumentList.Count == 0
            && select.Arguments == "/select,\"D:\\Program Files (x86)\\办公,工具\\ksolaunch.exe\"",
            "打开文件位置应只给路径加引号，保留空格、中文和逗号");
        Assert(ShellLauncher.CreateSelectInExplorerRequest(@"D:\Office Tools\").Arguments == "/select,\"D:\\Office Tools\""
            && ShellLauncher.CreateSelectInExplorerRequest(@"D:\Office Tools\\").Arguments == "/select,\"D:\\Office Tools\""
            && ShellLauncher.CreateSelectInExplorerRequest(@"D:\").Arguments == @"/select,D:\",
            "定位文件夹时应处理末尾分隔符，并保留驱动器根目录");

        var path = Path.Combine(Path.GetTempPath(), "Public Desktop", "QQ.lnk");
        var start = new ProcessStartInfo(path) { UseShellExecute = true };
        Assert(ShellLauncher.CanRetryShortcutDefaultAction(start, 1155),
            "收纳盒与总览卡的默认快捷方式请求应可兼容");
        start.Arguments = "--profile user";
        Assert(!ShellLauncher.CanRetryShortcutDefaultAction(start, 1155), "不能遗漏字符串参数");
        start.Arguments = string.Empty;
        start.ArgumentList.Add("--profile");
        Assert(!ShellLauncher.CanRetryShortcutDefaultAction(start, 1155), "不能遗漏 ArgumentList 参数");
        start.ArgumentList.Clear();
        start.Verb = "runas";
        Assert(!ShellLauncher.CanRetryShortcutDefaultAction(start, 1155), "管理员运行不能变成默认操作");
        start.Verb = string.Empty;
        start.UserName = "different-user";
        Assert(!ShellLauncher.CanRetryShortcutDefaultAction(start, 1155), "不能更改指定账号");
        start.UserName = string.Empty;
        start.ErrorDialog = true;
        Assert(!ShellLauncher.CanRetryShortcutDefaultAction(start, 1155), "不能替代指定的系统错误交互");
        start.ErrorDialog = false;
        Assert(!ShellLauncher.CanRetryShortcutDefaultAction(start, 1223), "取消授权不能触发第二次启动");

        var info = ShortcutDefaultAction.CreateRequest(path, string.Empty, ProcessWindowStyle.Normal);
        Assert(Marshal.SizeOf<ShortcutDefaultAction.ShellExecuteInfo>() == (Environment.Is64BitProcess ? 112 : 60),
            "系统启动请求结构大小必须符合 Windows ABI");
        Assert(info.Size == Marshal.SizeOf<ShortcutDefaultAction.ShellExecuteInfo>()
            && info.Mask == 0x0000050C && info.File == path && info.Verb is null && info.Parameters is null
            && info.IdList == 0 && info.Directory is null && info.Process == 0 && info.Window == 0 && info.Show == 1,
            "应以原快捷方式执行系统默认操作，不解析实体目标、不填参数、不申请进程句柄");
        var directory = Path.Combine(Path.GetTempPath(), "Original Working Directory");
        info = ShortcutDefaultAction.CreateRequest(path, directory, ProcessWindowStyle.Minimized);
        Assert(info.Directory == directory && info.Show == 2, "调用者的工作目录和窗口状态应保留");
        Assert(ShortcutDefaultAction.CreateRequest(path, directory, ProcessWindowStyle.Maximized).Show == 3
            && ShortcutDefaultAction.CreateRequest(path, directory, ProcessWindowStyle.Hidden).Show == 0,
            "所有窗口显示方式应按 Windows 约定传递");
        Assert(!ShellLauncher.DescribeFailure(new Win32Exception(1155)).Contains("process", StringComparison.OrdinalIgnoreCase)
            && ShellLauncher.DescribeFailure(new Win32Exception(1223)) == "已取消打开",
            "常见打开失败应使用简短中文提示");
        Assert(!ShellLauncher.DescribeFailure(new Win32Exception(1155)).Contains("重试", StringComparison.Ordinal)
            && ShellLauncher.DescribeFailure(new Win32Exception(0)) == "Windows 未能完成打开操作",
            "关联错误不得指导普通文件重试快捷方式，失败不能显示操作成功");

        Assert(ShellLauncher.OpenFailureMessage(new Win32Exception(1223)) == "已取消打开"
            && ShellLauncher.OpenFailureMessage(new ShortcutDefaultAction.PendingException("等待中")) == "等待中"
            && ShellLauncher.OpenFailureMessage(new Win32Exception(1155), "示例").Contains("示例", StringComparison.Ordinal),
            "等待和取消不能误报失败，打开失败要能区分具体项目");
        TestRetryChain(path);
        TestConcurrentLimit(path);
        TestWorkerFailures(path);
    }

    private static void TestRetryChain(string path)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = true };
        var primaryCalls = 0;
        var retryCalls = 0;
        void FailedPrimary(ProcessStartInfo request)
        {
            Interlocked.Increment(ref primaryCalls);
            Assert(ReferenceEquals(start, request), "初次启动应保留原请求");
            throw new Win32Exception(1155);
        }
        Task<Exception?> Retry(ProcessStartInfo request)
        {
            Interlocked.Increment(ref retryCalls);
            Assert(ReferenceEquals(start, request) && request.FileName == path && request.Verb.Length == 0,
                "兼容操作应收到原快捷方式与默认操作");
            return Task.FromResult<Exception?>(null);
        }
        var failure = ShellLauncher.StartAsync(start, FailedPrimary, Retry, _ => true,
            _ => throw new InvalidOperationException("diagnostic unavailable")).GetAwaiter().GetResult();
        Assert(failure is null && primaryCalls == 1 && retryCalls == 1,
            "首次 1155 只重试一次，诊断异常不能改变已完成的启动结果");

        foreach (var error in new[] { 1223, 5, 2 })
        {
            var original = new Win32Exception(error);
            failure = ShellLauncher.StartAsync(start, _ => throw original, Retry, _ => true, _ => { })
                .GetAwaiter().GetResult();
            Assert(ReferenceEquals(failure, original) && retryCalls == 1,
                "取消授权、权限拒绝和目标丢失应保留初次失败，不得再启动");
        }
        failure = ShellLauncher.StartAsync(start, FailedPrimary, Retry, _ => false, _ => { })
            .GetAwaiter().GetResult();
        Assert(failure is Win32Exception { NativeErrorCode: 1155 } && retryCalls == 1,
            "原快捷方式丢失时不得继续重试");
        var repeatedLaunches = 0;
        for (var i = 0; i < 2; i++)
        {
            failure = ShellLauncher.StartAsync(start, _ => Interlocked.Increment(ref repeatedLaunches), Retry,
                _ => true, _ => { }).GetAwaiter().GetResult();
            Assert(failure is null, "正常启动不应受到兼容处理限制");
        }
        Assert(repeatedLaunches == 2 && retryCalls == 1, "同一项目的正常主动多开应保留");

        var workerFailure = new InvalidOperationException("worker unavailable");
        failure = ShellLauncher.StartAsync(start, FailedPrimary, _ => throw workerFailure, _ => true, _ => { })
            .GetAwaiter().GetResult();
        Assert(ReferenceEquals(failure, workerFailure), "兼容调用异常应作为失败结果返回");
        failure = ShellLauncher.StartAsync(start, FailedPrimary, _ => Task.FromException<Exception?>(workerFailure),
            _ => true, _ => { }).GetAwaiter().GetResult();
        Assert(ReferenceEquals(failure, workerFailure), "异步兼容异常不能离开调用任务");
    }

    private static void TestConcurrentLimit(string path)
    {
        using var started = new CountdownEvent(2);
        using var firstStarted = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var calls = 0;
        Exception? WaitForRelease(ShortcutDefaultAction.ShellExecuteInfo info)
        {
            Interlocked.Increment(ref calls);
            Assert(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA && Thread.CurrentThread.IsBackground,
                "兼容调用必须位于后台 STA");
            firstStarted.Set();
            started.Signal();
            if (!release.Wait(TimeSpan.FromSeconds(5))) return new TimeoutException("test release timed out");
            return null;
        }
        var first = ShortcutDefaultAction.OpenAsync(path, string.Empty, ProcessWindowStyle.Normal,
            WaitForRelease, thread => thread.Start());
        Task<Exception?>? second = null;
        try
        {
            Assert(firstStarted.Wait(TimeSpan.FromSeconds(3)), "第一个后台操作应开始");
            var duplicate = ShortcutDefaultAction.OpenAsync(path.ToUpperInvariant(), string.Empty,
                ProcessWindowStyle.Normal, WaitForRelease, thread => thread.Start());
            Assert(duplicate.IsCompletedSuccessfully && duplicate.Result is InvalidOperationException && calls == 1,
                "同一路径重复点击不能创建另一个 STA");
            second = ShortcutDefaultAction.OpenAsync(Path.ChangeExtension(path, ".second.lnk"), string.Empty,
                ProcessWindowStyle.Normal, WaitForRelease, thread => thread.Start());
            Assert(started.Wait(TimeSpan.FromSeconds(3)), "两个不同路径的后台操作应开始");
            var third = ShortcutDefaultAction.OpenAsync(Path.ChangeExtension(path, ".third.lnk"), string.Empty,
                ProcessWindowStyle.Normal, WaitForRelease, thread => thread.Start());
            Assert(third.IsCompletedSuccessfully && third.Result is InvalidOperationException && calls == 2,
                "超限请求应立即返回，不创建额外 STA 或排队");
        }
        finally
        {
            release.Set();
            Task pending = second is null ? first : Task.WhenAll(first, second);
            Assert(pending.Wait(TimeSpan.FromSeconds(3)), "测试后台操作应正常结束");
        }
        Assert(first.Result is null && second is not null && second.Result is null,
            "现有操作不应受到被拒绝请求影响");
        var next = ShortcutDefaultAction.OpenAsync(path, string.Empty, ProcessWindowStyle.Normal,
            _ => null, thread => thread.Start());
        Assert(next.Wait(TimeSpan.FromSeconds(3)) && next.Result is null, "完成后同一路径应可再次主动打开");
    }

    private static void TestWorkerFailures(string path)
    {
        var expected = new InvalidOperationException("thread unavailable");
        var result = ShortcutDefaultAction.OpenAsync(path, string.Empty, ProcessWindowStyle.Normal,
            _ => null, _ => throw expected).GetAwaiter().GetResult();
        Assert(ReferenceEquals(result, expected), "线程创建或启动失败应作为结果返回并释放名额");
        var failed = ShortcutDefaultAction.OpenAsync(path, string.Empty, ProcessWindowStyle.Normal,
            _ => throw expected, thread => thread.Start());
        Assert(failed.Wait(TimeSpan.FromSeconds(3)) && ReferenceEquals(failed.Result, expected),
            "后台执行异常应返回结果，不能形成未处理线程异常");
        var recovered = ShortcutDefaultAction.OpenAsync(path, string.Empty, ProcessWindowStyle.Normal,
            _ => null, thread => thread.Start());
        Assert(recovered.Wait(TimeSpan.FromSeconds(3)) && recovered.Result is null,
            "执行异常后同一路径应可重新打开");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
