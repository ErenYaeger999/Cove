using System.IO;

namespace Cove;

internal static class DockChecks
{
    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        DockApp[] apps = [
            new("pin:alpha", "Alpha", new("Alpha", "A.lnk", @"C:\Alpha.exe", null), []),
            new("pin:beta", "Beta", null, [new(22, "Beta", null, null, true)]),
            new("pin:gamma", "Gamma", null, [new(33, "Gamma", null, null, false)])];
        using var scene = new Scene();
        scene.SetBackground(new Bitmap(960, 720, Glass.Argb), 1, false);
        var order = scene.Arrangement;
        Expect(order.Move(apps, apps[0], apps[2], false), "Cannot move a Dock slot.");
        scene.SetApps(apps, []);
        Expect(scene.GetApp(scene.IconCommand(3)) == apps[0] && scene.GetApp(Command.App) == apps[0],
            "Dock order changed the launcher's application identity.");
        Expect(order.Move(apps, apps[1], apps[2], true), "Cannot group Dock slots.");
        scene.SetApps(apps, []);
        var group = scene.GetApp(scene.IconCommand(1))!;
        DockPreview.CheckInteractions(scene, group);
        Expect(group.IsGroup && group.Active && group.Windows.Count == 2 && scene.State.Count == 5,
            "Incorrect Dock folder or active window.");
        Expect(!DockFiles.Accepts(group) && DockFiles.Accepts(apps[0]), "File target selection failed.");
        scene.Attention.Add(33);
        using (scene.Snapshot()) { }
        string path = Path.Combine(Path.GetTempPath(), $"Cove-Dock-{Guid.NewGuid():N}.json");
        try
        {
            Expect(order.Save(path) && !File.ReadAllText(path).Contains("pin:"), "Unexpected Dock settings.");
            var loaded = DockArrangement.Load(path);
            var single = loaded.Project([apps[1], apps[0]]);
            Expect(single[0] == apps[1] && single.Length == 2, "Unavailable app left an empty slot.");
            var restored = loaded.Project(apps);
            Expect(restored[0].Members.SequenceEqual(new[] { apps[2], apps[1] }), "Group order did not survive reload.");
            loaded.Split(restored[0]);
            Expect(loaded.Project(apps).SequenceEqual(new[] { apps[2], apps[1], apps[0] }), "Split lost a member.");
            loaded.Reset();
            Expect(loaded.Project(apps).SequenceEqual(apps), "Cannot restore original order.");
            File.WriteAllText(path, "[[null],");
            Expect(!DockArrangement.Load(path).Customized, "Corrupt Dock settings were accepted.");
        }
        finally { File.Delete(path); }
        string folder = Path.Combine(Path.GetTempPath(), $"Cove-Pins-{Guid.NewGuid():N}");
        try
        {
            var pin = apps[0].Pin!;
            Expect(DockPins.Toggle(apps[0], folder), "Cannot unpin a Windows entry locally.");
            var pins = DockPins.Read([pin], folder);
            Expect(DockModel.Group(pins, [], []).Length == 0, "Hidden shortcut remained pinned.");
            var running = DockModel.Group(pins, [new(11, pin.Name, pin.Executable, null, false)], []).Single();
            Expect(running.Running && !running.Pinned && running.Pin?.Launch == pin.Launch,
                "Unpinning lost the running window or its original shortcut.");
            Expect(DockPins.Toggle(running, folder) && DockPins.Read([pin], folder).Single() == pin,
                "Re-pinning did not restore the Windows shortcut.");
            Expect(DockPins.Toggle(apps[0], folder) && DockPins.RestoreHidden(folder) &&
                DockPins.Read([pin], folder).Single() == pin, "Restore hidden system shortcuts failed.");
            Expect(!RunningApps.RequestClose(running.Windows[0] with { Handle = 0 }), "Invalid window accepted.");
        }
        finally
        {
            File.Delete(Path.Combine(folder, "hidden.json"));
            if (Directory.Exists(folder)) Directory.Delete(folder);
        }
        string[] files = [@"C:\folder one\a & b.txt", @"C:\folder two\样例.txt"];
        var command = DockFiles.FileCommand(@"C:\Alpha.exe", files);
        Expect(!command.UseShellExecute && command.ArgumentList.SequenceEqual(files),
            "Dropped paths must remain separate literal file arguments.");
    }
}
