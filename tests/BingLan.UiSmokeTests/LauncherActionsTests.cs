using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using BingLan.App;
using BingLan.App.Dock;
using BingLan.Core.Services;
using BingLan.App.Windows;
using BingLan.Core.TopBar;
using BingLan.Core.Models;

internal static class LauncherActionsTests
{
    internal static void CoordinatorActions(Action pump)
    {
        var root = Path.Combine(Path.GetTempPath(), "BingLan-Verify", "LauncherHost", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "样本.txt");
        File.WriteAllText(file, "original");
        var existing = Application.Current.Windows.OfType<WidgetWindowBase>().ToHashSet();
        try
        {
            using var host = new WidgetCoordinator(interactiveQa: true, dataDirectory: root);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var state = (AppState)typeof(WidgetCoordinator).GetField("_state", flags)!.GetValue(host)!;
            object? Call(string name, params object[] args) =>
                typeof(WidgetCoordinator).GetMethod(name, flags)!.Invoke(host, args);
            state.TodoWidgets.Clear();
            var first = new TodoWidgetState { Title = "项目" };
            var second = new TodoWidgetState { Title = "项目" };
            state.TodoWidgets.AddRange([first, second, new TodoWidgetState { Title = "项目（1）" }]);
            var targets = (IReadOnlyList<(Guid Id, string Title)>)Call("ReadLauncherTodoTargets")!;
            Check(targets.Select(t => t.Title).Distinct().Count() == 3 && targets[1].Id == second.Id,
                "同名待办要能区分，编号不能与已有标题冲突");
            Call("CreateLauncherLinkedTodo", targets[1].Id, "样本", file);
            Check(first.Items.Count == 0 && second.Items.Single().LinkedPaths.SequenceEqual([file]),
                "只能修改选中的待办，添加时同时关联文件");
            var action = LauncherActionRules.Parse("timer 10")!;
            Check(Call("ExecuteLauncherAction", action) is null, "计时命令应交给现有计时组件");
            pump();
            var end = state.FocusAssistant.CountdownEndsAt;
            Check(end is not null && state.FocusAssistant.CountdownRunning && state.FocusAssistant.CountdownSeconds == 600
                && Application.Current.Windows.OfType<FocusWidgetWindow>().Any(w => w.IsVisible),
                "首次使用快捷计时应显示可操作的卡片");
            Check(Call("ExecuteLauncherAction", LauncherActionRules.Parse("计时 20")!) is string
                && state.FocusAssistant.CountdownEndsAt == end, "不可覆盖已经运行的倒计时");
            Check(Call("TrySaveNow") is true, "在临时配置保存操作结果");
            var saved = new LocalStateStore(root).Load();
            Check(saved.TodoWidgets.Single(t => t.Id == second.Id).Items.Single().LinkedPaths.SequenceEqual([file])
                && saved.FocusAssistant.CountdownEndsAt == end && File.ReadAllText(file) == "original",
                "重载配置仍能找到关联路径和计时截止时间，原文件保持不变");

            var timer = (System.Windows.Threading.DispatcherTimer)typeof(WidgetCoordinator)
                .GetField("_focusTimer", flags)!.GetValue(host)!;
            Check(timer.IsEnabled && timer.Interval == TimeSpan.FromSeconds(1), "可见的计时卡应按秒刷新");
            var card = Application.Current.Windows.OfType<FocusWidgetWindow>().Single(w => !existing.Contains(w));
            // Simulate locking halfway through an alert even when system animations are disabled.
            typeof(FocusWidgetWindow).GetMethod("StartBreathing", flags)!.Invoke(card, null);
            var glow = (UIElement)card.FindName("FocusAlertGlow");
            Check(glow.HasAnimatedProperties, "锁屏前应有正在播放的提醒动画");
            Call("ApplySessionLockState", true);
            Check(!glow.HasAnimatedProperties, "锁屏必须立即撤销正在播放的循环提醒动画");
            Check(timer.IsEnabled && timer.Interval == TimeSpan.FromSeconds(30)
                && state.FocusAssistant.CountdownEndsAt == end, "锁屏时只保留到期检查，不应继续逐秒绘制计时卡");
            Call("ApplySessionLockState", false);
            Check(timer.Interval == TimeSpan.FromSeconds(1) && state.FocusAssistant.CountdownEndsAt == end,
                "亮屏后立即恢复秒级刷新，不能重开倒计时");
            state.FocusAssistant.CountdownEndsAt = DateTimeOffset.Now.AddSeconds(2);
            Call("ApplySessionLockState", true);
            Check(timer.Interval <= TimeSpan.FromSeconds(2), "临近到期时不能按最长间隔等待");
            state.FocusAssistant.CountdownEndsAt = DateTimeOffset.Now.AddSeconds(-1);
            Call("OnFocusTimerTick", host, EventArgs.Empty);
            Check(!state.FocusAssistant.CountdownRunning && !glow.HasAnimatedProperties,
                "锁屏时到期仍须结算，但不应重启动画");
            Call("ApplySessionLockState", false);
            Check(((TextBlock)card.FindName("FocusHintText")).Text == "时间到",
                "亮屏后仍须显示未确认的到期提醒");
        }
        finally
        {
            foreach (var window in Application.Current.Windows.OfType<WidgetWindowBase>().Except(existing).ToArray())
            {
                window.CanClose = true;
                window.Close();
            }
            pump();
            Directory.Delete(root, true);
        }
    }

    internal static void Run(Action<Window> show, Action pump, Action<Func<bool>, string> until)
    {
        var root = Path.Combine(Path.GetTempPath(), "BingLan-Verify", "LauncherActions", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "报告.txt");
        File.WriteAllText(path, "original");
        var entry = new LauncherPanelEntry(new(TopBarSearchItemKind.File, "报告", "报告.txt", path), "测试");
        var stash = new LauncherFileStash();
        stash.Add([path]);
        var other = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "other")).FullName, "报告.txt");
        File.WriteAllText(other, "other");
        var payload = LauncherPanelWindow.BuildFilesCopyDataObject([path, other]);
        Check(payload.GetFileDropList().Count == 2, "批量拖出保留不同完整路径");
        var preferred = payload.GetData("Preferred DropEffect") as MemoryStream
            ?? throw new InvalidOperationException("复制拖放数据缺少操作类型");
        Check(BitConverter.ToInt32(preferred.ToArray()) == 1, "批量拖出声明复制操作");
        var actions = 0;
        var linked = 0;
        var target = Guid.NewGuid();
        var panel = new LauncherPanelWindow(() => Task.FromResult(new LauncherPanelSnapshot([entry], [], false)),
            (_, _, _) => throw new InvalidOperationException("快捷操作不得启动结果文件"), () => [],
            (_, _) => Task.FromResult(string.Empty), 0, MonitorCatalog.GetAll().First())
        {
            FileStash = stash,
            ExecuteQuickAction = action => { Check(action.Seconds == 600, "显式命令应保留分钟数"); actions++; return "已处理"; },
            ReadTodoTargets = () => [(target, "项目待办")],
            CreateLinkedTodo = (id, title, file) =>
            {
                Check(id == target && title == "报告" && file == path, "关联待办必须保留点击行的身份和完整路径");
                linked++;
                return "已添加";
            }
        };
        try
        {
            show(panel);
            var input = (TextBox)panel.FindName("SearchBox");
            var button = (Button)panel.FindName("QuickActionButton");
            var stashButton = (Button)panel.FindName("StashButton");
            Check(Equals(stashButton.Content, UiText.Format("Stash", 1)), "总览重开后显示本次暂存数量");
            DragDropEffects Send(RoutedEvent step, DragDropEffects allowed = DragDropEffects.Copy | DragDropEffects.Move) =>
                DockInteractionPerformanceTests.RaiseDockDrag(stashButton, payload, step, allowed);
            Check(Send(DragDrop.DragEnterEvent) == DragDropEffects.Copy
                && Send(DragDrop.DragOverEvent) == DragDropEffects.Copy, "从进入暂存区开始只能向来源声明复制");
            Check(Send(DragDrop.DropEvent, DragDropEffects.Move) == DragDropEffects.None && stash.Paths.Count == 1,
                "来源只允许移动时不能接收文件");
            Check(Send(DragDrop.DropEvent) == DragDropEffects.Copy && stash.Paths.SequenceEqual([path, other])
                && Equals(stashButton.Content, UiText.Format("Stash", 2)), "同名文件按完整路径去重后更新暂存数量");
            Check(Send(DragDrop.DropEvent) == DragDropEffects.None
                && File.ReadAllText(path) == "original" && File.ReadAllText(other) == "other", "重复拖放不更改原文件");
            var content = (Grid)panel.FindName("PanelContentGrid");
            until(() => content.RenderTransform.Value.IsIdentity, "等待总览打开动画结束");
            var header = (Grid)panel.FindName("HeaderPanel");
            var arrange = typeof(LauncherPanelWindow).GetMethod("ArrangeHeader", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var originalWidth = panel.ActualWidth;
            header.Width = 318; // 352 DIP panel minus its border and margins.
            arrange.Invoke(panel, [352d]);
            panel.UpdateLayout();
            Check(input.ActualWidth > 200 && Grid.GetRow((Border)panel.FindName("MainTabs")) == 2,
                "窄竖屏的暂存和材质按钮不能挤掉搜索框");
            header.ClearValue(FrameworkElement.WidthProperty);
            arrange.Invoke(panel, [originalWidth]);
            panel.UpdateLayout();
            Check(Grid.GetRow((Border)panel.FindName("MainTabs")) == LauncherLayoutRules.HeaderRows(originalWidth) - 1,
                "切换屏幕后应恢复对应宽度的布局");
            var top = input.PointToScreen(new Point(0, 0)).Y;
            var browseHeight = panel.ActualHeight;
            input.Text = "计时 10 分钟";
            pump();
            Check(actions == 0 && button.IsVisible, "输入命令只展示，不执行");
            Check(panel.ActualHeight < browseHeight && !((Grid)panel.FindName("BrowsingArea")).IsVisible
                && Math.Abs(input.PointToScreen(default).Y - top) <= 1, "命令收起空白区域并保留输入框位置");
            ((Button)panel.FindName("TabFilesButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            pump();
            Check(!button.IsVisible && panel.ActualHeight >= browseHeight - 1 && actions == 0,
                "切到文件页时可按原文搜索，不能执行同名命令");
            ((Button)panel.FindName("TabAllButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            pump();
            Check(button.IsVisible && actions == 0, "返回全部才恢复快捷操作");
            typeof(LauncherPanelWindow).GetField("_composing", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(panel, true);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(actions == 0, "输入法组字时不能执行快捷操作");
            typeof(LauncherPanelWindow).GetField("_composing", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(panel, false);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(actions == 1, "点击只执行一次");
            input.Text = "报告";
            until(() => !button.IsVisible, "普通搜索应收起快捷按钮");
            var method = typeof(LauncherPanelWindow).GetMethod("AddLinkedTodoAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var added = (Task)method.Invoke(panel, [target, "报告", path])!;
            until(() => added.IsCompleted, "关联待办文件检查未结束");
            added.GetAwaiter().GetResult();
            Check(linked == 1 && File.ReadAllText(path) == "original", "关联操作只交付映射，不修改文件");
            var todo = new TodoWidgetWindow(new TodoWidgetState()) { ShowActivated = false };
            try
            {
                show(todo);
                var linkSaved = false;
                todo.WidgetChanged += _ => linkSaved = todo.State.Items.Any(item => item.LinkedPaths.Contains(path));
                var created = todo.AddDatedItem(DateTime.Today, "报告", path);
                Check(linkSaved && created.LinkedPaths.SequenceEqual([path]), "首次通知保存时待办必须已包含文件关联");
            }
            finally { todo.CanClose = true; todo.Close(); }
            File.Delete(path);
            var missing = (Task)method.Invoke(panel, [target, "报告", path])!;
            until(() => missing.IsCompleted, "失效文件检查未结束");
            missing.GetAwaiter().GetResult();
            Check(linked == 1, "文件已失效时不添加关联待办");

            // Hold the shared path workers to reproduce closing the panel during an async check.
            var gate = (SemaphoreSlim)typeof(LauncherPanelWindow).GetField("PathCheckGate",
                BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            var held = 0;
            try
            {
                while (gate.Wait(0)) held++;
                var pending = (Task)method.Invoke(panel, [target, "报告", path])!;
                Check(!pending.IsCompleted, "文件检查应等待共享工作线程");
                panel.Close();
                until(() => pending.IsCompleted, "关窗没有取消待办文件检查");
                pending.GetAwaiter().GetResult();
                Check(linked == 1, "关闭中的面板不得再建立关联");
            }
            finally { if (held != 0) gate.Release(held); }
        }
        finally
        {
            panel.Dismiss(restoreForeground: false);
            pump();
            Directory.Delete(root, recursive: true);
        }
    }

    internal static void QuickActionHandoff(Action<Window> show, Action pump)
    {
        foreach (var query in new[] { "/settings Dock", "timer 3" })
        {
            var accepted = false;
            var markedWhenClosed = false;
            var panel = new LauncherPanelWindow(() => Task.FromResult(new LauncherPanelSnapshot([], [], false)),
                (_, _, _) => throw new InvalidOperationException("快捷操作不得启动文件"), () => [],
                (_, _) => Task.FromResult(string.Empty), 0, MonitorCatalog.GetAll().First())
            {
                ExecuteQuickAction = _ => accepted ? null : "暂不可用"
            };
            panel.Closed += (_, _) => markedWhenClosed = panel.LaunchedTarget;
            try
            {
                show(panel);
                ((TextBox)panel.FindName("SearchBox")).Text = query;
                pump();
                var button = (Button)panel.FindName("QuickActionButton");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(panel.IsVisible && !panel.LaunchedTarget, "命令失败时保留总览和取消恢复路径");
                accepted = true;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!panel.IsVisible && markedWhenClosed, "命令成功时应在关闭前标记启动，避免恢复旧窗口抢回焦点");
            }
            finally { panel.Close(); pump(); }
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
