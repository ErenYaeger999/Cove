using System.IO;

namespace Cove;

internal static class TrayLayoutChecks
{
    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        string path = Path.Combine(Path.GetTempPath(), $"Cove-Tray-{Guid.NewGuid():N}.json");
        try
        {
            string[] ids = ["a", "b", "c", "d"];
            var layout = TrayLayout.Load(path);
            Expect(layout.Order(ids).SequenceEqual(ids) && !ids.Any(layout.IsPinned),
                "Tray defaults changed the icon order or pinned an app.");
            Expect(ids.Take(3).All(layout.TogglePin) && !layout.TogglePin("d") &&
                layout.TogglePin("b") && layout.TogglePin("d"), "Incorrect tray pin limit.");
            layout.Move("c", "a", ids);
            layout.Move("a", "", ids);
            Expect(layout.Save(), "Cannot save tray layout.");
            layout = TrayLayout.Load(path);
            Expect(layout.IsPinned("a") && !layout.IsPinned("b") && layout.IsPinned("c") &&
                layout.IsPinned("d"), "Tray pins changed after reload.");
            Expect(layout.HasPins && !layout.Order(["b"]).Any(layout.IsPinned) && !layout.TogglePin("b"),
                "Offline pins must still expose the reset command when all slots are taken.");
            string[] active = ["b", "a", "d"];
            Expect(layout.Order(active).SequenceEqual(["b", "d", "a"]), "Missing icon left a gap.");
            layout.Move("b", "c", active);
            layout.Move("c", "d", active);
            Expect(layout.Order(ids).SequenceEqual(["c", "b", "d", "a"]), "Stale drag moved an app.");
            layout.Move("a", "b", active);
            layout.ClearPins();
            Expect(!layout.HasPins && layout.TogglePin("b") && layout.TogglePin("b") && !layout.HasPins,
                "Clearing offline pins did not release all slots.");
            Expect(layout.Save(), "Cannot replace tray layout.");
            layout = TrayLayout.Load(path);
            Expect(!ids.Any(layout.IsPinned) && layout.Order(["e", "a", "c", "b", "d", "e"])
                .SequenceEqual(["c", "a", "b", "d", "e"]), "Offline icon position was lost.");

            File.WriteAllText(path, """{"Pinned":["a","a",null,"b","c","d"],"Order":["c",null,"c",""]}""");
            layout = TrayLayout.Load(path);
            Expect(ids.Count(layout.IsPinned) == 3 && !layout.IsPinned("d") &&
                layout.Order(ids).SequenceEqual(["c", "a", "b", "d"]), "Invalid tray data accepted.");
            File.WriteAllText(path, "{");
            layout = TrayLayout.Load(path);
            Expect(!ids.Any(layout.IsPinned) && layout.Order(ids).SequenceEqual(ids),
                "Corrupt tray settings should fall back to defaults.");
        }
        finally { File.Delete(path); }
    }
}
