using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

/// <summary>Owns disposable production cards with new, unsaved state. No coordinator or Shell adapters.</summary>
internal sealed class OnboardingTrialWindow : Window
{
    private readonly List<WidgetWindowBase> _cards = [];
    private readonly GlassMode _glass;
    internal bool ContinueSetup { get; private set; }
    internal IReadOnlyList<WidgetWindowBase> Cards => _cards;

    internal OnboardingTrialWindow(GlassMode glass)
    {
        _glass = glass;
        Title = UiText.Get("TrialWindow");
        Width = 432;
        SizeToContent = SizeToContent.Height;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/BingLan;component/Windows/SettingsTheme.xaml", UriKind.Relative)
        });
        SettingsPalette.ApplyToWindow(Resources, AccessibilityThemeManager.IsHighContrastEnabled,
            AccessibilityThemeManager.IsDarkAppMode, translucent: false);
        SetResourceReference(BackgroundProperty, "IcePageBrush");
        SetResourceReference(ForegroundProperty, "IceInkBrush");
        SetResourceReference(FontFamilyProperty, "UiFont");
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var body = new StackPanel { Margin = new Thickness(18) };
        body.Children.Add(new TextBlock { Text = UiText.Get("TrialHeading"), TextWrapping = TextWrapping.Wrap, FontSize = 15, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = UiText.Get("TrialNote"),
            Margin = new Thickness(0, 8, 0, 12), TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var exit = new Button { Content = UiText.Get("TrialExit"), Padding = new Thickness(10, 5, 10, 5) };
        exit.Click += (_, _) => Close();
        var setup = new Button { Content = UiText.Get("TrialContinue"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 5, 10, 5) };
        setup.SetResourceReference(StyleProperty, "AccentButtonStyle");
        setup.Click += (_, _) => { ContinueSetup = true; Close(); };
        buttons.Children.Add(exit);
        buttons.Children.Add(setup);
        body.Children.Add(buttons);
        Content = body;
        Loaded += (_, _) => ShowCards();
        Closed += (_, _) =>
        {
            foreach (var card in _cards) card.Close();
            _cards.Clear();
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
    }

    private void ShowCards()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var monitorHandle = DockNativeMethods.MonitorFromWindow(handle, DockNativeMethods.MonitorDefaultToNearest);
        var monitor = MonitorCatalog.GetAll().FirstOrDefault(m => m.MonitorHandle == monitorHandle);
        var scale = (monitor?.Dpi ?? 96) / 96d;
        var area = monitor?.WorkingArea;
        var left = (area?.Left ?? 0) / scale;
        var top = (area?.Top ?? 0) / scale;
        var width = (area?.Width ?? 1000) / scale;
        var height = (area?.Height ?? 700) / scale;
        Left = left + Math.Max(0, (width - Width) / 2);
        Top = top + 12;
        var cardWidth = Math.Min(300, Math.Max(226, (width - 48) / 2));
        var cardHeight = Math.Min(300, Math.Max(166, height - ActualHeight - 48));
        var cardTop = Math.Min(top + ActualHeight + 28, top + height - cardHeight);
        var todo = new TodoWidgetWindow(new TodoWidgetState
        {
            Title = UiText.Get("TrialTodoTitle"),
            Placement = new WindowPlacement { Left = left + Math.Max(8, width / 2 - cardWidth - 8), Top = cardTop, Width = cardWidth, Height = cardHeight }
        });
        var note = new NoteWidgetWindow(new NoteWidgetState
        {
            Title = UiText.Get("TrialNoteTitle"),
            Content = UiText.Get("TrialNoteBody"),
            Placement = new WindowPlacement { Left = left + Math.Min(width / 2 + 8, width - cardWidth - 8), Top = cardTop, Width = cardWidth, Height = cardHeight }
        });
        foreach (var card in new WidgetWindowBase[] { todo, note })
        {
            _cards.Add(card);
            card.Owner = this;
            card.ApplyStyle(new DesktopStyleState { Glass = _glass });
            // Trial cards accept editing only, with no file operations or export commands.
            card.ContextMenuOpening += (_, e) => e.Handled = true;
            card.PreviewDrop += (_, e) => { e.Effects = DragDropEffects.None; e.Handled = true; };
            card.Show();
        }
        Activate();
    }
}
