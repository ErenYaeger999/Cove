using System.IO;

namespace Cove;

internal static class FirstRunChecks
{
    internal static void Run()
    {
        static void Check(bool condition)
        {
            if (!condition) throw new InvalidOperationException("Unexpected first-run behavior.");
        }
        static DialogResult Unexpected() => throw new InvalidOperationException("Unexpected welcome dialog.");
        static void UnexpectedWrite() => throw new IOException("Unexpected first-run write failure.");

        var folder = Directory.CreateTempSubdirectory("Cove-Welcome-");
        try
        {
            var path = Path.Combine(folder.FullName, "desktop.json");
            string? mode;
            foreach (var option in new[] { "--startup", "--controls", "--tray", "--desktop", "--preview" })
            {
                mode = option;
                Check(FirstRun.TryBegin(ref mode, path, Unexpected, UnexpectedWrite) && option == mode);
            }
            mode = null;
            Check(!FirstRun.TryBegin(ref mode, path, () => DialogResult.Cancel, UnexpectedWrite));
            Check(mode == null && !File.Exists(path));
            foreach (bool desktop in new[] { false, true })
            {
                Check(FirstRun.TryBegin(ref mode, path, () => desktop ? DialogResult.OK : DialogResult.Retry, UnexpectedWrite));
                Check(mode == (desktop ? "--desktop" : "--preview"));
                var saved = DesktopOptions.Read(path);
                Check(File.Exists(path) && saved.Desktop == desktop && !saved.HideTaskbar &&
                    !saved.StartOnLogin && !saved.AutoCheckUpdates && saved.WallpaperPath == null);
                Check(!saved.ClickToShowDesktop && !saved.TaskViewHotCorner);
                saved = saved with { AutoCheckUpdates = true, ClickToShowDesktop = desktop, TaskViewHotCorner = !desktop };
                Check(saved.Write(path));
                mode = null;
                Check(FirstRun.TryBegin(ref mode, path, Unexpected, UnexpectedWrite) && mode == null);
                Check(DesktopOptions.Read(path) == saved);
                File.Delete(path);
            }
            bool warned = false;
            Directory.CreateDirectory(path);
            Check(FirstRun.TryBegin(ref mode, path, () => DialogResult.Retry, () => warned = true));
            Check(warned && mode == "--preview");
        }
        finally { folder.Delete(true); }
    }
}
