using System.Windows;
using System.Windows.Automation;

namespace BingLan.App.Windows;

/// <summary>Asks for one line of text, with a heading and a short explanation.</summary>
public partial class TextPromptDialog : Window
{
    /// <param name="selectLength">Characters selected from the start, such as a file name
    /// without its extension; null selects all.</param>
    public TextPromptDialog(string heading, string description, string value, int? selectLength = null)
    {
        InitializeComponent();
        Title = heading;
        HeadingText.Text = heading;
        DescriptionText.Text = description;
        ValueEditor.Text = value;
        AutomationProperties.SetName(ValueEditor, heading);
        Loaded += (_, _) =>
        {
            if (selectLength is { } length)
            {
                ValueEditor.Select(0, Math.Clamp(length, 0, value.Length));
            }
            else
            {
                ValueEditor.SelectAll();
            }
            ValueEditor.Focus();
        };
    }

    public string Value => ValueEditor.Text;

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
