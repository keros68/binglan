using System.Runtime.InteropServices;
using BingLan.Core.Services;

namespace BingLan.App.Services;

/// <summary>
/// Live access to the machine's audio endpoints — render (output) and
/// capture (input) alike — through the Windows Core Audio APIs (MMDevice)
/// plus the policy interface that sets the default device. Nothing about
/// any specific machine is stored: endpoints are enumerated fresh on
/// every read, and endpoint add/remove/default changes arrive through
/// IMMNotificationClient, so the audio-switch card never polls and never
/// shows a device that is already gone.
///
/// Every call fails quietly (empty list / null / false): a broken audio
/// stack must never take the card — or the app — down with it.
/// </summary>
public sealed class AudioDeviceService
{
    public static AudioDeviceService Shared { get; } = new();

    private readonly object _gate = new();
    private IMMDeviceEnumerator? _enumerator;
    private NotificationClient? _notificationClient;

    /// <summary>
    /// Raised when endpoints appear/vanish or the default device changes.
    /// Arrives on a COM callback thread — subscribers must marshal to
    /// their UI thread themselves.
    /// </summary>
    public event EventHandler? DevicesChanged;

    private AudioDeviceService()
    {
    }

    /// <summary>All currently active endpoints of one flow, in system order.</summary>
    public IReadOnlyList<AudioEndpointInfo> GetActiveDevices(EDataFlow flow)
    {
        try
        {
            var enumerator = EnsureEnumerator();
            if (enumerator is null)
            {
                return [];
            }

            var hr = enumerator.EnumAudioEndpoints(
                flow, DeviceState.Active, out var collection);
            if (hr < 0 || collection == IntPtr.Zero)
            {
                return [];
            }

            try
            {
                if (CollectionGetCount(collection, out var count) < 0)
                {
                    return [];
                }
                var devices = new List<AudioEndpointInfo>((int)count);
                for (uint i = 0; i < count; i++)
                {
                    if (CollectionItem(collection, i, out var devicePointer) < 0
                        || devicePointer == IntPtr.Zero)
                    {
                        continue;
                    }
                    try
                    {
                        var device = (IMMDevice)Marshal.GetObjectForIUnknown(devicePointer);
                        try
                        {
                            if (device.GetId(out var id) < 0 || string.IsNullOrEmpty(id))
                            {
                                continue;
                            }
                            devices.Add(new AudioEndpointInfo(id, ReadFriendlyName(device, id)));
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(device);
                        }
                    }
                    finally
                    {
                        Marshal.Release(devicePointer);
                    }
                }
                return devices;
            }
            finally
            {
                Marshal.Release(collection);
            }
        }
        catch
        {
            return [];
        }
    }

    /// <summary>The current default endpoint id of one flow (multimedia role), or null.</summary>
    public string? GetDefaultDeviceId(EDataFlow flow)
    {
        try
        {
            var enumerator = EnsureEnumerator();
            if (enumerator is null)
            {
                return null;
            }
            var hr = enumerator.GetDefaultAudioEndpoint(
                flow, ERole.Multimedia, out var device);
            if (hr < 0 || device is null)
            {
                return null;
            }
            try
            {
                return device.GetId(out var id) >= 0 ? id : null;
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Makes the given endpoint the default for all three roles
    /// (console, multimedia, communications), which is what the Windows
    /// sound settings do when a user picks a default device. Works for
    /// capture endpoints exactly as for render endpoints.
    /// </summary>
    public bool TrySetDefault(string deviceId)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigClient();
            try
            {
                var ok = policy.SetDefaultEndpoint(deviceId, ERole.Console) >= 0;
                ok &= policy.SetDefaultEndpoint(deviceId, ERole.Multimedia) >= 0;
                ok &= policy.SetDefaultEndpoint(deviceId, ERole.Communications) >= 0;
                return ok;
            }
            finally
            {
                Marshal.ReleaseComObject(policy);
            }
        }
        catch
        {
            return false;
        }
    }

    private IMMDeviceEnumerator? EnsureEnumerator()
    {
        lock (_gate)
        {
            if (_enumerator is not null)
            {
                return _enumerator;
            }
            try
            {
                _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            }
            catch
            {
                _enumerator = null;
                return null;
            }

            // Live refresh is a bonus on top of enumeration: if registering
            // the callback fails, the card still lists and switches devices
            // (it re-reads them on every click and appearance) instead of
            // going blank.
            try
            {
                _notificationClient = new NotificationClient(() =>
                    DevicesChanged?.Invoke(this, EventArgs.Empty));
                _enumerator.RegisterEndpointNotificationCallback(_notificationClient);
            }
            catch
            {
                _notificationClient = null;
            }
            return _enumerator;
        }
    }

    private static string ReadFriendlyName(IMMDevice device, string fallback)
    {
        try
        {
            if (device.OpenPropertyStore(StorageAccessMode.Read, out var store) < 0 || store is null)
            {
                return fallback;
            }
            try
            {
                var key = new PropertyKey
                {
                    FormatId = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
                    PropertyId = 14 // PKEY_Device_FriendlyName
                };
                if (store.GetValue(ref key, out var value) < 0)
                {
                    return fallback;
                }
                try
                {
                    return value.VariantType == 31 && value.Pointer != IntPtr.Zero
                        ? Marshal.PtrToStringUni(value.Pointer) ?? fallback
                        : fallback;
                }
                finally
                {
                    PropVariantClear(ref value);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }
        catch
        {
            return fallback;
        }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant variant);

    // The collection object returned by EnumAudioEndpoints is alive and
    // well, but on current Windows builds it refuses a QueryInterface for
    // the documented IMMDeviceCollection IID (E_NOINTERFACE), which makes
    // the typed stub throw InvalidCastException before any call lands.
    // Its vtable is the standard one, though — GetCount is slot 3 and
    // Item slot 4, right behind IUnknown — so walk it directly. Verified
    // against the raw vtable on a live machine (count and item ids read
    // back correctly) before adopting this route.
    private static unsafe int CollectionGetCount(IntPtr collection, out uint count)
    {
        var vtable = Marshal.ReadIntPtr(collection);
        var getCount = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)
            Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size);
        return getCount(collection, out count);
    }

    private static unsafe int CollectionItem(IntPtr collection, uint index, out IntPtr device)
    {
        var vtable = Marshal.ReadIntPtr(collection);
        var item = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)
            Marshal.ReadIntPtr(vtable, 4 * IntPtr.Size);
        return item(collection, index, out device);
    }

    // ------------------------------------------------------------------
    // Core Audio COM declarations (MMDevice + policy config). These are
    // the long-stable interfaces every Windows audio tool builds on;
    // IPolicyConfig itself is undocumented but unchanged since Vista.

    public enum EDataFlow
    {
        Render = 0,
        Capture = 1
    }

    public enum ERole
    {
        Console = 0,
        Multimedia = 1,
        Communications = 2
    }

    private static class DeviceState
    {
        public const uint Active = 0x1;
    }

    private enum StorageAccessMode
    {
        Read = 0
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom
    {
    }

    [ComImport]
    [Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClient
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        // The collection comes back as a raw pointer on purpose: see
        // CollectionGetCount for why the typed collection cannot be used.
        [PreserveSig]
        int EnumAudioEndpoints(EDataFlow flow, uint stateMask, out IntPtr devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow flow, ERole role, out IMMDevice device);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(IMMNotificationClient client);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, out IntPtr interfacePointer);

        [PreserveSig]
        int OpenPropertyStore(StorageAccessMode access, out IPropertyStore properties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);

        [PreserveSig]
        int GetState(out uint state);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int GetAt(uint index, out PropertyKey key);

        [PreserveSig]
        int GetValue(ref PropertyKey key, out PropVariant value);

        [PreserveSig]
        int SetValue(ref PropertyKey key, ref PropVariant value);

        [PreserveSig]
        int Commit();
    }

    // Public on purpose: the runtime can only hand a COM-callable wrapper
    // for the callback to Windows when the interface is public.
    [ComImport]
    [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMNotificationClient
    {
        [PreserveSig]
        int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, uint newState);

        [PreserveSig]
        int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string deviceId);

        [PreserveSig]
        int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);

        [PreserveSig]
        int OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string? defaultDeviceId);

        [PreserveSig]
        int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, PropertyKey key);
    }

    private sealed class NotificationClient(Action onChange) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string deviceId, uint newState)
        {
            onChange();
            return 0;
        }

        public int OnDeviceAdded(string deviceId)
        {
            onChange();
            return 0;
        }

        public int OnDeviceRemoved(string deviceId)
        {
            onChange();
            return 0;
        }

        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
        {
            // Both flows matter: the card shows the output default on its
            // top row and the input default on its bottom row.
            onChange();
            return 0;
        }

        public int OnPropertyValueChanged(string deviceId, PropertyKey key) => 0;
    }

    [ComImport]
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        // Only SetDefaultEndpoint is called; the earlier slots exist so
        // the vtable offsets line up. Signatures use IntPtr throughout.
        [PreserveSig]
        int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, out IntPtr format);

        [PreserveSig]
        int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool isDefault, out IntPtr format);

        [PreserveSig]
        int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId);

        [PreserveSig]
        int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr endpointFormat, IntPtr mixFormat);

        [PreserveSig]
        int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool isDefault, out long defaultPeriod, out long minimumPeriod);

        [PreserveSig]
        int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ref long period);

        [PreserveSig]
        int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr mode);

        [PreserveSig]
        int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr mode);

        [PreserveSig]
        int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ref PropertyKey key, out PropVariant value);

        [PreserveSig]
        int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ref PropertyKey key, ref PropVariant value);

        [PreserveSig]
        int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ERole role);

        [PreserveSig]
        int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool visible);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort VariantType;
        private readonly ushort _reserved1;
        private readonly ushort _reserved2;
        private readonly ushort _reserved3;
        public IntPtr Pointer;
        private readonly IntPtr _pointer2;
    }
}
