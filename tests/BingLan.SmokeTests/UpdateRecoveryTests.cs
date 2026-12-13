using BingLan.Core.Services;

internal static class UpdateRecoveryTests
{
    internal static void Run()
    {
        var name = UpdateRecoveryRules.ReadyEventPrefix + new string('a', 64);
        Check(UpdateRecoveryRules.ReadyEventName([UpdateRecoveryRules.ReadyArgumentPrefix + name]) == name,
            "安装器的启动确认事件应通过");
        Check(UpdateRecoveryRules.ReadyEventName(["--update-ready-event=Local\\OtherEvent"]) is null,
            "不能触发其他命名事件");
        Check(UpdateRecoveryRules.ReadyEventName([UpdateRecoveryRules.ReadyArgumentPrefix + name + "x"]) is null,
            "确认名称只允许指定长度的十六进制后缀");
        Check(UpdateRecoveryRules.ExportStatus("startup-unconfirmed\r\n") == "startup-unconfirmed", "导出安装结果");
        Check(UpdateRecoveryRules.ExportStatus("startup-save-failed") == "startup-save-failed", "区分新版首次保存失败");
        Check(UpdateRecoveryRules.ExportStatus("prepare-failed") == "prepare-failed", "区分准备失败与新版启动失败");
        Check(UpdateRecoveryRules.ExportStatus("failed C:\\Users\\Private\\app.exe /secret") == "unavailable",
            "导出不包含安装路径或命令行");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
