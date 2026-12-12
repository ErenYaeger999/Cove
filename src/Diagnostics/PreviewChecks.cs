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
        CheckDesktop();
    }

    private static void CheckDesktop()
    {
        AppLink[] pins = [new("First", "first.lnk", "first.exe", "shared"), new("Second", "second.lnk", "second.exe", "shared")];
        AppWindow[] windows = [new(1,"Second","SECOND.EXE",null,false), new(2,"One","one.exe",null,false),
            new(3,"Second","second.exe","shared",true), new(4,"Two","two.exe",null,false)];
        var apps = DockModel.Group(pins, windows, []);
        Expect(apps.Length == 4 && !apps[0].Running && apps[1].Active && apps[1].Windows.Count == 2, "Duplicate pin grouping.");
        var reordered = DockModel.Group(pins, windows.Reverse().ToArray(), apps);
        Expect(apps.Select(a => a.Key).SequenceEqual(reordered.Select(a => a.Key)), "Focus reordered Dock.");
        using var scene = new Scene();
        var s = scene.State;
        scene.SetApps(apps, new());
        scene.SetBackground(new Bitmap(808, 608, Glass.Argb), 1, true);
        Expect(s.Count == 7 && scene.IconCommand(1) == Command.App && scene.IconCommand(5) == Command.Settings, "Live Dock layout.");
        foreach (var command in new[] { Command.Input, Command.Power, Command.Volume, Command.Network, Command.Clock })
        {
            float x = command == Command.Clock ? 740 : 808 - 198 - 40 * (Command.Network - command);
            Expect(scene.Hit(new((int)x, 17)) == command, "Unreachable status icon.");
            scene.Act(command);
            Finish(s);
            Expect(s.Panel == (command == Command.Clock ? Pane.Calendar : Pane.Controls), "Wrong status panel.");
            using (scene.Snapshot()) { }
            if (command == Command.Clock) continue;
            int left = 808 - 362 - 14;
            Expect(scene.Hit(new(left + 100, 48 + 90)) == Command.SystemNetwork, "Network link missing.");
            Expect(scene.Hit(new(left + 100, 48 + 152)) == Command.SystemPower, "Power link missing.");
            Expect(scene.Hit(new(left + 100, 48 + 214)) == Command.SystemInput, "Input link missing.");
            Expect(scene.Hit(new(left + 100, 48 + 276)) == Command.SystemVolume, "Volume link missing.");
            Expect(scene.Hit(new(left + 60, 48 + 334)) == Command.Mute, "Mute button missing.");
            Expect(scene.Hit(new(left + 322, 48 + 334)) == Command.Louder, "Volume increase missing.");
            Expect(scene.VolumeAt(new(left + 226, 48 + 334)) == 50 && scene.VolumeAt(new(left + 500, 0), true) == 100, "Volume drag mapping.");
        }
        scene.Act(Command.Close); Finish(s);
        scene.Act(Command.Volume); Finish(s);
        scene.SetStatus(new("EN", null, false, null, false, false, false));
        using (scene.Snapshot()) { }
        scene.Act(Command.Close); Finish(s);
        var many = Enumerable.Range(0, 50).Select(i => new AppLink("App " + i, i + ".lnk", null, null)).ToArray();
        scene.SetApps(DockModel.Group(many, [], []), new());
        Expect(s.Dock.Left >= 20 && scene.IconCommand(s.Count - 3) == Command.More, "Overflow access.");
        scene.Act(Command.More); Finish(s);
        using (scene.Snapshot()) { }
        scene.Act(Command.Next);
        Expect(s.Panel == Pane.Apps && !s.Moving, "Page change re-opened launcher.");
        scene.Act(Command.Settings);
        scene.SetApps(apps, new());
        Expect(s.Selected == s.SettingsIndex, "Settings anchor not updated.");
        using (scene.Snapshot()) { }
    }

    internal static void Render(string folder)
    {
        Directory.CreateDirectory(folder);
        using var scene = new Scene();
        string path = Wallpaper.SystemPath() ?? throw new FileNotFoundException("Missing Windows wallpaper.");
        var apps = DockModel.Group(TaskbarPins.Read(), RunningApps.Read(), []);
        var images = new Dictionary<string, Bitmap>();
        foreach (var app in apps)
            if (AppArtwork.Load(app.Pin, app.Windows.FirstOrDefault(), 96) is { } icon) images[app.Key] = icon;
        using var status = new SystemStatus(() => { });
        scene.SetStatus(status.Read());
        scene.SetApps(apps, images);
        Console.WriteLine($"Pins {apps.Count(a => a.Pin != null)}, windows {apps.Sum(a => a.Windows.Count)}, groups {apps.Length}, icons {images.Count}.");
        scene.SetBackground(Wallpaper.Load(path, 1440, 810), 1.25f, true);
        void Save(string name)
        {
            Finish(scene.State);
            using var frame = scene.Snapshot();
            frame.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
        }
        Save("desktop");
        int middle = scene.State.Count / 2;
        scene.State.PointTo(middle, scene.State.Center(middle));
        Save("hover");
        scene.State.Leave();
        scene.State.PointTo(scene.State.SettingsIndex, scene.State.Center(scene.State.SettingsIndex));
        Save("settings");
        scene.State.Leave();
        scene.Act(Command.Appearance);
        Save("appearance");
        scene.Act(Command.Wallpaper);
        Save("wallpaper");
        scene.Act(Command.Network);
        Save("controls");
        scene.Act(Command.Clock);
        Save("calendar");
        scene.Act(Command.Icons);
        Save("launcher");
    }
}
