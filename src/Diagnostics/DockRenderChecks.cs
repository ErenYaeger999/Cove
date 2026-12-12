namespace Cove;

internal sealed partial class Scene
{
    internal static void CheckDockDamage()
    {
        using var view = new Scene();
        view.ApplyOptions(new DesktopOptions { Desktop = true, Animate = false, MenuBar = false });
        view.SetBackdrop(true);
        view.SetBackground(new Bitmap(2560, 1440, Glass.Argb), 1.25f, true);
        var apps = Enumerable.Range(0, 10).Select(i => new DockApp("app" + i, "App " + i, null, [])).ToArray();
        view.SetApps(apps, []);
        if (view.panel != null || view.settingsGlass != null)
            throw new InvalidOperationException("Changing the Dock baked a closed settings panel.");

        view.Act(Command.Desktop);
        var before = view.PopupSurface;
        var crossing = new Point(1468, 1147);
        var initialHit = view.Hit(crossing);
        var settings = view.panel;
        using var partial = view.Snapshot();
        if (!view.Arrangement.Move(apps, apps[0], apps[1], true))
            throw new InvalidOperationException("Cannot create test group.");
        var damage = view.SetApps(apps, []);
        if (view.panel != settings)
            throw new InvalidOperationException("Moving desktop settings unnecessarily rebuilt the panel.");
        if (view.PopupSurface == before || !damage.Panel.Contains(before) || !damage.Panel.Contains(view.PopupSurface))
            throw new InvalidOperationException("Dock grouping left stale settings pixels.");
        if (initialHit != Command.None || view.Hit(crossing) != Command.TaskbarHide || !damage.Panel.Contains(crossing))
            throw new InvalidOperationException("Dock grouping left the taskbar toggle out of sync with the hit map.");
        using (var canvas = Graphics.FromImage(partial))
        {
            view.Paint(canvas, damage.Panel);
            view.Paint(canvas, damage.Dock);
        }
        using var full = view.Snapshot();
        if (!SamePixels(partial, full))
            throw new InvalidOperationException("Partial Dock repaint differs from the full frame.");

        view.Act(Command.Network);
        var controls = view.panel;
        view.Arrangement.Reset();
        var split = view.SetApps(apps, []);
        if (!split.Panel.IsEmpty || controls != view.panel)
            throw new InvalidOperationException("A Dock resize invalidated unrelated quick controls.");
    }
}
