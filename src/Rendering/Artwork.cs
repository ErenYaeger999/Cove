using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Cove;

internal static class Artwork
{
    // Sample a superellipse by polar angle so the nearly flat sides stay smooth.
    private static GraphicsPath Tile(float x = 3, float y = 2, float w = 94, float h = 94, double power = 4.5)
    {
        var points = new PointF[144];
        for (int i = 0; i < points.Length; ++i)
        {
            var (s, c) = Math.SinCos(Math.Tau * i / points.Length);
            double r = .5 / Math.Pow(Math.Pow(Math.Abs(c), power) + Math.Pow(Math.Abs(s), power), 1 / power);
            points[i] = new(x + w * (float)(.5 + c * r), y + h * (float)(.5 + s * r));
        }
        var p = new GraphicsPath();
        p.AddPolygon(points);
        return p;
    }

    private static GraphicsPath Oval(float x, float y, float w, float h)
    {
        var p = new GraphicsPath();
        p.AddEllipse(x, y, w, h);
        return p;
    }

    private static GraphicsPath Poly(params float[] xy)
    {
        var points = new PointF[xy.Length / 2];
        for (int i = 0; i < points.Length; ++i) points[i] = new(xy[2 * i], xy[2 * i + 1]);
        var p = new GraphicsPath();
        p.AddPolygon(points);
        return p;
    }

    internal static Bitmap Make(int index, int pixels)
    {
        const PixelFormat format = PixelFormat.Format32bppPArgb;
        const int white = 0xffffff;
        int size = Math.Max(300, pixels * 2);
        using var canvas = new Bitmap(size, size, format);
        using var g = Graphics.FromImage(canvas);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(size / 100f, size / 100f);
        static Color C(int rgb, int a = 255) => Color.FromArgb(a, rgb >> 16, rgb >> 8 & 255, rgb & 255);

        // Paint and dispose each supplied path. Relief adds a soft contact shadow and a lit rim.
        void Paint(GraphicsPath path, int top, int bottom, bool relief = false, int alpha = 255, float angle = 90)
        {
            using var p = path;
            var bounds = p.GetBounds();
            bounds.Inflate(.1f, .1f);
            if (relief)
            {
                var state = g.Save();
                g.TranslateTransform(0, 1.5f);
                using var shade = new SolidBrush(C(0x0c1938, 51));
                g.FillPath(shade, p);
                for (int i = 1; i <= 3; ++i)
                {
                    using var pen = new Pen(C(0x091433, 24 - i * 5), i * 1.6f) { LineJoin = LineJoin.Round };
                    g.DrawPath(pen, p);
                }
                g.Restore(state);
            }
            using var fill = new LinearGradientBrush(bounds, C(top, alpha), C(bottom, alpha), angle);
            g.FillPath(fill, p);
            if (!relief) return;
            using var gloss = new LinearGradientBrush(bounds, C(white, 175), C(white, 12), 90f);
            using var edge = new Pen(gloss, 1.4f) { LineJoin = LineJoin.Round };
            g.DrawPath(edge, p);
        }

        void Line(int rgb, float width, float x, float y, float x2, float y2, int alpha = 255)
        {
            using var pen = new Pen(C(rgb, alpha), width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, x, y, x2, y2);
        }

        void Label(string text, float centerY, float height, int color)
        {
            using var family = new FontFamily("Segoe UI");
            using var path = new GraphicsPath();
            using var typography = StringFormat.GenericTypographic;
            path.AddString(text, family, (int)FontStyle.Bold, 64, PointF.Empty, typography);
            var bounds = path.GetBounds();
            float factor = height / bounds.Height;
            using var transform = new Matrix(factor, 0, 0, factor,
                50 - (bounds.X + bounds.Width / 2) * factor, centerY - (bounds.Y + bounds.Height / 2) * factor);
            path.Transform(transform);
            using var brush = new SolidBrush(C(color));
            g.FillPath(brush, path);
        }

        switch (index)
        {
            case 0:
                Paint(Tile(3, 2, 45, 45, 8), 0x66ecff, 0x0399fa, true, angle: 54);
                Paint(Tile(52, 2, 45, 45, 8), 0x18cfff, 0x0a68ed, true, angle: 54);
                Paint(Tile(3, 51, 45, 45, 8), 0x32c5fa, 0x0874f2, true, angle: 54);
                Paint(Tile(52, 51, 45, 45, 8), 0x0c93ff, 0x1941cd, true, angle: 54);
                break;
            case 1:
                g.TranslateTransform(0, -3);
                g.ScaleTransform(1, 1.06f);
                var back = new GraphicsPath();
                back.AddBezier(5, 19, 5, 10, 8, 7, 17, 7);
                back.AddLine(17, 7, 36, 7);
                back.AddBezier(36, 7, 44, 7, 45, 18, 53, 18);
                back.AddLine(53, 18, 83, 18);
                back.AddBezier(83, 18, 92, 18, 95, 21, 95, 30);
                back.AddLine(95, 30, 91, 82);
                back.AddLine(91, 82, 8, 82);
                back.CloseFigure();
                Paint(back, 0xffcf47, 0xe27a09, true);
                Paint(Tile(11, 24, 78, 51, 9), 0xf9ffff, 0xa2eaff, true);
                Paint(Tile(9, 31, 82, 46, 9), 0x90ebff, 0x1379df, true);
                var front = new GraphicsPath();
                front.AddBezier(3, 51, 2, 44, 5, 41, 12, 41);
                front.AddLine(12, 41, 88, 41);
                front.AddBezier(88, 41, 95, 41, 98, 44, 97, 51);
                front.AddLine(97, 51, 93, 82);
                front.AddBezier(93, 82, 92, 90, 89, 93, 81, 93);
                front.AddLine(81, 93, 19, 93);
                front.AddBezier(19, 93, 11, 93, 8, 90, 7, 82);
                front.CloseFigure();
                Paint(front, 0xffef8c, 0xffae16, true, angle: 73);
                break;
            case 2:
                Paint(Tile(), white, 0xd7e8ff, true);
                Paint(Oval(9, 8, 82, 82), 0x39d9ff, 0x1550d4, true, angle: 65);
                for (int i = 0; i < 24; i++)
                {
                    var (s, c) = MathF.SinCos(MathF.Tau * i / 24);
                    float r = i % 3 == 0 ? 30 : 34;
                    Line(white, i % 3 == 0 ? 2.3f : 1.5f, 50 + c * r, 49 + s * r, 50 + c * 37, 49 + s * 37, 220);
                }
                Paint(Poly(22, 79, 42, 42, 78, 23, 58, 58), 0x002650, 0x092863, alpha: 110);
                Paint(Poly(22, 77, 42, 41, 58, 57), white, 0xe0fcff);
                Paint(Poly(22, 77, 50, 49, 58, 57), 0xbcd9ed, 0x92bde8);
                Paint(Poly(78, 21, 42, 41, 58, 57), 0xff643a, 0xff304b);
                Paint(Poly(78, 21, 50, 49, 58, 57), 0xf93540, 0xc91040);
                Paint(Oval(46, 45, 8, 8), white, 0xddeafa, true);
                break;
            case 3:
                Paint(Tile(), 0x126dff, 0x7bdcff, true);
                using (var clip = Tile())
                {
                    g.SetClip(clip);
                    Paint(Poly(0, 0, 100, 0, 100, 65, 0, 65), 0x126dff, 0xffb281, alpha: 170);
                    Paint(Oval(50, 20, 31, 31), 0xfff9c8, 0xffad4e);
                    Paint(Poly(0, 48, 22, 33, 56, 59, 82, 42, 100, 56, 100, 100, 0, 100), 0x8488ec, 0xff8bb3);
                    Paint(Poly(0, 70, 23, 56, 44, 67, 70, 55, 100, 71, 100, 99, 0, 99), 0x6243c7, 0x252a8a);
                    Paint(Poly(0, 64, 100, 64, 100, 100, 0, 100), 0xffbb9f, 0x6263db);
                    Line(0xffefbc, 2.6f, 53, 69, 75, 69);
                    Line(0xffcba7, 2.8f, 57, 75, 69, 75);
                    Paint(Poly(0, 46, 30, 69, 57, 83, 100, 62, 100, 100, 0, 100), 0x334fbc, 0x161662);
                    g.ResetClip();
                }
                break;
            case 4:
                Paint(Tile(), 0xff755e, 0xea005c, true, angle: 67);
                Paint(Poly(34, 28, 76, 19, 76, 34, 34, 43), white, 0xfff3fa);
                Line(white, 7, 37.5f, 32, 37.5f, 69);
                Line(white, 7, 72.5f, 25, 72.5f, 61);
                Paint(Oval(18, 61, 23, 18), white, 0xffedf5);
                Paint(Oval(53, 53, 23, 18), white, 0xffedf5);
                break;
            case 5:
                Paint(Tile(), 0x384c64, 0x071226, true, angle: 67);
                Line(white, 7, 23, 32, 41, 49);
                Line(white, 7, 41, 49, 23, 66);
                Line(0x56e0fd, 6, 50, 67, 76, 67);
                break;
            case 6:
                Paint(Tile(), white, 0xe9edfa, true);
                using (var clip = Tile())
                {
                    g.SetClip(clip);
                    Paint(Poly(0, 0, 100, 0, 100, 32, 0, 32), 0xff6853, 0xe91d38);
                    g.ResetClip();
                }
                var today = DateTime.Today;
                Label(today.ToString("MMM", System.Globalization.CultureInfo.InvariantCulture).ToUpperInvariant(), 18, 15, white);
                Label(today.Day.ToString(), 62, 42, 0x19203a);
                break;
            case 7:
                Paint(Tile(), 0x39bbff, 0x6b21df, true, angle: 62);
                for (int i = 0; i < 2; ++i)
                {
                    float y = 34 + i * 30, x = i == 0 ? 39 : 62;
                    Line(0x3c1aa0, 8, 22, y + 1, 78, y + 1, 90);
                    Line(white, 6, 22, y, 78, y, 164);
                    Line(white, 6, 22, y, x, y);
                    Paint(Oval(x - 11, y - 11, 22, 22), white, 0xe1edff, true);
                }
                break;
            case 8:
                g.TranslateTransform(-4, 0);
                g.ScaleTransform(1.08f, 1);
                var bin = new GraphicsPath();
                bin.AddLine(10, 17, 18, 83);
                bin.AddBezier(18, 83, 20, 101, 80, 101, 82, 83);
                bin.AddLine(82, 83, 90, 17);
                bin.CloseFigure();
                Paint(bin, 0xd5f6ff, 0x9abfdc, true, 220);
                Paint(Oval(8, 5, 84, 26), white, 0xb9d6eb, true);
                Paint(Oval(14, 10, 72, 16), 0x6b89a5, 0xaccee8);
                Paint(Poly(23, 42, 49, 29, 66, 69, 34, 77), white, 0xc2d6fa);
                Paint(Poly(39, 41, 72, 32, 78, 70, 49, 74), 0xa3d6ff, 0x4f8cd7);
                Paint(Poly(13, 25, 50, 30, 87, 25, 80, 81, 69, 90, 33, 90, 20, 83), white, 0xc5e8ff, alpha: 147);
                for (int i = -2; i <= 2; ++i) Line(white, 4, 50 + i * 14, 36, 50 + i * 11, 81 - i * i, 177);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(index));
        }

        using var wrap = new ImageAttributes();
        wrap.SetWrapMode(WrapMode.TileFlipXY);
        var bitmap = new Bitmap(pixels, pixels, format);
        using var output = Graphics.FromImage(bitmap);
        output.InterpolationMode = InterpolationMode.HighQualityBicubic;
        output.PixelOffsetMode = PixelOffsetMode.HighQuality;
        output.DrawImage(canvas, new Rectangle(0, 0, pixels, pixels), 0, 0, size, size, GraphicsUnit.Pixel, wrap);
        return bitmap;
    }
}
