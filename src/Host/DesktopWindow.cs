using System.ComponentModel;
using System.Runtime.InteropServices;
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
    private long nextGeometry;
    private bool passHeader, desktopInput;
    private nint activationDestination;
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    private readonly DockRevealTrigger trigger = new();
    private readonly GameDetector games = new();
    private DesktopVisibility occlusion;
    private bool inDialog;
    private bool pendingPaint;
    private Rectangle topDamage, dockDamage, contentDamage;
    private bool IsDesktop => isDesktop;
    internal bool GameActive => scene.GameActive;
    internal bool GameOn(Rectangle monitor) => GameActive && display == monitor;
    internal bool Presented => layer != null && !stopping && !IsDisposed && Visible;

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
            if (IsDesktop)
            {
                cp.ExStyle |= 0x80000 | 0x80; // WS_EX_LAYERED | WS_EX_TOOLWINDOW
                if (!desktopInput) cp.ExStyle |= 0x20; // WS_EX_TRANSPARENT
            }
            return cp;
        }
    }

    // The window covers the monitor before its first alpha mask exists.
    // Only admit input after a desktop frame has actually been submitted.
    private void SetDesktopInput(bool enabled)
    {
        if (desktopInput == enabled) return;
        desktopInput = enabled;
        UpdateStyles();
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
        if (IsDesktop) EvaluateVisibility();
        if (GameActive) return;
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        if (!Visible) Show();
        if (IsDesktop)
        {
            scene.RevealDock(!occlusion.SuppressDock, 1);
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
            bool first = layer == null;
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
            layer.Present(Handle, scene, dirty, Bounds.Location, passHeader);
            SetDesktopInput(!GameActive);
            if (first) session?.SurfaceReady(this);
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
                owner.SurfaceFailed(this);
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
    }

    private static void RaiseDesktop(nint window) => SetWindowPos(window, -1, 0, 0, 0, 0, 0x213);

    internal static void PresentDesktopTransition(nint window, bool game, Action present)
    {
        // Recreate the owned header and position the backdrop only after the
        // still click-through host is topmost. Raising it later can leave the
        // header below Explorer's desktop while its buttons remain clickable.
        if (!game) RaiseDesktop(window);
        present();
        // Entering a game is the reverse: clear the surface before lowering it.
        if (game) SetWindowPos(window, 1, 0, 0, 0, 0, 0x213); // HWND_BOTTOM
    }

    // The blank part always passes through. Shift also releases the hit
    // targets over a restored window's caption buttons, without hiding them.
    private bool UpdateHeaderAccess(Point p)
    {
        bool near = scene.HeaderVisible && scene.HeaderDirty.Contains(p);
        bool pass = near && GetAsyncKeyState(0x10) < 0 && !Capture;
        if (passHeader != pass)
        {
            passHeader = pass;
            HighlightHeader(Command.None);
            Invalidate(scene.HeaderDirty);
        }
        if (near && revealTimer.Interval > 70) revealTimer.Interval = 70;
        return near;
    }

    private void EvaluateVisibility(bool initial = false, bool pointerOnly = false)
    {
        if (!IsDesktop || Suspended || stopping || !Ready) return;
        var dock = Rectangle.Round(new RectangleF(scene.State.Dock.Left * scene.Scale, scene.State.Dock.Top * scene.Scale,
            scene.State.Dock.Width * scene.Scale, scene.State.Dock.Height * scene.Scale));
        long now = Environment.TickCount64;
        bool refresh = !pointerOnly || now >= nextGeometry;
        int height = (int)Math.Ceiling(Scene.HeaderHeight * scene.Scale);
        var previous = occlusion;
        var current = refresh ? DesktopVisibility.Read(display, Bounds, dock, height, previous, games) : previous;
        if (refresh) nextGeometry = now + 430;
        occlusion = current;
        bool gameChanged = previous.Game != current.Game;
        scene.GameActive = current.Game;
        var p = PointToClient(Cursor.Position);
        if (!current.Game) CheckTrayDismissal(p);
        bool hold = scene.HasPanel || DockInteractionActive || inDialog || Capture;
        bool auto = scene.Options.DockAutoHide;
        bool dockVisible = trigger.Visible(now, auto, current.SuppressDock, hold, p, ClientSize, dock, scene.Scale);
        bool nearHeader = UpdateHeaderAccess(p);
        if (current.SuppressDock && (initial || !previous.SuppressDock || gameChanged))
        {
            DismissDockInteraction();
            if (scene.HasPanel && (current.Game || !scene.FromTop))
            {
                Run(Command.Close);
                scene.State.Reveal.Snap();
                scene.State.Advance(0);
            }
            scene.State.Leave();
            Invalidate();
        }
        if (!dockVisible && scene.State.Tracking) scene.State.Leave();
        bool changed = (scene.DockReveal.Target == 1) != dockVisible;
        scene.RevealDock(dockVisible, current.SuppressDock || initial || gameChanged ? 1 : 0);
        if (gameChanged)
        {
            if (current.Game)
            {
                SetDesktopInput(false);
                trayMenuRequest++;
                trayWithoutFocus = trayDragging = draggingVolume = false;
                trayPressed = null;
                if (Capture) Capture = false;
                HighlightHeader(Command.None);
                hint.Hide(this);
            }
            else
            {
                scene.RefreshDate();
                RefreshStatus();
            }
            ArmMinute();
        }
        if (initial || gameChanged)
            PresentDesktopTransition(Handle, current.Game, () => PresentDesktop(ClientRectangle));
        else if (changed || previous.FullScreen != current.FullScreen)
        {
            // Only reassert on a transition, never on every timer tick.
            if (!current.Game && previous.FullScreen != current.FullScreen &&
                (scene.HeaderVisible || !current.FullScreen))
                RaiseDesktop(Handle);
            Invalidate(scene.HeaderDirty);
            Invalidate(scene.DockDirty);
        }
        int interval = trayWithoutFocus ? 40 : nearHeader ? 70 : current.SuppressDock ? 900 : auto ? 65 : 550;
        if (revealTimer.Interval != interval) revealTimer.Interval = interval;
    }

    private bool DesktopMessage(ref Message m)
    {
        if (!IsDesktop || stopping || !Ready) return false;
        // WM_ACTIVATE identifies the incoming window even if the system
        // foreground window is temporarily null during a focus transfer.
        if (m.Msg == 0x06) activationDestination = (m.WParam & 0xffff) == 0 ? m.LParam : 0;
        if ((m.Msg == 0x18 && m.WParam == 0) || (m.Msg == 5 && m.WParam == 1))
            backdrop?.Hide(); // WM_SHOWWINDOW / SIZE_MINIMIZED
        if (m.Msg == 0x18 && m.WParam != 0) Invalidate();
        if (m.Msg == 0x21) // WM_MOUSEACTIVATE
        {
            var p = PointToClient(Cursor.Position);
            // A full-screen switch can precede the coalesced Shell notification.
            // Recheck before a stale header hit can activate Cove over the game.
            if (scene.HeaderDirty.Contains(p)) EvaluateVisibility();
            if (GameActive)
            {
                m.Result = 4; // MA_NOACTIVATEANDEAT
                return true;
            }
            var hit = scene.Hit(p);
            bool contextClick = ((m.LParam.ToInt64() >> 16) & 0xffff) == 0x204; // WM_RBUTTONDOWN
            if ((!scene.HasPanel && hit >= Command.App && !contextClick) || (p.Y < scene.HeaderDirty.Bottom && Scene.IsTransport(hit)))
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
        bool menuFocus = IsDesktop && !stopping && Ready && GivingFocusToTrayMenu(activationDestination);
        activationDestination = 0;
        trayMenuRequest++;
        base.OnDeactivate(e);
        if (menuFocus)
        {
            trayWithoutFocus = true;
            trayButtonHeld = false;
            revealTimer.Interval = 40;
            return;
        }
        if (IsDesktop && !stopping && Ready && scene.HasPanel && !inDialog && !DockInteractionActive && !Capture)
        {
            if (BlocksGesturePanel(scene.State.Panel)) session?.DismissingPanel();
            Run(Command.Close);
        }
    }
}
