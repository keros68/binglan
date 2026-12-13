using BingLan.Core.Services;
using Microsoft.Win32;

namespace BingLan.App.Services;

/// <summary>
/// The app's single per-user startup entry under the current user's Run key. No
/// administrator rights, scheduled task or second resident process are involved.
/// </summary>
internal sealed class StartupRegistration(RegistryKey currentUser, string executablePath, bool canModify)
{
    internal const string ValueName = "BingLan";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private readonly string _executablePath = executablePath;
    private readonly string _command = SingleInstanceActivationRules.BuildStartupCommand(executablePath);

    internal bool CanModify { get; } = canModify;

    // An inaccessible key is different from a disabled entry. Never infer a choice from it.
    internal bool? IsEnabled() => ReadStatus().Enabled;

    internal (bool? Enabled, bool HasExistingChoice) ReadStatus()
    {
        try
        {
            var status = ReadStatusCore();
            return (status.Enabled, status.HasExistingChoice);
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            StartupLog.Write($"无法读取开机启动状态（{exception.GetType().Name}）");
            return (null, true);
        }
    }

    private bool ReadEnabled() => ReadStatusCore().Enabled;

    private (bool Enabled, bool HasExistingChoice) ReadStatusCore()
    {
        using var key = currentUser.OpenSubKey(RunKeyPath);
        var value = key?.GetValue(ValueName);
        using var approvedKey = currentUser.OpenSubKey(StartupApprovedRunKeyPath);
        var approved = approvedKey?.GetValue(ValueName);
        var disabled = approved is byte[] { Length: > 0 } status && (status[0] & 1) != 0;
        return (value is string command
            && SingleInstanceActivationRules.MatchesStartupCommand(command, _executablePath) && !disabled,
            value is not null || approved is not null);
    }

    private bool IsDisabledByWindows()
    {
        // Task Manager / Windows Settings disable startup entries via StartupApproved\Run
        // (odd low bit such as 0x01/0x03/0x05) without deleting the Run value itself.
        using var approvedKey = currentUser.OpenSubKey(StartupApprovedRunKeyPath);
        return approvedKey?.GetValue(ValueName) is byte[] { Length: > 0 } status
            && (status[0] & 1) != 0;
    }

    /// <summary>
    /// Upgrades an existing enabled legacy entry ("BingLan.exe") to include "--startup"
    /// without altering disabled entries or StartupApproved state.
    /// </summary>
    internal void UpgradeLegacyCommandIfEnabled()
    {
        if (!CanModify)
        {
            return;
        }

        try
        {
            using var current = currentUser.OpenSubKey(RunKeyPath);
            if (!SingleInstanceActivationRules.IsLegacyStartupCommand(current?.GetValue(ValueName) as string, _executablePath)
                || IsDisabledByWindows())
            {
                return;
            }

            using var key = currentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key?.GetValue(ValueName) is string value
                && SingleInstanceActivationRules.IsLegacyStartupCommand(value, _executablePath))
            {
                key.SetValue(ValueName, _command, RegistryValueKind.String);
            }
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            System.Diagnostics.Debug.WriteLine($"更新旧版开机启动参数失败：{exception}");
        }
    }

    internal bool TrySetEnabled(bool enabled)
    {
        if (!CanModify)
        {
            return false;
        }

        try
        {
            if (ReadEnabled() == enabled)
            {
                return true;
            }

            if (enabled)
            {
                var disabled = IsDisabledByWindows();
                using var key = currentUser.CreateSubKey(RunKeyPath);
                key.SetValue(ValueName, _command, RegistryValueKind.String);
                if (disabled)
                {
                    using var approvedKey = currentUser.OpenSubKey(StartupApprovedRunKeyPath, writable: true);
                    approvedKey?.DeleteValue(ValueName, throwOnMissingValue: false);
                }
            }
            else
            {
                using var key = currentUser.OpenSubKey(RunKeyPath, writable: true);
                if (key?.GetValue(ValueName) is string value
                    && SingleInstanceActivationRules.MatchesStartupCommand(value, _executablePath))
                {
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
                }
            }
            return ReadEnabled() == enabled;
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            StartupLog.Write($"无法更改开机启动设置（{exception.GetType().Name}）");
            return false;
        }
    }

    private static bool IsRegistryFailure(Exception exception) =>
        exception is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException;
}
