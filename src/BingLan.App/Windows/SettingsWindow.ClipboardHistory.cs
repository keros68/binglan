using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// The 剪贴板 section of the settings window, EcoPaste-style rows: a
/// title with a plain-language consequence on the left, the control on
/// the right. Rows: the master record switch, one capture switch per
/// content kind, the text / image size caps, the capture-priority
/// order (inline list with up/down buttons), the desktop-card
/// visibility switch (takes effect immediately through the
/// coordinator), the Win+V takeover switch, the click-action choice
/// (what clicking an entry does in the panel and on the card), the
/// close-after-paste switch (whether the panel folds away after a
/// pick pastes), the
/// image band-height cap, the delete-protection switches (confirm
/// before deleting; allow deleting favourites / pins), the
/// history cap and persistence, plus the open / clear actions (clear
/// goes through the shared 清空 confirmation). Every change is written
/// straight back through the maintenance bundle, so the clipboard
/// service, the Win+V hook and the card visibility all follow without
/// a restart.
/// </summary>
public partial class SettingsWindow
{
    private bool _loadingClipboardHistorySettings;

    private void LoadClipboardHistorySettings()
    {
        if (_maintenance is null)
        {
            return;
        }

        _loadingClipboardHistorySettings = true;
        try
        {
            var settings = _maintenance.ClipboardHistory;
            ClipboardHistoryEnabledCheckBox.IsChecked = settings.Enabled;
            ClipboardHistoryCaptureTextCheckBox.IsChecked = settings.CaptureText;
            ClipboardHistoryCaptureHtmlCheckBox.IsChecked = settings.CaptureHtml;
            ClipboardHistoryCaptureRtfCheckBox.IsChecked = settings.CaptureRtf;
            ClipboardHistoryCaptureImagesCheckBox.IsChecked = settings.CaptureImages;
            ClipboardHistoryCaptureFilesCheckBox.IsChecked = settings.CaptureFiles;
            ClipboardHistoryMaxTextSizeBox.Text = settings.MaxTextSizeMB.ToString(CultureInfo.InvariantCulture);
            ClipboardHistoryMaxImageSizeBox.Text = settings.MaxImageSizeMB.ToString(CultureInfo.InvariantCulture);
            ClipboardHistoryImageHeightBox.Text = settings.ImageMaxHeightPx.ToString(CultureInfo.InvariantCulture);
            ClipboardHistoryCompactCountBox.Text = settings.CompactDisplayCount.ToString(CultureInfo.InvariantCulture);
            ClipboardHistoryShowCardCheckBox.IsChecked = settings.ShowDesktopCard;
            ClipboardHistoryWinVCheckBox.IsChecked = settings.TakeOverWinV;
            ClipboardHistoryPersistCheckBox.IsChecked = settings.PersistHistory;
            ClipboardHistoryConfirmDeleteCheckBox.IsChecked = settings.ConfirmDelete;
            ClipboardHistoryCloseAfterPasteCheckBox.IsChecked = settings.CloseAfterPaste;
            ClipboardHistoryAllowDeleteFavoritesCheckBox.IsChecked = settings.AllowDeleteFavorites;
            ClipboardHistoryAllowDeletePinnedCheckBox.IsChecked = settings.AllowDeletePinned;
            ClipboardHistoryPrivacyText.Text = ClipboardHistoryRules.PrivacyNotice;
            foreach (var item in ClipboardHistoryMaxEntriesComboBox.Items.OfType<ComboBoxItem>())
            {
                if (int.TryParse(item.Tag?.ToString(), out var value) && value == settings.MaxEntries)
                {
                    ClipboardHistoryMaxEntriesComboBox.SelectedItem = item;
                    break;
                }
            }
            foreach (var item in ClipboardHistoryClickActionComboBox.Items.OfType<ComboBoxItem>())
            {
                if (item.Tag as string == settings.ClickAction.ToString())
                {
                    ClipboardHistoryClickActionComboBox.SelectedItem = item;
                    break;
                }
            }
            RebuildClipboardPriorityRows();
        }
        finally
        {
            _loadingClipboardHistorySettings = false;
        }
    }

    private void ClipboardHistoryEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        _maintenance.ClipboardHistory.Enabled = ClipboardHistoryEnabledCheckBox.IsChecked == true;
        _maintenance.ApplyClipboardHistorySettings();
    }

    /// <summary>
    /// One shared handler for the five per-kind capture switches; the
    /// checkbox Tag carries which kind it gates.
    /// </summary>
    private void ClipboardHistoryCapture_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null || sender is not CheckBox checkBox)
        {
            return;
        }
        var enabled = checkBox.IsChecked == true;
        var settings = _maintenance.ClipboardHistory;
        switch (checkBox.Tag as string)
        {
            case "Text":
                settings.CaptureText = enabled;
                break;
            case "Html":
                settings.CaptureHtml = enabled;
                break;
            case "Rtf":
                settings.CaptureRtf = enabled;
                break;
            case "Image":
                settings.CaptureImages = enabled;
                break;
            case "Files":
                settings.CaptureFiles = enabled;
                break;
            default:
                return;
        }
        _maintenance.ApplyClipboardHistorySettings();
    }

    private void ClipboardHistoryMaxTextSize_LostFocus(object sender, RoutedEventArgs e) =>
        ApplySizeBox(ClipboardHistoryMaxTextSizeBox, value => _maintenance!.ClipboardHistory.MaxTextSizeMB = value,
            () => _maintenance!.ClipboardHistory.MaxTextSizeMB);

    private void ClipboardHistoryMaxImageSize_LostFocus(object sender, RoutedEventArgs e) =>
        ApplySizeBox(ClipboardHistoryMaxImageSizeBox, value => _maintenance!.ClipboardHistory.MaxImageSizeMB = value,
            () => _maintenance!.ClipboardHistory.MaxImageSizeMB);

    /// <summary>
    /// The image band height box commits on focus loss like the size
    /// boxes, but the value is a pixel count clamped to the settings'
    /// band range (16–400); unparseable text reverts to the stored
    /// value. The list faces read the setting live, so the new cap
    /// shows on their next rebuild.
    /// </summary>
    private void ClipboardHistoryImageHeight_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        var settings = _maintenance.ClipboardHistory;
        if (!int.TryParse(ClipboardHistoryImageHeightBox.Text?.Trim(),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            ClipboardHistoryImageHeightBox.Text = settings.ImageMaxHeightPx.ToString(CultureInfo.InvariantCulture);
            return;
        }
        value = Math.Clamp(value,
            ClipboardHistorySettings.MinImageMaxHeightPx,
            ClipboardHistorySettings.MaxImageMaxHeightPx);
        settings.ImageMaxHeightPx = value;
        ClipboardHistoryImageHeightBox.Text = value.ToString(CultureInfo.InvariantCulture);
        _maintenance.ApplyClipboardHistorySettings();
    }

    /// <summary>
    /// The compact-face count box commits on focus loss like the
    /// other numeric boxes: a whole number clamped to the settings'
    /// 1–10 range; unparseable text reverts to the stored value.
    /// Applying goes through the shared path, whose settings sync
    /// raises the history change signal — the desktop card's face
    /// picks the new count up at once.
    /// </summary>
    private void ClipboardHistoryCompactCount_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        var settings = _maintenance.ClipboardHistory;
        if (!int.TryParse(ClipboardHistoryCompactCountBox.Text?.Trim(),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            ClipboardHistoryCompactCountBox.Text = settings.CompactDisplayCount.ToString(CultureInfo.InvariantCulture);
            return;
        }
        value = Math.Clamp(value,
            ClipboardHistorySettings.MinCompactDisplayCount,
            ClipboardHistorySettings.MaxCompactDisplayCount);
        settings.CompactDisplayCount = value;
        ClipboardHistoryCompactCountBox.Text = value.ToString(CultureInfo.InvariantCulture);
        _maintenance.ApplyClipboardHistorySettings();
    }

    /// <summary>
    /// The panel reads CloseAfterPaste live on every pick (through
    /// the service's adopted settings object), so flipping this
    /// switch changes the very next paste's behaviour — no panel
    /// rebuild, no restart.
    /// </summary>
    private void ClipboardHistoryCloseAfterPaste_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        _maintenance.ClipboardHistory.CloseAfterPaste = ClipboardHistoryCloseAfterPasteCheckBox.IsChecked == true;
        _maintenance.ApplyClipboardHistorySettings();
    }

    private void ClipboardHistoryConfirmDelete_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        _maintenance.ClipboardHistory.ConfirmDelete = ClipboardHistoryConfirmDeleteCheckBox.IsChecked == true;
        _maintenance.ApplyClipboardHistorySettings();
    }

    private void ClipboardHistoryAllowDeleteFavorites_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        _maintenance.ClipboardHistory.AllowDeleteFavorites =
            ClipboardHistoryAllowDeleteFavoritesCheckBox.IsChecked == true;
        _maintenance.ApplyClipboardHistorySettings();
    }

    private void ClipboardHistoryAllowDeletePinned_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        _maintenance.ClipboardHistory.AllowDeletePinned =
            ClipboardHistoryAllowDeletePinnedCheckBox.IsChecked == true;
        _maintenance.ApplyClipboardHistorySettings();
    }

    /// <summary>
    /// Size boxes commit on focus loss: a whole number of MB, 0 means
    /// unlimited, negatives clamp to 0; unparseable text reverts to the
    /// stored value instead of being silently dropped.
    /// </summary>
    private void ApplySizeBox(TextBox box, Action<int> set, Func<int> get)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        if (!int.TryParse(box.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            box.Text = get().ToString(CultureInfo.InvariantCulture);
            return;
        }
        value = Math.Max(0, value);
        set(value);
        box.Text = value.ToString(CultureInfo.InvariantCulture);
        _maintenance.ApplyClipboardHistorySettings();
    }

    // ------------------------------------------------------------------
    // Capture priority: one row per kind with up/down buttons, kept in
    // FormatPriority order. Moving a row rewrites the list and applies
    // immediately, so the next copy already follows the new order.

    private void RebuildClipboardPriorityRows()
    {
        if (_maintenance is null)
        {
            return;
        }
        ClipboardHistoryPriorityHost.Children.Clear();
        var priority = _maintenance.ClipboardHistory.FormatPriority;
        for (var index = 0; index < priority.Count; index++)
        {
            ClipboardHistoryPriorityHost.Children.Add(BuildPriorityRow(priority[index], index, priority.Count));
        }
    }

    private Grid BuildPriorityRow(ClipboardHistoryEntryKind kind, int index, int count)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = kind switch
            {
                ClipboardHistoryEntryKind.Html => "HTML 内容",
                ClipboardHistoryEntryKind.Rtf => "RTF 内容",
                ClipboardHistoryEntryKind.Text => "纯文本",
                ClipboardHistoryEntryKind.Image => "图片",
                ClipboardHistoryEntryKind.Files => "文件和文件夹",
                _ => kind.ToString()
            },
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        var up = new Button
        {
            Content = "↑",
            Tag = index,
            Width = 30,
            Margin = new Thickness(4, 0, 0, 0),
            IsEnabled = index > 0,
            ToolTip = "上移"
        };
        up.Click += ClipboardHistoryPriorityMove_Click;
        Grid.SetColumn(up, 1);
        grid.Children.Add(up);

        var down = new Button
        {
            Content = "↓",
            Tag = index,
            Width = 30,
            Margin = new Thickness(4, 0, 0, 0),
            IsEnabled = index < count - 1,
            ToolTip = "下移"
        };
        down.Click += ClipboardHistoryPriorityMove_Click;
        Grid.SetColumn(down, 2);
        grid.Children.Add(down);
        return grid;
    }

    private void ClipboardHistoryPriorityMove_Click(object sender, RoutedEventArgs e)
    {
        if (_maintenance is null || sender is not Button { Tag: int index } button)
        {
            return;
        }
        var priority = _maintenance.ClipboardHistory.FormatPriority;
        // The two buttons share the handler; ↑ moves toward the front.
        var delta = button.Content as string == "↑" ? -1 : 1;
        var target = index + delta;
        if (target < 0 || target >= priority.Count)
        {
            return;
        }
        (priority[index], priority[target]) = (priority[target], priority[index]);
        _maintenance.ApplyClipboardHistorySettings();
        RebuildClipboardPriorityRows();
    }

    private void ClipboardHistoryShowCard_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        _maintenance.ClipboardHistory.ShowDesktopCard = ClipboardHistoryShowCardCheckBox.IsChecked == true;
        _maintenance.ApplyClipboardHistorySettings();
    }

    private void ClipboardHistoryWinV_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        _maintenance.ClipboardHistory.TakeOverWinV = ClipboardHistoryWinVCheckBox.IsChecked == true;
        _maintenance.ApplyClipboardHistorySettings();
    }

    private void ClipboardHistoryPersist_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        _maintenance.ClipboardHistory.PersistHistory = ClipboardHistoryPersistCheckBox.IsChecked == true;
        _maintenance.ApplyClipboardHistorySettings();
    }

    private void ClipboardHistoryMaxEntries_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        if (ClipboardHistoryMaxEntriesComboBox.SelectedItem is ComboBoxItem item
            && int.TryParse(item.Tag?.ToString(), out var value))
        {
            _maintenance.ClipboardHistory.MaxEntries = value;
            _maintenance.ApplyClipboardHistorySettings();
        }
    }

    private void ClipboardHistoryClickAction_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingClipboardHistorySettings || _maintenance is null)
        {
            return;
        }
        if (ClipboardHistoryClickActionComboBox.SelectedItem is ComboBoxItem item
            && Enum.TryParse<ClipboardClickAction>(item.Tag as string, out var action))
        {
            _maintenance.ClipboardHistory.ClickAction = action;
            _maintenance.ApplyClipboardHistorySettings();
        }
    }

    private void ClipboardHistoryOpen_Click(object sender, RoutedEventArgs e) =>
        _maintenance?.ToggleClipboardHistoryPanel();

    /// <summary>
    /// The settings page's clear goes through the same 清空
    /// confirmation as the panel, the card and the "…" menu:
    /// ordinary entries go, favourites and pins survive unless the
    /// owner ticks them in.
    /// </summary>
    private void ClipboardHistoryClear_Click(object sender, RoutedEventArgs e)
    {
        if (_maintenance is null)
        {
            return;
        }
        var (favorites, pinned) = _maintenance.ClipboardHistoryProtectedCounts();
        var window = new ClipboardClearWindow(favorites, pinned)
        {
            Owner = this
        };
        if (window.ShowDialog() == true)
        {
            _maintenance.ClearClipboardHistoryWithOptions(
                window.IncludeFavoritesChecked,
                window.IncludePinnedChecked);
        }
    }
}
