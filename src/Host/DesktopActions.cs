using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Timer = System.Windows.Forms.Timer;

namespace Cove;

internal sealed partial class PreviewWindow
{
    private WindowEvents? windows;
    private PinEvents? pinEvents;
    private DesktopFeed? feed;
    private SystemStatus? status;
    private readonly Timer changes = new() { Interval = 100 };
    private readonly Timer statusPoll = new() { Interval = 5000 };
    private readonly ToolTip hint = new() { InitialDelay = 400, ReshowDelay = 120, AutoPopDelay = 3000 };
    private int statusQueued;
    private int shellUpdates;
    private bool draggingVolume;
    private volatile bool stopping;

    private void ConnectShell()
    {
        if (probe == null) ConnectDock();
        changes.Tick += (_, _) =>
        {
            changes.Stop();
            if (Suspended) return;
            if (IsDesktop) EvaluateVisibility();
            feed?.Request();
        };
        statusPoll.Tick += (_, _) => RefreshStatus();
        status = new SystemStatus(QueueStatus);
        feed = new DesktopFeed(ReceiveApps);
        windows = new WindowEvents(() =>
        {
            if (!stopping && !Suspended && !changes.Enabled) changes.Start();
        });
        pinEvents = new PinEvents(() => feed?.Request(true));
        RefreshStatus();
    }

    private void DisconnectShell()
    {
        if (stopping) return;
        stopping = true;
        DisconnectDock();
        windows?.Dispose();
        pinEvents?.Dispose();
        feed?.Dispose();
        status?.Dispose();
        changes.Dispose();
        statusPoll.Dispose();
        hint.Dispose();
    }

    private void ReceiveApps(DockApp[] next, Dictionary<string, Bitmap> images)
    {
        void Drop() { foreach (var image in images.Values) image.Dispose(); }
        if (stopping || !IsHandleCreated) { Drop(); return; }
        try
        {
            BeginInvoke(new Action(() =>
            {
                if (stopping || !Ready) { Drop(); return; }
                var oldArea = scene.PanelDirty;
                var oldDock = scene.DockDirty;
                if (nav >= 0 && !scene.Apps.Select(a => a.Key).SequenceEqual(next.Select(a => a.Key))) nav = -1;
                scene.SetApps(next, images);
                ValidatePreview();
                shellUpdates++;
                if (scene.HasPanel) Redraw(Rectangle.Union(oldArea, scene.PanelDirty));
                Redraw(Rectangle.Union(oldDock, scene.DockDirty));
            }));
        }
        catch (InvalidOperationException) { Drop(); }
    }

    // Windows audio and network callbacks can run off the UI thread.
    private void QueueStatus()
    {
        if (stopping || !IsHandleCreated || Interlocked.Exchange(ref statusQueued, 1) != 0) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref statusQueued, 0);
                if (!stopping) RefreshStatus();
            }));
        }
        catch (InvalidOperationException) { Interlocked.Exchange(ref statusQueued, 0); }
    }
    private void RefreshStatus()
    {
        if (stopping || status == null || Suspended || !Ready) return;
        if (!scene.State.MenuBar && scene.State.Panel != Pane.Controls) return;
        var old = scene.PanelDirty;
        if (!scene.SetStatus(status.Read())) return;
        Redraw(scene.HeaderDirty);
        if (scene.State.Panel == Pane.Controls) Redraw(Rectangle.Union(old, scene.PanelDirty));
    }

    private void HighlightHeader(Command cmd, bool refresh = false)
    {
        var value = Scene.IsStatus(cmd) || cmd is Command.Clock or Command.Media || Scene.IsTransport(cmd)
            ? cmd : Command.None;
        if (value == scene.Highlight && !refresh) return;
        scene.Highlight = value;
        hint.SetToolTip(this, scene.StatusText(value));
        Invalidate(scene.HeaderDirty);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (!stopping && Ready && !Suspended) { feed?.Request(); RefreshStatus(); }
    }

    private void Notice(string text)
    {
        hint.Show(text, this, new Point(Math.Max(0, ClientSize.Width / 2 - 108),
            Math.Max(0, (int)((scene.State.Dock.Top - 58) * scene.Scale))), 2600);
    }

    private void SetSound(int delta, int? absolute = null)
    {
        if (status == null) return;
        var current = status.Read();
        if (current.VolumePercent is not int volume) { Notice("当前没有可调节的音频输出。"); return; }
        if (absolute == volume) return;
        bool ok = absolute.HasValue ? status.SetVolume(absolute.Value) :
            delta == 0 ? status.SetMute(!current.Muted) : status.SetVolume(Math.Clamp(volume + delta, 0, 100));
        if (!ok) Notice("音频输出不可用，请检查声音设置。");
        RefreshStatus();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (!Ready || Suspended || e.Delta == 0) return;
        var hit = scene.Hit(e.Location);
        if (scene.VolumeAt(e.Location) != null || hit is Command.Volume or Command.SystemVolume or Command.Quiet or Command.Louder or Command.Mute)
        {
            SetSound(Math.Sign(e.Delta) * 2);
            return;
        }
        base.OnMouseWheel(e);
    }

    private void ShowMenu(ContextMenuStrip menu, Point at)
    {
        CloseDockPreview();
        dockMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (dockMenu == menu) dockMenu = null;
            if (IsHandleCreated) BeginInvoke(new Action(menu.Dispose)); else menu.Dispose();
        };
        menu.Show(this, at);
    }

    private bool HandleDesktopCommand(Command cmd)
    {
        if (cmd >= Command.App)
        {
            if (scene.GetApp(cmd) is { } app) SelectDockApp(app, false);
            return true;
        }
        if (cmd is Command.Quiet or Command.Louder or Command.Mute)
        {
            SetSound(cmd == Command.Mute ? 0 : cmd == Command.Louder ? 5 : -5);
            return true;
        }
        if (cmd is >= Command.SystemInput and <= Command.SystemNetwork || cmd == Command.Bin)
        {
            try
            {
                if (cmd == Command.Bin) Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "shell:RecycleBinFolder") { UseShellExecute = true })?.Dispose();
                else SystemStatus.Open((StatusAction)(cmd - Command.SystemInput));
                if (scene.HasPanel) Run(Command.Close);
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
            { Notice("Windows 未能打开这个入口。"); }
            return true;
        }
        return false;
    }

    private void Launch(AppLink pin)
    {
        try
        {
            if (!pin.Launch.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase) &&
                !(Path.IsPathFullyQualified(pin.Launch) && pin.Launch.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                && File.Exists(pin.Launch))) throw new FileNotFoundException();
            Process.Start(new ProcessStartInfo(pin.Launch) { UseShellExecute = true })?.Dispose();
            if (scene.HasPanel) Run(Command.Close);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Notice("此固定项无法启动，正在刷新应用列表。");
            feed?.Request(true);
        }
    }

    private void SwitchWindow(AppWindow window)
    {
        if (RunningApps.Matches(window) && RunningApps.Activate(window.Handle))
        {
            if (scene.HasPanel) Run(Command.Close);
        }
        else Notice("窗口已关闭或 Windows 拒绝切换。");
        feed?.Request();
    }

    private void ShowAppMenu(DockApp app, Point at)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(app.Name.Replace("&", "&&") +
            (app.IsGroup ? "   ·   应用组" : app.Pin != null ? "   ·   已固定" : "   ·   运行中")).Enabled = false;
        menu.Items.Add(new ToolStripSeparator());
        foreach (var member in app.Members)
            menu.Items.Add(member.Name.Replace("&", "&&"), null, (_, _) => SelectDockApp(member, false));
        int i = 0;
        foreach (var window in app.Windows)
        {
            string label = RunningApps.Caption(window);
            if (label.Length > 52) label = label[..51] + "…";
            if (label.Length == 0 || app.Windows.Count == 1) label = "切换到窗口" + (app.Windows.Count > 1 ? " " + (i + 1) : "");
            menu.Items.Add(label.Replace("&", "&&"), null, (_, _) => SwitchWindow(window));
            i++;
        }
        if (app.Pin is { } link)
            menu.Items.Add(app.Running ? "再次启动" : "打开", null, (_, _) => Launch(link));
        if (scene.Arrangement.Customized)
        {
            menu.Items.Add(new ToolStripSeparator());
            if (scene.Arrangement.Grouped(app))
                menu.Items.Add("解散应用组", null, (_, _) => { scene.Arrangement.Split(app); SaveArrangement(); });
            menu.Items.Add("恢复系统顺序并解散所有组", null, (_, _) => { scene.Arrangement.Reset(); SaveArrangement(); });
        }
        ShowMenu(menu, new Point(Math.Clamp(at.X, 0, ClientSize.Width), Math.Clamp(at.Y, 0, ClientSize.Height)));
    }
}
