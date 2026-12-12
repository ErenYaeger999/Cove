using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Cove;

internal sealed record DockApp(string Key, string Name, AppLink? Pin, IReadOnlyList<AppWindow> Windows)
{
    internal bool Running => Windows.Count > 0;
    internal bool Pinned => Pin is { HiddenInDock: false };
    internal bool Active => Windows.Any(w => w.Active);
    internal DockApp[] Members { get; init; } = [];
    internal bool IsGroup => Members.Length > 0;
    // Only persist hashes of stable IDs. An HWND is valid for one session at most.
    internal string SortId { get; } = Pin?.LocalId ?? (Key.StartsWith("window:", StringComparison.Ordinal)
        ? Key : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key.ToUpperInvariant()))));
    internal string FirstId => IsGroup ? Members[0].SortId : SortId;
}

internal static class DockModel
{
    private static readonly StringComparer Match = StringComparer.OrdinalIgnoreCase;
    private static bool Same(string? a, string? b) => !string.IsNullOrWhiteSpace(a) && Match.Equals(a, b);

    // Shell shortcut targets can share an AppID. Keep the pin itself stable and
    // only assign a given window once. Prefer explicit identity over a name.
    private static int Score(AppLink pin, AppWindow window)
    {
        bool id = Same(pin.AppId, window.AppId);
        bool path = Same(pin.Executable, window.Executable);
        bool explorer = Same(window.Executable == null ? null : Path.GetFileName(window.Executable), "explorer.exe")
            && Same(pin.AppId, "Microsoft.Windows.Explorer");
        if (!id && !path && !explorer) return 0;
        return (id ? 8 : 0) + (path ? 4 : 0) + (explorer ? 2 : 0) + (string.IsNullOrWhiteSpace(pin.Arguments) ? 1 : 0);
    }

    private static string Key(AppWindow window) => window.AppId is { Length: > 0 } id ? "id:" + id :
        window.Executable is { Length: > 0 } exe ? "exe:" + exe : "window:" + window.Handle;

    internal static DockApp[] Group(IReadOnlyList<AppLink> pins, IReadOnlyList<AppWindow> windows,
        IReadOnlyList<DockApp> previous)
    {
        var pinned = pins.DistinctBy(p => p.Launch, Match).ToArray();
        var buckets = pinned.Select(_ => new List<AppWindow>()).ToArray();
        var rest = new Dictionary<string, List<AppWindow>>(Match);
        foreach (var window in windows.DistinctBy(w => w.Handle))
        {
            int index = -1, best = 0;
            for (int i = 0; i < pinned.Length; i++)
            {
                int value = Score(pinned[i], window);
                if (value > best) { best = value; index = i; }
            }
            if (index >= 0) { buckets[index].Add(window); continue; }
            var key = Key(window);
            if (!rest.TryGetValue(key, out var group)) rest[key] = group = [];
            group.Add(window);
        }
        var items = new List<DockApp>();
        for (int i = 0; i < pinned.Length; i++)
        {
            var link = pinned[i];
            if (link.HiddenInDock && buckets[i].Count == 0) continue;
            string name = link.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? link.Name[..^4] : link.Name;
            items.Add(new("pin:" + link.Launch, Friendly(name), link, buckets[i]));
        }
        // Z-order changes on every activation. Keep the user's targets stationary.
        foreach (var key in previous.Select(a => a.Key).Concat(rest.Keys).Distinct(Match))
            if (rest.TryGetValue(key, out var group))
                items.Add(new(key, Friendly(group[0].Name), null, group));
        return items.OrderByDescending(item => item.Pinned).ToArray();
    }

    private static string Friendly(string name) => name.Trim().ToLowerInvariant() switch
    {
        "cloudmusic" => "网易云音乐",
        "file explorer" or "explorer" => "文件资源管理器",
        "clash-verge" => "Clash Verge",
        "设置" => "Windows 设置",
        _ => name.Trim()
    };
}
