using System.ComponentModel;
using Timer = System.Windows.Forms.Timer;

namespace Cove;

internal sealed partial class PreviewWindow
{
    private DesktopSession? session;
    private readonly bool isDesktop;
    private readonly Rectangle display;
    private DesktopSurface? layer;
    private readonly Timer revealTimer = new();
    private long dockUntil, topUntil, dockEntered, topEntered, nextGeometry;
    private DesktopVisibility occlusion;
    private bool inDialog;
    private bool pendingPaint;
    private Rectangle topDamage, dockDamage, contentDamage;
    private bool IsDesktop => isDesktop;

    internal PreviewWindow(DesktopSession session, DesktopOptions options, Screen screen) : this()
    {
        this.session = session;
        scene.ApplyOptions(options);
        isDesktop = options.Desktop;
        display = screen.Bounds;
        if (!IsDesktop) return;
        Text = "Cove   ·   桌面";
        MinimumSize = Size.Empty;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Bounds = screen.WorkingArea;
        TopMost = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
        revealTimer.Tick += (_, _) => EvaluateVisibility(pointerOnly: true);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (IsDesktop) cp.ExStyle |= 0x80000 | 0x80; // WS_EX_LAYERED | WS_EX_TOOLWINDOW
            return cp;
        }
    }

    internal DesktopOptions CaptureOptions(DesktopOptions current) => current with
    {
        Material = scene.State.Material,
        SizeMode = scene.State.SizeMode,
        Animate = scene.State.Animate,
        MenuBar = scene.State.MenuBar,
        Zoom = scene.State.Zoom,
        WallpaperPath = wallpaper.Selected
    };

    internal void UpdateOptions(DesktopOptions next, bool reload)
    {
        if (stopping) return;
        scene.ApplyOptions(next);
        if (reload) Reload(true, next.WallpaperPath);
        EvaluateVisibility();
        ArmMinute();
        Invalidate();
    }

    internal void OpenFromTray(Command cmd)
    {
        if (stopping || !Ready) return;
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        if (!Visible) Show();
        if (IsDesktop)
        {
            dockUntil = topUntil = Environment.TickCount64 + 900;
            scene.RevealBars(true, true, 1);
            TopMost = true;
        }
        Activate();
        if (scene.HasPanel && scene.State.Reveal.Target > 0) Run(Command.Close);
        Run(cmd);
        Invalidate();
    }

    private void PresentDesktop(Rectangle dirty)
    {
        if (Suspended || !Ready || !IsHandleCreated || scene.Wall.Size != ClientSize) return;
        try
        {
            if (layer == null || layer.Size != ClientSize)
            {
                layer?.Dispose();
                layer = new DesktopSurface(ClientSize);
            }
            layer.Present(Handle, scene, dirty);
        }
        catch (Win32Exception) when (IsDesktop)
        {
            // Keep an escape route on unsupported displays.
            layer?.Dispose();
            layer = null;
            if (session != null)
            {
                var owner = session;
                session = null;
                BeginInvoke(new Action(() => owner.Change(Command.DesktopMode, null)));
            }
        }
    }

    // Layered or occluded windows may receive no WM_PAINT. Coalesce input
    // until the next message, keeping the two edge strips separate.
    protected override void OnInvalidated(InvalidateEventArgs e)
    {
        base.OnInvalidated(e);
        if (!IsDesktop || !Ready || stopping || Suspended || !IsHandleCreated) return;
        var r = Rectangle.Intersect(e.InvalidRect, ClientRectangle);
        if (r.Width < 1 || r.Height < 1) return;
        static void Add(ref Rectangle previous, Rectangle next) =>
            previous = previous.IsEmpty ? next : Rectangle.Union(previous, next);
        if (r.Bottom <= scene.HeaderDirty.Bottom) Add(ref topDamage, r);
        else if (r.Top >= scene.DockDirty.Top) Add(ref dockDamage, r);
        else Add(ref contentDamage, r);
        if (pendingPaint) return;
        pendingPaint = true;
        BeginInvoke(new Action(SubmitDamage));
    }

    private void SubmitDamage()
    {
        pendingPaint = false;
        var top = topDamage;
        var dock = dockDamage;
        var content = contentDamage;
        topDamage = dockDamage = contentDamage = Rectangle.Empty;
        if (stopping || IsDisposed || Disposing || Suspended) return;
        if (!content.IsEmpty) PresentDesktop(content);
        if (!top.IsEmpty && !content.Contains(top)) PresentDesktop(top);
        if (!dock.IsEmpty && !content.Contains(dock)) PresentDesktop(dock);
    }

    private void StartDesktop()
    {
        if (!IsDesktop) return;
        EvaluateVisibility(true);
        revealTimer.Start();
        PresentDesktop(ClientRectangle);
    }

    private void EvaluateVisibility(bool initial = false, bool pointerOnly = false)
    {
        if (!IsDesktop || Suspended || stopping || !Ready) return;
        var dock = Rectangle.Round(new RectangleF(scene.State.Dock.Left * scene.Scale, scene.State.Dock.Top * scene.Scale,
            scene.State.Dock.Width * scene.Scale, scene.State.Dock.Height * scene.Scale));
        long now = Environment.TickCount64;
        bool refresh = !pointerOnly || now >= nextGeometry;
        var current = refresh ? DesktopVisibility.Read(display, Bounds, dock, scene.HeaderDirty.Height, occlusion) : occlusion;
        if (refresh) nextGeometry = now + 430;
        var p = PointToClient(Cursor.Position);
        bool hold = scene.HasPanel || DockInteractionActive || inDialog || Capture;
        bool smart = scene.Options.SmartHide;
        bool edge = p.X >= dock.Left - 10 && p.X < dock.Right + 10 &&
            p.Y >= Height - 8 && p.Y < Height;
        bool topEdge = p.X >= 0 && p.X < Width && p.Y >= 0 && p.Y < 7;
        bool nearDock = p.X > dock.Left - 15 && p.X < dock.Right + 15 && p.Y >= dock.Top - 42 * scene.Scale && p.Y < Height;
        bool nearTop = p.X >= 0 && p.X < Width && p.Y >= 0 && p.Y < scene.HeaderDirty.Height + 10;

        static bool Reveal(long time, bool atEdge, bool near, bool shown, ref long entered, ref long until)
        {
            if (!atEdge) entered = 0;
            else if (entered == 0) entered = time;
            if ((atEdge && time - entered >= 100) || (shown && near)) until = time + 390;
            return time < until;
        }
        bool dockVisible = !smart || !current.DockCovered || hold ||
            Reveal(now, edge, nearDock, scene.DockReveal.Target == 1 && !initial, ref dockEntered, ref dockUntil);
        bool topVisible = !smart || !current.HeaderCovered || hold ||
            Reveal(now, topEdge, nearTop, scene.HeaderReveal.Target == 1 && !initial, ref topEntered, ref topUntil);
        if (current.FullScreen)
        {
            dockEntered = topEntered = dockUntil = topUntil = 0;
            dockVisible = topVisible = false;
            if (!occlusion.FullScreen || initial)
            {
                DismissDockInteraction();
                if (scene.HasPanel) { Run(Command.Close); scene.State.Reveal.Snap(); scene.State.Advance(0); }
                scene.State.Leave();
                Invalidate();
            }
        }
        bool wasFull = occlusion.FullScreen;
        occlusion = current;
        if (!dockVisible && scene.State.Hover >= 0) scene.State.Leave();
        bool changed = (scene.DockReveal.Target == 1) != dockVisible || (scene.HeaderReveal.Target == 1) != topVisible;
        scene.RevealBars(dockVisible, topVisible, current.FullScreen || initial ? 1 : 0);
        if (changed || wasFull != current.FullScreen)
        {
            Invalidate(scene.HeaderDirty);
            Invalidate(scene.DockDirty);
        }
        if (!current.FullScreen && wasFull) TopMost = true;
        int interval = current.FullScreen ? 900 :
            smart && (current.DockCovered || current.HeaderCovered) ? 90 : 550;
        if (revealTimer.Interval != interval) revealTimer.Interval = interval;
    }

    private bool DesktopMessage(ref Message m)
    {
        if (!IsDesktop || stopping || !Ready) return false;
        if (m.Msg == 0x21 && !scene.HasPanel) // WM_MOUSEACTIVATE
        {
            var hit = scene.Hit(PointToClient(Cursor.Position));
            if (hit >= Command.App)
            {
                m.Result = 3; // MA_NOACTIVATE: leave the currently active app identifiable.
                return true;
            }
        }
        if (m.Msg == 0x001A && m.WParam == 0x2F) session?.CheckDisplays(); // SPI_SETWORKAREA
        return false;
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (IsDesktop && !stopping && Ready && scene.HasPanel && !inDialog && !DockInteractionActive && !Capture)
            Run(Command.Close);
    }
}
