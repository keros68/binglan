using BingLan.Core.Models;
using BingLan.Core.Services;

/// <summary>硬件点名卡：默认卡补建、状态文件解析、总灯/类灯折算、明细折算与陈旧判定。</summary>
internal static class RollCallTests
{
    internal static void RunAll()
    {
        TestEnsureDefaultCard();
        TestTitleRules();
        TestParseFullStatus();
        TestParseToleratesGarbage();
        TestLightsAndStaleness();
        TestDetailRows();
        TestDetailLayout();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void TestEnsureDefaultCard()
    {
        var state = new AppState();
        Check(RollCallService.EnsureDefaultCard(state) == 1, "first ensure adds one card");
        Check(state.RollCallWidgets.Count == 1, "exactly one card after ensure");
        Check(state.RollCallWidgets[0].Title == WidgetTitleRules.DefaultRollCallTitle,
            "default card carries the roll-call title");
        Check(RollCallService.EnsureDefaultCard(state) == 0, "second ensure is a no-op");
        Check(AppState.CurrentSchemaVersion == 68, "schema version is 68");
    }

    private static void TestTitleRules()
    {
        var widget = RollCallService.CreateDefaultWidget();
        RollCallService.CommitTitle(widget, "  ");
        Check(widget.Title == "硬件点名", "blank title falls back to the default");
        RollCallService.CommitTitle(widget, "点名卡", ["点名卡"]);
        Check(widget.Title == "点名卡 2", "duplicate titles gain a suffix");
    }

    private const string FullStatusJson = """
    {
      "版本": 1,
      "模式": "跟班",
      "扫描时间": "2026-11-29 23:12:04",
      "时间戳": 1765000000,
      "总状态": "有异常",
      "扫描失败": null,
      "基线": {"有基线": true, "状态": "ok", "件数": 15},
      "应到": 15,
      "实到": 14,
      "实扫": 14,
      "缺件": ["罗技 USB 接收器 C539"],
      "被换": [],
      "多出": [],
      "配对问题": [],
      "配对提醒": ["C539 接收器的 G Pro 没问到"],
      "真身核对": {"ledger": "华硕 RTX 5070 Ti", "direct": "GTX 1070 Ti",
                   "consistent": false, "vs_baseline": true},
      "查询降级": [],
      "指令执行": {"指令": "save_baseline", "结果": "已存基线（15 件）", "时间": "2026-11-29 23:10:00"},
      "卡片": [
        {"类别": "处理器", "状态": "在", "应到": 1, "实到": 1, "缺件": [], "多出": []},
        {"类别": "接收器", "状态": "缺", "应到": 1, "实到": 0, "缺件": ["罗技 USB 接收器 C539"], "多出": []},
        {"类别": "无线鼠标", "状态": "未问到", "应到": 1, "实到": 0, "缺件": [], "多出": []}
      ],
      "明细": {
        "items": [["处理器", "Intel i5-12600KF", "CPUID", ""],
                  ["内存", "ADATA 16GB（A2槽）", "RAM1", "SN 123"]],
        "hidden": 9,
        "配对": [{"pid": "C539", "receiver_alive": true, "paired_answering": false,
                  "paired_name": "", "paired_serial": "", "battery_pct": null}]
      }
    }
    """;

    private static void TestParseFullStatus()
    {
        var snapshot = RollCallStatusService.Parse(FullStatusJson);
        Check(snapshot is not null, "full status parses");
        Check(snapshot!.Overall == "有异常", "overall carried through");
        Check(snapshot.HasBaseline && snapshot.BaselineCount == 15, "baseline summary parsed");
        Check(snapshot.Expected == 15 && snapshot.Present == 14 && snapshot.Scanned == 14,
            "counts parsed");
        Check(snapshot.Missing is ["罗技 USB 接收器 C539"], "missing list parsed");
        Check(snapshot.PairNotices.Count == 1, "pair notices parsed");
        Check(snapshot.GpuConsistent == false && snapshot.GpuVsBaseline == true,
            "gpu truth parsed");
        Check(snapshot.LastCommandResult == "已存基线（15 件）", "command record parsed");
        Check(snapshot.Cards.Count == 3 && snapshot.Cards[1].Status == "缺",
            "card layer parsed");
        Check(snapshot.Items.Count == 2 && snapshot.Items[1].Code == "SN 123",
            "detail items parsed with codes");
        Check(snapshot.HiddenCount == 9, "hidden count parsed");
        Check(snapshot.Paired.Count == 1 && snapshot.Paired[0].ReceiverAlive
            && !snapshot.Paired[0].PairedAnswering && snapshot.Paired[0].BatteryPercent is null,
            "paired layer parsed");
    }

    private static void TestParseToleratesGarbage()
    {
        Check(RollCallStatusService.Parse(null) is null, "null input yields null");
        Check(RollCallStatusService.Parse("") is null, "empty input yields null");
        Check(RollCallStatusService.Parse("{broken") is null, "broken json yields null");
        Check(RollCallStatusService.Parse("[1,2]") is null, "non-object yields null");
        var sparse = RollCallStatusService.Parse("""{"总状态": "全齐"}""");
        Check(sparse is not null && sparse.Overall == "全齐" && sparse.Cards.Count == 0,
            "sparse status parses with defaults");
    }

    private static void TestLightsAndStaleness()
    {
        var snapshot = RollCallStatusService.Parse(FullStatusJson)!;
        Check(RollCallStatusService.OverallLight(snapshot) == RollCallLight.Red,
            "有异常 maps to red");
        Check(RollCallStatusService.OverallLight(
            RollCallStatusService.Parse("""{"总状态": "全齐"}""")) == RollCallLight.Green,
            "全齐 maps to green");
        Check(RollCallStatusService.OverallLight(
            RollCallStatusService.Parse("""{"总状态": "无基线"}""")) == RollCallLight.Gray,
            "无基线 maps to gray");
        Check(RollCallStatusService.OverallLight(
            RollCallStatusService.Parse("""{"总状态": "扫描失败"}""")) == RollCallLight.Yellow,
            "扫描失败 maps to yellow");
        Check(RollCallStatusService.OverallLight(null) == RollCallLight.Gray,
            "no snapshot is gray");
        Check(RollCallStatusService.CardLight(snapshot.Cards[0]) == RollCallLight.Green, "在 is green");
        Check(RollCallStatusService.CardLight(snapshot.Cards[1]) == RollCallLight.Red, "缺 is red");
        Check(RollCallStatusService.CardLight(snapshot.Cards[2]) == RollCallLight.Yellow,
            "未问到 is yellow, never red");

        Check(!RollCallStatusService.IsStale(snapshot, snapshot.Timestamp + 240),
            "240 seconds old is still alive");
        Check(RollCallStatusService.IsStale(snapshot, snapshot.Timestamp + 241),
            "241 seconds old is stale");
        Check(RollCallStatusService.IsStale(null, snapshot.Timestamp), "no snapshot is stale");
    }

    private static void TestDetailRows()
    {
        var snapshot = RollCallStatusService.Parse(FullStatusJson)!;
        var rows = RollCallStatusService.BuildDetailRows(snapshot);
        Check(rows.Count == 3, "detail rows = present items + missing names");
        Check(rows[0].Status == "在" && rows[1].Status == "在", "present items come first");
        Check(rows[2].Status == "缺" && rows[2].Category == "接收器",
            "missing row borrows its category from the card layer");
    }

    private static void TestDetailLayout()
    {
        // Short content fits whole: viewport is the content itself, no scroll.
        Check(RollCallDetailLayout.SnapViewportHeight([20, 20, 20], 176) == 60,
            "short detail fits whole");
        Check(RollCallDetailLayout.ExpandedDelta(60) == 82,
            "expanded delta is viewport plus the 22px panel chrome");
        // Nine 20px lines need 180px: the viewport stops at eight whole lines,
        // never mid-line (the reported defect: last row cut in half).
        Check(RollCallDetailLayout.SnapViewportHeight(
            [20, 20, 20, 20, 20, 20, 20, 20, 20], 176) == 160,
            "viewport snaps to the largest whole-line prefix inside the cap");
        Check(RollCallDetailLayout.ExpandedDelta(160) == 182,
            "snapped viewport plus chrome is the expanded height");
        // A single wrapped line taller than the cap still shows its head.
        Check(RollCallDetailLayout.SnapViewportHeight([200], 176) == 176,
            "one over-cap line clamps to the cap");
        Check(RollCallDetailLayout.SnapViewportHeight([], 176) == 0,
            "no detail lines means no viewport");
        Check(RollCallDetailLayout.SnapViewportHeight([18, 18], 176) == 36,
            "two short lines fit whole");
    }
}
