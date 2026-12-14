using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Channels;
using BingLan.App.Interop;
using BingLan.Core.Services;
using Microsoft.Win32;

namespace BingLan.App.Services;

/// <summary>
/// Session-scoped runtime diagnostic recorder and exporter.
/// Keeps a small in-memory ring buffer of key state changes at all times, and optionally
/// writes detailed diagnostic traces to a rolling local <c>diag.log</c> while enabled.
/// Nothing is uploaded automatically; all exported text is sanitized of local user names.
/// </summary>
internal static class RuntimeDiagnostics
{
    private const long MaxDiagLogBytes = 1024 * 1024;
    private const int MaxReadFileBytes = 2 * 1024 * 1024;
    private static readonly DiagnosticRingBuffer Ring = new(capacity: 200);
    private static readonly object WriterGate = new();

    private static string? _dataDirectory;
    private static string? _diagLogPath;
    private static string? _diagPrevPath;
    private static volatile bool _detailedRecording;
    private static int _detailedSession;
    private static Channel<string>? _writerChannel;
    private static Task? _writerTask;

    internal static bool IsDetailedRecordingEnabled => _detailedRecording;
    internal static int DetailedSession => Volatile.Read(ref _detailedSession);

    internal static void Open(string dataDirectory)
    {
        _dataDirectory = dataDirectory;
        _diagLogPath = Path.Combine(dataDirectory, "diag.log");
        _diagPrevPath = Path.Combine(dataDirectory, "diag.prev.log");
    }

    internal static void SetDetailedRecordingEnabled(bool enabled, DiagnosticEnvironmentSnapshot? snapshot = null)
    {
        if (_detailedRecording == enabled)
        {
            return;
        }

        if (enabled) Interlocked.Increment(ref _detailedSession);
        _detailedRecording = enabled;
        var now = DateTimeOffset.Now;
        if (enabled)
        {
            EnsureWriterStarted();
            Ring.Add(now, "Diag", "已开启本次运行详细诊断录制");
            EnqueueFileLine(now, "Diag", $"已开启本次运行详细诊断录制 | version={StartupLog.BuildVersion} | os={ReadOsVersionDescription()}");
            if (snapshot is not null)
            {
                EnqueueFileLine(
                    now,
                    "Env",
                    $"monitors={snapshot.Monitors.Count} mode={snapshot.DesktopModeSummary} dock={snapshot.DockSummary} taskbar={snapshot.TaskbarSummary} topbar={snapshot.TopBarSummary} cleanDesktop={snapshot.CleanDesktopSummary} multiScreen={snapshot.MultiScreenSummary} gameMode={snapshot.GameModeActive}");
            }
        }
        else
        {
            Ring.Add(now, "Diag", "已关闭详细诊断录制");
            EnqueueFileLine(now, "Diag", "已关闭详细诊断录制");
        }
    }

    /// <summary>
    /// Records a low-frequency key state change or failure into the in-memory ring buffer,
    /// and also writes it to <c>diag.log</c> while detailed recording is enabled.
    /// </summary>
    internal static void Record(string category, string message)
    {
        if (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var now = DateTimeOffset.Now;
        var sanitized = DiagnosticReportBuilder.SanitizeText(message, UserProfilePath);
        Ring.Add(now, category, sanitized);
        if (_detailedRecording)
        {
            EnqueueFileLine(now, category, sanitized);
        }
    }

    /// <summary>
    /// Records higher-frequency trace details only when detailed recording is active.
    /// </summary>
    internal static void RecordDetail(string category, string message)
    {
        if (!_detailedRecording)
        {
            return;
        }
        Record(category, message);
    }

    internal static void Stop()
    {
        Task? writer;
        lock (WriterGate)
        {
            _writerChannel?.Writer.TryComplete();
            writer = _writerTask;
            _writerChannel = null;
            _writerTask = null;
        }

        if (writer is not null)
        {
            try
            {
                writer.Wait(TimeSpan.FromMilliseconds(500));
            }
            catch (AggregateException) { }
        }
    }

    internal static string BuildSummary(DiagnosticEnvironmentSnapshot env)
    {
        var dataDir = ResolveDataDirectory();
        var userProfile = UserProfilePath;
        var startupRaw = ReadLogFileBounded(Path.Combine(dataDir, "startup.log"));
        var crashRaw = ReadLogFileBounded(Path.Combine(dataDir, "crash.log"));
        var stallRaw = ReadLogFileBounded(Path.Combine(dataDir, "stall.log"));

        var sections = new DiagnosticLogSections(
            StartupTail: DiagnosticReportBuilder.TailLines(startupRaw, maxLines: 6, userProfilePath: userProfile),
            CrashEntries: DiagnosticReportBuilder.SummarizeCrashLog(crashRaw, maxEntries: 2, maxLinesPerEntry: 5, userProfilePath: userProfile),
            StallTail: DiagnosticReportBuilder.TailLines(stallRaw, maxLines: 5, userProfilePath: userProfile),
            RecentEvents: Ring.Snapshot());

        return DiagnosticReportBuilder.FormatSummary(env, sections, maxEvents: 25, userProfilePath: userProfile);
    }

    internal static void ExportBundle(string outputZipPath, DiagnosticEnvironmentSnapshot env)
    {
        var dataDir = ResolveDataDirectory();
        var userProfile = UserProfilePath;
        var summary = BuildSummary(env);

        var rawLogs = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["startup.log"] = ReadLogFileBounded(Path.Combine(dataDir, "startup.log")),
            ["crash.log"] = ReadLogFileBounded(Path.Combine(dataDir, "crash.log")),
            ["stall.log"] = ReadLogFileBounded(Path.Combine(dataDir, "stall.log")),
            ["diag.log"] = ReadLogFileBounded(Path.Combine(dataDir, "diag.log")),
            ["diag.prev.log"] = ReadLogFileBounded(Path.Combine(dataDir, "diag.prev.log")),
            ["update-status.log"] = UpdateRecoveryRules.ExportStatus(ReadLogFileBounded(Path.Combine(dataDir, "update-status.log")))
        };

        DiagnosticReportBuilder.ExportZip(outputZipPath, env, summary, rawLogs, userProfile);
    }

    internal static string ReadOsVersionDescription()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var buildText = key?.GetValue("CurrentBuildNumber")?.ToString();
            var displayVersion = key?.GetValue("DisplayVersion")?.ToString();
            var ubr = key?.GetValue("UBR");
            if (int.TryParse(buildText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var build))
            {
                var family = build >= 22000 ? "Windows 11" : "Windows 10";
                var versionPart = string.IsNullOrWhiteSpace(displayVersion) ? string.Empty : $" {displayVersion}";
                var fullBuild = ubr is int ubrInt
                    ? $"{build}.{ubrInt}"
                    : build.ToString(CultureInfo.InvariantCulture);
                return $"{family}{versionPart} ({fullBuild})";
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }

        return Environment.OSVersion.VersionString;
    }

    /// <summary>Returns process name and window class only (never window title).</summary>
    internal static string DescribeWindowSafe(nint hwnd)
    {
        if (hwnd == 0)
        {
            return "none";
        }

        var className = new StringBuilder(128);
        DockNativeMethods.GetClassNameW(hwnd, className, className.Capacity);
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        var classText = className.Length > 0 ? className.ToString() : "unknown";
        if (pid == 0)
        {
            return $"pid=0({classText})";
        }

        try
        {
            using var process = Process.GetProcessById((int)pid);
            return $"{process.ProcessName}({classText})";
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return $"pid={pid}({classText})";
        }
    }

    private static string UserProfilePath =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string ResolveDataDirectory() =>
        _dataDirectory ?? StartupLog.DataDirectory;

    private static void EnsureWriterStarted()
    {
        lock (WriterGate)
        {
            if (_writerChannel is not null)
            {
                return;
            }

            _writerChannel = Channel.CreateBounded<string>(new BoundedChannelOptions(512)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
            var reader = _writerChannel.Reader;
            _writerTask = Task.Run(() => DrainWriterAsync(reader));
        }
    }

    private static void EnqueueFileLine(DateTimeOffset timestamp, string category, string message)
    {
        Channel<string>? channel;
        lock (WriterGate)
        {
            channel = _writerChannel;
        }
        if (channel is null)
        {
            return;
        }

        var line = string.Format(
            CultureInfo.InvariantCulture,
            "{0:yyyy-MM-dd HH:mm:ss.fff}  [{1}]  [{2}]  {3}",
            timestamp.LocalDateTime,
            StartupLog.BuildVersion,
            category,
            message);
        channel.Writer.TryWrite(line);
    }

    private static async Task DrainWriterAsync(ChannelReader<string> reader)
    {
        await foreach (var line in reader.ReadAllAsync())
        {
            var path = _diagLogPath ?? Path.Combine(ResolveDataDirectory(), "diag.log");
            var prevPath = _diagPrevPath ?? Path.Combine(ResolveDataDirectory(), "diag.prev.log");
            try
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                if (File.Exists(path) && new FileInfo(path).Length > MaxDiagLogBytes)
                {
                    File.Move(path, prevPath, overwrite: true);
                }

                File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"诊断日志写入失败：{exception.Message}");
            }
        }
    }

    private static string? ReadLogFileBounded(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length == 0)
            {
                return null;
            }

            if (stream.Length > MaxReadFileBytes)
            {
                stream.Seek(-MaxReadFileBytes, SeekOrigin.End);
            }

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
