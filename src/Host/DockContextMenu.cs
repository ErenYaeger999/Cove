using Microsoft.Win32;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Cove;

// Leave selection, keyboard navigation, scrolling and dismissal to WinForms.
// All metrics are in the same display scale as the Dock icon we came from.
internal sealed class DockContextMenu : ContextMenuStrip
{
    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint hwnd, int key, in int value, int size);
    private readonly float scale;
    private readonly Font body, heading, symbols;
    private readonly Color muted, rule, hover;
    private readonly bool contrast = SystemInformation.HighContrast, dark;

    private int Px(float dip) => (int)MathF.Round(dip * scale);
    protected override Padding DefaultPadding => new(0, Px(5), 0, Px(5));

    private static bool DarkTheme()
    {
        try
        {
            const string path = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            return Registry.GetValue(path, "SystemUsesLightTheme", 1) is 0;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return SystemColors.Menu.GetBrightness() < .5f; }
    }

    internal DockContextMenu(float scale)
    {
        this.scale = scale;
        body = new Font("Microsoft YaHei UI", 14 * scale, GraphicsUnit.Pixel);
        heading = new Font("Microsoft YaHei UI", 12.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        symbols = new Font("Segoe Fluent Icons", 16 * scale, GraphicsUnit.Pixel);
        dark = DarkTheme();
        Color Tone(int light, int dim) => Color.FromArgb(255, Color.FromArgb(dark ? dim : light));
        BackColor = contrast ? SystemColors.Menu : Tone(0xF9F9F9, 0x2C2C2C);
        ForeColor = contrast ? SystemColors.MenuText : Tone(0x1B1B1B, 0xFFFFFF);
        muted = contrast ? SystemColors.GrayText : Tone(0x606060, 0xC5C5C5);
        rule = contrast ? SystemColors.MenuText : Tone(0xE2E2E2, 0x444444);
        hover = contrast ? SystemColors.Highlight : Tone(0xEAEAEA, 0x3C3C3C);
        AutoSize = ShowImageMargin = ShowCheckMargin = ShowItemToolTips = false;
        DropShadowEnabled = true;
        Padding = DefaultPadding;
        Renderer = new Frame(this);
    }

    internal ToolStripMenuItem AddAction(string label, string glyph, Action invoke, Bitmap? icon = null)
    {
        var row = new Row(this, label, glyph, icon, false);
        row.Click += (_, _) => invoke();
        Items.Add(row);
        return row;
    }

    internal void Heading(string label) => Items.Add(new Row(this, label, "", null, true));

    private ToolStripSeparator Separator() => new() { AutoSize = false, Height = Px(9), Margin = Padding.Empty };

    internal void Divider()
    {
        if (Items.Count != 0 && Items[^1] is not ToolStripSeparator)
            Items.Add(Separator());
    }

    internal void PrependDocuments(IReadOnlyList<string> paths, Action<string> open)
    {
        // Leave room for all window and app commands before adding history.
        int room = (Px(430) - Height - Px(29) - Px(9)) / Px(35);
        if (room < 1 || paths.Count == 0) return;
        SuspendLayout();
        int index = 0;
        Items.Insert(index++, new Row(this, "最近与常用", "", null, true));
        foreach (string path in paths.Take(room))
        {
            var row = new Row(this, System.IO.Path.GetFileName(path), "\uE8A5", null, false);
            row.Click += (_, _) => open(path);
            Items.Insert(index++, row);
        }
        Items.Insert(index, Separator());
        ResumeLayout(false);
    }

    internal Point Origin(Rectangle work, Point anchor, bool context = false)
    {
        int gap = Px(6);
        var area = Rectangle.Inflate(work, -gap, -gap);
        int width = Math.Min(Px(282), area.Width);
        int height = DefaultPadding.Vertical;
        SuspendLayout();
        foreach (ToolStripItem item in Items)
        {
            item.Width = width;
            height += item.Height;
        }
        // A fixed viewport lets ToolStripDropDownMenu supply its own scroll buttons.
        Size = new Size(width, Math.Min(height, Math.Min(area.Height, Px(430))));
        ResumeLayout(true);
        if (context)
        {
            int x = anchor.X + Width <= area.Right ? anchor.X : anchor.X - Width;
            int y = anchor.Y + gap + Height <= area.Bottom ? anchor.Y + gap : anchor.Y - gap - Height;
            return new(Math.Clamp(x, area.Left, area.Right - Width), Math.Clamp(y, area.Top, area.Bottom - Height));
        }
        return new(Math.Clamp(anchor.X - Width / 2, area.Left, area.Right - Width),
            Math.Clamp(anchor.Y - gap - Height, area.Top, area.Bottom - Height));
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var viewport = DisplayRectangle;
        if (e.Delta == 0 || viewport.Height >= Height - Padding.Vertical) return;
        // Move the native selection past the viewport without wrapping at either end.
        bool down = e.Delta < 0;
        var rows = Items.OfType<Row>().Where(row => row.Enabled).ToArray();
        int edge = down ? Array.FindLastIndex(rows, r => viewport.Contains(r.Bounds))
            : Array.FindIndex(rows, r => viewport.Contains(r.Bounds));
        if (edge < 0) return;
        int steps = Math.Min(3, down ? rows.Length - edge - 1 : edge);
        if (steps == 0) return;
        rows[edge].Select();
        for (int i = 0; i < steps; i++) ProcessDialogKey(down ? Keys.Down : Keys.Up);
        GetItemAt(e.Location)?.Select();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        DwmSetWindowAttribute(Handle, 20, dark ? 1 : 0, sizeof(int)); // USE_IMMERSIVE_DARK_MODE
        DwmSetWindowAttribute(Handle, 33, 2, sizeof(int)); // DWMWCP_ROUND
        DwmSetWindowAttribute(Handle, 34, -2, sizeof(int)); // The renderer provides the hairline.
    }

    private sealed class Frame(DockContextMenu menu) : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(menu.BackColor);

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            var bounds = new RectangleF(.5f, .5f, menu.Width - 1, menu.Height - 1);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var line = new Pen(menu.contrast ? menu.ForeColor : menu.dark ? Color.FromArgb(76, 76, 76) : Color.FromArgb(206, 206, 206));
            using var edge = Glass.Round(bounds, menu.Px(8));
            e.Graphics.DrawPath(line, edge);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int middle = e.Item.Height / 2;
            using var line = new Pen(menu.rule);
            e.Graphics.DrawLine(line, menu.Px(12), middle, e.Item.Width - menu.Px(12), middle);
        }
    }

    private sealed class Row : ToolStripMenuItem
    {
        private readonly DockContextMenu menu;
        private readonly string label, glyph;
        private readonly Bitmap? icon;
        private readonly bool title;
        public override bool CanSelect => !title && base.CanSelect;

        internal Row(DockContextMenu menu, string text, string glyph, Bitmap? icon, bool title)
        {
            this.menu = menu;
            this.glyph = glyph;
            this.icon = icon;
            this.title = title;
            label = text.ReplaceLineEndings(" ").Replace('\t', ' ');
            AccessibleName = label;
            Text = label.Replace("&", "&&");
            Enabled = !title;
            AutoSize = false;
            Margin = Padding.Empty;
            Height = menu.Px(title ? 29 : 35);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int Px(int n) => menu.Px(n);
            bool active = Enabled && (Selected || Pressed);
            if (active)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Glass.Fill(g, new(Px(5), 0, Width - Px(10), Height), Px(5), menu.hover);
            }
            var color = active && menu.contrast ? SystemColors.HighlightText : Enabled ? menu.ForeColor : menu.muted;
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsTranslateTransform;
            if (icon != null)
            {
                int side = Px(18);
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(icon, new Rectangle(Px(24) - side / 2, (Height - side) / 2, side, side));
            }
            else if (glyph.Length != 0)
                TextRenderer.DrawText(g, glyph, menu.symbols, new Rectangle(Px(9), 0, Px(30), Height), color,
                    flags | TextFormatFlags.HorizontalCenter);
            int x = Px(title ? 15 : 43);
            TextRenderer.DrawText(g, label, title ? menu.heading : menu.body,
                new Rectangle(x, 0, Width - x - Px(15), Height), color, flags | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) icon?.Dispose();
            base.Dispose(disposing);
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { body.Dispose(); heading.Dispose(); symbols.Dispose(); }
    }
}
