using System.IO;
using System.Runtime.InteropServices;

namespace Cove;

// Only a successful decode commits a manual selection. null means follow Windows.
internal sealed class WallpaperSession(Func<string?> systemPath)
{
    private string? selected;
    internal string? Selected => selected;
    internal bool FollowsSystem => selected == null;
    internal bool Fallback { get; private set; }

    internal Bitmap? Select(string? path, Size viewport)
    {
        try
        {
            var file = path ?? systemPath() ?? throw new FileNotFoundException();
            var bitmap = Wallpaper.Load(file, viewport.Width, viewport.Height);
            selected = path;
            Fallback = false;
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or
            UnauthorizedAccessException or COMException or InvalidOperationException or System.Security.SecurityException)
        {
            return null;
        }
    }

    internal Bitmap Reload(Size viewport)
    {
        var image = Select(selected, viewport);
        if (image != null) return image;
        Fallback = true;
        var empty = new Bitmap(viewport.Width, viewport.Height, Glass.Argb);
        using var g = Graphics.FromImage(empty);
        g.Clear(Color.FromArgb(48, 69, 92));
        return empty;
    }
}
