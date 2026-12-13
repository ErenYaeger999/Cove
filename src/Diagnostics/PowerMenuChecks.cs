namespace Cove;

internal static class PowerMenuChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Cove power menu: " + reason);
    }

    internal static void Run()
    {
        // Only in-memory callbacks. No system power API or real session is used here.
        var panels = new List<Command>();
        var requests = new List<PowerAction>();
        PowerAction[] actions = [PowerAction.Lock, PowerAction.SignOut, PowerAction.Sleep,
            PowerAction.Hibernate, PowerAction.Restart, PowerAction.ShutDown];
        string[] labels = ["锁屏", "注销…", "睡眠", "休眠", "重新启动…", "关机…"];
        using var menu = PowerMenu.Build(1.25f, panels.Add, requests.Add, _ => true);
        using var scene = new Scene();
        scene.SetBackground(new Bitmap(1600, 900, Glass.Argb), 1.25f, true);
        foreach (int x in new[] { 25, 62, 95 })
            Check(scene.Hit(new Point((int)(x * scene.Scale), (int)(17 * scene.Scale))) == Command.About,
                "Cove menu hit area lost its logo, label or chevron");
        var work = new Rectangle(-2560, 56, 2560, 1300);
        var anchor = new Point(work.Left + 15, work.Top);
        var origin = menu.Origin(work, anchor, context: true);
        Check(origin.Y >= work.Top && work.Contains(new Rectangle(origin, menu.Size)), "menu outside work area");
        var rows = menu.Items.OfType<ToolStripMenuItem>().ToArray();
        Check(rows.Skip(2).Select(r => r.Text).SequenceEqual(labels), "missing or mislabeled power command");
        foreach (var row in rows) row.PerformClick();
        Check(panels.SequenceEqual([Command.Settings, Command.About]) && requests.SequenceEqual(actions),
            "wrong settings, about or power action");

        requests.Clear();
        scene.SetApps([], new());
        var icon = new Point((int)(scene.State.Center(0) * scene.Scale), (int)(scene.State.DockY * scene.Scale));
        Check(scene.Hit(icon) == Command.DockPower && scene.IconCommand(0) == Command.DockPower,
            "first Dock slot lost its power command");
        using var dock = PowerMenu.Build(1.25f, null, requests.Add, _ => true);
        var dockAnchor = new Point(-2460, work.Bottom + 6);
        var dockOrigin = dock.Origin(work, dockAnchor);
        Check(dockOrigin.Y + dock.Height < dockAnchor.Y && work.Contains(new Rectangle(dockOrigin, dock.Size)),
            "Dock power menu failed to stay above its icon");
        var dockRows = dock.Items.OfType<ToolStripMenuItem>().ToArray();
        Check(dockRows.Select(r => r.Text).SequenceEqual(labels), "unexpected commands in Dock power menu");
        foreach (var row in dockRows) row.PerformClick();
        Check(requests.SequenceEqual(actions), "Dock power action misrouted");

        requests.Clear();
        using var limited = PowerMenu.Build(1f, panels.Add, requests.Add,
            action => action is not (PowerAction.Sleep or PowerAction.Hibernate));
        var disabled = limited.Items.OfType<ToolStripMenuItem>().Where(row => !row.Enabled).ToArray();
        Check(disabled.Length == 2 && disabled[0].Text?.StartsWith("睡眠（") == true &&
            disabled[1].Text?.StartsWith("休眠（") == true, "unavailable power states not explained");
        foreach (var row in disabled) row.PerformClick();
        Check(requests.Count == 0, "disabled action still invoked");

        using var fallback = new ContextMenuStrip();
        PowerMenu.AddSubmenu(fallback.Items, requests.Add);
        var submenu = fallback.Items.OfType<ToolStripMenuItem>().Single();
        var alternatives = submenu.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
        Check(alternatives.Select(row => row.Text).SequenceEqual(labels), "Dock/tray entries diverged");
        foreach (var row in alternatives) row.PerformClick();
        Check(requests.SequenceEqual(actions), "Dock/tray action misrouted");
    }
}
