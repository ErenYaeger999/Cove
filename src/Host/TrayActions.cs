namespace Cove;

internal sealed partial class PreviewWindow
{
    private string? trayPressed;
    private Point trayOrigin;
    private bool trayDragging;
    private string? lastTrayClick;

    internal void ReceiveTray(IReadOnlyList<TrayItem> items, bool header)
    {
        if (stopping || IsDisposed) return;
        bool showing = scene.State.Panel == Pane.Tray;
        var before = showing ? scene.PanelDirty : Rectangle.Empty;
        scene.SetTray(items);
        if (!Ready || Suspended) return;
        if (header)
        {
            var p = PointToClient(Cursor.Position);
            if (scene.HeaderDirty.Contains(p)) HighlightHeader(scene.Hit(p), true);
            Invalidate(scene.HeaderDirty);
        }
        if (showing)
        {
            scene.HoverTray(PointToClient(Cursor.Position));
            Invalidate(Rectangle.Union(before, scene.PanelDirty));
        }
    }

    private void HoverTray(MouseEventArgs e)
    {
        if (trayPressed != null && Scene.IsTrayIcon(pressedCommand) && e.Button == MouseButtons.Left && !trayDragging)
        {
            var size = SystemInformation.DragSize;
            if (Math.Abs(e.X - trayOrigin.X) * 2 >= size.Width || Math.Abs(e.Y - trayOrigin.Y) * 2 >= size.Height)
                trayDragging = true;
        }
        if (scene.HoverTray(e.Location)) Invalidate(scene.PanelDirty);
    }

    private void TrayNotice(string? message)
    {
        if (message == null) return;
        var p = PointToClient(Cursor.Position);
        hint.Show(message, this, new Point(Math.Clamp(p.X - 120, 0, Math.Max(0, ClientSize.Width - 320)),
            Math.Clamp(p.Y + 20, 0, Math.Max(0, ClientSize.Height - 46))), 2600);
    }

    internal static bool IsPinGesture(Command target, MouseButtons button, bool alt) =>
        button == MouseButtons.Left && (Scene.IsTrayPin(target) || alt);

    private void TrayAction(TrayItem item, bool pin, MouseButtons button, bool twice)
    {
        if (session?.SystemTray is not { } tray) return;
        if (pin)
        {
            if (!twice) TrayNotice(tray.Pin(item.Id));
            return;
        }
        if (button is not (MouseButtons.Left or MouseButtons.Right or MouseButtons.Middle)) return;
        if (twice && (lastTrayClick != item.Id || button != MouseButtons.Left)) return;
        lastTrayClick = button == MouseButtons.Left ? item.Id : null;
        if (button == MouseButtons.Right && scene.State.Panel == Pane.Tray) Run(Command.Close);
        if (!tray.Click(item.Id, button, twice, Cursor.Position))
        {
            TrayNotice("应用已退出或未响应，正在刷新托盘图标。");
            tray.Refresh();
        }
    }

    private bool HandleTrayClick(MouseEventArgs e, bool twice = false)
    {
        if (session?.SystemTray is not { } tray || !Ready || Suspended) return false;
        var command = scene.Hit(e.Location);
        if (twice && !SameTarget(pressedButton, e.Button, pressedPane, ClickPane(e.Location), pressedCommand, command))
            return true;
        var item = scene.TrayTarget(command);
        if (trayPressed != null || item != null)
        {
            // A withdrawal or registration between mouse down and up must
            // never redirect an action to the app that took its place.
            if (!trayDragging && item != null && trayPressed == item.Id)
                TrayAction(item, IsPinGesture(command, e.Button, ModifierKeys.HasFlag(Keys.Alt)), e.Button, twice);
            return true;
        }
        if (command != Command.Tray || e.Button != MouseButtons.Right) return false;
        var menu = new ContextMenuStrip();
        menu.Items.Add("后台应用", null, (_, _) => OpenFromTray(Command.Tray));
        menu.Items.Add("刷新托盘图标", null, (_, _) =>
        {
            if (!tray.RequestIcons()) TrayNotice("请稍后再刷新。");
            OpenFromTray(Command.Tray);
        });
        menu.Items.Add("取消全部固定", null, (_, _) => TrayNotice(tray.Pin(null)));
        ShowMenu(menu, e.Location);
        return true;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (!HandleTrayClick(e, true)) base.OnMouseDoubleClick(e);
    }

    private void TrayUp(MouseEventArgs e)
    {
        if (trayDragging && trayPressed != null && e.Button == MouseButtons.Left && Ready && !Suspended &&
            scene.TrayTarget(scene.Hit(e.Location)) is { } target)
            TrayNotice(session?.SystemTray?.Move(trayPressed, target.Id));
        trayDragging = false;
        trayPressed = null;
    }
}
