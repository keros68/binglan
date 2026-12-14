using BingLan.Core.Taskbar;

namespace BingLan.Core.Models;

/// <summary>
/// The one-time note telling Windows 10 users that the app targets Windows 11. It waits for
/// the first-run guide, and returns on later starts until the user closes it.
/// </summary>
public static class Windows10NoticeRules
{
    public const string Title = "当前系统是 Windows 10";

    public const string Message =
        "冰蓝桌面主要为 Windows 11 开发。在 Windows 10 上可以使用，但部分功能可能异常，不再专门适配。";

    public static bool ShouldShow(AppState state, int windowsBuild) =>
        windowsBuild < TaskbarCompatibility.MinimumWindows11Build
        && state.OnboardingCompleted
        && !state.Windows10NoticeAcknowledged;
}
