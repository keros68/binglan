using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;

namespace BingLan.SmokeTests;

/// <summary>Tile cards: sizes, resize to the nearest tile, styles, card scale, persistence and themes.</summary>
internal static class CardTileTests
{
    public static void Run()
    {
        SizesAndSnapping();
        StylesAndNormalize();
        SwitchingTilesAndStyles();
        OldCardsKeepTheirFreeSize();
        PersistenceAndThemes();
    }

    private static void SwitchingTilesAndStyles()
    {
        var clock = new DesktopComponentState { Kind = DesktopComponentKind.TimeDate };
        CardTileRules.SetTile(clock, CardTile.Standard, ClockLayoutPreset.DatePoster);
        Check(clock.Tile == CardTile.Standard && clock.TileStyle == (int)ClockLayoutPreset.DatePoster,
            "时间卡换成标准格子应沿用当前时钟版式");
        Check(CardTileRules.SetStyle(clock, (int)ClockLayoutPreset.MinimalDigits) == ClockLayoutPreset.MinimalDigits,
            "选中时钟自己的版式时应返回该版式，好让自由尺寸也跟着换");
        Check(CardTileRules.SetStyle(clock, 7) is null && clock.TileStyle == 7, "选层叠字不应改时钟版式");
        CardTileRules.SetTile(clock, null, ClockLayoutPreset.Classic);
        Check(clock.Tile is null && clock.TileStyle == 0, "改回自由尺寸应清掉格子样式");
        Check(CardTileRules.SetStyle(clock, 3) is null && clock.TileStyle == 0, "自由尺寸下选样式应无效");

        var weather = new DesktopComponentState { Kind = DesktopComponentKind.Weather };
        CardTileRules.SetTile(weather, CardTile.Large, ClockLayoutPreset.Classic);
        Check(weather.Tile == CardTile.Large && weather.TileStyle == 0, "天气卡换成大档从逐小时开始");
        var todo = new DesktopComponentState { Kind = DesktopComponentKind.Todo };
        CardTileRules.SetTile(todo, CardTile.Small, ClockLayoutPreset.Classic);
        Check(todo.Tile is null, "不支持格子的卡片保持原尺寸");
        CardTileRules.SetTile(weather, CardTile.Small, ClockLayoutPreset.Classic);
        Check(CardTileRules.StyleName(DesktopComponentKind.Weather, CardTile.Small, 1) == "温差标尺", "天气小档第二种应叫温差标尺");
        Check(CardTileRules.StyleName(DesktopComponentKind.Performance, CardTile.Standard, 0) == "原有排版", "性能标准档第一种应是原有排版");
        Check(CardTileRules.StyleName(DesktopComponentKind.TimeDate, CardTile.Standard, (int)ClockLayoutPreset.Classic)
            == ClockLayoutRules.GetDisplayName(ClockLayoutPreset.Classic), "时间标准档前几种应沿用时钟版式名");
    }

    private static void SizesAndSnapping()
    {
        Check(CardTileRules.Size(CardTile.Small, 1d) == (168d, 168d), "小档应为一格 168×168");
        Check(CardTileRules.Size(CardTile.Standard, 1d) == (348d, 168d), "标准档应为两格加一条间距 348×168");
        Check(CardTileRules.Size(CardTile.Large, 1d) == (348d, 348d), "大档应为 348×348");
        Check(CardTileRules.Size(CardTile.Standard, 1.5d) == (522d, 252d), "卡片大小应整体等比缩放");
        Check(CardTileRules.Size(CardTile.Small, 9d) == (252d, 252d), "卡片大小超出上限应按 150% 计");

        Check(CardTileRules.NearestTile(170, 170, 1d) == CardTile.Small, "拖到一格大小应选小档");
        Check(CardTileRules.NearestTile(330, 175, 1d) == CardTile.Standard, "拖宽到两格应选标准档");
        Check(CardTileRules.NearestTile(330, 330, 1d) == CardTile.Large, "拖高到两格应选大档");
        Check(CardTileRules.NearestTile(330, 175, 1.5d) == CardTile.Small, "放大后同样的像素宽度只够一格");
        Check(CardTileRules.NearestTile(double.NaN, 100, 1d) == CardTile.Standard, "无效尺寸应回落到标准档");

        Check(CardTileRules.SnapToGrid(185, 1d) == 180d, "位置应吸附到最近的格线");
        Check(CardTileRules.SnapToGrid(-40, 1d) == 0d, "位置不应吸到工作区外");
        Check(CardTileRules.CoerceCardScale(double.NaN) == 1d && CardTileRules.CoerceCardScale(0.2d) == 0.75d,
            "卡片大小应约束在 75%–150%");
    }

    private static void StylesAndNormalize()
    {
        Check(CardTileRules.StyleCount(DesktopComponentKind.TimeDate, CardTile.Standard) == 9
            && CardTileRules.UsesClockLayout(DesktopComponentKind.TimeDate, CardTile.Standard, 3)
            && !CardTileRules.UsesClockLayout(DesktopComponentKind.TimeDate, CardTile.Standard, 4),
            "时间卡标准档先保留现有 4 种排版，再加 5 种新样式");
        Check(CardTileRules.StyleCount(DesktopComponentKind.TimeDate, CardTile.Small) == 6
            && CardTileRules.StyleCount(DesktopComponentKind.TimeDate, CardTile.Large) == 5
            && !CardTileRules.UsesClockLayout(DesktopComponentKind.TimeDate, CardTile.Small, 0),
            "时间卡小档 6 种、大档 5 种样式");
        Check(CardTileRules.StyleCount(DesktopComponentKind.Weather, CardTile.Standard) == 3
            && CardTileRules.StyleCount(DesktopComponentKind.Performance, CardTile.Standard) == 3
            && CardTileRules.StyleCount(DesktopComponentKind.Performance, CardTile.Small) == 2
            && CardTileRules.UsesCardLayout(DesktopComponentKind.Performance, CardTile.Standard, 0)
            && !CardTileRules.UsesCardLayout(DesktopComponentKind.Weather, CardTile.Small, 0),
            "天气与性能卡的标准档先保留原有排版，再加新样式");
        Check(CardTileRules.SupportsTile(DesktopComponentKind.Weather, CardTile.Large)
            && CardTileRules.Clamp(DesktopComponentKind.Performance, CardTile.Large) == CardTile.Large
            && CardTileRules.StyleCount(DesktopComponentKind.Weather, CardTile.Large) == 2
            && CardTileRules.StyleCount(DesktopComponentKind.Performance, CardTile.Large) == 2
            && !CardTileRules.UsesCardLayout(DesktopComponentKind.Performance, CardTile.Large, 0)
            && !CardTileRules.SupportsTile(DesktopComponentKind.Todo, CardTile.Large),
            "天气与性能卡也有大档，各两种样式");
        Check(CardTileRules.StyleName(DesktopComponentKind.Weather, CardTile.Large, 0) == "逐小时"
            && CardTileRules.StyleName(DesktopComponentKind.Weather, CardTile.Large, 1) == "温差标尺"
            && CardTileRules.StyleName(DesktopComponentKind.Performance, CardTile.Large, 0) == "细条"
            && CardTileRules.StyleName(DesktopComponentKind.Performance, CardTile.Large, 1) == "微光线",
            "大档样式沿用小档和标准档的两种风格");
        Check(CardTileRules.InitialStyle(DesktopComponentKind.TimeDate, CardTile.Standard, ClockLayoutPreset.DatePoster) == 2,
            "时间卡进入标准档时沿用当前时钟排版");
        Check(CardTileRules.InitialStyle(DesktopComponentKind.Weather, CardTile.Standard, ClockLayoutPreset.DatePoster) == 0,
            "其他卡片从样式一开始");

        var weather = new DesktopComponentState { Kind = DesktopComponentKind.Weather, Tile = CardTile.Large, TileStyle = 5 };
        CardTileRules.Normalize(weather);
        Check(weather.Tile == CardTile.Large && weather.TileStyle == 0, "越界样式回落到样式一");
        var todo = new DesktopComponentState { Kind = DesktopComponentKind.Todo, Tile = CardTile.Small, TileStyle = 1 };
        CardTileRules.Normalize(todo);
        Check(todo.Tile is null && todo.TileStyle == 0, "不支持格子的卡片应清除档位");
        var invalid = new DesktopComponentState { Kind = DesktopComponentKind.TimeDate, Tile = (CardTile)9, TileStyle = 3 };
        CardTileRules.Normalize(invalid);
        Check(invalid.Tile is null && invalid.TileStyle == 0, "无效档位应清除");
    }

    private static void OldCardsKeepTheirFreeSize()
    {
        var fresh = DesktopExperienceRules.CreateDefault();
        Check(fresh.Components.All(component => component.Tile is null), "现有卡片默认保持自由尺寸，不自动进入格子");
        Check(fresh.CardScale == 1d, "卡片大小默认跟随系统（100%）");

        var tempDir = Path.Combine(Path.GetTempPath(), "BingLan-Verify", $"card-tiles-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new LocalStateStore(tempDir);
            File.WriteAllText(store.StatePath, $$"""
            {
              "SchemaVersion": {{AppState.CurrentSchemaVersion}},
              "DesktopExperience": {
                "Components": [
                  { "Kind": 0, "IsVisible": true, "Placement": { "Left": 92, "Top": 92, "Width": 330, "Height": 170 } }
                ]
              }
            }
            """);
            var loaded = store.Load();
            var time = loaded.DesktopExperience.GetComponent(DesktopComponentKind.TimeDate);
            Check(time.Tile is null && time.Placement.Width == 330 && time.Placement.Height == 170,
                "旧配置的时间卡应保持原尺寸，不改成格子");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void PersistenceAndThemes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "BingLan-Verify", $"card-tiles-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new LocalStateStore(tempDir);
            var state = store.Load();
            var weather = state.DesktopExperience.GetComponent(DesktopComponentKind.Weather);
            weather.Tile = CardTile.Standard;
            weather.TileStyle = 1;
            state.DesktopExperience.CardScale = 1.25d;
            store.Save(state);
            var reloaded = store.Load();
            var again = reloaded.DesktopExperience.GetComponent(DesktopComponentKind.Weather);
            Check(again.Tile == CardTile.Standard && again.TileStyle == 1 && reloaded.DesktopExperience.CardScale == 1.25d,
                "档位、样式与卡片大小应保存后读回一致");

            var package = ThemeRules.Export(reloaded, "格子主题", new ThemeArea(0, 0, 1920, 1040), new Version(1, 3, 0));
            var json = JsonSerializer.Serialize(package);
            Check(!json.Contains(nameof(DesktopExperienceState.CardScale), StringComparison.Ordinal),
                "卡片大小是本机设置，不进主题包");
            var target = DesktopExperienceRules.CreateDefault();
            ThemeRules.ApplyVisuals(package, target, new ThemeArea(0, 0, 1920, 1040));
            var applied = target.GetComponent(DesktopComponentKind.Weather);
            Check(applied.Tile == CardTile.Standard && applied.TileStyle == 1 && target.CardScale == 1d,
                "主题导入应带上档位和样式，不改本机卡片大小");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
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
