using Timer = System.Windows.Forms.Timer;

namespace Cove;

internal sealed partial class PreviewWindow
{
    // Each opening gets a new identity. A result arriving after F3, dismissal,
    // display changes or shutdown can never paint into the next panel.
    private sealed class QuickSession
    {
        internal readonly LocalMedia Media = new();
        internal OutputDevice[] Outputs = [];
        internal string[] BluetoothDevices = [];
        internal bool ReadingAudio, ReadingMedia, SendingMedia, ReadingBluetooth, ReadingLight, WritingLight;
        internal Func<int, bool>? WriteLight;
        internal string? Display;
        internal int? PendingLight;
        internal int Tick;
    }

    private QuickSession? quick;
    private Timer? quickTimer;
    private bool draggingLight;
    private bool ControlsOpen => !stopping && status != null && Ready && scene.State.Panel == Pane.Controls &&
        scene.State.Reveal.Target == 1;
    private bool Current(QuickSession s) => quick == s && ControlsOpen;

    private void SyncQuickControls()
    {
        if (!ControlsOpen)
        {
            if (quick != null)
            {
                quickTimer?.Stop();
                quick = null;
                scene.ForgetQuickDetails();
                if (draggingLight) { draggingLight = false; Capture = false; }
            }
            return;
        }
        if (quick != null) return;
        if (quickTimer == null)
        {
            quickTimer = new Timer { Interval = 2500 };
            quickTimer.Tick += (_, _) =>
            {
                if (!ControlsOpen || quick == null) { SyncQuickControls(); return; }
                if (Suspended) return;
                RefreshMedia(quick);
                if (++quick.Tick % 4 != 0) return;
                UpdateQuick(scene.Details, Quick.Load());
                RefreshOutputs(quick);
                RefreshBluetooth(quick);
                // DDC may block the monitor bus. Read once per opening, or
                // on a move to a different screen, never on an idle timer.
                if (quick.Display != Screen.FromControl(this).DeviceName) RefreshLight(quick);
            };
            MouseDown += LightDown;
            MouseMove += LightMove;
            MouseUp += LightUp;
            MouseCaptureChanged += (_, _) => { if (!Capture) draggingLight = false; };
            MouseWheel += (_, e) =>
            {
                if (quick != null && !Suspended && e.Delta != 0 && scene.BrightnessAt(e.Location) != null)
                    StepLight(Math.Sign(e.Delta) * 2);
            };
        }
        quick = new QuickSession();
        UpdateQuick(new(), Quick.Load());
        quickTimer.Start();
        RefreshMedia(quick);
        RefreshOutputs(quick);
        RefreshBluetooth(quick);
        RefreshLight(quick);
    }

    private void DisposeQuickControls()
    {
        quick = null;
        quickTimer?.Dispose();
        quickTimer = null;
    }

    private void UpdateQuick(QuickStatus details, QuickTile[]? tiles = null)
    {
        if (scene.SetQuick(details, tiles)) Redraw(scene.PanelDirty);
    }

    private async void RefreshOutputs(QuickSession s)
    {
        if (s.ReadingAudio) return;
        s.ReadingAudio = true;
        var outputs = await Task.Run(QuickDevices.Outputs);
        s.ReadingAudio = false;
        if (!Current(s)) return;
        s.Outputs = outputs;
        UpdateQuick(scene.Details with { Output = outputs.FirstOrDefault(d => d.Selected)?.Name });
    }

    private async void RefreshBluetooth(QuickSession s)
    {
        if (s.ReadingBluetooth || !scene.Tiles.Contains(QuickTile.Bluetooth)) return;
        s.ReadingBluetooth = true;
        var enabled = await Task.Run(QuickDevices.Bluetooth);
        if (!Current(s)) return;
        UpdateQuick(scene.Details with { Bluetooth = enabled, BluetoothDevice = enabled == true ? scene.Details.BluetoothDevice : null });
        s.BluetoothDevices = enabled == true ? await Task.Run(QuickDevices.ConnectedBluetooth) : [];
        s.ReadingBluetooth = false;
        if (Current(s)) UpdateQuick(scene.Details with { BluetoothDevice = s.BluetoothDevices.FirstOrDefault() });
    }

    private async void RefreshMedia(QuickSession s)
    {
        if (s.ReadingMedia || s.SendingMedia) return;
        s.ReadingMedia = true;
        var track = await s.Media.Read();
        s.ReadingMedia = false;
        if (Current(s) && !s.SendingMedia) UpdateQuick(scene.Details with { Track = track });
    }

    private async void SendMedia(QuickSession s, Command cmd)
    {
        if (s.SendingMedia) return;
        s.SendingMedia = true;
        bool ok = await s.Media.Send(cmd);
        s.SendingMedia = false;
        if (!Current(s)) return;
        if (!ok) Notice("播放器未响应，请在播放器中检查。");
        RefreshMedia(s);
    }

    private async void RefreshLight(QuickSession s)
    {
        if (s.ReadingLight || s.WritingLight || draggingLight) return;
        var screen = Screen.FromControl(this);
        string display = screen.DeviceName;
        s.ReadingLight = true;
        (int? Level, Func<int, bool>? Write) Read()
        {
            if (MonitorLight.IsInternal(display) && PanelLight.Read() is { } panel)
                return (panel.Level, level => MonitorLight.IsInternal(display) && panel.Write(level));
            if (MonitorLight.Read(display) is { } external) return (external.Level, external.Write);
            return (null, null);
        }
        var light = await Task.Run(Read);
        s.ReadingLight = false;
        if (!Current(s) || s.WritingLight || draggingLight || Screen.FromControl(this).DeviceName != display) return;
        s.WriteLight = light.Write;
        s.Display = display;
        UpdateQuick(scene.Details with { Brightness = light.Level });
    }

    private void LightDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || quick == null || Suspended ||
            scene.BrightnessAt(e.Location) is not int value) return;
        Capture = true;
        draggingLight = true;
        SetLight(quick, value);
    }

    private void LightMove(object? sender, MouseEventArgs e)
    {
        if (draggingLight && quick != null && !Suspended && scene.BrightnessAt(e.Location, true) is int value)
            SetLight(quick, value);
    }

    private void LightUp(object? sender, MouseEventArgs e)
    {
        if (!draggingLight) return;
        draggingLight = false;
        Capture = false;
    }

    private void StepLight(int amount)
    {
        if (quick != null && scene.Details.Brightness is int value) SetLight(quick, Math.Clamp(value + amount, 0, 100));
    }

    private async void SetLight(QuickSession s, int level)
    {
        if (s.WriteLight is not { } write || scene.Details.Brightness == level) return;
        if (s.Display != Screen.FromControl(this).DeviceName)
        {
            Notice("屏幕已切换，请重新打开快捷设置。");
            return;
        }
        UpdateQuick(scene.Details with { Brightness = level });
        s.PendingLight = level;
        if (s.WritingLight) return;
        s.WritingLight = true;
        // Coalesce pointer movement. WMI and DDC transactions are synchronous
        // and potentially slow, so keep only the last requested level.
        while (Current(s) && s.PendingLight is int target)
        {
            s.PendingLight = null;
            if (!await Task.Run(() => write(target)))
            {
                if (Current(s))
                {
                    s.WriteLight = null;
                    UpdateQuick(scene.Details with { Brightness = null });
                    Notice("显示器未接受亮度调整，可使用显示设置。");
                }
                break;
            }
            await Task.Delay(85);
        }
        s.WritingLight = false;
    }
}
