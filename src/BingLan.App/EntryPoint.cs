using System.ComponentModel;
using System.Security;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.Core.Services;

namespace BingLan.App;

internal static class EntryPoint
{
    [STAThread]
    internal static int Main(string[] args)
    {
        var isGuardImage = string.Equals(
            System.IO.Path.GetFileName(Environment.ProcessPath),
            TaskbarFullHideRecovery.GuardImageName,
            StringComparison.OrdinalIgnoreCase);

        if (TryRelaunchOutsideRedirectionGuard(args, isGuardImage))
        {
            return 0;
        }

        if (isGuardImage)
        {
            return args switch
            {
                [TaskbarFullHideRecovery.GuardSwitch, var id] when Guid.TryParseExact(id, "N", out var run) =>
                    TaskbarFullHideRecovery.Watch(run),
                ["--restore-taskbar"] => TaskbarFullHideRecovery.Restore(attempts: 30) ? 0 : 1,
                _ => 2
            };
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    private static bool TryRelaunchOutsideRedirectionGuard(string[] args, bool isGuardImage)
    {
        try
        {
            if (!RedirectionGuardRelaunchRules.ShouldRelaunch(
                    ShellParentProcess.IsRedirectionTrustEnforced(),
                    Environment.IsPrivilegedProcess,
                    isGuardImage,
                    args))
            {
                return false;
            }

            var executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                return false;
            }

            var commandLine = RedirectionGuardRelaunchRules.BuildCommandLine(executablePath, args);
            return ShellParentProcess.TryStartWithShellParent(
                executablePath,
                commandLine,
                Environment.CurrentDirectory);
        }
        catch (Exception exception) when (exception is Win32Exception
            or System.IO.IOException
            or UnauthorizedAccessException
            or SecurityException
            or InvalidOperationException)
        {
            StartupLog.WriteCrash("RedirectionGuardRelaunch", exception);
            return false;
        }
    }
}
