using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Timer = System.Windows.Forms.Timer;

namespace Cove;

// Lives on the desktop UI thread. Bitmap ownership never passes to the views.
// Changes from the shell thread are batched; an idle tray has no update timer.
internal sealed class SystemTray : IDisposable
{
    private sealed class Entry(TrayBridge.Update m, string key, string label)
    {
        internal readonly string Id = Guid.NewGuid().ToString("N"), Key = key;
        internal readonly string Label = label;
        internal readonly uint Pid = m.Pid;
        internal readonly nint Window = m.Window;
        internal readonly uint Uid = m.Uid;
        internal uint Callback, Version;
        internal bool Hidden;
        internal string Text = "";
        internal Bitmap? Image;
        internal TrayTone Tone;
        internal bool Alive => TrayBridge.Owner(Window) == Pid;
    }

    private readonly Dictionary<string, Entry> entries = [];
    private readonly TrayLayout layout = TrayLayout.Load();
    private readonly Timer timer = new() { Interval = 100 };
    private readonly TrayBridge bridge;
    private readonly Action<IReadOnlyList<TrayItem>, bool> publish;
    private bool disposed;
    internal IReadOnlyList<TrayItem> Items { get; private set; } = [];
    internal bool HasPins => layout.HasPins;

    internal SystemTray(Action<Action> post, Action<IReadOnlyList<TrayItem>, bool> publish, Action unavailable)
    {
        this.publish = publish;
        timer.Tick += (_, _) => Refresh();
        bridge = new TrayBridge(() => post(() =>
        {
            if (!disposed && !timer.Enabled) timer.Start();
        }), () => post(() => { if (!disposed) unavailable(); }));
    }

    private static string Registration(TrayBridge.Update m) => m.Guid == Guid.Empty
        ? $"{m.Pid}:{m.Window}:{m.Uid}" : m.Guid.ToString("N");

    private Entry Create(TrayBridge.Update m)
    {
        var (path, appId) = RunningApps.Identity(m.Pid);
        string name = Path.GetFileNameWithoutExtension(path) ?? "后台应用";
        string label = name.ToLowerInvariant() switch
        {
            "thunder" => "迅雷", "cloudmusic" => "网易云音乐", "clash-verge" => "Clash Verge",
            "wechat" or "weixin" => "微信", "gameviewer" => "网易UU远程",
            "hpaudioswitch" => "HP 音频", "flow.launcher" => "Flow", "quarkclouddrive" => "夸克网盘",
            "explorer" => "", _ => name
        };
        // Use GUID where available. Do not persist HWNDs, PIDs, paths or status text.
        string source = m.Guid != Guid.Empty ? m.Guid.ToString("N")
            : $"{(appId ?? path ?? name).ToUpperInvariant()}|{m.Uid}";
        string root = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..32];
        string key = root;
        for (int i = 2; entries.Values.Any(e => e.Key == key); i++) key = $"{root}-{i}";
        return new Entry(m, key, label);
    }

    // Sample once when pixels arrive, never in the animation or hover loop.
    internal static TrayTone Inspect(Bitmap image)
    {
        int n = 0, pale = 0, dark = 0;
        for (int y = 0; y < image.Height; y += Math.Max(1, image.Height / 24))
            for (int x = 0; x < image.Width; x += Math.Max(1, image.Width / 24))
            {
                var pixel = image.GetPixel(x, y);
                if (pixel.A < 50) continue;
                n++;
                if (Math.Min(pixel.R, Math.Min(pixel.G, pixel.B)) > 195) pale++;
                if (Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)) < 90) dark++;
            }
        if (n == 0) return TrayTone.Empty;
        if (pale > n * .8) return TrayTone.Pale;
        return dark > n * .8 ? TrayTone.Dark : TrayTone.Color;
    }

    internal void Refresh()
    {
        if (disposed) return;
        timer.Stop();
        bool changed = false;
        List<Bitmap>? retired = null;
        void Retire(Bitmap? image)
        {
            if (image != null) (retired ??= []).Add(image);
        }
        void Remove(string registration)
        {
            if (!entries.Remove(registration, out var old)) return;
            Retire(old.Image);
            changed = true;
        }
        foreach (var pair in entries)
            if (!pair.Value.Alive) Remove(pair.Key);

        bridge.Drain(m =>
        {
            string registration = Registration(m);
            entries.TryGetValue(registration, out var item);
            if (m.Operation == 2)
            {
                if (item?.Pid == m.Pid) Remove(registration);
                return;
            }
            if (item != null && (item.Pid != m.Pid || item.Window != m.Window || item.Uid != m.Uid))
            {
                if (m.Operation != 0) { Retire(m.Image); return; }
                Remove(registration);
                item = null;
            }
            if (m.Operation == 4)
            {
                if (item != null && m.Version <= 4) item.Version = m.Version;
                return;
            }
            if (item == null)
            {
                if (entries.Count >= 256 || TrayBridge.Owner(m.Window) != m.Pid)
                {
                    Retire(m.Image);
                    return;
                }
                entries.Add(registration, item = Create(m));
            }
            if (m.Callback >= 0x400 && item.Callback != m.Callback)
            {
                item.Callback = m.Callback;
                changed = true;
            }
            if (m.Hidden is bool hidden && item.Hidden != hidden) { item.Hidden = hidden; changed = true; }
            if (m.Text != null && item.Text != m.Text) { item.Text = m.Text; changed = true; }
            if (m.Image != null)
            {
                var tone = Inspect(m.Image);
                if (tone == TrayTone.Empty && item.Image != null) { Retire(m.Image); return; }
                Retire(item.Image);
                item.Image = m.Image;
                item.Tone = tone;
                changed = true;
            }
        });
        try { if (changed) Publish(); }
        finally { if (retired != null) foreach (var bitmap in retired) bitmap.Dispose(); }
    }

    internal bool RequestIcons() => bridge.RequestIcons();

    private void Publish()
    {
        var active = entries.Values.Where(x => !x.Hidden && x.Image != null && x.Callback != 0)
            .ToDictionary(item => item.Key);
        var next = layout.Order([.. active.Keys]).Take(200).Select(key =>
        {
            var item = active[key];
            string label = item.Label.Length > 0 ? item.Label :
                item.Text.StartsWith("安全删除", StringComparison.Ordinal) ? "安全删除" : item.Text;
            if (label.Length == 0) label = "系统";
            return new TrayItem(item.Id, key, item.Text.Length == 0 ? label : item.Text,
                item.Image!, layout.IsPinned(key)) { Label = label, Tone = item.Tone };
        }).ToArray();
        if (Items.SequenceEqual(next)) return;
        bool header = !Items.Where(i => i.Pinned).SequenceEqual(next.Where(i => i.Pinned));
        Items = next;
        publish(next, header);
    }

    internal string? Pin(string? id)
    {
        if (id == null) layout.ClearPins();
        else
        {
            var item = Items.FirstOrDefault(i => i.Id == id);
            if (item == null) return "这个图标已退出。";
            if (!layout.TogglePin(item.Key)) return "最多固定 3 个图标，可右键顶栏箭头重置。";
        }
        return Save();
    }

    internal string? Move(string source, string target)
    {
        int from = -1, to = -1;
        for (int i = 0; i < Items.Count; i++)
        {
            if (Items[i].Id == source) from = i;
            if (Items[i].Id == target) to = i;
        }
        if (from < 0 || to < 0 || from == to) return null;
        int before = from < to ? to + 1 : to;
        layout.Move(Items[from].Key, before < Items.Count ? Items[before].Key : "", Items.Select(i => i.Key).ToArray());
        return Save();
    }

    private string? Save()
    {
        Publish();
        return layout.Save() ? null : "本次更改已生效，但未能保存到本机。";
    }

    [DllImport("user32")] private static extern bool AllowSetForegroundWindow(uint pid);

    internal bool HasMenu(string id, Point screen)
    {
        var item = entries.Values.FirstOrDefault(x => x.Id == id);
        return item is { Alive: true } && TrayPopup.Visible(item.Window, item.Pid, screen);
    }

    internal bool OwnsWindow(string id, nint window) =>
        window != 0 && entries.Values.Any(item => item.Id == id && item.Alive && item.Pid == TrayBridge.Owner(window));

    internal static (nint W, nint L) Pack(uint version, uint uid, uint message, Point point) =>
        version == 4
            ? ((nint)unchecked((uint)((ushort)point.X | (point.Y << 16))), (nint)((uid << 16) | message))
            : ((nint)uid, (nint)message);

    internal bool Click(string id, MouseButtons button, bool twice, Point screen)
    {
        var item = entries.Values.FirstOrDefault(x => x.Id == id);
        if (item == null || item.Hidden || item.Callback == 0 || !item.Alive) return false;
        AllowSetForegroundWindow(item.Pid);
        bool Send(uint code)
        {
            var (w, l) = Pack(item.Version, item.Uid, code, screen);
            return TrayBridge.PostMessageW(item.Window, item.Callback, w, l);
        }
        return button switch
        {
            MouseButtons.Left => Send(twice ? 0x203u : 0x201u) && Send(0x202) && (item.Version < 3 || Send(0x400)),
            MouseButtons.Right => Send(0x204) && Send(0x205) && (item.Version < 3 || Send(0x7b)),
            MouseButtons.Middle => Send(0x207) && Send(0x208),
            _ => false
        };
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Dispose();
        bridge.Dispose();
        foreach (var item in entries.Values) item.Image?.Dispose();
        entries.Clear();
        Items = [];
    }
}
