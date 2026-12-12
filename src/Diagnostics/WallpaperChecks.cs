using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace Cove;

internal static class WallpaperChecks
{
    internal static void Run()
    {
        CheckImage(".png", ImageFormat.Png, 96, 32, 32, 16);
        CheckImage(".bmp", ImageFormat.Bmp, 32, 96, 64, 128);
        CheckImage(".jpg", ImageFormat.Jpeg, 32, 32, 37, 23);
        CheckImage("", ImageFormat.Jpeg, 96, 32, 32, 16);
        CheckTransparency();
        CheckSelection();
        CheckRejected(file => file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), "truncated PNG");
        CheckRejected(file =>
        {
            using var gif = new Bitmap(2, 2);
            gif.Save(file, ImageFormat.Gif);
        }, "GIF renamed as PNG");
    }

    private static void CheckSelection()
    {
        using var original = new Bitmap(16, 16);
        using var local = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(original)) g.Clear(Color.Blue);
        using (var g = Graphics.FromImage(local)) g.Clear(Color.Red);
        WithFile(".png", stream => original.Save(stream, ImageFormat.Png), system =>
            WithFile(".png", stream => local.Save(stream, ImageFormat.Png), path =>
            {
                var session = new WallpaperSession(() => system);
                using var initial = session.Reload(new Size(16, 16));
                CheckColor(initial.GetPixel(8, 8), Color.Blue);
                using var custom = session.Select(path, new Size(16, 16)) ?? throw new InvalidOperationException();
                CheckColor(custom.GetPixel(8, 8), Color.Red);
                using var invalid = session.Select(path + ".missing", new Size(16, 16));
                if (invalid != null || session.FollowsSystem) throw new InvalidOperationException("Rejected file changed the choice.");
                using var resized = session.Reload(new Size(25, 20));
                CheckColor(resized.GetPixel(12, 10), Color.Red);
                using var follow = session.Select(null, new Size(16, 16)) ?? throw new InvalidOperationException();
                if (!session.FollowsSystem || session.Fallback) throw new InvalidOperationException("System selection failed.");
                CheckColor(follow.GetPixel(8, 8), Color.Blue);
            }));
        var absent = new WallpaperSession(() => null);
        using var fallback = absent.Reload(new Size(28, 17));
        if (!absent.Fallback) throw new InvalidOperationException("Missing fallback.");
        CheckColor(fallback.GetPixel(5, 5), Color.FromArgb(48, 69, 92));
    }

    private static void CheckRejected(Action<FileStream> write, string description)
    {
        WithFile(".png", write, path =>
        {
            try { using var unexpected = Wallpaper.Load(path, 16, 16); }
            catch (Exception ex) when (ex is NotSupportedException or IOException)
            {
                using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return;
            }
            throw new InvalidOperationException($"Accepted {description}.");
        });
    }

    private static void CheckTransparency()
    {
        using var png = new Bitmap(96, 32, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(png))
        using (var halfRed = new SolidBrush(Color.FromArgb(128, 255, 0, 0)))
        {
            g.Clear(Color.Transparent);
            g.FillRectangle(halfRed, 32, 0, 32, 32);
            g.FillRectangle(Brushes.Lime, 64, 0, 32, 32);
        }
        WithFile(".png", file => png.Save(file, ImageFormat.Png), path =>
        {
            foreach (int height in new[] { 16, 32, 64 })
            {
                using var result = Wallpaper.Load(path, 3 * height, height);
                if (result.PixelFormat != PixelFormat.Format32bppPArgb)
                    throw new InvalidOperationException("Unexpected wallpaper pixel format.");
                for (int y = 0; y < result.Height; y++)
                    for (int x = 0; x < result.Width; x++)
                        if (result.GetPixel(x, y).A != 255)
                            throw new InvalidOperationException("Wallpaper contains residual alpha.");
                int mid = height / 2;
                CheckColor(result.GetPixel(mid, mid), Color.FromArgb(48, 69, 92), 0);
                CheckColor(result.GetPixel(height + mid, mid), Color.FromArgb(152, 34, 46), 1);
                CheckColor(result.GetPixel(2 * height + mid, mid), Color.Lime, 0);
            }
        });
    }

    private static void CheckImage(string suffix, ImageFormat format, int w, int h, int width, int height)
    {
        using var source = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(source))
        {
            g.Clear(w == h ? Color.Lime : Color.Red);
            if (w != h)
            {
                // A centered fill crops exactly 16 red pixels off each end of the long axis.
                g.FillRectangle(Brushes.Lime, w > h ? 16 : 0, h > w ? 16 : 0, 32, 32);
                g.FillRectangle(Brushes.Blue, w > h ? 48 : 0, h > w ? 48 : 0, 32, 32);
            }
        }
        WithFile(suffix, file => source.Save(file, format), path =>
        {
            using var result = Wallpaper.Load(path, width, height);
            // The source must be free even while the returned bitmap is alive.
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (result.Size != new Size(width, height))
                throw new InvalidOperationException($"Wrong {format} size: {result.Size}.");
            CheckColor(result.GetPixel(width / 10, height / 10), Color.Lime);
            CheckColor(result.GetPixel(width * 9 / 10, height * 9 / 10), w == h ? Color.Lime : Color.Blue);
        });
    }

    private static void CheckColor(Color pixel, Color expected, int tolerance = 12)
    {
        // Allow small changes from JPEG compression and interpolation.
        if (pixel.A != 255 || Math.Abs(pixel.R - expected.R) > tolerance ||
            Math.Abs(pixel.G - expected.G) > tolerance || Math.Abs(pixel.B - expected.B) > tolerance)
            throw new InvalidOperationException($"Wallpaper crop: expected {expected}, got {pixel}.");
    }

    private static void WithFile(string suffix, Action<FileStream> write, Action<string> check)
    {
        string path = Path.Combine(Path.GetTempPath(), $"Cove-{Guid.NewGuid():N}{suffix}");
        var file = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file) write(file);
            check(path);
        }
        finally { File.Delete(path); }
    }
}
