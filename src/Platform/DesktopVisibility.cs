using System.Runtime.InteropServices;
using System.Text;

namespace Cove;

internal readonly record struct DesktopVisibility(bool FullScreen, bool DockCovered, bool HeaderCovered)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Edges { internal int Left, Top, Right, Bottom; }
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern bool GetWindowRect(nint hwnd, out Edges rect);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder value, int length);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint hwnd, int key, out Edges rect, int size);
    internal static DesktopVisibility Evaluate(Rectangle display, Rectangle area, Rectangle foreground, Rectangle dock, int headerHeight)
    {
        var inside = Rectangle.Inflate(display, -2, -2);
        bool full = foreground.Contains(inside);
        dock.Offset(area.Location);
        var header = new Rectangle(area.Left, area.Top, area.Width, headerHeight);
        return new(full, foreground.IntersectsWith(dock), foreground.IntersectsWith(header));
    }

    internal static DesktopVisibility Read(Rectangle display, Rectangle area, Rectangle dock, int headerHeight, DesktopVisibility previous)
    {
        nint hwnd = GetForegroundWindow();
        if (hwnd == 0 || IsIconic(hwnd) || !IsWindowVisible(hwnd)) return default;
        GetWindowThreadProcessId(hwnd, out var process);
        if (process == Environment.ProcessId) return previous;
        var name = new StringBuilder(64);
        GetClassName(hwnd, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return default;
        if (DwmGetWindowAttribute(hwnd, 9, out var rect, 16) < 0 && !GetWindowRect(hwnd, out rect)) return default;
        return Evaluate(display, area, Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom), dock, headerHeight);
    }
}
