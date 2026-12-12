using System.IO;
using System.Runtime.InteropServices;
using Timer = System.Windows.Forms.Timer;

namespace Cove;

internal sealed partial class PreviewWindow
{
    private static string ArrangementPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cove", "dock.json");
    private static DockArrangement? sharedArrangement;
    private readonly Timer peekDelay = new() { Interval = 350 };
    private readonly Timer peekGrace = new() { Interval = 340 };
    private readonly Timer mergeDelay = new() { Interval = 520 };
    private string? pendingPeek, dragCandidate;
    private Point dragStart;
    private DockPreview? preview;
    private ContextMenuStrip? dockMenu;
    private nint beforeClick, hookWindow;
    private int shellMessage;
    private bool DockInteractionActive => preview != null || dockMenu != null ||
        dragCandidate != null || scene.DragSource != null || scene.FileTarget;

    [DllImport("user32")] private static extern bool RegisterShellHookWindow(nint handle);
    [DllImport("user32")] private static extern bool DeregisterShellHookWindow(nint handle);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);

    private void ConnectDock()
    {
        scene.Arrangement = sharedArrangement ??= DockArrangement.Load(ArrangementPath);
        AllowDrop = true;
        MouseMove += DockMove;
        MouseDown += DockDown;
        MouseUp += DockUp;
        MouseCaptureChanged += (_, _) => { if (!Capture) CancelDockDrag(); };
        MouseLeave += (_, _) => LeaveDockIcon();
        Resize += (_, _) => DismissDockInteraction();
        LocationChanged += (_, _) => CloseDockPreview();
        VisibleChanged += (_, _) => { if (!Visible) DismissDockInteraction(); };
        Deactivate += (_, _) => CloseDockPreview();
        DragEnter += FileOverDock;
        DragOver += FileOverDock;
        DragDrop += FileOntoDock;
        DragLeave += (_, _) => CancelDockDrag();
        peekGrace.Tick += (_, _) => CloseDockPreview();
        peekDelay.Tick += (_, _) =>
        {
            peekDelay.Stop();
            if (pendingPeek != null && !Suspended && !scene.HasPanel && !DockInteractionActive &&
                DockAt(PointToClient(Cursor.Position)) is { } app && pendingPeek == app.Key)
                ShowDockPreview(app);
            pendingPeek = null;
        };
        mergeDelay.Tick += (_, _) =>
        {
            mergeDelay.Stop();
            if (scene.DragSource == null || scene.DragTarget == null) return;
            scene.MergeTarget = true;
            Redraw(scene.DockDirty);
        };
        shellMessage = RegisterWindowMessage("SHELLHOOK");
        if (shellMessage != 0 && RegisterShellHookWindow(Handle)) hookWindow = Handle;
        HandleCreated += (_, _) =>
        {
            if (!stopping && shellMessage != 0 && RegisterShellHookWindow(Handle)) hookWindow = Handle;
        };
        HandleDestroyed += (_, _) => UnhookDock();
    }

    private void UnhookDock()
    {
        if (hookWindow != 0) DeregisterShellHookWindow(hookWindow);
        hookWindow = 0;
    }

    private void DisconnectDock()
    {
        UnhookDock();
        DismissDockInteraction();
        peekDelay.Dispose();
        peekGrace.Dispose();
        mergeDelay.Dispose();
    }

    private void DockMessage(ref Message message)
    {
        if (message.Msg == 0x21) beforeClick = RunningApps.ForegroundRoot; // WM_MOUSEACTIVATE
        if (hookWindow == 0 || message.Msg != shellMessage || !Ready || stopping) return;
        nint hwnd = message.LParam;
        bool changed = (int)message.WParam switch
        {
            0x8006 => scene.Apps.Any(app => app.Windows.Any(w => w.Handle == hwnd && !w.Active))
                && scene.Attention.Add(hwnd), // HSHELL_FLASH
            2 or 4 or 0x8004 => scene.Attention.Remove(hwnd), // destroyed or activated
            _ => false
        };
        if (changed && !Suspended) Redraw(scene.DockDirty);
    }

    private DockApp? DockAt(Point point)
    {
        if (!Ready || Suspended) return null;
        int index = scene.State.IndexAt(point.X / scene.Scale, point.Y / scene.Scale);
        return index < 0 ? null : scene.GetApp(scene.Hit(point));
    }

    private void DockDown(object? sender, MouseEventArgs e)
    {
        CloseDockPreview();
        dragStart = e.Location;
        dragCandidate = e.Button == MouseButtons.Left ? DockAt(e.Location)?.Key : null;
    }

    private void DockMove(object? sender, MouseEventArgs e)
    {
        if (!Ready || Suspended || draggingVolume || dockMenu != null || inDialog) return;
        var app = DockAt(e.Location);
        if (dragCandidate != null && e.Button.HasFlag(MouseButtons.Left))
        {
            var threshold = SystemInformation.DragSize;
            if (scene.DragSource == null && Math.Abs(e.X - dragStart.X) * 2 < threshold.Width &&
                Math.Abs(e.Y - dragStart.Y) * 2 < threshold.Height) return;
            scene.DragSource = dragCandidate;
            SetDockTarget(app?.Key == dragCandidate ? null : app?.Key, false);
            return;
        }
        if (scene.HasPanel || e.Button != MouseButtons.None || app == null || (!app.IsGroup && !app.Running))
        {
            LeaveDockIcon();
            return;
        }
        if (pendingPeek == app.Key || preview?.App.Key == app.Key) { peekGrace.Stop(); return; }
        CloseDockPreview();
        pendingPeek = app.Key;
        peekDelay.Start();
    }

    private void DockUp(object? sender, MouseEventArgs e)
    {
        beforeClick = 0;
        if (e.Button == MouseButtons.Left && scene.DragSource is { } source && DockAt(e.Location) is { } app &&
            app.Key == scene.DragTarget && scene.DockSlots.FirstOrDefault(a => a.Key == source) is { } moving &&
            scene.Arrangement.Move(scene.Apps, moving, app, scene.MergeTarget))
            SaveArrangement();
        CancelDockDrag();
    }

    private void SetDockTarget(string? key, bool file)
    {
        if (scene.DragTarget == key && scene.FileTarget == file) return;
        mergeDelay.Stop();
        scene.DragTarget = key;
        scene.FileTarget = file;
        scene.MergeTarget = false;
        if (key != null && !file) mergeDelay.Start();
        Redraw(scene.DockDirty);
    }

    private void CancelDockDrag()
    {
        dragCandidate = null;
        mergeDelay.Stop();
        if (scene.DragSource == null && !scene.FileTarget) return;
        if (scene.FileTarget) scene.State.Leave();
        scene.DragSource = scene.DragTarget = null;
        scene.MergeTarget = scene.FileTarget = false;
        if (!stopping && Ready) Redraw(scene.DockDirty);
    }

    private void SaveArrangement()
    {
        if (!scene.Arrangement.Save(ArrangementPath)) Notice("本次排序已生效，但无法保存到本机。");
        // All monitors share one UI thread. A gesture updates each host once.
        foreach (var host in Application.OpenForms.OfType<PreviewWindow>().ToArray())
        {
            if (host.stopping || !host.Ready || host.scene.Arrangement != scene.Arrangement) continue;
            host.nav = -1;
            host.CloseDockPreview();
            host.CancelDockDrag();
            var old = host.scene.DockDirty;
            host.scene.SetApps(host.scene.Apps, []);
            host.Redraw(Rectangle.Union(old, host.scene.DockDirty));
        }
    }

    private bool HandleDockClick(MouseEventArgs e)
    {
        if (!Ready || Suspended || draggingVolume || scene.DragSource != null) return true;
        var app = scene.GetApp(scene.Hit(e.Location));
        if (app == null || app.Key != pressedApp) return false;
        if (e.Button == MouseButtons.Middle)
        {
            if (!app.IsGroup) StartAnother(app);
            return true;
        }
        if (e.Button != MouseButtons.Left || ModifierKeys.HasFlag(Keys.Shift)) return false;
        SelectDockApp(app, DockAt(e.Location) != null);
        return true;
    }

    private void SelectDockApp(DockApp app, bool toggle)
    {
        if (app.IsGroup || app.Windows.Count > 1) { ShowDockPreview(app); return; }
        if (!app.Running) { if (app.Pin != null) Launch(app.Pin); return; }
        var window = app.Windows[0];
        if (toggle && (window.Handle == beforeClick || window.Handle == RunningApps.ForegroundRoot) &&
            RunningApps.Minimize(window)) feed?.Request();
        else SwitchWindow(window);
    }

    private void LeaveDockIcon()
    {
        peekDelay.Stop();
        pendingPeek = null;
        if (preview != null && !preview.Bounds.Contains(Cursor.Position) && !peekGrace.Enabled)
            peekGrace.Start();
    }

    private Point PreviewAnchor(DockApp app)
    {
        int index = Array.FindIndex(scene.DockSlots, slot => slot.Key == app.Key ||
            slot.Members.Any(member => member.Key == app.Key)) + 1;
        index = Math.Clamp(index, 0, scene.State.Count - 3);
        return PointToScreen(new((int)(scene.State.Center(index) * scene.Scale),
            (int)((scene.State.Dock.Top - 24 * scene.State.Density) * scene.Scale)));
    }

    private void ShowDockPreview(DockApp app)
    {
        CloseDockPreview();
        if (stopping || Suspended || (!app.IsGroup && !app.Running)) return;
        if (scene.HasPanel) Run(Command.Close);
        var cards = new DockPreview(scene, app, PreviewAnchor(app), (current, item) =>
        {
            CloseDockPreview();
            if (current.IsGroup) SelectDockApp(current.Members[item], false);
            else SwitchWindow(current.Windows[item]);
        }, window =>
        {
            if (!RunningApps.RequestClose(window)) Notice("窗口已关闭或暂时无法关闭。");
            feed?.Request();
        });
        cards.MouseEnter += (_, _) => peekGrace.Stop();
        cards.MouseLeave += (_, _) => { if (preview == cards) peekGrace.Start(); };
        preview = cards;
        scene.PreviewKey = app.Key;
        cards.Show(this);
        Redraw(scene.DockDirty);
    }

    private void ValidatePreview()
    {
        if (preview is not { } cards) return;
        var current = cards.App;
        var next = (current.IsGroup ? scene.DockSlots : scene.Apps).FirstOrDefault(a => a.Key == current.Key);
        if (next == null || (!next.IsGroup && !next.Running) ||
            !current.Members.Select(m => m.Key).SequenceEqual(next.Members.Select(m => m.Key)))
        {
            CloseDockPreview();
            return;
        }
        // Foreground changes reorder the Shell list. Keep surviving cards at
        // their original relative positions while the pointer is over them.
        static (nint, uint) Id(AppWindow window) => (window.Handle, window.OwnerProcess);
        var remaining = next.Windows.Select(Id).ToHashSet();
        var survivors = current.Windows.Where(w => remaining.Remove(Id(w))).ToList();
        if (remaining.Count == 0 && survivors.Count == current.Windows.Count) return;
        if (next.IsGroup) { CloseDockPreview(); return; }
        survivors.AddRange(next.Windows.Where(w => remaining.Contains(Id(w))));
        cards.UpdateWindows(next with { Windows = survivors }, PreviewAnchor(next));
        if (!cards.Bounds.Contains(Cursor.Position) && DockAt(PointToClient(Cursor.Position))?.Key != next.Key)
            peekGrace.Start();
    }

    private void CloseDockPreview()
    {
        peekDelay.Stop();
        peekGrace.Stop();
        pendingPeek = null;
        if (preview == null) return;
        var cards = preview;
        preview = null;
        scene.PreviewKey = null;
        cards.Dispose();
        if (!stopping && Ready) Redraw(scene.DockDirty);
    }

    private bool DismissDockInteraction()
    {
        bool wasActive = DockInteractionActive;
        CloseDockPreview();
        if (scene.DragSource != null) pressedApp = null;
        CancelDockDrag();
        dockMenu?.Close();
        return wasActive;
    }
}
