using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Services;

/// <summary>What the settings page needs to describe the roll-call companion.</summary>
public sealed record RollCallSettingsInfo(
    bool Deployed,
    bool Running,
    bool RestartExhausted,
    RollCallStatusSnapshot? Snapshot);

/// <summary>
/// Hosts the hardware roll-call companion （硬件点名-芯.exe): a headless
/// scanner that lives in a <c>companion</c> folder next to the app, rescans
/// every 90 seconds and writes 点名状态.json. This host launches it with the
/// app, reads its status file, relays save-baseline commands from the
/// settings page, watches the status timestamp (240 s without a fresh scan
/// counts as dead) and takes the companion down when the app exits.
/// After three relaunches that still produce no fresh status it stops
/// trying; the settings page then shows the failure instead of nagging.
///
/// Counting note: the companion is a PyInstaller --onefile exe, so one
/// live instance always shows as TWO OS processes in Task Manager — a
/// small bootloader parent plus the worker child that runs the Python
/// code (same exe path, child parented on the parent). Two processes is
/// the healthy shape, not a double launch; never "fix" it by counting
/// processes. A real second instance is impossible by construction: the
/// worker holds the named mutex <see cref="SingletonMutexName"/> from its
/// first line, and a second worker that cannot take it exits at once
/// without scanning or touching any file.
/// </summary>
public sealed class RollCallCompanionHost : IDisposable
{
    public const string CompanionFolderName = "companion";
    public const string CompanionExeName = "硬件点名-芯.exe";
    public const string StatusFileName = "点名状态.json";
    public const string CommandFileName = "点名指令.txt";
    public const string SaveBaselineCommandText = "save_baseline";

    /// <summary>
    /// The companion worker's single-instance mutex. Must match
    /// <c>SINGLETON_MUTEX_NAME</c> in the companion's companion.py.
    /// <c>Local\</c> follows this app's own single-instance gate; the
    /// companion only ever runs in this logon session.
    /// </summary>
    public const string SingletonMutexName = @"Local\BingLan.RollCallCompanion";

    private const int MaxConsecutiveRelaunches = 3;

    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _watchdogTimer;
    private bool _started;
    private bool _disposed;
    private bool _reading;
    private int _consecutiveRelaunches;

    public RollCallCompanionHost()
    {
        CompanionDirectory = Path.Combine(AppContext.BaseDirectory, CompanionFolderName);
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _pollTimer.Tick += (_, _) => _ = PollStatusAsync();
        _watchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _watchdogTimer.Tick += (_, _) => WatchdogTick();
    }

    public string CompanionDirectory { get; }
    public string ExePath => Path.Combine(CompanionDirectory, CompanionExeName);
    public string StatusPath => Path.Combine(CompanionDirectory, StatusFileName);
    public string CommandPath => Path.Combine(CompanionDirectory, CommandFileName);

    /// <summary>Whether the companion exe is deployed next to the app at all.</summary>
    public bool IsDeployed => File.Exists(ExePath);

    public bool RestartExhausted { get; private set; }

    /// <summary>The freshest parsed status, or null before the first scan lands.</summary>
    public RollCallStatusSnapshot? Latest { get; private set; }

    /// <summary>Raised on the UI thread when a newer status round has been read.</summary>
    public event Action? StatusChanged;

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }
        _started = true;
        if (IsDeployed && !IsCompanionRunning())
        {
            Launch();
        }
        _ = PollStatusAsync();
        _pollTimer.Start();
        _watchdogTimer.Start();
    }

    public RollCallSettingsInfo Describe() => new(
        IsDeployed,
        IsDeployed && IsCompanionRunning(),
        RestartExhausted,
        Latest);

    /// <summary>
    /// Relays the settings page's "save as baseline" through the command
    /// file, written atomically like the companion expects. False when the
    /// companion is not deployed or the file could not be written.
    /// </summary>
    public bool WriteSaveBaselineCommand()
    {
        if (!IsDeployed)
        {
            return false;
        }
        try
        {
            var tempPath = CommandPath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(tempPath, SaveBaselineCommandText + "\n");
            File.Move(tempPath, CommandPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void WatchdogTick()
    {
        if (_disposed || !IsDeployed || RestartExhausted)
        {
            return;
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!RollCallStatusService.IsStale(Latest, now) || IsCompanionRunning())
        {
            return;
        }
        if (_consecutiveRelaunches >= MaxConsecutiveRelaunches)
        {
            RestartExhausted = true;
            return;
        }
        _consecutiveRelaunches++;
        Launch();
    }

    private void Launch()
    {
        // Re-check right before starting: the watchdog's staleness test
        // and this launch are two separate moments, and a companion that
        // appeared in between (slow first scan landing, an adopted
        // orphan, a restart racing us) must not get a second instance
        // next to it. Even if this check still misses, the companion's
        // own single-instance mutex makes the extra worker exit at once.
        if (IsCompanionRunning())
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(ExePath)
            {
                WorkingDirectory = CompanionDirectory,
                UseShellExecute = false
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            // A failed start is just another dead round; the watchdog counts it.
        }
    }

    private bool IsCompanionRunning()
    {
        var processName = Path.GetFileNameWithoutExtension(CompanionExeName);
        Process[] candidates;
        try
        {
            candidates = Process.GetProcessesByName(processName);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        foreach (var candidate in candidates)
        {
            using (candidate)
            {
                try
                {
                    if (string.Equals(
                            candidate.MainModule?.FileName,
                            ExePath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // A process we cannot inspect is not ours to claim.
                }
            }
        }
        return false;
    }

    private async Task PollStatusAsync()
    {
        if (_reading || _disposed || !File.Exists(StatusPath))
        {
            return;
        }
        _reading = true;
        try
        {
            var json = await File.ReadAllTextAsync(StatusPath);
            var snapshot = RollCallStatusService.Parse(json);
            if (snapshot is not null
                && (Latest is null || snapshot.Timestamp != Latest.Timestamp))
            {
                Latest = snapshot;
                _consecutiveRelaunches = 0;
                RestartExhausted = false;
                StatusChanged?.Invoke();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The companion rewrites the file atomically; a torn read just
            // waits for the next poll.
        }
        finally
        {
            _reading = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _pollTimer.Stop();
        _watchdogTimer.Stop();
        // The companion leaves with the app: it only exists to feed this
        // app's card, and a leftover scanner would outlive its reader.
        // Kill() only asks for termination, so wait (bounded) until the
        // processes are actually gone: an immediate restart must see a
        // clean slate instead of adopting a dying instance and then
        // racing it with a fresh launch.
        var processName = Path.GetFileNameWithoutExtension(CompanionExeName);
        var killed = new List<Process>();
        try
        {
            foreach (var candidate in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (string.Equals(
                            candidate.MainModule?.FileName,
                            ExePath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        candidate.Kill();
                        killed.Add(candidate);
                    }
                    else
                    {
                        candidate.Dispose();
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // Already gone or not ours to stop; exit continues.
                    candidate.Dispose();
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Process enumeration itself failed; nothing more to take down.
        }
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        foreach (var process in killed)
        {
            using (process)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }
                try
                {
                    process.WaitForExit((int)remaining.TotalMilliseconds);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Already gone; exit continues.
                }
            }
        }
    }
}
