using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Cove;

internal sealed partial class Scene
{
    private Pane settingsPage = Pane.Appearance;
    private int builtIndex = -1;
    private int Padding => (int)Math.Ceiling(20 * Scale);
    private const float Lift = 20;
    private static bool IsSettings(Pane pane) => pane is Pane.Appearance or Pane.Wallpaper or Pane.Desktop;

    internal void Act(Command command)
    {
        if (command == Command.None) return;
        if (command == Command.Icons + 7) command = Command.Settings;
        var focus = Focused;
        bool refresh = false;
        if (command >= Command.Icons)
        {
            int i = command - Command.Icons;
            if (i is < 0 or > 8) return;
            switch (i)
            {
                case 0: appPage = 0; State.Show(Pane.Apps, 0); refresh = true; break;
                case 6: State.Show(Pane.Calendar, 6); break;
                default: running.Add(i); State.Show(Pane.Info, i); break;
            }
        }
        else switch (command)
            {
                case Command.Close: State.Show(Pane.None); break;
                case Command.Input or Command.Power or Command.Volume or Command.Network or Command.Media:
                    if (State.Panel != Pane.Controls || command == selectedStatus || State.Reveal.Target == 0)
                        State.Show(Pane.Controls);
                    selectedStatus = command;
                    refresh = true;
                    break;
                case Command.Clock: State.Show(Pane.Calendar); break;
                case Command.Tray:
                    trayPage = 0;
                    trayHover = Command.None;
                    State.Show(Pane.Tray);
                    refresh = true;
                    break;
                case Command.TrayPrevious or Command.TrayNext:
                    if (State.Panel != Pane.Tray || State.Reveal.Target == 0) return;
                    trayPage = Math.Clamp(trayPage + (command == Command.TrayNext ? 1 : -1), 0, TrayPages - 1);
                    trayHover = Command.None;
                    refresh = true;
                    break;
                case Command.More:
                    appPage = Math.Min(VisibleApps / 8, PageCount - 1);
                    if (State.Panel != Pane.Apps || State.Reveal.Target == 0) State.Show(Pane.Apps, 0);
                    refresh = true;
                    break;
                case Command.Next or Command.Previous:
                    appPage = Math.Clamp(appPage + (command == Command.Next ? 1 : -1), 0, PageCount - 1);
                    refresh = true;
                    break;
                case Command.Settings: State.Show(settingsPage, State.SettingsIndex); break;
                case Command.Appearance or Command.Wallpaper or Command.Desktop:
                    settingsPage = command switch
                    {
                        Command.Appearance => Pane.Appearance,
                        Command.Desktop => Pane.Desktop,
                        _ => Pane.Wallpaper
                    };
                    if (settingsPage != State.Panel || State.Reveal.Target == 0)
                        State.Show(settingsPage, State.SettingsIndex);
                    break;
                case Command.About: State.Show(Pane.About); break;
                case Command.Clear or Command.Frost or Command.Solid:
                    var material = (Finish)(command - Command.Clear);
                    if (State.Material == material) return;
                    State.Material = material;
                    InvalidateMaterial();
                    break;
                case Command.Small or Command.Medium or Command.Large:
                    int size = command - Command.Small;
                    if (State.SizeMode == size) return;
                    State.SizeMode = size;
                    State.Leave();
                    InvalidateMaterial();
                    break;
                case Command.Zoom: State.Zoom = !State.Zoom; State.Leave(); refresh = true; break;
                case Command.Animate: State.Animate = !State.Animate; State.Advance(0); refresh = true; break;
                case Command.MenuBar: State.MenuBar = !State.MenuBar; refresh = true; break;
            }
        keyboard = -1;
        if (State.Reveal.Target == 0) return;
        if (refresh) ResetPanel();
        PreparePanel(State.Panel, State.Selected);
        if (focus == command) keyboard = buttons.FindIndex(item => item.action == command);
    }

    internal Command Hit(Point pixel)
    {
        float x = pixel.X / Scale, y = pixel.Y / Scale;
        if (State.MenuBar && y >= 0 && y < HeaderHeight)
        {
            if (x >= 12 && x < 104) return Command.About;
            if (MediaStrip.Contains(x, y)) return MediaHit(x);
            if (TrayStrip.Contains(x, y)) return TrayHeaderHit(x);
            for (Command cmd = Command.Input; cmd <= Command.Clock; cmd++) if (Hotspot(cmd).Contains(x, y)) return cmd;
        }
        int icon = DockReveal.Value == 1 ? State.IndexAt(x, y) : -1;
        if (icon >= 0) return IconCommand(icon);
        if (HasPanel && panel != null)
        {
            float localX = (pixel.X - panelArea.X) / Scale;
            float localY = (pixel.Y - panelArea.Y - PanelOffset) / Scale;
            if (localX >= 0 && localX < panelArea.Width / Scale && localY >= 0 && localY < panelArea.Height / Scale)
            {
                if (State.Reveal.Target == 0 || State.Reveal.Value < .65f) return Command.None;
                foreach (var item in buttons)
                    if (item.rect.Contains(localX, localY)) return item.action;
                return Command.None;
            }
        }
        return HasPanel ? Command.Close : Command.None;
    }

    internal void FocusNext(int direction)
    {
        if (!HasPanel || State.Reveal.Target == 0 || buttons.Count == 0) return;
        keyboard = keyboard < 0 ? (direction == 1 ? 0 : buttons.Count - 1) :
            (keyboard + direction + buttons.Count) % buttons.Count;
    }
    internal Command Focused => !HasPanel || keyboard < 0 || keyboard >= buttons.Count ? Command.None : buttons[keyboard].action;

    // Liquid panels fade at their final screen position to keep the backdrop
    // aligned, including when the animation reverses.
    // Other materials retain their slide. Draw and hit test the same pixel offset.
    private float PanelTravel => State.Material == Finish.Clear ? 0 : SlideDistance * Scale;
    private int PanelOffset => (int)MathF.Round(PanelTravel * (1 - State.Reveal.Value));

    // Include the shadow and the entire travel, including the closing frame.
    internal Rectangle PanelDirty
    {
        get
        {
            var bounds = Rectangle.Inflate(panelArea, Padding + 1, Padding + 1);
            int travel = (int)Math.Ceiling(Math.Abs(PanelTravel));
            if (PanelTravel < 0) bounds.Y -= travel;
            bounds.Height += travel;
            return Rectangle.Intersect(bounds, new Rectangle(Point.Empty, Wall.Size));
        }
    }

    private Bitmap BakePopup()
    {
        int pad = Padding;
        var frame = new Bitmap(panelArea.Width + 2 * pad, panelArea.Height + 2 * pad, Glass.Argb);
        using var g = Graphics.FromImage(frame);
        Setup(g);
        Glass.Shadow(g, new Rectangle(pad, pad, panelArea.Width, panelArea.Height), 30 * Scale, Scale);
        using var material = Material(panelArea, 30 * Scale, true);
        if (builtPane == Pane.Controls && State.Material == Finish.Clear)
        {
            using var source = (Bitmap)material.Clone();
            foreach (var row in ControlRows())
                Glass.RefractInset(source, material, Physical(row), RowRadius * Scale, Scale);
        }
        g.DrawImageUnscaled(material, pad, pad);
        return frame;
    }

    private void PreparePanel(Pane pane, int index, bool dockChanged = false)
    {
        if (!dockChanged && panel != null && builtPane == pane && builtIndex == index) return;
        // Desktop glass follows the live backdrop. A change in Dock geometry
        // only moves the cached panel and its local hit map, except in the launcher.
        bool relocate = dockChanged && Options.Desktop && pane != Pane.Apps && builtPane == pane && panel != null;
        builtPane = pane;
        builtIndex = index;
        const float w = 362;
        float h = pane switch
        {
            Pane.Wallpaper or Pane.Appearance or Pane.Desktop => 402,
            Pane.Controls => 444,
            Pane.Tray => TrayPanelHeight,
            Pane.Apps => 326,
            Pane.Calendar => 350,
            Pane.Info => 204,
            _ => 310
        };
        float anchor = index >= 0 ? State.Center(index) : State.Width / 2;
        float x = Math.Clamp(anchor - w / 2, 26, State.Width - w - 26);
        float y = State.Dock.Top - 50 - h;
        if (FromTop) { x = State.Width - w - 14; y = 48; }
        if (pane == Pane.Tray && State.MenuBar)
            x = Math.Clamp(TrayStrip.Right - TrayPitch / 2 - w / 2, 14, State.Width - w - 14);
        panelArea = Physical(new(x, y, w, h));
        if (relocate) return;
        ResetPanel();
        if (IsSettings(pane))
        {
            settingsGlass ??= BakePopup();
            panel = (Bitmap)settingsGlass.Clone();
        }
        else if (pane is Pane.Controls or Pane.Tray)
        {
            ref var glass = ref (pane == Pane.Tray ? ref trayGlass : ref controlsGlass);
            if (glass != null && (glass.Height != panelArea.Height + Padding * 2 ||
                (pane == Pane.Tray && !Options.Desktop && trayOrigin != panelArea.Location)))
            {
                glass.Dispose();
                glass = null;
            }
            if (pane == Pane.Tray) trayOrigin = panelArea.Location;
            glass ??= BakePopup();
            panel = (Bitmap)glass.Clone();
        }
        else panel = BakePopup();
        using var g = Graphics.FromImage(panel);
        Setup(g);
        g.TranslateTransform(Padding, Padding);
        g.ScaleTransform(Scale, Scale);

        void Segment(float yy, string[] options, int current, Command first)
        {
            Glass.Fill(g, new(22, yy, 318, 40), 14, Color.FromArgb(21, 12, 27, 63));
            for (int i = 0; i < 3; i++)
            {
                var r = new RectangleF(25 + i * 104, yy + 3, 104, 34);
                if (i == current) Glass.Lens(g, r, 11, 213, true);
                Text(g, options[i], r.X + 52, r.Y + 16.5f, 14, i == current ? Blue : Ink, i == current, StringAlignment.Center);
                buttons.Add((r, first + i));
            }
        }
        void Toggle(float yy, string name, bool on, Command action, string? detail = null)
        {
            Text(g, name, 24, yy, 15, Ink);
            if (detail != null) Text(g, detail, w - 80, yy, 12, Muted, false, StringAlignment.Far);
            Glass.Fill(g, new(w - 66, yy - 12, 43, 24), 12, on ? Blue : Color.FromArgb(125, 64, 78, 100));
            Glass.Lens(g, new(w - 63 + (on ? 19 : 0), yy - 9, 18, 18), 9, 245, true);
            buttons.Add((new(18, yy - 20, w - 36, 40), action));
        }
        void Button(RectangleF r, string title, Command a, bool primary = false)
        {
            if (primary) Glass.Fill(g, r, 14, Blue);
            else Glass.Lens(g, r, 14, 145, true);
            Text(g, title, r.X + r.Width / 2, r.Y + r.Height / 2 - .5f, 14, primary ? Color.White : Ink, true, StringAlignment.Center);
            buttons.Add((r, a));
        }
        if (IsSettings(pane))
        {
            g.DrawImage(icons[7], new RectangleF(22, 18, 32, 32));
            Text(g, "桌面设置", 62, 34, 19, Ink, true);
            using var divider = new Pen(Color.FromArgb(34, Ink), 1);
            g.DrawLine(divider, 22, 101, 340, 101);
            void Tab(float cx, string label, Pane page, Command cmd)
            {
                bool active = page == pane;
                Text(g, label, cx, 80, 15, active ? Blue : Muted, active, StringAlignment.Center);
                if (active) Glass.Fill(g, new(cx - 22, 98, 44, 3), 1.5f, Blue);
                buttons.Add((new RectangleF(cx - 53, 60, 106, 42), cmd));
            }
            Tab(75, "外观", Pane.Appearance, Command.Appearance);
            Tab(181, "桌面", Pane.Desktop, Command.Desktop);
            Tab(287, "壁纸", Pane.Wallpaper, Command.Wallpaper);
        }
        else
        {
            string title = pane switch
            {
                Pane.Apps => "启动台",
                Pane.Controls => "快捷设置",
                Pane.Tray => "后台应用",
                Pane.Calendar => DateTime.Today.ToString("yyyy 年 M 月"),
                Pane.Info => "窗口预览",
                _ => "Cove"
            };
            Text(g, title, 23, 35, 20, Ink, true);
        }
        Glass.Lens(g, new(w - 51, 20, 29, 29), 15, 112);
        using var cross = new Pen(Muted, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(cross, w - 41, 30, w - 32, 39);
        g.DrawLine(cross, w - 41, 39, w - 32, 30);

        switch (builtPane)
        {
            case Pane.Appearance:
                Text(g, "玻璃材质", 24, 124, 14, Muted, true);
                Segment(139, ["液态", "磨砂", "纯色"], (int)State.Material, Command.Clear);
                Text(g, "图标间距与大小", 24, 198, 14, Muted, true);
                Segment(213, ["紧凑", "标准", "舒展"], State.SizeMode, Command.Small);
                Toggle(281, "悬停放大", State.Zoom, Command.Zoom);
                Toggle(323, "过渡动画", State.Animate, Command.Animate);
                Toggle(365, "显示顶部状态栏", State.MenuBar, Command.MenuBar);
                break;
            case Pane.Desktop:
                Toggle(131, "独立桌面模式", Options.Desktop, Command.DesktopMode);
                Toggle(174, "自动隐藏 Dock", Options.DockAutoHide, Command.DockAutoHide,
                    Options.DockAutoHide ? "鼠标移至屏幕底边唤出" : "保持常显");
                Toggle(217, "在所有显示器上显示", Options.AllScreens, Command.AllScreens);
                Toggle(260, "登录后启动 Cove", Options.StartOnLogin, Command.StartOnLogin);
                Toggle(303, "隐藏 Windows 任务栏", Options.HideTaskbar, Command.TaskbarHide);
                Text(g, Options.Desktop ? "全屏时不唤出  ·  退出时恢复任务栏" : "自动隐藏和任务栏选项在桌面模式下生效", 24, 335, 12, Muted);
                Button(new(22, 351, 318, 34), "退出 Cove", Command.Exit);
                break;
            case Pane.Wallpaper:
                var save = g.Save();
                using (var cut = Glass.Round(new(22, 119, 318, 136), 16)) g.SetClip(cut);
                float fill = Math.Max(318f / Wall.Width, 136f / Wall.Height);
                float iw = Wall.Width * fill, ih = Wall.Height * fill;
                g.DrawImage(Wall, new RectangleF(w / 2 - iw / 2, 187 - ih / 2, iw, ih));
                g.Restore(save);
                Text(g, Fallback ? "图片不可用，暂用默认背景" : FollowsSystem ? "跟随系统壁纸" : "仅用于 Cove 外观，不更改系统壁纸", 24, 275, 13.5f, Muted);
                Button(new(22, 294, 154, 40), "选择图片…", Command.Open, true);
                Button(new(186, 294, 154, 40), "跟随系统壁纸", Command.Follow);
                Button(new(22, 344, 318, 38), "Windows 背景设置   ↗", Command.Personalize);
                break;
            case Pane.Controls: DrawControls(g); break;
            case Pane.Tray: DrawTray(g); break;
            case Pane.Apps:
                if (live) { DrawLauncher(g); break; }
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
                Text(g, "Windows 11 桌面   /   " + Application.ProductVersion.Split('+')[0], 24, 78, 14, Muted);
                Text(g, "右键 Dock 设置图标可管理任务栏或退出。", 24, 111, 13.5f, Ink);
                Text(g, "F2    桌面设置          F3    快捷设置", 24, 153, 14, Ink);
                Text(g, "F5    刷新应用          Ctrl + O    选择壁纸", 24, 186, 14, Ink);
                Text(g, "Esc   收起面板", 24, 219, 14, Ink);
                Button(new(22, 251, 318, 38), "打开桌面设置", Command.Settings, true);
                break;
        }
        buttons.Add((new(w - 55, 16, 38, 38), Command.Close));
    }

    private void DrawPanel(Graphics g)
    {
        float t = State.Reveal.Value;
        var origin = new Point(panelArea.X - Padding, panelArea.Y - Padding);
        if (t < 1)
        {
            // Modulate cached alpha directly, preserving transparent corners and shadow.
            using var opacity = new ImageAttributes();
            opacity.SetColorMatrix(new ColorMatrix { Matrix33 = t });
            origin.Y += PanelOffset;
            var bitmap = panel!;
            g.DrawImage(bitmap, new Rectangle(origin, bitmap.Size), 0, 0, bitmap.Width, bitmap.Height,
                GraphicsUnit.Pixel, opacity);
        }
        else
        {
            g.DrawImageUnscaled(panel!, origin);
            PanelReflections(g);
        }
        if (builtPane == Pane.Tray) DrawTrayHover(g, t);
        if (keyboard >= 0 && t == 1)
        {
            var area = Physical(buttons[keyboard].rect);
            area.Offset(panelArea.Location);
            using var stroke = new Pen(Blue, Scale * 2);
            using var outline = Glass.Round(area, 10 * Scale);
            g.DrawPath(stroke, outline);
        }
    }
}
