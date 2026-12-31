using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

/// <summary>到点提醒弹窗不抢焦点、长文本不把按钮挤出屏幕；日期按钮不改变正文宽度；过去的时间不能开提醒。</summary>
internal static class TodoReminderToastTests
{
    internal static void Run(Action pump)
    {
        TestToast(pump);
        TestRowAndEditor(pump);
    }

    private static void TestToast(Action pump)
    {
        var widget = new TodoWidgetState();
        var due = Enumerable.Range(0, 5)
            .Select(i => new DueTodoReminder(widget, TodoService.Add(widget, new string('长', 500) + i), DateTime.Now))
            .ToArray();
        foreach (var monitor in MonitorCatalog.GetAll())
        {
            var toast = new TodoReminderToastWindow();
            IReadOnlyList<DueTodoReminder>? snoozed = null;
            toast.SnoozeRequested += entries => snoozed = entries;
            var foreground = DockNativeMethods.GetForegroundWindow();
            try
            {
                toast.ShowReminders(due, new DesktopStyleState(), monitor);
                pump();
                var handle = new WindowInteropHelper(toast).Handle;
                Check(DockNativeMethods.GetForegroundWindow() != handle || foreground == handle, "提醒弹窗不应抢占前台");
                Check(((long)NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle) & NativeMethods.WsExNoActivate) != 0,
                    "提醒弹窗应保持不激活样式");
                var buttons = Descendants<Button>(toast).Where(button => button.IsVisible).ToArray();
                Check(buttons.Length == 3, $"合并提醒应显示关闭、延后和确认按钮，实际 {buttons.Length}");
                var area = MonitorCatalog.GetLiveWorkingArea(monitor);
                foreach (var button in buttons)
                {
                    var topLeft = button.PointToScreen(new Point());
                    var bottomRight = button.PointToScreen(new Point(button.ActualWidth, button.ActualHeight));
                    Check(topLeft.X >= area.Left && topLeft.Y >= area.Top && bottomRight.X <= area.Right && bottomRight.Y <= area.Bottom,
                        $"长文本提醒的按钮应留在工作区内：{topLeft} - {bottomRight}，工作区 {area}");
                }
                buttons.Single(button => Equals(button.Content, "10 分钟后")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                pump();
                Check(snoozed?.Count == due.Length && !toast.IsVisible, "延后应作用于全部提醒并关闭弹窗");
            }
            finally
            {
                toast.DismissSilently();
                pump();
            }
        }
    }

    private static void TestRowAndEditor(Action pump)
    {
        var state = new TodoWidgetState();
        var item = TodoService.Add(state, "提交报告", DateTime.Today);
        var window = new TodoWidgetWindow(state);
        window.Show();
        pump();
        try
        {
            var quick = Descendants<Button>(window).Single(x => x.Name == "DeadlineQuickButton" && ReferenceEquals(x.DataContext, item));
            var host = (Border)quick.Parent;
            Check(quick.IsVisible && host.Opacity == 0 && Grid.GetColumn(host) == 1,
                "日期按钮应始终占位在正文列上方，悬停时只改变透明度");

            window.OpenDeadlineEditor(item);
            pump();
            var popup = window.DeadlinePopup!;
            Descendants<DatePicker>(popup.Child).Single().SelectedDate = DateTime.Today.AddDays(-1);
            Descendants<CheckBox>(popup.Child).Single().IsChecked = true;
            Descendants<ToggleButton>(popup.Child).Single(x => Equals(x.Content, "到点提醒")).IsChecked = true;
            Click(popup, "确定");
            pump();
            Check(popup.IsOpen && item.DeadlineDate is null && !item.ReminderEnabled, "过去的时间开启提醒时应提示且不写入");
            Descendants<ToggleButton>(popup.Child).Single(x => Equals(x.Content, "到点提醒")).IsChecked = false;
            Click(popup, "确定");
            pump();
            Check(!popup.IsOpen && item.DeadlineDate == DateTime.Today.AddDays(-1) && !item.ReminderEnabled,
                "关闭提醒后仍可记录过去的截止时间");
        }
        finally
        {
            window.CanClose = true;
            window.Close();
            pump();
        }
    }

    private static void Click(Popup popup, string caption) =>
        Descendants<Button>(popup.Child).Single(x => Equals(x.Content, caption)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
