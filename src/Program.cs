using System.IO;

namespace Cove;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            switch (args)
            {
                case [] or ["--desktop"] or ["--preview"] or ["--controls"] or ["--startup"]:
                    DesktopSession.Run(args.FirstOrDefault());
                    break;
                case ["--taskbar-guard", var pid, var token] when int.TryParse(pid, out var parent):
                    return TaskbarLease.Watch(parent, token);
                case ["--test"]:
                    WallpaperChecks.Run();
                    GlassChecks.Run();
                    DesktopChecks.Run();
                    DockChecks.Run();
                    QuickChecks.Run();
                    PreviewChecks.Run();
                    Console.WriteLine("Cove checks passed.");
                    break;
                case ["--render", var folder]:
                    PreviewChecks.Render(folder);
                    break;
                case ["--probe", "idle" or "sweep" or "popup" or "live", var time, var report]
                    when int.TryParse(time, out var seconds) && seconds is >= 1 and <= 3600:
                    Application.Run(new PreviewWindow(args[1], seconds, report));
                    break;
                default: return 2;
            }
            return 0;
        }
        catch (Exception ex) when (args.Length > 0)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
