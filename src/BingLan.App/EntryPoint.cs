using BingLan.App.Taskbar;

namespace BingLan.App;

internal static class EntryPoint
{
    [STAThread]
    internal static int Main(string[] args)
    {
        if (string.Equals(System.IO.Path.GetFileName(Environment.ProcessPath), TaskbarFullHideRecovery.GuardImageName,
                StringComparison.OrdinalIgnoreCase))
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
}
