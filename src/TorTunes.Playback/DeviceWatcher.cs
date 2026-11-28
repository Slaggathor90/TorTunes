using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TorTunes.Playback;

/// <summary>
/// Tells the engine when Windows' default playback device changes (headset switched on, monitor or speakers
/// plugged in or out, a different device picked in Sound settings), so playback can follow it instead of
/// carrying on silently into a device that's gone. Bursts of notifications are merged into one event.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DeviceWatcher : IDisposable
{
    private readonly IMMDeviceEnumerator? _enumerator;
    private readonly Client? _client;
    private readonly Timer _debounce;

    /// <summary>Raised on a thread-pool thread, about half a second after the last change.</summary>
    public event Action? DefaultDeviceChanged;

    public DeviceWatcher()
    {
        _debounce = new Timer(_ => DefaultDeviceChanged?.Invoke(), null, Timeout.Infinite, Timeout.Infinite);
        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            _client = new Client(() => _debounce.Change(500, Timeout.Infinite));
            Marshal.ThrowExceptionForHR(_enumerator.RegisterEndpointNotificationCallback(_client));
        }
        catch
        {
            // Without notifications playback still works; it just won't follow device changes by itself.
            _enumerator = null;
            _client = null;
        }
    }

    public void Dispose()
    {
        if (_enumerator != null && _client != null)
        {
            try { _enumerator.UnregisterEndpointNotificationCallback(_client); } catch { /* shutting down */ }
        }
        _debounce.Dispose();
    }

    private sealed class Client(Action changed) : IMMNotificationClient
    {
        private const int Render = 0;
        private const int RoleMultimedia = 1;

        public int OnDefaultDeviceChanged(int flow, int role, string? deviceId)
        {
            if (flow == Render && role == RoleMultimedia) changed();
            return 0;
        }

        public int OnDeviceStateChanged(string? deviceId, int newState) => 0;
        public int OnDeviceAdded(string? deviceId) => 0;
        public int OnDeviceRemoved(string? deviceId) => 0;
        public int OnPropertyValueChanged(string? deviceId, PropertyKey key) => 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey
    {
        public Guid FormatId;
        public int PropertyId;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IntPtr endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string? deviceId, int newState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string? deviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string? deviceId);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? deviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string? deviceId, PropertyKey key);
    }
}
