using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Wic = System.Windows.Media.Imaging;

namespace Cove;

internal static class Wallpaper
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfo(uint action, int length, StringBuilder result, uint flags);

    internal static string? SystemPath()
    {
        const uint SPI_GETDESKWALLPAPER = 0x0073;
        var buffer = new StringBuilder(32768);
        if (SystemParametersInfo(SPI_GETDESKWALLPAPER, buffer.Capacity, buffer, 0))
        {
            string path = buffer.ToString();
            if (File.Exists(path)) return path;
        }

        try
        {
            using var desktop = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            if (desktop?.GetValue("WallPaper") is string path && File.Exists(path)) return path;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            // The per-user wallpaper cache can still be readable.
        }

        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Themes\TranscodedWallpaper");
        return File.Exists(cache) ? cache : null;
    }

    internal static Bitmap Load(string path, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try { return Decode(file, width, height); }
        catch (FileFormatException ex)
        {
            // WIC's FileFormatException inherits FormatException, not IOException.
            throw new IOException("The wallpaper image is invalid or incomplete.", ex);
        }
    }

    private static Bitmap Decode(Stream file, int width, int height)
    {
        // Identify by content so the extensionless Windows wallpaper cache works too.
        var decoder = Wic.BitmapDecoder.Create(file, Wic.BitmapCreateOptions.None, Wic.BitmapCacheOption.None);
        if (decoder is not (Wic.JpegBitmapDecoder or Wic.PngBitmapDecoder or Wic.BmpBitmapDecoder))
            throw new NotSupportedException("Expected a JPEG, PNG or BMP wallpaper.");
        var frame = decoder.Frames[0];
        int orientation = decoder is Wic.JpegBitmapDecoder && frame.Metadata is Wic.BitmapMetadata metadata &&
            metadata.GetQuery("/app1/ifd/{ushort=274}") is ushort value ? value : 1;
        if (orientation is >= 5 and <= 8) (width, height) = (height, width);

        // Use WIC's scaler directly on the uncached decoder, as BitmapImage.DecodePixelWidth
        // does. Copy only the centered crop, then rotate the smaller output if necessary.
        double scale = Math.Max((double)width / frame.PixelWidth, (double)height / frame.PixelHeight);
        var scaled = new Wic.TransformedBitmap(frame, new System.Windows.Media.ScaleTransform(scale, scale));
        var source = new Wic.FormatConvertedBitmap(scaled, System.Windows.Media.PixelFormats.Pbgra32, null, 0);
        var crop = new System.Windows.Int32Rect((source.PixelWidth - width) / 2,
            (source.PixelHeight - height) / 2, width, height);
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        try
        {
            var pixels = bitmap.LockBits(new Rectangle(0, 0, width, height),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                source.CopyPixels(crop, pixels.Scan0, checked(pixels.Stride * height), pixels.Stride);
                if (decoder is not Wic.JpegBitmapDecoder) FlattenAlpha(pixels);
            }
            finally { bitmap.UnlockBits(pixels); }

            if (orientation is >= 2 and <= 8)
                bitmap.RotateFlip(orientation switch
                {
                    2 => RotateFlipType.RotateNoneFlipX,
                    3 => RotateFlipType.Rotate180FlipNone,
                    4 => RotateFlipType.RotateNoneFlipY,
                    5 => RotateFlipType.Rotate90FlipX,
                    6 => RotateFlipType.Rotate90FlipNone,
                    7 => RotateFlipType.Rotate270FlipX,
                    _ => RotateFlipType.Rotate270FlipNone
                });
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    // The preview paints an opaque surface. Composite directly into the final crop over
    // its fallback color (#30455C). Pbgra32 has already multiplied each channel by alpha.
    private static unsafe void FlattenAlpha(BitmapData pixels)
    {
        for (int y = 0; y < pixels.Height; y++)
        {
            byte* p = (byte*)pixels.Scan0 + y * pixels.Stride;
            for (int x = 0; x < pixels.Width; x++, p += 4)
            {
                int remaining = 255 - p[3];
                if (remaining == 0) continue;
                p[0] += (byte)((92 * remaining + 127) / 255);
                p[1] += (byte)((69 * remaining + 127) / 255);
                p[2] += (byte)((48 * remaining + 127) / 255);
                p[3] = 255;
            }
        }
    }
}
