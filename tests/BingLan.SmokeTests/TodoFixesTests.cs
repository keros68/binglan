using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.SmokeTests;

/// <summary>
/// Regression tests for CarryOverIncomplete legacy schema migration (v76 -> v77) and
/// custom date-range to-do report generation.
/// </summary>
public static class TodoFixesTests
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
        TestCarryOverLegacyMigrationAndExplicitFalsePreservation();
        TestRangeReportCompletedOnlyAndCarryOverCompletionDate();
        TestRangeReportReversedDatesAndOrdering();
        TestRangeReportFullModeAndEmptyRanges();
        TestRangePresetsAndFileNames();
        TestExportDateParsing();
    }

    private static void TestCarryOverLegacyMigrationAndExplicitFalsePreservation()
    {
        Assert(AppState.CurrentSchemaVersion >= 77,
            $"SchemaVersion 应已递增至至少 77，当前为 {AppState.CurrentSchemaVersion}");

        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-todo-carryover-mig-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var store = new LocalStateStore(temp);
            var yesterday = new DateTime(2026, 12, 6);
            var today = new DateTime(2026, 12, 7);

            // 1. Pre-v77 state file with explicit serialized "CarryOverIncomplete": false across multiple cards.
            File.WriteAllText(store.StatePath, $$"""
                {
                  "SchemaVersion": 76,
                  "TodoWidgets": [
                    {
                      "Title": "工作待办",
                      "CarryOverIncomplete": false,
                      "Items": [
                        { "Text": "昨日未完成任务", "Date": "2026-12-06T00:00:00", "IsCompleted": false, "Order": 0 },
                        { "Text": "昨日已完成任务", "Date": "2026-12-06T00:00:00", "IsCompleted": true, "Order": 1 }
                      ]
                    },
                    {
                      "Title": "生活待办",
                      "CarryOverIncomplete": false,
                      "Items": [
                        { "Text": "买菜", "Date": "2026-12-05T00:00:00", "IsCompleted": false, "Order": 0 }
                      ]
                    }
                  ]
                }
                """);

            var migrated = store.Load();
            Assert(migrated.SchemaVersion == AppState.CurrentSchemaVersion,
                $"v76 状态加载后应迁移到 v{AppState.CurrentSchemaVersion}，实际 {migrated.SchemaVersion}");
            Assert(migrated.TodoWidgets.Count == 2
                && migrated.TodoWidgets.All(widget => widget.CarryOverIncomplete),
                "v76 及更早版本中序列化为 false 的 CarryOverIncomplete 应在迁移后开启");
            Assert(migrated.TodoWidgets[0].Items.Count == 2
                && migrated.TodoWidgets[0].Items[0].Text == "昨日未完成任务"
                && migrated.TodoWidgets[0].Items[0].Date == yesterday,
                "迁移不得丢失或篡改已有待办条目");
            Assert(TodoService.BelongsToTodayList(migrated.TodoWidgets[0].Items[0], today, migrated.TodoWidgets[0].CarryOverIncomplete),
                "迁移开启跨天保留后，昨日未完成待办应继续显示在今日列表");
            Assert(!TodoService.BelongsToTodayList(migrated.TodoWidgets[0].Items[1], today, migrated.TodoWidgets[0].CarryOverIncomplete),
                "昨日已完成待办不应跨天出现在今日列表");

            // 2. Older v64 file also migrates CarryOverIncomplete: false -> true.
            File.WriteAllText(store.StatePath, """
                {
                  "SchemaVersion": 64,
                  "TodoWidgets": [
                    {
                      "Title": "旧版卡片",
                      "CarryOverIncomplete": false,
                      "Items": [{ "Text": "遗留事项", "Date": "2026-12-01T00:00:00", "IsCompleted": false }]
                    }
                  ]
                }
                """);
            var fromV64 = store.Load();
            Assert(fromV64.SchemaVersion == AppState.CurrentSchemaVersion
                && fromV64.TodoWidgets.Single().CarryOverIncomplete,
                "v64 旧配置中 CarryOverIncomplete: false 应随迁移开启");

            // 3. Explicit false on current schema (v77+) must be preserved after save and reload.
            migrated.TodoWidgets[0].CarryOverIncomplete = false;
            migrated.TodoWidgets[1].CarryOverIncomplete = true;
            store.Save(migrated);

            var reloaded = store.Load();
            Assert(reloaded.SchemaVersion == AppState.CurrentSchemaVersion,
                "保存重载后应保持当前 SchemaVersion");
            Assert(!reloaded.TodoWidgets[0].CarryOverIncomplete && reloaded.TodoWidgets[1].CarryOverIncomplete,
                "新 Schema 版本下用户显式关闭的 CarryOverIncomplete=false 应在重启重载后保留");

            // 4. Directly reading a v77 file with explicit CarryOverIncomplete: false preserves false.
            File.WriteAllText(store.StatePath, $$"""
                {
                  "SchemaVersion": {{AppState.CurrentSchemaVersion}},
                  "TodoWidgets": [
                    {
                      "Title": "新版显式关闭",
                      "CarryOverIncomplete": false,
                      "Items": [{ "Text": "今日任务", "Date": "2026-12-07T00:00:00", "IsCompleted": false }]
                    }
                  ]
                }
                """);
            var currentExplicitFalse = store.Load();
            Assert(!currentExplicitFalse.TodoWidgets.Single().CarryOverIncomplete,
                "当前 SchemaVersion 的配置显式设置 CarryOverIncomplete: false 不得被改写");

            // 5. Newer future schema with explicit false must not be overwritten either.
            File.WriteAllText(store.StatePath, $$"""
                {
                  "SchemaVersion": {{AppState.CurrentSchemaVersion + 1}},
                  "TodoWidgets": [
                    {
                      "Title": "未来版本卡片",
                      "CarryOverIncomplete": false,
                      "Items": []
                    }
                  ]
                }
                """);
            var futureState = store.Load();
            Assert(!futureState.TodoWidgets.Single().CarryOverIncomplete,
                "高于当前版本的配置不应被旧迁移覆盖 CarryOverIncomplete");
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    private static void TestRangeReportCompletedOnlyAndCarryOverCompletionDate()
    {
        var start = new DateTime(2026, 12, 1);
        var end = new DateTime(2026, 12, 7);
        static DateTimeOffset LocalStamp(int year, int month, int day, int hour = 15)
        {
            var local = new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Unspecified);
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        }

        var widget = new TodoWidgetState
        {
            Items =
            [
                // Carried-over item created/dated in November, completed inside December range -> MUST be included on 12-02.
                new TodoItemState
                {
                    Text = "整理  上月\n遗留文档",
                    Date = new DateTime(2026, 11, 25),
                    IsCompleted = true,
                    CompletedDate = LocalStamp(2026, 12, 2, 10),
                    Order = 5
                },
                // Legacy completed item without CompletedDate -> falls back to Date (12-01).
                new TodoItemState
                {
                    Text = "旧版已完成项",
                    Date = new DateTime(2026, 12, 1),
                    IsCompleted = true,
                    CompletedDate = null,
                    Order = 2
                },
                // Dated inside range, completed AFTER range -> excluded from this completed range.
                new TodoItemState
                {
                    Text = "延后完成项",
                    Date = new DateTime(2026, 12, 3),
                    IsCompleted = true,
                    CompletedDate = LocalStamp(2026, 12, 10, 9),
                    Order = 1
                },
                // Completed on end boundary day (inclusive).
                new TodoItemState
                {
                    Text = "发布回归验证",
                    Date = new DateTime(2026, 12, 7),
                    IsCompleted = true,
                    CompletedDate = LocalStamp(2026, 12, 7, 18),
                    Order = 0
                },
                // Completed undated item with CompletedDate inside range -> included on CompletedDate.
                new TodoItemState
                {
                    Text = "无原日期但有完成时间",
                    Date = null,
                    IsCompleted = true,
                    CompletedDate = LocalStamp(2026, 12, 4, 11),
                    Order = 3
                },
                // Completed item with neither CompletedDate nor Date -> safely excluded.
                new TodoItemState
                {
                    Text = "完全无日期已完成",
                    Date = null,
                    IsCompleted = true,
                    CompletedDate = null,
                    Order = 4
                },
                // Incomplete item in range -> excluded when completedOnly=true.
                new TodoItemState
                {
                    Text = "待评审需求",
                    Date = new DateTime(2026, 12, 5),
                    IsCompleted = false,
                    Order = 6
                },
                // Blank completed item -> excluded.
                new TodoItemState
                {
                    Text = "   \t ",
                    Date = new DateTime(2026, 12, 2),
                    IsCompleted = true,
                    CompletedDate = LocalStamp(2026, 12, 2, 12),
                    Order = 7
                },
                // Event & countdown in range -> excluded even if IsCompleted were true.
                new TodoItemState
                {
                    Text = "周会行程",
                    Date = new DateTime(2026, 12, 2),
                    Kind = TodoItemKind.Event,
                    IsCompleted = true,
                    CompletedDate = LocalStamp(2026, 12, 2, 13),
                    Order = 8
                },
                new TodoItemState
                {
                    Text = "发版倒数日",
                    Date = new DateTime(2026, 12, 3),
                    DeadlineDate = new DateTime(2026, 12, 3),
                    Kind = TodoItemKind.Countdown,
                    IsCompleted = true,
                    CompletedDate = LocalStamp(2026, 12, 3, 14),
                    Order = 9
                }
            ]
        };

        var result = TodoReportRules.BuildRangeReportResult(widget, start, end, completedOnly: true);
        Assert(result.CompletedCount == 4 && result.OpenCount == 0 && result.TotalCount == 4,
            $"仅导出已完成项应命中 4 项，实际 Completed={result.CompletedCount}, Open={result.OpenCount}");
        Assert(TodoReportRules.CountRangeItems(widget, start, end, completedOnly: true) == 4,
            "CountRangeItems 应与报告命中数一致");

        var report = TodoReportRules.BuildRangeReport(widget, start, end);
        Assert(report == result.Text, "BuildRangeReport 与 BuildRangeReportResult.Text 应一致");

        var lines = report.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).ToList();
        Assert(lines[0] == "# 已完成待办（2026-12-01 ~ 2026-12-07）",
            $"仅已完成模式标题不符：{lines[0]}");
        Assert(lines[1] == "## 已完成（4）", $"已完成分段标题不符：{lines[1]}");
        Assert(lines[2] == "- 12-01 周二 旧版已完成项", $"第 1 条不符：{lines[2]}");
        Assert(lines[3] == "- 12-02 周三 整理 上月 遗留文档", $"跨天完成项应按完成日期归类并折叠空白：{lines[3]}");
        Assert(lines[4] == "- 12-04 周五 无原日期但有完成时间", $"无原日期完成项应使用 CompletedDate：{lines[4]}");
        Assert(lines[5] == "- 12-07 周一 发布回归验证", $"结束边界日完成项应包含：{lines[5]}");
        Assert(!report.Contains("延后完成项")
            && !report.Contains("待评审需求")
            && !report.Contains("完全无日期已完成")
            && !report.Contains("周会行程")
            && !report.Contains("发版倒数日"),
            "超出完成时间范围、未完成、无有效日期、行程和倒数日不应出现在仅已完成导出中");
    }

    private static void TestRangeReportReversedDatesAndOrdering()
    {
        static DateTimeOffset LocalStamp(int year, int month, int day, int hour)
        {
            var local = new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Unspecified);
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        }

        var widget = new TodoWidgetState
        {
            Items =
            [
                new TodoItemState
                {
                    Text = "同日后序",
                    Date = new DateTime(2026, 12, 3),
                    IsCompleted = true,
                    CompletedDate = LocalStamp(2026, 12, 3, 9),
                    Order = 10
                },
                new TodoItemState
                {
                    Text = "同日前序跨天",
                    Date = new DateTime(2026, 11, 30),
                    IsCompleted = true,
                    CompletedDate = LocalStamp(2026, 12, 3, 19),
                    Order = 2
                },
                new TodoItemState
                {
                    Text = "更早一天",
                    Date = new DateTime(2026, 12, 2),
                    IsCompleted = true,
                    CompletedDate = LocalStamp(2026, 12, 2, 18),
                    Order = 99
                }
            ]
        };

        var forward = TodoReportRules.BuildRangeReport(
            widget,
            new DateTime(2026, 12, 1, 23, 59, 59),
            new DateTime(2026, 12, 5, 8, 30, 0),
            completedOnly: true);
        var reversed = TodoReportRules.BuildRangeReport(
            widget,
            new DateTime(2026, 12, 5, 18, 0, 0),
            new DateTime(2026, 12, 1, 6, 0, 0),
            completedOnly: true);

        Assert(forward == reversed, "起止日期倒序或携带时分秒时应自动归整为同一结果");
        var lines = reversed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).ToList();
        Assert(lines[0] == "# 已完成待办（2026-12-01 ~ 2026-12-05）", "倒序输入应自动交换为正序日期范围");
        Assert(lines[2] == "- 12-02 周三 更早一天"
            && lines[3] == "- 12-03 周四 同日前序跨天"
            && lines[4] == "- 12-03 周四 同日后序",
            "应先按有效日期升序，再按 Order 升序排列");
    }

    private static void TestRangeReportFullModeAndEmptyRanges()
    {
        var start = new DateTime(2026, 12, 1);
        var end = new DateTime(2026, 12, 7);
        static DateTimeOffset LocalStamp(int year, int month, int day)
        {
            var local = new DateTime(year, month, day, 14, 0, 0, DateTimeKind.Unspecified);
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        }

        var widget = new TodoWidgetState
        {
            Items =
            [
                new TodoItemState
                {
                    Text = "历史跨天完成",
                    Date = new DateTime(2026, 11, 28),
                    IsCompleted = true,
                    CompletedDate = LocalStamp(2026, 12, 2),
                    Order = 0
                },
                new TodoItemState
                {
                    Text = "范围内未完成二",
                    Date = new DateTime(2026, 12, 6),
                    IsCompleted = false,
                    Order = 1
                },
                new TodoItemState
                {
                    Text = "范围内未完成一",
                    Date = new DateTime(2026, 12, 3),
                    IsCompleted = false,
                    Order = 2
                },
                new TodoItemState
                {
                    Text = "范围外未完成",
                    Date = new DateTime(2026, 11, 29),
                    IsCompleted = false,
                    Order = 3
                },
                new TodoItemState
                {
                    Text = "范围内行程",
                    Date = new DateTime(2026, 12, 4),
                    Kind = TodoItemKind.Event,
                    Order = 4
                },
                new TodoItemState
                {
                    Text = "范围内倒数日",
                    Date = new DateTime(2026, 12, 5),
                    DeadlineDate = new DateTime(2026, 12, 5),
                    Kind = TodoItemKind.Countdown,
                    Order = 5
                }
            ]
        };

        var full = TodoReportRules.BuildRangeReportResult(widget, start, end, completedOnly: false);
        Assert(full.CompletedCount == 1 && full.OpenCount == 2 && full.TotalCount == 3,
            $"完整模式应统计 1 项已完成与 2 项未完成，实际 Completed={full.CompletedCount}, Open={full.OpenCount}");

        var lines = full.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).ToList();
        Assert(lines[0] == "# 待办记录（2026-12-01 ~ 2026-12-07）", $"完整模式标题不符：{lines[0]}");
        Assert(lines.Contains("## 已完成（1）") && lines.Contains("## 未完成（2）"),
            "完整模式应包含已完成与未完成两段");
        Assert(lines.IndexOf("- 12-03 周四 范围内未完成一") < lines.IndexOf("- 12-06 周日 范围内未完成二"),
            "未完成段应按日期升序排列");
        Assert(!full.Text.Contains("范围外未完成")
            && !full.Text.Contains("范围内行程")
            && !full.Text.Contains("范围内倒数日"),
            "范围外条目、行程和倒数日不应进入完整模式导出");

        var emptyCompletedOnly = TodoReportRules.BuildRangeReportResult(new TodoWidgetState(), start, end, completedOnly: true);
        Assert(emptyCompletedOnly.TotalCount == 0
            && emptyCompletedOnly.Text.Contains("# 已完成待办（2026-12-01 ~ 2026-12-07）")
            && emptyCompletedOnly.Text.EndsWith("该时间段内没有已完成待办。", StringComparison.Ordinal),
            "空区间仅已完成模式应给出明确空提示");

        var emptyFull = TodoReportRules.BuildRangeReportResult(new TodoWidgetState(), start, end, completedOnly: false);
        Assert(emptyFull.TotalCount == 0
            && emptyFull.Text.Contains("# 待办记录（2026-12-01 ~ 2026-12-07）")
            && emptyFull.Text.EndsWith("该时间段内没有待办记录。", StringComparison.Ordinal),
            "空区间完整模式应给出明确空提示");
    }

    private static void TestRangePresetsAndFileNames()
    {
        // 2026-12-07 is Monday.
        var monday = new DateTime(2026, 12, 7);
        Assert(TodoReportRules.GetPresetRange(TodoReportRangePreset.ThisWeek, monday, weekStartsOnSunday: false)
            == (new DateTime(2026, 12, 7), new DateTime(2026, 12, 13)),
            "周一始本周应为 12-07 ~ 12-13");
        Assert(TodoReportRules.GetPresetRange(TodoReportRangePreset.ThisWeek, monday, weekStartsOnSunday: true)
            == (new DateTime(2026, 12, 6), new DateTime(2026, 12, 12)),
            "周日始本周应为 12-06 ~ 12-12");
        Assert(TodoReportRules.GetPresetRange(TodoReportRangePreset.LastWeek, monday, weekStartsOnSunday: false)
            == (new DateTime(2026, 11, 30), new DateTime(2026, 12, 6)),
            "周一始上周应为 11-30 ~ 12-06");
        Assert(TodoReportRules.GetPresetRange(TodoReportRangePreset.ThisMonth, new DateTime(2024, 2, 15))
            == (new DateTime(2024, 2, 1), new DateTime(2024, 2, 29)),
            "闰年二月本月应为 02-01 ~ 02-29");
        Assert(TodoReportRules.GetPresetRange(TodoReportRangePreset.Last7Days, monday)
            == (new DateTime(2026, 12, 1), new DateTime(2026, 12, 7)),
            "最近 7 天应包含今天共 7 天");
        Assert(TodoReportRules.GetPresetRange(TodoReportRangePreset.Last30Days, monday)
            == (new DateTime(2026, 11, 8), new DateTime(2026, 12, 7)),
            "最近 30 天应包含今天共 30 天");

        Assert(TodoReportRules.BuildRangeFileName(new DateTime(2026, 12, 7), new DateTime(2026, 12, 1), completedOnly: true)
            == "已完成待办-2026-12-01至2026-12-07.md",
            "仅已完成导出默认文件名应包含归整后的起止日期");
        Assert(TodoReportRules.BuildRangeFileName(new DateTime(2026, 12, 1), new DateTime(2026, 12, 7), completedOnly: false)
            == "待办记录-2026-12-01至2026-12-07.md",
            "完整模式导出默认文件名应区分前缀");
    }

    private static void TestExportDateParsing()
    {
        var expectedDec1 = new DateTime(2026, 12, 1);
        var validCases = new (string Input, DateTime Expected, string Label)[]
        {
            ("２０２６－１２－０１", expectedDec1, "全角数字与全角短横"),
            ("２０２６—１２—０１", expectedDec1, "全角数字与长破折号"),
            ("２０２６–１２–０１", expectedDec1, "全角数字与短破折号"),
            ("２０２６／１２／０１", expectedDec1, "全角数字与全角斜杠"),
            ("２０２６、１２、０１", expectedDec1, "全角数字与顿号"),
            ("２０２６．１２．０１", expectedDec1, "全角数字与全角点号"),
            ("２０２６。１２。０１", expectedDec1, "全角数字与中文句号"),
            ("２０２６年１２月０１日", expectedDec1, "全角数字与中文年月日"),
            ("２０２６年１月５日", new DateTime(2026, 1, 5), "全角单位数月日"),
            ("　２０２６－１２－０１　", expectedDec1, "全角首尾空格"),
            ("2026－１２－01", expectedDec1, "全半角混输"),
            ("2026-12-01", expectedDec1, "标准 ISO 日期"),
            ("2026-1-5", new DateTime(2026, 1, 5), "半角非补零短横日期"),
            ("2026/12/01", expectedDec1, "半角斜杠日期"),
            ("2026.12.01", expectedDec1, "半角点号日期"),
            ("2026年12月1日", expectedDec1, "半角数字中文年月日"),
            ("２０２４－０２－２９", new DateTime(2024, 2, 29), "全角闰年二月二十九日"),
            ("１９９０－０１－０１", new DateTime(1990, 1, 1), "1990 下限边界")
        };

        foreach (var (input, expected, label) in validCases)
        {
            var ok = TodoReportRules.TryParseExportDate(input, out var parsed);
            Assert(ok && parsed == expected,
                $"导出日期解析应接受{label}（{input} -> {expected:yyyy-MM-dd}），实际 ok={ok}, parsed={parsed:yyyy-MM-dd}");
        }

        var invalidCases = new (string? Input, string Label)[]
        {
            (null, "null"),
            ("", "空串"),
            ("   ", "半角空白"),
            ("　　", "全角空白"),
            ("２０２６－０２－３０", "全角不存在的二月三十日"),
            ("２０２６－０２－２９", "全角平年二月二十九日"),
            ("２０２６－１３－０１", "全角越界月份"),
            ("２０２６－００－１０", "全角零月"),
            ("１９８９－１２－３１", "早于 1990 年的日期"),
            ("2026-02-30", "半角不存在的二月三十日"),
            ("不是日期", "非日期文本")
        };

        foreach (var (input, label) in invalidCases)
        {
            var ok = TodoReportRules.TryParseExportDate(input, out var parsed);
            Assert(!ok && parsed == default,
                $"导出日期解析应拒绝{label}（{input ?? "<null>"}），实际 ok={ok}, parsed={parsed:yyyy-MM-dd}");
        }
    }
}
