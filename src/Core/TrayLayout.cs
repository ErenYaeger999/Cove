using System.IO;
using System.Text.Json;

namespace Cove;

// One layout for every display. The tray supplies stable keys, never icon
// handles, tooltips or paths. Missing applications keep their saved places.
internal sealed class TrayLayout
{
    private const int MaxPins = 3, MaxBytes = 256 * 1024;
    private sealed record Saved(string[]? Pinned, string[]? Order);
    private readonly HashSet<string> pinned = [];
    private readonly List<string> order = [];
    private readonly string path;

    private TrayLayout(string path) => this.path = path;
    internal static TrayLayout Load() =>
        Load(Path.Combine(Path.GetDirectoryName(DesktopOptions.Location)!, "tray.json"));

    private static bool Valid(string? key) => !string.IsNullOrWhiteSpace(key);

    internal static TrayLayout Load(string path)
    {
        var layout = new TrayLayout(path);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= MaxBytes &&
                JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(path)) is { } data)
            {
                layout.pinned.UnionWith((data.Pinned ?? []).Where(Valid).Distinct().Take(MaxPins));
                layout.order.AddRange((data.Order ?? []).Where(Valid).Distinct());
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return layout;
    }

    internal bool Save()
    {
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Saved([.. pinned], [.. order]));
            if (bytes.Length > MaxBytes) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    internal bool HasPins => pinned.Count > 0;
    internal bool IsPinned(string key) => pinned.Contains(key);
    internal void ClearPins() => pinned.Clear();
    internal bool TogglePin(string key)
    {
        if (pinned.Remove(key)) return true;
        return Valid(key) && pinned.Count < MaxPins && pinned.Add(key);
    }

    internal IReadOnlyList<string> Order(IReadOnlyList<string> activeKeys)
    {
        var remaining = activeKeys.Where(Valid).ToHashSet();
        var result = new List<string>(remaining.Count);
        foreach (var key in order)
            if (remaining.Remove(key)) result.Add(key);
        foreach (var key in activeKeys)
            if (remaining.Remove(key)) result.Add(key);
        return result;
    }

    // An empty destination means drop after the last item. Ignore stale
    // drops when either application has exited during the drag.
    internal void Move(string key, string beforeKey, IReadOnlyList<string> activeKeys)
    {
        if (!Valid(key) || key == beforeKey || !activeKeys.Contains(key) ||
            (beforeKey != "" && (!Valid(beforeKey) || !activeKeys.Contains(beforeKey)))) return;
        var known = order.ToHashSet();
        foreach (var item in activeKeys)
            if (Valid(item) && known.Add(item)) order.Add(item);
        order.Remove(key);
        order.Insert(beforeKey == "" ? order.Count : order.IndexOf(beforeKey), key);
    }
}
