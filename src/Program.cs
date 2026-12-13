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
                case [] or ["--desktop"] or ["--preview"] or ["--controls"] or ["--tray"] or ["--startup"] or ["--restore-taskbar"] or ["--quit"]:
                    return DesktopSession.Run(args.FirstOrDefault());
                case ["--taskbar-guard", var pid, var token, "all" or "primary"] when int.TryParse(pid, out var parent):
                    return TaskbarLease.Watch(parent, token, args[3] == "all");
                case ["--test"]:
                    FirstRunChecks.Run();
                    ReleaseFeedChecks.Run();
                    UpdateChecks.Run();
                    WallpaperChecks.Run();
                    GlassChecks.Run();
                    DesktopChecks.Run();
                    DesktopClickChecks.Run();
                    GestureChecks.Run();
                    DockChecks.Run();
                    DockContextMenuChecks.Run();
                    DockRecentChecks.Run();
                    QuickChecks.Run();
                    PowerActionChecks.Run();
                    PowerMenuChecks.Run();
                    StartupChecks.Run();
                    HeaderMediaChecks.Run();
                    TrayLayoutChecks.Run();
                    TrayChecks.Run();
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
            if (args is ["--startup"]) LoginReadiness.Log($"failed {ex.GetType().Name} 0x{ex.HResult:X8}");
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
