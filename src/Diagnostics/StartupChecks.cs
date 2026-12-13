using System.IO;

namespace Cove;

internal static class StartupChecks
{
    internal static void Run()
    {
        static void Check(bool ok)
        {
            if (!ok) throw new InvalidOperationException("Unexpected login startup behavior.");
        }
        Check(LoginStartup.Allowed(null) && LoginStartup.Allowed(BitConverter.GetBytes(2)) &&
            LoginStartup.Allowed(BitConverter.GetBytes(6)));
        foreach (var value in new object[] { new byte[] { 2 }, "2", BitConverter.GetBytes(3),
                     BitConverter.GetBytes(7), BitConverter.GetBytes(99) })
            Check(!LoginStartup.Allowed(value));

        // Exercise the real Shell link round trip in a temporary directory.
        // No user startup folder, registry mutation or process launch.
        var root = Directory.CreateTempSubdirectory("Cove-Login-");
        try
        {
            string folder = Path.Combine(root.FullName, "启动 folder");
            string path = Path.Combine(folder, "Cove.lnk");
            string exe = Path.Combine(root.FullName, "Test Cove.exe");
            string other = Path.Combine(root.FullName, "Other Cove.exe");
            File.WriteAllBytes(exe, []);
            File.WriteAllBytes(other, []);
            string command = $"\"{exe}\" --startup";
            string? run = null;
            LoginStartup Entry(bool allowRun = true, bool allowLink = true, string? target = null) =>
                new(folder, target ?? exe, () => run, expected =>
                {
                    Check(expected == run);
                    run = null;
                }, allowRun, allowLink);

            var item = Entry();
            Check(!item.Read(true) && !File.Exists(path)); // Saved preference alone.
            run = $"\"{other}\" --startup";
            Check(!item.Read(true) && !item.Write(true) && !File.Exists(path) && run != null);
            run = command;
            Check(item.Read(false) && !File.Exists(path) && run == command);
            Check(!Entry(allowRun: false).Read(true) && !File.Exists(path) && run == command);
            Check(Entry(allowLink: false).Read(true) && !File.Exists(path) && run == command);
            Check(item.Read(true) && File.Exists(path) && run == null);
            Check(TaskbarPins.Describe(path, null) is { Arguments: "--startup" } link &&
                exe.Equals(link.Executable, StringComparison.OrdinalIgnoreCase));
            Check(item.Read(false) && item.Write(true) && !Entry(allowLink: false).Read(true));
            var foreign = Entry(target: other);
            Check(!foreign.Read(true) && !foreign.Write(true) && foreign.Write(false) && item.Read(false));
            Check(item.Write(false) && !File.Exists(path) && !item.Read(true));
            Check(item.Write(true) && item.Read(false) && item.Write(false) && !File.Exists(path));
            File.WriteAllText(path, "unrelated");
            run = command;
            Check(item.Read(true) && run == command && File.ReadAllText(path) == "unrelated");
        }
        finally { root.Delete(true); }
    }
}
