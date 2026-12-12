namespace Cove;

internal static class HeaderMediaChecks
{
    internal static void Run()
    {
        CheckHeader(1010, 760, 1.25f); // 808 DIP, the narrowest layout
        CheckHeader(1680, 720, 1);
    }

    private static void CheckHeader(int width, int height, float scale)
    {
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException($"Header media ({width}px): {label}");
        }

        using var scene = new Scene();
        scene.ApplyOptions(new DesktopOptions { Desktop = true, Animate = false });
        scene.SetBackground(new Bitmap(width, height, Glass.Argb), scale, true);
        // Reuse the same transparent surface to expose stale text and icons.
        using var strip = new Bitmap(width, scene.HeaderDirty.Height, Glass.Argb);
        int scanY = (int)MathF.Round(17 * scene.Scale);
        Command[] Scan(Rectangle? dirty = null)
        {
            using (var g = Graphics.FromImage(strip)) scene.Paint(g, dirty ?? scene.HeaderDirty);
            return Enumerable.Range(0, width).Select(x => scene.Hit(new Point(x, scanY))).ToArray();
        }
        bool Changed(Bitmap before, Func<int, bool> column)
        {
            for (int x = 0; x < width; x++)
                if (column(x))
                    for (int y = 0; y < strip.Height; y++)
                        if (strip.GetPixel(x, y) != before.GetPixel(x, y)) return true;
            return false;
        }

        var empty = Scan();
        using var idle = (Bitmap)strip.Clone();
        Command[] fixedItems = [Command.About, Command.Input, Command.Power, Command.Volume, Command.Network, Command.Clock];
        Command[] transport = [Quick.Previous, Quick.Play, Quick.Next];
        Check(fixedItems.All(c => empty.Contains(c)), "missing status or help");
        Check(empty.Contains(Command.Media) && !transport.Any(c => empty.Contains(c)), "empty session entry");
        int statusStart = Array.IndexOf(empty, Command.Input);
        int mediaEnd = Array.LastIndexOf(empty, Command.Media) + 1;
        Check(Math.Abs(statusStart - mediaEnd - 14 * scene.Scale) <= 1, "idle media not anchored to input");
        scene.Act(Command.Media);
        Check(scene.State.Panel == Pane.Controls, "empty entry did not open controls");
        scene.Act(Command.Close);

        var track = new TrackInfo(new string('曲', 512), new string('A', 400), true, true, true, true);
        scene.SetHeaderTrack(track);
        var playing = Scan();
        using var active = (Bitmap)strip.Clone();
        Check(playing.Contains(Command.Media), "long title lost its entry");
        Check(playing.Where(c => transport.Contains(c)).Distinct().SequenceEqual(transport), "transport order");
        int nextEnd = Array.LastIndexOf(playing, Quick.Next) + 1;
        Check(Math.Abs(scene.MediaDamage.Right - 2 - mediaEnd) <= 1, "playing media shifted from input");
        Check(Math.Abs(mediaEnd - nextEnd - 5 * scene.Scale) <= 1 &&
            playing[nextEnd..statusStart].All(c => c == Command.None), "active media right padding");
        Check(Enumerable.Range(0, width).All(x => !fixedItems.Contains(empty[x]) || playing[x] == empty[x]),
            "long title displaced status or help");
        // The clock can change between frames. Compare only the other icons.
        Check(!Changed(idle, x => empty[x] == Command.About || Scene.IsStatus(empty[x])), "title overpainted icons");

        Check(scene.StatusText(Quick.Play) == "暂停", "playing action");
        scene.SetHeaderTrack(track with { Playing = false });
        Check(scene.StatusText(Quick.Play) == "播放", "paused action");
        Check(Scan().SequenceEqual(playing), "pause moved the controls");
        Check(Changed(active, x => playing[x] == Quick.Play), "play/pause glyph did not change");
        foreach (var key in transport)
        {
            scene.SetHeaderTrack(track with
            {
                Previous = key != Quick.Previous, Play = key != Quick.Play, Next = key != Quick.Next
            });
            var limited = Scan();
            Check(playing.Select(c => c == key ? Command.None : c).SequenceEqual(limited),
                $"disabled key {(int)key} transferred or displaced a hit");
        }

        scene.SetHeaderTrack(track);
        scene.Act(Command.Media);
        Check(scene.State.Panel == Pane.Controls, "track title did not open controls");
        scene.SetQuick(new(Track: track));
        scene.Act(Command.Close);
        scene.ForgetQuickDetails();
        Check(!scene.HasPanel && Scan().SequenceEqual(playing), "panel dismissal lost header controls");
        scene.RevealDock(false, 1);
        Check(Scan().SequenceEqual(playing), "Dock hiding displaced media");
        using (var g = Graphics.FromImage(strip)) scene.PaintHeaderHits(g, scene.HeaderDirty, false);
        Check(Enumerable.Range(0, width).All(x =>
            playing[x] == Command.None || strip.GetPixel(x, scanY).A != 0), "control lost its mouse target");
        Check(strip.GetPixel((int)(110 * scale), scanY).A == 0, "blank header must pass input");
        using (var g = Graphics.FromImage(strip)) scene.PaintHeaderHits(g, scene.HeaderDirty, true);
        Check(Enumerable.Range(0, width).All(x => strip.GetPixel(x, scanY).A == 0), "Shift must pass all input");
        scene.ApplyOptions(scene.Options with { MenuBar = false });
        Check(Scan().All(c => c == Command.None), "hidden header accepted a hit");
        Check(Enumerable.Range(0, width).All(x => strip.GetPixel(x, scanY).A == 0), "hidden header left pixels");
        scene.ApplyOptions(scene.Options with { MenuBar = true });
        scene.RevealDock(true, 0);
        Check(Scan().SequenceEqual(playing), "revealed header lost the session");
        scene.Act(Command.MenuBar);
        Check(Scan().All(c => c == Command.None), "disabled header accepted a hit");
        scene.Act(Command.MenuBar);
        Check(Scan().SequenceEqual(playing), "enabled header lost the session");
        var previous = scene.MediaDamage;
        scene.SetHeaderTrack(null);
        Check(Scan(Rectangle.Union(previous, scene.MediaDamage)).SequenceEqual(empty), "expired session retained hits");
        Check(!Changed(idle, x => x < statusStart), "expired session left stale pixels");
    }
}
