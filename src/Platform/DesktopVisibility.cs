using System.Runtime.InteropServices;
using System.Text;

namespace Cove;

internal readonly record struct DesktopVisibility(bool FullScreen, bool DockCovered, bool HeaderCovered)
{
    private const int WindowStyle = -16;
    private const uint Caption = 0x00C00000, ThickFrame = 0x00040000;
    [StructLayout(LayoutKind.Sequential)]
    private struct Edges { internal int Left, Top, Right, Bottom; }
    [DllImport("user32")] private static extern nint GetForegroundWindow();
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

    // A restored browser can straddle the reserved band without owning focus.
    // Only check an existing application handle when the pointer is in that band.
    internal static bool UnderHeader(DockApp[] apps, Point pointer)
    {
        foreach (var app in apps)
            foreach (var window in app.Windows)
            {
                nint hwnd = window.Handle;
                if (IsIconic(hwnd) || !GetWindowRect(hwnd, out var r) ||
                    !Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom).Contains(pointer)) continue;
                if (DwmGetWindowAttribute(hwnd, 9, out var frame, 16) >= 0 &&
                    !Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom).Contains(pointer)) continue;
                if (RunningApps.Matches(window)) return true;
            }
        return false;
    }

    internal static DesktopVisibility Read(Rectangle display, Rectangle area, Rectangle dock, int headerHeight, DesktopVisibility previous)
    {
        nint hwnd = GetForegroundWindow();
        if (hwnd == 0) return previous;
        if (IsIconic(hwnd) || !IsWindowVisible(hwnd)) return default;
        GetWindowThreadProcessId(hwnd, out var process);
        if (process == Environment.ProcessId) return previous;
        var name = new StringBuilder(64);
        GetClassName(hwnd, name, name.Capacity);
        if (ShellVisibility(name.ToString(), previous) is { } shell) return shell;
        if (DwmGetWindowAttribute(hwnd, 9, out var rect, 16) < 0 && !GetWindowRect(hwnd, out rect)) return default;
        var frame = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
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
