namespace Cove;

internal static class DockRecentChecks
{
    internal static void Run()
    {
        CheckArguments();
        CheckFileTargets();
        const string id = "Company.Editor_abc!App";
        var pin = new AppLink("Editor", "Editor.lnk", @"C:\Editor.exe", id);
        var window = new AppWindow(1, "Editor", pin.Executable, id, false);
        var app = new DockApp("pin:Editor", pin.Name, pin, [window]);
        if (DockRecent.Identity(app) != id || DockRecent.Identity(app with { Pin = null }) != id ||
            DockRecent.Identity(app with { Windows = [] }) != id ||
            DockRecent.Identity(app with { Members = [app] }) != null ||
            DockRecent.Identity(app with { Pin = pin with { AppId = "Other.App" } }) != null ||
            DockRecent.Identity(app with { Pin = null, Windows = [window, window with { AppId = "Other.App" }] }) != null ||
            DockRecent.Identity(app with { Pin = pin with { AppId = "bad\0id" }, Windows = [] }) != null ||
            DockRecent.Read(app with { Pin = null, Windows = [window with { AppId = null }] }).Count != 0)
            throw new InvalidOperationException("Recent documents require one explicit application identity.");

        // Only synthetic records. No user history, COM activation or filesystem access.
        string?[] rejected = [null, "", "relative.txt", @"C:report.txt", @"\\server\share\file.pdf",
            @"\\?\C:\file.pdf", "https://example.invalid/file.pdf", @"C:\dir\..\file.txt", @"C:\file:ads.txt",
            @"C:\program.exe", @"C:\link.lnk", @"C:\script.cmd", @"C:\test.url", @"C:\file.txt ",
            "C:\\file\0.txt", @"C:\*.pdf", @"C:\test.pdf.exe", @"C:\nul.pdf", @"D:\Com1.txt", @"D:\LPT².txt"];
        if (DockRecent.Select(rejected, _ => throw new InvalidOperationException("Unexpected path access.")).Count != 0)
            throw new InvalidOperationException("Invalid recent documents passed the filter.");
        string[] expected = [@"C:\文档\One.PDF", @"C:\two.txt", @"D:\three.docx", @"C:\four.png"];
        var paths = DockRecent.Select([expected[0], @"c:\文档\one.pdf", @"D:\gone.txt", .. expected[1..], @"C:\five.pdf"],
            path => path switch
            {
                @"D:\gone.txt" => false,
                @"C:\five.pdf" => throw new InvalidOperationException("Read beyond the four-item limit."),
                _ => true
            });
        if (!paths.SequenceEqual(expected)) throw new InvalidOperationException("Unexpected recent document ordering.");
    }

    private static void CheckFileTargets()
    {
        static void Check(string? executable, string? package, bool acceptsFiles)
        {
            var link = new AppLink("Test", "Test.lnk", executable, package);
            var window = new AppWindow(1, "Test", executable, package, false);
            var pinned = new DockApp("pin:Test", link.Name, link, []);
            var running = new DockApp("running:Test", link.Name, null, [window]);
            foreach (var app in new[] { pinned, running })
                if (DockFiles.Accepts(app) != acceptsFiles || !DockFiles.CanRelaunch(app))
                    throw new InvalidOperationException("File delivery must be separate from launching an application.");
        }
        foreach (string host in new[] { "CMD", "PowerShell", "pwsh", "wscript", "cscript", "wt", "WindowsTerminal", "wsl" })
            Check($@"C:\Tools\{host}.exe", null, false);
        Check(null, "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", false);
        Check(null, "Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe!App", false);
        Check(null, "Microsoft.PowerShell_8wekyb3d8bbwe!App", false);
        Check(null, "Company.Editor_abc!App", true);
        Check(@"C:\Editor.exe", null, true);
        Check(@"C:\Windows\explorer.exe", null, true);
    }

    private static void CheckArguments()
    {
        const string exe = @"C:\Editor.exe";
        const string file = @"C:\Doc & copy.pdf";
        const string options = "--profile-directory=\"Work User\" --user-data-dir=\"C:\\Path Space\"";
        var pin = new AppLink("Work", "Work.lnk", exe, "Editor.Work", options);
        bool Accepts(AppLink link) => DockFiles.Accepts(new DockApp("pin:" + link.Launch, link.Name, link, []));
        var work = DockFiles.FileCommand(exe, [file], options);
        var personal = DockFiles.FileCommand(exe, [file], "-P \"Personal User\"");
        var directory = DockFiles.FileCommand(exe, [file], "-profile \"C:\\User Data\\Work\"");
        if (!Accepts(pin) || work.UseShellExecute ||
            !work.ArgumentList.SequenceEqual(["--profile-directory=Work User", @"--user-data-dir=C:\Path Space", file]) ||
            !directory.ArgumentList.SequenceEqual(["-profile", @"C:\User Data\Work", file]) ||
            !personal.ArgumentList.SequenceEqual(["-P", "Personal User", file]))
            throw new InvalidOperationException("Opening a document changed its shortcut profile or file path.");
        string[] unsupported = ["/c foo", "--app=https://example.invalid", "--profile", "--profile=%1", "--profile=\"A",
            @"--user-data-dir=.\Work", @"-profile .\Work", @"--user-data-dir=C:Work", @"-profile \Work"];
        if (unsupported.Any(args => Accepts(pin with { Arguments = args })) ||
            Accepts(pin with { AppId = "Company.Editor_abc!App" }) ||
            Accepts(pin with { Executable = @"C:\Windows\explorer.exe" }))
            throw new InvalidOperationException("Unsupported shortcut arguments could be silently discarded.");
    }
}
