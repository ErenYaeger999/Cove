using System.Drawing.Imaging;
using System.IO;

namespace Cove;

internal static class PreviewChecks
{
    private static void Expect(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Finish(Interaction state)
    {
        for (int i = 0; i < 240 && state.Moving; i++) state.Advance(1f / 120);
        Expect(!state.Moving, "Animation did not return to idle.");
    }

    internal static void Run()
    {
        using var scene = new Scene();
        var s = scene.State;
        foreach (var (w, h, dpi) in new[] { (690, 456, 1f), (1440, 810, 1.25f), (1920, 1200, 1.75f) })
        {
            var wall = new Bitmap(w, h, Glass.Argb);
            using (var g = Graphics.FromImage(wall)) g.Clear(w == 690 ? Color.White : Color.MidnightBlue);
            scene.SetBackground(wall, dpi, true);
            Point Pixel(float x, float y) => new((int)Math.Round(x * scene.Scale), (int)Math.Round(y * scene.Scale));
            foreach (int menuX in new[] { 135, 193, 260 })
                Expect(scene.Hit(Pixel(menuX, 17)) == Command.None, "Removed header command is still active.");
            Expect(scene.Hit(Pixel(45, 17)) == Command.About, "Cove help missing.");
            for (int size = 0; size < 3; size++)
            {
                scene.Act(Command.Small + size);
                scene.Act(Command.Clear + size);
                for (int i = 0; i < 9; i++)
                {
                    float cx = s.Center(i);
                    s.PointTo(i, cx);
                    Finish(s);
                    Expect(s.IndexAt(cx, s.DockY) == i && scene.Hit(Pixel(cx, s.DockY)) == Command.Icons + i, "Icon hit drift.");
                    Expect(s.Tile(i).Width > 60 * s.Density, "No magnification.");
                    for (int j = 0; j < 8; j++) Expect(s.Tile(j).Right < s.Tile(j + 1).Left, "Overlapping tiles.");
                    Expect(s.Tile(0).Left > 0 && s.Tile(8).Right < s.Width, "Clipped tile.");
                }
                s.Leave();
                Finish(s);
                var settings = scene.Hit(Pixel(s.Center(7), s.DockY));
                scene.Act(settings);
                Finish(s);
                Expect(s.Selected == 7 && s.Panel is Pane.Appearance or Pane.Wallpaper, "Settings icon missing.");
                float x = Math.Clamp(s.Center(7) - 181, 26, s.Width - 388);
                float y = s.Dock.Top - 452;
                var anchor = scene.PanelDirty;
                scene.Act(scene.Hit(Pixel(x + 101, y + 80)));
                Expect(s.Panel == Pane.Appearance && !s.Moving, "Appearance tab re-opened panel.");
                using (scene.Snapshot()) { }
                for (int i = 0; i < 3; i++) scene.FocusNext(1);
                Expect(scene.Focused == Command.Clear, "Missing material choices.");
                scene.FocusNext(-1);
                Expect(scene.Focused == Command.Wallpaper && scene.Hit(Pixel(x + 260, y + 80)) == Command.Wallpaper, "Wallpaper tab.");
                scene.Act(scene.Focused);
                Expect(scene.Focused == Command.Wallpaper && anchor == scene.PanelDirty && !s.Moving, "Tab focus or anchor shifted.");
                using (scene.Snapshot()) { }
                foreach (var (cx, cy, action) in new[] { (92, 314, Command.Open), (236, 314, Command.Follow), (180, 363, Command.Personalize) })
                {
                    scene.FocusNext(1);
                    Expect(scene.Focused == action && scene.Hit(Pixel(x + cx, y + cy)) == action, "Wallpaper action unreachable.");
                }
                scene.Act(settings);
                s.Advance(.055f);
                float mid = s.Reveal.Value;
                Expect(mid is > 0 and < 1, "Missing exit motion.");
                scene.Act(settings);
                Expect(s.Reveal.Value == mid && s.Panel == Pane.Wallpaper, "Reversal jumped or lost the active page.");
                Finish(s);
                scene.Act(Command.Close);
                Finish(s);
                Expect(!scene.HasPanel && s.Strength.Value == 0, "Close did not settle.");
            }
        }
        scene.Act(Command.Icons + 3);
        Finish(s);
        Expect(s.Panel == Pane.Info && s.Selected == 3, "Photos should not lead to settings.");
        scene.Act(Command.Close);
        Finish(s);
        scene.Act(Command.Animate);
        scene.Act(Command.Icons);
        Expect(!s.Moving && s.Panel == Pane.Apps && s.Reveal.Value == 1, "Reduced motion failed.");
        scene.Act(Command.MenuBar);
        Expect(scene.Hit(new Point(10, 10)) == Command.Close, "Hidden menu consumed input.");
        scene.Act(Command.Close);
        Expect(!s.Moving && !scene.HasPanel, "Reduced motion close failed.");
        scene.Act(Command.Settings);
        Expect(s.Panel == Pane.Wallpaper && !s.Moving, "Hidden header blocked access.");
    }

    internal static void Render(string folder)
    {
        Directory.CreateDirectory(folder);
        using var scene = new Scene();
        string path = Wallpaper.SystemPath() ?? throw new FileNotFoundException("Missing Windows wallpaper.");
        scene.SetBackground(Wallpaper.Load(path, 1440, 810), 1.25f, true);
        void Save(string name)
        {
            Finish(scene.State);
            using var frame = scene.Snapshot();
            frame.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
        }
        Save("desktop");
        scene.State.PointTo(4, scene.State.Center(4));
        Save("hover");
        scene.State.Leave();
        scene.State.PointTo(7, scene.State.Center(7));
        Save("settings");
        scene.State.Leave();
        scene.Act(Command.Appearance);
        Save("appearance");
        scene.Act(Command.Wallpaper);
        Save("wallpaper");
    }
}
