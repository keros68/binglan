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
    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;
    private const uint ShtdnReasonMajorOther = 0x00000000;
    private const uint ShtdnReasonMinorOther = 0x00000000;
    private const uint ShtdnReasonFlagPlanned = 0x80000000;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateGate = new();
    private DateTimeOffset? _targetUtc;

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
                if (!EnableShutdownPrivilege(out var privError))
                {
                    return new ScheduledShutdownResult(false, $"当前账户缺少关机权限（错误代码 {privError}）。");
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
                if (!EnableShutdownPrivilege(out var privError))
                {
                    return new ScheduledShutdownResult(false, $"当前账户缺少取消关机权限（错误代码 {privError}）。");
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

    /// <summary>
    /// 立即关机或重启：同一条非强制链路（<c>bForceAppsClosed = false</c>），超时 0 秒，
    /// 因此 Windows 仍会拦住未保存的应用，不会静默吞数据。
    /// </summary>
    internal async Task<ScheduledShutdownResult> ShutdownNowAsync(bool restart)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (!EnableShutdownPrivilege(out var privError))
                {
                    return new ScheduledShutdownResult(false, $"当前账户缺少关机权限（错误代码 {privError}）。");
                }

                if (InitiateSystemShutdownExW(
                        null,
                        null,
                        0,
                        forceAppsClosed: false,
                        rebootAfterShutdown: restart,
                        ShtdnReasonMajorOther | ShtdnReasonMinorOther))
                {
                    lock (_stateGate)
                    {
                        _targetUtc = null;
                    }
                    Changed?.Invoke();
                    return new ScheduledShutdownResult(true);
                }

                var error = Marshal.GetLastWin32Error();
                if (error is ErrorShutdownInProgress or ErrorShutdownAlreadyScheduled)
                {
                    return new ScheduledShutdownResult(
                        false,
                        "系统当前已有其他关机或重启计划，本次操作未覆盖。",
                        ExistingSystemSchedule: true);
                }

                return new ScheduledShutdownResult(
                    false,
                    restart ? $"未能重启（系统代码 {error}）。" : $"未能关机（系统代码 {error}）。");
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 睡眠：交给 Windows 电源策略决定（<c>SetSuspendState(false,false,false)</c>），
    /// 与开始菜单的「睡眠」一致，启用休眠计划的机器会按系统设置走混合睡眠。
    /// </summary>
    internal Task<ScheduledShutdownResult> SleepNowAsync() => Task.Run(() =>
    {
        try
        {
            if (SetSuspendState(false, false, false))
            {
                return new ScheduledShutdownResult(true);
            }

            return new ScheduledShutdownResult(false, $"未能进入睡眠（系统代码 {Marshal.GetLastWin32Error()}）。");
        }
        catch (Exception ex)
        {
            return new ScheduledShutdownResult(false, $"未能进入睡眠：{ex.Message}");
        }
    });

    private static bool EnableShutdownPrivilege(out int errorCode)    {
        errorCode = 0;
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
        {
            errorCode = Marshal.GetLastWin32Error();
            return false;
        }
        try
        {
            if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out var luid))
            {
                errorCode = Marshal.GetLastWin32Error();
                return false;
            }
            var privileges = new TokenPrivileges
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SePrivilegeEnabled
            };
            if (!AdjustTokenPrivileges(token, false, ref privileges, 0, 0, 0))
            {
                errorCode = Marshal.GetLastWin32Error();
                return false;
            }
            var lastError = Marshal.GetLastWin32Error();
            if (lastError != 0)
            {
                errorCode = lastError;
                return false;
            }
            return true;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        internal uint LowPart;
        internal int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        internal uint PrivilegeCount;
        internal Luid Luid;
        internal uint Attributes;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? systemName, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        nint tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TokenPrivileges newState,
        uint bufferLength,
        nint previousState,
        nint returnLength);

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

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.Bool)] bool hibernate,
        [MarshalAs(UnmanagedType.Bool)] bool forceCritical,
        [MarshalAs(UnmanagedType.Bool)] bool disableWakeEvent);
}
