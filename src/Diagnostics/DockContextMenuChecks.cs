namespace Cove;

internal static class DockContextMenuChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Dock context menu: " + reason);
    }

    internal static void Run()
    {
        foreach (float scale in new[] { 1f, 1.25f, 2f })
        {
            using var menu = new DockContextMenu(scale);
            var work = new Rectangle(-1920, -300, 1920, 1080);
            var anchor = new Point(-960, 750);
            int calls = 0;
            string title = "A & B " + new string('窗', 150);
            menu.Divider();
            menu.Heading("窗口");
            var row = menu.AddAction(title, "", () => calls++, new Bitmap(24, 24));
            menu.Divider();
            menu.Divider();
            menu.AddAction("关闭窗口", "\uE8BB", () => { });
            var origin = menu.Origin(work, anchor);
            Check(menu.Items.Count == 4 && !menu.Items[0].CanSelect && menu.Items[2] is ToolStripSeparator,
                "duplicate divider or selectable heading");
            Check(row.AccessibleName == title && row.Text?.StartsWith("A && B ", StringComparison.Ordinal) == true,
                "literal ampersand in a window title turned into an accelerator");
            Check(Math.Abs(origin.X + menu.Width / 2 - anchor.X) <= 1 && origin.Y + menu.Height < anchor.Y,
                "popup not centered above the icon");
            var corner = new Point(work.Right - 15, work.Top + 12);
            var below = menu.Origin(work, corner, context: true);
            Check(below.Y > corner.Y && below.X + menu.Width <= corner.X &&
                work.Contains(new Rectangle(below, menu.Size)), "tray menu crossed the right edge");
            var lower = new Point(work.Left + 20, work.Bottom - 1);
            var above = menu.Origin(work, lower, context: true);
            Check(above.Y + menu.Height < lower.Y && work.Contains(new Rectangle(above, menu.Size)),
                "tray menu crossed the bottom edge");
            Check(menu.Width / scale is >= 260 and <= 300 && row.Height / scale is >= 34 and <= 36 &&
                row.Bounds.Right <= menu.Width, "DPI sizing or horizontal text overflow");
            row.PerformClick();
            Check(calls == 1, "action not invoked exactly once");

            int bottom = origin.Y + menu.Height;
            string? chosen = null;
            menu.PrependDocuments([@"C:\demo\A&B.pdf", @"C:\demo\example.txt"], path => chosen = path);
            var updated = menu.Origin(work, anchor);
            Check(updated.Y + menu.Height == bottom && menu.Items[1].AccessibleName == "A&B.pdf" &&
                menu.Items[3] is ToolStripSeparator, "late documents shifted the application commands");
            menu.Items[1].PerformClick();
            Check(chosen == @"C:\demo\A&B.pdf", "document command assigned to wrong file");

            for (int i = 0; i < 20; i++) menu.AddAction("窗口 " + i, "\uE8A5", () => { });
            foreach (var edge in new[] { work.Location, new Point(work.Right, work.Bottom) })
            {
                var bounds = new Rectangle(menu.Origin(work, edge), menu.Size);
                Check(work.Contains(bounds), "placement outside the monitor work area");
                Check(menu.Height / scale <= 431 && menu.DisplayRectangle.Height < menu.Height - menu.Padding.Vertical,
                    "long list did not reserve space for scrolling");
            }
        }
    }
}
