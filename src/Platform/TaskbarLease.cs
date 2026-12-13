using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Cove;

// The recovery process owns the temporary taskbar state. It snapshots the
// shell before changing it and restores on both a normal release and host exit.
internal sealed partial class TaskbarLease(Action<Action> post, Action lost) : IDisposable
{
    private const string OwnerMutex = @"Local\Cove.Taskbar.Owner.1";
    private EventWaitHandle? stop;
    private Process? guard;
    private bool allScreens;
    private static readonly string RecoveryFile = Path.Combine(Path.GetDirectoryName(DesktopOptions.Location)!,
        $"taskbar-{Process.GetCurrentProcess().SessionId}.json");

    // If Windows ended the entire process tree, the guard could not run its
    // finally block. The next instance can finish restoring its own changes.
    private static bool Exclusive(Func<bool> work, int timeout = 3200, string name = OwnerMutex)
    {
        using var mutex = new Mutex(false, name);
        try { if (!mutex.WaitOne(timeout)) return false; }
        catch (AbandonedMutexException) { /* The previous guard died. Its snapshot is still authoritative. */ }
        try { return work(); }
        finally { mutex.ReleaseMutex(); }
    }

    internal static bool Recover() => Exclusive(() => RecoverOwned(RecoveryFile));

    // A quit request never takes over an active guard or modifies the stored preference.
    internal static bool Released() => Exclusive(() =>
    {
        try { return ReadBackup(RecoveryFile) == null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
    });

    private static Backup? ReadBackup(string file)
    {
        try
        {
            using var input = File.OpenRead(file);
            if (input.Length > 1024 * 1024) throw new JsonException();
            return JsonSerializer.Deserialize<Backup>(input) is { Visible: not null } snapshot &&
                snapshot.Visible.All(entry => entry.Handle != 0 && entry.Process != 0)
                ? snapshot : throw new JsonException();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static bool RecoverOwned(string file)
    {
        try
        {
            var snapshot = ReadBackup(file);
            return snapshot == null || Taskbars.Recover(snapshot, file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    // Owner is absent only in snapshots created by older versions.
    private sealed record Backup(
        [property: System.Text.Json.Serialization.JsonRequired] bool AllScreens,
        [property: System.Text.Json.Serialization.JsonRequired] bool AutoHide,
        Identity[] Visible, Guid Owner = default, bool VisibilityOnly = false);
    private readonly record struct Identity(long Handle, uint Process);

    // Process.Exited may run off-thread or during WaitForExit. Check ownership
    // on the session thread, after any release or replacement has completed.
    private void GuardExited(object? sender, EventArgs e) => post(() =>
    {
        if (guard != null && ReferenceEquals(sender, guard) && stop?.WaitOne(0) == false) lost();
    });

    internal bool Acquire(bool all)
    {
        if (guard is { HasExited: false } && allScreens == all && stop?.WaitOne(0) == false) return true;
        if (!Release()) return false;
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
                guard.Exited += GuardExited;
                guard.EnableRaisingEvents = true;
                for (int i = 0; i < 75 && !guard.HasExited; i++)
                    if (ready.WaitOne(100) && !guard.HasExited) return true;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
        Release();
        return false;
    }

    internal bool Release()
    {
        stop?.Set();
        // Keep the process reference while it is restoring. A retry must wait
        // on the very same guard instead of creating a competing writer.
        if (guard != null && !guard.WaitForExit(3200)) return false;
        bool verify = guard != null;
        guard?.Dispose();
        stop?.Dispose();
        guard = null;
        stop = null;
        return !verify || Recover();
    }

    public void Dispose() => Release();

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
        return Exclusive(() =>
        {
            if (!RecoverOwned(RecoveryFile) || process.HasExited || stop.WaitOne(0)) return false;
            var original = Taskbars.Capture(all, Guid.ParseExact(token, "N"));
            if (original == null || !original.Save()) return false;
            bool restored;
            try
            {
                if (!original.Hide()) return false;
                ready.Set();
                WaitHandle[] signals = [stop, ended];
                // Explorer may create new handles when displays change or it restarts.
                while (WaitHandle.WaitAny(signals, 1800) == WaitHandle.WaitTimeout)
                    original.Maintain();
            }
            finally { restored = original.Restore(); }
            return restored;
        }, 0) ? 0 : 1;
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
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out NativeRect rect);
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    // A hidden, normally docked Windows 11 taskbar can still reserve space.
    // Only reclaim a strip belonging to Explorer on this exact display.
    internal static int BottomHeight(Rectangle display, bool includeSecondary, bool hidden)
    {
        foreach (var bar in Taskbars.Enumerate(includeSecondary))
        {
            if (IsWindowVisible(bar.Handle) == hidden || !GetWindowRect(bar.Handle, out var r)) continue;
            if (r.Left == display.Left && r.Right == display.Right && r.Bottom == display.Bottom &&
                r.Top > display.Top + display.Height / 2 && r.Top < display.Bottom)
                return display.Bottom - r.Top;
        }
        return 0;
    }

    private readonly record struct Bar(nint Handle, uint Process);
    private enum BarAction { Ignore, Hide, Retry }
    private sealed class Taskbars(bool all, bool autoHide, Guid owner, string path, bool visibilityOnly = true)
    {
        private readonly Dictionary<Bar, bool> visible = [];

        internal bool Save()
        {
            try
            {
                var snapshot = new Backup(all, autoHide, visible.Where(entry => entry.Value)
                    .Select(entry => new Identity(entry.Key.Handle, entry.Key.Process)).ToArray(), owner, visibilityOnly);
                if (ReadBackup(path) is { } current && current.Owner != owner) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(snapshot));
                File.Move(path + ".tmp", path, true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
        }

        internal static bool Recover(Backup snapshot, string file)
        {
            var bars = new Taskbars(snapshot.AllScreens, snapshot.AutoHide, snapshot.Owner, file, snapshot.VisibilityOnly);
            foreach (var entry in snapshot.Visible)
                bars.visible[new Bar((nint)entry.Handle, entry.Process)] = true;
            return bars.Restore();
        }

        internal bool DeleteOwnedBackup()
        {
            try
            {
                if (ReadBackup(path) is not { } current) return true;
                if (current.Owner != owner) return false;
                File.Delete(path);
                return ReadBackup(path) == null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
        }

        internal static IEnumerable<Bar> Enumerate(bool includeSecondary)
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

        internal static Taskbars? Capture(bool all, Guid owner)
        {
            if (AutoHide() is not bool initial) return null;
            var snapshot = new Taskbars(all, initial, owner, RecoveryFile);
            foreach (var bar in Enumerate(all)) snapshot.RememberInitial(bar, IsWindowVisible(bar.Handle));
            return snapshot.visible.Count == 0 ? null : snapshot;
        }

        internal void RememberInitial(Bar bar, bool shown) => visible[bar] = shown;

        internal bool Hide()
        {
            // Never set Windows' persistent auto-hide preference. If power is
            // lost, the next Explorer creates its bars with the user's settings.
            for (int i = 0; i < 48; i++)
            {
                if (HideVisible()) return true;
                Thread.Sleep(50);
            }
            return false;
        }

        // A bar which was already hidden at capture is not ours. A new bar
        // may exist before its first ShowWindow; defer tracking until then.
        internal BarAction TrackVisible(Bar bar, bool shown)
        {
            if (!shown) return BarAction.Ignore;
            if (visible.TryGetValue(bar, out bool original)) return original ? BarAction.Hide : BarAction.Ignore;
            visible.Add(bar, true);
            if (Save()) return BarAction.Hide;
            visible.Remove(bar);
            return BarAction.Retry;
        }

        private bool HideVisible()
        {
            bool any = false, hidden = true;
            foreach (var bar in Enumerate(all))
            {
                any = true;
                var action = TrackVisible(bar, IsWindowVisible(bar.Handle));
                if (action == BarAction.Ignore) continue;
                if (action == BarAction.Retry) return false;
                ShowWindowAsync(bar.Handle, 0); // SW_HIDE
                hidden = false;
            }
            return any && hidden;
        }

        internal void Maintain() => HideVisible();

        internal bool Restore()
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
                if (visibilityOnly)
                {
                    if (!pending) return DeleteOwnedBackup();
                }
                // Only pre-0.6 leases changed ABM_SETSTATE. Keep recovery
                // compatible without undoing a new setting chosen by the user.
                else if (AutoHide() is bool active)
                {
                    if (active != autoHide) AutoHide(autoHide);
                    else if (!pending) return DeleteOwnedBackup();
                }
                Thread.Sleep(100);
            }
            return false;
        }
    }
}
