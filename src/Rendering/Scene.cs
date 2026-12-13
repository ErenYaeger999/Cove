using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace Cove;

internal sealed partial class Scene : IDisposable
{
    // Temporary, per display. Never change the saved MenuBar preference for a game.
    internal bool GameActive { get; set; }
    internal bool HeaderVisible => State.MenuBar && !GameActive;

    internal readonly Interaction State = new();
    internal float Scale { get; private set; }
    internal const float HeaderHeight = 35;
    internal static float FitScale(Size size, float dpi) =>
        MathF.Min(dpi, Math.Min(size.Width / 808f, size.Height / 608f));
    private sealed class Backdrop(Bitmap pixels)
    {
        internal readonly Bitmap Pixels = pixels;
        internal int Users = 1;
        internal void Release() { if (--Users == 0) Pixels.Dispose(); }
    }
    private Backdrop? background;
    internal Bitmap Wall => background?.Pixels!;
    internal bool FollowsSystem { get; private set; } = true;
    internal bool Fallback { get; private set; }
    private readonly Bitmap[] icons = Enumerable.Range(0, 9).Select(i => Artwork.Make(i, 160)).ToArray();
    private Bitmap? plate, panel, settingsGlass;
    private Pane builtPane;
    private Rectangle panelArea;
    private readonly List<(RectangleF rect, Command action)> buttons = [];
    private readonly HashSet<int> running = [1, 2, 4];
    private int keyboard = -1;
    private DateTime iconDate = DateTime.Today;
    internal bool RefreshDate()
    {
        if (iconDate == DateTime.Today) return false;
        iconDate = DateTime.Today;
        icons[6].Dispose();
        icons[6] = Artwork.Make(6, 160);
        if (builtPane is Pane.Calendar or Pane.Apps) ResetPanel();
        return true;
    }
    private bool darkLeft, darkRight;
    private static readonly Color Ink = Color.FromArgb(16, 25, 45), Muted = Color.FromArgb(36, 49, 73);
    private static readonly Color Blue = Color.FromArgb(18, 91, 220);
    internal long Frames { get; private set; }
    internal bool HasPanel => State.Panel != Pane.None;
    private bool nativeBlur;
    internal void SetBackdrop(bool enabled)
    {
        if (nativeBlur == enabled) return;
        nativeBlur = enabled;
        InvalidateMaterial();
    }
    internal Rectangle DockSurface
    {
        get
        {
            var rect = Physical(State.Dock);
            rect.Y += (int)MathF.Round((Wall.Height - rect.Y + 100 * Scale) * (1 - DockReveal.Value));
            return rect;
        }
    }
    internal Rectangle PopupSurface => panelArea with { Y = panelArea.Y + PanelOffset };
    internal Rectangle DockDirty => Rectangle.FromLTRB((int)((State.Dock.Left - 150) * Scale),
        (int)((State.Dock.Top - 95) * Scale), (int)((State.Dock.Right + 150) * Scale), Wall.Height);

    internal void SetBackground(Bitmap bitmap, float dpi, bool system, bool fallback = false)
    {
        background?.Release();
        background = new Backdrop(bitmap);
        FollowsSystem = system;
        Fallback = fallback;
        Scale = FitScale(bitmap.Size, dpi);
        State.Layout(bitmap.Width / Scale, bitmap.Height / Scale);
        LayoutApps();
        InvalidateMaterial();
        darkLeft = Sample(0, Math.Min(Wall.Width, (int)(104 * Scale)));
        darkRight = Sample(Wall.Width - (int)(365 * Scale), Wall.Width);
        if (HasPanel) PreparePanel(State.Panel, State.Selected);
    }

    // All display hosts run on the same STA. Only the immutable wallpaper can
    // be shared. Compare decoded rows once, so file edits, crops and different
    // resolutions never reuse stale content.
    internal bool ShareWallpaper(Scene other)
    {
        if (background == null || other.background == null) return false;
        if (background == other.background) return true;
        if (!SamePixels(Wall, other.Wall)) return false;
        background.Release();
        background = other.background;
        background.Users++;
        return true;
    }

    private static unsafe bool SamePixels(Bitmap first, Bitmap second)
    {
        if (first.Size != second.Size) return false;
        var rect = new Rectangle(Point.Empty, first.Size);
        int length = checked(rect.Width * 4);
        var a = first.LockBits(rect, ImageLockMode.ReadOnly, Glass.Argb);
        try
        {
            var b = second.LockBits(rect, ImageLockMode.ReadOnly, Glass.Argb);
            try
            {
                for (int y = 0; y < rect.Height; y++)
                    if (!new ReadOnlySpan<byte>((byte*)a.Scan0 + y * a.Stride, length).SequenceEqual(
                        new ReadOnlySpan<byte>((byte*)b.Scan0 + y * b.Stride, length))) return false;
            }
            finally { second.UnlockBits(b); }
        }
        finally { first.UnlockBits(a); }
        return true;
    }

    // Each text group picks its own polarity. The scrim is continuous between them.
    private bool Sample(int first, int last)
    {
        double sum = 0; int count = 0;
        for (int x = first; x < last; x += 11)
            for (int y = 0; y < 32 * Scale; y += 5)
            {
                var c = Wall.GetPixel(x, y);
                sum += (.2126 * c.R + .7152 * c.G + .0722 * c.B) / 255;
                count++;
            }
        return sum / count > .59;
    }

    private void InvalidateMaterial()
    {
        plate?.Dispose();
        plate = null;
        controlsGlass?.Dispose();
        controlsGlass = null;
        trayGlass?.Dispose();
        trayGlass = null;
        settingsGlass?.Dispose();
        settingsGlass = null;
        ResetPanel();
    }

    internal void ResetPanel()
    {
        panel?.Dispose();
        panel = null;
        buttons.Clear();
        keyboard = -1;
    }

    private Rectangle Physical(RectangleF r) => Rectangle.Round(
        new RectangleF(r.X * Scale, r.Y * Scale, r.Width * Scale, r.Height * Scale));

    private static void Text(Graphics g, string s, float x, float y, float size,
        Color color, bool bold = false, StringAlignment align = StringAlignment.Near)
    {
        using var font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var format = new StringFormat
        {
            Alignment = align,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var brush = new SolidBrush(color);
        g.DrawString(s, font, brush, new PointF(x, y), format);
    }

    private static void Setup(Graphics g)
    {
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    }

    private static void Logo(Graphics g, float x, float y, float s, Color color)
    {
        using var brush = new SolidBrush(color);
        var save = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(s / 24, s / 24);
        using var sail = new GraphicsPath();
        sail.AddBezier(12, 1, 12, 1, 11, 9, 2, 16);
        sail.AddLine(2, 16, 12, 16);
        sail.CloseFigure();
        sail.AddPolygon([new PointF(14, 6), new(14, 16), new(21, 16)]);
        sail.AddPolygon([new PointF(1, 18), new(23, 18), new(19, 22), new(6, 22)]);
        g.FillPath(brush, sail);
        g.Restore(save);
    }

    private void Header(Graphics g)
    {
        float w = State.Width;
        Color Scrim(bool dark) => dark ? Color.FromArgb(Options.Desktop ? 188 : 100, 251, 251, 255)
            : Color.FromArgb(Options.Desktop ? 175 : 99, 10, 17, 40);
        using var tint = new LinearGradientBrush(new RectangleF(-1, 0, w + 2, 36), Scrim(darkLeft), Scrim(darkRight), 0f);
        tint.Blend = new Blend { Positions = [0, .34f, .66f, 1], Factors = [0, 0, 1, 1] };
        g.FillRectangle(tint, 0, 0, w, HeaderHeight);
        Color left = darkLeft ? Ink : Color.White, right = darkRight ? Ink : Color.White;
        if (Highlight == Command.About)
            Glass.Fill(g, new(12, 3, 92, 29), 8, Color.FromArgb(darkLeft ? 22 : 36, left));
        Logo(g, 19, 7, 21, left);
        Text(g, "Cove", 45, 17, 15, left, true);
        Glyph(g, "\uE70D", 95, HeaderHeight / 2, 10, left);
        DrawHeaderMedia(g);
        DrawHeaderTray(g, right);
        DrawStatus(g, right);
    }

    private void BakePlate()
    {
        Rectangle d = Physical(State.Dock);
        int pad = (int)Math.Ceiling(22 * Scale);
        plate = new Bitmap(d.Width + pad * 2, d.Height + pad * 2, Glass.Argb);
        using var g = Graphics.FromImage(plate);
        Setup(g);
        float r = d.Height * .46f;
        Glass.Shadow(g, new(pad, pad, d.Width, d.Height), r, Scale);
        using var slab = Material(d, r, false);
        g.DrawImageUnscaled(slab, pad, pad);
    }

    private Bitmap Material(Rectangle rect, float radius, bool popup) =>
        Options.Desktop && State.Material != Finish.Solid
            ? Glass.Coating(rect.Size, radius, Scale, State.Material, popup, nativeBlur)
            : Glass.Bake(Wall, rect, radius, Scale, State.Material, popup);

    public void Paint(Graphics g, Rectangle dirty)
    {
        Frames++;
        var original = g.Save();
        g.SetClip(dirty, CombineMode.Intersect);
        if (Options.Desktop)
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            using var empty = new SolidBrush(Color.FromArgb(0, 0, 0, 0));
            g.FillRectangle(empty, dirty);
            g.CompositingMode = CompositingMode.SourceOver;
        }
        else g.DrawImageUnscaled(Wall, 0, 0);
        if (GameActive)
        {
            // The all-transparent frame also releases the layered window's hit targets.
            g.Restore(original);
            return;
        }
        Setup(g);
        if (State.MenuBar && dirty.Top < 36 * Scale)
        {
            var header = g.Save();
            g.ScaleTransform(Scale, Scale);
            Header(g);
            g.Restore(header);
        }
        if (HasPanel && State.Reveal.Value > 0 && dirty.IntersectsWith(PanelDirty))
        {
            PreparePanel(State.Panel, State.Selected);
            DrawPanel(g);
        }

        if (DockReveal.Value > 0 && dirty.IntersectsWith(DockDirty))
        {
            if (plate == null) BakePlate();
            var d = Physical(State.Dock);
            g.TranslateTransform(0, DockSurface.Y - d.Y);
            int pad = (plate!.Width - d.Width) / 2;
            g.DrawImageUnscaled(plate, d.X - pad, d.Y - pad);
            Reflect(g, d, d.Height * .46f);
            g.ScaleTransform(Scale, Scale);
            DrawDock(g);
        }
        g.Restore(original);
    }

    public Bitmap Snapshot()
    {
        var frame = new Bitmap(Wall.Width, Wall.Height, Glass.Argb);
        using var g = Graphics.FromImage(frame);
        Paint(g, new(Point.Empty, frame.Size));
        return frame;
    }

    public void Dispose()
    {
        background?.Release();
        background = null;
        foreach (var icon in icons) icon.Dispose();
        foreach (var icon in appIcons.Values) icon.Dispose();
        appIcons.Clear();
        InvalidateMaterial();
    }
}
