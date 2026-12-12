using System.Drawing.Drawing2D;

namespace Cove;

internal sealed partial class Scene
{
    // Keep the tray ranges below the quick actions, which start at 600.
    private const int TrayLimit = Command.TrayPin - Command.TrayIcon;
    private const int TrayColumns = 4, TrayPageSize = TrayColumns * 4;
    private const float TrayPitch = 30, TrayGridY = 62, TrayRow = 70;
    private IReadOnlyList<TrayItem> trayItems = [];
    private int[] trayPinned = [];
    private Bitmap? trayGlass;
    private Point trayOrigin;
    private bool trayEnabled;
    private int trayPage;
    private Command trayHover;
    private int TrayCount => Math.Min(trayItems.Count, TrayLimit);
    private int TrayPages => Math.Max(1, (TrayCount + TrayPageSize - 1) / TrayPageSize);
    private float TrayGridEnd => TrayGridY + TrayRow * Math.Clamp((TrayCount + TrayColumns - 1) / TrayColumns, 1, 4);
    private float TrayPanelHeight => TrayGridEnd + 44;

    internal static bool IsTrayIcon(Command cmd) => cmd is >= Command.TrayIcon and < Command.TrayPin;
    internal static bool IsTrayPin(Command cmd) => cmd >= Command.TrayPin && cmd < Command.TrayPin + TrayLimit;
    internal TrayItem? TrayTarget(Command cmd)
    {
        int i = IsTrayPin(cmd) ? cmd - Command.TrayPin : cmd - Command.TrayIcon;
        return i >= 0 && i < TrayCount ? trayItems[i] : null;
    }

    internal bool TrayBackgroundAt(Point pixel) => State.Panel == Pane.Tray &&
        State.Reveal.Target == 1 && State.Reveal.Value >= .65f && PopupSurface.Contains(pixel) && Hit(pixel) == Command.None;

    internal Point TrayAnchor(Command cmd)
    {
        var tile = TrayTile(cmd - (IsTrayPin(cmd) ? Command.TrayPin : Command.TrayIcon));
        return new(PopupSurface.X + (int)((tile.Left + tile.Width / 2) * Scale),
            PopupSurface.Y + (int)((tile.Top + 25) * Scale));
    }

    // The session owns the bitmaps and publishes the same snapshot to all displays.
    // No rasterization for a closed panel, even when an icon animates.
    internal void SetTray(IReadOnlyList<TrayItem> items)
    {
        var focus = Focused;
        string? focusedId = TrayTarget(focus)?.Id;
        string? hoveredId = TrayTarget(trayHover)?.Id;
        trayEnabled = true;
        trayItems = items;
        trayPinned = Enumerable.Range(0, TrayCount).Where(i => items[i].Pinned).Take(3).ToArray();
        trayPage = Math.Min(trayPage, TrayPages - 1);
        if (State.Panel != Pane.Tray || background == null) return;
        if (hoveredId != TrayTarget(trayHover)?.Id) trayHover = Command.None;
        ResetPanel();
        PreparePanel(Pane.Tray, -1);
        // Never transfer keyboard focus to a different app after removal or sorting.
        if (focus != Command.None)
            keyboard = buttons.FindIndex(b => focusedId == null ? b.action == focus :
                IsTrayPin(b.action) == IsTrayPin(focus) && TrayTarget(b.action)?.Id == focusedId);
    }

    private RectangleF TrayStrip
    {
        get
        {
            float right = Hotspot(Command.Input).Left;
            if (!trayEnabled) return new(right, 0, 0, HeaderHeight);
            float width = TrayPitch * (trayPinned.Length + 1);
            return new(right - width - 4, 0, width, HeaderHeight);
        }
    }

    private Command TrayHeaderHit(float x)
    {
        int slot = (int)((x - TrayStrip.Left) / TrayPitch);
        return slot < trayPinned.Length ? Command.TrayIcon + trayPinned[slot] : Command.Tray;
    }

    private void DrawHeaderTray(Graphics g, Color ink)
    {
        if (!trayEnabled) return;
        var strip = TrayStrip;
        bool expanded = State.Panel == Pane.Tray && State.Reveal.Target == 1;
        for (int i = 0; i <= trayPinned.Length; i++)
        {
            float cx = strip.Left + (i + .5f) * TrayPitch, cy = HeaderHeight / 2;
            bool arrow = i == trayPinned.Length;
            if (Highlight == TrayHeaderHit(cx) || (arrow && expanded))
                Glass.Fill(g, new(cx - 14, cy - 14, 28, 28), 9, Color.FromArgb(arrow && expanded ? 52 : 34, ink));
            if (!arrow)
            {
                DrawTrayIcon(g, trayItems[trayPinned[i]], cx, cy, 16, darkRight);
                continue;
            }
            using var pen = new Pen(ink, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            float d = expanded ? -2.3f : 2.3f;
            g.DrawLines(pen, [new PointF(cx - 5, cy - d), new(cx, cy + d), new(cx + 5, cy - d)]);
        }
    }

    private static void DrawTrayIcon(Graphics g, TrayItem item, float x, float y, float size, bool light)
    {
        bool empty = item.Tone == TrayTone.Empty;
        if (empty || (light && item.Tone == TrayTone.Pale) || (!light && item.Tone == TrayTone.Dark))
        {
            float half = size * .62f;
            Glass.Fill(g, new(x - half, y - half, half * 2, half * 2), half * .55f,
                empty ? Blue : light ? Color.FromArgb(182, 36, 54, 81) : Color.FromArgb(200, Color.White));
        }
        if (empty) Glyph(g, "\uECAA", x, y, size * .72f, Color.White);
        else g.DrawImage(item.Icon, new RectangleF(x - size / 2, y - size / 2, size, size));
    }

    private static RectangleF TrayTile(int index)
    {
        int slot = index % TrayPageSize;
        return new(23 + slot % TrayColumns * 80, TrayGridY + slot / TrayColumns * TrayRow, 76, 66);
    }
    private static RectangleF PinArea(RectangleF tile) => new(tile.Right - 22, tile.Top, 22, 22);

    private static void DrawPin(Graphics g, RectangleF tile, bool pinned, bool hot)
    {
        var rect = PinArea(tile);
        var state = g.Save();
        g.TranslateTransform(rect.X + 11, rect.Y + 11);
        if (pinned || hot)
            Glass.Fill(g, new(-9, -9, 18, 18), 9, pinned ? Blue : Color.FromArgb(215, Color.White));
        Glyph(g, "\uE718", 0, 0, 11, pinned ? Color.White : Blue);
        g.Restore(state);
    }

    private void DrawTray(Graphics g)
    {
        Text(g, TrayCount.ToString(), 115, 36, 14, Muted);
        if (TrayPages > 1)
        {
            void PageButton(float x, bool next)
            {
                bool enabled = next ? trayPage + 1 < TrayPages : trayPage > 0;
                if (enabled)
                {
                    Glass.Lens(g, new(x - 14, 21, 28, 28), 14, 132, true);
                    buttons.Add((new(x - 16, 18, 32, 34), next ? Command.TrayNext : Command.TrayPrevious));
                }
                Glyph(g, next ? "\uE76C" : "\uE76B", x, 35, 12, enabled ? Ink : Color.FromArgb(82, Ink));
            }
            PageButton(195, false);
            Text(g, $"{trayPage + 1} / {TrayPages}", 239, 35, 13, Muted, false, StringAlignment.Center);
            PageButton(283, true);
        }

        Glass.Lens(g, new(19, TrayGridY - 4, 324, TrayGridEnd - TrayGridY + 4), 19, 94);
        if (TrayCount == 0)
            Text(g, "等待应用注册托盘图标", 181, TrayGridY + 31, 15, Muted, false, StringAlignment.Center);
        using var font = new Font("Microsoft YaHei UI", 12, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(Ink);
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap
        };
        int start = trayPage * TrayPageSize;
        for (int i = start; i < Math.Min(TrayCount, start + TrayPageSize); i++)
        {
            var item = trayItems[i];
            var tile = TrayTile(i);
            float cx = tile.X + tile.Width / 2;
            DrawTrayIcon(g, item, cx, tile.Y + 22, 24, true);
            var label = (item.Label ?? item.Tooltip).AsSpan().Trim();
            int line = label.IndexOfAny('\r', '\n');
            g.DrawString((line < 0 ? label : label[..line]).ToString(), font, brush,
                new RectangleF(tile.X + 2, tile.Y + 38, tile.Width - 4, 21), format);
            if (item.Pinned) DrawPin(g, tile, true, false);
            // Separate hit target so right-click belongs to the original application.
            buttons.Add((PinArea(tile), Command.TrayPin + i));
            buttons.Add((tile, Command.TrayIcon + i));
        }
    }

    internal bool HoverTray(Point? location)
    {
        if (State.Panel != Pane.Tray || State.Reveal.Target == 0) return false;
        Command next = location is Point p && PopupSurface.Contains(p) ? Hit(p) : Command.None;
        if (trayHover == next) return false;
        trayHover = next;
        return true;
    }

    // Draw feedback over the cached grid so moving across icons never bakes glass.
    private void DrawTrayHover(Graphics g, float reveal)
    {
        var saved = g.Save();
        g.TranslateTransform(panelArea.X, panelArea.Y + PanelOffset);
        g.ScaleTransform(Scale, Scale);
        var action = reveal < 1 ? Command.None : trayHover != Command.None ? trayHover : Focused;
        string status = TrayCount == 0 ? "右键可刷新托盘图标" : "右键打开菜单，拖动排序，点图钉固定";
        if (TrayTarget(action) is { } item)
        {
            bool pin = IsTrayPin(action);
            var tile = TrayTile(action - (pin ? Command.TrayPin : Command.TrayIcon));
            Glass.Fill(g, tile, 13, Color.FromArgb(25, Blue));
            DrawPin(g, tile, item.Pinned, pin);
            status = pin ? (item.Pinned ? "取消固定" : "固定到顶栏") : item.Tooltip.ReplaceLineEndings("  ");
        }
        else if (action is Command.TrayPrevious or Command.TrayNext)
        {
            var rect = buttons.Find(b => b.action == action).rect;
            if (!rect.IsEmpty) Glass.Fill(g, rect, 14, Color.FromArgb(24, Blue));
        }
        Caption(g, status, 24, TrayGridEnd + 20, 314, 12.5f, Color.FromArgb((int)(255 * reveal), Muted));
        g.Restore(saved);
    }
}
