using System.IO;

namespace Cove;

internal static class DesktopChecks
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Desktop: " + label);
    }

    internal static void Run()
    {
        var display = new Rectangle(-1920, 127, 1920, 1080);
        var work = new Rectangle(-1920, 127, 1920, 1020);
        var dock = new Rectangle(450, 908, 1020, 95);
        DesktopVisibility At(Rectangle app) => DesktopVisibility.Evaluate(display, work, app, dock, 44);
        Check(At(work) == new DesktopVisibility(false, true, true), "maximized work area");
        Check(At(display).FullScreen && !At(new(0, 0, 1920, 1080)).FullScreen, "per display full screen");
        Check(At(new(-1250, 720, 600, 400)) == new DesktopVisibility(false, true, false), "dock cover");
        Check(At(new(-1900, 128, 280, 100)) == new DesktopVisibility(false, false, true), "top edge");
        Check(At(new(-1910, 240, 230, 120)) == default, "untouched");

        var data = new DesktopOptions { Desktop = true, Animate = false, SizeMode = 2, SmartHide = false };
        string file = Path.Combine(Path.GetTempPath(), "Cove-check-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Check(data.Write(file) && DesktopOptions.Read(file) == data, "options round trip");
            File.WriteAllText(file, "{");
            Check(DesktopOptions.Read(file) == new DesktopOptions(), "malformed options");
        }
        finally { File.Delete(file); }

        using var scene = new Scene();
        scene.ApplyOptions(data);
        scene.SetBackground(new Bitmap(1200, 800, Glass.Argb), 1.25f, true);
        using (var sibling = new Scene())
        {
            sibling.SetBackground((Bitmap)scene.Wall.Clone(), 1.25f, true);
            Check(scene.ShareWallpaper(sibling) && scene.Wall == sibling.Wall, "duplicate backdrop");
            var different = (Bitmap)scene.Wall.Clone();
            different.SetPixel(0, 12, Color.Red);
            sibling.SetBackground(different, 1.25f, true);
            Check(!scene.ShareWallpaper(sibling) && scene.Wall.GetPixel(0, 12).R == 0, "changed wallpaper");
        }
        using var image = scene.Snapshot();
        Check(image.GetPixel(600, 340).A == 0, "desktop must be click-through");
        Check(image.GetPixel(470, 15).A > 0, "missing top bar");
        Check(image.GetPixel(600, 725).A > 0, "missing Dock");
        scene.RevealBars(false, false, 0);
        using (var g = Graphics.FromImage(image))
        {
            scene.Paint(g, scene.DockDirty);
            scene.Paint(g, scene.HeaderDirty);
        }
        Check(image.GetPixel(470, 15).A == 0 && image.GetPixel(600, 725).A == 0, "hidden bars retained input");
        Check(scene.Hit(new(42, 15)) == Command.None, "hidden top bar accepted input");
        scene.RevealBars(true, true, 0);
        scene.Act(Command.Desktop);
        Check(scene.State.Panel == Pane.Desktop && !scene.Sliding, "desktop options panel");
        foreach (var action in new[] { Command.DesktopMode, Command.SmartHide, Command.AllScreens, Command.StartOnLogin, Command.TaskbarHide, Command.Exit })
        {
            var available = false;
            for (int i = 0; i < 12; i++) { scene.FocusNext(1); if (scene.Focused == action) { available = true; break; } }
            Check(available, "unreachable " + action);
        }
    }
}
