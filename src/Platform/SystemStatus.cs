using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Cove;

internal enum StatusAction { Input, Power, Volume, Network }

internal sealed record StatusSnapshot(string Input, int? BatteryPercent, bool Charging,
    int? VolumePercent, bool Muted, bool Connected, bool Wireless);

internal sealed partial class SystemStatus : IDisposable
{
    private volatile Action? changed;
    private volatile bool refreshNetwork = true;
    private long lastNetworkCheck;
    private (bool Connected, bool Wireless) network;
    private IMMDeviceEnumerator? devices;
    private IAudioEndpointVolume? outputVolume;
    private readonly AudioChanges audioChanges;
    private volatile bool refreshOutput = true;
    private int outputRevision;
    internal int OutputRevision => Volatile.Read(ref outputRevision);
    private bool deviceNotifications, volumeNotifications;

    internal SystemStatus(Action changed)
    {
        this.changed = changed;
        audioChanges = new AudioChanges(this);
        // Best effort. The host also refreshes on demand while the bar is visible.
        try { NetworkChange.NetworkAddressChanged += OnChanged; }
        catch (NetworkInformationException) { }
        try { SystemEvents.PowerModeChanged += OnChanged; }
        catch (Exception ex) when (ex is InvalidOperationException or ExternalException) { }
    }

    private void OnChanged(object? sender, EventArgs args)
    {
        refreshNetwork = true;
        changed?.Invoke(); // The host marshals this notification to the UI thread.
    }

    public void Dispose()
    {
        if (changed is null) return;
        changed = null;
        NetworkChange.NetworkAddressChanged -= OnChanged;
        SystemEvents.PowerModeChanged -= OnChanged;
        ReleaseAudio();
    }

    internal StatusSnapshot Read()
    {
        ObjectDisposedException.ThrowIf(changed is null, this);
        int? battery = null;
        bool charging = false;
        if (GetSystemPowerStatus(out var power) && (power.BatteryFlag & 0x80) == 0 && power.Percent <= 100)
        {
            battery = power.Percent;
            charging = (power.BatteryFlag & 8) != 0;
        }

        long now = Environment.TickCount64;
        if (refreshNetwork || now - lastNetworkCheck >= 15000)
        {
            refreshNetwork = false;
            network = ReadNetwork();
            lastNetworkCheck = now;
        }

        int? volume = null;
        bool muted = false;
        WithOutput(endpoint =>
        {
            if (endpoint.GetMasterVolumeLevelScalar(out float level) < 0 ||
                level is not (>= 0 and <= 1) || endpoint.GetMute(out bool silent) < 0) return false;
            volume = (int)MathF.Round(100 * level);
            muted = silent;
            return true;
        });
        return new(ReadInput(), battery, charging, volume, muted, network.Connected, network.Wireless);
    }

    internal static void Open(StatusAction action)
    {
        string uri = action switch
        {
            StatusAction.Input => "ms-settings:keyboard-advanced",
            StatusAction.Power => "ms-settings:powersleep",
            StatusAction.Volume => "ms-settings:sound",
            StatusAction.Network => "ms-settings:network-status",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte AcLine, BatteryFlag, Percent, Saver;
        public uint RemainingSeconds, FullSeconds;
    }
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, nint processId);
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint threadId);
    [DllImport("iphlpapi.dll")] private static extern uint GetBestInterface(uint destination, out uint index);

    private static string ReadInput()
    {
        // HKL identifies the keyboard language, not an IME's internal conversion mode.
        uint thread = GetWindowThreadProcessId(GetForegroundWindow(), 0);
        int language = (int)(GetKeyboardLayout(thread) & 0xffff);
        if (language == 0) return "–";
        try
        {
            string code = CultureInfo.GetCultureInfo(language).TwoLetterISOLanguageName;
            return code == "zh" ? "中" : code.ToUpperInvariant();
        }
        catch (CultureNotFoundException) { return "–"; }
    }

    private static (bool Connected, bool Wireless) ReadNetwork()
    {
        // Local route lookup only. Avoid counting isolated Hyper-V / WSL adapters as links.
        try
        {
            uint preferred = GetBestInterface(0, out uint index) == 0 ? index : 0;
            bool connected = false, wireless = false;
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var ip = adapter.GetIPProperties();
                if (ip.GatewayAddresses.Count == 0) continue;
                bool wifi = adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                if (preferred != 0 && adapter.Supports(NetworkInterfaceComponent.IPv4) &&
                    ip.GetIPv4Properties()?.Index == preferred) return (true, wifi);
                connected = true;
                wireless |= wifi;
            }
            return (connected, wireless);
        }
        catch (NetworkInformationException) { return (false, false); }
    }

    // Only explicit user actions call the setters. Dropping the cached endpoint after
    // device changes avoids querying the audio service on every slider movement.
    internal bool SetVolume(int percent) => percent is >= 0 and <= 100 &&
        WithOutput(endpoint => endpoint.SetMasterVolumeLevelScalar(percent / 100f, 0) >= 0);

    internal bool SetMute(bool muted) => WithOutput(endpoint => endpoint.SetMute(muted, 0) >= 0);

    // The output menu runs on a worker. Keep its enumerator separate from the
    // UI thread's cached volume endpoint and read both non-communications roles.
    internal static (string? Console, string? Multimedia) DefaultOutputs()
    {
        var reader = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        string? Read(int role)
        {
            IMMDevice? device = null;
            try
            {
                return reader.GetDefaultAudioEndpoint(0, role, out device) >= 0 && device != null &&
                    device.GetId(out var id) >= 0 ? id : null;
            }
            finally { if (device != null) Marshal.ReleaseComObject(device); }
        }
        try { return (Read(0), Read(1)); }
        finally { Marshal.ReleaseComObject(reader); }
    }

    private void ReleaseOutput()
    {
        if (outputVolume == null) return;
        if (volumeNotifications) outputVolume.UnregisterControlChangeNotify(audioChanges);
        volumeNotifications = false;
        Marshal.ReleaseComObject(outputVolume);
        outputVolume = null;
    }

    private void ReleaseAudio()
    {
        ReleaseOutput();
        if (deviceNotifications) devices!.UnregisterEndpointNotificationCallback(audioChanges);
        deviceNotifications = false;
        if (devices != null) Marshal.ReleaseComObject(devices);
        devices = null;
    }

    private bool WithOutput(Func<IAudioEndpointVolume, bool> operation)
    {
        if (changed is null) return false;
        IMMDevice? output = null;
        bool success = false, awaitingEndpoint = false;
        try
        {
            if (devices == null)
            {
                devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                deviceNotifications = devices.RegisterEndpointNotificationCallback(audioChanges) >= 0;
            }
            if (outputVolume == null || !deviceNotifications || refreshOutput)
            {
                refreshOutput = false;
                ReleaseOutput();
                int hr = devices.GetDefaultAudioEndpoint(0, 0, out output); // eRender, eConsole
                if (hr < 0 || output == null)
                {
                    // With no render device, retain the enumerator subscription
                    // so reconnecting the only headset still wakes the panel.
                    const int NotFound = unchecked((int)0x80070490);
                    awaitingEndpoint = deviceNotifications && hr == NotFound;
                    return false;
                }
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                if (output.Activate(ref iid, 23, 0, out object raw) < 0 || raw == null)
                    return false; // CLSCTX_ALL
                outputVolume = (IAudioEndpointVolume)raw;
                volumeNotifications = outputVolume.RegisterControlChangeNotify(audioChanges) >= 0;
            }
            success = operation(outputVolume);
            return success;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (output != null) Marshal.ReleaseComObject(output);
            if (!success && !awaitingEndpoint) ReleaseAudio();
        }
    }

    // Native callbacks must never block or release audio objects. The host queues
    // a refresh, so the next read can bind the new endpoint on the UI thread.
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class AudioChanges(SystemStatus owner) : IMMNotificationClient, IAudioEndpointVolumeCallback
    {
        private int OutputsChanged()
        {
            owner.refreshOutput = true;
            Interlocked.Increment(ref owner.outputRevision);
            owner.changed?.Invoke();
            return 0;
        }

        public int OnDefaultDeviceChanged(int flow, int role, nint id) =>
            flow == 0 && role is 0 or 1 ? OutputsChanged() : 0;
        public int OnNotify(nint data) { owner.changed?.Invoke(); return 0; }
        public int OnDeviceStateChanged(nint id, uint state) => OutputsChanged();
        public int OnDeviceAdded(nint id) => OutputsChanged();
        public int OnDeviceRemoved(nint id) => OutputsChanged();
        public int OnPropertyValueChanged(nint id, PropertyKey key) => 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Format; public uint Id; }

    [ComVisible(true), Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged(nint id, uint state);
        [PreserveSig] int OnDeviceAdded(nint id);
        [PreserveSig] int OnDeviceRemoved(nint id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, nint id);
        [PreserveSig] int OnPropertyValueChanged(nint id, PropertyKey key);
    }

    [ComVisible(true), Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(nint data);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out nint endpoints);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice(nint id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient callback);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient callback);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid id, uint context, nint parameters,
            [MarshalAs(UnmanagedType.IUnknown)] out object endpoint);
        [PreserveSig] int OpenPropertyStore(uint access, out nint properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    // Keep the COM slots in the exact order declared by endpointvolume.h.
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback callback);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback callback);
        [PreserveSig] int GetChannelCount(out uint channels);
        [PreserveSig] int SetMasterVolumeLevel(float level, nint context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, nint context);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float level, nint context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, nint context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, nint context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
