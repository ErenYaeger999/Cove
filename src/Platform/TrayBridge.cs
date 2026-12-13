using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Cove;

// A notification-area host, active only while Cove owns the taskbar lease.
// No injection. Explorer remains the authority for appbars and the native tray.
// Its Win32 wire format is not the in-process 64-bit NOTIFYICONDATA layout.
internal sealed class TrayBridge : IDisposable
{
    internal sealed record Update(uint Operation, nint Window, uint Pid, uint Uid, Guid Guid,
        uint Callback, string? Text, Bitmap? Image, bool? Hidden, uint Version);
    [StructLayout(LayoutKind.Sequential)]
    private struct CopyData { internal nuint Type; internal int Length; internal nint Bytes; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Module, Icon, Cursor, Brush, Menu;
        public string Name;
    }
    private delegate nint Procedure(nint window, uint msg, nint w, nint l);
    [DllImport("kernel32")] private static extern nint GetModuleHandleW(nint name);
    [DllImport("user32")] private static extern ushort RegisterClassW(in WindowClass cls);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string name, nint module);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint ex, string cls,
        string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint module, nint data);
    [DllImport("user32")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32")] private static extern nint DefWindowProcW(nint h, uint msg, nint w, nint l);
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowExW(nint parent, nint after, string cls, string? title);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string value);
    [DllImport("user32")] private static extern bool SendNotifyMessageW(nint h, uint msg, nint w, nint l);
    [DllImport("user32")] private static extern nint SendMessageTimeoutW(nint h, uint msg, nint w, nint l, uint flags, uint timeout, out nint result);
    [DllImport("user32")] internal static extern bool PostMessageW(nint h, uint msg, nint w, nint l);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32")] private static extern nint CopyIcon(nint icon);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);
    private const string TrayClass = "Shell_TrayWnd";
    private const uint Copy = 0x4A, Stop = 0x8000 + 753;
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    private readonly uint created = RegisterWindowMessageW("TaskbarCreated");
    private readonly ConcurrentQueue<Update> pending = new();
    private readonly Action changed;
    private readonly Action unavailable;
    private readonly Thread thread;
    private volatile nint handle;
    private volatile bool stopping;
    private static volatile bool routingAppBars;
    private int scheduled;
    private long lastRequest;

    internal TrayBridge(Action changed, Action unavailable)
    {
        this.changed = changed;
        this.unavailable = unavailable;
        thread = new Thread(Run) { IsBackground = true, Name = "Cove.Tray" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    internal static uint Owner(nint h)
    {
        GetWindowThreadProcessId(h, out uint pid);
        return pid;
    }

    internal static nint ExplorerTray()
    {
        uint explorer = Owner(GetShellWindow());
        if (explorer == 0) return 0;
        nint h = 0;
        while ((h = FindWindowExW(0, h, TrayClass, null)) != 0)
            if (Owner(h) == explorer) return h;
        return 0;
    }

    // SHAppBarMessage targets the first Shell_TrayWnd. When that's our own
    // process, forwarding WM_COPYDATA can report success with the original,
    // unadjusted rectangle. Yield only our invisible proxy during negotiation.
    // All AppBar transactions start on the desktop thread.
    internal static AppBarRoute RouteAppBars() => RouteAppBars(static () => FindWindowExW(0, 0, TrayClass, null));

    internal static AppBarRoute RouteAppBars(Func<nint> firstTray)
    {
        if (routingAppBars) return default;
        nint first = firstTray();
        if (first == 0 || Owner(first) != Environment.ProcessId) return default;
        routingAppBars = true;
        bool moved = SetWindowPos(first, 1, 0, 0, 0, 0, 0x213); // HWND_BOTTOM, no activation
        return new AppBarRoute(first, !moved || firstTray() == first);
    }

    internal readonly struct AppBarRoute(nint proxy, bool failed) : IDisposable
    {
        internal bool Ready => !failed;

        public void Dispose()
        {
            if (proxy == 0) return;
            if (Owner(proxy) == Environment.ProcessId)
                SetWindowPos(proxy, -1, 0, 0, 0, 0, 0x213);
            routingAppBars = false;
        }
    }

    private void Run()
    {
        Procedure callback = WindowProc;
        var cls = new WindowClass
        {
            Module = GetModuleHandleW(0), Name = TrayClass,
            Procedure = Marshal.GetFunctionPointerForDelegate(callback)
        };
        if (created == 0 || ExplorerTray() == 0 || RegisterClassW(in cls) == 0)
        {
            if (!stopping) unavailable();
            return;
        }
        try
        {
            // Zero-sized, non-activating and never shown. Its message loop must
            // keep servicing Explorer even while a UI thread is showing a menu.
            handle = CreateWindowExW(0x08000088, TrayClass, "Cove · System tray",
                0x80000000, 0, 0, 0, 0, 0, 0, cls.Module, 0);
            if (handle == 0 || stopping) return;
            // Explorer can move back above us while it animates the auto-hide
            // transition. Announcing in the middle of that transition loses
            // applications which remove, then asynchronously re-add, an icon.
            using var settle = new System.Windows.Forms.Timer { Interval = 250 };
            int samples = 0, stable = 0;
            settle.Tick += (_, _) =>
            {
                if (stopping || routingAppBars) return;
                samples++;
                var shell = ExplorerTray();
                if (FindWindowExW(0, 0, TrayClass, null) != handle)
                {
                    SetWindowPos(handle, -1, 0, 0, 0, 0, 0x13);
                    stable = 0;
                }
                else if (shell == 0 || IsWindowVisible(shell)) stable = 0;
                else stable++;
                if (stable < 4 && samples < 32) return;
                settle.Stop();
                if (shell == 0 || FindWindowExW(0, 0, TrayClass, null) != handle)
                {
                    Application.ExitThread();
                    return;
                }
                if (Interlocked.Read(ref lastRequest) == 0) RequestIcons();
            };
            settle.Start();
            Application.Run();
        }
        finally
        {
            if (handle != 0) DestroyWindow(handle);
            handle = 0;
            UnregisterClassW(TrayClass, cls.Module);
            GC.KeepAlive(callback);
            if (!stopping) unavailable();
        }
    }

    internal bool RequestIcons()
    {
        var h = handle;
        var previous = Interlocked.Read(ref lastRequest);
        var now = Environment.TickCount64;
        if (h == 0 || stopping || routingAppBars || (previous != 0 && now - previous < 4000) ||
            Interlocked.CompareExchange(ref lastRequest, now, previous) != previous) return false;
        SetWindowPos(h, -1, 0, 0, 0, 0, 0x13 | 0x4000);
        return SendNotifyMessageW(0xffff, created, 0, 0);
    }

    private nint WindowProc(nint h, uint msg, nint w, nint l)
    {
        if (msg == Stop && stopping) { Application.ExitThread(); return 0; }
        if (msg == 0x10) return 0; // Lifetime belongs to the taskbar lease.
        if (msg == 0x82 && handle == h)
        {
            handle = 0;
            if (!stopping) Application.ExitThread();
        }
        if (msg == created && created != 0 && !stopping && !routingAppBars)
            SetWindowPos(h, -1, 0, 0, 0, 0, 0x13);
        if (msg == Copy && l != 0)
        {
            var data = Marshal.PtrToStructure<CopyData>(l);
            // Only the shell's appbar, notification icon and geometry protocols.
            if (data.Type is not (0 or 1 or 3) || data.Bytes == 0 || data.Length is <= 0 or > 4096) return 0;
            if (!stopping && data.Type == 1 && data.Length >= 32 && pending.Count < 512)
            {
                try
                {
                    if (Decode(data.Bytes, data.Length) is { } update)
                    {
                        pending.Enqueue(update);
                        if (Interlocked.Exchange(ref scheduled, 1) == 0) changed();
                    }
                }
                catch (Exception e) when (e is ArgumentException or ExternalException or InvalidOperationException or OutOfMemoryException)
                { /* An invalid or disappearing HICON must not interrupt delivery to Explorer. */ }
            }
            nint shell = ExplorerTray();
            if (shell != 0 && shell != h && SendMessageTimeoutW(shell, msg, w, l, 0x22, 600, out var result) != 0)
                return result;
            return 0;
        }
        return DefWindowProcW(h, msg, w, l);
    }

    // The first two DWORDs precede the 32-bit wire layout, including on x64.
    private static Update? Decode(nint p, int size)
    {
        uint Read(int offset) => unchecked((uint)Marshal.ReadInt32(p, offset));
        uint op = Read(4), flags = Read(20);
        nint owner = (nint)Read(12);
        uint pid = Owner(owner);
        if (op is not (0 or 1 or 2 or 4) || pid == 0 || pid == Environment.ProcessId) return null;
        var guid = (flags & 32) != 0 && size >= 960 ? Marshal.PtrToStructure<Guid>(p + 944) : Guid.Empty;
        if (guid != Guid.Empty && IsSystemStatus(guid)) return null;
        bool modifies = op is 0 or 1;
        string? tip = null;
        if (modifies && (flags & 4) != 0)
        {
            var text = Marshal.PtrToStringUni(p + 32, Math.Min(128, (size - 32) / 2)) ?? "";
            int end = text.IndexOf('\0');
            tip = (end < 0 ? text : text[..end]).Trim();
        }
        bool? hidden = modifies && (flags & 8) != 0 && size >= 296 && (Read(292) & 1) != 0
            ? (Read(288) & 1) != 0 : null;
        uint version = op == 4 && size >= 812 ? Read(808) : 0;
        uint callback = modifies && (flags & 1) != 0 ? Read(24) : 0;
        Bitmap? bitmap = null;
        if (modifies && (flags & 2) != 0 && Read(28) != 0)
        {
            nint copy = CopyIcon((nint)Read(28));
            if (copy != 0)
            {
                try
                {
                    using var icon = Icon.FromHandle(copy);
                    bitmap = icon.ToBitmap();
                }
                finally { DestroyIcon(copy); }
            }
        }
        return new(op, owner, pid, Read(16), guid, callback, tip, bitmap, hidden, version);
    }

    private static bool IsSystemStatus(Guid value) => value.ToString("D") is
        "7820ae73-23e3-4229-82c1-e41cb67d5b9c" or "7820ae74-23e3-4229-82c1-e41cb67d5b9c" or
        "7820ae75-23e3-4229-82c1-e41cb67d5b9c";

    internal void Drain(Action<Update> apply)
    {
        Interlocked.Exchange(ref scheduled, 0);
        while (pending.TryDequeue(out var item)) apply(item);
    }

    public void Dispose()
    {
        stopping = true;
        nint hwnd = handle;
        if (hwnd != 0) PostMessageW(hwnd, Stop, 0, 0);
        thread.Join(1000);
        Drain(item => item.Image?.Dispose());
    }
}
