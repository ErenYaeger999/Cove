using System.IO;
using System.Text.Json;

namespace Cove;

// A row is either one ID or a folder of IDs. Missing apps keep their place
// without acquiring a launch target from the settings file.
internal sealed class DockArrangement
{
    private readonly List<List<string>> rows = [];

    internal static DockArrangement Load(string path)
    {
        var result = new DockArrangement();
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 256 * 1024) return result;
            var saved = JsonSerializer.Deserialize<string?[]?[]>(File.ReadAllBytes(path));
            var found = new HashSet<string>();
            foreach (var row in saved ?? [])
            {
                if (row == null) continue;
                var ids = row.OfType<string>().Where(id => id.Length == 64 &&
                    id.All(char.IsAsciiHexDigit) && found.Add(id)).ToList();
                if (ids.Count > 0) result.rows.Add(ids);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return result;
    }

    internal bool Save(string path)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var stable = rows.Select(row => row.Where(id => id.Length == 64).ToArray()).Where(row => row.Length > 0);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(stable));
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

    internal DockApp[] Project(DockApp[] apps)
    {
        if (rows.Count == 0) return apps;
        // Never lose a launcher or throw on the UI thread if two entries claim
        // the same saved slot. Only the first participates in that saved row.
        var available = new Dictionary<string, DockApp>();
        foreach (var app in apps) available.TryAdd(app.SortId, app);
        var placed = new HashSet<string>();
        var slots = new List<DockApp>();
        foreach (var row in rows)
        {
            var members = new List<DockApp>();
            foreach (var id in row)
                if (available.Remove(id, out var app))
                {
                    members.Add(app);
                    placed.Add(app.Key);
                }
            if (members.Count == 0) continue;
            if (members.Count == 1) slots.Add(members[0]);
            else
            {
                string label = members[0].Name + "、" + members[1].Name + (members.Count > 2 ? " 等" : "");
                slots.Add(new("group:" + row[0], label, null, members.SelectMany(a => a.Windows).ToArray())
                { Members = [.. members] });
            }
        }
        slots.AddRange(apps.Where(app => !placed.Contains(app.Key)));
        return [.. slots];
    }

    internal bool Move(DockApp[] apps, DockApp from, DockApp onto, bool merge)
    {
        if (from.FirstId == onto.FirstId) return false;
        var known = rows.SelectMany(row => row).ToHashSet();
        foreach (var app in apps)
            if (known.Add(app.SortId)) rows.Add([app.SortId]);
        int source = rows.FindIndex(row => row.Contains(from.FirstId));
        int destination = rows.FindIndex(row => row.Contains(onto.FirstId));
        if (source < 0 || destination < 0 || source == destination) return false;
        var moving = rows[source];
        if (merge) rows[destination].AddRange(moving);
        rows.RemoveAt(source);
        if (!merge) rows.Insert(destination, moving);
        return true;
    }

    internal bool Grouped(DockApp app) => rows.Any(row => row.Count > 1 && row.Contains(app.FirstId));

    internal void Split(DockApp app)
    {
        int index = rows.FindIndex(row => row.Contains(app.FirstId));
        if (index < 0) return;
        var row = rows[index];
        rows.RemoveAt(index);
        rows.InsertRange(index, row.Select(id => new List<string> { id }));
    }

    internal void Reset() => rows.Clear();
    internal bool Customized => rows.Count > 0;
}
