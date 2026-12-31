using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using BingLan.App.Services;
using BingLan.Core.Services;

internal static class PerformanceSamplingServiceTests
{
    internal static void SessionPower()
    {
        using var source = new HwndSource(new HwndSourceParameters("BingLan-Power-Test") { WindowStyle = 0 });
        using var monitor = new DesktopPowerMonitor(source.Handle);
        var hook = typeof(DesktopPowerMonitor).GetMethod("OnMessage", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var display = new Guid("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
        var saving = new Guid("E00958C0-C213-4ACE-AC77-FECCED2EEEA5");
        var payload = Marshal.AllocHGlobal(24);
        try
        {
            // Invoke only our own hook. Never broadcast a power change to the system.
            void Notify(Guid setting, int data, int length = 4, int reason = 0x8013)
            {
                Marshal.StructureToPtr(setting, payload, false);
                Marshal.WriteInt32(payload, 16, length);
                Marshal.WriteInt32(payload, 20, data);
                hook.Invoke(monitor, [source.Handle, 0x0218, (nint)reason, payload, false]);
            }
            Notify(display, 1);
            Notify(saving, 0);
            var changes = 0;
            monitor.Changed += () => changes++;
            Notify(display, 0);
            Notify(display, 0);
            Notify(display, 1, reason: 0x12);
            Notify(display, 1, length: 0);
            Notify(display, 3);
            Notify(saving, 1);
            Notify(saving, 1);
            if (!monitor.DisplayOff || !monitor.EnergySaving || changes != 2)
                throw new InvalidOperationException("无人唤醒、重复通知与异常数据不能解除息屏或重复刷新");
            Notify(display, 2);
            Notify(display, 1);
            Notify(saving, 0);
            monitor.Dispose();
            Notify(display, 0);
            if (monitor.DisplayOff || monitor.EnergySaving || changes != 4)
                throw new InvalidOperationException("变暗的屏幕仍可见，监视器释放后不再处理通知");
        }
        finally { Marshal.FreeHGlobal(payload); }
    }

    internal static void DeadlinesAreStable()
    {
        using var sampler = new WindowsPerformanceSamplingService();
        using var sampled = new ManualResetEventSlim();
        sampler.Sampled += _ => sampled.Set();
        sampler.Start();
        try
        {
            // Calls made faster than the period must not postpone every next sample.
            var deadline = Environment.TickCount64 + 2500;
            while (!sampled.IsSet && Environment.TickCount64 < deadline)
            {
                sampler.SetMode(PerformanceSamplingMode.Normal);
                Thread.Sleep(50);
            }
            if (!sampled.IsSet) throw new InvalidOperationException("重复设置相同模式不得推迟采样截止时间");
            sampler.SetMode(PerformanceSamplingMode.Reduced);
            sampled.Reset();
            sampler.SetMode(PerformanceSamplingMode.Normal);
            if (!sampled.Wait(TimeSpan.FromSeconds(3)))
                throw new InvalidOperationException("恢复正常采样不应等待原低频截止时间");
        }
        finally
        {
            sampler.Stop();
        }
    }
}
