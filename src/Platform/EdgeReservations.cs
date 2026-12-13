using System.ComponentModel;
using System.Runtime.InteropServices;
using Timer = System.Windows.Forms.Timer;

namespace Cove;

// One UI-thread owner per physical monitor. Its HWNDs outlive the painted
// desktop window, which can be rebuilt in response to a work-area change.
internal sealed class EdgeReservations : IDisposable
{
    private const uint New = 0, Remove = 1, QueryPos = 2, SetPos = 3, WindowPosChanged = 9;
    private const uint TopEdge = 1, BottomEdge = 3;
    private const int Callback = 0x8000 + 121, StateChanged = 0, PosChanged = 1, FullScreenApp = 2;
    private static readonly int TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint Size;
        public nint Window;
        public uint Message, Edge;
        public int Left, Top, Right, Bottom;
        public nint Data;
        public readonly Rectangle Bounds => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [DllImport("shell32")] private static extern nuint SHAppBarMessage(uint message, ref AppBarData data);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegisterWindowMessageW(string name);
    [DllImport("user32")] private static extern bool MoveWindow(nint window, int x, int y, int width, int height, bool repaint);

    private readonly Rectangle display;
    private readonly Action changed, fullScreenChanged;
    private readonly Edge top, bottom;
    private readonly Timer timer = new();
    private bool disposed, applying, restart, displayChanging;
    private int retries;

    internal EdgeReservations(Rectangle display, Action changed, Action fullScreenChanged)
    {
        this.display = display;
        this.changed = changed;
        this.fullScreenChanged = fullScreenChanged;
        top = new Edge(this, TopEdge);
        bottom = new Edge(this, BottomEdge);
        timer.Tick += (_, _) => Apply(true);
    }

    internal Rectangle Top => top.Bounds;
    internal Rectangle Bottom => bottom.Bounds;

    // A 120 ms position callback must not submit the old monitor's rectangle
    // while the session is coalescing display changes (340 ms). Update runs
    // on the surviving monitors once the new layout has been enumerated.
    internal void DeferForDisplayChange()
    {
        timer.Stop();
        displayChanging = true;
    }

    // Heights and returned rectangles are physical pixels. Zero releases an edge.
    internal void Update(int topHeight, int bottomHeight)
    {
        if (disposed) return;
        int upper = Math.Clamp(topHeight, 0, display.Height);
        int lower = Math.Clamp(bottomHeight, 0, display.Height - upper);
        if (top.Height == upper && bottom.Height == lower && !restart && !displayChanging) return;
        if (displayChanging)
        {
            displayChanging = false;
            top.ForgetPosition();
            bottom.ForgetPosition();
        }
        top.Height = upper;
        bottom.Height = lower;
        retries = 0;
        Apply(false);
    }

    private void Schedule(int delay = 120)
    {
        if (disposed || displayChanging || timer.Enabled) return;
        timer.Interval = delay;
        timer.Start();
    }

    private void Apply(bool notify)
    {
        if (disposed || applying || displayChanging) return;
        timer.Stop();
        var before = (Top, Bottom);
        applying = true;
        try
        {
            using var route = TrayBridge.RouteAppBars();
            if (!route.Ready)
            {
                if (retries < 3) Schedule(300 * ++retries);
                return;
            }
            bool reset = restart;
            restart = false;
            if (reset || top.Height == 0) top.Release();
            if (reset || bottom.Height == 0) bottom.Release();
            bool upper = top.Position();
            bool lower = bottom.Position();
            if (upper && lower) retries = 0;
            else if (retries < 3) Schedule(300 * ++retries);
        }
        finally { applying = false; }
        if (notify && before != (Top, Bottom)) changed();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Dispose();
        using (TrayBridge.RouteAppBars())
        {
            top.Release();
            bottom.Release();
        }
        if (top.Handle != 0) top.DestroyHandle();
        if (bottom.Handle != 0) bottom.DestroyHandle();
    }

    private sealed class Edge(EdgeReservations owner, uint edge) : NativeWindow
    {
        internal int Height;
        internal Rectangle Bounds { get; private set; }
        private Rectangle proposal;
        private bool registered;
        private nint registeredTray;

        internal void ForgetPosition() => proposal = Rectangle.Empty;

        private AppBarData Request() => new()
        {
            Size = (uint)Marshal.SizeOf<AppBarData>(), Window = Handle, Message = Callback, Edge = edge,
            Left = owner.display.Left, Top = owner.display.Top, Right = owner.display.Right, Bottom = owner.display.Bottom
        };

        internal void Release()
        {
            if (!registered) return;
            registered = false;
            registeredTray = 0;
            Bounds = proposal = Rectangle.Empty;
            var data = Request();
            SHAppBarMessage(Remove, ref data);
        }

        internal bool Position()
        {
            if (Height == 0) return true;
            if (Handle == 0)
            {
                // A hidden top-level popup still gets Explorer's broadcast. A
                // message-only window would miss it. Never take focus or input.
                try
                {
                    CreateHandle(new CreateParams
                    {
                        Style = unchecked((int)0x80000000), ExStyle = 0x08000080,
                        X = owner.display.Left, Y = edge == TopEdge ? owner.display.Top : owner.display.Bottom - Height,
                        Width = owner.display.Width, Height = Height
                    });
                }
                catch (Win32Exception) { return false; }
            }
            var data = Request();
            if (!registered)
            {
                if (SHAppBarMessage(New, ref data) == 0) return false;
                registered = true;
                registeredTray = TrayBridge.ExplorerTray();
            }

            // Always start with the whole monitor, never the already reduced work area.
            // QUERYPOS subtracts other bars. Reapply our height at the approved edge.
            data = Request();
            if (SHAppBarMessage(QueryPos, ref data) == 0 || data.Bottom - data.Top < Height ||
                data.Right <= data.Left || !owner.display.Contains(data.Bounds))
            {
                Release();
                return false;
            }
            if (edge == TopEdge) data.Bottom = data.Top + Height;
            else data.Top = data.Bottom - Height;
            var next = data.Bounds;
            // SETPOS notifies other appbars, including our partner and other monitors.
            // Remember the request separately because Explorer can adjust its result.
            if (next == proposal) return true;
            if (SHAppBarMessage(SetPos, ref data) == 0 || data.Right <= data.Left || data.Bottom <= data.Top ||
                !owner.display.Contains(data.Bounds) ||
                !MoveWindow(Handle, data.Left, data.Top, data.Right - data.Left, data.Bottom - data.Top, false))
            {
                Release();
                return false;
            }
            proposal = next;
            Bounds = data.Bounds;
            return true;
        }

        protected override void WndProc(ref Message m)
        {
            if (!owner.disposed)
            {
                if (TaskbarCreated != 0 && m.Msg == TaskbarCreated)
                {
                    // Tray clients also use this broadcast to request fresh icons.
                    // With the same Explorer taskbar our AppBars are still valid.
                    // Releasing them here would throw away both reserved edges.
                    if (registered && registeredTray != 0 && registeredTray == TrayBridge.ExplorerTray()) return;
                    owner.restart = true;
                    owner.retries = 0;
                    owner.Schedule();
                }
                else if (registered && m.Msg == Callback)
                {
                    // ABN_FULLSCREENAPP is global. Recheck each display's
                    // window and client area instead of hiding every bar.
                    if ((int)m.WParam == FullScreenApp) owner.fullScreenChanged();
                    else if (!owner.applying && (int)m.WParam is StateChanged or PosChanged) owner.Schedule();
                    return;
                }
                else if (registered && m.Msg == 0x0047) // WM_WINDOWPOSCHANGED
                {
                    var data = Request();
                    using var route = owner.applying ? default : TrayBridge.RouteAppBars();
                    if (route.Ready) SHAppBarMessage(WindowPosChanged, ref data);
                }
            }
            base.WndProc(ref m);
        }
    }
}
