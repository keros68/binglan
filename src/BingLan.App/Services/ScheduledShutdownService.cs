using System.Runtime.InteropServices;
using BingLan.Core.TopBar;

namespace BingLan.App.Services;

internal readonly record struct ScheduledShutdownResult(
    bool Succeeded,
    string? Error = null,
    bool ExistingSystemSchedule = false);

/// <summary>
/// Schedules or cancels a native non-forced Windows shutdown via <c>InitiateSystemShutdownExW</c>
/// (<c>bForceAppsClosed = false</c>) and <c>AbortSystemShutdownW</c>. Standard interactive users
/// hold <c>SeShutdownPrivilege</c> without administrator elevation, and Windows keeps unsaved apps
/// from being silently force-closed.
/// </summary>
internal sealed class ScheduledShutdownService
{
    private const int ErrorShutdownInProgress = 1115;
    private const int ErrorNoShutdownInProgress = 1116;
    private const int ErrorShutdownAlreadyScheduled = 1190;
    private const uint ShtdnReasonMajorOther = 0x00000000;
    private const uint ShtdnReasonMinorOther = 0x00000000;
    private const uint ShtdnReasonFlagPlanned = 0x80000000;

    private readonly SemaphoreSlim _gate;
    private readonly object _stateGate = new();
    private DateTimeOffset? _targetUtc;

    internal ScheduledShutdownService(SemaphoreSlim? operationGate = null)
    {
        _gate = operationGate ?? ShutdownPrivilegeScope.SharedOperationGate;
    }

    internal event Action? Changed;

    internal DateTimeOffset? GetTargetUtc()
    {
        lock (_stateGate)
        {
            if (_targetUtc is { } value && value <= DateTimeOffset.UtcNow)
            {
                _targetUtc = null;
                return null;
            }
            return _targetUtc;
        }
    }

    internal async Task<ScheduledShutdownResult> ScheduleAsync(int minutes)
    {
        var seconds = (uint)ScheduledShutdownRules.ToSeconds(minutes);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var privilege = ShutdownPrivilegeScope.Acquire();
                if (!privilege.IsAcquired)
                {
                    return new ScheduledShutdownResult(false, $"当前账户缺少关机权限（错误代码 {privilege.ErrorCode}）。");
                }

                var message = $"冰蓝桌面已设定将在 {ScheduledShutdownRules.FormatDurationMinutes(minutes)} 后关机。";
                if (InitiateSystemShutdownExW(
                        null,
                        message,
                        seconds,
                        forceAppsClosed: false,
                        rebootAfterShutdown: false,
                        ShtdnReasonMajorOther | ShtdnReasonMinorOther | ShtdnReasonFlagPlanned))
                {
                    lock (_stateGate)
                    {
                        _targetUtc = DateTimeOffset.UtcNow.AddSeconds(seconds);
                    }
                    Changed?.Invoke();
                    return new ScheduledShutdownResult(true);
                }

                var error = Marshal.GetLastWin32Error();
                if (error is ErrorShutdownInProgress or ErrorShutdownAlreadyScheduled)
                {
                    return new ScheduledShutdownResult(
                        false,
                        "系统当前已有其他关机或重启计划，为避免误取消未自动覆盖。",
                        ExistingSystemSchedule: true);
                }

                return new ScheduledShutdownResult(false, $"未能设定定时关机（系统代码 {error}）。");
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async Task<ScheduledShutdownResult> CancelAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var privilege = ShutdownPrivilegeScope.Acquire();
                if (!privilege.IsAcquired)
                {
                    return new ScheduledShutdownResult(false, $"当前账户缺少取消关机权限（错误代码 {privilege.ErrorCode}）。");
                }

                if (AbortSystemShutdownW(null))
                {
                    lock (_stateGate)
                    {
                        _targetUtc = null;
                    }
                    Changed?.Invoke();
                    return new ScheduledShutdownResult(true);
                }

                var error = Marshal.GetLastWin32Error();
                if (error == ErrorNoShutdownInProgress)
                {
                    lock (_stateGate)
                    {
                        _targetUtc = null;
                    }
                    Changed?.Invoke();
                    return new ScheduledShutdownResult(true);
                }

                return new ScheduledShutdownResult(false, $"未能取消定时关机（系统代码 {error}）。");
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitiateSystemShutdownExW(
        string? machineName,
        string? message,
        uint timeoutSeconds,
        [MarshalAs(UnmanagedType.Bool)] bool forceAppsClosed,
        [MarshalAs(UnmanagedType.Bool)] bool rebootAfterShutdown,
        uint reason);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AbortSystemShutdownW(string? machineName);
}
