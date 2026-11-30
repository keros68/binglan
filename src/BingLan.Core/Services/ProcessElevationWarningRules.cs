using BingLan.Core.Dock;

namespace BingLan.Core.Services;

/// <summary>
/// Decides when BingLan should warn that it is running elevated while Explorer is running
/// at standard privileges, which breaks Explorer drag-and-drop, standard startup entries,
/// and causes launched apps to inherit administrator rights.
/// </summary>
public static class ProcessElevationWarningRules
{
    public const string BannerTitle = "当前正在以管理员身份运行";

    public const string BannerDescription =
        "在管理员模式下，从桌面或资源管理器拖入文件到收纳盒和 Dock 会被系统拦截，普通开机自启可能失效，从冰蓝启动的软件也会继承管理员权限。建议切回普通权限运行。";

    public const string CompatibilityHint =
        "若重开后仍是管理员模式，请右键 BingLan.exe 或快捷方式 →「属性」→「兼容性」，取消勾选「以管理员身份运行此程序」。";

    public const string StartupBalloonTitle = "建议以普通权限运行冰蓝桌面";

    public const string StartupBalloonMessage =
        "当前为管理员模式，文件拖放与开机自启可能受限。可在「设置 → 通用设置」一键以普通权限重启。";

    public const string RestartFailedMessage =
        "无法通过资源管理器以普通权限重开冰蓝。请先退出冰蓝，检查快捷方式或程序属性是否勾选了“以管理员身份运行”，取消后再重新打开。";

    public const string RestartSaveFailedMessage =
        "当前设置未能保存，已取消重启以防丢失修改。请稍后重试或先执行“立即备份”。";

    public const string RestartStillElevatedMessage =
        "新启动的冰蓝仍是管理员模式，未关闭当前实例。请先右键程序或快捷方式 →「属性」→「兼容性」，取消勾选“以管理员身份运行此程序”后再试。";

    public const string RestartUnconfirmedMessage =
        "未能确认普通权限的新实例已启动，已保留当前实例。请手动退出并检查程序属性中的管理员勾选。";

    public static bool ShouldWarnElevatedHost(bool currentProcessElevated, bool explorerElevated) =>
        currentProcessElevated && !explorerElevated;

    public static bool ShouldWarnElevatedHost(bool currentProcessElevated, WindowElevationStatus explorerElevation) =>
        currentProcessElevated && explorerElevation == WindowElevationStatus.Normal;
}
