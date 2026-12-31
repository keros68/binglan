using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Taskbar;
using BingLan.Core.Services;
using Microsoft.Win32;

namespace BingLan.App.Services;

/// <summary>Paths that react to other programs or to the window system, counted for stall reports.</summary>
internal enum UiActivity
{
    WindowEvent,
    StateEvent,
    DockRefresh,
    ForegroundCheck,
    AppBarNotice,
    AppBarSetPosition,
    GlassSync,
    GlassMove,
    TaskbarEvent,
    DesktopEvent,
    AppBarNotifyExplorer
}

/// <summary>
/// Local record of UI thread stalls in <c>stall.log</c>. A watchdog thread probes the
/// UI thread; when a probe waits more than two seconds it writes what the thread was
/// running, the process CPU use, the foreground program (process and window class, no
/// titles) and how often the counted paths ran. Bursts of those paths are written even
/// without a stall. Nothing leaves this machine.
/// </summary>
internal static class UiDiagnostics
{
    internal const string WatchThreadName = "冰蓝界面卡顿监测";
    private const long StallThresholdMs = 2000;
    private const int ProbeIntervalMs = 500;
    private const int SuspendedProbeIntervalMs = 2000;
    private const long SleepJumpThresholdMs = 3000;
    private const long SpanThresholdMs = 150;
    private const long WindowMs = 10_000;
    private const long FloodPerWindow = 3000;
    private const long FloodLogIntervalMs = 60_000;
    private const long MaximumBytes = 256 * 1024;
    private static readonly string[] Names =
    [
        "窗口事件", "窗口状态事件", "Dock 刷新", "前台判定", "AppBar 位置通知", "AppBar 提交位置",
        "玻璃同步", "玻璃窗口移动", "任务栏事件", "桌面事件", "Dock 通知资源管理器"
    ];

    private static readonly long[] Counts = new long[Names.Length];
    private static readonly long[] WindowStart = new long[Names.Length];
    private static readonly Stack<(DispatcherOperation Operation, long Started)> Running = new();
    private static readonly Stack<(string Name, long Started)> ActiveSpans = new();
    private static DispatcherOperation? _current;
    private static long _currentStarted;
    private static string? _activeSpanName;
    private static long _activeSpanStarted;
    private static int _uiThreadId;
    private static int _lastActivity = -1;
    private static long _answeredAt;
    private static string? _path;
    private static Thread? _thread;
    private static bool _hooksAttached;
    private static int _powerEventsAttached;
    private static int _powerResetPending;
    private static readonly object ProbeGate = new();
    private static volatile bool _displaySuspended;
    private static volatile bool _stopping;
    private static readonly Action RecordProbeAnswer = () => Volatile.Write(ref _answeredAt, NowMilliseconds());

    internal static string? LogPath => _path;

    internal static void Hit(UiActivity activity)
    {
        Interlocked.Increment(ref Counts[(int)activity]);
        Volatile.Write(ref _lastActivity, (int)activity);
    }

    /// <summary>
    /// A slow-span timer for named stretches of UI-thread work. The stall watchdog can
    /// only name the dispatcher operation it caught, not the code inside it, so
    /// suspicious spans (dock row rebuild, window enumeration, glass sync) time
    /// themselves and anything past the threshold lands in the same stall.log.
    /// </summary>
    internal static void RecordSpan(string name, double elapsedMs)
    {
        if (elapsedMs >= SpanThresholdMs)
        {
            Write($"慢段 {name} {elapsedMs:0} 毫秒");
        }
    }

    internal readonly struct Span : IDisposable
    {
        private readonly long _startedAt;
        private readonly string _name;
        private readonly bool _trackedOnUiThread;

        internal Span(string name)
        {
            _startedAt = NowMilliseconds();
            _name = name;
            _trackedOnUiThread = TryPushSpan(name, _startedAt);
        }

        public void Dispose()
        {
            if (_trackedOnUiThread)
            {
                PopSpan(_name);
            }
            RecordSpan(_name, Math.Max(0, NowMilliseconds() - _startedAt));
        }
    }

    internal static Span Measure(string name) => new(name);

    internal static bool ShouldTrackOperations(string? envValue, bool isPreviewBuild) =>
        envValue switch
        {
            "1" => true,
            "0" => false,
            _ => isPreviewBuild
        };

    /// <summary>Starts the watchdog once; a later call only moves the log to that directory.</summary>
    internal static void Start(Dispatcher dispatcher, string dataDirectory, bool trackOperations = true)
    {
        _path = Path.Combine(dataDirectory, "stall.log");
        Volatile.Write(ref _uiThreadId, dispatcher.Thread.ManagedThreadId);
        if (trackOperations && !_hooksAttached)
        {
            _hooksAttached = true;
            dispatcher.Hooks.OperationStarted += (_, e) => Push(e.Operation);
            dispatcher.Hooks.OperationCompleted += (_, e) => Pop(e.Operation);
            dispatcher.Hooks.OperationAborted += (_, e) => Pop(e.Operation);
        }
        if (_thread is not null)
        {
            return;
        }

        // Subscribe to SystemEvents on the WPF UI thread BEFORE starting the MTA watchdog
        // thread so SystemEvents never initializes its hidden broadcast window on a
        // message-loop-less background thread.
        AttachPowerModeEvents(dispatcher);

        _thread = new Thread(() => Watch(dispatcher))
        {
            IsBackground = true,
            Name = WatchThreadName
        };
        _thread.Start();
    }

    // Keep a low-rate probe even when locked. A stalled UI cannot deliver the wake event.
    internal static void SetDisplaySuspended(bool suspended)
    {
        lock (ProbeGate)
        {
            if (_displaySuspended == suspended) return;
            _displaySuspended = suspended;
            if (!suspended) Monitor.Pulse(ProbeGate);
        }
    }

    internal static void Stop()
    {
        lock (ProbeGate)
        {
            _stopping = true;
            Monitor.Pulse(ProbeGate);
        }
        DetachPowerModeEvents();
    }

    private static void AttachPowerModeEvents(Dispatcher dispatcher)
    {
        if (Interlocked.CompareExchange(ref _powerEventsAttached, 1, 0) != 0)
        {
            return;
        }

        void Subscribe()
        {
            if (Volatile.Read(ref _powerEventsAttached) == 0 || dispatcher.HasShutdownStarted)
            {
                return;
            }
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            dispatcher.ShutdownStarted += OnDispatcherShutdownStarted;
        }

        if (dispatcher.CheckAccess())
        {
            Subscribe();
        }
        else
        {
            dispatcher.BeginInvoke(Subscribe);
        }
    }

    private static void OnDispatcherShutdownStarted(object? sender, EventArgs e) => DetachPowerModeEvents();

    private static void DetachPowerModeEvents()
    {
        if (Interlocked.Exchange(ref _powerEventsAttached, 0) != 0)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }
    }

    // Hooks run on the UI thread; nested pumps (dialogs, menus) start operations inside
    // others, so the innermost running one is published for the watchdog.
    private static void Push(DispatcherOperation operation)
    {
        Running.Push((operation, NowMilliseconds()));
        Publish();
    }

    private static void Pop(DispatcherOperation operation)
    {
        while (Running.Count > 0 && !ReferenceEquals(Running.Pop().Operation, operation))
        {
        }
        Publish();
    }

    private static void Publish()
    {
        if (Running.TryPeek(out var top))
        {
            Volatile.Write(ref _currentStarted, top.Started);
            Volatile.Write(ref _current, top.Operation);
        }
        else
        {
            Volatile.Write(ref _current, null);
        }
    }

    private static bool TryPushSpan(string name, long startedAt)
    {
        var uiThreadId = Volatile.Read(ref _uiThreadId);
        if (uiThreadId == 0 || Environment.CurrentManagedThreadId != uiThreadId)
        {
            return false;
        }
        ActiveSpans.Push((name, startedAt));
        PublishActiveSpan();
        return true;
    }

    private static void PopSpan(string name)
    {
        while (ActiveSpans.Count > 0 && !ReferenceEquals(ActiveSpans.Pop().Name, name))
        {
        }
        PublishActiveSpan();
    }

    private static void PublishActiveSpan()
    {
        if (ActiveSpans.TryPeek(out var top))
        {
            Volatile.Write(ref _activeSpanStarted, top.Started);
            Volatile.Write(ref _activeSpanName, top.Name);
        }
        else
        {
            Volatile.Write(ref _activeSpanName, null);
        }
    }

    private static void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is PowerModes.Suspend or PowerModes.Resume)
        {
            Volatile.Write(ref _powerResetPending, 1);
        }
    }

    private static void Watch(Dispatcher dispatcher)
    {
        var detector = new UiStallDetector(StallThresholdMs);
        long sentAt = 0;
        var windowBegan = NowMilliseconds();
        var lastLoopTick = windowBegan;
        long lastFloodLog = -FloodLogIntervalMs;
        using var watchProcess = Process.GetCurrentProcess();
        var cpuAt = windowBegan;
        var cpuTime = ReadCpuTime(watchProcess);
        Write($"监测启动：冰蓝 {StartupLog.BuildVersion}，Windows {Environment.OSVersion.Version}（{(_hooksAttached ? "调度追踪已开启" : "调度追踪未开启")}）");

        while (!_stopping && !dispatcher.HasShutdownStarted)
        {
            if (_displaySuspended)
            {
                lock (ProbeGate)
                {
                    if (_displaySuspended && !_stopping) Monitor.Wait(ProbeGate, SuspendedProbeIntervalMs);
                }
            }
            else
            {
                Thread.Sleep(ProbeIntervalMs);
            }
            if (_stopping || dispatcher.HasShutdownStarted) return;
            var now = NowMilliseconds();
            var powerReset = Interlocked.Exchange(ref _powerResetPending, 0) != 0;
            if (powerReset || detector.HandleClockJump(lastLoopTick, now, SleepJumpThresholdMs))
            {
                detector.Reset();
                for (var i = 0; i < Names.Length; i++)
                {
                    WindowStart[i] = Interlocked.Read(ref Counts[i]);
                }
                windowBegan = now;
                cpuAt = now;
                cpuTime = ReadCpuTime(watchProcess);
                lastLoopTick = now;
                continue;
            }
            lastLoopTick = now;

            if (Volatile.Read(ref _answeredAt) >= sentAt && !detector.CanSend
                && detector.Answered(now) is { } ended)
            {
                Write($"界面恢复响应，卡住约 {ended.ElapsedMilliseconds / 1000.0:0.0} 秒。{Counters(now - windowBegan)}");
            }

            if (detector.CanSend)
            {
                sentAt = now;
                detector.Sent(now);
                dispatcher.BeginInvoke(DispatcherPriority.Send, RecordProbeAnswer);
            }
            else if (detector.Check(now) is { } started)
            {
                var cpu = ReadCpuTime(watchProcess);
                var cpuShare = (cpu - cpuTime).TotalMilliseconds / Math.Max(1, now - cpuAt) / Environment.ProcessorCount;
                Write($"界面卡住 {started.ElapsedMilliseconds / 1000.0:0.0} 秒：{Describe()}；"
                    + $"进程 CPU {cpuShare:P0}（占全部核心）；前台 {Foreground()}；{Counters(now - windowBegan)}；"
                    + $"任务栏探测{(TaskbarAdapter.IsTaskbarResponsive() ? "有响应" : "未确认响应")}");
            }

            if (now - windowBegan >= WindowMs)
            {
                var flood = Enumerable.Range(0, Names.Length)
                    .Any(i => Interlocked.Read(ref Counts[i]) - WindowStart[i] >= FloodPerWindow);
                if (flood && now - lastFloodLog >= FloodLogIntervalMs)
                {
                    lastFloodLog = now;
                    Write($"事件密集：前台 {Foreground()}；{Counters(now - windowBegan)}");
                }
                for (var i = 0; i < Names.Length; i++)
                {
                    WindowStart[i] = Interlocked.Read(ref Counts[i]);
                }
                windowBegan = now;
                cpuAt = now;
                cpuTime = ReadCpuTime(watchProcess);
            }
        }
    }

    private static string Describe() =>
        FormatDescription(
            Volatile.Read(ref _current),
            _hooksAttached,
            Volatile.Read(ref _lastActivity),
            Volatile.Read(ref _currentStarted),
            NowMilliseconds(),
            Volatile.Read(ref _activeSpanName),
            Volatile.Read(ref _activeSpanStarted));

    internal static string FormatDescription(
        DispatcherOperation? operation,
        bool hooksAttached,
        int lastActivity,
        long currentStarted,
        long now,
        string? activeSpan = null,
        long activeSpanStarted = 0)
    {
        var lastText = lastActivity >= 0 && lastActivity < Names.Length
            ? $"，最近计数路径：{Names[lastActivity]}"
            : string.Empty;
        var spanText = !string.IsNullOrEmpty(activeSpan)
            ? $"，正在段：{activeSpan}（已运行 {Math.Max(0, now - activeSpanStarted) / 1000.0:0.0} 秒）"
            : string.Empty;
        if (operation is null)
        {
            return hooksAttached
                ? $"不在调度任务中（处理 Windows 消息或回调）{spanText}{lastText}"
                : $"未启用调度追踪{spanText}{lastText}";
        }
        var elapsed = Math.Max(0, now - currentStarted);
        return $"正在执行 {OperationName(operation)}（{operation.Priority}，已运行 {elapsed / 1000.0:0.0} 秒）{spanText}{lastText}";
    }

    internal static long NowMilliseconds() =>
        QueryUnbiasedInterruptTime(out var unbiasedTime)
            ? (long)(unbiasedTime / 10_000UL)
            : Environment.TickCount64;

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);

    // WPF names an operation after its delegate only internally; fall back to the priority.
    private static readonly PropertyInfo? NameProperty =
        typeof(DispatcherOperation).GetProperty("Name", BindingFlags.Instance | BindingFlags.NonPublic);

    private static string OperationName(DispatcherOperation operation)
    {
        try
        {
            return NameProperty?.GetValue(operation) as string ?? "未知任务";
        }
        catch (Exception exception) when (exception is TargetInvocationException or InvalidOperationException)
        {
            return "未知任务";
        }
    }

    private static string Counters(long windowMs)
    {
        var text = new StringBuilder($"近 {windowMs / 1000.0:0} 秒计数：");
        var any = false;
        for (var i = 0; i < Names.Length; i++)
        {
            var count = Interlocked.Read(ref Counts[i]) - WindowStart[i];
            if (count == 0)
            {
                continue;
            }
            text.Append(any ? "，" : string.Empty).Append(Names[i]).Append(' ').Append(count);
            any = true;
        }
        return any ? text.ToString() : text.Append('无').ToString();
    }

    private static string Foreground()
    {
        var window = DockNativeMethods.GetForegroundWindow();
        if (window == 0)
        {
            return "无";
        }
        var className = new StringBuilder(128);
        DockNativeMethods.GetClassNameW(window, className, className.Capacity);
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return $"{process.ProcessName}（{className}）";
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return $"进程 {processId}（{className}）";
        }
    }

    private static TimeSpan ReadCpuTime(Process process)
    {
        try
        {
            process.Refresh();
            return process.TotalProcessorTime;
        }
        catch (InvalidOperationException)
        {
            return TimeSpan.Zero;
        }
    }

    private static void Write(string message)
    {
        if (_path is { } path)
        {
            LocalLogFile.Append(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  [{StartupLog.BuildVersion}]  {message}", MaximumBytes);
        }
    }
}
