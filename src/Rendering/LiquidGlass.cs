using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Cove;

internal static partial class Glass
{
    // The source is an opaque PArgb wallpaper. Keep the channels in memory order (BGR).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe float Bilinear(BitmapData source, float x, float y, int channel)
    {
        x = Math.Clamp(x, 0, source.Width - 1);
        y = Math.Clamp(y, 0, source.Height - 1);
        int i = (int)x, j = (int)y;
        int next = (i + 1 < source.Width) ? 4 : 0;
        var a = (byte*)source.Scan0 + j * source.Stride + i * 4 + channel;
        var b = j + 1 < source.Height ? a + source.Stride : a;
        float upper = *a + (a[next] - *a) * (x - i);
        float lower = *b + (b[next] - *b) * (x - i);
        return upper + (lower - upper) * (y - j);
    }

    private static float Saturate(float x) => Math.Clamp(x, 0, 1);

    // Each control bends the already softened image under its own edge.
    // Only read from the immutable source so adjacent pixels cannot smear.
    internal static unsafe void RefractInset(Bitmap source, Bitmap target, Rectangle area, float radius, float scale)
    {
        var whole = new Rectangle(Point.Empty, source.Size);
        if (target.Size != source.Size || !whole.Contains(area)) return;
        var src = source.LockBits(whole, ImageLockMode.ReadOnly, Argb);
        try
        {
            var dst = target.LockBits(area, ImageLockMode.ReadWrite, Argb);
            try
            {
                float hw = area.Width * .5f, hh = area.Height * .5f, band = 5.5f * scale;
                for (int y = 0; y < area.Height; y++)
                {
                    byte* pixel = (byte*)dst.Scan0 + y * dst.Stride;
                    float dy = y + .5f - hh, b = hh - Math.Abs(dy);
                    for (int x = 0; x < area.Width; x++, pixel += 4)
                    {
                        float dx = x + .5f - hw, a = hw - Math.Abs(dx);
                        if (a >= radius && b >= band) continue;
                        float vx = Math.Max(0, radius - a), vy = Math.Max(0, radius - b);
                        float length = MathF.Sqrt(vx * vx + vy * vy);
                        float d = radius - length;
                        if (d <= 0 || d >= band || length <= 0) continue;
                        float k = 1 - d / band, delta = k * k * (4.6f * scale) / length;
                        float sx = area.Left + x + Math.Sign(dx) * vx * delta;
                        float sy = area.Top + y + Math.Sign(dy) * vy * delta;
                        for (int c = 0; c < 3; c++)
                            pixel[c] = Byte(MathF.Min(pixel[3], Bilinear(src, sx, sy, c) * (1 - .095f * k * k)));
                    }
                }
            }
            finally { target.UnlockBits(dst); }
        }
        finally { source.UnlockBits(src); }
    }

    // Signed distance in pixels. Straight edges use their exact distance.
    // In corners the implicit curve's gradient supplies the refracting normal.
    private static float Distance(float dx, float dy, float hw, float hh, float r, out float nx, out float ny)
    {
        float a = hw - Math.Abs(dx), b = hh - Math.Abs(dy);
        if (a >= r || b >= r)
        {
            nx = a < b ? Math.Sign(dx) : 0;
            ny = b <= a ? Math.Sign(dy) : 0;
            return Math.Min(a, b);
        }
        float u = 1 - a / r, v = 1 - b / r;
        float gx = D(u), gy = D(v);
        float inv = 1 / Math.Max(.001f, MathF.Sqrt(gx * gx + gy * gy));
        nx = Math.Sign(dx) * gx * inv;
        ny = Math.Sign(dy) * gy * inv;
        float offset = (1 - F(u) - F(v)) * inv * r;
        // Fade into the exact axial distance toward the straight runs.
        return Math.Min(a, b) + (offset - Math.Min(a, b)) * Saturate(Math.Min(u, v) * 3);
    }

    private static (float shine, float shade) Rim(float d, float nx, float ny, float k, float scale)
    {
        float z = Math.Max(0, d / scale);
        float light = -(nx * .56f + ny * .83f);
        float key = Math.Max(0, light);
        float bounce = Math.Max(0, -light);
        float bevel = Saturate(1 - Math.Abs(z - 2.3f) / 1.9f);
        float line = Saturate(1.6f - z);
        float caustic = Saturate(1 - Math.Abs(z - 5.8f) / 4.8f);
        float shine = (.23f + .67f * key + .33f * bounce * bounce) * line
            + .13f * key * k * k + .20f * bounce * bevel * bevel
            + (.09f + .085f * key) * caustic * caustic;
        float shade = .22f * k * k * (.32f + .68f * bounce) + .21f * bevel * key;
        return (Saturate(shine), shade);
    }

    // Invert source-over so all three nested regions follow the same fade.
    // Otherwise the centre flashes opaque halfway through opening a panel.
    internal static (float Edge, float Bevel, float Centre) BackdropBands(float opacity)
    {
        float edge = .23f * opacity, bevel = .646f * opacity, centre = .988f * opacity;
        return (edge, (bevel - edge) / (1 - edge), (centre - bevel) / (1 - bevel));
    }

    // Desktop tint, inner bevel and glints are cached in premultiplied alpha.
    // Only DWM sees the live image. A denser tint preserves contrast without blur.
    internal static unsafe Bitmap Coating(Size size, float radius, float scale, Finish finish, bool panel, bool blur)
    {
        float hw = size.Width * .5f, hh = size.Height * .5f;
        float r = Math.Min(radius, Math.Min(hw, hh));
        bool frost = finish == Finish.Frost;
        float body = panel ? (frost ? .83f : .455f) : (frost ? .58f : .135f);
        if (!blur) body = panel ? (frost ? .92f : .79f) : (frost ? .68f : .41f);
        float band = (panel ? 19 : 13) * scale;
        var tint = new Vector3(255, 248, 244);
        var result = new Bitmap(size.Width, size.Height, Argb);
        var bits = result.LockBits(new(Point.Empty, size), ImageLockMode.WriteOnly, Argb);
        try
        {
            for (int y = 0; y < size.Height; y++)
            {
                float sky = 1 - (y + .5f) / size.Height;
                byte* row = (byte*)bits.Scan0 + y * bits.Stride;
                for (int x = 0; x < size.Width; x++, row += 4)
                {
                    float d = Distance(x + .5f - hw, y + .5f - hh, hw, hh, r, out float nx, out float ny);
                    if (d <= -.5f) continue;
                    float coverage = Saturate(d + .5f);
                    float k = Saturate(1 - d / band);
                    var (shine, shade) = k > 0 ? Rim(d, nx, ny, k, scale) : (0f, 0f);
                    if (frost) { shine *= .62f; shade *= .36f; }
                    float veil = 1 - .43f * k * k;
                    var reflection = new Vector3(255);
                    if (!frost && blur && k > 0)
                    {
                        // Use the same optical falloff as the wallpaper lens. The
                        // substrate stays live, so glints contain no scene pixels.
                        float focus = k * k * (3 - 2 * k);
                        veil = 1 - .89f * focus;
                        float z = Math.Max(0, d / scale);
                        float key = -(nx * .56f + ny * .83f);
                        float crest = Saturate(1 - Math.Abs(z - 1.15f) / 1.2f);
                        float arc = Saturate(1 - Math.Abs(z - (panel ? 8f : 5.8f)) / (panel ? 6.8f : 4.4f));
                        float glint = Saturate(.5f + .5f * key);
                        shine = Saturate(shine + (.23f + .36f * glint) * crest * crest
                            + (.11f + .21f * (1 - glint)) * arc * arc);
                        shade = Saturate(.96f * shade + .08f * focus * (1 - crest));
                        reflection = Vector3.Lerp(new Vector3(255, 242, 211),
                            new Vector3(225, 248, 255), glint);
                    }
                    float baseAlpha = (body + .075f * sky * sky) * veil;
                    float transmission = (1 - shine) * (1 - shade);
                    float alpha = 1 - transmission * (1 - baseAlpha);
                    var rgb = (tint * (baseAlpha * transmission) + reflection * shine) * coverage;
                    row[0] = Byte(rgb.X); row[1] = Byte(rgb.Y); row[2] = Byte(rgb.Z); row[3] = Byte(alpha * coverage * 255);
                }
            }
        }
        finally { result.UnlockBits(bits); }
        return result;
    }

    private static unsafe Bitmap Liquid(Bitmap wall, Rectangle bounds, Rectangle crop, float radius, float scale, bool panel)
    {
        if (!crop.Contains(bounds)) throw new ArgumentOutOfRangeException(nameof(bounds));
        float hw = bounds.Width * .5f, hh = bounds.Height * .5f;
        float r = Math.Min(radius, Math.Min(hw, hh));
        float band = (panel ? 19 : 13) * scale;
        using var soft = Defocus(wall, crop, Math.Max(1, (panel ? 6.5f : 5.5f) * scale));
        var result = new Bitmap(bounds.Width, bounds.Height, Argb);
        BitmapData? raw = null, blurred = null, dst = null;
        try
        {
            raw = wall.LockBits(crop, ImageLockMode.ReadOnly, Argb);
            blurred = soft.LockBits(new(Point.Empty, soft.Size), ImageLockMode.ReadOnly, Argb);
            dst = result.LockBits(new(Point.Empty, result.Size), ImageLockMode.WriteOnly, Argb);
            int ox = bounds.Left - crop.Left, oy = bounds.Top - crop.Top;
            var white = new Vector3(255);
            var tint = new Vector3(255, 248, 244);
            var luma = new Vector3(.0722f, .7152f, .2126f);
            for (int y = 0; y < bounds.Height; y++)
            {
                float dy = y + .5f - hh;
                float sky = Saturate(.56f - dy / (2 * hh));
                byte* row = (byte*)dst.Scan0 + y * dst.Stride;
                byte* scan = (byte*)blurred.Scan0 + (y + oy) * blurred.Stride + 4 * ox;
                byte* detail = (byte*)raw.Scan0 + (y + oy) * raw.Stride + 4 * ox;
                for (int x = 0; x < bounds.Width; x++, scan += 4, row += 4, detail += 4)
                {
                    float dx = x + .5f - hw;
                    float d = Distance(dx, dy, hw, hh, r, out float nx, out float ny);
                    if (d <= -.5f) continue;
                    float coverage = Saturate(d + .5f);
                    float focus = 0, shine = 0, shade = 0;
                    Vector3 rgb = new(scan[0], scan[1], scan[2]);
                    rgb = Vector3.Lerp(rgb, new Vector3(detail[0], detail[1], detail[2]), panel ? .105f : .08f);
                    if (d < band)
                    {
                        // A rolled lip compresses a wider strip of the outside scene
                        // into the rim. The mapping stays monotone along straight edges.
                        float t = Saturate(d / band), k = 1 - t;
                        float bend = band * (.73f * (1 - MathF.Sqrt(t * (2 - t))) + .34f * k * k);
                        float sx = ox + x + nx * bend, sy = oy + y + ny * bend;
                        float split = Math.Min(1.7f, scale * 1.05f) * k * k;
                        var sharp = new Vector3(
                            Bilinear(raw, sx - nx * split, sy - ny * split, 0),
                            Bilinear(raw, sx, sy, 1),
                            Bilinear(raw, sx + nx * split, sy + ny * split, 2));
                        focus = k * k * (3 - 2 * k);
                        rgb = Vector3.Lerp(rgb, sharp, focus * .93f);
                        (shine, shade) = Rim(d, nx, ny, k, scale);
                    }
                    float gray = Vector3.Dot(rgb, luma);
                    rgb = new Vector3(gray) + (rgb - new Vector3(gray)) * (panel ? 1.16f : 1.19f);
                    // Lift the text-bearing interior on dark images, leave the
                    // transparent lip free of the readability veil.
                    float lift = panel ? .145f + .45f * Saturate((184 - gray) / 184) : .115f;
                    float haze = (lift + .066f * sky * sky) * (1 - .89f * focus);
                    rgb = Vector3.Lerp(rgb, tint, haze) * (1 - shade);
                    rgb = Vector3.Lerp(rgb, white, Saturate(shine));
                    rgb = Vector3.Clamp(rgb, Vector3.Zero, white) * coverage;
                    row[0] = Byte(rgb.X); row[1] = Byte(rgb.Y); row[2] = Byte(rgb.Z); row[3] = Byte(255 * coverage);
                }
            }
        }
        catch { if (dst != null) result.UnlockBits(dst); dst = null; result.Dispose(); throw; }
        finally
        {
            if (dst != null) result.UnlockBits(dst);
            if (blurred != null) soft.UnlockBits(blurred);
            if (raw != null) wall.UnlockBits(raw);
        }
        return result;
    }
}
