using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace Cove;

internal sealed partial class Scene : IDisposable
{
    internal readonly Interaction State = new();
    internal float Scale { get; private set; }
    internal Bitmap Wall { get; private set; } = null!;
    internal bool FollowsSystem { get; private set; } = true;
    internal bool Fallback { get; private set; }
    private readonly Bitmap[] icons = Enumerable.Range(0, 9).Select(i => Artwork.Make(i, 160)).ToArray();
    private Bitmap? plate, panel;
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
        if (State.Panel is Pane.Calendar or Pane.Apps) ResetPanel();
        return true;
    }
    private bool darkLeft, darkRight;
    private static readonly Color Ink = Color.FromArgb(22, 31, 51), Muted = Color.FromArgb(59, 72, 95);
    private static readonly Color Blue = Color.FromArgb(31, 105, 235);
    internal long Frames { get; private set; }
    internal bool HasPanel => State.Panel != Pane.None;
    internal Rectangle DockDirty => Rectangle.FromLTRB((int)((State.Dock.Left - 32) * Scale),
        (int)((State.Dock.Top - 95) * Scale), (int)((State.Dock.Right + 32) * Scale), Wall.Height);

    internal void SetBackground(Bitmap bitmap, float dpi, bool system, bool fallback = false)
    {
        Wall?.Dispose();
        Wall = bitmap;
        FollowsSystem = system;
        Fallback = fallback;
        Scale = MathF.Min(dpi, Math.Min(bitmap.Width / 808f, bitmap.Height / 608f));
        State.Layout(bitmap.Width / Scale, bitmap.Height / Scale);
        InvalidateMaterial();
        darkLeft = Sample(0, Math.Min(Wall.Width, (int)(320 * Scale)));
        darkRight = Sample(Wall.Width - (int)(324 * Scale), Wall.Width);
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

    private static readonly (int x, int w, string name, Command action)[] menu =
        [(12,92,"Cove",Command.About),(106,58,"外观",Command.Appearance),
         (164,58,"壁纸",Command.Wallpaper),(222,76,"启动台",Command.Icons)];
    private void Header(Graphics g)
    {
        float w = State.Width;
        static Color Scrim(bool dark) => dark ? Color.FromArgb(100, 251, 251, 255) : Color.FromArgb(99, 10, 17, 40);
        using var tint = new LinearGradientBrush(new RectangleF(-1, 0, w + 2, 36), Scrim(darkLeft), Scrim(darkRight), 0f);
        tint.Blend = new Blend { Positions = [0, .34f, .66f, 1], Factors = [0, 0, 1, 1] };
        g.FillRectangle(tint, 0, 0, w, 35);
        Color left = darkLeft ? Ink : Color.White, right = darkRight ? Ink : Color.White;
        Logo(g, 19, 7, 21, left);
        foreach (var (x, span, title, action) in menu)
        {
            if (HasPanel && ((action == Command.Appearance && State.Panel == Pane.Appearance) ||
                (action == Command.Wallpaper && State.Panel == Pane.Wallpaper) ||
                (action == Command.About && State.Panel == Pane.About) ||
                (action == Command.Icons && State.Panel == Pane.Apps)))
                Glass.Fill(g, new(x + 3, 4, span - 6, 27), 7, Color.FromArgb(36, left));
            if (title == "Cove") Text(g, title, 45, 17, 15, left, true);
            else Text(g, title, x + span / 2, 17, 13.6f, left, false, StringAlignment.Center);
        }
        var stamp = DateTime.Now;
        Text(g, stamp.ToString("M月d日  ddd   HH:mm", System.Globalization.CultureInfo.GetCultureInfo("zh-CN")), w - 17, 17, 13.5f, right, false, StringAlignment.Far);
        using var lines = new Pen(right, 1.65f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = w - 193;
        // Compact status illustrations for this preview, with no system polling.
        for (int i = 0; i < 3; i++)
        {
            float r = 5 + i * 4;
            g.DrawArc(lines, cx - r, 24 - r, r * 2, r * 2, 230, 80);
        }
        using var dot = new SolidBrush(right);
        g.FillEllipse(dot, cx - 1.35f, 22, 2.7f, 2.7f);
        cx -= 34;
        g.FillPolygon(dot, [new PointF(cx - 9, 15), new(cx - 6, 15), new(cx, 10), new(cx, 24), new(cx - 6, 20), new(cx - 9, 20)]);
        g.DrawArc(lines, cx - 4, 13, 8, 8, -52, 104);
        g.DrawArc(lines, cx - 8, 10, 16, 14, -48, 96);
        cx -= 35;
        using var battery = Glass.Round(new(cx - 11, 12, 21, 10), 2.5f);
        g.DrawPath(lines, battery);
        g.DrawLine(lines, cx + 12.8f, 15.5f, cx + 12.8f, 18.5f);
        Glass.Fill(g, new(cx - 9, 14, 14, 6), 1, right);
        Text(g, "中", cx - 35, 17, 13.5f, right, false, StringAlignment.Center);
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
        using var slab = Glass.Bake(Wall, d, r, Scale, State.Material);
        g.DrawImageUnscaled(slab, pad, pad);
    }

    private void DrawDock(Graphics g)
    {
        float density = State.Density;
        float cy = State.DockY;
        float x = State.Width / 2;
        using var split = new Pen(Color.FromArgb(75, 31, 45, 79), 1);
        foreach (var sign in new[] { -1, 1 })
        {
            var dx = sign * 231 * density;
            g.DrawLine(split, x + dx, cy - 17 * density, x + dx, cy + 17 * density);
        }
        for (int i = 0; i < icons.Length; i++)
        {
            RectangleF tile = State.Tile(i);
            float mid = tile.X + tile.Width / 2;
            g.DrawImage(icons[i], tile);
            if (running.Contains(i) || (State.Selected == i && HasPanel))
            {
                var p = new RectangleF(mid - 2, cy + 27 * density, 4, 4);
                Glass.Fill(g, RectangleF.Inflate(p, .65f, .65f), 3, Color.FromArgb(100, 255, 255, 255));
                Glass.Fill(g, p, 2, Color.FromArgb(218, 14, 23, 44));
            }
            if (i == State.Hover && !HasPanel)
            {
                string caption = Interaction.Labels[i];
                float width = 30 + caption.Length * 14;
                float y = State.Dock.Top - 48 - density * State.Strength.Value * 13;
                Glass.Fill(g, new(mid - width / 2, y, width, 32), 13, Color.FromArgb(226, 21, 29, 53));
                Text(g, caption, mid, y + 15.5f, 14, Color.White, false, StringAlignment.Center);
            }
        }
    }

    public void Paint(Graphics g, Rectangle dirty)
    {
        Frames++;
        var original = g.Save();
        g.SetClip(dirty, CombineMode.Intersect);
        g.DrawImageUnscaled(Wall, 0, 0);
        Setup(g);
        if (State.MenuBar && dirty.Top < 36 * Scale)
        {
            var header = g.Save();
            g.ScaleTransform(Scale, Scale);
            Header(g);
            g.Restore(header);
        }
        if (HasPanel && State.Reveal.Value > 0)
        {
            if (builtPane != State.Panel || panel == null) BuildPanel();
            DrawPanel(g);
        }
        else if (!HasPanel && panel != null) ResetPanel();

        if (dirty.IntersectsWith(DockDirty))
        {
            if (plate == null) BakePlate();
            var d = Physical(State.Dock);
            int pad = (plate!.Width - d.Width) / 2;
            g.DrawImageUnscaled(plate, d.X - pad, d.Y - pad);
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
        Wall?.Dispose();
        foreach (var icon in icons) icon.Dispose();
        InvalidateMaterial();
    }
}
