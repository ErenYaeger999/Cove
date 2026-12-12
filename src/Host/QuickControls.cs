using Timer = System.Windows.Forms.Timer;

namespace Cove;

internal sealed partial class PreviewWindow
{
    // Each opening gets a new identity. A result arriving after F3, dismissal,
    // display changes or shutdown can never paint into the next panel.
    private sealed class QuickSession
    {
        internal OutputDevice[] Outputs = [];
        internal string[] BluetoothDevices = [];
        internal readonly OutputRefresh Audio = new();
        internal int OutputRevision;
        internal bool ReadingBluetooth, ReadingLight;
        internal Task<bool>? WritingLight;
        internal LightWriter? WriteLight;
        internal string? Display;
    }

    private QuickSession? quick;
    private static readonly BrightnessWrites lightWrites = new();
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
                session?.SyncMedia();
                if (draggingLight) { draggingLight = false; Capture = false; }
            }
            return;
        }
        if (quick != null) return;
        if (quickTimer == null)
        {
            quickTimer = new Timer { Interval = 10000 };
            quickTimer.Tick += (_, _) =>
            {
                if (!ControlsOpen || quick == null) { SyncQuickControls(); return; }
                if (Suspended) return;
                UpdateQuick(scene.Details, Quick.Load());
                if (!quick.Audio.Reading) RefreshOutputs(quick);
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
        UpdateQuick(new(Track: session?.CurrentTrack), Quick.Load());
        quickTimer.Start();
        session?.SyncMedia();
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
        if (!Current(s)) return;
        s.OutputRevision = status!.OutputRevision;
        if (!s.Audio.Begin()) return;
        do
        {
            var outputs = await Task.Run(QuickDevices.Outputs);
            if (!Current(s)) return;
            if (!s.Audio.Complete()) continue;
            s.Outputs = outputs;
            UpdateQuick(scene.Details with { Output = outputs.FirstOrDefault(d => d.Selected)?.Name });
            return;
        } while (s.Audio.Reading);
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

    private async void RefreshLight(QuickSession s)
    {
        if (s.ReadingLight || s.WritingLight != null || draggingLight) return;
        var screen = Screen.FromControl(this);
        string display = screen.DeviceName;
        s.ReadingLight = true;
        (int? Level, LightWriter? Write) Read()
        {
            if (MonitorLight.IsInternal(display) && PanelLight.Read() is { } panel)
                return (panel.Level, new(display, "WMI:" + panel.Instance,
                    level => MonitorLight.IsInternal(display) && panel.Write(level)));
            if (MonitorLight.Read(display) is { DevicePath: { } id } external)
                return (external.Level, new(display, "DDC:" + id, external.Write));
            return (null, null);
        }
        await lightWrites.BeforeRead(display);
        if (!Current(s)) return;
        var light = await Task.Run(Read);
        s.ReadingLight = false;
        if (!Current(s) || s.WritingLight != null || draggingLight || Screen.FromControl(this).DeviceName != display) return;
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
        if (!draggingLight || e.Button != MouseButtons.Left) return;
        LightMove(sender, e);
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
        var pending = lightWrites.Submit(write, level);
        if (s.WritingLight == pending) return;
        s.WritingLight = pending;
        bool ok = await pending;
        if (s.WritingLight != pending) return;
        s.WritingLight = null;
        if (ok || !Current(s) || s.WriteLight != write) return;
        s.WriteLight = null;
        UpdateQuick(scene.Details with { Brightness = null });
        Notice("显示器未接受亮度调整，可使用显示设置。");
    }
}
