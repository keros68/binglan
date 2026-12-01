using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace BingLan.App.Windows;

/// <summary>
/// A hand-written COM IDataObject for text-family drag-out, modeled
/// method by method on EcoPaste's RichDataObject
/// (EcoPasteHub/EcoPaste, src-tauri/src/drag_out/windows.rs). It exists because three
/// framework shells in a row — WPF's DataObject, then the WinForms
/// DataObject with first three and then one text format — were all
/// refused by strict modern drop targets (the Windows 11 Notepad,
/// Chromium/Electron inputs) while lenient targets (WeChat's legacy
/// RichEdit, a WPF drop inspector) took the very same payload. The
/// one structural difference left was the data object's own COM
/// implementation, which a framework keeps out of our control; this
/// class takes it back:
///
/// - Formats: CF_UNICODETEXT only for plain entries; HTML entries add
///   "HTML Format" (the stored CF_HTML payload, header included),
///   RTF entries add "Rich Text Format". Nothing else — no ANSI
///   Text, no StringFormat, no Preferred DropEffect.
/// - QueryGetData answers S_OK only when the format is offered, the
///   requested tymed includes TYMED_HGLOBAL and the aspect is
///   DVASPECT_CONTENT; an unknown format or a wrong aspect gets
///   DV_E_FORMATETC, a tymed without HGLOBAL gets DV_E_TYMED.
/// - GetData allocates a brand-new HGLOBAL on every call and copies
///   the full payload into it, with pUnkForRelease null — a target
///   may probe during DragOver as often as it likes and the drop
///   itself still gets the complete bytes (the exact opposite of
///   the MemoryStream failure that emptied text drags in batch 3).
/// - EnumFormatEtc is the one deliberate deviation from Eco, which
///   returns E_NOTIMPL there: this class enumerates its formats
///   properly, so targets that walk the format list instead of
///   probing (the WPF family among them) keep working.
/// - GetDataHere is E_NOTIMPL; GetCanonicalFormatEtc zeroes the out
///   FORMATETC's ptd and returns E_NOTIMPL; SetData stores owned
///   HGLOBAL media and replays it from GetData (fifth round, Eco
///   parity — the drag-image helper does write its private formats
///   here, and the fourth round's E_NOTIMPL is a live suspect for
///   strict targets breaking off at DragEnter); the object also
///   implements IDataObjectAsyncCapability, the interface WinUI /
///   Chromium-class targets query before engaging; DAdvise and
///   EnumDAdvise return OLE_E_ADVISENOTSUPPORTED, and DUnadvise
///   is a no-op (the ComTypes surface gives it no return channel
///   for OLE_E_NOCONNECTION, and no advise can ever be live).
///
/// Rich payloads cross as UTF-8 bytes: CF_HTML is UTF-8 by
/// definition, and RTF payloads are ASCII-escaped by construction,
/// so UTF-8 reproduces their bytes exactly.
/// </summary>
/// <summary>
/// IDataObjectAsyncCapability (oleidl.h, IID 3D8B0590-F691-11D2-
/// 8EA9-006097DF5BD4): the interface modern targets — the Windows 11
/// Notepad's WinUI data-transfer bridge, Chromium/Electron drop
/// handlers, the new Outlook — query on a drag source before they
/// engage. A source that cannot be queried for it can be refused at
/// DragEnter without the target ever asking for a single format,
/// which is exactly the refusal pattern the drag COM log showed for
/// Notepad (zero target-side calls) while Win32 RichEdit (WordPad)
/// and WPF targets engaged and took the data. This payload is fully
/// materialized in memory, so the honest answers are: async mode
/// off, never in an async operation, Start/EndOperation succeed as
/// no-ops. Declaring the interface is what matters — the target's
/// QueryInterface must succeed.
/// </summary>
[ComImport]
[Guid("3D8B0590-F691-11D2-8EA9-006097DF5BD4")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDataObjectAsyncCapability
{
    [PreserveSig]
    int SetAsyncMode([MarshalAs(UnmanagedType.Bool)] bool doOpAsync);

    [PreserveSig]
    int GetAsyncMode([MarshalAs(UnmanagedType.Bool)] out bool isOpAsync);

    [PreserveSig]
    int StartOperation(object? bindCtxReserved);

    [PreserveSig]
    int InOperation([MarshalAs(UnmanagedType.Bool)] out bool inAsyncOp);

    [PreserveSig]
    int EndOperation(int result, object? bindCtxReserved, int effects);
}

internal sealed class NativeTextDataObject : ComTypes.IDataObject, IDataObjectAsyncCapability
{
    private const int SOk = 0;
    private const int ENotImpl = unchecked((int)0x80004001);
    private const int EOutOfMemory = unchecked((int)0x8007000E);
    private const int DvEFormatEtc = unchecked((int)0x80040064);
    private const int DvETymed = unchecked((int)0x80040069);
    private const int OleEAdviseNotSupported = unchecked((int)0x80040003);
    private const int OleENoConnection = unchecked((int)0x80040004);

    private const short CfUnicodeText = 13;

    private sealed record DragFormat(short FormatId, string Name, byte[] Data);

    private readonly IReadOnlyList<DragFormat> _formats;

    // Formats other components (the shell drag-image helper above
    // all) write into the data object through SetData during a drag:
    // DragImageBits, DragWindow, IsShowingLayered and friends. Eco
    // implements SetData for exactly this and replays the stored
    // bytes from GetData; the fourth round threw E_NOTIMPL there,
    // which can break the helper's handshake with strict targets.
    // Stored as deep copies (an HGLOBAL handed over with release is
    // consumed and released here), served back as a fresh HGLOBAL on
    // every GetData, same as Eco.
    private readonly List<DragFormat> _extras = new();
    private readonly object _extrasGate = new();

    internal NativeTextDataObject(string plainText, string? htmlPayload, string? rtfPayload)
    {
        var formats = new List<DragFormat>
        {
            // CF_UNICODETEXT is UTF-16LE with a terminating NUL,
            // served whole on every GetData call.
            new(CfUnicodeText, "CF_UNICODETEXT", Encoding.Unicode.GetBytes((plainText ?? string.Empty) + '\0')),
        };
        if (!string.IsNullOrWhiteSpace(htmlPayload))
        {
            formats.Add(new DragFormat(
                RegisteredFormat(DataFormats.Html),
                DataFormats.Html,
                Encoding.UTF8.GetBytes(htmlPayload)));
        }
        if (!string.IsNullOrWhiteSpace(rtfPayload))
        {
            formats.Add(new DragFormat(
                RegisteredFormat(DataFormats.Rtf),
                DataFormats.Rtf,
                Encoding.UTF8.GetBytes(rtfPayload)));
        }
        _formats = formats;
    }

    // ---- format support ---------------------------------------------

    private DragFormat? Find(short formatId) =>
        _formats.FirstOrDefault(f => f.FormatId == formatId);

    private DragFormat? FindExtra(short formatId)
    {
        lock (_extrasGate)
        {
            return _extras.FirstOrDefault(f => f.FormatId == formatId);
        }
    }

    private DragFormat? FindAny(short formatId) => Find(formatId) ?? FindExtra(formatId);

    private string Describe(short formatId) =>
        Find(formatId)?.Name ?? formatId switch
        {
            CfUnicodeText => "CF_UNICODETEXT",
            1 => "CF_TEXT",
            _ => "?",
        };

    /// <summary>
    /// The shared support verdict behind QueryGetData and GetData:
    /// returns the payload to serve, or the HRESULT that refuses the
    /// FORMATETC, in Eco's order — format first, then aspect, then
    /// tymed.
    /// </summary>
    private (DragFormat? Format, int HResult) CheckSupport(ref ComTypes.FORMATETC format)
    {
        var payload = FindAny(format.cfFormat);
        if (payload is null || format.dwAspect != ComTypes.DVASPECT.DVASPECT_CONTENT)
        {
            return (null, DvEFormatEtc);
        }
        if ((format.tymed & ComTypes.TYMED.TYMED_HGLOBAL) == 0)
        {
            return (null, DvETymed);
        }
        return (payload, SOk);
    }

    private static string HResultName(int hr) => hr switch
    {
        SOk => "S_OK",
        ENotImpl => "E_NOTIMPL",
        DvEFormatEtc => "DV_E_FORMATETC",
        DvETymed => "DV_E_TYMED",
        OleEAdviseNotSupported => "OLE_E_ADVISENOTSUPPORTED",
        OleENoConnection => "OLE_E_NOCONNECTION",
        EOutOfMemory => "E_OUTOFMEMORY",
        _ => $"0x{hr:X8}",
    };

    // ---- IDataObject -------------------------------------------------

    public int QueryGetData(ref ComTypes.FORMATETC format)
    {
        var (_, hr) = CheckSupport(ref format);
        return hr;
    }

    public void GetData(ref ComTypes.FORMATETC format, out ComTypes.STGMEDIUM medium)
    {
        medium = default;
        var (payload, hr) = CheckSupport(ref format);
        if (payload is null)
        {
            // ComTypes.IDataObject.GetData returns void: the HRESULT
            // reaches the native caller as the exception's HResult.
            throw new COMException($"GetData refused the FORMATETC ({HResultName(hr)}).", hr);
        }

        var handle = GlobalAlloc(GmemFixed, (UIntPtr)payload.Data.Length);
        if (handle == IntPtr.Zero)
        {
            throw new COMException("GetData could not allocate the HGLOBAL.", EOutOfMemory);
        }
        Marshal.Copy(payload.Data, 0, handle, payload.Data.Length);
        medium.tymed = ComTypes.TYMED.TYMED_HGLOBAL;
        medium.unionmember = handle;
        medium.pUnkForRelease = null;
    }

    public void GetDataHere(ref ComTypes.FORMATETC format, ref ComTypes.STGMEDIUM medium)
    {
        throw new COMException("GetDataHere is not implemented.", ENotImpl);
    }

    public int GetCanonicalFormatEtc(ref ComTypes.FORMATETC formatIn, out ComTypes.FORMATETC formatOut)
    {
        formatOut = default;
        formatOut.ptd = IntPtr.Zero;
        return ENotImpl;
    }

    // SetData, Eco parity (fifth round): the shell drag-image helper
    // stores its private formats (DragImageBits, DragWindow,
    // IsShowingLayered, DropDescription, ...) in the data object and
    // expects them back from GetData while the drag runs. The fourth
    // round threw E_NOTIMPL here — a live suspect for strict targets
    // breaking off at DragEnter. Like Eco: only HGLOBAL media we are
    // handed ownership of (release) are stored, as a deep copy, the
    // medium is released, and a same-format entry replaces the old
    // one. Anything else is refused with E_NOTIMPL, also like Eco.
    public void SetData(ref ComTypes.FORMATETC formatIn, ref ComTypes.STGMEDIUM medium, bool release)
    {
        var formatId = formatIn.cfFormat;
        if (!release || medium.tymed != ComTypes.TYMED.TYMED_HGLOBAL || medium.unionmember == IntPtr.Zero)
        {
            throw new COMException("SetData only stores owned HGLOBAL media.", ENotImpl);
        }
        var size = (int)GlobalSize(medium.unionmember);
        var bytes = new byte[size];
        if (size > 0)
        {
            var ptr = GlobalLock(medium.unionmember);
            if (ptr == IntPtr.Zero)
            {
                throw new COMException("SetData could not lock the HGLOBAL.", EOutOfMemory);
            }
            try
            {
                Marshal.Copy(ptr, bytes, 0, size);
            }
            finally
            {
                GlobalUnlock(medium.unionmember);
            }
        }
        lock (_extrasGate)
        {
            _extras.RemoveAll(f => f.FormatId == formatId);
            _extras.Add(new DragFormat(formatId, Describe(formatId), bytes));
        }
        ReleaseStgMedium(ref medium);
    }

    // ---- IDataObjectAsyncCapability -----------------------------------
    // The payload is fully materialized, so there is never an async
    // operation to run: async mode stays off, Start/EndOperation are
    // logged no-ops. What matters is that QueryInterface for this
    // interface succeeds at all (see the interface's own summary).

    public int SetAsyncMode(bool doOpAsync)
    {
        return SOk;
    }

    public int GetAsyncMode(out bool isOpAsync)
    {
        isOpAsync = false;
        return SOk;
    }

    public int StartOperation(object? bindCtxReserved)
    {
        return SOk;
    }

    public int InOperation(out bool inAsyncOp)
    {
        inAsyncOp = false;
        return SOk;
    }

    public int EndOperation(int result, object? bindCtxReserved, int effects)
    {
        return SOk;
    }

    public ComTypes.IEnumFORMATETC EnumFormatEtc(ComTypes.DATADIR direction)
    {
        if (direction != ComTypes.DATADIR.DATADIR_GET)
        {
            throw new COMException("EnumFormatEtc only serves DATADIR_GET.", ENotImpl);
        }
        return new FormatEnumerator(_formats
            .Select(f => new ComTypes.FORMATETC
            {
                cfFormat = f.FormatId,
                ptd = IntPtr.Zero,
                dwAspect = ComTypes.DVASPECT.DVASPECT_CONTENT,
                lindex = -1,
                tymed = ComTypes.TYMED.TYMED_HGLOBAL,
            })
            .ToArray());
    }

    public int DAdvise(ref ComTypes.FORMATETC pFormatetc, ComTypes.ADVF advf, ComTypes.IAdviseSink adviseSink, out int connection)
    {
        connection = 0;
        return OleEAdviseNotSupported;
    }

    // The ComTypes surface declares DUnadvise void — it has no
    // channel for OLE_E_NOCONNECTION, and since DAdvise never
    // succeeds there is never a live connection to tear down, so
    // this is a deliberate no-op.
    public void DUnadvise(int connection)
    {
    }

    public int EnumDAdvise(out ComTypes.IEnumSTATDATA enumAdvise)
    {
        enumAdvise = null!;
        return OleEAdviseNotSupported;
    }

    // ---- native plumbing ------------------------------------------------

    private const uint GmemFixed = 0x0000;

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern UIntPtr GlobalSize(IntPtr handle);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr handle);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr handle);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void ReleaseStgMedium(ref ComTypes.STGMEDIUM medium);

    /// <summary>
    /// The clipboard-format id for a registered name ("HTML Format",
    /// "Rich Text Format"), the same RegisterClipboardFormat call
    /// Eco makes; the shell hands the same id back for a name all
    /// session, so no cache is kept.
    /// </summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterClipboardFormatW(string format);

    private static short RegisteredFormat(string name) => (short)RegisterClipboardFormatW(name);

    // ---- format enumerator ---------------------------------------------

    /// <summary>
    /// A plain array-backed IEnumFORMATETC over the offered formats —
    /// the piece Eco skips (E_NOTIMPL) and this class deliberately
    /// implements, so enumerating targets keep working.
    /// </summary>
    private sealed class FormatEnumerator : ComTypes.IEnumFORMATETC
    {
        private readonly ComTypes.FORMATETC[] _formats;
        private int _index;

        internal FormatEnumerator(ComTypes.FORMATETC[] formats) => _formats = formats;

        public int Next(int celt, ComTypes.FORMATETC[] rgelt, int[] pceltFetched)
        {
            var fetched = 0;
            while (fetched < celt && _index < _formats.Length)
            {
                rgelt[fetched] = _formats[_index];
                _index++;
                fetched++;
            }
            if (pceltFetched is not null && pceltFetched.Length > 0)
            {
                pceltFetched[0] = fetched;
            }
            return fetched == celt ? SOk : 1; // S_FALSE
        }

        public int Skip(int celt)
        {
            if (_index + celt <= _formats.Length)
            {
                _index += celt;
                return SOk;
            }
            _index = _formats.Length;
            return 1; // S_FALSE: fewer than celt formats remained
        }

        public int Reset()
        {
            _index = 0;
            return SOk;
        }

        public void Clone(out ComTypes.IEnumFORMATETC newEnum) =>
            newEnum = new FormatEnumerator(_formats) { _index = _index };
    }
}
