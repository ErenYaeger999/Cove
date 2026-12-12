namespace Cove;

internal static class DockRecentChecks
{
    internal static void Run()
    {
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
}
