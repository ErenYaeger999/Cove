using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Cove;

internal sealed class WelcomeDialog : Form
{
    private const int DesignWidth = 520, DesignHeight = 424;
    private const string Heading = "在桌面上显示程序坞和顶栏";
    private const string Summary = "默认保留当前壁纸和 Windows 任务栏。";
    private const string HoverTip = "鼠标悬停可放大图标。点击右起第二个图标打开设置。";
    private const string ExitTip = "右键点击程序坞空白处，可退出 Cove 或恢复隐藏的任务栏。";
    private static readonly Color Ink = Color.FromArgb(16, 25, 45);
    private static readonly Color Blue = Color.FromArgb(31, 88, 222);
    private readonly Choice desktop = new("启用桌面", DialogResult.OK, true);
    private readonly Choice preview = new("先在窗口试用", DialogResult.Retry, false);
    private Bitmap? illustration;

    internal WelcomeDialog()
    {
        Text = "欢迎使用 Cove";
        AccessibleDescription = Heading + "。" + Summary + HoverTip + ExitTip;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        MaximizeBox = MinimizeBox = ShowIcon = false;
        BackColor = Color.White;
        DoubleBuffered = true;
        Controls.AddRange([desktop, preview]);
        AcceptButton = desktop;
        ActiveControl = desktop;
        ClientSize = new Size(DesignWidth, DesignHeight);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Fit(Screen.FromControl(this).WorkingArea, DeviceDpi, true);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Fit(Screen.FromRectangle(e.SuggestedRectangle).WorkingArea, e.DeviceDpiNew, false);
    }

    private void Fit(Rectangle work, int dpi, bool center)
    {
        var frame = Size - ClientSize;
        float s = Math.Min(dpi / 96f, Math.Min((work.Width - frame.Width - 16) / (float)DesignWidth,
            (work.Height - frame.Height - 16) / (float)DesignHeight));
        if (s <= 0) return;
        ClientSize = new Size((int)MathF.Round(DesignWidth * s), (int)MathF.Round(DesignHeight * s));
        Location = center ? new Point(work.Left + (work.Width - Width) / 2, work.Top + (work.Height - Height) / 2)
            : new Point(Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - Width)),
                Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - Height)));
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessDialogKey(keyData);
        DialogResult = DialogResult.Cancel;
        return true;
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        if (desktop == null || ClientSize.Width <= 0) return;
        float s = ClientSize.Width / (float)DesignWidth;
        preview.Bounds = Rectangle.Round(new RectangleF(31 * s, 347 * s, 225 * s, 52 * s));
        desktop.Bounds = Rectangle.Round(new RectangleF(264 * s, 347 * s, 225 * s, 52 * s));
        illustration?.Dispose();
        illustration = null;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ClientSize.Width <= 0) return;
        float s = ClientSize.Width / (float)DesignWidth;
        illustration ??= Banner(ClientSize.Width, s);
        var g = e.Graphics;
        g.DrawImageUnscaled(illustration, 0, 0);
        Write(g, Heading, 34, 184, 452, 36, 23, Ink, s, true);
        Write(g, Summary, 34, 222, 452, 25, 15, Color.FromArgb(75, 89, 117), s);
        Write(g, HoverTip, 64, 263, 432, 26, 14, Ink, s);
        Write(g, ExitTip, 64, 299, 432, 26, 14, Ink, s);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(s, s);
        using var pen = new Pen(Blue, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawPolygon(pen, [new Point(37, 268), new(52, 275), new(45, 277), new(43, 284)]);
        g.DrawArc(pen, 36, 304, 16, 16, 202, 287);
        g.DrawLines(pen, [new Point(36, 304), new(36, 310), new(42, 310)]);
    }

    private static void Write(Graphics g, string text, int x, int y, int w, int h, float px, Color ink,
        float scale, bool bold = false, bool center = false)
    {
        using var font = new Font("Microsoft YaHei UI", px * scale, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        var bounds = Rectangle.Round(new RectangleF(x * scale, y * scale, w * scale, h * scale));
        using var format = new StringFormat
        {
            Alignment = center ? StringAlignment.Center : StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var brush = new SolidBrush(ink);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.DrawString(text, font, brush, bounds, format);
    }

    private static Bitmap Banner(int width, float scale)
    {
        var image = new Bitmap(width, (int)MathF.Ceiling(164 * scale), Glass.Argb);
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.ScaleTransform(scale, scale);
        using var sky = new LinearGradientBrush(new Rectangle(0, 0, 520, 165),
            Color.FromArgb(24, 68, 165), Color.FromArgb(142, 108, 243), 18f);
        g.FillRectangle(sky, 0, 0, 521, 165);
        void Wave(int start, int a, int b, int end, Color color)
        {
            using var path = new GraphicsPath();
            path.AddBezier(-1, start, 185, a, 338, b, 521, end);
            path.AddLine(521, 165, -1, 165);
            using var brush = new SolidBrush(color);
            g.FillPath(brush, path);
        }
        Wave(65, 195, 15, 57, Color.FromArgb(110, 155, 205, 255));
        Wave(40, 92, 235, 77, Color.FromArgb(135, 62, 191, 255));
        Wave(121, 215, 47, 110, Color.FromArgb(100, 38, 42, 178));

        using var sail = new GraphicsPath();
        sail.AddBezier(225, 22, 224, 34, 220, 39, 209, 46);
        sail.AddLine(209, 46, 225, 46);
        sail.CloseFigure();
        sail.AddPolygon([new Point(228, 29), new(228, 46), new(240, 46)]);
        sail.AddPolygon([new Point(207, 49), new(243, 49), new(235, 55), new(215, 55)]);
        g.FillPath(Brushes.White, sail);
        using var brand = new Font("Segoe UI", 32, FontStyle.Bold, GraphicsUnit.Pixel);
        g.DrawString("Cove", brand, Brushes.White, 244, 16);

        var dock = new RectangleF(68, 82, 384, 61);
        Glass.Shadow(g, dock, 28, 1);
        Glass.Lens(g, dock, 28, 103);
        using var line = new Pen(Color.FromArgb(85, 37, 49, 109));
        foreach (int x in new[] { 131, 390 }) g.DrawLine(line, x, 99, x, 126);
        foreach (var (id, x) in new[] { (0, 101), (1, 162), (2, 210), (3, 258), (4, 306), (7, 359), (8, 420) })
        {
            int side = id == 7 ? 48 : 38;
            using var icon = Artwork.Make(id, (int)Math.Ceiling(side * scale));
            g.DrawImage(icon, x - side / 2, (id == 7 ? 103 : 112) - side / 2, side, side);
            if (id is 1 or 4) Glass.Fill(g, new(x - 2, 133, 4, 4), 2, Ink);
        }
        Glass.Fill(g, new(335, 48, 48, 24), 9, Ink);
        using var tip = new Font("Microsoft YaHei UI", 12, GraphicsUnit.Pixel);
        g.DrawString("设置", tip, Brushes.White, 345, 52);
        Point[] cursor = [new(372, 112), new(373, 132), new(378, 127), new(382, 135),
            new(386, 133), new(382, 125), new(389, 124)];
        using var border = new Pen(Color.White, 2.5f) { LineJoin = LineJoin.Round };
        g.DrawPolygon(border, cursor);
        using var pointer = new SolidBrush(Ink);
        g.FillPolygon(pointer, cursor);
        return image;
    }

    private sealed class Choice : Button
    {
        private readonly bool primary;
        private bool over;

        internal Choice(string text, DialogResult result, bool primary)
        {
            this.primary = primary;
            Text = AccessibleName = text;
            DialogResult = result;
            TabIndex = primary ? 0 : 1;
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { over = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { over = false; base.OnMouseLeave(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            float s = Width / 225f;
            var g = e.Graphics;
            g.Clear(Color.White);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = RectangleF.Inflate(ClientRectangle, -3 * s, -3 * s);
            using var face = Glass.Round(r, 11 * s);
            using var body = new LinearGradientBrush(r, primary ? Blue : Color.White,
                primary ? Color.FromArgb(92, 64, 219) : Color.FromArgb(248, 250, 255), 18f);
            g.FillPath(body, face);
            if (!primary)
            {
                using var edge = new Pen(Color.FromArgb(198, 209, 231), s);
                g.DrawPath(edge, face);
            }
            if (over) Glass.Fill(g, r, 11 * s, Color.FromArgb(Capture ? 42 : 19, primary ? Ink : Blue));
            Write(g, Text, 0, 0, 225, 52, 15, primary ? Color.White : Ink, s, true, true);
            if (!Focused || !ShowFocusCues) return;
            using var ring = Glass.Round(RectangleF.Inflate(r, 2 * s, 2 * s), 13 * s);
            using var focus = new Pen(Blue, 1.5f * s);
            g.DrawPath(focus, ring);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) illustration?.Dispose();
        base.Dispose(disposing);
    }
}
