namespace BingLan.Core.Dock;

public enum ElevatedWindowOperation
{
    None = 0,
    RestoreAndFocus = 1,
    Minimize = 2
}

public enum ElevatedHelperDecision
{
    None = 0,
    UseRunningHelper = 1,
    PromptUacAndUseHelper = 2,
    OfferEnableActionInHint = 3
}

public static class ElevatedWindowControlRules
{
    public const string HelperExecutableName = "BingLan.ElevatedWindowHelper.exe";
    public const string PipeNamePrefix = "BingLan.ElevatedWindowHelper.";
    public const uint ProtocolMagic = 0x424C4548u; // 'BLEH'
    public const uint ProtocolVersion = 1u;

    public const string EnableButtonLabel = "允许 Dock 控制管理员窗口";
    public const string RetryAuthorizeButtonLabel = "授权并立即操作";
    public const string HelperMissingMessage = "未找到管理员窗口辅助程序（BingLan.ElevatedWindowHelper.exe），请重新安装或修复冰蓝桌面。";
    public const string HelperStartFailedMessage = "未能启动管理员窗口辅助程序，请从原生任务栏或按 Alt+Tab 切换。";
    public const string HelperOperationFailedMessageSuffix = "（已尝试通过管理员辅助程序操作，但目标窗口仍未响应，请从原生任务栏或按 Alt+Tab 切换。）";

    public static string BuildPipeName(int processId, Guid instanceId) =>
        $"{PipeNamePrefix}{processId}.{instanceId:N}";

    public static bool IsValidPipeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)
            || !name.StartsWith(PipeNamePrefix, StringComparison.Ordinal)
            || name.Length <= PipeNamePrefix.Length
            || name.Length > 128)
        {
            return false;
        }

        foreach (var ch in name)
        {
            var ok = ch is (>= '0' and <= '9')
                or (>= 'a' and <= 'z')
                or (>= 'A' and <= 'Z')
                or '.' or '_' or '-';
            if (!ok)
            {
                return false;
            }
        }
        return true;
    }

    public static ElevatedHelperDecision DecideWhenBlocked(
        bool currentProcessElevated,
        bool settingEnabled,
        bool helperRunning,
        bool uacDeclinedThisSession,
        WindowElevationStatus blockedByElevation,
        ElevatedWindowOperation operation)
    {
        if (currentProcessElevated
            || blockedByElevation == WindowElevationStatus.Normal
            || operation == ElevatedWindowOperation.None)
        {
            return ElevatedHelperDecision.None;
        }

        if (settingEnabled && helperRunning)
        {
            return ElevatedHelperDecision.UseRunningHelper;
        }

        if (settingEnabled && !uacDeclinedThisSession)
        {
            return ElevatedHelperDecision.PromptUacAndUseHelper;
        }

        return ElevatedHelperDecision.OfferEnableActionInHint;
    }

    public static string ActionButtonLabel(bool settingEnabled) =>
        settingEnabled ? RetryAuthorizeButtonLabel : EnableButtonLabel;

    public static string FormatHelperStillBlockedMessage(
        string displayName,
        ElevatedWindowOperation operation)
    {
        var name = string.IsNullOrWhiteSpace(displayName) ? "该应用" : displayName;
        return operation == ElevatedWindowOperation.Minimize
            ? $"管理员辅助程序仍无法最小化 {name}（可能受系统或反作弊保护），请使用该窗口的最小化按钮。"
            : $"管理员辅助程序仍无法切换到 {name}（可能受系统或反作弊保护），请从原生任务栏或按 Alt+Tab 切换。";
    }
}
