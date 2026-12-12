using System.Drawing.Drawing2D;

namespace Cove;

internal sealed partial class Scene
{
    internal void Act(Command command)
    {
        if (command == Command.None) return;
        if (command >= Command.Icons)
        {
            int i = command - Command.Icons;
            if (i is < 0 or > 8) return;
            switch (i)
            {
                case 0: State.Show(Pane.Apps, 0); break;
                case 3: State.Show(Pane.Wallpaper, 3); break;
                case 6: State.Show(Pane.Calendar, 6); break;
                case 7: State.Show(Pane.Appearance, 7); break;
                default:
                    if (State.Panel == Pane.Info && State.Selected == i) State.Show(Pane.None);
                    else { running.Add(i); State.Show(Pane.Info, i); }
                    break;
            }
        }
        else switch (command)
            {
                case Command.Close: State.Show(Pane.None); return;
                case Command.Appearance: State.Show(Pane.Appearance, 7); break;
                case Command.Wallpaper: State.Show(Pane.Wallpaper, 3); break;
                case Command.About: State.Show(Pane.About); break;
                case Command.Clear or Command.Frost or Command.Solid:
                    State.Material = (Finish)(command - Command.Clear);
                    InvalidateMaterial(); break;
                case Command.Small or Command.Medium or Command.Large:
                    State.SizeMode = command - Command.Small;
                    State.Leave();
                    InvalidateMaterial(); break;
                case Command.Zoom: State.Zoom = !State.Zoom; State.Leave(); break;
                case Command.Animate: State.Animate = !State.Animate; State.Advance(0); break;
                case Command.MenuBar: State.MenuBar = !State.MenuBar; break;
            }
        if (State.Reveal.Target != 0) ResetPanel();
    }

    internal Command Hit(Point pixel)
    {
        float x = pixel.X / Scale, y = pixel.Y / Scale;
        if (State.MenuBar && y < 35)
        {
            foreach (var item in menu)
                if (x >= item.x && x < item.x + item.w) return item.action;
            if (x > State.Width - 165) return Command.Icons + 6;
        }
        int icon = State.IndexAt(x, y);
        if (icon >= 0) return Command.Icons + icon;
        if (HasPanel && panel != null && panelArea.Contains(pixel))
        {
            if (State.Reveal.Value < .85f) return Command.None;
            foreach (var item in buttons)
                if (item.rect.Contains((pixel.X - panelArea.X) / Scale, (pixel.Y - panelArea.Y) / Scale))
                    return item.action;
            return Command.None;
        }
        return HasPanel ? Command.Close : Command.None;
    }

    internal void FocusNext(int direction)
    {
        if (!HasPanel || buttons.Count == 0) return;
        keyboard = keyboard < 0 ? (direction == 1 ? 0 : buttons.Count - 1) :
            (keyboard + direction + buttons.Count) % buttons.Count;
    }
    internal Command Focused => keyboard < 0 || keyboard >= buttons.Count ? Command.None : buttons[keyboard].action;

    private void BuildPanel()
    {
        ResetPanel();
        builtPane = State.Panel;
        const float w = 362;
        float h = builtPane switch
        {
            Pane.Wallpaper => 388,
            Pane.Appearance => 402,
            Pane.Apps => 326,
            Pane.Calendar => 350,
            Pane.Info => 204,
            _ => 310
        };
        float anchor = State.Selected >= 0 ? State.Center(State.Selected) : State.Width / 2;
        float x = Math.Clamp(anchor - w / 2, 26, State.Width - w - 26);
        float y = State.Dock.Top - 50 - h;
        panelArea = Physical(new(x, y, w, h));
        panel = Glass.Bake(Wall, panelArea, 30 * Scale, Scale, State.Material, true);
        using var g = Graphics.FromImage(panel);
        Setup(g);
        g.ScaleTransform(Scale, Scale);

        void Segment(float yy, string[] options, int current, Command first)
        {
            Glass.Fill(g, new(22, yy, 318, 40), 13, Color.FromArgb(25, 12, 27, 63));
            for (int i = 0; i < 3; i++)
            {
                var r = new RectangleF(25 + i * 104, yy + 3, 104, 34);
                if (i == current) Glass.Fill(g, r, 10, Color.FromArgb(248, 255, 255, 255));
                Text(g, options[i], r.X + 52, r.Y + 16.5f, 14, i == current ? Blue : Ink, i == current, StringAlignment.Center);
                buttons.Add((r, first + i));
            }
        }
        void Toggle(float yy, string name, bool on, Command action)
        {
            Text(g, name, 24, yy, 15, Ink);
            Glass.Fill(g, new(w - 66, yy - 12, 43, 24), 12, on ? Blue : Color.FromArgb(125, 64, 78, 100));
            Glass.Fill(g, new(w - 63 + (on ? 19 : 0), yy - 9, 18, 18), 9, Color.White);
            buttons.Add((new(18, yy - 20, w - 36, 40), action));
        }
        void Button(RectangleF r, string title, Command a, bool primary = false)
        {
            Glass.Fill(g, r, 13, primary ? Blue : Color.FromArgb(146, 255, 255, 255));
            Text(g, title, r.X + r.Width / 2, r.Y + r.Height / 2 - .5f, 14, primary ? Color.White : Ink, true, StringAlignment.Center);
            buttons.Add((r, a));
        }
        string title = builtPane switch
        {
            Pane.Wallpaper => "桌面壁纸",
            Pane.Appearance => "程序坞外观",
            Pane.Apps => "启动台",
            Pane.Calendar => DateTime.Today.ToString("yyyy 年 M 月"),
            Pane.Info => "窗口预览",
            _ => "Cove"
        };
        Text(g, title, 23, 35, 20, Ink, true);
        Glass.Fill(g, new(w - 51, 20, 29, 29), 15, Color.FromArgb(125, 255, 255, 255));
        using var cross = new Pen(Muted, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(cross, w - 41, 30, w - 32, 39);
        g.DrawLine(cross, w - 41, 39, w - 32, 30);

        switch (builtPane)
        {
            case Pane.Appearance:
                Text(g, "玻璃材质", 24, 82, 14, Muted, true);
                Segment(101, ["通透", "磨砂", "纯色"], (int)State.Material, Command.Clear);
                Text(g, "图标间距与大小", 24, 173, 14, Muted, true);
                Segment(192, ["紧凑", "标准", "舒展"], State.SizeMode, Command.Small);
                Toggle(267, "悬停放大", State.Zoom, Command.Zoom);
                Toggle(313, "过渡动画", State.Animate, Command.Animate);
                Toggle(359, "显示顶部菜单栏", State.MenuBar, Command.MenuBar);
                break;
            case Pane.Wallpaper:
                var save = g.Save();
                using (var cut = Glass.Round(new(22, 68, 318, 152), 17)) g.SetClip(cut);
                float fill = Math.Max(318f / Wall.Width, 152f / Wall.Height);
                float iw = Wall.Width * fill, ih = Wall.Height * fill;
                g.DrawImage(Wall, new RectangleF(w / 2 - iw / 2, 144 - ih / 2, iw, ih));
                g.Restore(save);
                Text(g, Fallback ? "无法读取图片，暂用纯色" : FollowsSystem ? "跟随系统壁纸  ·  选图仅用于预览" : "本地图片  ·  仅用于本次预览", 24, 245, 13.5f, Muted);
                Button(new(22, 271, 154, 42), "选择图片…", Command.Open, true);
                Button(new(186, 271, 154, 42), "跟随系统壁纸", Command.Follow);
                Button(new(22, 325, 318, 40), "Windows 背景设置   ↗", Command.Personalize);
                break;
            case Pane.Apps:
                for (int i = 1; i <= 8; i++)
                {
                    int col = (i - 1) % 4, row = (i - 1) / 4;
                    float xx = 57 + col * 82.5f, yy = 110 + row * 119;
                    g.DrawImage(icons[i], new RectangleF(xx - 27, yy - 27, 54, 54));
                    Text(g, Interaction.Labels[i], xx, yy + 46, 13.5f, Ink, false, StringAlignment.Center);
                    buttons.Add((new(xx - 37, yy - 40, 74, 100), Command.Icons + i));
                }
                break;
            case Pane.Calendar:
                DateTime now = DateTime.Today;
                var month = new DateTime(now.Year, now.Month, 1);
                for (int i = 0; i < 7; i++) Text(g, "一二三四五六日"[i].ToString(), 43 + i * 46, 82, 14, Muted, false, StringAlignment.Center);
                for (int i = 1; i <= DateTime.DaysInMonth(now.Year, now.Month); i++)
                {
                    int cell = ((int)month.DayOfWeek + 6) % 7 + i - 1;
                    int xx = 43 + cell % 7 * 46, yy = 120 + cell / 7 * 38;
                    if (i == now.Day) Glass.Fill(g, new(xx - 16, yy - 16, 32, 32), 16, Blue);
                    Text(g, i.ToString(), xx, yy, 14, i == now.Day ? Color.White : Ink, i == now.Day, StringAlignment.Center);
                }
                break;
            case Pane.Info:
                int active = State.Selected;
                g.DrawImage(icons[active], new Rectangle(23, 74, 51, 51));
                Text(g, Interaction.Labels[active], 88, 85, 16, Ink, true);
                Text(g, "模拟窗口  ·  未启动系统应用", 88, 113, 13, Muted);
                Button(new(22, 145, 318, 38), "收起到程序坞", Command.Close);
                break;
            case Pane.About:
                Text(g, "Windows 11 桌面预览   /   " + Application.ProductVersion.Split('+')[0], 24, 78, 14, Muted);
                Text(g, "这扇窗口内的改动只在本次预览中生效。", 24, 114, 14, Ink);
                Text(g, "F2      调整程序坞外观", 24, 156, 14, Ink);
                Text(g, "Ctrl + O      选择壁纸", 24, 189, 14, Ink);
                Text(g, "Esc     收起面板或退出", 24, 222, 14, Ink);
                Button(new(22, 251, 318, 38), "调整外观", Command.Appearance, true);
                break;
        }
        buttons.Add((new(w - 55, 16, 38, 38), Command.Close));
    }

    private void DrawPanel(Graphics g)
    {
        float t = State.Reveal.Value;
        var target = panelArea;
        if (t < 1)
        {
            float cx = State.Selected >= 0 ? State.Center(State.Selected) * Scale : panelArea.X + panelArea.Width / 2;
            float edge = State.DockY * Scale;
            float grow = .12f + .88f * t;
            target = Rectangle.Round(new RectangleF(cx + (target.X - cx) * grow, edge + (target.Y - edge) * grow,
                target.Width * grow, target.Height * grow));
        }
        Glass.Shadow(g, target, 30 * Scale, Scale);
        if (t < 1) g.DrawImage(panel!, target);
        else g.DrawImageUnscaled(panel!, target.Location);
        if (keyboard >= 0 && t == 1)
        {
            var area = Physical(buttons[keyboard].rect);
            area.Offset(target.Location);
            using var stroke = new Pen(Blue, Scale * 2);
            using var outline = Glass.Round(area, 10 * Scale);
            g.DrawPath(stroke, outline);
        }
    }
}
