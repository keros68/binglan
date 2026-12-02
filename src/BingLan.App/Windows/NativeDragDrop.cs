using System.Runtime.InteropServices;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace BingLan.App.Windows;

/// <summary>
/// Starts an OLE drag for a payload that rides in a
/// System.Windows.Forms.DataObject (see <see cref="ClipboardDragData"/>
/// for why the shell is WinForms). This exists because WPF's
/// DragDrop.DoDragDrop cannot carry that shell: its implementation
/// only accepts a System.Windows.DataObject, and any other object is
/// re-wrapped via new DataObject(data) — stored as a single payload
/// under the object's type name, so none of the real formats would
/// ever reach OLE. The thinnest sound alternative is ole32's own
/// DoDragDrop with the WinForms object (a full ComTypes IDataObject)
/// plus the minimal drop source below, whose behavior mirrors WPF's
/// built-in OleDragSource defaults: Esc cancels, releasing the left
/// button drops, and the system supplies the drag cursors.
/// </summary>
internal static class NativeDragDrop
{
    private const int MkLeftButton = 0x0001;
    private const int SOk = 0;
    private const int DragDropSDrop = 0x00040100;
    private const int DragDropSCancel = 0x00040101;
    private const int DragDropSUseDefaultCursors = 0x00040102;

    [ComImport]
    [Guid("00000121-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleDropSource
    {
        [PreserveSig]
        int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escapePressed, int keyState);

        [PreserveSig]
        int GiveFeedback(int effect);
    }

    private sealed class DropSource : IOleDropSource
    {
        // Drag-lifecycle diagnostics (fifth round): QueryContinueDrag
        // and GiveFeedback are the only windows the source gets into
        // what the target under the cursor decided — GiveFeedback's
        // effect is the target's chosen effect (0 = refusing). Log
        // transitions only, so a hovering drag does not flood the log.
        private int _lastContinue = int.MinValue;
        private int _lastEffect = int.MinValue;

        public int QueryContinueDrag(bool escapePressed, int keyState)
        {
            var result = escapePressed
                ? DragDropSCancel
                : (keyState & MkLeftButton) == 0 ? DragDropSDrop : SOk;
            if (result != _lastContinue)
            {
                _lastContinue = result;
            }
            return result;
        }

        public int GiveFeedback(int effect)
        {
            if (effect != _lastEffect)
            {
                _lastEffect = effect;
            }
            return DragDropSUseDefaultCursors;
        }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int DoDragDrop(
        ComDataObject dataObject,
        IOleDropSource dropSource,
        int allowedEffects,
        out int finalEffect);

    /// <summary>
    /// Runs the drag with Copy as the only allowed effect, like the
    /// WPF call this replaces, and keeps its failure contract: a hard
    /// OLE failure surfaces as an ExternalException for the caller's
    /// existing catch, a completed or cancelled drag simply returns
    /// the resulting effect.
    /// </summary>
    internal static System.Windows.DragDropEffects DoDragDrop(System.Windows.Forms.DataObject data) =>
        DoDragDrop((ComDataObject)data);

    /// <summary>
    /// The same native drag for a hand-written COM data object
    /// (<see cref="NativeTextDataObject"/>, the text-family payload):
    /// ole32 does not care which IDataObject implementation it is
    /// handed, and neither does the drop source.
    /// </summary>
    internal static System.Windows.DragDropEffects DoDragDrop(ComDataObject data)
    {
        var hr = DoDragDrop(
            data,
            new DropSource(),
            (int)System.Windows.DragDropEffects.Copy,
            out var effect);
        if (hr < 0)
        {
            throw new ExternalException($"OLE DoDragDrop failed (HRESULT 0x{hr:X8}).");
        }
        return (System.Windows.DragDropEffects)effect;
    }
}
