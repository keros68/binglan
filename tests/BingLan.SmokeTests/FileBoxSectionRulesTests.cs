using BingLan.Core.Models;

internal static class FileBoxSectionRulesTests
{
    internal static void Run()
    {
        var a = new FileBoxState { Title = "a" };
        var b = new FileBoxState { Title = "b" };
        FileBoxGroupRules.Merge([b], [a]);
        Check(a.GroupLayout == FileBoxGroupLayout.Sections && b.GroupLayout == FileBoxGroupLayout.Sections,
            "两个独立收纳盒新合成的分组应默认分区显示");
        Check(FileBoxGroupRules.FormatGroupDisplayTitle([a, b]).EndsWith("（分组 · 2 个分区）", StringComparison.Ordinal),
            "分区显示的分组在合并目标里写“个分区”，不写“页”");

        var t1 = new FileBoxState { Title = "旧1" };
        var t2 = new FileBoxState { Title = "旧2" };
        var oldGroup = Guid.NewGuid();
        t1.GroupId = oldGroup;
        t2.GroupId = oldGroup;
        t1.IsActiveTab = true;
        t2.TabOrder = 1;
        var c = new FileBoxState { Title = "c" };
        FileBoxGroupRules.Merge([c], [t1, t2]);
        Check(t1.GroupLayout is null && t2.GroupLayout is null && c.GroupLayout is null,
            "并入已有的旧分组时沿用它的标签页显示，不改老用户的样子");

        a.IsSectionCollapsed = true;
        var remaining = FileBoxGroupRules.Detach(a, [a, b]);
        Check(a.GroupLayout is null && !a.IsSectionCollapsed && b.GroupLayout is null && !b.IsSectionCollapsed,
            "拆开后独立收纳盒不保留分区显示与收起状态");

        var x = new FileBoxState { Title = "x", GroupId = Guid.NewGuid(), GroupLayout = FileBoxGroupLayout.Sections };
        FileBoxGroupRules.NormalizeGroups([x]);
        Check(x.GroupLayout is null && x.GroupId is null, "只剩一个成员的分组恢复为独立收纳盒时清掉分区显示");

        var json = System.Text.Json.JsonSerializer.Serialize(new FileBoxState());
        Check(!json.Contains("GroupLayout", StringComparison.Ordinal) && !json.Contains("IsSectionCollapsed", StringComparison.Ordinal),
            "独立收纳盒不写入分区字段，老配置结构不变");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
