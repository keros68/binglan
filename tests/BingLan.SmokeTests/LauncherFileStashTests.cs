using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

public static class LauncherFileStashTests
{
    public static void Run()
    {
        static void Check(bool value) { if (!value) throw new InvalidOperationException("本次文件暂存规则错误"); }
        var stash = new LauncherFileStash();
        var first = Path.Combine(Path.GetTempPath(), "one", "报告.txt");
        var second = Path.Combine(Path.GetTempPath(), "two", "报告.txt");
        Check(stash.Add([first, second]).Added == 2);
        Check(stash.Add([first.ToUpperInvariant(), "relative.txt", ""]).Added == 0);
        Check(stash.Paths.SequenceEqual(new[] { first, second }));
        var directory = Path.GetDirectoryName(first)!;
        Check(stash.Add([directory, directory + Path.DirectorySeparatorChar]) == (1, 1));
        stash.Remove([directory]);
        stash.Remove([first]);
        Check(stash.Paths.Single() == second);
        stash.Clear();
        Check(stash.Paths.Count == 0);
        var paths = Enumerable.Range(0, 140).Select(i => Path.Combine(Path.GetTempPath(), $"stash-{i}.txt"));
        Check(stash.Add(paths) == (LauncherFileStash.MaximumItems, 12));
        Check(stash.Add([first]) == (0, 1));
        Check(stash.Paths.Count == LauncherFileStash.MaximumItems);
        Check(new LauncherFileStash().Paths.Count == 0);
    }
}
