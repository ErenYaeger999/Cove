using System.IO;

namespace Cove;

internal static class LoginReadiness
{
    // Login can precede the taskbar and its AppBar endpoint. A timeout
    // must not prevent the user from reaching Cove's own desktop.
    internal static bool WaitForShell(Func<bool> ready, Action<int> wait)
    {
        for (int i = 0; i < 60; i++)
        {
            if (ready()) return true;
            wait(250);
        }
        return ready();
    }

    internal static void Log(string stage)
    {
        try
        {
            var folder = Path.GetDirectoryName(DesktopOptions.Location)!;
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "startup.log");
            var entry = $"{DateTimeOffset.Now:O} {stage}{Environment.NewLine}";
            if (File.Exists(path) && new FileInfo(path).Length > 16384) File.WriteAllText(path, entry);
            else File.AppendAllText(path, entry);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
