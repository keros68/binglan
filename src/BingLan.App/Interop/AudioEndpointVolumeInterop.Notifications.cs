using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BingLan.App.Interop;

internal static partial class AudioEndpointVolumeInterop
{
    /// <summary>Listens while a sound surface is open. COM registration and cleanup stay off the UI thread.</summary>
    internal static IDisposable SubscribeChanges(Action changed) => new AudioChangeSubscription(changed);

    private sealed class AudioChangeSubscription : IDisposable
    {
        private readonly Action _changed;
        private readonly AutoResetEvent _wake = new(false);
        private int _disposed;
        private int _rebind = 1;

        internal AudioChangeSubscription(Action changed)
        {
            _changed = changed;
            var worker = new Thread(Run) { IsBackground = true, Name = "BingLan audio notifications" };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) Wake();
        }

        private void Signal(bool rebind)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (rebind) Interlocked.Exchange(ref _rebind, 1);
            Wake();
        }

        private void Wake()
        {
            try { _wake.Set(); }
            catch (ObjectDisposedException) { }
        }

        private void Run()
        {
            IMMDeviceEnumerator? enumerator = null;
            IAudioEndpointVolume? endpoint = null;
            var devices = new DeviceChanges(() => Signal(rebind: true));
            var volume = new VolumeChanges(() => Signal(rebind: false));
            var devicesRegistered = false;
            var volumeRegistered = false;
            try
            {
                enumerator = CreateEnumerator();
                if (enumerator is null) return;
                devicesRegistered = enumerator.RegisterEndpointNotificationCallback(devices) == 0;
                while (Volatile.Read(ref _disposed) == 0)
                {
                    if (Interlocked.Exchange(ref _rebind, 0) != 0)
                    {
                        Unbind();
                        if (enumerator.GetDefaultAudioEndpoint(Render, MultimediaRole, out var device) == 0 && device is not null)
                        {
                            try
                            {
                                var id = new Guid(EndpointInterfaceId);
                                if (device.Activate(ref id, ClsctxInprocServer, 0, out var activated) == 0)
                                {
                                    endpoint = activated as IAudioEndpointVolume;
                                    if (endpoint is not null)
                                        volumeRegistered = endpoint.RegisterControlChangeNotify(volume) == 0;
                                    else if (activated is not null)
                                        Marshal.ReleaseComObject(activated);
                                }
                            }
                            finally { Marshal.ReleaseComObject(device); }
                        }
                    }
                    if (Volatile.Read(ref _disposed) == 0) _changed();
                    _wake.WaitOne();
                }
            }
            catch (Exception exception) when (exception is COMException or InvalidComObjectException
                or InvalidCastException or InvalidOperationException)
            {
                Debug.WriteLine($"音量变化监听不可用：{exception}");
            }
            finally
            {
                // Callbacks only signal this worker. Unregistering from a callback can deadlock WASAPI.
                Unbind();
                if (enumerator is not null)
                {
                    try { if (devicesRegistered) _ = enumerator.UnregisterEndpointNotificationCallback(devices); }
                    catch (COMException) { }
                    finally { Marshal.ReleaseComObject(enumerator); }
                }
                _wake.Dispose();
                GC.KeepAlive(devices);
                GC.KeepAlive(volume);
            }

            void Unbind()
            {
                if (endpoint is null) return;
                try { if (volumeRegistered) _ = endpoint.UnregisterControlChangeNotify(volume); }
                catch (COMException) { }
                finally
                {
                    Marshal.ReleaseComObject(endpoint);
                    endpoint = null;
                    volumeRegistered = false;
                }
            }
        }
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, uint newState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDefaultDeviceChanged(int dataFlow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? deviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, PropertyKey key);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(nint notification);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class VolumeChanges(Action changed) : IAudioEndpointVolumeCallback
    {
        public int OnNotify(nint notification) { changed(); return 0; }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class DeviceChanges(Action changed) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string deviceId, uint newState) { changed(); return 0; }
        public int OnDeviceAdded(string deviceId) { changed(); return 0; }
        public int OnDeviceRemoved(string deviceId) { changed(); return 0; }
        public int OnDefaultDeviceChanged(int dataFlow, int role, string? deviceId)
        {
            if (dataFlow == Render && role == MultimediaRole) changed();
            return 0;
        }
        public int OnPropertyValueChanged(string deviceId, PropertyKey key) { changed(); return 0; }
    }
}
