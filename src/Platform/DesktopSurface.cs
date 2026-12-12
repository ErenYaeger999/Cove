using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Cove;

// A top-down DIB is shared between GDI+ and the window compositor. A zero-alpha
// pixel in a per-pixel layered window passes input to the application underneath.
internal sealed unsafe class DesktopSurface : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public uint Length;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int X, Y;
        public uint Colors, Important;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Edges { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Layer
    {
        public uint Length;
        public nint Destination;
        public Point* Position;
        public Size* Dimensions;
        public nint Source;
        public Point* Origin;
        public uint Key;
        public uint* Blend;
        public uint Flags;
        public Edges* Dirty;
    }
    [DllImport("gdi32", SetLastError = true)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32", SetLastError = true)] private static extern nint CreateDIBSection(nint dc, ref Header header, uint usage, out nint bits, nint file, uint offset);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc, nint bitmap);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint bitmap);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
    [DllImport("user32", SetLastError = true)] private static extern bool UpdateLayeredWindowIndirect(nint window, ref Layer info);

    private nint dc, dib, previous;
    private readonly Bitmap frame;
    private readonly Graphics graphics;
    private bool initialized;
    internal Size Size { get; }

    internal DesktopSurface(Size size)
    {
        Size = size;
        var header = new Header { Length = (uint)sizeof(Header), Width = size.Width, Height = -size.Height, Planes = 1, Bits = 32 };
        try
        {
            dc = CreateCompatibleDC(0);
            if (dc == 0) throw new Win32Exception();
            dib = CreateDIBSection(dc, ref header, 0, out nint bits, 0, 0);
            if (dib == 0 || bits == 0) throw new Win32Exception();
            previous = SelectObject(dc, dib);
            if (previous == 0) throw new Win32Exception();
            frame = new Bitmap(size.Width, size.Height, checked(4 * size.Width), Glass.Argb, bits);
            graphics = Graphics.FromImage(frame);
        }
        catch { Dispose(); throw; }
    }

    internal void Present(nint handle, Scene scene, Rectangle region)
    {
        var full = new Rectangle(Point.Empty, Size);
        region = initialized ? Rectangle.Intersect(region, full) : full;
        if (region.Width <= 0 || region.Height <= 0) return;
        scene.Paint(graphics, region);
        graphics.Flush(System.Drawing.Drawing2D.FlushIntention.Sync);
        Size size = Size;
        Point origin = Point.Empty;
        uint blend = 0x01FF0000; // AC_SRC_OVER, 0, 255, AC_SRC_ALPHA
        var rect = new Edges { Left = region.Left, Top = region.Top, Right = region.Right, Bottom = region.Bottom };
        var info = new Layer
        {
            Length = (uint)sizeof(Layer),
            Source = dc,
            Origin = &origin,
            Dimensions = &size,
            Blend = &blend,
            Flags = 2,
            Dirty = initialized ? &rect : null
        };
        if (!UpdateLayeredWindowIndirect(handle, ref info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        initialized = true;
    }

    public void Dispose()
    {
        if (dc == 0) return;
        graphics?.Dispose();
        frame?.Dispose();
        if (previous != 0) SelectObject(dc, previous);
        if (dib != 0) DeleteObject(dib);
        DeleteDC(dc);
        dc = 0;
    }
}
