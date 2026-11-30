namespace BingLan.Core.Models;

/// <summary>Overall lamp for a roll-call card, folded from the status file.</summary>
public enum RollCallLight
{
    /// <summary>Everything on the baseline is present.</summary>
    Green,

    /// <summary>Something is missing, swapped, or a paired device was swapped.</summary>
    Red,

    /// <summary>No baseline yet, or no status to judge by.</summary>
    Gray,

    /// <summary>The companion's last scan failed.</summary>
    Yellow
}

/// <summary>One hardware category on the card face: an icon plus a status dot.</summary>
public sealed class RollCallCardEntry
{
    public string Category { get; set; } = "";

    /// <summary>在 / 缺 / 被换 / 未问到, exactly as the companion wrote it.</summary>
    public string Status { get; set; } = "";

    /// <summary>Baseline count for this category; null while there is no baseline.</summary>
    public int? Expected { get; set; }

    public int Present { get; set; }
    public List<string> Missing { get; set; } = [];
    public List<string> Extra { get; set; } = [];
}

/// <summary>One row of the card's detail layer (the only place text appears).</summary>
public sealed class RollCallDetailRow
{
    public string Category { get; set; } = "";
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";

    /// <summary>The item's own identity string from the status file (element 2).</summary>
    public string Ident { get; set; } = "";

    /// <summary>在 / 缺 / 被换 / 新增 (present but not on the baseline).</summary>
    public string Status { get; set; } = "";
}

/// <summary>One paired wireless device the companion asked through its receiver.</summary>
public sealed class RollCallPairedDevice
{
    public string ReceiverPid { get; set; } = "";
    public bool ReceiverAlive { get; set; }
    public bool PairedAnswering { get; set; }
    public string PairedName { get; set; } = "";
    /// <summary>Display-ready name composed by the companion (「显示名」:
    /// receiver generation name + paired device short name, e.g.
    /// 「GPW 1代接收器的鼠标」). Wording lives in the engine on purpose —
    /// the UI must never compose a name from the raw receiver pid.</summary>
    public string DisplayName { get; set; } = "";
    public string PairedSerial { get; set; } = "";
    public int? BatteryPercent { get; set; }
}

/// <summary>
/// One parsed 点名状态.json written by the roll-call companion. Field names in
/// the file are Chinese by design of the companion protocol; parsing lives in
/// <see cref="BingLan.Core.Services.RollCallStatusService"/>.
/// </summary>
public sealed class RollCallStatusSnapshot
{
    public int Version { get; set; }
    public string ScanTimeText { get; set; } = "";
    public long Timestamp { get; set; }

    /// <summary>全齐 / 有异常 / 无基线 / 扫描失败.</summary>
    public string Overall { get; set; } = "";
    public string? ScanFailure { get; set; }

    public bool HasBaseline { get; set; }
    public string BaselineState { get; set; } = "";
    public int? BaselineCount { get; set; }
    public int? Expected { get; set; }
    public int? Present { get; set; }
    public int Scanned { get; set; }

    public List<string> Missing { get; set; } = [];
    public List<string> Replaced { get; set; } = [];
    public List<string> Extra { get; set; } = [];
    public List<string> PairProblems { get; set; } = [];
    public List<string> PairNotices { get; set; } = [];

    public string? GpuLedgerName { get; set; }
    public string? GpuDirectName { get; set; }
    public bool? GpuConsistent { get; set; }
    public bool? GpuVsBaseline { get; set; }

    public string? LastCommand { get; set; }
    public string? LastCommandResult { get; set; }
    public string? LastCommandTime { get; set; }

    public List<RollCallCardEntry> Cards { get; set; } = [];
    public List<RollCallDetailRow> Items { get; set; } = [];

    /// <summary>Idents of present items that are not on the baseline （明细.新增）.</summary>
    public List<string> ExtraIdents { get; set; } = [];
    public List<RollCallPairedDevice> Paired { get; set; } = [];
    public int HiddenCount { get; set; }
}
