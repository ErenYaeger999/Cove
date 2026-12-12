namespace Cove;

// Exercise the actual hit map and pixels without registering a tray icon or touching Explorer.
internal static class TrayChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Tray: " + message);
    }

    internal static void Run()
    {
        var menu = new PreviewWindow.NativeTrayMenu(2, "owner", new(55, 120), 1000);
        Check(menu.KeepsPanelOpen(2, 1040, false, true), "tray closed before native menu appeared");
        Check(menu.KeepsPanelOpen(2, 3000, true, false), "visible native popup dismissed the tray");
        Check(!menu.KeepsPanelOpen(2, 1040, false, false) && !menu.KeepsPanelOpen(2, 3000, false, true) &&
            !menu.KeepsPanelOpen(3, 1040, true, true), "stale or unrelated focus change kept the tray open");
        var negative = new Point(-132, 61);
        var legacy = SystemTray.Pack(3, 0x10001, 0x205, negative);
        var modern = SystemTray.Pack(4, 0x4123, 0x7b, negative);
        Check(legacy == (0x10001, 0x205) &&
            (short)modern.W == negative.X && modern.W >> 16 == negative.Y &&
            modern.L == 0x4123007b, "callback format or negative monitor coordinate");
        using var icon = new Bitmap(24, 24, Glass.Argb);
        Check(SystemTray.Inspect(icon) == TrayTone.Empty, "blank tray frame");
        using (var g = Graphics.FromImage(icon)) g.Clear(Color.White);
        Check(SystemTray.Inspect(icon) == TrayTone.Pale, "low-contrast icon");
        using (var g = Graphics.FromImage(icon)) g.Clear(Color.Crimson);
        var items = Enumerable.Range(0, 23).Select(i =>
            new TrayItem($"id{i}", $"key{i}", $"应用 {i}\r\n状态", icon, i is 1 or 5 or 17)).ToArray();
        using var scene = new Scene();
        var options = new DesktopOptions { Desktop = true, HideTaskbar = true, Animate = false };
        scene.ApplyOptions(options);
        scene.SetTray(items);
        scene.SetBackground(new Bitmap(1010, 760, Glass.Argb), 1.25f, true); // Narrowest 808 DIP layout
        scene.SetBackdrop(true);
        scene.SetHeaderTrack(new TrackInfo(new string('曲', 100), "", true, true, true, true));

        int Px(float dip) => (int)MathF.Round(dip * scene.Scale);
        Point At(float x, float y) => new(scene.PopupSurface.Left + Px(x), scene.PopupSurface.Top + Px(y));
        Command Hit(float x, float y) => scene.Hit(At(x, y));
        Command[] Header() => Enumerable.Range(0, scene.Wall.Width)
            .Select(x => scene.Hit(new(x, Px(17)))).Distinct().ToArray();
        Command[] expected = [Command.About, Command.Media, Quick.Previous, Quick.Play, Quick.Next,
            Command.TrayIcon + 1, Command.TrayIcon + 5, Command.TrayIcon + 17, Command.Tray,
            Command.Input, Command.Power, Command.Volume, Command.Network, Command.Clock];
        Check(Header().Where(c => c != Command.None).SequenceEqual(expected), "pinned icons displaced header controls");
        Check(scene.StatusText(Command.TrayIcon + 17) == items[17].Tooltip, "pinned tooltip lost");
        scene.RevealDock(false, 1);
        using (var mask = new Bitmap(scene.HeaderDirty.Width, scene.HeaderDirty.Height, Glass.Argb))
        {
            using (var g = Graphics.FromImage(mask)) scene.PaintHeaderHits(g, scene.HeaderDirty, false);
            Check(Enumerable.Range(0, mask.Width).All(x => scene.Hit(new(x, Px(17))) == Command.None ||
                mask.GetPixel(x, Px(17)).A > 0), "header control missed a click with Dock hidden");
        }
        scene.RevealDock(true, 1);

        scene.Act(Command.Tray);
        Check(scene.State.Panel == Pane.Tray && scene.PopupSurface.Bottom < scene.DockSurface.Top, "tray overlaps Dock");
        foreach (var point in new[] { At(64, 34), At(239, 35), At(101, 84), At(181, 362) })
            Check(!scene.DockMenuAt(point) && scene.TrayBackgroundAt(point), "tray background menu missing or leaked");
        Check(!scene.TrayBackgroundAt(At(61, 84)) && !scene.TrayBackgroundAt(At(88, 73)) &&
            !scene.TrayBackgroundAt(At(283, 35)) && !scene.TrayBackgroundAt(At(326, 36)),
            "tray background menu stole an application or button");
        Check(scene.Hit(scene.TrayAnchor(Command.TrayPin + 3)) == Command.TrayIcon + 3,
            "context key menu anchor missed the focused tray icon");
        Check(scene.DockMenuAt(new(Px(scene.State.Center(scene.State.SettingsIndex)), Px(scene.State.DockY))),
            "Dock settings lost the desktop menu");
        var pin = Hit(88, 73);
        Check(PreviewWindow.IsPinGesture(pin, MouseButtons.Left, false) &&
            PreviewWindow.IsPinGesture(Hit(61, 84), MouseButtons.Left, true) &&
            !PreviewWindow.IsPinGesture(pin, MouseButtons.Right, false) &&
            !PreviewWindow.IsPinGesture(pin, MouseButtons.Middle, false) &&
            !PreviewWindow.IsPinGesture(pin, MouseButtons.Right, true), "pin intercepted the application's click");
        for (int i = 0; i < 16; i++)
        {
            int x = i % 4 * 80, y = i / 4 * 70;
            Check(Hit(x + 61, y + 84) == Command.TrayIcon + i && Hit(x + 88, y + 73) == Command.TrayPin + i,
                $"icon and pin do not have separate targets at {i}");
        }
        Check(scene.HoverTray(At(61, 84)) && !scene.HoverTray(At(61, 85)) && scene.HoverTray(null),
            "hover should only redraw on target transitions");
        using (var frame = scene.Snapshot())
        {
            var center = At(61, 84);
            Check(frame.GetPixel(center.X, center.Y).ToArgb() == Color.Crimson.ToArgb(), "missing icon pixels");
        }

        Check(Hit(283, 35) == Command.TrayNext && Hit(195, 35) == Command.None, "first page navigation");
        scene.Act(Hit(283, 35));
        Check(Hit(195, 35) == Command.TrayPrevious && Hit(283, 35) == Command.None &&
            scene.TrayTarget(Hit(61, 84)) == items[16] && Hit(301, 154) == Command.None, "last page targets");
        scene.SetTray(items[..3]);
        Check(Hit(61, 84) == Command.TrayIcon && Hit(195, 35) == Command.None &&
            Hit(181, 152) == Command.None && !scene.PopupSurface.Contains(At(181, 187)),
            "tray footer should only show status text after the grid shrinks");
        for (int i = 0; i < 8; i++)
        {
            scene.FocusNext(1);
            Check(scene.Focused != Command.TaskbarHide, "tray keyboard focus exposes a taskbar toggle");
        }
        for (int i = 0; i < 8 && scene.Focused != Command.TrayIcon; i++) scene.FocusNext(1);
        Check(scene.Focused == Command.TrayIcon, "unreachable by keyboard");
        scene.SetTray([items[2], items[0], items[1]]);
        Check(scene.Focused == Command.TrayIcon + 1, "focus did not follow the original registration");
        scene.SetTray([]);
        Check(scene.Focused == Command.None && scene.TrayTarget(Command.TrayIcon) == null &&
            Hit(61, 84) == Command.None && Hit(88, 73) == Command.None, "stale targets on empty grid");
        scene.Act(Command.Tray);
        Check(!scene.HasPanel && Header().Contains(Command.Tray) && !Header().Any(Scene.IsTrayIcon),
            "empty grid lost its entry or left stale pins");

        scene.ApplyOptions(options with { MenuBar = false, HideTaskbar = false, Animate = true });
        Check(!Header().Contains(Command.Tray), "hidden header accepted a tray click");
        scene.SetTray(items[..1]);
        scene.Act(Command.Tray); // Dock menu entry with the header disabled
        Check(Hit(61, 84) == Command.None, "accepted input before reveal");
        scene.State.Advance(.3f);
        Check(Hit(61, 84) == Command.TrayIcon && Hit(181, 187) != Command.TaskbarHide, "fallback entry or taskbar state");
        scene.Act(Command.Close);
        Check(Hit(61, 84) == Command.None, "closing tray accepted a click");
    }
}
