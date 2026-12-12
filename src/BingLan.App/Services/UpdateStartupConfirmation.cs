using BingLan.Core.Services;

namespace BingLan.App.Services;

internal static class UpdateStartupConfirmation
{
    internal static async Task ConfirmAsync(string[] arguments, Task startupTask, Func<bool> isExiting)
    {
        var name = UpdateRecoveryRules.ReadyEventName(arguments);
        if (name is null)
        {
            return;
        }
        try
        {
            await startupTask;
            if (isExiting()) return;
            // The continuation runs on the dispatcher after startup and a short settling period.
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (!isExiting() && EventWaitHandle.TryOpenExisting(name, out var ready))
            {
                using (ready)
                {
                    ready.Set();
                }
                StartupLog.Write("更新后启动已确认");
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write($"无法确认更新后启动：{exception.GetType().Name}");
        }
    }
}
