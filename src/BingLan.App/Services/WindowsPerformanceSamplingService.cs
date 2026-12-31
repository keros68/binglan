using System.Net.NetworkInformation;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Timer = System.Threading.Timer;

namespace BingLan.App.Services;

// 全应用共享的单一性能采样服务：所有组件只订阅 Sampled 事件，不各自建计时器。
// 采样在 Timer 的线程池回调里完成，宿主负责把快照封送回 UI 线程。
public sealed class WindowsPerformanceSamplingService : IPerformanceSamplingService
{
    private const int MaxConsecutivePdhFailures = 3;
    private const long SubscriberErrorLogThrottleMs = 60_000;

    private readonly object _gate = new();
    private readonly object _pdhGate = new();
    private long _lastSubscriberErrorLogTick = -SubscriberErrorLogThrottleMs;
    private Timer? _timer;
    private PerformanceSamplingMode _mode = PerformanceSamplingMode.Normal;
    private long _sessionGeneration;
    private long _pdhInitializedGeneration;
    private int _captureInFlight;
    private nint _pdhQuery;
    private nint _pdhCpuCounter;
    private int _pdhConsecutiveFailures;
    private bool _hasCpuBaseline;
    private bool _hasNetworkBaseline;
    private ulong _lastIdleTicks;
    private ulong _lastKernelTicks;
    private ulong _lastUserTicks;
    private IReadOnlyDictionary<string, (long Sent, long Received)> _lastAdapterCounters =
        new Dictionary<string, (long Sent, long Received)>();
    private DateTimeOffset _lastNetworkSampleAt;

    // Listing adapters costs ~15 ms on a machine with VPN and virtual adapters, reading
    // their counters well under 1 ms, so the list is kept until the network changes (and
    // at most a minute, in case a change goes unreported).
    private static readonly TimeSpan AdapterListLifetime = TimeSpan.FromMinutes(1);
    private NetworkInterface[] _adapters = [];
    private DateTimeOffset _adaptersListedAt;
    private volatile bool _adaptersStale = true;

    public event Action<PerformanceSnapshot>? Sampled;

    public bool IsRunning { get; private set; }

    public PerformanceSamplingMode Mode => _mode;

    public TimeSpan CurrentInterval => PerformanceSamplingRules.ResolveInterval(_mode);

    public void Start()
    {
        long generation;
        lock (_gate)
        {
            if (IsRunning)
            {
                return;
            }
            generation = Interlocked.Increment(ref _sessionGeneration);
            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
            CaptureSystemTimesBaseline();
            _hasNetworkBaseline = false;
            _timer = new Timer(OnTick, generation, CurrentInterval, CurrentInterval);
            IsRunning = true;
        }

        // Open PDH and enumerate network adapters off the UI thread so a slow counter provider
        // or virtual/VPN adapter list never stalls startup or UI sampling-mode changes.
        _ = Task.Run(() => EnsureNetworkBaselineOnWorker(generation));
        _ = Task.Run(() => EnsurePdhBaselineOnWorker(generation));
    }

    public void SetMode(PerformanceSamplingMode mode)
    {
        lock (_gate)
        {
            if (_mode == mode) return;
            _mode = mode;
            // Restoring a visible consumer should not wait for the old 15-second deadline.
            var due = mode == PerformanceSamplingMode.Normal ? TimeSpan.Zero : CurrentInterval;
            _timer?.Change(due, CurrentInterval);
        }
    }

    public void Stop()
    {
        long stoppedGeneration;
        lock (_gate)
        {
            if (!IsRunning) return;
            stoppedGeneration = Interlocked.Increment(ref _sessionGeneration);
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
            _timer?.Dispose();
            _timer = null;
            _hasCpuBaseline = false;
            _hasNetworkBaseline = false;
            IsRunning = false;
        }

        ReleasePdhAfterStop(stoppedGeneration);
    }

    public void Dispose() => Stop();

    private void OnTick(object? state)
    {
        if (state is not long generation || Volatile.Read(ref _sessionGeneration) != generation)
        {
            return;
        }

        // Collect PDH outside _gate without blocking; if a previous PDH open/collect call is
        // still in flight, publish the GetSystemTimes fallback + memory + network immediately
        // instead of stalling snapshots or accumulating waiting worker threads.
        var pdhPercent = TryCapturePdhCpuPercentOnWorker(generation);

        if (Interlocked.CompareExchange(ref _captureInFlight, 1, 0) != 0)
        {
            return;
        }

        PerformanceSnapshot snapshot;
        try
        {
            lock (_gate)
            {
                if (!IsRunning || Volatile.Read(ref _sessionGeneration) != generation)
                {
                    return;
                }
                try
                {
                    snapshot = Capture(pdhPercent);
                }
                catch (Exception exception) when (exception is NetworkInformationException
                    or InvalidOperationException)
                {
                    // 单次采样失败不终止共享计时器，下一周期继续。
                    return;
                }
            }
        }
        finally
        {
            Volatile.Write(ref _captureInFlight, 0);
        }
        PublishSample(snapshot);
    }

    private void PublishSample(PerformanceSnapshot snapshot)
    {
        var handlers = Sampled;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                handler(snapshot);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                var now = Environment.TickCount64;
                var last = Interlocked.Read(ref _lastSubscriberErrorLogTick);
                if (now - last >= SubscriberErrorLogThrottleMs
                    && Interlocked.CompareExchange(ref _lastSubscriberErrorLogTick, now, last) == last)
                {
                    StartupLog.Write($"性能采样订阅回调异常：{exception.GetType().Name}: {exception.Message}");
                }
            }
        }
    }

    private PerformanceSnapshot Capture(double? pdhPercent)
    {
        var now = DateTimeOffset.Now;
        // Keep the GetSystemTimes baseline moving on every tick so a transient or permanent
        // PDH failure immediately falls back to a clean single-interval delta.
        var fallbackPercent = CaptureSystemTimesCpuPercent();
        var cpu = PerformanceSamplingRules.ResolveCpuPercent(pdhPercent, fallbackPercent);
        var memory = CaptureMemoryPercent();
        var (upload, download) = CaptureNetworkRates(now);
        return new PerformanceSnapshot(cpu, memory, upload, download, now);
    }

    private void EnsurePdhBaselineOnWorker(long generation)
    {
        lock (_pdhGate)
        {
            if (Volatile.Read(ref _sessionGeneration) != generation
                || _pdhInitializedGeneration == generation)
            {
                return;
            }
            TryOpenPdhCpuCounterLocked(generation);
        }
    }

    private void ReleasePdhAfterStop(long stoppedGeneration)
    {
        if (Monitor.TryEnter(_pdhGate))
        {
            try
            {
                if (Volatile.Read(ref _sessionGeneration) == stoppedGeneration)
                {
                    ClosePdhQueryLocked();
                }
            }
            finally
            {
                Monitor.Exit(_pdhGate);
            }
            return;
        }

        // A worker is inside a PDH call; close the stale query off the UI thread once free.
        _ = Task.Run(() =>
        {
            lock (_pdhGate)
            {
                if (Volatile.Read(ref _sessionGeneration) == stoppedGeneration)
                {
                    ClosePdhQueryLocked();
                }
            }
        });
    }

    private void TryOpenPdhCpuCounterLocked(long generation)
    {
        ClosePdhQueryLocked();
        _pdhInitializedGeneration = generation;
        nint query = 0;
        try
        {
            if (PerformanceNativeMethods.PdhOpenQueryW(null, 0, out query) != PerformanceNativeMethods.PdhStatusSuccess
                || query == 0)
            {
                return;
            }

            if (PerformanceNativeMethods.PdhAddEnglishCounterW(
                    query,
                    PerformanceNativeMethods.ProcessorTimeCounterPath,
                    0,
                    out var counter) != PerformanceNativeMethods.PdhStatusSuccess
                || counter == 0)
            {
                _ = PerformanceNativeMethods.PdhCloseQuery(query);
                return;
            }

            // The rate counter needs a baseline before the first timer tick.
            if (PerformanceNativeMethods.PdhCollectQueryData(query) != PerformanceNativeMethods.PdhStatusSuccess)
            {
                _ = PerformanceNativeMethods.PdhCloseQuery(query);
                return;
            }

            if (Volatile.Read(ref _sessionGeneration) != generation)
            {
                _ = PerformanceNativeMethods.PdhCloseQuery(query);
                return;
            }

            _pdhQuery = query;
            _pdhCpuCounter = counter;
            _pdhConsecutiveFailures = 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            if (query != 0)
            {
                _ = PerformanceNativeMethods.PdhCloseQuery(query);
            }
        }
    }

    private void ClosePdhQueryLocked()
    {
        _pdhConsecutiveFailures = 0;
        _pdhCpuCounter = 0;
        if (_pdhQuery != 0)
        {
            var query = _pdhQuery;
            _pdhQuery = 0;
            try
            {
                _ = PerformanceNativeMethods.PdhCloseQuery(query);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
            }
        }
    }

    private double? TryCapturePdhCpuPercentOnWorker(long generation)
    {
        // Keep at most one PDH operation in flight; if PDH init or collection is stalled,
        // return null immediately so the caller publishes the GetSystemTimes fallback.
        if (!Monitor.TryEnter(_pdhGate))
        {
            return null;
        }

        try
        {
            if (Volatile.Read(ref _sessionGeneration) != generation)
            {
                if (_pdhInitializedGeneration == generation)
                {
                    ClosePdhQueryLocked();
                }
                return null;
            }

            if (_pdhInitializedGeneration != generation)
            {
                // Background startup init has not run yet (or a prior stop left a stale handle);
                // establish a fresh baseline now and use GetSystemTimes for this tick.
                TryOpenPdhCpuCounterLocked(generation);
                return null;
            }

            if (_pdhQuery == 0)
            {
                return null;
            }

            try
            {
                if (PerformanceNativeMethods.PdhCollectQueryData(_pdhQuery) == PerformanceNativeMethods.PdhStatusSuccess
                    && PerformanceNativeMethods.PdhGetFormattedCounterValue(
                        _pdhCpuCounter,
                        // Preserve out-of-range values so the sampler can use the system-times fallback.
                        PerformanceNativeMethods.PdhFmtDouble | PerformanceNativeMethods.PdhFmtNoCap100,
                        out _,
                        out var formatted) == PerformanceNativeMethods.PdhStatusSuccess
                    && formatted.CStatus is PerformanceNativeMethods.PdhCStatusValidData or PerformanceNativeMethods.PdhCStatusNewData
                    && formatted.DoubleValue is >= 0d and <= 100d)
                {
                    _pdhConsecutiveFailures = 0;
                    if (Volatile.Read(ref _sessionGeneration) != generation)
                    {
                        ClosePdhQueryLocked();
                        return null;
                    }
                    return formatted.DoubleValue;
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                ClosePdhQueryLocked();
                return null;
            }

            if (Volatile.Read(ref _sessionGeneration) != generation)
            {
                ClosePdhQueryLocked();
                return null;
            }

            _pdhConsecutiveFailures++;
            if (_pdhConsecutiveFailures >= MaxConsecutivePdhFailures)
            {
                ClosePdhQueryLocked();
            }
            return null;
        }
        finally
        {
            Monitor.Exit(_pdhGate);
        }
    }

    private void CaptureSystemTimesBaseline()
    {
        if (PerformanceNativeMethods.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            _lastIdleTicks = idle.ToUInt64();
            _lastKernelTicks = kernel.ToUInt64();
            _lastUserTicks = user.ToUInt64();
            _hasCpuBaseline = true;
        }
        else
        {
            _hasCpuBaseline = false;
        }
    }

    private double CaptureSystemTimesCpuPercent()
    {
        if (!PerformanceNativeMethods.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return 0d;
        }

        var idleTicks = idle.ToUInt64();
        var kernelTicks = kernel.ToUInt64();
        var userTicks = user.ToUInt64();
        if (!_hasCpuBaseline)
        {
            _lastIdleTicks = idleTicks;
            _lastKernelTicks = kernelTicks;
            _lastUserTicks = userTicks;
            _hasCpuBaseline = true;
            return 0d;
        }

        var percent = PerformanceSamplingRules.ComputeCpuPercentFromSystemTimes(
            _lastIdleTicks,
            _lastKernelTicks,
            _lastUserTicks,
            idleTicks,
            kernelTicks,
            userTicks);
        _lastIdleTicks = idleTicks;
        _lastKernelTicks = kernelTicks;
        _lastUserTicks = userTicks;
        return percent;
    }

    private static double CaptureMemoryPercent()
    {
        var status = PerformanceNativeMethods.MemoryStatusEx.Create();
        if (!PerformanceNativeMethods.GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
        {
            return 0d;
        }
        return PerformanceSamplingRules.ClampPercent(status.MemoryLoad);
    }

    private void EnsureNetworkBaselineOnWorker(long generation)
    {
        if (Volatile.Read(ref _sessionGeneration) != generation)
        {
            return;
        }

        try
        {
            lock (_gate)
            {
                if (!IsRunning || _hasNetworkBaseline || Volatile.Read(ref _sessionGeneration) != generation)
                {
                    return;
                }
                CaptureNetworkBaseline();
            }
        }
        catch (Exception exception) when (exception is NetworkInformationException or InvalidOperationException)
        {
            // 后台基线采集失败时留待下一次采样周期重试，不阻塞启动。
        }
    }

    private void CaptureNetworkBaseline()
    {
        _lastAdapterCounters = ReadAdapterCounters();
        _lastNetworkSampleAt = DateTimeOffset.Now;
        _hasNetworkBaseline = true;
    }

    private (double Upload, double Download) CaptureNetworkRates(DateTimeOffset now)
    {
        if (!_hasNetworkBaseline)
        {
            CaptureNetworkBaseline();
            return (0d, 0d);
        }

        var counters = ReadAdapterCounters();
        var (sent, received) = PerformanceSamplingRules.SumAdapterDeltas(_lastAdapterCounters, counters);
        var elapsed = now - _lastNetworkSampleAt;
        var upload = PerformanceSamplingRules.ComputeThroughputBytesPerSecond(0, sent, elapsed);
        var download = PerformanceSamplingRules.ComputeThroughputBytesPerSecond(0, received, elapsed);
        _lastAdapterCounters = counters;
        _lastNetworkSampleAt = now;
        return (upload, download);
    }

    private void OnNetworkChanged(object? sender, EventArgs e) => _adaptersStale = true;

    private static bool? IsPhysicalAdapter(NetworkInterface adapter)
    {
        try
        {
            var properties = adapter.GetIPProperties();
            // 只启用了 IPv6 的网卡读 IPv4 属性会抛异常，先看支持哪种协议再取接口序号。
            var index = adapter.Supports(NetworkInterfaceComponent.IPv4)
                ? properties.GetIPv4Properties()?.Index ?? 0
                : adapter.Supports(NetworkInterfaceComponent.IPv6)
                    ? properties.GetIPv6Properties()?.Index ?? 0
                    : 0;
            return PerformanceNativeMethods.IsHardwareInterface(index);
        }
        catch (Exception exception) when (exception is NetworkInformationException or InvalidOperationException
            or PlatformNotSupportedException)
        {
            return null;
        }
    }

    // 每块网卡各记上次的累计值，只对前后两次都读到的网卡求差，网卡增减或单次读取失败都不会制造峰值。
    private IReadOnlyDictionary<string, (long Sent, long Received)> ReadAdapterCounters()
    {
        var now = DateTimeOffset.UtcNow;
        if (_adaptersStale || now - _adaptersListedAt >= AdapterListLifetime)
        {
            _adaptersStale = false;
            _adaptersListedAt = now;
            var up = NetworkInterface.GetAllNetworkInterfaces()
                .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up
                    && adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .ToArray();
            _adapters = [.. PerformanceSamplingRules.SelectThroughputAdapters(up, IsPhysicalAdapter)];
        }

        var counters = new Dictionary<string, (long Sent, long Received)>(StringComparer.Ordinal);
        foreach (var adapter in _adapters)
        {
            try
            {
                var statistics = adapter.GetIPStatistics();
                counters[adapter.Id] = (statistics.BytesSent, statistics.BytesReceived);
            }
            catch (NetworkInformationException)
            {
                // 单个适配器读取失败时跳过，不影响其余适配器。
            }
        }
        return counters;
    }
}
