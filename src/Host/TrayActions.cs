namespace Cove;

internal sealed partial class PreviewWindow
{
    private string? trayPressed;
    private Point trayOrigin;
    private bool trayDragging;
    private string? lastTrayClick;
    private int trayMenuRequest;
    private const int TrayMenuDelay = 650;
    internal sealed record NativeTrayMenu(int Request, string Id, Point Anchor, long Started)
    {
        internal bool KeepsPanelOpen(int current, long now, bool visible, bool expectedOwner) =>
            Request == current && (visible || (expectedOwner && now - Started <= TrayMenuDelay));
    }
    private NativeTrayMenu? nativeTrayMenu;
    private bool trayWithoutFocus, trayButtonHeld;

    // A third-party menu often activates its hidden owner *before* the menu
    // exists. Limit the exception to the request made from this open panel.
    private bool GivingFocusToTrayMenu(nint destination)
    {
        if (nativeTrayMenu is not { } menu || menu.Request != trayMenuRequest ||
            scene.State.Panel != Pane.Tray || scene.State.Reveal.Target == 0 ||
            session?.SystemTray is not { } tray) return false;
        var foreground = destination != 0 ? destination : RunningApps.ForegroundRoot;
        bool expected = foreground == 0 || foreground == Handle || tray.OwnsWindow(menu.Id, foreground);
        return menu.KeepsPanelOpen(trayMenuRequest, Environment.TickCount64, tray.HasMenu(menu.Id, menu.Anchor), expected);
    }

    // A native menu can return focus to its own process. In that case we
    // won't get another Deactivate when the user clicks outside the panel.
    private void CheckTrayDismissal(Point client)
    {
        if (!trayWithoutFocus) return;
        if (scene.State.Panel != Pane.Tray || scene.State.Reveal.Target == 0 || ActiveForm == this ||
            nativeTrayMenu is not { } menu || session?.SystemTray is not { } tray)
        {
            trayWithoutFocus = false;
            return;
        }
        bool down = GetAsyncKeyState((int)Keys.LButton) < 0 || GetAsyncKeyState((int)Keys.RButton) < 0 ||
            GetAsyncKeyState((int)Keys.MButton) < 0;
        if (down == trayButtonHeld) return;
        trayButtonHeld = down;
        if (!down || scene.PopupSurface.Contains(client) || scene.HeaderDirty.Contains(client) ||
            tray.HasMenu(menu.Id, menu.Anchor)) return;
        trayWithoutFocus = false;
        session?.DismissingPanel();
        Run(Command.Close);
    }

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
            {
                if (e.Button != MouseButtons.Right)
                    TrayAction(item, IsPinGesture(command, e.Button, ModifierKeys.HasFlag(Keys.Alt)), e.Button, twice);
                else if (!twice)
                {
                    lastTrayClick = null;
                    var point = PointToScreen(e.Location);
                    if (ModifierKeys.HasFlag(Keys.Control)) ShowTrayMenu(tray, item, point);
                    else RequestTrayMenu(tray, item.Id, point, fallback: true);
                }
            }
            return true;
        }
        if (e.Button != MouseButtons.Right || (command != Command.Tray && !scene.TrayBackgroundAt(e.Location)))
            return false;
        if (!twice) ShowTrayMenu(tray, null, PointToScreen(e.Location));
        return true;
    }

    // Dispatch after WinForms has released mouse capture. A successful PostMessage
    // only acknowledges delivery to the queue. Never steal focus back from an app.
    private void RequestTrayMenu(SystemTray tray, string id, Point screen, bool fallback)
    {
        int request = ++trayMenuRequest;
        bool Current() => request == trayMenuRequest && !stopping && !IsDisposed && !Suspended &&
            session?.SystemTray == tray && dockMenu == null;
        BeginInvoke(async () =>
        {
            if (!Current()) return;
            if (IsDesktop && scene.State.Panel == Pane.Tray && scene.State.Reveal.Target == 1)
                nativeTrayMenu = new(request, id, screen, Environment.TickCount64);
            bool sent = tray.Click(id, MouseButtons.Right, false, screen);
            if (sent)
            {
                await Task.Delay(TrayMenuDelay);
                if (!Current() || tray.HasMenu(id, screen)) return;
                nativeTrayMenu = null;
                if (!fallback || ActiveForm != this || MouseButtons != MouseButtons.None ||
                    scene.TrayTarget(scene.Hit(PointToClient(screen)))?.Id != id) return;
            }
            else nativeTrayMenu = null;
            if (tray.Items.FirstOrDefault(i => i.Id == id) is not { } item)
            {
                TrayNotice("该图标已退出，正在刷新托盘。");
                tray.Refresh();
            }
            else if (fallback) ShowTrayMenu(tray, item, screen);
            else TrayNotice("应用暂时无法打开菜单。");
        });
    }

    private void ShowTrayMenu(SystemTray tray, TrayItem? item, Point screen, bool keyboard = false)
    {
        if (inDialog || dockMenu != null || session?.SystemTray != tray) return;
        trayMenuRequest++;
        var menu = new DockContextMenu(scene.Scale);
        bool Valid() => !stopping && session?.SystemTray == tray;
        if (item != null)
        {
            menu.Heading(item.Label ?? "后台应用");
            menu.AddAction("应用原生菜单", "", () =>
            {
                if (Valid()) RequestTrayMenu(tray, item.Id, screen, fallback: false);
            }, (Bitmap)item.Icon.Clone());
            menu.AddAction("单击图标", "\uE7C9", () =>
            {
                if (Valid()) TrayAction(item, false, MouseButtons.Left, false);
            });
            menu.Divider();
            menu.AddAction(item.Pinned ? "从顶栏取消固定" : "固定到顶栏", item.Pinned ? "\uE77A" : "\uE718", () =>
            {
                if (Valid() && tray.Items.Any(i => i.Id == item.Id && i.Pinned == item.Pinned))
                    TrayNotice(tray.Pin(item.Id));
            });
        }
        else
        {
            menu.Heading("后台应用");
            bool expanded = scene.State.Panel == Pane.Tray && scene.State.Reveal.Target == 1;
            menu.AddAction(expanded ? "收起后台应用" : "显示后台应用", expanded ? "\uE70E" : "\uE70D", () =>
            {
                if (Valid()) Run(Command.Tray);
            });
            if (tray.Items.Any(i => i.Pinned))
                menu.AddAction("取消全部固定", "\uE77A", () => { if (Valid()) TrayNotice(tray.Pin(null)); });
        }
        menu.Divider();
        menu.AddAction("刷新托盘图标", "\uE72C", () =>
        {
            if (!Valid()) return;
            if (!tray.RequestIcons()) TrayNotice("请稍后再刷新。");
            if (scene.State.Panel != Pane.Tray || scene.State.Reveal.Target == 0) OpenFromTray(Command.Tray);
        });
        ShowMenu(menu, PointToClient(menu.Origin(Screen.FromPoint(screen).WorkingArea, screen, context: true)));
        if (keyboard) menu.Items.Cast<ToolStripItem>().FirstOrDefault(row => row.CanSelect)?.Select();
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
