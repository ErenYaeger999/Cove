namespace Cove;

internal sealed partial class Scene
{
    private TrackInfo? headerTrack;
    private const float MediaStep = 34, MediaInset = 5;
    internal static bool IsTransport(Command cmd) => cmd is Quick.Previous or Quick.Play or Quick.Next;
    internal void SetHeaderTrack(TrackInfo? value) => headerTrack = value;

    // The visible pixels have already been submitted to the input-transparent
    // header. Leave just the actual controls on the interactive desktop HWND.
    internal void PaintHeaderHits(Graphics g, Rectangle strip, bool passThrough)
    {
        var saved = g.Save();
        g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        using var empty = new SolidBrush(Color.FromArgb(0, 0, 0, 0));
        g.FillRectangle(empty, strip);
        if (!passThrough && State.MenuBar)
        {
            using var target = new SolidBrush(Color.FromArgb(1, 0, 0, 0));
            void Mark(float left, float right)
            {
                int x = (int)Math.Ceiling(left * Scale);
                int end = (int)Math.Ceiling(right * Scale);
                if (end > x) g.FillRectangle(target, x, 0, end - x, strip.Height);
            }
            Mark(12, 104);
            Mark(MediaStrip.Left, MediaStrip.Right);
            Mark(TrayStrip.Left, TrayStrip.Right);
            Mark(Hotspot(Command.Input).Left, Hotspot(Command.Clock).Right);
        }
        g.Restore(saved);
    }

    // Anchor both states to the status group. Only the left edge expands.
    private RectangleF MediaStrip
    {
        get
        {
            float right = TrayStrip.Left - 14;
            float width = headerTrack == null ? 76 : Math.Min(Math.Clamp(State.Width - 650, 244, 326), right - 116);
            return new(right - width, 0, width, HeaderHeight);
        }
    }
    internal Rectangle MediaDamage
    {
        get
        {
            var r = Physical(MediaStrip);
            r.Inflate(2, 0);
            return r;
        }
    }
    private static float KeysLeft(RectangleF strip) => strip.Right - MediaInset - MediaStep * 3;

    private Command MediaHit(float x)
    {
        if (headerTrack is not { } t) return Command.Media;
        float offset = x - KeysLeft(MediaStrip);
        if (offset < 0) return Command.Media;
        return (int)(offset / MediaStep) switch
        {
            0 when t.Previous => Quick.Previous,
            1 when t.Play => Quick.Play,
            2 when t.Next => Quick.Next,
            _ => Command.None
        };
    }

    private void DrawHeaderMedia(Graphics g)
    {
        var strip = MediaStrip;
        var shell = RectangleF.Inflate(strip, 0, -3.5f);
        float cy = strip.Height / 2;
        bool light = darkRight;
        var ink = light ? Ink : Color.White;
        var accent = light ? Blue : Color.FromArgb(151, 208, 255);
        bool selected = State.Panel == Pane.Controls && selectedStatus == Command.Media && State.Reveal.Target == 1;
        var face = light ? Color.FromArgb(152, Color.White) : Color.FromArgb(172, 19, 28, 48);
        Glass.Fill(g, shell, 14, face);
        using var rim = new Pen(Color.FromArgb(light ? 24 : 55, ink), .8f);
        using var path = Glass.Round(shell, 14);
        g.DrawPath(rim, path);
        float keys = KeysLeft(strip);
        if (Highlight == Command.Media || selected)
        {
            var body = shell;
            if (headerTrack != null) body.Width = keys - shell.Left;
            Glass.Fill(g, body, 14, Color.FromArgb(light ? 22 : 36, selected ? accent : ink));
        }
        float x = strip.Left;
        if (headerTrack is not { } track)
        {
            Glyph(g, "\uE8D6", x + 19, cy, 15, accent);
            Text(g, "媒体", x + 33, cy - .5f, 13, ink, true);
            return;
        }

        // A static waveform marks playback without keeping the frame loop alive.
        if (track.Playing)
        {
            ReadOnlySpan<int> heights = [5, 11, 16, 9, 6];
            for (int i = 0; i < heights.Length; i++)
                Glass.Fill(g, new(x + 12 + 3.5f * i, cy - heights[i] / 2f, 2, heights[i]), 1, accent);
        }
        else Glyph(g, "\uE8D6", x + 19, cy, 15, accent);
        string title = string.IsNullOrWhiteSpace(track.Title) ? "媒体播放" : track.Title;
        float available = keys - x - 45;
        Caption(g, title, x + 34, cy - .5f, available, 13, ink, true);
        if (track.Artist.Length > 0)
        {
            using var font = new Font("Microsoft YaHei UI", 13, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = StringFormat.GenericTypographic;
            float used = g.MeasureString(title, font, new PointF(0, 0), format).Width + 8;
            if (available - used >= 50)
                Caption(g, "·  " + track.Artist, x + 34 + used, cy - .5f, available - used, 12,
                    Color.FromArgb(174, ink));
        }
        g.DrawLine(rim, keys - 3, cy - 7, keys - 3, cy + 7);

        void Key(int slot, Command cmd, bool enabled)
        {
            float cx = keys + (slot + .5f) * MediaStep;
            if (enabled && Highlight == cmd)
                Glass.Fill(g, new(cx - 13, cy - 12, 26, 24), 12, Color.FromArgb(light ? 35 : 50, ink));
            using var fill = new SolidBrush(enabled ? ink : Color.FromArgb(78, ink));
            var save = g.Save();
            g.TranslateTransform(cx, cy);
            if (cmd == Quick.Play)
            {
                if (track.Playing)
                {
                    Glass.Fill(g, new(-5.1f, -6, 3.7f, 12), 1.2f, fill.Color);
                    Glass.Fill(g, new(1.4f, -6, 3.7f, 12), 1.2f, fill.Color);
                }
                else g.FillPolygon(fill, [new PointF(-4.2f, -6.7f), new(6.5f, 0), new(-4.2f, 6.7f)]);
            }
            else
            {
                if (cmd == Quick.Previous) g.ScaleTransform(-1, 1);
                g.FillPolygon(fill, [new PointF(-6.1f, -5.5f), new(3, 0), new(-6.1f, 5.5f)]);
                Glass.Fill(g, new(3.7f, -5.5f, 2.2f, 11), 1, fill.Color);
            }
            g.Restore(save);
        }
        Key(0, Quick.Previous, track.Previous);
        Key(1, Quick.Play, track.Play);
        Key(2, Quick.Next, track.Next);
    }
}
