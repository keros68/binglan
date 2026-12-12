using System.Windows;
using System.Windows.Input;
using Point = System.Windows.Point;

namespace BingLan.App.Windows;

public partial class WidgetWindowBase
{
    /// <summary>The card's title box, for cards that have a title.</summary>
    protected virtual System.Windows.Controls.TextBox? TitleEditorBox => null;

    /// <summary>Writes the text in the title box to the card's state.</summary>
    protected virtual void CommitTitleEdit()
    {
    }

    /// <summary>
    /// Optional provider returning titles of other cards of the same kind (excluding self)
    /// so committing a rename or blank fallback avoids colliding with sibling cards.
    /// </summary>
    internal Func<IEnumerable<string>>? SameKindOtherTitles { get; set; }

    /// <summary>
    /// Updates an editable card's title from outside (e.g. SettingsWindow), syncing its
    /// title editor and notifying listeners. Returns whether the stored title changed.
    /// </summary>
    public virtual bool ApplyWidgetTitle(string? title, IEnumerable<string>? otherSameKindTitles = null) => false;

    /// <summary>
    /// Makes the title editable in place. The title is otherwise part of the drag area,
    /// so editing starts on a double-click or F2 and ends on Enter, Esc or leaving the box.
    /// </summary>
    public void BeginTitleEdit()
    {
        if (TitleEditorBox is not { } editor || IsTitleEditing)
        {
            return;
        }

        if (!_titleEditorHooked)
        {
            _titleEditorHooked = true;
            editor.LostKeyboardFocus += (_, _) => EndTitleEdit(commit: true);
            editor.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Escape)
                {
                    EndTitleEdit(commit: e.Key == Key.Enter);
                    e.Handled = true;
                }
            };
        }

        _titleBeforeEdit = editor.Text;
        SetValue(IsTitleEditingPropertyKey, true);
        OnTitleEditingChanged(true);
        Activate();
        editor.Focus();
        editor.SelectAll();
    }

    /// <summary>Ends title editing, keeping the typed title or putting the previous one back.</summary>
    public void EndTitleEdit(bool commit)
    {
        if (TitleEditorBox is not { } editor || !IsTitleEditing)
        {
            return;
        }

        SetValue(IsTitleEditingPropertyKey, false);
        if (!commit && _titleBeforeEdit is not null)
        {
            editor.Text = _titleBeforeEdit;
        }
        CommitTitleEdit();
        OnTitleEditingChanged(false);
        if (editor.IsKeyboardFocused)
        {
            Keyboard.ClearFocus();
        }
    }

    /// <summary>Starts title editing when the point is on the title; used for a double-click.</summary>
    internal bool TryBeginTitleEditAt(Point point)
    {
        if (IsTitleEditing ||
            TitleEditorBox is not { IsVisible: true } editor ||
            !new Rect(editor.TranslatePoint(new Point(), this), editor.RenderSize).Contains(point))
        {
            return false;
        }

        BeginTitleEdit();
        return true;
    }
}
