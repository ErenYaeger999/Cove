using System.Drawing.Drawing2D;

namespace Cove;

internal sealed partial class Scene
{
    private Point? light;

    // The pointer only moves highlights on cached surfaces. No polling or
    // rebuild of the refracted image is needed for hover.
    internal Rectangle MoveLight(Point? position)
    {
        if (State.Material != Finish.Clear || !State.Animate) position = null;
        if (light == position) return Rectangle.Empty;
        int r = (int)Math.Ceiling(110 * Scale);
        Rectangle Coverage(Point? point)
        {
            if (point is not Point p) return Rectangle.Empty;
            var zone = new Rectangle(p.X - r, p.Y - r, 2 * r + 1, 2 * r + 1);
            var dock = Physical(State.Dock);
            dock.Inflate(2, 2);
            var area = Rectangle.Intersect(zone, dock);
            if (HasPanel && State.Reveal.Value == 1)
            {
                var glass = Rectangle.Inflate(panelArea, 2, 2);
                var overlap = Rectangle.Intersect(zone, glass);
                if (!overlap.IsEmpty) area = area.IsEmpty ? overlap : Rectangle.Union(area, overlap);
            }
            return area;
        }
        Rectangle old = Coverage(light);
        light = position;
        Rectangle next = Coverage(position);
        return old.IsEmpty ? next : next.IsEmpty ? old : Rectangle.Union(old, next);
    }

    private void Reflect(Graphics g, RectangleF rect, float radius, bool inset = false)
    {
        if (light is not Point p || State.Material != Finish.Clear || !State.Animate) return;
        float reach = (inset ? 63 : 105) * Scale;
        float span = (inset ? 54 : 92) * Scale;
        float offset = .95f * Scale;
        float pad = radius * .77f;
        void Shine(bool horizontal, float line, float start, float end)
        {
            float along = horizontal ? p.X : p.Y;
            float distance = Math.Abs(line - (horizontal ? p.Y : p.X));
            if (distance >= reach || along < start - span || along > end + span) return;
            float strength = 1 - distance / reach;
            int alpha = (int)((inset ? 164 : 225) * strength * strength);
            if (alpha < 3) return;
            float lo = Math.Max(start, along - span), hi = Math.Min(end, along + span);
            if (hi - lo < 5 * Scale) return;
            float peak = Math.Clamp((along - lo) / (hi - lo), .15f, .85f);
            float tail = Math.Max(0, Math.Max(start - along, along - end) / span);
            alpha = (int)(alpha * (1 - tail));
            PointF At(float v) => horizontal ? new PointF(v, line) : new PointF(line, v);
            using var beam = new LinearGradientBrush(At(lo), At(hi), Color.Transparent, Color.White);
            beam.InterpolationColors = new ColorBlend
            {
                Positions = [0, peak * .52f, peak, peak + (1 - peak) * .48f, 1],
                Colors = [Color.FromArgb(0,Color.White),Color.FromArgb(alpha/3,Color.White),
                    Color.FromArgb(alpha,Color.White),Color.FromArgb(alpha/3,Color.White),Color.FromArgb(0,Color.White)]
            };
            using var edge = new Pen(beam, (inset ? .95f : 1.55f) * Scale);
            g.DrawLine(edge, At(lo), At(hi));
        }
        Shine(true, rect.Top + offset, rect.Left + pad, rect.Right - pad);
        Shine(true, rect.Bottom - offset, rect.Left + pad, rect.Right - pad);
        Shine(false, rect.Left + offset, rect.Top + pad, rect.Bottom - pad);
        Shine(false, rect.Right - offset, rect.Top + pad, rect.Bottom - pad);
    }

    private void PanelReflections(Graphics g)
    {
        if (light == null || State.Material != Finish.Clear || !State.Animate) return;
        Reflect(g, panelArea, 30 * Scale);
        if (builtPane != Pane.Controls) return;
        for (int i = 0; i < 4; i++)
        {
            var area = Physical(RowBounds(i));
            area.Offset(panelArea.Location);
            Reflect(g, area, RowRadius * Scale, true);
        }
    }
}
