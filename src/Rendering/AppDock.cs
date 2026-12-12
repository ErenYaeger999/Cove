using System.Drawing.Drawing2D;

namespace Cove;

internal sealed partial class Scene
{
    private readonly Dictionary<string, Bitmap> appIcons = [];
    internal DockApp[] Apps { get; private set; } = [];
    internal DockApp[] DockSlots { get; private set; } = [];
    internal DockArrangement Arrangement { get; set; } = new();
    internal readonly HashSet<nint> Attention = [];
    internal string? PreviewKey, DragSource, DragTarget;
    internal bool MergeTarget, FileTarget;
    private Command[] slotCommands = [];
    internal int ResolvedIcons => appIcons.Count;
    private bool live;
    private int appPage;
    private int PageCount => Math.Max(1, (Apps.Length + 7) / 8);
    private bool Overflow => live && DockSlots.Length + 3 > State.Count;
    private int VisibleApps => State.Count - (Overflow ? 4 : 3);

    // A folder takes one Dock slot, but each of its members has its own
    // launcher entry. Sorting the Dock also leaves the launcher order intact.
    private int FirstOverflowPage()
    {
        if (!Overflow) return 0;
        var slot = DockSlots[VisibleApps];
        var first = slot.IsGroup ? slot.Members[0] : slot;
        return Math.Max(0, Array.IndexOf(Apps, first)) / 8;
    }

    internal bool DockMenuAt(Point pixel) => DockReveal.Value == 1 &&
        (DockSurface.Contains(pixel) || State.IndexAt(pixel.X / Scale, pixel.Y / Scale) >= 0);

    internal (Rectangle Dock, Rectangle Panel) SetApps(DockApp[] apps, Dictionary<string, Bitmap> images)
    {
        live = true;
        var indices = apps.Select((a, i) => (a.Key, i)).ToDictionary(pair => pair.Key, pair => pair.i);
        // Keep a good bitmap after a transient failure, but never reuse it
        // when the shortcut at the same path now opens a different target.
        foreach (var old in Apps)
            if ((images.ContainsKey(old.Key) || !indices.TryGetValue(old.Key, out int i) || apps[i].Pin != old.Pin) &&
                appIcons.Remove(old.Key, out var stale))
                stale.Dispose();
        foreach (var (key, image) in images) appIcons[key] = image;
        Apps = apps;
        // The launcher remains flat, independent of the user's local Dock folders.
        DockSlots = Arrangement.Project(apps);
        slotCommands = DockSlots.Select((a, i) => Command.App + (a.IsGroup ? apps.Length + i : indices[a.Key])).ToArray();
        Attention.RemoveWhere(hwnd => !apps.Any(a => a.Windows.Any(w => w.Handle == hwnd && !w.Active)));
        appPage = Math.Min(appPage, PageCount - 1);
        if (Wall == null) return default;
        var oldDock = DockDirty;
        int count = State.Count;
        LayoutApps();
        bool moved = count != State.Count;
        if (moved)
        {
            plate?.Dispose();
            plate = null;
            // Only preview mode bakes the wallpaper at the settings anchor.
            // Desktop coating and both top panels are independent of Dock size.
            if (!Options.Desktop)
            {
                settingsGlass?.Dispose();
                settingsGlass = null;
            }
        }
        var panelDamage = Rectangle.Empty;
        if (builtPane == Pane.Apps || (moved && !FromTop))
        {
            if (HasPanel)
            {
                panelDamage = PanelDirty;
                PreparePanel(State.Panel, State.Selected, dockChanged: true);
                panelDamage = Rectangle.Union(panelDamage, PanelDirty);
            }
            else ResetPanel();
        }
        return (Rectangle.Union(oldDock, DockDirty), panelDamage);
    }

    private void LayoutApps()
    {
        if (live) State.SetCount(Math.Min(DockSlots.Length + 3, State.MaxSlots));
    }
    internal Command IconCommand(int index)
    {
        if (index < 0 || index >= State.Count) return Command.None;
        if (!live || index == 0) return Command.Icons + index;
        if (index == State.SettingsIndex) return Command.Settings;
        if (index == State.Count - 1) return Command.Bin;
        return index <= VisibleApps ? slotCommands[index - 1] : Command.More;
    }
    internal DockApp? GetApp(Command cmd)
    {
        int index = cmd - Command.App;
        if (index >= 0 && index < Apps.Length) return Apps[index];
        index -= Apps.Length;
        return index >= 0 && index < DockSlots.Length && DockSlots[index].IsGroup ? DockSlots[index] : null;
    }

    private static string Short(string value, int count)
    {
        var indices = System.Globalization.StringInfo.ParseCombiningCharacters(value);
        return indices.Length <= count ? value : value[..indices[count - 1]] + "…";
    }

    internal void DrawApp(Graphics g, DockApp app, RectangleF tile)
    {
        if (app.IsGroup)
        {
            Glass.Fill(g, tile, tile.Width * .25f, Color.FromArgb(198, 235, 241, 252));
            float n = tile.Width;
            for (int i = 0; i < Math.Min(4, app.Members.Length); i++)
                DrawApp(g, app.Members[i], new(tile.X + n * (.09f + i % 2 * .43f),
                    tile.Y + n * (.09f + i / 2 * .43f), .39f * n, .39f * n));
            return;
        }
        if (appIcons.TryGetValue(app.Key, out var bitmap))
        {
            g.DrawImage(bitmap, tile);
            return;
        }
        Glass.Fill(g, tile, tile.Width * .24f, Color.FromArgb(52, 90, 141));
        string initial = app.Name.Length == 0 ? "?" : System.Globalization.StringInfo.GetNextTextElement(app.Name);
        Text(g, initial, tile.X + tile.Width / 2, tile.Y + tile.Height / 2, tile.Width * .49f,
            Color.White, true, StringAlignment.Center);
    }

    private void DrawDock(Graphics g)
    {
        float density = State.Density;
        float cy = State.DockY;
        using var split = new Pen(Color.FromArgb(75, 31, 45, 79), 1);
        foreach (var dx in new[] { State.Center(0) + 39 * density, State.Center(State.Count - 1) - 39 * density })
            g.DrawLine(split, dx, cy - 17 * density, dx, cy + 17 * density);
        for (int i = 0; i < State.Count; i++)
        {
            var tile = State.Tile(i);
            float mid = tile.X + tile.Width / 2;
            var action = IconCommand(i);
            var app = GetApp(action);
            bool showLabel = i == State.Hover && !HasPanel && PreviewKey == null;
            string caption = "";
            if (app != null)
            {
                if (app.Key == DragTarget)
                {
                    Glass.Fill(g, RectangleF.Inflate(tile, 5, 5), tile.Width * .3f,
                        MergeTarget || FileTarget ? Color.FromArgb(232, 32, 120, 243) : Color.FromArgb(154, Color.White));
                }
                if (app.Key == DragSource) tile.Inflate(-tile.Width * .12f, -tile.Height * .12f);
                DrawApp(g, app, tile);
                if (showLabel)
                {
                    if (app.Key == DragTarget)
                        caption = FileTarget ? "用 " + Short(app.Name, 12) + " 打开" :
                            MergeTarget ? "松开以合并应用" : "松开以排序 · 停留以成组";
                    else
                    {
                        caption = Short(app.Name, 18);
                        if (app.IsGroup) caption += "  ·  " + app.Members.Length + " 个应用";
                        else if (app.Windows.Count > 1) caption += "  ·  " + app.Windows.Count;
                    }
                }
                if (Attention.Count > 0 && app.Windows.Any(w => Attention.Contains(w.Handle)))
                {
                    float d = tile.Width * .25f;
                    var badge = new RectangleF(tile.Right - d * .8f, tile.Top - d * .14f, d, d);
                    Glass.Fill(g, RectangleF.Inflate(badge, 1.4f, 1.4f), d, Color.White);
                    Glass.Fill(g, badge, d, Color.FromArgb(243, 57, 77));
                }
            }
            else if (action == Command.More)
            {
                Glass.Fill(g, tile, tile.Width * .24f, Color.FromArgb(200, 46, 65, 96));
                for (int n = -1; n <= 1; n++)
                    Glass.Fill(g, new(mid + tile.Width * (n * .21f - .06f), tile.Y + tile.Height * .44f, tile.Width * .12f, tile.Height * .12f), 5, Color.White);
                caption = "更多应用";
            }
            else
            {
                int source = action switch { Command.Settings => 7, Command.Bin => 8, _ => i };
                g.DrawImage(icons[source], tile);
                caption = Interaction.Labels[source];
                if (source == 7 && UpdateAvailable)
                {
                    float size = tile.Width * .21f;
                    var dot = new RectangleF(tile.Right - size, tile.Top - size * .1f, size, size);
                    Glass.Fill(g, RectangleF.Inflate(dot, 1.5f, 1.5f), size, Color.White);
                    Glass.Fill(g, dot, size, Blue);
                    caption = "设置 · 有新版本";
                }
            }

            if (app?.Running == true || (!live && running.Contains(i)) || (State.Selected == i && HasPanel))
            {
                float span = app?.Active == true ? 11 : 4;
                var p = new RectangleF(mid - span / 2, cy + 27 * density, span, 4);
                Glass.Fill(g, RectangleF.Inflate(p, .65f, .65f), 3, Color.FromArgb(115, 255, 255, 255));
                Glass.Fill(g, p, 2, Color.FromArgb(225, 14, 23, 44));
            }
            if (!showLabel) continue;
            using var font = new Font("Microsoft YaHei UI", 14, GraphicsUnit.Pixel);
            float width = Math.Min(State.Width - 16, 25 + g.MeasureString(caption, font).Width);
            float cx = Math.Clamp(mid, width / 2 + 8, State.Width - width / 2 - 8);
            float y = State.Dock.Top - 48 - density * State.Strength.Value * 13;
            Glass.Fill(g, new(cx - width / 2, y, width, 32), 13, Color.FromArgb(228, 21, 29, 53));
            Text(g, caption, cx, y + 15.5f, 14, Color.White, false, StringAlignment.Center);
        }
    }

    private void DrawLauncher(Graphics g)
    {
        int first = appPage * 8;
        if (Apps.Length == 0) Text(g, "暂无可显示的应用", 181, 174, 15, Muted, false, StringAlignment.Center);
        for (int i = 0; i < 8 && first + i < Apps.Length; i++)
        {
            var app = Apps[first + i];
            float x = 57 + i % 4 * 82.5f, y = 108 + i / 4 * 105;
            DrawApp(g, app, new(x - 24, y - 24, 48, 48));
            string title = app.Name switch
            {
                "Windows 设置" => "系统设置",
                "Microsoft Store" => "应用商店",
                "OMEN Gaming Hub" => "OMEN",
                "Microsoft Edge" => "Edge",
                "Google Chrome" => "Chrome",
                "文件资源管理器" => "资源管理器",
                _ => app.Name
            };
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter
            };
            using var font = new Font("Microsoft YaHei UI", 12.5f, GraphicsUnit.Pixel);
            using var ink = new SolidBrush(Ink);
            g.DrawString(title, font, ink, new RectangleF(x - 40, y + 29, 80, 29), format);
            buttons.Add((new(x - 37, y - 34, 74, 96), Command.App + first + i));
        }
        if (PageCount <= 1) return;
        Text(g, $"{appPage + 1}  /  {PageCount}", 181, 299, 13, Muted, false, StringAlignment.Center);
        void Page(float x, string label, Command command)
        {
            Glass.Fill(g, new(x - 38, 283, 76, 32), 12, Color.FromArgb(160, 255, 255, 255));
            Text(g, label, x, 299, 13, Blue, true, StringAlignment.Center);
            buttons.Add((new(x - 38, 283, 76, 32), command));
        }
        if (appPage > 0) Page(65, "上一页", Command.Previous);
        if (appPage < PageCount - 1) Page(297, "下一页", Command.Next);
    }
}
