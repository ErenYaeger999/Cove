using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Cove;

// Rebuild only on background, geometry or material changes. The preview never
// captures other windows. The optical model works on a local, bounded crop.
internal static partial class Glass
{
    // In the first quadrant, F(x)+F(y)=1. The fourth-order term keeps three
    // derivatives continuous at the tangent. Use the gradient for the edges.
    private static float F(float x) => x * x * x * x * (2 - x) * (2 - x);
    private static float D(float x) => x * x * x * (2 - x) * (8 - 6 * x);
    private static byte Byte(float n) => (byte)Math.Clamp(n + .5f, 0, 255);
    internal const PixelFormat Argb = PixelFormat.Format32bppPArgb;

    // Both blur scales live only during the bake. Overscan prevents a seam
    // when an edge borrows light from outside the glass footprint.
    private static Bitmap Defocus(Bitmap wall, Rectangle crop, float blur)
    {
        using var small = new Bitmap(Math.Max(2, (int)(crop.Width / blur)), Math.Max(2, (int)(crop.Height / blur)), Argb);
        using var clamp = new ImageAttributes();
        clamp.SetWrapMode(WrapMode.TileFlipXY);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(wall, new Rectangle(Point.Empty, small.Size), crop.X, crop.Y, crop.Width, crop.Height, GraphicsUnit.Pixel, clamp);
        }
        var result = new Bitmap(crop.Width, crop.Height, Argb);
        using var canvas = Graphics.FromImage(result);
        canvas.PixelOffsetMode = PixelOffsetMode.Half;
        canvas.InterpolationMode = InterpolationMode.HighQualityBilinear;
        canvas.DrawImage(small, new Rectangle(Point.Empty, crop.Size), 0, 0, small.Width, small.Height, GraphicsUnit.Pixel, clamp);
        return result;
    }

    internal static unsafe Bitmap Bake(Bitmap wall, Rectangle bounds, float radius, float scale,
        Finish material, bool panel = false)
    {
        int width = bounds.Width, height = bounds.Height;
        var crop = Rectangle.Inflate(bounds, (int)(26 * scale), (int)(26 * scale));
        crop.Intersect(new Rectangle(Point.Empty, wall.Size));
        if (material == Finish.Clear) return Liquid(wall, bounds, crop, radius, scale, panel);
        using var blur = Defocus(wall, crop, Math.Max(1, (panel ? 30 : 20) * scale));
        using var sharp = Defocus(wall, crop, Math.Max(1, (panel ? 13 : 2.8f) * scale));
        var result = new Bitmap(width, height, Argb);
        var bd = blur.LockBits(new(Point.Empty, crop.Size), ImageLockMode.ReadOnly, Argb);
        var sd = sharp.LockBits(new(Point.Empty, crop.Size), ImageLockMode.ReadOnly, Argb);
        var target = result.LockBits(new(Point.Empty, result.Size), ImageLockMode.WriteOnly, Argb);
        try
        {
            float r = Math.Clamp(radius, 1, Math.Min(width, height) * .5f);
            for (int y = 0; y < height; y++)
            {
                byte* row = (byte*)target.Scan0 + y * target.Stride;
                float dy = y + .5f - height * .5f;
                float v = Math.Max(0, (Math.Abs(dy) - height * .5f + r) / r);
                float edgeY = F(v), gy = Math.Sign(dy) * D(v);
                for (int x = 0; x < width; x++)
                {
                    float dx = x + .5f - width * .5f;
                    float u = Math.Max(0, (Math.Abs(dx) - width * .5f + r) / r);
                    float gx = Math.Sign(dx) * D(u);
                    float inv = 1 / Math.Max(.01f, MathF.Sqrt(gx * gx + gy * gy));
                    float dist = (1 - F(u) - edgeY) * inv * r;
                    if (dist < -.5f) continue;
                    float coverage = Math.Min(1, dist + .5f);
                    float nx = gx * inv, ny = gy * inv;
                    float d = Math.Max(0, dist / scale);
                    float rim = Math.Clamp(1 - d / 5, 0, 1);
                    float bend = 2 * scale * rim * rim;
                    int xx = Math.Clamp((int)(bounds.X - crop.X + x + .5f - nx * bend), 0, crop.Width - 1);
                    int yy = Math.Clamp((int)(bounds.Y - crop.Y + y + .5f - ny * bend), 0, crop.Height - 1);
                    var b = (byte*)bd.Scan0 + yy * bd.Stride + xx * 4;
                    var s = (byte*)sd.Scan0 + yy * sd.Stride + xx * 4;
                    float light = Math.Abs(ny * .83f + nx * .55f);
                    float line = Math.Clamp(1.35f - d, 0, 1);
                    float spec = (.12f + .49f * light) * line + .085f * light * rim;
                    float clarity = panel ? .08f : .03f;
                    float tint = panel ? .81f : .44f;
                    float diffuse = panel ? .08f : Math.Clamp(.55f - y / (float)height, 0, 1) * .18f;
                    for (int c = 0; c < 3; c++)
                    {
                        float tone = panel ? (c == 0 ? 255 : c == 1 ? 248 : 244) : (c == 0 ? 255 : c == 1 ? 239 : 235);
                        float value = b[c] + (s[c] - b[c]) * clarity;
                        value += (tone - value) * tint;
                        value += (255 - value) * diffuse;
                        if (material == Finish.Solid) value = panel ? tone : tone - 20;
                        row[x * 4 + c] = Byte((value + (255 - value) * spec) * coverage);
                    }
                    row[x * 4 + 3] = Byte(255 * coverage);
                }
            }
        }
        finally
        {
            result.UnlockBits(target);
            sharp.UnlockBits(sd);
            blur.UnlockBits(bd);
        }
        return result;
    }

    internal static GraphicsPath Round(RectangleF rect, float radius)
    {
        radius = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2);
        var path = new GraphicsPath();
        float d = 2 * radius;
        if (d <= 0) { path.AddRectangle(rect); return path; }
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void Fill(Graphics g, RectangleF rect, float radius, Color color)
    {
        using var path = Round(rect, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    // A second, shallow surface. Light comes from above and left, with a thin
    // reflection opposite the key and a contact shadow just below the control.
    internal static void Lens(Graphics g, RectangleF rect, float radius, int opacity, bool raised = false)
    {
        using var outline = Round(rect, radius);
        if (raised)
        {
            var lower = rect;
            lower.Offset(0, 1.45f);
            Fill(g, lower, radius, Color.FromArgb(18, 15, 32, 59));
        }
        using var body = new LinearGradientBrush(rect,
            Color.FromArgb(Math.Min(255, opacity + 34), 255, 255, 255),
            Color.FromArgb(Math.Max(0, opacity - 17), 241, 247, 255), 78f);
        g.FillPath(body, outline);
        using var rim = new LinearGradientBrush(RectangleF.Inflate(rect, 2, 2), Color.White, Color.Transparent, 78f);
        rim.InterpolationColors = new ColorBlend
        {
            Positions = [0, .21f, .74f, 1],
            Colors = [Color.FromArgb(216,Color.White),Color.FromArgb(108,Color.White),
                Color.FromArgb(30,Color.White),Color.FromArgb(125,Color.White)]
        };
        using var edge = new Pen(rim, .84f);
        g.DrawPath(edge, outline);
    }

    internal static void Shadow(Graphics g, RectangleF rect, float radius, float scale)
    {
        for (int i = 13; i > 0; i--)
        {
            float extent = i * scale;
            var b = RectangleF.Inflate(rect, extent, extent);
            b.Offset(0, scale * 5);
            Fill(g, b, radius + extent, Color.FromArgb(1 + (13 - i) * 6 / 13, 7, 13, 35));
        }
    }
}
