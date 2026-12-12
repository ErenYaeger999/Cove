using System.Reflection;
using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace Cove;

internal sealed record OutputDevice(string Name, string Id, bool Console, bool Multimedia)
{
    internal bool Selected => Console && Multimedia;
}

internal enum OutputChange { Failed, Partial, Complete }

// UI-thread state. An endpoint notification during enumeration invalidates the
// in-flight result. Any number of notifications requires only one more read.
internal sealed class OutputRefresh
{
    internal bool Reading { get; private set; }
    private bool repeat;
    internal bool Begin()
    {
        if (Reading) { repeat = true; return false; }
        Reading = true;
        return true;
    }

    internal bool Complete()
    {
        Reading = repeat;
        repeat = false;
        return !Reading;
    }
}

internal static class QuickDevices
{
    // Windows exposes the same render endpoint as an MMDevice id and a WinRT interface path.
    internal static string? EndpointId(string? path)
    {
        const string prefix = @"\\?\SWD#MMDEVAPI#";
        if (path == null || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        int end = path.IndexOf('#', prefix.Length);
        return end > prefix.Length ? path[prefix.Length..end] : null;
    }

    internal static async Task<OutputDevice[]> Outputs()
    {
        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
            var defaults = SystemStatus.DefaultOutputs();
            return devices.Where(d => d.IsEnabled).Select(d => (d.Name, Id: EndpointId(d.Id)))
                .Where(d => d.Id != null).Select(d => Output(d.Name, d.Id!, defaults)).ToArray();
        }
        catch (Exception) { return []; } // No device, service unavailable or policy restriction.
    }

    private static OutputDevice Output(string name, string id, (string? Console, string? Multimedia) defaults) =>
        new(name, id, id.Equals(defaults.Console, StringComparison.OrdinalIgnoreCase),
            id.Equals(defaults.Multimedia, StringComparison.OrdinalIgnoreCase));

    // Never trust the menu snapshot. The two writes are not atomic, so a
    // retry must re-read both roles and repair only the one that is missing.
    internal static OutputChange ApplyOutput(OutputDevice device,
        Func<(string? Console, string? Multimedia)> read, Func<int, bool> write)
    {
        var before = Output(device.Name, device.Id, read());
        if (before.Selected) return OutputChange.Complete;
        try
        {
            if ((before.Console || write(0)) && !before.Multimedia) write(1);
        }
        catch (COMException) { } // A failed second call can leave the first role changed.
        var after = Output(device.Name, device.Id, read());
        return after.Selected ? OutputChange.Complete :
            after.Console || after.Multimedia ? OutputChange.Partial : OutputChange.Failed;
    }

    // IPolicyConfig is not a supported public contract. The UI also offers Windows
    // sound settings and never writes the communications role.
    private static readonly object OutputLock = new();
    internal static OutputChange SelectOutput(OutputDevice device)
    {
        lock (OutputLock)
        {
            IPolicyConfig? config = null;
            bool Write(int role)
            {
                config ??= (IPolicyConfig)new PolicyConfigClient();
                return config.SetDefaultEndpoint(device.Id, role) >= 0;
            }
            try { return ApplyOutput(device, SystemStatus.DefaultOutputs, Write); }
            catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException or InvalidOperationException)
            { return OutputChange.Failed; }
            finally { if (config != null) Marshal.ReleaseComObject(config); }
        }
    }

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClient { }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    }

    internal static async Task<bool?> Bluetooth()
    {
        try
        {
            var radios = (await Radio.GetRadiosAsync()).Where(r => r.Kind == RadioKind.Bluetooth).ToArray();
            if (radios.Any(r => r.State == RadioState.On)) return true;
            return radios.Any(r => r.State == RadioState.Off) ? false : null;
        }
        catch (Exception) { return null; } // No request for device access or permission prompt.
    }

    internal static async Task<string[]> ConnectedBluetooth()
    {
        const string container = "System.Devices.ContainerId";
        try
        {
            var classic = await DeviceInformation.FindAllAsync(
                BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected), [container]);
            var lowEnergy = await DeviceInformation.FindAllAsync(
                BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected), [container]);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<Guid>();
            foreach (var item in classic.Concat(lowEnergy))
            {
                string name = item.Name.Trim();
                if (name.Length == 0) continue;
                if (item.Properties.TryGetValue(container, out var raw) && raw is Guid id && id != Guid.Empty)
                {
                    if (!seen.Add(id)) continue;
                    if (await Battery(id) is int percent) name += $"  ·  {percent}%";
                }
                names.Add(name);
            }
            return names.ToArray();
        }
        catch (Exception) { return []; }
    }

    // Read only the percentage cached by the Windows Bluetooth driver. Never
    // connect or pair a device just to populate the menu.
    private static async Task<int?> Battery(Guid container)
    {
        const string level = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
        try
        {
            var nodes = await DeviceInformation.FindAllAsync(
                $"System.Devices.ContainerId:=\"{container:B}\" AND System.Devices.Present:=System.StructuredQueryType.Boolean#True",
                [level], DeviceInformationKind.Device);
            foreach (var node in nodes)
                if (node.Properties.TryGetValue(level, out var value) && value is byte b && b <= 100) return b;
        }
        catch (Exception) { } // Not all drivers expose this optional property.
        return null;
    }
}

// Query only an active internal panel. External monitors can have distinct DDC
// implementations. With no unambiguous WMI target the display settings link remains.
internal sealed record PanelLight(string Instance, int Level)
{
    internal static PanelLight? Read() => Access(null, null);
    internal bool Write(int level) => level is >= 0 and <= 100 && Access(Instance, level) != null;

    private static PanelLight? Access(string? instance, int? level)
    {
        // Late-bind the built-in WMI automation provider. No PowerShell process,
        // management package, dynamic binder or long-lived monitor handle.
        static object Call(object obj, string name, params object[] args) =>
            obj.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, obj, args)!;
        static object Value(object obj, string name) =>
            obj.GetType().InvokeMember(name, BindingFlags.GetProperty, null, obj, null)!;
        object? locator = null, service = null, rows = null, row = null;
        try
        {
            locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!);
            service = Call(locator!, "ConnectServer", ".", @"root\WMI");
            string query = level == null
                ? "SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness WHERE Active = TRUE"
                : "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE";
            rows = Call(service, "ExecQuery", query);
            if (Convert.ToInt32(Value(rows, "Count")) != 1) return null;
            row = Call(rows, "ItemIndex", 0);
            string name = (string)Value(row, "InstanceName");
            if (level is int target)
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(instance, name)) return null;
                uint code = Convert.ToUInt32(Call(row, "WmiSetBrightness", (uint)0, (byte)target));
                return code == 0 ? new(name, target) : null;
            }
            int current = Convert.ToInt32(Value(row, "CurrentBrightness"));
            return current is >= 0 and <= 100 ? new(name, current) : null;
        }
        catch (Exception) { return null; } // No WMI provider, restricted machine or unsupported monitor.
        finally
        {
            if (row != null) Marshal.ReleaseComObject(row);
            if (rows != null) Marshal.ReleaseComObject(rows);
            if (service != null) Marshal.ReleaseComObject(service);
            if (locator != null) Marshal.ReleaseComObject(locator);
        }
    }
}
