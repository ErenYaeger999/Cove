using System.Runtime.InteropServices;
using System.Text;

namespace Cove;

internal readonly record struct DesktopVisibility(bool FullScreen, bool DockCovered, bool HeaderCovered, bool Game = false)
{
    internal bool SuppressDock => FullScreen || Game;

    private const int WindowStyle = -16;
    private const uint Caption = 0x00C00000, ThickFrame = 0x00040000;
    [StructLayout(LayoutKind.Sequential)]
    private struct Edges { internal int Left, Top, Right, Bottom; }
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    private delegate bool VisitWindow(nint window, nint data);
    [DllImport("user32")] private static extern bool EnumWindows(VisitWindow visit, nint data);
    [DllImport("user32")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern bool GetWindowRect(nint hwnd, out Edges rect);
    [DllImport("user32")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32")] private static extern uint GetWindowLongW(nint hwnd, int index);
    [DllImport("user32")] private static extern bool GetClientRect(nint hwnd, out Edges rect);
    [DllImport("user32", SetLastError = true)] private static extern int MapWindowPoints(nint from, nint to, ref Edges rect, uint count);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder value, int length);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint hwnd, int key, out Edges rect, int size);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint hwnd, int key, out int value, int size);
    private static bool Covers(Rectangle display, Rectangle bounds) =>
        bounds.Contains(Rectangle.Inflate(display, -2, -2));

    internal static DesktopVisibility Evaluate(Rectangle display, Rectangle area, Rectangle foreground, Rectangle dock,
        int headerHeight, Rectangle? client = null, bool maximized = false, uint style = 0)
    {
        // An auto-hidden taskbar can make the work area equal to the entire screen.
        // Custom title bars can even extend the maximized client over the whole frame.
        bool framed = (style & Caption) == Caption || (style & ThickFrame) != 0;
        bool full = Covers(display, foreground) && !(maximized && framed) &&
            (client is { } content ? Covers(display, content) : !framed);
        dock.Offset(area.Location);
        var header = new Rectangle(area.Left, area.Top, area.Width, headerHeight);
        return new(full, foreground.IntersectsWith(dock), foreground.IntersectsWith(header));
    }

    // Explorer's tray temporarily takes focus without uncovering the application.
    internal static DesktopVisibility? ShellVisibility(string name, DesktopVisibility previous) => name switch
    {
        "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow" or
            "TopLevelWindowForOverflowXamlIsland" => previous,
        "Progman" or "WorkerW" => default(DesktopVisibility),
        _ => null
    };

    private static Rectangle Bounds(nint hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, 9, out Edges rect, 16) < 0 && !GetWindowRect(hwnd, out rect)) return Rectangle.Empty;
        return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    internal static bool IsApplicationOn(Rectangle display, Rectangle frame, uint extended, bool cloaked)
    {
        const uint transparent = 0x20, tool = 0x80, noActivate = 0x08000000;
        return !cloaked && (extended & (transparent | tool | noActivate)) == 0 &&
            frame.Width > 0 && frame.Height > 0 && frame.IntersectsWith(display);
    }

    // When focus is on another monitor, inspect this display in z-order.
    // Stop at the first real application, even if it only partially covers a
    // full-screen window underneath. Never reuse a minimized or cloaked window.
    private static (nint Window, Rectangle Frame) TopApplication(Rectangle display)
    {
        (nint, Rectangle) found = default;
        var name = new StringBuilder(64);
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || IsIconic(window)) return true;
            GetWindowThreadProcessId(window, out uint pid);
            if (pid == 0 || pid == Environment.ProcessId || !GetWindowRect(window, out var rect) ||
                !Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom).IntersectsWith(display)) return true;
            var frame = Bounds(window);
            bool cloaked = DwmGetWindowAttribute(window, 14, out int value, sizeof(int)) >= 0 && value != 0;
            if (!IsApplicationOn(display, frame, GetWindowLongW(window, -20), cloaked)) return true;
            GetClassName(window, name, name.Capacity);
            if (ShellVisibility(name.ToString(), default) != null) return true;
            found = (window, frame);
            return false;
        }, 0);
        return found;
    }

    // A full-screen player on this monitor may not own keyboard focus.
    // Inspect its z-order only once, after a completed corner dwell.
    internal static bool BlocksCorner(Rectangle display)
    {
        if (GetForegroundWindow() == 0) return true;
        var (hwnd, frame) = TopApplication(display);
        return hwnd != 0 && Inspect(hwnd, frame, display, display, Rectangle.Empty, 0).FullScreen;
    }

    internal static DesktopVisibility Read(Rectangle display, Rectangle area, Rectangle dock, int headerHeight,
        DesktopVisibility previous, GameDetector games)
    {
        nint hwnd = GetForegroundWindow(), foreground = hwnd;
        if (hwnd == 0) return previous;
        GetWindowThreadProcessId(hwnd, out var process);
        var name = new StringBuilder(64);
        GetClassName(hwnd, name, name.Capacity);
        var shell = ShellVisibility(name.ToString(), previous);
        bool transient = process == Environment.ProcessId || shell.HasValue;
        if (transient && !previous.SuppressDock) return shell ?? previous;
        var frame = transient || IsIconic(hwnd) || !IsWindowVisible(hwnd) ? Rectangle.Empty : Bounds(hwnd);
        // A transient tool window (e.g. a volume overlay) need not expose
        // the desktop. Recheck the application underneath it in z-order.
        if (previous is { Game: true, FullScreen: true } && !frame.IsEmpty && !Covers(display, frame) &&
            !IsApplicationOn(display, frame, GetWindowLongW(hwnd, -20), false))
            frame = Rectangle.Empty;
        if (frame.IsEmpty || !display.IntersectsWith(frame))
        {
            (hwnd, frame) = TopApplication(display);
            if (hwnd == 0) return default;
        }
        var visibility = Inspect(hwnd, frame, display, area, dock, headerHeight);
        return visibility with { Game = games.IsGame(hwnd, display, visibility.FullScreen, hwnd == foreground, previous) };
    }

    private static DesktopVisibility Inspect(nint hwnd, Rectangle frame, Rectangle display, Rectangle area, Rectangle dock, int headerHeight)
    {
        if (!Covers(display, frame)) return Evaluate(display, area, frame, dock, headerHeight);

        // Map the entire RECT so mirrored windows and negative monitor origins work.
        // A zero offset is valid for a client at the primary screen origin.
        Rectangle? client = null;
        if (GetClientRect(hwnd, out var bounds) &&
            (MapWindowPoints(hwnd, 0, ref bounds, 2) != 0 || Marshal.GetLastPInvokeError() == 0))
            client = Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        return Evaluate(display, area, frame, dock, headerHeight, client, IsZoomed(hwnd), GetWindowLongW(hwnd, WindowStyle));
    }
}
