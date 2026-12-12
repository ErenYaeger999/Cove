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
    internal bool AmbiguousProfile { get; init; }
    // An explicit AppID can identify a running window without telling us
    // how to start another instance in that same Win32 profile.
    internal bool NeedsProfileSelector { get; init; }
    internal bool CanCloseWindows => !IsGroup && Running && (Windows.Count == 1 ||
        (!AmbiguousProfile && DockModel.SameIdentity(this)));
    internal bool CanStillClose(DockApp? current) => CanCloseWindows && current is { CanCloseWindows: true } &&
        Key == current.Key && Pin == current.Pin && Windows.All(w => current.Windows.Any(now =>
            w.Handle == now.Handle && w.OwnerProcess == now.OwnerProcess && w.AppId == now.AppId));
    internal string SortId { get; init; } = DockModel.SortId(Key, Pin);
    internal string FirstId => IsGroup ? Members[0].SortId : SortId;
}

internal static class DockModel
{
    private static readonly StringComparer Match = StringComparer.OrdinalIgnoreCase;
    private static bool Same(string? a, string? b) => !string.IsNullOrWhiteSpace(a) && Match.Equals(a, b);

    private static string Hash(string key) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(key.ToUpperInvariant())));

    internal static string SortId(string key, AppLink? link)
    {
        // A local shortcut can be edited or renamed. Its filename identifies the
        // file for deletion, but only its current target can inherit a window's slot.
        if (link is { LocalId: not null } && string.IsNullOrWhiteSpace(link.Arguments))
        {
            if (link.AppId is { Length: > 0 } id) return Hash("id:" + id);
            if (link.Executable is { Length: > 0 } exe) return Hash("exe:" + exe);
        }
        return key.StartsWith("window:", StringComparison.Ordinal) ? key : Hash(key);
    }

    internal static bool SameIdentity(DockApp app)
    {
        var first = app.Windows[0];
        if (first.AppId is { Length: > 0 } id)
            return (app.Pin?.AppId == null || Same(id, app.Pin.AppId)) &&
                app.Windows.All(w => Same(id, w.AppId));
        if (app.Pin?.AppId is { } expected && !Same(expected, "Microsoft.Windows.Explorer")) return false;
        return string.IsNullOrWhiteSpace(app.Pin?.Arguments) && app.Windows.All(w =>
            string.IsNullOrWhiteSpace(w.AppId) && Same(first.Executable, w.Executable));
    }

    // Shell shortcut targets can share an AppID. Keep the pin itself stable and
    // only assign a given window once. Prefer explicit identity over a name.
    private static int Score(AppLink pin, AppWindow window)
    {
        bool id = Same(pin.AppId, window.AppId);
        if (!id && !string.IsNullOrWhiteSpace(pin.AppId) && !string.IsNullOrWhiteSpace(window.AppId)) return 0;
        bool path = Same(pin.Executable, window.Executable);
        bool explorer = Same(window.Executable == null ? null : Path.GetFileName(window.Executable), "explorer.exe")
            && Same(pin.AppId, "Microsoft.Windows.Explorer");
        if (!id && !path && !explorer) return 0;
        return (id ? 8 : 0) + (path ? 4 : 0) + (explorer ? 2 : 0);
    }

    private static string Key(AppWindow window) => window.AppId is { Length: > 0 } id ? "id:" + id :
        window.Executable is { Length: > 0 } exe ? "exe:" + exe : "window:" + window.Handle;

    internal static DockApp[] Group(IReadOnlyList<AppLink> pins, IReadOnlyList<AppWindow> windows,
        IReadOnlyList<DockApp> previous)
    {
        var pinned = pins.DistinctBy(p => p.Launch, Match).ToArray();
        var buckets = pinned.Select(_ => new List<AppWindow>()).ToArray();
        var rest = new Dictionary<string, List<AppWindow>>(Match);
        var ambiguous = new HashSet<string>(Match);
        // Count even pins with no running window. An unpinned Work window
        // can share its executable with a closed, pinned Personal profile.
        var identities = windows.Select(w => (w.Executable, w.AppId))
            .Concat(pinned.Select(p => (p.Executable, p.AppId)));
        var sharedPaths = identities.Where(a => a.Executable != null && a.AppId != null)
            .GroupBy(a => a.Executable!, Match)
            .Where(group => group.Select(a => a.AppId).Distinct(Match).Skip(1).Any())
            .Select(group => group.Key).ToHashSet(Match);
        // Closing the other profile doesn't turn an existing window into
        // the default profile. Keep that evidence while the window survives.
        foreach (var app in previous)
            if (app.NeedsProfileSelector)
                foreach (var old in app.Windows)
                    if (old.Executable != null && windows.Any(w => w.Handle == old.Handle &&
                        w.OwnerProcess == old.OwnerProcess && Same(w.Executable, old.Executable)))
                        sharedPaths.Add(old.Executable);
        bool NeedsSelector(string? exe, string? id) => exe != null && sharedPaths.Contains(exe) &&
            id?.Contains('!') != true && !Same(id, "Microsoft.Windows.Explorer") &&
            !Same(Path.GetFileName(exe), "explorer.exe");
        foreach (var window in windows.DistinctBy(w => w.Handle))
        {
            int index = -1, best = 0;
            bool uncertain = false;
            for (int i = 0; i < pinned.Length; i++)
            {
                int value = Score(pinned[i], window);
                if (value == 0 || value < best) continue;
                if (value > best) { best = value; index = i; uncertain = false; continue; }
                var prior = pinned[index];
                if (!Match.Equals(prior.AppId, pinned[i].AppId) || prior.Arguments != pinned[i].Arguments ||
                    !Match.Equals(prior.Executable, pinned[i].Executable)) uncertain = true;
                if (prior.HiddenInDock && !pinned[i].HiddenInDock) index = i;
            }
            if (index >= 0 && best < 8 && window.Executable != null &&
                (sharedPaths.Contains(window.Executable) || !string.IsNullOrWhiteSpace(pinned[index].Arguments)))
                uncertain = true;
            if (index >= 0 && !uncertain) { buckets[index].Add(window); continue; }
            var key = Key(window);
            if (uncertain) ambiguous.Add(key);
            if (!rest.TryGetValue(key, out var group)) rest[key] = group = [];
            group.Add(window);
        }
        var items = new List<DockApp>();
        for (int i = 0; i < pinned.Length; i++)
        {
            var link = pinned[i];
            if (link.HiddenInDock && buckets[i].Count == 0) continue;
            string name = link.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? link.Name[..^4] : link.Name;
            items.Add(new("pin:" + link.Launch, Friendly(name), link, buckets[i])
            {
                NeedsProfileSelector = NeedsSelector(link.Executable, link.AppId) ||
                    buckets[i].Any(w => NeedsSelector(w.Executable, w.AppId))
            });
        }
        // Z-order changes on every activation. Keep the user's targets stationary.
        foreach (var key in previous.Select(a => a.Key).Concat(rest.Keys).Distinct(Match))
            if (rest.TryGetValue(key, out var group))
                items.Add(new(key, Friendly(group[0].Name), null, group)
                {
                    AmbiguousProfile = ambiguous.Contains(key),
                    NeedsProfileSelector = group.Any(w => NeedsSelector(w.Executable, w.AppId))
                });
        // A profile-less running bucket can now coexist with a local pin for
        // the same executable. Give the pin its own stable shortcut slot.
        var used = items.Where(a => a.Pin?.LocalId == null).Select(a => a.SortId).ToHashSet();
        for (int i = 0; i < items.Count; i++)
            if (items[i].Pin?.LocalId != null && !used.Add(items[i].SortId))
                items[i] = items[i] with { SortId = Hash(items[i].Key) };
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
