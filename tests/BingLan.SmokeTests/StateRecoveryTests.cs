using System.IO;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;

/// <summary>Starting up with a state file or theme package that cannot be used as is.</summary>
internal static class StateRecoveryTests
{
    internal static void TestInvalidFileMappingPathRecovery(bool hasBackup)
    {
        var temp = Directory.CreateTempSubdirectory("BingLan-file-mapping-recovery-");
        try
        {
            var store = new LocalStateStore(temp.FullName);
            const string offlinePath = @"Q:\Offline\保留.docx";
            const string backupNote = "备份便签";
            const string primaryNote = "主文件便签";
            var expectedNote = hasBackup ? backupNote : primaryNote;
            var backupPath = store.StatePath + ".bak";
            string? validBackup = null;
            if (hasBackup)
            {
                store.Save(new AppState
                {
                    NoteWidgets = [new NoteWidgetState { Content = backupNote }],
                    FileBoxes = [new FileBoxState { Items = [new FileMappingState { Path = offlinePath }] }]
                });
                File.Move(store.StatePath, backupPath);
                validBackup = File.ReadAllText(backupPath);
            }

            var invalidState = $$"""
                {
                  "SchemaVersion": {{AppState.CurrentSchemaVersion}},
                  "NoteWidgets": [{"Content":"{{primaryNote}}"}],
                  "FileBoxes": [
                    {"Items":[{"Path":"Q:\\Offline\\保留.docx"},{"Path":null}]},
                    {"ScreenKey":"secondary", "Items":[{"Path":""},{"Path":"  "}]}
                  ]
                }
                """;
            File.WriteAllText(store.StatePath, invalidState);

            var recovered = store.Load();
            Check(recovered.NoteWidgets.Single().Content == expectedNote
                && recovered.FileBoxes.SelectMany(box => box.Items).Select(item => item.Path).SequenceEqual([offlinePath]),
                "应恢复有效便签和文件映射，保留指向离线磁盘的路径");
            store.Save(recovered);
            var reopened = new LocalStateStore(temp.FullName).Load();
            Check(reopened.NoteWidgets.Single().Content == expectedNote
                && reopened.FileBoxes.SelectMany(box => box.Items).Select(item => item.Path).SequenceEqual([offlinePath]),
                "保存后重新打开仍应保留恢复的数据");
            Check(store.ListBackups().Any(path => File.ReadAllText(path) == invalidState), "原始坏文件应完整留档");
            Check(!hasBackup || File.ReadAllText(backupPath) == validBackup, "保存时不得用坏主文件覆盖有效备份");
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    internal static void TestUnreadableStateStartsFromDefaults()
    {
        TestIncompatiblePrimaryPreservesBackup();
        TestTemporarilyUnavailableState();
        TestUnavailablePendingRestoreStaysQueued();
        TestBackupAfterPrimaryBecomesLocked();
        TestRestoreBacksUpCurrentSession();
        TestDeferredSnapshotsStayOrdered();
        TestLatestFutureArchiveSurvivesPruning();
        TestRedundantSavePreservesDistinctBackup();
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-state-recovery-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(temp);
            var store = new LocalStateStore(temp);
            const string brokenPrimary = "{ not json";
            const string brokenBackup = "{ also not json";
            File.WriteAllText(store.StatePath, brokenPrimary);
            File.WriteAllText(store.StatePath + ".bak", brokenBackup);
            Check(store.Load().NoteWidgets.Count == 0, "主文件和备份都损坏时应以默认状态启动");
            var defaults = store.Load();
            store.Save(defaults);
            store.Save(defaults);
            var archived = store.ListBackups().Select(File.ReadAllText).ToArray();
            Check(archived.Contains(brokenPrimary) && archived.Contains(brokenBackup),
                "两份损坏文件都应在默认状态写入和轮换后原样保留");

            File.WriteAllText(
                store.StatePath,
                $$"""
                {
                  "SchemaVersion": {{AppState.CurrentSchemaVersion + 3}},
                  "FutureFlag": {"Enabled": true, "LargeNumber": 1e999},
                  "DesktopExperience": {"Components": [{"Kind": 99, "IsVisible": true, "FutureCompFlag": 7}]},
                  "QuickPlaces": [{"Icon": "folder", "Name": "未来入口", "Target": "C:\\Future", "FuturePlaceFlag": true}],
                  "NoteWidgets": [{"Title": "未来便签", "Content": "不应被清空", "FutureNoteFlag": 42}],
                  "LauncherPreferences": {"BackdropMode": 99, "FuturePreference": true},
                  "LauncherAppearance": {"FutureSurface": 12},
                  "LauncherGroups": [{"Name": "未来分组", "FutureGroup": true, "Members": [{"Key": "app", "FutureMember": true}]}]
                }
                """);
            var futureRaw = File.ReadAllText(store.StatePath);
            File.Delete(store.StatePath + ".bak");
            var futureLoaded = store.Load();
            Check(File.ReadAllText(store.StatePath).Contains($"{AppState.CurrentSchemaVersion + 3}", StringComparison.Ordinal),
                "新版本写的状态文件在加载时不应被改写");
            Check(futureLoaded.NoteWidgets.Count == 1
                && futureLoaded.NoteWidgets[0].Title == "未来便签"
                && futureLoaded.NoteWidgets[0].Content == "不应被清空",
                "新版本状态文件加载时应保留已知用户内容而不是清空回退默认");
            Check(futureLoaded.LauncherPreferences.BackdropMode == LauncherBackdropMode.LiveWindow,
                "总览卡应使用当前版本支持的背景模式");
            Check(store.ListBackups().Count(path => Path.GetFileName(path).StartsWith("widgets-newer-schema-", StringComparison.Ordinal)) == 1,
                "打开高版本状态文件时应留存一份高版本备份快照");

            var newer = Path.Combine(temp, "newer.json");
            File.WriteAllText(newer, $"{{\"SchemaVersion\":{AppState.CurrentSchemaVersion + 1}}}");
            Check(LocalStateStore.DescribeBackup(newer) is not null, "新版本写的备份应可安全读取摘要");

            futureLoaded.LauncherPreferences.ShowRecentFiles = false;
            store.Save(futureLoaded);
            var savedRaw = File.ReadAllText(store.StatePath);
            Check(savedRaw.Contains($"\"SchemaVersion\": {AppState.CurrentSchemaVersion}", StringComparison.Ordinal)
                && savedRaw.Contains("\"FutureFlag\"", StringComparison.Ordinal)
                && savedRaw.Contains("\"LargeNumber\": 1e999", StringComparison.Ordinal)
                && savedRaw.Contains("\"FutureNoteFlag\": 42", StringComparison.Ordinal)
                && savedRaw.Contains("\"Kind\": 99", StringComparison.Ordinal)
                && savedRaw.Contains("\"FutureCompFlag\": 7", StringComparison.Ordinal)
                && savedRaw.Contains("\"FuturePlaceFlag\": true", StringComparison.Ordinal)
                && savedRaw.Contains("\"BackdropMode\": 0", StringComparison.Ordinal)
                && savedRaw.Contains("\"ShowRecentFiles\": false", StringComparison.Ordinal)
                && savedRaw.Contains("\"FuturePreference\": true", StringComparison.Ordinal)
                && savedRaw.Contains("\"FutureSurface\": 12", StringComparison.Ordinal)
                && savedRaw.Contains("\"FutureGroup\": true", StringComparison.Ordinal)
                && savedRaw.Contains("\"FutureMember\": true", StringComparison.Ordinal),
                "保存高版本状态时应写当前 SchemaVersion 并保留顶层、嵌套及未来未知枚举扩展字段");
            _ = store.Load();
            Check(store.ListBackups().Count(path => Path.GetFileName(path).StartsWith("widgets-newer-schema-", StringComparison.Ordinal)) == 1,
                "回退版保存后再次启动不应重复生成高版本备份冲掉原版快照");

            var futureFallback = new LocalStateStore(Path.Combine(temp, "future-backup-only"));
            Directory.CreateDirectory(futureFallback.DataDirectory);
            File.WriteAllText(futureFallback.StatePath + ".bak", futureRaw);
            var recoveredFuture = futureFallback.Load();
            futureFallback.Save(recoveredFuture);
            futureFallback.Save(recoveredFuture);
            Check(futureFallback.ListBackups().Any(path => File.ReadAllText(path) == futureRaw),
                "只从自动备份读到高版本设置时，后续轮换仍应保留原始文件");

            File.WriteAllText(store.StatePath, $"{{\"SchemaVersion\":{AppState.CurrentSchemaVersion},\"TodoWidgets\":null,\"FileBoxes\":null}}");
            var nulls = store.Load();
            Check(nulls.TodoWidgets is not null && nulls.FileBoxes is not null, "空值列表应被补成空列表");

            File.WriteAllText(store.StatePath, "{\"SchemaVersion\":18,\"DismissedDesktopCategories\":[0,2,2,9]}");
            var v18 = store.Load();
            Check(v18.SchemaVersion == AppState.CurrentSchemaVersion
                && v18.DismissedDesktopCategories.SequenceEqual([DesktopGroupCategory.Folders]),
                "v18 迁移后已删除的分类只保留有效且不重复的项");
            File.WriteAllText(store.StatePath, """{"NoteWidgets":[{"Content":"UTF-16 便签"}]}""", System.Text.Encoding.Unicode);
            Check(store.Load().NoteWidgets.Single().Content == "UTF-16 便签", "有 BOM 的 UTF-16 设置应可加载");
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, true);
            }
        }
    }

    private static void TestRedundantSavePreservesDistinctBackup()
    {
        var temp = Directory.CreateTempSubdirectory("BingLan-redundant-save-");
        try
        {
            var store = new LocalStateStore(temp.FullName);
            var state = LocalStateStore.CreateDefault();
            state.NoteWidgets.Add(new NoteWidgetState { Content = "上一版不同内容" });
            store.Save(state);

            state.NoteWidgets[0].Content = "当前最新内容";
            store.Save(state);

            var backupPath = store.StatePath + ".bak";
            var distinctBackup = File.ReadAllText(backupPath);
            var verifyDir = Path.Combine(temp.FullName, "verify");
            Directory.CreateDirectory(verifyDir);
            var backupReader = new LocalStateStore(verifyDir);
            File.Copy(backupPath, backupReader.StatePath, overwrite: true);
            Check(backupReader.Load().NoteWidgets.Single().Content == "上一版不同内容",
                "第二次修改保存后 .bak 应记录上一份不同状态");

            // Simulate repeated startup/shutdown SaveNow and deferred saves with unchanged content.
            store.Save(state);
            store.SaveDeferred(state).GetAwaiter().GetResult();
            new LocalStateStore(temp.FullName).Save(state);

            File.Copy(backupPath, backupReader.StatePath, overwrite: true);
            Check(File.ReadAllText(backupPath) == distinctBackup
                && backupReader.Load().NoteWidgets.Single().Content == "上一版不同内容",
                "内容完全相同时重复保存不应覆盖上一份有差异的有效 .bak 备份");

            // Explicit manual backup must still create a timestamped backup entry.
            var manual = store.CreateBackup(state);
            File.Copy(manual, backupReader.StatePath, overwrite: true);
            Check(File.Exists(manual) && backupReader.Load().NoteWidgets.Single().Content == "当前最新内容",
                "显式手动备份在内容未变时仍应正常生成备份文件");

            // A readable older-schema .bak with distinct content must also survive redundant saves.
            File.WriteAllText(
                backupPath,
                """{"SchemaVersion":44,"NoteWidgets":[{"Content":"旧版可恢复内容"}]}""");
            store.Save(state);
            File.Copy(backupPath, backupReader.StatePath, overwrite: true);
            Check(backupReader.Load().NoteWidgets.Single().Content == "旧版可恢复内容",
                "内容完全相同时重复保存不应覆盖可迁移读取的旧版有效 .bak 备份");
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private static void TestIncompatiblePrimaryPreservesBackup()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-state-incompatible-{Guid.NewGuid():N}");
        var invalidPrimaryFiles = new[]
        {
            $$"""{"SchemaVersion":{{AppState.CurrentSchemaVersion}},"TodoWidgets":"incompatible"}""",
            """{"SchemaVersion":"invalid"}""",
            """{"SchemaVersion":null}""",
            """{"SchemaVersion":{}}""",
            """{"SchemaVersion":true}""",
            """{"NoteWidgets":[null]}""",
            """{"SchemaVersion":1,"NoteWidgets":[{"Placement":{"Left":1e999}}]}""",
            """{"InformationWidgets":[{"WeatherLatitude":1e999}]}""",
            """{"TodoWidgets":[{"Items":[null]}]}""",
            """{"SchemaVersion":1,"TodoWidgets":[{"Placement":null}]}""",
            """{"FileBoxes":[{"Items":[null]}]}""",
            """{"DesktopExperience":{"Components":[null]}}""",
            """{"MultiScreen":{"Screens":{"secondary":{"Experience":{"Components":[{"Placement":{"DisplayLayouts":[null]}}]}}}}}"""
        };
        try
        {
            foreach (var invalidJson in invalidPrimaryFiles)
            {
                var store = new LocalStateStore(Path.Combine(temp, Guid.NewGuid().ToString("N")));
                var state = LocalStateStore.CreateDefault();
                state.NoteWidgets.Add(new NoteWidgetState { Content = "保留备份便签" });
                store.Save(state);
                store.Save(state);
                var validBackup = File.ReadAllText(store.StatePath + ".bak");

                File.WriteAllText(store.StatePath, invalidJson);
                var recovered = store.Load();
                Check(recovered.NoteWidgets.Single().Content == "保留备份便签", "字段类型错误的主文件应回退到有效备份");
                store.Save(recovered);
                Check(File.ReadAllText(store.StatePath + ".bak") == validBackup,
                    "从备份恢复后保存，不兼容的主文件不能替换有效备份");
                Check(store.ListBackups().Any(path => File.ReadAllText(path) == invalidJson),
                    "被替换的损坏主文件应原样留在备份中");

                var backupReader = new LocalStateStore(Path.Combine(store.DataDirectory, "verify"));
                Directory.CreateDirectory(backupReader.DataDirectory);
                File.Copy(store.StatePath + ".bak", backupReader.StatePath);
                Check(backupReader.Load().NoteWidgets.Single().Content == "保留备份便签", "保留的备份应仍可真实读取");

                recovered.NoteWidgets.Single().Content = "后续修改";
                store.Save(recovered);
                Check(File.ReadAllText(store.StatePath + ".bak") == validBackup
                    && new LocalStateStore(store.DataDirectory).Load().NoteWidgets.Single().Content == "后续修改",
                    "恢复后的后续保存应正常轮换有效状态并保留新内容");

                File.WriteAllText(store.StatePath, invalidJson);
                new LocalStateStore(store.DataDirectory).Save(recovered);
                Check(File.ReadAllText(store.StatePath + ".bak") == validBackup,
                    "未先调用 Load 的保存入口也不能用不兼容的主文件覆盖备份");
            }
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, true);
            }
        }
    }

    private static void TestTemporarilyUnavailableState()
    {
        var temp = Directory.CreateTempSubdirectory("BingLan-state-locked-");
        try
        {
            foreach (var useBackup in new[] { true, false })
            {
                var store = new LocalStateStore(Path.Combine(temp.FullName, useBackup.ToString()));
                var state = LocalStateStore.CreateDefault();
                state.NoteWidgets.Add(new NoteWidgetState { Content = "备份内容" });
                store.Save(state);
                state.NoteWidgets[0].Content = "较新的原件";
                store.Save(state);
                var primary = File.ReadAllText(store.StatePath);
                var backupPath = store.StatePath + ".bak";
                var backup = File.ReadAllText(backupPath);
                if (!useBackup)
                {
                    File.Delete(backupPath);
                }

                AppState recovered;
                // Even a handle which permits deletion can prevent opening the file for reading.
                using (File.Open(store.StatePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
                {
                    recovered = store.Load();
                    Check(useBackup ? recovered.NoteWidgets.Single().Content == "备份内容" : recovered.NoteWidgets.Count == 0,
                        "主文件暂时不可读时应加载可用备份，否则启动默认状态");
                    Check(store.RequiresReloadBeforeSaving, "启动时读取失败应阻止隐式覆盖");
                    CheckSaveRefused(store, recovered);
                }
                CheckSaveRefused(store, recovered);
                Check(File.ReadAllText(store.StatePath) == primary
                    && (useBackup ? File.ReadAllText(backupPath) == backup : !File.Exists(backupPath))
                    && store.ListBackups().Count == 0,
                    "释放锁以后，回退状态也不能替换原件或有效备份");

                recovered.NoteWidgets.Add(new NoteWidgetState { Content = "本次未保存的编辑" });
                var manual = store.CreateBackup(recovered);
                var backupReader = new LocalStateStore(Path.Combine(store.DataDirectory, "verify"));
                Directory.CreateDirectory(backupReader.DataDirectory);
                File.Copy(manual, backupReader.StatePath);
                Check(backupReader.Load().NoteWidgets.Last().Content == "本次未保存的编辑"
                    && File.ReadAllText(store.StatePath) == primary
                    && (useBackup ? File.ReadAllText(backupPath) == backup : !File.Exists(backupPath)),
                    "回退会话可以手动备份编辑，且主文件和自动备份保持原样");

                var reloaded = store.Load();
                Check(!store.RequiresReloadBeforeSaving && reloaded.NoteWidgets.Single().Content == "较新的原件",
                    "重新加载应读回原件并恢复保存");
                reloaded.NoteWidgets[0].Content = "解锁后修改";
                using (File.Open(store.StatePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
                {
                    CheckSaveRefused(store, reloaded);
                }
                store.Save(reloaded);
                Check(new LocalStateStore(store.DataDirectory).Load().NoteWidgets.Single().Content == "解锁后修改"
                    && File.ReadAllText(backupPath) == primary,
                    "正常加载后的保存受阻时，释放锁可重试并轮换原件");
            }

            var backupOnly = new LocalStateStore(Path.Combine(temp.FullName, "backup-only"));
            backupOnly.Save(new AppState());
            var fallback = backupOnly.StatePath + ".bak";
            File.Move(backupOnly.StatePath, fallback);
            AppState defaults;
            using (File.Open(fallback, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
            {
                defaults = backupOnly.Load();
                Check(backupOnly.RequiresReloadBeforeSaving, "唯一备份暂时不可读时应保护原有数据");
            }
            CheckSaveRefused(backupOnly, defaults);
            Check(!File.Exists(backupOnly.StatePath) && File.Exists(fallback), "唯一备份解锁后仍不应被默认状态覆盖");
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private static void CheckSaveRefused(LocalStateStore store, AppState state)
    {
        try
        {
            store.Save(state);
        }
        catch (IOException)
        {
            return;
        }
        throw new InvalidOperationException("无法验证原件时应拒绝保存");
    }

    private static void TestUnavailablePendingRestoreStaysQueued()
    {
        var temp = Directory.CreateTempSubdirectory("BingLan-state-pending-");
        try
        {
            var store = new LocalStateStore(temp.FullName);
            var state = LocalStateStore.CreateDefault();
            state.NoteWidgets.Add(new NoteWidgetState { Content = "待恢复设置" });
            store.Save(state);
            var backup = store.CreateBackup(state);
            state.NoteWidgets[0].Content = "当前设置";
            store.Save(state);
            var confirmation = store.ScheduleRestore(backup);

            using (File.Open(store.PendingRestorePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
            {
                Check(store.Load(confirmation).NoteWidgets.Single().Content == "当前设置" && File.Exists(store.PendingRestorePath),
                    "恢复文件暂时不可读时应继续加载当前设置并保留恢复计划");
            }
            using (File.Open(store.StatePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
            {
                Check(store.Load(confirmation).NoteWidgets.Single().Content == "待恢复设置" && File.Exists(store.PendingRestorePath),
                    "主文件暂时不可读时，应读有效备份并保留恢复计划");
            }
            var current = store.Load();
            current.NoteWidgets.Single().Content = "失败后新增的编辑";
            store.Save(current);
            for (var i = 0; i < 2; i++)
            {
                Check(new LocalStateStore(temp.FullName).Load().NoteWidgets.Single().Content == "失败后新增的编辑"
                    && File.Exists(store.PendingRestorePath), "普通重启不得自动重试并覆盖新编辑");
            }
            var different = store.CreateBackup(current);
            store.ScheduleRestore(different);
            Check(store.ListBackups().Any(path => Path.GetFileName(path).StartsWith("widgets-pending-", StringComparison.Ordinal)
                && File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(backup))), "选择另一份备份时应保留上次的待恢复内容");
            Check(store.Load(confirmation).NoteWidgets.Single().Content == "失败后新增的编辑"
                && File.Exists(store.PendingRestorePath), "旧请求不能确认另一份恢复内容");
            var backupCount = store.ListBackups().Count;
            store.KeepCurrentState();
            Check(!File.Exists(store.PendingRestorePath) && store.ListBackups().Count == backupCount + 1,
                "保留当前设置应将待恢复内容归档");
            store.ScheduleRestore(backup);
            var retry = store.ScheduleRestore(store.PendingRestorePath, current);
            Check(store.Load(retry).NoteWidgets.Single().Content == "待恢复设置" && !File.Exists(store.PendingRestorePath)
                && store.ListBackups().Any(path => Path.GetFileName(path).StartsWith("widgets-before-restore-", StringComparison.Ordinal)),
                "再次确认后应应用排队恢复并保留被替换的原件");

            var archiveBlocked = new LocalStateStore(Path.Combine(temp.FullName, "blocked"));
            archiveBlocked.Save(current);
            var token = archiveBlocked.ScheduleRestore(backup);
            File.WriteAllText(archiveBlocked.BackupDirectory, "不可归档");
            Check(archiveBlocked.Load(token).NoteWidgets.Single().Content == "失败后新增的编辑"
                && File.Exists(archiveBlocked.PendingRestorePath), "无法归档时不能替换主文件");
            File.Delete(archiveBlocked.BackupDirectory);
            Check(archiveBlocked.Load().NoteWidgets.Single().Content == "失败后新增的编辑",
                "归档目录恢复可写也不能静默替换主文件");
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private static void TestDeferredSnapshotsStayOrdered()
    {
        var temp = Directory.CreateTempSubdirectory("BingLan-state-deferred-");
        try
        {
            var store = new LocalStateStore(temp.FullName);
            var state = LocalStateStore.CreateDefault();
            state.NoteWidgets.Add(new NoteWidgetState { Content = "捕获时的内容" });
            var initial = store.SaveDeferred(state);
            state.NoteWidgets[0].Content = "未捕获的更改";
            Check(initial.GetAwaiter().GetResult() is null
                && store.Load().NoteWidgets.Single().Content == "捕获时的内容",
                "后台应写调用时捕获的快照");

            Task<Exception?>? pending = null;
            for (var i = 0; i < 64; i++)
            {
                state.NoteWidgets[0].Content = $"连续保存 {i}";
                pending = store.SaveDeferred(state);
            }
            state.NoteWidgets[0].Content = "退出时的最后修改";
            store.Save(state);
            var backupReader = new LocalStateStore(Path.Combine(temp.FullName, "verify"));
            Directory.CreateDirectory(backupReader.DataDirectory);
            File.Copy(store.StatePath + ".bak", backupReader.StatePath);
            Check(pending!.GetAwaiter().GetResult() is null
                && backupReader.Load().NoteWidgets.Single().Content == "连续保存 63"
                && new LocalStateStore(temp.FullName).Load().NoteWidgets.Single().Content == "退出时的最后修改",
                "退出保存应等到后台最新快照完成，且任何旧快照都不能覆盖最终内容");

            using (File.Open(store.StatePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
            {
                Check(store.SaveDeferred(state).GetAwaiter().GetResult() is IOException,
                    "后台写入失败应返回可报告的异常");
            }
            state.NoteWidgets[0].Content = "后台失败后的立即保存";
            store.Save(state);
            Check(store.Load().NoteWidgets.Single().Content == "后台失败后的立即保存", "后台写入失败后应能立即重试");

            const string invalidLegacy = """{"SchemaVersion":1,"NoteWidgets":[{"Placement":{"Left":1e999}}]}""";
            File.WriteAllText(store.StatePath, invalidLegacy);
            state.NoteWidgets[0].Content = "损坏旧版原件后的后台保存";
            Check(store.SaveDeferred(state).GetAwaiter().GetResult() is null
                && store.ListBackups().Any(path => File.ReadAllText(path) == invalidLegacy),
                "后台应归档无法写为有限数的旧配置，并保存新快照");
            state.NoteWidgets[0].Content = "损坏处理后的最新保存";
            Check(store.SaveDeferred(state).GetAwaiter().GetResult() is null
                && store.Load().NoteWidgets.Single().Content == "损坏处理后的最新保存",
                "处理损坏原件以后，后台应继续保存新快照");
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private static void TestBackupAfterPrimaryBecomesLocked()
    {
        var temp = Directory.CreateTempSubdirectory("BingLan-backup-after-lock-");
        try
        {
            var store = new LocalStateStore(temp.FullName);
            store.Save(new AppState { NoteWidgets = [new NoteWidgetState { Content = "原件" }] });
            var state = store.Load();
            state.NoteWidgets.Single().Content = "最后一条修改";
            var reader = new LocalStateStore(Path.Combine(temp.FullName, "verify"));
            using (File.Open(store.StatePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var deferred = store.SaveDeferred(state);
                CheckSaveRefused(store, state);
                Check(deferred.GetAwaiter().GetResult() is IOException, "独占主文件时后台保存也应报告失败");
                var manual = store.CreateBackup(state);
                var copy = store.SaveBackupCopy(state, reader.DataDirectory);
                Check(File.ReadAllBytes(manual).SequenceEqual(File.ReadAllBytes(copy)), "独立备份内容应与手动备份一致");
                File.Copy(copy, reader.StatePath);
                Check(reader.Load().NoteWidgets.Single().Content == "最后一条修改", "独立备份必须能恢复最新编辑");
                try
                {
                    store.CreateBackup(state, allowWhenReloadRequired: false);
                    throw new InvalidOperationException("主文件被锁时不得继续导入主题");
                }
                catch (IOException) { }
                try
                {
                    store.SaveBackupCopy(state, copy);
                    throw new InvalidOperationException("另存目标不是目录时必须报告失败");
                }
                catch (IOException) { }
            }
            Check(store.Load().NoteWidgets.Single().Content == "原件", "独立备份不能修改原件");
            store.Save(state);
            Check(store.Load().NoteWidgets.Single().Content == "最后一条修改", "解锁后必须能重试保存");
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private static void TestRestoreBacksUpCurrentSession()
    {
        var temp = Directory.CreateTempSubdirectory("BingLan-restore-session-");
        try
        {
            var requested = new LocalStateStore(Path.Combine(temp.FullName, "incoming"));
            requested.Save(new AppState { NoteWidgets = [new NoteWidgetState { Content = "准备恢复" }] });
            foreach (var corruptPrimary in new[] { false, true })
            {
                var store = new LocalStateStore(Path.Combine(temp.FullName, $"primary-{corruptPrimary}"));
                store.Save(new AppState { NoteWidgets = [new NoteWidgetState { Content = "最新可读取的自动备份" }] });
                var automatic = store.StatePath + ".bak";
                File.Move(store.StatePath, automatic);
                var automaticBytes = File.ReadAllText(automatic);
                if (corruptPrimary)
                {
                    File.WriteAllText(store.StatePath, "{ broken primary");
                }
                var session = store.Load();
                session.NoteWidgets[0].Content = "恢复前还未保存的编辑";
                File.WriteAllText(store.BackupDirectory, "阻止创建备份目录");
                try
                {
                    store.ScheduleRestore(requested.StatePath, session);
                    throw new InvalidOperationException("保护当前会话的备份失败时应停止恢复");
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Check(!File.Exists(store.PendingRestorePath) && File.ReadAllText(automatic) == automaticBytes,
                        "备份失败不能排队恢复或改动唯一有效副本");
                }
                File.Delete(store.BackupDirectory);

                var confirmation = store.ScheduleRestore(requested.StatePath, session);
                Check(File.ReadAllText(automatic) == automaticBytes
                    && (corruptPrimary ? File.ReadAllText(store.StatePath) == "{ broken primary" : !File.Exists(store.StatePath)),
                    "排队恢复只应写独立备份和恢复文件");
                var manual = store.ListBackups().Single();
                Check(store.Load(confirmation).NoteWidgets.Single().Content == "准备恢复", "排队恢复后应加载选中设置");
                var backupReader = new LocalStateStore(Path.Combine(store.DataDirectory, "verify"));
                Directory.CreateDirectory(backupReader.DataDirectory);
                File.Copy(manual, backupReader.StatePath);
                Check(backupReader.Load().NoteWidgets.Single().Content == "恢复前还未保存的编辑",
                    "恢复前应单独保留本会话尚未写入的修改");
            }
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private static void TestLatestFutureArchiveSurvivesPruning()
    {
        var temp = Directory.CreateTempSubdirectory("BingLan-future-archive-");
        try
        {
            var store = new LocalStateStore(temp.FullName);
            var older = $$"""{"SchemaVersion":{{AppState.CurrentSchemaVersion + 1}}}""";
            var newer = $$"""{"SchemaVersion":{{AppState.CurrentSchemaVersion + 2}},"LauncherPreferences":{"BackdropMode":99} }""";
            File.WriteAllText(store.StatePath, older);
            _ = store.Load();
            File.SetLastWriteTimeUtc(store.ListBackups().Single(), DateTime.UtcNow.AddDays(-2));
            File.WriteAllText(store.StatePath, newer);
            _ = store.Load();
            var futureBackup = store.ListBackups().First();
            Check(File.ReadAllText(futureBackup) == newer, "应定位最近的未来设置原件");
            File.SetLastWriteTimeUtc(futureBackup, DateTime.UtcNow.AddDays(-1));

            var corrupt = Path.Combine(store.BackupDirectory, "widgets-newer-schema-damaged.json");
            File.WriteAllText(corrupt, "{ damaged future archive");
            File.SetLastWriteTimeUtc(corrupt, DateTime.UtcNow.AddDays(1));
            for (var i = 0; i < LocalStateStore.MaximumAutomaticBackups + 2; i++)
            {
                File.WriteAllText(store.StatePath, "{ damaged primary " + i);
                _ = store.Load();
            }
            Check(store.ListBackups().Count == LocalStateStore.MaximumAutomaticBackups && File.ReadAllText(futureBackup) == newer,
                "其他自动归档不能挤掉最近有效的未来设置原件，总数仍为 15 份");
        }
        finally
        {
            temp.Delete(true);
        }
    }

    internal static void TestHugePngIsRejected()
    {
        var png = ThemePreviewTests.BuildMinimalPng();
        Check(ThemeArchive.IsValidPng(png, ThemeArchive.MaximumIconBytes), "1×1 PNG 应可用");

        // Same bytes, header claiming 30000 × 30000 pixels.
        var huge = (byte[])png.Clone();
        huge[16] = 0x00; huge[17] = 0x00; huge[18] = 0x75; huge[19] = 0x30;
        huge[20] = 0x00; huge[21] = 0x00; huge[22] = 0x75; huge[23] = 0x30;
        Check(!ThemeArchive.IsValidPng(huge, ThemeArchive.MaximumIconBytes), "像素尺寸过大的 PNG 应被拒绝");
    }

    internal static void TestTodoCollapseStateMigratesAndPersists()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-todo-collapse-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(temp);
            var store = new LocalStateStore(temp);
            // v34 文件没有折叠字段：迁移后应保持展开，而不是误收起。
            File.WriteAllText(
                store.StatePath,
                """
                {"SchemaVersion":34,"TodoWidgets":[{"Title":"官方待办","WeeklyView":true,"WeeklyWeekCount":2,
                "Items":[{"Id":"00000000-0000-0000-0000-000000000001","Text":"跨版本条目","Date":"2026-10-28T00:00:00"}]}]}
                """);
            var state = store.Load();
            var migrated = state.TodoWidgets.Single();
            Check(state.SchemaVersion == AppState.CurrentSchemaVersion
                && !migrated.IsCollapsed
                && migrated.ExpandedHeight == 0
                && migrated.WeeklyView
                && migrated.WeeklyWeekCount == 2
                && migrated.Items.Single().Text == "跨版本条目",
                "v34 待办迁移到当前版本后应保持展开并保留周历与条目");

            // 折叠状态与展开高度保存后应原样读回；手工改坏的高度回到 0。
            migrated.IsCollapsed = true;
            migrated.ExpandedHeight = 336;
            store.Save(state);
            var reloaded = store.Load().TodoWidgets.Single();
            Check(reloaded.IsCollapsed && reloaded.ExpandedHeight == 336,
                "待办折叠状态与展开高度应随状态文件持久化");
            var corrupted = store.Load();
            corrupted.TodoWidgets.Single().ExpandedHeight = -40;
            store.Save(corrupted);
            Check(store.Load().TodoWidgets.Single().ExpandedHeight == 0,
                "负的展开高度应被归一化为 0");

            // v44 -> v45：待办组件的字号与字体迁移到每张待办卡片，且多张待办卡各自持久化字号与字体。
            File.WriteAllText(
                store.StatePath,
                """
                {"SchemaVersion":44,
                "DesktopExperience":{"Components":[{"Kind":4,"IsVisible":true,"FontScale":1.35,"FontFamily":"Microsoft YaHei"}]},
                "TodoWidgets":[{"Title":"主待办"},{"Title":"副待办"}]}
                """);
            var v45 = store.Load();
            Check(v45.TodoWidgets.Count == 2
                && Math.Abs(v45.TodoWidgets[0].FontScale - 1.35) < 1e-6
                && v45.TodoWidgets[0].FontFamily == "Microsoft YaHei"
                && Math.Abs(v45.TodoWidgets[1].FontScale - 1.35) < 1e-6,
                "v44 迁移到 v45 时应将待办组件字号与字体同步到已有待办卡片");
            v45.TodoWidgets[1].FontScale = 0.9;
            v45.TodoWidgets[1].FontFamily = "SimSun";
            store.Save(v45);
            var reloadedMulti = store.Load();
            Check(Math.Abs(reloadedMulti.TodoWidgets[0].FontScale - 1.35) < 1e-6
                && Math.Abs(reloadedMulti.TodoWidgets[1].FontScale - 0.9) < 1e-6
                && reloadedMulti.TodoWidgets[1].FontFamily == "SimSun",
                "第二张待办卡片应能独立持久化自己的字号与字体");

            // 自动备份上限裁剪：保留手动备份，自动备份最多保留 MaximumAutomaticBackups 份，且旧状态文件迁移快照不会被误删。
            var manualBackup = store.CreateBackup(reloadedMulti);
            for (var i = 0; i < 22; i++)
            {
                File.Delete(store.StatePath + ".bak");
                File.WriteAllText(store.StatePath, "{ invalid json " + i);
                _ = store.Load();
            }
            foreach (var existing in Directory.EnumerateFiles(store.BackupDirectory, "widgets-unreadable-*.json"))
            {
                File.SetLastWriteTimeUtc(existing, DateTime.UtcNow.AddDays(4));
            }
            File.WriteAllText(store.StatePath, """{"SchemaVersion":44,"TodoWidgets":[{"Title":"旧文件待迁移"}]}""");
            File.SetLastWriteTimeUtc(store.StatePath, DateTime.UtcNow.AddDays(-30));
            var migratedOldFile = store.Load();
            store.Save(migratedOldFile);

            var backups = store.ListBackups();
            var autoCount = backups.Count(path =>
            {
                var name = Path.GetFileName(path);
                return name.StartsWith("widgets-before-migration-", StringComparison.Ordinal)
                    || name.StartsWith("widgets-unreadable-", StringComparison.Ordinal)
                    || name.StartsWith("widgets-newer-schema-", StringComparison.Ordinal);
            });
            Check(backups.Contains(manualBackup), "自动备份裁剪不得删除用户手动备份");
            Check(backups.Any(path => Path.GetFileName(path).StartsWith("widgets-before-migration-", StringComparison.Ordinal)),
                "旧修改时间的状态文件在迁移备份后不应被立即当作旧备份误删");
            Check(autoCount == LocalStateStore.MaximumAutomaticBackups,
                $"自动备份数量应严格裁剪为上限 {LocalStateStore.MaximumAutomaticBackups}（实际 {autoCount}）");
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, true);
            }
        }
    }

    internal static void TestQuickPlaceRules()
    {
        var defaults = QuickPlaceRules.Normalize(null);
        Check(defaults.Select(item => item.Name).SequenceEqual(["此电脑", "桌面", "文档", "下载", "图片", "回收站"]),
            "没有保存过的快捷入口应是默认的六个系统位置");
        var many = Enumerable.Range(0, 20)
            .Select(index => new QuickPlaceState { Icon = "browser", Name = $"站点{index}", Target = $@"F:\站点{index}" })
            .ToList();
        many.Insert(0, new QuickPlaceState { Icon = "nope", Name = "", Target = @"F:\下载" });
        many.Insert(1, new QuickPlaceState { Icon = "music", Name = "空", Target = " " });
        var normalized = QuickPlaceRules.Normalize(many);
        Check(normalized.Count == QuickPlaceRules.MaximumItems, "快捷入口最多保留 12 个");
        Check(normalized[0] is { Icon: QuickPlaceRules.FolderIcon, Name: "文件夹", Target: @"F:\下载" },
            "未知图标回到文件夹图标，空名称用图标名");
        Check(normalized.All(item => item.Name != "空"), "没有位置的项不保存");
    }

    internal static void TestFirstSaveAfterLoadSkipsRedundantDiskReadAndPreservesProtections()
    {
        var preloadTaskField = typeof(LocalStateStore).GetField("_backupPreloadTask",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        // 1. A first save right after Load keeps a valid .bak and still rotates on a real change.
        var temp = Directory.CreateTempSubdirectory("BingLan-state-load-save-reuse-");
        try
        {
            var seedStore = new LocalStateStore(temp.FullName);
            var seed = LocalStateStore.CreateDefault();
            seed.NoteWidgets.Add(new NoteWidgetState { Content = "第一版" });
            seedStore.Save(seed);
            seed.NoteWidgets[0].Content = "第二版";
            seedStore.Save(seed);
            var originalBak = File.ReadAllText(seedStore.StatePath + ".bak");

            var store = new LocalStateStore(temp.FullName, preloadBackupInBackground: true);
            var loaded = store.Load();
            (preloadTaskField.GetValue(store) as Task)?.GetAwaiter().GetResult();
            store.Save(loaded);
            Check(File.ReadAllText(store.StatePath + ".bak") == originalBak,
                "首次无变化保存不得覆盖已有有效 .bak");

            loaded.NoteWidgets[0].Content = "第三版";
            store.Save(loaded);
            var bakVerifyDir = Path.Combine(temp.FullName, "verify-bak");
            Directory.CreateDirectory(bakVerifyDir);
            File.Copy(store.StatePath + ".bak", Path.Combine(bakVerifyDir, "widgets.json"), overwrite: true);
            Check(!File.Exists(store.StatePath + ".tmp")
                && new LocalStateStore(temp.FullName).Load().NoteWidgets.Single().Content == "第三版"
                && new LocalStateStore(bakVerifyDir).Load().NoteWidgets.Single().Content == "第二版",
                "修改保存应经临时文件原子替换并轮换上一版为有效 .bak");

            // A primary replaced behind the store with the same length and timestamp is judged by
            // its bytes, so an unreadable file is archived instead of rotated over the valid .bak.
            var spoofDir = Path.Combine(temp.FullName, "spoof");
            Directory.CreateDirectory(spoofDir);
            var spoofSeed = new LocalStateStore(spoofDir);
            var spoofState = LocalStateStore.CreateDefault();
            spoofState.NoteWidgets.Add(new NoteWidgetState { Content = "旧版" });
            spoofSeed.Save(spoofState);
            spoofState.NoteWidgets[0].Content = "新版";
            spoofSeed.Save(spoofState);
            var spoofStore = new LocalStateStore(spoofDir, preloadBackupInBackground: true);
            var spoofLoaded = spoofStore.Load();
            (preloadTaskField.GetValue(spoofStore) as Task)?.GetAwaiter().GetResult();
            var spoofBak = File.ReadAllText(spoofStore.StatePath + ".bak");
            var primaryInfo = new FileInfo(spoofStore.StatePath);
            var stamp = primaryInfo.LastWriteTimeUtc;
            File.WriteAllBytes(spoofStore.StatePath, Enumerable.Repeat((byte)'x', (int)primaryInfo.Length).ToArray());
            File.SetLastWriteTimeUtc(spoofStore.StatePath, stamp);
            spoofStore.Save(spoofLoaded);
            Check(File.ReadAllText(spoofStore.StatePath + ".bak") == spoofBak
                && spoofStore.ListBackups().Any(path => Path.GetFileName(path).StartsWith("widgets-unreadable-", StringComparison.Ordinal)),
                "被替换成同长度、同修改时间的坏主文件必须存档，不得轮换进 .bak");

            // Main file held open for writing by another process (FileAccess.Write, FileShare.Read) must still report Unavailable.
            var writeLockedThrew = false;
            using (File.Open(store.StatePath, FileMode.Open, FileAccess.Write, FileShare.Read))
            {
                try
                {
                    store.Save(loaded);
                }
                catch (IOException)
                {
                    writeLockedThrew = true;
                }
            }
            Check(writeLockedThrew, "主文件被其他进程以写方式占用时，保存仍必须报 IOException（不可用）");

            // 2. Corrupt .bak: unchanged Save MUST rebuild a valid .bak from primary.
            var corruptBakDir = Path.Combine(temp.FullName, "corrupt-bak");
            Directory.CreateDirectory(corruptBakDir);
            var corruptSeed = new LocalStateStore(corruptBakDir);
            var corruptState = LocalStateStore.CreateDefault();
            corruptState.NoteWidgets.Add(new NoteWidgetState { Content = "完好主文件" });
            corruptSeed.Save(corruptState);
            File.WriteAllText(corruptSeed.StatePath + ".bak", "{ broken json backup }");

            var corruptStore = new LocalStateStore(corruptBakDir, preloadBackupInBackground: true);
            var loadedWithCorruptBak = corruptStore.Load();
            (preloadTaskField.GetValue(corruptStore) as Task)?.GetAwaiter().GetResult();
            corruptStore.Save(loadedWithCorruptBak);
            var corruptBakVerify = Path.Combine(temp.FullName, "verify-corrupt-bak");
            Directory.CreateDirectory(corruptBakVerify);
            File.Copy(corruptStore.StatePath + ".bak", Path.Combine(corruptBakVerify, "widgets.json"), overwrite: true);
            Check(new LocalStateStore(corruptBakVerify).Load().NoteWidgets.Single().Content == "完好主文件",
                ".bak 损坏时，内容未变的保存仍必须用主文件重建有效备份");

            // 3. Newer-schema .bak: unchanged Save MUST rebuild a valid current-schema .bak from primary.
            var futureBakDir = Path.Combine(temp.FullName, "future-bak");
            Directory.CreateDirectory(futureBakDir);
            var futureBakSeed = new LocalStateStore(futureBakDir);
            var futureBakState = LocalStateStore.CreateDefault();
            futureBakState.NoteWidgets.Add(new NoteWidgetState { Content = "当前版本主文件" });
            futureBakSeed.Save(futureBakState);
            File.WriteAllText(futureBakSeed.StatePath + ".bak",
                $$"""{"SchemaVersion":{{AppState.CurrentSchemaVersion + 5}},"NoteWidgets":[{"Content":"新版备份"}]}""");

            var futureBakStore = new LocalStateStore(futureBakDir, preloadBackupInBackground: true);
            var loadedWithFutureBak = futureBakStore.Load();
            (preloadTaskField.GetValue(futureBakStore) as Task)?.GetAwaiter().GetResult();
            futureBakStore.Save(loadedWithFutureBak);
            var futureBakVerify = Path.Combine(temp.FullName, "verify-future-bak");
            Directory.CreateDirectory(futureBakVerify);
            File.Copy(futureBakStore.StatePath + ".bak", Path.Combine(futureBakVerify, "widgets.json"), overwrite: true);
            Check(new LocalStateStore(futureBakVerify).Load().NoteWidgets.Single().Content == "当前版本主文件",
                ".bak 为较新 SchemaVersion 时，内容未变的保存仍必须用主文件重建当前版本有效备份");

            // 4. Newer SchemaVersion in primary is still archived on Load and Save.
            var newerDir = Path.Combine(temp.FullName, "newer");
            Directory.CreateDirectory(newerDir);
            var newerStore = new LocalStateStore(newerDir);
            var futureJson = $$"""{"SchemaVersion":{{AppState.CurrentSchemaVersion + 5}},"NoteWidgets":[{"Content":"新版数据"}]}""";
            File.WriteAllText(newerStore.StatePath, futureJson);
            var loadedFuture = newerStore.Load();
            Check(newerStore.ListBackups().Any(path => Path.GetFileName(path).StartsWith("widgets-newer-schema-", StringComparison.Ordinal)),
                "读到较新 SchemaVersion 时 Load 必须先存档");
            newerStore.Save(loadedFuture);
            Check(newerStore.ListBackups().Any(path => File.ReadAllText(path) == futureJson),
                "读到较新 SchemaVersion 时 Save 仍必须保留原文件存档");

            // 5. Unavailable primary on Load must keep _loadedFromUnavailableState semantics and refuse Save.
            var lockedDir = Path.Combine(temp.FullName, "locked");
            Directory.CreateDirectory(lockedDir);
            var lockedSeed = new LocalStateStore(lockedDir);
            var lockedState = LocalStateStore.CreateDefault();
            lockedState.NoteWidgets.Add(new NoteWidgetState { Content = "受保护原件" });
            lockedSeed.Save(lockedState);
            lockedState.NoteWidgets[0].Content = "受保护最新";
            lockedSeed.Save(lockedState);
            var lockedStore = new LocalStateStore(lockedDir);
            AppState recoveredFromBak;
            using (File.Open(lockedStore.StatePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
            {
                recoveredFromBak = lockedStore.Load();
            }
            Check(lockedStore.RequiresReloadBeforeSaving, "主文件不可用时 _loadedFromUnavailableState 语义必须保持");
            var threw = false;
            try
            {
                lockedStore.Save(recoveredFromBak);
            }
            catch (IOException)
            {
                threw = true;
            }
            Check(threw && new LocalStateStore(lockedDir).Load().NoteWidgets.Single().Content == "受保护最新",
                "主文件不可用恢复后即使锁已释放也不得用备份覆盖原主文件");
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
