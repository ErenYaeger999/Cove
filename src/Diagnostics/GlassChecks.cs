namespace Cove;

internal static class GlassChecks
{
    private static void Require(bool passed, string name)
    {
        if (!passed) throw new InvalidOperationException("Glass: " + name);
    }

    internal static void Run()
    {
        using var circle = Glass.Round(new(0, 0, 32, 32), 16);
        Require(!circle.IsVisible(2, 2) && circle.IsVisible(16, 1), "round control radius");
        CheckTransparentFade();
        CheckDesktopMaterial();
        CheckLiveLens();
        foreach (float scale in new[] { .75f, 1.25f, 1.875f })
        {
            CheckPanelFade(scale);
            int width = (int)(384 * scale), height = (int)(202 * scale);
            using var wall = new Bitmap(width, height, Glass.Argb);
            using (var g = Graphics.FromImage(wall))
            {
                g.Clear(Color.FromArgb(22, 24, 36));
                for (int x = 0; x < width; x += 20) g.FillRectangle(Brushes.White, x, 0, 10, height);
            }
            var edge = new Rectangle(0, 0, width, height);
            using var glass = Glass.Bake(wall, edge, 30 * scale, scale, Finish.Clear, true);
            Require(glass.GetPixel(0, 0).A == 0 && glass.GetPixel(width - 1, height - 1).A == 0, "transparent corners");
            Require(glass.GetPixel(width / 2, height / 2).A == 255, "opaque interior");
            using var frost = Glass.Bake(wall, edge, 30 * scale, scale, Finish.Frost, true);
            int Contrast(Bitmap b)
            {
                int hi = 0, lo = 255;
                for (int i = 50; i < 90; i++)
                {
                    int red = b.GetPixel(i, height / 2).R;
                    hi = Math.Max(hi, red);
                    lo = Math.Min(lo, red);
                }
                return hi - lo;
            }
            Require(Contrast(glass) > Contrast(frost) + 8, "liquid retains more detail than frost");
            using var inset = (Bitmap)glass.Clone();
            var area = new Rectangle(40, 40, width - 80, height - 80);
            Glass.RefractInset(glass, inset, area, 15 * scale, scale);
            Require(glass.GetPixel(width / 2, height / 2) == inset.GetPixel(width / 2, height / 2), "refraction outside the text area only");
            Require(!Enumerable.Range(40, 20).All(x => inset.GetPixel(x, height / 2) == glass.GetPixel(x, height / 2)), "secondary lens missing");
        }
        using var scene = new Scene();
        var background = new Bitmap(1000, 700, Glass.Argb);
        using (var g = Graphics.FromImage(background)) g.Clear(Color.FromArgb(32, 42, 60));
        scene.SetBackground(background, 1, true);
        scene.Act(Command.Network);
        scene.State.Advance(.3f);
        using var initial = scene.Snapshot();
        var point = new Point(626, 245);
        var dirty = scene.MoveLight(point);
        Require(!dirty.IsEmpty && dirty.Width < 300 && dirty.Height < 300, "local reflection");
        Require(scene.MoveLight(point).IsEmpty, "stationary cursor should not invalidate");
        using var lit = scene.Snapshot();
        bool changed = false;
        for (int x = 624; x <= 639; x++) changed |= initial.GetPixel(x, 245) != lit.GetPixel(x, 245);
        Require(changed, "edge highlight missing");
        var restore = scene.MoveLight(null);
        using (var g = Graphics.FromImage(lit)) scene.Paint(g, restore);
        for (int x = 624; x <= 639; x++)
            Require(initial.GetPixel(x, 245) == lit.GetPixel(x, 245), "stale reflection after leave");
        scene.Act(Command.Animate);
        Require(scene.MoveLight(point).IsEmpty, "respect reduced motion");
        scene.Act(Command.Animate);
        scene.Act(Command.Frost);
        Require(scene.MoveLight(point).IsEmpty, "no moving light on frost");
    }

    private static void CheckLiveLens()
    {
        for (int i = 0; i <= 20; i++)
        {
            float fade = i / 20f;
            var (outer, mid, inner) = Glass.BackdropBands(fade);
            float bevel = outer + mid * (1 - outer);
            float centre = bevel + inner * (1 - bevel);
            Require(outer >= 0 && outer <= bevel && bevel <= centre && centre <= 1, "blur depth order");
            Require(Math.Abs(centre - .988f * fade) < .0001f && Math.Abs(outer - .23f * fade) < .0001f,
                "nested blur flash during reveal");
        }
        foreach (bool popup in new[] { true, false })
        {
            var size = new Size(420, popup ? 300 : 96);
            using var lens = Glass.Coating(size, 36, 1.25f, Finish.Clear, popup, true);
            using var opaque = Glass.Coating(size, 36, 1.25f, Finish.Clear, popup, false);
            int x = size.Width / 2, y = size.Height / 2;
            int alpha = lens.GetPixel(x, y).A;
            Require(alpha < opaque.GetPixel(x, y).A && (popup ? alpha is > 100 and < 140 : alpha is > 22 and < 60),
                "live body tint");
            Require(lens.GetPixel(0, 0).A == 0 && lens.GetPixel(x, 1).A > alpha, "live rim lighting");
        }
    }

    private static void CheckDesktopMaterial()
    {
        static Bitmap Example(Color color, Finish finish, bool blur)
        {
            using var scene = new Scene();
            scene.ApplyOptions(new DesktopOptions { Material = finish, Animate = false, MenuBar = false });
            scene.SetBackdrop(blur);
            var wall = new Bitmap(1000, 720, Glass.Argb);
            using (var canvas = Graphics.FromImage(wall)) canvas.Clear(color);
            scene.SetBackground(wall, 1, true);
            scene.Act(Command.Desktop);
            return scene.Snapshot();
        }
        foreach (var material in new[] { Finish.Clear, Finish.Frost })
        {
            using var red = Example(Color.Red, material, true);
            using var blue = Example(Color.Blue, material, true);
            using var fallback = Example(Color.Red, material, false);
            for (int y = 0; y < red.Height; y += 11)
                for (int x = 0; x < red.Width; x += 17)
                    Require(red.GetPixel(x, y) == blue.GetPixel(x, y), "desktop glass leaked wallpaper");
            int a = red.GetPixel(705, 280).A;
            Require(a is > 75 and < 250 && fallback.GetPixel(705, 280).A > a, "desktop glass contrast fallback");
        }
    }

    private static void CheckTransparentFade()
    {
        using var scene = new Scene();
        scene.SetBackground(new Bitmap(960, 720, Glass.Argb), 1, true);
        scene.Act(Command.Settings);
        scene.State.Advance(.04f);
        using var frame = scene.Snapshot();
        var bounds = scene.PanelDirty;
        int cx = bounds.Left + bounds.Width / 2;
        int alpha = frame.GetPixel(cx, bounds.Top + bounds.Height / 2).A;
        Require(Math.Abs(alpha - 255 * scene.State.Reveal.Value) < 2, "panel fade lost alpha");
        Require(frame.GetPixel(bounds.Left + 3, bounds.Bottom - 3).A == 0, "opaque shadow corners");
        Require(Enumerable.Range(1, 20).Any(i => frame.GetPixel(cx, bounds.Bottom - i).A is > 0 and < 100),
            "missing translucent panel shadow");
    }

    private static void CheckPanelFade(float scale)
    {
        using var scene = new Scene();
        var wall = new Bitmap((int)(960 * scale), (int)(720 * scale), Glass.Argb);
        using (var g = Graphics.FromImage(wall))
        {
            g.Clear(Color.MidnightBlue);
            for (int y = 0; y < wall.Height; y += 23) g.FillRectangle(Brushes.White, 0, y, wall.Width, 11);
        }
        scene.SetBackground(wall, scale, true);
        var state = scene.State;
        foreach (var entry in new[] { Command.Settings, Command.Network })
        {
            using var closed = scene.Snapshot();
            scene.Act(entry);
            state.Advance(.3f);
            using var open = scene.Snapshot();
            Rectangle area = scene.PanelDirty;

            // A fixed glass sample must blend the same two screen pixels throughout
            // the fade. Use the settled hit map so this also covers layout changes.
            var hits = new List<(Point Pixel, Command Action)>();
            int margin = (int)Math.Ceiling(21 * scale);
            for (int y = area.Top + margin; y < area.Bottom - margin; y += 3)
                for (int x = area.Left; x < area.Right; x += 19)
                    if (scene.Hit(new(x, y)) is var action and not (Command.None or Command.Close))
                        hits.Add((new(x, y), action));
            Require(hits.Count > 0, "missing panel controls");

            void CheckFrame()
            {
                using var frame = scene.Snapshot();
                float t = state.Reveal.Value;
                Require(t is > 0 and < 1 && area == scene.PanelDirty, "unstable fade bounds");
                // The selected status icon changes independently above the panel.
                for (int y = Math.Max(area.Top, scene.HeaderDirty.Bottom); y < area.Bottom; y += 13)
                    for (int x = area.Left; x < area.Right; x += 17)
                    {
                        int a = closed.GetPixel(x, y).R, b = open.GetPixel(x, y).R;
                        Require(Math.Abs(frame.GetPixel(x, y).R - (a + (b - a) * t)) < 4,
                            "wallpaper moved during liquid fade");
                    }
            }

            scene.Act(Command.Close);
            state.Advance(.02f);
            CheckFrame();
            Require(hits.All(h => scene.Hit(h.Pixel) == Command.None), "closing panel accepted click");
            float before = state.Reveal.Value;
            scene.Act(entry);
            Require(state.Reveal.Value == before, "fade jumped on reversal");
            state.Advance(.009f);
            CheckFrame();
            Require(hits.All(h => scene.Hit(h.Pixel) == h.Action), "fade hit map shifted");
            scene.Act(Command.Animate);
            Require(!state.Moving && state.Reveal.Value == 1, "reduced motion did not finish fade");
            scene.Act(Command.Close);
            Require(!scene.HasPanel && !state.Moving, "reduced motion did not close");
            scene.Act(Command.Animate);
        }
    }
}
