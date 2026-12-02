using System.Windows;
using System.Windows.Input;

namespace BingLan.App.Windows;

/// <summary>
/// Multi-line note editor for one history entry, in the clipboard
/// panel's dark colours and centred on the host window it was opened
/// from. <see cref="Edit"/> returns true when the owner saved; the
/// note text then rides along (an empty text clears the note — the
/// service normalizes it).
/// </summary>
public partial class ClipboardNoteWindow : Window
{
    private ClipboardNoteWindow(string? currentNote)
    {
        InitializeComponent();
        NoteBox.Text = currentNote ?? string.Empty;
        Loaded += (_, _) =>
        {
            NoteBox.Focus();
            NoteBox.CaretIndex = NoteBox.Text.Length;
        };
    }

    internal static bool Edit(Window? owner, string? currentNote, out string? note)
    {
        var window = new ClipboardNoteWindow(currentNote)
        {
            Owner = owner
        };
        if (window.ShowDialog() == true)
        {
            note = window.NoteBox.Text;
            return true;
        }
        note = null;
        return false;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1)
        {
            DragMove();
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
