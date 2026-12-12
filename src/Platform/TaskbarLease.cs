using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Cove;

// The recovery process owns the temporary taskbar state. It snapshots the
// shell before changing it and restores on both a normal release and host exit.
internal sealed class TaskbarLease : IDisposable
{
    private EventWaitHandle? stop;
    private Process? guard;
    private bool allScreens;
    private static readonly string RecoveryFile = Path.Combine(Path.GetDirectoryName(DesktopOptions.Location)!,
        $"taskbar-{Process.GetCurrentProcess().SessionId}.json");

    // If Windows ended the entire process tree, the guard could not run its
    // finally block. The next instance can finish restoring its own changes.
    internal static bool Recover()
    {
        try
        {
            if (!File.Exists(RecoveryFile)) return true;
            var snapshot = JsonSerializer.Deserialize<Backup>(File.ReadAllBytes(RecoveryFile));
            if (snapshot?.Visible == null) return false;
            Taskbars.Recover(snapshot);
            return !File.Exists(RecoveryFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    private sealed record Backup(bool AllScreens, bool AutoHide, Identity[] Visible);
    private readonly record struct Identity(long Handle, uint Process);

    internal bool Acquire(bool all)
    {
        if (guard is { HasExited: false } && allScreens == all) return true;
        Dispose();
        string token = Guid.NewGuid().ToString("N");
        string name = @"Local\Cove.Restore." + token;
        try
        {
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name);
            stop = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Stop");
            allScreens = all;
            guard = Process.Start(new ProcessStartInfo(Application.ExecutablePath,
                $"--taskbar-guard {Environment.ProcessId} {token} {(all ? "all" : "primary")}")
            { UseShellExecute = false, CreateNoWindow = true });
            if (guard != null)
            {
                for (int i = 0; i < 75 && !guard.HasExited; i++)
                    if (ready.WaitOne(100)) return !guard.HasExited;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
        Dispose();
        return false;
    }

    public void Dispose()
    {
        stop?.Set();
        if (guard != null && guard.WaitForExit(3200)) Recover();
        guard?.Dispose();
        stop?.Dispose();
        guard = null;
        stop = null;
    }

    internal static int Watch(int pid, string token, bool all)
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
        if (process.HasExited || stop.WaitOne(0)) return 0;
        if (!Recover()) return 1;
        var original = Taskbars.Capture(all);
        if (original == null || !original.Save()) return 1;
        try
        {
            if (!original.Hide()) return 1;
            ready.Set();
            WaitHandle[] signals = [stop, ended];
            // Explorer may create new handles when displays change or it restarts.
            while (WaitHandle.WaitAny(signals, 1800) == WaitHandle.WaitTimeout)
                original.Maintain();
            return 0;
        }
        finally { original.Restore(); }
    }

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
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string name, string? title);
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern bool ShowWindowAsync(nint window, int command);

    private readonly record struct Bar(nint Handle, uint Process);
    private sealed class Taskbars(bool all, bool autoHide)
    {
        private readonly Dictionary<Bar, bool> visible = [];

        internal bool Save()
        {
            try
            {
                var snapshot = new Backup(all, autoHide, visible.Where(entry => entry.Value)
                    .Select(entry => new Identity(entry.Key.Handle, entry.Key.Process)).ToArray());
                string path = RecoveryFile;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(snapshot));
                File.Move(path + ".tmp", path, true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        internal static void Recover(Backup snapshot)
        {
            var bars = new Taskbars(snapshot.AllScreens, snapshot.AutoHide);
            foreach (var entry in snapshot.Visible)
                bars.visible[new Bar((nint)entry.Handle, entry.Process)] = true;
            bars.Restore();
        }

        private static IEnumerable<Bar> Enumerate(bool includeSecondary)
        {
            GetWindowThreadProcessId(GetShellWindow(), out uint shell);
            if (shell == 0) yield break;
            foreach (var type in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
            {
                nint previous = 0;
                while ((previous = FindWindowEx(0, previous, type, null)) != 0)
                {
                    GetWindowThreadProcessId(previous, out uint owner);
                    if (owner == shell) yield return new(previous, owner);
                }
                if (!includeSecondary) break;
            }
        }

        private static bool? AutoHide(bool? set = null)
        {
            var main = Enumerate(false).FirstOrDefault();
            if (main.Handle == 0) return null;
            var data = new AppBar { Size = (uint)Marshal.SizeOf<AppBar>(), Window = main.Handle };
            if (set.HasValue)
            {
                data.Data = set.Value ? 1 : 0;
                SHAppBarMessage(10, ref data); // ABM_SETSTATE
            }
            return (SHAppBarMessage(4, ref data) & 1) != 0;
        }

        internal static Taskbars? Capture(bool all)
        {
            if (AutoHide() is not bool initial) return null;
            var snapshot = new Taskbars(all, initial);
            foreach (var bar in Enumerate(all)) snapshot.visible[bar] = IsWindowVisible(bar.Handle);
            return snapshot.visible.Count == 0 ? null : snapshot;
        }

        internal bool Hide()
        {
            // Reclaim the work area first. Auto-hide alone still leaves an edge
            // that competes with Cove when the pointer reaches the bottom.
            if (!autoHide && AutoHide(true) != true) return false;
            // Explorer can show either bar again during the transition. Give
            // both displays time to converge before deciding recovery is needed.
            for (int i = 0; i < 48; i++)
            {
                if (HideVisible()) return true;
                Thread.Sleep(50);
            }
            return false;
        }

        private bool HideVisible()
        {
            bool any = false, hidden = true;
            foreach (var bar in Enumerate(all))
            {
                any = true;
                bool shown = IsWindowVisible(bar.Handle);
                if (visible.TryAdd(bar, shown) && shown && !Save())
                {
                    visible.Remove(bar);
                    return false;
                }
                if (!shown || !visible[bar]) continue;
                ShowWindowAsync(bar.Handle, 0); // SW_HIDE
                hidden = false;
            }
            return any && hidden;
        }

        internal void Maintain()
        {
            if (AutoHide() is not bool active) return;
            if (!active && AutoHide(true) != true) return;
            HideVisible();
        }

        internal void Restore()
        {
            // Resolve the handles again. Never operate on recycled HWNDs or
            // make a bar visible if it was already hidden on entry.
            for (int i = 0; i < 12; i++)
            {
                bool pending = false;
                foreach (var bar in Enumerate(all))
                {
                    if (!visible.GetValueOrDefault(bar) || IsWindowVisible(bar.Handle)) continue;
                    ShowWindowAsync(bar.Handle, 4); // SW_SHOWNOACTIVATE
                    pending = true;
                }
                if (AutoHide() is bool active)
                {
                    if (active != autoHide) pending |= AutoHide(autoHide) != autoHide;
                    if (!pending)
                    {
                        try { File.Delete(RecoveryFile); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        return;
                    }
                }
                Thread.Sleep(100);
            }
        }
    }
}
