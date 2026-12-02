using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Controls;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// The callbacks an entry menu needs beyond the service itself:
/// pasting is the service's job, but previewing, editing a note,
/// creating a group, deleting under the graded protection and
/// saving an image out open windows the shared list view owns, so
/// the view hands those in. Both faces (panel and desktop card)
/// build their menus through here, so the item set can never drift
/// apart.
/// </summary>
internal sealed class ClipboardEntryMenuActions
{
    /// <summary>Runs after a paste the menu caused, so the panel can hide like a normal pick does.</summary>
    public Action? AfterPaste { get; init; }

    /// <summary>Opens the preview overlay for the entry.</summary>
    public Action<ClipboardHistoryEntry>? PreviewRequested { get; init; }

    /// <summary>Opens the note editor for the entry.</summary>
    public Action<ClipboardHistoryEntry>? NoteEditRequested { get; init; }

    /// <summary>Asks for a new group name, then files the entry under it.</summary>
    public Action<ClipboardHistoryEntry>? NewGroupRequested { get; init; }

    /// <summary>
    /// Deletes the entry through the host's guarded flow (delete
    /// protection + confirmation). Without it the menu falls back to
    /// a direct service removal.
    /// </summary>
    public Action<ClipboardHistoryEntry>? DeleteRequested { get; init; }

    /// <summary>Opens the save dialog and writes the entry's image out to a file.</summary>
    public Action<ClipboardHistoryEntry>? SaveImageRequested { get; init; }
}

/// <summary>
/// Builds the per-entry context menu shared by the history panel and
/// the desktop card (both render the one shared list view). The item
/// set follows EcoPaste's four groups — paste/copy forms, the
/// entry's own marks and filing, the open/save actions its type
/// supports, and delete — with availability computed from the entry
/// (see <see cref="AvailabilityOf"/>): a text-only action never shows
/// on an image, a path action never shows on text, and an entry the
/// delete protection covers shows its 删除 disabled. State changes
/// go through the service, which raises HistoryChanged, so every
/// open face refreshes.
/// </summary>
internal static class ClipboardEntryMenu
{
    /// <summary>What one entry's menu may offer, computed once per build from the entry alone.</summary>
    private sealed record Availability(
        bool HasPlainText,
        bool IsLink,
        bool IsEmail,
        bool IsImage,
        bool IsFiles);

    private static Availability AvailabilityOf(ClipboardHistoryEntry entry)
    {
        var plainText = ClipboardHistoryRules.PlainTextFor(entry);
        return new Availability(
            HasPlainText: plainText is not null,
            IsLink: ClipboardHistoryRules.IsUrlText(entry.Text),
            IsEmail: LooksLikeEmail(entry.Text),
            IsImage: entry.Kind == ClipboardHistoryEntryKind.Image,
            IsFiles: entry.Kind == ClipboardHistoryEntryKind.Files && entry.FilePaths.Count > 0);
    }

    /// <summary>
    /// Lightweight email shape for the 发送邮件 menu gate: the whole
    /// text is one address and nothing else. Deliberately a menu-time
    /// check only — no subtype is stored on the entry.
    /// </summary>
    private static bool LooksLikeEmail(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var trimmed = text.Trim();
        if (trimmed.Any(char.IsWhiteSpace) || trimmed.Count(c => c == '@') != 1)
        {
            return false;
        }
        try
        {
            return new System.Net.Mail.MailAddress(trimmed).Address == trimmed;
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            return false;
        }
    }

    private static void OpenExternal(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is Win32Exception
            or InvalidOperationException
            or IOException)
        {
            // No handler is registered for the scheme, or the shell
            // refused; the menu pick simply does nothing.
        }
    }

    internal static ContextMenu Build(
        ClipboardHistoryService service,
        ClipboardHistoryEntry entry,
        ClipboardEntryMenuActions? actions = null)
    {
        actions ??= new ClipboardEntryMenuActions();
        var availability = AvailabilityOf(entry);
        var menu = new ContextMenu();

        var previewItem = new MenuItem
        {
            Header = "预览",
            IsEnabled = actions.PreviewRequested is not null
        };
        previewItem.Click += (_, _) => actions.PreviewRequested?.Invoke(entry);
        menu.Items.Add(previewItem);

        menu.Items.Add(new Separator());

        var pasteItem = new MenuItem { Header = "粘贴" };
        pasteItem.Click += (_, _) =>
        {
            // The shared pick order: write back, let the host
            // close, then send the paste keys.
            service.Repaste(entry);
            actions.AfterPaste?.Invoke();
            service.PasteToLastExternalWindow();
        };
        menu.Items.Add(pasteItem);

        var copyItem = new MenuItem { Header = "复制" };
        copyItem.Click += (_, _) => service.Repaste(entry);
        menu.Items.Add(copyItem);

        if (availability.HasPlainText)
        {
            var copyPlainItem = new MenuItem { Header = "复制为纯文本" };
            copyPlainItem.Click += (_, _) => service.RepastePlainText(entry);
            menu.Items.Add(copyPlainItem);

            var plainItem = new MenuItem { Header = "以纯文本粘贴" };
            plainItem.Click += (_, _) =>
            {
                if (service.RepastePlainText(entry))
                {
                    actions.AfterPaste?.Invoke();
                    service.PasteToLastExternalWindow();
                }
            };
            menu.Items.Add(plainItem);
        }

        if (availability.IsFiles)
        {
            // For a file entry, pasting as plain text IS pasting the
            // paths — the dedicated item names it the way the owner
            // looks for it.
            var pathItem = new MenuItem { Header = "粘贴为路径" };
            pathItem.Click += (_, _) =>
            {
                if (service.RepastePlainText(entry))
                {
                    actions.AfterPaste?.Invoke();
                    service.PasteToLastExternalWindow();
                }
            };
            menu.Items.Add(pathItem);
        }

        menu.Items.Add(new Separator());

        var pinItem = new MenuItem { Header = entry.IsPinned ? "取消置顶" : "置顶" };
        pinItem.Click += (_, _) => service.SetPinned(entry, !entry.IsPinned);
        menu.Items.Add(pinItem);

        var favoriteItem = new MenuItem { Header = entry.IsFavorite ? "取消收藏" : "收藏" };
        favoriteItem.Click += (_, _) => service.SetFavorite(entry, !entry.IsFavorite);
        menu.Items.Add(favoriteItem);

        var noteItem = new MenuItem
        {
            Header = "备注…",
            IsEnabled = actions.NoteEditRequested is not null
        };
        noteItem.Click += (_, _) => actions.NoteEditRequested?.Invoke(entry);
        menu.Items.Add(noteItem);

        var groupItem = new MenuItem { Header = "移动到分组" };
        var noneItem = new MenuItem
        {
            Header = "无分组",
            IsCheckable = true,
            IsChecked = string.IsNullOrWhiteSpace(entry.GroupName)
        };
        noneItem.Click += (_, _) => service.SetGroup(entry, null);
        groupItem.Items.Add(noneItem);
        foreach (var group in service.Groups)
        {
            var captured = group;
            var item = new MenuItem
            {
                Header = group,
                IsCheckable = true,
                IsChecked = string.Equals(entry.GroupName, group, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) => service.SetGroup(entry, captured);
            groupItem.Items.Add(item);
        }
        groupItem.Items.Add(new Separator());
        var newGroupItem = new MenuItem
        {
            Header = "新建分组…",
            IsEnabled = actions.NewGroupRequested is not null
        };
        newGroupItem.Click += (_, _) => actions.NewGroupRequested?.Invoke(entry);
        groupItem.Items.Add(newGroupItem);
        menu.Items.Add(groupItem);

        if (availability.IsLink || availability.IsEmail || availability.IsImage || availability.IsFiles)
        {
            menu.Items.Add(new Separator());

            if (availability.IsLink)
            {
                var linkItem = new MenuItem { Header = "打开链接" };
                linkItem.Click += (_, _) => OpenExternal(entry.Text!.Trim());
                menu.Items.Add(linkItem);
            }

            if (availability.IsEmail)
            {
                var mailItem = new MenuItem { Header = "发送邮件" };
                mailItem.Click += (_, _) => OpenExternal("mailto:" + entry.Text!.Trim());
                menu.Items.Add(mailItem);
            }

            if (availability.IsImage)
            {
                var saveItem = new MenuItem
                {
                    Header = "图片另存为…",
                    IsEnabled = actions.SaveImageRequested is not null
                };
                saveItem.Click += (_, _) => actions.SaveImageRequested?.Invoke(entry);
                menu.Items.Add(saveItem);
            }

            if (availability.IsFiles)
            {
                var revealItem = new MenuItem { Header = "在资源管理器中显示" };
                revealItem.Click += (_, _) => OpenExternal(
                    new ProcessStartInfo("explorer.exe", $"/select,\"{entry.FilePaths[0]}\"")
                    {
                        UseShellExecute = true
                    });
                menu.Items.Add(revealItem);
            }
        }

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem
        {
            Header = "删除",
            // The graded delete protection: favourites and pins are
            // not deletable by hand until the owner allows it in
            // settings — the item shows, disabled, so the protection
            // is visible rather than mysterious.
            IsEnabled = service.CanDelete(entry)
        };
        deleteItem.Click += (_, _) =>
        {
            if (actions.DeleteRequested is not null)
            {
                actions.DeleteRequested(entry);
            }
            else
            {
                service.Remove(entry);
            }
        };
        menu.Items.Add(deleteItem);

        return menu;
    }

    private static void OpenExternal(ProcessStartInfo startInfo)
    {
        try
        {
            Process.Start(startInfo);
        }
        catch (Exception exception) when (exception is Win32Exception
            or InvalidOperationException
            or IOException)
        {
            // The shell refused; the menu pick simply does nothing.
        }
    }
}
