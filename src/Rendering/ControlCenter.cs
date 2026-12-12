using System.Drawing.Drawing2D;

namespace Cove;

internal sealed partial class Scene
{
    private Bitmap? controlsGlass;
    private Command selectedStatus;
    internal Command Highlight { get; set; }
    internal StatusSnapshot Status { get; private set; } = new("中", 70, false, 46, false, true, true);
    internal Rectangle HeaderDirty => new(0, 0, Wall.Width, (int)Math.Ceiling(36 * Scale));
    private bool FromTop => builtPane == Pane.Controls || (builtPane == Pane.Calendar && builtIndex < 0);
    private float SlideDistance => FromTop ? -13 : Lift;
    internal bool SetStatus(StatusSnapshot value)
    {
        if (Status == value) return false;
        Status = value;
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
        return true;
    }

    private RectangleF Hotspot(Command action)
    {
        if (action == Command.Clock) return new(State.Width - 178, 0, 174, 35);
        return new(State.Width - 178 - 40 * (Command.Network - action + 1), 0, 40, 35);
    }

    internal static bool IsStatus(Command command) => command is >= Command.Input and <= Command.Network;

    internal int? VolumeAt(Point pixel, bool dragging = false)
    {
        if (State.Panel != Pane.Controls || State.Reveal.Value != 1 || Status.VolumePercent == null) return null;
        float x = (pixel.X - panelArea.X) / Scale, y = (pixel.Y - panelArea.Y) / Scale;
        if (!dragging && (x < 155 || x > 297 || y < 316 || y > 352)) return null;
        return Math.Clamp((int)Math.Round((x - 160) / 1.32f), 0, 100);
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
        Command.Input => "输入语言  " + Status.Input,
        Command.Power => Status.BatteryPercent is int n ? (Status.Charging ? "正在充电  " : "电池  ") + n + "%" : "电源设置",
        Command.Network => !Status.Connected ? "网络未连接" : Status.Wireless ? "无线网络已连接" : "有线网络已连接",
        Command.Volume => Status.VolumePercent is int level ? (Status.Muted ? "已静音  " : "音量  ") + level + "%" : "声音设置",
        Command.Clock => "打开日历",
        _ => ""
    };

    private static RectangleF RowBounds(int i) => new(20, 63 + 62 * i, 322, 54);
    private const float RowRadius = 18;

    private void DrawControls(Graphics g)
    {
        void Row(int index, Command cmd, string label, string detail)
        {
            var area = RowBounds(index);
            float y = area.Y;
            bool active = selectedStatus == cmd;
            if (State.Material == Finish.Clear) Glass.Lens(g, area, RowRadius, active ? 98 : 57, true);
            else Glass.Fill(g, area, RowRadius, Color.FromArgb(active ? 186 : 105, 255, 255, 255));
            Glass.Fill(g, new(31, y + 10, 34, 34), 17, active ? Blue : Color.FromArgb(194, 219, 232, 255));
            DrawStatusIcon(g, cmd, 48, y + 27, active ? Color.White : Blue);
            Text(g, label, 78, y + 26, 14.5f, Ink, true);
            Text(g, detail, 301, y + 26, 13.5f, Muted, false, StringAlignment.Far);
            using var chevron = new Pen(Muted, 1.5f) { LineJoin = LineJoin.Round };
            g.DrawLines(chevron, [new PointF(315, y + 22), new(320, y + 27), new(315, y + 32)]);
            buttons.Add((area, Command.SystemInput + (cmd - Command.Input)));
        }
        Row(0, Command.Network, "网络", Status.Connected ? (Status.Wireless ? "Wi-Fi 已连接" : "有线连接") : "未连接");
        Row(1, Command.Power, "电源", Status.BatteryPercent is int n ? (Status.Charging ? "充电中  " : "剩余  ") + n + "%" : "电源与睡眠");
        Row(2, Command.Input, "输入语言", Status.Input);
        Row(3, Command.Volume, "声音", Status.VolumePercent is int v ? (Status.Muted ? "已静音  " : "") + v + "%" : "打开设置");
        if (Status.VolumePercent is not int level) return;
        void Control(float x, float w, string label, Command action)
        {
            var area = new RectangleF(x, 314, w, 40);
            Glass.Lens(g, area, 16, 136, true);
            Text(g, label, x + w / 2, 333, w > 45 ? 13 : 20, Blue, true, StringAlignment.Center);
            buttons.Add((area, action));
        }
        Control(20, 80, Status.Muted ? "取消静音" : "静音", Command.Mute);
        Control(110, 40, "−", Command.Quiet);
        Glass.Fill(g, new(160, 331, 132, 6), 3, Color.FromArgb(38, Muted));
        if (level > 0) Glass.Fill(g, new(160, 331, 1.32f * level, 6), 3, Status.Muted ? Muted : Blue);
        float knob = 160 + 1.32f * level;
        using var outline = new SolidBrush(Color.FromArgb(50, Muted));
        g.FillEllipse(outline, knob - 8, 327, 16, 16);
        g.FillEllipse(Brushes.White, knob - 7, 327, 14, 14);
        Control(302, 40, "+", Command.Louder);
    }
}
