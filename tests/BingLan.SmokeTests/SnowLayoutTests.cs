using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Dock;

/// <summary>“晴雪”布局：卡片落在同一列格子上，任何常见屏幕都不重叠、不出屏、不为空。</summary>
internal static class SnowLayoutTests
{
    internal static void Run()
    {
        TestPlans();
        TestSwitching();
        TestModesAndScreens();
    }

    private static void TestPlans()
    {
        // 逻辑尺寸：1366×768、1080p 125%、1600p 150%、4K 175%、竖屏 1080×1920。
        foreach (var (width, height) in new[] { (1366d, 768d), (1536d, 864d), (1707d, 1067d), (2194d, 1234d), (1080d, 1920d) })
        foreach (var topBar in new[] { 0d, 28d })
        foreach (var dock in new[] { 0d, 88d })
        foreach (var scale in new[] { 0.75d, 1d, 1.5d })
        foreach (var origin in new[] { 0d, -width })
        {
            var (left, top, right, bottom) = (origin, topBar, origin + width, height - dock);
            var name = $"{width}×{height} 顶栏 {topBar} Dock {dock} 缩放 {scale}";
            var plan = SnowLayoutRules.Plan(left, top, right, bottom, scale);
            var shown = plan.Where(card => card.IsShown).ToArray();
            Check(shown.Any(card => card.Kind == DesktopComponentKind.TimeDate), $"{name} 至少应显示时间");
            Check(scale > 1d || shown.Length == 4, $"{name} 应显示全部四张卡片");
            foreach (var card in plan)
            {
                var place = card.Placement;
                Check(place.Left >= left - 0.01 && place.Top >= top - 0.01
                    && place.Left + place.Width <= right + 0.01 && place.Top + place.Height <= bottom + 0.01,
                    $"{name} 的 {card.Kind} 应在工作区内");
                if (card.Tile is { } tile)
                {
                    var size = CardTileRules.Size(tile, scale);
                    Check(Math.Abs(size.Width - place.Width) < 0.01 && Math.Abs(size.Height - place.Height) < 0.01,
                        $"{name} 的 {card.Kind} 位置应与格子尺寸一致");
                }
            }
            for (var i = 0; i < shown.Length; i++)
            for (var j = i + 1; j < shown.Length; j++)
            {
                var (a, b) = (shown[i].Placement, shown[j].Placement);
                Check(a.Left + a.Width <= b.Left || b.Left + b.Width <= a.Left
                    || a.Top + a.Height <= b.Top + 0.01 || b.Top + b.Height <= a.Top + 0.01,
                    $"{name} 的 {shown[i].Kind} 与 {shown[j].Kind} 不应重叠");
            }
            Check(Math.Abs(shown.Max(card => card.Placement.Left + card.Placement.Width) - (right - 24d)) < 0.01,
                $"{name} 距右边应为 24");
        }

        var tall = SnowLayoutRules.Plan(0, 0, 1707, 936);
        Check(tall.First(card => card.Kind == DesktopComponentKind.Weather).Tile == CardTile.Standard, "高度 936 应用四行排法");
        Check(SnowLayoutRules.Plan(0, 0, 1707, 935).First(card => card.Kind == DesktopComponentKind.Weather).Tile == CardTile.Small,
            "高度不足 936 时天气与性能并排");
        Check(!SnowLayoutRules.Plan(0, 0, 1280, 560).First(card => card.Kind == DesktopComponentKind.Todo).IsShown,
            "放不下待办时应去掉待办，而不是重叠");
        Check(SnowLayoutRules.Plan(0, 0, 1280, 300).Count(card => card.IsShown) == 1, "只剩一行高度时只放时间");
        Check(SnowLayoutRules.Plan(-100, -50, 100, 100).All(card => card.Placement.Width > 0 && card.Placement.Height > 0),
            "极小工作区也不应产生无效尺寸");
    }

    private static void TestSwitching()
    {
        var experience = DesktopExperienceRules.CreateDefault();
        var weather = experience.GetComponent(DesktopComponentKind.Weather);
        var performance = experience.GetComponent(DesktopComponentKind.Performance);
        var time = experience.GetComponent(DesktopComponentKind.TimeDate);
        weather.IsVisible = false;
        performance.Tile = CardTile.Large;
        performance.TileStyle = 1;
        time.KeepHorizontallyCentered = true;
        Apply(DesktopLayoutPreset.Snow);
        Check(weather.IsVisible && weather.Tile == CardTile.Standard && performance.Tile == CardTile.Standard
            && !time.KeepHorizontallyCentered && !experience.GetComponent(DesktopComponentKind.Greeting).IsVisible,
            "晴雪应打开卡片、设为格子尺寸并收起问候语");
        Check(CardTileRules.StyleName(time.Kind, CardTile.Standard, time.TileStyle) == "大数字与今日进度"
            && CardTileRules.StyleName(weather.Kind, CardTile.Standard, weather.TileStyle) == "逐小时"
            && CardTileRules.StyleName(performance.Kind, CardTile.Standard, performance.TileStyle) == "细条", "晴雪应使用选定的样式");
        performance.TileStyle = 2;
        Apply(DesktopLayoutPreset.Snow);
        Check(performance.TileStyle == 2, "重新应用晴雪应保留用户选的样式");

        experience = JsonSerializer.Deserialize<DesktopExperienceState>(JsonSerializer.Serialize(experience))!;
        weather = experience.GetComponent(DesktopComponentKind.Weather);
        performance = experience.GetComponent(DesktopComponentKind.Performance);
        time = experience.GetComponent(DesktopComponentKind.TimeDate);
        experience.GetComponent(DesktopComponentKind.Todo).IsVisible = false;
        Apply(DesktopLayoutPreset.CenterClock);
        Check(!weather.IsVisible && weather.Tile is null && performance is { Tile: CardTile.Large, TileStyle: 1 }
            && time.KeepHorizontallyCentered && experience.GetComponent(DesktopComponentKind.Greeting).IsVisible
            && experience.BeforeSnow is null,
            "保存重启后换到其他布局，应恢复用晴雪之前的开关、尺寸和样式");
        Check(!experience.GetComponent(DesktopComponentKind.Todo).IsVisible, "用户在晴雪里关掉的卡片换布局后仍应关闭");
        performance.Tile = CardTile.Small;
        Apply(DesktopLayoutPreset.QuietInformation);
        Check(performance.Tile == CardTile.Small, "没用过晴雪时换布局不应改动卡片尺寸");

        void Apply(DesktopLayoutPreset preset) => SnowLayoutRules.ApplyCards(
            experience, preset, SnowLayoutRules.Plan(0, 0, 1920, 1040), ClockLayoutPreset.Classic);
    }

    private static void TestModesAndScreens()
    {
        var state = LocalStateStore.CreateDefault();
        Check(state.DesktopExperience.ActivePreset == DesktopLayoutPreset.QuietInformation && (int)DesktopLayoutPreset.CenterClock == 3
            && (int)DesktopLayoutPreset.Snow == 4, "已保存的布局编号不应变化");

        // 首次引导的顺序：记录布局、应用桌面方案、启动后按屏幕排列。
        state.DesktopExperience.ActivePreset = OnboardingFlowRules.DefaultPreset;
        DesktopModeRules.Apply(DesktopMode.AppleStyle, state.Dock, state.Taskbar, state.TopBar, state.DesktopExperience);
        var bounds = ScreenProfileAccessor.ApplyPresetToScreen(state, null, state.DesktopExperience.ActivePreset,
            new PixelRect(0, 42, 2560, 1460), 144);
        foreach (var kind in new[] { DesktopComponentKind.TimeDate, DesktopComponentKind.Weather,
            DesktopComponentKind.Performance, DesktopComponentKind.Todo })
        {
            Check(state.DesktopExperience.GetComponent(kind).IsVisible, $"苹果式加晴雪应显示 {kind}");
            Check(bounds[kind].Right == 2560 - 36 && bounds[kind].Bottom <= 1460, $"{kind} 应靠右排成一列");
        }
        Check(state.TodoWidgets[0].Placement.Width == 348, "待办组件应跟随晴雪的位置");

        ScreenProfileAccessor.ApplyPresetToScreen(state, null, DesktopLayoutPreset.TransparentApple,
            new PixelRect(0, 42, 2560, 1460), 144);
        Check(state.DesktopExperience.GetComponent(DesktopComponentKind.Weather).Tile is null
            && state.DesktopExperience.GetComponent(DesktopComponentKind.Greeting).IsVisible, "切回旧布局应恢复自由尺寸和问候语");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
