using System.IO;
using System.Text.Json;

namespace Cove;

internal enum QuickTile { Network, Bluetooth, Power, Input, Display, NightLight, Notifications, Hotspot, Sound, Accessibility }

internal static class Quick
{
    internal const Command Edit = (Command)600, Devices = (Command)601, Mixer = (Command)602,
        Dim = (Command)603, Brighten = (Command)604, Previous = (Command)605, Play = (Command)606,
        Next = (Command)607, Bluetooth = (Command)608, Display = (Command)609, NightLight = (Command)610,
        Notifications = (Command)611, Hotspot = (Command)612, Accessibility = (Command)613;

    internal static (string Label, Command Action, string Glyph) Item(QuickTile tile) => tile switch
    {
        QuickTile.Network => ("网络", Command.SystemNetwork, "\uE701"),
        QuickTile.Bluetooth => ("蓝牙", Bluetooth, "\uE702"),
        QuickTile.Power => ("电源", Command.SystemPower, "\uE7E8"),
        QuickTile.Input => ("输入语言", Command.SystemInput, "\uE765"),
        QuickTile.Display => ("显示", Display, "\uE7F4"),
        QuickTile.NightLight => ("夜间模式", NightLight, "\uE708"),
        QuickTile.Notifications => ("通知", Notifications, "\uEA8F"),
        QuickTile.Hotspot => ("移动热点", Hotspot, "\uE88A"),
        QuickTile.Sound => ("声音", Command.SystemVolume, "\uE767"),
        QuickTile.Accessibility => ("辅助功能", Accessibility, "\uE776"),
        _ => throw new ArgumentOutOfRangeException(nameof(tile))
    };

    internal static QuickTile[] Defaults => [QuickTile.Network, QuickTile.Bluetooth, QuickTile.Power, QuickTile.Input];
    internal static QuickTile[] Replace(QuickTile[] tiles, int slot, QuickTile choice)
    {
        var next = (QuickTile[])tiles.Clone();
        int other = Array.IndexOf(tiles, choice);
        if (other >= 0) next[other] = tiles[slot];
        next[slot] = choice;
        return next;
    }

    private static string LayoutFile => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "Cove", "quick.json");

    internal static QuickTile[] Parse(string json)
    {
        try
        {
            var names = JsonSerializer.Deserialize<string[]>(json);
            if (names is not { Length: 4 }) return Defaults;
            var tiles = new QuickTile[4];
            for (int i = 0; i < 4; i++)
                if (!Enum.TryParse(names[i], out tiles[i]) || !Enum.IsDefined(tiles[i])) return Defaults;
            return tiles.Distinct().Count() == 4 ? tiles : Defaults;
        }
        catch (JsonException) { return Defaults; }
    }

    internal static QuickTile[] Load()
    {
        try
        {
            var file = new FileInfo(LayoutFile);
            if (file.Exists && file.Length <= 2048) return Parse(File.ReadAllText(file.FullName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return Defaults;
    }

    // Publish a complete file so a second monitor never reads a partial layout.
    internal static bool Save(QuickTile[] tiles)
    {
        string file = LayoutFile, temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(tiles.Select(t => t.ToString()).ToArray()));
            File.Move(temp, file, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }
}

internal sealed record QuickStatus(string? Output = null, bool? Bluetooth = null, int? Brightness = null,
    TrackInfo? Track = null, string? BluetoothDevice = null);
internal sealed record TrackInfo(string Title, string Artist, bool Playing, bool Previous, bool Play, bool Next);
