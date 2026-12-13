using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.SmokeTests;

/// <summary>Renaming originals from a file box: name rules, the disk rename and mapping updates.</summary>
public static class OriginalFileRenameTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void Run()
    {
        TestNameRules();
        TestBlocks();
        TestDiskRenameAndMappings();
        TestExternalRenames();
    }

    private static void TestExternalRenames()
    {
        IReadOnlyList<(string, string)> Resolve(string[] onDisk, string[] mapped, params (string, string)[] renames)
        {
            var disk = onDisk.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return OriginalFileRenameRules.ResolveExternalRenames(renames, mapped, disk.Contains);
        }

        var plain = Resolve([@"C:\D\新.txt"], [@"C:\D\旧.txt"], (@"C:\D\旧.txt", @"C:\D\新.txt"));
        Assert(plain.SequenceEqual([(@"C:\D\旧.txt", @"C:\D\新.txt")]), "外部改名应把映射指向新名字");

        var chain = Resolve([@"C:\D\c.txt"], [@"C:\D\a.txt"],
            (@"C:\D\a.txt", @"C:\D\b.txt"), (@"C:\D\b.txt", @"C:\D\c.txt"));
        Assert(chain.SequenceEqual([(@"C:\D\a.txt", @"C:\D\c.txt")]), "连续改名应跟到最后的名字");

        // Word 安全保存：原件改成临时名，新副本改回原名，临时文件随后删除。
        var office = Resolve([@"C:\D\报告.docx"], [@"C:\D\报告.docx"],
            (@"C:\D\报告.docx", @"C:\D\~WRL0001.tmp"), (@"C:\D\~WRD0002.tmp", @"C:\D\报告.docx"));
        Assert(office.Count == 0, "Office 安全保存后原路径仍在，映射不应改到临时文件");
        var officeBeforeCleanup = Resolve([@"C:\D\报告.docx", @"C:\D\~WRL0001.tmp"], [@"C:\D\报告.docx"],
            (@"C:\D\报告.docx", @"C:\D\~WRL0001.tmp"), (@"C:\D\~WRD0002.tmp", @"C:\D\报告.docx"));
        Assert(officeBeforeCleanup.Count == 0, "临时文件尚未删除时也不应改映射");

        var folder = Resolve([@"C:\D\新文件夹", @"C:\D\新文件夹\x.txt"], [@"C:\D\旧文件夹\x.txt", @"C:\D\旧文件夹\"],
            (@"C:\D\旧文件夹", @"C:\D\新文件夹"));
        Assert(folder.Count == 2
            && folder.Contains((@"C:\D\旧文件夹", @"C:\D\新文件夹"))
            && folder.Contains((@"C:\D\旧文件夹\x.txt", @"C:\D\新文件夹\x.txt")),
            "文件夹改名应同时带上文件夹本身和其中被收纳的项目");

        var caseOnly = Resolve([@"C:\D\Readme.txt"], [@"C:\D\readme.txt"], (@"C:\D\readme.txt", @"C:\D\Readme.txt"));
        Assert(caseOnly.SequenceEqual([(@"C:\D\readme.txt", @"C:\D\Readme.txt")]), "只改大小写也应更新映射");

        var vanished = Resolve([], [@"C:\D\a.txt"], (@"C:\D\a.txt", @"C:\D\b.txt"));
        Assert(vanished.Count == 0, "改名后又被删除时不应改映射，留给失效清理");

        // 第二次改名落在取出第一批与核对磁盘之间：a→b 被取出时 b 已改成 c。
        (string, string)[] firstBatch = [(@"C:\D\a.txt", @"C:\D\b.txt")];
        var onDiskNow = new HashSet<string>([@"C:\D\c.txt"], StringComparer.OrdinalIgnoreCase);
        var early = OriginalFileRenameRules.ResolveExternalRenames(firstBatch, [@"C:\D\a.txt", @"C:\D\无关.txt"],
            onDiskNow.Contains, out var unfinished);
        Assert(early.Count == 0 && unfinished.SequenceEqual([@"C:\D\a.txt"]),
            $"改名链终点尚不存在时应标为未完成而不是丢弃，实际 {string.Join("、", unfinished)}");
        var carried = OriginalFileRenameRules.ResolveExternalRenames(
            [.. firstBatch, (@"C:\D\b.txt", @"C:\D\c.txt")], [@"C:\D\a.txt"], onDiskNow.Contains, out unfinished);
        Assert(carried.SequenceEqual([(@"C:\D\a.txt", @"C:\D\c.txt")]) && unfinished.Count == 0,
            "带入下一批后应跟到最后的名字");
        // 按协调器的做法连续处理几批改名：改好的映射写回，未完成的记下已走到的名字，下一批从那里接着跟。
        var mappedNow = new List<string>();
        var ends = (IReadOnlyDictionary<string, string>)new Dictionary<string, string>();
        var disk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Batch(params (string, string)[] renames)
        {
            var rewrites = OriginalFileRenameRules.ResolveExternalRenames(renames, mappedNow, ends, disk.Contains, out var left);
            foreach (var (from, to) in rewrites)
            {
                mappedNow[mappedNow.FindIndex(path => string.Equals(path, from, StringComparison.OrdinalIgnoreCase))] = to;
            }
            ends = left;
        }

        // 已改好的映射不得重放旧改名：d→b 完成、x→y 未完成；之后 b 改成 e，旧的 b→c 不能把映射带到 c。
        mappedNow.AddRange([@"C:\D\d.txt", @"C:\D\x.txt"]);
        disk.UnionWith([@"C:\D\b.txt", @"C:\D\c.txt"]);
        Batch((@"C:\D\a.txt", @"C:\D\b.txt"), (@"C:\D\b.txt", @"C:\D\c.txt"),
            (@"C:\D\d.txt", @"C:\D\b.txt"), (@"C:\D\x.txt", @"C:\D\y.txt"));
        Assert(mappedNow[0] == @"C:\D\b.txt" && ends.ContainsKey(@"C:\D\x.txt"), "第一批应改好 d→b，x 标为未完成");
        disk.ExceptWith([@"C:\D\b.txt"]);
        disk.Add(@"C:\D\e.txt");
        Batch((@"C:\D\b.txt", @"C:\D\e.txt"));
        Assert(mappedNow[0] == @"C:\D\e.txt", $"已改好的映射只应跟随新改名到 e，实际 {mappedNow[0]}");

        // 中途才变成未完成的映射也不得重放更早的改名：e→f→g 连续改名，这一批只看到 e→f。
        disk.ExceptWith([@"C:\D\e.txt"]);
        disk.Add(@"C:\D\g.txt");
        Batch((@"C:\D\e.txt", @"C:\D\f.txt"));
        Assert(mappedNow[0] == @"C:\D\e.txt" && ends.TryGetValue(@"C:\D\e.txt", out var reached) && reached == @"C:\D\f.txt",
            "终点尚不存在时应记下已走到 f");
        Batch((@"C:\D\f.txt", @"C:\D\g.txt"));
        Assert(mappedNow[0] == @"C:\D\g.txt" && !ends.ContainsKey(@"C:\D\e.txt"),
            $"下一批应从 f 接着跟到 g，实际 {mappedNow[0]}");

        // 一批里改名很多时也不会丢掉链头：a→b 后跟大量无关改名，b→c 下一批才到。
        mappedNow.Clear();
        mappedNow.Add(@"C:\E\a.txt");
        disk.Clear();
        disk.Add(@"C:\E\c.txt");
        ends = new Dictionary<string, string>();
        Batch([(@"C:\E\a.txt", @"C:\E\b.txt"), .. Enumerable.Range(0, 1200).Select(n => ($@"C:\E\无关{n}.txt", $@"C:\E\无关{n}-新.txt"))]);
        Batch((@"C:\E\b.txt", @"C:\E\c.txt"));
        Assert(mappedNow[0] == @"C:\E\c.txt", $"大批改名后仍应跟到最后的名字，实际 {mappedNow[0]}");

        // 文件夹与里面的文件同批改名：走真实回写流程，里面的文件要跟到新名字，不能被文件夹改写成旧文件名。
        var folderBox = new FileBoxState();
        folderBox.Items.Add(new FileMappingState { Path = @"C:\F\A" });
        folderBox.AutoCollectExcludedPaths.Add(@"C:\F\A\x.txt");
        var folderDisk = new HashSet<string>([@"C:\F\B", @"C:\F\B\y.txt"], StringComparer.OrdinalIgnoreCase);
        (string, string)[] folderBatch = [(@"C:\F\A", @"C:\F\B"), (@"C:\F\B\x.txt", @"C:\F\B\y.txt")];
        var folderRewrites = OriginalFileRenameRules.ResolveExternalRenames(folderBatch,
            [@"C:\F\A", @"C:\F\A\x.txt"], new Dictionary<string, string>(), folderDisk.Contains, out var folderLeft);
        OriginalFileRenameRules.ApplyExternalRenames([folderBox], folderRewrites);
        Assert(folderBox.Items.Single().Path == @"C:\F\B"
            && folderBox.AutoCollectExcludedPaths.SequenceEqual([@"C:\F\B\y.txt"]) && folderLeft.Count == 0,
            $"文件夹与里面文件同批改名后应分别跟到 B 与 B\\y.txt，实际 {string.Join("、", folderBox.AutoCollectExcludedPaths)}");

        var guarded = new FileBoxState
        {
            Items = [new() { Path = @"C:\F\A" }, new() { Path = @"C:\F\A\x.txt" },
                new() { Path = @"C:\F\A\y.txt" }, new() { Path = @"C:\F\B\y.txt" }],
            AutoCollectExcludedPaths = [@"C:\F\A\x.txt", @"C:\F\A\z.txt"]
        };
        var pendingPaths = new HashSet<string>([@"C:\F\A\X.txt", @"C:\F\B\y.txt"], StringComparer.OrdinalIgnoreCase);
        OriginalFileRenameRules.ApplyExternalRenames([guarded], [(@"C:\F\A", @"C:\F\B")], pendingPaths);
        Assert(guarded.Items.Select(item => item.Path).SequenceEqual(
                [@"C:\F\B", @"C:\F\A\x.txt", @"C:\F\A\y.txt", @"C:\F\B\y.txt"])
            && guarded.AutoCollectExcludedPaths.SequenceEqual([@"C:\F\A\x.txt", @"C:\F\B\z.txt"]),
            "父目录改名应保留待核对的来源、目标与排除记录，其他路径正常跟随");

        // 跨批：里面的文件这批还没到终点，未完成记录的键要随文件夹一起移动，下一批才能接上。
        folderBox.Items[0].Path = @"C:\G\A";
        folderBox.AutoCollectExcludedPaths.Clear();
        folderBox.AutoCollectExcludedPaths.Add(@"C:\G\A\x.txt");
        folderDisk = new HashSet<string>([@"C:\G\B", @"C:\G\B\z.txt"], StringComparer.OrdinalIgnoreCase);
        var crossRewrites = OriginalFileRenameRules.ResolveExternalRenames(
            [(@"C:\G\A", @"C:\G\B"), (@"C:\G\B\x.txt", @"C:\G\B\y.txt")],
            [@"C:\G\A", @"C:\G\A\x.txt"], new Dictionary<string, string>(), folderDisk.Contains, out var crossLeft);
        OriginalFileRenameRules.ApplyExternalRenames([folderBox], crossRewrites);
        var crossEnds = OriginalFileRenameRules.MoveKeys(crossLeft, crossRewrites);
        Assert(crossEnds.TryGetValue(@"C:\G\B\x.txt", out var crossEnd) && crossEnd == @"C:\G\B\y.txt",
            "未完成记录的键应随文件夹移到 B\\x.txt");
        var crossNext = OriginalFileRenameRules.ResolveExternalRenames([(@"C:\G\B\y.txt", @"C:\G\B\z.txt")],
            [@"C:\G\B", .. folderBox.AutoCollectExcludedPaths], crossEnds, folderDisk.Contains, out _);
        OriginalFileRenameRules.ApplyExternalRenames([folderBox], crossNext);
        Assert(folderBox.AutoCollectExcludedPaths.SequenceEqual([@"C:\G\B\z.txt"]),
            $"下一批应接着跟到 B\\z.txt，实际 {string.Join("、", folderBox.AutoCollectExcludedPaths)}");

        // 续查次数按路径各算各的：旧链用完次数后，新出现的未完成链仍受保护。
        var rounds = (IReadOnlyDictionary<string, int>)new Dictionary<string, int>();
        for (var i = 0; i < OriginalFileRenameRules.MaxRenameCarryRounds; i++)
        {
            rounds = OriginalFileRenameRules.NextCarryRounds(rounds, [@"C:\D\旧.txt"]);
        }
        Assert(rounds.ContainsKey(@"C:\D\旧.txt"), "未超过上限时旧链应继续受保护");
        rounds = OriginalFileRenameRules.NextCarryRounds(rounds, [@"C:\D\旧.txt", @"C:\D\新.txt"]);
        Assert(!rounds.ContainsKey(@"C:\D\旧.txt") && rounds[@"C:\D\新.txt"] == 1,
            "旧链超过上限后交给失效清理，新链应从第 1 轮开始受保护");
        Assert(OriginalFileRenameRules.NextCarryRounds(rounds, []).Count == 0, "没有未完成路径时不再带入");

        OriginalFileRenameRules.ResolveExternalRenames([(@"C:\D\Readme.txt", @"C:\D\README.txt")], [@"C:\D\Readme.txt"],
            _ => false, out unfinished);
        Assert(unfinished.Count == 0, "只改大小写不应标为未完成");
        var unrelated = Resolve([@"C:\D\b.txt"], [@"C:\D\other.txt"], (@"C:\D\a.txt", @"C:\D\b.txt"));
        Assert(unrelated.Count == 0, "与映射无关的改名不应产生改写");
        var echo = Resolve([@"C:\D\b.txt"], [@"C:\D\b.txt"], (@"C:\D\a.txt", @"C:\D\b.txt"));
        Assert(echo.Count == 0, "应用内改名已改写映射后，监视到的同一改名不应再改动");

        var box = new FileBoxState();
        box.Items.Add(new FileMappingState { Path = @"C:\D\旧.txt", Title = "自定义", Order = 3 });
        foreach (var (oldPath, newPath) in plain)
        {
            OriginalFileRenameRules.RewritePaths([box], oldPath, newPath);
        }
        Assert(box.Items.Single() is { Path: @"C:\D\新.txt", Order: 3 }, "外部改名应保留原盒子与排序位置");
    }

    private static void TestNameRules()
    {
        var doc = OriginalFileRenameRules.SplitName(@"C:\D\报告 v2.docx", isDirectory: false);
        Assert(doc is { Editable: "报告 v2.docx", HiddenSuffix: "", SelectLength: 5 }, "普通文件应编辑完整文件名并只选中扩展名前的部分");
        var shortcut = OriginalFileRenameRules.SplitName(@"C:\D\微信.lnk", isDirectory: false);
        Assert(shortcut is { Editable: "微信", HiddenSuffix: ".lnk", SelectLength: 2 }, "快捷方式应隐藏 .lnk 后缀");
        var folder = OriginalFileRenameRules.SplitName(@"C:\D\项目.备份\", isDirectory: true);
        Assert(folder is { Editable: "项目.备份", HiddenSuffix: "", SelectLength: 5 }, "文件夹应整名编辑");

        Assert(OriginalFileRenameRules.BuildTargetPath(@"C:\D\微信.lnk", " 聊天 ", ".lnk", out var error) == @"C:\D\聊天.lnk"
            && error is null, "快捷方式改名应补回后缀并去掉首尾空格");
        Assert(OriginalFileRenameRules.BuildTargetPath(@"C:\D\a.txt", "a.txt", "", out error) is null && error is null,
            "名称未变时不应改名也不报错");
        Assert(OriginalFileRenameRules.BuildTargetPath(@"C:\D\a.txt", "A.txt", "", out error) == @"C:\D\A.txt",
            "只改大小写应视为改名");
        foreach (var bad in new[] { "", "   ", "a/b", "a:b", "a?.txt", "x.", "CON", "nul.txt", "Com1.log" })
        {
            Assert(OriginalFileRenameRules.BuildTargetPath(@"C:\D\a.txt", bad, "", out error) is null && error is not null,
                $"非法名称“{bad}”应被拒绝并给出原因");
        }
        Assert(OriginalFileRenameRules.BuildTargetPath(@"C:\D\a.txt", "console.txt", "", out error) is not null,
            "只有与保留名完全相同的名称才拒绝");
        Assert(OriginalFileRenameRules.BuildTargetPath(@"C:\D\a.txt", new string('x', 256), "", out error) is null && error is not null,
            "超长名称应被拒绝");
    }

    private static void TestBlocks()
    {
        var protectedFolders = new[] { @"C:\Users\me\Desktop", @"C:\Users\me" };
        Assert(OriginalFileRenameRules.Check("shell:MyComputerFolder", exists: true, protectedFolders) == OriginalFileRenameBlock.ShellEntry,
            "系统入口不能重命名");
        Assert(OriginalFileRenameRules.Check(@"C:\Users\me\Desktop\a.txt", exists: false, protectedFolders) == OriginalFileRenameBlock.Missing,
            "失效项不能重命名");
        Assert(OriginalFileRenameRules.Check(@"D:\", exists: true, protectedFolders) == OriginalFileRenameBlock.ProtectedLocation,
            "磁盘根目录不能重命名");
        Assert(OriginalFileRenameRules.Check(@"C:\Users\me\Desktop", exists: true, protectedFolders) == OriginalFileRenameBlock.ProtectedLocation,
            "桌面文件夹本身不能重命名");
        Assert(OriginalFileRenameRules.Check(@"C:\Users\me\Desktop\a.txt", exists: true, protectedFolders) == OriginalFileRenameBlock.None,
            "桌面上的文件可以重命名");
        Assert(OriginalFileRenameRules.Check(@"\\server\share\a.txt", exists: true, protectedFolders) == OriginalFileRenameBlock.None,
            "网络位置上的文件可以重命名");
    }

    private static void TestDiskRenameAndMappings()
    {
        var root = Path.Combine(Path.GetTempPath(), "BingLan-Verify", $"rename-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "旧名.txt");
            File.WriteAllText(file, "内容");
            var work = Path.Combine(root, "Work");
            var workshop = Path.Combine(root, "Workshop");
            Directory.CreateDirectory(work);
            Directory.CreateDirectory(workshop);
            var inner = Path.Combine(work, "inner.md");
            File.WriteAllText(inner, "x");
            var taken = Path.Combine(root, "已有.txt");
            File.WriteAllText(taken, "别动");

            var boxA = new FileBoxState();
            var fileMapping = new FileMappingState { Path = file, Title = "误改的显示名" };
            var workMapping = new FileMappingState { Path = work };
            boxA.Items.AddRange([fileMapping, workMapping]);
            var boxB = new FileBoxState();
            var innerMapping = new FileMappingState { Path = inner, Title = "保留" };
            var workshopMapping = new FileMappingState { Path = workshop };
            boxB.Items.AddRange([innerMapping, workshopMapping]);
            boxB.AutoCollectExcludedPaths.Add(file);

            // File rename.
            var newFile = Path.Combine(root, "新名.txt");
            Assert(OriginalFileRenameRules.Rename(file, newFile) == OriginalFileRenameResult.Renamed
                && File.Exists(newFile) && !File.Exists(file) && File.ReadAllText(newFile) == "内容", "文件应在磁盘上改名且内容不变");
            Assert(OriginalFileRenameRules.RewritePaths([boxA, boxB], file, newFile) == 1, "只应改写一个映射");
            Assert(fileMapping.Path == newFile && fileMapping.Title is null, "被改名的映射应指向新路径并显示新名称");
            Assert(boxB.AutoCollectExcludedPaths.Single() == newFile, "不自动收纳的路径也应跟随改名");

            // Name taken: nothing moves, nothing is overwritten.
            Assert(OriginalFileRenameRules.Rename(newFile, taken) == OriginalFileRenameResult.NameTaken
                && File.ReadAllText(taken) == "别动" && File.Exists(newFile), "同名项目已存在时不应改名或覆盖");

            // Folder rename: mappings inside follow, a sibling with the same prefix does not.
            var project = Path.Combine(root, "Project");
            Assert(OriginalFileRenameRules.Rename(work, project) == OriginalFileRenameResult.Renamed && Directory.Exists(project),
                "文件夹应在磁盘上改名");
            Assert(OriginalFileRenameRules.RewritePaths([boxA, boxB], work, project) == 2, "文件夹及其中的映射都应改写");
            Assert(workMapping.Path == project, "文件夹映射应指向新路径");
            Assert(innerMapping.Path == Path.Combine(project, "inner.md") && innerMapping.Title == "保留"
                && File.Exists(innerMapping.Path), "其他收纳盒中文件夹内的映射应跟随且保留其显示名称");
            Assert(workshopMapping.Path == workshop, "名称前缀相同的同级文件夹不应被改写");

            // Case-only renames for a file and a folder.
            var upperFile = Path.Combine(root, "新名.TXT");
            Assert(OriginalFileRenameRules.Rename(newFile, upperFile) == OriginalFileRenameResult.Renamed
                && Directory.GetFiles(root, "新名.*").Single() == upperFile, "文件只改大小写应生效");
            var upperFolder = Path.Combine(root, "PROJECT");
            Assert(OriginalFileRenameRules.Rename(project, upperFolder) == OriginalFileRenameResult.Renamed
                && Directory.GetDirectories(root, "project").Single() == upperFolder
                && File.Exists(Path.Combine(upperFolder, "inner.md")), "文件夹只改大小写应生效且内容保留");
            Assert(Directory.GetDirectories(root).Length == 2, "只改大小写不应留下临时文件夹");

            // Case-only folder rename whose second step fails: the folder goes back to its name.
            var keep = Path.Combine(root, "Keep");
            Directory.CreateDirectory(keep);
            File.WriteAllText(Path.Combine(keep, "k.txt"), "k");
            var calls = 0;
            void FailSecondMove(string from, string to)
            {
                if (++calls == 2)
                {
                    throw new IOException("目标被占用");
                }
                Directory.Move(from, to);
            }
            Assert(OriginalFileRenameRules.Rename(keep, Path.Combine(root, "KEEP"), FailSecondMove, out var stranded)
                    == OriginalFileRenameResult.Failed && stranded is null,
                "第二步失败应报告失败并已改回");
            Assert(Directory.GetDirectories(root, "keep").Single() == keep && File.Exists(Path.Combine(keep, "k.txt")),
                "第二步失败后文件夹应恢复原名且内容保留");
            Assert(!Directory.GetDirectories(root).Any(dir => Path.GetFileName(dir).Contains("~bl")), "不应留下临时文件夹");

            // Second step and the move back both fail: the caller learns where the folder is.
            calls = 0;
            void FailAfterFirstMove(string from, string to)
            {
                if (++calls >= 2)
                {
                    throw new IOException("被占用");
                }
                Directory.Move(from, to);
            }
            Assert(OriginalFileRenameRules.Rename(keep, Path.Combine(root, "KEEP"), FailAfterFirstMove, out stranded)
                    == OriginalFileRenameResult.Failed && stranded is not null && Directory.Exists(stranded),
                "改回也失败时应告知文件夹当前所在的临时名");
            Directory.Move(stranded!, keep);

            // A box that already maps the new path keeps only the renamed mapping.
            var gone = Path.Combine(root, "后来的名字.txt");
            var source2 = Path.Combine(root, "先前.txt");
            File.WriteAllText(source2, "s");
            var boxC = new FileBoxState();
            var staleMapping = new FileMappingState { Path = gone };
            var liveMapping = new FileMappingState { Path = source2 };
            boxC.Items.AddRange([staleMapping, liveMapping]);
            boxC.AutoCollectExcludedPaths.AddRange([gone, source2]);
            Assert(OriginalFileRenameRules.Rename(source2, gone) == OriginalFileRenameResult.Renamed, "改成失效项的名字应可改名");
            OriginalFileRenameRules.RewritePaths([boxC], source2, gone);
            Assert(boxC.Items.Count == 1 && ReferenceEquals(boxC.Items[0], liveMapping) && liveMapping.Path == gone,
                "同一收纳盒应只保留刚改名的那条映射");
            Assert(boxC.AutoCollectExcludedPaths.Count == 1 && boxC.AutoCollectExcludedPaths[0] == gone,
                "不自动收纳记录应去重");

            // A stale folder mapping saved with a trailing separator is the same entry.
            var oldDir = Path.Combine(root, "旧目录");
            var newDir = Path.Combine(root, "新目录");
            Directory.CreateDirectory(oldDir);
            var boxD = new FileBoxState();
            var staleDir = new FileMappingState { Path = newDir + Path.DirectorySeparatorChar };
            var liveDir = new FileMappingState { Path = oldDir };
            boxD.Items.AddRange([staleDir, liveDir]);
            boxD.AutoCollectExcludedPaths.AddRange([newDir + Path.DirectorySeparatorChar, oldDir]);
            Assert(OriginalFileRenameRules.Rename(oldDir, newDir) == OriginalFileRenameResult.Renamed, "文件夹应可改名");
            OriginalFileRenameRules.RewritePaths([boxD], oldDir, newDir);
            Assert(boxD.Items.Count == 1 && ReferenceEquals(boxD.Items[0], liveDir),
                "末尾带分隔符的同一路径也应去重");
            Assert(boxD.AutoCollectExcludedPaths.Count == 1, "末尾带分隔符的不自动收纳记录也应去重");

            // A source that vanished reports failure.
            Assert(OriginalFileRenameRules.Rename(Path.Combine(root, "不存在.txt"), Path.Combine(root, "x.txt")) == OriginalFileRenameResult.Failed,
                "原文件不存在时应失败");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
