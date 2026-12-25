using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Services;

/// <summary>
/// Looks for a new release once a day (when allowed) or on request, and installs one only
/// when the user asks. Runs on the UI thread; the network work itself is asynchronous.
/// </summary>
public sealed class AppUpdater : IDisposable
{
    // A failed automatic check is tried again on the next tick, so a network that was not
    // ready at logon does not postpone the check by a whole day.
    private static readonly TimeSpan TickInterval = TimeSpan.FromHours(1);

    private readonly UpdateState _state;
    private readonly UpdateService _service;
    private readonly Action _saveState;
    private readonly Func<Action, bool> _trySaveAndLaunch;
    private readonly Func<Task> _exitApp;
    private readonly Action<string, string>? _launchInstaller;
    private readonly bool _canAutoCheck;
    private readonly TimeProvider _time;
    private readonly DispatcherTimer _timer = new() { Interval = TickInterval };
    private Version? _notifiedVersion;
    private DateTimeOffset? _retryAfterUtc;
    private bool _needsInstallerRetry;
    private Task? _cleanupTask;
    private CancellationTokenSource? _download;

    public AppUpdater(
        UpdateState state,
        Version currentVersion,
        Action saveState,
        Func<Action, bool> trySaveAndLaunch,
        Func<Task> exitApp,
        bool isInstalled,
        bool canAutoCheck,
        System.Net.Http.HttpMessageHandler? handler = null,
        TimeProvider? timeProvider = null,
        Action<string, string>? launchInstaller = null)
    {
        _state = state;
        _time = timeProvider ?? TimeProvider.System;
        _service = UpdateService.Create(
            currentVersion,
            handler: handler,
            noRedirectHandler: handler,
            timeout: null,
            timeProvider: _time);
        _saveState = saveState;
        _trySaveAndLaunch = trySaveAndLaunch;
        _exitApp = exitApp;
        _launchInstaller = launchInstaller;
        IsInstalled = isInstalled;
        _canAutoCheck = canAutoCheck;
        _timer.Tick += (_, _) => _ = CheckIfDueAsync();
    }

    /// <summary>Raised whenever the status, the found release or the busy state changes.</summary>
    public event Action? Changed;

    /// <summary>Raised once per release when a check first finds it.</summary>
    public event Action<UpdateRelease>? ReleaseFound;

    public Version CurrentVersion => _service.CurrentVersion;
    public bool IsInstalled { get; }
    public UpdateRelease? Available { get; private set; }
    public bool IsBusy { get; private set; }
    public bool IsDownloading => IsBusy && _download is not null;
    public string Status { get; private set; } = string.Empty;
    public DateTimeOffset? RetryAfterUtc => _retryAfterUtc;

    public bool AutoCheck
    {
        get => _state.AutoCheck;
        set
        {
            if (_state.AutoCheck == value)
            {
                return;
            }
            _state.AutoCheck = value;
            _saveState();
            if (value)
            {
                _ = CheckIfDueAsync();
            }
        }
    }

    public void Start()
    {
        if (!_canAutoCheck)
        {
            return;
        }
        _timer.Start();
        _ = CheckIfDueAsync();
        _cleanupTask ??= Task.Run(() => UpdateLeftoverCleaner.Clean(UpdateDownloadDirectory, StartupLog.DataDirectory));
    }

    private static string UpdateDownloadDirectory => Path.Combine(Path.GetTempPath(), "BingLanUpdate");

    public Task CheckNowAsync() => CheckAsync(manual: true);

    private Task CheckIfDueAsync() =>
        _canAutoCheck
        && _state.AutoCheck
        && (UpdateService.IsAutoCheckDue(_state.LastCheckedAt, _time.GetLocalNow(), _retryAfterUtc)
            || (_needsInstallerRetry && UpdateService.IsRetryAllowed(_retryAfterUtc, _time.GetUtcNow())))
            ? CheckAsync(manual: false)
            : Task.CompletedTask;

    private async Task CheckAsync(bool manual)
    {
        if (IsBusy)
        {
            return;
        }
        // Automatic checks wait until the RetryAfterUtc cooldown expires; explicit manual
        // checks remain allowed so the user can retry immediately after switching proxy/network.
        if (!manual && !UpdateService.IsRetryAllowed(_retryAfterUtc, _time.GetUtcNow()))
        {
            return;
        }
        IsBusy = true;
        try
        {
            if (manual)
            {
                Status = "正在检查更新…";
            }
            OnChanged();

            UpdateCheckResult result;
            try
            {
                result = await _service.CheckAsync(verifyMirrorUpToDateWithOrigin: manual);
            }
            catch (Exception exception)
            {
                StartupLog.Write($"检查更新异常：{exception.GetType().Name}: {exception.Message}");
                IsBusy = false;
                if (manual)
                {
                    Status = "检查更新失败：发生意外错误，请稍后重试";
                }
                OnChanged();
                return;
            }
            IsBusy = false;
            if (result.Status == UpdateCheckStatus.Failed)
            {
                RuntimeDiagnostics.Record("Update", $"check failed manual={manual} reason={result.ErrorMessage}");
                if (result.RetryAfterUtc is { } retryAfter)
                {
                    _retryAfterUtc = retryAfter;
                }
                else if (UpdateService.IsRetryAllowed(_retryAfterUtc, _time.GetUtcNow()))
                {
                    _retryAfterUtc = null;
                }
                // An automatic check fails quietly and is tried again later (after any rate-limit cooldown).
                if (manual)
                {
                    Status = $"检查更新失败：{result.ErrorMessage}";
                }
                OnChanged();
                return;
            }

            var foundRelease = result.Release;
            if (foundRelease is not null
                && foundRelease.Installer is null
                && Available is { Installer: not null } existing
                && UpdateService.Normalize(existing.Version) == UpdateService.Normalize(foundRelease.Version))
            {
                foundRelease = existing;
            }

            if (result.RetryAfterUtc is { } partialRetryAfter && foundRelease?.Installer is null)
            {
                _retryAfterUtc = partialRetryAfter;
                _needsInstallerRetry = true;
            }
            else
            {
                _retryAfterUtc = null;
                _needsInstallerRetry = false;
                _state.LastCheckedAt = _time.GetLocalNow();
                _saveState();
            }

            Available = foundRelease;
            if (Available is { } release)
            {
                Status = $"发现新版本 {release.Version.ToString(3)}";
            }
            else
            {
                var checkedAt = (_state.LastCheckedAt ?? _time.GetLocalNow()).LocalDateTime
                    .ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
                Status = $"已是最新版本（检查于 {checkedAt}）";
            }
            OnChanged();
            if (Available is { } found && found.Version != _notifiedVersion)
            {
                _notifiedVersion = found.Version;
                ReleaseFound?.Invoke(found);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void CancelDownload() => _download?.Cancel();

    /// <summary>
    /// Downloads and verifies the installer, starts it and exits the app; the installer
    /// stops any copy still running, puts the taskbar back and opens the new version.
    /// </summary>
    public async Task DownloadAndInstallAsync()
    {
        if (IsBusy || !IsInstalled || Available?.Installer is not { } installer)
        {
            return;
        }
        IsBusy = true;
        var exited = false;
        using var download = new CancellationTokenSource();
        _download = download;
        try
        {
            Status = "正在下载新版本…";
            OnChanged();

            var started = _time.GetTimestamp();
            var previous = 0d;
            var progress = new Progress<double>(fraction =>
            {
                if (!IsBusy || _download != download || download.IsCancellationRequested)
                {
                    return;
                }
                if (fraction < previous)
                {
                    started = _time.GetTimestamp();
                }
                previous = fraction;
                var elapsed = _time.GetElapsedTime(started).TotalSeconds;
                var speed = elapsed > 0 ? fraction * installer.Size / elapsed / 1024 : 0;
                var rate = speed >= 1024 ? $"{speed / 1024:0.0} MiB/s" : $"{speed:0} KiB/s";
                Status = fraction >= 1 ? "正在校验安装包…"
                    : fraction == 0 ? "正在重新下载…"
                    : $"正在下载 {fraction * 100:0}% · 平均 {rate}";
                OnChanged();
            });
            string path;
            try
            {
                if (_cleanupTask is { } cleanup)
                {
                    try { await cleanup; } catch { }
                }
                path = await _service.DownloadAsync(
                    installer,
                    UpdateDownloadDirectory,
                    progress,
                    download.Token);
                download.Token.ThrowIfCancellationRequested();
                _download = null;
            }
            catch (Exception exception) when (download.IsCancellationRequested
                && exception is UpdateDownloadException or OperationCanceledException)
            {
                IsBusy = false;
                Status = "已取消下载";
                OnChanged();
                return;
            }
            catch (UpdateDownloadException exception)
            {
                RuntimeDiagnostics.Record("Update", $"download failed reason={exception.Message}");
                IsBusy = false;
                Status = $"下载失败：{exception.Message}";
                OnChanged();
                return;
            }
            catch (Exception exception)
            {
                RuntimeDiagnostics.Record("Update", $"download exception type={exception.GetType().Name}");
                StartupLog.Write($"下载更新异常：{exception.GetType().Name}: {exception.Message}");
                IsBusy = false;
                Status = "下载失败：发生意外错误，请稍后重试";
                OnChanged();
                return;
            }

            try
            {
                var logArg = TryBuildInstallLogArgument();
                var arguments = string.IsNullOrEmpty(logArg)
                    ? "/SILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /UPDATE=1"
                    : $"/SILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /UPDATE=1 {logArg}";
                if (!_trySaveAndLaunch(() =>
                {
                    if (_launchInstaller is not null)
                    {
                        _launchInstaller(path, arguments);
                        return;
                    }
                    using var installerProcess = Process.Start(new ProcessStartInfo(path, arguments)
                    {
                        UseShellExecute = true
                    }) ?? throw new InvalidOperationException("未启动安装程序");
                }))
                {
                    IsBusy = false;
                    Status = "当前设置未保存，未启动安装。请先另存备份。如果启动时无法读取原设置，请在文件可用后重启冰蓝再更新。";
                    OnChanged();
                    return;
                }
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
                or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                IsBusy = false;
                Status = $"无法启动安装程序：{exception.Message}";
                OnChanged();
                return;
            }
            catch (Exception exception)
            {
                StartupLog.Write($"启动安装程序异常：{exception.GetType().Name}: {exception.Message}");
                IsBusy = false;
                Status = "无法启动安装程序：发生意外错误，请稍后重试";
                OnChanged();
                return;
            }

            StartupLog.Write($"开始安装新版本 {Available.Version.ToString(3)}");
            try
            {
                await _exitApp();
                exited = true;
            }
            catch (Exception exception)
            {
                StartupLog.Write($"安装后自动退出异常：{exception.GetType().Name}: {exception.Message}");
                IsBusy = false;
                Status = "已启动安装程序，请手动关闭冰蓝桌面";
                OnChanged();
                return;
            }
        }
        finally
        {
            if (_download == download)
            {
                _download = null;
            }
            if (!exited && IsBusy)
            {
                IsBusy = false;
            }
        }
    }

    private static string TryBuildInstallLogArgument()
    {
        try
        {
            var logDirectory = StartupLog.DataDirectory;
            Directory.CreateDirectory(logDirectory);
            var logPath = Path.Combine(
                logDirectory,
                $"update-install-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");
            if (Directory.Exists(logPath))
            {
                return string.Empty;
            }
            return $"/LOG=\"{logPath}\"";
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or System.Security.SecurityException)
        {
            return string.Empty;
        }
    }

    public void OpenReleasePage()
    {
        if (Available is not { } release)
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(release.PageUrl.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
            or InvalidOperationException)
        {
            Status = $"无法打开发布页：{exception.Message}";
            OnChanged();
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        CancelDownload();
    }

    private void OnChanged() => Changed?.Invoke();
}
