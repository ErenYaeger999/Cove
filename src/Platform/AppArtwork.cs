using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Cove;

// Shell extraction can involve disk I/O. Call once per identity on the STA worker.
internal static class AppArtwork
{
    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, uint flags, out nint bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageBytes;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint Colors, Important;
    }

    [DllImport("shell32", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint context, in Guid iid,
        out IShellItemImageFactory factory);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint handle);
    [DllImport("gdi32")]
    private static extern int GetDIBits(nint dc, nint bitmap, uint start, uint count,
        nint buffer, ref BitmapHeader info, uint usage);

    internal static Bitmap? Load(AppLink? pin, AppWindow? window, int pixels)
    {
        if (pixels < 1) return null;
        const string apps = @"shell:AppsFolder\";
        // Prefer the registered application or target over its .lnk to avoid arrow overlays.
        string? id = pin?.AppId ?? window?.AppId;
        string? registered = !string.IsNullOrWhiteSpace(id) ? apps + id : null;
        var paths = new[] { registered, pin?.Executable, window?.Executable, pin?.Launch };
        foreach (string? path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (!path.StartsWith(apps, StringComparison.OrdinalIgnoreCase) &&
                (!Path.IsPathFullyQualified(path) || path.StartsWith('\\') || !File.Exists(path))) continue;
            try
            {
                if (Extract(path, pixels) is { } result) return result;
            }
            catch (Exception ex) when (ex is ExternalException or IOException or ArgumentException or UnauthorizedAccessException)
            {
                // A stale shortcut or an unavailable Shell provider should not hide other apps.
            }
        }
        return window == null ? null : RunningApps.Icon(window.Handle, pixels);
    }

    private static Bitmap? Extract(string path, int pixels)
    {
        if (SHCreateItemFromParsingName(path, 0, typeof(IShellItemImageFactory).GUID, out var factory) < 0)
            return null;
        nint handle = 0;
        try
        {
            const uint BiggerSizeOK = 1, IconOnly = 4;
            int size = Math.Clamp(pixels, 48, 256);
            if (factory.GetImage(new Size(size, size), BiggerSizeOK | IconOnly, out handle) < 0 || handle == 0)
                return null;
            var dc = CreateCompatibleDC(0);
            if (dc == 0) return null;
            try { return CopyImage(dc, handle, pixels); }
            finally { DeleteDC(dc); }
        }
        finally
        {
            if (handle != 0) DeleteObject(handle);
            Marshal.ReleaseComObject(factory);
        }
    }

    // Image.FromHbitmap strips the alpha channel. Read top-down BGRA pixels instead.
    private static unsafe Bitmap? CopyImage(nint dc, nint handle, int pixels)
    {
        var info = new BitmapHeader { Size = (uint)sizeof(BitmapHeader) };
        if (GetDIBits(dc, handle, 0, 0, 0, ref info, 0) == 0 || info.Width is < 1 or > 2048 ||
            info.Height is 0 or < -2048 or > 2048) return null;
        int w = info.Width, h = Math.Abs(info.Height);
        bool opaque = info.Bits < 32;
        info = new() { Size = (uint)sizeof(BitmapHeader), Width = w, Height = -h, Planes = 1, Bits = 32 };
        using var source = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var data = source.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, source.PixelFormat);
        int left = w, top = h, right = 0, bottom = 0;
        try
        {
            if (GetDIBits(dc, handle, 0, (uint)h, data.Scan0, ref info, 0) != h) return null;
            for (int y = 0; y < h; ++y)
            {
                byte* p = (byte*)data.Scan0 + y * data.Stride;
                for (int x = 0; x < w; ++x, p += 4)
                {
                    if (opaque) p[3] = 255;
                    int a = p[3];
                    // Some third-party providers supply straight rather than premultiplied RGB.
                    if (p[0] > a || p[1] > a || p[2] > a)
                        for (int i = 0; i < 3; ++i) p[i] = (byte)((p[i] * a + 127) / 255);
                    if (a < 8) continue;
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x + 1);
                    bottom = Math.Max(bottom, y + 1);
                }
            }
        }
        finally { source.UnlockBits(data); }
        if (right <= left || bottom <= top) return null;

        // Legacy icons sometimes occupy a small corner of a jumbo Shell bitmap.
        int side = Math.Max(right - left, bottom - top);
        var crop = side < Math.Max(w, h) * .8f ? Rectangle.FromLTRB(left, top, right, bottom) : new Rectangle(0, 0, w, h);
        float scale = (float)pixels / Math.Max(crop.Width, crop.Height);
        int width = Math.Max(1, (int)Math.Round(crop.Width * scale)), height = Math.Max(1, (int)Math.Round(crop.Height * scale));
        var output = new Bitmap(pixels, pixels, PixelFormat.Format32bppPArgb);
        try
        {
            using var g = Graphics.FromImage(output);
            using var wrap = new ImageAttributes();
            wrap.SetWrapMode(WrapMode.TileFlipXY);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var dest = new Rectangle((pixels - width) / 2, (pixels - height) / 2, width, height);
            g.DrawImage(source, dest, crop.X, crop.Y, crop.Width, crop.Height, GraphicsUnit.Pixel, wrap);
            return output;
        }
        catch { output.Dispose(); throw; }
    }
}
