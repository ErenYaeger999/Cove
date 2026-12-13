namespace Cove;

internal static class PowerMenu
{
    private readonly record struct Entry(PowerAction Action, string Text, string Glyph)
    {
        internal string Label(bool enabled) => enabled ? Text : Text + "（系统未启用或不支持）";
    }

    private static readonly Entry[] entries =
    [
        new(PowerAction.Lock, "锁屏", "\uE72E"),
        new(PowerAction.SignOut, "注销…", "\uF3B1"),
        new(PowerAction.Sleep, "睡眠", "\uE708"),
        new(PowerAction.Hibernate, "休眠", "\uE7F8"),
        new(PowerAction.Restart, "重新启动…", "\uE72C"),
        new(PowerAction.ShutDown, "关机…", "\uE7E8")
    ];

    internal static DockContextMenu Build(float scale, Action<Command>? open, Action<PowerAction> request,
        Func<PowerAction, bool> available)
    {
        var menu = new DockContextMenu(scale);
        if (open != null)
        {
            menu.AddAction("桌面设置", "\uE713", () => open(Command.Settings));
            menu.AddAction("关于 Cove", "\uE946", () => open(Command.About));
            menu.Divider();
        }
        foreach (var entry in entries)
        {
            if (entry.Action == PowerAction.Sleep) menu.Divider();
            bool enabled = available(entry.Action);
            menu.AddAction(entry.Label(enabled), entry.Glyph, () => request(entry.Action)).Enabled = enabled;
        }
        return menu;
    }

    internal static void AddSubmenu(ToolStripItemCollection items, Action<PowerAction> request)
    {
        var power = new ToolStripMenuItem("电源与锁屏");
        items.Add(power);
        foreach (var entry in entries)
        {
            if (entry.Action == PowerAction.Sleep) power.DropDownItems.Add(new ToolStripSeparator());
            var row = power.DropDownItems.Add(entry.Text, null, (_, _) => request(entry.Action));
            // The tray menu lives for the entire session. Recheck after power policy changes.
            power.DropDownOpening += (_, _) =>
            {
                bool enabled = PowerActions.Available(entry.Action);
                row.Text = entry.Label(enabled);
                row.Enabled = enabled;
            };
        }
    }
}

internal sealed partial class PreviewWindow
{
    private void ShowDockPower(bool keyboard = false)
    {
        if (session == null || inDialog || dockMenu != null || GameActive) return;
        if (scene.HasPanel && scene.State.Reveal.Target == 1) Run(Command.Close);
        var tile = scene.State.Tile(0);
        var anchor = PointToScreen(new Point((int)Math.Round((tile.X + tile.Width / 2) * scene.Scale),
            (int)Math.Floor(Math.Min(scene.State.Dock.Top, tile.Top) * scene.Scale)));
        var menu = PowerMenu.Build(scene.Scale, null, session.RequestPower, PowerActions.Available);
        scene.State.Leave();
        Invalidate(scene.DockDirty);
        ShowMenu(menu, PointToClient(menu.Origin(Screen.FromPoint(anchor).WorkingArea, anchor)));
        if (keyboard) menu.Items.Cast<ToolStripItem>().FirstOrDefault(item => item.CanSelect)?.Select();
    }

    private void ShowCoveMenu()
    {
        if (session == null || inDialog || dockMenu != null) return;
        if (scene.HasPanel && scene.State.Reveal.Target == 1) Run(Command.Close);
        var menu = PowerMenu.Build(scene.Scale, Run, session.RequestPower, PowerActions.Available);
        var anchor = PointToScreen(new Point((int)Math.Round(12 * scene.Scale), scene.HeaderDirty.Bottom));
        var origin = menu.Origin(Screen.FromPoint(anchor).WorkingArea, anchor, context: true);
        ShowMenu(menu, PointToClient(origin));
    }
}
