using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using BingLan.App;
using BingLan.App.Windows;
using BingLan.Core.Models;

/// <summary>走完首次引导后，每种桌面卡片只应出现一张，并排在晴雪的位置上。</summary>
internal static class FirstRunCardsTests
{
    internal static void Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-first-run-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: directory, showOnboarding: true);
        try
        {
            coordinator.Start();
            Wait(300);
            var guide = Application.Current.Windows.OfType<OnboardingWindow>().Single();
            Check(!Cards().Any(), "引导完成前不应出现桌面卡片");
            typeof(OnboardingWindow).GetMethod("CommitAndFinish", hidden)!.Invoke(guide, []);
            // Every card opens in place: none may show at the old default position first.
            Check(Cards().Where(card => card.IsVisible && card is InformationWidgetWindow or TodoWidgetWindow)
                .All(card => card.Left >= SystemParameters.WorkArea.Right - 420 && card is not InformationWidgetWindow { ComponentKind: DesktopComponentKind.Greeting }),
                "卡片应直接出现在晴雪的位置，不应先闪现旧位置");
            Wait(1500);

            var cards = Cards().Where(card => card.IsVisible).ToList();
            var kinds = cards.OfType<InformationWidgetWindow>().Select(card => card.ComponentKind).ToList();
            Check(kinds.Count == 3 && kinds.Distinct().Count() == 3 && !kinds.Contains(DesktopComponentKind.Greeting),
                $"时间、天气、性能应各一张且没有问候语，实际 {string.Join("、", kinds)}");
            Check(cards.OfType<TodoWidgetWindow>().Count() == 1, "待办应只有一张");
            var right = cards.Where(card => card is InformationWidgetWindow or TodoWidgetWindow)
                .Select(card => card.Left + card.ActualWidth).ToList();
            Check(right.Max() > SystemParameters.WorkArea.Right - 40 && cards.Where(card => card is InformationWidgetWindow or TodoWidgetWindow)
                .All(card => card.Left >= SystemParameters.WorkArea.Right - 400), "卡片应在右侧排成一列");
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
