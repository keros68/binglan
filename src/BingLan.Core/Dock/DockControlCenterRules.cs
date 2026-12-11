using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.Core.Dock;

/// <summary>A radio or the hotspot as the control center sees it.</summary>
public enum DockRadioState
{
    None = -1,
    Off = 0,
    On = 1,
    /// <summary>Turned off by a hardware switch or airplane mode.</summary>
    Disabled = 2,
    Busy = 3
}

/// <summary>What the control center tiles show, read when the panel opens.</summary>
public sealed record DockControlCenterSnapshot(
    bool WifiConnected,
    string? WifiSsid,
    bool DoNotDisturb,
    bool? MicrophoneMuted,
    DateTimeOffset? ShutdownUtc,
    int? VolumePercent = null,
    bool? SpeakerMuted = null,
    DockRadioState WifiRadio = DockRadioState.None,
    DockRadioState Bluetooth = DockRadioState.None,
    DockRadioState Hotspot = DockRadioState.None,
    int HotspotClients = 0);

/// <summary>
/// The tiles the Dock control center can show and how the user's layout is kept valid.
/// A layout is two ordered lists of tile ids: up to <see cref="MaxLargeTiles"/> large tiles
/// (a status line, some with a detail panel) and up to <see cref="MaxSmallTiles"/> small
/// buttons. Ids are stored as strings so a layout saved by a newer version still loads;
/// unknown ids and repeats are dropped.
/// </summary>
public static class DockControlCenterRules
{
    public const int MaxLargeTiles = 4;
    public const int MaxSmallTiles = 8;

    public const string Wifi = "wifi";
    public const string Volume = "volume";
    public const string Bluetooth = "bluetooth";
    public const string DoNotDisturb = "dnd";
    public const string ShutdownTimer = "shutdown-timer";
    public const string Hotspot = "hotspot";
    public const string Screenshot = "screenshot";
    public const string Projection = "projection";
    public const string Microphone = "microphone";
    public const string Lock = "lock";
    public const string TouchKeyboard = "touch-keyboard";
    public const string ShowDesktop = "show-desktop";

    /// <summary>Every tile, in the order the "add" list offers them.</summary>
    public static IReadOnlyList<string> AllTiles { get; } =
    [
        Wifi, Bluetooth, Volume, ShutdownTimer, Hotspot, Screenshot,
        Projection, Microphone, DoNotDisturb, Lock, TouchKeyboard, ShowDesktop
    ];

    public static IReadOnlyList<string> DefaultLargeTiles { get; } = [Wifi, Bluetooth, Volume, ShutdownTimer];

    public static IReadOnlyList<string> DefaultSmallTiles { get; } = [Hotspot, Screenshot, Projection, Microphone];

    public static bool IsKnown(string? id) => id is not null && AllTiles.Contains(id, StringComparer.Ordinal);

    public static string DisplayName(string id) => id switch
    {
        Wifi => "WLAN",
        Bluetooth => "蓝牙",
        Volume => "音量",
        // Not Windows "Do not disturb", which has no public switch: only BingLan's own alerts.
        DoNotDisturb => "冰蓝提醒静音",
        ShutdownTimer => "定时关机",
        Hotspot => "移动热点",
        Screenshot => "截图",
        Projection => "投影",
        Microphone => "麦克风",
        Lock => "锁屏",
        TouchKeyboard => "触摸键盘",
        ShowDesktop => "显示桌面",
        _ => id
    };

    /// <summary>Tiles that switch something on and off, as opposed to one-shot actions.</summary>
    public static bool IsToggle(string id) => id is Wifi or Bluetooth or Volume or DoNotDisturb or Hotspot or Microphone;

    /// <summary>The large tiles of a layout, or the defaults when none was saved.</summary>
    public static IReadOnlyList<string> EffectiveLarge(DockState state) =>
        state.ControlCenterLargeTiles is null ? DefaultLargeTiles : state.ControlCenterLargeTiles;

    /// <summary>The small buttons of a layout, or the defaults when none was saved.</summary>
    public static IReadOnlyList<string> EffectiveSmall(DockState state) =>
        state.ControlCenterSmallTiles is null ? DefaultSmallTiles : state.ControlCenterSmallTiles;

    /// <summary>Tiles not in the layout, in <see cref="AllTiles"/> order.</summary>
    public static IReadOnlyList<string> Available(DockState state)
    {
        var used = EffectiveLarge(state).Concat(EffectiveSmall(state)).ToHashSet(StringComparer.Ordinal);
        return AllTiles.Where(id => !used.Contains(id)).ToList();
    }

    /// <summary>
    /// Drops unknown ids and repeats (a tile keeps its first place, large before small) and
    /// trims each list to its limit. A layout that was never saved stays null; when only one
    /// row was saved, the other row starts from its default.
    /// </summary>
    public static void Normalize(DockState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.ControlCenterLargeTiles is null && state.ControlCenterSmallTiles is null)
        {
            return;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var large = Clean(EffectiveLarge(state), seen, MaxLargeTiles);
        var small = Clean(EffectiveSmall(state), seen, MaxSmallTiles);
        state.ControlCenterLargeTiles = large;
        state.ControlCenterSmallTiles = small;
    }

    /// <summary>Adds a tile: to the large row while it has room, otherwise to the small row.</summary>
    public static bool Add(DockState state, string id)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!IsKnown(id) || !Available(state).Contains(id, StringComparer.Ordinal))
        {
            return false;
        }
        var large = EffectiveLarge(state).ToList();
        var small = EffectiveSmall(state).ToList();
        if (large.Count < MaxLargeTiles)
        {
            large.Add(id);
        }
        else if (small.Count < MaxSmallTiles)
        {
            small.Add(id);
        }
        else
        {
            return false;
        }
        state.ControlCenterLargeTiles = large;
        state.ControlCenterSmallTiles = small;
        return true;
    }

    public static bool Remove(DockState state, string id)
    {
        ArgumentNullException.ThrowIfNull(state);
        var large = EffectiveLarge(state).ToList();
        var small = EffectiveSmall(state).ToList();
        if (!large.Remove(id) && !small.Remove(id))
        {
            return false;
        }
        state.ControlCenterLargeTiles = large;
        state.ControlCenterSmallTiles = small;
        return true;
    }

    /// <summary>Moves a tile within its own row to <paramref name="index"/> (clamped).</summary>
    public static bool Move(DockState state, string id, int index)
    {
        ArgumentNullException.ThrowIfNull(state);
        var large = EffectiveLarge(state).ToList();
        var small = EffectiveSmall(state).ToList();
        var row = large.Contains(id, StringComparer.Ordinal) ? large
            : small.Contains(id, StringComparer.Ordinal) ? small
            : null;
        if (row is null)
        {
            return false;
        }
        var from = row.IndexOf(id);
        var to = Math.Clamp(index, 0, row.Count - 1);
        if (from == to)
        {
            return false;
        }
        row.RemoveAt(from);
        row.Insert(to, id);
        state.ControlCenterLargeTiles = large;
        state.ControlCenterSmallTiles = small;
        return true;
    }

    /// <summary>Puts the default layout back.</summary>
    public static void Reset(DockState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.ControlCenterLargeTiles = null;
        state.ControlCenterSmallTiles = null;
    }

    /// <summary>Whether a toggle tile shows as on.</summary>
    public static bool IsOn(string id, DockControlCenterSnapshot snapshot) => id switch
    {
        Wifi => snapshot.WifiConnected || snapshot.WifiRadio == DockRadioState.On,
        Bluetooth => snapshot.Bluetooth == DockRadioState.On,
        Hotspot => snapshot.Hotspot == DockRadioState.On,
        DoNotDisturb => snapshot.DoNotDisturb,
        Microphone => snapshot.MicrophoneMuted == true,
        Volume => snapshot.VolumePercent is not null && snapshot.SpeakerMuted != true,
        ShutdownTimer => snapshot.ShutdownUtc is not null,
        _ => false
    };

    /// <summary>The second line of a large tile, or null for tiles that have none.</summary>
    public static string? StatusText(string id, DockControlCenterSnapshot snapshot, DateTimeOffset now) => id switch
    {
        Wifi => snapshot.WifiConnected
            ? (string.IsNullOrWhiteSpace(snapshot.WifiSsid) ? "已连接" : snapshot.WifiSsid)
            : snapshot.WifiRadio switch
            {
                DockRadioState.Off => "已关闭",
                DockRadioState.Disabled => "飞行模式或硬件开关已关",
                _ => "未连接"
            },
        Bluetooth => RadioText(snapshot.Bluetooth, "没有蓝牙"),
        Hotspot => snapshot.Hotspot switch
        {
            DockRadioState.On => snapshot.HotspotClients > 0 ? $"{snapshot.HotspotClients} 台设备" : "已开启",
            DockRadioState.Off => "已关闭",
            DockRadioState.Busy => "正在切换…",
            _ => "当前网络不支持"
        },
        DoNotDisturb => snapshot.DoNotDisturb ? "提醒暂不弹出" : "已关闭",
        Volume => snapshot.VolumePercent is not { } percent
            ? "没有输出设备"
            : snapshot.SpeakerMuted == true ? "已静音" : $"{percent}%",
        ShutdownTimer => snapshot.ShutdownUtc is { } target
            ? ScheduledShutdownRules.FormatTargetClock(target.ToOffset(now.Offset), now) + " 关机"
            : "未设置",
        Microphone => snapshot.MicrophoneMuted switch
        {
            true => "已静音",
            false => "已开",
            null => "没有麦克风"
        },
        _ => null
    };

    private static string RadioText(DockRadioState state, string none) => state switch
    {
        DockRadioState.On => "已开启",
        DockRadioState.Off => "已关闭",
        DockRadioState.Disabled => "飞行模式或硬件开关已关",
        DockRadioState.Busy => "正在切换…",
        _ => none
    };

    private static List<string> Clean(IEnumerable<string> ids, HashSet<string> seen, int limit) =>
        ids.Where(id => IsKnown(id) && seen.Add(id)).Take(limit).ToList();
}
