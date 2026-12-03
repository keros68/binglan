using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using BingLan.Core.Models;

namespace BingLan.App.Services;

/// <summary>What the settings page needs to describe the music companion.</summary>
public sealed record MusicCompanionSettingsInfo(
    bool Deployed,
    bool Running,
    bool Healthy,
    bool RestartExhausted,
    string? LastError,
    int Port);

/// <summary>
/// Hosts the go-music-dl companion (companion-music\music-dl.exe): a local
/// web service BingLan launches with the app, health-checks over
/// GET /music/healthz, relaunches when it dies and takes down with the app
/// on exit. The watchdog runs on a 15 s poll / 30 s rhythm and uses a
/// process-name + MainModule-path double check when adopting orphans and
/// for the exit kill, with the death test
/// swapped from a status file to the health endpoint: the companion counts
/// as dead only when health checks keep failing AND no process with our
/// exe path is alive — a running-but-busy companion is never killed.
///
/// The exe and its data are kept apart: the binary ships in the install
/// folder's companion-music subfolder, while the working directory points
/// at %LocalAppData%\BingLanWidgets\music-dl-data, under which the
/// companion keeps its own data\settings.db (verified on the real binary:
/// data lands in &lt;cwd&gt;\data, never next to the exe). The port comes
/// from <see cref="MusicOnlineSettings"/> and is passed with the verified
/// flag form: music-dl web -p &lt;port&gt; --no-browser.
/// </summary>
public sealed class MusicCompanionHost : IDisposable
{
    public const string CompanionFolderName = "companion-music";
    public const string CompanionExeName = "music-dl.exe";
    public const string DataFolderName = "music-dl-data";
    public const string StdoutLogFileName = "music-dl-stdout.log";

    /// <summary>
    /// First stdout line of an uninitialized companion:
    /// <c>Web setup token: &lt;32 chars&gt;</c> (verified on the real
    /// binary). The token is only valid until the admin account exists.
    /// </summary>
    private const string SetupTokenLinePrefix = "Web setup token:";

    private const int MaxConsecutiveRelaunches = 3;

    /// <summary>Health failures in a row before the watchdog may call it dead.</summary>
    private const int HealthFailuresBeforeDead = 2;

    private readonly Func<MusicOnlineSettings> _settings;
    private readonly HttpClient _http;
    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _watchdogTimer;
    private bool _started;
    private bool _disposed;
    private bool _polling;
    private bool _restartInProgress;
    private int _consecutiveRelaunches;
    private int _consecutiveHealthFailures;
    private CancellationTokenSource? _stdoutPumpCts;
    private StreamWriter? _stdoutLogWriter;

    // The Process object of the instance WE launched most recently.
    // It must stay rooted for the instance's whole lifetime: the
    // stdout pump reads process.StandardOutput, and nothing else
    // references the Process object after Launch returns — if it is
    // finalized, the pump's stream dies with it (silently: the catch
    // filter below swallows ObjectDisposedException) while the native
    // process keeps running and serving health checks. That is the
    // supp-verify failure-one-A signature: companion healthy, stdout
    // log truncated to 0 bytes, setup token never captured.
    private Process? _launchedProcess;

    // Monotonic id of the most recent launch, and the launch id that
    // produced the current SetupToken. A setup token is only valid
    // against the ONE instance that printed it (the companion keeps
    // it in process memory and compares verbatim), so capture and
    // invalidation are tracked per launch — a token must never leak
    // across instances.
    private int _launchGeneration;
    private int _setupTokenGeneration;

    public MusicCompanionHost(Func<MusicOnlineSettings> settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        CompanionDirectory = Path.Combine(AppContext.BaseDirectory, CompanionFolderName);
        DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BingLanWidgets",
            DataFolderName);
        // The companion is loopback-only; never let a system proxy swallow
        // or reroute the health checks.
        _http = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _pollTimer.Tick += (_, _) => _ = PollHealthAsync();
        _watchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _watchdogTimer.Tick += (_, _) => WatchdogTick();
    }

    public string CompanionDirectory { get; }
    public string DataDirectory { get; }
    public string ExePath => Path.Combine(CompanionDirectory, CompanionExeName);

    /// <summary>Where the launched companion's stdout is mirrored, for troubleshooting.</summary>
    public string StdoutLogPath => Path.Combine(DataDirectory, StdoutLogFileName);

    /// <summary>
    /// The setup token captured from the stdout of the instance WE
    /// launched this run. Memory-only by design: it is worthless once
    /// the admin account exists, and a fresh launch prints a fresh one.
    /// Null when the running instance was adopted (its stdout is not
    /// ours to read) or after setup completed / was proven unnecessary.
    /// </summary>
    public string? SetupToken { get; private set; }

    /// <summary>True while a captured setup token is waiting to be used.</summary>
    public bool SetupTokenAvailable => !string.IsNullOrEmpty(SetupToken);

    /// <summary>
    /// True when the companion reported (via the online service's probe
    /// of GET /music/cookies) that its admin account does not exist yet.
    /// The service owns the probe; this host only keeps the verdict —
    /// see <see cref="SetSetupRequired"/>.
    /// </summary>
    public bool SetupRequired { get; private set; }

    /// <summary>
    /// Records the service's setup-state verdict. A "not required"
    /// verdict also drops the captured token: the setup endpoint closes
    /// for good once the account exists, so the token can never be used
    /// again (a wiped data directory means a NEW instance, which prints
    /// a NEW token on its own first line).
    /// </summary>
    public void SetSetupRequired(bool required)
    {
        var changed = SetupRequired != required;
        SetupRequired = required;
        if (!required && SetupToken is not null)
        {
            SetupToken = null;
            _setupTokenGeneration = 0;
            changed = true;
        }
        if (changed)
        {
            RaiseStatusChanged();
        }
    }

    /// <summary>Drops the captured setup token (after a successful setup).</summary>
    public void ClearSetupToken()
    {
        if (SetupToken is null)
        {
            return;
        }
        SetupToken = null;
        _setupTokenGeneration = 0;
        RaiseStatusChanged();
    }

    /// <summary>Whether the companion exe is deployed next to the app at all.</summary>
    public bool IsDeployed => File.Exists(ExePath);

    public bool RestartExhausted { get; private set; }

    /// <summary>True after the latest health check answered ok.</summary>
    public bool IsHealthy { get; private set; }

    /// <summary>The most recent launch/health failure, for the settings page.</summary>
    public string? LastError { get; private set; }

    /// <summary>The port the companion is (or would be) served on, from settings.</summary>
    public int Port => _settings().Port;

    public string BaseUrl => $"http://127.0.0.1:{Port}";

    /// <summary>Raised on the UI thread when the observable state changes.</summary>
    public event Action? StatusChanged;

    private bool OnlineEnabled => _settings().OnlineEnabled;

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }
        _started = true;
        if (IsDeployed && OnlineEnabled && !IsCompanionRunning())
        {
            Launch();
        }
        _ = PollHealthAsync();
        _pollTimer.Start();
        _watchdogTimer.Start();
    }

    public MusicCompanionSettingsInfo Describe() => new(
        IsDeployed,
        IsDeployed && IsCompanionRunning(),
        IsHealthy,
        RestartExhausted,
        LastError,
        Port);

    private void WatchdogTick()
    {
        // A deliberate restart (RestartCompanionAsync) owns the
        // companion's lifecycle while it runs: the process is briefly
        // gone by design, and the watchdog must not read that as a
        // death and race a second launch.
        if (_disposed || _restartInProgress || !IsDeployed || RestartExhausted || !OnlineEnabled)
        {
            return;
        }
        // Death test: health checks keep failing AND the process is gone.
        // A live process with failing checks is left alone (it may be busy
        // or still starting); a healthy companion needs nothing.
        if (IsHealthy || _consecutiveHealthFailures < HealthFailuresBeforeDead || IsCompanionRunning())
        {
            return;
        }
        if (_consecutiveRelaunches >= MaxConsecutiveRelaunches)
        {
            RestartExhausted = true;
            RaiseStatusChanged();
            return;
        }
        _consecutiveRelaunches++;
        Launch();
    }

    /// <summary>
    /// Pre-loads the watchdog's death test after a failed deliberate
    /// restart: with the failure count already at the threshold, the
    /// next watchdog tick (≤30 s) relaunches a dead companion at once
    /// instead of first accumulating two fresh 15 s probe failures —
    /// the accumulation delay is what stretched the supp2 first-click
    /// failure into a ~45 s wait for the watchdog's instance. The
    /// watchdog still re-verifies "not healthy AND no process alive"
    /// before launching, so arming can never double-launch.
    /// </summary>
    private void ArmWatchdogRelaunch()
    {
        _consecutiveHealthFailures = HealthFailuresBeforeDead;
        IsHealthy = false;
    }

    private void Launch() => _ = LaunchCore();

    /// <summary>
    /// Starts one companion instance and roots its <see cref="Process"/>
    /// object in <see cref="_launchedProcess"/> (see the field's comment
    /// for why an unrooted Process silently kills token capture).
    /// Returns the started process, or null when no instance was
    /// started (already running / start failed).
    /// </summary>
    private Process? LaunchCore()
    {
        // Re-check right before starting, like the roll-call host: a
        // companion that appeared in between (adopted orphan, slow start)
        // must not get a second instance next to it.
        if (!OnlineEnabled || IsCompanionRunning())
        {
            return null;
        }
        try
        {
            Directory.CreateDirectory(DataDirectory);
            // stdout is redirected so the pump below can capture the
            // one-time setup token printed on the first line; stderr is
            // left alone (redirecting it without a reader could fill its
            // pipe and stall the companion).
            var process = Process.Start(new ProcessStartInfo(ExePath)
            {
                Arguments = $"web -p {Port} --no-browser",
                WorkingDirectory = DataDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            });
            if (process is not null)
            {
                var previous = _launchedProcess;
                _launchedProcess = process;
                _launchGeneration++;
                StartStdoutPump(process, _launchGeneration);
                if (previous is not null && !ReferenceEquals(previous, process))
                {
                    try
                    {
                        // The previous instance is gone or being
                        // replaced; its handle is no longer needed.
                        if (previous.HasExited)
                        {
                            previous.Dispose();
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        // Already gone; nothing to release.
                    }
                }
            }
            return process;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            // A failed start is just another dead round; the watchdog counts it.
            LastError = ex.Message;
            RaiseStatusChanged();
            return null;
        }
    }

    /// <summary>
    /// Reads the launched instance's stdout line by line for its whole
    /// lifetime: mirrors every line into music-dl-stdout.log (overwritten
    /// per launch) and captures the setup token from the
    /// <c>Web setup token:</c> line into memory. Runs entirely on a
    /// background task — ReadLineAsync only completes as lines arrive,
    /// so the companion is never blocked by us; the pump ends with the
    /// process (EOF) or when a relaunch/Dispose cancels it.
    /// </summary>
    private void StartStdoutPump(Process process, int generation)
    {
        StopStdoutPump();
        var cts = new CancellationTokenSource();
        _stdoutPumpCts = cts;
        StreamWriter? log = null;
        try
        {
            log = new StreamWriter(
                new FileStream(StdoutLogPath, FileMode.Create, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // The log is a troubleshooting aid; losing it must not lose
            // the token capture running on the same pump.
            log = null;
        }
        _stdoutLogWriter = log;
        var reader = process.StandardOutput;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            var faulted = false;
            try
            {
                string? line;
                while (!token.IsCancellationRequested
                    && (line = await reader.ReadLineAsync(token)) is not null)
                {
                    // Per-instance capture: a line from THIS launch
                    // always replaces whatever an earlier (now dead)
                    // instance left behind. The previous guard
                    // ("only when SetupToken is null") made the first
                    // token sticky across instances — after a watchdog
                    // relaunch the host kept presenting the DEAD
                    // instance's token, which the new instance's setup
                    // endpoint rejects verbatim (supp-verify failure
                    // one-B: Setup -> still SetupRequired).
                    if (line.StartsWith(SetupTokenLinePrefix, StringComparison.Ordinal))
                    {
                        var value = line[SetupTokenLinePrefix.Length..].Trim();
                        if (value.Length > 0)
                        {
                            SetupToken = value;
                            _setupTokenGeneration = generation;
                            RaiseStatusChangedFromAnyThread();
                        }
                    }
                    try
                    {
                        // The setup-token line is a credential: it is
                        // captured into memory above, but it must never
                        // land in the plaintext stdout log (Codex review
                        // on this PR) — anyone reading
                        // music-dl-stdout.log could otherwise replay it
                        // against the setup endpoint and claim the
                        // companion's admin account. Redact that line
                        // (and any later line echoing the token value)
                        // on its way to disk; the in-memory capture is
                        // unaffected.
                        log?.WriteLine(RedactSetupToken(line));
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                    {
                        // A dead log writer must not kill the pump.
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException
                or ObjectDisposedException or InvalidOperationException)
            {
                // Cancelled by a relaunch/Dispose, or the stream closed
                // with the process: the pump's work is done either way.
                // Anything that is NOT our own cancellation is a broken
                // capture channel, though — surface it instead of the
                // old behaviour (dying silently, token never arriving,
                // log stuck at 0 bytes with no trace anywhere).
                faulted = ex is not OperationCanceledException;
                if (faulted)
                {
                    LastError = $"跟班输出捕获中断（{ex.GetType().Name}）";
                    RaiseStatusChangedFromAnyThread();
                }
            }
            finally
            {
                // This instance's capture channel is gone (process
                // exited, pump faulted, or a relaunch superseded it):
                // a token it produced must not outlive it. The
                // generation check keeps a superseded pump from
                // clearing a NEWER instance's token.
                if (_setupTokenGeneration == generation)
                {
                    SetupToken = null;
                    _setupTokenGeneration = 0;
                    RaiseStatusChangedFromAnyThread();
                }
                try
                {
                    log?.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed by StopStdoutPump; both are safe.
                }
            }
        });
    }

    /// <summary>
    /// The line as it may be written to the plaintext stdout log: the
    /// setup-token line keeps its prefix (so the log still shows a token
    /// was issued) but never the token value, and any other line echoing
    /// the currently captured token value has it scrubbed too.
    /// </summary>
    private string RedactSetupToken(string line)
    {
        if (line.StartsWith(SetupTokenLinePrefix, StringComparison.Ordinal))
        {
            return SetupTokenLinePrefix + " <redacted>";
        }
        var token = SetupToken;
        if (!string.IsNullOrEmpty(token) && line.Contains(token, StringComparison.Ordinal))
        {
            return line.Replace(token, "<redacted>", StringComparison.Ordinal);
        }
        return line;
    }

    private void StopStdoutPump()
    {
        var cts = _stdoutPumpCts;
        _stdoutPumpCts = null;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already gone; nothing to stop.
            }
            cts.Dispose();
        }
        var log = _stdoutLogWriter;
        _stdoutLogWriter = null;
        try
        {
            log?.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // The pump's finally may have beaten us to it; both are safe.
        }
    }

    /// <summary>StatusChanged is a UI-thread event; the stdout pump is not.</summary>
    private void RaiseStatusChangedFromAnyThread()
    {
        var dispatcher = _pollTimer.Dispatcher;
        if (dispatcher.CheckAccess())
        {
            RaiseStatusChanged();
        }
        else
        {
            _ = dispatcher.BeginInvoke(new Action(RaiseStatusChanged));
        }
    }

    /// <summary>
    /// Enumerates the processes that are provably OUR companion: the
    /// process name matches AND the MainModule full path equals
    /// <see cref="ExePath"/> (OrdinalIgnoreCase) — the double check is
    /// what keeps an unrelated music-dl.exe elsewhere on the machine
    /// from ever being adopted, restarted or killed. A process that
    /// cannot be inspected is skipped, never claimed. Ownership of the
    /// returned <see cref="Process"/> objects passes to the caller,
    /// who must Dispose them.
    /// </summary>
    private List<Process> FindOwnCompanionProcesses()
    {
        var own = new List<Process>();
        var processName = Path.GetFileNameWithoutExtension(CompanionExeName);
        Process[] candidates;
        try
        {
            candidates = Process.GetProcessesByName(processName);
        }
        catch (InvalidOperationException)
        {
            return own;
        }
        foreach (var candidate in candidates)
        {
            var isOwn = false;
            try
            {
                isOwn = string.Equals(
                    candidate.MainModule?.FileName,
                    ExePath,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // A process we cannot inspect is not ours to claim.
            }
            if (isOwn)
            {
                own.Add(candidate);
            }
            else
            {
                candidate.Dispose();
            }
        }
        return own;
    }

    private bool IsCompanionRunning()
    {
        var own = FindOwnCompanionProcesses();
        foreach (var process in own)
        {
            process.Dispose();
        }
        return own.Count > 0;
    }

    /// <summary>
    /// Safely restarts the companion for one purpose only: capturing a
    /// fresh setup token (the adopted-orphan self-heal — an orphan's
    /// stdout is not ours, so its token can never be read). Only
    /// <see cref="FindOwnCompanionProcesses"/> double-check hits are
    /// killed; if any of them is still alive after a bounded wait the
    /// restart fails rather than risk a second instance. Success
    /// means the NEW instance's setup token has been captured from its
    /// stdout (<see cref="SetupToken"/> non-empty).
    /// </summary>
    public async Task<bool> RestartCompanionAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || !IsDeployed || !OnlineEnabled)
        {
            return false;
        }
        _restartInProgress = true;
        try
        {
            // The old instance's token dies with it; never let the
            // caller act on a stale one.
            SetupToken = null;
            _setupTokenGeneration = 0;
            StopStdoutPump();

            var own = FindOwnCompanionProcesses();
            foreach (var process in own)
            {
                try
                {
                    process.Kill();
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // Already gone, or not ours to kill after all; the
                    // bounded re-check below decides.
                }
            }
            try
            {
                using var waitBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                waitBudget.CancelAfter(TimeSpan.FromSeconds(5));
                foreach (var process in own)
                {
                    await process.WaitForExitAsync(waitBudget.Token);
                }
            }
            catch (OperationCanceledException)
            {
                // Budget spent (or caller cancelled): fall through to
                // the kill-confirm poll below, which has the last word.
            }
            finally
            {
                foreach (var process in own)
                {
                    process.Dispose();
                }
            }
            // Kill-confirm (supp2 residual: the first click's Restart
            // still failed while the watchdog's later relaunch worked).
            // The old shape — the 5 s wait above plus ONE
            // IsCompanionRunning() sample — read a still-tearing-down
            // orphan as "alive" and failed the restart on the spot;
            // nobody relaunched until the watchdog's health-failure
            // path accumulated two 15 s probe failures plus a 30 s
            // tick (the observed +45 s gap before pid 4208 appeared,
            // after which the SECOND click went straight to Setup).
            // Now: poll the enumeration until it reads not-running on
            // two consecutive samples, up to 15 s. The red line is
            // unchanged — a process that is genuinely still alive at
            // the deadline fails the restart; we never double-launch.
            var killDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            var clearSamples = 0;
            var confirmedGone = false;
            while (DateTime.UtcNow < killDeadline)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                if (!IsCompanionRunning())
                {
                    clearSamples++;
                    if (clearSamples >= 2)
                    {
                        confirmedGone = true;
                        break;
                    }
                }
                else
                {
                    clearSamples = 0;
                }
                try
                {
                    await Task.Delay(250, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            if (!confirmedGone || cancellationToken.IsCancellationRequested)
            {
                // Not cleanly dead: fail rather than double-launch.
                // Arm the watchdog so that if the process finishes
                // dying a moment later, the next tick relaunches it
                // immediately instead of waiting for two fresh probe
                // failures to accumulate first.
                ArmWatchdogRelaunch();
                LastError = "重启跟班时旧实例未能确认退出";
                RaiseStatusChanged();
                return false;
            }

            // A deliberate restart does not eat the watchdog's
            // relaunch quota, and health bookkeeping starts fresh.
            _consecutiveRelaunches = 0;
            RestartExhausted = false;
            _consecutiveHealthFailures = 0;
            IsHealthy = false;

            // Launch through LaunchCore so the wait below watches the
            // actual Process object we started. The old loop instead
            // polled IsCompanionRunning() (process-name + MainModule
            // enumeration) and bailed on a single "not running" sample
            // — an enumeration transient during process startup read
            // exactly like a death, and there was no record of which
            // step had failed when the wait timed out.
            // LaunchCore re-checks IsCompanionRunning() right before
            // starting and returns null when it still sees a process —
            // one enumeration sample can lag the teardown the
            // kill-confirm poll just verified, so a single null is not
            // a verdict: retry while the coast stays clear, up to 10 s.
            Process? launched = null;
            var launchDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (launched is null && DateTime.UtcNow < launchDeadline)
            {
                launched = LaunchCore();
                if (launched is not null)
                {
                    break;
                }
                if (cancellationToken.IsCancellationRequested || IsCompanionRunning())
                {
                    break;
                }
                try
                {
                    await Task.Delay(500, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            if (launched is null)
            {
                ArmWatchdogRelaunch();
                LastError = "重启跟班时未能拉起新实例";
                RaiseStatusChanged();
                return false;
            }
            var launchedGeneration = _launchGeneration;

            // The new instance prints its token on its first stdout
            // line (normally sub-second); 30 s is a generous bound.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            var exitedSamples = 0;
            while (DateTime.UtcNow < deadline)
            {
                // Success means THIS instance's token: the generation
                // check keeps a stale token from a previous instance
                // from ever counting here.
                if (!string.IsNullOrEmpty(SetupToken) && _setupTokenGeneration == launchedGeneration)
                {
                    RaiseStatusChanged();
                    return true;
                }
                if (cancellationToken.IsCancellationRequested)
                {
                    return false;
                }
                // Died before printing a token: HasExited on the very
                // object we started is ground truth (no enumeration),
                // but require two consecutive samples so one transient
                // inspection failure cannot fail the restart.
                var exited = false;
                try
                {
                    exited = launched.HasExited;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Cannot inspect it right now; treat as alive this round.
                }
                if (exited)
                {
                    exitedSamples++;
                    if (exitedSamples >= 2)
                    {
                        ArmWatchdogRelaunch();
                        LastError = "重启后的跟班在打印初始化令牌前已退出";
                        RaiseStatusChanged();
                        return false;
                    }
                }
                else
                {
                    exitedSamples = 0;
                }
                try
                {
                    await Task.Delay(250, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
            ArmWatchdogRelaunch();
            LastError = "重启后未捕获到初始化令牌（跟班仍在运行）";
            RaiseStatusChanged();
            return false;
        }
        finally
        {
            _restartInProgress = false;
        }
    }

    private async Task PollHealthAsync()
    {
        // A deliberate restart owns the companion's lifecycle while it
        // runs: the process is down BY DESIGN, and counting those
        // probes as health failures would arm the watchdog with stale
        // failures the moment the restart ends (and scribble a bogus
        // LastError over the restart's own verdict).
        if (_polling || _disposed || !IsDeployed || _restartInProgress)
        {
            return;
        }
        if (!OnlineEnabled && !IsCompanionRunning())
        {
            return;
        }
        _polling = true;
        try
        {
            var json = await _http.GetStringAsync($"{BaseUrl}/music/healthz");
            var healthy = false;
            try
            {
                using var document = JsonDocument.Parse(json);
                healthy = document.RootElement.TryGetProperty("status", out var status)
                    && string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase);
            }
            catch (JsonException)
            {
                healthy = false;
            }
            if (healthy)
            {
                _consecutiveHealthFailures = 0;
                if (!IsHealthy || RestartExhausted || LastError is not null)
                {
                    IsHealthy = true;
                    _consecutiveRelaunches = 0;
                    RestartExhausted = false;
                    LastError = null;
                    RaiseStatusChanged();
                }
            }
            else
            {
                RegisterHealthFailure("健康检查返回异常状态");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            RegisterHealthFailure(ex.Message);
        }
        finally
        {
            _polling = false;
        }
    }

    private void RegisterHealthFailure(string error)
    {
        _consecutiveHealthFailures++;
        if (IsHealthy || LastError != error)
        {
            IsHealthy = false;
            LastError = error;
            RaiseStatusChanged();
        }
    }

    private void RaiseStatusChanged() => StatusChanged?.Invoke();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _pollTimer.Stop();
        _watchdogTimer.Stop();
        StopStdoutPump();
        // The companion leaves with the app (same contract as the roll-call
        // host): kill only the double-check hits of
        // FindOwnCompanionProcesses, then wait (bounded) until they are
        // actually gone so an immediate restart sees a clean slate
        // instead of adopting a dying instance.
        var killed = new List<Process>();
        foreach (var candidate in FindOwnCompanionProcesses())
        {
            try
            {
                candidate.Kill();
                killed.Add(candidate);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                candidate.Dispose();
            }
        }
        try
        {
            _launchedProcess?.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone; exit continues.
        }
        _launchedProcess = null;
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
        _http.Dispose();
    }
}
