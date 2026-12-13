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
            [UpdateRecoveryRules.ReadyArgumentPrefix + name], started.Task, () => false, saved: true));
        if (ready.WaitOne(100)) throw new InvalidOperationException("启动未完成时不能确认更新");
        started.SetResult();
        if (!confirmation.Wait(TimeSpan.FromSeconds(10)) || !ready.WaitOne(0))
            throw new InvalidOperationException("启动完成后应发送确认");
    }

    internal static void FailedStartupDoesNotConfirm()
    {
        using var request = new AutoResetEvent(false);
        using var observed = new AutoResetEvent(false);
        var listener = BingLan.App.App.RegisterExitSignal(request, () => observed.Set());
        try
        {
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                request.Set();
                if (!observed.WaitOne(TimeSpan.FromSeconds(5)))
                    throw new InvalidOperationException($"同一实例未收到第 {attempt} 次退出请求");
            }
        }
        finally { listener.Unregister(null); }

        var name = UpdateRecoveryRules.ReadyEventPrefix + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        Task.Run(() => UpdateStartupConfirmation.ConfirmAsync(
            [UpdateRecoveryRules.ReadyArgumentPrefix + name], Task.FromException(new InvalidOperationException("startup failed")), () => false, saved: true))
            .GetAwaiter().GetResult();
        if (ready.WaitOne(0)) throw new InvalidOperationException("启动失败时不能确认更新");
        UpdateStartupConfirmation.ConfirmAsync([UpdateRecoveryRules.ReadyArgumentPrefix + name], Task.CompletedTask, () => true, saved: true)
            .GetAwaiter().GetResult();
        if (ready.WaitOne(0)) throw new InvalidOperationException("应用正在退出时不能确认更新");
        using var failed = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".SaveFailed");
        var blockedStartup = new TaskCompletionSource();
        var confirmation = UpdateStartupConfirmation.ConfirmAsync(
            [UpdateRecoveryRules.ReadyArgumentPrefix + name], blockedStartup.Task, () => false, saved: false);
        if (!confirmation.IsCompletedSuccessfully || ready.WaitOne(0) || !failed.WaitOne(0))
            throw new InvalidOperationException("首次保存失败必须立即通知安装器保留备份，不等启动完成");
    }
}
