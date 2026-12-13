using System.Drawing.Drawing2D;
using System.IO;

namespace Cove;

internal sealed partial class PreviewWindow
{
    private Point AppMenuAnchor(DockApp app, Point at)
    {
        var state = scene.State;
        float scale = scene.Scale;
        int index = state.IndexAt(at.X / scale, at.Y / scale);
        if (index <= 0 || scene.GetApp(scene.IconCommand(index))?.Key != app.Key)
            return PointToScreen(at); // Overflow panel, outside the Dock.
        var tile = state.Tile(index);
        return PointToScreen(new Point((int)Math.Round((tile.Left + tile.Width / 2) * scale),
            (int)Math.Floor(Math.Min(state.Dock.Top - 6 * state.Density, tile.Top) * scale)));
    }

    private Bitmap MenuIcon(DockApp app)
    {
        int side = (int)Math.Ceiling(32 * scene.Scale);
        var icon = new Bitmap(side, side, Glass.Argb);
        using var g = Graphics.FromImage(icon);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        scene.DrawApp(g, app, new(0, 0, side, side));
        return icon;
    }

    private void ShowAppMenu(DockApp app, Point at, bool keyboard = false)
    {
        if (inDialog || dockMenu != null) return;
        CloseDockPreview();
        var anchor = AppMenuAnchor(app, at);
        var work = Screen.FromPoint(anchor).WorkingArea;
        string? target = DockFiles.CanRelaunch(app) ? app.Pin?.Launch ?? DockPins.WindowTarget(app) : null;
        if (target != null && !keyboard && ModifierKeys.HasFlag(Keys.Shift))
        {
            BeginInvoke(() => ShowShellMenu(target, anchor));
            return;
        }
        var menu = BuildAppMenu(app, target, anchor);
        scene.PreviewKey = app.Key;
        Redraw(scene.DockDirty);
        menu.Closed += (_, _) =>
        {
            if (preview != null) return;
            scene.PreviewKey = null;
            if (!stopping && Ready) Redraw(scene.DockDirty);
        };
        ShowMenu(menu, PointToClient(menu.Origin(work, anchor)));
        if (keyboard) menu.Items.Cast<ToolStripItem>().FirstOrDefault(item => item.CanSelect)?.Select();

        // Keep the bottom commands stationary. Never insert rows under a mouse
        // or keyboard selection, or deliver results to another app's popup.
        if (!DockFiles.Accepts(app) || DockRecent.Identity(app) == null) return;
        feed?.RequestRecent(app, paths =>
        {
            if (paths.Count == 0 || stopping || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                if (stopping || dockMenu != menu || !menu.Visible || menu.Bounds.Contains(Cursor.Position) ||
                    (!keyboard && menu.Items.Cast<ToolStripItem>().Any(item => item.Selected))) return;
                menu.PrependDocuments(paths, path => OpenRecent(app, path));
                menu.Location = menu.Origin(work, anchor);
            });
        });
    }

    private DockContextMenu BuildAppMenu(DockApp app, string? target, Point anchor)
    {
        var menu = new DockContextMenu(scene.Scale);
        if (app.IsGroup)
        {
            menu.Heading("应用组");
            foreach (var member in app.Members)
                menu.AddAction(member.Name, "", () => SelectDockApp(member, false), MenuIcon(member));
        }
        else
        {
            if (app.Running)
            {
                if (app.Windows.Count > 1) menu.Heading("窗口");
                int i = 0;
                foreach (var window in app.Windows.Take(4))
                {
                    i++;
                    string label = app.Windows.Count == 1 ? "切换到窗口" : RunningApps.Caption(window);
                    menu.AddAction(label.Length > 0 ? label : $"窗口 {i}", "\uE737", () => SwitchWindow(window));
                }
                if (app.Windows.Count > 4)
                    menu.AddAction($"查看全部 {app.Windows.Count} 个窗口", "\uE7C4", () => ShowDockPreview(app));
                menu.Divider();
            }
            if (DockFiles.CanRelaunch(app))
                menu.AddAction(app.Name, "", () => StartAnother(app), MenuIcon(app));
            else if (!app.Running) menu.Heading(app.Name);
            if (DockPins.CanToggle(app))
                menu.AddAction(app.Pinned ? "从 Dock 取消固定" : "固定到 Dock",
                    app.Pinned ? "\uE77A" : "\uE718", () => TogglePin(app));
            if (app.CanCloseWindows)
                menu.AddAction(app.Windows.Count > 1 ? "关闭所有窗口" : "关闭窗口", "\uE8BB", () => CloseWindows(app));
            else if (app.Windows.Count is > 1 and <= 4)
                menu.AddAction("逐个管理窗口", "\uE7C4", () => ShowDockPreview(app));
        }
        if (scene.Arrangement.Customized)
        {
            menu.Divider();
            if (scene.Arrangement.Grouped(app))
                menu.AddAction("解散应用组", "\uE8F1", () => { scene.Arrangement.Split(app); SaveArrangement(); });
            menu.AddAction("恢复系统顺序并解散所有组", "\uE7A7", () => { scene.Arrangement.Reset(); SaveArrangement(); });
        }
        if (target != null)
        {
            menu.Divider();
            menu.AddAction("显示更多选项", "\uE712", () => BeginInvoke(() => ShowShellMenu(target, anchor)));
        }
        return menu;
    }

    private void ShowShellMenu(string target, Point anchor)
    {
        if (stopping || Suspended || inDialog || dockMenu != null) return;
        inDialog = true;
        try
        {
            CloseDockPreview();
            if (!DockShellMenu.Show(Handle, target, anchor) && !stopping)
                Notice("Windows 未能打开该应用的菜单或执行所选操作。");
        }
        finally
        {
            inDialog = false;
            feed?.Request(true);
        }
    }

    private void OpenRecent(DockApp app, string path)
    {
        try
        {
            if (CurrentDockTarget(app) is { } current && File.Exists(path) && DockFiles.Start(current, [path]))
            {
                if (scene.HasPanel) Run(Command.Close);
                return;
            }
        }
        catch (Exception e) when (DockFiles.Unavailable(e)) { }
        Notice("文件不可用，或应用无法打开这个文件。");
    }

    private void TogglePin(DockApp app)
    {
        if (CurrentDockTarget(app) is not { } current || !DockPins.Toggle(current))
        { Notice("无法更改这个应用的 Dock 固定状态。"); return; }
        RefreshDockPins();
    }

    private static void RefreshDockPins(bool refreshIcons = false)
    {
        foreach (var host in Application.OpenForms.OfType<PreviewWindow>().ToArray())
            host.feed?.Request(includePins: true, refreshIcons: refreshIcons);
    }

    private void CloseWindows(DockApp app)
    {
        var current = scene.Apps.FirstOrDefault(a => a.Key == app.Key);
        if (!app.CanStillClose(current))
        {
            Notice("窗口归属已变化，请重新选择要关闭的窗口。");
            return;
        }
        int sent = app.Windows.Count(RunningApps.RequestClose);
        if (sent < app.Windows.Count) Notice("部分窗口已关闭或暂时无法关闭。");
        feed?.Request();
    }
}
