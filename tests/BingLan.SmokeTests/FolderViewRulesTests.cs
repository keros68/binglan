using BingLan.Core.Models;
using BingLan.Core.Services;

internal static class FolderViewRulesTests
{
    internal static void Run()
    {
        Check(FolderViewRules.ShouldSkip("desktop.ini", FileAttributes.Normal, isDirectory: false)
            && FolderViewRules.ShouldSkip("Thumbs.db", FileAttributes.Normal, isDirectory: false)
            && FolderViewRules.ShouldSkip("~$合同.docx", FileAttributes.Normal, isDirectory: false)
            && FolderViewRules.ShouldSkip("安装包.exe.crdownload", FileAttributes.Normal, isDirectory: false)
            && FolderViewRules.ShouldSkip("隐藏", FileAttributes.Hidden | FileAttributes.Directory, isDirectory: true)
            && !FolderViewRules.ShouldSkip("报价.xlsx", FileAttributes.Archive, isDirectory: false)
            && !FolderViewRules.ShouldSkip("temp.part", FileAttributes.Directory, isDirectory: true),
            "文件夹收纳盒应跳过隐藏/系统项、desktop.ini、Thumbs.db、~$ 锁文件和下载中的文件，文件夹名不按扩展名跳过");

        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        FolderViewEntry[] entries =
        [
            new("b.txt", @"C:\F\b.txt", false, old.AddDays(3)),
            new("a.txt", @"C:\F\a.txt", false, old.AddDays(1)),
            new("子文件夹", @"C:\F\子文件夹", true, old),
            new("c.txt", @"C:\F\c.txt", false, old.AddDays(2))
        ];
        Check(FolderViewRules.Arrange(entries, newestFirst: false).Select(entry => entry.Name)
                .SequenceEqual(["子文件夹", "a.txt", "b.txt", "c.txt"]),
            "按名称时文件夹在前，其余按名称");
        Check(FolderViewRules.Arrange(entries, newestFirst: true).Select(entry => entry.Name)
                .SequenceEqual(["子文件夹", "b.txt", "c.txt", "a.txt"]),
            "按修改时间时文件夹在前，其余新的在前");
        var many = Enumerable.Range(0, 200).Select(i => new FolderViewEntry($"{i:000}.txt", $@"C:\F\{i:000}.txt", false, old));
        Check(FolderViewRules.Arrange(many, newestFirst: false).Count == FolderViewRules.MaxShown, "最多显示 60 项");

        Check(FolderViewRules.FormatOverflow(5, 5, countCapped: false) is null, "全部显示时不加说明");
        Check(FolderViewRules.FormatOverflow(60, 342, countCapped: false) == "仅显示前 60 项（共 342 项）", "超出时写明总数");
        Check(FolderViewRules.FormatOverflow(60, 1000, countCapped: true) == "仅显示前 60 项（共 1000+ 项）", "数不完时写 1000+");

        var empty = new FileBoxState();
        var filled = new FileBoxState();
        filled.Items.Add(new FileMappingState { Path = @"C:\F\a.txt" });
        Check(FolderViewRules.CanShowFolder(empty) && !FolderViewRules.CanShowFolder(filled)
            && !FolderViewRules.CanShowFolder(new FileBoxState { GroupId = Guid.NewGuid() })
            && !FolderViewRules.CanShowFolder(new FileBoxState { IsUnclaimedDesktop = true }),
            "只有空的独立收纳盒能改为显示文件夹，已有内容的不原地转换");

        var folderBox = new FileBoxState { DesktopCategory = DesktopGroupCategory.Files, CollectFolders = true };
        folderBox.CollectExtensions.Add(".pdf");
        FolderViewRules.ShowFolder(folderBox, @"C:\F\");
        Check(folderBox.SourceFolder == @"C:\F" && folderBox.CollectExtensions.Count == 0 && !folderBox.CollectFolders
            && folderBox.DesktopCategory == DesktopGroupCategory.None && !FileMappingService.HasCollectRules(folderBox),
            "改为文件夹收纳盒后应清掉整理规则");
        var normal = new FileBoxState { DesktopCategory = DesktopGroupCategory.Files };
        var folderWithCategory = new FileBoxState { DesktopCategory = DesktopGroupCategory.Files, SourceFolder = @"C:\G" };
        var tempDirectory = Path.Combine(Path.GetTempPath(), $"BingLan-folder-view-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var report = Path.Combine(tempDirectory, "报告.pdf");
            File.WriteAllText(report, "x");
            var distribution = FileMappingService.Distribute([report], [folderWithCategory, normal]);
            Check(!distribution.ByBox.ContainsKey(folderWithCategory.Id) && distribution.ByBox.ContainsKey(normal.Id),
                "自动整理不得把桌面文件放进文件夹收纳盒");
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
        Check(FolderViewRules.TitleFor(@"D:\项目\YN\") == "YN" && FolderViewRules.TitleFor(@"D:\") == @"D:\",
            "新文件夹收纳盒以文件夹名为标题，磁盘根目录用盘符");

        var json = System.Text.Json.JsonSerializer.Serialize(new FileBoxState());
        Check(!json.Contains("SourceFolder", StringComparison.Ordinal), "普通收纳盒不写入文件夹字段，老配置结构不变");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
