using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BingLan.App;
using BingLan.App.Interop;
namespace BingLan.App.Windows;

/// <summary>
/// Asks whether a reminder should start over after the user has taken three check-ins back in a
/// row. Drawn in the card's own dark glass instead of the stock Windows message box, which reads as
/// a system error rather than something the card itself is saying.
/// </summary>
public partial class FocusRestartPromptWindow : Window
{
    public FocusRestartPromptWindow(string reminderName, string heading, string message, string yesText, string noText,
        string acceptLabel, string declineLabel)
    {
        InitializeComponent();
        HeadingText.Text = heading;
        MessageText.Text = message;
        OptionYesText.Text = yesText;
        OptionNoText.Text = noText;
        AcceptButton.Content = acceptLabel;
        DeclineButton.Content = declineLabel;
        Title = reminderName;
        Loaded += (_, _) => AcceptButton.Focus();
    }

    /// <summary>True when the reminder should be put back to the start of its day.</summary>
    public bool Restart { get; private set; }

    /// <summary>Shows the prompt next to <paramref name="owner"/> — never on top of it — and reports the answer.</summary>
    public static bool Ask(Window owner, string reminderName, string heading, string message, string yesText, string noText,
        string acceptLabel, string declineLabel)
    {
        var prompt = new FocusRestartPromptWindow(reminderName, heading, message, yesText, noText, acceptLabel, declineLabel);
        // The card lives on the desktop layer, so a plain owned window would open behind whatever
        // is in front; the prompt is modal anyway and closes as soon as it is answered.
        if (owner.IsLoaded)
        {
            prompt.Owner = owner;
            prompt.AdoptOwnerLook(owner);
            // Opening on top of the card hides the very numbers the question is about, so the prompt
            // hangs off it like a speech bubble. It stays invisible for the one frame it needs to
            // measure itself.
            prompt.Opacity = 0d;
            prompt.Loaded += (_, _) =>
            {
                prompt.PlaceNearOwner(owner);
                prompt.Opacity = 1d;
            };
        }
        prompt.ShowDialog();
        return prompt.Restart;
    }

    /// <summary>
    /// Dresses the prompt in the card's own look — surface colour and opacity, ink colour, corner
    /// radius, border — so it reads as the card speaking rather than a system dialog that happens
    /// to be nearby. High contrast keeps the system palette instead.
    /// </summary>
    private void AdoptOwnerLook(Window owner)
    {
        if (owner is not WidgetWindowBase card)
        {
            return;
        }

        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            var windowBrush = SystemColors.WindowBrush;
            var inkBrush = SystemColors.WindowTextBrush;
            Shell.Background = windowBrush;
            Shell.BorderBrush = inkBrush;
            ApplyInk(SystemColors.WindowTextColor, windowBrush);
            return;
        }

        var surfaceColor = (card.WidgetBackgroundBrush as SolidColorBrush)?.Color
            ?? Color.FromRgb(0x16, 0x16, 0x19);
        // A card may be almost transparent over the wallpaper; the question still needs a readable
        // plate, so the surface keeps its colour but gains opacity up to 94%.
        var alpha = Math.Clamp(Math.Max(surfaceColor.A / 255d, 0.94d), 0d, 1d);
        var surface = FocusAlertPalette.WithAlpha(surfaceColor, alpha);
        var surfaceBrush = new SolidColorBrush(surface);
        surfaceBrush.Freeze();

        var ink = (card.WidgetTextBrush as SolidColorBrush)?.Color ?? Colors.White;

        Shell.Background = surfaceBrush;
        Shell.BorderBrush = card.WidgetBorderBrush ?? new SolidColorBrush(Color.FromArgb(0x33, ink.R, ink.G, ink.B));
        Shell.CornerRadius = new CornerRadius(card.WidgetCornerRadius);
        PointerUp.Fill = surfaceBrush;
        PointerDown.Fill = surfaceBrush;

        ApplyInk(ink, surfaceBrush);
    }

    private void ApplyInk(Color ink, Brush surfaceBrush)
    {
        HeadingText.Foreground = Solid(ink, 1d);
        MessageText.Foreground = Solid(ink, 0.72d);
        OptionYesText.Foreground = Solid(ink, 0.86d);
        OptionNoText.Foreground = Solid(ink, 0.58d);
        OptionPanel.Background = Solid(ink, 0.07d);

        // The quiet action is the ink at a whisper, the filled one is the ink itself with the surface
        // showing through the letters — same hierarchy as the card's own buttons.
        DeclineButton.Background = Solid(ink, 0.10d);
        DeclineButton.BorderBrush = Solid(ink, 0.22d);
        DeclineButton.Foreground = Solid(ink, 0.92d);
        AcceptButton.Background = Solid(ink, 0.96d);
        AcceptButton.BorderBrush = Solid(ink, 0.96d);
        AcceptButton.Foreground = surfaceBrush;
    }

    private static SolidColorBrush Solid(Color color, double alpha)
    {
        var brush = new SolidColorBrush(FocusAlertPalette.WithAlpha(color, alpha));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Hangs the prompt off the card like a speech bubble: the notch points up into the card, the
    /// bubble sits just underneath it, and it flips above the card when there is no room below.
    /// The card, its clock and its counts stay fully visible while the question is on screen.
    /// </summary>
    private void PlaceNearOwner(Window owner)
    {
        if (!TryGetWorkAreaDip(owner, out var work))
        {
            return;
        }

        var origin = owner.PointToScreen(new Point(0d, 0d));
        var scale = GetScale(owner);
        var cardLeft = origin.X / scale;
        var cardTop = origin.Y / scale;
        var cardRight = cardLeft + owner.ActualWidth;
        var cardBottom = cardTop + owner.ActualHeight;

        // The notch is drawn 18 (window shadow padding) + 24 in from the window's left edge, and it
        // should land a little way into the card's own left side.
        const double shadowPadding = 18d;
        const double notchInset = 24d;
        const double gap = 12d;
        var left = cardLeft + 48d - shadowPadding - notchInset;
        double top;

        PointerUp.Visibility = Visibility.Visible;
        PointerDown.Visibility = Visibility.Collapsed;
        var height = ActualHeight;
        if (cardBottom + gap + height - shadowPadding <= work.Bottom)
        {
            top = cardBottom + gap - shadowPadding;
        }
        else
        {
            PointerUp.Visibility = Visibility.Collapsed;
            PointerDown.Visibility = Visibility.Visible;
            UpdateLayout();
            height = ActualHeight;
            if (cardTop - gap - height + shadowPadding >= work.Top)
            {
                top = cardTop - gap - height + shadowPadding;
            }
            else
            {
                // No room above or below: put it beside the card without a notch, still clear of it.
                PointerDown.Visibility = Visibility.Collapsed;
                UpdateLayout();
                var side = ActualWidth;
                height = ActualHeight;
                if (cardRight + gap + side - shadowPadding <= work.Right)
                {
                    left = cardRight + gap - shadowPadding;
                }
                else
                {
                    left = cardLeft - gap - side + shadowPadding;
                }
                top = cardTop;
            }
        }

        var width = ActualWidth;
        height = ActualHeight;
        Left = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Right - width));
        Top = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - height));
    }

    private static double GetScale(Window owner)
    {
        var scale = PresentationSource.FromVisual(owner)?.CompositionTarget?.TransformToDevice.M11 ?? 1d;
        return scale > 0d ? scale : 1d;
    }

    private static bool TryGetWorkAreaDip(Window owner, out Rect work)
    {
        work = Rect.Empty;
        var handle = new WindowInteropHelper(owner).Handle;
        var monitor = DockNativeMethods.MonitorFromWindow(handle, DockNativeMethods.MonitorDefaultToNearest);
        var info = new DockNativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<DockNativeMethods.MonitorInfo>() };
        if (!DockNativeMethods.GetMonitorInfoW(monitor, ref info))
        {
            return false;
        }

        var scale = GetScale(owner);

        work = new Rect(
            info.WorkArea.Left / scale,
            info.WorkArea.Top / scale,
            Math.Max(0, info.WorkArea.Right - info.WorkArea.Left) / scale,
            Math.Max(0, info.WorkArea.Bottom - info.WorkArea.Top) / scale);
        return work.Width > 0d && work.Height > 0d;
    }

    private void Accept_Click(object sender, RoutedEventArgs e) => Answer(true);

    private void Decline_Click(object sender, RoutedEventArgs e) => Answer(false);

    private void Answer(bool restart)
    {
        Restart = restart;
        // Setting DialogResult closes the dialog; a second Close() would be redundant.
        DialogResult = restart;
    }

    private void Shell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            Answer(false);
            e.Handled = true;
        }
    }
}
