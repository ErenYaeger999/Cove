using System.IO;

namespace Cove;

internal static class DesktopChecks
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Desktop: " + label);
    }

    private static void CheckVisibility()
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

        const uint caption = 0x00C00000, thickFrame = 0x00040000, popup = 0x80000000;
        var covered = new DesktopVisibility(false, true, true);
        foreach (var screen in new[] { display, new Rectangle(0, 0, 2560, 1440) })
        {
            DesktopVisibility AutoHide(Rectangle? client, bool zoomed, uint style) =>
                DesktopVisibility.Evaluate(screen, screen, screen, dock, 44, client, zoomed, style);
            var belowTitle = Rectangle.FromLTRB(screen.Left, screen.Top + 32, screen.Right, screen.Bottom);
            Check(AutoHide(belowTitle, true, caption | thickFrame) == covered, "maximized with taskbar hidden");
            Check(AutoHide(belowTitle, false, caption) == covered, "outer frame alone covers screen");
            Check(AutoHide(screen, true, thickFrame) == covered, "maximized custom title bar");
            Check(AutoHide(null, true, thickFrame) == covered, "unavailable maximized client");
            Check(AutoHide(screen, false, popup).FullScreen, "borderless full screen");
            Check(AutoHide(screen, true, popup).FullScreen, "maximized borderless game");
            Check(AutoHide(screen, false, thickFrame).FullScreen, "full-screen client retains resize style");
            var inset = screen with { Height = screen.Height - 2 };
            Check(DesktopVisibility.Evaluate(screen, inset, inset, dock, 44, inset, true, thickFrame) == covered,
                "maximized above thin auto-hide strip");
        }
        Check(DesktopVisibility.ShellVisibility("Shell_TrayWnd", covered) == covered &&
            DesktopVisibility.ShellVisibility("Shell_SecondaryTrayWnd", At(display)) == At(display),
            "taskbar focus lost underlying occlusion");
        Check(DesktopVisibility.ShellVisibility("Progman", covered) == default(DesktopVisibility) &&
            DesktopVisibility.ShellVisibility("ordinary", covered) == null, "desktop and application focus");
    }

    internal static void Run()
    {
        CheckVisibility();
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
