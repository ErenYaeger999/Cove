using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;

namespace Cove;

internal sealed record ReleaseInfo(string Version, Uri Page);

internal static class ReleaseFeed
{
    // GitHub's /releases/latest excludes previews. The public Atom feed includes
    // published previews without a token or the shared unauthenticated API quota.
    private const string Releases = "https://github.com/ErenYaeger999/Cove/releases";
    private const string Tag = Releases + "/tag/v";
    private const int MaxSize = 512 * 1024;
    internal static string CurrentVersion { get; } = typeof(ReleaseFeed).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private static class Transport
    {
        internal static readonly HttpClient Client = new(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false
        })
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = MaxSize,
            DefaultRequestHeaders = { { "User-Agent", "Cove" }, { "Accept", "application/atom+xml" } }
        };
    }

    // Keep proxy discovery and parsing off the desktop thread. GetAsync buffers
    // the complete response under both the timeout and the byte limit.
    internal static Task<ReleaseInfo?> CheckAsync(CancellationToken cancel) => Task.Run(async () =>
    {
        using var response = await Transport.Client.GetAsync(Releases + ".atom", cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        return Select(stream, CurrentVersion);
    }, cancel);

    internal static ReleaseInfo? Select(Stream feed, string current)
    {
        var newest = SemVersion.Parse(current) ?? throw new InvalidDataException("Invalid Cove version.");
        XNamespace atom = "http://www.w3.org/2005/Atom";
        XElement root;
        try
        {
            using var reader = XmlReader.Create(feed, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxSize
            });
            root = XElement.Load(reader);
        }
        catch (XmlException e) { throw new InvalidDataException("Invalid release feed.", e); }
        if (root.Name != atom + "feed") throw new InvalidDataException("Expected an Atom feed.");

        bool recognized = false;
        ReleaseInfo? result = null;
        foreach (var link in root.Elements(atom + "entry").Elements(atom + "link"))
        {
            if ((string?)link.Attribute("rel") != "alternate" || (string?)link.Attribute("href") is not { } href ||
                !href.StartsWith(Tag, StringComparison.Ordinal)) continue;
            string version = href[Tag.Length..];
            if (SemVersion.Parse(version) is not { } candidate) continue;
            recognized = true;
            if (candidate.CompareTo(newest) <= 0) continue;
            newest = candidate;
            // Never open feed-provided content, attachment URLs or redirects.
            result = new(version, new Uri(Tag + version));
        }
        if (!recognized) throw new InvalidDataException("No recognized Cove release in feed.");
        return result;
    }

    // System.Version has no prerelease ordering. SemVer numeric identifiers
    // have no fixed integer width. Build metadata never changes precedence.
    private sealed record SemVersion(string[] Core, string[] Preview)
    {
        private static bool Numeric(string part) => part.All(char.IsAsciiDigit);
        private static bool ValidPart(string part) => part.Length > 0 &&
            part.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
        private static bool LeadingZero(string part) => part.Length > 1 && part[0] == '0';

        internal static SemVersion? Parse(string text)
        {
            if (text.Length is 0 or > 128) return null;
            var build = text.Split('+', 2);
            if (build.Length == 2 && !build[1].Split('.').All(ValidPart)) return null;
            var parts = build[0].Split('-', 2);
            var core = parts[0].Split('.');
            if (core.Length != 3 || core.Any(p => p.Length == 0 || !Numeric(p) || LeadingZero(p))) return null;
            string[] preview = parts.Length == 1 ? [] : parts[1].Split('.');
            if (preview.Any(p => !ValidPart(p) || (Numeric(p) && LeadingZero(p)))) return null;
            return new(core, preview);
        }

        private static int ComparePart(string a, string b)
        {
            bool number = Numeric(a);
            if (number != Numeric(b)) return number ? -1 : 1;
            if (number && a.Length != b.Length) return a.Length.CompareTo(b.Length);
            return string.CompareOrdinal(a, b);
        }

        internal int CompareTo(SemVersion other)
        {
            for (int i = 0; i < Core.Length; i++)
            {
                int order = ComparePart(Core[i], other.Core[i]);
                if (order != 0) return order;
            }
            if (Preview.Length == 0 || other.Preview.Length == 0)
                return other.Preview.Length.CompareTo(Preview.Length);
            for (int i = 0; i < Math.Min(Preview.Length, other.Preview.Length); i++)
            {
                int order = ComparePart(Preview[i], other.Preview[i]);
                if (order != 0) return order;
            }
            return Preview.Length.CompareTo(other.Preview.Length);
        }
    }
}
