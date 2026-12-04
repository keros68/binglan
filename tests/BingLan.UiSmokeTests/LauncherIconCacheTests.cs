using System.Windows.Media;
using System.Windows.Media.Imaging;
using BingLan.App.Services;

internal static class LauncherIconCacheTests
{
    internal static void Run()
    {
        var oldIcon = CreateIcon(30);
        var newIcon = CreateIcon(220);
        try
        {
            TestAsyncRefresh(oldIcon, newIcon, oldCompletesFirst: true);
            TestAsyncRefresh(oldIcon, newIcon, oldCompletesFirst: false);
            TestSyncRefresh(oldIcon, newIcon, oldCompletesFirst: true);
            TestSyncRefresh(oldIcon, newIcon, oldCompletesFirst: false);
            TestRepeatedRefresh(oldIcon, newIcon);
            TestClearKeepsOutstandingCaller(oldIcon, newIcon);
            TestFailedLoadCanRetry(newIcon);
        }
        finally
        {
            LauncherIconCache.Clear();
        }
    }

    private static void TestAsyncRefresh(ImageSource oldIcon, ImageSource newIcon, bool oldCompletesFirst)
    {
        LauncherIconCache.Clear();
        const string key = "refresh-async";
        var oldGate = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var freshGate = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var unrelatedGate = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldLoad = LauncherIconCache.GetOrLoadAsync(key, () => oldGate.Task);
        var unrelatedLoad = LauncherIconCache.GetOrLoadAsync("unrelated", () => unrelatedGate.Task);
        LauncherIconCache.Remove(key);
        var freshLoad = LauncherIconCache.GetOrLoadAsync(key, () => freshGate.Task);
        Check(!ReferenceEquals(oldLoad, freshLoad), "刷新应启动新的图标提取");
        if (oldCompletesFirst)
        {
            oldGate.SetResult(oldIcon);
            Check(ReferenceEquals(Await(oldLoad), oldIcon), "旧调用方仍应收到自己的结果");
            Check(!LauncherIconCache.TryGet(key, out _), "旧任务先完成不得回填缓存");
        }
        freshGate.SetResult(newIcon);
        Check(ReferenceEquals(Await(freshLoad), newIcon), "刷新调用应返回新图标");
        if (!oldCompletesFirst)
        {
            oldGate.SetResult(oldIcon);
            Check(ReferenceEquals(Await(oldLoad), newIcon), "旧任务晚到时应沿用已缓存的新图标");
        }
        Check(LauncherIconCache.TryGet(key, out var cached) && ReferenceEquals(cached, newIcon),
            "两种完成顺序下缓存均应保留新图标");
        unrelatedGate.SetResult(oldIcon);
        Check(ReferenceEquals(Await(unrelatedLoad), oldIcon)
            && LauncherIconCache.TryGet("unrelated", out _), "刷新单项应保留其他正在提取的图标");
    }

    private static void TestSyncRefresh(ImageSource oldIcon, ImageSource newIcon, bool oldCompletesFirst)
    {
        LauncherIconCache.Clear();
        using var started = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var oldLoad = Task.Run(() => LauncherIconCache.GetOrLoadSync("refresh-mixed", () =>
        {
            started.Set();
            Check(finish.Wait(TimeSpan.FromSeconds(5)), "同步图标提取未能完成");
            return oldIcon;
        }));
        try
        {
            Check(started.Wait(TimeSpan.FromSeconds(5)), "同步图标提取未启动");
            LauncherIconCache.Remove("refresh-mixed");
            if (oldCompletesFirst)
            {
                finish.Set();
                Check(ReferenceEquals(Await(oldLoad), oldIcon), "同步旧调用方仍应收到自己的结果");
                Check(!LauncherIconCache.TryGet("refresh-mixed", out _), "旧同步任务先完成不得回填缓存");
            }
            var fresh = LauncherIconCache.GetOrLoadAsync("refresh-mixed", () => Task.FromResult<ImageSource?>(newIcon));
            Check(ReferenceEquals(Await(fresh), newIcon), "异步刷新应返回新图标");
        }
        finally
        {
            finish.Set();
        }
        if (!oldCompletesFirst)
        {
            Check(ReferenceEquals(Await(oldLoad), newIcon), "迟到的同步提取应沿用新图标");
        }
        Check(LauncherIconCache.TryGet("refresh-mixed", out var cached) && ReferenceEquals(cached, newIcon),
            "同步和异步混合提取应保留新缓存");
    }

    private static void TestRepeatedRefresh(ImageSource oldIcon, ImageSource newIcon)
    {
        LauncherIconCache.Clear();
        var gates = Enumerable.Range(0, 3).Select(_ =>
            new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var loads = gates.Select(gate =>
        {
            LauncherIconCache.Remove("refresh-repeated");
            return LauncherIconCache.GetOrLoadAsync("refresh-repeated", () => gate.Task);
        }).ToArray();
        gates[2].SetResult(newIcon);
        Check(ReferenceEquals(Await(loads[2]), newIcon), "最后一次刷新应使用最新结果");
        for (var index = 1; index >= 0; index--)
        {
            gates[index].SetResult(oldIcon);
            Check(ReferenceEquals(Await(loads[index]), newIcon), "重复刷新后的过期任务应沿用新图标");
        }
    }

    private static void TestClearKeepsOutstandingCaller(ImageSource oldIcon, ImageSource newIcon)
    {
        LauncherIconCache.Clear();
        const string key = "clear-active";
        var gate = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var freshGate = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var outstanding = LauncherIconCache.GetOrLoadAsync(key, () => gate.Task);
        LauncherIconCache.Clear();
        var fresh = LauncherIconCache.GetOrLoadAsync(key, () => freshGate.Task);
        Check(!ReferenceEquals(fresh, outstanding), "全局清理后，同键的新请求应开启新的提取");
        gate.SetResult(oldIcon);
        Check(ReferenceEquals(Await(outstanding), oldIcon) && !LauncherIconCache.TryGet(key, out _),
            "全局清理不得中断旧调用方，也不得让旧加载回填缓存");
        freshGate.SetResult(newIcon);
        Check(ReferenceEquals(Await(fresh), newIcon),
            "全局清理后应正常装入新图标");
    }

    private static void TestFailedLoadCanRetry(ImageSource newIcon)
    {
        LauncherIconCache.Clear();
        const string key = "retry-failed";
        var failure = LauncherIconCache.GetOrLoadAsync(key,
            () => Task.FromException<ImageSource?>(new InvalidOperationException("Icon load failed")));
        Check(Await(failure) is null && !LauncherIconCache.TryGet(key, out _), "失败的图标提取不得占用缓存");
        var retry = LauncherIconCache.GetOrLoadAsync(key, () => Task.FromResult<ImageSource?>(newIcon));
        Check(ReferenceEquals(Await(retry), newIcon), "失败的图标提取应释放任务，允许重试");
    }

    private static ImageSource? Await(Task<ImageSource?> task) =>
        task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

    private static BitmapSource CreateIcon(byte shade)
    {
        var icon = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { shade, shade, shade, 255 }, 4);
        icon.Freeze();
        return icon;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
