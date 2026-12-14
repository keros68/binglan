using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using BingLan.App;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

/// <summary>用户展开待办时，被盖住的卡片和收纳盒暂时隐藏，收起后恢复；一直展开的待办不隐藏别的卡片。</summary>
internal static class TodoUnfoldTests
{
    internal static void Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-todo-unfold-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var state = LocalStateStore.CreateDefault();
        state.OnboardingCompleted = true;
        state.UnclaimedDesktopEnabled = false;
        foreach (var component in state.DesktopExperience.Components)
        {
            component.IsVisible = component.Kind is DesktopComponentKind.Weather or DesktopComponentKind.Todo;
        }
        Place(state.DesktopExperience.GetComponent(DesktopComponentKind.Todo).Placement, 60, 330);
        Place(state.TodoWidgets[0].Placement, 60, 330);
        Place(state.DesktopExperience.GetComponent(DesktopComponentKind.Weather).Placement, 150, 150);
        Place(state.FileBoxes[0].Placement, 330, 260);
        new LocalStateStore(directory).Save(state);

        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: directory);
        try
        {
            coordinator.Start();
            Wait(1200);
            var todo = Cards().OfType<TodoWidgetWindow>().Single();
            var weather = Cards().OfType<InformationWidgetWindow>().Single(card => card.ComponentKind == DesktopComponentKind.Weather);
            var box = Cards().OfType<FileBoxWindow>().Single(card => !card.IsUnclaimedDesktop);
            // 启动时重叠的卡片会被自动错开，这里再摆到待办展开后会盖住的位置。
            (todo.Left, todo.Top) = (80, 60);
            (weather.Left, weather.Top) = (80, 150);
            (box.Left, box.Top) = (80, 330);
            Wait(400);
            Check(!weather.IsOccludedByExpandedBox, "启动时就展开的待办不应隐藏别的卡片");

            Toggle(todo);
            Check(todo.State.IsCollapsed && !weather.IsOccludedByExpandedBox && !box.IsOccludedByExpandedBox, "待办收起时其他卡片应显示");
            Toggle(todo);
            Check(weather.IsOccludedByExpandedBox && box.IsOccludedByExpandedBox && !todo.IsOccludedByExpandedBox,
                $"展开待办后应隐藏被盖住的天气和收纳盒：天气 {weather.IsOccludedByExpandedBox}，收纳盒 {box.IsOccludedByExpandedBox}，待办 {todo.IsOccludedByExpandedBox}");
            Check(weather.IsVisible && !box.State.IsHidden, "隐藏只在本次显示，不应改动卡片的开关");
            Toggle(todo);
            Check(!weather.IsOccludedByExpandedBox && !box.IsOccludedByExpandedBox, "收起待办后应恢复被隐藏的卡片");
        }
        finally
        {
            coordinator.Dispose();
            foreach (var card in Cards().ToList())
            {
                card.CanClose = true;
                card.Close();
            }
            Wait(50);
            Directory.Delete(directory, true);
        }

        static void Place(WindowPlacement placement, double top, double height) =>
            (placement.Left, placement.Top, placement.Width, placement.Height) = (80, top, 330, height);
    }

    private static void Toggle(TodoWidgetWindow todo)
    {
        ((Button)todo.FindName("CollapseButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Wait(900);
    }

    private static IEnumerable<WidgetWindowBase> Cards() => Application.Current.Windows.OfType<WidgetWindowBase>();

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
