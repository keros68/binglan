namespace BingLan.Core.Services;

/// <summary>
/// Isolates individual shutdown and teardown steps so a failure in one cleanup operation
/// never blocks critical recovery steps such as restoring the Windows taskbar or desktop icons.
/// </summary>
public static class TeardownIsolation
{
    public static bool RunStep(string step, Action action, Action<string, Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            action();
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            onError?.Invoke(step, exception);
            return false;
        }
    }

    public static int RunAll(
        IEnumerable<(string Step, Action Action)> steps,
        Action<string, Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var failures = 0;
        foreach (var (step, action) in steps)
        {
            if (!RunStep(step, action, onError))
            {
                failures++;
            }
        }
        return failures;
    }
}
