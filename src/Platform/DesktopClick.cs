using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Accessibility;

namespace Cove;

// Raw Input leaves Explorer's normal click, drag and context menu messages alone.
// One message-only window is shared by all displays, only while the option is on.
internal sealed class DesktopClick : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Device { internal ushort Page, Usage; internal uint Flags; internal nint Target; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Header { internal uint Type, Size; internal nint Device, Param; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MousePacket
    {
        internal Header Header;
        internal ushort Flags, Padding, Buttons, ButtonData;
        internal uint RawButtons;
        internal int X, Y;
        internal uint Extra;
    }

    [DllImport("user32", SetLastError = true)] private static extern bool RegisterRawInputDevices(in Device device, uint count, uint size);
    [DllImport("user32", SetLastError = true)] private static extern uint GetRegisteredRawInputDevices([Out] Device[]? devices, ref uint count, uint size);
    [DllImport("user32")] private static extern uint GetRawInputData(nint input, uint command, out MousePacket packet, ref uint size, uint headerSize);
    [DllImport("user32")] private static extern uint GetMessagePos();
    [DllImport("user32")] private static extern uint GetMessageTime();
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32")] private static extern nint GetParent(nint window);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string name, string? title);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("oleacc")] private static extern int AccessibleObjectFromPoint(Point point,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible? accessible, [MarshalAs(UnmanagedType.Struct)] out object child);
    [DllImport("oleacc")] private static extern int WindowFromAccessibleObject(IAccessible accessible, out nint window);

    private sealed class InputWindow(DesktopClick owner) : Control
    {
        protected override CreateParams CreateParams => new() { Parent = -3 }; // HWND_MESSAGE

        protected override void WndProc(ref Message message)
        {
            const int input = 0x00ff;
            if (message.Msg == input) owner.Read(message.LParam);
            base.WndProc(ref message);
        }
    }

    private static readonly uint DeviceSize = (uint)Marshal.SizeOf<Device>();
    private static readonly uint PacketSize = (uint)Marshal.SizeOf<MousePacket>();
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<Header>();
    private readonly InputWindow window;
    private readonly Action<Point> clicked;
    private readonly Func<bool>? blocked;
    private readonly Gesture gesture = new();
    private bool checking, superseded, disposed;

    // RegisterRawInputDevices replaces the previous registration in this process.
    // Leave another component's registration intact, including during teardown.
    private static nint? RegisteredMouse()
    {
        uint count = 0;
        if (GetRegisteredRawInputDevices(null, ref count, DeviceSize) == uint.MaxValue) throw new Win32Exception();
        if (count == 0) return null;
        var devices = new Device[count];
        if (GetRegisteredRawInputDevices(devices, ref count, DeviceSize) == uint.MaxValue) throw new Win32Exception();
        foreach (var device in devices)
            if (device.Page == 1 && device.Usage == 2) return device.Target;
        return null;
    }

    internal DesktopClick(Action<Point> clicked, Func<bool>? blocked = null)
    {
        this.clicked = clicked;
        this.blocked = blocked;
        window = new InputWindow(this);
        try
        {
            if (RegisteredMouse() != null) throw new InvalidOperationException("Raw mouse input already in use.");
            var mouse = new Device { Page = 1, Usage = 2, Flags = 0x100, Target = window.Handle }; // RIDEV_INPUTSINK
            if (!RegisterRawInputDevices(mouse, 1, DeviceSize)) throw new Win32Exception();
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (window.IsHandleCreated)
        {
            try
            {
                if (RegisteredMouse() == window.Handle)
                    RegisterRawInputDevices(new Device { Page = 1, Usage = 2, Flags = 1 }, 1, DeviceSize); // RIDEV_REMOVE
            }
            catch (Win32Exception) { }
        }
        window.Dispose();
    }

    private static bool Down(Keys key) => GetAsyncKeyState((int)key) < 0;

    private void Read(nint input)
    {
        const uint data = 0x10000003;
        uint bytes = PacketSize;
        if (GetRawInputData(input, data, out var packet, ref bytes, HeaderSize) != PacketSize || packet.Header.Type != 0)
        {
            superseded = true;
            gesture.Reset();
            return;
        }
        ushort buttons = packet.Buttons;
        if (buttons == 0 && !gesture.Tracking) return;

        // GetMessagePos is tied to this event even when the UI thread was busy.
        uint xy = GetMessagePos();
        var point = new Point((short)xy, (short)(xy >> 16));
        if (buttons == 0)
        {
            gesture.Move(point);
            return;
        }
        if (checking) superseded = true;
        bool swapped = SystemInformation.MouseButtonsSwapped;
        bool chord = Down(Keys.ShiftKey) || Down(Keys.ControlKey) || Down(Keys.Menu) ||
            Down(Keys.LWin) || Down(Keys.RWin) || Down(swapped ? Keys.LButton : Keys.RButton) ||
            Down(Keys.MButton) || Down(Keys.XButton1) || Down(Keys.XButton2);
        var button = Gesture.Button(buttons, swapped, chord);
        if (button == 1)
        {
            nint desktop = DesktopView(point);
            if (desktop != 0 && blocked?.Invoke() == true) desktop = 0;
            gesture.Start(point, desktop, GetMessageTime(), SystemInformation.DragSize,
                SystemInformation.DoubleClickSize, (uint)SystemInformation.DoubleClickTime);
        }
        else if (button == 2 && gesture.Tracking && gesture.Finish(point, DesktopView(point)) is { } click && !checking)
        {
            checking = true;
            superseded = false;
            var foreground = GetForegroundWindow();
            long time = Environment.TickCount64;
            ThreadPool.QueueUserWorkItem(_ => CheckBackground(click, time, foreground));
        }
        else gesture.Reset();
    }

    private static uint Owner(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint process);
        return process;
    }

    private static string Class(nint hwnd)
    {
        var name = new StringBuilder(48);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }

    internal static bool IsDesktop(string surface, string view, string root, bool hidden = false) =>
        view == "SHELLDLL_DefView" && root is "WorkerW" or "Progman" &&
        (hidden ? surface == view || surface == root : surface == "SysListView32");

    internal static nint DesktopView(Point point) => DesktopView(point, out _);

    private static nint DesktopView(Point point, out bool hidden)
    {
        hidden = false;
        nint surface = WindowFromPoint(point);
        uint process = Owner(surface);
        if (process == 0 || process != Owner(GetShellWindow())) return 0;
        string name = Class(surface);
        nint view = GetParent(surface);
        if (name != "SysListView32")
        {
            // Explorer's "Show desktop icons" can hide the entire list. Require
            // this exact shell hierarchy and a real, invisible list beneath it.
            if (name is not ("WorkerW" or "Progman" or "SHELLDLL_DefView")) return 0;
            view = name == "SHELLDLL_DefView" ? surface : FindWindowEx(surface, 0, "SHELLDLL_DefView", null);
            if (view == 0) return 0;
            nint list = FindWindowEx(view, 0, "SysListView32", null);
            if (list == 0 || Owner(list) != process || IsWindowVisible(list)) return 0;
            hidden = true;
        }
        nint root = GetParent(view);
        return Owner(root) == process && Owner(view) == process &&
            IsDesktop(name, Class(view), Class(root), hidden) ? surface : 0;
    }

    internal static bool IsBackground(object? child, object? role) =>
        child is 0 && role is (int)AccessibleRole.List;

    // MSAA reports the list itself for empty space, a child for icons and their
    // labels. Never ask Explorer for item names, coordinates or window contents.
    internal static bool Blank(Point point, nint surface)
    {
        if (surface == 0 || DesktopView(point, out bool hidden) != surface) return false;
        if (hidden) return true;
        IAccessible? accessible = null;
        try
        {
            return AccessibleObjectFromPoint(point, out accessible, out object child) == 0 && accessible != null &&
                IsBackground(child, accessible.get_accRole(child)) &&
                WindowFromAccessibleObject(accessible, out nint window) == 0 && window == surface;
        }
        catch (Exception e) when (e is ExternalException or InvalidCastException or ArgumentException or
            InvalidComObjectException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
        finally
        {
            if (accessible != null && Marshal.IsComObject(accessible)) Marshal.ReleaseComObject(accessible);
        }
    }

    // Keep all cross-process accessibility calls off the UI thread. At most one
    // probe can be pending, and a stalled Explorer cannot trigger a late click.
    private void CheckBackground(Click click, long time, nint foreground)
    {
        bool blank = Blank(click.Start, click.Surface) && (click.Start == click.End || Blank(click.End, click.Surface));
        try
        {
            window.BeginInvoke(() =>
            {
                checking = false;
                if (!blank || disposed || superseded || DesktopView(click.End) != click.Surface) return;
                const uint root = 2;
                if (Current(Environment.TickCount64 - time, foreground, GetForegroundWindow(), GetAncestor(click.Surface, root)))
                    clicked(click.End);
            });
        }
        catch (InvalidOperationException) { } // UI thread has exited.
    }

    // Explorer can take focus between the button-up and the result. A different
    // foreground application means the user has already switched away.
    internal static bool Current(long age, nint before, nint now, nint desktop) =>
        age < 750 && now != 0 && (now == before || now == desktop);

    internal readonly record struct Click(nint Surface, Point Start, Point End);

    internal sealed class Gesture
    {
        private Point start, previous;
        private Size drag;
        private nint list, previousList;
        private uint started, previousTime;
        internal bool Tracking => list != 0;

        // Normalize the primary button and reject chords, wheel and other buttons.
        internal static int Button(ushort flags, bool swapped, bool blocked) => blocked ? 0 :
            flags == (swapped ? 4 : 1) ? 1 : flags == (swapped ? 8 : 2) ? 2 : 0;

        private static bool Near(Point a, Point b, Size size) =>
            Math.Abs(a.X - b.X) * 2 <= size.Width && Math.Abs(a.Y - b.Y) * 2 <= size.Height;

        internal void Start(Point point, nint desktop, uint time, Size dragSize, Size doubleSize, uint doubleTime)
        {
            list = desktop;
            if (desktop == 0) return;
            if (desktop == previousList && unchecked(time - previousTime) <= doubleTime && Near(point, previous, doubleSize))
            {
                Reset();
                return;
            }
            start = point;
            started = time;
            drag = dragSize;
        }

        internal void Reset() => list = 0;

        internal void Move(Point point)
        {
            if (!Near(start, point, drag)) Reset();
        }

        internal Click? Finish(Point point, nint desktop)
        {
            bool valid = Tracking && desktop == list && Near(start, point, drag);
            Reset();
            if (!valid) return null;
            previous = start;
            previousTime = started;
            previousList = desktop;
            return new Click(desktop, start, point);
        }
    }
}
