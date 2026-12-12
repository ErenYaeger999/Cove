using System.ComponentModel;
using Timer = System.Windows.Forms.Timer;

namespace Cove;

internal sealed partial class PreviewWindow
{
    private DesktopSession? session;
    private readonly bool isDesktop;
    private readonly Rectangle display;
    private DesktopSurface? layer;
    private DesktopBackdrop? backdrop;
    private readonly Timer revealTimer = new();
    private long nextGeometry, nextHeaderCheck;
    private readonly DockRevealTrigger trigger = new();
    private DesktopVisibility occlusion;
    private bool inDialog;
    private bool pendingPaint;
    private Rectangle topDamage, dockDamage, contentDamage;
    private bool IsDesktop => isDesktop;

    internal PreviewWindow(DesktopSession session, DesktopOptions options, Rectangle display, Rectangle area) : this()
    {
        this.session = session;
        scene.ApplyOptions(options);
        isDesktop = options.Desktop;
        this.display = display;
        if (!IsDesktop) return;
        Text = "Cove   ·   桌面";
        MinimumSize = Size.Empty;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Bounds = area;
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
            scene.RevealBars(true, scene.State.MenuBar && !occlusion.HeaderCovered, 1);
            TopMost = true;
        }
        Activate();
        if (scene.HasPanel && scene.State.Reveal.Target > 0) Run(Command.Close);
        Run(cmd);
        Invalidate();
    }

    internal void SyncBackdrop()
    {
        if (!IsDesktop || stopping || IsDisposed) return;
        backdrop?.Dispose();
        backdrop = session?.Composition.Create();
        scene.SetBackdrop(backdrop != null);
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
            if (backdrop != null)
            {
                try { backdrop.Present(Handle, Bounds, scene); }
                catch (Exception e) when (DesktopComposition.Unsupported(e))
                {
                    backdrop.Dispose();
                    backdrop = null;
                    scene.SetBackdrop(false);
                    dirty = ClientRectangle;
                }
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
        int height = (int)Math.Ceiling(Scene.HeaderHeight * scene.Scale);
        var current = refresh ? DesktopVisibility.Read(display, Bounds, dock, height, occlusion) : occlusion;
        if (refresh) nextGeometry = now + 430;
        var p = PointToClient(Cursor.Position);
        bool hold = scene.HasPanel || DockInteractionActive || inDialog || Capture;
        bool auto = scene.Options.DockAutoHide;
        bool dockVisible = trigger.Visible(now, auto, current.FullScreen, hold, p, ClientSize, dock, scene.Scale);
        // A manually positioned window can still extend into the reserved strip.
        // Never deploy a mouse-catching trigger over its tabs.
        bool topVisible = scene.State.MenuBar && !current.HeaderCovered;
        if (topVisible && ClientRectangle.Contains(p) && p.Y < height &&
            DesktopVisibility.UnderHeader(scene.Apps, PointToScreen(p))) topVisible = false;
        if (current.FullScreen)
        {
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
        if (!topVisible) scene.HeaderReveal.Snap();
        if (changed || wasFull != current.FullScreen)
        {
            Invalidate(scene.HeaderDirty);
            Invalidate(scene.DockDirty);
        }
        if (!current.FullScreen && wasFull) TopMost = true;
        int interval = current.FullScreen ? 900 : auto ? 65 : 550;
        if (revealTimer.Interval != interval) revealTimer.Interval = interval;
    }

    private bool DesktopMessage(ref Message m)
    {
        if (!IsDesktop || stopping || !Ready) return false;
        if ((m.Msg == 0x18 && m.WParam == 0) || (m.Msg == 5 && m.WParam == 1))
            backdrop?.Hide(); // WM_SHOWWINDOW / SIZE_MINIMIZED
        if (m.Msg == 0x18 && m.WParam != 0) Invalidate();
        if (m.Msg == 0x21) // WM_MOUSEACTIVATE
        {
            var p = PointToClient(Cursor.Position);
            var hit = scene.Hit(p);
            if ((!scene.HasPanel && hit >= Command.App) || (p.Y < scene.HeaderDirty.Bottom && Scene.IsTransport(hit)))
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
