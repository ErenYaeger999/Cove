using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Cove;

// A short-lived, non-activating top-level surface. DWM paints live content directly
// into the card bounds; no screen capture, frame polling or image cache is involved.
internal sealed class DockPreview : Form
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Box { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Thumbnail
    {
        public uint Flags;
        public Box Destination, Source;
        public byte Opacity;
        public int Visible, ClientOnly;
    }
    [DllImport("dwmapi")] private static extern int DwmRegisterThumbnail(nint target, nint source, out nint id);
    [DllImport("dwmapi")] private static extern int DwmUnregisterThumbnail(nint id);
    [DllImport("dwmapi")] private static extern int DwmQueryThumbnailSourceSize(nint id, out Size size);
    [DllImport("dwmapi")] private static extern int DwmUpdateThumbnailProperties(nint id, in Thumbnail properties);

    private readonly Scene scene;
    private readonly DockApp app;
    private readonly Action<int> choose;
    private readonly float scale;
    private readonly int count, slots, side, cardWidth, cardHeight;
    private readonly string[] titles;
    private readonly nint[] thumbnails;
    private int offset, hot = -1;
    private const int Previous = -2, Next = -3;

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x80; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21) { m.Result = 3; return; } // MA_NOACTIVATE
        base.WndProc(ref m);
    }

    private int Px(float value) => (int)MathF.Round(value * scale);

    internal DockPreview(Scene scene, DockApp app, Point anchor, Action<int> choose)
    {
        this.scene = scene;
        this.app = app;
        this.choose = choose;
        scale = scene.Scale;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(28, 37, 54);
        var work = Screen.FromPoint(anchor).WorkingArea;
        count = app.IsGroup ? app.Members.Length : app.Windows.Count;
        cardWidth = Px(app.IsGroup ? 114 : 194);
        cardHeight = Px(app.IsGroup ? 112 : 142);
        slots = Math.Min(count, Math.Clamp((work.Width - Px(76)) / cardWidth, 1, app.IsGroup ? 7 : 5));
        side = Px(count > slots ? 27 : 6);
        thumbnails = new nint[slots];
        titles = new string[slots];
        int width = cardWidth * slots + side * 2, height = cardHeight + Px(12);
        Bounds = new Rectangle(Math.Clamp(anchor.X - width / 2, work.Left, Math.Max(work.Left, work.Right - width)),
            Math.Max(work.Top, anchor.Y - height), width, height);
        using var path = new GraphicsPath();
        path.AddRoundedRectangle(new Rectangle(Point.Empty, ClientSize), new Size(Px(18), Px(18)));
        Region = new Region(path);
    }

    private Rectangle Card(int i) => new(side + i * cardWidth, Px(6), cardWidth, cardHeight);
    private Rectangle Content(int i)
    {
        var card = Card(i);
        return new(card.Left + Px(9), card.Top + Px(9), card.Width - Px(18), card.Height - Px(42));
    }

    private nint Attach(AppWindow window, Rectangle bounds)
    {
        if (!RunningApps.Matches(window) || DwmRegisterThumbnail(Handle, window.Handle, out var id) < 0)
            return 0;
        if (DwmQueryThumbnailSourceSize(id, out var size) >= 0 && size.Width > 0 && size.Height > 0)
        {
            float factor = Math.Min((float)bounds.Width / size.Width, (float)bounds.Height / size.Height);
            int w = (int)(size.Width * factor), h = (int)(size.Height * factor);
            int x = bounds.X + (bounds.Width - w) / 2, y = bounds.Y + (bounds.Height - h) / 2;
            var placement = new Thumbnail
            {
                Flags = 1 | 8,
                Visible = 1, // DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE
                Destination = new Box { Left = x, Top = y, Right = x + w, Bottom = y + h }
            };
            if (DwmUpdateThumbnailProperties(id, in placement) >= 0) return id;
        }
        DwmUnregisterThumbnail(id);
        return 0;
    }

    private void ReleaseThumbnails()
    {
        for (int i = 0; i < slots; i++)
        {
            if (thumbnails[i] != 0) DwmUnregisterThumbnail(thumbnails[i]);
            thumbnails[i] = 0;
        }
    }

    private void BindPage()
    {
        ReleaseThumbnails();
        for (int i = 0; i < slots && i + offset < count; i++)
        {
            int index = offset + i;
            if (app.IsGroup) { titles[i] = app.Members[index].Name; continue; }
            var window = app.Windows[index];
            string caption = RunningApps.Caption(window);
            titles[i] = caption.Length > 0 ? caption : count > 1 ? $"{app.Name} · {index + 1}" : app.Name;
            thumbnails[i] = Attach(window, Content(i));
        }
        Invalidate();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        BindPage();
    }
    protected override void OnHandleDestroyed(EventArgs e)
    {
        ReleaseThumbnails();
        base.OnHandleDestroyed(e);
    }

    private int Hit(Point p)
    {
        if (!ClientRectangle.Contains(p)) return -1;
        if (p.X < side) return offset > 0 ? Previous : -1;
        if (p.X >= ClientSize.Width - side) return offset + slots < count ? Next : -1;
        int card = (p.X - side) / cardWidth;
        return offset + card < count ? card : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int target = Hit(e.Location);
        if (hot == target) return;
        hot = target;
        Cursor = hot == -1 ? Cursors.Default : Cursors.Hand;
        Invalidate();
    }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        int card = Hit(e.Location);
        if (card >= 0) { choose(offset + card); return; }
        if (card == -1) return;
        offset += card == Previous ? -slots : slots;
        hot = -1;
        BindPage();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        using var font = new Font("Microsoft YaHei UI", 12.5f * scale, GraphicsUnit.Pixel);
        const TextFormatFlags style = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
            TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        for (int i = 0; i < slots && i + offset < count; i++)
        {
            var card = Card(i);
            var inner = Content(i);
            Glass.Fill(g, Rectangle.Inflate(card, -Px(2), 0), Px(12),
                hot == i ? Color.FromArgb(63, 103, 164) : Color.FromArgb(43, 54, 73));
            if (thumbnails[i] == 0)
            {
                float d = Px(app.IsGroup ? 57 : 48);
                scene.DrawApp(g, app.IsGroup ? app.Members[i + offset] : app,
                    new(inner.X + (inner.Width - d) / 2, inner.Y + (inner.Height - d) / 2, d, d));
            }
            var label = new Rectangle(inner.Left, inner.Bottom, inner.Width, Px(31));
            TextRenderer.DrawText(g, titles[i], font, label, Color.White, style);
        }
        if (count <= slots) return;
        using var arrows = new Font("Segoe UI", 22 * scale, GraphicsUnit.Pixel);
        if (offset > 0) TextRenderer.DrawText(g, "‹", arrows, new Rectangle(0, 0, side, Height), Color.White, style);
        if (offset + slots < count)
            TextRenderer.DrawText(g, "›", arrows, new Rectangle(Width - side, 0, side, Height), Color.White, style);
    }
}
