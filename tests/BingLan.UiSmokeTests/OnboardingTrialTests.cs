using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BingLan.App;
using BingLan.App.Windows;
using BingLan.Core.Models;

internal static class OnboardingTrialTests
{
    internal static void Run(Action<Window> show)
    {
        var applied = 0;
        var exits = 0;
        var guide = new OnboardingWindow(new OnboardingActions
        {
            IsMandatory = true,
            ApplyPreset = _ => applied++,
            ApplyGlassMode = _ => applied++,
            ApplyDesktopMode = _ => applied++,
            ApplyCleanDesktop = _ => applied++,
            ApplyEntries = (_, _) => applied++,
            SetStartupEnabled = _ => applied++,
            Complete = () => applied++,
            ExitTrial = () => exits++,
            ExitApp = () => throw new InvalidOperationException("首次体验应走不保存的退出路径")
        });
        Exception? failure = null;
        try
        {
            show(guide);
            Guid? previousNote = null;
            foreach (var resume in new[] { true, false })
            {
                guide.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    var trial = (OnboardingTrialWindow?)typeof(OnboardingWindow)
                        .GetField("_trial", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(guide);
                    try
                    {
                        Check(trial is not null && trial.Cards.Count == 2, "体验应使用真实待办与便签窗口");
                        var todo = (TodoWidgetWindow)trial!.Cards[0];
                        var note = (NoteWidgetWindow)trial.Cards[1];
                        Check(todo.State.Items.Count == 0, "每次体验待办都从空列表开始");
                        Check(note.State.Id != Guid.Empty && note.State.Id != previousNote
                            && note.State.Content == UiText.Get("TrialNoteBody"), "再次体验时不得带入上一次的草稿");
                        previousNote = note.State.Id;
                        ((Button)todo.FindName("AddTodoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        ((TextBox)note.FindName("BodyEditor")).Text = "体验草稿";
                        note.CaptureState();
                        Check(todo.State.Items.Count == 1 && note.State.Content == "体验草稿", "两种体验卡片都应可以编辑");
                        Check(applied == 0 && !guide.IsVisible, "体验期间不应用正式设置");
                        if (resume)
                        {
                            var commands = ((StackPanel)trial.Content).Children.OfType<StackPanel>().Single();
                            var next = commands.Children.OfType<Button>().Single(button =>
                                Equals(button.Content, UiText.Get("TrialContinue")));
                            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                    }
                    catch (Exception exception) { failure = exception; }
                    finally { if (trial?.IsVisible == true) trial.Close(); }
                });
                ((Button)guide.FindName("TrialCardsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (failure is not null) throw failure;
                if (resume) Check(guide.IsVisible && exits == 0 && applied == 0, "继续设置应回到原引导");
            }
            Check(exits == 1 && applied == 0, "关闭体验应明确退出且暂不应用，不能默认完成引导");
        }
        finally { if (guide.IsVisible) guide.Close(); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
