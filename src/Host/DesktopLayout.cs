using System.Runtime.InteropServices;

namespace Cove;

internal sealed partial class DesktopSession
{
    private readonly Dictionary<Rectangle, EdgeReservations> edges = [];
    private readonly record struct Viewport(Rectangle Display, Rectangle Area, uint Dpi);
    private Viewport[] lastLayout = [];

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal uint Size;
        internal int Left, Top, Right, Bottom;
        internal int WorkLeft, WorkTop, WorkRight, WorkBottom;
        internal uint Flags;
    }
    [DllImport("user32")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32")] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("shcore")] private static extern int GetDpiForMonitor(nint monitor, int mode, out uint dpi, out uint y);

    private void ClearLayout()
    {
        foreach (var entry in edges.Values) entry.Dispose();
        edges.Clear();
    }

    // Shell work areas already exclude our appbars. Add back just our own
    // strips so changing icon size cannot move the whole scene up a second time.
    internal static Rectangle IncludeEdges(Rectangle work, Rectangle top, Rectangle bottom) =>
        Rectangle.FromLTRB(work.Left, top.IsEmpty ? work.Top : top.Top,
            work.Right, bottom.IsEmpty ? work.Bottom : bottom.Bottom);

    private Viewport[] UpdateLayout()
    {
        if (!options.Desktop)
        {
            ClearLayout();
            return [new(Screen.PrimaryScreen!.Bounds, Screen.PrimaryScreen.WorkingArea, 0)];
        }
        var screens = options.AllScreens ? Screen.AllScreens.OrderByDescending(s => s.Primary).ToArray()
            : [Screen.PrimaryScreen!];
        foreach (var key in edges.Keys.Where(rect => !screens.Any(s => s.Bounds == rect)).ToArray())
        {
            edges[key].Dispose();
            edges.Remove(key);
        }
        return screens.Select(screen =>
        {
            var rect = screen.Bounds;
            if (!edges.TryGetValue(rect, out var bars))
                edges[rect] = bars = new EdgeReservations(rect, CheckDisplays);
            var monitor = MonitorFromPoint(rect.Location, 2);
            if (GetDpiForMonitor(monitor, 0, out uint dpi, out _) != 0 || dpi == 0) dpi = 96;
            float scale = Scene.FitScale(rect.Size, dpi / 96f);
            int Pixels(float dip) => (int)Math.Ceiling(dip * scale);
            bars.Update(options.MenuBar ? Pixels(Scene.HeaderHeight) : 0,
                options.DockAutoHide ? 0 : Pixels(Interaction.ReservedDockHeight(options.SizeMode)));

            // Screen.WorkingArea can be cached until WM_SETTINGCHANGE is dispatched.
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            var work = GetMonitorInfoW(monitor, ref info)
                ? Rectangle.FromLTRB(info.WorkLeft, info.WorkTop, info.WorkRight, info.WorkBottom)
                : screen.WorkingArea;
            return new Viewport(rect, IncludeEdges(work, bars.Top, bars.Bottom), dpi);
        }).ToArray();
    }
}
