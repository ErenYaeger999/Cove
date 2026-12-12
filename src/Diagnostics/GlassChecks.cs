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
        foreach (float scale in new[] { .75f, 1.25f, 1.875f })
        {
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
}
