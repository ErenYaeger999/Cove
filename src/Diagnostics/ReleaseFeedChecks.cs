using System.IO;
using System.Text;

namespace Cove;

internal static class ReleaseFeedChecks
{
    private const string Tag = "https://github.com/ErenYaeger999/Cove/releases/tag/v";
    private const string Feed = "<feed xmlns='http://www.w3.org/2005/Atom'>";

    internal static void Run()
    {
        static ReleaseInfo? Read(string xml, string current)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            return ReleaseFeed.Select(stream, current);
        }
        static string Entry(string href) =>
            $"<entry><title>v99.0.0</title><link rel='alternate' href='{href}'/></entry>";
        static void Expect(string current, string? newer, params string[] releases)
        {
            string xml = Feed + string.Concat(releases.Select(v => Entry(Tag + v))) + "</feed>";
            var result = Read(xml, current);
            if (result?.Version != newer || (result != null && result.Page.AbsoluteUri != Tag + newer))
                throw new InvalidOperationException($"Unexpected release from {current} to {result?.Version}.");
        }
        static void Reject(string xml)
        {
            try { Read(xml, "0.4.0-preview.1"); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Untrusted release feed accepted.");
        }

        Expect(ReleaseFeed.CurrentVersion, null, ReleaseFeed.CurrentVersion);
        Expect("0.4.0-preview.2", "0.4.0-preview.10", "0.4.0-preview.3", "0.4.0-preview.10", "0.3.9");
        Expect("0.4.0-preview.12", "0.4.0", "0.4.0", "0.4.0-rc.1");
        Expect("0.4.0", null, "0.4.0-preview.20", "0.4.0+build.2", "0.3.0");
        Expect("0.4.0", "0.10.0-preview.1", "0.9.0", "0.10.0-preview.1", "0.9.1");
        Expect("1.0.0-beta", "1.0.0-beta.x", "1.0.0-beta.x", "1.0.0-beta.100");
        Expect("1.0.0-beta.1", "1.0.0-beta.1.2", "1.0.0-beta.1.2");
        Expect("0.4.0", null, "0.4.0", "01.0.0", "1.0", "1.0.0-preview.01", "1.0.0/other", "1.0.0?url=x");
        Reject("<html/>");
        Reject(Feed);
        Reject(Feed + "</feed>");
        Reject(Feed + Entry("https://example.com/releases/tag/v1.0.0") + "</feed>");
        Reject(Feed + Entry(Tag + "2.0.0#fragment") + "</feed>");
        Reject("<!DOCTYPE feed>" + Feed + Entry(Tag + "2.0.0") + "</feed>");
        Reject(Feed + Entry(Tag + "2.0.0") + new string(' ', 512 * 1024) + "</feed>");
    }
}
