using BingLan.App.Services;
using BingLan.Core.Services;

namespace BingLan.InformationTests;

internal static class UpdateStartupConfirmationTests
{
    internal static void ConfirmsOnlyAfterStartupTaskCompletes()
    {
        // No WPF windows or installed application are created by this check.
        var name = UpdateRecoveryRules.ReadyEventPrefix + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmation = Task.Run(() => UpdateStartupConfirmation.ConfirmAsync(
            [UpdateRecoveryRules.ReadyArgumentPrefix + name], started.Task, () => false));
        if (ready.WaitOne(100)) throw new InvalidOperationException("启动未完成时不能确认更新");
        started.SetResult();
        if (!confirmation.Wait(TimeSpan.FromSeconds(10)) || !ready.WaitOne(0))
            throw new InvalidOperationException("启动完成后应发送确认");
    }

    internal static void FailedStartupDoesNotConfirm()
    {
        var name = UpdateRecoveryRules.ReadyEventPrefix + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        Task.Run(() => UpdateStartupConfirmation.ConfirmAsync(
            [UpdateRecoveryRules.ReadyArgumentPrefix + name], Task.FromException(new InvalidOperationException("startup failed")), () => false))
            .GetAwaiter().GetResult();
        if (ready.WaitOne(0)) throw new InvalidOperationException("启动失败时不能确认更新");
        UpdateStartupConfirmation.ConfirmAsync([UpdateRecoveryRules.ReadyArgumentPrefix + name], Task.CompletedTask, () => true)
            .GetAwaiter().GetResult();
        if (ready.WaitOne(0)) throw new InvalidOperationException("应用正在退出时不能确认更新");
    }
}
