using System.ComponentModel;
using System.Security;
using System.Text;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.Core.Services;
using BingLan.Core.Taskbar;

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

        if (args.Length >= 1
            && string.Equals(args[0], RedirectionGuardRelaunchRules.RestoreTaskbarGuardSwitch, StringComparison.OrdinalIgnoreCase))
        {
            var known = args.Length >= 2 ? TryDecodeHexJournal(args[1]) : null;
            return TaskbarFullHideRecovery.Restore(known, attempts: 30) ? 0 : 1;
        }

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

    private static TaskbarFullHideJournal? TryDecodeHexJournal(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || (hex.Length & 1) != 0 || hex.Length > 131072)
        {
            return null;
        }

        try
        {
            var bytes = Convert.FromHexString(hex);
            return TaskbarFullHideJournal.Parse(Encoding.UTF8.GetString(bytes));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
