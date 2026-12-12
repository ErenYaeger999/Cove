using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Cove;

// A short-lived, non-activating top-level surface. DWM paints live content directly
// into the card bounds; no screen capture, frame polling or image cache is involved.
internal sealed partial class DockPreview : Form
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
    private DockApp app;
    internal DockApp App => app;
    private readonly Action<DockApp, int> choose;
    private readonly Action<AppWindow> closeWindow;
    private readonly float scale;
    private readonly int cardWidth, cardHeight;
    private int count => app.IsGroup ? app.Members.Length : app.Windows.Count;
    private int slots => Math.Min(count, thumbnails.Length);
    private int side => Px(count > slots ? 27 : 6);
    private readonly string[] titles;
    private readonly nint[] thumbnails;
    private int offset;
    private readonly record struct Target(int Slot, bool Close = false);
    private Target hot = new(-1), pressed = new(-1);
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

    internal DockPreview(Scene scene, DockApp app, Point anchor, Action<DockApp, int> choose,
        Action<AppWindow> closeWindow)
    {
        this.scene = scene;
        this.app = app;
        this.choose = choose;
        this.closeWindow = closeWindow;
        scale = scene.Scale;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(28, 37, 54);
        var work = Screen.FromPoint(anchor).WorkingArea;
        cardWidth = Px(app.IsGroup ? 114 : 194);
        cardHeight = Px(app.IsGroup ? 112 : 142);
        int capacity = Math.Clamp((work.Width - Px(76)) / cardWidth, 1, app.IsGroup ? 7 : 5);
        thumbnails = new nint[capacity];
        titles = new string[capacity];
        PlaceCards(anchor);
    }

    private void PlaceCards(Point anchor)
    {
        var work = Screen.FromPoint(anchor).WorkingArea;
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
        // DWM draws over the client canvas. Reserve a title row outside its destination.
        return new(card.Left + Px(9), card.Top + Px(app.IsGroup ? 9 : 33), card.Width - Px(18), card.Height - Px(42));
    }

    private Rectangle CloseButton(int i)
    {
        if (app.IsGroup || i < 0 || i >= slots || i + offset >= count) return Rectangle.Empty;
        var card = Card(i);
        return new(card.Right - Px(36), card.Top + Px(4), Px(29), Px(25));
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
        for (int i = 0; i < thumbnails.Length; i++)
        {
            if (thumbnails[i] != 0) DwmUnregisterThumbnail(thumbnails[i]);
            thumbnails[i] = 0;
        }
    }

    private void BindPage()
    {
        pressed = hot = new(-1);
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

    internal void UpdateWindows(DockApp next, Point anchor)
    {
        // Only the Shell's refreshed window list can confirm a close. A save
        // prompt or a cancelled close leaves the original card in place.
        app = next;
        offset = Math.Min(offset, (count - 1) / slots * slots);
        PlaceCards(anchor);
        BindPage();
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

    private Target Hit(Point p)
    {
        if (!ClientRectangle.Contains(p)) return new(-1);
        if (p.X < side) return new(offset > 0 ? Previous : -1);
        if (p.X >= ClientSize.Width - side) return new(offset + slots < count ? Next : -1);
        int card = (p.X - side) / cardWidth;
        if (offset + card >= count || !Card(card).Contains(p)) return new(-1);
        return new(card, CloseButton(card).Contains(p));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var target = Hit(e.Location);
        if (hot == target) return;
        hot = target;
        Cursor = hot.Slot == -1 ? Cursors.Default : Cursors.Hand;
        Invalidate();
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hot = new(-1);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        pressed = e.Button == MouseButtons.Left && e.Clicks == 1 ? Hit(e.Location) : new(-1);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var target = pressed;
        pressed = new(-1);
        if (target.Slot == -1 || target != Hit(e.Location)) return;
        if (target.Slot >= 0)
        {
            int index = offset + target.Slot;
            if (target.Close) closeWindow(app.Windows[index]);
            else choose(app, index);
            return;
        }
        offset += target.Slot == Previous ? -slots : slots;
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
                hot.Slot == i ? Color.FromArgb(63, 103, 164) : Color.FromArgb(43, 54, 73));
            if (thumbnails[i] == 0)
            {
                float d = Px(app.IsGroup ? 57 : 48);
                scene.DrawApp(g, app.IsGroup ? app.Members[i + offset] : app,
                    new(inner.X + (inner.Width - d) / 2, inner.Y + (inner.Height - d) / 2, d, d));
            }
            if (app.IsGroup)
            {
                var label = new Rectangle(inner.Left, inner.Bottom, inner.Width, Px(31));
                TextRenderer.DrawText(g, titles[i], font, label, Color.White, style);
                continue;
            }
            var button = CloseButton(i);
            var icon = new Rectangle(inner.Left + Px(3), card.Top + Px(8.5f), Px(16), Px(16));
            scene.DrawApp(g, app, icon);
            var title = Rectangle.FromLTRB(icon.Right + Px(6), card.Top, button.Left - Px(3), inner.Top);
            TextRenderer.DrawText(g, titles[i], font, title, Color.White,
                (style & ~TextFormatFlags.HorizontalCenter) | TextFormatFlags.NoPadding);
            bool active = hot == new Target(i, true);
            if (active) Glass.Fill(g, button, Px(6), Color.FromArgb(200, 42, 53));
            float cx = button.X + (button.Width - 1) * .5f, cy = button.Y + (button.Height - 1) * .5f;
            float r = 4 * scale;
            using var pen = new Pen(active ? Color.White : Color.FromArgb(223, 232, 246), 1.35f * scale)
                { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, cx - r, cy - r, cx + r, cy + r);
            g.DrawLine(pen, cx - r, cy + r, cx + r, cy - r);
        }
        if (count <= slots) return;
        using var arrows = new Font("Segoe UI", 22 * scale, GraphicsUnit.Pixel);
        if (offset > 0) TextRenderer.DrawText(g, "‹", arrows, new Rectangle(0, 0, side, Height), Color.White, style);
        if (offset + slots < count)
            TextRenderer.DrawText(g, "›", arrows, new Rectangle(Width - side, 0, side, Height), Color.White, style);
    }
}
