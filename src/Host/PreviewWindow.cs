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
    private readonly FrameDriver driver;
    private readonly bool showControlsOnStart;
    private bool Ready => scene.Wall != null;
    private bool Suspended => !Visible || WindowState == FormWindowState.Minimized || resize.Enabled;

    public PreviewWindow(bool showControlsOnStart = false)
    {
        this.showControlsOnStart = showControlsOnStart;
        Text = "Cove   ·   桌面预览";
        StartPosition = FormStartPosition.CenterScreen;
        var work = Screen.PrimaryScreen!.WorkingArea;
        MinimumSize = new Size(720, 510);
        ClientSize = new Size((int)(work.Width * .85), (int)(work.Height * .82));
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
        driver = new FrameDriver(() => Ready && !Suspended && (scene.State.Moving || sweep), Frame);
        minute.Tick += (_, _) =>
        {
            minute.Stop();
            if (scene.RefreshDate()) Redraw(ClientRectangle);
            else if (scene.State.MenuBar) Redraw(new Rectangle(0, 0, ClientSize.Width, (int)(scene.Scale * 36)));
            ArmMinute();
        };
        resize.Tick += (_, _) => { resize.Stop(); Reload(); feed?.Request(true); RefreshStatus(); };
    }

    private void ArmMinute()
    {
        minute.Stop();
        statusPoll.Enabled = status != null && !Suspended &&
            (scene.State.MenuBar || (scene.State.Panel == Pane.Controls && scene.State.Reveal.Target == 1));
        if (Suspended) return;
        int interval = scene.State.MenuBar ? 60000 : 86_400_000;
        minute.Interval = interval + 20 - (int)(DateTime.Now.TimeOfDay.TotalMilliseconds % interval);
        minute.Start();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (probe != null) ClientSize = new Size(1440, 810);
        if (probe is null or "live") scene.SetApps([], new());
        Reload();
        if (probe is null or "live") { ConnectShell(); ArmMinute(); }
        driver.Start();
        BeginProbe();
        if (Ready && showControlsOnStart) Run(Command.Network);
    }

    private void Reload(bool manual = false, string? selection = null)
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        var bmp = manual ? wallpaper.Select(selection, ClientSize) : wallpaper.Reload(ClientSize);
        if (bmp == null)
        {
            MessageBox.Show(this, "无法读取图片。请选择可用的 JPG、PNG 或 BMP 文件。", "Cove", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        scene.RefreshDate();
        scene.SetBackground(bmp, probe == null ? DeviceDpi / 96f : 1.25f, wallpaper.FollowsSystem, wallpaper.Fallback);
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
        bool dockMoving = s.Strength.Moving || s.Focus.Moving;
        s.Advance(dt);
        if (panel && (dockMoving || !scene.HasPanel)) region = Rectangle.Union(region, scene.DockDirty);
        Redraw(region);
        if (surface == null) Update();
        if (start != 0) RecordPopupFrame(start);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!Ready || Suspended) return;
        var shine = scene.MoveLight(e.Location);
        if (!shine.IsEmpty) Invalidate(shine);
        if (draggingVolume)
        {
            if (scene.VolumeAt(e.Location, true) is int level) SetSound(0, level);
            return;
        }
        nav = -1;
        var state = scene.State;
        int before = state.Hover;
        int index = state.IndexAt(e.X / scene.Scale, e.Y / scene.Scale);
        state.PointTo(index, e.X / scene.Scale);
        if (before != index) Invalidate(scene.DockDirty);
        var command = scene.Hit(e.Location);
        HighlightHeader(command);
        Cursor = scene.VolumeAt(e.Location) != null || command is not (Command.None or Command.Close) ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        pressedApp = Ready && !Suspended ? scene.GetApp(scene.Hit(e.Location))?.Key : null;
        if (e.Button != MouseButtons.Left || !Ready || Suspended || scene.VolumeAt(e.Location) is not int level) return;
        Capture = true;
        draggingVolume = true;
        SetSound(0, level);
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) draggingVolume = false;
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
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
        var shine = scene.MoveLight(null);
        if (!shine.IsEmpty) Invalidate(shine);
        HighlightHeader(Command.None);
        scene.State.Leave();
        Invalidate(scene.DockDirty);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (!Ready || Suspended || draggingVolume) return;
        // Avoid launching a different target if an application closes mid-click.
        var hit = scene.Hit(e.Location);
        if (pressedApp != scene.GetApp(hit)?.Key) return;
        if (e.Button == MouseButtons.Right)
        {
            if (scene.GetApp(hit) is { } app) { ShowAppMenu(app, e.Location); return; }
            if (Scene.IsStatus(hit)) { Run(Command.SystemInput + (hit - Command.Input)); return; }
            var menu = new ContextMenuStrip();
            menu.Items.Add("桌面设置", null, (_, _) => Run(Command.Settings));
            menu.Items.Add("更换壁纸…", null, (_, _) => Run(Command.Wallpaper));
            menu.Items.Add("刷新应用列表", null, (_, _) => feed?.Request(true));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出预览", null, (_, _) => Close());
            ShowMenu(menu, e.Location);
        }
        else if (e.Button == MouseButtons.Left)
        {
            if (ModifierKeys.HasFlag(Keys.Shift) && scene.GetApp(hit)?.Pin is { } link) Launch(link);
            else Run(hit);
        }
    }

    private void Run(Command cmd)
    {
        if (cmd == Command.None) return;
        if (HandleDesktopCommand(cmd)) return;
        if (Scene.IsStatus(cmd) && status != null) scene.SetStatus(status.Read());
        if (cmd is Command.Open or Command.Follow)
        {
            string? selection = null;
            if (cmd == Command.Open)
            {
                using var picker = new OpenFileDialog
                {
                    Title = "选择图片用于 Cove 预览",
                    Filter = "本地图片|*.jpg;*.jpeg;*.png;*.bmp",
                    CheckFileExists = true,
                    RestoreDirectory = true,
                    AddToRecent = false
                };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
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
            if (Scene.IsStatus(cmd) || cmd == Command.Clock || hadPanel) Invalidate(scene.HeaderDirty);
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
        if (!Ready) return base.ProcessCmdKey(ref msg, key);
        switch (key)
        {
            case Keys.F1: Run(Command.About); break;
            case Keys.F2: Run(Command.Settings); break;
            case Keys.F3: Run(Command.Volume); break;
            case Keys.F5: feed?.Request(true); break;
            case Keys.Control | Keys.O: Run(Command.Open); break;
            case Keys.Escape:
                if (scene.HasPanel) Run(Command.Close); else Close();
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
        if (disposing)
        {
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
