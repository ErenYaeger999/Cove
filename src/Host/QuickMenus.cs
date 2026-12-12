using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Cove;

internal sealed partial class PreviewWindow
{
    private bool HandleQuickCommand(Command cmd)
    {
        if (Scene.IsTransport(cmd))
        {
            session?.SendMedia(this, cmd);
            return true;
        }
        if (quick == null || !ControlsOpen) return false;
        switch (cmd)
        {
            case Quick.Edit: EditTiles(); break;
            case Quick.Devices: OutputMenu(quick); break;
            case Quick.Mixer: MixerMenu(); break;
            case Quick.Dim: StepLight(-5); break;
            case Quick.Brighten: StepLight(5); break;
            case Command.SystemNetwork: NetworkMenu(); break;
            case Quick.Bluetooth: BluetoothMenu(quick); break;
            case Quick.Display: OpenQuickSettings("display"); break;
            case Quick.NightLight: OpenQuickSettings("nightlight"); break;
            case Quick.Notifications: OpenQuickSettings("notifications"); break;
            case Quick.Hotspot: OpenQuickSettings("network-mobilehotspot"); break;
            case Quick.Accessibility: OpenQuickSettings("easeofaccess"); break;
            default: return false;
        }
        return true;
    }

    private void OpenQuickSettings(string page)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:" + page) { UseShellExecute = true })?.Dispose();
            Run(Command.Close);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        { Notice("Windows 未能打开此设置。"); }
    }

    private void EditTiles()
    {
        void Apply(QuickTile[] tiles)
        {
            if (!Quick.Save(tiles)) { Notice("未能保存快捷设置，请检查本地目录权限。"); return; }
            UpdateQuick(scene.Details, tiles);
            if (quick != null) RefreshBluetooth(quick);
        }
        var menu = new ContextMenuStrip();
        menu.Items.Add("选择位置，再替换或交换按钮").Enabled = false;
        menu.Items.Add(new ToolStripSeparator());
        var current = scene.Tiles;
        for (int i = 0; i < current.Length; i++)
        {
            int slot = i;
            var parent = new ToolStripMenuItem($"{slot + 1}    {Quick.Item(current[slot]).Label}");
            foreach (var candidate in Enum.GetValues<QuickTile>())
            {
                int old = Array.IndexOf(current, candidate);
                string text = Quick.Item(candidate).Label;
                if (old >= 0 && old != slot) text += $"   ·   与位置 {old + 1} 交换";
                parent.DropDownItems.Add(new ToolStripMenuItem(text, null,
                    (_, _) => Apply(Quick.Replace(current, slot, candidate)))
                { Checked = old == slot, Enabled = old != slot });
            }
            menu.Items.Add(parent);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("恢复默认布局", null, (_, _) => Apply(Quick.Defaults));
        ShowMenu(menu, scene.QuickAnchor(Quick.Edit));
    }

    private void NetworkMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("显示可用网络…", null, (_, _) =>
        {
            try
            {
                using var key = Registry.ClassesRoot.OpenSubKey(@"ms-availablenetworks\shell\open\command");
                if (key != null)
                {
                    Process.Start(new ProcessStartInfo("ms-availablenetworks:") { UseShellExecute = true })?.Dispose();
                    Run(Command.Close);
                    return;
                }
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException
                or UnauthorizedAccessException or System.Security.SecurityException)
            { }
            OpenQuickSettings("network-wifi");
        });
        menu.Items.Add("Wi-Fi 设置…", null, (_, _) => OpenQuickSettings("network-wifi"));
        menu.Items.Add("以太网…", null, (_, _) => OpenQuickSettings("network-ethernet"));
        menu.Items.Add("网络和 Internet 设置…", null, (_, _) => OpenQuickSettings("network-status"));
        ShowMenu(menu, scene.QuickAnchor(Command.SystemNetwork));
    }

    private static string MenuText(string name) => (name.Length > 56 ? name[..55] + "…" : name).Replace("&", "&&");

    private void BluetoothMenu(QuickSession s)
    {
        var menu = new ContextMenuStrip();
        foreach (var connected in s.BluetoothDevices)
            menu.Items.Add(MenuText(connected) + "   ·   已连接").Enabled = false;
        if (s.BluetoothDevices.Length > 0) menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("添加设备…", null, (_, _) =>
        {
            string wizard = Path.Combine(Environment.SystemDirectory, "DevicePairingWizard.exe");
            try
            {
                Process.Start(new ProcessStartInfo(wizard) { UseShellExecute = true })?.Dispose();
                Run(Command.Close);
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            { OpenQuickSettings("bluetooth"); }
        });
        menu.Items.Add("连接或断开设备…", null, (_, _) => OpenQuickSettings("bluetooth"));
        ShowMenu(menu, scene.QuickAnchor(Quick.Bluetooth));
    }

    private void OutputMenu(QuickSession s)
    {
        var menu = new ContextMenuStrip();
        if (s.Outputs.Length == 0) menu.Items.Add(s.Audio.Reading ? "正在读取输出设备…" : "未检测到输出设备").Enabled = false;
        foreach (var output in s.Outputs)
        {
            string role = output.Console == output.Multimedia ? "" : output.Console ? "  ·  系统" : "  ·  媒体";
            menu.Items.Add(new ToolStripMenuItem(MenuText(output.Name) + role, null, async (_, _) =>
            {
                if (!Current(s)) return;
                var result = await Task.Run(() => QuickDevices.SelectOutput(output));
                if (!Current(s)) return;
                if (result == OutputChange.Partial) Notice("系统和媒体输出尚未统一，请再次选择设备重试。");
                else if (result == OutputChange.Failed) Notice("无法切换默认输出，请使用声音设置。");
                RefreshOutputs(s);
                RefreshStatus();
            })
            { Checked = output.Selected });
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("声音设置…", null, (_, _) => OpenQuickSettings("sound"));
        ShowMenu(menu, scene.QuickAnchor(Quick.Devices));
    }

    private void MixerMenu()
    {
        var apps = SystemStatus.Mixers();
        var menu = new ContextMenuStrip();
        menu.Disposed += (_, _) => { foreach (var app in apps) app.Dispose(); };
        if (apps.Length == 0) menu.Items.Add("当前设备没有可调节的应用").Enabled = false;
        foreach (var app in apps)
        {
            var item = new ToolStripMenuItem();
            var mute = new ToolStripMenuItem("静音") { Checked = app.Muted };
            var slider = new TrackBar
            {
                Maximum = 100,
                Value = app.Level,
                SmallChange = 1,
                LargeChange = 5,
                Width = LogicalToDeviceUnits(200),
                TickStyle = TickStyle.None,
                AccessibleName = app.Name + " 音量"
            };
            void Label() => item.Text = $"{MenuText(app.Name)}   ·   " + (mute.Checked ? "已静音" : $"{slider.Value}%");
            Label();
            void Failed()
            {
                menu.Close();
                Notice("应用音频会话已变化，请重新打开混音。");
            }
            slider.Scroll += (_, _) =>
            {
                if (!app.SetLevel(slider.Value)) { Failed(); return; }
                Label();
            };
            mute.Click += (_, _) =>
            {
                if (!app.SetMute(!mute.Checked)) { Failed(); return; }
                mute.Checked = !mute.Checked;
                Label();
            };
            item.DropDownItems.Add(new ToolStripControlHost(slider));
            item.DropDownItems.Add(mute);
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Windows 音量混合器…", null, (_, _) => OpenQuickSettings("apps-volume"));
        ShowMenu(menu, scene.QuickAnchor(Quick.Mixer));
    }
}
