namespace Cove;

internal static class GestureChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Desktop gestures: " + reason);
    }

    internal static void Run()
    {
        var corner = new HotCorner();
        var left = HotCorner.TopRight(new Rectangle(-2560, 12, 2560, 1440), 120);
        var right = HotCorner.TopRight(new Rectangle(0, 0, 1920, 1080), 96);
        Check(left == new Rectangle(-10, 12, 10, 10) && right == new Rectangle(1912, 0, 8, 8), "bounds and DPI");
        bool Visit(int ms, bool blocked = false) => corner.Sample(new(-1, 12), left, ms, blocked);
        bool Other(int ms) => corner.Sample(new(1919, 0), right, ms, false);
        void Leave(int ms, int x = -90) => Check(!corner.Sample(new(x, 12), default, ms, false), "exit fired");

        Check(!Visit(0) && !Visit(150) && !Visit(299) && Visit(300), "dwell");
        Check(!Visit(600) && !Visit(1500), "repeated while parked");
        Leave(1600, 1);
        Check(!Visit(1700) && !Visit(1850) && !Visit(2000), "repeated at seam");
        Leave(2100);
        Check(!Visit(2200) && !Visit(2350), "fast pass");
        Leave(2400, -11);
        Check(!Visit(2450) && !Visit(2600) && Visit(2750), "exit did not cancel dwell");
        Check(!Other(2800) && !Other(2950) && !Visit(3100) && !Visit(3250) && Visit(3400), "two monitors shared dwell");
        Leave(3500);
        Check(!Visit(3600) && !Visit(3750, true) && !Visit(3900) && !Visit(4050), "release after drag/menu fired");
        corner.Reset();
        Check(!Visit(4200, true) && !Visit(4400) && !Visit(4600), "startup under cursor");
        Leave(4700);
        Check(!Visit(4800) && !Visit(5600) && !Visit(5750) && Visit(5900), "stale dwell across suspension");

        Check(!PreviewWindow.BlocksGesturePanel(Pane.Gestures) && !PreviewWindow.BlocksGesturePanel(Pane.None) &&
            PreviewWindow.BlocksGesturePanel(Pane.Controls) && PreviewWindow.BlocksGesturePanel(Pane.Tray),
            "allow immediate trial from the gestures tab only");
        CheckShortcuts();
        using var view = new Scene();
        var options = new DesktopOptions { Animate = false };
        view.ApplyOptions(options);
        view.SetBackground(new Bitmap(1440, 810, Glass.Argb), 1.25f, true);
        view.Act(Command.Settings);
        var bounds = view.PopupSurface;
        Command Hit(int x, int y) => view.Hit(new Point(bounds.Left + (int)(x * view.Scale),
            bounds.Top + (int)(y * view.Scale)));
        view.Act(Hit(245, 80));
        Check(view.State.Panel == Pane.Gestures && bounds == view.PopupSurface, "gestures tab");
        foreach (int x in new[] { 24, 317 })
        {
            Check(Hit(x, 138) == Command.ClickToShowDesktop && Hit(x, 251) == Command.TaskViewHotCorner,
                "toggle target");
        }
        for (int i = 0; i < 6; i++) view.FocusNext(1);
        Check(view.Focused == Command.ClickToShowDesktop, "keyboard navigation");
        view.ApplyOptions(options with { ClickToShowDesktop = true });
        Check(view.Focused == Command.ClickToShowDesktop && !view.Options.TaskViewHotCorner, "first toggle");
        view.FocusNext(1);
        view.ApplyOptions(options with { TaskViewHotCorner = true });
        Check(view.Focused == Command.TaskViewHotCorner && !view.Options.ClickToShowDesktop, "second toggle");
    }

    private static void CheckShortcuts()
    {
        Check(System.Runtime.InteropServices.Marshal.SizeOf<ShellGestures.KeyInput>() == 40, "Win64 INPUT size");
        foreach (var key in new[] { Keys.D, Keys.Tab })
        for (uint delivered = 0; delivered <= 4; delivered++)
        {
            var batches = new List<ShellGestures.KeyInput[]>();
            bool success = ShellGestures.SendShortcut(key, inputs =>
            {
                batches.Add(inputs);
                return batches.Count == 1 ? delivered : (uint)inputs.Length;
            });
            var chord = batches[0];
            Check(success == (delivered == 4) && chord.Length == 4 && chord.All(i => i.Type == 1) &&
                chord.Select(i => (Keys)i.Key).SequenceEqual([Keys.LWin, key, key, Keys.LWin]) &&
                chord.Select(i => i.Flags).SequenceEqual([0u, 0u, 2u, 2u]), "shortcut order");
            Check(batches.Count == (delivered is 0 or 4 ? 1 : 2), "retry after failed input");
            if (batches.Count == 2)
                Check(batches[1].All(i => i.Flags == 2) && batches[1].Select(i => (Keys)i.Key)
                    .SequenceEqual(delivered == 2 ? [key, Keys.LWin] : [Keys.LWin]), "partial input cleanup");
        }
    }
}
