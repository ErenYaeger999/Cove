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

    private static void CheckDockGeometry()
    {
        var state = new Interaction();
        state.Layout(808, 608);
        foreach (var (size, expected) in new[] { (0, 76.12f), (1, 86f), (2, 95.88f) })
        {
            state.SizeMode = size;
            state.SetCount(6);
            float reserved = Interaction.ReservedDockHeight(size);
            Check(Math.Abs(reserved - expected) < .001f, "reserved Dock height");
            Check(Math.Abs(state.Dock.Top - (state.Height - reserved) - 4) < .001f, "resting top clearance");
            foreach (var count in new[] { 6, state.MaxSlots, 9 })
            {
                state.SetCount(count);
                Check(Math.Abs(state.Dock.Bottom - (state.Height - 6)) < .001f, "Dock bottom gap");
                Check(state.Dock.Top >= state.Height - reserved + 3.999f, "Dock exceeds reserved area");
            }
        }
    }

    internal static void Run()
    {
        CheckVisibility();
        CheckDockGeometry();
        CheckEdges();
        Check(!new DesktopOptions().DockAutoHide, "Dock should stay visible by default");
        var data = new DesktopOptions { Desktop = true, Animate = false, SizeMode = 2, DockAutoHide = true };
        string file = Path.Combine(Path.GetTempPath(), "Cove-check-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Check(data.Write(file) && DesktopOptions.Read(file) == data, "options round trip");
            File.WriteAllText(file, """{"SmartHide":true,"Animate":false,"SizeMode":2,"Material":1,"MenuBar":false}""");
            var migrated = DesktopOptions.Read(file);
            Check(migrated == (data with { DockAutoHide = false, Material = Finish.Frost, MenuBar = false }),
                "old window avoidance must not opt into auto-hide or reset preferences");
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
        scene.RevealDock(false, 0);
        using (var g = Graphics.FromImage(image))
        {
            scene.Paint(g, scene.DockDirty);
            scene.Paint(g, scene.HeaderDirty);
        }
        Check(image.GetPixel(470, 15).A > 0 && image.GetPixel(600, 725).A == 0 &&
            scene.Hit(new(42, 15)) == Command.About, "hiding Dock affected the persistent header");
        scene.ApplyOptions(data with { MenuBar = false });
        using (var g = Graphics.FromImage(image))
        {
            scene.Paint(g, scene.DockDirty);
            scene.Paint(g, scene.HeaderDirty);
        }
        Check(image.GetPixel(470, 15).A == 0 && image.GetPixel(600, 725).A == 0, "hidden bars retained input");
        Check(scene.Hit(new(42, 15)) == Command.None, "hidden top bar accepted input");
        scene.ApplyOptions(data);
        scene.RevealDock(true, 0);
        scene.Act(Command.Desktop);
        Check(scene.State.Panel == Pane.Desktop && !scene.Sliding, "desktop options panel");
        foreach (var action in new[] { Command.DesktopMode, Command.DockAutoHide, Command.AllScreens, Command.StartOnLogin, Command.TaskbarHide, Command.Exit })
        {
            var available = false;
            for (int i = 0; i < 12; i++) { scene.FocusNext(1); if (scene.Focused == action) { available = true; break; } }
            Check(available, "unreachable " + action);
            if (action == Command.DockAutoHide)
            {
                scene.ApplyOptions(data with { DockAutoHide = false });
                Check(!scene.Options.DockAutoHide && scene.Focused == action, "auto-hide toggle lost keyboard focus");
            }
        }
    }

    private static void CheckEdges()
    {
        var work = new Rectangle(-1920, 44, 1920, 900);
        var upper = new Rectangle(-1920, 0, 1920, 44);
        var lower = new Rectangle(-1920, 944, 1920, 96);
        Check(DesktopSession.IncludeEdges(work, upper, lower) == new Rectangle(-1920, 0, 1920, 1040),
            "lost native taskbar clearance");
        Check(DesktopSession.IncludeEdges(work, upper, default).Bottom == work.Bottom, "auto-hide occupied space");
        Check(DesktopSession.IncludeEdges(work, default, lower).Top == work.Top, "unrequested top margin");
        var trigger = new DockRevealTrigger();
        var dock = new Rectangle(150, 918, 700, 76);
        bool At(int time, int x, int y, bool auto = true, bool full = false, bool hold = false) =>
            trigger.Visible(time, auto, full, hold, new Point(x, y), new Size(1000, 1000), dock, 1);
        Check(At(0, 500, 200, false) && !At(1, 500, 950), "default and auto-hide");
        Check(!At(2, 250, 999) && !At(62, 250, 999) && At(120, 250, 999), "edge dwell");
        Check(At(370, 240, 952) && At(550, 240, 490) && !At(880, 240, 490), "pointer grace");
        Check(!At(900, 250, 1000) && !At(1200, 250, 1000), "adjacent screen");
        Check(At(1250, 250, 450, hold: true) && !At(1260, 250, 999, full: true, hold: true) &&
            !At(1300, 250, 999), "full screen reset");
    }
}
