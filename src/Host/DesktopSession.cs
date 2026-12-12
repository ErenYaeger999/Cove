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
    internal SystemTray? SystemTray { get; private set; }
    private readonly List<PreviewWindow> windows = [];
    private readonly TaskbarLease taskbar = new();
    internal readonly DesktopComposition Composition = new();
    private readonly NotifyIcon tray = new();
    private readonly ContextMenuStrip menu = new();
    private readonly Timer displays = new() { Interval = 340 };
    private readonly Control dispatcher = new();
    private readonly Icon icon;
    private DesktopOptions options;
    private bool rebuilding, exiting;
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);

    internal static void Run(string? mode)
    {
        using var mutex = new Mutex(true, Instance, out bool fresh);
        if (!fresh)
        {
            if (mode != "--startup" && EventWaitHandle.TryOpenExisting(
                Instance + (mode switch { "--controls" => ".Controls", "--tray" => ".Tray", "--restore-taskbar" => ".Restore", _ => ".Settings" }), out var signal))
            {
                using (signal) signal.Set();
            }
            return;
        }
        try
        {
            TaskbarLease.Recover();
            if (mode == "--restore-taskbar")
            {
                var stored = DesktopOptions.Read(DesktopOptions.Location);
                if (stored.HideTaskbar) (stored with { HideTaskbar = false }).Write(DesktopOptions.Location);
                return;
            }
            using var app = new DesktopSession(mode);
            Application.Run(app);
        }
        finally { mutex.ReleaseMutex(); }
    }

    private DesktopSession(string? mode)
    {
        var stored = DesktopOptions.Read(DesktopOptions.Location);
        options = stored with
        {
            Desktop = mode switch { "--desktop" => true, "--preview" => false, _ => stored.Desktop },
            StartOnLogin = DesktopOptions.StartupConfigured()
        };
        _ = dispatcher.Handle;
        mediaTimer.Tick += (_, _) => ReadMedia();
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
        menu.Items.Add(new ToolStripSeparator());
        var toggle = menu.Items.Add("", null, (_, _) => Change(Command.DesktopMode, null));
        menu.Opening += (_, _) => toggle.Text = options.Desktop ? "切换到窗口预览" : "切换到独立桌面";
        menu.Items.Add("退出 Cove", null, (_, _) => ExitThread());
        tray.Visible = true;
        displays.Tick += (_, _) => { displays.Stop(); if (options.Desktop) Rebuild(checkOnly: true); };
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
        SystemEvents.PowerModeChanged += PowerChanged;
        settingsWatch = Watch(activate, Command.Settings);
        controlsWatch = Watch(controls, Command.Network);
        trayWatch = Watch(trayOpen, Command.Tray);
        restoreWatch = ThreadPool.RegisterWaitForSingleObject(restore, (_, _) => Post(() =>
        {
            if (options.HideTaskbar) Change(Command.TaskbarHide, null);
        }), null, -1, false);
        UpdateLease();
        Rebuild();
        if (mode == "--controls") Post(() => Open(Command.Network));
        if (mode == "--tray") Post(() => Open(Command.Tray));
    }

    private void UpdateLease()
    {
        if (!options.Desktop || !options.HideTaskbar)
        {
            StopSystemTray();
            taskbar.Dispose();
        }
        else if (!taskbar.Acquire(options.AllScreens))
        {
            StopSystemTray();
            options = options with { HideTaskbar = false };
            Warning("未能确认恢复机制或自动隐藏状态，已保留系统任务栏。");
        }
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

    private void DisplayChanged(object? sender, EventArgs e) => Post(() => { displays.Stop(); displays.Start(); });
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
            CloseWindows();
            if (options.Desktop && options.HideTaskbar)
                SystemTray ??= new SystemTray(Post, (items, header) =>
                {
                    foreach (var view in windows) view.ReceiveTray(items, header);
                }, () =>
                {
                    if (!options.HideTaskbar) return;
                    StopSystemTray();
                    taskbar.Dispose();
                    options = options with { HideTaskbar = false };
                    Rebuild();
                    Warning("未能启动托盘，已为本次运行恢复 Windows 任务栏。");
                });
            foreach (var screen in layout)
            {
                var window = new PreviewWindow(this, options, screen.Display, screen.Area);
                window.FormClosed += (_, _) => { if (!rebuilding && !exiting) Post(ExitThread); };
                windows.Add(window);
                window.Show();
                window.ReceiveMedia(CurrentTrack);
                if (SystemTray != null) window.ReceiveTray(SystemTray.Items, true);
            }
            SyncMedia();
            if (reopen) Open(Command.Desktop);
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

    private void Open(Command command)
    {
        if (command == Command.Tray && SystemTray == null) command = Command.Desktop;
        var owner = windows.FirstOrDefault(w => w.Bounds.Contains(Cursor.Position)) ?? windows.FirstOrDefault();
        owner?.OpenFromTray(command);
    }

    internal void Change(Command command, PreviewWindow? source)
    {
        if (command == Command.Exit) { Post(ExitThread); return; }
        if (command == Command.StartOnLogin && !DesktopOptions.SetStartup(!options.StartOnLogin))
        {
            Warning("未能修改登录启动设置。");
            return;
        }
        var next = command switch
        {
            Command.DesktopMode => options with { Desktop = !options.Desktop },
            Command.DockAutoHide => options with { DockAutoHide = !options.DockAutoHide },
            Command.AllScreens => options with { AllScreens = !options.AllScreens },
            Command.TaskbarHide => options with { HideTaskbar = !options.HideTaskbar },
            Command.StartOnLogin => options with { StartOnLogin = !options.StartOnLogin },
            _ => source?.CaptureOptions(options) ?? options
        };
        if (next == options) return;
        bool rebuild = next.Desktop != options.Desktop || (next.Desktop &&
            (next.AllScreens != options.AllScreens || next.HideTaskbar != options.HideTaskbar));
        bool reload = next.WallpaperPath != options.WallpaperPath;
        bool resize = next.DockAutoHide != options.DockAutoHide || next.MenuBar != options.MenuBar ||
            next.SizeMode != options.SizeMode;
        options = next;
        if (rebuild) UpdateLease();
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
        tray.Visible = false;
        StopSystemTray();
        ClearLayout();
        taskbar.Dispose();
        CloseWindows();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            exiting = true;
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
