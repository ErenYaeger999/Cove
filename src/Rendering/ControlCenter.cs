using System.Drawing.Drawing2D;

namespace Cove;

internal sealed partial class Scene
{
    private Bitmap? controlsGlass;
    private Command selectedStatus;
    internal Command Highlight { get; set; }
    internal StatusSnapshot Status { get; private set; } = new("–", null, false, null, false, false, false);
    internal QuickStatus Details { get; private set; } = new();
    internal QuickTile[] Tiles { get; private set; } = Quick.Defaults;
    internal Rectangle HeaderDirty => new(0, 0, Wall.Width, (int)Math.Ceiling(36 * Scale));
    internal bool FromTop => builtPane is Pane.Controls or Pane.Tray || (builtPane == Pane.Calendar && builtIndex < 0);
    private float SlideDistance => FromTop ? -13 : Lift;
    internal bool SetStatus(StatusSnapshot value)
    {
        if (Status == value) return false;
        Status = value;
        RefreshControls();
        return true;
    }

    internal bool SetQuick(QuickStatus value, QuickTile[]? layout = null)
    {
        if (value == Details && (layout == null || layout.SequenceEqual(Tiles))) return false;
        Details = value;
        if (layout != null) Tiles = layout;
        RefreshControls();
        return true;
    }

    // The closing animation already has its bitmap. The header has its own
    // reference to the shared track, independent of this panel's lifetime.
    internal void ForgetQuickDetails() => Details = new();

    private void RefreshControls()
    {
        if (builtPane == Pane.Controls)
        {
            var focus = Focused;
            ResetPanel();
            if (State.Panel == Pane.Controls)
            {
                PreparePanel(Pane.Controls, -1);
                keyboard = buttons.FindIndex(b => b.action == focus);
            }
        }
    }

    private RectangleF Hotspot(Command action)
    {
        if (action == Command.Clock) return new(State.Width - 178, 0, 174, 35);
        return new(State.Width - 178 - 40 * (Command.Network - action + 1), 0, 40, 35);
    }

    internal static bool IsStatus(Command command) => command is >= Command.Input and <= Command.Network;

    internal Point QuickAnchor(Command cmd)
    {
        var rect = buttons.Find(b => b.action == cmd).rect;
        return new(panelArea.X + (int)(rect.Left * Scale), panelArea.Y + PanelOffset + (int)(rect.Bottom * Scale));
    }

    internal int? VolumeAt(Point pixel, bool dragging = false) =>
        Status.VolumePercent == null ? null : SliderAt(pixel, VolumeY, dragging);

    internal int? BrightnessAt(Point pixel, bool dragging = false) =>
        Details.Brightness == null ? null : SliderAt(pixel, LightY, dragging);

    private const float VolumeY = 246, LightY = 308, TrackStart = 94, TrackEnd = 250;
    private int? SliderAt(Point pixel, float center, bool dragging)
    {
        if (State.Panel != Pane.Controls || State.Reveal.Value != 1 || State.Reveal.Target == 0) return null;
        float x = (pixel.X - panelArea.X) / Scale, y = (pixel.Y - panelArea.Y) / Scale;
        if (!dragging && (x < TrackStart - 8 || x > TrackEnd + 8 || Math.Abs(y - center) > 17)) return null;
        return Math.Clamp((int)Math.Round((x - TrackStart) * 100 / (TrackEnd - TrackStart)), 0, 100);
    }

    private void DrawStatus(Graphics g, Color ink)
    {
        for (Command cmd = Command.Input; cmd <= Command.Clock; cmd++)
        {
            var hit = Hotspot(cmd);
            bool selected = State.Reveal.Target == 1 && ((State.Panel == Pane.Controls && selectedStatus == cmd) ||
                (State.Panel == Pane.Calendar && State.Selected < 0 && cmd == Command.Clock));
            if (Highlight == cmd || selected)
                Glass.Fill(g, RectangleF.Inflate(hit, -1.5f, -3f), 8, Color.FromArgb(selected ? 52 : 34, ink));
            if (cmd != Command.Clock) DrawStatusIcon(g, cmd, hit.X + hit.Width / 2, 17, ink);
        }
        Text(g, DateTime.Now.ToString("M月d日  ddd   HH:mm", System.Globalization.CultureInfo.GetCultureInfo("zh-CN")),
            State.Width - 17, 17, 13.5f, ink, false, StringAlignment.Far);
    }

    private void DrawStatusIcon(Graphics g, Command action, float x, float y, Color ink)
    {
        var saved = g.Save();
        g.TranslateTransform(x, y);
        using var pen = new Pen(ink, 1.65f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(ink);
        switch (action)
        {
            case Command.Input:
                Text(g, Status.Input, 0, 0, 13.5f, ink, true, StringAlignment.Center);
                break;
            case Command.Power:
                if (Status.BatteryPercent is int battery)
                {
                    using var shell = Glass.Round(new(-11, -5, 21, 10), 2.5f);
                    g.DrawPath(pen, shell);
                    g.DrawLine(pen, 12.8f, -1.5f, 12.8f, 1.5f);
                    if (battery > 0) Glass.Fill(g, new(-9, -3, Math.Max(1, 17 * battery / 100f), 6), 1, Status.Charging ? Color.FromArgb(24, 186, 106) : battery < 15 ? Color.IndianRed : ink);
                }
                else
                {
                    g.DrawLine(pen, -3, -8, -3, -3);
                    g.DrawLine(pen, 3, -8, 3, -3);
                    g.DrawLine(pen, -7, -3, 7, -3);
                    g.DrawArc(pen, -5, -7, 10, 12, 0, 180);
                    g.DrawLine(pen, 0, 5, 0, 9);
                }
                break;
            case Command.Volume:
                g.FillPolygon(brush, [new PointF(-10, -2), new(-7, -2), new(-1, -7), new(-1, 7), new(-7, 3), new(-10, 3)]);
                if (Status.Muted || Status.VolumePercent == 0)
                {
                    g.DrawLine(pen, 3, -3, 9, 3); g.DrawLine(pen, 3, 3, 9, -3);
                }
                else
                {
                    g.DrawArc(pen, -3, -4, 8, 8, -52, 104);
                    if (Status.VolumePercent is null or > 35) g.DrawArc(pen, -7, -7, 16, 14, -48, 96);
                }
                break;
            case Command.Network:
                if (!Status.Connected)
                {
                    g.DrawEllipse(pen, -8, -8, 16, 16);
                    g.DrawLine(pen, -6, 6, 6, -6);
                }
                else if (Status.Wireless)
                {
                    for (int i = 0; i < 3; i++) { float r = 5 + i * 4; g.DrawArc(pen, -r, 7 - r, r * 2, r * 2, 230, 80); }
                    g.FillEllipse(brush, -1.4f, 5, 2.8f, 2.8f);
                }
                else
                {
                    using var monitor = Glass.Round(new(-9, -7, 18, 12), 2);
                    g.DrawPath(pen, monitor);
                    g.DrawLine(pen, 0, 5, 0, 8); g.DrawLine(pen, -5, 8, 5, 8);
                }
                break;
        }
        g.Restore(saved);
    }

    internal string StatusText(Command command) => command switch
    {
        Command.About => "Cove 菜单 · 桌面设置、休眠与关机",
        Command.Input => "输入语言  " + Status.Input,
        Command.Power => Status.BatteryPercent is int n ? (Status.Charging ? "正在充电  " : "电池  ") + n + "%" : "电源设置",
        Command.Network => !Status.Connected ? "网络未连接" : Status.Wireless ? "无线网络已连接" : "有线网络已连接",
        Command.Volume => Status.VolumePercent is int level ? (Status.Muted ? "已静音  " : "音量  ") + level + "%" : "声音设置",
        Command.Clock => "打开日历",
        Command.Tray => "后台应用",
        _ when IsTrayIcon(command) => TrayTarget(command)?.Tooltip ?? "",
        Command.Media => headerTrack is not { } t ? "打开快捷设置 · 暂无播放内容" :
            t.Artist.Length > 0 ? $"{t.Title} · {t.Artist}" : t.Title,
        Quick.Previous => "上一首",
        Quick.Play => headerTrack?.Playing == true ? "暂停" : "播放",
        Quick.Next => "下一首",
        _ => ""
    };

    private const float RowRadius = 18;
    private static RectangleF Slot(int i) => new(20 + 165 * (i % 2), 62 + 63 * (i / 2), 157, 55);
    private static readonly RectangleF SoundCard = new(20, 188, 322, 84),
        LightCard = new(20, 280, 322, 57), MediaCard = new(20, 345, 322, 81);

    // Inset refraction, moving reflections and input all use this fixed geometry.
    private static IEnumerable<RectangleF> ControlRows()
    {
        for (int i = 0; i < 4; i++) yield return Slot(i);
        yield return SoundCard;
        yield return LightCard;
        yield return MediaCard;
    }

    private static void Glyph(Graphics g, string glyph, float x, float y, float size, Color color)
    {
        using var font = new Font("Segoe Fluent Icons", size, FontStyle.Regular, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var brush = new SolidBrush(color);
        g.DrawString(glyph, font, brush, new PointF(x, y), format);
    }

    private static void Caption(Graphics g, string label, float x, float y, float width, float size, Color color, bool bold = false)
    {
        using var font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat
        {
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        g.DrawString(label, font, brush, new RectangleF(x, y - 12, width, 24), format);
    }

    private void DrawControls(Graphics g)
    {
        void Card(RectangleF area, bool active = false)
        {
            if (State.Material == Finish.Clear) Glass.Lens(g, area, RowRadius, active ? 98 : 57, true);
            else Glass.Fill(g, area, RowRadius, Color.FromArgb(active ? 186 : 105, 255, 255, 255));
        }

        void Pill(float x, float y, string label, Command action)
        {
            var area = new RectangleF(x, y - 14, 60, 28);
            Glass.Lens(g, area, 14, 132, true);
            Text(g, label, x + 30, y - .5f, 13, Blue, true, StringAlignment.Center);
            buttons.Add((area, action));
        }

        void Slider(float y, int value, bool muted, Command minus, Command plus)
        {
            void Step(float x, string glyph, Command cmd)
            {
                Glyph(g, glyph, x, y, 14, Blue);
                buttons.Add((new RectangleF(x - 14, y - 17, 28, 34), cmd));
            }
            Step(70, "\uE738", minus);
            float width = (TrackEnd - TrackStart) * value / 100;
            Glass.Fill(g, new(TrackStart, y - 3, TrackEnd - TrackStart, 6), 3, Color.FromArgb(42, Muted));
            if (value > 0) Glass.Fill(g, new(TrackStart, y - 3, width, 6), 3, muted ? Muted : Blue);
            float knob = TrackStart + width;
            using var outline = new SolidBrush(Color.FromArgb(50, Muted));
            g.FillEllipse(outline, knob - 8, y - 7, 16, 16);
            g.FillEllipse(Brushes.White, knob - 7, y - 7, 14, 14);
            Step(274, "\uE710", plus);
            Text(g, $"{value}%", 330, y - .5f, 12.5f, muted ? Muted : Ink, false, StringAlignment.Far);
        }

        Pill(241, 34, "编辑", Quick.Edit);
        for (int i = 0; i < Tiles.Length; i++)
        {
            var tile = Tiles[i];
            var (label, action, glyph) = Quick.Item(tile);
            var area = Slot(i);
            float x = area.X, y = area.Y + 27.5f;
            bool selected = IsStatus(selectedStatus) && action == Command.SystemInput + (selectedStatus - Command.Input);
            var detail = tile switch
            {
                QuickTile.Network => Status.Connected ? (Status.Wireless ? "Wi-Fi 已连接" : "有线连接") : "未连接",
                QuickTile.Bluetooth => Details.BluetoothDevice ??
                    Details.Bluetooth switch { true => "已开启", false => "已关闭", _ => "设备设置" },
                QuickTile.Power => Status.BatteryPercent is int n ? (Status.Charging ? "充电中 " : "剩余 ") + n + "%" : "电源与睡眠",
                QuickTile.Input => Status.Input,
                QuickTile.Sound => Status.VolumePercent is int v ? (Status.Muted ? "已静音" : v + "%") : "设备设置",
                _ => "打开设置"
            };
            Card(area, selected);
            bool on = selected || tile == QuickTile.Network && Status.Connected || tile == QuickTile.Bluetooth && Details.Bluetooth == true;
            Glass.Fill(g, new(x + 11, y - 17, 34, 34), 17, on ? Blue : Color.FromArgb(194, 219, 232, 255));
            var ink = on ? Color.White : Blue;
            if (tile is QuickTile.Power or QuickTile.Network)
                DrawStatusIcon(g, tile == QuickTile.Power ? Command.Power : Command.Network, x + 28, y, ink);
            else Glyph(g, glyph, x + 28, y, 17, ink);
            Text(g, label, x + 53, y - 9, 13.5f, Ink, true);
            Caption(g, detail, x + 53, y + 10, 83, 12, Muted);
            Glyph(g, "\uE76C", x + 143, y, 10, Muted);
            buttons.Add((area, action));
        }

        Card(SoundCard, selectedStatus == Command.Volume);
        Caption(g, Details.Output ?? (Status.VolumePercent == null ? "无音频输出" : "默认音频输出"), 34, 210, 208, 14, Ink, true);
        Glyph(g, "\uE70D", 248, 211, 12, Muted);
        buttons.Add((new(27, 193, 231, 34), Quick.Devices));
        Pill(270, 210, "混音", Quick.Mixer);
        DrawStatusIcon(g, Command.Volume, 42, VolumeY, Status.Muted ? Muted : Blue);
        if (Status.VolumePercent is int volume)
        {
            buttons.Add((new(26, VolumeY - 17, 30, 34), Command.Mute));
            Slider(VolumeY, volume, Status.Muted, Command.Quiet, Command.Louder);
        }
        else
        {
            Text(g, "检查输出设备和声音设置", 62, VolumeY, 13, Blue);
            buttons.Add((new(26, VolumeY - 17, 310, 34), Command.SystemVolume));
        }

        Card(LightCard);
        Glyph(g, "\uE706", 42, LightY, 20, Blue);
        if (Details.Brightness is int brightness) Slider(LightY, brightness, false, Quick.Dim, Quick.Brighten);
        else
        {
            Text(g, "显示亮度", 65, LightY, 14, Ink, true);
            Text(g, "显示设置", 300, LightY, 13, Blue, false, StringAlignment.Far);
            Glyph(g, "\uE76C", 317, LightY, 11, Blue);
            buttons.Add((LightCard, Quick.Display));
        }

        Card(MediaCard);
        var track = Details.Track;
        Glass.Fill(g, new(33, 364, 43, 43), 14, Color.FromArgb(195, 220, 229, 255));
        Glyph(g, "\uE8D6", 54.5f, 385, 22, Blue);
        if (track == null)
        {
            Text(g, "暂无播放内容", 87, 375, 14, Ink, true);
            Text(g, "播放媒体后可在此控制", 87, 396, 12.5f, Muted);
            return;
        }
        Caption(g, track.Title, 84, 375, 132, 13.5f, Ink, true);
        Caption(g, track.Artist.Length > 0 ? track.Artist : track.Playing ? "正在播放" : "已暂停",
            84, 395, 132, 12, Muted);
        void MediaKey(float x, string glyph, bool enabled, Command cmd)
        {
            if (cmd == Quick.Play) Glass.Fill(g, new(x - 18, 367, 36, 36), 18, enabled ? Blue : Color.FromArgb(35, Ink));
            Glyph(g, glyph, x, 385, 16, !enabled ? Color.FromArgb(92, Ink) : cmd == Quick.Play ? Color.White : Ink);
            if (enabled) buttons.Add((new(x - 18, 365, 36, 40), cmd));
        }
        MediaKey(236, "\uE892", track.Previous, Quick.Previous);
        MediaKey(275, track.Playing ? "\uE769" : "\uE768", track.Play, Quick.Play);
        MediaKey(314, "\uE893", track.Next, Quick.Next);
    }
}
