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
                case []:
                    Application.Run(new PreviewWindow());
                    break;
                case ["--controls"]:
                    Application.Run(new PreviewWindow(showControlsOnStart: true));
                    break;
                case ["--test"]:
                    WallpaperChecks.Run();
                    GlassChecks.Run();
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
