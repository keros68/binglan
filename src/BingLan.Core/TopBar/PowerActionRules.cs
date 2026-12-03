namespace BingLan.Core.TopBar;

public enum PowerAction
{
    Sleep = 0,
    Restart = 1,
    Shutdown = 2
}

public enum PowerActionOutcome
{
    Started = 0,
    Unsupported = 1,
    BlockedByPolicy = 2,
    PrivilegeMissing = 3,
    Failed = 4
}

public readonly record struct PowerActionResult(
    PowerAction Action,
    PowerActionOutcome Outcome,
    int Win32Error,
    string Message);

public readonly record struct PowerCapabilities(
    bool CanSleep,
    bool SleepIsModernStandby,
    bool CanShutdown,
    string? ShutdownDisabledReason = null,
    string? SleepDisabledReason = null);

public enum PowerConfirmPhase
{
    Idle = 0,
    Armed = 1,
    Executing = 2
}

public enum PowerConfirmDecisionKind
{
    Ignored = 0,
    Armed = 1,
    Execute = 2
}

public readonly record struct PowerConfirmDecision(
    PowerConfirmDecisionKind Kind,
    PowerAction Action);

/// <summary>
/// Pure capability, localization, and error-classification rules for TopBar and Control Center power actions.
/// </summary>
public static class PowerActionRules
{
    public const int ErrorAccessDenied = 5;
    public const int ErrorNotSupported = 50;
    public const int ErrorShutdownInProgress = 1115;
    public const int ErrorShutdownAlreadyScheduled = 1190;
    public const int ErrorNotAllAssigned = 1300;

    public static string ActionLabel(PowerAction action) => action switch
    {
        PowerAction.Sleep => "睡眠",
        PowerAction.Restart => "重启",
        PowerAction.Shutdown => "关机",
        _ => "电源操作"
    };

    public static string ConfirmPromptLabel(PowerAction action) => action switch
    {
        PowerAction.Restart => "再次点击以重启",
        PowerAction.Shutdown => "再次点击以关机",
        _ => ActionLabel(action)
    };

    public static string ExecutingLabel(PowerAction action) => action switch
    {
        PowerAction.Sleep => "正在进入睡眠…",
        PowerAction.Restart => "正在重启…",
        PowerAction.Shutdown => "正在关机…",
        _ => "正在执行…"
    };

    public static bool RequiresConfirmation(PowerAction action) =>
        action is PowerAction.Restart or PowerAction.Shutdown;

    public static bool ShouldUseHybridShutdown(bool hiberbootEnabled, bool hiberFilePresent) =>
        hiberbootEnabled && hiberFilePresent;

    public static PowerActionOutcome ClassifyWin32Error(PowerAction action, int win32Error) => win32Error switch
    {
        ErrorNotSupported => PowerActionOutcome.Unsupported,
        ErrorNotAllAssigned => PowerActionOutcome.PrivilegeMissing,
        _ => PowerActionOutcome.Failed
    };

    public static PowerCapabilities ResolveCapabilities(
        bool powerCapabilitiesAvailable,
        bool supportsLegacySleep,
        bool supportsModernStandby,
        bool blockedNoClose,
        bool sleepBlockedByPolicy)
    {
        var canShutdown = !blockedNoClose;
        var shutdownReason = blockedNoClose ? "关机与重启已被系统策略禁用。" : null;

        bool canSleep;
        string? sleepReason;
        if (sleepBlockedByPolicy)
        {
            canSleep = false;
            sleepReason = "睡眠已被系统策略禁用。";
        }
        else if (!powerCapabilitiesAvailable)
        {
            canSleep = false;
            sleepReason = "未能读取当前设备的睡眠能力。";
        }
        else if (supportsLegacySleep || supportsModernStandby)
        {
            canSleep = true;
            sleepReason = null;
        }
        else
        {
            canSleep = false;
            sleepReason = "当前设备不支持睡眠。";
        }

        return new PowerCapabilities(
            CanSleep: canSleep,
            SleepIsModernStandby: powerCapabilitiesAvailable && supportsModernStandby,
            CanShutdown: canShutdown,
            ShutdownDisabledReason: shutdownReason,
            SleepDisabledReason: sleepReason);
    }

    public static string Describe(PowerAction action, PowerActionOutcome outcome, int win32Error)
    {
        var label = ActionLabel(action);

        if (outcome == PowerActionOutcome.Started)
        {
            return $"Windows 已受理{label}请求。";
        }

        if (outcome == PowerActionOutcome.BlockedByPolicy)
        {
            return win32Error != 0
                ? $"{label}已被系统策略禁用（错误代码 {win32Error}）。"
                : $"{label}已被系统策略禁用。";
        }

        if (outcome == PowerActionOutcome.PrivilegeMissing)
        {
            return win32Error != 0
                ? $"当前账户缺少{label}所需的系统权限（错误代码 {win32Error}）。"
                : $"当前账户缺少{label}所需的系统权限。";
        }

        if (outcome == PowerActionOutcome.Unsupported)
        {
            if (action == PowerAction.Sleep)
            {
                return win32Error != 0
                    ? $"当前设备不支持直接睡眠，可改用系统电源菜单（错误代码 {win32Error}）。"
                    : "当前设备不支持直接睡眠，可改用系统电源菜单。";
            }

            return win32Error != 0
                ? $"当前系统不支持{label}操作（错误代码 {win32Error}）。"
                : $"当前系统不支持{label}操作。";
        }

        return win32Error switch
        {
            ErrorAccessDenied => $"系统拒绝了{label}请求，可能受当前会话或系统策略限制（错误代码 {ErrorAccessDenied}）。",
            ErrorNotAllAssigned => $"当前账户缺少{label}所需的系统权限（错误代码 {ErrorNotAllAssigned}）。",
            ErrorShutdownInProgress => $"系统正在执行其他关机或重启操作，当前{label}请求未提交（错误代码 {ErrorShutdownInProgress}）。",
            ErrorShutdownAlreadyScheduled => $"系统当前已有其他关机或重启计划，为避免冲突未执行{label}（错误代码 {ErrorShutdownAlreadyScheduled}）。",
            ErrorNotSupported => action == PowerAction.Sleep
                ? $"当前设备不支持直接睡眠，可改用系统电源菜单（错误代码 {ErrorNotSupported}）。"
                : $"当前系统不支持{label}操作（错误代码 {ErrorNotSupported}）。",
            0 => $"未能执行{label}，请稍后重试。",
            _ => $"未能执行{label}（系统代码 {win32Error}）。"
        };
    }
}

/// <summary>
/// Pure two-step confirmation state machine for destructive power actions (Restart / Shutdown).
/// Guards against accidental double-clicks (400 ms) and auto-expires unconfirmed arms (4 s).
/// </summary>
public sealed class PowerConfirmStateMachine
{
    public static readonly TimeSpan DefaultDoubleClickGuard = TimeSpan.FromMilliseconds(400);
    public static readonly TimeSpan DefaultArmTimeout = TimeSpan.FromSeconds(4);

    public PowerConfirmStateMachine(
        TimeSpan? doubleClickGuard = null,
        TimeSpan? armTimeout = null)
    {
        var guard = doubleClickGuard ?? DefaultDoubleClickGuard;
        var timeout = armTimeout ?? DefaultArmTimeout;
        if (guard < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(doubleClickGuard), "Double-click guard cannot be negative.");
        }
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(armTimeout), "Arm timeout must be positive.");
        }
        DoubleClickGuard = guard;
        ArmTimeout = timeout;
    }

    public PowerConfirmPhase Phase { get; private set; } = PowerConfirmPhase.Idle;

    public PowerAction? ArmedAction { get; private set; }

    public DateTimeOffset? ArmedAtUtc { get; private set; }

    public PowerAction? ExecutingAction { get; private set; }

    public TimeSpan DoubleClickGuard { get; }

    public TimeSpan ArmTimeout { get; }

    public bool IsArmed(PowerAction action) =>
        Phase == PowerConfirmPhase.Armed && ArmedAction == action;

    public bool IsExpired(DateTimeOffset nowUtc)
    {
        if (Phase != PowerConfirmPhase.Armed || ArmedAtUtc is not { } armedAt)
        {
            return false;
        }

        var elapsed = nowUtc - armedAt;
        return elapsed < TimeSpan.Zero || elapsed >= ArmTimeout;
    }

    public bool ExpireIfDue(DateTimeOffset nowUtc)
    {
        if (!IsExpired(nowUtc))
        {
            return false;
        }

        Phase = PowerConfirmPhase.Idle;
        ArmedAction = null;
        ArmedAtUtc = null;
        return true;
    }

    public PowerConfirmDecision Trigger(PowerAction action, DateTimeOffset nowUtc)
    {
        if (Phase == PowerConfirmPhase.Executing)
        {
            return new PowerConfirmDecision(PowerConfirmDecisionKind.Ignored, action);
        }

        if (!PowerActionRules.RequiresConfirmation(action))
        {
            Phase = PowerConfirmPhase.Executing;
            ExecutingAction = action;
            ArmedAction = null;
            ArmedAtUtc = null;
            return new PowerConfirmDecision(PowerConfirmDecisionKind.Execute, action);
        }

        if (Phase == PowerConfirmPhase.Armed
            && ArmedAction == action
            && ArmedAtUtc is { } armedAt)
        {
            var elapsed = nowUtc - armedAt;
            if (elapsed < TimeSpan.Zero || elapsed >= ArmTimeout)
            {
                ArmedAction = action;
                ArmedAtUtc = nowUtc;
                return new PowerConfirmDecision(PowerConfirmDecisionKind.Armed, action);
            }

            if (elapsed < DoubleClickGuard)
            {
                return new PowerConfirmDecision(PowerConfirmDecisionKind.Ignored, action);
            }

            Phase = PowerConfirmPhase.Executing;
            ExecutingAction = action;
            ArmedAction = null;
            ArmedAtUtc = null;
            return new PowerConfirmDecision(PowerConfirmDecisionKind.Execute, action);
        }

        Phase = PowerConfirmPhase.Armed;
        ArmedAction = action;
        ArmedAtUtc = nowUtc;
        ExecutingAction = null;
        return new PowerConfirmDecision(PowerConfirmDecisionKind.Armed, action);
    }

    public void CompleteExecution()
    {
        if (Phase == PowerConfirmPhase.Executing)
        {
            Reset();
        }
    }

    public void Reset()
    {
        Phase = PowerConfirmPhase.Idle;
        ArmedAction = null;
        ArmedAtUtc = null;
        ExecutingAction = null;
    }
}
