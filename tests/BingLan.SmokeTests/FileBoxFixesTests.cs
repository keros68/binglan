using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.SmokeTests;

/// <summary>Regression tests for FileBox single-box auto-organize scoping and bounded startup missing-item re-probes.</summary>
public static class FileBoxFixesTests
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
        TestSingleBoxOrganizePlans();
        TestGroupedActiveTabIsolation();
        TestUnconfiguredBoxCleansOnlyOwnGoneMappings();
        TestBoundedStartupMissingReprobes();
    }

    private static void TestSingleBoxOrganizePlans()
    {
        var unclaimed = new FileBoxState { IsUnclaimedDesktop = true };
        var unclaimedPlan = FileMappingService.PlanSingleBoxOrganize(unclaimed);
        Assert(
            unclaimedPlan.Action == SingleBoxOrganizeAction.FullDesktop
            && unclaimedPlan.TargetBoxIds.Count == 0
            && !FileMappingService.HasCollectRules(unclaimed),
            "未归类桌面收纳盒应触发全局整理桌面");

        // Even if a stale rule field somehow exists on an unclaimed box, unclaimed still takes FullDesktop.
        var unclaimedWithStaleRule = new FileBoxState
        {
            IsUnclaimedDesktop = true,
            CollectExtensions = [".pdf"],
            DesktopCategory = DesktopGroupCategory.Files
        };
        Assert(
            FileMappingService.PlanSingleBoxOrganize(unclaimedWithStaleRule).Action == SingleBoxOrganizeAction.FullDesktop
            && !FileMappingService.HasCollectRules(unclaimedWithStaleRule),
            "未归类桌面盒即使存在残留字段也应走全局整理");

        var unconfigured = new FileBoxState { Title = "手动盒" };
        var unconfiguredPlan = FileMappingService.PlanSingleBoxOrganize(unconfigured);
        Assert(
            unconfiguredPlan.Action == SingleBoxOrganizeAction.ActiveBoxCleanOnly
            && unconfiguredPlan.TargetBoxIds.SequenceEqual([unconfigured.Id])
            && !FileMappingService.HasCollectRules(unconfigured),
            "未设置收纳规则的普通盒只能清理本盒失效项，不能触发全局整理桌面");

        var folderBox = new FileBoxState { CollectFolders = true };
        var folderPlan = FileMappingService.PlanSingleBoxOrganize(folderBox);
        Assert(
            folderPlan.Action == SingleBoxOrganizeAction.ActiveBoxCollectAndClean
            && folderPlan.TargetBoxIds.SequenceEqual([folderBox.Id])
            && FileMappingService.HasCollectRules(folderBox),
            "勾选收纳文件夹的盒子应仅针对本盒执行收纳与清理");

        var extBox = new FileBoxState { CollectExtensions = [".pdf"] };
        var extPlan = FileMappingService.PlanSingleBoxOrganize(extBox);
        Assert(
            extPlan.Action == SingleBoxOrganizeAction.ActiveBoxCollectAndClean
            && extPlan.TargetBoxIds.SequenceEqual([extBox.Id])
            && FileMappingService.HasCollectRules(extBox),
            "配置扩展名规则的盒子应仅针对本盒执行收纳与清理");

        var categoryBox = new FileBoxState { DesktopCategory = DesktopGroupCategory.Applications };
        var categoryPlan = FileMappingService.PlanSingleBoxOrganize(categoryBox);
        Assert(
            categoryPlan.Action == SingleBoxOrganizeAction.ActiveBoxCollectAndClean
            && categoryPlan.TargetBoxIds.SequenceEqual([categoryBox.Id])
            && FileMappingService.HasCollectRules(categoryBox),
            "配置桌面分类的盒子应仅针对本盒执行收纳与清理");
    }

    private static void TestGroupedActiveTabIsolation()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-filebox-scope-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var tabAGone = Path.Combine(temp, "tabA-gone.txt");
            var tabALive = Path.Combine(temp, "tabA-live.txt");
            var tabBGone = Path.Combine(temp, "tabB-gone.pdf");
            var tabBLive = Path.Combine(temp, "tabB-live.pdf");
            var desktopTxt = Path.Combine(temp, "desktop-new.txt");
            var desktopPdf = Path.Combine(temp, "desktop-new.pdf");
            var desktopPng = Path.Combine(temp, "desktop-new.png");
            foreach (var file in new[] { tabAGone, tabALive, tabBGone, tabBLive, desktopTxt, desktopPdf, desktopPng })
            {
                File.WriteAllText(file, "original");
            }

            var groupId = Guid.NewGuid();
            var tabA = new FileBoxState
            {
                Title = "文档",
                GroupId = groupId,
                TabOrder = 0,
                IsActiveTab = true,
                CollectExtensions = [".txt"]
            };
            var tabB = new FileBoxState
            {
                Title = "PDF",
                GroupId = groupId,
                TabOrder = 1,
                IsActiveTab = false,
                CollectExtensions = [".pdf"]
            };
            var unconfiguredTab = new FileBoxState
            {
                Title = "随手放",
                GroupId = groupId,
                TabOrder = 2,
                IsActiveTab = false
            };

            FileMappingService.AddExisting(tabA, [tabAGone, tabALive]);
            FileMappingService.AddExisting(tabB, [tabBGone, tabBLive]);
            File.Delete(tabAGone);
            File.Delete(tabBGone);

            // Scenario 1: Active tab A has rules; sibling tab B also has rules.
            // Organizing from the grouped window must touch ONLY active tab A.
            var planA = FileMappingService.PlanSingleBoxOrganize(tabA);
            Assert(
                planA.Action == SingleBoxOrganizeAction.ActiveBoxCollectAndClean
                && planA.TargetBoxIds.SequenceEqual([tabA.Id]),
                "组合盒当前页有规则时应只作用于当前激活标签");

            var goneA = FileMappingService.CollectGonePaths(tabA.Items.Select(item => (item.Id, item.Path)));
            var removedA = FileMappingService.RemoveGone(tabA, goneA);
            Assert(
                removedA == 1
                && tabA.Items.Select(i => i.Path).SequenceEqual([tabALive])
                && tabB.Items.Count == 2,
                "单盒整理只能清除当前标签的失效映射，不得清理同组其他标签");

            var claimed = FileMappingService.ClaimedPaths([tabA, tabB, unconfiguredTab]);
            var distribution = FileMappingService.Distribute(
                [desktopTxt, desktopPdf, desktopPng],
                [tabA, tabB, unconfiguredTab],
                claimed);
            var (mineA, elsewhereA) = FileMappingService.SliceForBoxes(distribution, planA.TargetBoxIds);
            Assert(
                mineA.Keys.SequenceEqual([tabA.Id])
                && mineA[tabA.Id].SequenceEqual([desktopTxt])
                && elsewhereA == 2,
                "组合盒当前页整理只能收纳分配给当前标签的项目，同组其他标签与未归类项保持不动");

            // Scenario 2: Active tab has NO collect rules even though sibling tabs A and B DO.
            // Organizing must stay ActiveBoxCleanOnly (never FullDesktop, never collecting for siblings).
            var planUnconfigured = FileMappingService.PlanSingleBoxOrganize(unconfiguredTab);
            Assert(
                planUnconfigured.Action == SingleBoxOrganizeAction.ActiveBoxCleanOnly
                && planUnconfigured.TargetBoxIds.SequenceEqual([unconfiguredTab.Id]),
                "组合盒切换到无规则标签时，点击自动整理只能仅清理该标签，不得回退全局整理或整理其他标签");

            Assert(
                File.ReadAllText(desktopTxt) == "original"
                && File.ReadAllText(desktopPdf) == "original"
                && File.ReadAllText(tabALive) == "original",
                "文件收纳盒整理操作不得修改或删除磁盘原文件");
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    private static void TestUnconfiguredBoxCleansOnlyOwnGoneMappings()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-filebox-unconfigured-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var goneInReadableDir = Path.Combine(temp, "gone.txt");
            var liveFile = Path.Combine(temp, "live.txt");
            var otherBoxGone = Path.Combine(temp, "other-gone.txt");
            File.WriteAllText(goneInReadableDir, "a");
            File.WriteAllText(liveFile, "keep");
            File.WriteAllText(otherBoxGone, "b");

            var unconfiguredBox = new FileBoxState { Title = "临时盒" };
            var otherBox = new FileBoxState { Title = "其他盒" };
            FileMappingService.AddExisting(unconfiguredBox, [goneInReadableDir, liveFile]);
            // Also simulate a mapping whose parent volume/folder is currently unavailable (e.g. unmounted drive).
            var unmountedPath = Path.Combine(temp, "missing-volume-subdir", "offline.exe");
            unconfiguredBox.Items.Add(new FileMappingState { Path = unmountedPath, Order = 2 });
            FileMappingService.AddExisting(otherBox, [otherBoxGone]);

            File.Delete(goneInReadableDir);
            File.Delete(otherBoxGone);

            var plan = FileMappingService.PlanSingleBoxOrganize(unconfiguredBox);
            Assert(
                plan.Action == SingleBoxOrganizeAction.ActiveBoxCleanOnly,
                "未配置规则的普通收纳盒应执行 ActiveBoxCleanOnly");

            var gonePaths = FileMappingService.CollectGonePaths(
                unconfiguredBox.Items.Select(item => (item.Id, item.Path)));
            var cleared = FileMappingService.RemoveGone(unconfiguredBox, gonePaths);

            Assert(
                cleared == 1
                && unconfiguredBox.Items.Count == 2
                && unconfiguredBox.Items.Any(i => i.Path == liveFile)
                && unconfiguredBox.Items.Any(i => i.Path == unmountedPath)
                && otherBox.Items.Count == 1,
                "未设规则盒清理时只应移除本盒已确认消失的项，保留有效项、不可达目录项及其他盒内容");
            Assert(File.ReadAllText(liveFile) == "keep", "清理失效映射不得改动原文件");
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    private static void TestBoundedStartupMissingReprobes()
    {
        Assert(
            FileMappingService.StartupMissingReprobeIntervals.Count == 2
            && FileMappingService.StartupMissingReprobeIntervals[0] == TimeSpan.FromSeconds(5)
            && FileMappingService.StartupMissingReprobeIntervals[1] == TimeSpan.FromSeconds(10),
            "启动延迟重探间隔应为有界两轮（+5s 与 +15s 累计）");

        // 1. No missing items initially -> zero delays, zero probes.
        var delays = new List<TimeSpan>();
        var probes = 0;
        FileMappingService.RunBoundedMissingReprobesAsync(
            FileMappingService.StartupMissingReprobeIntervals,
            hasMissingItems: () => false,
            reprobeMissingAsync: _ =>
            {
                probes++;
                return Task.CompletedTask;
            },
            delayAsync: (span, _) =>
            {
                delays.Add(span);
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();
        Assert(delays.Count == 0 && probes == 0, "没有失效项时不应安排任何延迟重探");

        // 2. Item recovers on first (+5s) re-probe -> stops immediately without waiting for +15s.
        delays.Clear();
        probes = 0;
        var missing = true;
        FileMappingService.RunBoundedMissingReprobesAsync(
            FileMappingService.StartupMissingReprobeIntervals,
            hasMissingItems: () => missing,
            reprobeMissingAsync: _ =>
            {
                probes++;
                missing = false;
                return Task.CompletedTask;
            },
            delayAsync: (span, _) =>
            {
                delays.Add(span);
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();
        Assert(
            delays.SequenceEqual([TimeSpan.FromSeconds(5)]) && probes == 1,
            "首轮重探恢复后应立即结束，不再等待后续重探");

        // 3. Item recovers on second (+15s) re-probe -> runs both intervals then stops.
        delays.Clear();
        probes = 0;
        var remainingAttempts = 2;
        FileMappingService.RunBoundedMissingReprobesAsync(
            FileMappingService.StartupMissingReprobeIntervals,
            hasMissingItems: () => remainingAttempts > 0,
            reprobeMissingAsync: _ =>
            {
                probes++;
                remainingAttempts--;
                return Task.CompletedTask;
            },
            delayAsync: (span, _) =>
            {
                delays.Add(span);
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();
        Assert(
            delays.SequenceEqual([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)]) && probes == 2,
            "首轮仍失效时应在第二轮再次重探并在恢复后停止");

        // 4. Permanently missing item -> bounded to exact interval count (no perpetual polling).
        delays.Clear();
        probes = 0;
        FileMappingService.RunBoundedMissingReprobesAsync(
            FileMappingService.StartupMissingReprobeIntervals,
            hasMissingItems: () => true,
            reprobeMissingAsync: _ =>
            {
                probes++;
                return Task.CompletedTask;
            },
            delayAsync: (span, _) =>
            {
                delays.Add(span);
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();
        Assert(
            delays.Count == 2 && probes == 2,
            "持续失效项必须有界结束，不得常驻轮询");

        // 5. Cancellation (close / tab-switch / reload) aborts pending delay without probing.
        delays.Clear();
        probes = 0;
        using var cts = new CancellationTokenSource();
        var canceled = false;
        try
        {
            FileMappingService.RunBoundedMissingReprobesAsync(
                FileMappingService.StartupMissingReprobeIntervals,
                hasMissingItems: () => true,
                reprobeMissingAsync: _ =>
                {
                    probes++;
                    return Task.CompletedTask;
                },
                delayAsync: (span, token) =>
                {
                    delays.Add(span);
                    cts.Cancel();
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                },
                cancellationToken: cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        Assert(canceled && delays.Count == 1 && probes == 0, "关闭、切换标签或重载取消后不应继续执行重探");
    }
}
