using System.Windows;
using System.Windows.Input;

namespace BingLan.App.Windows;

/// <summary>
/// One-line dark input dialog in the clipboard panel's colours, used
/// for creating and renaming groups. <see cref="Prompt"/> returns the
/// trimmed text, or null when the owner cancels; an optional validator
/// can reject a value with an inline error instead of closing.
/// </summary>
public partial class ClipboardTextInputWindow : Window
{
    private readonly Func<string, string?>? _validate;

    private ClipboardTextInputWindow(string title, string initialText, Func<string, string?>? validate)
    {
        _validate = validate;
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        InputBox.Text = initialText;
        Loaded += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    internal string? ResultText { get; private set; }

    internal static string? Prompt(
        Window? owner,
        string title,
        string initialText,
        Func<string, string?>? validate = null)
    {
        var window = new ClipboardTextInputWindow(title, initialText, validate)
        {
            Owner = owner
        };
        return window.ShowDialog() == true ? window.ResultText : null;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1)
        {
            DragMove();
        }
    }

    private void InputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            TryAccept();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }

    private void OkButton_Click(object sender, RoutedEventArgs e) => TryAccept();

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void TryAccept()
    {
        var text = InputBox.Text.Trim();
        var error = _validate?.Invoke(text);
        if (error is not null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        ResultText = text;
        DialogResult = true;
    }
}
