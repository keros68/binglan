using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using BingLan.App.Services;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

/// <summary>
/// Assembles the drag-out payload for one history entry, shared by the
/// history panel and the desktop card: text travels as plain strings
/// (see <see cref="SetTextFormats"/>), rich entries also carry their
/// original HTML/RTF form so a receiving editor keeps the formatting,
/// images travel as a bitmap (the fullest copy available) plus the
/// original PNG as a file drop when one is on disk, and file entries
/// travel as the copied paths themselves.
///
/// The shell is a System.Windows.Forms.DataObject, not the WPF one.
/// A/B-tested on the owner's machine: the very same drag, carrying the
/// very same strings, is served fine to a WPF drop target and to the
/// legacy RichEdit in WeChat, but strict modern targets (the Windows 11
/// Notepad, Chromium/Electron inputs) come away empty when the payload
/// rides in WPF's System.Windows.DataObject — its COM IDataObject
/// does not survive the stricter way those targets fetch data. The
/// WinForms DataObject is a complete native COM IDataObject with two
/// decades of interop mileage, and the identical payload in that shell
/// is accepted everywhere tested. Only the shell changed; every format
/// name (still the WPF DataFormats constants, so the strings are
/// byte-identical) and every payload is what it was. The drag itself
/// is started by <see cref="NativeDragDrop"/>, because WPF's
/// DragDrop.DoDragDrop cannot carry this shell (it re-wraps any
/// foreign object as a single payload under its type name).
/// A later round slimmed the text format set itself — UnicodeText
/// alone for plain entries, plus the one rich format for rich
/// entries — for the reasons <see cref="SetTextFormats"/>
/// documents; the shell and the launch path did not change again.
/// The fourth round split the text family out of this shell
/// entirely: Text / Html / Rtf entries now ride
/// <see cref="NativeTextDataObject"/>, a hand-written COM
/// IDataObject modeled on EcoPaste's (see
/// <see cref="BuildTextDataObject"/>), after the slimmed set was
/// refused by the strict targets in this shell too. This WinForms
/// shell remains the carrier for file and image entries only.
/// </summary>
internal static class ClipboardDragData
{
    /// <summary>
    /// Text is offered as UnicodeText only: a single CF_UNICODETEXT
    /// in the data object, no ANSI Text, no StringFormat.
    ///
    /// The payload itself is a plain managed string, not the byte
    /// streams batch 3 switched to: a managed string is the
    /// canonical servable type for the text formats — the data
    /// object marshals it to a fresh HGLOBAL on every OLE GetData
    /// call, so a target may probe the data object as often as it
    /// likes during DragOver and still get the full text at the
    /// drop. A MemoryStream stored under a text format only
    /// enumerates: serving it consumes it, so the repeated probes
    /// an editor makes while deciding the insertion effect drain
    /// it and later calls — the drop itself included — see an
    /// empty payload; targets refuse the drop or accept nothing,
    /// which is the owner's "text drag does nothing at all"
    /// report (file and image drags, which never used streams,
    /// were never affected). The premise behind the streams —
    /// that WPF renders a managed string lazily — was wrong: the
    /// string is held and marshaled on demand, every time.
    ///
    /// The format set is slimmed to one on a specific hypothesis,
    /// tested by this change and nothing else: the drag used to
    /// also offer ANSI Text and StringFormat (the latter a
    /// .NET-only format no native target ever asks for), and
    /// strict modern targets — the Windows 11 Notepad,
    /// Chromium/Electron inputs — still came away empty while
    /// lenient targets (a WPF drop inspector, WeChat's legacy
    /// RichEdit) took the very same drag fine, in both the WPF
    /// and the WinForms shell. EcoPaste's drag-out
    /// (EcoPasteHub/EcoPaste, src-tauri/src/drag_out/windows.rs;
    /// local research note eco-drag-research.md) puts exactly
    /// one format in its text data object — CF_UNICODETEXT —
    /// and is accepted by those same strict targets; its rich
    /// entries add only their own "HTML Format" or
    /// "Rich Text Format" beside it. This mirrors that shape:
    /// plain entries are UnicodeText alone, rich entries are
    /// UnicodeText plus their one rich format (see the Html/Rtf
    /// branches in <see cref="Build"/>). If the strict targets
    /// still refuse the slim set, the format list stands
    /// exonerated and the remaining suspect is the data
    /// object's COM implementation itself.
    /// </summary>
    private static void SetTextFormats(System.Windows.Forms.DataObject data, string text)
    {
        data.SetData(DataFormats.UnicodeText, text);
    }

    internal static System.Windows.Forms.DataObject Build(ClipboardHistoryService service, ClipboardHistoryEntry entry)
    {
        var data = new System.Windows.Forms.DataObject();
        switch (entry.Kind)
        {
            case ClipboardHistoryEntryKind.Files:
                if (entry.FilePaths.Count > 0)
                {
                    data.SetData(DataFormats.FileDrop, entry.FilePaths.ToArray());
                }
                break;

            case ClipboardHistoryEntryKind.Image:
            {
                var image = service.LoadBestImage(entry);
                if (image is not null)
                {
                    data.SetImage(ToDrawingBitmap(image));
                }
                var path = service.OriginalImagePath(entry);
                if (path is not null)
                {
                    data.SetData(DataFormats.FileDrop, new[] { path });
                }
                if (image is null && path is null)
                {
                    // Nothing pictorial survived; the label is better
                    // than an empty drag.
                    SetTextFormats(data, entry.Preview);
                }
                break;
            }

            case ClipboardHistoryEntryKind.Html:
                // UnicodeText first, then the entry's one rich
                // format ("HTML Format", RichContent as stored,
                // CF_HTML header included) — the slim set
                // SetTextFormats documents.
                SetTextFormats(data, entry.Text ?? entry.Preview);
                if (!string.IsNullOrWhiteSpace(entry.RichContent))
                {
                    data.SetData(DataFormats.Html, entry.RichContent);
                }
                break;

            case ClipboardHistoryEntryKind.Rtf:
                // Same slim shape as Html: UnicodeText plus
                // "Rich Text Format" only.
                SetTextFormats(data, entry.Text ?? entry.Preview);
                if (!string.IsNullOrWhiteSpace(entry.RichContent))
                {
                    data.SetData(DataFormats.Rtf, entry.RichContent);
                }
                break;

            default:
                SetTextFormats(data, entry.Text ?? entry.Preview);
                break;
        }
        return data;
    }

    /// <summary>
    /// The text-family payload (Text / Html / Rtf entries) in the
    /// hand-written COM shell, <see cref="NativeTextDataObject"/> —
    /// the fourth drag-out round. The WinForms shell below still
    /// carries file and image entries, which no target ever refused;
    /// text entries stopped riding it after the slimmed format set
    /// was refused by the same strict targets in that shell too,
    /// leaving the data object's COM implementation itself as the
    /// only structural difference from EcoPaste's accepted drag.
    /// RichContent crosses exactly as stored (CF_HTML header
    /// included), like the WinForms branch has always passed it.
    /// </summary>
    internal static System.Runtime.InteropServices.ComTypes.IDataObject BuildTextDataObject(ClipboardHistoryEntry entry)
    {
        var text = entry.Text ?? entry.Preview;
        return entry.Kind switch
        {
            ClipboardHistoryEntryKind.Html => new NativeTextDataObject(
                text,
                string.IsNullOrWhiteSpace(entry.RichContent) ? null : entry.RichContent,
                null),
            ClipboardHistoryEntryKind.Rtf => new NativeTextDataObject(
                text,
                null,
                string.IsNullOrWhiteSpace(entry.RichContent) ? null : entry.RichContent),
            _ => new NativeTextDataObject(text, null, null),
        };
    }

    /// <summary>
    /// The WPF shell took the BitmapSource as-is; the WinForms shell's
    /// SetImage wants a System.Drawing.Image, so the bitmap crosses
    /// over as PNG (lossless, alpha preserved) and is re-materialized
    /// as an independent copy the data object can serve for the whole
    /// drag. The copy is deliberately not disposed here: the data
    /// object holds the only reference and serves from it until the
    /// drag ends, after which it is collectable like any payload.
    /// </summary>
    private static System.Drawing.Bitmap ToDrawingBitmap(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        stream.Position = 0;
        using var decoded = new System.Drawing.Bitmap(stream);
        return new System.Drawing.Bitmap(decoded);
    }
}
