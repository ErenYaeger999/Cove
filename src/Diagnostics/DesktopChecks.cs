using System.IO;
using System.Runtime.InteropServices;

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

        var other = new Rectangle(0, 0, 2560, 1440);
        var browser = new Rectangle(120, 120, 760, 600);
        var dialog = new Rectangle(-800, 300, 450, 280);
        bool FullOn(Rectangle monitor, params Rectangle[] topToBottom)
        {
            var top = topToBottom.FirstOrDefault(rect => DesktopVisibility.IsApplicationOn(monitor, rect, 0, false));
            return DesktopVisibility.Evaluate(monitor, monitor, top, dock, 44).FullScreen;
        }
        Check(FullOn(display, browser, display) && !FullOn(other, browser, display) &&
            FullOn(display, display, browser), "changing monitors exposed a Dock over full screen");
        Check(!FullOn(display, browser, dialog, display) && !FullOn(display, browser) &&
            !DesktopVisibility.IsApplicationOn(display, display, 0, true) &&
            !DesktopVisibility.IsApplicationOn(display, display, 0x80, false), "covered or inactive full-screen window");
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

    private static void CheckGames()
    {
        bool Game(string? exe = null, string name = "", bool registered = false, bool full = true,
            bool foreground = true, bool exclusive = false) =>
            GameDetector.Matches(exe, name, registered, full, foreground, exclusive);
        Check(!Game(@"D:\League\LeagueClientUx.exe", "RCLIENT", registered: true, full: false) &&
            !Game(name: "RCLIENT", registered: true) &&
            !Game(@"D:\League\LEAGUECLIENTUX.EXE", registered: true, full: false) &&
            !Game(@"D:\RiotClientServices.exe", registered: true) &&
            !Game(@"D:\WeGame.exe", registered: true), "game launcher suppressed the desktop");
        Check(Game(@"D:\League\Game\League of Legends.exe", "RiotWindowClass", registered: true) &&
            Game(name: "RiotWindowClass", full: false) &&
            !Game(name: "RiotWindowClass", full: false, foreground: false), "League match detection");
        Check(Game(registered: true, full: false) && !Game(registered: true, full: false, foreground: false),
            "windowed game must yield when another app takes focus");
        Check(Game(registered: true, foreground: false) && !Game(exclusive: true, foreground: false),
            "secondary monitor must use its own game identity");
        Check(Game(exclusive: true) && !Game(exclusive: true, full: false),
            "exclusive signal leaked to a windowed application");
        Check(Game(name: "UnityWndClass") && Game(name: "UnrealWindow") &&
            Game(@"D:\Steam\SteamApps\common\Demo\demo.exe") && Game(@"C:\XboxGames\Demo\Content\Demo.exe") &&
            Game(@"D:\Demo-Win64-Shipping.exe"), "unregistered fullscreen games");
        var display = new Rectangle(0, 0, 2560, 1440);
        var emulated = DesktopVisibility.Evaluate(display, display, display, Rectangle.Empty, 44,
            display, false, 0x96020000);
        Check(emulated.FullScreen && Game(@"D:\Games\fefw.exe", "SDL_app", full: emulated.FullScreen) &&
            Game(name: "SDL_app", foreground: false) && !Game(name: "SDL_app", full: false),
            "borderless SDL game without Game Bar or exclusive Direct3D");
        Check(Game(@"D:\Apps\Ryujinx.exe", "Avalonia.Window") && Game(@"D:\Apps\Cemu.exe") &&
            !Game(@"D:\Apps\Cemu.exe", full: false) && !Game(@"D:\Apps\fefw-launcher.exe", full: false) &&
            !Game(@"D:\Apps\ffplay.exe", "SDL_app") && !Game(@"D:\Apps\scrcpy.exe", "SDL_app"),
            "emulator menus and SDL utilities must stay separate from gameplay");
        var playingFull = emulated with { Game = true };
        Check(GameDetector.KeepFullscreenGame(playingFull, true, true) &&
            !GameDetector.KeepFullscreenGame(playingFull, true, false) &&
            !GameDetector.KeepFullscreenGame(playingFull, false, true) &&
            !GameDetector.KeepFullscreenGame(emulated, true, true),
            "exclusive game lost through transient focus or retained beyond its window");
        Check(!Game(@"D:\Steam\steam.exe") && !Game(@"D:\SteamApps\common\Editor\tool.exe", full: false) &&
            !Game(@"C:\Video\player.exe") && !Game(@"C:\Browser\chrome.exe", "Chrome_WidgetWin_1") && !Game(),
            "ordinary full-screen apps retain the header");

        var active = new DesktopVisibility(false, false, false, Game: true);
        var trigger = new DockRevealTrigger();
        var dock = new Rectangle(150, 918, 700, 76);
        bool Visible(int time, bool auto, bool hold, bool playing = true) => trigger.Visible(time, auto,
            playing && active.SuppressDock, hold, new Point(500, 999), new Size(1000, 1000), dock, 1);
        Check(!Visible(0, false, true) && !Visible(200, true, true) && !Visible(500, true, false),
            "game allowed Dock to appear on pointer dwell or hold");
        Check(!Visible(550, true, false, false) && Visible(700, true, false, false) &&
            Visible(710, false, false, false), "Dock settings not restored after game");

        using var scene = new Scene();
        var prefs = new DesktopOptions { Desktop = true, MenuBar = true, Animate = false };
        scene.ApplyOptions(prefs);
        scene.SetBackground(new Bitmap(1200, 800, Glass.Argb), 1.25f, true);
        var icon = new Point((int)(scene.State.Center(0) * scene.Scale), (int)(scene.State.DockY * scene.Scale));
        var logo = new Point(42, 15);
        using var image = scene.Snapshot();
        using var graphics = Graphics.FromImage(image);
        Check(scene.Hit(icon) == Command.DockPower && scene.Hit(logo) == Command.About, "initial game test targets");
        scene.Act(Command.Network);
        scene.GameActive = true;
        scene.Paint(graphics, new Rectangle(Point.Empty, image.Size));
        scene.PaintHeaderHits(graphics, scene.HeaderDirty, false);
        Check(!scene.HeaderVisible && scene.Hit(logo) == Command.None && scene.Hit(icon) == Command.None &&
            image.GetPixel(logo.X, logo.Y).A == 0 && image.GetPixel(600, 725).A == 0 &&
            image.GetPixel(scene.PopupSurface.Left + 40, scene.PopupSurface.Top + 40).A == 0,
            "game retained visible pixels or click targets");
        Check(Enumerable.Range(0, image.Width).All(x =>
            scene.Hit(new Point(x, 17)) == Command.None && image.GetPixel(x, 17).A == 0),
            "a header button still intercepts clicks during gameplay");
        scene.Act(Command.Close);
        scene.GameActive = false;
        scene.Paint(graphics, new Rectangle(Point.Empty, image.Size));
        Check(scene.HeaderVisible && scene.Options == prefs && scene.Hit(icon) == Command.DockPower &&
            image.GetPixel(logo.X, logo.Y).A != 0 && image.GetPixel(600, 725).A != 0, "game exit lost desktop");
        CheckHeaderLayers(scene);
        scene.ApplyOptions(prefs with { MenuBar = false });
        scene.GameActive = true;
        scene.GameActive = false;
        Check(!scene.HeaderVisible, "leaving game re-enabled a disabled header");
    }

    [DllImport("user32")] private static extern uint GetWindowLongW(nint window, int index);
    [DllImport("user32")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowExW(nint parent, nint after, string? type, string caption);

    private static void CheckHeaderLayers(Scene scene)
    {
        // Only our own off-screen layered windows. Never send Win+D in --test.
        var host = new NativeWindow();
        var size = scene.Wall.Size;
        var origin = new Point(SystemInformation.VirtualScreen.Left - size.Width - 64, 0);
        host.CreateHandle(new CreateParams
        {
            Style = unchecked((int)0x80000000), ExStyle = 0x80800A8, // topmost, layered, no input
            X = origin.X, Y = origin.Y, Width = size.Width, Height = size.Height
        });
        try
        {
            using var surface = new DesktopSurface(size);
            static bool Topmost(nint window) => (GetWindowLongW(window, -20) & 8) != 0;
            nint Header()
            {
                nint window = 0;
                while ((window = FindWindowExW(0, window, null, "Cove Header")) != 0)
                    if (GetWindow(window, 4) == host.Handle) return window; // GW_OWNER
                return 0;
            }
            void Switch(bool game)
            {
                scene.GameActive = game;
                PreviewWindow.PresentDesktopTransition(host.Handle, game, () =>
                    surface.Present(host.Handle, scene, new Rectangle(Point.Empty, size), origin, false));
                Check(Topmost(host.Handle) == !game, "desktop host in wrong Z-order band");
                Check(game ? Header() == 0 : Topmost(Header()), "header left behind the desktop after game exit");
            }
            Switch(false);
            Switch(true);
            Switch(false);
        }
        finally { host.DestroyHandle(); }
    }

    internal static void Run()
    {
        CheckVisibility();
        CheckGames();
        CheckDockGeometry();
        CheckEdges();
        CheckAppBarRouting();
        CheckMaintenance();
        int elapsed = 0;
        Check(LoginReadiness.WaitForShell(() => elapsed >= 2000, ms => elapsed += ms) && elapsed == 2000,
            "login before Explorer is ready");
        elapsed = 0;
        Check(!LoginReadiness.WaitForShell(() => false, ms => elapsed += ms) && elapsed == 15000,
            "missing Explorer must not block login indefinitely");
        Check(!new DesktopOptions().DockAutoHide, "Dock should stay visible by default");
        var data = new DesktopOptions { Desktop = true, Animate = false, SizeMode = 2, DockAutoHide = true };
        string file = Path.Combine(Path.GetTempPath(), "Cove-check-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Check(data.Write(file) && DesktopOptions.Read(file) == data, "options round trip");
            File.WriteAllText(file, """{"SmartHide":true,"Animate":false,"SizeMode":2,"Material":1,"MenuBar":false}""");
            var migrated = DesktopOptions.Read(file);
            Check(migrated.Extra?["SmartHide"].GetBoolean() == true &&
                (migrated with { Extra = null }) == (data with { DockAutoHide = false, Material = Finish.Frost, MenuBar = false }),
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

    private static void CheckMaintenance()
    {
        var initial = new DesktopOptions { Desktop = true, HideTaskbar = true, Zoom = false };
        var fallback = DesktopSession.FallbackOptions(initial, true);
        Check(!fallback.Desktop && DesktopSession.FallbackOptions(fallback, true) == fallback &&
            DesktopSession.FallbackOptions(initial, false) == initial, "duplicate or stale desktop failure");
        Check(SessionControl.SameExecutable(@"C:\Test\Cove.exe", @"C:\test\Cove.exe") &&
            !SessionControl.SameExecutable(@"D:\Portable\Cove.exe", @"C:\Test\Cove.exe"), "installer process scope");

        string folder = Path.Combine(Path.GetTempPath(), "Cove-Desktop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string config = Path.Combine(folder, "settings.json");
        try
        {
            Check(initial.Write(config), "temporary desktop options");
            var result = SessionControl.RestoreTaskbar(() => false, config);
            Check(result == SessionControl.Result.RestoreFailed &&
                DesktopOptions.Read(config) == (initial with { HideTaskbar = false }), "restore failure or retained preference");
            Check(SessionControl.RestoreTaskbar(() => true, config) == SessionControl.Result.Success, "repeated restore");
            File.WriteAllText(config, """{"HideTaskbar":true,"Zoom":false,"Future":{"gestures":["a",2]}}""");
            Check(SessionControl.RestoreTaskbar(() => true, config) == SessionControl.Result.Success,
                "could not restore a newer settings file");
            var preserved = DesktopOptions.Read(config);
            Check(!preserved.HideTaskbar && !preserved.Zoom && preserved.Extra?["Future"].GetProperty("gestures")[1].GetInt32() == 2,
                "taskbar restore discarded unknown options");
            Check(!(preserved with { WallpaperPath = new string('a', DesktopOptions.SizeLimit) }).Write(config) &&
                !DesktopOptions.Read(config).Zoom, "oversized write replaced valid settings");
            Check(initial.Write(config), "reset options");
            using (File.Open(config, FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(SessionControl.RestoreTaskbar(() => true, config) == SessionControl.Result.SaveFailed,
                    "locked settings reported success");
            File.WriteAllText(config, "{");
            Check(SessionControl.RestoreTaskbar(() => false, config) == SessionControl.Result.RestoreAndSaveFailed &&
                File.ReadAllText(config) == "{", "damaged settings were replaced");
            TaskbarLease.CheckRecovery(folder);
        }
        finally
        {
            File.Delete(config);
            File.Delete(config + ".tmp");
            Directory.Delete(folder);
        }
        Task.Run(CheckAcknowledgement).GetAwaiter().GetResult();
    }

    private static async Task CheckAcknowledgement()
    {
        string name = "Cove.SelfTest." + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource();
        int calls = 0;
        var listener = SessionControl.Listen(name, () => ++calls == 1 ?
            SessionControl.Result.RestoreFailed : SessionControl.Result.Success, () => throw new InvalidOperationException(), stop.Token);
        try
        {
            Check(await SessionControl.Request(name, false, 2000) == SessionControl.Result.RestoreFailed &&
                await SessionControl.Request(name, false, 2000) == SessionControl.Result.Success && calls == 2,
                "recovery request did not return its own result");
            Check(await SessionControl.Request(name + ".unready", false, 60) == SessionControl.Result.Unavailable,
                "missing endpoint reported success");
        }
        finally { stop.Cancel(); await listener; }
    }

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string? className, string title);

    private static void CheckAppBarRouting()
    {
        // Exercise real Z-order with private hidden windows. Never register an
        // AppBar or interfere with the user's notification area in --test.
        string title = "Cove.Route." + Guid.NewGuid().ToString("N");
        using var shell = new Form { Text = title, ShowInTaskbar = false };
        using var proxy = new Form { Text = title, ShowInTaskbar = false, TopMost = true };
        nint other = shell.Handle, first = proxy.Handle;
        nint Resolve() => FindWindowW(null, title);
        Check(Resolve() == first, "tray route fixture");
        using (var route = TrayBridge.RouteAppBars(Resolve))
        {
            Check(route.Ready && Resolve() == other, "AppBar query returned to own proxy");
            using (TrayBridge.RouteAppBars(Resolve)) Check(Resolve() == other, "nested AppBar route");
            Check(Resolve() == other, "nested route restored proxy early");
        }
        Check(Resolve() == first && !proxy.Visible && !shell.Visible, "icon route not restored");
        using (var blocked = TrayBridge.RouteAppBars(() => first))
            Check(!blocked.Ready, "accepted an unchanged AppBar recipient");
        Check(Resolve() == first, "failed route lost the proxy");
    }

    private static void CheckEdges()
    {
        var primary = new DesktopSession.DisplayTarget(new Rectangle(0, 0, 3040, 1904), 1);
        var virtualScreen = primary with { Monitor = 2 };
        Check(primary != virtualScreen && virtualScreen != (virtualScreen with { Bounds = new(-3040, 12, 3040, 1904) }),
            "display replacement or movement reused old AppBars");
        var work = new Rectangle(-1920, 44, 1920, 900);
        var upper = new Rectangle(-1920, 0, 1920, 44);
        var lower = new Rectangle(-1920, 944, 1920, 96);
        Check(DesktopSession.IncludeEdges(work, upper, lower) == new Rectangle(-1920, 0, 1920, 1040),
            "lost native taskbar clearance");
        Check(DesktopSession.IncludeEdges(work, upper, default).Bottom == work.Bottom, "auto-hide occupied space");
        Check(DesktopSession.IncludeEdges(work, default, lower).Top == work.Top, "unrequested top margin");
        var monitor = new Rectangle(-1920, 0, 1920, 1080);
        Check(DesktopSession.SharedBottom(monitor, work, lower, 40) == 40, "hidden bar left a double gap");
        Check(DesktopSession.SharedBottom(monitor, work, lower with { Y = 984 }, 40) == 40,
            "AppBar at screen edge while Explorer still reserves space");
        Check(DesktopSession.SharedBottom(monitor, work, lower, 0) == 0 &&
            DesktopSession.SharedBottom(monitor, work, lower, 32) == 0 &&
            DesktopSession.SharedBottom(monitor, monitor, default, 40) == 0, "overlapping another appbar");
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
