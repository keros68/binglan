using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

internal static class SupplementalSearchRulesTests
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
        TestKeepExistingFiltersMissingLocalPathsAndPreservesOrder();
        TestMappedNetworkDriveIsKeptWithoutExistenceProbe();
        TestProbeAndRemoteExceptionsAreIsolatedPerItem();
        TestProbeLocalPathOnDisk();
        TestSyncCancellationStopsProbing();
        TestAsyncFiltersOffCallerThreadAndKeepsSlowFilterResult();
        TestAsyncEmptyListRespectsCancellation();
        TestAsyncCancelWhileBlocked();
        TestAbortedProbeIsIsolatedFromSearchCancellation();
    }

    private static void TestKeepExistingFiltersMissingLocalPathsAndPreservesOrder()
    {
        var existingFile = new TopBarSearchCandidate(
            TopBarSearchItemKind.File, "报告", "report.pdf", @"C:\Docs\report.pdf");
        var missingFile = new TopBarSearchCandidate(
            TopBarSearchItemKind.File, "easyslides_Gemini安装版(1)", "easyslides_Gemini安装版(1).zip",
            @"F:\文档\easyslides_Gemini安装版(1).zip");
        var restrictedFile = new TopBarSearchCandidate(
            TopBarSearchItemKind.File, "受限文件", "gemini.zip", @"C:\Restricted\gemini.zip");
        var uncFile = new TopBarSearchCandidate(
            TopBarSearchItemKind.File, "共享归档", "archive.zip", @"\\fileserver\share\archive.zip");
        var shellApp = new TopBarSearchCandidate(
            TopBarSearchItemKind.App, "计算器", "Calculator",
            @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App");
        var relativePath = new TopBarSearchCandidate(
            TopBarSearchItemKind.File, "便签", "notes.txt", "notes.txt");
        var blankPath = new TopBarSearchCandidate(
            TopBarSearchItemKind.App, "空白路径", "", "   ");
        var existingFolder = new TopBarSearchCandidate(
            TopBarSearchItemKind.Folder, "BingLan", "BingLan", @"D:\Projects\BingLan");

        var items = new[]
        {
            existingFile, missingFile, restrictedFile, uncFile, shellApp, relativePath, blankPath, existingFolder
        };
        var remoteChecked = new List<string>();
        var existenceProbed = new List<string>();
        var states = new Dictionary<string, LocalPathExistence>(StringComparer.OrdinalIgnoreCase)
        {
            [existingFile.Path] = LocalPathExistence.Exists,
            [missingFile.Path] = LocalPathExistence.Missing,
            [restrictedFile.Path] = LocalPathExistence.Unknown,
            [existingFolder.Path] = LocalPathExistence.Exists
        };

        var kept = SupplementalSearchRules.KeepExisting(
            items,
            static candidate => candidate.Path,
            path =>
            {
                remoteChecked.Add(path);
                return path.StartsWith(@"\\", StringComparison.Ordinal);
            },
            path =>
            {
                existenceProbed.Add(path);
                return states[path];
            });

        Assert(kept.SequenceEqual([existingFile, restrictedFile, uncFile, shellApp, relativePath, blankPath, existingFolder]),
            "应仅过滤明确不存在的本机路径，无法判断与其他条目保持原顺序");
        Assert(existenceProbed.SequenceEqual([existingFile.Path, missingFile.Path, restrictedFile.Path, existingFolder.Path]),
            "网络路径与非完整限定路径不得触发文件系统存在性探测");
        Assert(remoteChecked.SequenceEqual([existingFile.Path, missingFile.Path, restrictedFile.Path, uncFile.Path, existingFolder.Path]),
            "非完整限定路径与空白路径不应触发远程路径检查");
    }

    private static void TestMappedNetworkDriveIsKeptWithoutExistenceProbe()
    {
        var items = new[] { @"Z:\Shared\deleted.zip", @"C:\Local\deleted.zip" };
        var probed = new List<string>();

        var kept = SupplementalSearchRules.KeepExisting(
            items,
            static path => path,
            static path => path.StartsWith(@"Z:\", StringComparison.OrdinalIgnoreCase),
            path =>
            {
                probed.Add(path);
                return LocalPathExistence.Missing;
            });

        Assert(kept.SequenceEqual([@"Z:\Shared\deleted.zip"]),
            "映射网络盘路径即使探测为不存在也应保留");
        Assert(probed.SequenceEqual([@"C:\Local\deleted.zip"]),
            "映射网络盘路径不应进入存在性探测");
    }

    private static void TestProbeAndRemoteExceptionsAreIsolatedPerItem()
    {
        const string restricted = @"C:\Restricted\gemini.zip";
        const string lockedVolume = @"E:\Locked\report.zip";
        const string failingRemote = @"M:\Offline\archive.zip";
        const string deleted = @"F:\文档\easyslides_Gemini安装版(1).zip";
        const string present = @"C:\Docs\ok.pdf";
        var items = new[] { restricted, lockedVolume, failingRemote, deleted, present };
        var probed = new List<string>();

        var kept = SupplementalSearchRules.KeepExisting(
            items,
            static path => path,
            path =>
            {
                if (string.Equals(path, failingRemote, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("Drive check failed");
                }
                return false;
            },
            path =>
            {
                probed.Add(path);
                if (string.Equals(path, restricted, StringComparison.OrdinalIgnoreCase))
                {
                    throw new UnauthorizedAccessException("Access denied");
                }
                if (string.Equals(path, lockedVolume, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("Volume locked");
                }
                return string.Equals(path, deleted, StringComparison.OrdinalIgnoreCase)
                    ? LocalPathExistence.Missing
                    : LocalPathExistence.Exists;
            });

        Assert(kept.SequenceEqual([restricted, lockedVolume, failingRemote, present]),
            "单条探测或远程检查抛出权限/IO异常时应保留该条目且继续过滤后续条目");
        Assert(probed.SequenceEqual([restricted, lockedVolume, deleted, present]),
            "远程检查异常的条目不应再进入存在性探测");
    }

    private static void TestProbeLocalPathOnDisk()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "BingLan-Verify",
            "SupplementalSearchRules-" + Guid.NewGuid().ToString("N"));
        var existingDir = Path.Combine(root, "SubFolder");
        var existingFile = Path.Combine(existingDir, "sample.txt");
        var missingUnderMissingDir = Path.Combine(root, "NoSuchFolder", "deleted.zip");

        Directory.CreateDirectory(existingDir);
        File.WriteAllText(existingFile, "ok");
        try
        {
            Assert(SupplementalSearchRules.ProbeLocalPath(existingFile) == LocalPathExistence.Exists,
                "真实存在的文件应判定为 Exists");
            Assert(SupplementalSearchRules.ProbeLocalPath(existingDir) == LocalPathExistence.Exists,
                "真实存在的文件夹应判定为 Exists");

            File.Delete(existingFile);
            Assert(SupplementalSearchRules.ProbeLocalPath(existingFile) == LocalPathExistence.Missing,
                "已删除的文件应判定为 Missing");
            Assert(SupplementalSearchRules.ProbeLocalPath(missingUnderMissingDir) == LocalPathExistence.Missing,
                "不存在目录下的路径应判定为 Missing");
            Assert(SupplementalSearchRules.ProbeLocalPath("C:\\invalid\0path") == LocalPathExistence.Unknown,
                "格式非法无法判断的路径应判定为 Unknown");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static void TestSyncCancellationStopsProbing()
    {
        using var preCanceled = new CancellationTokenSource();
        preCanceled.Cancel();
        var preCanceledProbes = 0;
        var threwPreCanceled = false;
        try
        {
            _ = SupplementalSearchRules.KeepExisting(
                new[] { @"C:\Docs\a.txt", @"C:\Docs\b.txt" },
                static path => path,
                static _ => false,
                _ =>
                {
                    preCanceledProbes++;
                    return LocalPathExistence.Exists;
                },
                preCanceled.Token);
        }
        catch (OperationCanceledException)
        {
            threwPreCanceled = true;
        }

        Assert(threwPreCanceled && preCanceledProbes == 0,
            "已取消令牌下应立即抛出取消异常且不执行任何探测");

        using var remoteCancel = new CancellationTokenSource();
        var probesAfterRemoteCancel = 0;
        var threwAfterRemoteCancel = false;
        try
        {
            _ = SupplementalSearchRules.KeepExisting(
                new[] { @"C:\Docs\first.txt", @"C:\Docs\second.txt" },
                static path => path,
                _ =>
                {
                    remoteCancel.Cancel();
                    return false;
                },
                _ =>
                {
                    probesAfterRemoteCancel++;
                    return LocalPathExistence.Exists;
                },
                remoteCancel.Token);
        }
        catch (OperationCanceledException)
        {
            threwAfterRemoteCancel = true;
        }

        Assert(threwAfterRemoteCancel && probesAfterRemoteCancel == 0,
            "远程检查阶段取消后不应再对当前路径发起存在性探测");

        using var midCancel = new CancellationTokenSource();
        var midProbes = new List<string>();
        var threwMidCancel = false;
        try
        {
            _ = SupplementalSearchRules.KeepExisting(
                new[] { @"C:\Docs\first.txt", @"C:\Docs\second.txt" },
                static path => path,
                static _ => false,
                path =>
                {
                    midProbes.Add(path);
                    midCancel.Cancel();
                    return LocalPathExistence.Exists;
                },
                midCancel.Token);
        }
        catch (OperationCanceledException)
        {
            threwMidCancel = true;
        }

        Assert(threwMidCancel && midProbes.SequenceEqual([@"C:\Docs\first.txt"]),
            "探测中途取消后不应继续探测后续条目");
    }

    private static void TestAsyncFiltersOffCallerThreadAndKeepsSlowFilterResult()
    {
        var callerThreadId = Environment.CurrentManagedThreadId;
        var probeThreadIds = new List<int>();
        var items = new[]
        {
            @"F:\文档\easyslides_Gemini安装版(1).zip",
            @"F:\文档\slow-disk-file.zip",
            @"\\fileserver\share\remote.zip",
            @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"
        };

        var result = SupplementalSearchRules.KeepExistingAsync(
            items,
            static path => path,
            static path => path.StartsWith(@"\\", StringComparison.Ordinal),
            path =>
            {
                probeThreadIds.Add(Environment.CurrentManagedThreadId);
                if (string.Equals(path, @"F:\文档\slow-disk-file.zip", StringComparison.OrdinalIgnoreCase))
                {
                    Thread.Sleep(60);
                    return LocalPathExistence.Exists;
                }
                return LocalPathExistence.Missing;
            },
            CancellationToken.None).GetAwaiter().GetResult();

        Assert(result.SequenceEqual([
            @"F:\文档\slow-disk-file.zip",
            @"\\fileserver\share\remote.zip",
            @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"
        ]), "异步过滤在遇到慢探测时仍应准确过滤已删除条目并保持原顺序");
        Assert(probeThreadIds.Count == 2 && probeThreadIds.All(id => id != callerThreadId),
            "异步存在性探测应在后台线程执行");
    }

    private static void TestAsyncEmptyListRespectsCancellation()
    {
        var emptyResult = SupplementalSearchRules.KeepExistingAsync(
            Array.Empty<string>(),
            static path => path,
            static _ => throw new InvalidOperationException("空列表不应检查远程路径"),
            static _ => throw new InvalidOperationException("空列表不应探测存在性"),
            CancellationToken.None).GetAwaiter().GetResult();
        Assert(emptyResult.Count == 0, "空列表应直接返回空结果");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceled = false;
        try
        {
            _ = SupplementalSearchRules.KeepExistingAsync(
                Array.Empty<string>(),
                static path => path,
                static _ => false,
                static _ => LocalPathExistence.Exists,
                cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        Assert(canceled, "空列表在已取消令牌下也应抛出取消异常");
    }

    private static void TestAsyncCancelWhileBlocked()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeCount = 0;
        using var cts = new CancellationTokenSource();
        var items = new[] { @"C:\Docs\slow.zip", @"C:\Docs\other.zip" };
        try
        {
            var task = SupplementalSearchRules.KeepExistingAsync(
                items,
                static path => path,
                static _ => false,
                _ =>
                {
                    Interlocked.Increment(ref probeCount);
                    started.TrySetResult();
                    release.Task.Wait(TimeSpan.FromSeconds(5));
                    return LocalPathExistence.Missing;
                },
                cts.Token);

            Assert(started.Task.Wait(TimeSpan.FromSeconds(3)), "后台探测应在等待取消前进入执行");
            cts.Cancel();

            var canceled = false;
            try
            {
                _ = task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                canceled = true;
            }

            Assert(canceled, "探测阻塞期间取消令牌应及时向调用方传播取消异常");
            Assert(Volatile.Read(ref probeCount) == 1, "取消时仅应启动当前一条探测");
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static void TestAbortedProbeIsIsolatedFromSearchCancellation()
    {
        const string abortedProbe = @"E:\Removable\aborted.zip";
        const string abortedRemote = @"M:\Offline\aborted-remote.zip";
        const string deleted = @"F:\文档\easyslides_Gemini安装版(1).zip";
        const string present = @"C:\Docs\ok.pdf";
        var items = new[] { abortedProbe, abortedRemote, deleted, present };

        using var active = new CancellationTokenSource();
        var syncProbed = new List<string>();
        var syncKept = SupplementalSearchRules.KeepExisting(
            items,
            static path => path,
            path =>
            {
                if (string.Equals(path, abortedRemote, StringComparison.OrdinalIgnoreCase))
                {
                    throw new OperationCanceledException("Remote check aborted by system I/O");
                }
                return false;
            },
            path =>
            {
                syncProbed.Add(path);
                if (string.Equals(path, abortedProbe, StringComparison.OrdinalIgnoreCase))
                {
                    throw new OperationCanceledException("Probe aborted by system I/O");
                }
                return string.Equals(path, deleted, StringComparison.OrdinalIgnoreCase)
                    ? LocalPathExistence.Missing
                    : LocalPathExistence.Exists;
            },
            active.Token);

        Assert(syncKept.SequenceEqual([abortedProbe, abortedRemote, present]),
            "令牌未取消时单条探测或远程检查被系统中止应保留该条目、继续过滤后续条目并保持原顺序");
        Assert(syncProbed.SequenceEqual([abortedProbe, deleted, present]),
            "首条探测被系统中止后仍应继续检查后续条目，且远程检查中止的条目不进入存在性探测");

        var asyncProbed = new List<string>();
        var asyncKept = SupplementalSearchRules.KeepExistingAsync(
            items,
            static path => path,
            path =>
            {
                if (string.Equals(path, abortedRemote, StringComparison.OrdinalIgnoreCase))
                {
                    throw new OperationCanceledException("Remote check aborted by system I/O");
                }
                return false;
            },
            path =>
            {
                asyncProbed.Add(path);
                if (string.Equals(path, abortedProbe, StringComparison.OrdinalIgnoreCase))
                {
                    throw new OperationCanceledException("Probe aborted by system I/O");
                }
                return string.Equals(path, deleted, StringComparison.OrdinalIgnoreCase)
                    ? LocalPathExistence.Missing
                    : LocalPathExistence.Exists;
            },
            active.Token).GetAwaiter().GetResult();

        Assert(asyncKept.SequenceEqual([abortedProbe, abortedRemote, present]),
            "异步过滤在令牌未取消时遇到单条系统中止异常也应保留该条目并继续过滤后续条目");
        Assert(asyncProbed.SequenceEqual([abortedProbe, deleted, present]),
            "异步过滤在首条探测被系统中止后仍应继续检查后续条目");

        using var canceledOnProbe = new CancellationTokenSource();
        var canceledProbeItems = new List<string>();
        var threwOnProbeCancel = false;
        try
        {
            _ = SupplementalSearchRules.KeepExisting(
                items,
                static path => path,
                static _ => false,
                path =>
                {
                    canceledProbeItems.Add(path);
                    canceledOnProbe.Cancel();
                    throw new OperationCanceledException(canceledOnProbe.Token);
                },
                canceledOnProbe.Token);
        }
        catch (OperationCanceledException)
        {
            threwOnProbeCancel = true;
        }

        Assert(threwOnProbeCancel && canceledProbeItems.SequenceEqual([abortedProbe]),
            "令牌已取消时探测抛出的取消异常应照常向外传播且不再继续检查后续条目");

        using var canceledOnRemote = new CancellationTokenSource();
        var probesAfterRemoteCancel = 0;
        var threwOnRemoteCancel = false;
        try
        {
            _ = SupplementalSearchRules.KeepExisting(
                items,
                static path => path,
                _ =>
                {
                    canceledOnRemote.Cancel();
                    throw new OperationCanceledException(canceledOnRemote.Token);
                },
                _ =>
                {
                    probesAfterRemoteCancel++;
                    return LocalPathExistence.Exists;
                },
                canceledOnRemote.Token);
        }
        catch (OperationCanceledException)
        {
            threwOnRemoteCancel = true;
        }

        Assert(threwOnRemoteCancel && probesAfterRemoteCancel == 0,
            "令牌已取消时远程检查抛出的取消异常应照常向外传播且不进入存在性探测");

        using var canceledAsyncOnProbe = new CancellationTokenSource();
        var canceledAsyncProbeItems = new List<string>();
        var threwOnAsyncProbeCancel = false;
        try
        {
            _ = SupplementalSearchRules.KeepExistingAsync(
                items,
                static path => path,
                static _ => false,
                path =>
                {
                    canceledAsyncProbeItems.Add(path);
                    canceledAsyncOnProbe.Cancel();
                    throw new OperationCanceledException(canceledAsyncOnProbe.Token);
                },
                canceledAsyncOnProbe.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            threwOnAsyncProbeCancel = true;
        }

        Assert(threwOnAsyncProbeCancel && canceledAsyncProbeItems.SequenceEqual([abortedProbe]),
            "异步过滤在令牌已取消时探测抛出的取消异常应照常向外传播");
    }
}
