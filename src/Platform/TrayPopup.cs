using System.Runtime.InteropServices;

namespace Cove;

// Some tray implementations keep the host active while tracking a native menu.
// Others use a non-activating popup on a different thread. Check once per request.
internal static class TrayPopup
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiInfo
    {
        internal int Size, Flags;
        internal nint Active, Focus, Capture, Menu, Move, Caret;
        internal Rect CaretRect;
    }

    private delegate bool Visit(nint hwnd, nint data);
    [DllImport("user32")] private static extern bool EnumWindows(Visit callback, nint data);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo info);
    [DllImport("user32")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32")] private static extern uint GetWindowLongW(nint hwnd, int index);

    internal static bool Visible(nint owner, uint pid, Point screen)
    {
        uint thread = GetWindowThreadProcessId(owner, out uint registered);
        if (thread == 0 || registered != pid) return false;
        var info = new GuiInfo { Size = Marshal.SizeOf<GuiInfo>() };
        if (GetGUIThreadInfo(thread, ref info) && (info.Menu != 0 || (info.Flags & 0x14) != 0)) return true;
        bool found = false;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || TrayBridge.Owner(window) != pid ||
                (GetWindowLongW(window, -16) & 0x80000000) == 0 || !GetWindowRect(window, out var rect)) return true;
            var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            if (bounds.Width <= 0 || bounds.Height <= 0) return true;
            found = Rectangle.Inflate(bounds, 64, 64).Contains(screen);
            return !found;
        }, 0);
        return found;
    }
}
