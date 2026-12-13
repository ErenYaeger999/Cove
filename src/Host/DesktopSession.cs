using Microsoft.Win32;
using System.Runtime.InteropServices;
using Timer = System.Windows.Forms.Timer;

namespace Cove;

// One message loop, one tray exit and one settings owner for all displays.
internal sealed partial class DesktopSession : ApplicationContext
{
    private const string Instance = @"Local\Cove.Desktop.0";
    private readonly EventWaitHandle activate = new(false, EventResetMode.AutoReset, Instance + ".Settings");
    private readonly EventWaitHandle controls = new(false, EventResetMode.AutoReset, Instance + ".Controls");
    private readonly EventWaitHandle trayOpen = new(false, EventResetMode.AutoReset, Instance + ".Tray");
    private readonly EventWaitHandle restore = new(false, EventResetMode.AutoReset, Instance + ".Restore");
    private readonly RegisteredWaitHandle settingsWatch, controlsWatch, restoreWatch, trayWatch;
    private readonly CancellationTokenSource shutdown = new();
    internal SystemTray? SystemTray { get; private set; }
    private readonly List<PreviewWindow> windows = [];
    private readonly TaskbarLease taskbar;
    internal UpdateMonitor Updates { get; }
    internal readonly DesktopComposition Composition = new();
    private readonly NotifyIcon tray = new();
    private readonly ContextMenuStrip menu = new();
    private readonly Timer displays = new() { Interval = 340 };
    private readonly Control dispatcher = new();
    private readonly Icon icon;
    private DesktopOptions options;
    private Command? pendingOpen;
    private bool rebuilding, exiting, disposed;
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);

    internal static int Run(string? mode)
    {
        using var mutex = new Mutex(true, Instance, out bool fresh);
        if (!fresh)
        {
            if (mode is "--restore-taskbar" or "--quit")
                return SessionControl.Report(SessionControl.Request(SessionControl.Name, mode == "--quit").GetAwaiter().GetResult());
            if (mode != "--startup" && EventWaitHandle.TryOpenExisting(
                Instance + (mode switch { "--controls" => ".Controls", "--tray" => ".Tray", _ => ".Settings" }), out var signal))
            {
                using (signal) signal.Set();
            }
            return 0;
        }
        try
        {
            if (mode == "--quit")
                return SessionControl.Report(TaskbarLease.Released() ? SessionControl.Result.Success : SessionControl.Result.RestoreFailed);
            if (mode == "--restore-taskbar")
                return SessionControl.Report(SessionControl.RestoreTaskbar(TaskbarLease.Recover, DesktopOptions.Location));
            if (mode == "--startup")
            {
                LoginReadiness.Log("waiting for Explorer");
                if (!LoginReadiness.WaitForShell(() => TrayBridge.ExplorerTray() != 0, Thread.Sleep))
                    LoginReadiness.Log("Explorer timeout, continuing startup");
            }
            bool recovered = TaskbarLease.Recover();
            if (!FirstRun.TryBegin(ref mode)) return 0;
            using var app = new DesktopSession(mode);
            if (!recovered) app.Warning("未能确认上次的任务栏状态已恢复，请检查恢复记录。");
            Application.Run(app);
            return 0;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private DesktopSession(string? mode)
    {
        taskbar = new TaskbarLease(Post, () => TaskbarFailed("任务栏守护进程意外退出"));
        var stored = DesktopOptions.Read(DesktopOptions.Location);
        options = stored with
        {
            Desktop = mode switch { "--desktop" => true, "--preview" => false, _ => stored.Desktop },
            StartOnLogin = DesktopOptions.StartupConfigured(stored.StartOnLogin)
        };
        _ = dispatcher.Handle;
        Updates = new UpdateMonitor(state =>
        {
            if (exiting) return;
            foreach (var window in windows) window.ReceiveUpdate(state);
        });
        mediaTimer.Tick += (_, _) => ReadMedia();
        cornerTimer.Tick += (_, _) => CheckCorner();
        Composition.EffectsChanged += () => Post(() =>
        {
            foreach (var window in windows) window.SyncBackdrop();
        });
        using var art = Artwork.Make(7, 32);
        nint pointer = art.GetHicon();
        try { icon = (Icon)Icon.FromHandle(pointer).Clone(); }
        finally { DestroyIcon(pointer); }
        tray.Icon = icon;
        tray.Text = "Cove · 桌面设置";
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Open(Command.Settings); };
        menu.Items.Add("桌面设置", null, (_, _) => Open(Command.Settings));
        menu.Items.Add("快捷设置", null, (_, _) => Open(Command.Volume));
        menu.Items.Add("更换壁纸…", null, (_, _) => Open(Command.Open));
        menu.Items.Add("检查更新…", null, (_, _) => Open(Command.CheckNow));
        PowerMenu.AddSubmenu(menu.Items, RequestPower);
        menu.Items.Add(new ToolStripSeparator());
        var toggle = menu.Items.Add("", null, (_, _) => Change(Command.DesktopMode, null));
        menu.Opening += (_, _) => toggle.Text = options.Desktop ? "切换到窗口预览" : "切换到独立桌面";
        menu.Closed += (_, _) => DismissingPanel();
        menu.Items.Add("退出 Cove", null, (_, _) => ExitThread());
        tray.Visible = true;
        displays.Tick += (_, _) => { displays.Stop(); if (options.Desktop) Rebuild(checkOnly: true); };
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
        SystemEvents.PowerModeChanged += PowerChanged;
        settingsWatch = Watch(activate, Command.Settings);
        controlsWatch = Watch(controls, Command.Network);
        trayWatch = Watch(trayOpen, Command.Tray);
        // Continue to accept the old signal from earlier portable builds.
        restoreWatch = ThreadPool.RegisterWaitForSingleObject(restore, (_, _) => Post(() => RestoreTaskbar()), null, -1, false);
        Post(() => _ = SessionControl.Listen(SessionControl.Name, RestoreTaskbar, ExitThread, shutdown.Token));
        pendingOpen = mode switch { "--controls" => Command.Network, "--tray" => Command.Tray, _ => null };
        SyncGestures();
        Rebuild();
        if (mode == "--startup") Post(() => LoginReadiness.Log("message loop ready"));
        Updates.Configure(options.AutoCheckUpdates, startup: true);
    }

    private SessionControl.Result RestoreTaskbar()
    {
        bool rebuild = options.Desktop && (options.HideTaskbar || SystemTray != null);
        options = options with { HideTaskbar = false };
        StopSystemTray();
        var result = SessionControl.RestoreTaskbar(() => taskbar.Release() && TaskbarLease.Recover(), DesktopOptions.Location);
        if (rebuild) Rebuild();
        else foreach (var window in windows) window.UpdateOptions(options, false);
        if (result != SessionControl.Result.Success) Warning("任务栏恢复或偏好保存失败，请检查 Windows 任务栏和配置。");
        return result;
    }

    // Form.Show posts OnShown. Do not hide Explorer until every target
    // has actually submitted its first layered frame, including on login.
    internal void SurfaceReady(PreviewWindow window) => Post(() =>
    {
        if (!options.Desktop || !options.HideTaskbar || SystemTray != null ||
            !windows.Contains(window) || !windows.TrueForAll(view => view.Presented)) return;
        if (!taskbar.Acquire(options.AllScreens))
        {
            TaskbarFailed("无法安全接管系统任务栏");
            return;
        }
        SystemTray = new SystemTray(Post, (items, header) =>
        {
            foreach (var view in windows) view.ReceiveTray(items, header);
        }, () => TaskbarFailed("未能启动托盘"));
        // The hidden bar may still reserve part of the bottom edge.
        Rebuild(checkOnly: true);
        FlushPendingOpen();
    });

    private void TaskbarFailed(string reason)
    {
        if (exiting || !options.Desktop || !options.HideTaskbar) return;
        options = options with { HideTaskbar = false };
        StopSystemTray();
        bool restored = taskbar.Release();
        Rebuild();
        Warning(restored ? $"{reason}，已为本次运行恢复 Windows 任务栏。"
            : $"{reason}，任务栏恢复尚未确认。请运行 Cove.exe --restore-taskbar 重试。");
    }

    private void StopSystemTray()
    {
        if (SystemTray == null) return;
        if (!exiting)
            foreach (var window in windows) window.ReceiveTray([], true);
        SystemTray.Dispose();
        SystemTray = null;
    }

    private void Warning(string message) => tray.ShowBalloonTip(3500, "Cove", message, ToolTipIcon.Info);

    private RegisteredWaitHandle Watch(EventWaitHandle handle, Command command) =>
        ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => Post(() => Open(command)), null, -1, false);

    private void Post(Action action)
    {
        if (exiting) return;
        try { dispatcher.BeginInvoke(new Action(() => { if (!exiting) action(); })); }
        catch (InvalidOperationException) { }
    }

    private void DisplayChanged(object? sender, EventArgs e) => Post(() =>
    {
        ResetCorner();
        foreach (var bars in edges.Values) bars.DeferForDisplayChange();
        displays.Stop();
        displays.Start();
    });
    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) DisplayChanged(sender, e);
    }

    internal void CheckDisplays()
    {
        if (!exiting && !displays.Enabled) displays.Start();
    }

    private void Rebuild(bool reopen = false, bool checkOnly = false)
    {
        if (rebuilding || exiting) return;
        rebuilding = true;
        try
        {
            var layout = UpdateLayout();
            if (checkOnly && lastLayout.SequenceEqual(layout)) return;
            lastLayout = layout;
            ResetCorner();
            CloseWindows();
            foreach (var screen in layout)
            {
                var window = new PreviewWindow(this, options, screen.Display, screen.Area);
                window.FormClosed += (_, _) => { if (!rebuilding && !exiting) Post(ExitThread); };
                windows.Add(window);
                window.Show();
                window.ReceiveUpdate(Updates.Status);
                window.ReceiveMedia(CurrentTrack);
                if (SystemTray != null) window.ReceiveTray(SystemTray.Items, true);
            }
            SyncMedia();
            if (reopen) pendingOpen = Command.Desktop;
            FlushPendingOpen();
            if (options.Desktop) CheckDisplays();
        }
        finally { rebuilding = false; }
    }

    private void CloseWindows()
    {
        foreach (var window in windows)
        {
            if (!window.IsDisposed) window.Close();
            if (!window.IsDisposed) window.Dispose();
        }
        windows.Clear();
    }

    // The first layout may still need to expand into the Windows taskbar
    // strip. Open the requested panel only on the final set of windows.
    private void FlushPendingOpen()
    {
        if (pendingOpen is not { } command || (options.Desktop && options.HideTaskbar && SystemTray == null)) return;
        pendingOpen = null;
        Post(() => Open(command));
    }

    private void Open(Command command)
    {
        if (command == Command.Tray && SystemTray == null) command = Command.Desktop;
        var owner = windows.FirstOrDefault(w => !w.GameActive && w.Bounds.Contains(Cursor.Position))
            ?? windows.FirstOrDefault(w => !w.GameActive);
        owner?.OpenFromTray(command);
    }

    internal static DesktopOptions FallbackOptions(DesktopOptions current, bool belongsToLayout) =>
        current.Desktop && belongsToLayout ? current with { Desktop = false } : current;

    internal void SurfaceFailed(PreviewWindow window) => Post(() =>
    {
        // Multiple displays may fail the same frame. Never interpret a second
        // failure as a request to re-enable the desktop or accept a stale host.
        var next = FallbackOptions(options, windows.Contains(window));
        if (next != options) ApplyChange(next, Command.DesktopMode, null);
    });

    internal void Change(Command command, PreviewWindow? source)
    {
        if (command == Command.Exit) { Post(ExitThread); return; }
        if (command == Command.StartOnLogin && !DesktopOptions.SetStartup(!options.StartOnLogin))
        {
            Warning("未能修改登录启动设置，请检查 Windows 设置 → 应用 → 启动。");
            return;
        }
        var next = command switch
        {
            Command.DesktopMode => options with { Desktop = !options.Desktop },
            Command.DockAutoHide => options with { DockAutoHide = !options.DockAutoHide },
            Command.AllScreens => options with { AllScreens = !options.AllScreens },
            Command.TaskbarHide => options with { HideTaskbar = !options.HideTaskbar },
            Command.StartOnLogin => options with { StartOnLogin = !options.StartOnLogin },
            Command.AutoCheck => options with { AutoCheckUpdates = !options.AutoCheckUpdates },
            Command.ClickToShowDesktop => options with { ClickToShowDesktop = !options.ClickToShowDesktop },
            Command.TaskViewHotCorner => options with { TaskViewHotCorner = !options.TaskViewHotCorner },
            _ => source?.CaptureOptions(options) ?? options
        };
        ApplyChange(next, command, source);
        if (command == Command.AutoCheck) Updates.Configure(options.AutoCheckUpdates);
    }

    private void ApplyChange(DesktopOptions next, Command command, PreviewWindow? source)
    {
        if (next == options) return;
        bool rebuild = next.Desktop != options.Desktop || (next.Desktop &&
            (next.AllScreens != options.AllScreens || next.HideTaskbar != options.HideTaskbar));
        bool reload = next.WallpaperPath != options.WallpaperPath;
        bool resize = next.DockAutoHide != options.DockAutoHide || next.MenuBar != options.MenuBar ||
            next.SizeMode != options.SizeMode;
        options = next;
        if (rebuild)
        {
            StopSystemTray();
            if (!taskbar.Release()) Warning("未能确认系统任务栏已恢复，请稍后再试。");
        }
        SyncGestures();
        if (!options.Write(DesktopOptions.Location)) Warning("无法保存设置，本次更改仅在本次运行生效。");
        if (rebuild) Post(() => Rebuild(source != null));
        else
        {
            foreach (var window in windows) window.UpdateOptions(options, reload && window != source);
            if (command == Command.MenuBar) SyncMedia();
            if (resize && options.Desktop) Post(() =>
            {
                // Explorer can publish the secondary monitor's new work area
                // one message later. Apply the lease now and measure after debounce.
                UpdateLayout();
                CheckDisplays();
            });
        }
    }

    protected override void ExitThreadCore()
    {
        if (exiting) return;
        exiting = true;
        shutdown.Cancel();
        StopGestures();
        tray.Visible = false;
        StopSystemTray();
        ClearLayout();
        taskbar.Dispose();
        CloseWindows();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            exiting = true;
            shutdown.Cancel();
            shutdown.Dispose();
            StopGestures();
            cornerTimer.Dispose();
            Updates.Dispose();
            SystemEvents.DisplaySettingsChanged -= DisplayChanged;
            SystemEvents.PowerModeChanged -= PowerChanged;
            settingsWatch.Unregister(null);
            mediaTimer.Dispose();
            media?.Dispose();
            media = null;
            controlsWatch.Unregister(null);
            trayWatch.Unregister(null);
            restoreWatch.Unregister(null);
            activate.Dispose();
            controls.Dispose();
            trayOpen.Dispose();
            restore.Dispose();
            StopSystemTray();
            ClearLayout();
            displays.Dispose();
            taskbar.Dispose();
            CloseWindows();
            Composition.Dispose();
            tray.Dispose();
            menu.Dispose();
            icon.Dispose();
            dispatcher.Dispose();
        }
        base.Dispose(disposing);
    }
}
