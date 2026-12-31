using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BingLan.App;
using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Models;

/// <summary>从首次引导选“作者同款”，卡片按作者的排法出现；撤销后回到晴雪，且不留下多余的卡片。</summary>
internal static class AuthorLookWindowTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        var taskbar = ReadTaskbar();
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-author-look-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var desktop = Directory.CreateDirectory(Path.Combine(directory, "Desktop")).FullName;
        var shared = Directory.CreateDirectory(Path.Combine(directory, "PublicDesktop")).FullName;
        var document = Path.Combine(desktop, "报告.txt");
        File.WriteAllText(document, "保留内容");
        var folder = Directory.CreateDirectory(Path.Combine(shared, "资料")).FullName;
        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: directory, showOnboarding: true)
        {
            DesktopRoots = [desktop, shared]
        };
        try
        {
            coordinator.Start();
            Wait(300);
            var guide = Application.Current.Windows.OfType<OnboardingWindow>().Single();
            ((RadioButton)guide.FindName("AuthorLookRadio")).IsChecked = true;
            var icons = (CheckBox)guide.FindName("GuideCleanDesktopCheckBox");
            // An isolated run may not change the real desktop icons and hides this switch.
            Check(icons.IsChecked == true || ((FrameworkElement)guide.FindName("GuideCleanDesktopRow")).Visibility == Visibility.Collapsed,
                "选作者同款后应默认勾选隐藏桌面图标，并可取消");
            icons.IsChecked = false;
            typeof(OnboardingWindow).GetMethod("CommitAndFinish", Hidden)!.Invoke(guide, []);
            Wait(6000);

            var state = (AppState)typeof(WidgetCoordinator).GetField("_state", Hidden)!.GetValue(coordinator)!;
            Check(state.BeforeAuthorLook is not null && !state.CleanDesktopEnabled, "应记住应用前的桌面，且不隐藏未勾选的桌面图标");
            var area = SystemParameters.WorkArea;
            var plan = AuthorLookRules.Plan(area.Left, area.Top, area.Right, area.Bottom, iconsVisible: true);
            foreach (var kind in new[] { DesktopComponentKind.TimeDate, DesktopComponentKind.Weather, DesktopComponentKind.Performance })
            {
                var cards = Visible().OfType<InformationWidgetWindow>().Where(card => card.ComponentKind == kind).ToList();
                Check(cards.Count == 1, $"{kind} 应只有一张，实际 {cards.Count}");
                var want = plan[kind].Placement;
                Check(Math.Abs(cards[0].Left - want.Left) < 3 && Math.Abs(cards[0].Top - want.Top) < 3,
                    $"{kind} 应在 {want.Left:0},{want.Top:0}，实际 {cards[0].Left:0},{cards[0].Top:0}");
            }
            var dock = Application.Current.Windows.OfType<IceBlueDockWindow>().SingleOrDefault();
            var commands = dock is null ? [] : Descendants(dock).OfType<Button>().Select(System.Windows.Automation.AutomationProperties.GetName).ToList();
            Check(dock is null || (commands.Contains("打开冰蓝控制中心") && commands.Any(name => name.StartsWith("日期", StringComparison.Ordinal))),
                $"Dock 应立即显示日期和控制中心，实际 {string.Join("、", commands)}");
            var todo = Visible().OfType<TodoWidgetWindow>().Single();
            Check(todo.ActualHeight < 60 && Math.Abs(todo.Top - plan[DesktopComponentKind.Todo].Placement.Top) < 3, "待办应收成标题条");
            Check(Visible().OfType<FileBoxWindow>().Count(box => box.State.DesktopCategory != DesktopGroupCategory.None
                && box.ActualHeight < 60) == 2, "应有两个收起的分类收纳盒");

            var own = Visible().OfType<FileBoxWindow>().Single(box => box.State.DesktopCategory == DesktopGroupCategory.None && !box.IsUnclaimedDesktop);
            var clock = plan[DesktopComponentKind.TimeDate].Placement;
            Check((own.Left + own.ActualWidth <= clock.Left || own.Left >= clock.Left + clock.Width || own.Top >= clock.Top + clock.Height) && own.WidgetAppearance.BackgroundOpacity <= 0.06,
                $"默认收纳盒不应压住时间，实际 {own.Left:0},{own.Top:0} {own.ActualWidth:0}x{own.ActualHeight:0}");

            // 桌面项目只归进新加的两个盒子，不动用户自己的收纳盒。
            var added = state.FileBoxes.Where(box => state.BeforeAuthorLook!.AddedBoxes.Contains(box.Id)).ToList();
            for (var i = 0; i < 100 && added.Sum(box => box.Items.Count) < 2; i++) Wait(100);
            var filed = added.SelectMany(box => box.Items).Select(item => item.Path).ToArray();
            Check(filed.Length == 2 && filed.Contains(document) && filed.Contains(folder), "个人和公共桌面的项目应各归类一次");

            var ownBefore = state.BeforeAuthorLook!.Boxes.Single(box => box.Id == own.State.Id).Placement.Left;
            var undo = (Task<string>)typeof(WidgetCoordinator).GetMethod("UndoAuthorLookAsync", Hidden)!.Invoke(coordinator, [])!;
            while (!undo.IsCompleted) Wait(50);
            Wait(800);
            Check(state.BeforeAuthorLook is null && state.DesktopExperience.ActivePreset == DesktopLayoutPreset.Snow, "撤销后应回到晴雪");
            Check(File.ReadAllText(document) == "保留内容" && Directory.Exists(folder), "应用和撤销外观均不能改动桌面原件");
            Check(Visible().OfType<FileBoxWindow>().All(box => box.State.DesktopCategory == DesktopGroupCategory.None), "撤销后应移除添加的收纳盒");
            Check(Visible().OfType<TodoWidgetWindow>().Single().ActualHeight > 100, "撤销后待办应重新展开");
            Check(Math.Abs(own.Left - ownBefore) < 3 && own.WidgetAppearance.BackgroundOpacity > 0.5,
                $"撤销后默认收纳盒应回到原来的位置和颜色，应在 {ownBefore:0}，实际 {own.Left:0}，浓度 {own.WidgetAppearance.BackgroundOpacity:0.##}");
            Check(Visible().OfType<InformationWidgetWindow>().Count() == 3, "撤销后应只剩晴雪的三张信息卡");
            Check(Visible().OfType<InformationWidgetWindow>().All(card => card.Left > area.Right - 400), "撤销后卡片应回到右侧一列");
        }
        finally
        {
            coordinator.Dispose();
            foreach (var card in Application.Current.Windows.OfType<WidgetWindowBase>().ToList())
            {
                card.CanClose = true;
                card.Close();
            }
            Wait(50);
            Directory.Delete(directory, true);
        }
        // The look hides the taskbar; leaving must give it back exactly as it was.
        for (var i = 0; i < 60 && ReadTaskbar() != taskbar; i++) Wait(100);
        Check(ReadTaskbar() == taskbar, $"退出后任务栏和可用区域应恢复原状：{taskbar} → {ReadTaskbar()}");
    }

    private static string ReadTaskbar()
    {
        var data = new TaskbarNativeMethods.AppBarData { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<TaskbarNativeMethods.AppBarData>() };
        var state = TaskbarNativeMethods.SHAppBarMessage(TaskbarNativeMethods.AbmGetState, ref data);
        var monitor = BingLan.App.Dock.MonitorCatalog.GetAll().First(screen => screen.IsPrimary);
        return $"状态 {state}，布局 {TaskbarEdgeGuard.GetNativeTaskbarLayout(monitor.Bounds)}，可用区域 {monitor.WorkingArea}";
    }

    private static IEnumerable<WidgetWindowBase> Visible() =>
        Application.Current.Windows.OfType<WidgetWindowBase>().Where(card => card.IsVisible);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void Wait(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
