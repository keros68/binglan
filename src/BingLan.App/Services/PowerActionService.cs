using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using BingLan.Core.TopBar;
using Microsoft.Win32;

namespace BingLan.App.Services;

/// <summary>
/// Executes native non-forced Windows power actions (Sleep, Restart, Shutdown) and queries
/// hardware power capabilities plus Group Policy restrictions. Shared by TopBar and future Control Center.
/// </summary>
internal sealed class PowerActionService
{
    private const uint EwxShutdown = 0x00000001;
    private const uint EwxReboot = 0x00000002;
    private const uint EwxPoweroff = 0x00000008;
    private const uint EwxHybridShutdown = 0x00400000;

    private const uint ShtdnReasonMajorOther = 0x00000000;
    private const uint ShtdnReasonMinorOther = 0x00000000;
    private const uint ShtdnReasonFlagPlanned = 0x80000000;
    private const uint PlannedShutdownReason = ShtdnReasonMajorOther | ShtdnReasonMinorOther | ShtdnReasonFlagPlanned;

    private const string ExplorerPoliciesSubKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    private const string MachineExplorerPoliciesSubKey = @"SOFTWARE\Policies\Microsoft\Windows\Explorer";
    private const string SessionManagerPowerSubKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";

    private readonly SemaphoreSlim _gate;

    internal PowerActionService(SemaphoreSlim? operationGate = null)
    {
        _gate = operationGate ?? ShutdownPrivilegeScope.SharedOperationGate;
    }

    internal PowerCapabilities ReadCapabilities()
    {
        var snapshot = ReadSystemPowerSnapshot();
        return PowerActionRules.ResolveCapabilities(
            powerCapabilitiesAvailable: snapshot.PowerCapabilitiesAvailable,
            supportsLegacySleep: snapshot.SupportsLegacySleep,
            supportsModernStandby: snapshot.SupportsModernStandby,
            blockedNoClose: snapshot.NoCloseBlocked,
            sleepBlockedByPolicy: snapshot.SleepBlockedByPolicy);
    }

    internal async Task<PowerActionResult> RunActionAsync(PowerAction action)
    {
        // Reject overlapping power requests immediately instead of queuing behind a blocking
        // SetSuspendState call (which only returns after system resume).
        if (!_gate.Wait(0))
        {
            return new PowerActionResult(action, PowerActionOutcome.Failed, 0, "正在执行电源操作，请稍候。");
        }

        try
        {
            return await Task.Run(() => ExecuteAction(action)).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static PowerActionResult ExecuteAction(PowerAction action)
    {
        var snapshot = ReadSystemPowerSnapshot();

        if (action is PowerAction.Shutdown or PowerAction.Restart && snapshot.NoCloseBlocked)
        {
            return CreateResult(action, PowerActionOutcome.BlockedByPolicy, 0);
        }

        if (action == PowerAction.Sleep)
        {
            if (snapshot.SleepBlockedByPolicy)
            {
                return CreateResult(PowerAction.Sleep, PowerActionOutcome.BlockedByPolicy, 0);
            }

            if (!snapshot.PowerCapabilitiesAvailable || (!snapshot.SupportsLegacySleep && !snapshot.SupportsModernStandby))
            {
                return CreateResult(PowerAction.Sleep, PowerActionOutcome.Unsupported, 0);
            }
        }

        using var privilege = ShutdownPrivilegeScope.Acquire();
        if (!privilege.IsAcquired)
        {
            return CreateResult(action, PowerActionOutcome.PrivilegeMissing, privilege.ErrorCode);
        }

        return action switch
        {
            PowerAction.Shutdown => ExecuteShutdown(snapshot),
            PowerAction.Restart => ExecuteRestart(),
            PowerAction.Sleep => ExecuteSleep(),
            _ => CreateResult(action, PowerActionOutcome.Unsupported, 0)
        };
    }

    private static PowerActionResult ExecuteShutdown(SystemPowerSnapshot snapshot)
    {
        const uint baseFlags = EwxShutdown | EwxPoweroff;
        if (PowerActionRules.ShouldUseHybridShutdown(snapshot.HiberbootEnabled, snapshot.HiberFilePresent))
        {
            if (ExitWindowsEx(baseFlags | EwxHybridShutdown, PlannedShutdownReason))
            {
                return CreateResult(PowerAction.Shutdown, PowerActionOutcome.Started, 0);
            }
            // Hybrid shutdown failed; fall back once to standard non-forced shutdown.
        }

        if (ExitWindowsEx(baseFlags, PlannedShutdownReason))
        {
            return CreateResult(PowerAction.Shutdown, PowerActionOutcome.Started, 0);
        }

        var error = Marshal.GetLastWin32Error();
        return CreateResult(
            PowerAction.Shutdown,
            PowerActionRules.ClassifyWin32Error(PowerAction.Shutdown, error),
            error);
    }

    private static PowerActionResult ExecuteRestart()
    {
        if (ExitWindowsEx(EwxReboot, PlannedShutdownReason))
        {
            return CreateResult(PowerAction.Restart, PowerActionOutcome.Started, 0);
        }

        var error = Marshal.GetLastWin32Error();
        return CreateResult(
            PowerAction.Restart,
            PowerActionRules.ClassifyWin32Error(PowerAction.Restart, error),
            error);
    }

    private static PowerActionResult ExecuteSleep()
    {
        // SetSuspendState blocks synchronously until the system resumes from sleep.
        if (SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false))
        {
            return CreateResult(PowerAction.Sleep, PowerActionOutcome.Started, 0);
        }

        var error = Marshal.GetLastWin32Error();
        return CreateResult(
            PowerAction.Sleep,
            PowerActionRules.ClassifyWin32Error(PowerAction.Sleep, error),
            error);
    }

    private static PowerActionResult CreateResult(PowerAction action, PowerActionOutcome outcome, int win32Error) =>
        new(action, outcome, win32Error, PowerActionRules.Describe(action, outcome, win32Error));

    private static SystemPowerSnapshot ReadSystemPowerSnapshot()
    {
        var hasCaps = GetPwrCapabilities(out var caps);
        var supportsLegacySleep = hasCaps && (caps.SystemS1 != 0 || caps.SystemS2 != 0 || caps.SystemS3 != 0);
        var supportsModernStandby = hasCaps && caps.AoAc != 0;
        var hiberFilePresent = hasCaps && caps.HiberFilePresent != 0;

        var noClose = ReadRegistryDword(Registry.CurrentUser, ExplorerPoliciesSubKey, "NoClose") == 1
            || ReadRegistryDword(Registry.LocalMachine, ExplorerPoliciesSubKey, "NoClose") == 1;

        var sleepBlocked = ReadRegistryDword(Registry.CurrentUser, ExplorerPoliciesSubKey, "ShowSleepOption") == 0
            || ReadRegistryDword(Registry.LocalMachine, MachineExplorerPoliciesSubKey, "ShowSleepOption") == 0;

        var hiberbootEnabled = ReadRegistryDword(Registry.LocalMachine, SessionManagerPowerSubKey, "HiberbootEnabled") == 1;

        return new SystemPowerSnapshot(
            PowerCapabilitiesAvailable: hasCaps,
            SupportsLegacySleep: supportsLegacySleep,
            SupportsModernStandby: supportsModernStandby,
            HiberFilePresent: hiberFilePresent,
            HiberbootEnabled: hiberbootEnabled,
            NoCloseBlocked: noClose,
            SleepBlockedByPolicy: sleepBlocked);
    }

    private static int? ReadRegistryDword(RegistryKey root, string subKey, string valueName)
    {
        try
        {
            using var key = root.OpenSubKey(subKey, writable: false);
            var value = key?.GetValue(valueName);
            return value switch
            {
                int i => i,
                long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
                _ => null
            };
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private readonly record struct SystemPowerSnapshot(
        bool PowerCapabilitiesAvailable,
        bool SupportsLegacySleep,
        bool SupportsModernStandby,
        bool HiberFilePresent,
        bool HiberbootEnabled,
        bool NoCloseBlocked,
        bool SleepBlockedByPolicy);

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryReportingScale
    {
        internal uint Granularity;
        internal uint Capacity;
    }

    // Exact 76-byte layout matching SYSTEM_POWER_CAPABILITIES in Windows SDK winnt.h.
    // Single-byte BOOLEAN fields are declared as byte so the struct stays blittable.
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerCapabilities
    {
        internal byte PowerButtonPresent;
        internal byte SleepButtonPresent;
        internal byte LidPresent;
        internal byte SystemS1;
        internal byte SystemS2;
        internal byte SystemS3;
        internal byte SystemS4;
        internal byte SystemS5;
        internal byte HiberFilePresent;
        internal byte FullWake;
        internal byte VideoDimPresent;
        internal byte ApmPresent;
        internal byte UpsPresent;
        internal byte ThermalControl;
        internal byte ProcessorThrottle;
        internal byte ProcessorMinThrottle;
        internal byte ProcessorMaxThrottle;
        internal byte FastSystemS4;
        internal byte Hiberboot;
        internal byte WakeAlarmPresent;
        internal byte AoAc;
        internal byte DiskSpinDown;
        internal byte HiberFileType;
        internal byte AoAcConnectivitySupported;
        internal byte Spare3_0;
        internal byte Spare3_1;
        internal byte Spare3_2;
        internal byte Spare3_3;
        internal byte Spare3_4;
        internal byte Spare3_5;
        internal byte SystemBatteriesPresent;
        internal byte BatteriesAreShortTerm;
        internal BatteryReportingScale BatteryScale0;
        internal BatteryReportingScale BatteryScale1;
        internal BatteryReportingScale BatteryScale2;
        internal int AcOnLineWake;
        internal int SoftLidWake;
        internal int RtcWake;
        internal int MinDeviceWakeState;
        internal int DefaultLowLatencyWake;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ExitWindowsEx(uint uFlags, uint dwReason);

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool GetPwrCapabilities(out SystemPowerCapabilities systemPowerCapabilities);

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool forceCritical,
        [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);
}
