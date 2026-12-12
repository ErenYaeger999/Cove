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
    private readonly FrameDriver driver;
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
        driver = new FrameDriver(() => Ready && !Suspended && (scene.State.Moving || sweep), Frame);
        minute.Tick += (_, _) =>
        {
            minute.Stop();
            if (scene.RefreshDate()) Redraw(ClientRectangle);
            else if (scene.State.MenuBar) Redraw(new Rectangle(0, 0, ClientSize.Width, (int)(scene.Scale * 36)));
            ArmMinute();
        };
        resize.Tick += (_, _) => { resize.Stop(); Reload(); };
    }

    private void ArmMinute()
    {
        minute.Stop();
        if (Suspended) return;
        int interval = scene.State.MenuBar ? 60000 : 86_400_000;
        minute.Interval = interval + 20 - (int)(DateTime.Now.TimeOfDay.TotalMilliseconds % interval);
        minute.Start();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (probe != null) ClientSize = new Size(1440, 810);
        Reload();
        driver.Start();
        BeginProbe();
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
        nav = -1;
        var state = scene.State;
        int before = state.Hover;
        int index = state.IndexAt(e.X / scene.Scale, e.Y / scene.Scale);
        state.PointTo(index, e.X / scene.Scale);
        if (before != index) Invalidate(scene.DockDirty);
        Cursor = scene.Hit(e.Location) is Command.None or Command.Close ? Cursors.Default : Cursors.Hand;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!Ready) return;
        scene.State.Leave();
        Invalidate(scene.DockDirty);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (!Ready || Suspended) return;
        if (e.Button == MouseButtons.Right)
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("桌面设置", null, (_, _) => Run(Command.Settings));
            menu.Items.Add("更换壁纸…", null, (_, _) => Run(Command.Wallpaper));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出预览", null, (_, _) => Close());
            // The menu is non-modal and owns its lifetime until Closed.
            menu.Closed += (_, _) => { if (IsHandleCreated) BeginInvoke(new Action(menu.Dispose)); else menu.Dispose(); };
            menu.Show(this, e.Location);
        }
        else if (e.Button == MouseButtons.Left) Run(scene.Hit(e.Location));
    }

    private void Run(Command cmd)
    {
        if (cmd == Command.None) return;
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
                    nav = nav < 0 ? (step > 0 ? 0 : 8) : (nav + 9 + step) % 9;
                    scene.State.PointTo(nav, scene.State.Center(nav));
                }
                Invalidate(); break;
            case Keys.Space:
            case Keys.Enter:
                if (scene.HasPanel) Run(scene.Focused);
                else if (nav >= 0) Run(Command.Icons + nav);
                break;
            default: return base.ProcessCmdKey(ref msg, key);
        }
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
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
