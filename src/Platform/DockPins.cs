using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.Json;

namespace Cove;

// The Windows pin collection remains read-only. Local additions are ordinary
// shortcuts. The exclusion list contains hashes, never launch commands.
internal static class DockPins
{
    private static string Folder => Path.Combine(Path.GetDirectoryName(DesktopOptions.Location)!, "DockPins");

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(nint buffer, int length, nint data, uint flags);
        void GetIdList(out nint id);
        void SetIDList(nint id);
    }

    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, nint context, out nint item, uint flags, nint attributes);

    private static bool Valid(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);
    private static string Id(AppLink link) => DockModel.SortId("pin:" + link.Launch, null);

    internal static bool HasHidden => Hidden(Folder).Count > 0;

    internal static bool RestoreHidden(string? folder = null)
    {
        try { File.Delete(Path.Combine(folder ?? Folder, "hidden.json")); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static HashSet<string> Hidden(string folder)
    {
        string path = Path.Combine(folder, "hidden.json");
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= 131072)
                return (JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(path)) ?? []).Where(Valid).ToHashSet();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return [];
    }

    internal static IReadOnlyList<AppLink> Read(IReadOnlyList<AppLink> system, string? folder = null)
    {
        folder ??= Folder;
        if (!Directory.Exists(folder)) return system;
        var hidden = Hidden(folder);
        var links = system.Select(s => s with { HiddenInDock = hidden.Contains(Id(s)) }).ToList();
        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.lnk").OrderBy(f => f.CreationTimeUtc).Take(256))
            {
                if (!Valid(Path.GetFileNameWithoutExtension(file.Name)) ||
                    (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                try
                {
                    if (TaskbarPins.Describe(file.FullName, null) is not { } link) continue;
                    if (links.Any(s => !s.HiddenInDock && Same(s, link))) continue;
                    var name = Path.GetFileNameWithoutExtension(link.Executable);
                    if (string.IsNullOrWhiteSpace(name) && TaskbarPins.ValidId(link.AppId))
                        name = TaskbarPins.Describe(@"shell:AppsFolder\" + link.AppId, link.AppId)?.Name;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    links.Add(link with { Name = name, LocalId = Path.GetFileNameWithoutExtension(file.Name) });
                }
                catch (Exception e) when (DockFiles.Unavailable(e)) { }
            }
        }
        catch (Exception e) when (DockFiles.Unavailable(e)) { }
        return links;
    }

    internal static bool Same(AppLink a, AppLink b)
    {
        if (a.Arguments != b.Arguments || !string.Equals(a.AppId, b.AppId, StringComparison.OrdinalIgnoreCase))
            return false;
        return a.Executable != null && b.Executable != null
            ? string.Equals(a.Executable, b.Executable, StringComparison.OrdinalIgnoreCase)
            : a.AppId != null;
    }

    internal static string? WindowTarget(DockApp app)
    {
        if (app.Windows.FirstOrDefault() is not { } w) return null;
        if (w.AppId?.Contains('!') == true && TaskbarPins.ValidId(w.AppId)) return @"shell:AppsFolder\" + w.AppId;
        return w.Executable is { } path && Path.IsPathFullyQualified(path) && !path.StartsWith('\\') &&
            path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    internal static bool CanToggle(DockApp app) => !app.IsGroup && Valid(app.SortId) &&
        (app.Pinned || (DockFiles.CanRelaunch(app) && (app.Pin != null || WindowTarget(app) != null)));

    internal static bool Toggle(DockApp app, string? folder = null)
    {
        if (!CanToggle(app)) return false;
        folder ??= Folder;
        string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(folder);
            if (app.Pin is { LocalId: not null } local)
            {
                if (!string.Equals(Path.GetDirectoryName(local.Launch), folder, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(local.LocalId, Path.GetFileNameWithoutExtension(local.Launch), StringComparison.OrdinalIgnoreCase) ||
                    !local.Launch.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return false;
                File.Delete(local.Launch);
                return true;
            }
            if (app.Pin is { } system)
            {
                var hidden = Hidden(folder);
                if (app.Pinned) hidden.Add(Id(system));
                else hidden.Remove(Id(system));
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(hidden));
                File.Move(temp, Path.Combine(folder, "hidden.json"), true);
                return true;
            }
            if (WindowTarget(app) is not { } target || !RunningApps.Matches(app.Windows[0]) ||
                SHParseDisplayName(target, 0, out var id, 0, 0) < 0) return false;
            try
            {
                var link = (IShellLinkW)new ShellLink();
                temp += ".lnk";
                try
                {
                    link.SetIDList(id);
                    if (app.Windows[0].AppId is { Length: > 0 } appId &&
                        !TaskbarPins.SetLinkAppId(link, appId)) return false;
                    ((IPersistFile)link).Save(temp, true);
                }
                finally { Marshal.ReleaseComObject(link); }
                if (TaskbarPins.Describe(temp, null) == null) return false;
                var destination = Path.Combine(folder, app.SortId + ".lnk");
                // An edited link to another target can still occupy the old filename.
                if (File.Exists(destination))
                    destination = Path.Combine(folder, Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N") + ".lnk");
                File.Move(temp, destination);
                return true;
            }
            finally { Marshal.FreeCoTaskMem(id); }
        }
        catch (Exception e) when (DockFiles.Unavailable(e)) { return false; }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
