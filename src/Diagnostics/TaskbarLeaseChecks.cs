using System.IO;

namespace Cove;

// Exercise the ownership and state transitions with private test names and
// synthetic HWNDs. No valid test record is ever submitted to Explorer.
internal sealed partial class TaskbarLease
{
    internal static void CheckRecovery(string folder)
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("Taskbar: " + label);
        }

        var name = @"Local\Cove.Test.Guard." + Guid.NewGuid().ToString("N");
        using var owned = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var first = Task.Run(() => Exclusive(() => { owned.Set(); return done.Wait(5000); }, 0, name));
        try
        {
            Check(owned.Wait(3000) && !Exclusive(() => true, 20, name), "overlapping guards");
        }
        finally { done.Set(); first.GetAwaiter().GetResult(); }
        Check(Exclusive(() => true, 0, name), "new guard blocked after release");

        var file = Path.Combine(folder, "lease.json");
        try
        {
            File.WriteAllText(file, "{");
            Check(!RecoverOwned(file) && File.Exists(file), "malformed recovery reported success");
            File.Delete(file);
            var old = new Taskbars(true, false, Guid.NewGuid(), file);
            var current = new Taskbars(true, false, Guid.NewGuid(), file);
            var hidden = new Bar(10, 1);
            var added = new Bar(11, 1);
            old.RememberInitial(hidden, false);
            Check(old.Save() && old.TrackVisible(hidden, true) == BarAction.Ignore, "originally hidden bar changed");
            Check(old.TrackVisible(added, false) == BarAction.Ignore && old.TrackVisible(added, true) == BarAction.Hide &&
                ReadBackup(file)?.Visible is [{ Handle: 11, Process: 1 }], "new taskbar was not saved before hiding");
            Check(old.DeleteOwnedBackup() && current.Save() && !old.Save() && !old.DeleteOwnedBackup(),
                "previous guard overwrote or removed a newer snapshot");
            Check(old.TrackVisible(new Bar(12, 1), true) == BarAction.Retry && current.DeleteOwnedBackup(),
                "bar hidden before its backup could be written");
            File.WriteAllText(file, """{"AllScreens":true,"AutoHide":false,"Visible":[]}""");
            Check(ReadBackup(file)?.Owner == Guid.Empty, "legacy snapshot migration");
        }
        finally
        {
            File.Delete(file);
            File.Delete(file + ".tmp");
        }
    }
}
