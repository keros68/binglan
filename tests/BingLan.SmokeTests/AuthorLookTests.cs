using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;

/// <summary>“作者同款”：各种屏幕不重叠不出屏、不带作者的内容、可完整撤销。</summary>
internal static class AuthorLookTests
{
    internal static void Run()
    {
        TestPlan();
        TestBundle();
        TestApplyAndUndo();
        TestBoxesAlreadyThere();
    }

    private static void TestPlan()
    {
        foreach (var (width, height) in new[] { (1024d, 768d), (1280d, 720d), (1366d, 768d), (1536d, 864d), (1707d, 1067d), (2194d, 1234d), (1080d, 1920d), (2560d, 1440d) })
        foreach (var dock in new[] { 0d, 88d })
        foreach (var icons in new[] { false, true })
        {
            var (left, top, right, bottom) = (-width, 28d, 0d, height - dock);
            var plan = AuthorLookRules.Plan(left, top, right, bottom, icons);
            var name = $"{width}×{height} Dock {dock} 图标{(icons ? "显示" : "隐藏")}";
            var shown = plan.Where(card => card.Value.IsShown).Select(card => (Kind: card.Key.ToString(), card.Value.Placement)).ToList();
            var todo = plan[DesktopComponentKind.Todo].Placement;
            if (icons) Check(todo.Left > left + width / 2 && plan[DesktopComponentKind.Weather].Placement.Left > left + width / 2,
                $"{name} 桌面图标显示时，左列应移到右侧");
            for (var box = 0; box < 2; box++)
            {
                shown.Add(($"收纳盒{box}", new WindowPlacement { Left = todo.Left, Top = top + AuthorLookRules.BoxTop(box, icons), Width = todo.Width, Height = 48 }));
            }
            Check(plan[DesktopComponentKind.TimeDate].IsShown && plan[DesktopComponentKind.Weather].IsShown, $"{name} 应显示时间和天气");
            foreach (var (kind, card) in shown)
            {
                Check(card.Left >= left - 0.01 && card.Top >= top - 0.01 && card.Left + card.Width <= right + 0.01
                    && card.Top + card.Height <= bottom + 0.01, $"{name} 的 {kind} 应在工作区内");
                foreach (var (other, place) in shown.Where(item => item.Kind != kind))
                {
                    Check(card.Left + card.Width <= place.Left + 0.01 || place.Left + place.Width <= card.Left + 0.01
                        || card.Top + card.Height <= place.Top + 0.01 || place.Top + place.Height <= card.Top + 0.01,
                        $"{name} 的 {kind} 与 {other} 不应重叠");
                }
            }
        }
        // 默认收纳盒换到天气下面后，也不应压住任何卡片。
        foreach (var (width, height) in new[] { (1024d, 768d), (1280d, 800d), (1366d, 768d), (1707d, 1067d), (1080d, 1920d) })
        foreach (var icons in new[] { false, true })
        {
            var state = LocalStateStore.CreateDefault();
            AuthorLookRules.Apply(state, (0, 28, width, height - 88), hideTaskbar: false, iconsVisible: icons);
            var box = state.FileBoxes[0].Placement;
            foreach (var kind in AuthorLookRules.Kinds.Where(kind => state.DesktopExperience.GetComponent(kind).IsVisible))
            {
                var card = state.DesktopExperience.GetComponent(kind).Placement;
                Check(card.Left + card.Width <= box.Left + 0.01 || box.Left + box.Width <= card.Left + 0.01
                    || card.Top + card.Height <= box.Top + 0.01 || box.Top + box.Height <= card.Top + 0.01,
                    $"{width}×{height} 图标{icons} 的默认收纳盒不应压住 {kind}：{box.Left:0},{box.Top:0} {box.Width:0}×{box.Height:0}");
            }
        }
        var author = AuthorLookRules.Plan(0, 27.33, 1706.67, 986.67);
        var time = author[DesktopComponentKind.TimeDate].Placement;
        var weather = author[DesktopComponentKind.Weather].Placement;
        Check(Math.Abs(time.Left - 593.3) < 2 && Math.Abs(time.Top - 60) < 2 && Math.Abs(weather.Top - 235.3) < 2
            && author[DesktopComponentKind.AudioVisualizer].IsShown && Math.Abs(author[DesktopComponentKind.AudioVisualizer].Placement.Top - 593.3) < 2,
            "作者的屏幕上应还原原来的位置");
    }

    private static void TestBundle()
    {
        var text = JsonSerializer.Serialize(AuthorLookRules.Load());
        foreach (var word in new[] { "Swis", ":\\\\", "Pinned", "WeatherCity", "Monitor", "DisplayLayouts\":[{", "Path" })
        {
            Check(!text.Contains(word, StringComparison.OrdinalIgnoreCase), $"内置外观不应包含 {word}");
        }
        Check(AuthorLookRules.Load().Components.Count == 6, "内置外观应有六张卡片");
    }

    private static void TestApplyAndUndo()
    {
        var state = LocalStateStore.CreateDefault();
        state.Dock.PinnedApps.Add(new() { DisplayName = "浏览器", ExecutablePath = @"C:\Apps\browser.exe" });
        state.Style.Palette = "matcha";
        state.TopBar.Height = 36;
        state.TopBar.InkMode = TopBarInkMode.Dark;
        state.TodoWidgets[0].Items.Add(new TodoItemState { Text = "我的待办" });
        state.DesktopExperience.GetComponent(DesktopComponentKind.Weather).Tile = CardTile.Large;
        state.DesktopExperience.GetComponent(DesktopComponentKind.TimeDate).ShowAlongsideTopBar = true;
        state.Taskbar.Mode = TaskbarMode.Blur;
        var before = Snapshot(state);
        var dock = state.Dock;

        AuthorLookRules.Apply(state, (0, 28, 1707, 987), hideTaskbar: true);
        Check(ReferenceEquals(dock, state.Dock) && state.Dock.PinnedApps.Count == 1 && state.TodoWidgets[0].Items.Count == 1,
            "应用后应保留用户自己的应用和待办");
        Check(state.Style.TextInk == TextInk.White && state.Dock.SurfaceOpacity < 0.1 && state.TopBar.SurfaceOpacity == 0
            && state.TopBar.InkMode == TopBarInkMode.Auto
            && state.Taskbar.FullHide && state.TodoWidgets[0].IsCollapsed
            && state.DesktopExperience.GetComponent(DesktopComponentKind.Weather).Tile is null, "应换成作者的外观");
        Check(state.FileBoxes.Count(box => box.DesktopCategory is DesktopGroupCategory.Files or DesktopGroupCategory.Applications) == 2
            && state.FileBoxes.All(box => box.Items.Count == 0), "应添加两个空收纳盒");
        var own = state.FileBoxes[0];
        Check(own.DesktopCategory == DesktopGroupCategory.None && own.Placement.Left == 0 && own.Placement.Top > 400
            && own.Appearance.BackgroundOpacity <= 0.06, "挡住时间的收纳盒应换上同款颜色并移到天气下面");

        AuthorLookRules.Apply(state, (0, 28, 1366, 680), hideTaskbar: true);
        Check(state.FileBoxes.Count == 3, "重复应用不应再添加收纳盒");
        AuthorLookRules.Apply(state, (0, 60, 1707, 987), hideTaskbar: true);
        Check(state.FileBoxes[0].Placement.Top == 60 + 208 + 168 + 16 && state.FileBoxes[1].Placement.Top == 76 && state.FileBoxes[2].Placement.Top == 140,
            "可用区域变化后重新应用，收纳盒应跟着卡片移动");
        var saved = JsonSerializer.Deserialize<AppState>(JsonSerializer.Serialize(state))!;
        Check(AuthorLookRules.Undo(saved) == false, "撤销应返回应用前是否隐藏桌面图标");
        var after = Snapshot(saved);
        var at = before.Zip(after).TakeWhile(pair => pair.First == pair.Second).Count();
        Check(after == before, $"重启后撤销应完全恢复应用前的桌面，差异处：{Near(before, at)} → {Near(after, at)}");
        Check(AuthorLookRules.Undo(saved) is null, "没有可撤销的内容时不应改动");

        var keep = LocalStateStore.CreateDefault();
        keep.Taskbar.Mode = TaskbarMode.Transparent;
        keep.FileBoxes.Add(new FileBoxState { Title = "我的软件", DesktopCategory = DesktopGroupCategory.Applications });
        AuthorLookRules.Apply(keep, (0, 28, 1707, 987), hideTaskbar: false);
        Check(keep.Taskbar is { Mode: TaskbarMode.Transparent, FullHide: false }, "不勾选隐藏任务栏时应保留原设置");
        Check(keep.FileBoxes.Count(box => box.DesktopCategory == DesktopGroupCategory.Applications) == 1, "已有分类盒时不应重复添加");
    }

    private static string Near(string text, int at) => text.Substring(Math.Max(0, at - 60), Math.Min(120, text.Length - Math.Max(0, at - 60)));

    private static string Snapshot(AppState state) => JsonSerializer.Serialize(state);

    private static void TestBoxesAlreadyThere()
    {
        var area = (0d, 28d, 1706d, 1066d);
        // A box the user named and filled by hand, where the look keeps its own.
        var state = LocalStateStore.CreateDefault();
        state.FileBoxes.Clear();
        state.FileBoxes.Add(new FileBoxState { Title = "桌面文件", IsCollapsed = true, Placement = new() { Left = 0, Top = 43, Width = 330, Height = 48 } });
        state.FileBoxes.Add(new FileBoxState { Title = "软件", DesktopCategory = DesktopGroupCategory.Applications, IsCollapsed = true, Placement = new() { Left = 0, Top = 107, Width = 330, Height = 48 } });
        AuthorLookRules.Apply(state, area, hideTaskbar: true);
        Check(state.FileBoxes.Count == 2, "已有同名收纳盒时不另加一个");
        Check(state.FileBoxes[0].Placement is { Left: 0d, Top: 43d }, "已有的同名收纳盒留在原处");

        // Boxes with other names in the same places: one moves, and nothing is put on top of the rest.
        state = LocalStateStore.CreateDefault();
        state.FileBoxes.Clear();
        state.FileBoxes.Add(new FileBoxState { Title = "资料", IsCollapsed = true, Placement = new() { Left = 0, Top = 43, Width = 330, Height = 48 } });
        state.FileBoxes.Add(new FileBoxState { Title = "课件", IsCollapsed = true, Placement = new() { Left = 0, Top = 107, Width = 330, Height = 48 } });
        for (var round = 0; round < 2; round++)
        {
            AuthorLookRules.Apply(state, area, hideTaskbar: true);
            Check(state.FileBoxes.Count == 3, "只在空着的位置加收纳盒");
            for (var a = 0; a < state.FileBoxes.Count; a++)
            {
                for (var b = a + 1; b < state.FileBoxes.Count; b++)
                {
                    var (x, y) = (state.FileBoxes[a].Placement, state.FileBoxes[b].Placement);
                    Check(x.Left >= y.Left + y.Width || y.Left >= x.Left + x.Width || x.Top >= y.Top + 48d || y.Top >= x.Top + 48d,
                        $"应用作者同款后收纳盒不重叠：{state.FileBoxes[a].Title} 与 {state.FileBoxes[b].Title}");
                }
            }
        }
        AuthorLookRules.Undo(state);
        Check(state.FileBoxes.Count == 2 && state.FileBoxes[0].Placement is { Left: 0d, Top: 43d }, "撤销后收纳盒回到原处");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
