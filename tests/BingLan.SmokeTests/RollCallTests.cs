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
        TestDetailRowsExtra();
        TestPairedDetailText();
        TestDetailLayout();
        TestCategoryOrderLabelsAndVisibility();
        TestIconArt();
    }

    private static void TestIconArt()
    {
        // Every category the order table knows has dedicated drawn artwork
        // (a Lucide outline icon as WPF path mini-language), so no face
        // cell ever falls back to an abstract font glyph again.
        var known =
            new[]
            {
                "处理器", "内存", "显卡", "硬盘", "主板", "显示器",
                "接收器", "鼠标", "键盘", "耳机",
                "手柄", "音箱", "音频设备", "USB设备", "蓝牙设备",
                "无线鼠标", "无线键盘", "无线设备"
            };
        Check(RollCallIconArt.Categories.Count == known.Length,
            "icon art covers exactly the known category set");
        foreach (var category in known)
        {
            Check(RollCallIconArt.Categories.Contains(category),
                $"icon art exists for {category}");
            var geometry = RollCallIconArt.GeometryFor(category);
            Check(geometry.Length > 20
                && (geometry.StartsWith('M') || geometry.StartsWith('m')),
                $"artwork for {category} is path data");
            Check(!geometry.Contains("NaN", StringComparison.Ordinal),
                $"artwork for {category} carries no NaN");
            Check(RollCallIconArt.IconNameFor(category).Length > 0,
                $"artwork for {category} names its Lucide source");
        }
        Check(RollCallIconArt.GeometryFor("光驱") == RollCallIconArt.FallbackGeometry
            && RollCallIconArt.IconNameFor("光驱") == RollCallIconArt.FallbackIconName,
            "unknown categories fall back to the generic device artwork");
        Check(RollCallIconArt.GeometryFor(null) == RollCallIconArt.FallbackGeometry,
            "a null category falls back too");
        Check(RollCallIconArt.GeometryFor("鼠标") == RollCallIconArt.GeometryFor("无线鼠标"),
            "wireless variants share the wired artwork");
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
        Check(AppState.CurrentSchemaVersion == 74, "schema version is 74");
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
      "配对提醒": ["GPW 1代接收器在，配对的G Pro 鼠标无线未连接"],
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
                  "paired_name": "", "显示名": "GPW 1代接收器的鼠标",
                  "paired_serial": "", "battery_pct": null}]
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
        Check(snapshot.Paired[0].DisplayName == "GPW 1代接收器的鼠标",
            "paired display name parsed from companion field");
    }

    private static void TestPairedDetailText()
    {
        // Owner-approved verbatim (2026-11-30): the not-answering line uses
        // the companion-composed display name (generation name + short name),
        // never the raw pid, and ends with the owner's own reason hints.
        var snapshot = RollCallStatusService.Parse(FullStatusJson)!;
        Check(RollCallStatusService.PairedDetailText(snapshot.Paired[0])
                == "配对：GPW 1代接收器的鼠标 · 无线未连接（休眠/没电/不在场）",
            "paired quiet line is the approved verbatim text");
        var answering = new RollCallPairedDevice
        {
            ReceiverPid = "C539",
            ReceiverAlive = true,
            PairedAnswering = true,
            PairedName = "G Pro Wireless Gaming Mouse",
            BatteryPercent = 80
        };
        Check(RollCallStatusService.PairedDetailText(answering)
                == "配对：G Pro Wireless Gaming Mouse · 电量 80%",
            "paired answering line keeps its own name and battery");
        answering.BatteryPercent = null;
        Check(RollCallStatusService.PairedDetailText(answering)
                == "配对：G Pro Wireless Gaming Mouse",
            "paired answering line without battery reading");
        // A pre-gen9 status file has no 显示名: fall back to the composed
        // legacy name, but the approved suffix already applies.
        var legacy = new RollCallPairedDevice { ReceiverPid = "C539" };
        Check(RollCallStatusService.PairedDetailText(legacy)
                == "配对：C539 接收器的配对设备 · 无线未连接（休眠/没电/不在场）",
            "legacy status file falls back without the old wording");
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

    private const string ExtraStatusJson = """
    {
      "总状态": "全齐",
      "应到": 1,
      "实到": 1,
      "实扫": 2,
      "缺件": [],
      "被换": [],
      "多出": ["VendorCo 15GB"],
      "多出数": 1,
      "明细": {
        "items": [["处理器", "Intel i5-12600KF", "CPUID", ""],
                  ["USB设备", "VendorCo 15GB", "USB\\VID_346D&PID_5678\\SN999", "SN SN999"]],
        "hidden": 0,
        "新增": ["USB\\VID_346D&PID_5678\\SN999"]
      }
    }
    """;

    private static void TestDetailRowsExtra()
    {
        var snapshot = RollCallStatusService.Parse(ExtraStatusJson);
        Check(snapshot is not null, "extra status parses");
        Check(snapshot!.ExtraIdents is ["USB\\VID_346D&PID_5678\\SN999"],
            "extra idents parsed from 明细.新增");
        Check(snapshot.Items[1].Ident == "USB\\VID_346D&PID_5678\\SN999",
            "item ident parsed from element 2");
        var rows = RollCallStatusService.BuildDetailRows(snapshot);
        Check(rows.Count == 2, "extra detail rows = present items only");
        Check(rows[0].Status == "在", "baseline item stays 在");
        Check(rows[1].Status == "新增" && rows[1].Name == "VendorCo 15GB",
            "off-baseline item is marked 新增 by ident");
        // A status file from an older companion (no 明细.新增) marks nothing.
        var legacy = RollCallStatusService.Parse(FullStatusJson)!;
        Check(legacy.ExtraIdents.Count == 0, "legacy status has no extra idents");
        Check(RollCallStatusService.BuildDetailRows(legacy).All(r => r.Status != "新增"),
            "legacy status marks no 新增 rows");
    }

    private static void TestDetailLayout()
    {
        // Short content fits whole: viewport is the content itself, no scroll.
        Check(RollCallDetailLayout.SnapViewportHeight([20, 20, 20], 176) == 60,
            "short detail fits whole");
        // A screen-sized cap takes the entire list at once (the owner's
        // one-gesture full expansion): twenty 20px lines under a 900px
        // screen cap give the full 400px, nothing left to scroll.
        Check(RollCallDetailLayout.SnapViewportHeight(
            [20, 20, 20, 20, 20, 20, 20, 20, 20, 20,
             20, 20, 20, 20, 20, 20, 20, 20, 20, 20], 900) == 400,
            "a screen-sized cap expands the whole list at once");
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

    private const string ScrambledStatusJson = """
    {
      "总状态": "全齐",
      "卡片": [
        {"类别": "蓝牙设备", "状态": "在", "应到": 1, "实到": 1, "缺件": [], "多出": []},
        {"类别": "耳机", "状态": "在", "应到": 1, "实到": 1, "缺件": [], "多出": []},
        {"类别": "显卡", "状态": "被换", "应到": 1, "实到": 1, "缺件": [], "多出": []},
        {"类别": "处理器", "状态": "在", "应到": 1, "实到": 1, "缺件": [], "多出": []},
        {"类别": "光驱", "状态": "在", "应到": 1, "实到": 1, "缺件": [], "多出": []},
        {"类别": "内存", "状态": "缺", "应到": 2, "实到": 1, "缺件": ["内存条"], "多出": []}
      ],
      "明细": {"items": [], "hidden": 0, "配对": []}
    }
    """;

    private static void TestCategoryOrderLabelsAndVisibility()
    {
        // The face order comes from the app's fixed table, never the file:
        // a scrambled file parses into 处理器 → 内存 → 显卡 → … → 耳机 →
        // 蓝牙设备, and a category the table does not know keeps its file
        // place at the tail.
        var snapshot = RollCallStatusService.Parse(ScrambledStatusJson)!;
        var order = snapshot.Cards.Select(card => card.Category).ToArray();
        Check(order is ["处理器", "内存", "显卡", "耳机", "蓝牙设备", "光驱"],
            "cards are reordered into the fixed display order at parse time");
        Check(RollCallStatusService.CategoryOrderIndex("处理器") == 0
            && RollCallStatusService.CategoryOrderIndex("内存") == 1
            && RollCallStatusService.CategoryOrderIndex("显卡") == 2
            && RollCallStatusService.CategoryOrderIndex("硬盘") == 3
            && RollCallStatusService.CategoryOrderIndex("主板") == 4
            && RollCallStatusService.CategoryOrderIndex("显示器") == 5
            && RollCallStatusService.CategoryOrderIndex("接收器") == 6
            && RollCallStatusService.CategoryOrderIndex("鼠标") == 7
            && RollCallStatusService.CategoryOrderIndex("键盘") == 8
            && RollCallStatusService.CategoryOrderIndex("耳机") == 9,
            "the owner's pinned ten lead the order table");
        Check(RollCallStatusService.CategoryOrderIndex("手柄") == 10
            && RollCallStatusService.CategoryOrderIndex("蓝牙设备") == 14
            && RollCallStatusService.CategoryOrderIndex("无线设备") == 17,
            "the remaining spec categories follow in spec order");
        Check(RollCallStatusService.CategoryOrderIndex("光驱")
            > RollCallStatusService.CategoryOrderIndex("无线设备"),
            "unknown categories sort past the whole table");

        // Labels are the short Chinese category names themselves.
        Check(RollCallStatusService.CategoryLabel("处理器") == "处理器"
            && RollCallStatusService.CategoryLabel("USB设备") == "USB设备"
            && RollCallStatusService.CategoryLabel("蓝牙设备") == "蓝牙设备",
            "face labels are the category names");

        // Face visibility: hidden categories leave the face only; the
        // snapshot (lamp, detail) keeps them.
        var all = RollCallStatusService.VisibleCards(snapshot, null);
        Check(all.Count == 6, "no hidden list shows everything");
        var visible = RollCallStatusService.VisibleCards(snapshot, ["蓝牙设备", "光驱"]);
        Check(visible.Select(card => card.Category).ToArray()
            is ["处理器", "内存", "显卡", "耳机"],
            "hidden categories leave the face, order preserved");
        Check(snapshot.Cards.Count == 6
            && RollCallStatusService.OverallLight(snapshot) == RollCallLight.Green,
            "the snapshot itself is untouched by face hiding");
        var hidingNothing = RollCallStatusService.VisibleCards(snapshot, ["不存在的类"]);
        Check(hidingNothing.Count == 6, "hiding an absent category changes nothing");

        // A fresh card state hides nothing.
        Check(RollCallService.CreateDefaultWidget().HiddenCategories.Count == 0,
            "default card state shows every category");
    }
}
