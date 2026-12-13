using System.Diagnostics;
using Timer = System.Windows.Forms.Timer;

namespace Cove;

internal sealed partial class PreviewWindow : Form
{
    private readonly Scene scene = new();
    private readonly Timer minute = new();
    private readonly Timer resize = new() { Interval = 160 };
    private readonly WallpaperSession wallpaper = new(Wallpaper.SystemPath);
    private int nav = -1;
    private string? pressedApp;
    private Command pressedCommand;
    private MouseButtons pressedButton;
    private Pane pressedPane;
    private TrackInfo? pressedTrack;
    private readonly FrameDriver driver;
    private bool hoverDirty;
    private bool Ready => scene.Wall != null;
    private bool Suspended => !Visible || WindowState == FormWindowState.Minimized || resize.Enabled;

    public PreviewWindow()
    {
        Text = "Cove   ·   桌面预览";
        StartPosition = FormStartPosition.CenterScreen;
        var work = Screen.PrimaryScreen!.WorkingArea;
        MinimumSize = new Size(720, 510);
        ClientSize = new Size((int)(work.Width * .85), (int)(work.Height * .82));
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
        driver = new FrameDriver(() => Ready && !Suspended && !stopping &&
            (hoverDirty || scene.State.Moving || scene.Sliding || sweep), Frame);
        minute.Tick += (_, _) =>
        {
            minute.Stop();
            if (scene.RefreshDate()) Redraw(ClientRectangle);
            else if (scene.HeaderVisible) Redraw(new Rectangle(0, 0, ClientSize.Width, (int)(scene.Scale * 36)));
            ArmMinute();
        };
        resize.Tick += (_, _) => { resize.Stop(); Reload(); feed?.Request(true); RefreshStatus(); };
    }

    private void ArmMinute()
    {
        minute.Stop();
        statusPoll.Enabled = status != null && !Suspended &&
            (scene.HeaderVisible || (scene.State.Panel == Pane.Controls && scene.State.Reveal.Target == 1));
        if (Suspended) return;
        int interval = scene.HeaderVisible ? 60000 : 86_400_000;
        minute.Interval = interval + 20 - (int)(DateTime.Now.TimeOfDay.TotalMilliseconds % interval);
        minute.Start();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        SyncBackdrop();
        if (probe != null) ClientSize = new Size(1440, 810);
        if (probe is null or "live") scene.SetApps([], new());
        if (scene.Options.WallpaperPath is string path && wallpaper.Select(path, IsDesktop ? display.Size : ClientSize) is { } selected)
            SetWallpaper(selected);
        else Reload();
        if (probe is null or "live") { ConnectShell(); ArmMinute(); }
        driver.Start();
        StartDesktop();
        BeginProbe();
    }

    private void Reload(bool manual = false, string? selection = null)
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        var viewport = IsDesktop ? display.Size : ClientSize;
        var bmp = manual ? wallpaper.Select(selection, viewport) : wallpaper.Reload(viewport);
        if (bmp == null)
        {
            MessageBox.Show(this, "无法读取图片。请选择可用的 JPG、PNG 或 BMP 文件。", "Cove", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        SetWallpaper(bmp);
        if (manual) session?.Change(Command.Open, this);
    }

    private void SetWallpaper(Bitmap bmp)
    {
        if (IsDesktop && bmp.Size != ClientSize)
        {
            var bounds = new Rectangle(Left - display.Left, Top - display.Top, ClientSize.Width, ClientSize.Height);
            if (bmp.Width >= bounds.Width && bmp.Height >= bounds.Height)
            {
                bounds.X = Math.Clamp(bounds.X, 0, bmp.Width - bounds.Width);
                bounds.Y = Math.Clamp(bounds.Y, 0, bmp.Height - bounds.Height);
                var cropped = bmp.Clone(bounds, Glass.Argb);
                bmp.Dispose();
                bmp = cropped;
            }
            else
            {
                bmp.Dispose();
                bmp = wallpaper.Reload(ClientSize);
            }
        }
        scene.RefreshDate();
        scene.SetBackground(bmp, probe == null ? DeviceDpi / 96f : 1.25f, wallpaper.FollowsSystem, wallpaper.Fallback);
        if (IsDesktop)
            foreach (var other in Application.OpenForms.OfType<PreviewWindow>())
                if (other != this && other.IsDesktop && !other.stopping && scene.ShareWallpaper(other.scene)) break;
        ArmMinute();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (scene == null || !Ready) return;
        resize.Stop();
        minute.Stop();
        statusPoll.Stop();
        if (WindowState != FormWindowState.Minimized) resize.Start();
    }

    protected override void WndProc(ref Message m)
    {
        if (DockShellMenu.TryHandle(ref m)) return;
        DockMessage(ref m);
        if (DesktopMessage(ref m)) return;
        base.WndProc(ref m);
        // SPI_SETDESKWALLPAPER. Coalesce notifications, no directory watcher.
        if (m.Msg == 0x001A && m.WParam == 0x0014 && wallpaper.FollowsSystem && Ready && !IsDisposed && !Suspended)
        {
            resize.Stop();
            resize.Start();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (probe != null) return;
        if (IsDesktop) return;
        if (!Ready) { e.Graphics.Clear(Color.FromArgb(48, 69, 92)); return; }
        if (resize.Enabled)
        {
            e.Graphics.ScaleTransform((float)ClientSize.Width / scene.Wall.Width, (float)ClientSize.Height / scene.Wall.Height);
            scene.Paint(e.Graphics, new Rectangle(Point.Empty, scene.Wall.Size));
        }
        else scene.Paint(e.Graphics, e.ClipRectangle);
    }

    private void Redraw(Rectangle region)
    {
        if (surface != null) scene.Paint(surface, region);
        else Invalidate(region);
    }

    private void Frame(float dt)
    {
        long start = probe == "popup" ? Stopwatch.GetTimestamp() : 0;
        var s = scene.State;
        if (sweep) Sweep();
        bool panel = s.Reveal.Moving;
        var region = panel ? scene.PanelDirty : scene.DockDirty;
        bool dockMoving = hoverDirty || s.Strength.Moving || s.Focus.Moving;
        hoverDirty = false;
        if (scene.Sliding)
        {
            scene.RevealDock(scene.DockReveal.Target == 1, dt);
            dockMoving = true;
        }
        s.Advance(dt);
        if (panel && (dockMoving || !scene.HasPanel)) region = Rectangle.Union(region, scene.DockDirty);
        DrawFrame(region);
        if (surface == null && !IsDesktop) Update();
        if (start != 0) RecordPopupFrame(start);
    }

    private void DrawFrame(Rectangle region)
    {
        // Animation already runs at the frame boundary. Posting another
        // invalidation here would delay presentation until the next message.
        if (IsDesktop) PresentDesktop(region);
        else Redraw(region);
    }

    private void TrackDock(Point? pointer)
    {
        var state = scene.State;
        int before = state.Hover;
        if (pointer is Point p && scene.DockReveal.Value == 1)
            state.TrackPointer(p.X / scene.Scale, p.Y / scene.Scale);
        else state.Leave();
        var shine = scene.MoveLight(pointer);
        // A pointer can move several times before the next refresh. The shine,
        // caption and icons all use the latest position in one Dock frame.
        if (!shine.IsEmpty && !scene.DockDirty.Contains(shine)) Invalidate(shine);
        else if (!shine.IsEmpty) hoverDirty = true;
        if (before != state.Hover) hoverDirty = true;
        if (hoverDirty || state.Strength.Moving || state.Focus.Moving) FrameDriver.Request();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!Ready || Suspended) return;
        if (IsDesktop && e.Y < scene.HeaderDirty.Height && scene.HeaderVisible)
            UpdateHeaderAccess(e.Location);
        if (draggingVolume)
        {
            var shine = scene.MoveLight(e.Location);
            if (!shine.IsEmpty) Invalidate(shine);
            if (scene.VolumeAt(e.Location, true) is int level) SetSound(0, level);
            return;
        }
        nav = -1;
        TrackDock(e.Location);
        HoverTray(e);
        var command = scene.Hit(e.Location);
        HighlightHeader(e.Y < scene.HeaderDirty.Bottom ? command : Command.None);
        Cursor = scene.VolumeAt(e.Location) != null || scene.BrightnessAt(e.Location) != null ||
            command is not (Command.None or Command.Close) ? Cursors.Hand : Cursors.Default;
        if (trayDragging) Cursor = Cursors.SizeAll;
    }

    private Pane ClickPane(Point at) => scene.HasPanel && scene.PopupSurface.Contains(at)
        ? scene.State.Panel : Pane.None;

    internal static bool SameTarget(MouseButtons down, MouseButtons up, Pane origin, Pane destination,
        Command pressed, Command released) =>
        down != MouseButtons.None && down == up && origin == destination && pressed == released;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        trayMenuRequest++;
        base.OnMouseDown(e);
        pressedButton = Ready && !Suspended ? e.Button : MouseButtons.None;
        pressedPane = ClickPane(e.Location);
        pressedCommand = pressedButton == MouseButtons.None ? Command.None : scene.Hit(e.Location);
        pressedApp = scene.GetApp(pressedCommand)?.Key;
        trayPressed = scene.TrayTarget(pressedCommand)?.Id;
        trayOrigin = e.Location;
        trayDragging = false;
        pressedTrack = Scene.IsTransport(pressedCommand) ? session?.CurrentTrack : null;
        if (e.Button != MouseButtons.Left || !Ready || Suspended || scene.VolumeAt(e.Location) is not int level) return;
        Capture = true;
        draggingVolume = true;
        SetSound(0, level);
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        draggingVolume = trayDragging = false;
        pressedButton = MouseButtons.None;
        pressedCommand = Command.None;
        pressedApp = trayPressed = null;
        pressedTrack = null;
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        TrayUp(e);
        if (draggingVolume)
        {
            draggingVolume = false;
            Capture = false;
        }
        base.OnMouseUp(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!Ready) return;
        HighlightHeader(Command.None);
        if (scene.HoverTray(null)) Invalidate(scene.PanelDirty);
        TrackDock(null);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (!Ready || Suspended || draggingVolume || draggingLight) return;
        // All painted controls share one HWND. A release elsewhere in that
        // window still produces MouseClick. Drag operations finish on MouseUp.
        var hit = scene.Hit(e.Location);
        if (!SameTarget(pressedButton, e.Button, pressedPane, ClickPane(e.Location), pressedCommand, hit) ||
            pressedApp != scene.GetApp(hit)?.Key) return;
        if (HandleTrayClick(e) || HandleDockClick(e)) return;
        if (hit == Command.DockPower && e.Button is MouseButtons.Left or MouseButtons.Right)
        {
            ShowDockPower();
            return;
        }
        if (hit == Command.About && session != null && e.Button is MouseButtons.Left or MouseButtons.Right)
        {
            ShowCoveMenu();
            return;
        }
        if (Scene.IsTransport(hit))
        {
            var track = pressedTrack;
            pressedTrack = null;
            if (!ReferenceEquals(track, session?.CurrentTrack)) return;
            if (e.Button == MouseButtons.Left) Run(hit);
            return;
        }
        if (e.Button == MouseButtons.Right)
        {
            if (scene.GetApp(hit) is { } app) { ShowAppMenu(app, e.Location); return; }
            if (Scene.IsStatus(hit)) { Run(Command.SystemInput + (hit - Command.Input)); return; }
            if (!scene.DockMenuAt(e.Location)) return;
            var menu = new ContextMenuStrip();
            menu.Items.Add("桌面设置", null, (_, _) => Run(Command.Settings));
            if (session != null) PowerMenu.AddSubmenu(menu.Items, session.RequestPower);
            if (session?.SystemTray != null) menu.Items.Add("后台应用", null, (_, _) => OpenFromTray(Command.Tray));
            if (IsDesktop)
                menu.Items.Add(scene.Options.HideTaskbar ? "恢复 Windows 任务栏" : "隐藏 Windows 任务栏",
                    null, (_, _) => session?.Change(Command.TaskbarHide, null));
            menu.Items.Add("更换壁纸…", null, (_, _) => Run(Command.Wallpaper));
            menu.Items.Add("检查更新…", null, (_, _) => Run(Command.CheckNow));
            menu.Items.Add("刷新应用列表", null, (_, _) => RefreshDockPins(refreshIcons: true));
            if (DockPins.HasHidden)
                menu.Items.Add("恢复在 Dock 隐藏的系统固定项", null, (_, _) =>
                {
                    if (DockPins.RestoreHidden()) RefreshDockPins();
                    else Notice("未能恢复固定项。");
                });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出 Cove", null, (_, _) => Run(Command.Exit));
            ShowMenu(menu, e.Location);
        }
        else if (e.Button == MouseButtons.Left)
        {
            if (ModifierKeys.HasFlag(Keys.Shift) && scene.GetApp(hit) is { Pin: not null } selected) StartAnother(selected);
            else Run(hit);
        }
    }

    internal void ReceiveUpdate(UpdateStatus state)
    {
        if (stopping || IsDisposed) return;
        bool hadBadge = scene.UpdateAvailable;
        bool repaint = scene.SetUpdate(state);
        if (!Ready || Suspended) return;
        if (repaint) Invalidate(scene.PanelDirty);
        if (hadBadge != scene.UpdateAvailable) Invalidate(scene.DockDirty);
    }

    private void Run(Command cmd)
    {
        if (cmd == Command.None) return;
        if (cmd == Command.DockPower) { ShowDockPower(keyboard: true); return; }
        if (cmd == Command.Tray) session?.SystemTray?.Refresh();
        if (scene.TrayTarget(cmd) is { } item)
        {
            TrayAction(item, Scene.IsTrayPin(cmd), MouseButtons.Left, false);
            return;
        }
        if (cmd == Command.CheckNow)
        {
            Run(Command.Updates);
            if (session != null) _ = session.Updates.CheckAsync();
            return;
        }
        if (cmd == Command.OpenRelease)
        {
            if (session?.Updates.Status.Newer is not { } release) return;
            try { Process.Start(new ProcessStartInfo(release.Page.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
            { Notice("无法打开浏览器，请访问 GitHub 的 Cove 发布页。"); }
            return;
        }
        if (cmd is >= Command.DesktopMode and <= Command.Exit or Command.AutoCheck or Command.ClickToShowDesktop or Command.TaskViewHotCorner)
        {
            if (session != null) session.Change(cmd, this);
            else if (cmd == Command.Exit) Close();
            return;
        }
        if (HandleQuickCommand(cmd)) return;
        if (HandleDesktopCommand(cmd)) return;
        if (Scene.IsStatus(cmd) && status != null) scene.SetStatus(status.Read());
        if (cmd is Command.Open or Command.Follow)
        {
            string? selection = null;
            if (cmd == Command.Open)
            {
                using var picker = new OpenFileDialog
                {
                    Title = "选择图片用于 Cove 外观",
                    Filter = "本地图片|*.jpg;*.jpeg;*.png;*.bmp",
                    CheckFileExists = true,
                    RestoreDirectory = true,
                    AddToRecent = false
                };
                inDialog = true;
                try { if (picker.ShowDialog(this) != DialogResult.OK) return; }
                finally { inDialog = false; }
                selection = picker.FileName;
            }
            Reload(true, selection);
        }
        else if (cmd == Command.Personalize)
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:personalization-background") { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { MessageBox.Show(this, "请打开 Windows 设置 → 个性化 → 背景。"); }
        }
        else
        {
            bool hadPanel = scene.HasPanel;
            var oldArea = scene.PanelDirty;
            var oldDock = scene.DockDirty;
            bool hadMenu = scene.State.MenuBar;
            scene.Act(cmd);
            SyncQuickControls();
            if (cmd is >= Command.Clear and <= Command.MenuBar) session?.Change(cmd, this);
            if (Scene.IsStatus(cmd) || cmd is Command.Clock or Command.Media or Command.Tray || hadPanel) Invalidate(scene.HeaderDirty);
            ArmMinute();
            if (hadPanel) Invalidate(oldArea);
            if (scene.HasPanel && scene.State.Reveal.Value > 0) Invalidate(scene.PanelDirty);
            if (hadMenu != scene.State.MenuBar)
                Invalidate(new Rectangle(0, 0, ClientSize.Width, (int)Math.Ceiling(scene.Scale * 36)));
            // Dock labels, selection dots and changes in density share this strip.
            Invalidate(Rectangle.Union(oldDock, scene.DockDirty));
            return;
        }
        ArmMinute();
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        trayMenuRequest++;
        if (key == Keys.Escape && DismissDockInteraction()) return true;
        if (!Ready) return base.ProcessCmdKey(ref msg, key);
        switch (key)
        {
            case Keys.Apps:
            case Keys.Shift | Keys.F10:
                if (scene.State.Panel == Pane.Tray && scene.State.Reveal.Target == 1 &&
                    session?.SystemTray is { } tray)
                {
                    var item = scene.TrayTarget(scene.Focused);
                    ShowTrayMenu(tray, item, PointToScreen(item == null ? scene.PopupSurface.Location :
                        scene.TrayAnchor(scene.Focused)), keyboard: true);
                }
                else if (!scene.HasPanel && nav == 0) ShowDockPower(keyboard: true);
                else if (!scene.HasPanel && nav >= 0 && scene.GetApp(scene.IconCommand(nav)) is { } app)
                    ShowAppMenu(app, new Point((int)(scene.State.Center(nav) * scene.Scale),
                        (int)(scene.State.DockY * scene.Scale)), keyboard: true);
                else return base.ProcessCmdKey(ref msg, key);
                break;
            case Keys.F1: Run(Command.About); break;
            case Keys.F2: Run(Command.Settings); break;
            case Keys.F3: Run(Command.Volume); break;
            case Keys.F5: RefreshDockPins(refreshIcons: true); break;
            case Keys.Control | Keys.O: Run(Command.Open); break;
            case Keys.Escape:
                if (scene.HasPanel) Run(Command.Close); else if (!IsDesktop) Close();
                break;
            case Keys.Left:
            case Keys.Right:
            case Keys.Tab:
            case Keys.Shift | Keys.Tab:
                int step = key is Keys.Left or (Keys.Shift | Keys.Tab) ? -1 : 1;
                if (scene.HasPanel) scene.FocusNext(step);
                else
                {
                    int count = scene.State.Count;
                    nav = nav < 0 ? (step > 0 ? 0 : count - 1) : (nav + count + step) % count;
                    scene.State.PointTo(nav, scene.State.Center(nav));
                }
                Invalidate(); break;
            case Keys.Space:
            case Keys.Enter:
                if (scene.HasPanel) Run(scene.Focused);
                else if (nav >= 0) Run(scene.IconCommand(nav));
                break;
            default: return base.ProcessCmdKey(ref msg, key);
        }
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !stopping)
        {
            revealTimer.Dispose();
            backdrop?.Dispose();
            layer?.Dispose();
            DisposeQuickControls();
            DisconnectShell();
            driver.Dispose();
            minute.Dispose();
            resize.Dispose();
            probeTimer?.Dispose();
            toggleTimer?.Dispose();
            surface?.Dispose();
            canvas?.Dispose();
            scene.Dispose();
        }
        base.Dispose(disposing);
    }
}
