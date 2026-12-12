namespace Cove;

internal static class QuickChecks
{
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Quick controls: " + message);
    }

    internal static void Run()
    {
        var swap = Quick.Replace(Quick.Defaults, 0, QuickTile.Power);
        Assert(swap.SequenceEqual([QuickTile.Power, QuickTile.Bluetooth, QuickTile.Network, QuickTile.Input]), "swap");
        var replace = Quick.Replace(swap, 2, QuickTile.Hotspot);
        Assert(replace[2] == QuickTile.Hotspot && swap[2] == QuickTile.Network, "replace");
        Assert(Quick.Parse("""["Power","Bluetooth","Hotspot","Input"]""").SequenceEqual(replace), "load");
        foreach (string malformed in new[] { "[]", "null", "{not json", """["Network","Network","Power","Input"]""",
                     """["Bluetooth","1","2","9999"]""" })
            Assert(Quick.Parse(malformed).SequenceEqual(Quick.Defaults), "corrupt layout");
        Assert(Enum.GetValues<QuickTile>().Select(t => Quick.Item(t).Action).Distinct().Count() ==
            Enum.GetValues<QuickTile>().Length, "ambiguous tile command");
        Assert(QuickDevices.EndpointId(@"\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{test}#{iface}") ==
            "{0.0.0.00000000}.{test}" && QuickDevices.EndpointId("other") == null, "endpoint ID");
        CheckOutputRoles();
        var audio = new OutputRefresh();
        Assert(audio.Begin() && !audio.Begin() && !audio.Begin() && !audio.Complete() && audio.Reading &&
            audio.Complete() && !audio.Reading, "hotplug notification lost during device enumeration");
        CheckLightWrites();
    }

    private static void CheckOutputRoles()
    {
        // The menu's check mark is deliberately stale. Only the two synthetic
        // render roles below exist, so any communications write fails the test.
        var output = new OutputDevice("Headphones", "headphones", true, true);
        string?[] current = ["speakers", "speakers"];
        var writes = new List<int>();
        bool Write(int role)
        {
            writes.Add(role);
            current[role] = "HEADPHONES";
            return true;
        }
        OutputChange Apply(Func<int, bool> write) =>
            QuickDevices.ApplyOutput(output, () => (current[0], current[1]), write);
        Assert(Apply(Write) == OutputChange.Complete && writes.SequenceEqual([0, 1]), "switch both output roles");
        writes.Clear();
        Assert(Apply(Write) == OutputChange.Complete && writes.Count == 0, "rewrote active output");
        current = ["speakers", "speakers"];
        Assert(Apply(role => role == 0 && Write(role)) == OutputChange.Partial, "missed failed media role");
        writes.Clear();
        Assert(Apply(Write) == OutputChange.Complete && writes.SequenceEqual([1]), "retry skipped media role");
        writes.Clear();
        current[0] = null;
        Assert(Apply(Write) == OutputChange.Complete && writes.SequenceEqual([0]), "rewrote correct media role");
        current = ["speakers", "speakers"];
        Assert(Apply(_ => true) == OutputChange.Failed, "trusted success without an endpoint change");
        writes.Clear();
        Assert(Apply(role => { writes.Add(role); return false; }) == OutputChange.Failed &&
            writes.SequenceEqual([0]), "changed media after the console write failed");
    }

    private static void CheckLightWrites()
    {
        // Block a synthetic writer while another panel requests a new value.
        // Never open a device or depend on a WinForms synchronization context.
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(5);
        var levels = new List<(string Writer, int Level)>();
        var writes = new BrightnessWrites();
        var first = new LightWriter("A", "physical-a", n =>
        {
            levels.Add(("first", n));
            started.Set();
            return release.Wait(timeout);
        });
        var reopened = new LightWriter("A", "physical-a", n => { levels.Add(("reopened", n)); return true; });
        var pending = writes.Submit(first, 60);
        try
        {
            Assert(started.Wait(timeout), "mock monitor did not start");
            Assert(writes.Submit(first, 45) == pending && writes.Submit(reopened, 20) == pending &&
                !writes.BeforeRead("A").IsCompleted, "closing the panel stranded a pending level");
            var second = writes.Submit(new("B", "physical-b", n => n == 80), 80);
            Assert(second.Wait(timeout) && second.Result, "monitor B blocked behind A");
        }
        finally { release.Set(); }
        Assert(pending.Wait(timeout) && pending.Result && levels.SequenceEqual([("first", 60), ("reopened", 20)]) &&
            writes.BeforeRead("A").IsCompleted, "wrong final brightness or stale writer");
    }

    internal static void HitTargets(Scene scene, int left)
    {
        Point At(int x, int y) => new(left + x, 48 + y);
        void Hit(int x, int y, Command action) => Assert(scene.Hit(At(x, y)) == action, $"target {action}");
        var status = scene.Status;
        var details = scene.Details;
        scene.SetStatus(new("EN", 50, true, 42, false, true, true));
        scene.SetQuick(new("Output", true, 68, new("Title", "Artist", false, true, true, false)));
        Hit(271, 35, Quick.Edit);
        Hit(64, 88, Command.SystemNetwork);
        Hit(240, 88, Quick.Bluetooth);
        Hit(64, 152, Command.SystemPower);
        Hit(240, 152, Command.SystemInput);
        Hit(100, 210, Quick.Devices);
        Hit(300, 210, Quick.Mixer);
        Hit(42, 246, Command.Mute);
        Hit(70, 246, Command.Quiet);
        Hit(274, 246, Command.Louder);
        Hit(70, 308, Quick.Dim);
        Hit(274, 308, Quick.Brighten);
        Hit(236, 385, Quick.Previous);
        Hit(275, 385, Quick.Play);
        Hit(314, 385, Command.None);
        Assert(scene.VolumeAt(At(94, 246)) == 0 && scene.VolumeAt(At(250, 246)) == 100 &&
            scene.VolumeAt(At(172, 308)) == null && scene.BrightnessAt(At(172, 308)) == 50, "slider mapping");
        scene.SetQuick(new());
        Hit(275, 385, Command.None);
        Hit(172, 308, Quick.Display);
        Assert(scene.BrightnessAt(At(172, 308)) == null, "unavailable display");
        scene.SetStatus(status);
        scene.SetQuick(details);
    }
}
