using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Cove;

internal sealed partial class SystemStatus
{
    // Bind the same endpoint as the master slider. Session RCWs are kept only
    // for the lifetime of the opened mixer menu, on its owning thread.
    internal static AppMixer[] Mixers()
    {
        IMMDeviceEnumerator? devices = null;
        IMMDevice? output = null;
        object? manager = null;
        IAudioSessionEnumerator? sessions = null;
        var apps = new Dictionary<string, AppMixer>(StringComparer.OrdinalIgnoreCase);
        try
        {
            devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (devices.GetDefaultAudioEndpoint(0, 0, out output) < 0) return [];
            Guid id = typeof(IAudioSessionManager2).GUID;
            if (output.Activate(ref id, 23, 0, out manager) < 0 ||
                ((IAudioSessionManager2)manager).GetSessionEnumerator(out sessions) < 0 ||
                sessions.GetCount(out int count) < 0) return [];
            for (int i = 0; i < count; i++)
            {
                object? raw = null;
                try
                {
                    if (sessions.GetSession(i, out raw) < 0) continue;
                    var session = (IAudioSessionControl2)raw;
                    var volume = (ISimpleAudioVolume)raw;
                    if (session.GetState(out int state) < 0 || state == 2 ||
                        session.GetProcessId(out uint pid) < 0 ||
                        volume.GetMasterVolume(out float level) < 0 || level is not (>= 0 and <= 1) ||
                        volume.GetMute(out bool muted) < 0) continue;
                    string name = "系统声音";
                    if (session.IsSystemSoundsSession() != 0)
                    {
                        using var process = Process.GetProcessById((int)pid);
                        name = process.ProcessName;
                    }
                    if (!apps.TryGetValue(name, out var app)) apps.Add(name, app = new AppMixer(name));
                    app.Add(volume, level, muted);
                    raw = null; // The mixer now owns this RCW.
                }
                catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException
                    or InvalidOperationException or System.ComponentModel.Win32Exception)
                { }
                finally { if (raw != null) Marshal.ReleaseComObject(raw); }
            }
            return apps.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            foreach (var app in apps.Values) app.Dispose();
            return [];
        }
        finally
        {
            if (sessions != null) Marshal.ReleaseComObject(sessions);
            if (manager != null) Marshal.ReleaseComObject(manager);
            if (output != null) Marshal.ReleaseComObject(output);
            if (devices != null) Marshal.ReleaseComObject(devices);
        }
    }

    internal sealed class AppMixer(string name) : IDisposable
    {
        private readonly List<ISimpleAudioVolume> channels = [];
        internal string Name => name;
        internal int Level { get; private set; }
        internal bool Muted { get; private set; } = true;

        internal void Add(ISimpleAudioVolume channel, float level, bool muted)
        {
            channels.Add(channel);
            Level = Math.Max(Level, (int)MathF.Round(level * 100));
            Muted &= muted;
        }

        internal bool SetLevel(int level) => level is >= 0 and <= 100 &&
            Apply(c => c.SetMasterVolume(level / 100f, 0));
        internal bool SetMute(bool mute) => Apply(c => c.SetMute(mute, 0));

        private bool Apply(Func<ISimpleAudioVolume, int> apply)
        {
            bool ok = channels.Count > 0;
            foreach (var channel in channels)
            {
                try { ok &= apply(channel) >= 0; }
                catch (COMException) { ok = false; }
            }
            return ok;
        }
        public void Dispose()
        {
            foreach (var channel in channels) Marshal.ReleaseComObject(channel);
            channels.Clear();
        }
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void GetAudioSessionControl();
        void GetSimpleAudioVolume();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        void GetDisplayName();
        void SetDisplayName();
        void GetIconPath();
        void SetIconPath();
        void GetGroupingParam();
        void SetGroupingParam();
        void RegisterAudioSessionNotification();
        void UnregisterAudioSessionNotification();
        void GetSessionIdentifier();
        void GetSessionInstanceIdentifier();
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, nint context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, nint context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
