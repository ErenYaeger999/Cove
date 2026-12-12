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
        CheckOwnership();
        CheckSortIds();
        CheckIconRefresh();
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

    private static void CheckIconRefresh()
    {
        using var scene = new Scene();
        var pin = new AppLink("Alpha", "A.lnk", @"C:\Alpha.exe", null);
        var app = new DockApp("pin:A.lnk", pin.Name, pin, []);
        scene.SetApps([app], []); // first extraction failed
        var running = app with { Windows = [new(11, pin.Name, pin.Executable, null, true)] };
        Expect(!DesktopFeed.NeedsIcon(running, scene.Apps, false) && DesktopFeed.NeedsIcon(app, scene.Apps, true),
            "Manual refresh should retry icon extraction without loading on every activation.");
        scene.SetApps([app], new() { [app.Key] = new Bitmap(8, 8) });
        scene.SetApps([running], []);
        Expect(scene.ResolvedIcons == 1, "An unchanged app lost its cached icon.");
        var changed = app with { Pin = pin with { Executable = @"C:\Other.exe" } };
        Expect(DesktopFeed.NeedsIcon(changed, scene.Apps, false), "Retargeted pin skipped icon extraction.");
        scene.SetApps([changed], []);
        Expect(scene.ResolvedIcons == 0, "Retargeted pin inherited the previous application's icon.");
    }

    private static void CheckOwnership()
    {
        const string exe = @"C:\Editor.exe";
        var personal = new AppLink("Personal", "Personal.lnk", exe, "Editor.Personal", "--profile=Personal");
        var work = new AppLink("Work", "Work.lnk", exe, "Editor.Work", "--profile=Work");
        var p = new AppWindow(101, "Editor", exe, personal.AppId, false);
        var w = p with { Handle = 102, AppId = work.AppId };
        var apps = DockModel.Group([personal], [p, w], []);
        Expect(apps.Length == 2 && apps[0].Windows.Single() == p && apps[1].Windows.Single() == w &&
            !DockPins.Same(personal, work with { Arguments = personal.Arguments }),
            "A shared executable merged two explicit profile identities.");
        static bool Blocked(DockApp app) => !DockFiles.Accepts(app) && !DockFiles.CanRelaunch(app) &&
            !DockPins.CanToggle(app) && app.CanCloseWindows;
        var unpinned = DockModel.Group([], [p, w], []);
        Expect(DockFiles.Accepts(apps[0]) && Blocked(apps[1]) &&
            Blocked(DockModel.Group([personal], [w], []).Single(a => a.Running)) &&
            unpinned.All(Blocked) && Blocked(DockModel.Group([], [w], unpinned).Single()),
            "A known profile without a selector could launch the default profile.");
        var noPath = DockModel.Group([work with { Executable = null, Arguments = null }], [p, w], []);
        Expect(noPath.All(a => !DockFiles.Accepts(a)), "A missing shortcut target fell back to a shared executable.");
        var bare = DockModel.Group([personal with { Arguments = null }, work with { Arguments = null }], [p, w], []);
        Expect(bare.All(a => !DockFiles.Accepts(a) && !DockFiles.CanRelaunch(a) && DockPins.CanToggle(a)) &&
            DockModel.Group([personal, work], [p, w], []).All(a => DockFiles.Accepts(a) && DockFiles.CanRelaunch(a)),
            "Only verified profile shortcuts may reopen a shared executable. Existing pins must stay removable.");
        var single = DockModel.Group([], [p], []).Single();
        Expect(DockFiles.Accepts(single) && DockFiles.CanRelaunch(single) && DockPins.CanToggle(single),
            "Single-profile desktop applications lost normal launch actions.");
        var hidden = personal with { Launch = "Hidden.lnk", HiddenInDock = true };
        var visible = DockModel.Group([hidden, personal], [p], []).Single();
        Expect(visible.Pin == personal && visible.Running, "A hidden pin captured a visible pin's window.");
        var generic = personal with { AppId = null, Arguments = null };
        var split = DockModel.Group([generic], [p, w], []);
        Expect(!DockPins.Same(generic, work with { Arguments = null }) && split.Length == 3 &&
            !split[0].Running && split.Skip(1).All(a => a.Windows.Count == 1),
            "An unqualified shortcut merged distinct explicit profiles.");
        var unknown = DockModel.Group([personal, work],
            [p with { AppId = null }, w with { AppId = null }], []).Single(a => a.Running);
        Expect(!unknown.Pinned && unknown.AmbiguousProfile && !unknown.CanCloseWindows && !DockFiles.Accepts(unknown),
            "Ambiguous windows were bound to a profile or offered a bulk action.");
        var same = DockModel.Group([personal], [p, w with { AppId = p.AppId }], []).Single();
        Expect(same.CanCloseWindows && !(same with { Windows = [p, w] }).CanCloseWindows,
            "Close all must stay within one application identity.");
        Expect(same.CanStillClose(same) && !same.CanStillClose(same with { Windows = [p] }) &&
            !visible.CanStillClose(visible with { Windows = [p with { AppId = work.AppId }] }) &&
            !visible.CanStillClose(visible with { Windows = [p with { OwnerProcess = 99 }] }),
            "A stale close command survived a changed window identity.");

        var explorer = new AppLink("Explorer", "Explorer.lnk", null, "Microsoft.Windows.Explorer");
        var package = new AppLink("Package", @"shell:AppsFolder\Corp_abc!Editor", null, "Corp_abc!Editor");
        var shell = DockModel.Group([explorer, package], [
            p with { Executable = @"C:\Windows\explorer.exe", AppId = null },
            w with { AppId = package.AppId }], []);
        Expect(shell.Length == 2 && shell.All(a => a.Running && a.Pinned), "Shell pin matching regressed.");
        var packaged = DockModel.Group([], [p with { AppId = "Corp_abc!One" }, w with { AppId = "Corp_abc!Two" }], []);
        Expect(packaged.All(a => DockFiles.Accepts(a) && DockFiles.CanRelaunch(a)),
            "Packaged activation should select the package by ID even when executables are shared.");
    }

    private static void CheckSortIds()
    {
        var window = new AppWindow(1, "Alpha", @"C:\Alpha.exe", null, false);
        var original = DockModel.Group([], [window], []).Single();
        var local = new AppLink("Alpha", original.SortId + ".lnk", window.Executable, null) { LocalId = original.SortId };
        var other = new AppLink("Gamma", "Gamma.lnk", @"C:\Gamma.exe", null);
        var before = DockModel.Group([local, other], [], []);
        var order = new DockArrangement();
        Expect(before[0].SortId == original.SortId && order.Move(before, before[0], before[1], true),
            "A locally pinned application lost its running slot.");
        var edited = local with { Executable = @"C:\Beta.exe", Name = "Beta" };
        var after = DockModel.Group([edited, other], [window], before);
        var projected = order.Project(after);
        Expect(after.Select(a => a.SortId).Distinct().Count() == 3 && projected.Length == 2 &&
            projected[0].Members.Any(a => a.Windows.Contains(window)) && projected[1].Pin == edited,
            "A retargeted shortcut captured its old target's saved group.");
        var collision = after[0] with { SortId = after[2].SortId };
        var defensive = order.Project([collision, after[1], after[2]]);
        Expect(defensive.Length == 2 && defensive[0].Members.Contains(collision) && defensive[1] == after[2],
            "A duplicate slot silently lost an application.");
    }
}
