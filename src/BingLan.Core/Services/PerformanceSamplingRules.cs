using BingLan.Core.Models;

namespace BingLan.Core.Services;

public enum PerformanceSamplingMode
{
    Normal,
    Reduced
}

// 集中的单一采样服务契约：所有可视元素共享同一份快照，禁止各自创建计时器。
public interface IPerformanceSamplingService : IDisposable
{
    event Action<PerformanceSnapshot>? Sampled;
    bool IsRunning { get; }
    PerformanceSamplingMode Mode { get; }
    TimeSpan CurrentInterval { get; }
    void Start();
    void SetMode(PerformanceSamplingMode mode);
    void Stop();
}

public static class PerformanceSamplingRules
{
    public static readonly TimeSpan NormalInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan ReducedInterval = TimeSpan.FromSeconds(15);

    public static TimeSpan ResolveInterval(PerformanceSamplingMode mode) =>
        mode == PerformanceSamplingMode.Reduced ? ReducedInterval : NormalInterval;

    // Nobody reads the numbers while a full-screen app is in front or the desktop
    // cards are hidden, so sampling slows down instead of stopping.
    public static PerformanceSamplingMode ResolveMode(bool fullScreenInFront, bool desktopHidden, bool energySaving = false) =>
        fullScreenInFront || desktopHidden || energySaving ? PerformanceSamplingMode.Reduced : PerformanceSamplingMode.Normal;

    public static double ClampPercent(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return 0d;
        }
        return Math.Clamp(value, 0d, 100d);
    }

    // GetSystemTimes 回退计算：kernel 包含 idle；防无符号回绕/倒退及 idle 超过总量。
    public static double ComputeCpuPercentFromSystemTimes(
        ulong previousIdleTicks,
        ulong previousKernelTicks,
        ulong previousUserTicks,
        ulong currentIdleTicks,
        ulong currentKernelTicks,
        ulong currentUserTicks)
    {
        if (currentIdleTicks < previousIdleTicks
            || currentKernelTicks < previousKernelTicks
            || currentUserTicks < previousUserTicks)
        {
            return 0d;
        }

        var idleDelta = currentIdleTicks - previousIdleTicks;
        var kernelDelta = currentKernelTicks - previousKernelTicks;
        var userDelta = currentUserTicks - previousUserTicks;
        var totalDelta = (double)kernelDelta + (double)userDelta;
        if (totalDelta <= 0d || idleDelta >= totalDelta)
        {
            return 0d;
        }

        return ClampPercent((1d - idleDelta / totalDelta) * 100d);
    }

    // % Processor Time 和 GetSystemTimes 都按非空闲时间计算 CPU 占用率。
    public static double ResolveCpuPercent(double? pdhTimePercent, double fallbackSystemTimesPercent) =>
        pdhTimePercent is { } pdh and >= 0d and <= 100d
            ? pdh
            : ClampPercent(fallbackSystemTimesPercent);

    // 计数器回绕、接口重启导致的计数回退或无效时间差都按 0 处理，不产生负速率。
    public static double ComputeThroughputBytesPerSecond(
        long previousBytes,
        long currentBytes,
        TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero || previousBytes < 0 || currentBytes < previousBytes)
        {
            return 0d;
        }
        return (currentBytes - previousBytes) / elapsed.TotalSeconds;
    }

    /// <summary>
    /// Bytes sent and received since the previous sample, summed over adapters read both
    /// times. An adapter that just appeared, came back after a failed read or reset its
    /// counters adds nothing this time, so a change in which adapters count never shows
    /// their earlier traffic as a spike.
    /// </summary>
    public static (long Sent, long Received) SumAdapterDeltas(
        IReadOnlyDictionary<string, (long Sent, long Received)> previous,
        IReadOnlyDictionary<string, (long Sent, long Received)> current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        long sent = 0;
        long received = 0;
        foreach (var (id, now) in current)
        {
            if (previous.TryGetValue(id, out var before)
                && now.Sent >= before.Sent
                && now.Received >= before.Received)
            {
                sent += now.Sent - before.Sent;
                received += now.Received - before.Received;
            }
        }
        return (sent, received);
    }

    public static string FormatPercent(double percent) =>
        $"{Math.Round(ClampPercent(percent)):0}%";

    /// <summary>
    /// The adapters whose traffic makes up the shown upload and download rates. With a proxy
    /// in TUN mode, a VPN or Hyper-V, the same bytes pass a virtual adapter and the physical
    /// one, so only physical adapters count. When none is known to be physical (the check
    /// failed, or the machine only has virtual links), every adapter counts.
    /// </summary>
    public static IReadOnlyList<T> SelectThroughputAdapters<T>(IReadOnlyList<T> adapters, Func<T, bool?> isPhysical)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        ArgumentNullException.ThrowIfNull(isPhysical);
        var physical = adapters.Where(adapter => isPhysical(adapter) == true).ToArray();
        return physical.Length > 0 ? physical : adapters;
    }

    public static string FormatRate(double bytesPerSecond)
    {
        if (double.IsNaN(bytesPerSecond) || bytesPerSecond < 0d)
        {
            bytesPerSecond = 0d;
        }

        const double kilo = 1024d;
        const double mega = kilo * 1024d;
        const double giga = mega * 1024d;
        return bytesPerSecond switch
        {
            < kilo => $"{bytesPerSecond:0} B/s",
            < mega => $"{bytesPerSecond / kilo:0.#} KB/s",
            < giga => $"{bytesPerSecond / mega:0.#} MB/s",
            _ => $"{bytesPerSecond / giga:0.#} GB/s"
        };
    }
}
