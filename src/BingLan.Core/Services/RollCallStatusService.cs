using System.Text.Json;
using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>
/// Reads the roll-call companion's status file (点名状态.json). The file is
/// the whole contract between the companion process and this app: Chinese
/// field names, one atomic rewrite per scan round. Parsing is tolerant — a
/// missing or half-understood file yields null or defaults, never a throw,
/// so a companion update can never take the desktop down with it.
/// </summary>
public static class RollCallStatusService
{
    /// <summary>Seconds without a fresh status timestamp before the companion counts as dead.</summary>
    public const int StaleAfterSeconds = 240;

    /// <summary>
    /// The fixed display order of hardware categories on the card face,
    /// decided by the owner: the three big parts first, then board and
    /// display, then peripherals. The first ten entries are the owner's
    /// pinned order; the rest follow the companion spec's category table.
    /// The status file's own order is never trusted — cards are sorted by
    /// this table at parse time, and categories the table does not know
    /// keep their file order after every known one.
    /// </summary>
    private static readonly string[] CategoryOrderTable =
    [
        "处理器", "内存", "显卡", "硬盘", "主板", "显示器",
        "接收器", "鼠标", "键盘", "耳机",
        "手柄", "音箱", "音频设备", "USB设备", "蓝牙设备",
        "无线鼠标", "无线键盘", "无线设备"
    ];

    /// <summary>Sort key for a category: its slot in the fixed order, or
    /// past-the-end for categories the table does not know.</summary>
    public static int CategoryOrderIndex(string? category)
    {
        var index = Array.IndexOf(CategoryOrderTable, category ?? "");
        return index >= 0 ? index : CategoryOrderTable.Length;
    }

    /// <summary>
    /// The short label printed under a category's icon on the card face.
    /// Every category in the companion spec is at most four full-width
    /// characters and fits the cell at the card's caption size, so labels
    /// are the category names themselves; shorten here — in this one
    /// place — if a longer category ever appears.
    /// </summary>
    public static string CategoryLabel(string? category) => category ?? "";

    /// <summary>
    /// The categories the card face shows: the parsed (already ordered)
    /// cards minus the ones the owner hid in settings. Hiding is display
    /// only — the hidden categories stay in the snapshot, keep feeding
    /// the overall lamp and keep being named in the detail layer.
    /// </summary>
    public static List<RollCallCardEntry> VisibleCards(
        RollCallStatusSnapshot snapshot,
        IReadOnlyCollection<string>? hiddenCategories)
    {
        if (hiddenCategories is null || hiddenCategories.Count == 0)
        {
            return snapshot.Cards;
        }
        var hidden = hiddenCategories as HashSet<string>
            ?? new HashSet<string>(hiddenCategories, StringComparer.Ordinal);
        return snapshot.Cards.Where(card => !hidden.Contains(card.Category)).ToList();
    }

    public static RollCallStatusSnapshot? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var snapshot = new RollCallStatusSnapshot
            {
                Version = GetInt(root, "版本") ?? 0,
                ScanTimeText = GetString(root, "扫描时间") ?? "",
                Timestamp = GetLong(root, "时间戳") ?? 0,
                Overall = GetString(root, "总状态") ?? "",
                ScanFailure = GetString(root, "扫描失败"),
                Expected = GetInt(root, "应到"),
                Present = GetInt(root, "实到"),
                Scanned = GetInt(root, "实扫") ?? 0,
                Missing = GetStringList(root, "缺件"),
                Replaced = GetStringList(root, "被换"),
                Extra = GetStringList(root, "多出"),
                PairProblems = GetStringList(root, "配对问题"),
                PairNotices = GetStringList(root, "配对提醒")
            };

            if (root.TryGetProperty("基线", out var baseline) && baseline.ValueKind == JsonValueKind.Object)
            {
                snapshot.HasBaseline = GetBool(baseline, "有基线") ?? false;
                snapshot.BaselineState = GetString(baseline, "状态") ?? "";
                snapshot.BaselineCount = GetInt(baseline, "件数");
            }

            if (root.TryGetProperty("真身核对", out var truth) && truth.ValueKind == JsonValueKind.Object)
            {
                snapshot.GpuLedgerName = GetString(truth, "ledger");
                snapshot.GpuDirectName = GetString(truth, "direct");
                snapshot.GpuConsistent = GetBool(truth, "consistent");
                snapshot.GpuVsBaseline = GetBool(truth, "vs_baseline");
            }

            if (root.TryGetProperty("指令执行", out var command) && command.ValueKind == JsonValueKind.Object)
            {
                snapshot.LastCommand = GetString(command, "指令");
                snapshot.LastCommandResult = GetString(command, "结果");
                snapshot.LastCommandTime = GetString(command, "时间");
            }

            if (root.TryGetProperty("卡片", out var cards) && cards.ValueKind == JsonValueKind.Array)
            {
                foreach (var card in cards.EnumerateArray())
                {
                    if (card.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    snapshot.Cards.Add(new RollCallCardEntry
                    {
                        Category = GetString(card, "类别") ?? "",
                        Status = GetString(card, "状态") ?? "",
                        Expected = GetInt(card, "应到"),
                        Present = GetInt(card, "实到") ?? 0,
                        Missing = GetStringList(card, "缺件"),
                        Extra = GetStringList(card, "多出")
                    });
                }
            }

            if (root.TryGetProperty("明细", out var detail) && detail.ValueKind == JsonValueKind.Object)
            {
                snapshot.HiddenCount = GetInt(detail, "hidden") ?? 0;
                if (detail.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 2)
                        {
                            continue;
                        }
                        snapshot.Items.Add(new RollCallDetailRow
                        {
                            Category = ElementString(item[0]),
                            Name = ElementString(item[1]),
                            Ident = item.GetArrayLength() > 2 ? ElementString(item[2]) : "",
                            Code = item.GetArrayLength() > 3 ? ElementString(item[3]) : "",
                            Status = "在"
                        });
                    }
                }
                if (detail.TryGetProperty("新增", out var extras) && extras.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in extras.EnumerateArray())
                    {
                        if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { } ident)
                        {
                            snapshot.ExtraIdents.Add(ident);
                        }
                    }
                }
                if (detail.TryGetProperty("配对", out var paired) && paired.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in paired.EnumerateArray())
                    {
                        if (entry.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }
                        snapshot.Paired.Add(new RollCallPairedDevice
                        {
                            ReceiverPid = GetString(entry, "pid") ?? "",
                            ReceiverAlive = GetBool(entry, "receiver_alive") ?? false,
                            PairedAnswering = GetBool(entry, "paired_answering") ?? false,
                            PairedName = GetString(entry, "paired_name") ?? "",
                            DisplayName = GetString(entry, "显示名") ?? "",
                            PairedSerial = GetString(entry, "paired_serial") ?? "",
                            BatteryPercent = GetInt(entry, "battery_pct")
                        });
                    }
                }
            }

            // The face order is the app's fixed table, not the file's:
            // sort once here so every consumer (face, settings, detail
            // category borrowing) sees the same order. OrderBy is stable,
            // so unknown categories keep their file order at the tail.
            snapshot.Cards = [.. snapshot.Cards.OrderBy(card => CategoryOrderIndex(card.Category))];

            return snapshot;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether the snapshot is too old to trust: the companion counts as dead.</summary>
    public static bool IsStale(RollCallStatusSnapshot? snapshot, long nowUnixSeconds) =>
        snapshot is null || snapshot.Timestamp <= 0
        || nowUnixSeconds - snapshot.Timestamp > StaleAfterSeconds;

    /// <summary>The card's overall lamp, straight from the protocol's 总状态 mapping.</summary>
    public static RollCallLight OverallLight(RollCallStatusSnapshot? snapshot) => snapshot?.Overall switch
    {
        "全齐" => RollCallLight.Green,
        "有异常" => RollCallLight.Red,
        "扫描失败" => RollCallLight.Yellow,
        _ => RollCallLight.Gray
    };

    /// <summary>The status dot for one category entry.</summary>
    public static RollCallLight CardLight(RollCallCardEntry? entry) => entry?.Status switch
    {
        "在" => RollCallLight.Green,
        "缺" or "被换" => RollCallLight.Red,
        "未问到" => RollCallLight.Yellow,
        _ => RollCallLight.Gray
    };

    /// <summary>
    /// The detail layer's rows: everything present (from the item list), then
    /// the missing and swapped names the comparison called out. Missing names
    /// borrow their category from the card layer when it knows it.
    /// </summary>
    public static List<RollCallDetailRow> BuildDetailRows(RollCallStatusSnapshot snapshot)
    {
        var rows = new List<RollCallDetailRow>(snapshot.Items);
        // Present-but-not-on-the-baseline items are marked 新增 by ident
        // (the companion lists their idents under 明细.新增): matching by
        // identity, never by name, so a same-named baseline item keeps 在.
        if (snapshot.ExtraIdents.Count > 0)
        {
            var extraIdents = new HashSet<string>(snapshot.ExtraIdents, StringComparer.Ordinal);
            foreach (var row in rows)
            {
                if (row.Status == "在" && extraIdents.Contains(row.Ident))
                {
                    row.Status = "新增";
                }
            }
        }
        var categoryByMissingName = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var card in snapshot.Cards)
        {
            foreach (var name in card.Missing)
            {
                categoryByMissingName.TryAdd(name, card.Category);
            }
        }

        foreach (var name in snapshot.Missing)
        {
            rows.Add(new RollCallDetailRow
            {
                Category = categoryByMissingName.GetValueOrDefault(name, ""),
                Name = name,
                Status = "缺"
            });
        }
        foreach (var name in snapshot.Replaced)
        {
            if (snapshot.Missing.Contains(name))
            {
                continue;
            }
            rows.Add(new RollCallDetailRow
            {
                Category = categoryByMissingName.GetValueOrDefault(name, ""),
                Name = name,
                Status = "被换"
            });
        }
        return rows;
    }

    /// <summary>
    /// One paired-device line for the detail layer. The device name comes
    /// from the companion (paired_name when it answered, its composed
    /// 显示名 otherwise) — never composed here from the raw receiver pid.
    /// The not-answering wording is owner-approved verbatim (2026-11-30):
    /// state the wireless link plainly, with the owner's own reason hints.
    /// </summary>
    public static string PairedDetailText(RollCallPairedDevice paired)
    {
        var name = !string.IsNullOrWhiteSpace(paired.PairedName)
            ? paired.PairedName
            : !string.IsNullOrWhiteSpace(paired.DisplayName)
                ? paired.DisplayName
                : $"{paired.ReceiverPid} 接收器的配对设备";
        if (paired.PairedAnswering)
        {
            return paired.BatteryPercent is { } pct
                ? $"配对：{name} · 电量 {pct}%"
                : $"配对：{name}";
        }
        return $"配对：{name} · 无线未连接（休眠/没电/不在场）";
    }

    private static string ElementString(JsonElement element) =>
        element.ValueKind == JsonValueKind.String ? element.GetString() ?? "" : "";

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var result)
            ? result
            : null;

    private static long? GetLong(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var result)
            ? result
            : null;

    private static bool? GetBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null
            }
            : null;

    private static List<string> GetStringList(JsonElement obj, string name)
    {
        var list = new List<string>();
        if (obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in value.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { } text)
                {
                    list.Add(text);
                }
            }
        }
        return list;
    }
}
