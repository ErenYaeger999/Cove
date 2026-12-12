using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Cove;

// Only request the shell's documented auto-hide mode. Never hide, end or
// manipulate Explorer windows. The original user's auto-hide choice wins.
internal sealed class TaskbarLease : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct AppBar
    {
        public uint Size;
        public nint Window;
        public uint Message, Edge;
        public int Left, Top, Right, Bottom;
        public nint Data;
    }
    [DllImport("shell32.dll")] private static extern nuint SHAppBarMessage(uint message, ref AppBar data);
    private static bool IsAutoHidden()
    {
        var bar = new AppBar { Size = (uint)Marshal.SizeOf<AppBar>() };
        return (SHAppBarMessage(4, ref bar) & 1) != 0; // ABM_GETSTATE
    }
    private static bool Set(bool enabled)
    {
        var bar = new AppBar { Size = (uint)Marshal.SizeOf<AppBar>(), Data = enabled ? 1 : 0 };
        SHAppBarMessage(10, ref bar); // ABM_SETSTATE
        return IsAutoHidden() == enabled;
    }

    private EventWaitHandle? stop;
    private Process? guard;
    private bool changed;

    internal bool Acquire()
    {
        if (changed || IsAutoHidden()) return true;
        string token = Guid.NewGuid().ToString("N");
        string name = @"Local\Cove.Restore." + token;
        try
        {
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name);
            stop = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Stop");
            guard = Process.Start(new ProcessStartInfo(Application.ExecutablePath,
                $"--taskbar-guard {Environment.ProcessId} {token}")
            { UseShellExecute = false, CreateNoWindow = true });
            if (guard == null || !ready.WaitOne(4000) || guard.HasExited) { Dispose(); return false; }
            if (IsAutoHidden()) { Dispose(); return true; }
            changed = true;
            if (Set(true)) return true;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
        Dispose();
        return false;
    }

    public void Dispose()
    {
        bool restored = !changed || !IsAutoHidden() || Set(false);
        if (restored) stop?.Set();
        changed = false;
        stop?.Dispose();
        guard?.Dispose();
        guard = null;
        stop = null;
    }

    internal static int Watch(int pid, string token)
    {
        if (!Guid.TryParseExact(token, "N", out _)) return 2;
        string name = @"Local\Cove.Restore." + token;
        using var process = Process.GetProcessById(pid);
        if (process.MainModule?.FileName != Application.ExecutablePath) return 2;
        using var ready = EventWaitHandle.OpenExisting(name);
        using var stop = EventWaitHandle.OpenExisting(name + ".Stop");
        using var ended = new ManualResetEvent(false);
        process.Exited += (_, _) => ended.Set();
        process.EnableRaisingEvents = true;
        if (process.HasExited) return 0;
        ready.Set();
        if (WaitHandle.WaitAny([stop, ended]) == 1 && !stop.WaitOne(0))
        {
            for (int attempt = 0; attempt < 3 && IsAutoHidden(); attempt++)
                if (Set(false)) break;
                else Thread.Sleep(500);
        }
        return 0;
    }
}
